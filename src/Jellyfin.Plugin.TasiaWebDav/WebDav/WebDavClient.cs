using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Models;

namespace Jellyfin.Plugin.TasiaWebDav.WebDav;

/// <summary>
/// A WebDAV client supporting Basic and Digest authentication, anonymous access,
/// custom headers, token authentication, retries, timeouts and Range requests.
/// </summary>
public class WebDavClient : IDisposable
{
    private readonly CredentialProtector _credentials;
    private readonly HttpClient _httpClient;
    private readonly HttpClient _streamingClient;
    private readonly WebDavConnection _connection;
    private readonly bool _disposeHttpClient;

    private static readonly Regex NonAsciiPathRegex = new(@"[^\u0000-\u007F]", RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of the <see cref="WebDavClient"/> class.
    /// </summary>
    /// <param name="connection">The WebDAV connection configuration.</param>
    /// <param name="httpClient">An optional shared HttpClient.</param>
    /// <param name="credentials">Jellyfin data directory credential store.</param>
    public WebDavClient(WebDavConnection connection, HttpClient? httpClient = null, CredentialProtector? credentials = null)
    {
        _connection = connection;
        _credentials = credentials ?? CredentialProtector.Current;
        if (httpClient != null)
        {
            _httpClient = httpClient;
            _disposeHttpClient = false;
        }
        else
        {
            _httpClient = CreateHttpClient(TimeSpan.FromSeconds(connection.ConnectionTimeoutSeconds));
            _disposeHttpClient = true;
        }

        // Streaming gets its own client without a timeout: media bodies can be
        // gigabytes and must stream, not buffer (the shared client's timeout
        // would abort open-ended/full-body reads such as ffprobe's first request).
        _streamingClient = CreateHttpClient(Timeout.InfiniteTimeSpan, allowRedirects: true);

        SetDefaultHeaders(_httpClient);
        SetDefaultHeaders(_streamingClient);
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout, bool allowRedirects = false)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = allowRedirects,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = ValidateServerCertificate
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    /// <summary>
    /// Gets the connection associated with this client.
    /// </summary>
    public WebDavConnection Connection => _connection;

    private void SetDefaultHeaders(HttpClient client)
    {
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("Accept", "*/*");
        client.DefaultRequestHeaders.Add("Depth", "1");
        client.DefaultRequestHeaders.Add("User-Agent", "Tasia-WebDAV/1.0 (Jellyfin Plugin)");

        if (!string.IsNullOrEmpty(_connection.CustomHeadersJson))
        {
            try
            {
                var headers = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(_connection.CustomHeadersJson);
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
            }
            catch
            {
                // Ignore malformed custom headers.
            }
        }

    }

    private static bool ValidateServerCertificate(HttpRequestMessage message, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate,
        System.Security.Cryptography.X509Certificates.X509Chain? chain, System.Net.Security.SslPolicyErrors sslPolicyErrors)
    {
        // Validate the certificate chain. Allow self-signed only if explicitly needed;
        // here we enforce standard validation to protect against MITM.
        return sslPolicyErrors == System.Net.Security.SslPolicyErrors.None;
    }

    /// <summary>
    /// Builds the absolute URL for a remote path, applying URL encoding and path-traversal protection.
    /// </summary>
    /// <param name="relativePath">The relative path from the connection base path.</param>
    /// <returns>The absolute URL.</returns>
    public string BuildUrl(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            relativePath = "/";
        }

        // Path traversal protection: reject any '..' segments.
        var segments = relativePath.Split('/');
        var cleaned = new List<string>();
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                throw new InvalidOperationException("Path traversal is not allowed.");
            }
            if (!string.IsNullOrEmpty(seg) && seg != ".")
            {
                cleaned.Add(seg);
            }
        }

        var encodedPath = string.Join("/", cleaned.Select(Uri.EscapeDataString));
        var baseUrl = _connection.EffectiveUrl.TrimEnd('/');
        var remotePath = _connection.RemotePath.TrimStart('/').TrimEnd('/');
        var fullPath = string.IsNullOrEmpty(remotePath)
            ? "/" + encodedPath
            : "/" + remotePath + "/" + encodedPath;

        return baseUrl + fullPath;
    }

    /// <summary>
    /// Performs a WebDAV PROPFIND request to enumerate a directory.
    /// </summary>
    /// <param name="relativePath">The relative directory path.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="depth">The WebDAV depth header (0, 1, or infinity).</param>
    /// <returns>The parsed WebDAV items.</returns>
    public async Task<List<WebDavItem>> PropfindAsync(string relativePath, CancellationToken cancellationToken, string depth = "1")
    {
        var url = BuildUrl(relativePath).TrimEnd('/') + "/";
        using var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), url);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

        var propfindXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<D:propfind xmlns:D=""DAV:"">
  <D:prop>
    <D:resourcetype />
    <D:getcontentlength />
    <D:getlastmodified />
    <D:getetag />
    <D:getcontenttype />
    <D:displayname />
  </D:prop>
</D:propfind>";

        request.Content = new StringContent(propfindXml, Encoding.UTF8, "application/xml");
        request.Headers.TryAddWithoutValidation("Depth", depth);

        using var response = await SendWithAuthAndRetryAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var offered = string.Join(", ", response.Headers.WwwAuthenticate.Select(h => h.Scheme).Distinct());
            var mode = _connection.AuthenticationType == AuthType.None
                ? (!string.IsNullOrEmpty(_connection.EncryptedBearerToken) ? "Bearer" :
                    _httpClient.DefaultRequestHeaders.Authorization?.Scheme ?? "Anonymous")
                : _connection.AuthenticationType.ToString();
            var hint = mode == "Anonymous" ? "Select the authentication method required by your provider in Edit."
                : "Check the account, app password or token, and the WebDAV base path in Edit.";
            throw new HttpRequestException($"WebDAV 401: server rejected {mode}. " +
                (offered.Length > 0 ? $"Server offers {offered}. " : "") + hint, null, HttpStatusCode.Unauthorized);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = $"WebDAV server returned {(int)response.StatusCode} {response.ReasonPhrase} for {url}. "
                + "Check the server URL (including any WebDAV base path such as /dav or /remote.php/dav) and the remote base path.";
            throw new HttpRequestException(status);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        return ParsePropfindResponse(body, url);
    }

    /// <summary>
    /// Retrieves media file metadata (size, last modified, ETag) via a HEAD request.
    /// </summary>
    /// <param name="relativePath">The relative file path.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The WebDAV item with metadata.</returns>
    public async Task<WebDavItem> GetFileMetadataAsync(string relativePath, CancellationToken cancellationToken)
    {
        var url = BuildUrl(relativePath);
        var request = new HttpRequestMessage(HttpMethod.Head, url);

        var response = await SendWithAuthAndRetryAsync(request, cancellationToken).ConfigureAwait(false);

        return new WebDavItem
        {
            Href = url,
            Name = System.IO.Path.GetFileName(relativePath),
            IsCollection = false,
            ContentLength = response.Content.Headers.ContentLength,
            LastModified = response.Content.Headers.LastModified,
            ETag = response.Headers.ETag?.ToString(),
            ContentType = response.Content.Headers.ContentType?.MediaType,
            RelativePath = relativePath
        };
    }

    /// <summary>
    /// Downloads a byte range of a remote file for streaming.
    /// </summary>
    /// <param name="relativePath">The relative file path.</param>
    /// <param name="range">The HTTP Range header value (e.g. "bytes=0-1023").</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stream and total content length.</returns>
    public async Task<(Stream Stream, long? ContentLength, bool SupportsRange, string? ContentRange, int StatusCode)> GetRangeStreamAsync(
        string relativePath, string? range, CancellationToken cancellationToken)
    {
        var url = BuildUrl(relativePath);
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (!string.IsNullOrEmpty(range))
        {
            // Pass the client's Range through unchanged (prefix, open-ended and
            // suffix ranges). Parsing/rebuilding it here broke ffprobe seeking:
            // suffix ranges (bytes=-65536, used to read the moov atom at the end
            // of MP4 files) did not match the parser and produced an empty
            // "Range: bytes=" header, which the server answers with HTTP 416.
            request.Headers.TryAddWithoutValidation("Range", range.Trim());
        }

        var response = await SendWithAuthAndRetryAsync(
            request, cancellationToken, _streamingClient, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = $"WebDAV server returned {(int)response.StatusCode} {response.ReasonPhrase} for the requested media file.";
            throw new HttpRequestException(status);
        }

        bool supportsRange = response.Headers.AcceptRanges.Contains("bytes") ||
                             response.StatusCode == System.Net.HttpStatusCode.PartialContent;

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        // Some servers (observed with gd) ignore the end of a bounded range for
        // large offsets and stream to EOF. Players validate Content-Range and
        // fail seeking on the mismatch, so enforce the requested slice here:
        // wrap the stream with a byte limit and report the requested length.
        // The upstream length may only be present in Content-Range (chunked
        // responses carry no Content-Length), so derive it from there too.
        long? contentLength = response.Content.Headers.ContentLength;
        string? contentRange = response.Content.Headers.ContentRange?.ToString();
        long? effectiveLength = contentLength ?? ParseRangeLength(contentRange);
        long? streamLimit = null;
        if (TryParseRange(range, out var reqStart, out var reqEnd)
            && reqStart.HasValue && reqEnd.HasValue && reqEnd.Value >= reqStart.Value)
        {
            var requestedCount = reqEnd.Value - reqStart.Value + 1;
            if (requestedCount > 0 && effectiveLength.HasValue && effectiveLength.Value > requestedCount)
            {
                streamLimit = requestedCount;
                contentLength = requestedCount;
                var total = ParseRangeTotal(contentRange);
                contentRange = total.HasValue ? $"bytes {reqStart.Value}-{reqEnd.Value}/{total.Value}" : null;
            }
        }

        if (!contentLength.HasValue)
        {
            contentLength = effectiveLength;
        }

        return (
            new ResponseOwnedStream(stream, response, streamLimit),
            contentLength,
            supportsRange,
            contentRange,
            (int)response.StatusCode);
    }

    /// <summary>
    /// Parses a single-range Range header value ("bytes=start-end", "bytes=start-"
    /// or a suffix range). Multi-range values return <see langword="false"/>.
    /// </summary>
    public static bool TryParseRange(string? range, out long? start, out long? end)
    {
        start = null;
        end = null;
        if (string.IsNullOrWhiteSpace(range))
        {
            return false;
        }

        var trimmed = range.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = trimmed["bytes=".Length..].Trim();
        if (spec.Contains(','))
        {
            return false;
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();
        if (left.Length == 0)
        {
            return false; // Suffix range: passed through unchanged.
        }

        if (!long.TryParse(left, out var parsedStart))
        {
            return false;
        }

        start = parsedStart;
        if (right.Length == 0)
        {
            return true; // Open-ended.
        }

        if (!long.TryParse(right, out var parsedEnd))
        {
            return false;
        }

        end = parsedEnd;
        return true;
    }

    private static long? ParseRangeTotal(string? contentRange)
    {
        if (string.IsNullOrEmpty(contentRange))
        {
            return null;
        }

        var slash = contentRange.LastIndexOf('/');
        if (slash < 0 || slash == contentRange.Length - 1)
        {
            return null;
        }

        return long.TryParse(contentRange[(slash + 1)..].Trim(), out var total) ? total : null;
    }

    private static long? ParseRangeLength(string? contentRange)
    {
        // "bytes <start>-<end>/<total>" -> <end>-<start>+1
        if (string.IsNullOrEmpty(contentRange))
        {
            return null;
        }

        var space = contentRange.IndexOf(' ');
        var dash = contentRange.IndexOf('-', space + 1);
        var slash = contentRange.IndexOf('/', dash + 1);
        if (space < 0 || dash <= space || slash <= dash)
        {
            return null;
        }

        if (long.TryParse(contentRange.AsSpan(space + 1, dash - space - 1).Trim(), out var start)
            && long.TryParse(contentRange.AsSpan(dash + 1, slash - dash - 1).Trim(), out var end)
            && end >= start)
        {
            return end - start + 1;
        }

        return null;
    }

    /// <summary>
    /// Stream wrapper that disposes the owning <see cref="HttpResponseMessage"/>
    /// together with the body stream (required for ResponseHeadersRead streaming).
    /// </summary>
    private sealed class ResponseOwnedStream : Stream
    {
        private readonly Stream _inner;
        private readonly HttpResponseMessage _response;
        private readonly long? _limitLength;
        private long? _remaining;

        public ResponseOwnedStream(Stream inner, HttpResponseMessage response, long? limit = null)
        {
            _inner = inner;
            _response = response;
            _remaining = limit;
            _limitLength = limit;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _limitLength ?? _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        private int CapCount(int count)
        {
            if (_remaining.HasValue)
            {
                if (_remaining.Value <= 0)
                {
                    return 0;
                }

                count = (int)Math.Min(count, _remaining.Value);
            }

            return count;
        }

        private void Consume(int read)
        {
            if (_remaining.HasValue)
            {
                _remaining -= read;
            }
        }

        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, CapCount(count));
            Consume(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = _inner.Read(buffer[..CapCount(buffer.Length)]);
            Consume(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await _inner.ReadAsync(buffer, offset, CapCount(count), cancellationToken).ConfigureAwait(false);
            Consume(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var capped = CapCount(buffer.Length);
            var read = await _inner.ReadAsync(buffer[..capped], cancellationToken).ConfigureAwait(false);
            Consume(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _response.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            _response.Dispose();
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tests the connection by PROPFINDing the configured base path.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the connection succeeded.</returns>
    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken)
    {
        await PropfindAsync("/", cancellationToken, depth: "0").ConfigureAwait(false);
        return true;
    }

    private async Task<HttpResponseMessage> SendWithAuthAndRetryAsync(
        HttpRequestMessage request, CancellationToken cancellationToken,
        HttpClient? client = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var httpClient = client ?? _httpClient;
        var method = request.Method;
        var uri = request.RequestUri ?? throw new InvalidOperationException("WebDAV request URI is missing.");

        string? bodyText = null;
        string? bodyContentType = null;
        if (request.Content != null)
        {
            bodyText = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            bodyContentType = request.Content.Headers.ContentType?.ToString();
        }

        var templateHeaders = request.Headers
            .Select(h => new KeyValuePair<string, string[]>(h.Key, h.Value.ToArray()))
            .ToList();

        // HttpRequestMessage instances cannot be sent twice, so every attempt gets
        // a fresh message (retries, Digest challenge replay and Range requests).
        HttpRequestMessage CreateMessage()
        {
            var message = new HttpRequestMessage(method, uri);
            if (bodyText != null)
            {
                message.Content = new StringContent(bodyText, Encoding.UTF8, "application/xml");
                if (bodyContentType != null &&
                    System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(bodyContentType, out var parsedType))
                {
                    message.Content.Headers.ContentType = parsedType;
                }
            }

            foreach (var header in templateHeaders)
            {
                message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return message;
        }

        var lastException = default(Exception?);
        var attempts = _connection.MaxRetryAttempts > 0 ? _connection.MaxRetryAttempts : 1;
        string? digestAuthorization = null;
        var digestHandled = false;
        var redirects = 0;
        var rateLimitWaits = 0;

        for (var i = 0; i < attempts; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var message = CreateMessage();
            if (digestAuthorization == null)
            {
                ApplyAuthentication(message);
            }
            else
            {
                message.Headers.TryAddWithoutValidation("Authorization", digestAuthorization);
            }

            HttpResponseMessage response;
            try
            {
                response = await httpClient.SendAsync(message, completion, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
                await DelayBeforeRetryAsync(i, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Directory redirects must preserve PROPFIND, its body and credentials.
            // Never replay custom headers or credentials to a different origin.
            if (httpClient == _httpClient && (int)response.StatusCode is 301 or 302 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || !Uri.TryCreate(uri, location, out var next) ||
                    next.Scheme != uri.Scheme || next.IdnHost != uri.IdnHost || next.Port != uri.Port ||
                    next.UserInfo.Length != 0)
                    throw new HttpRequestException("WebDAV redirected to another origin. Enter the final WebDAV URL directly in Edit.");
                if (++redirects > 4) throw new HttpRequestException("Too many WebDAV redirects. Check the base path.");
                uri = next;
                digestHandled = false;
                digestAuthorization = null;
                i--;
                continue;
            }

            // Digest needs one extra round trip: read the challenge, then replay with credentials.
            if (response.StatusCode == HttpStatusCode.Unauthorized &&
                _connection.AuthenticationType == AuthType.Digest &&
                !digestHandled)
            {
                var challenge = response.Headers.WwwAuthenticate
                    .FirstOrDefault(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase))?.Parameter;
                response.Dispose();
                if (challenge == null)
                {
                    throw new HttpRequestException("WebDAV 401: Digest is selected but the server did not offer Digest. Check the authentication method and WebDAV endpoint in Edit.");
                }

                using var digestRequest = CreateMessage();
                ApplyDigestAuthentication(digestRequest, challenge, httpClient.DefaultRequestHeaders);
                digestAuthorization = digestRequest.Headers.Authorization?.ToString();
                digestHandled = true;
                i--; // The extra replay does not consume a retry.
                continue;
            }

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            // Rate limiting: wait exactly as long as the server asks, then retry.
            if (response.StatusCode == (HttpStatusCode)429 && rateLimitWaits < 5)
            {
                var wait = GetRateLimitWait(response);
                response.Dispose();
                rateLimitWaits++;
                i--;
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Non-retryable statuses are returned as-is for the caller to interpret.
            if (response.StatusCode == HttpStatusCode.NotFound ||
                response.StatusCode == HttpStatusCode.Forbidden ||
                response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return response;
            }

            lastException = new HttpRequestException($"HTTP {(int)response.StatusCode} {response.StatusCode}");
            response.Dispose();
            await DelayBeforeRetryAsync(i, cancellationToken).ConfigureAwait(false);
        }

        throw lastException ?? new InvalidOperationException("WebDAV request failed after retries.");
    }

    private static TimeSpan GetRateLimitWait(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta > TimeSpan.FromMinutes(16) ? TimeSpan.FromMinutes(16) : delta;
        }

        if (response.Headers.TryGetValues("ratelimit-reset", out var resetValues) &&
            int.TryParse(resetValues.FirstOrDefault(), out var resetSeconds) && resetSeconds > 0)
        {
            return TimeSpan.FromSeconds(Math.Min(resetSeconds + 2, 16 * 60));
        }

        return TimeSpan.FromSeconds(30);
    }

    private static Task DelayBeforeRetryAsync(int attempt, CancellationToken cancellationToken)
    {
        var seconds = Math.Min(Math.Pow(2, attempt), 10);
        return Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
    }

    private void ApplyAuthentication(HttpRequestMessage request)
    {
        switch (_connection.AuthenticationType)
        {
            case AuthType.Basic:
                ApplyBasicAuthentication(request);
                break;
            case AuthType.Digest:
                // Digest requires a challenge; initial request is sent without Authorization.
                // The server responds 401 with a Digest challenge, then we retry.
                break;
            case AuthType.None:
            default:
                if (!string.IsNullOrEmpty(_connection.EncryptedBearerToken))
                {
                    var token = _credentials.Decrypt(_connection.EncryptedBearerToken)
                        ?? throw new InvalidOperationException("Saved WebDAV token is unreadable. Re-enter it in Edit and save.");
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                }
                break;
        }
    }

    private string ReadPassword()
    {
        if (string.IsNullOrEmpty(_connection.Username))
            throw new InvalidOperationException("WebDAV username is missing. Enter it in Edit and save.");
        if (string.IsNullOrEmpty(_connection.EncryptedPassword))
            throw new InvalidOperationException("WebDAV password is missing. Enter it in Edit and save.");
        return _credentials.Decrypt(_connection.EncryptedPassword)
            ?? throw new InvalidOperationException("Saved WebDAV password is unreadable. Re-enter it in Edit and save.");
    }

    private void ApplyBasicAuthentication(HttpRequestMessage request)
    {
        var password = ReadPassword();

        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_connection.Username}:{password}"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", token);
    }

    private void ApplyDigestAuthentication(HttpRequestMessage request, string challenge,
        System.Net.Http.Headers.HttpRequestHeaders defaultHeaders)
    {
        var password = ReadPassword();

        var parameters = ParseDigestChallenge(challenge);
        var method = request.Method.Method;
        var uri = request.RequestUri?.PathAndQuery ?? "/";

        var ha1 = Md5Hex($"{_connection.Username}:{parameters["realm"]}:{password}");
        var ha2 = Md5Hex($"{method}:{uri}");
        var nonceCount = "00000001";
        var cnonce = Guid.NewGuid().ToString("N").Substring(0, 16);
        var responseHash = Md5Hex($"{ha1}:{parameters["nonce"]}:{nonceCount}:{cnonce}:{parameters["qop"]}:{ha2}");

        var auth = $"Digest username=\"{_connection.Username}\", realm=\"{parameters["realm"]}\", " +
                   $"nonce=\"{parameters["nonce"]}\", uri=\"{uri}\", " +
                   $"algorithm={parameters.GetValueOrDefault("algorithm", "MD5")}, " +
                   $"qop={parameters["qop"]}, nc={nonceCount}, cnonce=\"{cnonce}\", " +
                   $"response=\"{responseHash}\"";

        if (parameters.ContainsKey("opaque"))
        {
            auth += $", opaque=\"{parameters["opaque"]}\"";
        }

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Digest", auth);
    }

    private static Dictionary<string, string> ParseDigestChallenge(string challenge)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(challenge, @"(\w+)=(?:""([^""]*)""|([^,]*))"))
        {
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            result[m.Groups[1].Value] = value;
        }
        return result;
    }

    private static string Md5Hex(string input)
    {
        using var md5 = MD5.Create();
        var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(input));
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    private List<WebDavItem> ParsePropfindResponse(string body, string requestUrl)
    {
        var items = new List<WebDavItem>();
        try
        {
            var doc = XDocument.Parse(body);
            var ns = XNamespace.Get("DAV:");
            if (doc.Root?.Name != ns + "multistatus" || !doc.Root.Elements(ns + "response").Any())
            {
                throw new InvalidDataException("Expected a WebDAV multistatus directory listing.");
            }
            var basePath = Uri.UnescapeDataString(new Uri(BuildUrl(string.Empty)).AbsolutePath).TrimEnd('/');
            var requestUri = new Uri(requestUrl.TrimEnd('/') + "/");
            var requestedPath = Uri.UnescapeDataString(requestUri.AbsolutePath).TrimEnd('/');
            foreach (var response in doc.Descendants(ns + "response"))
            {
                var href = response.Element(ns + "href")?.Value;
                if (string.IsNullOrEmpty(href))
                {
                    continue;
                }

                // Resolve absolute URLs and absolute paths (most servers) or relative hrefs.
                if (!Uri.TryCreate(requestUri, href, out var itemUri))
                {
                    continue;
                }

                var itemPath = Uri.UnescapeDataString(itemUri.AbsolutePath).TrimEnd('/');
                string relativePath;
                if (itemPath.Length == 0 ||
                    string.Equals(itemPath, requestedPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(itemPath, basePath, StringComparison.OrdinalIgnoreCase))
                {
                    // The listing's own entry (the requested directory or the connection root).
                    relativePath = string.Empty;
                }
                else if (itemPath.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase))
                {
                    relativePath = itemPath.Substring(basePath.Length + 1);
                }
                else
                {
                    // Outside the configured base path: keep the server path so it stays visible.
                    relativePath = itemPath.TrimStart('/');
                }

                var prop = new XElement(ns + "prop", response.Elements(ns + "propstat")
                    .Where(x => x.Element(ns + "status") is not { } status || status.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .ElementAtOrDefault(1)?.StartsWith("2", StringComparison.Ordinal) == true)
                    .Elements(ns + "prop").Elements());
                if (!prop.HasElements && relativePath.Length == 0)
                {
                    throw new InvalidDataException("WebDAV returned an item without readable properties.");
                }

                var resourcetype = prop.Element(ns + "resourcetype");
                bool isCollection = resourcetype?.Element(ns + "collection") != null
                    || itemUri.AbsolutePath.EndsWith("/", StringComparison.Ordinal)
                    || string.Equals(prop.Element(ns + "getcontenttype")?.Value, "httpd/unix-directory", StringComparison.OrdinalIgnoreCase);

                var nameSource = relativePath.Length > 0 ? relativePath : basePath;
                var name = System.IO.Path.GetFileName(nameSource);
                if (string.IsNullOrEmpty(name))
                {
                    name = "/";
                }

                var item = new WebDavItem
                {
                    Href = href,
                    Unreadable = !prop.HasElements,
                    Name = name,
                    IsCollection = isCollection,
                    RelativePath = relativePath
                };

                var len = prop?.Element(ns + "getcontentlength")?.Value;
                if (long.TryParse(len, out var contentLength))
                {
                    item.ContentLength = contentLength;
                }

                var mod = prop?.Element(ns + "getlastmodified")?.Value;
                if (DateTimeOffset.TryParse(mod, out var lastModified))
                {
                    item.LastModified = lastModified;
                }

                item.ETag = prop?.Element(ns + "getetag")?.Value;
                item.ContentType = prop?.Element(ns + "getcontenttype")?.Value;

                items.Add(item);
            }
        }
        catch (System.Xml.XmlException ex)
        {
            throw new InvalidDataException("Malformed WebDAV directory listing.", ex);
        }

        return items;
    }

    public void Dispose()
    {
        if (_disposeHttpClient)
        {
            _httpClient.Dispose();
        }

        _streamingClient.Dispose();
    }
}
