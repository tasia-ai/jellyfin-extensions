using Jellyfin.Plugin.TasiaYouTube.Services;
using System.Text.Json;
using System.Web;
using Xunit;

namespace TasiaYouTube.Tests;

public class PlaybackTests
{
    [Theory]
    [InlineData("https://www.youtube.com/shorts/abcdefghijk")]
    [InlineData("https://m.youtube.com/live/abcdefghijk?feature=share")]
    [InlineData("https://youtu.be/abcdefghijk?t=23")]
    public void DirectLinks(string url) => Assert.Equal("abcdefghijk",YouTubeService.ExtractVideoId(url));

    [Fact]
    public void InvalidHost() => Assert.Null(YouTubeService.ExtractVideoId("https://example.com/watch?v=abcdefghijk"));

    [Fact]
    public void SparseSearch()
    {
        var result=YouTubeService.ParseSearch("""
        {"nextPageToken":"next","items":[
        {"id":{"kind":"youtube#video","videoId":"abcdefghijk"},"snippet":{"title":"Cats &amp; dogs","thumbnails":{"default":{"url":"thumb"}}}},
        {"id":{"kind":"youtube#channel","channelId":"chan"},"snippet":{"title":"Channel"}},
        {"id":{"kind":"youtube#playlist","playlistId":"list"},"snippet":{}}]}
        """);
        Assert.Equal("next",result.NextPageToken);
        Assert.Equal("Cats & dogs",Assert.Single(result.Videos).Title);
        Assert.Equal("thumb",result.Videos[0].ThumbnailUrl);
        Assert.Equal("chan",Assert.Single(result.Channels).ChannelId);
        Assert.Equal("list",Assert.Single(result.Playlists).PlaylistId);
    }

    [Fact]
    public void LargeStatistics()
    {
        using var doc=JsonDocument.Parse("""{"snippet":{},"statistics":{"viewCount":"9876543210","likeCount":"555"},"status":{"embeddable":false}}""");
        var video=YouTubeService.ParseVideo(doc.RootElement,"abcdefghijk");
        Assert.Equal(9876543210L,video.ViewCount);
        Assert.Equal(555,video.LikeCount);
        Assert.False(video.IsEmbeddable);
    }

    private sealed class Google : HttpMessageHandler
    {
        public int Refreshes;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var path=req.RequestUri!.AbsolutePath;
            string json;
            if(path=="/token"){
                var body=HttpUtility.ParseQueryString(await req.Content!.ReadAsStringAsync(ct));
                if(body["grant_type"]=="refresh_token"){
                    Assert.Equal("refresh-test",body["refresh_token"]);
                    Refreshes++;
                    json="""{"access_token":"renewed","expires_in":3600}""";
                }else{
                    Assert.NotEmpty(body["code_verifier"]!);
                    json="""{"access_token":"initial","refresh_token":"refresh-test","expires_in":1}""";
                }
            }else if(path=="/revoke") json="{}";
            else {
                Assert.Equal("Bearer renewed",req.Headers.Authorization?.ToString());
                json=path switch {
                    "/youtube/v3/subscriptions"=>"""{"items":[{"snippet":{"resourceId":{"channelId":"channelA"}}}]}""",
                    "/youtube/v3/channels"=>"""{"items":[{"contentDetails":{"relatedPlaylists":{"uploads":"uploadsA"}}}]}""",
                    "/youtube/v3/playlistItems"=>"""{"items":[{"snippet":{"resourceId":{"videoId":"abcdefghijk"}}}]}""",
                    "/youtube/v3/videos"=>"""{"items":[{"id":"abcdefghijk","snippet":{"title":"Liked"}}]}""",
                    "/youtube/v3/playlists"=>"""{"items":[{"id":"playlistA","snippet":{}}]}""",
                    _=>throw new InvalidOperationException()
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(json)};
        }
    }

    [Fact]
    public async Task AccountBindingRefreshAndDisconnect()
    {
        var folder=Directory.CreateTempSubdirectory();
        try {
            var google=new Google();
            using var accounts=new Accounts(folder.FullName,()=>"client",()=>"secret",new HttpClient(google));
            var user=Guid.NewGuid();
            var ct=CancellationToken.None;
            var flow=accounts.Start(user,"https://media.example.org/jellyfin/TasiaYouTube/callback");
            var state=HttpUtility.ParseQueryString(new Uri(flow.Url).Query)["state"]!;
            Assert.False(await accounts.Finish(state,"wrong","code",ct));
            Assert.True(await accounts.Finish(state,flow.Browser,"code",ct));
            Assert.False(await accounts.Finish(state,flow.Browser,"code",ct));
            Assert.Null(await accounts.Access(Guid.NewGuid(),ct));
            Assert.DoesNotContain("refresh-test",File.ReadAllText(folder.GetFiles("*.dat",SearchOption.AllDirectories).Single().FullName));
            var calls=await Task.WhenAll(Enumerable.Range(0,5).Select(_=>accounts.Access(user,ct)));
            Assert.All(calls,t=>Assert.Equal("renewed",t));
            Assert.Equal(1,google.Refreshes);
            foreach(var (section,id) in new[]{("subscriptions","channelA"),("channel","abcdefghijk"),("playlists","playlistA"),("playlist","abcdefghijk"),("liked","abcdefghijk")})
                Assert.Contains(id,JsonSerializer.Serialize(await accounts.Library(user,section,"test",null,ct)));
            Assert.True(await accounts.Disconnect(user,ct));
            Assert.False(accounts.Connected(user));
        } finally {folder.Delete(true);}
    }
}
