using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

[ApiController,Route("TasiaYouTube/Api/sync"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class SyncController(Plugin plugin, LocalChannels local, IUserManager users):ControllerBase
{
    private Guid Owner=>User.Identity?.IsAuthenticated==true && Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value,out var id)?id:Guid.Empty;
    private bool Enabled(Guid id)=>id!=Guid.Empty && plugin.Configuration.IsEnabled &&
        (plugin.Configuration.AllowedUserIds.Count==0||plugin.Configuration.AllowedUserIds.Contains(id))
        && users.GetUserById(id)?.HasPermission(PermissionKind.IsDisabled)==false;

    [HttpGet]
    public IActionResult Status()=>Enabled(Owner)?Ok(local.Status(Owner)):Unauthorized();

    [HttpPost]
    public IActionResult Pair()=>Enabled(Owner)?Ok(new {profile=Owner.ToString("N"),code=local.Pair(Owner)}):Unauthorized();

    [HttpDelete]
    public IActionResult Revoke()
    {
        if(Owner==Guid.Empty)return Unauthorized();
        local.Revoke(Owner);
        return NoContent();
    }

    [AllowAnonymous,HttpPost("{profile:guid}/exchange"),RequestSizeLimit(1024)]
    public IActionResult Exchange(Guid profile,[FromBody]string code)
    {
        if(!Enabled(profile))return Unauthorized();
        var key=local.Exchange(profile,code);
        return key==null?Unauthorized():Ok(new {key});
    }

    [AllowAnonymous,HttpPost("{profile:guid}/push"),RequestSizeLimit(1600000)]
    public IActionResult Push(Guid profile,[FromBody]LocalChannels.Channel[] rows,[FromQuery]bool mirror=false)
    {
        var key=Request.Headers["X-Tasia-Channel-Sync"].ToString();
        if(key.Length!=64||!Enabled(profile))return Unauthorized();
        try {
            var result=local.Push(profile,key,rows,mirror,DateTimeOffset.UtcNow);
            return result==null?Unauthorized():Ok(result);
        }
        catch(ArgumentException ex){return BadRequest(new {error=ex.Message});}
    }
}
