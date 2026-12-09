using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Models;
using Jellyfin.Plugin.TasiaYouTube.Security;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Common.Api;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

/// <summary>
/// JSON API for the Tasia YouTube Browser web interface.
/// </summary>
[ApiController]
[Route("TasiaYouTube/Api")]
public class YouTubeApiController : ControllerBase
{
    private readonly YouTubeService _youTubeService;
    private readonly YouTubeStorage _storage;
    private readonly IYouTubeAuthorization _authorization;
    private readonly Plugin _plugin;

    public YouTubeApiController(
        Plugin plugin,
        YouTubeService youTubeService,
        YouTubeStorage storage,
        IYouTubeAuthorization authorization)
    {
        _plugin = plugin;
        _youTubeService = youTubeService;
        _storage = storage;
        _authorization = authorization;
    }

    private string? GetUserId()
    {
        return YouTubeAuthorization.GetUserId(HttpContext);
    }

    /// <summary>
    /// Tests the YouTube API connection. Administrators only.
    /// </summary>
    [HttpPost("test")]
    public async Task<IActionResult> TestConnection()
    {
        if (GetUserId() == null) return Unauthorized();
        if (!_authorization.CanAdminister(HttpContext, out _)) return Forbid();
        var result = await _youTubeService.TestConnectionAsync(HttpContext.RequestAborted);
        return Ok(new { result.Success, result.Status, result.ErrorMessage, result.Message });
    }

    /// <summary>
    /// Searches YouTube for videos, channels, and playlists. Authenticated users only.
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        string q, int maxResults = 25, string? pageToken = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        if (!string.IsNullOrWhiteSpace(q))
        {
            _storage.AddSearchHistory(userId, q);
        }

        try
        {
            var result = await _youTubeService.SearchAsync(q, maxResults, pageToken, HttpContext.RequestAborted);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { error = Sanitize(ex) });
        }
    }

    /// <summary>
    /// Gets a single video's details. Authenticated users only.
    /// </summary>
    [HttpGet("video/{videoId}")]
    public async Task<IActionResult> GetVideo(string videoId)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        try
        {
            var video = await _youTubeService.GetVideoAsync(videoId, HttpContext.RequestAborted);
            if (video == null)
            {
                return NotFound(new { error = "Video not found." });
            }

            if (_storage.IsHistoryEnabled(userId))
            {
                _storage.AddRecentlyOpened(userId, videoId);
            }

            return Ok(video);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { error = Sanitize(ex) });
        }
    }

    /// <summary>
    /// Gets a channel's details. Authenticated users only.
    /// </summary>
    [HttpGet("channel/{channelId}")]
    public async Task<IActionResult> GetChannel(string channelId)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        try
        {
            var channel = await _youTubeService.GetChannelAsync(channelId, HttpContext.RequestAborted);
            if (channel == null)
            {
                return NotFound(new { error = "Channel not found." });
            }
            return Ok(channel);
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { error = Sanitize(ex) });
        }
    }

    /// <summary>
    /// Gets a playlist and its videos. Authenticated users only.
    /// </summary>
    [HttpGet("playlist/{playlistId}")]
    public async Task<IActionResult> GetPlaylist(string playlistId, int maxResults = 25, string? pageToken = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        try
        {
            var (playlist, videos) = await _youTubeService.GetPlaylistAsync(
                playlistId, maxResults, pageToken, HttpContext.RequestAborted);
            return Ok(new { playlist, videos });
        }
        catch (Exception ex)
        {
            return StatusCode(502, new { error = Sanitize(ex) });
        }
    }

    /// <summary>
    /// Extracts a video ID from a YouTube URL. Authenticated users only.
    /// </summary>
    [HttpGet("extract-video-id")]
    public IActionResult ExtractVideoId(string url)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        var videoId = YouTubeService.ExtractVideoId(url);
        if (videoId == null)
        {
            return BadRequest(new { error = "No YouTube video ID found in URL." });
        }

        return Ok(new { videoId, watchUrl = YouTubeService.GetWatchUrl(videoId),
            embedUrl = YouTubeService.GetEmbedUrl(videoId) });
    }

    /// <summary>
    /// Adds a video to favorites. Authenticated users only.
    /// </summary>
    [HttpPost("favorites/{videoId}")]
    public IActionResult AddFavorite(string videoId)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.AddFavorite(userId, videoId);
        return Ok();
    }

    /// <summary>
    /// Removes a video from favorites. Authenticated users only.
    /// </summary>
    [HttpDelete("favorites/{videoId}")]
    public IActionResult RemoveFavorite(string videoId)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.RemoveFavorite(userId, videoId);
        return Ok();
    }

    /// <summary>
    /// Gets a user's favorites. Authenticated users only.
    /// </summary>
    [HttpGet("favorites")]
    public IActionResult GetFavorites()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_storage.GetFavorites(userId));
    }

    /// <summary>
    /// Adds a video to bookmarks. Authenticated users only.
    /// </summary>
    [HttpPost("bookmarks/{videoId}")]
    public IActionResult AddBookmark(string videoId)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.AddBookmark(userId, videoId);
        return Ok();
    }

    /// <summary>
    /// Gets a user's bookmarks. Authenticated users only.
    /// </summary>
    [HttpGet("bookmarks")]
    public IActionResult GetBookmarks()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_storage.GetBookmarks(userId));
    }

    /// <summary>
    /// Gets a user's search history. Authenticated users only.
    /// </summary>
    [HttpGet("history/search")]
    public IActionResult GetSearchHistory()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_storage.GetSearchHistory(userId));
    }

    /// <summary>
    /// Clears a user's search history. Authenticated users only.
    /// </summary>
    [HttpDelete("history/search")]
    public IActionResult ClearSearchHistory()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.ClearSearchHistory(userId);
        return Ok();
    }

    /// <summary>
    /// Sets whether history is enabled for a user. Authenticated users only.
    /// </summary>
    [HttpPost("history/enabled")]
    public IActionResult SetHistoryEnabled([FromBody] bool enabled)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.SetHistoryEnabled(userId, enabled);
        return Ok();
    }

    /// <summary>
    /// Gets whether history is enabled for a user. Authenticated users only.
    /// </summary>
    [HttpGet("history/enabled")]
    public IActionResult GetHistoryEnabled()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(new { enabled = _storage.IsHistoryEnabled(userId) });
    }

    /// <summary>
    /// Gets a user's recently opened videos. Authenticated users only.
    /// </summary>
    [HttpGet("history/recent")]
    public IActionResult GetRecentlyOpened()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_storage.GetRecentlyOpened(userId));
    }

    /// <summary>
    /// Gets a user's saved playlists. Authenticated users only.
    /// </summary>
    [HttpGet("playlists/saved")]
    public IActionResult GetSavedPlaylists()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(_storage.GetSavedPlaylists(userId));
    }

    /// <summary>
    /// Gets plugin configuration (non-sensitive). Authenticated users only.
    /// </summary>
    [HttpGet("config")]
    public IActionResult GetConfig()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(new
        {
            hasApiKey = !string.IsNullOrEmpty(_youTubeService.ApiKey),
            searchRateLimitPerMinute = 30
        });
    }

    /// <summary>
    /// Saves global plugin settings. Administrators only.
    /// </summary>
    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] YouTubeSettingsDto dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!_authorization.CanAdminister(HttpContext, out _)) return Forbid();
        _plugin.Configuration.MetadataCacheExpirationMinutes = dto.CacheExpirationMinutes ?? 1440;
        _plugin.Configuration.SearchRateLimitPerMinute = dto.SearchRateLimitPerMinute ?? 30;
        _plugin.Configuration.UserHistoryEnabledByDefault = dto.UserHistoryEnabledByDefault ?? true;
        _plugin.SaveConfiguration();
        return Ok();
    }

    /// <summary>
    /// Saves YouTube API configuration. Administrators only.
    /// Sensitive values are encrypted before persistence.
    /// Existing credentials are preserved when configuration fields are left unchanged.
    /// </summary>
    [HttpPost("apiconfig")]
    public IActionResult SaveApiConfig([FromBody] ApiConfigDto dto)
    {
        if (GetUserId() == null) return Unauthorized();
        if (!_authorization.CanAdminister(HttpContext, out _)) return Forbid();
        var protector = CredentialProtector.Current;

        // Preserve existing credentials when fields are left unchanged (null or empty).
        if (!string.IsNullOrEmpty(dto.ApiKey))
        {
            _plugin.Configuration.ApiKey = protector.Encrypt(dto.ApiKey);
        }
        if (!string.IsNullOrEmpty(dto.ClientId))
        {
            _plugin.Configuration.ClientId = protector.Encrypt(dto.ClientId);
        }
        if (!string.IsNullOrEmpty(dto.ClientSecret))
        {
            _plugin.Configuration.ClientSecret = protector.Encrypt(dto.ClientSecret);
        }

        _plugin.SaveConfiguration();

        return Ok();
    }

    private static string Sanitize(Exception ex)
    {
        var msg = ex.Message;
        return msg.Length > 300 ? msg.Substring(0, 300) + "..." : msg;
    }
}

public class YouTubeSettingsDto
{
    public int? CacheExpirationMinutes { get; set; }
    public int? SearchRateLimitPerMinute { get; set; }
    public bool? UserHistoryEnabledByDefault { get; set; }
}

public class ApiConfigDto
{
    public string ApiKey { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
}
