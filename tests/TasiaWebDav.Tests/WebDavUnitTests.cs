using System;
using System.IO;
using System.Linq;
using Xunit;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;
using Jellyfin.Plugin.TasiaWebDav.WebDav;

namespace TasiaWebDav.Tests;

public class WebDavItemTests
{
    [Fact]
    public void MediaExtensions_IdentifiesVideoFiles()
    {
        Assert.True(MediaExtensions.IsVideo("movie.mp4"));
        Assert.True(MediaExtensions.IsVideo("film.MKV"));
        Assert.False(MediaExtensions.IsVideo("document.pdf"));
        Assert.False(MediaExtensions.IsVideo("image.jpg"));
    }

    [Fact]
    public void MediaExtensions_IdentifiesAudioFiles()
    {
        Assert.True(MediaExtensions.IsAudio("song.mp3"));
        Assert.True(MediaExtensions.IsAudio("track.FLAC"));
        Assert.False(MediaExtensions.IsAudio("video.mp4"));
    }

    [Fact]
    public void MediaExtensions_IdentifiesSubtitleFiles()
    {
        Assert.True(MediaExtensions.IsSubtitle("movie.srt"));
        Assert.True(MediaExtensions.IsSubtitle("movie.VTT"));
        Assert.False(MediaExtensions.IsSubtitle("video.mp4"));
    }

    [Fact]
    public void WebDavClient_BuildsUrlCorrectly()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true,
            RemotePath = "/media"
        };

        var client = new WebDavClient(conn);
        var url = client.BuildUrl("movies/test.mp4");
        Assert.Equal("https://example.com/media/movies/test.mp4", url);
    }

    [Fact]
    public void WebDavClient_RejectsPathTraversal()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true,
            RemotePath = "/media"
        };

        var client = new WebDavClient(conn);
        Assert.Throws<InvalidOperationException>(() => client.BuildUrl("../../etc/passwd"));
    }

    [Fact]
    public void WebDavClient_HandlesUnicodeFilenames()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true,
            RemotePath = "/media"
        };

        var client = new WebDavClient(conn);
        var url = client.BuildUrl("filmy/název_s_diacritiką.mp4");
        Assert.Contains("%C4%85", url); // URL-encoded Polish character
    }

    [Fact]
    public void CredentialProtector_EncryptDecryptRoundTrip()
    {
        var protector = CredentialProtector.Current;
        var encrypted = protector.Encrypt("super-secret-password");
        Assert.NotNull(encrypted);
        Assert.NotEqual("super-secret-password", encrypted);
        var decrypted = protector.Decrypt(encrypted);
        Assert.Equal("super-secret-password", decrypted);
    }

    [Fact]
    public void CredentialProtector_ReturnsNullForNull()
    {
        var protector = CredentialProtector.Current;
        Assert.Null(protector.Encrypt(null));
        Assert.Null(protector.Decrypt(null));
    }

    [Fact]
    public void WebDavConnection_EffectiveUrl_DefaultPorts()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true
        };
        Assert.Equal("https://example.com", conn.EffectiveUrl);

        conn.UseHttps = false;
        conn.Port = 80;
        Assert.Equal("http://example.com", conn.EffectiveUrl);

        conn.Port = 8080;
        Assert.Equal("http://example.com:8080", conn.EffectiveUrl);
    }

    [Fact]
    public void WebDavItem_MediaTypeDetection()
    {
        var video = new WebDavItem { Name = "movie.mkv" };
        Assert.Equal("video", MediaExtensions.MediaType(video.Name));

        var audio = new WebDavItem { Name = "song.mp3" };
        Assert.Equal("audio", MediaExtensions.MediaType(audio.Name));

        var subtitle = new WebDavItem { Name = "sub.srt" };
        Assert.Equal("subtitle", MediaExtensions.MediaType(subtitle.Name));

        var unknown = new WebDavItem { Name = "readme.txt" };
        Assert.Equal("unknown", MediaExtensions.MediaType(unknown.Name));
    }
}
