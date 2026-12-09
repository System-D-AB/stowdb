using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client;

public sealed record StowPage<T>
{
    public IReadOnlyList<T> Items { get; init; } = [];

    /// <summary>The same results with each one's id and revision, which a type without an id property has no other way to learn (spec 010 R2.5).</summary>
    public IReadOnlyList<StowItem<T>> Entries { get; init; } = [];
    public string? ContinuationToken { get; init; }
    public bool HasMore => !string.IsNullOrEmpty(ContinuationToken);

    // AsOf and HasDrift removed by V37 (2026-08-17). Drift reported that the stow_box had moved
    // past a page's AsOf; with paging keyed on the document id there is nothing to drift against.
    // Ids are unique and immutable, so a resumed page cannot skip or repeat a row - the guarantee
    // drift existed to qualify is now unconditional.

    public StowPage() { }

    public StowPage(IReadOnlyList<StowItem<T>> entries, string? continuationToken)
    {
        Entries = entries;
        Items = entries.Select(e => e.Document).ToList();
        ContinuationToken = continuationToken;
    }
}

/// <summary>
/// A count and its honesty (spec 011 R4, V25): <see cref="IsExact"/> is false when the server stopped counting at its
/// bound, and <see cref="Count"/> is then a lower bound. Never read as exact unless it is.
/// </summary>
public readonly record struct StowCount(long Count, bool IsExact)
{
    public override string ToString() => IsExact ? Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"≥ {Count}";
}

public sealed record QueryExplainResult
{
    /// <summary>The parsed query normalised into canonical JSON (spec 015 R4.1).</summary>
    [JsonPropertyName("query")]
    public JsonElement? Query { get; init; }

    [JsonPropertyName("index")]
    public string? Index { get; init; }

    [JsonPropertyName("strategy")]
    public string? Strategy { get; init; }

    [JsonPropertyName("covered")]
    public bool Covered { get; init; }

    /// <summary>The bounds of the leading scan on its field, as the server sent them (spec 011 R5.3); absent when none.</summary>
    [JsonPropertyName("keyRange")]
    public JsonElement? KeyRange { get; init; }

    [JsonPropertyName("plan")]
    public string? Plan { get; init; }
}

public sealed class QueryRequest
{
    [JsonPropertyName("where")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Where { get; set; }

    [JsonPropertyName("sort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Sort { get; set; }

    [JsonPropertyName("take")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Take { get; set; }

    [JsonPropertyName("after")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? After { get; set; }

    [JsonPropertyName("select")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Select { get; set; }

    [JsonPropertyName("ids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Ids { get; set; }

    [JsonPropertyName("explain")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Explain { get; set; }
}

public sealed record QueryItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("revision")]
    public long Revision { get; init; }

    /// <summary>The stored document, read with the document serializer (spec 010), never the envelope options.</summary>
    [JsonPropertyName("document")]
    public JsonElement Document { get; init; }
}

public sealed class QueryResponse
{
    [JsonPropertyName("items")]
    public List<QueryItem>? Items { get; init; }

    [JsonPropertyName("next")]
    public string? Next { get; init; }

    [JsonPropertyName("count")]
    public long? Count { get; init; }

    [JsonPropertyName("explain")]
    public QueryExplainResult? Explain { get; init; }

    [JsonIgnore]
    public string? Continuation => Next;
}

/// <summary>One query result with the id and revision the server holds for it (spec 010 R2.5).</summary>
public sealed record StowItem<T>(StowId Id, long Revision, T Document);
