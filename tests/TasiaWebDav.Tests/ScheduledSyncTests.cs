using System.Security.Claims;
using System.Text.Json;
using Jellyfin.Plugin.TasiaWebDav.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using Jellyfin.Plugin.TasiaWebDav;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.ScheduledTasks;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace TasiaWebDav.Tests;

public class ScheduledSyncTests
{
    public class FakeServer : DispatchProxy
    {
        public string Folder = string.Empty;
        public int Scans;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name.StartsWith("Deserialize")) return new PluginConfiguration();
            if (method!.Name == "QueueLibraryScan") Scans++;
            return method.ReturnType == typeof(string) ? Folder : null;
        }
    }

    private sealed class Listings : HttpMessageHandler
    {
        public bool Added;
        public bool Mixed;
        public bool Offline;
        public bool Malformed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Offline) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            string Entry(string path, bool folder = false) =>
                $"<D:response><D:href>{path}</D:href><D:propstat><D:prop><D:resourcetype>" +
                (folder ? "<D:collection/>" : "") +
                "</D:resourcetype><D:getcontentlength>12345678</D:getcontentlength></D:prop>" +
                "<D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>";
            var items = request.RequestUri!.AbsolutePath == "/" ? Entry("/Movies/") + (Mixed ? Entry("/Loose.mkv") : "") :
                Entry("/Movies/Old.mkv") + (Added ? Entry("New.mkv") : "");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MultiStatus)
            {
                Content = new StringContent(Malformed ? "<broken" : $"<D:multistatus xmlns:D='DAV:'>{items}</D:multistatus>")
            });
        }
    }

    [Fact]
    public async Task DraftTestUsesCustomPortWithoutSavingOrSyncing()
    {
        var paths = DispatchProxy.Create<IApplicationPaths, FakeServer>();
        ((FakeServer)paths).Folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var plugin = new Plugin(paths, DispatchProxy.Create<MediaBrowser.Model.Serialization.IXmlSerializer, FakeServer>());
            var saved = new WebDavConnection { Name = "Existing", ServerUrl = "old.example",
                EncryptedPassword = CredentialProtector.Current.Encrypt("previous") };
            plugin.Configuration.Connections.Add(saved);
            using var connections = new ConnectionManager(plugin);
            var controller = new WebDavApiController(plugin, connections, null!, null!, null!)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var draft = new WebDavConnectionDto
            {
                Id = saved.Id, Name = "Draft", ServerUrl = $"http://127.0.0.1:{port}/dav",
                RemotePath = "/media", AuthenticationType = AuthType.Basic, Username = "user",
                ConnectionTimeoutSeconds = 5, MaxRetryAttempts = 1
            };
            Assert.IsType<UnauthorizedResult>(await controller.SaveConnection(draft, true));
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) }, "test");
            controller.HttpContext.User = new ClaimsPrincipal(identity);
            Assert.IsType<ForbidResult>(await controller.SaveConnection(draft, true));
            identity.AddClaim(new Claim(ClaimTypes.Role, "Administrator"));
            // Changing the origin must not forward the stored password.
            Assert.IsType<BadRequestObjectResult>(await controller.SaveConnection(draft, true));
            draft.Password = "temporary";
            var test = controller.SaveConnection(draft, true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
            var stream = socket.GetStream();
            using var reader = new StreamReader(stream);
            Assert.Equal("PROPFIND /dav/media/ HTTP/1.1", await reader.ReadLineAsync(timeout.Token));
            int length = 0;
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(header.Split(':')[1]);
            await reader.ReadBlockAsync(new char[length], timeout.Token);
            var xml = "<multistatus xmlns='DAV:'><response><href>/dav/media/test.mp4</href><propstat><prop><resourcetype/></prop></propstat></response></multistatus>";
            var reply = $"HTTP/1.1 207 Multi-Status\r\nContent-Type: application/xml\r\nContent-Length: {xml.Length}\r\nConnection: close\r\n\r\n{xml}";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply), timeout.Token);
            var result = Assert.IsType<OkObjectResult>(await test);
            Assert.Equal(1, JsonSerializer.SerializeToElement(result.Value).GetProperty("count").GetInt32());
            Assert.Same(saved, Assert.Single(connections.GetConnections()));
            Assert.Equal("old.example", saved.ServerUrl);
            Assert.Null(plugin.Configuration.StreamToken);
        }
        finally { Directory.Delete(paths.DataPath, true); }
    }

    [Fact]
    public async Task ScheduledSyncFindsNewNestedMediaAndPreservesFilesOnFailure()
    {
        var paths = DispatchProxy.Create<IApplicationPaths, FakeServer>();
        ((FakeServer)paths).Folder = Directory.CreateTempSubdirectory().FullName;
        var manager = DispatchProxy.Create<ILibraryManager, FakeServer>();
        try
        {
            var plugin = new Plugin(paths, DispatchProxy.Create<MediaBrowser.Model.Serialization.IXmlSerializer, FakeServer>());
            var config = plugin.Configuration;
            config.StreamBaseUrl = "https://jellyfin.example";
            config.StreamToken = "test";
            config.CreateLibrariesAutomatically = false;
            config.CacheExpirationMinutes = 120;
            var remote = new WebDavConnection { Name = "test", ServerUrl = "dav.example", SingleLibrary = false };
            remote.EncryptedPassword = CredentialProtector.Current.Encrypt("legacy-test");
            var previous = remote.EncryptedPassword;
            config.Connections.Add(remote);
            using var connections = new ConnectionManager(plugin);
            Assert.NotEqual(previous, remote.EncryptedPassword);
            using var reopened = new CredentialProtector(paths.DataPath);
            Assert.Equal("legacy-test", reopened.Decrypt(remote.EncryptedPassword));
            var listings = new Listings();
            using var http = new HttpClient(listings);
            var clients = (ConcurrentDictionary<Guid, WebDavClient>)typeof(ConnectionManager)
                .GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connections)!;
            clients[remote.Id] = new WebDavClient(remote, http);
            using var scanner = new LibraryScanner(plugin, connections, NullLogger<LibraryScanner>.Instance);
            var library = new StrmLibraryService(plugin, connections, scanner, paths, manager, NullLogger<StrmLibraryService>.Instance);
            var task = new WebDavSyncTask(plugin, scanner, connections, library);
            Task Run() => task.ExecuteAsync(new Progress<double>(), CancellationToken.None);
            string[] Files() => Directory.GetFiles(library.LibraryRoot, "*.strm", SearchOption.AllDirectories);

            await Run();
            Assert.Single(Files());
            listings.Added = true;
            var api = new WebDavApiController(plugin, connections, scanner, library, null!)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var query = new WebDavApiController.BrowseRequest { Path = "Movies", Filter = "New" };
            Assert.IsType<UnauthorizedResult>(api.GetSummary(remote.Id));
            Assert.IsType<UnauthorizedResult>(api.GetLibraryPaths(remote.Id));
            Assert.IsType<UnauthorizedResult>(await api.Browse(remote.Id, query));
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) }, "test");
            api.HttpContext.User = new ClaimsPrincipal(identity);
            Assert.IsType<ForbidResult>(api.GetSummary(remote.Id));
            Assert.IsType<ForbidResult>(api.GetLibraryPaths(remote.Id));
            Assert.IsType<ForbidResult>(await api.Browse(remote.Id, query));
            identity.AddClaim(new Claim(ClaimTypes.Role, "Administrator"));
            Assert.IsType<BadRequestObjectResult>(await api.Browse(remote.Id, new() { Path = "../other" }));
            async Task<string> Status()
            {
                var response = Assert.IsType<OkObjectResult>(await api.Browse(remote.Id, query));
                var json = JsonSerializer.SerializeToElement(response.Value);
                Assert.Equal(1, json.GetProperty("matched").GetInt32());
                var row = json.GetProperty("rows")[0];
                Assert.Equal("Movies/New.mkv", row.GetProperty("FullPath").GetString());
                return row.GetProperty("status").GetString()!;
            }
            Assert.Equal("Missing shortcut", await Status());
            await Run();
            Assert.Equal(2, Files().Length);
            Assert.Equal("Local only", await Status());
            // A status request should read the last successful totals, even after restart.
            // Add an unrelated file. A recursive recount would incorrectly return three.
            var extra = Path.Combine(library.GetConnectionFolder(remote), "unrelated.strm");
            File.WriteAllText(extra, "local");
            var restarted = new StrmLibraryService(plugin, connections, scanner, paths, manager, NullLogger<StrmLibraryService>.Instance);
            var overview = new WebDavApiController(plugin, connections, scanner, restarted, null!)
                { ControllerContext = api.ControllerContext };
            var snapshot = Assert.IsType<OkObjectResult>(overview.GetSummary(remote.Id));
            var totals = JsonSerializer.SerializeToElement(snapshot.Value).GetProperty("totals");
            Assert.Equal(2, totals.GetProperty("Shortcuts").GetInt32());
            Assert.Equal(2, totals.GetProperty("Directories").GetInt32());
            Assert.Equal(0, totals.GetProperty("Photos").GetInt32());
            File.Delete(extra);
            await Run();
            Assert.Equal(2, ((FakeServer)manager).Scans);
            var success = library.GetJob(remote.Id).LastSuccessUtc;
            Assert.NotNull(success);
            await library.GenerateAsync(remote, config.StreamBaseUrl!, false, CancellationToken.None,
                applyCache: false, forceScan: true);
            Assert.Equal(3, ((FakeServer)manager).Scans);
            listings.Mixed = true;
            await Run();
            Assert.Equal(3, Files().Length);
            Assert.Contains(Files(), f => f.EndsWith(Path.Combine("Movies", "New.strm")));
            success = library.GetJob(remote.Id).LastSuccessUtc;
            listings.Malformed = true;
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal(3, Files().Length);
            listings.Malformed = false;
            listings.Offline = true;
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal(3, Files().Length);
            Assert.Equal(success, library.GetJob(remote.Id).LastSuccessUtc);
            listings.Offline = false;
            listings.Mixed = false;
            var unrelated = Path.Combine(library.GetConnectionFolder(remote), "notes.txt");
            File.WriteAllText(unrelated, "keep");
            await Run();
            Assert.Equal(2, Files().Length);
            Assert.True(File.Exists(unrelated));
            Assert.Equal(5, ((FakeServer)manager).Scans);
            config.StreamBaseUrl = null;
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Contains("Public Jellyfin URL", library.GetJob(remote.Id).ErrorMessage);
        }
        finally
        {
            Directory.Delete(paths.DataPath, true);
        }
    }
}
