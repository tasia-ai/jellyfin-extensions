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
    private readonly Dictionary<string, Queue<DateTime>> _searches = new();
    public bool CanSearch(string user)
    {
        lock (_searches)
        {
            var now=DateTime.UtcNow;
            if (!_searches.TryGetValue(user,out var times)) _searches[user]=times=new();
            while(times.TryPeek(out var start) && start<=now.AddMinutes(-1)) times.Dequeue();
            if(times.Count>=Math.Max(1,_plugin.Configuration.SearchRateLimitPerMinute)) return false;
            times.Enqueue(now);
            return true;
        }
    }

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

        return await Probe(_httpClient,key,cancellationToken);
    }

    internal static async Task<ApiTestResult> Probe(HttpClient http,string key,CancellationToken cancellationToken)
    {
        var result = new ApiTestResult();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,
                $"{ApiBase}/videos?part=id&id=M7lc1UVf-VE&fields=items(id)");
            request.Headers.Add("X-Goog-Api-Key",key);
            using var response=await http.SendAsync(request,timeout.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (!doc.RootElement.TryGetProperty("items",out var items) || items.ValueKind!=JsonValueKind.Array)
                    throw new JsonException();
                result.Success = true;
                result.Status = "OK";
                result.Message = "YouTube Data API v3 is reachable.";
            }
            else
            {
                result.Success = false;
                result.Status = "Error";
                result.ErrorMessage = $"HTTP {(int)response.StatusCode}. Check the API key, YouTube Data API v3 and quota.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            result.Success = false;
            result.Status = "Error";
            result.ErrorMessage = "Could not reach the YouTube Data API.";
        }

        return result;
    }

    /// <summary>
    /// Searches YouTube for videos, channels, and playlists.
    /// </summary>
    public async Task<YouTubeSearchResult> SearchAsync(
        string query, int maxResults, string? pageToken, CancellationToken cancellationToken, string? bearer = null)
    {
        var key = bearer == null ? ApiKey : null;
        if (string.IsNullOrEmpty(key) && bearer == null)
            throw new InvalidOperationException("Connect YouTube or ask the administrator to configure a YouTube Data API key. You can also paste a video link.");

        var url = $"{ApiBase}/search?part=snippet&type=video,channel,playlist&maxResults={Math.Clamp(maxResults,1,50)}" +
                  $"&q={Uri.EscapeDataString(query)}";
        if (key != null) url += "&key=" + Uri.EscapeDataString(key);
        if (!string.IsNullOrEmpty(pageToken)) url += "&pageToken=" + Uri.EscapeDataString(pageToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (bearer != null) request.Headers.Authorization = new("Bearer", bearer);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"YouTube search failed (HTTP {(int)response.StatusCode}). Check the API key, account permissions and quota.");
        return ParseSearch(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    public static YouTubeSearchResult ParseSearch(string body)
    {
        var result = new YouTubeSearchResult();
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
                if (!item.TryGetProperty("id", out var ids) || !item.TryGetProperty("snippet", out var snippet)) continue;
                var kind = Text(ids,"kind");
                var video = Snippet(snippet);

                if (kind == "youtube#video")
                {
                    video.VideoId = Text(ids,"videoId");
                    result.Videos.Add(video);
                }
                else if (kind == "youtube#channel")
                {
                    var channel = new YouTubeChannel
                    {
                        ChannelId = Text(ids,"channelId"),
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
                        PlaylistId = Text(ids,"playlistId"),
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

        return ParseVideo(items[0], videoId);
    }

    internal static string Text(JsonElement obj,string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name,out var v) ? v.ToString() : "";

    internal static YouTubeVideo Snippet(JsonElement snippet)
    {
        var video = new YouTubeVideo {
            Title = WebUtility.HtmlDecode(Text(snippet,"title")), Description = Text(snippet,"description"),
            ChannelId = Text(snippet,"channelId"), ChannelTitle = Text(snippet,"channelTitle"),
            IsLive = Text(snippet,"liveBroadcastContent") == "live",
            PublishedAt = DateTime.TryParse(Text(snippet,"publishedAt"),out var date) ? date.ToUniversalTime() : null
        };
        if (snippet.TryGetProperty("thumbnails",out var thumbs) && thumbs.ValueKind == JsonValueKind.Object)
            foreach (var size in new[]{"medium","high","default"})
                if (thumbs.TryGetProperty(size,out var img) && Text(img,"url") is {Length:>0} src) { video.ThumbnailUrl=src; break; }
        return video;
    }

    public static YouTubeVideo ParseVideo(JsonElement item,string videoId)
    {
        var video = Snippet(item.GetProperty("snippet"));
        video.VideoId = videoId;
        if (item.TryGetProperty("contentDetails",out var details)) video.Duration=Text(details,"duration");
        if (item.TryGetProperty("status",out var status) && status.TryGetProperty("embeddable",out var flag))
            video.IsEmbeddable=flag.ValueKind==JsonValueKind.True;
        if (item.TryGetProperty("statistics",out var stats))
        {
            if (long.TryParse(Text(stats,"viewCount"),out var views)) video.ViewCount=views;
            if (long.TryParse(Text(stats,"likeCount"),out var likes)) video.LikeCount=likes;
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
            SubscriberCount = statistics.TryGetProperty("subscriberCount", out var subs) ? int.TryParse(subs.ToString(),out var n) ? n : 0 : 0,
            VideoCount = statistics.TryGetProperty("videoCount", out var vcount) ? int.TryParse(vcount.ToString(),out var m) ? m : 0 : 0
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
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "http")) return null;
        var path = uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
        string? id = null;
        if (uri.Host == "youtu.be") id = path.FirstOrDefault();
        else if (uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" or "www.youtube-nocookie.com")
        {
            if (uri.AbsolutePath == "/watch") id = System.Web.HttpUtility.ParseQueryString(uri.Query)["v"];
            else if (path.Length == 2 && path[0] is "shorts" or "live" or "embed") id = path[1];
        }
        return id != null && System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]{11}\z") ? id : null;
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
