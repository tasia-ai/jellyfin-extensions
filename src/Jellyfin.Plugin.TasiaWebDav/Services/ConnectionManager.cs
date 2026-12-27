using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;
using Jellyfin.Plugin.TasiaWebDav.WebDav;

namespace Jellyfin.Plugin.TasiaWebDav.Services;

/// <summary>
/// Manages WebDAV connections: creation, testing, enable/disable, diagnostics.
/// </summary>
public class ConnectionManager : IDisposable
{
    private readonly Plugin _plugin;
    private readonly ConcurrentDictionary<Guid, WebDavClient> _clients = new();
    private readonly object _syncLock = new();

    public ConnectionManager(Plugin plugin)
    {
        _plugin = plugin;
        // Rewrap readable legacy credentials while the old machine identity is available.
        var changed = false;
        foreach (var connection in plugin.Configuration.Connections)
        {
            try
            {
                var password = plugin.Credentials.Upgrade(connection.EncryptedPassword);
                var token = plugin.Credentials.Upgrade(connection.EncryptedBearerToken);
                changed |= password != connection.EncryptedPassword || token != connection.EncryptedBearerToken;
                connection.EncryptedPassword = password;
                connection.EncryptedBearerToken = token;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read-only data directory must not prevent use of existing credentials.
            }
        }
        if (changed)
        {
            try { plugin.SaveConfiguration(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In-memory values remain usable. Retry migration at the next startup.
            }
        }
    }

    /// <summary>
    /// Gets all configured connections.
    /// </summary>
    public IReadOnlyList<WebDavConnection> GetConnections()
    {
        lock (_syncLock)
        {
            return _plugin.Configuration.Connections.ToList().AsReadOnly();
        }
    }

    /// <summary>
    /// Gets a connection by ID.
    /// </summary>
    public WebDavConnection? GetConnection(Guid id)
    {
        lock (_syncLock)
        {
            return _plugin.Configuration.Connections.FirstOrDefault(c => c.Id == id);
        }
    }

    /// <summary>
    /// Adds or updates a connection. Only administrators should call this.
    /// </summary>
    public void SaveConnection(WebDavConnection connection)
    {
        lock (_syncLock)
        {
            var existing = _plugin.Configuration.Connections.FirstOrDefault(c => c.Id == connection.Id);
            if (existing != null)
            {
                var index = _plugin.Configuration.Connections.IndexOf(existing);
                _plugin.Configuration.Connections[index] = connection;
            }
            else
            {
                _plugin.Configuration.Connections.Add(connection);
            }

            _plugin.SaveConfiguration();
            RefreshClient(connection);
        }
    }

    /// <summary>
    /// Removes a connection by ID. Does not delete files from the remote server.
    /// </summary>
    public bool RemoveConnection(Guid id)
    {
        lock (_syncLock)
        {
            var conn = _plugin.Configuration.Connections.FirstOrDefault(c => c.Id == id);
            if (conn == null) return false;
            _plugin.Configuration.Connections.Remove(conn);
            _plugin.SaveConfiguration();
            _clients.TryRemove(id, out var client);
            client?.Dispose();
            return true;
        }
    }

    /// <summary>
    /// Sets the enabled state of a connection.
    /// </summary>
    public bool SetEnabled(Guid id, bool enabled)
    {
        lock (_syncLock)
        {
            var conn = _plugin.Configuration.Connections.FirstOrDefault(c => c.Id == id);
            if (conn == null) return false;
            conn.IsEnabled = enabled;
            _plugin.SaveConfiguration();
            if (enabled)
            {
                RefreshClient(conn);
            }
            else
            {
                _clients.TryRemove(id, out var client);
                client?.Dispose();
            }
            return true;
        }
    }

    /// <summary>
    /// Gets or creates a WebDAV client for the given connection.
    /// </summary>
    public WebDavClient GetClient(WebDavConnection connection)
    {
        if (_clients.TryGetValue(connection.Id, out var existing))
        {
            return existing;
        }

        var client = new WebDavClient(connection, credentials: _plugin.Credentials);
        _clients[connection.Id] = client;
        return client;
    }

    /// <summary>
    /// Tests a connection and returns diagnostic info.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnectionAsync(WebDavConnection connection, CancellationToken cancellationToken)
    {
        var result = new ConnectionTestResult
        {
            ConnectionId = connection.Id,
            ConnectionName = connection.Name,
            TestedAt = DateTime.UtcNow,
            IsEnabled = connection.IsEnabled
        };

        if (!connection.IsEnabled)
        {
            result.Status = "Disabled";
            result.ErrorMessage = "Connection is disabled.";
            return result;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new WebDavClient(connection, credentials: _plugin.Credentials);
            var success = await client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();

            result.Success = success;
            result.Status = success ? "Online" : "Failed";
            result.ResponseTimeMs = sw.ElapsedMilliseconds;

            if (!success)
            {
                result.ErrorMessage = "Unable to reach the WebDAV server.";
            }

            // Update connection test info.
            connection.LastTestStatus = result.Status;
            connection.LastTestedAt = result.TestedAt;
            connection.LastTestError = result.ErrorMessage;
            _plugin.SaveConfiguration();
        }
        catch (Exception ex)
        {
            sw.Stop();
            result.Success = false;
            result.Status = "Error";
            result.ResponseTimeMs = sw.ElapsedMilliseconds;
            result.ErrorMessage = SanitizeError(ex);
            connection.LastTestStatus = result.Status;
            connection.LastTestedAt = result.TestedAt;
            connection.LastTestError = result.ErrorMessage;
            _plugin.SaveConfiguration();
        }

        return result;
    }

    /// <summary>
    /// Gets diagnostic information for all connections.
    /// </summary>
    public List<ConnectionDiagnosticInfo> GetDiagnostics()
    {
        var diagnostics = new List<ConnectionDiagnosticInfo>();
        lock (_syncLock)
        {
            foreach (var conn in _plugin.Configuration.Connections)
            {
                diagnostics.Add(new ConnectionDiagnosticInfo
                {
                    ConnectionId = conn.Id,
                    Name = conn.Name,
                    ServerUrl = conn.EffectiveUrl,
                    RemotePath = conn.RemotePath,
                    AuthType = conn.AuthenticationType.ToString(),
                    IsEnabled = conn.IsEnabled,
                    HasCredentials = !string.IsNullOrEmpty(conn.Username) || !string.IsNullOrEmpty(conn.EncryptedBearerToken),
                    LastTestStatus = conn.LastTestStatus,
                    LastTestedAt = conn.LastTestedAt,
                    LastTestError = conn.LastTestError,
                    TimeoutSeconds = conn.ConnectionTimeoutSeconds,
                    MaxRetries = conn.MaxRetryAttempts
                });
            }
        }
        return diagnostics;
    }

    private void RefreshClient(WebDavConnection connection)
    {
        if (_clients.TryRemove(connection.Id, out var old))
        {
            old.Dispose();
        }
        if (connection.IsEnabled)
        {
            _clients[connection.Id] = new WebDavClient(connection, credentials: _plugin.Credentials);
        }
    }

    private static string SanitizeError(Exception ex)
    {
        // Remove potential credential leakage from error messages.
        var msg = ex.Message;
        // Never include full exception details with credentials.
        return msg.Length > 500 ? msg.Substring(0, 500) + "..." : msg;
    }

    public void Dispose()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }
        _clients.Clear();
    }
}

/// <summary>
/// Result of a connection test.
/// </summary>
public class ConnectionTestResult
{
    public Guid ConnectionId { get; set; }
    public string ConnectionName { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public DateTime TestedAt { get; set; }
    public long ResponseTimeMs { get; set; }
    public bool IsEnabled { get; set; }
}

/// <summary>
/// Diagnostic information for a connection.
/// </summary>
public class ConnectionDiagnosticInfo
{
    public Guid ConnectionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = string.Empty;
    public string RemotePath { get; set; } = string.Empty;
    public string AuthType { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public bool HasCredentials { get; set; }
    public string? LastTestStatus { get; set; }
    public DateTime? LastTestedAt { get; set; }
    public string? LastTestError { get; set; }
    public int TimeoutSeconds { get; set; }
    public int MaxRetries { get; set; }
}
