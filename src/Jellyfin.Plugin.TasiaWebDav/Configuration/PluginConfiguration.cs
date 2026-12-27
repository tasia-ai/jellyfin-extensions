using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TasiaWebDav.Configuration;

/// <summary>
/// Authentication types supported by a WebDAV connection.
/// </summary>
public enum AuthType
{
    None = 0,
    Basic = 1,
    Digest = 2,
}

/// <summary>
/// Represents a single configured WebDAV connection.
/// </summary>
public class WebDavConnection
{
    /// <summary>
    /// Gets or sets the unique identifier of the connection.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the display name of the connection.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the WebDAV server URL (scheme + host).
    /// </summary>
    public string ServerUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the server port.
    /// </summary>
    public int Port { get; set; } = 443;

    /// <summary>
    /// Gets or sets a value indicating whether to use HTTPS.
    /// </summary>
    public bool UseHttps { get; set; } = true;

    /// <summary>
    /// Gets or sets the username for authentication.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the encrypted password for authentication.
    /// </summary>
    public string? EncryptedPassword { get; set; }

    /// <summary>
    /// Gets or sets the authentication type.
    /// </summary>
    public AuthType AuthenticationType { get; set; } = AuthType.None;

    /// <summary>
    /// Gets or sets the remote base directory path.
    /// </summary>
    public string RemotePath { get; set; } = "/";

    /// <summary>
    /// Gets or sets custom HTTP headers (JSON serialized).
    /// </summary>
    public string? CustomHeadersJson { get; set; }

    /// <summary>
    /// Gets or sets the bearer token for token authentication.
    /// </summary>
    public string? EncryptedBearerToken { get; set; }

    /// <summary>
    /// Gets or sets the connection timeout in seconds.
    /// </summary>
    public int ConnectionTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Gets or sets the maximum number of retry attempts.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>
    /// Gets or sets a value indicating whether the connection is enabled.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the last connection test result.
    /// </summary>
    public string? LastTestStatus { get; set; }

    /// <summary>
    /// Gets or sets the last connection test timestamp.
    /// </summary>
    public DateTime? LastTestedAt { get; set; }

    /// <summary>
    /// Gets or sets the last connection test error message.
    /// </summary>
    public string? LastTestError { get; set; }

    /// <summary>
    /// Gets or sets the local folder on the Jellyfin server where this connection's
    /// generated libraries are placed (like a media path of a Jellyfin library).
    /// Top-level remote folders become subfolders of it. When empty, an automatic
    /// folder under the plugin data directory is used.
    /// </summary>
    public string? LibraryFolder { get; set; }

    /// <summary>
    /// Gets or sets whether this connection maps to a single Jellyfin library
    /// (the whole connection folder) instead of one library per top-level remote
    /// folder. Use this for prepared directories such as /media/dav_movies, where
    /// a remote subfolder is a movie or series, not a library.
    /// </summary>
    public bool SingleLibrary { get; set; }

    /// <summary>
    /// Gets the effective server URL including scheme and port.
    /// </summary>
    [XmlIgnore]
    public string EffectiveUrl
    {
        get
        {
            var scheme = UseHttps ? "https" : "http";
            var portPart = Port == (UseHttps ? 443 : 80) ? string.Empty : $":{Port}";
            var slash = ServerUrl.IndexOf('/');
            var host = slash < 0 ? ServerUrl : ServerUrl[..slash];
            var path = slash < 0 ? string.Empty : ServerUrl[slash..];
            if (host.LastIndexOf(':') > host.LastIndexOf(']')) portPart = string.Empty;
            return $"{scheme}://{host}{portPart}{path}";
        }
    }
}

/// <summary>
/// Plugin configuration for Tasia WebDAV.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the list of configured WebDAV connections.
    /// </summary>
    public List<WebDavConnection> Connections { get; set; } = new();

    /// <summary>
    /// Gets or sets the global cache expiration in minutes.
    /// </summary>
    public int CacheExpirationMinutes { get; set; } = 60;

    /// <summary>
    /// Gets or sets the maximum temporary cache size in MB.
    /// </summary>
    public int MaxTempCacheSizeMB { get; set; } = 1024;

    /// <summary>
    /// Gets or sets a value indicating whether background synchronization is enabled.
    /// </summary>
    public bool BackgroundSyncEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the background sync interval in minutes.
    /// </summary>
    public int BackgroundSyncIntervalMinutes { get; set; } = 120;

    /// <summary>
    /// Gets or sets the public Jellyfin base URL embedded in generated .strm shortcuts
    /// (for example https://jellyfin.example.com). When empty the request URL is used.
    /// </summary>
    public string? StreamBaseUrl { get; set; }

    /// <summary>
    /// Gets or sets the token embedded in generated .strm playback links.
    /// Generated automatically; treat it as a secret.
    /// </summary>
    public string? StreamToken { get; set; }

    /// <summary>
    /// Gets or sets whether photos in photo libraries are downloaded (mirrored) to a
    /// local folder. Jellyfin cannot display photos through .strm shortcuts, so the
    /// files must be stored locally; disable this to avoid using local disk space
    /// (photo libraries then stay empty).
    /// </summary>
    public bool DownloadPhotos { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum total size, in MB, of photos mirrored locally per
    /// connection. Photos beyond this limit are skipped so a large photo folder
    /// cannot fill the server drive. 0 means unlimited.
    /// </summary>
    public int PhotoDownloadLimitMb { get; set; } = 1024;

    /// <summary>
    /// Gets or sets whether generated folders are automatically registered as
    /// Jellyfin libraries. When disabled the plugin only prepares files
    /// (.strm shortcuts and mirrored photos) and the user creates libraries
    /// manually in Dashboard > Libraries pointing at the prepared folders.
    /// </summary>
    public bool CreateLibrariesAutomatically { get; set; } = true;
}
