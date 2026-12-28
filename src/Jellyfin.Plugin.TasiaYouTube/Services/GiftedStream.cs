using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

public sealed class GiftedStream : IDisposable
{
    private readonly HttpClient _client;
    private readonly Uri _origin;
    private readonly SemaphoreSlim _lock = new(1,1);
    private DateTimeOffset _retryAt;
    private readonly Dictionary<string, Link> _links = new();
    internal sealed record Link(Uri Url, DateTimeOffset Expires);

    public GiftedStream() : this(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false },
        new Uri(Environment.GetEnvironmentVariable("TASIA_YT_ORIGIN") ?? "https://yt.gifted.co.ke/")) {}

    internal GiftedStream(HttpMessageHandler handler, Uri origin)
    {
        if ((origin.Scheme!="https" && !(origin.IsLoopback && origin.Scheme=="http"))
            || origin.PathAndQuery!="/" || origin.UserInfo!="" || origin.Fragment!="")
            throw new ArgumentException("Expected an HTTPS Gifted API origin.");
        _origin=origin;
        _client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(90)};
    }

    internal static Link Parse(JsonElement root,Uri origin)
    {
        var result=root.GetProperty("results");
        var url=new Uri(result.GetProperty("streaming").GetProperty("videoUrl").GetString()!);
        if (!url.IsAbsoluteUri || url.Scheme!=origin.Scheme || url.Authority!=origin.Authority ||
            url.UserInfo!="" || url.Fragment!="" || !Regex.IsMatch(url.PathAndQuery,@"\A/api/file/[A-Za-z0-9._~-]+/video\z"))
            throw new InvalidDataException("Unexpected Gifted stream location.");
        return new Link(url,Expiry(result,DateTimeOffset.UtcNow));
    }

    internal static DateTimeOffset Expiry(JsonElement result,DateTimeOffset now)
    {
        // Gifted may send a site-local timestamp with GMT+3 instead of ISO 8601.
        // Prefer relative TTLs so a clock difference cannot invalidate a fresh URL.
        foreach(var (name,unit) in new[]{("tokenExpiresInSeconds",1),("tokenExpiresInMinutes",60)})
        {
            if(result.TryGetProperty(name,out var ttl) && ttl.ValueKind==JsonValueKind.Number &&
                ttl.TryGetInt32(out var count) && count>0 && count<=86400/unit)
                return now.AddSeconds(count*unit);
        }
        if(result.TryGetProperty("tokenExpiresAt",out var date) && date.ValueKind==JsonValueKind.String)
        {
            if(date.TryGetDateTimeOffset(out var iso))return iso;
            if(DateTimeOffset.TryParseExact(date.GetString(),
                ["yyyy-MM-dd HH:mm:ss 'GMT'z","yyyy-MM-dd HH:mm:ss 'GMT'zz","yyyy-MM-dd HH:mm:ss 'GMT'zzz"],
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))return local;
        }
        // An unknown expiry should disable caching, not prevent opening a validated URL.
        return now;
    }

    private async Task<Link> Resolve(string id,int quality,Link? expired,CancellationToken ct)
    {
        var key=id+"-"+quality;
        await _lock.WaitAsync(ct);
        try
        {
            foreach(var k in _links.Where(pair=>pair.Value.Expires<=DateTimeOffset.UtcNow.AddSeconds(45)).Select(pair=>pair.Key).ToList())
                _links.Remove(k);
            if (_links.TryGetValue(key,out var link) && link!=expired) return link;
            if (DateTimeOffset.UtcNow<_retryAt) throw new HttpRequestException("Provider temporarily unavailable.",null,HttpStatusCode.ServiceUnavailable);
            var url=new Uri(_origin,"api/dl?quality="+quality+"&url="+Uri.EscapeDataString(YouTubeService.GetWatchUrl(id)));
            using var response=await _client.GetAsync(url,ct);
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
                _retryAt=DateTimeOffset.UtcNow.AddMinutes(2);
            response.EnsureSuccessStatusCode();
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return _links[key]=Parse(json.RootElement,_origin);
        }
        finally { _lock.Release(); }
    }

    internal async Task<HttpResponseMessage> Open(string id,int quality,RangeHeaderValue? range,CancellationToken ct)
    {
        Link? expired=null;
        for (var attempt=0;;attempt++)
        {
            var link=await Resolve(id,quality,expired,ct);
            using var req=new HttpRequestMessage(HttpMethod.Get,link.Url);
            req.Headers.Range=range;
            var response=await _client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            if (response.StatusCode!=HttpStatusCode.Gone || attempt!=0) return response;
            response.Dispose();
            expired=link;
        }
    }

    public void Dispose() { _client.Dispose(); _lock.Dispose(); }
}
