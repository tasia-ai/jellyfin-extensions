using Jellyfin.Plugin.TasiaYouTube.Services;
using System.Text.Json;
using Xunit;

namespace TasiaYouTube.Tests;

public class GiftedExpiryTests
{
    private static readonly DateTimeOffset Now=new(2026,12,19,13,49,37,TimeSpan.Zero);

    [Theory]
    [InlineData("2026-12-19 17:04:37 GMT+3")]
    [InlineData("2026-12-19 17:04:37 GMT+03:00")]
    [InlineData("2026-12-19 09:04:37 GMT-5")]
    [InlineData("2026-12-19T14:04:37Z")]
    public void ReadsExpiry(string time)
    {
        var root=JsonSerializer.SerializeToElement(new {results=new {
            streaming=new {videoUrl="https://media.example.org/api/file/key/video"},tokenExpiresAt=time}});
        Assert.Equal(Now.AddMinutes(15),GiftedStream.Parse(root,new Uri("https://media.example.org/")).Expires);
    }

    [Fact]
    public void RelativeLifetimeAndUnknownExpiry()
    {
        var data=JsonSerializer.SerializeToElement(new {tokenExpiresAt="unknown",tokenExpiresInMinutes=15,tokenExpiresInSeconds=850});
        Assert.Equal(Now.AddSeconds(850),GiftedStream.Expiry(data,Now));
        data=JsonSerializer.SerializeToElement(new {tokenExpiresAt="2026-12-19 17:04:37 GMT+3",tokenExpiresInMinutes=15});
        Assert.Equal(Now.AddMinutes(15),GiftedStream.Expiry(data,Now));
        data=JsonSerializer.SerializeToElement(new {tokenExpiresInMinutes=int.MaxValue,tokenExpiresAt="unknown"});
        Assert.Equal(Now,GiftedStream.Expiry(data,Now));
    }
}
