using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Plugin.TasiaYouTube.Configuration;

namespace Jellyfin.Plugin.TasiaYouTube.Controllers;

/// <summary>
/// Serves the Tasia YouTube Browser configuration page HTML.
/// </summary>
[ApiController]
[Route("TasiaYouTube")]
public class YouTubeConfigController : ControllerBase
{
    private readonly Plugin _plugin;

    public YouTubeConfigController(Plugin plugin)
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
