using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.TasiaWebDav.ScheduledTasks;

/// <summary>
/// Scheduled task definition for background WebDAV synchronization.
/// </summary>
public class WebDavSyncTask : IScheduledTask
{
    public const string TaskKey = "TasiaWebDav_Sync";

    private readonly LibraryScanner _libraryScanner;
    private readonly ConnectionManager _connectionManager;

    public WebDavSyncTask(LibraryScanner libraryScanner, ConnectionManager connectionManager)
    {
        _libraryScanner = libraryScanner;
        _connectionManager = connectionManager;
    }

    public string Name => "Tasia WebDAV Sync";

    public string Key => TaskKey;

    public string Description => "Synchronizes enabled WebDAV connections and refreshes directory caches.";

    public string Category => "Media Management";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var connections = _connectionManager.GetConnections();
        var enabled = connections.Where(c => c.IsEnabled).ToList();
        var count = 0;

        foreach (var connection in enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                // Refresh the root directory cache for each enabled connection.
                _libraryScanner.ScanDirectoryAsync(connection, "/", cancellationToken, recursive: false)
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A single connection failure must not abort the whole sync.
            }

            count++;
            progress.Report((double)count / Math.Max(enabled.Count, 1));
        }

        // Clean up expired cache entries.
        _libraryScanner.ClearExpiredCache();

        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // Run every sync interval (configurable), defaulting to every 2 hours.
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(2).Ticks
            }
        };
    }
}
