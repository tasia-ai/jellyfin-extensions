using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TasiaWebDav.Services;

/// <summary>
/// Scans WebDAV directories for media files, with local caching and incremental sync.
/// </summary>
public class LibraryScanner : IDisposable
{
    private readonly Plugin _plugin;
    private readonly ConnectionManager _connectionManager;
    private readonly ILogger<LibraryScanner> _logger;
    private readonly string _cacheFolder;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LibraryScanner(Plugin plugin, ConnectionManager connectionManager, ILogger<LibraryScanner> logger)
    {
        _plugin = plugin;
        _connectionManager = connectionManager;
        _logger = logger;
        _cacheFolder = Path.Combine(plugin.DataFolderPath, "librarycache");
        Directory.CreateDirectory(_cacheFolder);
    }

    /// <summary>
    /// Recursively scans a remote directory for media files.
    /// </summary>
    /// <param name="connection">The connection to scan.</param>
    /// <param name="remotePath">The directory to start from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="recursive">Whether to recurse into subdirectories.</param>
    /// <param name="maxDepth">Maximum recursion depth.</param>
    /// <param name="useCache">Whether expired directory listings may be served from cache.</param>
    /// <param name="progress">Optional progress callback, invoked after every directory.</param>
    /// <returns>The scan result.</returns>
    public async Task<ScanResult> ScanDirectoryAsync(WebDavConnection connection, string remotePath,
        CancellationToken cancellationToken, bool recursive = true, int maxDepth = 10,
        bool useCache = true, Action<ScanResult>? progress = null)
    {
        var result = new ScanResult { ConnectionId = connection.Id, RemotePath = remotePath };

        if (!connection.IsEnabled)
        {
            result.ErrorMessage = "Connection is disabled.";
            return result;
        }

        var client = _connectionManager.GetClient(connection);
        try
        {
            _logger.LogInformation(
                "Tasia WebDAV: scanning {Path} on {Server} (base {Url})",
                remotePath,
                connection.ServerUrl,
                client.BuildUrl(remotePath));
            await ScanBreadthFirstAsync(client, connection, remotePath, result, cancellationToken,
                recursive, maxDepth, useCache, progress);
            _logger.LogInformation(
                "Tasia WebDAV: scan of {Path} finished with {Dirs} folders, {Media} media files and {Photos} photos ({Error})",
                remotePath,
                result.DirectoriesScanned,
                result.MediaFilesFound,
                result.ImageFilesFound,
                result.ErrorMessage ?? "no errors");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result.Cancelled = true;
            throw;
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbs", "thumbnails", ".thumbnails", "@eadir", "#recycle", ".recycle",
        "node_modules", ".git", ".svn", "__macosx", ".cache", "lost+found",
        "$recycle.bin", "system volume information", ".stfolder", ".sync", "tmp", "temp"
    };

    internal static bool ShouldSkipDirectory(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        return name.StartsWith(".", StringComparison.Ordinal) || SkippedDirectoryNames.Contains(name);
    }

    private async Task ScanBreadthFirstAsync(WebDavClient client, WebDavConnection connection, string remotePath,
        ScanResult result, CancellationToken cancellationToken, bool recursive, int maxDepth, bool useCache,
        Action<ScanResult>? progress)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((remotePath, 0));

        while (queue.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            var (folder, depth) = queue.Dequeue();
            if (!visited.Add(NormalizeScanPath(folder)))
            {
                continue;
            }

            List<WebDavItem>? items = null;
            if (useCache)
            {
                var cached = ReadCache(connection.Id, folder);
                if (cached?.Items.Count > 0)
                {
                    items = cached.Items;
                }
            }

            if (items == null)
            {
                try
                {
                    items = await client.PropfindAsync(folder, cancellationToken, depth: "1").ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A single unreadable folder must not abort the whole crawl.
                    result.FailedDirectories++;
                    result.ErrorMessage ??= ex.Message;
                    _logger.LogWarning(ex, "Tasia WebDAV: could not list folder {Folder}, skipping it", folder);
                    continue;
                }

                WriteCache(new WebDavDirectoryCache
                {
                    ConnectionId = connection.Id,
                    RemotePath = folder,
                    Items = items,
                    CachedAt = DateTime.UtcNow
                });
            }

            result.DirectoriesScanned++;

            if (result.DirectoriesScanned <= 5 || result.DirectoriesScanned % 50 == 0)
            {
                _logger.LogInformation(
                    "Tasia WebDAV: scanning folder {Folder} ({Dirs} folders, {Media} media so far)",
                    folder,
                    result.DirectoriesScanned,
                    result.MediaFilesFound);
            }

            foreach (var item in items)
            {
                if (cancellationToken.IsCancellationRequested) break;

                if (item.Unreadable)
                {
                    result.ErrorMessage ??= $"WebDAV did not return readable properties for {item.FullPath}.";
                    continue;
                }

                if (item.IsCollection)
                {
                    if (string.IsNullOrEmpty(item.FullPath) || !recursive || depth >= maxDepth)
                    {
                        continue;
                    }

                    if (ShouldSkipDirectory(item.Name))
                    {
                        continue;
                    }

                    queue.Enqueue((item.FullPath, depth + 1));
                }
                else if (MediaExtensions.IsMedia(item.Name))
                {
                    result.MediaFiles.Add(new DiscoveredMediaFile
                    {
                        ConnectionId = connection.Id,
                        RemotePath = item.FullPath,
                        Name = item.Name,
                        Size = item.ContentLength,
                        LastModified = item.LastModified,
                        ETag = item.ETag,
                        MediaType = MediaExtensions.MediaType(item.Name)
                    });
                    result.MediaFilesFound++;
                }
                else if (MediaExtensions.IsSubtitle(item.Name))
                {
                    result.SubtitleFiles.Add(new DiscoveredSubtitleFile
                    {
                        ConnectionId = connection.Id,
                        RemotePath = item.FullPath,
                        Name = item.Name,
                        Size = item.ContentLength,
                        LastModified = item.LastModified
                    });
                }
                else if (MediaExtensions.IsImage(item.Name))
                {
                    result.ImageFiles.Add(new DiscoveredMediaFile
                    {
                        ConnectionId = connection.Id,
                        RemotePath = item.FullPath,
                        Name = item.Name,
                        Size = item.ContentLength,
                        LastModified = item.LastModified,
                        ETag = item.ETag,
                        MediaType = MediaExtensions.MediaType(item.Name)
                    });
                    result.ImageFilesFound++;
                }
            }

            progress?.Invoke(result);
        }
    }

    private static string NormalizeScanPath(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', segments);
    }

    /// <summary>
    /// Reads the cached directory listing for a connection and path, if not expired.
    /// </summary>
    public WebDavDirectoryCache? ReadCache(Guid connectionId, string remotePath)
    {
        var cacheFile = GetCacheFilePath(connectionId, remotePath);
        if (!File.Exists(cacheFile)) return null;

        try
        {
            var json = File.ReadAllText(cacheFile);
            var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
            if (cache == null) return null;

            var expirationMinutes = _plugin.Configuration.CacheExpirationMinutes;
            if ((DateTime.UtcNow - cache.CachedAt).TotalMinutes > expirationMinutes)
            {
                return null; // expired
            }

            return cache;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a directory listing to cache.
    /// </summary>
    public void WriteCache(WebDavDirectoryCache cache)
    {
        try
        {
            var cacheFile = GetCacheFilePath(cache.ConnectionId, cache.RemotePath);
            var json = JsonSerializer.Serialize(cache, JsonOptions);
            File.WriteAllText(cacheFile, json);
        }
        catch
        {
            // Cache write failures are non-fatal.
        }
    }

    /// <summary>
    /// Clears all cache entries for a connection.
    /// </summary>
    public void ClearCache(Guid connectionId)
    {
        try
        {
            foreach (var file in Directory.GetFiles(_cacheFolder, "*.json"))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
                    if (cache?.ConnectionId == connectionId)
                    {
                        File.Delete(file);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Clears all expired cache entries.
    /// </summary>
    public void ClearExpiredCache()
    {
        try
        {
            var expirationMinutes = _plugin.Configuration.CacheExpirationMinutes;
            foreach (var file in Directory.GetFiles(_cacheFolder, "*.json"))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var cache = JsonSerializer.Deserialize<WebDavDirectoryCache>(json, JsonOptions);
                    if (cache != null && (DateTime.UtcNow - cache.CachedAt).TotalMinutes > expirationMinutes)
                    {
                        File.Delete(file);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private string GetCacheFilePath(Guid connectionId, string remotePath)
    {
        var safeName = string.Join("_", remotePath.Split(Path.GetInvalidFileNameChars()));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(remotePath));
        var hashHex = Convert.ToHexString(hash).Substring(0, 16);
        return Path.Combine(_cacheFolder, $"{connectionId:N}_{hashHex}.json");
    }

    public void Dispose()
    {
        // Nothing disposable.
    }
}

/// <summary>
/// Result of a library scan operation.
/// </summary>
public class ScanResult
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public int DirectoriesScanned { get; set; }
    public int FailedDirectories { get; set; }
    public int MediaFilesFound { get; set; }
    public int ImageFilesFound { get; set; }
    public List<DiscoveredMediaFile> MediaFiles { get; set; } = new();
    public List<DiscoveredMediaFile> ImageFiles { get; set; } = new();
    public List<DiscoveredSubtitleFile> SubtitleFiles { get; set; } = new();
    public string? ErrorMessage { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// A media file discovered during scanning.
/// </summary>
public class DiscoveredMediaFile
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? Size { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public string? ETag { get; set; }
    public string MediaType { get; set; } = string.Empty;
}

/// <summary>
/// A subtitle file discovered during scanning.
/// </summary>
public class DiscoveredSubtitleFile
{
    public Guid ConnectionId { get; set; }
    public string RemotePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? Size { get; set; }
    public DateTimeOffset? LastModified { get; set; }
}
