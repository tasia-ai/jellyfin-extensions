using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TasiaWebDav.Services;

/// <summary>
/// Materializes WebDAV media as local .strm shortcuts so Jellyfin's regular
/// library scanner can index it. Jellyfin 12 has no plugin library-source API,
/// so .strm shortcuts are the supported way to expose remote media.
/// Top-level remote folders (movies, tv, music, ...) become separate Jellyfin
/// libraries with the matching collection type.
/// </summary>
public sealed class StrmLibraryService
{
    /// <summary>
    /// Name of the folder (inside the Jellyfin data directory) that holds generated shortcuts.
    /// </summary>
    public const string LibraryFolderName = "tasia-webdav-library";

    private const string ManifestFileName = "_tasia-manifest.json";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };

    private readonly ConcurrentDictionary<Guid, StrmJobState> _jobs = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<StrmLibraryService> _logger;

    public StrmLibraryService(
        Plugin plugin,
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner,
        IApplicationPaths applicationPaths,
        ILibraryManager libraryManager,
        ILogger<StrmLibraryService> logger)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
        _applicationPaths = applicationPaths;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Gets the root folder holding all generated shortcut trees.
    /// </summary>
    public string LibraryRoot => Path.Combine(_applicationPaths.DataPath, LibraryFolderName);

    /// <summary>
    /// Gets the folder for one connection: the configured library folder when set,
    /// otherwise the automatic folder under <see cref="LibraryRoot"/>.
    /// </summary>
    public string GetConnectionFolder(Guid connectionId)
    {
        var connection = _connectionManager.GetConnection(connectionId);
        return connection == null
            ? GetDefaultConnectionFolder(connectionId)
            : GetConnectionFolder(connection);
    }

    /// <summary>
    /// Gets the folder for one connection: the configured library folder when set,
    /// otherwise the automatic folder under <see cref="LibraryRoot"/>.
    /// </summary>
    public string GetConnectionFolder(WebDavConnection connection)
    {
        var custom = NormalizeConfiguredFolder(connection.LibraryFolder);
        return custom ?? GetDefaultConnectionFolder(connection.Id);
    }

    /// <summary>
    /// Gets the automatic folder for one connection under <see cref="LibraryRoot"/>.
    /// </summary>
    public string GetDefaultConnectionFolder(Guid connectionId) => Path.Combine(LibraryRoot, connectionId.ToString("N"));

    private static string? NormalizeConfiguredFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        return Path.GetFullPath(folder.Trim());
    }

    /// <summary>
    /// Returns the configured stream token, creating and saving one if needed.
    /// </summary>
    public string EnsureStreamToken()
    {
        var token = _plugin.Configuration.StreamToken;
        if (!string.IsNullOrEmpty(token))
        {
            return token;
        }

        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _plugin.Configuration.StreamToken = token;
        _plugin.SaveConfiguration();
        return token;
    }

    /// <summary>
    /// Compares a supplied token with the configured stream token in constant time.
    /// </summary>
    public bool IsValidStreamToken(string? supplied)
    {
        var expected = _plugin.Configuration.StreamToken;
        if (string.IsNullOrEmpty(supplied) || string.IsNullOrEmpty(expected))
        {
            return false;
        }

        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    /// <summary>
    /// Starts a background job that scans the connection, writes .strm shortcuts
    /// and (optionally) creates or updates the Jellyfin libraries.
    /// </summary>
    public bool StartJob(WebDavConnection connection, string baseUrl, bool createLibrary, bool forceScan = true)
    {
        var state = TryBeginJob(connection);
        if (state == null) return false;

        _ = Task.Run(() => RunJobAsync(connection, baseUrl, createLibrary, state, CancellationToken.None, forceScan));
        return true;
    }

    internal async Task<bool> SyncAsync(WebDavConnection connection, string? baseUrl, CancellationToken token)
    {
        // An active manual build already performs a fresh recursive scan.
        var state = TryBeginJob(connection);
        if (state == null) return true;
        return await RunJobAsync(connection, baseUrl, true, state, token).ConfigureAwait(false);
    }

    private StrmJobState? TryBeginJob(WebDavConnection connection)
    {
        lock (_jobs)
        {
            _jobs.TryGetValue(connection.Id, out var previous);
            if (previous?.Running == true) return null;
            return _jobs[connection.Id] = new StrmJobState
            {
                ConnectionId = connection.Id,
                ConnectionName = connection.Name,
                Running = true,
                Phase = "scanning",
                StartedAtUtc = DateTime.UtcNow,
                LastSuccessUtc = previous?.LastSuccessUtc,
                FolderPath = GetConnectionFolder(connection.Id)
            };
        }
    }

    private async Task<bool> RunJobAsync(WebDavConnection connection, string? baseUrl,
        bool createLibrary, StrmJobState state, CancellationToken token, bool forceScan = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                throw new InvalidOperationException("Set Public Jellyfin URL in Tasia WebDAV settings or use Add to Jellyfin once.");
            }

            var result = await GenerateAsync(connection, baseUrl, createLibrary, token, state, applyCache: false, forceScan: forceScan)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Failed > 0) state.ErrorMessage ??= $"{result.Failed} file(s) failed. Check the Jellyfin log.";
            return state.ErrorMessage == null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            state.ErrorMessage = "Sync cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Library build failed for WebDAV connection {Connection}", connection.Name);
            state.ErrorMessage ??= ex.Message;
            return false;
        }
        finally
        {
            lock (_jobs)
            {
                state.CompletedAtUtc = DateTime.UtcNow;
                if (state.ErrorMessage == null) state.LastSuccessUtc = state.CompletedAtUtc;
                state.Phase = state.ErrorMessage == null ? "done" : "error";
                state.Running = false;
                if (state.ErrorMessage == null) SaveSummary(state);
            }
        }
    }

    // One small snapshot per connection. Never enumerate media to render the dashboard.
    internal sealed record Summary(string Folder, DateTime? LastSuccessUtc, int Shortcuts, int Photos, int Directories);
    private readonly ConcurrentDictionary<Guid, Summary> _summaries = new();
    private string SummaryPath(Guid id) => Path.Combine(_applicationPaths.DataPath, $"tasia-webdav-{id:N}.json");

    private void SaveSummary(StrmJobState state)
    {
        var summary = new Summary(state.FolderPath, state.LastSuccessUtc, state.ShortcutsWritten,
            state.PhotosWritten, state.DirectoriesScanned);
        _summaries[state.ConnectionId] = summary;
        var path = SummaryPath(state.ConnectionId);
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(summary));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to persist WebDAV sync totals");
        }
    }

    internal Summary? GetSummary(Guid id)
    {
        if (!_summaries.TryGetValue(id, out var summary))
        {
            var path = SummaryPath(id);
            if (!File.Exists(path)) return null;
            try
            {
                summary = JsonSerializer.Deserialize<Summary>(File.ReadAllText(path));
                if (summary == null) return null;
                summary = _summaries.GetOrAdd(id, summary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
        return PathsEqual(summary.Folder, GetConnectionFolder(id)) ? summary : null;
    }

    internal void ForgetSummary(Guid id)
    {
        _summaries.TryRemove(id, out _);
        _jobs.TryRemove(id, out _);
        try { File.Delete(SummaryPath(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to clear WebDAV sync totals");
        }
    }

    internal object GetLibraryPaths(Guid id)
    {
        var folder = GetConnectionFolder(id);
        var libraries = _libraryManager.GetVirtualFolders(false)
            .SelectMany(v => v.Locations.Where(l => IsInsideFolder(Path.GetFullPath(l), folder))
                .Select(l => new { v.Name, folder = l })).ToList();
        return new { folder, libraries };
    }

    /// <summary>
    /// Returns the last known state of the background job for a connection.
    /// </summary>
    public StrmJobState GetJob(Guid connectionId)
    {
        if (_jobs.TryGetValue(connectionId, out var state))
        {
            return state;
        }

        var folder = GetConnectionFolder(connectionId);
        return new StrmJobState
        {
            ConnectionId = connectionId,
            Running = false,
            Phase = Directory.Exists(folder) ? "done" : "idle",
            FolderPath = folder
        };
    }

    /// <summary>
    /// Scans a connection, writes .strm shortcuts grouped by top-level remote folder
    /// and creates one Jellyfin library per group with a matching collection type.
    /// </summary>
    public async Task<StrmGenerationResult> GenerateAsync(
        WebDavConnection connection,
        string baseUrl,
        bool createLibrary,
        CancellationToken cancellationToken,
        StrmJobState? job = null,
        bool applyCache = true, bool forceScan = false)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("A base URL is required to build playback links.", nameof(baseUrl));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connectionFolder = GetConnectionFolder(connection.Id);
            Directory.CreateDirectory(connectionFolder);

            if (!string.Equals(baseUrl, _plugin.Configuration.StreamBaseUrl, StringComparison.Ordinal))
            {
                _plugin.Configuration.StreamBaseUrl = baseUrl;
                _plugin.SaveConfiguration();
            }

            var token = EnsureStreamToken();
            var normalizedBaseUrl = baseUrl.TrimEnd('/');
            var written = new Dictionary<string, string>(StringComparer.Ordinal);
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var failed = 0;
            var progressIndex = 0;
            var shortcutCount = 0;
            var photoCount = 0;
            var photoSkipped = 0;
            var downloadPhotos = _plugin.Configuration.DownloadPhotos;
            var photoLimitBytes = _plugin.Configuration.PhotoDownloadLimitMb > 0
                ? (long)_plugin.Configuration.PhotoDownloadLimitMb * 1024 * 1024
                : 0;
            long? mirroredBytes = null;
            var effectiveCreateLibrary = createLibrary && _plugin.Configuration.CreateLibrariesAutomatically;

            if (job != null)
            {
                job.Phase = "scanning";
                job.FolderPath = connectionFolder;
            }

            void TrackFile(string group, string localPath)
            {
                if (!groups.TryGetValue(group, out var list))
                {
                    list = new List<string>();
                    groups[group] = list;
                }

                list.Add(localPath);
            }

            void UpdateJobStats()
            {
                if (job == null)
                {
                    return;
                }

                job.ShortcutsWritten = shortcutCount;
                job.PhotosWritten = photoCount;
                job.PhotosSkipped = photoSkipped;

            }

            void WriteShortcut(DiscoveredMediaFile media)
            {
                try
                {
                    var target = ResolveTarget(connection, connectionFolder, media.RemotePath, shortcut: true);
                    if (!target.Ok)
                    {
                        failed++;
                        return;
                    }

                    var playUrl = string.Concat(
                        normalizedBaseUrl,
                        "/webdav/stream/",
                        connection.Id.ToString("N"),
                        "/",
                        EncodeRelativePath(media.RemotePath.TrimStart('/')),
                        "?streamToken=",
                        Uri.EscapeDataString(token));

                    var directory = Path.GetDirectoryName(target.LocalPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    var key = target.LocalPath;
                    if (File.Exists(key) &&
                        string.Equals(File.ReadAllText(key).Trim(), playUrl, StringComparison.Ordinal))
                    {
                        written[key] = "unchanged";
                    }
                    else
                    {
                        File.WriteAllText(key, playUrl + Environment.NewLine);
                        written[key] = "changed";
                    }

                    shortcutCount++;
                    TrackFile(target.Group, key);
                    UpdateJobStats();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    _logger.LogWarning(ex, "Could not write .strm shortcut for {Path}", media.RemotePath);
                }
            }

            // Jellyfin cannot play image files through .strm shortcuts, so photos in
            // photo libraries are mirrored to local files and served like normal pictures.
            async Task MirrorPhotoAsync(DiscoveredMediaFile photo)
            {
                var target = ResolveTarget(connection, connectionFolder, photo.RemotePath, shortcut: false);
                if (!target.Ok)
                {
                    failed++;
                    return;
                }

                if (!IsPhotoTarget(connection, target.Group))
                {
                    return;
                }

                if (!downloadPhotos)
                {
                    photoSkipped++;
                    UpdateJobStats();
                    return;
                }

                try
                {
                    var directory = Path.GetDirectoryName(target.LocalPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    if (File.Exists(target.LocalPath) &&
                        photo.Size.HasValue &&
                        new FileInfo(target.LocalPath).Length == photo.Size.Value)
                    {
                        written[target.LocalPath] = "unchanged";
                    }
                    else
                    {
                        var size = photo.Size ?? 0;
                        mirroredBytes ??= photoLimitBytes > 0 ? SumExistingPhotoBytes(connectionFolder) : 0L;
                        if (!PhotoDownloadBudget.CanDownload(mirroredBytes.Value, size, photoLimitBytes))
                        {
                            photoSkipped++;
                            UpdateJobStats();
                            _logger.LogWarning(
                                "Skipping photo {Path}: local photo download limit of {LimitMb} MB per connection reached",
                                photo.RemotePath,
                                _plugin.Configuration.PhotoDownloadLimitMb);
                            return;
                        }

                        if (!HasFreeSpaceForPhoto(target.LocalPath, size))
                        {
                            photoSkipped++;
                            UpdateJobStats();
                            _logger.LogWarning(
                                "Skipping photo {Path}: not enough free disk space on the server",
                                photo.RemotePath);
                            return;
                        }

                        var client = _connectionManager.GetClient(connection);
                        var download = await client.GetRangeStreamAsync(photo.RemotePath, null, cancellationToken)
                            .ConfigureAwait(false);

                        var tempPath = target.LocalPath + ".part";
                        await using (var stream = download.Stream)
                        await using (var file = File.Create(tempPath))
                        {
                            await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
                        }

                        File.Move(tempPath, target.LocalPath, overwrite: true);
                        written[target.LocalPath] = "changed";
                        mirroredBytes += new FileInfo(target.LocalPath).Length;
                    }

                    photoCount++;
                    TrackFile(target.Group, target.LocalPath);
                    UpdateJobStats();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    _logger.LogWarning(ex, "Could not download photo {Path}", photo.RemotePath);
                }
            }

            var scan = await _libraryScanner
                .ScanDirectoryAsync(
                    connection,
                    "/",
                    cancellationToken,
                    recursive: true,
                    maxDepth: 40,
                    useCache: applyCache,
                    progress: progress =>
                    {
                        if (job != null)
                        {
                            job.DirectoriesScanned = progress.DirectoriesScanned;
                            job.MediaFound = progress.MediaFilesFound;
                        }

                        for (; progressIndex < progress.MediaFiles.Count; progressIndex++)
                        {
                            WriteShortcut(progress.MediaFiles[progressIndex]);
                        }
                    })
                .ConfigureAwait(false);

            // Write anything the scanner found after its last progress report.
            for (; progressIndex < scan.MediaFiles.Count; progressIndex++)
            {
                WriteShortcut(scan.MediaFiles[progressIndex]);
            }

            if (scan.ImageFiles.Count > 0)
            {
                if (job != null)
                {
                    job.Phase = "downloading photos";
                }

                foreach (var photo in scan.ImageFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await MirrorPhotoAsync(photo).ConfigureAwait(false);
                }
            }

            if (job != null)
            {
                job.Phase = effectiveCreateLibrary ? "creating libraries" : "finishing";
                job.DirectoriesScanned = scan.DirectoriesScanned;
                job.MediaFound = scan.MediaFiles.Count;
                job.PhotosFound = scan.ImageFiles.Count;
            }

            var removed = false;
            // Never infer deletions from a partial remote listing.
            cancellationToken.ThrowIfCancellationRequested();
            if (scan.ErrorMessage == null && scan.FailedDirectories == 0 && failed == 0)
            {
                // Root-level media and nested groups share one tree. Reconcile the union once.
                removed = RemoveStaleGeneratedFiles(connectionFolder, connection.Id, groups.Values.SelectMany(files => files));
                foreach (var group in groups.Keys.ToList())
                {
                    var groupFolder = group.Length > 0
                        ? Path.Combine(connectionFolder, SanitizeSegment(group))
                        : connectionFolder;
                    WriteManifest(groupFolder, connection.Id, groups[group]);
                }

                PruneEmptyDirectories(connectionFolder);

                var expectedGroupFolders = new HashSet<string>(
                    groups.Keys.Select(g => Path.GetFullPath(g.Length > 0
                        ? Path.Combine(connectionFolder, SanitizeSegment(g))
                        : connectionFolder)),
                    StringComparer.OrdinalIgnoreCase);
                if (effectiveCreateLibrary)
                {
                    await RemoveShadowingLibrariesAsync(connectionFolder, expectedGroupFolders).ConfigureAwait(false);
                }
            }

            var libraries = new List<StrmLibraryInfo>();
            string? error = scan.ErrorMessage;

            foreach (var group in groups.Keys.OrderBy(g => g, StringComparer.OrdinalIgnoreCase))
            {
                var groupFolder = group.Length > 0
                    ? Path.Combine(connectionFolder, SanitizeSegment(group))
                    : connectionFolder;
                var info = new StrmLibraryInfo
                {
                    Name = BuildLibraryName(connection, group),
                    Folder = groupFolder,
                    CollectionType = GetTargetCollectionType(connection, group).ToString(),
                    Shortcuts = groups[group].Count(p => p.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)),
                    Photos = groups[group].Count(p => !p.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
                };

                if (effectiveCreateLibrary && (string.IsNullOrEmpty(error) || scan.MediaFiles.Count + scan.ImageFiles.Count > 0))
                {
                    try
                    {
                        (info.Name, info.Created) = await UpdateLibraryAsync(
                            connection, group, groupFolder, info.Name).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Could not create or update the Jellyfin library {Library}", info.Name);
                        error ??= "Shortcuts were generated, but the Jellyfin library could not be created: " + ex.Message;
                    }
                }

                libraries.Add(info);
            }

            var changedCount = written.Count(kv => kv.Value == "changed");
            if (removed || changedCount > 0 || libraries.Any(l => l.Created) || (forceScan && written.Count > 0))
            {
                _libraryManager.QueueLibraryScan();
            }

            var result = new StrmGenerationResult
            {
                FolderPath = connectionFolder,
                MediaFiles = scan.MediaFiles.Count,
                PhotoFiles = scan.ImageFiles.Count,
                ShortcutsWritten = shortcutCount,
                PhotosWritten = photoCount,
                PhotosSkipped = photoSkipped,
                ShortcutsChanged = changedCount,
                Failed = failed,
                Libraries = libraries,
                ErrorMessage = error
            };

            if (job != null)
            {
                job.ShortcutsWritten = shortcutCount;
                job.PhotosWritten = photoCount;
                job.PhotosSkipped = photoSkipped;
                job.MediaFound = scan.MediaFiles.Count;
                job.PhotosFound = scan.ImageFiles.Count;
                job.Libraries = libraries;
                job.ErrorMessage = error;
            }

            _logger.LogInformation(
                "Tasia WebDAV: {Shortcuts} shortcuts and {Photos} photos ({Skipped} skipped) for {Connection} in {Libraries} libraries ({Folder}); {Changed} new/changed, {Failed} failed, {Error}",
                shortcutCount,
                photoCount,
                photoSkipped,
                connection.Name,
                libraries.Count,
                connectionFolder,
                changedCount,
                failed,
                error ?? "no errors");

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private const long PhotoFreeSpaceReserveBytes = 256L * 1024 * 1024;

    private static bool HasFreeSpaceForPhoto(string targetPath, long photoSize)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetPath)) ?? "/";
            var info = new DriveInfo(root);
            return PhotoDownloadBudget.HasRoom(info.AvailableFreeSpace, photoSize, PhotoFreeSpaceReserveBytes);
        }
        catch (Exception)
        {
            // If free space cannot be determined, do not block the download;
            // the per-connection size limit still applies.
            return true;
        }
    }

    private long SumExistingPhotoBytes(string connectionFolder)
    {
        if (!Directory.Exists(connectionFolder))
        {
            return 0;
        }

        try
        {
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(connectionFolder, "*", SearchOption.AllDirectories))
            {
                if (MediaExtensions.IsImage(file))
                {
                    total += new FileInfo(file).Length;
                }
            }

            return total;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not measure existing mirrored photos in {Folder}", connectionFolder);
            return 0;
        }
    }

    /// <summary>
    /// Rebuilds shortcuts and the Jellyfin libraries in the background.
    /// Used when a connection is saved so that media becomes available automatically.
    /// </summary>
    public void RegenerateInBackground(WebDavConnection connection, string baseUrl)
    {
        StartJob(connection, baseUrl, createLibrary: true, forceScan: false);
    }

    /// <summary>
    /// Returns the current state of the generated shortcuts and libraries for one connection.
    /// </summary>
    public StrmLibraryStatus GetStatus(Guid connectionId)
    {
        var folder = GetConnectionFolder(connectionId);
        var exists = Directory.Exists(folder);
        var shortcutCount = exists
            ? Directory.EnumerateFiles(folder, "*.strm", SearchOption.AllDirectories).Count()
            : 0;

        static int CountPhotos(string path) => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count(MediaExtensions.IsImage)
            : 0;

        var libraries = _libraryManager.GetVirtualFolders(true)
            .Select(v => new
            {
                Folder = v.Locations.FirstOrDefault(l => IsInsideFolder(Path.GetFullPath(l), folder)),
                Info = v
            })
            .Where(x => x.Folder != null)
            .Select(x => new StrmLibraryInfo
            {
                Name = x.Info.Name,
                CollectionType = x.Info.CollectionType?.ToString() ?? "mixed",
                Folder = x.Folder!,
                Shortcuts = Directory.Exists(x.Folder)
                    ? Directory.EnumerateFiles(x.Folder, "*.strm", SearchOption.AllDirectories).Count()
                    : 0,
                Photos = CountPhotos(x.Folder!)
            })
            .ToList();

        return new StrmLibraryStatus
        {
            FolderPath = folder,
            FolderExists = exists,
            ShortcutCount = shortcutCount,
            PhotoCount = CountPhotos(folder),
            Libraries = libraries
        };
    }

    /// <summary>
    /// Removes the Jellyfin libraries that point at a connection's generated folders,
    /// but only when the generated folder is the library's only path.
    /// </summary>
    public Task RemoveLibrariesAsync(Guid connectionId) => RemoveLibrariesAtFolderAsync(GetConnectionFolder(connectionId));

    /// <summary>
    /// Removes the Jellyfin libraries that point at the given generated folder,
    /// but only when that folder is the library's only path.
    /// </summary>
    /// <param name="folder">The generated folder to remove libraries for.</param>
    /// <param name="refreshLibrary">Whether to queue a library scan after each removal. Keep false when a regeneration queues one scan anyway.</param>
    public async Task RemoveLibrariesAtFolderAsync(string folder, bool refreshLibrary = true)
    {
        var fullFolder = Path.GetFullPath(folder);
        var libraries = _libraryManager.GetVirtualFolders(true)
            .Where(v => v.Locations.Any(l => IsInsideFolder(Path.GetFullPath(l), fullFolder)))
            .ToList();

        foreach (var library in libraries)
        {
            if (library.Locations.Length > 1)
            {
                continue;
            }

            try
            {
                await _libraryManager.RemoveVirtualFolder(library.Name, refreshLibrary: refreshLibrary).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not remove Jellyfin library {Library}", library.Name);
            }
        }
    }

    /// <summary>
    /// Deletes the generated shortcut tree for one connection.
    /// </summary>
    public void RemoveGeneratedFiles(Guid connectionId) => RemoveGeneratedFilesAtFolder(GetConnectionFolder(connectionId));

    /// <summary>
    /// Deletes the generated shortcut tree at the given folder.
    /// Refuses shallow paths (filesystem root or a single top-level folder) for safety.
    /// </summary>
    public void RemoveGeneratedFilesAtFolder(string folder)
    {
        var fullFolder = Path.GetFullPath(folder);
        if (!Directory.Exists(fullFolder))
        {
            return;
        }

        if (!IsDeletableGeneratedFolder(fullFolder))
        {
            _logger.LogWarning("Refusing to delete generated folder {Folder} because the path is too shallow", fullFolder);
            return;
        }

        try
        {
            Directory.Delete(fullFolder, recursive: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not remove generated shortcut folder {Folder}", fullFolder);
        }
    }

    private static bool IsDeletableGeneratedFolder(string folder)
    {
        var full = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var relative = full[root.Length..];
        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2;
    }

    /// <summary>
    /// Removes Jellyfin libraries that point inside the generated folder but are not
    /// one of the current per-group libraries (for example a library created by an
    /// older plugin version that pointed at the connection root).
    /// </summary>
    private async Task RemoveShadowingLibrariesAsync(string connectionFolder, HashSet<string> expectedFolders)
    {
        var candidates = _libraryManager.GetVirtualFolders(true)
            .Where(v => v.Locations.Length > 0)
            .Where(v => v.Locations.All(l => IsInsideFolder(Path.GetFullPath(l), connectionFolder)))
            .Where(v => !v.Locations.Any(l => expectedFolders.Contains(Path.GetFullPath(l))))
            .ToList();

        foreach (var library in candidates)
        {
            try
            {
                await _libraryManager.RemoveVirtualFolder(library.Name, refreshLibrary: false).ConfigureAwait(false);
                _logger.LogInformation("Tasia WebDAV: removed obsolete Jellyfin library {Library}", library.Name);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not remove obsolete Jellyfin library {Library}", library.Name);
            }
        }
    }

    private async Task<(string Name, bool Created)> UpdateLibraryAsync(
        WebDavConnection connection, string group, string folder, string name)
    {
        var existing = _libraryManager.GetVirtualFolders(true)
            .FirstOrDefault(v => v.Locations.Any(l => PathsEqual(l, folder)));
        if (existing != null)
        {
            return (existing.Name, false);
        }

        var options = new LibraryOptions
        {
            PathInfos = [new MediaPathInfo(folder)],
            EnablePhotos = IsPhotoTarget(connection, group)
        };

        await _libraryManager.AddVirtualFolder(name, GetTargetCollectionType(connection, group), options, refreshLibrary: false)
            .ConfigureAwait(false);

        return (name, true);
    }

    private static string BuildLibraryName(WebDavConnection connection, string group)
    {
        return group.Length == 0
            ? connection.Name
            : connection.Name + " - " + group;
    }

    private static CollectionTypeOptions GetCollectionType(string group)
    {
        var g = group.ToLowerInvariant();
        if (g.Contains("movie") || g.Contains("film"))
        {
            return CollectionTypeOptions.movies;
        }

        if (g.Contains("tv") || g.Contains("serie") || g.Contains("show"))
        {
            return CollectionTypeOptions.tvshows;
        }

        if (g.Contains("music") || g.Contains("muzyk"))
        {
            return CollectionTypeOptions.music;
        }

        if (IsPhotoGroup(group))
        {
            return CollectionTypeOptions.homevideos;
        }

        return CollectionTypeOptions.mixed;
    }

    private static bool IsPhotoGroup(string group)
    {
        var g = group.ToLowerInvariant();
        return g.Contains("photo")
            || g.Contains("gallery")
            || g.Contains("picture")
            || g.Contains("image")
            || g.Contains("zdjec")
            || g.Contains("obraz");
    }

    /// <summary>
    /// Splits a remote relative path into its library group and the path below the
    /// group folder. In single-library mode the whole connection is one library, so
    /// there is no group and the full relative path is mirrored below the folder.
    /// </summary>
    public static (string Group, string InnerPath) ResolveGrouping(bool singleLibrary, string relativePath)
    {
        var segments = relativePath.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        if (singleLibrary)
        {
            return (string.Empty, string.Join('/', segments));
        }

        return segments.Length > 1
            ? (segments[0], string.Join('/', segments.Skip(1)))
            : (string.Empty, segments[0]);
    }

    /// <summary>
    /// Resolves the collection type for a target: from the connection in
    /// single-library mode, from the group folder otherwise.
    /// </summary>
    public static CollectionTypeOptions GetTargetCollectionType(WebDavConnection connection, string group)
    {
        return connection.SingleLibrary
            ? GetConnectionCollectionType(connection)
            : GetCollectionType(group);
    }

    /// <summary>
    /// Derives the collection type for a whole connection from its name, remote
    /// path and library folder (used in single-library mode).
    /// </summary>
    public static CollectionTypeOptions GetConnectionCollectionType(WebDavConnection connection)
    {
        var haystack = ((connection.Name ?? string.Empty) + " "
            + (connection.RemotePath ?? string.Empty) + " "
            + (connection.LibraryFolder ?? string.Empty)).ToLowerInvariant();

        if (haystack.Contains("movie") || haystack.Contains("film"))
        {
            return CollectionTypeOptions.movies;
        }

        if (haystack.Contains("music") || haystack.Contains("muzyk"))
        {
            return CollectionTypeOptions.music;
        }

        if (haystack.Contains("tv") || haystack.Contains("serie") || haystack.Contains("show")
            || haystack.Contains("kid") || haystack.Contains("anime")
            || haystack.Contains("startrek") || haystack.Contains("stargate"))
        {
            return CollectionTypeOptions.tvshows;
        }

        if (IsPhotoGroup(haystack))
        {
            return CollectionTypeOptions.homevideos;
        }

        return CollectionTypeOptions.mixed;
    }

    /// <summary>
    /// Decides whether photos below this target should be mirrored locally:
    /// by group name normally, by connection collection type in single-library mode.
    /// </summary>
    public static bool IsPhotoTarget(WebDavConnection connection, string group)
    {
        return connection.SingleLibrary
            ? GetConnectionCollectionType(connection) == CollectionTypeOptions.homevideos
            : IsPhotoGroup(group);
    }

    // Resolves the local target for a remote file: the top-level folder becomes
    // the library group, and the rest of the path is mirrored below it.
    private static (bool Ok, string Group, string GroupFolder, string LocalPath) ResolveTarget(WebDavConnection connection, string connectionFolder, string remotePath, bool shortcut)
    {
        var relativePath = remotePath.TrimStart('/');
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return (false, string.Empty, string.Empty, string.Empty);
        }

        var (group, innerPath) = ResolveGrouping(connection.SingleLibrary, relativePath);
        var groupFolder = group.Length > 0
            ? Path.Combine(connectionFolder, SanitizeSegment(group))
            : connectionFolder;

        var localRelativePath = BuildLocalRelativePath(innerPath, shortcut);
        if (localRelativePath == null)
        {
            return (false, string.Empty, string.Empty, string.Empty);
        }

        var localPath = Path.GetFullPath(Path.Combine(groupFolder, localRelativePath));
        if (!IsInsideFolder(localPath, groupFolder))
        {
            return (false, string.Empty, string.Empty, string.Empty);
        }

        return (true, group, groupFolder, localPath);
    }

    internal string DescribeItem(WebDavConnection connection, WebDavItem item)
    {
        if (item.Unreadable) return "WebDAV properties unavailable";
        if (item.FullPath.Split('/').Any(LibraryScanner.ShouldSkipDirectory) && item.IsCollection)
            return "Folder skipped by scanner";
        if (item.IsCollection) return "Folder";
        if (item.FullPath.Split('/').SkipLast(1).Any(LibraryScanner.ShouldSkipDirectory))
            return "In a skipped folder";
        var shortcut = MediaExtensions.IsMedia(item.Name);
        if (!shortcut && !MediaExtensions.IsImage(item.Name))
            return MediaExtensions.IsSubtitle(item.Name) ? "Subtitle only" : "Unsupported extension";
        var target = ResolveTarget(connection, GetConnectionFolder(connection), item.FullPath, shortcut);
        if (!target.Ok) return "Invalid local path";
        if (!shortcut && (!_plugin.Configuration.DownloadPhotos || !IsPhotoTarget(connection, target.Group)))
            return "Photo import disabled here";
        if (!File.Exists(target.LocalPath)) return shortcut ? "Missing shortcut" : "Photo not copied";
        try
        {
            return _libraryManager.FindByPath(target.LocalPath, false) != null ? "Indexed" : "Local only";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Jellyfin index lookup failed for {Path}", target.LocalPath);
            return "Local · index unknown";
        }
    }

    private bool RemoveStaleGeneratedFiles(string folder, Guid connectionId, IEnumerable<string> current)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        var removed = false;
        var currentSet = new HashSet<string>(
            current.Select(Path.GetFullPath),
            StringComparer.Ordinal);

        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(folder, "*.strm", options))
            {
                if (currentSet.Contains(Path.GetFullPath(file))) continue;
                // Custom library folders may also contain unrelated local files.
                if (new FileInfo(file).Length <= 65536 &&
                    Uri.TryCreate(File.ReadAllText(file).Trim(), UriKind.Absolute, out var link) &&
                    link.AbsolutePath.StartsWith($"/webdav/stream/{connectionId:N}/", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    removed = true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clean up stale generated files in {Folder}", folder);
        }
        return removed;
    }

    private static void PruneEmptyDirectories(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    private static void WriteManifest(string folder, Guid connectionId, IReadOnlyCollection<string> shortcuts)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        var manifest = new StrmManifest
        {
            ConnectionId = connectionId,
            GeneratedAtUtc = DateTime.UtcNow,
            Shortcuts = shortcuts.Select(Path.GetFileName).ToList()
        };

        File.WriteAllText(
            Path.Combine(folder, ManifestFileName),
            JsonSerializer.Serialize(manifest, ManifestJsonOptions));
    }

    private static string? BuildLocalRelativePath(string remoteRelativePath, bool shortcut = true)
    {
        var segments = remoteRelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        var sanitized = new List<string>(segments.Length);
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = SanitizeSegment(segments[i]);
            if (string.IsNullOrEmpty(segment))
            {
                return null;
            }

            if (shortcut && i == segments.Length - 1)
            {
                var name = Path.GetFileNameWithoutExtension(segment);
                if (string.IsNullOrWhiteSpace(name))
                {
                    return null;
                }

                segment = name + ".strm";
            }

            sanitized.Add(segment);
        }

        return Path.Combine(sanitized.ToArray());
    }

    private static string SanitizeSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(segment.Length);
        foreach (var ch in segment)
        {
            builder.Append(invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        }

        var result = builder.ToString().Trim().TrimEnd('.');
        return result is "." or ".." ? string.Empty : result;
    }

    private static string EncodeRelativePath(string relativePath)
    {
        return string.Join(
            "/",
            relativePath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
    }

    private static bool IsInsideFolder(string path, string folder)
    {
        var normalizedFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.Equals(Path.GetFullPath(folder), StringComparison.Ordinal) ||
               path.StartsWith(normalizedFolder, StringComparison.Ordinal);
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.Ordinal);
    }

    private sealed class StrmManifest
    {
        public Guid ConnectionId { get; set; }

        public DateTime GeneratedAtUtc { get; set; }

        public List<string> Shortcuts { get; set; } = [];
    }
}

/// <summary>
/// One Jellyfin library generated from a top-level remote folder.
/// </summary>
public sealed class StrmLibraryInfo
{
    public string Name { get; set; } = string.Empty;

    public string Folder { get; set; } = string.Empty;

    public string CollectionType { get; set; } = "mixed";

    public int Shortcuts { get; set; }

    /// <summary>
    /// Gets or sets the number of mirrored photo files in this library.
    /// </summary>
    public int Photos { get; set; }

    public bool Created { get; set; }
}

/// <summary>
/// Progress and result of a background library build.
/// </summary>
public sealed class StrmJobState
{
    public Guid ConnectionId { get; set; }

    public string ConnectionName { get; set; } = string.Empty;

    public bool Running { get; set; }

    public string Phase { get; set; } = "idle";

    public DateTime StartedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public DateTime? LastSuccessUtc { get; set; }

    public int DirectoriesScanned { get; set; }

    public int MediaFound { get; set; }

    public int PhotosFound { get; set; }

    public int ShortcutsWritten { get; set; }

    public int PhotosWritten { get; set; }

    /// <summary>
    /// Gets or sets the number of photos skipped because downloading is disabled,
    /// the per-connection size limit was reached, or disk space was too low.
    /// </summary>
    public int PhotosSkipped { get; set; }

    public string FolderPath { get; set; } = string.Empty;

    public List<StrmLibraryInfo> Libraries { get; set; } = [];

    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Result of generating .strm shortcuts for a WebDAV connection.
/// </summary>
public sealed class StrmGenerationResult
{
    public string FolderPath { get; set; } = string.Empty;

    public int MediaFiles { get; set; }

    public int PhotoFiles { get; set; }

    public int ShortcutsWritten { get; set; }

    public int PhotosWritten { get; set; }

    /// <summary>
    /// Gets or sets the number of photos skipped because downloading is disabled,
    /// the per-connection size limit was reached, or disk space was too low.
    /// </summary>
    public int PhotosSkipped { get; set; }

    /// <summary>
    /// Gets or sets the number of shortcuts that were created or updated.
    /// </summary>
    public int ShortcutsChanged { get; set; }

    public int Failed { get; set; }

    public List<StrmLibraryInfo> Libraries { get; set; } = [];

    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Current state of the generated shortcuts for one connection.
/// </summary>
public sealed class StrmLibraryStatus
{
    public string FolderPath { get; set; } = string.Empty;

    public bool FolderExists { get; set; }

    public int ShortcutCount { get; set; }

    public int PhotoCount { get; set; }

    public List<StrmLibraryInfo> Libraries { get; set; } = [];
}

/// <summary>
/// Size-limit decisions for mirroring photos to local disk, kept separate so the
/// rules can be unit tested without a running Jellyfin server.
/// </summary>
public static class PhotoDownloadBudget
{
    /// <summary>
    /// Decides whether another photo may be downloaded without exceeding the
    /// per-connection limit. A limit of 0 or less means unlimited.
    /// </summary>
    public static bool CanDownload(long currentBytes, long photoSize, long limitBytes)
    {
        if (limitBytes <= 0)
        {
            return true;
        }

        return currentBytes + Math.Max(photoSize, 0) <= limitBytes;
    }

    /// <summary>
    /// Decides whether the drive has enough free space for a photo while keeping
    /// the reserve free (room for Jellyfin itself, databases and other libraries).
    /// </summary>
    public static bool HasRoom(long availableFreeBytes, long photoSize, long reserveBytes)
    {
        return availableFreeBytes > Math.Max(photoSize, 0) + reserveBytes;
    }
}
