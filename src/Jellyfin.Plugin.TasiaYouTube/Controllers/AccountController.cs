using Jellyfin.Plugin.TasiaYouTube.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

[ApiController,Route("TasiaYouTube"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class AccountController(Plugin plugin,Accounts accounts,LocalChannels local,YouTubeService youtube) : ControllerBase
{
    private Guid UserId => User.Identity?.IsAuthenticated==true && Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value,out var id)
        && plugin.Configuration.IsEnabled && (plugin.Configuration.AllowedUserIds.Count==0 || plugin.Configuration.AllowedUserIds.Contains(id))
        ? id : Guid.Empty;

    [AllowAnonymous,HttpGet("youtube.js")]
    public IActionResult Script() => File(typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.TasiaYouTube.Web.youtube.js")!,"application/javascript; charset=utf-8");

    [HttpGet("Api/local")]
    public IActionResult Local() => UserId==Guid.Empty?Unauthorized():Ok(local.List(UserId));

    [HttpPost("Api/local"),RequestSizeLimit(1600000)]
    public IActionResult Import([FromBody] LocalChannels.Channel[] channels)
    {
        if(UserId==Guid.Empty)return Unauthorized();
        try {return Ok(new {added=local.Update(UserId,channels)});}
        catch(ArgumentException ex){return BadRequest(new {error=ex.Message});}
    }

    [HttpDelete("Api/local/{id}")]
    public IActionResult Remove(string id)
    {
        if(UserId==Guid.Empty)return Unauthorized();
        if(!LocalChannels.Valid(id))return BadRequest();
        local.Update(UserId,[],id);
        return NoContent();
    }

    [HttpPost("Api/local/resolve")]
    public async Task<IActionResult> Resolve([FromBody] string handle)
    {
        if(UserId==Guid.Empty)return Unauthorized();
        var key=youtube.ApiKey;
        if(string.IsNullOrEmpty(key))return BadRequest(new {error="Handles require a server API key. Use a /channel/UC… link or Takeout CSV instead."});
        if(!youtube.CanSearch(UserId.ToString("N")))return StatusCode(429,new {error="Search limit reached. Try again later."});
        try {
            var channel=await local.Resolve(handle,key,HttpContext.RequestAborted);
            return channel==null?NotFound(new {error="Channel not found."}):Ok(channel);
        }
        catch {return StatusCode(502,new {error="Could not resolve this handle."});}
    }

    [HttpGet("Api/local/{id}")]
    public async Task<IActionResult> Videos(string id)
    {
        if(UserId==Guid.Empty)return Unauthorized();
        try {return Ok(await local.Videos(UserId,id,HttpContext.RequestAborted));}
        catch(KeyNotFoundException){return NotFound();}
        catch {return StatusCode(502,new {error="The public channel feed is unavailable. Try again later."});}
    }

    [HttpGet("Api/account")]
    public IActionResult Status() => UserId==Guid.Empty ? Unauthorized() :
        Ok(new {allowed=accounts.Allowed(UserId),configured=accounts.Configured,connected=accounts.Connected(UserId)});

    [HttpPost("Api/account")]
    public IActionResult Begin([FromBody] string redirect)
    {
        if (UserId==Guid.Empty) return Unauthorized();
        if (!accounts.Allowed(UserId))return Forbid();
        if (!Uri.TryCreate(redirect,UriKind.Absolute,out var dest) ||
            !string.Equals(dest.Authority,Request.Host.Value,StringComparison.OrdinalIgnoreCase))
            return BadRequest(new {error="Check the public Jellyfin host and reverse proxy settings."});
        try
        {
            var flow=accounts.Start(UserId,redirect);
            Response.Cookies.Append("TasiaYouTubeLogin",flow.Browser,new CookieOptions {
                HttpOnly=true,SameSite=SameSiteMode.Lax,Secure=dest.Scheme=="https",Path=dest.AbsolutePath,MaxAge=TimeSpan.FromMinutes(10)});
            return Ok(new {url=flow.Url});
        }
        catch(InvalidOperationException ex) { return BadRequest(new {error=ex.Message}); }
    }

    [AllowAnonymous,HttpGet("callback")]
    public async Task<IActionResult> Callback(string? state,string? code)
    {
        Response.Headers["Referrer-Policy"]="no-referrer";
        try
        {
            if (state!=null && code!=null && await accounts.Finish(state,Request.Cookies["TasiaYouTubeLogin"],code,HttpContext.RequestAborted))
                return Content("YouTube connected. Close this tab and return to Jellyfin.");
        }
        catch { }
        return BadRequest("Could not link YouTube. Start again from Jellyfin and check the Google redirect URI and consent settings.");
    }

    [HttpDelete("Api/account")]
    public async Task<IActionResult> Disconnect()
    {
        if (UserId==Guid.Empty) return Unauthorized();
        return Ok(new {revoked=await accounts.Disconnect(UserId,HttpContext.RequestAborted)});
    }

    [HttpGet("Api/library/{section}")]
    public async Task<IActionResult> Library(string section,string? id,string? pageToken)
    {
        if (UserId==Guid.Empty) return Unauthorized();
        if (!accounts.Allowed(UserId))return Forbid();
        try { return Ok(await accounts.Library(UserId,section,id,pageToken,HttpContext.RequestAborted)); }
        catch { return StatusCode(502,new {error="Could not load YouTube. Check the connection, Google API quota or reconnect your account."}); }
    }
}
