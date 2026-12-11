using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaWebDav.Security;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.TasiaWebDav.Controllers;

/// <summary>
/// Authenticated streaming endpoint for WebDAV media.
/// Never exposes remote credentials in URLs or responses.
/// </summary>
[ApiController]
[Route("webdav")]
public class WebDavStreamingController : ControllerBase
{
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;
    private readonly StrmLibraryService _strmLibrary;
    private readonly IWebDavAuthorization _authorization;

    public WebDavStreamingController(
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner,
        StrmLibraryService strmLibrary,
        IWebDavAuthorization authorization)
    {
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
        _strmLibrary = strmLibrary;
        _authorization = authorization;
    }

    /// <summary>
    /// Streams a byte range of a WebDAV media file.
    /// Requires authentication and library access to the requested media item.
    /// </summary>
    /// <param name="connectionId">The WebDAV connection identifier.</param>
    /// <param name="filePath">The URL-encoded relative file path.</param>
    /// <param name="mediaItemId">The Jellyfin library item ID for permission validation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [AllowAnonymous]
    [HttpGet("stream/{connectionId}/{*filePath}")]
    [HttpHead("stream/{connectionId}/{*filePath}")]
    public async Task<IActionResult> Stream(
        Guid connectionId,
        string filePath,
        [FromQuery] string? mediaItemId,
        CancellationToken cancellationToken)
    {
        // Authorize the request against Jellyfin's user/library permission model,
        // or against the plugin's generated .strm stream token.
        if (!IsAuthorized(connectionId, mediaItemId, out var error))
        {
            return Unauthorized(new { error });
        }

        var connection = _connectionManager.GetConnection(connectionId);
        if (connection == null || !connection.IsEnabled)
        {
            return NotFound(new { error = "WebDAV connection not found or disabled." });
        }

        var relativePath = Uri.UnescapeDataString(filePath);

        // Path traversal protection.
        if (relativePath.Contains(".."))
        {
            return BadRequest(new { error = "Invalid file path." });
        }

        try
        {
            var client = _connectionManager.GetClient(connection);

            // HEAD (used by players/probers to learn size and range support):
            // answer from upstream metadata without opening a media stream.
            if (string.Equals(HttpContext.Request.Method, HttpMethod.Head.Method, StringComparison.OrdinalIgnoreCase))
            {
                var metadata = await client.GetFileMetadataAsync(relativePath, cancellationToken).ConfigureAwait(false);
                Response.ContentType = GetContentType(relativePath);
                Response.Headers.AcceptRanges = "bytes";
                if (metadata.ContentLength.HasValue)
                {
                    Response.ContentLength = metadata.ContentLength.Value;
                }

                return new EmptyResult();
            }

            var range = Request.Headers.Range.ToString();
            var (stream, contentLength, supportsRange, contentRange, statusCode) = await client.GetRangeStreamAsync(
                relativePath, range, cancellationToken).ConfigureAwait(false);

            // Pass the upstream range response through unchanged so media players and
            // ffprobe (used by the Jellyfin library scanner) get correct seeking.
            Response.StatusCode = statusCode;
            Response.ContentType = GetContentType(relativePath);
            Response.Headers.CacheControl = "no-store";
            Response.Headers.Append("X-Content-Type-Options", "nosniff");
            if (supportsRange)
            {
                Response.Headers.AcceptRanges = "bytes";
            }

            if (contentLength.HasValue)
            {
                Response.ContentLength = contentLength.Value;
            }

            if (!string.IsNullOrEmpty(contentRange))
            {
                Response.Headers.ContentRange = contentRange;
            }

            // Ranges are handled upstream (and enforced in the client when needed);
            // the result executor must not second-guess them.
            return new FileStreamResult(stream, GetContentType(relativePath)) { EnableRangeProcessing = false };
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = Sanitize(ex) });
        }
    }

    /// <summary>
    /// Probes a media file for stream metadata (used by Jellyfin media probing).
    /// Requires authentication and library access to the requested media item.
    /// </summary>
    /// <param name="connectionId">The WebDAV connection identifier.</param>
    /// <param name="filePath">The URL-encoded relative file path.</param>
    /// <param name="mediaItemId">The Jellyfin library item ID for permission validation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [AllowAnonymous]
    [HttpGet("probe/{connectionId}/{*filePath}")]
    public async Task<IActionResult> Probe(
        Guid connectionId,
        string filePath,
        [FromQuery] string? mediaItemId,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(connectionId, mediaItemId, out var error))
        {
            return Unauthorized(new { error });
        }

        var connection = _connectionManager.GetConnection(connectionId);
        if (connection == null || !connection.IsEnabled)
        {
            return NotFound(new { error = "WebDAV connection not found or disabled." });
        }

        var relativePath = Uri.UnescapeDataString(filePath);
        if (relativePath.Contains(".."))
        {
            return BadRequest(new { error = "Invalid file path." });
        }

        try
        {
            var client = _connectionManager.GetClient(connection);
            var metadata = await client.GetFileMetadataAsync(relativePath, cancellationToken).ConfigureAwait(false);

            return Ok(new
            {
                size = metadata.ContentLength,
                lastModified = metadata.LastModified,
                etag = metadata.ETag,
                contentType = metadata.ContentType
            });
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = Sanitize(ex) });
        }
    }

    private bool IsAuthorized(Guid connectionId, string? mediaItemId, out string? error)
    {
        // Generated .strm shortcuts carry a long-lived plugin token, because media
        // players fetch remote URLs without Jellyfin credentials.
        var streamToken = Request.Query["streamToken"].ToString();
        if (_strmLibrary.IsValidStreamToken(streamToken))
        {
            error = null;
            return true;
        }

        return _authorization.CanAccessStream(HttpContext, connectionId, mediaItemId ?? string.Empty, out _, out error);
    }

    private static string GetContentType(string path)
    {
        return System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".mov" => "video/quicktime",
            ".wmv" => "video/x-ms-wmv",
            ".ts" or ".m2ts" => "video/mp2t",
            ".mpg" or ".mpeg" => "video/mpeg",
            ".flv" => "video/x-flv",
            ".ogv" => "video/ogg",
            ".mp3" => "audio/mpeg",
            ".m4a" or ".aac" => "audio/mp4",
            ".flac" => "audio/flac",
            ".ogg" or ".opus" => "audio/ogg",
            ".wav" => "audio/wav",
            ".wma" => "audio/x-ms-wma",
            ".srt" => "application/x-subrip",
            ".vtt" => "text/vtt",
            ".ass" or ".ssa" => "text/x-ssa",
            _ => "application/octet-stream"
        };
    }

    private static string Sanitize(Exception ex)
    {
        var msg = ex.Message;
        return msg.Length > 300 ? msg.Substring(0, 300) + "..." : msg;
    }
}
