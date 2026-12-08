using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.TasiaWebDav.Library;

/// <summary>
/// Helper methods for encoding/decoding WebDAV paths stored on library items.
/// </summary>
public static class WebDavItemPath
{
    private const string Scheme = "webdav";

    /// <summary>
    /// Encodes a connection ID and relative path into a Jellyfin item path.
    /// </summary>
    public static string Encode(Guid connectionId, string relativePath)
    {
        var encoded = Uri.EscapeDataString(relativePath ?? string.Empty);
        return $"{Scheme}://{connectionId:N}/{encoded}";
    }

    /// <summary>
    /// Parses the connection ID from a WebDAV item path.
    /// </summary>
    public static Guid? ParseConnectionId(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var uri = new Uri(path);
            if (Guid.TryParse(uri.Host, out var id))
            {
                return id;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Parses the relative remote path from a WebDAV item path.
    /// </summary>
    public static string ParseRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        try
        {
            var uri = new Uri(path);
            var abs = uri.AbsolutePath;
            if (abs.StartsWith("/")) abs = abs.Substring(1);
            return Uri.UnescapeDataString(abs);
        }
        catch { return string.Empty; }
    }
}
