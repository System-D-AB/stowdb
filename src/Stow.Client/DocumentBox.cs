using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Stow.Client.Admin;
using Stow.Client.Batch;
using Stow.Client.Http;
using Stow.Client.Mapping;

namespace Stow.Client;

internal sealed class DocumentBox<T> : IDocumentBox<T>
{
    private readonly StowHttpTransport _transport;
    private readonly string _database;
    private readonly string _box;
    private readonly ModelMetadata<T> _metadata;

    public string DatabaseName => _database;
    public string BoxName => _box;

    public DocumentBox(StowHttpTransport transport, string database, string? box = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _metadata = ModelMetadataCache<T>.Metadata;
        _box = box ?? _metadata.DefaultBoxName;
        _transport.Documents.Map(typeof(T)).ValidateDocument();   // spec 010 R2.3: no other field may be stored as id
    }

    private string Box => $"/v2/dbs/{_database}/boxes/{_box}";
    private string Documents => $"{Box}/documents";
    private string Document(StowId id) => $"{Documents}/{Uri.EscapeDataString(id.ToString())}";

    public async Task<StowResult<T>> GetAsync(StowId id, CancellationToken ct = default)
    {
        var raw = await _transport.SendAsync<byte[]>(HttpMethod.Get, Document(id), StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        var result = raw.IsSuccess
            ? StowResult<T>.Success(_transport.Documents.Deserialize<T>(raw.Value), raw.Revision)
            : StowResult<T>.Failure(raw.Error!);
        return result with { Node = raw.Node, Lag = raw.Lag };
    }

    public Task<StowResult<byte[]>> GetRawAsync(StowId id, CancellationToken ct = default) =>
        _transport.SendAsync<byte[]>(HttpMethod.Get, $"{Document(id)}/raw", StowRequestKind.Read, ct: ct);

    public async Task<StowResult<WriteReceipt>> InsertAsync(T document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        _metadata.IdAccessor.Prepare(document);
        var body = _transport.Documents.SerializeDocument(document);
        // A type with no id property learns its id from the reply (spec 010 R2.5).
        return Receipt(await _transport.SendAsync<JsonElement>(HttpMethod.Post, Documents, StowRequestKind.Write, body, ct: ct).ConfigureAwait(false));
    }

    public async Task<StowResult<WriteReceipt>> SaveAsync(T document, long? expectedRevision = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var id = _metadata.IdAccessor.Prepare(document)
            ?? throw new StowMappingException(
                $"{typeof(T).Name} has no id property, so the document does not say which one to save. Use SaveAsync(id, document).");
        return await PutAsync(id, document, expectedRevision, ct).ConfigureAwait(false);
    }

    public async Task<StowResult<WriteReceipt>> SaveAsync(StowId id, T document, long? expectedRevision = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (id.IsEmpty)
        {
            throw new ArgumentException("The id is empty.", nameof(id));
        }

        if (_metadata.IdAccessor.HasIdProperty)
        {
            var own = _metadata.IdAccessor.GetId(document);
            if (own is { } existing && existing != id)
            {
                throw new ArgumentException(
                    $"The document's {_metadata.IdAccessor.PropertyName} is {existing} but it is being saved as {id}. An id never changes.",
                    nameof(document));
            }

            _metadata.IdAccessor.Assign(document, id);
        }

        return await PutAsync(id, document, expectedRevision, ct).ConfigureAwait(false);
    }

    private async Task<StowResult<WriteReceipt>> PutAsync(StowId id, T document, long? expectedRevision, CancellationToken ct)
    {
        var body = _transport.Documents.SerializeDocument(document);
        return Receipt(await _transport.SendAsync<JsonElement>(HttpMethod.Put, Document(id), StowRequestKind.Write, body, expectedRevision, ct).ConfigureAwait(false));
    }

    public Task<StowResult<WriteReceipt>> UpdateAsync(T document, long? expectedRevision = null, CancellationToken ct = default) =>
        SaveAsync(document, expectedRevision, ct);

    public async Task<StowResult<WriteReceipt>> DeleteAsync(StowId id, long? expectedRevision = null, CancellationToken ct = default) =>
        Receipt(await _transport.SendAsync<JsonElement>(HttpMethod.Delete, Document(id), StowRequestKind.Write, ifMatchRevision: expectedRevision, ct: ct).ConfigureAwait(false));

    public async Task<StowResult<WriteReceipt>> PatchAsync(
        StowId id,
        Action<IPatchBuilder<T>> patch,
        long? expectedRevision = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var builder = new PatchBuilder<T>(_transport.Documents);
        patch(builder);
        return Receipt(await _transport.SendAsync<JsonElement>(HttpMethod.Patch, Document(id), StowRequestKind.Write, builder.Request, expectedRevision, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// A single write's receipt, read from the server's reply <c>{"id","revision","outcome"}</c> (spec 009 R6.1). The
    /// outcome is the server's, never inferred from the call; one the client does not know is refused by name (R6.4).
    /// </summary>
    private static StowResult<WriteReceipt> Receipt(StowResult<JsonElement> result)
    {
        if (!result.IsSuccess)
        {
            return StowResult<WriteReceipt>.Failure(result.Error!);
        }

        var reply = result.Value;
        if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            throw new StowProtocolException("The server's write reply has no 'id'.");
        }

        var outcome = WireEnum.Outcome(reply.TryGetProperty("outcome", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null, "outcome");

        // A deleted document has no revision; every other write has one.
        var sent = reply.TryGetProperty("revision", out var rev) ? (rev.ValueKind == JsonValueKind.String ? rev.GetString() : rev.GetRawText()) : null;
        var revision = result.Revision
            ?? (long.TryParse(sent, out var parsed) ? parsed
                : outcome == WriteOutcome.Deleted ? 0
                : throw new StowProtocolException($"The server sent '{sent}' for revision, which is not a revision."));
        return StowResult<WriteReceipt>.Success(new WriteReceipt(StowId.Parse(id.GetString()!), revision, outcome), result.Revision);
    }

    public async Task<IReadOnlyList<StowResult<T>>> GetManyAsync(IEnumerable<StowId> ids, CancellationToken ct = default)
    {
        var idList = ids.ToList();
        var results = new List<StowResult<T>>(idList.Count);
        foreach (var chunk in BatchChunker.Chunk(idList, _transport.Options.MaxBatchChunkSize))
        {
            var request = new BatchRequest { Get = chunk.Select(id => id.ToString()).ToList() };
            var response = await SendBatchAsync(request, StowRequestKind.Read, ct).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                results.AddRange(chunk.Select(_ => StowResult<T>.Failure(response.Error!)));
                continue;
            }

            var items = ById(response.Value?.Get, i => i.Id, "get");
            foreach (var id in chunk)
            {
                var item = Item(items, id, "get");
                results.Add(item.Found && item.Document.HasValue
                    ? StowResult<T>.Success(_transport.Documents.Deserialize<T>(item.Document.Value), item.Revision)
                    : StowResult<T>.Failure(ServerError(item.ErrorCode, item.ErrorMessage)));
            }
        }

        return results;
    }

    public Task<IReadOnlyList<DocumentResult<T>>> SaveManyAsync(IEnumerable<T> documents, CancellationToken ct = default) =>
        WriteManyAsync(documents, insert: false, ct);

    /// <summary>Inserts through <c>_batch</c>'s <c>insert</c>: a document whose id exists is refused, never overwritten (spec 009 R3.4).</summary>
    public Task<IReadOnlyList<DocumentResult<T>>> InsertManyAsync(IEnumerable<T> documents, CancellationToken ct = default) =>
        WriteManyAsync(documents, insert: true, ct);

    /// <summary>
    /// Saves or inserts in batches. Each document is reported from its own result, matched by id: a failed item is never
    /// a success, and a whole-batch refusal gives every item the server's error (spec 009 R6.2).
    /// </summary>
    private async Task<IReadOnlyList<DocumentResult<T>>> WriteManyAsync(IEnumerable<T> documents, bool insert, CancellationToken ct)
    {
        var section = insert ? "insert" : "save";
        var results = new List<DocumentResult<T>>();
        foreach (var chunk in BatchChunker.Chunk(documents.ToList(), _transport.Options.MaxBatchChunkSize))
        {
            // A type with no id property is given its ids here, so every result can be matched to its document.
            var ids = new List<StowId>(chunk.Count);
            var bodies = new List<object>(chunk.Count);
            foreach (var doc in chunk)
            {
                ArgumentNullException.ThrowIfNull(doc, nameof(documents));
                var id = _metadata.IdAccessor.Prepare(doc) ?? StowId.New();
                ids.Add(id);
                var element = _transport.Documents.SerializeDocumentToElement(doc);
                bodies.Add(_metadata.IdAccessor.HasIdProperty ? element : WithId(element, id));
            }

            var request = insert ? new BatchRequest { Insert = bodies } : new BatchRequest { Save = bodies };
            var response = await SendBatchAsync(request, StowRequestKind.Write, ct).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                results.AddRange(ids.Select(id => DocumentResult<T>.Failure(id, response.Error!)));
                continue;
            }

            var items = ById(insert ? response.Value?.Insert : response.Value?.Save, i => i.Id, section);
            for (var i = 0; i < chunk.Count; i++)
            {
                var item = Item(items, ids[i], section);
                results.Add(item.Success
                    ? DocumentResult<T>.Success(ids[i], new WriteReceipt(ids[i], item.Revision, WireEnum.Outcome(item.Outcome, $"{section}[].outcome")), chunk[i])
                    : DocumentResult<T>.Failure(ids[i], ServerError(item.ErrorCode, item.ErrorMessage)));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<DocumentResult>> DeleteManyAsync(IEnumerable<StowId> ids, CancellationToken ct = default)
    {
        var results = new List<DocumentResult>();
        foreach (var chunk in BatchChunker.Chunk(ids.ToList(), _transport.Options.MaxBatchChunkSize))
        {
            var request = new BatchRequest { Delete = chunk.Select(id => id.ToString()).ToList() };
            var response = await SendBatchAsync(request, StowRequestKind.Write, ct).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                results.AddRange(chunk.Select(id => DocumentResult.Failure(id, response.Error!)));
                continue;
            }

            var items = ById(response.Value?.Delete, i => i.Id, "delete");
            foreach (var id in chunk)
            {
                var item = Item(items, id, "delete");
                results.Add(item.Success
                    ? DocumentResult.Success(id, new WriteReceipt(id, item.Revision, WriteOutcome.Deleted))
                    : DocumentResult.Failure(id, ServerError(item.ErrorCode, item.ErrorMessage)));
            }
        }

        return results;
    }

    private Task<StowResult<BatchResponse>> SendBatchAsync(BatchRequest request, StowRequestKind kind, CancellationToken ct) =>
        _transport.SendAsync<BatchResponse>(HttpMethod.Post, $"{Documents}/_batch", kind, request, ct: ct);

    private static Dictionary<StowId, TItem> ById<TItem>(List<TItem>? items, Func<TItem, string> id, string section)
    {
        if (items is null)
        {
            throw new StowProtocolException($"The server's batch reply has no '{section}' results.");
        }

        var byId = new Dictionary<StowId, TItem>(items.Count);
        foreach (var item in items)
        {
            byId[StowId.Parse(id(item))] = item;
        }

        return byId;
    }

    /// <summary>The result for <paramref name="id"/>. A requested id with no result is a protocol error, never a guess.</summary>
    private static TItem Item<TItem>(Dictionary<StowId, TItem> items, StowId id, string section) =>
        items.TryGetValue(id, out var item)
            ? item
            : throw new StowProtocolException($"The server's batch reply has no '{section}' result for {id}.");

    /// <summary>A per-item error as the server sent it; with no code, none is invented (spec 009 R1.2, R6.2).</summary>
    private static StowErrorDetails ServerError(string? code, string? message) =>
        new(code ?? "", message ?? "The server reported no error code for this item.") { ServerSent = !string.IsNullOrEmpty(code) };

    private static JsonElement WithId(JsonElement document, StowId id)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id.ToString());
            foreach (var property in document.EnumerateObject())
            {
                if (property.Name != "id")
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        using var parsed = JsonDocument.Parse(buffer.WrittenMemory);
        return parsed.RootElement.Clone();
    }

    public IStowQuery<T> Query() => new StowQuery<T>(_transport, _database, _box);

    /// <summary>The box's indexes, read as the admin client reads them (spec 009 R7.1).</summary>
    public async Task<StowResult<IReadOnlyList<IndexInfo>>> ListIndexesAsync(CancellationToken ct = default)
    {
        var result = await _transport.SendAsync<JsonElement>(HttpMethod.Get, $"{Box}/indexes", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return result.IsSuccess
            ? StowResult<IReadOnlyList<IndexInfo>>.Success(StowAdminClient.ReadIndexes(result.Value))
            : StowResult<IReadOnlyList<IndexInfo>>.Failure(result.Error!);
    }

    public async Task<StowResult<IndexInfo>> CreateIndexAsync(IndexDefinition definition, CancellationToken ct = default)
    {
        var result = await _transport.SendAsync<JsonElement>(HttpMethod.Post, $"{Box}/indexes", StowRequestKind.Write, definition, ct: ct).ConfigureAwait(false);
        return result.IsSuccess
            ? StowResult<IndexInfo>.Success(StowAdminClient.ReadIndex(result.Value))
            : StowResult<IndexInfo>.Failure(result.Error!);
    }

    public async Task<StowResult<bool>> DropIndexAsync(string indexName, CancellationToken ct = default)
    {
        var result = await _transport.SendAsync<string>(HttpMethod.Delete, $"{Box}/indexes/{Uri.EscapeDataString(indexName)}", StowRequestKind.Write, ct: ct).ConfigureAwait(false);
        return result.IsSuccess ? StowResult<bool>.Success(true) : StowResult<bool>.Failure(result.Error!);
    }

    public Task<StowCount> CountAsync(CancellationToken ct = default) => Query().CountAsync(ct);

    public async Task<StowResult<QueryableInfo>> GetQueryableAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, $"{Box}/_queryable", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return res.IsSuccess ? StowResult<QueryableInfo>.Success(StowAdminClient.ReadQueryable(res.Value, _box)) : StowResult<QueryableInfo>.Failure(res.Error!);
    }

    public async Task<StowResult<ShapeInfo>> GetShapeAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, $"{Box}/_shape", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return res.IsSuccess ? StowResult<ShapeInfo>.Success(StowAdminClient.ReadShape(res.Value, _box)) : StowResult<ShapeInfo>.Failure(res.Error!);
    }
}
