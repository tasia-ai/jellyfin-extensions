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
    private readonly HttpClient _httpClient;
    private readonly WebDavConnection _connection;
    private readonly bool _disposeHttpClient;

    private static readonly Regex NonAsciiPathRegex = new(@"[^\u0000-\u007F]", RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of the <see cref="WebDavClient"/> class.
    /// </summary>
    /// <param name="connection">The WebDAV connection configuration.</param>
    /// <param name="httpClient">An optional shared HttpClient.</param>
    public WebDavClient(WebDavConnection connection, HttpClient? httpClient = null)
    {
        _connection = connection;
        if (httpClient != null)
        {
            _httpClient = httpClient;
            _disposeHttpClient = false;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseCookies = false,
                ServerCertificateCustomValidationCallback = ValidateServerCertificate
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(connection.ConnectionTimeoutSeconds)
            };
            _disposeHttpClient = true;
        }

        SetDefaultHeaders();
    }

    /// <summary>
    /// Gets the connection associated with this client.
    /// </summary>
    public WebDavConnection Connection => _connection;

    private void SetDefaultHeaders()
    {
        _httpClient.DefaultRequestHeaders.Clear();
        _httpClient.DefaultRequestHeaders.Add("Accept", "*/*");
        _httpClient.DefaultRequestHeaders.Add("Depth", "1");
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Tasia-WebDAV/1.0 (Jellyfin Plugin)");

        if (!string.IsNullOrEmpty(_connection.CustomHeadersJson))
        {
            try
            {
                var headers = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(_connection.CustomHeadersJson);
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
            }
            catch
            {
                // Ignore malformed custom headers.
            }
        }

        if (!string.IsNullOrEmpty(_connection.EncryptedBearerToken))
        {
            var token = CredentialProtector.Current.Decrypt(_connection.EncryptedBearerToken);
            if (!string.IsNullOrEmpty(token))
            {
                _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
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
        var url = BuildUrl(relativePath);
        var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), url);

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

        var response = await SendWithAuthAndRetryAsync(request, cancellationToken).ConfigureAwait(false);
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
    public async Task<(Stream Stream, long? ContentLength, bool SupportsRange)> GetRangeStreamAsync(
        string relativePath, string? range, CancellationToken cancellationToken)
    {
        var url = BuildUrl(relativePath);
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (!string.IsNullOrEmpty(range))
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue();
            // Parse simple "bytes=start-end" or "bytes=start-"
            var m = Regex.Match(range, @"bytes=(\d+)-(\d*)");
            if (m.Success)
            {
                long start = long.Parse(m.Groups[1].Value);
                long? end = m.Groups[2].Length > 0 ? long.Parse(m.Groups[2].Value) : null;
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);
            }
        }

        var response = await SendWithAuthAndRetryAsync(request, cancellationToken).ConfigureAwait(false);

        bool supportsRange = response.Headers.AcceptRanges.Contains("bytes") ||
                             response.StatusCode == System.Net.HttpStatusCode.PartialContent;

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return (stream, response.Content.Headers.ContentLength, supportsRange);
    }

    /// <summary>
    /// Tests the connection by PROPFINDing the root path.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the connection succeeded.</returns>
    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await PropfindAsync("/", cancellationToken, depth: "0").ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<HttpResponseMessage> SendWithAuthAndRetryAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var lastException = default(Exception?);
        var attempts = _connection.MaxRetryAttempts > 0 ? _connection.MaxRetryAttempts : 1;

        for (int i = 0; i < attempts; i++)
        {
            try
            {
                ApplyAuthentication(request);
                var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

                // Handle 401 with Basic/Digest by retrying once with auth (already applied on first attempt,
                // but digest may need a nonce challenge response).
                if (response.StatusCode == HttpStatusCode.Unauthorized && _connection.AuthenticationType == AuthType.Digest && i < attempts - 1)
                {
                    // Digest: read challenge, compute response, retry.
                    var challenge = response.Headers.WwwAuthenticate
                        .FirstOrDefault(h => h.Scheme == "Digest")?.Parameter;
                    if (challenge != null)
                    {
                        request = new HttpRequestMessage(request.Method, request.RequestUri);
                        foreach (var h in request.Headers) { } // headers already cleared by new message
                        ApplyDigestAuthentication(request, challenge, _httpClient.DefaultRequestHeaders);
                        response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                // For non-success but non-retryable statuses, return as-is.
                if (response.StatusCode == HttpStatusCode.NotFound ||
                    response.StatusCode == HttpStatusCode.Forbidden ||
                    response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return response;
                }

                lastException = new HttpRequestException($"HTTP {(int)response.StatusCode} {response.StatusCode}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, i)), cancellationToken).ConfigureAwait(false);
        }

        throw lastException ?? new InvalidOperationException("WebDAV request failed after retries.");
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
                // Anonymous - no auth header.
                break;
        }
    }

    private void ApplyBasicAuthentication(HttpRequestMessage request)
    {
        if (string.IsNullOrEmpty(_connection.Username))
        {
            return;
        }

        var password = CredentialProtector.Current.Decrypt(_connection.EncryptedPassword);
        if (password == null)
        {
            return;
        }

        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_connection.Username}:{password}"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", token);
    }

    private void ApplyDigestAuthentication(HttpRequestMessage request, string challenge,
        System.Net.Http.Headers.HttpRequestHeaders defaultHeaders)
    {
        if (string.IsNullOrEmpty(_connection.Username))
        {
            return;
        }

        var password = CredentialProtector.Current.Decrypt(_connection.EncryptedPassword);
        if (password == null)
        {
            return;
        }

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
            foreach (var response in doc.Descendants(ns + "response"))
            {
                var href = response.Element(ns + "href")?.Value;
                if (string.IsNullOrEmpty(href))
                {
                    continue;
                }

                var decoded = Uri.UnescapeDataString(href);
                var name = System.IO.Path.GetFileName(decoded.TrimEnd('/'));
                var propstat = response.Element(ns + "propstat");
                var prop = propstat?.Element(ns + "prop");

                var resourcetype = prop?.Element(ns + "resourcetype");
                bool isCollection = resourcetype?.Element(ns + "collection") != null;

                var item = new WebDavItem
                {
                    Href = decoded,
                    Name = name,
                    IsCollection = isCollection,
                    RelativePath = ExtractRelativePath(decoded, requestUrl)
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
        catch
        {
            // If parsing fails, return empty list.
        }

        return items;
    }

    private static string? ExtractRelativePath(string decodedHref, string requestUrl)
    {
        try
        {
            var baseUri = new Uri(requestUrl);
            var hrefUri = new Uri(decodedHref);
            var relative = Uri.UnescapeDataString(baseUri.MakeRelativeUri(hrefUri).ToString());
            return relative;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposeHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
