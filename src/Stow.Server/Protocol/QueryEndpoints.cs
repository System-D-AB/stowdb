using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;

namespace Stow.Server.Protocol;

/// <summary>
/// Query & Discovery endpoints (v2-006 Group E — R6.1–R6.18, E1–E17).
/// </summary>
public static class QueryEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static void MapQuery(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v2/dbs/{db}/boxes/{box}/_query", ExecuteQuery).WithName("ExecuteQuery").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/boxes/{box}/_count", Count).WithName("QueryCount").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/boxes/{box}/_aggregate", Aggregate).WithName("QueryAggregate").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/boxes/{box}/_explain", Explain).WithName("QueryExplain").RequireAccess(StowAccess.Reader);
        app.MapGet("/v2/dbs/{db}/boxes/{box}/_queryable", GetQueryable).WithName("GetQueryable").RequireAccess(StowAccess.Reader);
        app.MapGet("/v2/dbs/{db}/boxes/{box}/_shape", GetShape).WithName("GetShape").RequireAccess(StowAccess.Reader);
        app.MapGet("/v2/dbs/{db}/boxes/{box}/documents", ListDocuments).WithName("ListDocuments").RequireAccess(StowAccess.Reader);
        app.MapGet("/v2/_dbs", (Delegate)ListDatabases).WithName("ListDatabasesQuery").RequireAccess(StowAccess.Self);
        app.MapGet("/v2/_whoami", (Delegate)WhoAmI).WithName("WhoAmI").RequireAccess(StowAccess.SelfOnAnyNode);
    }

    private static async Task<IResult> ExecuteQuery(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        string pageParam = ctx.Request.Query["page"].ToString();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var bodyBytes = ms.ToArray();

        Query query;
        if (bodyBytes.Length == 0)
        {
            if (string.IsNullOrEmpty(pageParam))
                return Results.BadRequest(new StowError(StowErrorCodes.MalformedJson, "A query body is required."));

            using var emptyDoc = JsonDocument.Parse("{}");
            query = QueryParser.Parse(emptyDoc.RootElement, QueryParseMode.Query, queryStringPage: pageParam);
        }
        else
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            query = QueryParser.Parse(doc.RootElement, QueryParseMode.Query, queryStringPage: string.IsNullOrEmpty(pageParam) ? null : pageParam);
        }

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        // Spec 017: the page is complete, or the query was refused, before the first byte of the reply is written.
        var result = await dbHandle.ExecuteQueryAsync(box, query, MaxPageBytes(ctx), ctx.RequestAborted);
        await PageWriter.WriteQueryPageAsync(ctx, result);
        return Results.Empty;
    }

    /// <summary>Spec 017 R1: the most document bytes one page holds, as the server was started with.</summary>
    private static int MaxPageBytes(HttpContext ctx) =>
        ctx.RequestServices.GetService<StowServerOptions>()?.Query?.MaxPageBytes ?? new QueryOptions().MaxPageBytes;

    private static async Task<IResult> Count(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var bodyBytes = ms.ToArray();

        Query query;
        if (bodyBytes.Length == 0)
        {
            using var emptyDoc = JsonDocument.Parse("{}");
            query = QueryParser.Parse(emptyDoc.RootElement, QueryParseMode.Count);
        }
        else
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            query = QueryParser.Parse(doc.RootElement, QueryParseMode.Count);
        }

        var bound = ctx.RequestServices.GetService<StowServerOptions>()?.Query?.CountBound ?? new QueryOptions().CountBound;
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var counted = await dbHandle.CountAsync(box, query, bound, ctx.RequestAborted);

        // Spec 011 R4.1 (V25): every count states its honesty.
        return Results.Ok(new { count = counted.Count, relation = counted.Exact ? "eq" : "gte" });
    }

    /// <summary>
    /// 230: <c>groupBy</c>, <c>distinct</c>, <c>min</c> or <c>max</c> of one field over the documents <c>where</c> selects
    /// (algebra.md § 7). Exact, or refused by name (<c>index_required</c>, <c>broad_aggregate</c>).
    /// </summary>
    private static async Task<IResult> Aggregate(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();
        var options = ctx.RequestServices.GetService<StowServerOptions>();
        var limits = options?.Aggregates?.ToLimits() ?? AggregateLimits.Default;

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
        if (ms.Length == 0)
        {
            return Results.BadRequest(new StowError(
                StowErrorCodes.InvalidParameter,
                "An aggregate body is required.",
                remedy: "Send e.g. {\"groupBy\": \"status\"}."));
        }

        using var doc = JsonDocument.Parse(ms.ToArray());
        var request = AggregateParser.Parse(doc.RootElement, limits);
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var result = await dbHandle.AggregateAsync(box, request, ctx.RequestAborted);
        return Results.Bytes(AggregateJson.Write(result), "application/json");
    }

    private static async Task<IResult> Explain(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var bodyBytes = ms.ToArray();

        if (bodyBytes.Length == 0)
            return Results.BadRequest(new StowError(StowErrorCodes.MalformedJson, "A query body is required."));

        using var doc = JsonDocument.Parse(bodyBytes);
        var query = QueryParser.Parse(doc.RootElement, QueryParseMode.Explain);
        string rawAfter = doc.RootElement.TryGetProperty("after", out var afterEl) && afterEl.ValueKind == JsonValueKind.String
            ? afterEl.GetString()
            : null;
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var explain = await dbHandle.ExplainAsync(box, query, ctx.RequestAborted);

        // Spec 011 R5 + Spec 015 R4: the canonical parsed query beside the plan, and nothing invented.
        var reply = new Dictionary<string, object>
        {
            ["query"] = QueryWriter.ToCanonicalJson(query, rawAfter),
            ["index"] = explain.Index,
            ["strategy"] = explain.Strategy,
            ["covered"] = explain.Covered,
            ["plan"] = explain.Plan,
        };
        if (explain.KeyRange is { } range)
        {
            var bounds = new Dictionary<string, object> { ["field"] = range.Field };
            if (range.Eq is not null) bounds["eq"] = range.Eq;
            if (range.Gt is not null) bounds["gt"] = range.Gt;
            if (range.Gte is not null) bounds["gte"] = range.Gte;
            if (range.Lt is not null) bounds["lt"] = range.Lt;
            if (range.Lte is not null) bounds["lte"] = range.Lte;
            reply["keyRange"] = bounds;
        }

        return Results.Ok(reply);
    }

    private static async Task<IResult> GetQueryable(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var desc = await dbHandle.GetQueryableAsync(box, ctx.RequestAborted);

        // _queryable is V7's capability document: what this stow_box can answer.
        // It publishes desc.Indexes (field NAMES) — not the rich IndexInfo definitions, which
        // carry Model S slots. GET /indexes is the definition endpoint; this is the capability one.
        return Results.Ok(new
        {
            database = db,
            box = box,
            fields = desc.Fields,
            indexes = desc.Indexes
        });
    }

    private static async Task<IResult> GetShape(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var sample = ctx.RequestServices.GetService<StowServerOptions>()?.Query?.ShapeSample ?? new QueryOptions().ShapeSample;
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var shape = await dbHandle.GetShapeAsync(box, sample, ctx.RequestAborted);

        // Spec 011 R6 (V10): observed, never constant.
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var f in shape.Fields)
        {
            var entry = new Dictionary<string, object> { ["present"] = f.Present, ["types"] = f.Types };
            if (f.DeclaredType is not null)
            {
                entry["indexed"] = true;
                entry["declaredType"] = f.DeclaredType;
            }

            fields[f.Path] = entry;
        }

        return Results.Ok(new { box, sampleSize = shape.SampleSize, truncated = shape.Truncated, fields });
    }

    private static async Task<IResult> ListDocuments(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var take = int.TryParse(ctx.Request.Query["take"], out var t) ? t : 100;
        if (take is < 1 or > 1000)
        {
            throw new InvalidParameterException(
                $"The 'take' parameter must be an integer between 1 and 1000. Got {ctx.Request.Query["take"]}.",
                field: "take",
                remedy: "Supply an integer between 1 and 1000.");
        }

        var after = ctx.Request.Query["after"].ToString();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        // Spec 011 R8, spec 017: the engine looks one document past the page, so `next` is never a guess.
        var page = await dbHandle.ScanDocumentsAsync(box, take, MaxPageBytes(ctx), after, ctx.RequestAborted);
        await PageWriter.WriteDocumentListAsync(ctx, page);
        return Results.Empty;
    }

    private static async Task<IResult> ListDatabases(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();
        var dbs = await engine.ListDatabasesAsync(ctx.RequestAborted);

        return Results.Ok(new
        {
            databases = dbs.Select(d => new { name = d.Name, isInternal = DatabaseNameRules.IsSystem(d.Name) })
        });
    }

    private static IResult WhoAmI(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        return Results.Ok(new
        {
            id = principal.Name,
            kind = principal.Kind.ToString().ToLowerInvariant(),
            // The protocol's role names are lowercase (§ 1, Authorization), as the users list writes them.
            grants = principal.Grants.ToDictionary(g => g.Key, g => g.Value.ToString().ToLowerInvariant())
        });
    }
}
