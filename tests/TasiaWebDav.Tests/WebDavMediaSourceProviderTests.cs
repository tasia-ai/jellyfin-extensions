using System;
using System.IO;
using System.Linq;
using System.Threading;
using Jellyfin.Plugin.TasiaWebDav.Library;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace TasiaWebDav.Tests;

public class WebDavMediaSourceProviderTests
{
    [Fact]
    public void GetMediaSources_AudioShortcut_ReturnsHttpSourceForTargetUrl()
    {
        var shortcutPath = Path.Combine(Path.GetTempPath(), $"tasia-{Guid.NewGuid():N}.strm");
        const string targetUrl = "http://127.0.0.1:8123/webdav/stream/abc/music/song.mp3?streamToken=t";
        File.WriteAllText(shortcutPath, targetUrl);

        try
        {
            var audio = new MediaBrowser.Controller.Entities.Audio.Audio
            {
                Path = shortcutPath,
                Name = "song",
                Container = "mp3"
            };

            var provider = new WebDavMediaSourceProvider(null!, null!, null!);
            var sources = provider.GetMediaSources(audio, CancellationToken.None).GetAwaiter().GetResult().ToList();

            var source = Assert.Single(sources);
            Assert.Equal(targetUrl, source.Path);
            Assert.Equal(MediaProtocol.Http, source.Protocol);
            Assert.Equal(audio.Id.ToString("N"), source.Id);
            Assert.True(source.SupportsDirectPlay);
            Assert.Equal("mp3", source.Container);
        }
        finally
        {
            File.Delete(shortcutPath);
        }
    }

    [Fact]
    public void GetMediaSources_AudioWithoutShortcut_ReturnsEmpty()
    {
        var audio = new MediaBrowser.Controller.Entities.Audio.Audio
        {
            Path = "/config/data/tasia-webdav-library/abc/music/song.mp3",
            Name = "song"
        };

        var provider = new WebDavMediaSourceProvider(null!, null!, null!);
        var sources = provider.GetMediaSources(audio, CancellationToken.None).GetAwaiter().GetResult().ToList();

        Assert.Empty(sources);
    }
}
