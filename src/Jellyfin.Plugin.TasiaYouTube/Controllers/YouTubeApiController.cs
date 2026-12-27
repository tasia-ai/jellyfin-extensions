using Jellyfin.Plugin.TasiaYouTube.ScheduledTasks;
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
    private readonly Accounts _accounts;
    private readonly ApiHealth _health;

    public YouTubeApiController(
        Plugin plugin, Accounts accounts, ApiHealth health,
        YouTubeService youTubeService,
        YouTubeStorage storage,
        IYouTubeAuthorization authorization)
    {
        _plugin = plugin;
        _accounts = accounts;
        _health = health;
        _youTubeService = youTubeService;
        _storage = storage;
        _authorization = authorization;
    }

    private string? GetUserId()
    {
        var id=YouTubeAuthorization.GetUserId(HttpContext);
        if (!Guid.TryParse(id,out var guid)) return null;
        var cfg=_plugin.Configuration;
        if (!cfg.IsEnabled || (cfg.AllowedUserIds.Count>0 && !cfg.AllowedUserIds.Contains(guid))) return null;
        return id;
    }

    /// <summary>
    /// Tests the YouTube API connection. Administrators only.
    /// </summary>
    [HttpPost("test")]
    public async Task<IActionResult> TestConnection()
    {
        if (YouTubeAuthorization.GetUserId(HttpContext) == null) return Unauthorized();
        if (!_authorization.CanAdminister(HttpContext, out _)) return Forbid();
        var result = (await _health.Check(false,HttpContext.RequestAborted))!;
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

        if (string.IsNullOrWhiteSpace(q) || q.Length>500) return BadRequest(new {error="Enter a search term of up to 500 characters."});
        if (!_youTubeService.CanSearch(userId)) return StatusCode(429,new {error="Search limit reached. Try again in a minute."});
        if (string.IsNullOrEmpty(pageToken))
        {
            _storage.AddSearchHistory(userId, q);
        }

        try
        {
            var token = string.IsNullOrEmpty(_youTubeService.ApiKey)
                ? await _accounts.Access(Guid.Parse(userId),HttpContext.RequestAborted) : null;
            if (token==null && string.IsNullOrEmpty(_youTubeService.ApiKey))
                return BadRequest(new {error="Connect YouTube or ask the administrator to configure a YouTube Data API key. You can also paste a video link."});
            var result = await _youTubeService.SearchAsync(q, maxResults, pageToken, HttpContext.RequestAborted, token);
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
    [HttpPost("opened/{videoId}")]
    public IActionResult Opened(string videoId,[FromBody] string? title)
    {
        var user = GetUserId();
        if (user==null) return Unauthorized();
        if (!System.Text.RegularExpressions.Regex.IsMatch(videoId,@"\A[a-zA-Z0-9_-]{11}\z")) return BadRequest();
        _storage.AddRecentlyOpened(user,videoId,title);
        return Ok();
    }

    [HttpDelete("history/recent")]
    public IActionResult ClearRecent()
    {
        var user=GetUserId();
        if (user==null) return Unauthorized();
        var data=_storage.LoadUserData(user);
        data.RecentlyOpenedVideoIds.Clear();
        data.VideoTitles.Clear();
        _storage.SaveUserData(data);
        return Ok();
    }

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
    public IActionResult AddFavorite(string videoId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] string? title=null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        _storage.AddFavorite(userId, videoId, title is { Length: <= 250 } ? title : null);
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

        var data=_storage.LoadUserData(userId);
        if (Request.Query["details"]=="true") return Ok(data.RecentlyOpenedVideoIds.Select(id=>new {id,title=data.VideoTitles.GetValueOrDefault(id,id)}));
        return Ok(data.RecentlyOpenedVideoIds);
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
    [HttpGet("google-users")]
    public IActionResult GoogleUsers()
    {
        if (!_authorization.CanAdminister(HttpContext, out _))return Forbid();
        return Ok(_plugin.Configuration.GoogleUsers);
    }

    [HttpPost("google-users")]
    public IActionResult SaveGoogleUsers([FromBody] Guid[] ids)
    {
        if (!_authorization.CanAdminister(HttpContext, out _))return Forbid();
        _plugin.Configuration.GoogleUsers=ids.Where(id=>id!=Guid.Empty).Distinct().ToList();
        _plugin.SaveConfiguration();
        return Ok();
    }

    [HttpGet("config")]
    public IActionResult GetConfig()
    {
        var userId = YouTubeAuthorization.GetUserId(HttpContext);
        if (userId == null) return Unauthorized(new { error = "Authentication required." });

        return Ok(new
        {
            hasApiKey = !string.IsNullOrEmpty(_youTubeService.ApiKey),
            personalLibrary = _plugin.Configuration.PersonalLibrary,
            nativePlayback = _plugin.Configuration.NativePlayback,
            nativeQuality = _plugin.Configuration.NativeQuality,
            canPublish = User.IsInRole("Administrator") && _plugin.Configuration.NativePlayback,
            automaticApiCheck = _plugin.Configuration.AutomaticApiCheck,
            lastCheck = _health.Last(),
            oauthConfigured = _accounts.Configured,
            cacheExpirationMinutes = _plugin.Configuration.MetadataCacheExpirationMinutes,
            searchRateLimitPerMinute = _plugin.Configuration.SearchRateLimitPerMinute,
            userHistoryEnabledByDefault = _plugin.Configuration.UserHistoryEnabledByDefault,
            enabled = _plugin.Configuration.IsEnabled
        });
    }

    /// <summary>
    /// Saves global plugin settings. Administrators only.
    /// </summary>
    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] YouTubeSettingsDto dto)
    {
        if (YouTubeAuthorization.GetUserId(HttpContext) == null) return Unauthorized();
        if (!_authorization.CanAdminister(HttpContext, out _)) return Forbid();
        _plugin.Configuration.PersonalLibrary = dto.PersonalLibrary ?? _plugin.Configuration.PersonalLibrary;
        _plugin.Configuration.NativePlayback = dto.NativePlayback ?? _plugin.Configuration.NativePlayback;
        if (dto.NativeQuality is 480 or 720 or 1080) _plugin.Configuration.NativeQuality = dto.NativeQuality.Value;
        _plugin.Configuration.AutomaticApiCheck = dto.AutomaticApiCheck ?? _plugin.Configuration.AutomaticApiCheck;
        _plugin.Configuration.IsEnabled = dto.Enabled ?? _plugin.Configuration.IsEnabled;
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
        if (YouTubeAuthorization.GetUserId(HttpContext) == null) return Unauthorized();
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
        if (ex is InvalidOperationException && (ex.Message.StartsWith("Connect YouTube") || ex.Message.StartsWith("Reconnect"))) return ex.Message;
        if (ex is HttpRequestException && ex.Message.StartsWith("YouTube search failed")) return ex.Message;
        return "YouTube request failed. Check the API configuration and connection.";
    }
}

public class YouTubeSettingsDto
{
    public bool? PersonalLibrary { get; set; }
    public bool? NativePlayback { get; set; }
    public int? NativeQuality { get; set; }
    public bool? AutomaticApiCheck { get; set; }
    public bool? Enabled { get; set; }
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
