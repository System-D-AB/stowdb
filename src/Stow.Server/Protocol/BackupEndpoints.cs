#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Backups;

namespace Stow.Server.Protocol;

/// <summary>
/// Spec 005 design § 4: physical backup and restore over HTTP. Every route is <c>admin</c> (V56) and every one answers
/// <c>422 backup_not_configured</c> on a server with no backup root. The work is <see cref="IStowBackup"/>'s; the
/// background backup is <see cref="BackupService"/>'s.
/// </summary>
public static class BackupEndpoints
{
    public static void MapBackups(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v2/_backups", (Delegate)StartBackup).WithName("StartBackup").RequireAccess(StowAccess.Admin);
        app.MapGet("/v2/_backups/_running", (Delegate)GetRunning).WithName("GetRunningBackup").RequireAccess(StowAccess.Admin);
        app.MapDelete("/v2/_backups/_running", (Delegate)CancelRunning).WithName("CancelRunningBackup").RequireAccess(StowAccess.Admin);
        app.MapGet("/v2/_backups", (Delegate)ListBackups).WithName("ListBackups").RequireAccess(StowAccess.Admin);
        app.MapGet("/v2/_backups/{set}", GetBackup).WithName("GetBackup").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/_backups/{set}/_verify", VerifyBackup).WithName("VerifyBackup").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/_backups/_purge", (Delegate)PurgeBackups).WithName("PurgeBackups").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/_backups/{set}/_restore", RestoreBackup).WithName("RestoreBackup").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/dbs/{db}/_swap", SwapDatabases).WithName("SwapDatabases").RequireAccess(StowAccess.Admin);
    }

    private static BackupService Service(HttpContext ctx)
    {
        _ = RequestPrincipal.Require(ctx);
        return ctx.RequestServices.GetService<BackupService>() ?? throw new BackupNotConfiguredException();
    }

    // R2.1, R2.2, R2.3
    private static async Task<IResult> StartBackup(HttpContext ctx)
    {
        var service = Service(ctx);
        var body = await ReadBodyAsync(ctx, "label").ConfigureAwait(false);
        var label = StringOf(body, "label");
        var wait = ctx.Request.Query.TryGetValue("wait", out var w) && string.Equals(w.ToString(), "true", StringComparison.OrdinalIgnoreCase);

        var run = service.Begin(label);
        if (!wait)
        {
            return Results.Accepted("/v2/_backups/_running", new { status = "running", started = run.Started });
        }

        // The request waits for the backup; a client that goes away stops waiting, never the backup.
        try
        {
            return Results.Ok(SetJson(await run.Completion.WaitAsync(ctx.RequestAborted).ConfigureAwait(false)));
        }
        catch (TaskCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            return Results.Json(
                new StowError(StowErrorCodes.Conflict, "The backup was cancelled by DELETE /v2/_backups/_running; no set was written and earlier sets are untouched."),
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    // R2.6
    private static IResult GetRunning(HttpContext ctx)
    {
        var service = Service(ctx);
        if (service.Running is not { } running)
        {
            return Results.Json(
                new StowError(StowErrorCodes.NotFound, "No backup is running."),
                statusCode: StatusCodes.Status404NotFound);
        }

        return Results.Ok(new
        {
            started = running.Started,
            databasesDone = running.Progress?.DatabasesDone ?? 0,
            databasesTotal = running.Progress?.DatabasesTotal ?? 0,
            bytesCopied = running.Progress?.BytesCopied ?? 0L,
        });
    }

    // R2.8
    private static IResult CancelRunning(HttpContext ctx)
    {
        var service = Service(ctx);
        return service.Cancel()
            ? Results.NoContent()
            : Results.Json(new StowError(StowErrorCodes.NotFound, "No backup is running."), statusCode: StatusCodes.Status404NotFound);
    }

    // R3.1, R3.5
    private static async Task<IResult> ListBackups(HttpContext ctx)
    {
        var service = Service(ctx);
        var listing = await service.GuardedAsync(() => service.Backup.ListAsync(ctx.RequestAborted)).ConfigureAwait(false);
        var reply = new System.Collections.Generic.Dictionary<string, object>
        {
            ["sets"] = listing.Sets.Select(SetJson).ToList(),
            ["damaged"] = listing.Damaged,
        };
        if (listing.Stale)
        {
            reply["stale"] = true;
        }

        return Results.Ok(reply);
    }

    // R3.2
    private static async Task<IResult> GetBackup(HttpContext ctx, string set)
    {
        var service = Service(ctx);
        var found = await service.GuardedAsync(() => service.Backup.GetAsync(set, ctx.RequestAborted)).ConfigureAwait(false)
            ?? throw new BackupSetNotFoundException(set);
        return Results.Ok(SetJson(found));
    }

    // R3.3
    private static async Task<IResult> VerifyBackup(HttpContext ctx, string set)
    {
        var service = Service(ctx);
        var body = await ReadBodyAsync(ctx, "deep").ConfigureAwait(false);
        var deep = BoolOf(body, "deep") ?? false;
        var result = await service.GuardedAsync(() => service.Backup.VerifyAsync(set, deep, ctx.RequestAborted)).ConfigureAwait(false);
        return Results.Ok(new
        {
            setId = result.SetId,
            deep = result.Deep,
            ok = result.Ok,
            databases = result.Databases.Select(d => new { name = d.Name, ok = d.Ok, problem = d.Problem }).ToList(),
        });
    }

    // R3.4
    private static async Task<IResult> PurgeBackups(HttpContext ctx)
    {
        var service = Service(ctx);
        var body = await ReadBodyAsync(ctx, "keepLast").ConfigureAwait(false);
        if (body is not { } element || !element.TryGetProperty("keepLast", out var keep))
        {
            throw new InvalidParameterException(
                "keepLast is required: the number of newest sets to keep.",
                field: "keepLast",
                remedy: "Send { \"keepLast\": 7 }.");
        }

        if (keep.ValueKind != JsonValueKind.Number || !keep.TryGetInt32(out var keepLast) || keepLast < 1)
        {
            throw new InvalidParameterException(
                "keepLast must be a whole number of 1 or more.",
                field: "keepLast",
                remedy: "Send { \"keepLast\": 7 }.");
        }

        var result = await service.GuardedAsync(() => service.Backup.PurgeAsync(keepLast, ctx.RequestAborted)).ConfigureAwait(false);
        return Results.Ok(new { kept = result.Kept, deleted = result.Deleted, enginesDeleted = result.EnginesDeleted });
    }

    // R4.1 to R4.3
    private static async Task<IResult> RestoreBackup(HttpContext ctx, string set)
    {
        var service = Service(ctx);
        var body = await ReadBodyAsync(ctx, "database", "as").ConfigureAwait(false);
        var database = StringOf(body, "database") ?? throw Missing("database", "{ \"database\": \"shop\", \"as\": \"shop-restored\" }");
        var asName = StringOf(body, "as") ?? throw Missing("as", "{ \"database\": \"shop\", \"as\": \"shop-restored\" }");

        var restored = await service.GuardedAsync(async () => await service.Backup.RestoreCopyAsync(set, database, asName, ctx.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        // The copy carries its own grants (V52); the credentials in memory read them now.
        await ctx.RequestServices.GetRequiredService<IAuthCatalog>().ReloadAsync(ctx.RequestAborted).ConfigureAwait(false);
        return Results.Created($"/v2/dbs/{restored.Name}", new { name = restored.Name, restoredFrom = new { set, database } });
    }

    // R4.4, R4.5
    private static async Task<IResult> SwapDatabases(HttpContext ctx, string db)
    {
        var service = Service(ctx);
        var body = await ReadBodyAsync(ctx, "with").ConfigureAwait(false);
        var with = StringOf(body, "with") ?? throw Missing("with", "{ \"with\": \"shop-restored\" }");

        await service.GuardedAsync(async () =>
        {
            await service.Backup.SwapDatabasesAsync(db, with, ctx.RequestAborted).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

        // Each database's grants moved with it; the credentials in memory read them now.
        await ctx.RequestServices.GetRequiredService<IAuthCatalog>().ReloadAsync(ctx.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new { swapped = new[] { db, with } });
    }

    // ---- wire shapes ----

    internal static object SetJson(BackupSet set) => new
    {
        id = set.Id,
        label = set.Label,
        node = set.Node,
        started = set.Started,
        completed = set.Completed,
        databases = set.Databases.Select(d => new { name = d.Name, bytes = d.Bytes, files = d.Files, sequence = d.Sequence }).ToList(),
        omitted = set.Omitted.Select(o => new { name = o.Name, reason = o.Reason }).ToList(),
    };

    // ---- bodies: optional, an object, and closed to the keys each endpoint takes ----

    private static async Task<JsonElement?> ReadBodyAsync(HttpContext ctx, params string[] allowed)
    {
        using var buffer = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted).ConfigureAwait(false);
        if (buffer.Length == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        var root = document.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidParameterException(
                "The body must be a JSON object.",
                remedy: allowed.Length == 0 ? "Send no body." : $"Send an object with {string.Join(", ", allowed.Select(a => $"\"{a}\""))}.");
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new InvalidParameterException(
                    $"'{property.Name}' is not a key of this request.",
                    field: property.Name,
                    remedy: allowed.Length == 0 ? "Send no body." : $"The keys are: {string.Join(", ", allowed)}.");
            }
        }

        return root;
    }

    private static string? StringOf(JsonElement? body, string key)
    {
        if (body is not { } element || !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidParameterException($"'{key}' must be a string.", field: key);
        }

        return value.GetString();
    }

    private static bool? BoolOf(JsonElement? body, string key)
    {
        if (body is not { } element || !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidParameterException($"'{key}' must be true or false.", field: key),
        };
    }

    private static InvalidParameterException Missing(string key, string example) =>
        new($"'{key}' is required.", field: key, remedy: $"Send {example}.");
}
