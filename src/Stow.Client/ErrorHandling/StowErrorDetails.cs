using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Stow.Client;

/// <summary>
/// Structured error payload returned by StowDB server.
/// </summary>
public sealed record StowErrorDetails
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("box")]
    public string? Box { get; init; }

    [JsonPropertyName("field")]
    public string? Field { get; init; }

    [JsonPropertyName("remedy")]
    public string? Remedy { get; init; }

    [JsonPropertyName("queryable")]
    public string? Queryable { get; init; }

    /// <summary>Spec 003: on <c>not_primary</c>, the primary's API URL when the node knows it.</summary>
    [JsonPropertyName("primary")]
    public string? Primary { get; init; }

    /// <summary>Spec 003: on <c>not_primary</c>, the answering node's epoch.</summary>
    [JsonPropertyName("epoch")]
    public long? Epoch { get; init; }

    /// <summary>Spec 015: on a text <c>where</c> refusal, the 0-based character offset where the offending token starts.</summary>
    [JsonPropertyName("position")]
    public int? Position { get; init; }

    /// <summary>Spec 015: on a text <c>where</c> refusal, the offending token text.</summary>
    [JsonPropertyName("token")]
    public string? Token { get; init; }

    /// <summary>
    /// The HTTP status code associated with this error response.
    /// </summary>
    [JsonIgnore]
    public int? StatusCode { get; init; }

    /// <summary>
    /// True when the server sent this error, as the protocol's envelope. False when there was no body, or none the
    /// client could read: then <see cref="Code"/> is empty and the client invents none (spec 009 R1.2).
    /// </summary>
    [JsonIgnore]
    public bool ServerSent { get; init; }

    public StowErrorDetails() { }

    public StowErrorDetails(
        string code,
        string message,
        string? box = null,
        string? field = null,
        string? remedy = null,
        string? queryable = null,
        int? statusCode = null)
    {
        Code = code;
        Message = message;
        Box = box;
        Field = field;
        Remedy = remedy;
        Queryable = queryable;
        StatusCode = statusCode;
    }
}
