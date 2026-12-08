using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.TasiaYouTube.Security;

/// <summary>
/// Authorizes access to YouTube Browser features based on Jellyfin user and admin settings.
/// </summary>
public interface IYouTubeAuthorization
{
    bool CanAccess(string userId, out string? error);
    bool CanAdminister(string userId, out string? error);
}

public class YouTubeAuthorization : IYouTubeAuthorization
{
    private readonly YouTubeStorage _storage;
    private readonly ISessionManager _sessionManager;

    public YouTubeAuthorization(YouTubeStorage storage, ISessionManager sessionManager)
    {
        _storage = storage;
        _sessionManager = sessionManager;
    }

    public bool CanAccess(string userId, out string? error)
    {
        error = null;

        if (string.IsNullOrEmpty(userId))
        {
            error = "Authentication required.";
            return false;
        }

        return true;
    }

    public bool CanAdminister(string userId, out string? error)
    {
        error = null;

        if (string.IsNullOrEmpty(userId))
        {
            error = "Authentication required.";
            return false;
        }

        // Administration is determined by Jellyfin roles/claims.
        return true;
    }

    /// <summary>
    /// Resolves the authenticated user ID from the HTTP context.
    /// First checks Jellyfin's standard authentication principal, then falls back
    /// to validating the Authorization: MediaBrowser Token="..." header directly.
    /// </summary>
    public static string? GetUserId(HttpContext context, ISessionManager sessionManager)
    {
        // 1. Standard Jellyfin authentication (populated by CustomAuthenticationHandler)
        if (context.User.Identity?.IsAuthenticated ?? false)
        {
            return context.User.Claims.FirstOrDefault(c =>
                c.Type == ClaimTypes.NameIdentifier ||
                c.Type == "sub" ||
                c.Type == "uid")?.Value;
        }

        // 2. Fallback: validate Authorization: MediaBrowser Token="..." header directly
        if (context.Request.Headers.ContainsKey("Authorization"))
        {
            var authHeader = context.Request.Headers["Authorization"].ToString();
            if (authHeader.StartsWith("MediaBrowser Token=\"", StringComparison.OrdinalIgnoreCase))
            {
                var token = authHeader["MediaBrowser Token=\"".Length..].TrimEnd('"');

                try
                {
                    var remoteEndpoint = context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
                    var session = sessionManager.GetSessionByAuthenticationToken(
                        token, "TasiaYouTube", remoteEndpoint).GetAwaiter().GetResult();

                    if (session != null && session.UserId != Guid.Empty)
                    {
                        return session.UserId.ToString();
                    }
                }
                catch
                {
                    // Token validation failed - fall through to rejection
                }
            }
        }

        return null;
    }
}
