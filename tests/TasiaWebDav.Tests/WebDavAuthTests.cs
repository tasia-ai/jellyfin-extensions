using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using Xunit;

namespace TasiaWebDav.Tests;

public class WebDavAuthTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Count++;
            return Task.FromResult(respond(message));
        }
    }

    private static WebDavConnection Basic() => new()
    {
        ServerUrl = "dav.example", RemotePath = "/media", Username = "user",
        AuthenticationType = AuthType.Basic, MaxRetryAttempts = 1,
        EncryptedPassword = CredentialProtector.Current.Encrypt("sample")
    };

    [Fact]
    public async Task DirectoryRedirectPreservesMethodAndBasicAuth()
    {
        var requests = new List<(string, string, string?)>();
        var handler = new Handler(r =>
        {
            requests.Add((r.Method.Method, r.RequestUri!.AbsolutePath, r.Headers.Authorization?.ToString()));
            return requests.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri("/media/other/", UriKind.Relative) } }
                : new HttpResponseMessage(HttpStatusCode.MultiStatus)
                {
                    Content = new StringContent("<multistatus xmlns='DAV:'><response><href>/media/other/file.mp4</href><propstat><prop><resourcetype/></prop></propstat></response></multistatus>")
                };
        });
        using var http = new HttpClient(handler);
        using var client = new WebDavClient(Basic(), http);
        Assert.Single(await client.PropfindAsync("folder", default));
        Assert.Equal(2, requests.Count);
        Assert.Equal("/media/folder/", requests[0].Item2);
        Assert.Equal("/media/other/", requests[1].Item2);
        Assert.All(requests, r =>
        {
            Assert.Equal("PROPFIND", r.Item1);
            Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:sample")), r.Item3);
        });
    }

    [Theory]
    [InlineData("https://other.example/media/")]
    [InlineData("http://dav.example/media/")]
    [InlineData("https://dav.example:9000/media/")]
    public async Task RefuseOriginChange(string url)
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
            { Headers = { Location = new Uri(url) } });
        using var http = new HttpClient(handler);
        using var client = new WebDavClient(Basic(), http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PropfindAsync("/", default));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task UnreadablePasswordNeverFallsBackToAnonymous()
    {
        var conn = Basic();
        conn.EncryptedPassword = "invalid";
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        using var client = new WebDavClient(conn, http);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.PropfindAsync("/", default));
        Assert.Contains("unreadable", ex.Message);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task RejectedTokenReportsSchemeWithoutSecrets()
    {
        var conn = Basic();
        conn.AuthenticationType = AuthType.None;
        conn.EncryptedBearerToken = CredentialProtector.Current.Encrypt("example-token");
        string? auth = null;
        var handler = new Handler(r =>
        {
            auth = r.Headers.Authorization?.ToString();
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", "realm=\"private\""));
            return response;
        });
        using var http = new HttpClient(handler);
        using var client = new WebDavClient(conn, http);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.PropfindAsync("/", default));
        Assert.Equal("Bearer example-token", auth);
        Assert.Contains("rejected Bearer", ex.Message);
        Assert.Contains("offers Basic", ex.Message);
        Assert.DoesNotContain("example-token", ex.Message);
        Assert.DoesNotContain("private", ex.Message);
    }

    [Fact]
    public void StoredKeySurvivesRestartAndReadsLegacyValues()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var store = new CredentialProtector(dir.FullName);
            Assert.Equal("sample", store.Decrypt(Basic().EncryptedPassword));
            var value = store.Encrypt("new");
            using var restarted = new CredentialProtector(dir.FullName);
            Assert.Equal("new", restarted.Decrypt(value));
            Assert.Null(CredentialProtector.Current.Decrypt(value));
        }
        finally { dir.Delete(true); }
    }
}
