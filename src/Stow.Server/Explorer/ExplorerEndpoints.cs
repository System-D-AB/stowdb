using Stow.Hosting;
using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Server.Hosting;
using Stow.Server.Auth;

namespace Stow.Server.Explorer;

/// <summary>
/// Explorer hosting endpoints (R5, D1–D5).
/// Serves static SPA assets with strict CSP and no server-side data access.
/// </summary>
public static class ExplorerEndpoints
{
    // TRIPWIRE (V18.5): If the explorer ever grows a server-side component
    // (server-side rendering, session state, or data access on the explorer's behalf),
    // the same-process decision collapses and must be revisited. (D5)

    public const string StrictCspPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "connect-src 'self' http://localhost:* https://localhost:* http://127.0.0.1:* https://127.0.0.1:*; " +
        "font-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "frame-ancestors 'none';";

    private const string DefaultIndexHtml = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>StowDB Explorer</title>
            <style>
                body { font-family: system-ui, -apple-system, sans-serif; background: #0f172a; color: #f8fafc; margin: 0; padding: 2rem; }
                .container { max-width: 800px; margin: 0 auto; background: #1e293b; padding: 2rem; border-radius: 8px; box-shadow: 0 4px 6px -1px rgb(0 0 0 / 0.1); }
                h1 { color: #38bdf8; margin-top: 0; }
                p { line-height: 1.6; color: #94a3b8; }
                .badge { display: inline-block; background: #0369a1; color: white; padding: 0.25rem 0.75rem; border-radius: 9999px; font-size: 0.875rem; }
            </style>
        </head>
        <body>
            <div class="container">
                <span class="badge">StowDB v2</span>
                <h1>StowDB Explorer</h1>
                <p>Welcome to the StowDB Explorer web interface.</p>
                <p>All queries and mutations are executed directly from your browser against the StowDB API using your bearer token. No data access occurs on the server side of this explorer.</p>
            </div>
        </body>
        </html>
        """;

    /// <summary>
    /// Computes the exact CORS origin for the explorer listener (R5.3).
    /// </summary>
    public static string ComputeExplorerOrigin(ExplorerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var scheme = options.Tls?.Enabled == true ? "https" : "http";
        return $"{scheme}://{options.Host}:{options.Port}";
    }

    /// <summary>
    /// Maps static explorer asset routes and applies strict CSP (R5.1, R5.4).
    /// </summary>
    public static void MapExplorer(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", async context =>
        {
            ApplySecurityHeaders(context);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(DefaultIndexHtml);
        }).RequireAccess(StowAccess.Public);

        app.MapGet("/index.html", async context =>
        {
            ApplySecurityHeaders(context);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(DefaultIndexHtml);
        }).RequireAccess(StowAccess.Public);

        app.MapFallback(async context =>
        {
            ApplySecurityHeaders(context);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(DefaultIndexHtml);
        }).RequireAccess(StowAccess.Public);
    }

    /// <summary>
    /// Applies strict security headers including Content-Security-Policy (R5.4).
    /// </summary>
    public static void ApplySecurityHeaders(HttpContext context)
    {
        context.Response.Headers["Content-Security-Policy"] = StrictCspPolicy;
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    }
}
