using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Security;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.TasiaWebDav.Controllers;

/// <summary>
/// JSON API used by the Tasia WebDAV configuration page.
/// All endpoints require Jellyfin authentication.
/// WebDAV credentials (stored encrypted server-side) are never returned to the client.
/// </summary>
[ApiController]
[Route("TasiaWebDav/Api")]
public class WebDavApiController : ControllerBase
{
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;
    private readonly StrmLibraryService _strmLibrary;
    private readonly IWebDavAuthorization _authorization;

    public WebDavApiController(
        Plugin plugin,
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner,
        StrmLibraryService strmLibrary,
        IWebDavAuthorization authorization)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
        _strmLibrary = strmLibrary;
        _authorization = authorization;
    }

    private Guid? GetUserId()
    {
        if (!HttpContext.User.Identity?.IsAuthenticated ?? false)
        {
            return null;
        }

        var claim = HttpContext.User.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier ||
            c.Type == "Jellyfin-UserId" ||
            c.Type == "sub" ||
            c.Type == "uid");
        if (claim != null && Guid.TryParse(claim.Value, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool IsAdmin(HttpContext context)
    {
        return context.User.IsInRole("Administrator");
    }

    /// <summary>
    /// Only administrators may list WebDAV connections.
    /// </summary>
    [HttpGet("connections")]
    public IActionResult GetConnections()
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        var conns = _connectionManager.GetConnections().Select(c => new
        {
            c.Id,
            c.Name,
            c.ServerUrl,
            c.Port,
            c.UseHttps,
            effectiveUrl = c.EffectiveUrl,
            c.RemotePath,
            authenticationType = c.AuthenticationType.ToString(),
            c.Username,
            hasPassword = !string.IsNullOrEmpty(c.EncryptedPassword),
            hasToken = !string.IsNullOrEmpty(c.EncryptedBearerToken),
            c.CustomHeadersJson,
            c.ConnectionTimeoutSeconds,
            c.MaxRetryAttempts,
            c.IsEnabled,
            c.LastTestStatus,
            c.LastTestedAt,
            c.LastTestError
        });
        return Ok(conns);
    }

    /// <summary>
    /// Only administrators may create WebDAV connections.
    /// </summary>
    [HttpPost("connections")]
    public IActionResult SaveConnection([FromBody] WebDavConnectionDto dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.ServerUrl))
        {
            return BadRequest(new { error = "Name and server URL are required." });
        }

        var protector = CredentialProtector.Current;
        var existing = dto.Id.HasValue ? _connectionManager.GetConnection(dto.Id.Value) : null;

        // Accept a pasted full URL (including any WebDAV base path such as /dav).
        var serverUrl = dto.ServerUrl.Trim();
        var useHttps = dto.UseHttps ?? true;
        if (serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            serverUrl = serverUrl.Substring("https://".Length);
            useHttps = true;
        }
        else if (serverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            serverUrl = serverUrl.Substring("http://".Length);
            useHttps = false;
        }

        serverUrl = serverUrl.TrimEnd('/');
        if (serverUrl.Length == 0)
        {
            return BadRequest(new { error = "Server URL is required." });
        }

        var connection = new WebDavConnection
        {
            Id = dto.Id ?? Guid.NewGuid(),
            Name = dto.Name,
            ServerUrl = serverUrl,
            Port = dto.Port ?? 443,
            UseHttps = useHttps,
            RemotePath = string.IsNullOrWhiteSpace(dto.RemotePath) ? "/" : dto.RemotePath,
            AuthenticationType = dto.AuthenticationType ?? AuthType.None,
            Username = dto.Username ?? string.Empty,
            EncryptedPassword = string.IsNullOrEmpty(dto.Password) && existing != null
                ? existing.EncryptedPassword
                : protector.Encrypt(dto.Password),
            EncryptedBearerToken = string.IsNullOrEmpty(dto.BearerToken) && existing != null
                ? existing.EncryptedBearerToken
                : protector.Encrypt(dto.BearerToken),
            CustomHeadersJson = dto.CustomHeadersJson,
            ConnectionTimeoutSeconds = dto.ConnectionTimeoutSeconds ?? 30,
            MaxRetryAttempts = dto.MaxRetryAttempts ?? 3,
            IsEnabled = dto.IsEnabled ?? true
        };

        _connectionManager.SaveConnection(connection);

        // Build the Jellyfin library automatically so new connections appear in
        // Dashboard > Libraries without an extra manual step.
        if (connection.IsEnabled)
        {
            var canConnect = connection.AuthenticationType == AuthType.None
                || !string.IsNullOrEmpty(connection.EncryptedPassword)
                || !string.IsNullOrEmpty(connection.EncryptedBearerToken);
            var baseUrl = ResolveBaseUrl(null);
            if (canConnect && baseUrl != null)
            {
                _strmLibrary.EnsureStreamToken();
                _strmLibrary.RegenerateInBackground(connection, baseUrl);
            }
        }

        return Ok(new { id = connection.Id });
    }

    /// <summary>
    /// Only administrators may delete WebDAV connections.
    /// </summary>
    [HttpDelete("connections/{id}")]
    public async Task<IActionResult> DeleteConnection(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        var ok = _connectionManager.RemoveConnection(id);
        if (!ok)
        {
            return NotFound(new { error = "Connection not found." });
        }

        await _strmLibrary.RemoveLibrariesAsync(id).ConfigureAwait(false);
        _strmLibrary.RemoveGeneratedFiles(id);
        return Ok();
    }

    /// <summary>
    /// Gets the .strm/library status for one connection.
    /// </summary>
    [HttpGet("connections/{id}/library")]
    public IActionResult GetLibraryStatus(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        if (_connectionManager.GetConnection(id) == null)
        {
            return NotFound(new { error = "Connection not found." });
        }

        var status = _strmLibrary.GetStatus(id);
        var job = _strmLibrary.GetJob(id);
        return Ok(new
        {
            status.FolderPath,
            status.FolderExists,
            status.ShortcutCount,
            status.Libraries,
            streamBaseUrl = _plugin.Configuration.StreamBaseUrl,
            job
        });
    }

    /// <summary>
    /// Starts a background job that generates .strm shortcuts for a connection
    /// and adds them to a Jellyfin library.
    /// </summary>
    [HttpPost("connections/{id}/library")]
    public IActionResult BuildLibrary(Guid id, [FromBody] LibraryRequestDto? dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();

        var connection = _connectionManager.GetConnection(id);
        if (connection == null)
        {
            return NotFound(new { error = "Connection not found." });
        }

        var baseUrl = ResolveBaseUrl(dto?.BaseUrl);
        if (baseUrl == null)
        {
            return BadRequest(new { error = "A valid public Jellyfin URL is required (for example https://jellyfin.example.com)." });
        }

        var started = _strmLibrary.StartJob(connection, baseUrl, dto?.CreateLibrary ?? true);
        return Accepted(new
        {
            started,
            baseUrl,
            job = _strmLibrary.GetJob(id)
        });
    }

    /// <summary>
    /// Removes the generated shortcuts and the Jellyfin library that points at them.
    /// </summary>
    [HttpDelete("connections/{id}/library")]
    public async Task<IActionResult> DeleteLibrary(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        await _strmLibrary.RemoveLibrariesAsync(id).ConfigureAwait(false);
        _strmLibrary.RemoveGeneratedFiles(id);
        return Ok();
    }

    private string? ResolveBaseUrl(string? requested)
    {
        var candidate = requested;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = _plugin.Configuration.StreamBaseUrl;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = $"{Request.Scheme}://{Request.Host}";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// Only administrators may enable/disable WebDAV connections.
    /// </summary>
    [HttpPost("connections/{id}/enable")]
    public IActionResult EnableConnection(Guid id, [FromQuery] bool enabled)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        var ok = _connectionManager.SetEnabled(id, enabled);
        return ok ? Ok() : NotFound(new { error = "Connection not found." });
    }

    /// <summary>
    /// Tests a WebDAV connection. Authenticated users may test; admin not required
    /// but the connection must exist.
    /// </summary>
    [HttpPost("connections/{id}/test")]
    public async Task<IActionResult> TestConnection(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        var connection = _connectionManager.GetConnection(id);
        if (connection == null)
        {
            return NotFound(new { error = "Connection not found." });
        }

        var result = await _connectionManager.TestConnectionAsync(connection, HttpContext.RequestAborted);
        return Ok(new
        {
            result.Success,
            result.Status,
            result.ErrorMessage,
            result.ResponseTimeMs
        });
    }

    /// <summary>
    /// Gets global plugin settings. Authenticated users may read.
    /// </summary>
    [HttpGet("settings")]
    public IActionResult GetSettings()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(new
        {
            _plugin.Configuration.CacheExpirationMinutes,
            _plugin.Configuration.MaxTempCacheSizeMB,
            _plugin.Configuration.BackgroundSyncEnabled,
            _plugin.Configuration.BackgroundSyncIntervalMinutes,
            streamBaseUrl = _plugin.Configuration.StreamBaseUrl
        });
    }

    /// <summary>
    /// Only administrators may save global plugin settings.
    /// </summary>
    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] SettingsDto dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        _plugin.Configuration.CacheExpirationMinutes = dto.CacheExpirationMinutes ?? 60;
        _plugin.Configuration.MaxTempCacheSizeMB = dto.MaxTempCacheSizeMB ?? 1024;
        _plugin.Configuration.BackgroundSyncEnabled = dto.BackgroundSyncEnabled ?? true;
        _plugin.Configuration.BackgroundSyncIntervalMinutes = dto.BackgroundSyncIntervalMinutes ?? 120;
        if (dto.StreamBaseUrl != null)
        {
            var trimmed = dto.StreamBaseUrl.Trim();
            if (trimmed.Length == 0)
            {
                _plugin.Configuration.StreamBaseUrl = null;
            }
            else if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                     (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                _plugin.Configuration.StreamBaseUrl = uri.GetLeftPart(UriPartial.Authority);
            }
            else
            {
                return BadRequest(new { error = "Public server URL must be an absolute http(s) URL." });
            }
        }

        _plugin.SaveConfiguration();
        return Ok();
    }

    /// <summary>
    /// Gets connection diagnostics. Authenticated users may read.
    /// </summary>
    [HttpGet("diagnostics")]
    public IActionResult GetDiagnostics()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_connectionManager.GetDiagnostics());
    }

    /// <summary>
    /// Only administrators may scan a WebDAV connection for media.
    /// </summary>
    [HttpPost("scan/{id}")]
    public async Task<IActionResult> ScanConnection(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        var connection = _connectionManager.GetConnection(id);
        if (connection == null)
        {
            return NotFound(new { error = "Connection not found." });
        }

        var result = await _libraryScanner.ScanDirectoryAsync(connection, "/", HttpContext.RequestAborted, recursive: false);
        return Ok(new
        {
            result.DirectoriesScanned,
            result.MediaFilesFound,
            result.ErrorMessage,
            result.Cancelled
        });
    }
}

public class WebDavConnectionDto
{
    public Guid? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = string.Empty;
    public int? Port { get; set; }
    public bool? UseHttps { get; set; }
    public string RemotePath { get; set; } = "/";
    public AuthType? AuthenticationType { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string BearerToken { get; set; } = string.Empty;
    public string CustomHeadersJson { get; set; } = string.Empty;
    public int? ConnectionTimeoutSeconds { get; set; }
    public int? MaxRetryAttempts { get; set; }
    public bool? IsEnabled { get; set; }
}

public class SettingsDto
{
    public int? CacheExpirationMinutes { get; set; }
    public int? MaxTempCacheSizeMB { get; set; }
    public bool? BackgroundSyncEnabled { get; set; }
    public int? BackgroundSyncIntervalMinutes { get; set; }
    public string? StreamBaseUrl { get; set; }
}

/// <summary>
/// Request body for building a Jellyfin library from a WebDAV connection.
/// </summary>
public class LibraryRequestDto
{
    /// <summary>
    /// Gets or sets the public Jellyfin base URL embedded in generated links.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a Jellyfin library should be created.
    /// </summary>
    public bool? CreateLibrary { get; set; }
}
