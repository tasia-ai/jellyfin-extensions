using System.Net;
using System.Net.Http.Headers;
using Jellyfin.Plugin.TasiaYouTube.Security;
using Jellyfin.Plugin.TasiaYouTube.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

[ApiController,Route("TasiaYouTube")]
public sealed class NativeController(Plugin plugin,NativeLibrary library,GiftedStream streams) : ControllerBase
{
    public sealed record Selection(string Url,string Title);

    [HttpPost("Api/native")]
    public async Task<IActionResult> Add([FromBody] Selection selection)
    {
        if (YouTubeAuthorization.GetUserId(HttpContext)==null) return Unauthorized();
        if (!User.IsInRole("Administrator")) return Forbid();
        if (!plugin.Configuration.NativePlayback || !plugin.Configuration.IsEnabled) return BadRequest(new {error="Enable native playback first."});
        var id=YouTubeService.ExtractVideoId(selection.Url);
        if(id==null) return BadRequest(new {error="Paste a YouTube video URL."});
        try { return Ok(new {library=await library.Add(id,selection.Title,HttpContext.RequestAborted)}); }
        catch(InvalidOperationException ex) { return BadRequest(new {error=ex.Message}); }
    }

    [HttpPost("Api/native/test")]
    public async Task<IActionResult> Test([FromBody] Selection selection)
    {
        if (YouTubeAuthorization.GetUserId(HttpContext)==null) return Unauthorized();
        if (!User.IsInRole("Administrator")) return Forbid();
        if (!plugin.Configuration.NativePlayback || !plugin.Configuration.IsEnabled) return BadRequest(new {error="Enable native playback first."});
        var id=YouTubeService.ExtractVideoId(selection.Url);
        if(id==null) return BadRequest(new {error="Paste a YouTube video URL."});
        try
        {
            using var response=await streams.Open(id,plugin.Configuration.NativeQuality,new RangeHeaderValue(0,31),HttpContext.RequestAborted);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentType?.MediaType is not ("video/mp4" or "application/octet-stream"))
                return BadRequest(new {error="The provider did not return MP4 video."});
            var stream=await response.Content.ReadAsStreamAsync(HttpContext.RequestAborted);
            var buffer=new byte[32];
            await stream.ReadExactlyAsync(buffer,HttpContext.RequestAborted);
            if(!System.Text.Encoding.ASCII.GetString(buffer,4,4).Equals("ftyp",StringComparison.Ordinal))
                return BadRequest(new {error="No MP4 header in the provider response."});
            return Ok(new {seek=response.StatusCode==HttpStatusCode.PartialContent});
        }
        catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
        {return StatusCode(503,new {error="Gifted is unavailable or rate limited. Try again after two minutes."});}
        catch(OperationCanceledException) when(!HttpContext.RequestAborted.IsCancellationRequested)
        {return StatusCode(504,new {error="Gifted timed out before it supplied video. Check the provider and try again."});}
        catch(HttpRequestException ex) when(ex.StatusCode!=null)
        {return StatusCode(502,new {error=$"Gifted returned HTTP {(int)ex.StatusCode.Value}. Check availability of this video."});}
        catch(Exception ex) when(ex is InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or UriFormatException)
        {return StatusCode(502,new {error="Gifted did not supply a valid same-server MP4 link."});}
        catch(Exception) {return StatusCode(502,new {error="Cannot open this video with the configured provider."});}
    }

    [AllowAnonymous,HttpGet("native/{id}/{ticket}.mp4"),HttpHead("native/{id}/{ticket}.mp4")]
    public async Task StreamVideo(string id,string ticket)
    {
        var ct=HttpContext.RequestAborted;
        if(!library.Permitted(id,ticket)){Response.StatusCode=404;return;}
        await Relay(HttpContext,id,streams,plugin.Configuration.NativeQuality);
    }

    internal static async Task Relay(HttpContext context,string id,GiftedStream streams,int quality)
    {
        var ct=context.RequestAborted;
        var Request=context.Request;
        var Response=context.Response;
        RangeHeaderValue? range=null;
        var head=HttpMethods.IsHead(Request.Method);
        if(Request.Headers.ContainsKey("Range") && (!RangeHeaderValue.TryParse(Request.Headers.Range.ToString(),out range)
            || range.Unit!="bytes" || range.Ranges.Count!=1)){Response.StatusCode=416;return;}
        try
        {
            using var source=await streams.Open(id,quality,range,ct);
            var h=source.Content.Headers;
            if(source.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                Response.StatusCode=416;
                if(h.ContentRange!=null) Response.Headers.ContentRange=h.ContentRange.ToString();
                return;
            }
            if(source.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent)
                || h.ContentType?.MediaType is not ("video/mp4" or "application/octet-stream"))
            { Response.StatusCode=502;return; }
            Response.StatusCode=(int)source.StatusCode;
            Response.ContentType="video/mp4";
            Response.ContentLength=h.ContentLength;
            Response.Headers.CacheControl="private, no-store";
            if(h.ContentRange!=null) Response.Headers.ContentRange=h.ContentRange.ToString();
            if(source.Headers.AcceptRanges.Contains("bytes") || source.StatusCode==HttpStatusCode.PartialContent)
                Response.Headers.AcceptRanges="bytes";
            if(!head) await source.Content.CopyToAsync(Response.Body,ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(HttpRequestException ex) when(!Response.HasStarted && ex.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
        {
            Response.StatusCode=503;
            Response.Headers.RetryAfter="120";
        }
        catch(Exception)
        {
            if(!Response.HasStarted) {Response.Clear(); Response.StatusCode=502;}
            else context.Abort();
        }
    }
}
