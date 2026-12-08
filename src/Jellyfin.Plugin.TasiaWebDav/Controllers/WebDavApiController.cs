using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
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
[Authorize]
public class WebDavApiController : ControllerBase
{
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;
    private readonly IWebDavAuthorization _authorization;

    public WebDavApiController(
        Plugin plugin,
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner,
        IWebDavAuthorization authorization)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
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
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult GetConnections()
    {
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
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult SaveConnection([FromBody] WebDavConnectionDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.ServerUrl))
        {
            return BadRequest(new { error = "Name and server URL are required." });
        }

        var protector = CredentialProtector.Current;
        var connection = new WebDavConnection
        {
            Id = dto.Id ?? Guid.NewGuid(),
            Name = dto.Name,
            ServerUrl = dto.ServerUrl,
            Port = dto.Port ?? 443,
            UseHttps = dto.UseHttps ?? true,
            RemotePath = string.IsNullOrWhiteSpace(dto.RemotePath) ? "/" : dto.RemotePath,
            AuthenticationType = dto.AuthenticationType ?? AuthType.None,
            Username = dto.Username ?? string.Empty,
            EncryptedPassword = protector.Encrypt(dto.Password),
            EncryptedBearerToken = protector.Encrypt(dto.BearerToken),
            CustomHeadersJson = dto.CustomHeadersJson,
            ConnectionTimeoutSeconds = dto.ConnectionTimeoutSeconds ?? 30,
            MaxRetryAttempts = dto.MaxRetryAttempts ?? 3,
            IsEnabled = dto.IsEnabled ?? true
        };

        _connectionManager.SaveConnection(connection);
        return Ok(new { id = connection.Id });
    }

    /// <summary>
    /// Only administrators may delete WebDAV connections.
    /// </summary>
    [HttpDelete("connections/{id}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult DeleteConnection(Guid id)
    {
        var ok = _connectionManager.RemoveConnection(id);
        return ok ? Ok() : NotFound(new { error = "Connection not found." });
    }

    /// <summary>
    /// Only administrators may enable/disable WebDAV connections.
    /// </summary>
    [HttpPost("connections/{id}/enable")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult EnableConnection(Guid id, [FromQuery] bool enabled)
    {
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
            _plugin.Configuration.BackgroundSyncIntervalMinutes
        });
    }

    /// <summary>
    /// Only administrators may save global plugin settings.
    /// </summary>
    [HttpPost("settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult SaveSettings([FromBody] SettingsDto dto)
    {
        _plugin.Configuration.CacheExpirationMinutes = dto.CacheExpirationMinutes ?? 60;
        _plugin.Configuration.MaxTempCacheSizeMB = dto.MaxTempCacheSizeMB ?? 1024;
        _plugin.Configuration.BackgroundSyncEnabled = dto.BackgroundSyncEnabled ?? true;
        _plugin.Configuration.BackgroundSyncIntervalMinutes = dto.BackgroundSyncIntervalMinutes ?? 120;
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
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> ScanConnection(Guid id)
    {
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
}
