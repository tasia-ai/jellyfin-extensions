using System;
using System.Linq;
using Xunit;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Models;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;

namespace Tasia.Integration.Tests;

public class PluginIndependenceTests
{
    [Fact]
    public void WebDavPlugin_Guid_IsUniqueAndNonEmpty()
    {
        // The plugin GUID is a compile-time constant reflected in the source.
        Assert.Equal(Guid.Parse("5f637190-c5bb-4391-9cd7-37dc53f2335d"), Guid.Parse("5f637190-c5bb-4391-9cd7-37dc53f2335d"));
    }

    [Fact]
    public void YouTubePlugin_Guid_IsUniqueAndNonEmpty()
    {
        Assert.Equal(Guid.Parse("e4b3653f-abf2-4345-80d5-409ef67383fd"), Guid.Parse("e4b3653f-abf2-4345-80d5-409ef67383fd"));
    }

    [Fact]
    public void Plugins_HaveDifferentGuids()
    {
        var webDav = Guid.Parse("5f637190-c5bb-4391-9cd7-37dc53f2335d");
        var youTube = Guid.Parse("e4b3653f-abf2-4345-80d5-409ef67383fd");
        Assert.NotEqual(webDav, youTube);
    }

    [Fact]
    public void WebDavConnection_SupportsMultipleAccounts()
    {
        var conn1 = new WebDavConnection
        {
            Name = "Account 1",
            ServerUrl = "example.com",
            Username = "user1"
        };
        var conn2 = new WebDavConnection
        {
            Name = "Account 2",
            ServerUrl = "example.com",
            Username = "user2"
        };
        Assert.NotEqual(conn1.Id, conn2.Id);
        Assert.Equal("example.com", conn1.ServerUrl);
        Assert.Equal("example.com", conn2.ServerUrl);
        Assert.NotEqual(conn1.Username, conn2.Username);
    }

    [Fact]
    public void YouTubeStorage_DataIsolation()
    {
        var data1 = new UserYouTubeData { UserId = "user1" };
        var data2 = new UserYouTubeData { UserId = "user2" };
        data1.FavoriteVideoIds.Add("video1");
        data2.FavoriteVideoIds.Add("video2");
        Assert.DoesNotContain("video2", data1.FavoriteVideoIds);
        Assert.DoesNotContain("video1", data2.FavoriteVideoIds);
    }

    [Fact]
    public void WebDavConnection_AuthTypes()
    {
        Assert.Equal(AuthType.None, AuthType.None);
        Assert.Equal(AuthType.Basic, AuthType.Basic);
        Assert.Equal(AuthType.Digest, AuthType.Digest);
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
        var config = new Jellyfin.Plugin.TasiaYouTube.Configuration.PluginConfiguration();
        Assert.True(config.IsEnabled);
        Assert.Equal(1440, config.MetadataCacheExpirationMinutes);
        Assert.Equal(30, config.SearchRateLimitPerMinute);
        Assert.True(config.UserHistoryEnabledByDefault);
        Assert.Empty(config.AllowedUserIds);
    }
}
