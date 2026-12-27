using System;
using System.Collections.Generic;
using System.Linq;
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

    private readonly Plugin _plugin;
    private readonly LibraryScanner _libraryScanner;
    private readonly ConnectionManager _connectionManager;
    private readonly StrmLibraryService _strmLibrary;

    public WebDavSyncTask(
        Plugin plugin,
        LibraryScanner libraryScanner,
        ConnectionManager connectionManager,
        StrmLibraryService strmLibrary)
    {
        _plugin = plugin;
        _libraryScanner = libraryScanner;
        _connectionManager = connectionManager;
        _strmLibrary = strmLibrary;
    }

    public string Name => "Tasia WebDAV Sync";

    public string Key => TaskKey;

    public string Description => "Synchronizes enabled WebDAV connections, refreshes directory caches and updates generated libraries.";

    public string Category => "Media Management";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!_plugin.Configuration.BackgroundSyncEnabled)
        {
            progress.Report(100);
            return;
        }

        var enabled = _connectionManager.GetConnections().Where(c => c.IsEnabled).ToList();
        var failures = new List<string>();
        var count = 0;
        foreach (var connection in enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!await _strmLibrary.SyncAsync(connection, _plugin.Configuration.StreamBaseUrl, cancellationToken)
                    .ConfigureAwait(false))
                {
                    failures.Add(connection.Name);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{connection.Name} ({ex.Message})");
            }

            progress.Report(100.0 * ++count / enabled.Count);
        }

        _libraryScanner.ClearExpiredCache();
        if (enabled.Count == 0) progress.Report(100);
        if (failures.Count > 0)
        {
            throw new InvalidOperationException("WebDAV sync failed for " + string.Join(", ", failures)
                + ". Check connection status and Public Jellyfin URL in Tasia WebDAV settings.");
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // Runs periodically so new WebDAV files show up in Jellyfin automatically.
        // The interval can be changed in Dashboard > Scheduled Tasks, and background
        // sync can be turned off in the plugin settings.
        var minutes = Math.Clamp(_plugin.Configuration.BackgroundSyncIntervalMinutes, 15, 24 * 60);
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromMinutes(minutes).Ticks
            }
        };
    }
}
