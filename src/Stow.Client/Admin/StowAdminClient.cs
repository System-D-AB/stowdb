using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Http;

namespace Stow.Client.Admin;

public sealed class StowAdminClient : IStowAdminClient
{
    private readonly StowHttpTransport _transport;

    public StowAdminClient(StowHttpTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public Task<StowResult<CapabilitiesInfo>> GetCapabilitiesAsync(CancellationToken ct = default) =>
        _transport.SendAsync<CapabilitiesInfo>(HttpMethod.Get, "/v2/_capabilities", StowRequestKind.Read, ct: ct);

    public Task<StowResult<WhoAmIInfo>> GetWhoAmIAsync(CancellationToken ct = default) =>
        _transport.SendAsync<WhoAmIInfo>(HttpMethod.Get, "/v2/_whoami", StowRequestKind.Read, ct: ct);

    public async Task<StowResult<IReadOnlyList<DatabaseInfo>>> ListDatabasesAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, "/v2/_dbs", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<IReadOnlyList<DatabaseInfo>>.Failure(res.Error!);
        }

        var list = Array(res.Value, "databases")
            .Select(d => new DatabaseInfo(String(d, "name", "databases[].name"), d.TryGetProperty("isInternal", out var i) && i.GetBoolean()))
            .ToList();
        return StowResult<IReadOnlyList<DatabaseInfo>>.Success(list);
    }

    public Task<StowResult<string>> CreateDatabaseAsync(string databaseName, CancellationToken ct = default) =>
        Named(HttpMethod.Post, "/v2/dbs", new { name = databaseName }, databaseName, ct);

    public Task<StowResult<string>> DropDatabaseAsync(string databaseName, CancellationToken ct = default) =>
        Named(HttpMethod.Delete, $"/v2/dbs/{databaseName}", null, databaseName, ct);

    /// <summary>The stow_boxes of <c>{"boxes":[…]}</c>, the body of <c>GET …/boxes</c>. Used by <see cref="IStowDatabase"/>.</summary>
    internal static IReadOnlyList<BoxInfo> ReadBoxes(JsonElement root, string database) =>
        Array(root, "boxes").Select(b => new BoxInfo(String(b, "name", "boxes[].name"), database)).ToList();

    /// <summary>The capability document exactly as <c>_queryable</c> publishes it (spec 009 R7.2). Used by <see cref="IDocumentBox{T}"/>.</summary>
    internal static QueryableInfo ReadQueryable(JsonElement root, string boxName)
    {
        var fields = Array(root, "fields").Select(f => new QueryableField(
            String(f, "path", "fields[].path"),
            String(f, "type", "fields[].type"),
            f.TryGetProperty("isArray", out var a) && a.GetBoolean(),
            f.TryGetProperty("ignoreCase", out var ic) && ic.GetBoolean(),
            OptionalString(f, "collation"),
            Strings(f, "supportedOperators") ?? [],
            Strings(f, "supportedAggregates"))).ToList();

        var indexes = Array(root, "indexes").Select(i => new QueryableIndex(
            String(i, "name", "indexes[].name"),
            String(i, "kind", "indexes[].kind"),
            OptionalString(i, "direction"),
            i.TryGetProperty("isUnique", out var u) && u.GetBoolean(),
            i.TryGetProperty("ignoreCase", out var ic) && ic.GetBoolean(),
            Strings(i, "fields") ?? [],
            i.TryGetProperty("aggregatePrefixes", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => new AggregatePrefix(String(x, "field", "aggregatePrefixes[].field"), Strings(x, "equalityOn") ?? [])).ToList()
                : null)).ToList();

        return new QueryableInfo(OptionalString(root, "database"), OptionalString(root, "box") ?? boxName, fields, indexes);
    }

    /// <summary>
    /// The observed shape as the server sent it (spec 011 R6); a missing member is a protocol error, never a default.
    /// Used by <see cref="IDocumentBox{T}"/>.
    /// </summary>
    internal static ShapeInfo ReadShape(JsonElement root, string boxName)
    {
        var fields = new Dictionary<string, ShapeFieldInfo>(StringComparer.Ordinal);
        if (!root.TryGetProperty("fields", out var f) || f.ValueKind != JsonValueKind.Object)
        {
            throw new StowProtocolException("The server's _shape reply has no 'fields' object.");
        }

        foreach (var prop in f.EnumerateObject())
        {
            var v = prop.Value;
            var types = new Dictionary<string, int>(StringComparer.Ordinal);
            if (v.TryGetProperty("types", out var t) && t.ValueKind == JsonValueKind.Object)
            {
                foreach (var type in t.EnumerateObject())
                {
                    types[type.Name] = type.Value.GetInt32();
                }
            }

            fields[prop.Name] = new ShapeFieldInfo(
                v.TryGetProperty("present", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : throw new StowProtocolException($"The server's _shape reply has no 'present' for '{prop.Name}'."),
                types,
                v.TryGetProperty("indexed", out var i) && i.ValueKind == JsonValueKind.True,
                OptionalString(v, "declaredType"));
        }

        var sampleSize = root.TryGetProperty("sampleSize", out var s) && s.ValueKind == JsonValueKind.Number
            ? s.GetInt32()
            : throw new StowProtocolException("The server's _shape reply has no 'sampleSize'.");
        var truncated = root.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
        return new ShapeInfo(OptionalString(root, "box") ?? boxName, sampleSize, truncated, fields);
    }

    public async Task<StowResult<string>> ImportDatabaseArchiveAsync(string databaseName, byte[] archiveBytes, bool overwrite = false, CancellationToken ct = default)
    {
        using var content = new ByteArrayContent(archiveBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.stow.archive+zip");

        var url = $"/v2/dbs/{databaseName}/_import?overwrite={overwrite.ToString().ToLowerInvariant()}";
        return await Named(HttpMethod.Post, url, content, databaseName, ct).ConfigureAwait(false);
    }

    public async Task<StowResult<IReadOnlyList<PrincipalInfo>>> ListPrincipalsAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, "/v2/_users", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<IReadOnlyList<PrincipalInfo>>.Failure(res.Error!);
        }

        var list = Array(res.Value, "users").Select(u =>
        {
            var grants = new Dictionary<string, string>();
            if (u.TryGetProperty("grants", out var g) && g.ValueKind == JsonValueKind.Object)
            {
                foreach (var grant in g.EnumerateObject())
                {
                    grants[grant.Name] = WireEnum.Role(grant.Value, $"users[].grants[{grant.Name}]");
                }
            }

            return new PrincipalInfo(String(u, "id", "users[].id"), OptionalString(u, "createdAt") ?? "", grants, OptionalString(u, "kind") ?? "user");
        }).ToList();
        return StowResult<IReadOnlyList<PrincipalInfo>>.Success(list);
    }

    /// <summary>Creates a user and returns the token the server made. No token is ever composed here (spec 009 R6.5).</summary>
    public async Task<StowResult<CreatePrincipalResult>> CreatePrincipalAsync(string id, string secret, CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Post, "/v2/_users", StowRequestKind.Write, new { id, secret }, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<CreatePrincipalResult>.Failure(res.Error!);
        }

        var token = OptionalString(res.Value, "token");
        if (string.IsNullOrEmpty(token))
        {
            throw new StowProtocolException("The server created the user but sent no token. The token cannot be recovered; delete the user and create it again.");
        }

        return StowResult<CreatePrincipalResult>.Success(new CreatePrincipalResult(OptionalString(res.Value, "id") ?? id, secret, token));
    }

    public Task<StowResult<string>> RevokePrincipalAsync(string id, CancellationToken ct = default) =>
        Named(HttpMethod.Delete, $"/v2/_users/{id}", null, id, ct);

    public Task<StowResult<string>> GrantRoleAsync(string userId, string database, string role, CancellationToken ct = default) =>
        Named(HttpMethod.Post, "/v2/_grants", new { userId, database, role }, role, ct);

    public Task<StowResult<string>> RevokeGrantAsync(string userId, string database, CancellationToken ct = default) =>
        Named(HttpMethod.Delete, $"/v2/_grants/{Uri.EscapeDataString(userId)}/{Uri.EscapeDataString(database)}", null, database, ct);

    public Task<StowResult<string>> GetHealthLiveAsync(CancellationToken ct = default) =>
        _transport.SendAsync<string>(HttpMethod.Get, "/health/live", StowRequestKind.Read, ct: ct);

    public Task<StowResult<string>> GetHealthReadyAsync(CancellationToken ct = default) =>
        _transport.SendAsync<string>(HttpMethod.Get, "/health/ready", StowRequestKind.Read, ct: ct);

    /// <summary>
    /// Index definitions from <c>{"indexes":[…]}</c>, the body of <c>GET …/indexes</c> (spec 009 R7.1). Shared with
    /// <see cref="IDocumentBox{T}.ListIndexesAsync"/>.
    /// </summary>
    internal static IReadOnlyList<IndexInfo> ReadIndexes(JsonElement root) =>
        Array(root, "indexes").Select(ReadIndex).ToList();

    /// <summary>One index definition, as <c>GET …/indexes</c> lists it and <c>POST …/indexes</c> returns it.</summary>
    internal static IndexInfo ReadIndex(JsonElement i)
    {
        var details = Array(i, "fields").Select(f => new IndexFieldDetail(
            f.TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt16() : (short)0,
            String(f, "path", "indexes[].fields[].path"),
            OptionalString(f, "declaredType") ?? "",
            OptionalString(f, "collation") ?? "",
            f.TryGetProperty("isArray", out var a) && a.GetBoolean(),
            f.TryGetProperty("ignoreCase", out var ic) && ic.GetBoolean())).ToList();

        return new IndexInfo(
            String(i, "name", "indexes[].name"),
            details.Select(d => d.Path).ToList(),
            WireEnum.Parse<IndexKind>(OptionalString(i, "kind"), "indexes[].kind"),
            i.TryGetProperty("unique", out var u) && u.GetBoolean(),
            WireEnum.Parse<IndexState>(OptionalString(i, "state"), "indexes[].state"),
            details,
            OptionalString(i, "direction") ?? "");
    }

    // ---- Spec 005: physical backup ----

    public async Task<StowResult<BackupSetInfo?>> StartBackupAsync(string? label = null, bool wait = false, CancellationToken ct = default)
    {
        object? body = label is null ? null : new { label };
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Post, wait ? "/v2/_backups?wait=true" : "/v2/_backups", StowRequestKind.Write, body, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<BackupSetInfo?>.Failure(res.Error!);
        }

        return StowResult<BackupSetInfo?>.Success(wait ? ReadBackupSet(res.Value) : null);
    }

    public async Task<StowResult<BackupProgressInfo?>> GetRunningBackupAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, "/v2/_backups/_running", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return res.Error!.Code == "not_found"
                ? StowResult<BackupProgressInfo?>.Success(null)
                : StowResult<BackupProgressInfo?>.Failure(res.Error!);
        }

        var v = res.Value;
        return StowResult<BackupProgressInfo?>.Success(new BackupProgressInfo(
            v.GetProperty("started").GetDateTimeOffset(),
            v.GetProperty("databasesDone").GetInt32(),
            v.GetProperty("databasesTotal").GetInt32(),
            v.GetProperty("bytesCopied").GetInt64()));
    }

    public async Task<StowResult<bool>> CancelBackupAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Delete, "/v2/_backups/_running", StowRequestKind.Write, ct: ct).ConfigureAwait(false);
        if (res.IsSuccess)
        {
            return StowResult<bool>.Success(true);
        }

        return res.Error!.Code == "not_found" ? StowResult<bool>.Success(false) : StowResult<bool>.Failure(res.Error!);
    }

    public async Task<StowResult<BackupListInfo>> ListBackupsAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, "/v2/_backups", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<BackupListInfo>.Failure(res.Error!);
        }

        var v = res.Value;
        return StowResult<BackupListInfo>.Success(new BackupListInfo(
            Array(v, "sets").Select(ReadBackupSet).ToList(),
            Strings(v, "damaged") ?? [],
            v.TryGetProperty("stale", out var stale) && stale.ValueKind == JsonValueKind.True));
    }

    public async Task<StowResult<BackupSetInfo>> GetBackupAsync(string setId, CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, $"/v2/_backups/{Uri.EscapeDataString(setId)}", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return res.IsSuccess ? StowResult<BackupSetInfo>.Success(ReadBackupSet(res.Value)) : StowResult<BackupSetInfo>.Failure(res.Error!);
    }

    public async Task<StowResult<BackupVerifyInfo>> VerifyBackupAsync(string setId, bool deep = false, CancellationToken ct = default)
    {
        // A verify writes nothing, but it is not idempotent in cost: sent once, as a write is.
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Post, $"/v2/_backups/{Uri.EscapeDataString(setId)}/_verify", StowRequestKind.Write, new { deep }, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<BackupVerifyInfo>.Failure(res.Error!);
        }

        var v = res.Value;
        return StowResult<BackupVerifyInfo>.Success(new BackupVerifyInfo(
            String(v, "setId", "setId"),
            v.GetProperty("deep").GetBoolean(),
            v.GetProperty("ok").GetBoolean(),
            Array(v, "databases").Select(d => new DatabaseVerifyInfo(String(d, "name", "databases[].name"), d.GetProperty("ok").GetBoolean(), OptionalString(d, "problem"))).ToList()));
    }

    public async Task<StowResult<BackupPurgeInfo>> PurgeBackupsAsync(int keepLast, CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Post, "/v2/_backups/_purge", StowRequestKind.Write, new { keepLast }, ct: ct).ConfigureAwait(false);
        if (!res.IsSuccess)
        {
            return StowResult<BackupPurgeInfo>.Failure(res.Error!);
        }

        var v = res.Value;
        return StowResult<BackupPurgeInfo>.Success(new BackupPurgeInfo(
            Strings(v, "kept") ?? [],
            Strings(v, "deleted") ?? [],
            v.TryGetProperty("enginesDeleted", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0));
    }

    public Task<StowResult<string>> RestoreBackupCopyAsync(string setId, string database, string asName, CancellationToken ct = default) =>
        Named(HttpMethod.Post, $"/v2/_backups/{Uri.EscapeDataString(setId)}/_restore", new { database, @as = asName }, asName, ct);

    public Task<StowResult<string>> SwapDatabasesAsync(string database, string with, CancellationToken ct = default) =>
        Named(HttpMethod.Post, $"/v2/dbs/{Uri.EscapeDataString(database)}/_swap", new { with }, database, ct);

    private static BackupSetInfo ReadBackupSet(JsonElement s) => new(
        String(s, "id", "id"),
        OptionalString(s, "label"),
        OptionalString(s, "node") ?? "",
        s.GetProperty("started").GetDateTimeOffset(),
        s.GetProperty("completed").GetDateTimeOffset(),
        Array(s, "databases").Select(d => new BackupDatabaseEntryInfo(
            String(d, "name", "databases[].name"),
            d.GetProperty("bytes").GetInt64(),
            d.GetProperty("files").GetInt32(),
            d.GetProperty("sequence").GetInt64())).ToList(),
        Array(s, "omitted").Select(o => new BackupOmissionInfo(String(o, "name", "omitted[].name"), OptionalString(o, "reason") ?? "")).ToList());

    private Task<StowResult<string>> Named(HttpMethod method, string path, object? body, string name, CancellationToken ct) =>
        Named(_transport, method, path, body, name, ct);

    /// <summary>A write whose answer is the name it acted on. Shared with <see cref="IStowDatabase"/>.</summary>
    internal static async Task<StowResult<string>> Named(StowHttpTransport transport, HttpMethod method, string path, object? body, string name, CancellationToken ct)
    {
        var res = await transport.SendAsync<JsonElement>(method, path, StowRequestKind.Write, body, ct: ct).ConfigureAwait(false);
        return res.IsSuccess ? StowResult<string>.Success(name, res.Revision) : StowResult<string>.Failure(res.Error!);
    }

    private static IEnumerable<JsonElement> Array(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : throw new StowProtocolException($"The server's reply has no '{property}' array.");

    private static string String(JsonElement element, string property, string field) =>
        OptionalString(element, property) ?? throw new StowProtocolException($"The server's reply has no '{field}'.");

    private static string? OptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static List<string>? Strings(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList()
            : null;
}
