using System;

namespace Jellyfin.Plugin.TasiaWebDav.Models;

/// <summary>
/// Represents a single item (file or folder) returned by a WebDAV PROPFIND response.
/// </summary>
public class WebDavItem
{
    /// <summary>
    /// Gets or sets the full URL of the resource.
    /// </summary>
    public string Href { get; set; } = string.Empty;

    /// <summary>True when the server listed a resource but denied its properties.</summary>
    public bool Unreadable { get; set; }

    /// <summary>
    /// Gets or sets the display name of the resource.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the resource is a collection (folder).
    /// </summary>
    public bool IsCollection { get; set; }

    /// <summary>
    /// Gets or sets the content length in bytes (for files).
    /// </summary>
    public long? ContentLength { get; set; }

    /// <summary>
    /// Gets or sets the last modified timestamp.
    /// </summary>
    public DateTimeOffset? LastModified { get; set; }

    /// <summary>
    /// Gets or sets the ETag value.
    /// </summary>
    public string? ETag { get; set; }

    /// <summary>
    /// Gets or sets the content type.
    /// </summary>
    public string? ContentType { get; set; }

    /// <summary>
    /// Gets or sets the path of this item relative to the connection's base path.
    /// </summary>
    public string? RelativePath { get; set; }

    /// <summary>
    /// Gets the path of this item relative to the connection's base path.
    /// Empty for the entry that represents the listing's own directory.
    /// </summary>
    public string FullPath => RelativePath ?? string.Empty;
}

/// <summary>
/// Represents a media source for a WebDAV-hosted media file.
/// </summary>
public class WebDavMediaSource
{
    /// <summary>
    /// Gets or sets the unique media source identifier.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets or sets the connection identifier.
    /// </summary>
    public Guid ConnectionId { get; set; }

    /// <summary>
    /// Gets or sets the remote URL of the media file.
    /// </summary>
    public string RemoteUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file size in bytes.
    /// </summary>
    public long? Size { get; set; }

    /// <summary>
    /// Gets or sets the last modified timestamp.
    /// </summary>
    public DateTimeOffset? LastModified { get; set; }

    /// <summary>
    /// Gets or sets the ETag.
    /// </summary>
    public string? ETag { get; set; }

    /// <summary>
    /// Gets or sets the media type (video, audio, subtitle).
    /// </summary>
    public string MediaType { get; set; } = string.Empty;
}

/// <summary>
/// Represents a cached directory listing for a WebDAV connection.
/// </summary>
public class WebDavDirectoryCache
{
    /// <summary>
    /// Gets or sets the connection identifier.
    /// </summary>
    public Guid ConnectionId { get; set; }

    /// <summary>
    /// Gets or sets the remote directory path.
    /// </summary>
    public string RemotePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the items in the directory.
    /// </summary>
    public List<WebDavItem> Items { get; set; } = new();

    /// <summary>
    /// Gets or sets the time the cache entry was created.
    /// </summary>
    public DateTime CachedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the ETag of the directory resource, if available.
    /// </summary>
    public string? DirectoryETag { get; set; }

    /// <summary>
    /// Gets or sets the Last-Modified of the directory resource, if available.
    /// </summary>
    public DateTimeOffset? DirectoryLastModified { get; set; }
}

/// <summary>
/// Media file extensions recognized as playable video/audio content.
/// </summary>
public static class MediaExtensions
{
    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts", ".m2ts"
    };

    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".aac", ".ogg", ".wav", ".wma", ".m4a", ".opus", ".alac"
    };

    private static readonly HashSet<string> Subtitle = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".sub", ".vtt", ".ssa", ".ass", ".ttml"
    };

    private static readonly HashSet<string> Nfo = new(StringComparer.OrdinalIgnoreCase) { ".nfo" };

    private static readonly HashSet<string> Image = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".avif", ".heic", ".heif"
    };

    public static bool IsVideo(string path) => Video.Contains(System.IO.Path.GetExtension(path));
    public static bool IsAudio(string path) => Audio.Contains(System.IO.Path.GetExtension(path));
    public static bool IsSubtitle(string path) => Subtitle.Contains(System.IO.Path.GetExtension(path));
    public static bool IsNfo(string path) => Nfo.Contains(System.IO.Path.GetExtension(path));
    public static bool IsImage(string path) => Image.Contains(System.IO.Path.GetExtension(path));
    public static bool IsMedia(string path) => IsVideo(path) || IsAudio(path);
    public static string MediaType(string path)
    {
        if (IsVideo(path)) return "video";
        if (IsAudio(path)) return "audio";
        if (IsImage(path)) return "photo";
        if (IsSubtitle(path)) return "subtitle";
        return "unknown";
    }
}
