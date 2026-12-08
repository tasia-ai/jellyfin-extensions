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
[Authorize]
public class WebDavStreamingController : ControllerBase
{
    private readonly ConnectionManager _connectionManager;
    private readonly LibraryScanner _libraryScanner;
    private readonly IWebDavAuthorization _authorization;

    public WebDavStreamingController(
        ConnectionManager connectionManager,
        LibraryScanner libraryScanner,
        IWebDavAuthorization authorization)
    {
        _connectionManager = connectionManager;
        _libraryScanner = libraryScanner;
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
    [HttpGet("stream/{connectionId}/{*filePath}")]
    public async Task<IActionResult> Stream(
        Guid connectionId,
        string filePath,
        [FromQuery] string mediaItemId,
        CancellationToken cancellationToken)
    {
        // Authorize the request against Jellyfin's user/library permission model.
        if (!_authorization.CanAccessStream(HttpContext, connectionId, mediaItemId, out var userId, out var error))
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
            using var client = _connectionManager.GetClient(connection);
            var range = Request.Headers.Range.ToString();
            var (stream, contentLength, supportsRange) = await client.GetRangeStreamAsync(
                relativePath, range, cancellationToken).ConfigureAwait(false);

            // Build the response.
            var result = new FileStreamResult(stream, "application/octet-stream")
            {
                EnableRangeProcessing = supportsRange,
                FileDownloadName = System.IO.Path.GetFileName(relativePath)
            };

            if (contentLength.HasValue)
            {
                result.EnableRangeProcessing = true;
                Response.Headers.ContentLength = contentLength.Value;
                Response.Headers.AcceptRanges = "bytes";
            }

            // Do not cache streaming responses.
            Response.Headers.CacheControl = "no-store";
            Response.Headers.Append("X-Content-Type-Options", "nosniff");

            return result;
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
    [HttpGet("probe/{connectionId}/{*filePath}")]
    public async Task<IActionResult> Probe(
        Guid connectionId,
        string filePath,
        [FromQuery] string mediaItemId,
        CancellationToken cancellationToken)
    {
        if (!_authorization.CanAccessStream(HttpContext, connectionId, mediaItemId, out _, out var error))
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
            using var client = _connectionManager.GetClient(connection);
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

    private static string Sanitize(Exception ex)
    {
        var msg = ex.Message;
        return msg.Length > 300 ? msg.Substring(0, 300) + "..." : msg;
    }
}
