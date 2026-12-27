using Jellyfin.Plugin.TasiaYouTube.Services;
using System.Net;
using System.Text.Json;
using Xunit;

namespace TasiaYouTube.Tests;

public class NativeTests
{
    private static readonly Uri Origin=new("https://media.example.org");
    private static string Link(string url) => JsonSerializer.Serialize(new {results=new {
        streaming=new {videoUrl=url},tokenExpiresAt=DateTimeOffset.UtcNow.AddMinutes(15)}});
    [Theory]
    [InlineData("https://elsewhere.example/api/file/abc/video")]
    [InlineData("https://media.example.org/api/file/abc/audio")]
    [InlineData("http://media.example.org/api/file/abc/video")]
    [InlineData("https://media.example.org/api/file/abc/video?download=true")]
    public void RejectsUnexpectedSource(string url)
    {
        using var doc=JsonDocument.Parse(Link(url));
        Assert.Throws<InvalidDataException>(()=>GiftedStream.Parse(doc.RootElement,Origin));
    }

    private sealed class Provider(bool unavailable):HttpMessageHandler
    {
        public int Resolved;
        public int Opened;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            if(req.RequestUri!.AbsolutePath=="/api/dl")
            {
                Resolved++;
                return Task.FromResult(new HttpResponseMessage(unavailable?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK)
                    {Content=new StringContent(Link("https://media.example.org/api/file/key"+Resolved+"/video"))});
            }
            Assert.Equal("bytes=10-19",req.Headers.Range!.ToString());
            return Task.FromResult(new HttpResponseMessage(++Opened==1?HttpStatusCode.Gone:HttpStatusCode.PartialContent));
        }
    }

    [Fact]
    public async Task RefreshOnceThenReuse()
    {
        var api=new Provider(false);
        using var streams=new GiftedStream(api,Origin);
        for(int i=0;i<2;i++)
        {
            using var result=await streams.Open("abcdefghijk",720,new(10,19),default);
            Assert.Equal(HttpStatusCode.PartialContent,result.StatusCode);
        }
        Assert.Equal(2,api.Resolved);
        Assert.Equal(3,api.Opened);
    }

    [Fact]
    public async Task BackOffAfterOutage()
    {
        var api=new Provider(true);
        using var streams=new GiftedStream(api,Origin);
        for(int i=0;i<2;i++)
            await Assert.ThrowsAsync<HttpRequestException>(()=>streams.Open("abcdefghijk",720,null,default));
        Assert.Equal(1,api.Resolved);
    }
}
