using System.Text.Json;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.TasiaYouTube.ScheduledTasks;

public sealed record ApiCheck(DateTimeOffset CheckedAt, bool Success, string Message);

public sealed class ApiHealth(Plugin plugin, YouTubeService service)
{
    private readonly SemaphoreSlim _gate = new(1,1);
    private string PathName => Path.Combine(plugin.DataFolderPath,"api-health.json");

    public ApiCheck? Last()
    {
        try { return File.Exists(PathName) ? JsonSerializer.Deserialize<ApiCheck>(File.ReadAllText(PathName)) : null; }
        catch (JsonException) { return null; }
    }

    internal static bool Due(ApiCheck? last, DateTimeOffset now) =>
        last == null || last.CheckedAt > now || now-last.CheckedAt >= TimeSpan.FromDays(last.Success ? 30 : 1);

    public async Task<ApiTestResult?> Check(bool automatic, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var cfg=plugin.Configuration;
            if (automatic && (!cfg.IsEnabled || !cfg.AutomaticApiCheck || string.IsNullOrWhiteSpace(cfg.ApiKey)
                || !Due(Last(),DateTimeOffset.UtcNow))) return null;
            var result=await service.TestConnectionAsync(ct);
            var status=new ApiCheck(DateTimeOffset.UtcNow,result.Success,
                (result.Success ? result.Message : result.ErrorMessage) ?? "No response");
            File.WriteAllText(PathName+".tmp",JsonSerializer.Serialize(status));
            File.Move(PathName+".tmp",PathName,true);
            return result;
        }
        finally { _gate.Release(); }
    }
}

public sealed class YouTubeApiCheckTask(ApiHealth health) : IScheduledTask
{
    public string Name => "Tasia YouTube API health check";
    public string Description => "Checks locally at startup and daily. Tests the server API key every 30 days, retrying failures after one day.";
    public string Category => "Maintenance";
    public string Key => "TasiaYouTube_ApiHealth";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [
        new() { Type=TaskTriggerInfoType.StartupTrigger },
        new() { Type=TaskTriggerInfoType.DailyTrigger,TimeOfDayTicks=TimeSpan.FromHours(4).Ticks }
    ];
    public async Task ExecuteAsync(IProgress<double> progress,CancellationToken cancellationToken)
    {
        var result=await health.Check(true,cancellationToken);
        if (result is {Success:false}) throw new InvalidOperationException(result.ErrorMessage);
        progress.Report(100);
    }
}
