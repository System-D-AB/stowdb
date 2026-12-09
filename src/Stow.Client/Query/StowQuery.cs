using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Http;
using Stow.Client.Query;

namespace Stow.Client;

public interface IStowQuery<T>
{
    IStowQuery<T> Where(Expression<Func<T, bool>> predicate);
    IStowQuery<T> OrderBy<TKey>(Expression<Func<T, TKey>> keySelector);
    IStowQuery<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> keySelector);
    IStowQuery<T> Take(int count);
    IStowQuery<T> After(string continuationToken);
    /// <summary>Projects the fields stored as <paramref name="fields"/>: wire paths, used as given (spec 010 R3.2).</summary>
    IStowQuery<T> Select(params string[] fields);

    /// <summary>Projects the selected members, named as the documents store them (spec 010 R3.2).</summary>
    IStowQuery<T> Select(params Expression<Func<T, object?>>[] fields);
    IStowQuery<T> ByIds(params string[] ids);

    Task<IReadOnlyList<T>> ToListAsync(CancellationToken ct = default);
    Task<StowPage<T>> ToPageAsync(CancellationToken ct = default);
    IAsyncEnumerable<T> ToAsyncEnumerable(CancellationToken ct = default);

    /// <summary>Same traversal, whole pages.</summary>
    IAsyncEnumerable<StowPage<T>> ToPagesAsync(CancellationToken ct = default);
    /// <summary>The matching documents, and whether the count is exact or stopped at the server's bound (spec 011 R4).</summary>
    Task<StowCount> CountAsync(CancellationToken ct = default);
    Task<QueryExplainResult> ExplainAsync(CancellationToken ct = default);

    /// <summary>
    /// Spec 230: one group per value of <paramref name="field"/> over the documents <see cref="Where"/> selects, with how
    /// many documents hold it, in ascending order; the documents with no value come first, as a group whose
    /// <see cref="StowGroup{TKey}.HasKey"/> is false. An array counts each distinct element once.
    /// </summary>
    Task<IReadOnlyList<StowGroup<TKey>>> GroupByAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default);

    /// <summary>Spec 230: the values of <paramref name="field"/>, ascending; documents with no value are not a value here.</summary>
    Task<IReadOnlyList<TKey>> DistinctAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default);

    /// <summary>Spec 230: the least value of <paramref name="field"/>, or <c>default</c> when no selected document has one.</summary>
    Task<TKey> MinAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default);

    /// <summary>Spec 230: the greatest value of <paramref name="field"/>, or <c>default</c> when no selected document has one.</summary>
    Task<TKey> MaxAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default);
}

/// <summary>One group of <see cref="IStowQuery{T}.GroupByAsync{TKey}"/>. <see cref="HasKey"/> is false for the documents with no value.</summary>
public sealed record StowGroup<TKey>(TKey Key, bool HasKey, long Count);

internal sealed class StowQuery<T> : IStowQuery<T>
{
    private readonly StowHttpTransport _transport;
    private readonly string _database;
    private readonly string _box;
    private readonly QueryRequest _request = new();

    public StowQuery(StowHttpTransport transport, string database, string box)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _box = box ?? throw new ArgumentNullException(nameof(box));
    }

    /// <summary>
    /// Narrows the filter. The filter is always one <c>where</c> value; a chained call joins it to the earlier ones under
    /// <c>all</c>, inside <c>where</c>, as the protocol defines (spec 009 R4.3).
    /// </summary>
    public IStowQuery<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var ast = StowExpressionVisitor.Translate(predicate, _transport.Documents);
        if (_request.Where is null)
        {
            _request.Where = ast;
            return this;
        }

        var all = new List<Dictionary<string, object?>>();
        AddTerms(all, _request.Where);
        AddTerms(all, ast);
        _request.Where = new Dictionary<string, object?> { ["all"] = all };
        return this;
    }

    private static void AddTerms(List<Dictionary<string, object?>> all, Dictionary<string, object?> filter)
    {
        if (filter.Count == 1 && filter.TryGetValue("all", out var terms) && terms is List<Dictionary<string, object?>> list)
        {
            all.AddRange(list);
        }
        else
        {
            all.Add(filter);
        }
    }

    public IStowQuery<T> OrderBy<TKey>(Expression<Func<T, TKey>> keySelector)
    {
        _request.Sort = new { field = StowExpressionVisitor.Path(keySelector, _transport.Documents), direction = "asc" };
        return this;
    }

    public IStowQuery<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> keySelector)
    {
        _request.Sort = new { field = StowExpressionVisitor.Path(keySelector, _transport.Documents), direction = "desc" };
        return this;
    }

    public IStowQuery<T> Take(int count)
    {
        _request.Take = count;
        return this;
    }

    public IStowQuery<T> After(string continuationToken)
    {
        _request.After = continuationToken;
        return this;
    }

    /// <summary>Projects the fields stored as <paramref name="fields"/>: wire paths, used as given (spec 010 R3.2).</summary>
    public IStowQuery<T> Select(params string[] fields)
    {
        _request.Select ??= new List<string>();
        _request.Select.AddRange(fields);
        return this;
    }

    public IStowQuery<T> Select(params Expression<Func<T, object?>>[] fields)
    {
        _request.Select ??= new List<string>();
        foreach (var field in fields)
        {
            _request.Select.Add(StowExpressionVisitor.Path(field, _transport.Documents));
        }
        return this;
    }

    public IStowQuery<T> ByIds(params string[] ids)
    {
        _request.Ids ??= new List<string>();
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id))
                _request.Ids.Add(id);
        }
        return this;
    }

    public async Task<IReadOnlyList<T>> ToListAsync(CancellationToken ct = default)
    {
        var list = new List<T>();
        var currentToken = _request.After;
        var remainingTake = _request.Take;

        do
        {
            var req = PageRequest(currentToken, remainingTake);
            var result = await _transport.SendAsync<QueryResponse>(HttpMethod.Post, Endpoint("_query"), StowRequestKind.Read, req, ct: ct).ConfigureAwait(false);

            var page = Page(result.ValueOrThrow());
            if (page.Items.Count > 0)
            {
                list.AddRange(page.Items);
                if (remainingTake.HasValue)
                {
                    remainingTake -= page.Items.Count;
                    if (remainingTake <= 0) break;
                }
            }

            currentToken = page.ContinuationToken;
        }
        while (!string.IsNullOrEmpty(currentToken));

        return list;
    }

    public async Task<StowPage<T>> ToPageAsync(CancellationToken ct = default)
    {
        var result = await _transport.SendAsync<QueryResponse>(HttpMethod.Post, Endpoint("_query"), StowRequestKind.Read, _request, ct: ct).ConfigureAwait(false);
        return Page(result.ValueOrThrow());
    }

    /// <summary>
    /// Streams every matching document, fetching pages as needed.
    ///
    /// **This cannot report drift.** It yields documents, so there is nowhere to put the signal,
    /// and a long enumeration is exactly when the stow_box is most likely to move underneath
    /// it. Use <see cref="ToPagesAsync"/> when that matters — it is the same traversal with the
    /// page envelope kept.
    /// </summary>
    public async IAsyncEnumerable<T> ToAsyncEnumerable([EnumeratorCancellation] CancellationToken ct = default)
    {
        var remainingTake = _request.Take;

        await foreach (var page in ToPagesAsync(ct).ConfigureAwait(false))
        {
            foreach (var doc in page.Items)
            {
                yield return doc;
                if (remainingTake.HasValue)
                {
                    remainingTake--;
                    if (remainingTake <= 0) yield break;
                }
            }
        }
    }

    /// <summary>
    /// The same traversal as <see cref="ToAsyncEnumerable"/>, yielding whole pages so the caller
    ///
    /// StowDB reports drift rather than silently skipping or repeating rows, which is the whole
    /// reason paging is token-based instead of offset-based. A client that streams documents and
    /// discards the envelope puts that silence back — so this overload exists to make the honest
    /// path available without forcing it on every caller.
    /// </summary>
    public async IAsyncEnumerable<StowPage<T>> ToPagesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var currentToken = _request.After;
        var remainingTake = _request.Take;

        do
        {
            var req = PageRequest(currentToken, remainingTake);
            var result = await _transport.SendAsync<QueryResponse>(HttpMethod.Post, Endpoint("_query"), StowRequestKind.Read, req, ct: ct).ConfigureAwait(false);

            var page = Page(result.ValueOrThrow());

            yield return page;

            if (remainingTake.HasValue)
            {
                remainingTake -= page.Items.Count;
                if (remainingTake <= 0) yield break;
            }

            currentToken = page.ContinuationToken;
        }
        while (!string.IsNullOrEmpty(currentToken));
    }

    public async Task<StowCount> CountAsync(CancellationToken ct = default)
    {
        if (_request.Ids is not null)
        {
            throw new NotSupportedException("CountAsync cannot count a ByIds query: the protocol's _count takes only 'where'.");
        }

        var req = new QueryRequest { Where = _request.Where };
        var result = await _transport.SendAsync<JsonElement>(HttpMethod.Post, Endpoint("_count"), StowRequestKind.Read, req, ct: ct).ConfigureAwait(false);
        var reply = result.ValueOrThrow();
        var count = reply.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetInt64()
            : throw new StowProtocolException("The server's _count reply has no 'count'.");
        var relation = reply.TryGetProperty("relation", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        return relation switch
        {
            "eq" => new StowCount(count, IsExact: true),
            "gte" => new StowCount(count, IsExact: false),
            _ => throw new StowProtocolException($"The server sent '{relation}' for relation, which this client does not know. Update the client to a version that matches the server."),
        };
    }

    public async Task<QueryExplainResult> ExplainAsync(CancellationToken ct = default)
    {
        var req = new QueryRequest
        {
            Where = _request.Where,
            Sort = _request.Sort,
            Take = _request.Take,
            After = _request.After,
            Select = _request.Select,
            Ids = _request.Ids,
            Explain = true
        };
        var result = await _transport.SendAsync<QueryExplainResult>(HttpMethod.Post, Endpoint("_explain"), StowRequestKind.Read, req, ct: ct).ConfigureAwait(false);
        return result.ValueOrThrow();
    }

    public async Task<IReadOnlyList<StowGroup<TKey>>> GroupByAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default)
    {
        var response = await AggregateAsync("groupBy", StowExpressionVisitor.Path(field, _transport.Documents), ct).ConfigureAwait(false);
        var groups = new List<StowGroup<TKey>>();
        foreach (var group in response.GetProperty("groups").EnumerateArray())
        {
            var key = group.GetProperty("key");
            groups.Add(new StowGroup<TKey>(KeyOf<TKey>(key), key.ValueKind != JsonValueKind.Null, group.GetProperty("count").GetInt64()));
        }

        return groups;
    }

    public async Task<IReadOnlyList<TKey>> DistinctAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default)
    {
        var response = await AggregateAsync("distinct", StowExpressionVisitor.Path(field, _transport.Documents), ct).ConfigureAwait(false);
        var values = new List<TKey>();
        foreach (var value in response.GetProperty("values").EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Null)
            {
                values.Add(KeyOf<TKey>(value));
            }
        }

        return values;
    }

    public async Task<TKey> MinAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default) =>
        KeyOf<TKey>((await AggregateAsync("min", StowExpressionVisitor.Path(field, _transport.Documents), ct).ConfigureAwait(false)).GetProperty("value"));

    public async Task<TKey> MaxAsync<TKey>(Expression<Func<T, TKey>> field, CancellationToken ct = default) =>
        KeyOf<TKey>((await AggregateAsync("max", StowExpressionVisitor.Path(field, _transport.Documents), ct).ConfigureAwait(false)).GetProperty("value"));

    private async Task<JsonElement> AggregateAsync(string operation, string field, CancellationToken ct)
    {
        if (_request.Ids is not null)
        {
            throw new NotSupportedException($"{operation} cannot run over a ByIds query: the protocol's _aggregate takes only 'where'.");
        }

        var body = new Dictionary<string, object?> { [operation] = field };
        if (_request.Where is not null)
        {
            body["where"] = _request.Where;
        }

        var result = await _transport.SendAsync<JsonElement>(HttpMethod.Post, Endpoint("_aggregate"), StowRequestKind.Read, body, ct: ct).ConfigureAwait(false);
        return result.ValueOrThrow();
    }

    private string Endpoint(string operation) => $"/v2/dbs/{_database}/boxes/{_box}/{operation}";

    private QueryRequest PageRequest(string? after, int? remainingTake) => new()
    {
        Where = _request.Where,
        Sort = _request.Sort,
        Take = remainingTake.HasValue ? Math.Min(remainingTake.Value, 500) : 500,
        After = after,
        Select = _request.Select,
        Ids = _request.Ids,
    };

    private TKey KeyOf<TKey>(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null ? default! : _transport.Documents.Deserialize<TKey>(value);

    /// <summary>A page of results, each document read with the document serializer (spec 010).</summary>
    private StowPage<T> Page(QueryResponse response)
    {
        var entries = (response.Items ?? [])
            .Where(item => item.Document.ValueKind == JsonValueKind.Object)
            .Select(item => new StowItem<T>(StowId.Parse(item.Id), item.Revision, _transport.Documents.Deserialize<T>(item.Document)))
            .ToList();
        return new StowPage<T>(entries, response.Continuation);
    }
}
