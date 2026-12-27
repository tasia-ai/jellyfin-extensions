using Xunit;
using Jellyfin.Plugin.TasiaYouTube.Services;
using System.Net;
using System.Xml;

namespace TasiaYouTube.Tests;

public class LocalTests
{
    const string Id="UCabcdefghijklmnopqrstuv";
    static string Feed(string id)=>$"""
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:yt="http://www.youtube.com/xml/schemas/2015">
        <yt:channelId>{id}</yt:channelId><title>Channel</title>
        <entry><yt:videoId>abcd1234ABC</yt:videoId><title>New</title></entry>
        <entry><yt:videoId>bad</yt:videoId></entry></feed>
        """;

    [Fact]
    public void ParsePublicFeed()
    {
        Assert.Equal("New",Assert.Single(LocalChannels.Parse(Feed(Id),Id)).Title);
        Assert.Single(LocalChannels.Parse(Feed(Id[2..]),Id));
        Assert.Throws<InvalidDataException>(()=>LocalChannels.Parse(Feed("different"),Id));
        Assert.Throws<XmlException>(()=>LocalChannels.Parse("<!DOCTYPE feed>"+Feed(Id),Id));
    }

    sealed class Handler:HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Count++;
            Assert.Equal("https://www.youtube.com/feeds/videos.xml?channel_id="+Id,req.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Feed(Id))});
        }
    }

    [Fact]
    public async Task PrivateListsPersistAndCheckMembershipBeforeCache()
    {
        var temp=Directory.CreateTempSubdirectory();
        try {
            var handler=new Handler();
            var a=Guid.NewGuid();var b=Guid.NewGuid();
            using(var first=new LocalChannels(temp.FullName,new HttpClient())){
                Assert.Throws<ArgumentException>(()=>first.Update(a,[new(Id,"abc"),new("../bad","x")]));
                Assert.Empty(first.List(a));
                Assert.Equal(1,first.Update(a,[new(Id,"Channel"),new(Id,"Channel")]));
            }
            using var store=new LocalChannels(temp.FullName,new HttpClient(handler));
            Assert.Empty(store.List(b));
            Assert.Equal("Channel",Assert.Single(store.List(a)).Title);
            Assert.Single(await store.Videos(a,Id,default));
            Assert.Single(await store.Videos(a,Id,default));
            Assert.Equal(1,handler.Count);
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Videos(b,Id,default));
            store.Update(a,[],Id);
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Videos(a,Id,default));
        } finally {temp.Delete(true);}
    }
}
