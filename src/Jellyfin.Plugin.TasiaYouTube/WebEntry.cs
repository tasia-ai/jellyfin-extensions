using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Text;
namespace Jellyfin.Plugin.TasiaYouTube;

// Let the normal Jellyfin pipeline serve the page, including its base URL and
// HTTPS rules. Only buffer full, successful HTML entry pages, never media.
public sealed class WebEntry : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, proceed) =>
        {
            var req = context.Request;
            var path = req.Path.Value ?? "";
            if (!HttpMethods.IsGet(req.Method) || req.Headers.ContainsKey("Range") ||
                !(path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)))
            {
                await proceed(context);
                return;
            }

            req.Headers.Remove("Accept-Encoding");
            req.Headers.Remove("If-None-Match");
            req.Headers.Remove("If-Modified-Since");
            var res = context.Response;
            var original = res.Body;
            using var buffer = new MemoryStream();
            res.Body = buffer;
            try { await proceed(context); }
            finally { res.Body = original; }

            if (!res.HasStarted && res.StatusCode == 200 && res.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true
                && !res.Headers.ContainsKey("Content-Encoding") && buffer.Length < 2_000_000)
            {
                var page = Encoding.UTF8.GetString(buffer.ToArray());
                var pos = page.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
                if (pos >= 0 && !page.Contains("TasiaYouTube/youtube.js", StringComparison.Ordinal))
                {
                    var bytes = Encoding.UTF8.GetBytes(page.Insert(pos, "<script defer src=\"../TasiaYouTube/youtube.js?v=1.1.1\"></script>"));
                    res.ContentLength = bytes.Length;
                    res.Headers.Remove("ETag");
                    res.Headers.Remove("Last-Modified");
                    res.Headers.CacheControl = "no-store";
                    await original.WriteAsync(bytes, context.RequestAborted);
                    return;
                }
            }

            buffer.Position = 0;
            await buffer.CopyToAsync(original, context.RequestAborted);
        });
        next(app);
    };
}
