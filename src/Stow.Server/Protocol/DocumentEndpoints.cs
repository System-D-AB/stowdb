using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Document endpoints (v2-006 Group C — R4.1–R4.5, R5.1–R5.3).
/// </summary>
public static class DocumentEndpoints
{
    private const string Base = "/v2/dbs/{db}/boxes/{box}/documents";

    public static void MapDocuments(this IEndpointRouteBuilder app)
    {
        app.MapGet($"{Base}/{{id}}", GetDocument).WithName("GetDocument").RequireAccess(StowAccess.Reader);
        app.MapGet($"{Base}/{{id}}/raw", GetRaw).WithName("GetDocumentRaw").RequireAccess(StowAccess.Reader);
        app.MapPost(Base, Insert).WithName("InsertDocument").RequireAccess(StowAccess.Writer);
        app.MapPut($"{Base}/{{id}}", Put).WithName("PutDocument").RequireAccess(StowAccess.Writer);
        app.MapPatch($"{Base}/{{id}}", Patch).WithName("PatchDocument").RequireAccess(StowAccess.Writer);
        app.MapDelete($"{Base}/{{id}}", Delete).WithName("DeleteDocument").RequireAccess(StowAccess.Writer);
    }

    private static async Task<IResult> GetDocument(HttpContext ctx, string db, string box, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var read = await dbHandle.GetDocumentAsync(box, id, ctx.RequestAborted);
        if (read is null)
            return Results.NotFound(new StowError(StowErrorCodes.NotFound,
                $"Document '{id}' does not exist in '{box}'.", box: box));

        var etag = Etag(read.Rev);

        var inm = ctx.Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrEmpty(inm) && inm.Contains(etag, StringComparison.Ordinal))
        {
            ctx.Response.Headers.ETag = etag;
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        ctx.Response.Headers.ETag = etag;
        ctx.Response.Headers["Stow-As-Of"] = read.Seq.ToString();
        return Results.Content(read.Body, "application/json; charset=utf-8");
    }

    private static async Task<IResult> GetRaw(HttpContext ctx, string db, string box, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var read = await dbHandle.GetDocumentAsync(box, id, ctx.RequestAborted);
        if (read is null)
            return Results.NotFound(new StowError(StowErrorCodes.NotFound,
                $"Document '{id}' does not exist in '{box}'.", box: box));

        ctx.Response.Headers.ETag = Etag(read.Rev);
        return Results.Bytes(Encoding.UTF8.GetBytes(read.Body), "application/octet-stream");
    }

    private static async Task<IResult> Insert(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var (ik, cached) = CheckIdempotency(ctx, principal.Name, db);
        if (cached is not null) return cached;

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var (body, id) = await ReadBodyAndId(ctx);

        var result = await dbHandle.SaveDocumentAsync(
            box,
            new SaveDocumentRequest(id.ToString(), Encoding.UTF8.GetString(body), MustNotExist: true),
            ctx.RequestAborted);

        var etag = Etag(result.Rev);
        ctx.Response.Headers.ETag = etag;
        var reply = new WriteResponse(result.Id, result.Rev, "created");
        var resBytes = JsonSerializer.SerializeToUtf8Bytes(reply);

        StoreIdempotency(ctx, principal.Name, db, ik, StatusCodes.Status201Created, resBytes, etag);

        return Results.Created($"/v2/dbs/{db}/boxes/{box}/documents/{id}", reply);
    }

    private static async Task<IResult> Put(HttpContext ctx, string db, string box, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var (ik, cached) = CheckIdempotency(ctx, principal.Name, db);
        if (cached is not null) return cached;

        var body = await ReadBody(ctx);
        var expected = IfMatchRevision(ctx);

        var inm = ctx.Request.Headers.IfNoneMatch.ToString();
        bool mustNotExist = !string.IsNullOrWhiteSpace(inm) && inm.Trim() == "*";

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var stowId = DocumentId.Parse(id);
        body = DocumentIdentity.EnsureId(body, stowId);

        var result = await dbHandle.SaveDocumentAsync(
            box,
            new SaveDocumentRequest(stowId.ToString(), Encoding.UTF8.GetString(body), IfMatchRev: expected, MustNotExist: mustNotExist),
            ctx.RequestAborted);

        var etag = Etag(result.Rev);
        ctx.Response.Headers.ETag = etag;
        var reply = new WriteResponse(result.Id, result.Rev, result.Created ? "created" : "updated");
        var resBytes = JsonSerializer.SerializeToUtf8Bytes(reply);

        StoreIdempotency(ctx, principal.Name, db, ik, StatusCodes.Status200OK, resBytes, etag);

        return Results.Ok(reply);
    }

    private static async Task<IResult> Patch(HttpContext ctx, string db, string box, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        // Spec 041 R2.7 — the body is validated before the document is looked up, so a malformed
        // PATCH is 400 whether or not the document exists.
        var patchBytes = await ReadBody(ctx);
        using var patchDoc = JsonDocument.Parse(patchBytes);
        var patch = ParsePatch(patchDoc.RootElement);

        var (ik, cached) = CheckIdempotency(ctx, principal.Name, db);
        if (cached is not null) return cached;

        // 229 H2: no lost updates. The merge is saved against the revision it was read from, so a write that
        // landed in between is refused rather than overwritten. With the client's own If-Match, that refusal is
        // the client's 409, as before. Without one, the server re-reads and merges again, a bounded number of
        // times: two PATCHes to different fields then both land.
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var clientIfMatch = IfMatchRevision(ctx);
        SaveDocumentResult result = null;
        for (var attempt = 1; ; attempt++)
        {
            var current = await dbHandle.GetDocumentAsync(box, id, ctx.RequestAborted);
            if (current is null)
                return Results.NotFound(new StowError(StowErrorCodes.NotFound,
                    $"Document '{id}' does not exist in '{box}'.", box: box));

            var merged = Merge(current.Body, patch);

            // Spec 050 R4.2: a PATCH that changes nothing writes nothing and keeps the revision, so a retried
            // request is safe on the document and its ETag.
            using (var before = JsonDocument.Parse(current.Body))
            using (var after = JsonDocument.Parse(merged))
            {
                if (JsonElement.DeepEquals(before.RootElement, after.RootElement)
                    && (clientIfMatch is null || clientIfMatch == current.Rev))
                {
                    result = new SaveDocumentResult(current.Id, current.Rev, current.Seq, false);
                    break;
                }
            }

            try
            {
                result = await dbHandle.SaveDocumentAsync(
                    box,
                    new SaveDocumentRequest(id, merged, IfMatchRev: clientIfMatch ?? current.Rev),
                    ctx.RequestAborted);
                break;
            }
            catch (ConcurrencyException) when (clientIfMatch is null && attempt < PatchAttempts)
            {
                // Another write landed between the read and the save. Read it and merge again.
            }
        }

        var etag = Etag(result.Rev);
        ctx.Response.Headers.ETag = etag;
        var reply = new WriteResponse(result.Id, result.Rev, result.Created ? "created" : "updated");
        var resBytes = JsonSerializer.SerializeToUtf8Bytes(reply);

        StoreIdempotency(ctx, principal.Name, db, ik, StatusCodes.Status200OK, resBytes, etag);

        return Results.Ok(reply);
    }

    private static async Task<IResult> Delete(HttpContext ctx, string db, string box, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var (ik, cached) = CheckIdempotency(ctx, principal.Name, db);
        if (cached is not null) return cached;

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var expected = IfMatchRevision(ctx);
        var deleted = await dbHandle.DeleteDocumentAsync(box, id, expected, ctx.RequestAborted);
        if (!deleted)
            return Results.NotFound(new StowError(StowErrorCodes.NotFound,
                $"Document '{id}' does not exist in '{box}'.", box: box));

        var reply = new WriteResponse(id, "", "deleted");
        var resBytes = JsonSerializer.SerializeToUtf8Bytes(reply);

        StoreIdempotency(ctx, principal.Name, db, ik, StatusCodes.Status200OK, resBytes, null);

        return Results.Ok(reply);
    }

    // ---- helpers -------------------------------------------------------------------------

    private static (string Key, IResult Cached) CheckIdempotency(HttpContext ctx, string principal, string db)
    {
        if (ctx.Request.Headers.TryGetValue("Idempotency-Key", out var ik) && !string.IsNullOrWhiteSpace(ik))
        {
            var key = ik.ToString();
            var store = ctx.RequestServices.GetRequiredService<IdempotencyStore>();
            if (store.TryGet(principal, db, key, out var cached))
            {
                if (cached.ETag is not null)
                    ctx.Response.Headers.ETag = cached.ETag;
                return (key, Results.Content(Encoding.UTF8.GetString(cached.Body), cached.ContentType ?? "application/json; charset=utf-8", Encoding.UTF8, cached.StatusCode));
            }

            return (key, null);
        }
        return (null, null);
    }

    private static void StoreIdempotency(HttpContext ctx, string principal, string db, string key, int statusCode, byte[] body, string etag)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        var store = ctx.RequestServices.GetRequiredService<IdempotencyStore>();
        store.Store(principal, db, key, new IdempotentOutcome
        {
            StatusCode = statusCode,
            Body = body,
            ETag = etag,
            ContentType = "application/json; charset=utf-8"
        });
    }

    internal static string Etag(string revision) => $"\"{revision}\"";

    /// <summary>How many times a PATCH without If-Match re-reads and merges after losing a race (229 H2).</summary>
    private const int PatchAttempts = 5;

    /// <summary>
    /// The current body with the PATCH applied: <c>set</c> replaces, <c>remove</c> removes, and on each array named
    /// by <c>removeFromSet</c>/<c>addToSet</c> removal runs first, then addition (spec 050 R2): adding creates an
    /// absent field, a present element is not added twice, removal takes every instance, and removing the last
    /// element leaves <c>[]</c>. A present field that is not an array is refused, null included.
    /// </summary>
    private static string Merge(string body, PatchSpec patch)
    {
        using var existing = JsonDocument.Parse(body);
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in existing.RootElement.EnumerateObject())
            {
                if (patch.Removals.Contains(property.Name)) continue;
                if (patch.Set.ValueKind == JsonValueKind.Object && patch.Set.TryGetProperty(property.Name, out _)) continue;
                if (patch.AddToSet.ContainsKey(property.Name) || patch.RemoveFromSet.ContainsKey(property.Name))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSetResult(writer, property.Name, property.Value, patch);
                    continue;
                }

                property.WriteTo(writer);
            }

            if (patch.Set.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in patch.Set.EnumerateObject())
                {
                    if (patch.Removals.Contains(property.Name)) continue;
                    property.WriteTo(writer);
                }
            }

            foreach (var (name, elements) in patch.AddToSet)
            {
                if (!existing.RootElement.TryGetProperty(name, out _))
                {
                    // R2.1: addToSet on an absent field creates it.
                    writer.WritePropertyName(name);
                    writer.WriteStartArray();
                    var written = new System.Collections.Generic.List<JsonElement>();
                    foreach (var element in elements)
                    {
                        if (!written.Any(w => SameElement(w, element)))
                        {
                            element.WriteTo(writer);
                            written.Add(element);
                        }
                    }

                    writer.WriteEndArray();
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteSetResult(Utf8JsonWriter writer, string name, JsonElement current, PatchSpec patch)
    {
        if (current.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidParameterException(
                $"'{name}' is not an array, so addToSet and removeFromSet cannot change it.",
                field: name,
                remedy: $"Use set to replace '{name}'.");
        }

        var kept = new System.Collections.Generic.List<JsonElement>();
        foreach (var element in current.EnumerateArray())
        {
            if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                RequireScalarElement(element, name);
            }

            if (patch.RemoveFromSet.TryGetValue(name, out var removed) && removed.Any(r => SameElement(r, element)))
            {
                continue;
            }

            kept.Add(element);
        }

        if (patch.AddToSet.TryGetValue(name, out var added))
        {
            foreach (var element in added)
            {
                if (!kept.Any(k => SameElement(k, element)))
                {
                    kept.Add(element);
                }
            }
        }

        writer.WriteStartArray();
        foreach (var element in kept)
        {
            element.WriteTo(writer);
        }

        writer.WriteEndArray();
    }

    private static string IfMatchRevision(HttpContext ctx)
    {
        var raw = ctx.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw) || raw == "*") return null;

        var trimmed = raw.Trim().Trim('"');
        return trimmed;
    }

    private static readonly string[] PatchOperations = ["set", "remove", "addToSet", "removeFromSet"];

    /// <summary>A parsed PATCH (spec 041, extended by spec 050).</summary>
    private sealed record PatchSpec(
        JsonElement Set,
        System.Collections.Generic.HashSet<string> Removals,
        System.Collections.Generic.Dictionary<string, JsonElement[]> AddToSet,
        System.Collections.Generic.Dictionary<string, JsonElement[]> RemoveFromSet);

    /// <summary>
    /// Spec 041 R2 / defect D-10, extended by spec 050 R1 — the PATCH grammar, closed. <c>set</c>, <c>remove</c>,
    /// <c>addToSet</c> and <c>removeFromSet</c>; a field name in at most one of them, except that one field may be
    /// both removed from and added to (removal first, so one element can be replaced atomically). Everything else
    /// is refused by name.
    /// </summary>
    private static PatchSpec ParsePatch(JsonElement root)
    {
        const string Usage = "Send {\"set\": {…}}, {\"remove\": […]}, {\"addToSet\": {\"field\": […]}} and/or {\"removeFromSet\": {\"field\": […]}}.";
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidParameterException("A PATCH body must be a JSON object.", field: "", remedy: Usage);
        }

        JsonElement setEl = default;
        JsonElement removeEl = default;
        JsonElement addEl = default;
        JsonElement pullEl = default;
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "set":
                    setEl = property.Value;
                    break;
                case "remove":
                    removeEl = property.Value;
                    break;
                case "addToSet":
                    addEl = property.Value;
                    break;
                case "removeFromSet":
                    pullEl = property.Value;
                    break;
                case "push" or "pull" or "pullAll" or "addToSetEach":
                    throw new InvalidParameterException(
                        $"'{property.Name}' is not a PATCH operation. Arrays change by membership (V45).",
                        field: property.Name,
                        remedy: "Use addToSet to add elements and removeFromSet to remove them.");
                default:
                    var suggestion = QueryParser.FindSuggestion(property.Name, PatchOperations);
                    throw new InvalidParameterException(
                        $"'{property.Name}' is not a PATCH operation. PATCH supports 'set', 'remove', 'addToSet' and 'removeFromSet'.",
                        field: property.Name,
                        remedy: suggestion is not null
                            ? $"Did you mean '{suggestion}'?"
                            : "There is no such operation. To change a value computed from the current one (an increment), read the document, then PUT it or PATCH 'set' with If-Match.");
            }
        }

        if (setEl.ValueKind == JsonValueKind.Undefined && removeEl.ValueKind == JsonValueKind.Undefined
            && addEl.ValueKind == JsonValueKind.Undefined && pullEl.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidParameterException(
                "A PATCH body must contain at least one of 'set', 'remove', 'addToSet' or 'removeFromSet'.",
                field: "",
                remedy: Usage);
        }

        var setNames = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (setEl.ValueKind != JsonValueKind.Undefined)
        {
            if (setEl.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidParameterException(
                    "'set' must be an object of field names to values.",
                    field: "set",
                    remedy: "Send \"set\": {\"field\": value}. A null value keeps the field, as null.");
            }

            foreach (var property in setEl.EnumerateObject())
            {
                ValidatePatchFieldName(property.Name, $"set.{property.Name}");
                setNames.Add(property.Name);
            }
        }

        var removals = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (removeEl.ValueKind != JsonValueKind.Undefined)
        {
            if (removeEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidParameterException(
                    "'remove' must be an array of field names.",
                    field: "remove",
                    remedy: "Send \"remove\": [\"field\"].");
            }

            var i = 0;
            foreach (var item in removeEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(item.GetString()))
                {
                    throw new InvalidParameterException(
                        "Each entry in 'remove' must be a non-empty field name.",
                        field: $"remove[{i}]",
                        remedy: "Send \"remove\": [\"field\"].");
                }

                var name = item.GetString()!;
                ValidatePatchFieldName(name, $"remove[{i}]");
                if (setNames.Contains(name))
                {
                    throw new InvalidParameterException(
                        $"'{name}' is both set and removed in one PATCH.",
                        field: name,
                        remedy: $"Either set '{name}' or remove it, not both.");
                }

                removals.Add(name);
                i++;
            }
        }

        var adds = SetOperation(addEl, "addToSet", setNames, removals);
        var pulls = SetOperation(pullEl, "removeFromSet", setNames, removals);
        foreach (var (name, elements) in adds)
        {
            if (pulls.TryGetValue(name, out var removed)
                && elements.Any(e => removed.Any(r => SameElement(e, r))))
            {
                throw new InvalidParameterException(
                    $"An element of '{name}' is both added and removed in one PATCH.",
                    field: name,
                    remedy: "Name each element in addToSet or removeFromSet, not both.");
            }
        }

        return new PatchSpec(setEl, removals, adds, pulls);
    }

    /// <summary>Spec 050 R1: an object mapping a top-level field name to a non-empty array of scalar elements.</summary>
    private static System.Collections.Generic.Dictionary<string, JsonElement[]> SetOperation(
        JsonElement operation,
        string operationName,
        System.Collections.Generic.HashSet<string> setNames,
        System.Collections.Generic.HashSet<string> removals)
    {
        var result = new System.Collections.Generic.Dictionary<string, JsonElement[]>(StringComparer.Ordinal);
        if (operation.ValueKind == JsonValueKind.Undefined)
        {
            return result;
        }

        if (operation.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidParameterException(
                $"'{operationName}' must be an object of field names to element lists.",
                field: operationName,
                remedy: $"Send \"{operationName}\": {{\"field\": [element, …]}}.");
        }

        foreach (var property in operation.EnumerateObject())
        {
            ValidatePatchFieldName(property.Name, $"{operationName}.{property.Name}");
            if (setNames.Contains(property.Name) || removals.Contains(property.Name))
            {
                throw new InvalidParameterException(
                    $"'{property.Name}' is named by '{operationName}' and by set or remove in one PATCH.",
                    field: property.Name,
                    remedy: "Name a field in one operation; only addToSet and removeFromSet may share one.");
            }

            if (property.Value.ValueKind != JsonValueKind.Array || property.Value.GetArrayLength() == 0)
            {
                throw new InvalidParameterException(
                    $"'{operationName}.{property.Name}' must be a non-empty array of elements.",
                    field: $"{operationName}.{property.Name}",
                    remedy: $"Send \"{operationName}\": {{\"{property.Name}\": [element, …]}}.");
            }

            var elements = property.Value.EnumerateArray().Select(e => e.Clone()).ToArray();
            foreach (var element in elements)
            {
                RequireScalarElement(element, property.Name);
            }

            result[property.Name] = elements;
        }

        return result;
    }

    /// <summary>
    /// Spec 050 R3: scalar elements compare by value. Object elements are refused until element equality for
    /// objects is decided (R3.2); null is not an element (V54).
    /// </summary>
    private static void RequireScalarElement(JsonElement element, string field)
    {
        if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            throw new QueryParseException(
                StowErrorCodes.ShapeRefused,
                $"'{field}' holds objects or arrays; addToSet and removeFromSet change arrays of strings, numbers and booleans.",
                field,
                "Set the whole array.");
        }

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new InvalidParameterException(
                $"An element of '{field}' is null; an array element must be a string, number or boolean.",
                field: field,
                remedy: "Leave the null out.");
        }
    }

    /// <summary>The equality <c>contains</c> uses: strings exactly, numbers by value, booleans.</summary>
    private static bool SameElement(JsonElement left, JsonElement right) =>
        (left.ValueKind, right.ValueKind) switch
        {
            (JsonValueKind.String, JsonValueKind.String) => string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal),
            (JsonValueKind.Number, JsonValueKind.Number) => left.GetDecimal() == right.GetDecimal(),
            (JsonValueKind.True, JsonValueKind.True) or (JsonValueKind.False, JsonValueKind.False) => true,
            _ => false,
        };

    private static void ValidatePatchFieldName(string name, string path)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidParameterException(
                "A PATCH field name cannot be empty.",
                field: path,
                remedy: "Name the top-level field to set or remove.");
        }

        if (name.Contains('.'))
        {
            var parent = name.Substring(0, name.IndexOf('.'));
            throw new InvalidParameterException(
                $"PATCH changes top-level fields; '{name}' is a path into '{parent}'.",
                field: path,
                remedy: $"Set the whole '{parent}' object with the change applied.");
        }
    }

    private static async Task<byte[]> ReadBody(HttpContext ctx)
    {
        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var bytes = ms.ToArray();

        if (bytes.Length == 0)
            throw new ArgumentException("A document body is required.");

        try { using var _ = JsonDocument.Parse(bytes); }
        catch (JsonException) { throw new JsonException("The request body is not valid JSON."); }

        return bytes;
    }

    /// <summary>The body with its id: the one it supplies (checked, canonicalised), or a new UUIDv7 (spec 010 R1.2).</summary>
    private static async Task<(byte[] Body, StowId Id)> ReadBodyAndId(HttpContext ctx)
    {
        var body = await ReadBody(ctx);

        StowId id;
        using (var doc = JsonDocument.Parse(body))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("A document must be a JSON object.");
            id = DocumentIdentity.Supplied(doc.RootElement) ?? StowId.New();
        }

        return (DocumentIdentity.EnsureId(body, id), id);
    }

    // AsOf removed by V37: it was the last row's sequence, not a snapshot identity.
    public sealed record WriteResponse(string Id, string Revision, string Outcome);
}
