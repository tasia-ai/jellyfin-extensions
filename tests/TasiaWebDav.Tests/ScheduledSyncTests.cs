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
            var items = request.RequestUri!.AbsolutePath == "/" ? Entry("/Movies/", true) :
                Entry("/Movies/Old.mkv") + (Added ? Entry("/Movies/New.mkv") : "");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MultiStatus)
            {
                Content = new StringContent(Malformed ? "<broken" : $"<D:multistatus xmlns:D='DAV:'>{items}</D:multistatus>")
            });
        }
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
            config.Connections.Add(remote);
            using var connections = new ConnectionManager(plugin);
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
            await Run();
            Assert.Equal(2, Files().Length);
            await Run();
            Assert.Equal(2, ((FakeServer)manager).Scans);
            var success = library.GetJob(remote.Id).LastSuccessUtc;
            Assert.NotNull(success);
            listings.Malformed = true;
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal(2, Files().Length);
            listings.Malformed = false;
            listings.Offline = true;
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal(2, Files().Length);
            Assert.Equal(success, library.GetJob(remote.Id).LastSuccessUtc);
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
