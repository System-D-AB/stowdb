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

namespace Stow.Server.Protocol;

/// <summary>
/// High-throughput Batch endpoints (v2-006 Group D — R2.1–R2.3, D1–D4).
/// </summary>
public static class BatchEndpoints
{
    private const string Base = "/v2/dbs/{db}/boxes/{box}/documents/_batch";
    public const int MaxBatchSize = 1000;

    public static void MapBatch(this IEndpointRouteBuilder app)
    {
        app.MapPost(Base, async (HttpContext ctx, string db, string box) => await ExecuteBatch(ctx, db, box)).WithName("ExecuteBatch").RequireAccess(StowAccess.Reader);
    }

    private static bool HasItems(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(name, out var items)
        && items.ValueKind == JsonValueKind.Array
        && items.GetArrayLength() > 0;

    private static async Task<IResult> ExecuteBatch(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var bodyBytes = ms.ToArray();

        if (bodyBytes.Length == 0)
            return Results.BadRequest(new StowError(StowErrorCodes.MalformedJson, "A batch request body is required."));

        using var doc = JsonDocument.Parse(bodyBytes);
        var root = doc.RootElement;

        // 231 R3.3: the route is declared reader; a batch that saves or deletes needs writer, checked here, before the
        // database is opened and before any operation is applied. A refused batch writes nothing.
        if (HasItems(root, "save") || HasItems(root, "insert") || HasItems(root, "delete"))
        {
            AccessMiddleware.Require(ctx, StowRole.Writer);
        }

        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);

        var ops = new List<StorageBatchOperation>();

        if (root.TryGetProperty("get", out var getEl) && getEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in getEl.EnumerateArray())
            {
                var id = ParseId(item);
                ops.Add(new StorageBatchOperation("get", id.ToString()));
            }
        }

        foreach (var kind in new[] { "save", "insert" })
        {
            if (!root.TryGetProperty(kind, out var writeEl) || writeEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in writeEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidParameterException($"A document to {kind} must be a JSON object.", field: kind);

                // The id it supplies (checked, canonicalised), or a new UUIDv7 (spec 010 R1.2).
                var id = DocumentIdentity.Supplied(item) ?? StowId.New();
                var docBytes = DocumentIdentity.EnsureId(JsonSerializer.SerializeToUtf8Bytes(item), id);
                ops.Add(new StorageBatchOperation(kind, id.ToString(), Body: Encoding.UTF8.GetString(docBytes)));
            }
        }

        if (root.TryGetProperty("delete", out var delEl) && delEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in delEl.EnumerateArray())
            {
                var id = ParseId(item);
                ops.Add(new StorageBatchOperation("delete", id.ToString()));
            }
        }

        if (ops.Count > MaxBatchSize)
        {
            return Results.UnprocessableEntity(new StowError(
                StowErrorCodes.PayloadTooLarge,
                $"Batch operation count {ops.Count} exceeds maximum of {MaxBatchSize}.",
                box: box));
        }

        var batchResult = await dbHandle.ExecuteBatchAsync(box, new StorageBatchRequest(ops), ctx.RequestAborted);

        var responseDict = new Dictionary<string, object>();

        var getResults = batchResult.Results.Where(r => r.Kind == "get").Select(r =>
        {
            if (r.Success && r.Body != null)
            {
                using var docEl = JsonDocument.Parse(r.Body);
                return (object)new
                {
                    id = r.Id,
                    found = true,
                    revision = long.TryParse(r.Rev, out var rRev) ? rRev : (long?)null,
                    document = docEl.RootElement.Clone()
                };
            }
            return new
            {
                id = r.Id,
                found = false,
                errorCode = Error(r).Code,
                errorMessage = Error(r).Message
            };
        }).ToList();
        if (getResults.Count > 0) responseDict["get"] = getResults;

        // Each write reports the server's outcome and, on failure, the protocol's error code (spec 009 R6.2). There is
        // no sequence on the wire (V37).
        foreach (var kind in new[] { "save", "insert", "delete" })
        {
            var writes = batchResult.Results.Where(r => r.Kind == kind).Select(r => r.Success
                ? (object)new
                {
                    id = r.Id,
                    success = true,
                    revision = long.TryParse(r.Rev, out var rRev) ? rRev : 0L,
                    outcome = kind == "delete" ? "deleted" : r.Created ? "created" : "updated"
                }
                : new
                {
                    id = r.Id,
                    success = false,
                    errorCode = Error(r).Code,
                    errorMessage = Error(r).Message
                }).ToList();
            if (writes.Count > 0) responseDict[kind] = writes;
        }

        return Results.Ok(responseDict);
    }

    /// <summary>
    /// A failed operation's error, as the same failure on a single request would report it: a storage exception is mapped
    /// as <see cref="StowErrorMiddleware"/> maps it (spec 009 R6.2).
    /// </summary>
    private static (string Code, string Message) Error(StorageBatchOperationResult r)
    {
        if (r.Failure is not null)
        {
            var (_, error) = StowErrorMiddleware.Map(r.Failure);
            return (error.Code, error.Message);
        }

        return (r.ErrorCode ?? StowErrorCodes.NotFound, r.ErrorMessage ?? "Document not found.");
    }

    /// <summary>An id is a UUIDv7 written as a JSON string (spec 010 R1.1).</summary>
    private static StowId ParseId(JsonElement el) =>
        el.ValueKind == JsonValueKind.String
            ? DocumentId.Parse(el.GetString()!)
            : throw new InvalidParameterException(
                $"Invalid id value '{el.GetRawText()}'. An id is a UUIDv7 written as a JSON string.", field: "id", remedy: DocumentId.Remedy);
}
