using System;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Jellyfin.Plugin.TasiaWebDav.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.TasiaWebDav.Security;

/// <summary>
/// Default implementation of <see cref="IWebDavAuthorization"/>.
/// Enforces Jellyfin authentication and library permission checks.
/// </summary>
public class WebDavAuthorization : IWebDavAuthorization
{
    private readonly ConnectionManager _connectionManager;
    private readonly ILibraryManager _libraryManager;

    public WebDavAuthorization(ConnectionManager connectionManager, ILibraryManager libraryManager)
    {
        _connectionManager = connectionManager;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public bool CanAccessStream(HttpContext context, Guid connectionId, string mediaItemId, out Guid? userId, out string? error)
    {
        userId = null;
        error = null;

        // The connection must exist and be enabled.
        var connection = _connectionManager.GetConnection(connectionId);
        if (connection == null)
        {
            error = "WebDAV connection not found.";
            return false;
        }

        if (!connection.IsEnabled)
        {
            error = "WebDAV connection is disabled.";
            return false;
        }

        // The user must be authenticated.
        if (!TryResolveUserId(context, out var resolvedUserId, out var authError))
        {
            error = authError ?? "Authentication required.";
            return false;
        }

        userId = resolvedUserId.Value;

        // Validate that the user has library access to the requested media item.
        // Authentication alone must not grant access to arbitrary files.
        if (!string.IsNullOrEmpty(mediaItemId) && Guid.TryParse(mediaItemId, out var itemGuid) && _libraryManager != null)
        {
            var item = _libraryManager.GetItemById<BaseItem>(itemGuid, userId.Value);
            if (item == null)
            {
                error = "Access denied: item not found in your libraries.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves the authenticated user ID from the HTTP context.
    /// Relies on Jellyfin's authentication middleware which populates context.User
    /// when the Authorization: MediaBrowser Token="..." header is present.
    /// No speculative token extraction from URL parameters, localStorage, or sessionStorage.
    /// </summary>
    private bool TryResolveUserId(HttpContext context, out Guid? userId, out string? error)
    {
        userId = null;
        error = null;

        if (!context.User.Identity?.IsAuthenticated ?? false)
        {
            error = "Authentication required.";
            return false;
        }

        var userIdClaim = context.User.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier ||
            c.Type == "Jellyfin-UserId" ||
            c.Type == "sub" ||
            c.Type == "uid");

        if (userIdClaim == null || !Guid.TryParse(userIdClaim.Value, out var parsed))
        {
            error = "Unable to resolve user identity.";
            return false;
        }

        userId = parsed;
        return true;
    }
}
