using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client.Batch;

public sealed record BatchRequest
{
    [JsonPropertyName("get")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Get { get; set; }

    [JsonPropertyName("save")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<object>? Save { get; set; }

    /// <summary>Spec 009 R3.3: inserts that never overwrite; an id that exists fails on its own.</summary>
    [JsonPropertyName("insert")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<object>? Insert { get; set; }

    [JsonPropertyName("delete")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Delete { get; set; }
}

public sealed record BatchGetResponseItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("found")]
    public bool Found { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("document")]
    public JsonElement? Document { get; init; }

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; init; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; init; }
}

/// <summary>One write's own result (spec 009 R6.2): read as sent, matched to its request by id.</summary>
public sealed record BatchWriteResponseItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("success")]
    public bool Success { get; init; }

    [JsonPropertyName("revision")]
    public long Revision { get; init; }

    [JsonPropertyName("outcome")]
    public string Outcome { get; init; } = string.Empty;

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; init; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; init; }
}

public sealed record BatchResponse
{
    [JsonPropertyName("get")]
    public List<BatchGetResponseItem>? Get { get; init; }

    [JsonPropertyName("save")]
    public List<BatchWriteResponseItem>? Save { get; init; }

    [JsonPropertyName("insert")]
    public List<BatchWriteResponseItem>? Insert { get; init; }

    [JsonPropertyName("delete")]
    public List<BatchWriteResponseItem>? Delete { get; init; }
}

public static class BatchChunker
{
    public static IEnumerable<List<T>> Chunk<T>(IEnumerable<T> source, int chunkSize)
    {
        var list = new List<T>(chunkSize);
        foreach (var item in source)
        {
            list.Add(item);
            if (list.Count == chunkSize)
            {
                yield return list;
                list = new List<T>(chunkSize);
            }
        }

        if (list.Count > 0)
        {
            yield return list;
        }
    }
}
