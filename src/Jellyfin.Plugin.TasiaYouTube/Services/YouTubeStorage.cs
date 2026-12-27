using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Models;

namespace Jellyfin.Plugin.TasiaYouTube.Services;

/// <summary>
/// Stores per-user YouTube data (favorites, bookmarks, history) locally on the server.
/// </summary>
public class YouTubeStorage : IDisposable
{
    private readonly Plugin _plugin;
    private readonly string _storageFolder;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public YouTubeStorage(Plugin plugin)
    {
        _plugin = plugin;
        _storageFolder = Path.Combine(plugin.DataFolderPath, "youtube");
        Directory.CreateDirectory(_storageFolder);
    }

    /// <summary>
    /// Gets the data file path for a user, with path-traversal protection.
    /// </summary>
    private string GetUserDataFile(string userId)
    {
        var safeUserId = string.Join("_", userId.Split(InvalidFileNameChars));
        return Path.Combine(_storageFolder, $"user_{safeUserId}.json");
    }

    /// <summary>
    /// Loads a user's YouTube data.
    /// </summary>
    public UserYouTubeData LoadUserData(string userId)
    {
        var file = GetUserDataFile(userId);
        if (!File.Exists(file))
        {
            return new UserYouTubeData { UserId = userId, HistoryEnabled = _plugin.Configuration.UserHistoryEnabledByDefault };
        }

        try
        {
            var json = File.ReadAllText(file);
            var data = JsonSerializer.Deserialize<UserYouTubeData>(json, JsonOptions);
            if (data != null)
            {
                return data;
            }
        }
        catch { }

        return new UserYouTubeData { UserId = userId, HistoryEnabled = _plugin.Configuration.UserHistoryEnabledByDefault };
    }

    /// <summary>
    /// Saves a user's YouTube data.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void SaveUserData(UserYouTubeData data)
    {
        if (string.IsNullOrEmpty(data.UserId)) return;
        data.LastUpdated = DateTime.UtcNow;

        try
        {
            var file = GetUserDataFile(data.UserId);
            var json = JsonSerializer.Serialize(data, JsonOptions);
            File.WriteAllText(file+".tmp",json);
            File.Move(file+".tmp",file,true);
        }
        catch
        {
            // Storage failures are non-fatal.
        }
    }

    /// <summary>
    /// Adds a video to a user's favorites.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void AddFavorite(string userId, string videoId, string? title=null)
    {
        var data = LoadUserData(userId);
        if (!string.IsNullOrEmpty(title)) data.FavoriteTitles[videoId]=title;
        if (!data.FavoriteVideoIds.Contains(videoId))
        {
            data.FavoriteVideoIds.Add(videoId);
            SaveUserData(data);
        }
    }

    /// <summary>
    /// Removes a video from a user's favorites.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void RemoveFavorite(string userId, string videoId)
    {
        var data = LoadUserData(userId);
        data.FavoriteVideoIds.Remove(videoId);
        data.FavoriteTitles.Remove(videoId);
        SaveUserData(data);
    }

    /// <summary>
    /// Checks if a video is in a user's favorites.
    /// </summary>
    public bool IsFavorite(string userId, string videoId)
    {
        return LoadUserData(userId).FavoriteVideoIds.Contains(videoId);
    }

    /// <summary>
    /// Gets a user's favorite video IDs.
    /// </summary>
    public List<string> GetFavorites(string userId)
    {
        return LoadUserData(userId).FavoriteVideoIds;
    }

    /// <summary>
    /// Adds a video to a user's bookmarks.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void AddBookmark(string userId, string videoId)
    {
        var data = LoadUserData(userId);
        if (!data.BookmarkedVideoIds.Contains(videoId))
        {
            data.BookmarkedVideoIds.Add(videoId);
            SaveUserData(data);
        }
    }

    /// <summary>
    /// Removes a video from a user's bookmarks.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void RemoveBookmark(string userId, string videoId)
    {
        var data = LoadUserData(userId);
        data.BookmarkedVideoIds.Remove(videoId);
        SaveUserData(data);
    }

    /// <summary>
    /// Gets a user's bookmarked video IDs.
    /// </summary>
    public List<string> GetBookmarks(string userId)
    {
        return LoadUserData(userId).BookmarkedVideoIds;
    }

    /// <summary>
    /// Adds a search term to a user's search history.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void AddSearchHistory(string userId, string query)
    {
        var data = LoadUserData(userId);
        if (!data.HistoryEnabled) return;

        if (!string.IsNullOrWhiteSpace(query))
        {
            data.SearchHistory.Remove(query);
            data.SearchHistory.Insert(0, query);
            if (data.SearchHistory.Count > 50)
            {
                data.SearchHistory.RemoveRange(50, data.SearchHistory.Count - 50);
            }
            SaveUserData(data);
        }
    }

    /// <summary>
    /// Gets a user's search history.
    /// </summary>
    public List<string> GetSearchHistory(string userId)
    {
        return LoadUserData(userId).SearchHistory;
    }

    /// <summary>
    /// Clears a user's search history.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void ClearSearchHistory(string userId)
    {
        var data = LoadUserData(userId);
        data.SearchHistory.Clear();
        SaveUserData(data);
    }

    /// <summary>
    /// Sets whether history is enabled for a user.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void SetHistoryEnabled(string userId, bool enabled)
    {
        var data = LoadUserData(userId);
        data.HistoryEnabled = enabled;
        SaveUserData(data);
    }

    /// <summary>
    /// Checks if history is enabled for a user.
    /// </summary>
    public bool IsHistoryEnabled(string userId)
    {
        return LoadUserData(userId).HistoryEnabled;
    }

    /// <summary>
    /// Records that a user opened a video.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void AddRecentlyOpened(string userId, string videoId, string? title=null)
    {
        var data = LoadUserData(userId);
        if (!data.HistoryEnabled) return;

        if (!string.IsNullOrWhiteSpace(title) && title!=videoId && title!="YouTube")
            data.VideoTitles[videoId]=title[..Math.Min(title.Length,250)];
        data.RecentlyOpenedVideoIds.Remove(videoId);
        data.RecentlyOpenedVideoIds.Insert(0, videoId);
        if (data.RecentlyOpenedVideoIds.Count > 50)
        {
            data.RecentlyOpenedVideoIds.RemoveRange(50, data.RecentlyOpenedVideoIds.Count - 50);
            foreach (var key in data.VideoTitles.Keys.Where(k=>!data.RecentlyOpenedVideoIds.Contains(k)).ToArray()) data.VideoTitles.Remove(key);
        }
        SaveUserData(data);
    }

    /// <summary>
    /// Gets a user's recently opened video IDs.
    /// </summary>
    public List<string> GetRecentlyOpened(string userId)
    {
        return LoadUserData(userId).RecentlyOpenedVideoIds;
    }

    /// <summary>
    /// Adds a saved playlist for a user.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void AddSavedPlaylist(string userId, string playlistId)
    {
        var data = LoadUserData(userId);
        if (!data.SavedPlaylistIds.Contains(playlistId))
        {
            data.SavedPlaylistIds.Add(playlistId);
            SaveUserData(data);
        }
    }

    /// <summary>
    /// Gets a user's saved playlist IDs.
    /// </summary>
    public List<string> GetSavedPlaylists(string userId)
    {
        return LoadUserData(userId).SavedPlaylistIds;
    }

    /// <summary>
    /// Deletes all data for a user (GDPR-style deletion).
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void DeleteUserData(string userId)
    {
        try
        {
            var file = GetUserDataFile(userId);
            if (File.Exists(file)) File.Delete(file);
        }
        catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void Dispose() { }
}
