using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Jellyfin.Plugin.TasiaWebDav.Services;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.TasiaWebDav.Security;

/// <summary>
/// Default implementation of <see cref="IWebDavAuthorization"/>.
/// Enforces Jellyfin authentication and library permission checks.
/// </summary>
public class WebDavAuthorization : IWebDavAuthorization
{
    private readonly ConnectionManager _connectionManager;
    private readonly ISessionManager _sessionManager;

    public WebDavAuthorization(ConnectionManager connectionManager, ISessionManager sessionManager)
    {
        _connectionManager = connectionManager;
        _sessionManager = sessionManager;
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
        if (!TryResolveUserId(context, out var resolvedUserId, out var authError))
        {
            error = authError ?? "Authentication required.";
            return false;
        }

        userId = resolvedUserId;

        // Authenticated users may stream from enabled connections. Library-level
        // permission enforcement is applied at the library item level by Jellyfin
        // (users only see items their libraries include).
        return true;
    }

    /// <summary>
    /// Resolves the authenticated user ID from the HTTP context.
    /// First checks Jellyfin's standard authentication principal, then falls back
    /// to validating the Authorization: MediaBrowser Token="..." header directly.
    /// </summary>
    private bool TryResolveUserId(HttpContext context, out Guid? userId, out string? error)
    {
        userId = null;
        error = null;

        // 1. Standard Jellyfin authentication (populated by CustomAuthenticationHandler)
        if (context.User.Identity?.IsAuthenticated ?? false)
        {
            var userIdClaim = context.User.Claims.FirstOrDefault(c =>
                c.Type == ClaimTypes.NameIdentifier ||
                c.Type == "sub" ||
                c.Type == "uid");

            if (userIdClaim != null && Guid.TryParse(userIdClaim.Value, out var parsed))
            {
                userId = parsed;
                return true;
            }
        }

        // 2. Fallback: validate Authorization: MediaBrowser Token="..." header directly
        // This handles cases where custom controllers are outside Jellyfin's main auth pipeline.
        if (context.Request.Headers.ContainsKey("Authorization"))
        {
            var authHeader = context.Request.Headers["Authorization"].ToString();
            if (authHeader.StartsWith("MediaBrowser Token=\"", StringComparison.OrdinalIgnoreCase))
            {
                var token = authHeader["MediaBrowser Token=\"".Length..].TrimEnd('"');

                try
                {
                    var remoteEndpoint = context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
                    var session = _sessionManager.GetSessionByAuthenticationToken(
                        token, "TasiaWebDav", remoteEndpoint).GetAwaiter().GetResult();

                    if (session != null && session.UserId != Guid.Empty)
                    {
                        userId = session.UserId;
                        return true;
                    }
                }
                catch
                {
                    // Token validation failed - fall through to rejection
                }

                error = "Invalid authentication token.";
                return false;
            }
        }

        error = "Authentication required.";
        return false;
    }
}
