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
    /// </summary>
    public Plugin()
        : base(null!, null!)
    {
        Instance = this;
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
