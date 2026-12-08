using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaWebDav.Configuration;

namespace Jellyfin.Plugin.TasiaWebDav.Controllers;

/// <summary>
/// Serves the Tasia WebDAV configuration page HTML.
/// </summary>
[ApiController]
[Route("TasiaWebDav")]
public class WebDavConfigController : ControllerBase
{
    private readonly Plugin _plugin;

    public WebDavConfigController(Plugin plugin)
    {
        _plugin = plugin;
    }

    /// <summary>
    /// Serves the embedded configuration page HTML.
    /// </summary>
    [HttpGet("Config")]
    public IActionResult GetConfigPage()
    {
        var resourceName = $"{typeof(Plugin).Namespace}.Web.configPage.html";
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            return NotFound(new { error = "Configuration page not found." });
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var content = reader.ReadToEnd();
        return Content(content, "text/html", Encoding.UTF8);
    }
}
