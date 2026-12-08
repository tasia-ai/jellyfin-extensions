using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.TasiaWebDav.Security;

/// <summary>
/// Authorizes access to WebDAV streaming endpoints based on Jellyfin user and library permissions.
/// </summary>
public interface IWebDavAuthorization
{
    /// <summary>
    /// Determines whether the current HTTP request may access a WebDAV stream.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <param name="connectionId">The WebDAV connection identifier.</param>
    /// <param name="mediaItemId">The Jellyfin library item ID for the requested media (optional).</param>
    /// <param name="userId">The resolved user identifier, if authorized.</param>
    /// <param name="error">An error message, if not authorized.</param>
    /// <returns>True if authorized.</returns>
    bool CanAccessStream(HttpContext context, Guid connectionId, string mediaItemId, out Guid? userId, out string? error);
}
