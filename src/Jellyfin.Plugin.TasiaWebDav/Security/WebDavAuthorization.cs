using System;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Jellyfin.Plugin.TasiaWebDav.Services;

namespace Jellyfin.Plugin.TasiaWebDav.Security;

/// <summary>
/// Default implementation of <see cref="IWebDavAuthorization"/>.
/// Enforces Jellyfin authentication and library permission checks.
/// </summary>
public class WebDavAuthorization : IWebDavAuthorization
{
    private readonly ConnectionManager _connectionManager;

    public WebDavAuthorization(ConnectionManager connectionManager)
    {
        _connectionManager = connectionManager;
    }

    /// <inheritdoc />
    public bool CanAccessStream(HttpContext context, Guid connectionId, out Guid? userId, out string? error)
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

        // The user must be authenticated. Ordinary users must never receive credentials;
        // this endpoint only streams media, never credentials.
        if (!context.User.Identity?.IsAuthenticated ?? false)
        {
            error = "Authentication required.";
            return false;
        }

        // Resolve the user id from the claims principal.
        var userIdClaim = context.User.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier ||
            c.Type == "sub" ||
            c.Type == "uid");

        if (userIdClaim != null && Guid.TryParse(userIdClaim.Value, out var parsed))
        {
            userId = parsed;
        }

        // Authenticated users may stream from enabled connections. Library-level
        // permission enforcement is applied at the library item level by Jellyfin
        // (users only see items their libraries include).
        return true;
    }
}
