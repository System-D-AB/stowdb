using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRouting(options => options.LowercaseUrls = true);

// Spec 007-0 R1.7: the Explorer's addresses are its own. One route per pane kind; the rest is query string.
builder.Services.AddRazorPages(options =>
{
    // The page files are the routes: /server, /db, /documents, /schema, /indexes, /principals, /operations, /_design.
    options.Conventions.AllowAnonymousToPage("/Connect");
});

// Spec 007-0 R9: Vaxel renders patches; the shell's signals are declared so bindings are checked.
builder.Services.AddVaxel(options =>
{
    options.AntiforgeryHeaderName = "X-CSRF-TOKEN";
    options.Push.ResolveIdentity = ctx =>
    {
        var session = ctx.RequestServices.GetRequiredService<ExplorerSession>();
        return System.Threading.Tasks.ValueTask.FromResult(session.IsAuthenticated
            ? new PushIdentity(session.Principal)
            : null);
    };
});
builder.Services.AddSignalSchema<ShellSignals>();
builder.Services.AddVaxelBus<IndexWatchRequest>();
builder.Services.AddSingleton<IndexBuildWatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexBuildWatcher>());
builder.Services.AddVaxelBus<HealthWatchRequest>();
builder.Services.AddSingleton<HealthWatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HealthWatcher>());

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(20);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ExplorerSession>();
builder.Services.AddScoped<ShellBuilder>();
builder.Services.AddHttpClient<StowApiClient>();

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.HttpOnly = true;
});

var app = builder.Build();

// Spec 007-0 R2.1: no 'unsafe-inline' for styles either. Every style= attribute is gone from the pages.
app.Use(async (context, next) =>
{
    context.Response.Headers.Append("Content-Security-Policy",
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'");
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "DENY");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseStaticFiles();
app.UseRouting();

app.UseSession();
app.UseAntiforgery();
app.UseVaxel();

app.MapRazorPages();
app.MapVaxelStream("/_vaxel/stream");

// The addresses of the pages before spec 007-0 redirect to their new homes (design § 5a).
app.MapGet("/databases", () => Results.Redirect("/server"));
app.MapGet("/databases/{db}/boxes", (string db) => Results.Redirect(Addresses.Db(db)));
app.MapGet("/databases/{db}/boxes/{box}/documents", (string db, string box) => Results.Redirect(Addresses.Documents(db, box)));
app.MapGet("/databases/{db}/indexes", (string db) => Results.Redirect(Addresses.Db(db)));

app.Run();

namespace Stow.Explorer
{
    public partial class Program { }
}
