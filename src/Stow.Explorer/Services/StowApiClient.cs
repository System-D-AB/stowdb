using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client;
using Stow.Client.Admin;
using Stow.Client.Http;

namespace Stow.Explorer.Services;

/// <summary>
/// Explorer gateway backed by Stow.Client: one connection per server and credential, a database handle per database
/// (spec 014 R6.1).
/// Dogfoods Stow.Client's resilient transport, idempotency headers, sequence tracking, and admin APIs.
/// </summary>
public class StowApiClient
{
    private readonly HttpClient _http;
    private readonly ExplorerSession _session;
    private readonly ConcurrentDictionary<string, StowClient> _connections = new();

    public StowApiClient(HttpClient http, ExplorerSession session)
    {
        _http = http;
        _session = session;
    }

    /// <summary>The connection to a server under a credential, made once and shared by every database on it.</summary>
    public StowClient Connection(string? customServerUrl = null, string? customToken = null)
    {
        var baseUrl = customServerUrl ?? _session.ServerUrl ?? "http://127.0.0.1:5000";
        var token = customToken ?? _session.Token;
        return _connections.GetOrAdd($"{baseUrl}|{token}", _ => new StowClient(
            new StowClientOptions { BaseUrl = baseUrl, AuthToken = token, Timeout = TimeSpan.FromSeconds(15), MaxRetries = 2 }, _http));
    }

    /// <summary>A database on the session's connection.</summary>
    public IStowDatabase Database(string db) => Connection().GetDatabase(db);

    // The Explorer has no document types, so it opens stow_boxes as JsonElement until the client reads untyped
    // documents itself (V73, the client series' next item).
    private IDocumentBox<JsonElement> BoxOf(string db, string box) => Database(db).Box<JsonElement>(box);

    public async Task<ApiResponse<CapabilitiesResponse>> GetCapabilitiesAsync(string? serverUrl = null, CancellationToken ct = default)
    {
        var client = Connection(customServerUrl: serverUrl);
        var res = await client.Admin.GetCapabilitiesAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var data = new CapabilitiesResponse
            {
                Protocol = res.Value.Protocol,
                StorageFormat = res.Value.StorageFormat,
                Server = res.Value.Server
            };
            return new ApiResponse<CapabilitiesResponse>(true, 200, data, null, null, "");
        }
        return MapError<CapabilitiesResponse, CapabilitiesInfo>(res);
    }

    public async Task<ApiResponse<WhoAmIResponse>> GetWhoAmIAsync(string? serverUrl = null, string? token = null, CancellationToken ct = default)
    {
        var client = Connection(customServerUrl: serverUrl, customToken: token);
        var res = await client.Admin.GetWhoAmIAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var data = new WhoAmIResponse
            {
                Id = res.Value.UserId,
                Name = res.Value.UserId,
                Kind = res.Value.Role,
                DatabaseRoles = res.Value.Grants ?? (!string.IsNullOrEmpty(res.Value.Database) && !string.IsNullOrEmpty(res.Value.Role)
                    ? new Dictionary<string, string> { { res.Value.Database, res.Value.Role } }
                    : new Dictionary<string, string>())
            };
            return new ApiResponse<WhoAmIResponse>(true, 200, data, null, null, "");
        }
        return MapError<WhoAmIResponse, WhoAmIInfo>(res);
    }

    public async Task<ApiResponse<List<DatabaseItem>>> GetDatabasesAsync(CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.ListDatabasesAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var list = res.Value.Select(d => new DatabaseItem { Name = d.Name, IsInternal = d.IsInternal }).ToList();
            return new ApiResponse<List<DatabaseItem>>(true, 200, list, null, null, "");
        }
        return MapError<List<DatabaseItem>, IReadOnlyList<Stow.Client.Admin.DatabaseInfo>>(res);
    }

    public async Task<ApiResponse<object>> CreateDatabaseAsync(string name, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.CreateDatabaseAsync(name, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 201, new { name }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<object>> DropDatabaseAsync(string name, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.DropDatabaseAsync(name, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { dropped = name }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<List<BoxItem>>> GetBoxesAsync(string db, CancellationToken ct = default)
    {
        var res = await Database(db).ListBoxesAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var list = res.Value.Select(c => new BoxItem { Name = c.Name }).ToList();
            return new ApiResponse<List<BoxItem>>(true, 200, list, null, null, "");
        }
        return MapError<List<BoxItem>, IReadOnlyList<Stow.Client.Admin.BoxInfo>>(res);
    }

    public async Task<ApiResponse<object>> CreateBoxAsync(string db, string name, CancellationToken ct = default)
    {
        var res = await Database(db).CreateBoxAsync(name, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 201, new { name }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<object>> DropBoxAsync(string db, string name, CancellationToken ct = default)
    {
        var res = await Database(db).DropBoxAsync(name, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { dropped = name }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<QueryResultDto>> GetDocumentsAsync(string db, string box, int take = 20, string? after = null, CancellationToken ct = default)
    {
        var client = Connection();
        var url = $"/v2/dbs/{db}/boxes/{box}/documents?take={take}";
        if (!string.IsNullOrEmpty(after)) url += $"&after={Uri.EscapeDataString(after)}";

        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Get, url, StowRequestKind.Read, ct: ct);
        if (res.IsSuccess)
        {
            var dto = ParseQueryResult(res.Value, box);
            return new ApiResponse<QueryResultDto>(true, 200, dto, null, res.Revision?.ToString(), "");
        }
        return MapError<QueryResultDto, JsonElement>(res);
    }

    public async Task<ApiResponse<string>> GetDocumentRawAsync(string db, string box, string id, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<string>(HttpMethod.Get, $"/v2/dbs/{db}/boxes/{box}/documents/{id}/raw", StowRequestKind.Read, ct: ct);
        return MapTransportResult(res);
    }

    public async Task<ApiResponse<DocumentResponseDto>> GetDocumentAsync(string db, string box, string id, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<DocumentResponseDto>(HttpMethod.Get, $"/v2/dbs/{db}/boxes/{box}/documents/{id}", StowRequestKind.Read, ct: ct);
        // The wire carries the revision in the ETag, not in the body; without this the editor's If-Match is 0 and every save is a 409.
        if (res.IsSuccess && res.Value is { } dto && res.Revision is { } rev) dto.Revision = rev;
        return MapTransportResult(res);
    }

    public async Task<ApiResponse<object>> SaveDocumentAsync(string db, string box, string id, string json, string? ifMatch = null, CancellationToken ct = default)
    {
        var client = Connection();
        long? revision = long.TryParse(ifMatch?.Trim('"'), out var r) ? r : null;
        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Put, $"/v2/dbs/{db}/boxes/{box}/documents/{id}", StowRequestKind.Write, json, revision, ct);
        return MapTransportResult<object, JsonElement>(res);
    }

    public async Task<ApiResponse<object>> CreateDocumentAsync(string db, string box, string json, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Post, $"/v2/dbs/{db}/boxes/{box}/documents", StowRequestKind.Write, json, ct: ct);
        return MapTransportResult<object, JsonElement>(res);
    }

    public async Task<ApiResponse<object>> DeleteDocumentAsync(string db, string box, string id, string? ifMatch = null, CancellationToken ct = default)
    {
        var client = Connection();
        long? revision = long.TryParse(ifMatch?.Trim('"'), out var r) ? r : null;
        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Delete, $"/v2/dbs/{db}/boxes/{box}/documents/{id}", StowRequestKind.Write, ifMatchRevision: revision, ct: ct);
        return MapTransportResult<object, JsonElement>(res);
    }

    public async Task<ApiResponse<QueryableDocumentDto>> GetQueryableAsync(string db, string box, CancellationToken ct = default)
    {
        var res = await BoxOf(db, box).GetQueryableAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            // The capability document as the server sends it (spec 009 R7.2): fields with their operators, and indexes.
            var dto = new QueryableDocumentDto
            {
                Box = res.Value.Box,
                Indexes = res.Value.Indexes.Select(i => new QueryableIndexDto
                {
                    Name = i.Name,
                    Fields = i.Fields.ToList(),
                    Kind = i.Kind,
                    Unique = i.IsUnique,
                    SortDirection = i.Direction,
                    IgnoreCase = i.IgnoreCase
                }).ToList(),
                Fields = res.Value.Fields.Select(f => new QueryableFieldDto
                {
                    Name = f.Path,
                    Type = f.Type,
                    Operators = f.SupportedOperators.ToList()
                }).ToList()
            };
            return new ApiResponse<QueryableDocumentDto>(true, 200, dto, null, null, "");
        }
        return MapError<QueryableDocumentDto, QueryableInfo>(res);
    }

    public async Task<ApiResponse<ShapeDocumentDto>> GetShapeAsync(string db, string box, CancellationToken ct = default)
    {
        var res = await BoxOf(db, box).GetShapeAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var dto = new ShapeDocumentDto
            {
                Box = res.Value.Box,
                SampleSize = res.Value.SampleSize,
                Truncated = res.Value.Truncated,
                Fields = res.Value.Fields.ToDictionary(
                    kvp => kvp.Key,
                    kvp => new ShapeFieldDto { Present = kvp.Value.Present, Types = new Dictionary<string, int>(kvp.Value.Types), Indexed = kvp.Value.Indexed, DeclaredType = kvp.Value.DeclaredType }
                )
            };
            return new ApiResponse<ShapeDocumentDto>(true, 200, dto, null, null, "");
        }
        return MapError<ShapeDocumentDto, ShapeInfo>(res);
    }

    public async Task<ApiResponse<QueryResultDto>> ExecuteQueryAsync(string db, string box, object queryBody, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Post, $"/v2/dbs/{db}/boxes/{box}/_query", StowRequestKind.Read, queryBody, ct: ct);
        if (res.IsSuccess)
        {
            var dto = ParseQueryResult(res.Value, box);
            return new ApiResponse<QueryResultDto>(true, 200, dto, null, res.Revision?.ToString(), "");
        }
        return MapError<QueryResultDto, JsonElement>(res);
    }

    /// <summary>A revision as the server writes it: a number, or its digits as a string.</summary>
    private static long? RevisionOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var n) => n,
        JsonValueKind.String when long.TryParse(value.GetString(), out var s) => s,
        _ => null,
    };

    private static QueryResultDto ParseQueryResult(JsonElement root, string? box)
    {
        var dto = new QueryResultDto { Box = box };
        if (root.ValueKind != JsonValueKind.Object) return dto;

        if (root.TryGetProperty("next", out var nextEl) && nextEl.ValueKind == JsonValueKind.String)
            dto.Next = nextEl.GetString();
        if (root.TryGetProperty("total", out var totalEl) && totalEl.TryGetInt64(out var tot))
            dto.TotalCount = tot;

        if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("document", out var docEl))
                {
                    dto.Items.Add(docEl.Clone());
                    dto.Revisions.Add(item.TryGetProperty("revision", out var rev) ? RevisionOf(rev) : null);
                }
                else
                {
                    dto.Items.Add(item.Clone());
                    dto.Revisions.Add(null);
                }
            }
        }
        return dto;
    }

    public async Task<ApiResponse<CountResultDto>> ExecuteCountAsync(string db, string box, object queryBody, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<CountResultDto>(HttpMethod.Post, $"/v2/dbs/{db}/boxes/{box}/_count", StowRequestKind.Read, queryBody, ct: ct);
        return MapTransportResult(res);
    }

    public async Task<ApiResponse<ExplainResultDto>> ExecuteExplainAsync(string db, string box, object queryBody, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<ExplainResultDto>(HttpMethod.Post, $"/v2/dbs/{db}/boxes/{box}/_explain", StowRequestKind.Read, queryBody, ct: ct);
        return MapTransportResult(res);
    }

    public async Task<ApiResponse<List<IndexItemDto>>> GetIndexesAsync(string db, string box, CancellationToken ct = default)
    {
        var res = await BoxOf(db, box).ListIndexesAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var list = res.Value.Select(i => new IndexItemDto
            {
                Name = i.Name,
                Fields = i.Fields.ToList(),
                FieldTypes = (i.FieldDetails ?? []).Select(f => f.DeclaredType).ToList(),
                Kind = i.Kind.ToString(),
                IsUnique = i.IsUnique,
                State = i.State.ToString(),
                Direction = i.Direction,
                FieldIsArray = (i.FieldDetails ?? []).Select(f => f.IsArray).ToList(),
                IgnoreCase = (i.FieldDetails ?? []).Any(f => f.IgnoreCase || string.Equals(f.Collation, "FOLD_INVARIANT", StringComparison.OrdinalIgnoreCase))
            }).ToList();
            return new ApiResponse<List<IndexItemDto>>(true, 200, list, null, null, "");
        }
        return MapError<List<IndexItemDto>, IReadOnlyList<Stow.Client.Admin.IndexInfo>>(res);
    }

    public async Task<ApiResponse<object>> CreateIndexAsync(string db, string box, object indexRequest, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Transport.SendAsync<JsonElement>(HttpMethod.Post, $"/v2/dbs/{db}/boxes/{box}/indexes", StowRequestKind.Write, indexRequest, ct: ct);
        return MapTransportResult<object, JsonElement>(res);
    }

    public async Task<ApiResponse<object>> DropIndexAsync(string db, string box, string indexName, CancellationToken ct = default)
    {
        var res = await BoxOf(db, box).DropIndexAsync(indexName, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { dropped = indexName }, null, null, "");
        }
        return MapError<object, bool>(res);
    }

    public async Task<ApiResponse<List<UserItemDto>>> GetUsersAsync(CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.ListPrincipalsAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            var list = res.Value.Select(u => new UserItemDto
            {
                Id = u.Id,
                CreatedAt = u.CreatedAt,
                Grants = u.Grants != null ? new Dictionary<string, string>(u.Grants) : new Dictionary<string, string>()
            }).ToList();
            return new ApiResponse<List<UserItemDto>>(true, 200, list, null, null, "");
        }
        return MapError<List<UserItemDto>, IReadOnlyList<PrincipalInfo>>(res);
    }

    public async Task<ApiResponse<CreateUserResponseDto>> CreateUserAsync(string id, string secret, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.CreatePrincipalAsync(id, secret, ct);
        if (res.IsSuccess && res.Value != null)
        {
            var dto = new CreateUserResponseDto { Id = res.Value.Id, Token = res.Value.Token };
            return new ApiResponse<CreateUserResponseDto>(true, 201, dto, null, null, "");
        }
        return MapError<CreateUserResponseDto, CreatePrincipalResult>(res);
    }

    public async Task<ApiResponse<object>> RevokeUserAsync(string id, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.RevokePrincipalAsync(id, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { revoked = id }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<object>> GrantRoleAsync(string userId, string database, string role, CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.GrantRoleAsync(userId, database, role, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { granted = role }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<object>> RevokeGrantAsync(string userId, string database, CancellationToken ct = default)
    {
        var res = await Connection().Admin.RevokeGrantAsync(userId, database, ct);
        if (res.IsSuccess)
        {
            return new ApiResponse<object>(true, 200, new { revoked = database }, null, null, "");
        }
        return MapError<object, string>(res);
    }

    public async Task<ApiResponse<string>> GetHealthLiveAsync(CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.GetHealthLiveAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            return new ApiResponse<string>(true, 200, res.Value, null, null, res.Value);
        }
        return MapError<string, string>(res);
    }

    public async Task<ApiResponse<string>> GetHealthReadyAsync(CancellationToken ct = default)
    {
        var client = Connection();
        var res = await client.Admin.GetHealthReadyAsync(ct);
        if (res.IsSuccess && res.Value != null)
        {
            return new ApiResponse<string>(true, 200, res.Value, null, null, res.Value);
        }
        return MapError<string, string>(res);
    }

    private static ApiResponse<T> MapError<T>(StowErrorDetails? err)
    {
        var env = err != null ? new ErrorEnvelope
        {
            Code = err.Code,
            Message = err.Message,
            Field = err.Field,
            Remedy = err.Remedy,
            Position = err.Position,
            Token = err.Token
        } : new ErrorEnvelope { Code = "error", Message = "Unknown error" };

        int status = err?.StatusCode ?? 500;
        return new ApiResponse<T>(false, status, default, env, null, "");
    }

    private static ApiResponse<T> MapError<T, TIn>(StowResult<TIn> res)
    {
        return MapError<T>(res.Error);
    }

    private static ApiResponse<T> MapTransportResult<T>(StowResult<T> res)
    {
        if (res.IsSuccess)
        {
            return new ApiResponse<T>(true, 200, res.Value, null, res.Revision?.ToString(), "");
        }
        return MapError<T, T>(res);
    }

    private static ApiResponse<TOut> MapTransportResult<TOut, TIn>(StowResult<TIn> res)
    {
        if (res.IsSuccess)
        {
            return new ApiResponse<TOut>(true, 200, (TOut)(object)res.Value!, null, res.Revision?.ToString(), "");
        }
        return MapError<TOut, TIn>(res);
    }
}

// DTOs

public record ApiResponse<T>(bool IsSuccess, int StatusCode, T? Data, ErrorEnvelope? Error, string? ETag, string RawContent);

public class ErrorEnvelope
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Box { get; set; }
    public string? Field { get; set; }
    public string? Remedy { get; set; }
    public string? Queryable { get; set; }
    /// <summary>Spec 015 R3.1: on a text <c>where</c> refusal, the 0-based character offset of the offending token.</summary>
    public int? Position { get; set; }
    /// <summary>Spec 015 R3.1: on a text <c>where</c> refusal, the offending token (at most 80 characters).</summary>
    public string? Token { get; set; }
}

public class CapabilitiesResponse
{
    public string Protocol { get; set; } = "";
    public int StorageFormat { get; set; }
    public string Server { get; set; } = "";
}

public class DatabaseItem
{
    public string Name { get; set; } = "";
    public bool IsInternal { get; set; }
}

public class BoxItem
{
    public string Name { get; set; } = "";
    /// <summary>
    /// Null when the server has not said. <c>GET /v2/dbs/{db}/boxes</c> returns a name
    /// and an id type and nothing else, so this is null for every stow_box today - see
    /// <c>v2-007/artifacts/api-gaps.md</c>. It is nullable rather than zero because a sidebar
    /// reading "0 idx" beside a header reading "Indexes (3)" is a contradiction the user has to
    /// resolve, and the resolution is that one of them is lying.
    /// </summary>
    public int? IndexCount { get; set; }
}

public class DocumentResponseDto
{
    public string Id { get; set; } = "";
    public long Revision { get; set; }
    public JsonElement Document { get; set; }
}

public class QueryResultDto
{
    public string? Box { get; set; }
    public List<JsonElement> Items { get; set; } = new();

    /// <summary>Each item's revision, as the server sent it beside the document (spec 007 R1.3); null where none.</summary>
    public List<long?> Revisions { get; set; } = new();

    public long? RevisionOf(int index) => index < Revisions.Count ? Revisions[index] : null;

    public List<JsonElement> Documents => Items;
    public List<QueryFailureDto> Failures { get; set; } = new();
    public string? Next { get; set; }
    public string? NextAfter => Next;
    public long? TotalCount { get; set; }
}

public class QueryFailureDto
{
    public string Id { get; set; } = "";
    public string Reason { get; set; } = "";
}

public class CountResultDto
{
    public string? Box { get; set; }
    public long Count { get; set; }

    /// <summary>"eq" when the count is exact, "gte" when the server stopped at its bound (spec 011 R4).</summary>
    public string? Relation { get; set; }
}

/// <summary>What <c>_explain</c> answers (protocol § 5.14), and nothing invented: no estimate, no index id.</summary>
public class ExplainResultDto
{
    public string? Index { get; set; }
    public string? Strategy { get; set; }
    public bool Covered { get; set; }
    public string? Plan { get; set; }

    /// <summary>The leading index field's bounds, as the query gave them; absent when the plan is not one scan.</summary>
    public JsonElement? KeyRange { get; set; }
}

public class QueryableFieldDto
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public List<string> Operators { get; set; } = new();
}

public class QueryableDocumentDto
{
    public string? Box { get; set; }
    public List<QueryableIndexDto> Indexes { get; set; } = new();
    public List<QueryableFieldDto> Fields { get; set; } = new();
}

public class QueryableIndexDto
{
    public string Name { get; set; } = "";
    public List<string> Fields { get; set; } = new();
    public string Kind { get; set; } = "";
    public bool Unique { get; set; }
    public bool IsUnique => Unique;
    public string? SortDirection { get; set; }
    public bool IgnoreCase { get; set; }
}

public class ShapeDocumentDto
{
    public string? Box { get; set; }
    public int SampleSize { get; set; }
    public bool Truncated { get; set; }
    public Dictionary<string, ShapeFieldDto> Fields { get; set; } = new();
}

public class ShapeFieldDto
{
    public int Present { get; set; }
    public Dictionary<string, int> Types { get; set; } = new();
    public bool Indexed { get; set; }
    public string? DeclaredType { get; set; }
}

public class IndexItemDto
{
    public string Name { get; set; } = "";

    // GET /indexes is the index DEFINITION endpoint: fields are objects. (_queryable, the
    // capability document, is the one that publishes bare names.) 'slot' is deliberately not
    // on the wire — Model S physical layout, reassignable under V33.2.
    public List<string> Fields { get; set; } = new();
    public List<string> FieldTypes { get; set; } = new();

    public string Kind { get; set; } = "";
    public bool IsUnique { get; set; }
    public string State { get; set; } = "";
    public bool IgnoreCase { get; set; }

    /// <summary>The whole index's direction (V33.1): <c>asc</c> or <c>desc</c>.</summary>
    public string Direction { get; set; } = "";

    /// <summary>Per field, whether it is an array path.</summary>
    public List<bool> FieldIsArray { get; set; } = new();
}

public class UserItemDto
{
    public string Id { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public Dictionary<string, string> Grants { get; set; } = new();
}

public class CreateUserResponseDto
{
    public string Id { get; set; } = "";
    public string? Token { get; set; }
}
