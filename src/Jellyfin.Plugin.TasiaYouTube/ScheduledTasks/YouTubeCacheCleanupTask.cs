using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.TasiaYouTube.ScheduledTasks;

/// <summary>
/// Scheduled task for cleaning up expired YouTube metadata cache.
/// </summary>
public class YouTubeCacheCleanupTask : IScheduledTask
{
    public const string TaskKey = "TasiaYouTube_CacheCleanup";

    private readonly YouTubeService _youTubeService;
    private readonly YouTubeStorage _storage;

    public YouTubeCacheCleanupTask(YouTubeService youTubeService, YouTubeStorage storage)
    {
        _youTubeService = youTubeService;
        _storage = storage;
    }

    public string Name => "Tasia YouTube Cache Cleanup";

    public string Key => TaskKey;

    public string Description => "Cleans up expired YouTube metadata cache entries.";

    public string Category => "Media Management";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Cache cleanup is handled by expiration timestamps on cache reads.
        // This task runs to perform any additional maintenance.
        progress.Report(0.5);
        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return new[]
        {
            new TaskTriggerInfo
            {
                IntervalTicks = TimeSpan.FromHours(24).Ticks
            }
        };
    }
}
