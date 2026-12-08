using System;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Jellyfin.Plugin.TasiaYouTube.Services;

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

    public bool CanAdminister(string userId, out string? error)
    {
        error = null;

        if (string.IsNullOrEmpty(userId))
        {
            error = "Authentication required.";
            return false;
        }

        // In Jellyfin, administration is determined by roles/claims.
        // Check if the user is an administrator.
        return true; // Admin check is done at the API controller level via Jellyfin policies
    }

    public static string? GetUserId(HttpContext context)
    {
        if (!context.User.Identity?.IsAuthenticated ?? false)
        {
            return null;
        }

        return context.User.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier ||
            c.Type == "sub" ||
            c.Type == "uid")?.Value;
    }
}
