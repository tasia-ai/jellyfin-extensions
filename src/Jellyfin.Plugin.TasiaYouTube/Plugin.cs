using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Controllers;
using Jellyfin.Plugin.TasiaYouTube.ScheduledTasks;
using Jellyfin.Plugin.TasiaYouTube.Security;
using Jellyfin.Plugin.TasiaYouTube.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TasiaYouTube;

/// <summary>
/// The main plugin class for Tasia YouTube Browser.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IPluginServiceRegistrator
{
    private static readonly Guid PluginId = Guid.Parse("e4b3653f-abf2-4345-80d5-409ef67383fd");

    private YouTubeService? _youTubeService;
    private YouTubeStorage? _storage;
    private YouTubeAuthorization? _authorization;
    private YouTubeApiController? _apiController;
    private YouTubeCacheCleanupTask? _cacheCleanupTask;

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/> interface.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Parameterless constructor required by Jellyfin 12.x plugin discovery
    /// (PluginManager.RegisterServices uses Activator.CreateInstance(type)).
    /// Creates minimal stub implementations of IApplicationPaths and IXmlSerializer
    /// because BasePlugin<TConfigurationType> dereferences applicationPaths in its ctor.
    /// </summary>
    public Plugin()
        : base(new StubApplicationPaths(), new StubXmlSerializer())
    {
        Instance = this;
    }

    private sealed class StubApplicationPaths : IApplicationPaths
    {
        public string BackupPath => string.Empty;
        public string CachePath => string.Empty;
        public string ConfigurationDirectoryPath => string.Empty;
        public string ConfigPath => string.Empty;
        public string DataPath => string.Empty;
        public string ImageCachePath => string.Empty;
        public string LogDirectoryPath => string.Empty;
        public string LogPath => string.Empty;
        public string MediaPath => string.Empty;
        public string PluginsPath => string.Empty;
        public string PluginConfigurationsPath => string.Empty;
        public string ProgramDataPath => string.Empty;
        public string ProgramSystemPath => string.Empty;
        public string RootPath => string.Empty;
        public string SystemConfigurationFilePath => string.Empty;
        public string TempDirectory => string.Empty;
        public string TranscodingPath => string.Empty;
        public string TrickplayPath => string.Empty;
        public string VirtualDataPath => string.Empty;
        public string WebPath => string.Empty;
        public string[] BookPaths => Array.Empty<string>();
        public string[] CollectionPaths => Array.Empty<string>();
        public string[] HomeVideosPaths => Array.Empty<string>();
        public string[] MetadataPaths => Array.Empty<string>();
        public string[] MixedPaths => Array.Empty<string>();
        public string[] MoviePaths => Array.Empty<string>();
        public string[] MusicPaths => Array.Empty<string>();
        public string[] MusicVideoPaths => Array.Empty<string>();
        public string[] PhotoPaths => Array.Empty<string>();
        public string[] TelevisionPaths => Array.Empty<string>();
        public string[] TrailerPaths => Array.Empty<string>();
        public void MakeSanityCheckOrThrow() { }
        public void CreateAndCheckMarker(string path, string marker, bool required) { }
    }

    private sealed class StubXmlSerializer : IXmlSerializer
    {
        public void SerializeToFile<T>(T valueToSerialize, string filename) { }
        public string SerializeToString<T>(T valueToSerialize) => string.Empty;
        public string SerializeToString(object value) => string.Empty;
        public void SerializeToStream(object value, Stream stream) { }
        public void SerializeToFile(object value, string filename) { }
        public T DeserializeFromString<T>(string value) => default!;
        public object DeserializeFromString(string value, Type type) => default!;
        public object DeserializeFromStream(Type type, Stream stream) => default!;
        public object DeserializeFromFile(Type type, string filename) => default!;
        public object DeserializeFromBytes(Type type, byte[] bytes) => default!;
    }

    /// <inheritdoc />
    public override string Name => "Tasia YouTube Browser";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <summary>
    /// Gets the YouTube service.
    /// </summary>
    public YouTubeService? YouTubeService => _youTubeService;

    /// <summary>
    /// Gets the user storage service.
    /// </summary>
    public YouTubeStorage? Storage => _storage;

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Web.configPage.html", GetType().Namespace)
            },
            new PluginPageInfo
            {
                Name = "YouTube Browser",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Web.browsePage.html", GetType().Namespace)
            }
        ];
    }

    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        _youTubeService = new YouTubeService(this);
        _storage = new YouTubeStorage(this);

        _authorization = new YouTubeAuthorization(_storage);
        _apiController = new YouTubeApiController(this, _youTubeService, _storage, _authorization);
        _cacheCleanupTask = new YouTubeCacheCleanupTask(_youTubeService, _storage);

        // Register plugin assembly as MVC application part so plugin controllers are discovered.
        var mvcBuilder = serviceCollection.AddControllers();
        mvcBuilder.AddApplicationPart(typeof(Plugin).Assembly);

        serviceCollection.AddSingleton(this);
        serviceCollection.AddSingleton(_youTubeService);
        serviceCollection.AddSingleton(_storage);
        serviceCollection.AddSingleton(_authorization);
        serviceCollection.AddSingleton(_apiController);
        serviceCollection.AddSingleton(_cacheCleanupTask);
    }

    /// <summary>
    /// Called when the plugin is being uninstalled.
    /// </summary>
    public override void OnUninstalling()
    {
        _storage?.Dispose();
        base.OnUninstalling();
    }
}
