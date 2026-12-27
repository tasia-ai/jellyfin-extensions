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
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    private static readonly Guid PluginId = Guid.Parse("e4b3653f-abf2-4345-80d5-409ef67383fd");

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
        CredentialProtector.Initialize(DataFolderPath);
        Instance = this;
    }

    /// <inheritdoc />
    public override string Name => "Tasia YouTube Browser";

    /// <inheritdoc />
    public override Guid Id => PluginId;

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

}

public sealed class Registration : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Jellyfin constructs the registrator before it constructs the real plugin.
        serviceCollection.AddSingleton(_ => Plugin.Instance ?? throw new InvalidOperationException("YouTube plugin is not initialized."));
        serviceCollection.AddSingleton<YouTubeService>();
        serviceCollection.AddSingleton<NativeLibrary>();
        serviceCollection.AddSingleton<GiftedStream>();
        serviceCollection.AddSingleton<PersonalLibrary>();
        serviceCollection.AddSingleton<LocalChannels>();
        serviceCollection.AddScoped<PersonalFilter>();
        serviceCollection.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o => o.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(PersonalFilter))));
        serviceCollection.AddSingleton<ApiHealth>();
        serviceCollection.AddSingleton<YouTubeStorage>();
        serviceCollection.AddSingleton<IYouTubeAuthorization, YouTubeAuthorization>();
        serviceCollection.AddSingleton<Accounts>();
        serviceCollection.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, WebEntry>();
    }
}
