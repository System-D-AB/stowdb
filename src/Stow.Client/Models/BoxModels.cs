using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Stow.Client;

/// <summary>
/// One field of an index declaration, as the protocol takes it (spec 011 R3): a path, one of the declared types
/// (<see cref="IndexFieldType"/>), and whether it is an array.
/// </summary>
public sealed record IndexField
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = IndexFieldType.String;

    [JsonPropertyName("isArray")]
    public bool IsArray { get; init; }

    [JsonPropertyName("ignoreCase")]
    public bool IgnoreCase { get; init; }

    [JsonPropertyName("collation")]
    public string? Collation { get; init; }

    public IndexField() { }

    public IndexField(string path, string type = IndexFieldType.String, bool isArray = false)
    {
        Path = path;
        Type = type;
        IsArray = isArray;
    }
}

/// <summary>The declared types an index field takes, by their one protocol name (spec 011 R3.2).</summary>
public static class IndexFieldType
{
    public const string String = "string";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Timestamp = "timestamp";
    public const string Guid = "guid";
}

public sealed record IndexDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "equality";

    [JsonPropertyName("unique")]
    public bool IsUnique { get; init; }

    [JsonPropertyName("fields")]
    public List<IndexField> Fields { get; init; } = new();

    [JsonPropertyName("ignoreCase")]
    public bool IgnoreCase { get; init; }

    /// <summary><c>asc</c> (the default) or <c>desc</c>, for the whole index (V33.1).</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; init; } = "asc";

    public IndexDefinition() { }

    public IndexDefinition(string field, string kind = "equality", bool unique = false, string? name = null, bool ignoreCase = false)
    {
        Name = name ?? $"idx_{field}_{kind}";
        Kind = kind;
        IsUnique = unique;
        IgnoreCase = ignoreCase;
        Fields = [new IndexField(field)];
    }
}
