using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Microsoft.AspNetCore.WebUtilities;
using static Jellyfin.Plugin.TasiaYouTube.Services.YouTubeService;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

public sealed class Accounts : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly Func<string?> _client, _secret;
    private readonly Func<Guid,bool> _allowed = _=>true;
    public bool Allowed(Guid user)=>user!=Guid.Empty && _allowed(user);
    public Accounts(Plugin plugin) : this(plugin.DataFolderPath,
        () => Vault.Decrypt(plugin.Configuration.ClientId), () => Vault.Decrypt(plugin.Configuration.ClientSecret),
        new HttpClient {Timeout=TimeSpan.FromSeconds(20)})
    {
        _allowed=id=>plugin.Configuration.IsEnabled && plugin.Configuration.GoogleUsers.Contains(id) &&
            (plugin.Configuration.AllowedUserIds.Count==0 || plugin.Configuration.AllowedUserIds.Contains(id));
    }

    internal Accounts(string folder, Func<string?> client, Func<string?> secret, HttpClient http)
    {
        _folder=folder; _client=client; _secret=secret; _http=http;
    }
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<Guid, Pending> _pending = new();
    private record Pending(string State,string Browser,string Redirect,string Verifier,DateTime Expires);
    private record Token(string Access,string Refresh,DateTime Expires);
    private static CredentialProtector Vault => CredentialProtector.Current;
    private string? Client => _client();
    private string? Secret => _secret();
    public bool Configured => !string.IsNullOrWhiteSpace(Client) && !string.IsNullOrWhiteSpace(Secret);
    private string FileName(Guid user) => Path.Combine(_folder,"accounts",user.ToString("N")+".dat");
    public bool Connected(Guid user) => Allowed(user) && File.Exists(FileName(user));
    private SemaphoreSlim Gate(Guid user) => _locks.GetOrAdd(user,_ => new SemaphoreSlim(1));
    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public (string Url,string Browser) Start(Guid user,string redirect)
    {
        if (!Allowed(user) || !Configured || !Uri.TryCreate(redirect,UriKind.Absolute,out var uri) ||
            !(uri.Scheme=="https" || (uri.Scheme=="http" && uri.IsLoopback)) ||
            !uri.AbsolutePath.EndsWith("/TasiaYouTube/callback",StringComparison.Ordinal) ||
            uri.Query.Length+uri.Fragment.Length+uri.UserInfo.Length!=0)
            throw new InvalidOperationException("Configure Google OAuth and use HTTPS or localhost.");
        var p = new Pending(RandomValue(),RandomValue(),redirect,RandomValue(),DateTime.UtcNow.AddMinutes(10));
        _pending[user]=p;
        var challenge=WebEncoders.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(p.Verifier)));
        var url=QueryHelpers.AddQueryString("https://accounts.google.com/o/oauth2/v2/auth",new Dictionary<string,string?>{
            ["client_id"]=Client,["redirect_uri"]=redirect,["response_type"]="code",["state"]=p.State,
            ["scope"]="https://www.googleapis.com/auth/youtube.readonly",["access_type"]="offline",
            ["prompt"]="consent select_account",["code_challenge"]=challenge,["code_challenge_method"]="S256"
        });
        return (url,p.Browser);
    }

    public async Task<bool> Finish(string state,string? browser,string code,CancellationToken ct)
    {
        var entry=_pending.FirstOrDefault(e=>e.Value.State==state && e.Value.Browser==browser);
        if (entry.Value==null || entry.Value.Expires<DateTime.UtcNow || string.IsNullOrWhiteSpace(code)) return false;
        var gate=Gate(entry.Key);
        await gate.WaitAsync(ct);
        try
        {
            if (!_pending.TryRemove(entry) || !Allowed(entry.Key)) return false;
            await Exchange(entry.Key,new() {["code"]=code,["redirect_uri"]=entry.Value.Redirect,
                ["code_verifier"]=entry.Value.Verifier,["grant_type"]="authorization_code"},ct);
            return true;
        }
        finally { gate.Release(); }
    }

    private async Task<Token> Exchange(Guid user,Dictionary<string,string> data,CancellationToken ct)
    {
        data["client_id"]=Client ?? throw new InvalidOperationException();
        data["client_secret"]=Secret ?? throw new InvalidOperationException();
        using var content=new FormUrlEncodedContent(data);
        using var response=await _http.PostAsync("https://oauth2.googleapis.com/token",content,ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Reconnect your YouTube account.");
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root=doc.RootElement;
        var refresh=Text(root,"refresh_token");
        if (refresh.Length==0) refresh=data.GetValueOrDefault("refresh_token","");
        var token=new Token(Text(root,"access_token"),refresh,DateTime.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32()));
        if (token.Access.Length==0 || refresh.Length==0) throw new InvalidOperationException("Google did not grant offline access.");
        var file=FileName(user);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file+".tmp",Vault.Encrypt(JsonSerializer.Serialize(token)));
        File.Move(file+".tmp",file,true);
        return token;
    }

    private Token Read(Guid user) => JsonSerializer.Deserialize<Token>(
        Vault.Decrypt(File.ReadAllText(FileName(user))) ?? throw new InvalidOperationException("Reconnect YouTube."))!;

    public async Task<string?> Access(Guid user,CancellationToken ct)
    {
        var gate=Gate(user);
        await gate.WaitAsync(ct);
        try
        {
            if (!Connected(user)) return null;
            var token=Read(user);
            if (token.Expires<DateTime.UtcNow.AddMinutes(2))
                token=await Exchange(user,new(){["grant_type"]="refresh_token",["refresh_token"]=token.Refresh},ct);
            return token.Access;
        }
        finally { gate.Release(); }
    }

    public async Task<bool> Disconnect(Guid user,CancellationToken ct)
    {
        var gate=Gate(user);
        await gate.WaitAsync(ct);
        try
        {
            _pending.TryRemove(user,out _);
            if (!File.Exists(FileName(user))) return true;
            try
            {
                var token=Read(user);
                using var content=new FormUrlEncodedContent(new Dictionary<string,string>{{"token",token.Refresh}});
                using var response=await _http.PostAsync("https://oauth2.googleapis.com/revoke",content,ct);
                return response.IsSuccessStatusCode;
            }
            catch { return false; }
            finally { File.Delete(FileName(user)); }
        }
        finally { gate.Release(); }
    }

    public sealed record Entry(string Id,string Title,string ThumbnailUrl,string ChannelTitle);
    public sealed record Page(List<Entry> Items,string NextPageToken,string PrevPageToken);

    public async Task<Page> Library(Guid user,string section,string? id,string? page,CancellationToken ct)
    {
        var token=await Access(user,ct) ?? throw new InvalidOperationException("Connect YouTube first.");
        if (section=="channel" && !string.IsNullOrEmpty(id))
        {
            using var channel=await Fetch("channels?part=contentDetails&id="+Uri.EscapeDataString(id),token,ct);
            id=channel.RootElement.GetProperty("items")[0].GetProperty("contentDetails").GetProperty("relatedPlaylists").GetProperty("uploads").GetString();
            section="playlist";
        }
        var query=section switch {
            "subscriptions"=>"subscriptions?mine=true&order=alphabetical",
            "playlists"=>"playlists?mine=true",
            "liked"=>"videos?myRating=like",
            "playlist" when !string.IsNullOrEmpty(id)=> "playlistItems?playlistId="+Uri.EscapeDataString(id),
            _=>throw new ArgumentException("Invalid section.")
        };
        var url=query+"&part=snippet&maxResults=25";
        if (!string.IsNullOrEmpty(page)) url+="&pageToken="+Uri.EscapeDataString(page);
        using var doc=await Fetch(url,token,ct);
        return ParseLibrary(section,doc.RootElement);
    }

    private async Task<JsonDocument> Fetch(string path,string token,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://www.googleapis.com/youtube/v3/"+path);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        using var response=await _http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public static Page ParseLibrary(string section,JsonElement root)
    {
        var items=new List<Entry>();
        foreach(var item in root.GetProperty("items").EnumerateArray())
        {
            if (!item.TryGetProperty("snippet",out var snippet)) continue;
            var v=Snippet(snippet);
            snippet.TryGetProperty("resourceId",out var resource);
            var id=section switch {
                "subscriptions"=>Text(resource,"channelId"),"playlist"=>Text(resource,"videoId"),_=>Text(item,"id")
            };
            if (id.Length>0) items.Add(new Entry(id,v.Title,v.ThumbnailUrl,v.ChannelTitle));
        }
        return new Page(items,Text(root,"nextPageToken"),Text(root,"prevPageToken"));
    }

    public void Dispose() => _http.Dispose();
}
