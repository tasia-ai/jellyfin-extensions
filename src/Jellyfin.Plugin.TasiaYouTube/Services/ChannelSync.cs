using System.Security.Cryptography;
using System.Text.Json;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

public sealed partial class LocalChannels
{
    // One browser per Jellyfin profile. A pairing code is single-use and only
    // held in memory. The resulting device secret is never persisted in clear here.
    private readonly Dictionary<Guid,(string Code,DateTimeOffset Until)> _pending=new();
    private sealed record Device(byte[] Hash,Channel[] Channels,string[] Missing,DateTimeOffset? Last);
    internal sealed record SyncStatus(bool Paired,int Channels,DateTimeOffset? LastSync);
    private string DeviceFile(Guid user)=>Path.Combine(_folder,user.ToString("N")+".device.json");
    private Device? DeviceFor(Guid user)
    {
        var file=DeviceFile(user);
        return File.Exists(file)?JsonSerializer.Deserialize<Device>(File.ReadAllText(file)):null;
    }
    private void WriteDevice(Guid user,Device device)
    {
        var file=DeviceFile(user);
        File.WriteAllText(file+".tmp",JsonSerializer.Serialize(device));
        File.Move(file+".tmp",file,true);
    }
    private void ForgetSynced(Guid user,string id)
    {
        var device=DeviceFor(user);
        if(device!=null && device.Channels.Any(x=>x.Id==id))
            WriteDevice(user,device with {Channels=device.Channels.Where(x=>x.Id!=id).ToArray()});
    }
    internal Channel[] List(Guid user)
    {
        lock(_gate)
            return Manual(user).Concat(DeviceFor(user)?.Channels??[]).DistinctBy(x=>x.Id).OrderBy(x=>x.Title).ToArray();
    }
    internal SyncStatus Status(Guid user)
    {
        lock(_gate){
            var d=DeviceFor(user);
            return new(d!=null,d?.Channels.Length??0,d?.Last);
        }
    }
    internal string Pair(Guid user)
    {
        lock(_gate){
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            _pending[user]=(code,DateTimeOffset.UtcNow.AddMinutes(10));
            return code;
        }
    }
    internal string? Exchange(Guid user,string code)
    {
        lock(_gate){
            if(!_pending.TryGetValue(user,out var p)||p.Until<=DateTimeOffset.UtcNow||code!=p.Code)return null;
            _pending.Remove(user);
            var secret=RandomNumberGenerator.GetBytes(32);
            var old=DeviceFor(user);
            WriteDevice(user,new(SHA256.HashData(secret),old?.Channels??[],[],null));
            return Convert.ToHexString(secret);
        }
    }
    internal void Revoke(Guid user)
    {
        lock(_gate){
            _pending.Remove(user);
            File.Delete(DeviceFile(user));
        }
    }
    internal SyncStatus? Push(Guid user,string token,Channel[] rows,bool mirror,DateTimeOffset now)
    {
        if(token.Length!=64||!token.All(Uri.IsHexDigit))return null;
        lock(_gate){
            var d=DeviceFor(user);
            if(d==null||!CryptographicOperations.FixedTimeEquals(d.Hash,SHA256.HashData(Convert.FromHexString(token))))return null;
            if(rows.Length is 0 or >2000 || rows.Any(c=>c==null||!Valid(c.Id)||string.IsNullOrWhiteSpace(c.Title)
                ||c.Title.Length>180||c.Title.Any(char.IsControl)))throw new ArgumentException("Invalid channel list.");
            var incoming=rows.DistinctBy(x=>x.Id).ToDictionary(x=>x.Id);
            // Deletion requires two complete readings separated by at least 6 hours.
            // A partial reading breaks the sequence. Manual imports are never deleted.
            var missing=mirror?d.Channels.Where(x=>!incoming.ContainsKey(x.Id)).Select(x=>x.Id).ToHashSet():new HashSet<string>();
            var confirm=d.Last.HasValue && now-d.Last.Value>=TimeSpan.FromHours(6);
            var previous=d.Missing.ToHashSet();
            foreach(var old in d.Channels)
                if(!(confirm && previous.Contains(old.Id) && missing.Contains(old.Id)))incoming.TryAdd(old.Id,old);
            if(incoming.Count>2000)throw new ArgumentException("Channel limit exceeded.");
            WriteDevice(user,new(d.Hash,incoming.Values.ToArray(),missing.ToArray(),now));
            return new(true,incoming.Count,now);
        }
    }
}
