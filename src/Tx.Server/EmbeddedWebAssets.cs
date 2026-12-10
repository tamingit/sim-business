using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Tx.Server;

/// <summary>
/// Serves the React build from resources embedded in an assembly (logical names "wwwroot/..."),
/// so the Windows app is a single .exe. Paths without a file extension get index.html (client routes).
/// </summary>
public static class EmbeddedWebAssets
{
    public static void UseEmbeddedWebAssets(this WebApplication app, Assembly assembly)
    {
        var files = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("wwwroot/", StringComparison.Ordinal) || n.StartsWith("wwwroot\\", StringComparison.Ordinal))
            .ToDictionary(n => n["wwwroot/".Length..].Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);
        var types = new FileExtensionContentTypeProvider();

        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            if (!(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)) ||
                path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            var key = path.TrimStart('/');
            if (key.Length == 0 || (!files.ContainsKey(key) && !Path.HasExtension(key))) key = "index.html";
            if (!files.TryGetValue(key, out var resource))
            {
                await next();
                return;
            }

            if (!types.TryGetContentType(key, out var contentType)) contentType = "application/octet-stream";
            ctx.Response.ContentType = contentType;
            ctx.Response.Headers.CacheControl = key.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
                ? "public, max-age=31536000, immutable"
                : "no-cache";
            await using var stream = assembly.GetManifestResourceStream(resource)!;
            ctx.Response.ContentLength = stream.Length;
            if (HttpMethods.IsGet(ctx.Request.Method)) await stream.CopyToAsync(ctx.Response.Body);
        });
    }
}
