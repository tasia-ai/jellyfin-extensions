using Jellyfin.Plugin.TasiaYouTube.Services;
using Xunit;

namespace TasiaYouTube.Tests;

public sealed class SyncTests:IDisposable
{
    readonly DirectoryInfo dir=Directory.CreateTempSubdirectory();
    readonly LocalChannels store;
    readonly Guid a=Guid.NewGuid(),b=Guid.NewGuid();
    readonly DateTimeOffset now=DateTimeOffset.UtcNow;
    readonly LocalChannels.Channel one=new("UCabcdefghijklmnopqrstuv","One"),two=new("UCabcdefghijklmnopqrstuw","Two");
    public SyncTests()=>store=new(dir.FullName,new HttpClient());
    public void Dispose(){store.Dispose();dir.Delete(true);}
    string Pair()=>store.Exchange(a,store.Pair(a))!;

    [Fact]
    public void SingleUseRotationAndRevocation()
    {
        var code=store.Pair(a);
        Assert.Null(store.Exchange(b,code));
        var key=store.Exchange(a,code)!;
        Assert.Null(store.Exchange(a,code));
        Assert.Null(store.Push(b,key,[one],false,now));
        var next=Pair();
        Assert.Null(store.Push(a,key,[one],false,now));
        Assert.NotNull(store.Push(a,next,[one],false,now));
        store.Update(a,[two]);
        store.Revoke(a);
        Assert.Null(store.Push(a,next,[one],false,now));
        Assert.Equal(two,Assert.Single(store.List(a)));
    }

    [Fact]
    public void SafeMergeAndTwoPassRemoval()
    {
        var key=Pair();
        store.Push(a,key,[one,two],true,now);
        Assert.Throws<ArgumentException>(()=>store.Push(a,key,[],true,now));
        store.Push(a,key,[one],true,now.AddHours(1));
        store.Push(a,key,[one],true,now.AddHours(2));
        Assert.Equal(2,store.List(a).Length);
        store.Push(a,key,[one],false,now.AddHours(12));
        store.Push(a,key,[one],true,now.AddHours(24));
        Assert.Equal(2,store.List(a).Length);
        store.Push(a,key,[one],true,now.AddHours(36));
        Assert.Equal(one,Assert.Single(store.List(a)));
        Assert.Empty(store.List(b));
        using var reloaded=new LocalChannels(dir.FullName,new HttpClient());
        Assert.NotNull(reloaded.Push(a,key,[two],false,now.AddHours(48)));
        Assert.Equal(2,reloaded.List(a).Length);
    }
}
