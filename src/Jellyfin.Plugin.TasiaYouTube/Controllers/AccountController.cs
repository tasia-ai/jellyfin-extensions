using Jellyfin.Plugin.TasiaYouTube.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

[ApiController,Route("TasiaYouTube"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class AccountController(Plugin plugin,Accounts accounts) : ControllerBase
{
    private Guid UserId => User.Identity?.IsAuthenticated==true && Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value,out var id)
        && plugin.Configuration.IsEnabled && (plugin.Configuration.AllowedUserIds.Count==0 || plugin.Configuration.AllowedUserIds.Contains(id))
        ? id : Guid.Empty;

    [AllowAnonymous,HttpGet("youtube.js")]
    public IActionResult Script() => File(typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.TasiaYouTube.Web.youtube.js")!,"application/javascript; charset=utf-8");

    [HttpGet("Api/account")]
    public IActionResult Status() => UserId==Guid.Empty ? Unauthorized() :
        Ok(new {configured=accounts.Configured,connected=accounts.Connected(UserId)});

    [HttpPost("Api/account")]
    public IActionResult Begin([FromBody] string redirect)
    {
        if (UserId==Guid.Empty) return Unauthorized();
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
        try { return Ok(await accounts.Library(UserId,section,id,pageToken,HttpContext.RequestAborted)); }
        catch { return StatusCode(502,new {error="Could not load YouTube. Check the connection, Google API quota or reconnect your account."}); }
    }
}
