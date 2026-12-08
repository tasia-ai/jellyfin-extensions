using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Controllers;
using Jellyfin.Plugin.TasiaWebDav.Library;
using Jellyfin.Plugin.TasiaWebDav.Security;
using Jellyfin.Plugin.TasiaWebDav.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TasiaWebDav;

/// <summary>
/// The main plugin class for Tasia WebDAV.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IPluginServiceRegistrator
{
    private static readonly Guid PluginId = Guid.Parse("5f637190-c5bb-4391-9cd7-37dc53f2335d");

    private ConnectionManager? _connectionManager;
    private LibraryScanner? _libraryScanner;
    private WebDavStreamingController? _streamingController;
    private WebDavApiController? _apiController;
    private WebDavMediaSourceProvider? _mediaSourceProvider;
    private WebDavAuthorization? _authorization;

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
    public override string Name => "Tasia WebDAV";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <summary>
    /// Gets the connection manager service.
    /// </summary>
    public ConnectionManager? ConnectionManager => _connectionManager;

    /// <summary>
    /// Gets the library scanner service.
    /// </summary>
    public LibraryScanner? LibraryScanner => _libraryScanner;

    /// <summary>
    /// Gets the streaming controller service.
    /// </summary>
    public WebDavStreamingController? StreamingController => _streamingController;

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Web.configPage.html", GetType().Namespace)
            }
        ];
    }

    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        _connectionManager = new ConnectionManager(this);
        _libraryScanner = new LibraryScanner(this, _connectionManager);

        // Resolve ILibraryManager from the host's service provider for library permission checks.
        var libraryManager = applicationHost.ServiceProvider.GetService<ILibraryManager>();

        _authorization = new WebDavAuthorization(_connectionManager, libraryManager);
        _streamingController = new WebDavStreamingController(_connectionManager, _libraryScanner, _authorization);
        _apiController = new WebDavApiController(this, _connectionManager, _libraryScanner, _authorization);
        _mediaSourceProvider = new WebDavMediaSourceProvider(this, _connectionManager, _libraryScanner);

        // Register plugin assembly as MVC application part so plugin controllers are discovered.
        var mvcBuilder = serviceCollection.AddControllers();
        mvcBuilder.AddApplicationPart(typeof(Plugin).Assembly);

        // Register services for DI. Jellyfin auto-discovers IMediaSourceProvider implementations.
        serviceCollection.AddSingleton(_connectionManager);
        serviceCollection.AddSingleton(_libraryScanner);
        serviceCollection.AddSingleton<IWebDavAuthorization>(_authorization);
        serviceCollection.AddSingleton(_streamingController);
        serviceCollection.AddSingleton(_apiController);
        serviceCollection.AddSingleton<IMediaSourceProvider>(_mediaSourceProvider);
    }

    /// <summary>
    /// Called when the plugin is being uninstalled.
    /// </summary>
    public override void OnUninstalling()
    {
        _connectionManager?.Dispose();
        base.OnUninstalling();
    }
}
