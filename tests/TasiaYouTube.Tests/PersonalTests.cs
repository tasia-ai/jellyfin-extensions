using Xunit;
using static Jellyfin.Plugin.TasiaYouTube.Services.PersonalLibrary;

namespace TasiaYouTube.Tests;

public class PersonalTests
{
    [Theory]
    [InlineData("NASA",false,null)]
    [InlineData(" yt: NASA ",false,"NASA")]
    [InlineData("YT NASA",false,"NASA")]
    [InlineData("yt:",true,null)]
    [InlineData("NASA",true,"NASA")]
    public void SearchScope(string text,bool scoped,string? expected)
        => Assert.Equal(expected,Query(text,scoped));

    [Fact]
    public void PrivateIdsSeparateAccountsAndFolders()
    {
        var user=Guid.NewGuid();
        var item=new Node("channel","key","title");
        var id=Key(user,item);
        Assert.Equal(id,Key(user,item with {Name="renamed"}));
        Assert.NotEqual(id,Key(Guid.NewGuid(),item));
        Assert.NotEqual(id,Key(user,item with {Kind="playlist"}));
        Assert.NotEqual(id,Key(user,item with {Page="2"}));
    }

    [Fact]
    public void PlayerUsesDirectMp4WithoutProviderUrl()
    {
        var source=Source(Guid.NewGuid());
        Assert.True(source.SupportsDirectPlay);
        Assert.False(source.SupportsTranscoding);
        Assert.False(source.IsRemote);
        Assert.Equal("mp4",source.Container);
        Assert.StartsWith("YouTube/",source.Path);
    }
}
