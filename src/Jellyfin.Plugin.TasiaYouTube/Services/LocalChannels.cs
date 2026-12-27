using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

public sealed partial class LocalChannels : IDisposable
{
    public sealed record Channel(string Id,string Title);
    private readonly string _folder;
    private readonly object _gate=new();
    private readonly HttpClient _http;
    private readonly MemoryCache _cache=new(new MemoryCacheOptions {SizeLimit=500});

    public LocalChannels(Plugin plugin) : this(plugin.DataFolderPath,
        new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        { Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=1024*1024 }) {}

    internal LocalChannels(string folder,HttpClient http)
    {
        _folder=Path.Combine(folder,"local-channels");
        Directory.CreateDirectory(_folder);
        _http=http;
    }

    private string FileFor(Guid user)=>Path.Combine(_folder,user.ToString("N")+".json");
    internal static bool Valid(string? id)=>id!=null && Regex.IsMatch(id,@"\AUC[A-Za-z0-9_-]{22}\z");

    private Channel[] Manual(Guid user)
    {
        lock(_gate)
        {
            var path=FileFor(user);
            return File.Exists(path)?JsonSerializer.Deserialize<Channel[]>(File.ReadAllText(path))??[]:[];
        }
    }

    internal int Update(Guid user, Channel[] entries,string? remove=null)
    {
        if(user==Guid.Empty || entries.Length>2000 || entries.Any(c=>c==null || !Valid(c.Id)
            || c.Title==null || c.Title.Length>180 || c.Title.Any(char.IsControl)))
            throw new ArgumentException("Expected channel IDs and short titles.");
        lock(_gate)
        {
            var channels=Manual(user).ToDictionary(c=>c.Id);
            var before=channels.Count;
            if(remove!=null){channels.Remove(remove); ForgetSynced(user,remove);}
            foreach(var entry in entries)
            {
                if(channels.ContainsKey(entry.Id) && entry.Title==entry.Id)continue;
                channels[entry.Id]=entry with {Title=string.IsNullOrWhiteSpace(entry.Title)?entry.Id:entry.Title.Trim()};
            }
            if(channels.Count>2000)throw new ArgumentException("Limit of 2,000 channels per account.");
            var path=FileFor(user);
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(channels.Values.OrderBy(x=>x.Title)));
            File.Move(path+".tmp",path,true);
            return channels.Count-before;
        }
    }

    internal async Task<Channel?> Resolve(string handle,string key,CancellationToken ct)
    {
        if(!Regex.IsMatch(handle,@"\A@[\p{L}\p{M}\p{N}._-]{1,60}\z"))return null;
        using var request=new HttpRequestMessage(HttpMethod.Get,
            "https://www.googleapis.com/youtube/v3/channels?part=snippet&forHandle="+Uri.EscapeDataString(handle));
        request.Headers.Add("X-Goog-Api-Key",key);
        using var response=await _http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        using var data=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        foreach(var item in data.RootElement.GetProperty("items").EnumerateArray())
        {
            var id=YouTubeService.Text(item,"id");
            if(Valid(id))return new Channel(id,YouTubeService.Text(item.GetProperty("snippet"),"title"));
        }
        return null;
    }

    internal async Task<Accounts.Entry[]> Videos(Guid user,string id,CancellationToken ct)
    {
        if(!Valid(id)||!List(user).Any(x=>x.Id==id))throw new KeyNotFoundException();
        if(_cache.TryGetValue(id,out Accounts.Entry[]? cached))return cached!;
        var xml=await _http.GetStringAsync("https://www.youtube.com/feeds/videos.xml?channel_id="+id,ct);
        var videos=Parse(xml,id);
        _cache.Set(id,videos,new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(10)));
        return videos;
    }

    internal static Accounts.Entry[] Parse(string xml,string expected)
    {
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024});
        var feed=XDocument.Load(reader).Root;
        XNamespace atom="http://www.w3.org/2005/Atom",yt="http://www.youtube.com/xml/schemas/2015";
        var channel=(string?)feed?.Element(yt+"channelId");
        if(feed?.Name!=atom+"feed" || (channel!=expected && "UC"+channel!=expected))throw new InvalidDataException();
        var result=new List<Accounts.Entry>();
        foreach(var entry in feed.Elements(atom+"entry").Take(50))
        {
            var id=(string?)entry.Element(yt+"videoId")??"";
            if(NativeLibrary.ValidId(id))
                result.Add(new(id,(string?)entry.Element(atom+"title")??id,"",(string?)feed.Element(atom+"title")??""));
        }
        return result.ToArray();
    }
    public void Dispose(){_cache.Dispose();_http.Dispose();}
}
