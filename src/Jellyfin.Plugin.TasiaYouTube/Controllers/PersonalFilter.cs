using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Node=Jellyfin.Plugin.TasiaYouTube.Services.PersonalLibrary.Node;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

// Reuse the client's own navigation, search, favourite and player controls.
// Unknown IDs and regular searches always stay with Jellyfin.
public sealed class PersonalFilter(Plugin plugin, PersonalLibrary library, IUserManager users,
    GiftedStream streams,YouTubeStorage storage,ILogger<PersonalFilter> log) : IAsyncActionFilter
{
    private static Guid Id(string? value)=>Guid.TryParse(value,out var id)?id:Guid.Empty;
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if(!await Handle(context,next))await next();
    }

    private async Task<bool> Handle(ActionExecutingContext c,ActionExecutionDelegate next)
    {
        var cfg=plugin.Configuration;
        if(!cfg.IsEnabled || !cfg.NativePlayback || !cfg.PersonalLibrary)return false;
        var http=c.HttpContext;
        var request=http.Request;
        var route=c.RouteData.Values;
        var controller=route["controller"]?.ToString();
        if(controller is not ("UserViews" or "Items" or "UserLibrary" or "MediaInfo" or "Videos" or "Image" or "Playstate" or "Library" or "Studios" or "Filter")) return false;
        if(controller=="Image" && HttpMethods.IsGet(request.Method) &&
           request.Path.Value!.Contains("/Images/Primary",StringComparison.OrdinalIgnoreCase) &&
           library.Thumbnail(Id(route["itemId"]?.ToString()),request.Query["tag"].ToString()) is string thumbnail)
        {
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            c.Result=new RedirectResult("https://i.ytimg.com/vi/"+thumbnail+"/mqdefault.jpg");
            return true;
        }
        var owner=Id(http.User.FindFirst("Jellyfin-UserId")?.Value);
        if(owner==Guid.Empty || http.User.Identity?.IsAuthenticated!=true ||
           (cfg.AllowedUserIds.Count!=0&&!cfg.AllowedUserIds.Contains(owner)))return false;
        var args=request.Query;
        var target=Id(route["userId"]?.ToString()??args["userId"].ToString());
        if(target!=Guid.Empty && target!=owner)return false;
        var action=route["action"]?.ToString()??"";
        var view=controller=="UserViews" && action.StartsWith("GetUserViews");
        var list=controller=="Items" && action.StartsWith("GetItems");
        var id=Id(route["itemId"]?.ToString());
        var parent=Id(args["parentId"].ToString());
        var parentNode=parent==Guid.Empty?null:library.Find(owner,parent);
        var text=args["searchTerm"].ToString();
        var term=PersonalLibrary.Query(text,parentNode!=null);
        var search=list && term!=null && (parentNode!=null || (parent==Guid.Empty &&
            (args["mediaTypes"].ToString().Equals("Video",StringComparison.OrdinalIgnoreCase) ||
             args["includeItemTypes"].ToString().Equals("Video",StringComparison.OrdinalIgnoreCase))));
        var ids=list?args["ids"].ToString().Split(',',StringSplitOptions.RemoveEmptyEntries):[];
        var selected=ids.Length==1?library.Find(owner,Id(ids[0])):null;
        if(controller=="Playstate")
        {
            foreach(var value in c.ActionArguments.Values)
            {
                if(value is PlaybackProgressInfo progress)id=progress.ItemId;
                if(value is PlaybackStopInfo stop)id=stop.ItemId;
            }
        }
        var node=id==Guid.Empty?null:library.Find(owner,id);
        if(!view && !search && parentNode==null && selected==null && node==null)return false;
        var user=users.GetUserById(owner);
        if(user==null || !user.HasPermission(PermissionKind.EnableMediaPlayback) || user.MaxParentalRatingScore!=null)return false;
        var uid=owner.ToString("N");
        var ct=http.RequestAborted;
        http.Response.Headers.CacheControl="private, no-store";
        if(parentNode!=null && action is "GetQueryFiltersLegacy" or "GetQueryFilters" or "GetStudios"){
            c.Result=new OkObjectResult(action switch {
                "GetQueryFiltersLegacy" => new QueryFiltersLegacy(),
                "GetQueryFilters" => new QueryFilters(),
                _ => new QueryResult<BaseItemDto>()
            });
            return true;
        }
        if(view){
            var executed=await next();
            if(executed.Result is ObjectResult {Value:QueryResult<BaseItemDto> result}){
                var root=library.Dto(owner,PersonalLibrary.Home);
                if(result.Items.Any(x=>x.Name=="YouTube"))root.Name="Moje YouTube";
                result.Items=[..result.Items,root];
                result.TotalRecordCount++;
            }
            return true;
        }
        if(list && (parentNode!=null || search || selected!=null)){
            var folder=search?new Node("search",term!,term!):parentNode;
            List<Node> rows;
            if(selected!=null)rows=[selected];
            else if(args["filters"].ToString() is "IsResumable" or "IsUnplayed")rows=[];
            else if(folder==null || folder.Kind=="video")rows=[];
            else try {rows=await library.Rows(owner,folder,ct);}
            catch(Exception e) when(!ct.IsCancellationRequested)
            {
                log.LogWarning("YouTube lookup failed ({ErrorType})",e.GetType().Name);
                rows=[new Node("notice","","YouTube niedostępny · sprawdź połączenie z kontem lub limit API")];
            }
            var saved=storage.GetFavorites(uid).ToHashSet();
            var start=int.TryParse(args["startIndex"],out var i)?Math.Max(0,i):0;
            var limit=int.TryParse(args["limit"],out var n)?Math.Max(0,n):rows.Count;
            var result=rows.Skip(start).Take(limit).Select(x=>library.Dto(owner,x,x.Kind=="video"&&saved.Contains(x.Key))).ToArray();
            c.Result=new OkObjectResult(new QueryResult<BaseItemDto>(start,rows.Count,result));
            return true;
        }
        if(parentNode!=null && action.StartsWith("GetLatestMedia")){
            c.Result=new OkObjectResult(Array.Empty<BaseItemDto>());return true;
        }
        if(node==null)return false;
        if(action is "GetThemeMedia" or "GetAncestors" or "GetItemCollections" or "GetIntros" or "GetIntrosLegacy"){
            c.Result=new OkObjectResult(action switch {
                "GetAncestors" => Array.Empty<BaseItemDto>(),
                "GetThemeMedia" => new AllThemeMediaResult(),
                _ => new QueryResult<BaseItemDto>()
            });
            return true;
        }
        var isVideo=node.Kind=="video";
        if(controller=="UserLibrary" && action is "GetItem" or "GetItemLegacy" or "GetItemByUserIdLegacy"){
            c.Result=new OkObjectResult(library.Dto(owner,node,isVideo&&storage.IsFavorite(uid,node.Key)));
            return true;
        }
        if(!isVideo)return false;
        if(controller=="UserLibrary" && action.Contains("FavoriteItem")){
            var add=HttpMethods.IsPost(request.Method);
            if(add)storage.AddFavorite(uid,node.Key,node.Name);
            else if(HttpMethods.IsDelete(request.Method))storage.RemoveFavorite(uid,node.Key);
            else return false;
            c.Result=new OkObjectResult(library.Dto(owner,node,add).UserData);
            return true;
        }
        if(controller=="Image" && HttpMethods.IsGet(request.Method) && request.Path.Value!.Contains("/Images/Primary",StringComparison.OrdinalIgnoreCase)){
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            c.Result=new RedirectResult("https://i.ytimg.com/vi/"+node.Key+"/mqdefault.jpg");
            return true;
        }
        if(controller=="MediaInfo" && action.Contains("PlaybackInfo")){
            c.Result=new OkObjectResult(new PlaybackInfoResponse {
                PlaySessionId=Guid.NewGuid().ToString("N"),MediaSources=[PersonalLibrary.Source(id)]});
            return true;
        }
        if(controller=="Videos" && action.Contains("VideoStream")){
            await NativeController.Relay(http,node.Key,streams,cfg.NativeQuality);
            c.Result=new EmptyResult();return true;
        }
        if(controller=="Playstate" && request.Path.Value!.Contains("/Sessions/Playing",StringComparison.OrdinalIgnoreCase)){
            if(c.ActionArguments.Values.Any(v=>v is PlaybackStartInfo))
                storage.AddRecentlyOpened(uid,node.Key,node.Name);
            c.Result=new NoContentResult();return true;
        }
        return false;
    }
}
