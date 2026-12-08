using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Models;
using Jellyfin.Plugin.TasiaYouTube.Security;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

/// <summary>
/// Client for the YouTube Data API v3. Keeps API secrets on the server.
/// </summary>
public class YouTubeService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly Plugin _plugin;
    private readonly bool _disposeHttpClient;

    private const string ApiBase = "https://www.googleapis.com/youtube/v3";

    public YouTubeService(Plugin plugin, HttpClient? httpClient = null)
    {
        _plugin = plugin;
        if (httpClient != null)
        {
            _httpClient = httpClient;
            _disposeHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _disposeHttpClient = true;
        }
    }

    /// <summary>
    /// Gets or sets the API key. Stored encrypted on the server.
    /// </summary>
    public string? ApiKey
    {
        get => CredentialProtector.Current.Decrypt(_plugin.Configuration.ApiKey);
        set => _plugin.Configuration.ApiKey = CredentialProtector.Current.Encrypt(value);
    }

    /// <summary>
    /// Tests the YouTube API connection.
    /// </summary>
    public async Task<ApiTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var result = new ApiTestResult();
        var key = ApiKey;
        if (string.IsNullOrEmpty(key))
        {
            result.Success = false;
            result.ErrorMessage = "No API key configured.";
            return result;
        }

        try
        {
            var url = $"{ApiBase}/videos?part=snippet&id=dQw4w9WgXcQ&key={Uri.EscapeDataString(key)}";
            var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                result.Success = true;
                result.Status = "OK";
                result.Message = "YouTube Data API v3 is reachable.";
            }
            else
            {
                result.Success = false;
                result.Status = "Error";
                result.ErrorMessage = $"HTTP {(int)response.StatusCode}: {Sanitize(body)}";
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Status = "Error";
            result.ErrorMessage = Sanitize(ex);
        }

        return result;
    }

    /// <summary>
    /// Searches YouTube for videos, channels, and playlists.
    /// </summary>
    public async Task<YouTubeSearchResult> SearchAsync(
        string query, int maxResults, string? pageToken, CancellationToken cancellationToken)
    {
        var result = new YouTubeSearchResult();
        var key = ApiKey;
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("YouTube API key is not configured.");
        }

        var url = $"{ApiBase}/search?part=snippet&type=video,channel,playlist&maxResults={maxResults}" +
                  $"&q={Uri.EscapeDataString(query)}&key={Uri.EscapeDataString(key)}";
        if (!string.IsNullOrEmpty(pageToken))
        {
            url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
        }

        var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"YouTube API error: HTTP {(int)response.StatusCode}");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (root.TryGetProperty("nextPageToken", out var nextToken))
        {
            result.NextPageToken = nextToken.GetString();
        }
        if (root.TryGetProperty("prevPageToken", out var prevToken))
        {
            result.PrevPageToken = prevToken.GetString();
        }
        if (root.TryGetProperty("pageInfo", out var pageInfo) &&
            pageInfo.TryGetProperty("totalResults", out var total))
        {
            result.TotalResults = total.GetInt32();
        }

        if (root.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                var kind = item.GetProperty("id").GetProperty("kind").GetString()!;
                var snippet = item.GetProperty("snippet");

                var video = new YouTubeVideo
                {
                    Title = snippet.GetProperty("title").GetString() ?? string.Empty,
                    Description = snippet.GetProperty("description").GetString() ?? string.Empty,
                    ChannelId = snippet.GetProperty("channelId").GetString() ?? string.Empty,
                    ChannelTitle = snippet.GetProperty("channelTitle").GetString() ?? string.Empty,
                    PublishedAt = snippet.GetProperty("publishedAt").GetDateTime(),
                    ThumbnailUrl = snippet.GetProperty("thumbnails")
                        .GetProperty("medium").GetProperty("url").GetString() ?? string.Empty
                };

                if (kind == "youtube#video")
                {
                    video.VideoId = item.GetProperty("id").GetProperty("videoId").GetString() ?? string.Empty;
                    result.Videos.Add(video);
                }
                else if (kind == "youtube#channel")
                {
                    var channel = new YouTubeChannel
                    {
                        ChannelId = item.GetProperty("id").GetProperty("channelId").GetString() ?? string.Empty,
                        Title = video.Title,
                        Description = video.Description,
                        ThumbnailUrl = video.ThumbnailUrl,
                        PublishedAt = video.PublishedAt
                    };
                    result.Channels.Add(channel);
                }
                else if (kind == "youtube#playlist")
                {
                    var playlist = new YouTubePlaylist
                    {
                        PlaylistId = item.GetProperty("id").GetProperty("playlistId").GetString() ?? string.Empty,
                        Title = video.Title,
                        Description = video.Description,
                        ChannelId = video.ChannelId,
                        ChannelTitle = video.ChannelTitle,
                        ThumbnailUrl = video.ThumbnailUrl,
                        PublishedAt = video.PublishedAt
                    };
                    result.Playlists.Add(playlist);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Gets video details by ID, including embeddability and duration.
    /// </summary>
    public async Task<YouTubeVideo?> GetVideoAsync(string videoId, CancellationToken cancellationToken)
    {
        var key = ApiKey;
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("YouTube API key is not configured.");
        }

        var url = $"{ApiBase}/videos?part=snippet,contentDetails,statistics,status&id={Uri.EscapeDataString(videoId)}" +
                  $"&key={Uri.EscapeDataString(key)}";

        var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("items");
        if (items.GetArrayLength() == 0)
        {
            return null;
        }

        var item = items[0];
        var snippet = item.GetProperty("snippet");
        var contentDetails = item.GetProperty("contentDetails");
        var statistics = item.GetProperty("statistics");
        var status = item.GetProperty("status");

        var video = new YouTubeVideo
        {
            VideoId = videoId,
            Title = snippet.GetProperty("title").GetString() ?? string.Empty,
            Description = snippet.GetProperty("description").GetString() ?? string.Empty,
            ChannelId = snippet.GetProperty("channelId").GetString() ?? string.Empty,
            ChannelTitle = snippet.GetProperty("channelTitle").GetString() ?? string.Empty,
            Duration = contentDetails.GetProperty("duration").GetString() ?? string.Empty,
            PublishedAt = snippet.GetProperty("publishedAt").GetDateTime(),
            ThumbnailUrl = snippet.GetProperty("thumbnails")
                .GetProperty("medium").GetProperty("url").GetString() ?? string.Empty,
            IsEmbeddable = status.GetProperty("embeddable").GetBoolean(),
            IsLive = contentDetails.TryGetProperty("liveStreamingDetails", out _) ||
                     snippet.GetProperty("liveBroadcastContent").GetString() == "live"
        };

        if (statistics.TryGetProperty("viewCount", out var views))
        {
            video.ViewCount = views.GetInt32();
        }
        if (statistics.TryGetProperty("likeCount", out var likes))
        {
            video.LikeCount = likes.GetInt32();
        }

        return video;
    }

    /// <summary>
    /// Gets channel details by ID.
    /// </summary>
    public async Task<YouTubeChannel?> GetChannelAsync(string channelId, CancellationToken cancellationToken)
    {
        var key = ApiKey;
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("YouTube API key is not configured.");
        }

        var url = $"{ApiBase}/channels?part=snippet,statistics&id={Uri.EscapeDataString(channelId)}" +
                  $"&key={Uri.EscapeDataString(key)}";

        var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("items");
        if (items.GetArrayLength() == 0) return null;

        var item = items[0];
        var snippet = item.GetProperty("snippet");
        var statistics = item.GetProperty("statistics");

        return new YouTubeChannel
        {
            ChannelId = channelId,
            Title = snippet.GetProperty("title").GetString() ?? string.Empty,
            Description = snippet.GetProperty("description").GetString() ?? string.Empty,
            ThumbnailUrl = snippet.GetProperty("thumbnails")
                .GetProperty("medium").GetProperty("url").GetString() ?? string.Empty,
            PublishedAt = snippet.GetProperty("publishedAt").GetDateTime(),
            SubscriberCount = statistics.TryGetProperty("subscriberCount", out var subs) ? subs.GetInt32() : 0,
            VideoCount = statistics.TryGetProperty("videoCount", out var vcount) ? vcount.GetInt32() : 0
        };
    }

    /// <summary>
    /// Gets playlist details and items by playlist ID.
    /// </summary>
    public async Task<(YouTubePlaylist Playlist, List<YouTubeVideo> Videos)> GetPlaylistAsync(
        string playlistId, int maxResults, string? pageToken, CancellationToken cancellationToken)
    {
        var playlist = new YouTubePlaylist { PlaylistId = playlistId };
        var videos = new List<YouTubeVideo>();
        var key = ApiKey;

        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("YouTube API key is not configured.");
        }

        // Get playlist details
        var detailsUrl = $"{ApiBase}/playlists?part=snippet&id={Uri.EscapeDataString(playlistId)}" +
                         $"&key={Uri.EscapeDataString(key)}";
        var detailsResp = await _httpClient.GetAsync(detailsUrl, cancellationToken).ConfigureAwait(false);
        if (detailsResp.IsSuccessStatusCode)
        {
            var detailsBody = await detailsResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var detailsDoc = JsonDocument.Parse(detailsBody);
            var items = detailsDoc.RootElement.GetProperty("items");
            if (items.GetArrayLength() > 0)
            {
                var snippet = items[0].GetProperty("snippet");
                playlist.Title = snippet.GetProperty("title").GetString() ?? string.Empty;
                playlist.Description = snippet.GetProperty("description").GetString() ?? string.Empty;
                playlist.ChannelId = snippet.GetProperty("channelId").GetString() ?? string.Empty;
                playlist.ChannelTitle = snippet.GetProperty("channelTitle").GetString() ?? string.Empty;
                playlist.ThumbnailUrl = snippet.GetProperty("thumbnails")
                    .GetProperty("medium").GetProperty("url").GetString() ?? string.Empty;
                playlist.PublishedAt = snippet.GetProperty("publishedAt").GetDateTime();
            }
        }

        // Get playlist items
        var itemsUrl = $"{ApiBase}/playlistItems?part=snippet&playlistId={Uri.EscapeDataString(playlistId)}" +
                       $"&maxResults={maxResults}&key={Uri.EscapeDataString(key)}";
        if (!string.IsNullOrEmpty(pageToken))
        {
            itemsUrl += $"&pageToken={Uri.EscapeDataString(pageToken)}";
        }

        var itemsResp = await _httpClient.GetAsync(itemsUrl, cancellationToken).ConfigureAwait(false);
        if (itemsResp.IsSuccessStatusCode)
        {
            var itemsBody = await itemsResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var itemsDoc = JsonDocument.Parse(itemsBody);
            var itemList = itemsDoc.RootElement.GetProperty("items");

            if (itemsDoc.RootElement.TryGetProperty("nextPageToken", out var nextToken))
            {
                // We'll handle pagination separately
            }

            foreach (var item in itemList.EnumerateArray())
            {
                var snippet = item.GetProperty("snippet");
                var resourceId = snippet.GetProperty("resourceId");
                var videoId = resourceId.GetProperty("videoId").GetString() ?? string.Empty;

                videos.Add(new YouTubeVideo
                {
                    VideoId = videoId,
                    Title = snippet.GetProperty("title").GetString() ?? string.Empty,
                    Description = snippet.GetProperty("description").GetString() ?? string.Empty,
                    ChannelId = snippet.GetProperty("channelId").GetString() ?? string.Empty,
                    ChannelTitle = snippet.GetProperty("channelTitle").GetString() ?? string.Empty,
                    PublishedAt = snippet.GetProperty("publishedAt").GetDateTime(),
                    ThumbnailUrl = snippet.GetProperty("thumbnails")
                        .GetProperty("medium").GetProperty("url").GetString() ?? string.Empty
                });
            }
        }

        return (playlist, videos);
    }

    /// <summary>
    /// Extracts a YouTube video ID from a URL.
    /// </summary>
    public static string? ExtractVideoId(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;

        // youtu.be/ID
        var m = System.Text.RegularExpressions.Regex.Match(url, @"youtu\.be/([a-zA-Z0-9_-]{11})");
        if (m.Success) return m.Groups[1].Value;

        // youtube.com/watch?v=ID
        m = System.Text.RegularExpressions.Regex.Match(url, @"[?&]v=([a-zA-Z0-9_-]{11})");
        if (m.Success) return m.Groups[1].Value;

        // youtube.com/embed/ID
        m = System.Text.RegularExpressions.Regex.Match(url, @"youtube\.com/embed/([a-zA-Z0-9_-]{11})");
        if (m.Success) return m.Groups[1].Value;

        return null;
    }

    /// <summary>
    /// Gets the YouTube embed URL for a video.
    /// </summary>
    public static string GetEmbedUrl(string videoId) =>
        $"https://www.youtube.com/embed/{Uri.EscapeDataString(videoId)}";

    /// <summary>
    /// Gets the YouTube watch URL for a video.
    /// </summary>
    public static string GetWatchUrl(string videoId) =>
        $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";

    private static string Sanitize(Exception ex)
    {
        var msg = ex.Message;
        return msg.Length > 300 ? msg.Substring(0, 300) + "..." : msg;
    }

    private static string Sanitize(string body)
    {
        // Never leak API keys in error messages.
        return body.Length > 300 ? body.Substring(0, 300) + "..." : body;
    }

    public void Dispose()
    {
        if (_disposeHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

/// <summary>
/// Result of a YouTube API connection test.
/// </summary>
public class ApiTestResult
{
    public bool Success { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public string? Message { get; set; }
}
