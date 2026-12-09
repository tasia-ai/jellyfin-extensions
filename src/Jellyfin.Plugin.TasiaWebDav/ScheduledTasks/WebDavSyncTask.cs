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

        var connections = _connectionManager.GetConnections();
        var enabled = connections.Where(c => c.IsEnabled).ToList();
        var baseUrl = _plugin.Configuration.StreamBaseUrl;
        var count = 0;

        foreach (var connection in enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                // Refresh the root directory cache for each enabled connection.
                await _libraryScanner.ScanDirectoryAsync(connection, "/", cancellationToken, recursive: false)
                    .ConfigureAwait(false);

                // Regenerate shortcuts for every enabled connection. New remote files
                // then appear in the matching Jellyfin library on the next scan.
                if (!string.IsNullOrWhiteSpace(baseUrl))
                {
                    await _strmLibrary.GenerateAsync(connection, baseUrl, createLibrary: true, cancellationToken)
                        .ConfigureAwait(false);
                }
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
