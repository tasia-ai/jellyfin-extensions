using System;
using System.Collections.Generic;
using System.IO;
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
            c.LibraryFolder,
            c.SingleLibrary,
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
    public async Task<IActionResult> SaveConnection([FromBody] WebDavConnectionDto dto, [FromQuery] bool testOnly = false)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.ServerUrl))
        {
            return BadRequest(new { error = "Name and server URL are required." });
        }

        var protector = _plugin.Credentials;
        var existing = dto.Id.HasValue ? _connectionManager.GetConnection(dto.Id.Value) : null;

        if (dto.Id.HasValue && existing == null) return NotFound(new { error = "Connection no longer exists." });
        var raw = dto.ServerUrl.Trim();
        var address = raw.Contains("://", StringComparison.Ordinal) ? raw :
            ((dto.UseHttps ?? true) ? "https://" : "http://") + raw;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return BadRequest(new { error = "Use an HTTP or HTTPS address without credentials, query or fragment." });
        var useHttps = endpoint.Scheme == "https";
        var serverUrl = endpoint.Host + endpoint.AbsolutePath.TrimEnd('/');
        var port = !endpoint.IsDefaultPort || raw.Contains("://", StringComparison.Ordinal) ? endpoint.Port : dto.Port ?? endpoint.Port;
        if (port is < 1 or > 65535) return BadRequest(new { error = "Invalid port." });
        var sameOrigin = existing != null && Uri.TryCreate(existing.EffectiveUrl, UriKind.Absolute, out var oldUri)
            && oldUri.Scheme == endpoint.Scheme && oldUri.IdnHost == endpoint.IdnHost && oldUri.Port == port;
        var reuse = sameOrigin ? existing : null;
        if (existing != null && !sameOrigin && !string.IsNullOrEmpty(existing.CustomHeadersJson)
            && existing.CustomHeadersJson == dto.CustomHeadersJson)
            return BadRequest(new { error = "Clear or replace custom headers before changing servers." });

        // Optional local folder where this connection's libraries are placed,
        // like choosing media paths for a Jellyfin library.
        string? libraryFolder = null;
        if (!string.IsNullOrWhiteSpace(dto.LibraryFolder))
        {
            var trimmed = dto.LibraryFolder.Trim();
            if (!Path.IsPathRooted(trimmed))
            {
                return BadRequest(new { error = "Library folder must be an absolute path on the Jellyfin server (for example /config/data/my-library)." });
            }

            libraryFolder = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(libraryFolder) ?? string.Empty;
            var segments = libraryFolder[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2 ||
                string.Equals(libraryFolder, _strmLibrary.LibraryRoot, StringComparison.Ordinal))
            {
                return BadRequest(new { error = "Library folder must be a folder for this connection (library groups become subfolders of it), at least two levels deep." });
            }
        }

        var connection = new WebDavConnection
        {
            Id = dto.Id ?? Guid.NewGuid(),
            Name = dto.Name,
            ServerUrl = serverUrl,
            Port = port,
            UseHttps = useHttps,
            RemotePath = string.IsNullOrWhiteSpace(dto.RemotePath) ? "/" : dto.RemotePath,
            AuthenticationType = dto.AuthenticationType ?? AuthType.None,
            Username = dto.Username ?? string.Empty,
            EncryptedPassword = string.IsNullOrEmpty(dto.Password) && reuse != null
                ? reuse.EncryptedPassword
                : protector.Encrypt(dto.Password),
            EncryptedBearerToken = dto.ClearBearerToken ? null : string.IsNullOrEmpty(dto.BearerToken) && reuse != null
                ? reuse.EncryptedBearerToken
                : protector.Encrypt(dto.BearerToken),
            CustomHeadersJson = dto.CustomHeadersJson,
            ConnectionTimeoutSeconds = dto.ConnectionTimeoutSeconds ?? 30,
            MaxRetryAttempts = dto.MaxRetryAttempts ?? 3,
            IsEnabled = dto.IsEnabled ?? true,
            LibraryFolder = libraryFolder,
            SingleLibrary = dto.SingleLibrary ?? false
        };

        if (connection.AuthenticationType != AuthType.None &&
            (string.IsNullOrEmpty(connection.Username) || string.IsNullOrEmpty(connection.EncryptedPassword)))
            return BadRequest(new { error = "Enter the username and password for this server." });
        if (dto.RequireBearerToken && string.IsNullOrEmpty(connection.EncryptedBearerToken))
            return BadRequest(new { error = "Enter the bearer token for this server." });
        if (testOnly)
        {
            // Use an isolated client. Do not save the draft or trigger a library scan.
            try
            {
                using var client = new WebDavClient(connection, credentials: protector);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var items = await client.PropfindAsync("/", HttpContext.RequestAborted).ConfigureAwait(false);
                return Ok(new { count = items.Count(i => i.FullPath.Length != 0), elapsed = timer.ElapsedMilliseconds });
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { return StatusCode(504, new { error = "The WebDAV request timed out." }); }
            catch (Exception ex) { return StatusCode(502, new { error = ex.Message }); }
        }

        // When the chosen library folder changed, move the generated libraries:
        // remove the Jellyfin libraries and files at the old folder first. The
        // regeneration below rebuilds everything at the new folder.
        if (existing != null)
        {
            var oldFolder = _strmLibrary.GetConnectionFolder(existing);
            var newFolder = libraryFolder ?? _strmLibrary.GetDefaultConnectionFolder(connection.Id);
            if (!string.Equals(Path.GetFullPath(oldFolder), Path.GetFullPath(newFolder), StringComparison.Ordinal))
            {
                // No per-library refresh here: the regeneration below queues a single scan.
                await _strmLibrary.RemoveLibrariesAtFolderAsync(oldFolder, refreshLibrary: false).ConfigureAwait(false);
                _strmLibrary.RemoveGeneratedFilesAtFolder(oldFolder);
            }
        }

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
        _strmLibrary.ForgetSummary(id);
        return Ok();
    }

    /// <summary>Read one live directory, without exposing credentials or playback links.</summary>
    [HttpPost("connections/{id}/browse")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Browse(Guid id, [FromBody] BrowseRequest request)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        var connection = _connectionManager.GetConnection(id);
        if (connection == null) return NotFound(new { error = "Unknown connection." });
        if (!connection.IsEnabled) return BadRequest(new { error = "Enable this connection first." });
        var path = (request.Path ?? "").Trim('/');
        if (path.Contains('\\') || path.Split('/').Any(s => s is "." or ".." || s.Any(char.IsControl)))
            return BadRequest(new { error = "Invalid folder path." });

        try
        {
            var client = _connectionManager.GetClient(connection);
            var items = await client.PropfindAsync(path, HttpContext.RequestAborted, "1").ConfigureAwait(false);
            var entries = items.Where(i => i.FullPath.Length != 0).ToList();
            var matches = entries.Where(i => i.Name.Contains(request.Filter ?? "", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.IsCollection).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var offset = Math.Clamp(request.Offset, 0, Math.Max(0, matches.Count - 1));
            const int limit = 100;
            var rows = matches.Skip(offset).Take(limit).Select(i => new
            {
                i.Name, i.IsCollection, i.FullPath, i.ContentLength, i.LastModified,
                status = _strmLibrary.DescribeItem(connection, i)
            }).ToArray();
            return Ok(new { path, total = entries.Count, matched = matches.Count, offset, rows });
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return StatusCode(504, new { error = "WebDAV listing timed out." }); }
        catch (Exception ex) { return StatusCode(502, new { error = ex.Message }); }
    }

    public sealed class BrowseRequest
    {
        public string? Path { get; set; }
        public string? Filter { get; set; }
        public int Offset { get; set; }
    }

    [HttpGet("connections/{id}/summary")]
    public IActionResult GetSummary(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        if (_connectionManager.GetConnection(id) == null) return NotFound();
        var job = _strmLibrary.GetJob(id);
        return Ok(new
        {
            totals = _strmLibrary.GetSummary(id),
            job = new { job.Running, job.Phase, job.DirectoriesScanned, job.MediaFound,
                job.ShortcutsWritten, job.PhotosSkipped, job.ErrorMessage }
        });
    }

    [HttpGet("connections/{id}/paths")]
    public IActionResult GetLibraryPaths(Guid id)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        if (_connectionManager.GetConnection(id) == null) return NotFound();
        return Ok(_strmLibrary.GetLibraryPaths(id));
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
            status.PhotoCount,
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
        _strmLibrary.ForgetSummary(id);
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
            _plugin.Configuration.DownloadPhotos,
            _plugin.Configuration.PhotoDownloadLimitMb,
            _plugin.Configuration.CreateLibrariesAutomatically,
            streamBaseUrl = _plugin.Configuration.StreamBaseUrl
        });
    }

    /// <summary>
    /// Only administrators may save global plugin settings.
    /// </summary>
    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] WebDavSettingsDto dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!IsAdmin(HttpContext)) return Forbid();
        _plugin.Configuration.CacheExpirationMinutes = dto.CacheExpirationMinutes ?? 60;
        _plugin.Configuration.MaxTempCacheSizeMB = dto.MaxTempCacheSizeMB ?? 1024;
        _plugin.Configuration.BackgroundSyncEnabled = dto.BackgroundSyncEnabled ?? true;
        _plugin.Configuration.BackgroundSyncIntervalMinutes = dto.BackgroundSyncIntervalMinutes ?? 120;
        _plugin.Configuration.DownloadPhotos = dto.DownloadPhotos ?? true;
        _plugin.Configuration.PhotoDownloadLimitMb = Math.Max(dto.PhotoDownloadLimitMb ?? 1024, 0);
        _plugin.Configuration.CreateLibrariesAutomatically = dto.CreateLibrariesAutomatically ?? true;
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
    public bool RequireBearerToken { get; set; }
    public bool ClearBearerToken { get; set; }
    public string BearerToken { get; set; } = string.Empty;
    public string CustomHeadersJson { get; set; } = string.Empty;
    public int? ConnectionTimeoutSeconds { get; set; }
    public int? MaxRetryAttempts { get; set; }
    public bool? IsEnabled { get; set; }
    public string? LibraryFolder { get; set; }
    public bool? SingleLibrary { get; set; }
}

public class WebDavSettingsDto
{
    public int? CacheExpirationMinutes { get; set; }
    public int? MaxTempCacheSizeMB { get; set; }
    public bool? BackgroundSyncEnabled { get; set; }
    public int? BackgroundSyncIntervalMinutes { get; set; }
    public string? StreamBaseUrl { get; set; }
    public bool? DownloadPhotos { get; set; }
    public int? PhotoDownloadLimitMb { get; set; }
    public bool? CreateLibrariesAutomatically { get; set; }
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
