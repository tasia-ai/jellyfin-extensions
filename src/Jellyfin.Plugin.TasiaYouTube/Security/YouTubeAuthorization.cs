using System;
using System.Linq;
using System.Security.Claims;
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
    bool CanAdminister(HttpContext context, out string? error);
}

public class YouTubeAuthorization : IYouTubeAuthorization
{
    private readonly YouTubeStorage _storage;

    public YouTubeAuthorization(YouTubeStorage storage)
    {
        _storage = storage;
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

    public bool CanAdminister(HttpContext context, out string? error)
    {
        error = null;

        if (!context.User.Identity?.IsAuthenticated ?? false)
        {
            error = "Authentication required.";
            return false;
        }

        // Only administrators may configure the plugin.
        // Uses Jellyfin's supported UserRoles.Administrator claim.
        if (!context.User.IsInRole("Administrator"))
        {
            error = "Administrator access required.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Resolves the authenticated user ID from the HTTP context.
    /// Relies on Jellyfin's authentication middleware which populates context.User
    /// when the Authorization: MediaBrowser Token="..." header is present.
    /// No speculative token extraction from URL parameters, localStorage, or sessionStorage.
    /// </summary>
    public static string? GetUserId(HttpContext context)
    {
        if (!context.User.Identity?.IsAuthenticated ?? false)
        {
            return null;
        }

        return context.User.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier ||
            c.Type == "Jellyfin-UserId" ||
            c.Type == "sub" ||
            c.Type == "uid")?.Value;
    }
}
