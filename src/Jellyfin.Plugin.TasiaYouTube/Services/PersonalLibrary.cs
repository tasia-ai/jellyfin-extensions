using System.Security.Cryptography;
using System.Text;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

// Only the authenticated owner's requests see these ephemeral Jellyfin items.
// No queries, subscriptions or private shortcuts enter the server-wide index.
public sealed class PersonalLibrary(IServerApplicationHost host,YouTubeStorage storage,
    Accounts accounts,YouTubeService youtube,LocalChannels local) : IDisposable
{
    internal sealed record Node(string Kind,string Key,string Name,string Page="",string Description="");
    private readonly MemoryCache _cache=new(new MemoryCacheOptions {SizeLimit=16000});
    internal static readonly Node Home=new("root","","YouTube");
    private static readonly Node[] Shelves=[
        new("saved","","Moje filmy · ♥"),
        new("local","","Moje kanały"),
        new("subscriptions","","Subskrypcje Google"),
        new("liked","","Polubione na YouTube"),
        new("playlists","","Playlisty"),
        new("recent","","Ostatnio otwierane"),
        new("history","","Wyszukiwania · lupa → yt fraza")
    ];

    internal static Guid Key(Guid user,Node node)
    {
        var bytes=SHA256.HashData(Encoding.UTF8.GetBytes($"{user:N}\0{node.Kind}\0{node.Key}\0{node.Page}"));
        return new Guid(bytes.AsSpan(0,16));
    }

    internal Node? Find(Guid user,Guid id)
    {
        if(id==Key(user,Home))return Home;
        if(_cache.TryGetValue((user,id),out Node? n))return n;
        return Shelves.FirstOrDefault(x=>Key(user,x)==id);
    }

    internal string? Thumbnail(Guid id,string tag)
        => tag.Length==32 && _cache.TryGetValue((id,tag),out string? key)?key:null;

    internal static MediaSourceInfo Source(Guid id) => new(){
        Id=id.ToString("N"),Protocol=MediaProtocol.File,Container="mp4",Path=$"YouTube/{id:N}.mp4",
        IsRemote=false,SupportsDirectPlay=true,SupportsDirectStream=false,SupportsTranscoding=false,
        SupportsProbing=false,VideoType=VideoType.VideoFile
    };

    internal BaseItemDto Dto(Guid user,Node node,bool saved=false)
    {
        var id=Key(user,node);
        _cache.Set((user,id),node,new MemoryCacheEntryOptions().SetSize(1).SetSlidingExpiration(TimeSpan.FromHours(12)));
        var video=node.Kind=="video";
        var root=node.Kind=="root";
        var dto=new BaseItemDto {
            Id=id,ServerId=host.SystemId,Name=node.Name,Overview=node.Description,
            IsFolder=!video,Type=root?BaseItemKind.CollectionFolder:video?BaseItemKind.Video:BaseItemKind.Folder,
            CollectionType=root?CollectionType.homevideos:null,ChildCount=video?null:root?(accounts.Allowed(user)?Shelves.Length:Shelves.Length-3):1,
            ParentId=root?null:Key(user,Home),MediaType=video?MediaType.Video:MediaType.Unknown,
            PlayAccess=PlayAccess.Full,CanDelete=false,CanDownload=false,LocationType=LocationType.FileSystem,
            UserData=new UserItemDataDto {ItemId=id,Key=id.ToString("N"),IsFavorite=saved},
            ImageTags=new(),BackdropImageTags=[],ProviderIds=new(),Genres=[],People=[],Studios=[],Taglines=[]
        };
        if(video){
            dto.ProviderIds["TasiaYouTube"]=node.Key;
            dto.MediaSources=[Source(id)];dto.Container="mp4";dto.MediaSourceCount=1;
            dto.PrimaryImageAspectRatio=16.0/9;
            // Jellyfin clients may load artwork without a session header.
            var tag=_cache.GetOrCreate(("image",id),entry=>{
                entry.SetSize(1).SetSlidingExpiration(TimeSpan.FromHours(12));
                return Guid.NewGuid().ToString("N");
            })!;
            _cache.Set((id,tag),node.Key,new MemoryCacheEntryOptions().SetSize(1).SetSlidingExpiration(TimeSpan.FromHours(12)));
            dto.ImageTags[ImageType.Primary]=tag;
        }
        return dto;
    }

    internal static string? Query(string term,bool scoped)
    {
        var q=term.Trim();
        if(q.StartsWith("yt ",StringComparison.OrdinalIgnoreCase)||q.StartsWith("yt:",StringComparison.OrdinalIgnoreCase))
            q=q[3..].Trim();
        else if(!scoped)return null;
        return q.Length is >0 and <=500?q:null;
    }

    internal async Task<List<Node>> Rows(Guid user,Node folder,CancellationToken ct)
    {
        var owner=user.ToString("N");
        var data=storage.LoadUserData(owner);
        if(folder.Kind=="root")return Shelves.Where(x=>accounts.Allowed(user) || x.Kind is not ("subscriptions" or "liked" or "playlists")).ToList();
        if(folder.Kind=="saved" || folder.Kind=="recent"){
            var ids=folder.Kind=="saved"?data.FavoriteVideoIds:data.RecentlyOpenedVideoIds;
            return ids.Where(NativeLibrary.ValidId).Select(id=>new Node("video",id,
                data.FavoriteTitles.GetValueOrDefault(id)??data.VideoTitles.GetValueOrDefault(id)??id)).ToList();
        }
        if(folder.Kind=="history")return data.SearchHistory.Select(q=>new Node("search",q,q)).ToList();
        var rows=new List<Node>();
        if(folder.Kind=="search"){
            var direct=YouTubeService.ExtractVideoId(folder.Key);
            if(direct!=null)return [new Node("video",direct,direct)];
            var cacheKey=(user,folder.Key,folder.Page);
            if(_cache.TryGetValue(cacheKey,out List<Node>? cached))return cached!;
            await Task.Delay(400,ct);
            if(!youtube.CanSearch(owner))return [new Node("notice","","Limit zapytań · spróbuj za minutę")];
            var bearer=string.IsNullOrEmpty(youtube.ApiKey)?await accounts.Access(user,ct):null;
            if(bearer==null && string.IsNullOrEmpty(youtube.ApiKey))
                return [new Node("notice","","Połącz konto YouTube w Jellyfin Web lub skonfiguruj klucz API")];
            var result=await youtube.SearchAsync(folder.Key,20,folder.Page,ct,bearer);
            rows.AddRange(result.Videos.Where(v=>NativeLibrary.ValidId(v.VideoId))
                .Select(v=>new Node("video",v.VideoId,v.Title,"",v.ChannelTitle)));
            if(!string.IsNullOrEmpty(result.NextPageToken))
                rows.Add(folder with {Page=result.NextPageToken,Name="Więcej wyników →"});
            if(folder.Page.Length==0)storage.AddSearchHistory(owner,folder.Key);
            _cache.Set(cacheKey,rows,new MemoryCacheEntryOptions().SetSize(rows.Count+1).SetAbsoluteExpiration(TimeSpan.FromMinutes(5)));
            return rows;
        }
        if(folder.Kind=="local"){
            var channels=local.List(user);
            if(channels.Length==0)return [new Node("notice","","Dodaj kanały w Jellyfin Web → YouTube → My channels")];
            return channels.Select(c=>new Node("feed",c.Id,c.Title)).ToList();
        }
        if(folder.Kind=="feed"){
            try {
                var entries=await local.Videos(user,folder.Key,ct);
                return entries.Select(v=>new Node("video",v.Id,v.Title,"",v.ChannelTitle)).ToList();
            }
            catch(Exception) when(!ct.IsCancellationRequested){
                return [new Node("notice","","Kanał niedostępny · spróbuj ponownie później")];
            }
        }
        if(folder.Kind=="notice")return [];
        if(!accounts.Connected(user)) return [new Node("notice","","Połącz YouTube na tym koncie w Jellyfin Web")];
        var page=await accounts.Library(user,folder.Kind,folder.Key,folder.Page,ct);
        var kind=folder.Kind switch {"subscriptions"=>"channel","playlists"=>"playlist",_=>"video"};
        rows.AddRange(page.Items.Where(x=>kind!="video" || NativeLibrary.ValidId(x.Id))
            .Select(x=>new Node(kind,x.Id,x.Title,"",x.ChannelTitle)));
        if(page.NextPageToken.Length>0)rows.Add(folder with {Page=page.NextPageToken,Name="Następna strona →"});
        return rows;
    }
    public void Dispose()=>_cache.Dispose();
}
