using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Library;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

namespace Jellyfin.Plugin.TasiaGroups;

public sealed record Group(Guid Id, Guid? ParentId, string Name, string Icon, string Color,
    string? Cover, Guid[] Libraries, bool Restricted, Guid[] Users);
public sealed record Layout(Guid Revision, bool Enabled, Group[] Groups);
public sealed record Tile(Guid Id, Guid? ParentId, string Name, string Icon, string Color, string? Cover, Guid[] Libraries);

public static class Tree
{
    public static string? Check(Layout layout)
    {
        if (layout.Groups == null) return "Missing group list.";
        var map = new Dictionary<Guid, Group>();
        var assigned = new HashSet<Guid>();
        foreach (var g in layout.Groups)
        {
            if (g == null || g.Id == Guid.Empty || !map.TryAdd(g.Id, g)) return "Each group needs a unique ID.";
            if (string.IsNullOrWhiteSpace(g.Name) || g.Name.Length > 80 || g.Icon == null || g.Icon.Length > 12 ||
                !Regex.IsMatch(g.Color ?? "", @"\A#[0-9a-fA-F]{6}\z")) return "Check the group name, icon and color.";
            if (g.Libraries == null || g.Users == null || g.Libraries.Any(id => id == Guid.Empty || !assigned.Add(id)))
                return "Each library can belong to only one group.";
            if (g.Cover is { Length: > 0 } cover && (cover.Length > 300000 ||
                !cover.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ||
                !Convert.TryFromBase64String(cover[23..], new byte[cover.Length], out _)))
                return "Choose a smaller JPEG cover.";
        }
        var done = new HashSet<Guid>();
        foreach (var g in layout.Groups)
        {
            var path = new HashSet<Guid>();
            var node = g;
            while (!done.Contains(node.Id))
            {
                if (!path.Add(node.Id)) return "A group cannot contain itself.";
                if (node.ParentId is not Guid parent) break;
                if (!map.TryGetValue(parent, out node!)) return "Missing parent group.";
            }
            done.UnionWith(path);
        }
        return null;
    }

    // Only return groups containing actual views available to this signed-in user.
    // A child's visibility also depends on every ancestor. Never send allowlists.
    public static Tile[] Visible(Layout layout, Guid user, HashSet<Guid> views)
    {
        if (!layout.Enabled) return [];
        var byId = layout.Groups.ToDictionary(g => g.Id);
        var allowed = new Dictionary<Guid, bool>();
        var keep = new HashSet<Guid>();
        foreach (var group in layout.Groups)
        {
            var stack = new Stack<Group>();
            var current = group;
            var show = true;
            while (!allowed.TryGetValue(current.Id, out show))
            {
                stack.Push(current);
                if (current.ParentId is not Guid parent) { show = true; break; }
                current = byId[parent];
            }
            while (stack.TryPop(out var child))
                allowed[child.Id] = show = show && (!child.Restricted || child.Users.Contains(user));
            if (!show || !group.Libraries.Any(views.Contains)) continue;
            current = group;
            while (keep.Add(current.Id) && current.ParentId is Guid p) current = byId[p];
        }
        return layout.Groups.Where(g => keep.Contains(g.Id))
            .Select(g => new Tile(g.Id, g.ParentId, g.Name, g.Icon, g.Color, g.Cover,
                g.Libraries.Where(views.Contains).ToArray())).ToArray();
    }
}

public sealed class GroupStore
{
    private readonly string _file;
    private readonly object _gate = new();
    private Layout _layout;
    public GroupStore(IApplicationPaths paths)
    {
        _file = Path.Combine(paths.PluginConfigurationsPath, "TasiaLibraryGroups.json");
        _layout = File.Exists(_file) ? JsonSerializer.Deserialize<Layout>(File.ReadAllText(_file))!
                                    : new Layout(Guid.Empty, false, []);
        if (_layout == null || Tree.Check(_layout) != null) throw new InvalidDataException("Invalid TasiaLibraryGroups.json.");
    }

    public Layout Read() { lock (_gate) return _layout; }
    public Layout? Save(Layout draft)
    {
        lock (_gate)
        {
            if (_layout.Revision != draft.Revision) return null;
            var updated = draft with { Revision = Guid.NewGuid() };
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(updated));
            File.Move(_file + ".tmp", _file, true);
            return _layout = updated;
        }
    }
}

[ApiController, Route("TasiaGroups"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GroupsController(GroupStore store, IUserManager users, IUserViewManager views, ILibraryManager libraries) : ControllerBase
{
    [HttpGet("home.js"), AllowAnonymous]
    public IActionResult Script() => File(typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.TasiaGroups.Web.home.js")!,
        "application/javascript; charset=utf-8");

    private Guid UserId => User.Identity?.IsAuthenticated == true && Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id)
        ? id : Guid.Empty;

    [HttpGet("layout")]
    public IActionResult GetLayout()
    {
        var id = UserId;
        if (id == Guid.Empty || users.GetUserById(id) is not { } user) return Unauthorized();
        var layout = store.Read();
        if (!layout.Enabled || layout.Groups.Length == 0) return Ok(new { userId = id, groups = Array.Empty<Tile>() });
        var ids = views.GetUserViews(new UserViewQuery { User = user, IncludeExternalContent = false }).Select(v => v.Id).ToHashSet();
        return Ok(new { userId = id, groups = Tree.Visible(layout, id, ids) });
    }

    [HttpGet("admin")]
    public IActionResult Admin()
    {
        if (UserId == Guid.Empty) return Unauthorized();
        if (!User.IsInRole("Administrator")) return Forbid();
        return Ok(new
        {
            layout = store.Read(),
            users = users.GetUsers().Select(u => new { u.Id, name = u.Username }),
            libraries = libraries.GetVirtualFolders(false).Where(v => Guid.TryParse(v.ItemId, out _))
                .Select(v => new { id = Guid.Parse(v.ItemId), v.Name, type = v.CollectionType?.ToString() ?? "mixed" })
        });
    }

    [HttpPost("admin"), RequestSizeLimit(12_000_000)]
    public IActionResult Save([FromBody] Layout draft)
    {
        if (UserId == Guid.Empty) return Unauthorized();
        if (!User.IsInRole("Administrator")) return Forbid();
        if (Tree.Check(draft) is string error) return BadRequest(new { error });
        var saved = store.Save(draft);
        if (saved == null) return Conflict(new { error = "Another editor saved changes. Reload before editing again." });
        return Ok(new { saved.Revision });
    }
}
