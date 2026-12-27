using Jellyfin.Plugin.TasiaYouTube.ScheduledTasks;
using Jellyfin.Plugin.TasiaYouTube.Services;
using Xunit;

namespace TasiaYouTube.Tests;

public class ApiHealthTests
{
    [Fact]
    public void ScheduleSurvivesRestarts()
    {
        var now=DateTimeOffset.UtcNow;
        Assert.True(ApiHealth.Due(null,now));
        var last=new ApiCheck(now,true,"ok");
        Assert.False(ApiHealth.Due(last,now.AddDays(29)));
        Assert.True(ApiHealth.Due(last,now.AddDays(30)));
        Assert.False(ApiHealth.Due(last with {Success=false},now.AddHours(23)));
        Assert.True(ApiHealth.Due(last with {Success=false},now.AddDays(1)));
    }

    private sealed class Google(int status,string json):HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Count++;
            Assert.Equal("/youtube/v3/videos",req.RequestUri!.AbsolutePath);
            Assert.DoesNotContain("private-test-key",req.RequestUri.Query);
            Assert.Equal("private-test-key",req.Headers.GetValues("X-Goog-Api-Key").Single());
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status){Content=new StringContent(json)});
        }
    }

    [Theory]
    [InlineData(200,"{\"items\":[]}",true)]
    [InlineData(200,"<html>",false)]
    [InlineData(403,"private-test-key",false)]
    public async Task ProbeUsesOnlyMetadata(int code,string json,bool ok)
    {
        var handler=new Google(code,json);
        using var http=new HttpClient(handler);
        var result=await YouTubeService.Probe(http,"private-test-key",CancellationToken.None);
        Assert.Equal(1,handler.Count);
        Assert.Equal(ok,result.Success);
        Assert.DoesNotContain("private-test-key",result.ErrorMessage ?? "");
    }
}
