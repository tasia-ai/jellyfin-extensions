using System;
using System.IO;
using System.Linq;
using Xunit;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Models;
using Jellyfin.Plugin.TasiaYouTube.Services;

namespace TasiaYouTube.Tests;

public class YouTubeUnitTests
{
    [Fact]
    public void ExtractVideoId_YouTubeWatchUrl()
    {
        var id = YouTubeService.ExtractVideoId("https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        Assert.Equal("dQw4w9WgXcQ", id);
    }

    [Fact]
    public void ExtractVideoId_YouTuBeUrl()
    {
        var id = YouTubeService.ExtractVideoId("https://youtu.be/dQw4w9WgXcQ");
        Assert.Equal("dQw4w9WgXcQ", id);
    }

    [Fact]
    public void ExtractVideoId_EmbedUrl()
    {
        var id = YouTubeService.ExtractVideoId("https://www.youtube.com/embed/dQw4w9WgXcQ");
        Assert.Equal("dQw4w9WgXcQ", id);
    }

    [Fact]
    public void ExtractVideoId_UrlWithAdditionalParams()
    {
        var id = YouTubeService.ExtractVideoId("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=42s&ab_channel=RickAstley");
        Assert.Equal("dQw4w9WgXcQ", id);
    }

    [Fact]
    public void ExtractVideoId_InvalidUrl()
    {
        Assert.Null(YouTubeService.ExtractVideoId("https://example.com/not-youtube"));
        Assert.Null(YouTubeService.ExtractVideoId(""));
        Assert.Null(YouTubeService.ExtractVideoId(null!));
    }

    [Fact]
    public void GetEmbedUrl_ReturnsCorrectFormat()
    {
        var url = YouTubeService.GetEmbedUrl("dQw4w9WgXcQ");
        Assert.Equal("https://www.youtube.com/embed/dQw4w9WgXcQ", url);
    }

    [Fact]
    public void GetWatchUrl_ReturnsCorrectFormat()
    {
        var url = YouTubeService.GetWatchUrl("dQw4w9WgXcQ");
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", url);
    }

    [Fact]
    public void CredentialProtector_EncryptDecryptRoundTrip()
    {
        var protector = CredentialProtector.Current;
        var encrypted = protector.Encrypt("youtube-api-key-12345");
        Assert.NotNull(encrypted);
        Assert.NotEqual("youtube-api-key-12345", encrypted);
        var decrypted = protector.Decrypt(encrypted);
        Assert.Equal("youtube-api-key-12345", decrypted);
    }

    [Fact]
    public void CredentialProtector_DifferentKeysProduceDifferentCiphertext()
    {
        var protector1 = CredentialProtector.Current;
        var protector2 = CredentialProtector.Current; // Same instance (singleton)
        var enc1 = protector1.Encrypt("same-plaintext");
        var enc2 = protector2.Encrypt("same-plaintext");
        // Due to random nonce, ciphertexts should differ
        Assert.NotEqual(enc1, enc2);
    }

    [Fact]
    public void UserYouTubeData_Defaults()
    {
        var data = new UserYouTubeData { UserId = "user1" };
        Assert.Equal("user1", data.UserId);
        Assert.Empty(data.FavoriteVideoIds);
        Assert.Empty(data.BookmarkedVideoIds);
        Assert.Empty(data.SearchHistory);
        Assert.Empty(data.RecentlyOpenedVideoIds);
        Assert.Empty(data.SavedPlaylistIds);
        Assert.True(data.HistoryEnabled);
    }

    [Fact]
    public void YouTubeVideo_ModelDefaults()
    {
        var video = new YouTubeVideo
        {
            VideoId = "test123",
            Title = "Test Video",
            ChannelTitle = "Test Channel"
        };
        Assert.Equal("test123", video.VideoId);
        Assert.Equal("Test Video", video.Title);
        Assert.Equal("Test Channel", video.ChannelTitle);
        Assert.Equal(Array.Empty<string>(), video.Tags);
    }

    [Fact]
    public void PluginConfiguration_Defaults()
    {
        var config = new PluginConfiguration();
        Assert.True(config.IsEnabled);
        Assert.Equal(1440, config.MetadataCacheExpirationMinutes);
        Assert.Equal(30, config.SearchRateLimitPerMinute);
        Assert.True(config.UserHistoryEnabledByDefault);
        Assert.Empty(config.AllowedUserIds);
    }
}
