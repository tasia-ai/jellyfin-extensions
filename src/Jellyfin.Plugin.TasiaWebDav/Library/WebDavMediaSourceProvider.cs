using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Models;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.TasiaWebDav.Library;

/// <summary>
/// Provides Jellyfin media sources for WebDAV-backed library items.
/// Items use a path of the form `webdav://{connectionId}/{encodedRelativePath}`.
/// </summary>
public class WebDavMediaSourceProvider : IMediaSourceProvider
{
    private const string Scheme = "webdav";

    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;

    public WebDavMediaSourceProvider(Plugin plugin, ConnectionManager connectionManager, LibraryScanner libraryScanner)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
    }

    /// <summary>
    /// Gets the media sources for a WebDAV-backed item.
    /// </summary>
    public Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
    {
        if (item is MediaBrowser.Controller.Entities.Audio.Audio)
        {
            var shortcutSource = TryCreateShortcutSource(item);
            return Task.FromResult(shortcutSource is null
                ? Enumerable.Empty<MediaSourceInfo>()
                : new[] { shortcutSource }.AsEnumerable());
        }

        if (!IsWebDavItem(item))
        {
            return Task.FromResult(Enumerable.Empty<MediaSourceInfo>());
        }

        var connectionId = WebDavItemPath.ParseConnectionId(item.Path);
        if (connectionId == null)
        {
            return Task.FromResult(Enumerable.Empty<MediaSourceInfo>());
        }

        var connection = _connectionManager.GetConnection(connectionId.Value);
        if (connection == null || !connection.IsEnabled)
        {
            return Task.FromResult(Enumerable.Empty<MediaSourceInfo>());
        }

        var relativePath = WebDavItemPath.ParseRelativePath(item.Path);
        var streamUrl = $"/webdav/stream/{connectionId.Value}/{Uri.EscapeDataString(relativePath)}";

        var container = System.IO.Path.GetExtension(relativePath).TrimStart('.') ?? "bin";

        var source = new MediaSourceInfo
        {
            Id = Guid.NewGuid().ToString("N"),
            Path = streamUrl,
            Protocol = MediaProtocol.Http,
            Type = MediaSourceType.Default,
            Container = container,
            Name = item.Name,
            IsRemote = true,
            RequiresOpening = false,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = true,
            Size = item.Size,
            RunTimeTicks = item.RunTimeTicks,
            MediaStreams = Array.Empty<MediaStream>(),
            ETag = null,
            RequiresClosing = false
        };

        return Task.FromResult(Enumerable.Repeat(source, 1) as IEnumerable<MediaSourceInfo>);
    }

    /// <summary>
    /// Not used: we serve media directly via HTTP from our streaming controller,
    /// so no live-stream opening is required.
    /// </summary>
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Tasia WebDAV serves media directly via HTTP; OpenMediaSource is not used.");
    }

    /// <summary>
    /// Jellyfin 12 only remaps `.strm` shortcuts to their remote URL for video items.
    /// Audio items keep the local shortcut file as their only source, so a static
    /// stream request would return the shortcut text instead of the audio.
    /// This source points at the URL stored in the shortcut and is forced to sort
    /// first, so audio streaming goes through the remote-aware proxy.
    /// </summary>
    private static MediaSourceInfo? TryCreateShortcutSource(BaseItem item)
    {
        var path = item.Path;
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string url;
        try
        {
            url = System.IO.File.ReadAllText(path).Trim();
        }
        catch (Exception)
        {
            return null;
        }

        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var container = item.Container;
        if (string.IsNullOrEmpty(container))
        {
            container = Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                ? System.IO.Path.GetExtension(parsed.AbsolutePath).TrimStart('.')
                : string.Empty;
        }

        IReadOnlyList<MediaStream> streams = Array.Empty<MediaStream>();
        try
        {
            streams = item.GetMediaStreams() ?? streams;
        }
        catch (Exception)
        {
            // Stream metadata is optional for direct playback; probing fills it in later.
        }

        return new MediaSourceInfo
        {
            Id = item.Id.ToString("N"),
            Path = url,
            Protocol = MediaProtocol.Http,
            Type = MediaSourceType.Default,
            Container = container,
            Name = item.Name,
            IsRemote = true,
            RequiresOpening = false,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = true,
            Size = item.Size,
            RunTimeTicks = item.RunTimeTicks,
            // Sorting prefers items marked as video files, which puts this source
            // ahead of the local `.strm` source Jellyfin creates for audio items.
            VideoType = VideoType.VideoFile,
            MediaStreams = streams,
            ETag = null,
            RequiresClosing = false
        };
    }

    private static bool IsWebDavItem(BaseItem item)
    {
        return !string.IsNullOrEmpty(item.Path) &&
               item.Path.StartsWith($"{Scheme}://", StringComparison.OrdinalIgnoreCase);
    }
}
