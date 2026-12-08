using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;

namespace Jellyfin.Plugin.TasiaWebDav.Controllers;

/// <summary>
/// JSON API used by the Tasia WebDAV configuration page.
/// </summary>
[ApiController]
[Route("TasiaWebDav/Api")]
public class WebDavApiController : ControllerBase
{
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;

    public WebDavApiController(
        Plugin plugin,
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
    }

    [HttpGet("connections")]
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

    [HttpPost("connections")]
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

    [HttpDelete("connections/{id}")]
    public IActionResult DeleteConnection(Guid id)
    {
        var ok = _connectionManager.RemoveConnection(id);
        return ok ? Ok() : NotFound(new { error = "Connection not found." });
    }

    [HttpPost("connections/{id}/enable")]
    public IActionResult EnableConnection(Guid id, [FromQuery] bool enabled)
    {
        var ok = _connectionManager.SetEnabled(id, enabled);
        return ok ? Ok() : NotFound(new { error = "Connection not found." });
    }

    [HttpPost("connections/{id}/test")]
    public async Task<IActionResult> TestConnection(Guid id)
    {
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

    [HttpGet("settings")]
    public IActionResult GetSettings()
    {
        return Ok(new
        {
            _plugin.Configuration.CacheExpirationMinutes,
            _plugin.Configuration.MaxTempCacheSizeMB,
            _plugin.Configuration.BackgroundSyncEnabled,
            _plugin.Configuration.BackgroundSyncIntervalMinutes
        });
    }

    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] SettingsDto dto)
    {
        _plugin.Configuration.CacheExpirationMinutes = dto.CacheExpirationMinutes ?? 60;
        _plugin.Configuration.MaxTempCacheSizeMB = dto.MaxTempCacheSizeMB ?? 1024;
        _plugin.Configuration.BackgroundSyncEnabled = dto.BackgroundSyncEnabled ?? true;
        _plugin.Configuration.BackgroundSyncIntervalMinutes = dto.BackgroundSyncIntervalMinutes ?? 120;
        _plugin.SaveConfiguration();
        return Ok();
    }

    [HttpGet("diagnostics")]
    public IActionResult GetDiagnostics()
    {
        return Ok(_connectionManager.GetDiagnostics());
    }

    [HttpPost("scan/{id}")]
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
