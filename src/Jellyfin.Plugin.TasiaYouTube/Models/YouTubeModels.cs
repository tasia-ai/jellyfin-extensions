using System;

namespace Jellyfin.Plugin.TasiaYouTube.Models;

/// <summary>
/// Represents a YouTube video.
/// </summary>
public class YouTubeVideo
{
    public string VideoId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelTitle { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public string Duration { get; set; } = string.Empty;
    public DateTime? PublishedAt { get; set; }
    public long ViewCount { get; set; }
    public long LikeCount { get; set; }
    public bool IsEmbeddable { get; set; } = true;
    public bool IsLive { get; set; }
    public string? LiveStreamingDetails { get; set; }
    public string? CategoryId { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Represents a YouTube channel.
/// </summary>
public class YouTubeChannel
{
    public string ChannelId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public int SubscriberCount { get; set; }
    public int VideoCount { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string Country { get; set; } = string.Empty;
}

/// <summary>
/// Represents a YouTube playlist.
/// </summary>
public class YouTubePlaylist
{
    public string PlaylistId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelTitle { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public DateTime? PublishedAt { get; set; }
}

/// <summary>
/// Result of a YouTube search operation.
/// </summary>
public class YouTubeSearchResult
{
    public List<YouTubeVideo> Videos { get; set; } = new();
    public List<YouTubeChannel> Channels { get; set; } = new();
    public List<YouTubePlaylist> Playlists { get; set; } = new();
    public string? NextPageToken { get; set; }
    public string? PrevPageToken { get; set; }
    public int TotalResults { get; set; }
}

/// <summary>
/// Per-user YouTube data.
/// </summary>
public class UserYouTubeData
{
    public string UserId { get; set; } = string.Empty;
    public Dictionary<string,string> FavoriteTitles { get; set; } = new();
    public Dictionary<string,string> VideoTitles { get; set; } = new();
    public List<string> FavoriteVideoIds { get; set; } = new();
    public List<string> BookmarkedVideoIds { get; set; } = new();
    public List<string> SearchHistory { get; set; } = new();
    public List<string> RecentlyOpenedVideoIds { get; set; } = new();
    public List<string> SavedPlaylistIds { get; set; } = new();
    public bool HistoryEnabled { get; set; } = true;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
