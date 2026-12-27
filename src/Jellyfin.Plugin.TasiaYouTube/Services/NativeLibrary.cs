using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

public sealed class NativeLibrary(Plugin plugin,IServerApplicationHost host,ILibraryManager libraries)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    private string Root => Path.Combine(plugin.DataFolderPath,"native-videos");
    private string Base => host.GetLocalApiUrl("127.0.0.1","http")+"/TasiaYouTube/native/";
    private string Index(string id) => Path.Combine(plugin.DataFolderPath,"native-index",Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(id))+".txt");
    private string? Shortcut(string id)
    {
        var index=Index(id);
        if (!File.Exists(index)) return null;
        var name=File.ReadAllText(index);
        if (name!=Path.GetFileName(name) || !name.EndsWith(".strm",StringComparison.Ordinal)) return null;
        var file=Path.Combine(Root,name);
        return File.Exists(file) ? file : null;
    }
    internal static bool ValidId(string id) => Regex.IsMatch(id,@"\A[A-Za-z0-9_-]{11}\z");
    internal static string Title(string title,string id)
    {
        var value=Regex.Replace(title,@"[\x00-\x1f<>:""/\\|?*]"," ").Trim(' ','.');
        while(System.Text.Encoding.UTF8.GetByteCount(value)>180)value=value[..^1];
        return "YT - "+(value.Length==0?id:value);
    }

    public bool Permitted(string id,string ticket)
    {
        if (!plugin.Configuration.IsEnabled || !plugin.Configuration.NativePlayback || !ValidId(id)
            || !Regex.IsMatch(ticket,@"\A[A-F0-9]{48}\z")) return false;
        var file=Shortcut(id);
        return file!=null && File.ReadAllText(file).Trim()==Base+id+"/"+ticket+".mp4";
    }

    public async Task<string> Add(string id,string title,CancellationToken ct)
    {
        if (!ValidId(id)) throw new ArgumentException("Invalid video ID.");
        await _gate.WaitAsync(ct);
        try
        {
            var folders=libraries.GetVirtualFolders(false);
            var existing=folders.FirstOrDefault(v=>v.Locations.Contains(Root));
            if (existing==null && folders.Any(v=>string.Equals(v.Name,"YouTube",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Another library already uses the name YouTube. Rename it before creating this one.");
            Directory.CreateDirectory(Root);
            var shortcut=Shortcut(id);
            var changed=shortcut==null || !File.ReadAllText(shortcut).StartsWith(Base+id+"/",StringComparison.Ordinal);
            if(changed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Index(id))!);
                if(shortcut==null)
                {
                    var name=Title(title.Length>200 ? title[..200] : title,id);
                    shortcut=Path.Combine(Root,name+".strm");
                    if(File.Exists(shortcut)) shortcut=Path.Combine(Root,name+" - "+Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(id))+".strm");
                    if(File.Exists(shortcut)) throw new InvalidOperationException("Choose another library title.");
                }
                var ticket=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                File.WriteAllText(shortcut+".tmp",Base+id+"/"+ticket+".mp4");
                File.Move(shortcut+".tmp",shortcut,true);
                File.WriteAllText(Index(id)+".tmp",Path.GetFileName(shortcut));
                File.Move(Index(id)+".tmp",Index(id),true);
            }
            if(existing==null)
            {
                var options=new LibraryOptions { PathInfos=[new MediaPathInfo(Root)],EnablePhotos=false,
                    EnableChapterImageExtraction=false,EnableTrickplayImageExtraction=false };
                await libraries.AddVirtualFolder("YouTube",CollectionTypeOptions.homevideos,options,false);
            }
            if(changed || existing==null) libraries.QueueLibraryScan();
            return existing?.Name ?? "YouTube";
        }
        finally { _gate.Release(); }
    }
}
