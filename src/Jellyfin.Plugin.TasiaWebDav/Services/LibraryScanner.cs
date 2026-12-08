using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;
using Jellyfin.Plugin.TasiaWebDav.WebDav;

namespace Jellyfin.Plugin.TasiaWebDav.Services;

/// <summary>
/// Scans WebDAV directories for media files, with local caching and incremental sync.
/// </summary>
public class LibraryScanner : IDisposable
{
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly string _cacheFolder;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LibraryScanner(Plugin plugin, ConnectionManager connectionManager)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _cacheFolder = Path.Combine(plugin.DataFolderPath, "librarycache");
        Directory.CreateDirectory(_cacheFolder);
    }

    /// <summary>
    /// Recursively scans a remote directory for media files.
    /// </summary>
    public async Task<ScanResult> ScanDirectoryAsync(WebDavConnection connection, string remotePath,
        CancellationToken cancellationToken, bool recursive = true, int maxDepth = 10)
    {
        var result = new ScanResult { ConnectionId = connection.Id, RemotePath = remotePath };

        if (!connection.IsEnabled)
        {
            result.ErrorMessage = "Connection is disabled.";
            return result;
        }

        var client = _connectionManager.GetClient(connection);
        try
        {
            await ScanDirectoryInternalAsync(client, connection, remotePath, result, cancellationToken, recursive, 0, maxDepth);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result.Cancelled = true;
            throw;
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    private async Task ScanDirectoryInternalAsync(WebDavClient client, WebDavConnection connection,
        string remotePath, ScanResult result, CancellationToken cancellationToken, bool recursive, int depth, int maxDepth)
    {
        if (depth > maxDepth || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var items = await client.PropfindAsync(remotePath, cancellationToken, depth: "1").ConfigureAwait(false);
        result.DirectoriesScanned++;

        foreach (var item in items)
        {
            if (cancellationToken.IsCancellationRequested) break;

            if (item.IsCollection)
            {
                if (recursive && depth < maxDepth)
                {
                    await ScanDirectoryInternalAsync(client, connection, item.FullPath, result,
                        cancellationToken, recursive, depth + 1, maxDepth).ConfigureAwait(false);
                }
            }
            else
            {
                if (MediaExtensions.IsMedia(item.Name))
                {
                    result.MediaFiles.Add(new DiscoveredMediaFile
                    {
                        ConnectionId = connection.Id,
                        RemotePath = item.FullPath,
                        Name = item.Name,
                        Size = item.ContentLength,
                        LastModified = item.LastModified,
                        ETag = item.ETag,
                        MediaType = MediaExtensions.MediaType(item.Name)
                    });
                    result.MediaFilesFound++;
                }
                else if (MediaExtensions.IsSubtitle(item.Name))
                {
                    result.SubtitleFiles.Add(new DiscoveredSubtitleFile
                    {
                        ConnectionId = connection.Id,
                        RemotePath = item.FullPath,
                        Name = item.Name,
                        Size = item.ContentLength,
                        LastModified = item.LastModified
                    });
                }
            }
        }
    }

    /// <summary>
    /// Reads the cached directory listing for a connection and path, if not expired.
    /// </summary>
    public WebDavDirectoryCache? ReadCache(Guid connectionId, string remotePath)
    {
        var cacheFile = GetCacheFilePath(connectionId, remotePath);
        if (!File.Exists(cacheFile)) return null;

        try
        {
            var json = File.ReadAllText(cacheFile);
            var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
            if (cache == null) return null;

            var expirationMinutes = _plugin.Configuration.CacheExpirationMinutes;
            if ((DateTime.UtcNow - cache.CachedAt).TotalMinutes > expirationMinutes)
            {
                return null; // expired
            }

            return cache;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a directory listing to cache.
    /// </summary>
    public void WriteCache(WebDavDirectoryCache cache)
    {
        try
        {
            var cacheFile = GetCacheFilePath(cache.ConnectionId, cache.RemotePath);
            var json = JsonSerializer.Serialize(cache, JsonOptions);
            File.WriteAllText(cacheFile, json);
        }
        catch
        {
            // Cache write failures are non-fatal.
        }
    }

    /// <summary>
    /// Clears all cache entries for a connection.
    /// </summary>
    public void ClearCache(Guid connectionId)
    {
        try
        {
            foreach (var file in Directory.GetFiles(_cacheFolder, "*.json"))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
                    if (cache?.ConnectionId == connectionId)
                    {
                        File.Delete(file);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Clears all expired cache entries.
    /// </summary>
    public void ClearExpiredCache()
    {
        try
        {
            var expirationMinutes = _plugin.Configuration.CacheExpirationMinutes;
            foreach (var file in Directory.GetFiles(_cacheFolder, "*.json"))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
                    if (cache != null && (DateTime.UtcNow - cache.CachedAt).TotalMinutes > expirationMinutes)
                    {
                        File.Delete(file);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private string GetCacheFilePath(Guid connectionId, string remotePath)
    {
        var safeName = string.Join("_", remotePath.Split(Path.GetInvalidFileNameChars()));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(remotePath));
        var hashHex = Convert.ToHexString(hash).Substring(0, 16);
        return Path.Combine(_cacheFolder, $"{connectionId:N}_{hashHex}.json");
    }

    public void Dispose()
    {
        // Nothing disposable.
    }
}

/// <summary>
/// Result of a library scan operation.
/// </summary>
public class ScanResult
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public int DirectoriesScanned { get; set; }
    public int MediaFilesFound { get; set; }
    public List<DiscoveredMediaFile> MediaFiles { get; set; } = new();
    public List<DiscoveredSubtitleFile> SubtitleFiles { get; set; } = new();
    public string? ErrorMessage { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// A media file discovered during scanning.
/// </summary>
public class DiscoveredMediaFile
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? Size { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public string? ETag { get; set; }
    public string MediaType { get; set; } = string.Empty;
}

/// <summary>
/// A subtitle file discovered during scanning.
/// </summary>
public class DiscoveredSubtitleFile
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? Size { get; set; }
    public DateTimeOffset? LastModified { get; set; }
}
