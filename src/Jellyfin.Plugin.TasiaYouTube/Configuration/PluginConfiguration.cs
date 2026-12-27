using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TasiaYouTube.Configuration;

/// <summary>
/// Plugin configuration for Tasia YouTube Browser.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the YouTube Data API v3 key.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Gets or sets the YouTube Data API v3 client ID (for OAuth).
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// Gets or sets the YouTube Data API v3 client secret (for OAuth).
    /// </summary>
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the plugin is enabled.
    /// </summary>
    public bool IsEnabled { get; set; } = true;
    public bool AutomaticApiCheck { get; set; } = true;
    public bool NativePlayback { get; set; }
    public bool PersonalLibrary { get; set; } = true;
    public int NativeQuality { get; set; } = 720;

    /// <summary>
    /// Gets or sets the metadata cache expiration in minutes.
    /// </summary>
    public int MetadataCacheExpirationMinutes { get; set; } = 1440;

    /// <summary>
    /// Gets or sets the search rate limit (requests per minute per user).
    /// </summary>
    public int SearchRateLimitPerMinute { get; set; } = 30;

    /// <summary>
    /// Gets or sets a value indicating whether user history is enabled by default.
    /// </summary>
    public bool UserHistoryEnabledByDefault { get; set; } = true;

    /// <summary>
    /// Gets or sets the list of user IDs allowed to use YouTube browsing.
    /// Empty means all authenticated users.
    /// </summary>
    public List<Guid> AllowedUserIds { get; set; } = new();
    public List<Guid> GoogleUsers { get; set; } = new();
}
