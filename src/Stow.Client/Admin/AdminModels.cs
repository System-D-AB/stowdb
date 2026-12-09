using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client.Admin;

public record QueryCapabilitiesInfo(
    int MaxSortProbes,
    int MaxPredicateDepth,
    int MaxPredicateFanout,
    int MaxPredicateLeaves,
    long CountBound,
    int ShapeSample,
    bool WhereText = false,
    // Spec 017: the most document bytes one page holds. 0 from a server that does not publish it.
    int MaxPageBytes = 0
);

public record CapabilitiesInfo(
    string Protocol,
    int StorageFormat,
    string Server,
    int IgnoreCaseRecommendedMaxChars = 80,
    int IgnoreCaseSlotMaxBytes = 255,
    string IgnoreCaseImplementation = "fold_invariant",
    QueryCapabilitiesInfo? Query = null
);

public class WhoAmIInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "reader";

    [JsonPropertyName("role")]
    public string? RoleProperty { get; set; }

    [JsonPropertyName("database")]
    public string? Database { get; set; }

    [JsonPropertyName("grants")]
    public Dictionary<string, JsonElement>? RawGrants { get; set; }

    /// <summary>The caller's grants, database to role, as the server sent them. A role the client does not know raises
    /// <see cref="StowProtocolException"/> (spec 009 R6.4); nothing is defaulted.</summary>
    [JsonIgnore]
    public Dictionary<string, string> Grants
    {
        get
        {
            var dict = new Dictionary<string, string>();
            if (RawGrants != null)
            {
                foreach (var kvp in RawGrants)
                {
                    dict[kvp.Key] = WireEnum.Role(kvp.Value, $"grants[{kvp.Key}]");
                }
            }
            return dict;
        }
    }

    /// <summary>The server-wide role: the one sent, else the grant on <c>*</c>, else none.</summary>
    [JsonIgnore]
    public string? Role
    {
        get
        {
            if (!string.IsNullOrEmpty(RoleProperty)) return WireEnum.Role(RoleProperty, "role");
            return Grants.TryGetValue("*", out var rootRole) ? rootRole : null;
        }
    }

    [JsonIgnore]
    public string UserId => !string.IsNullOrEmpty(Id) ? Id : Name;
}

public record DatabaseInfo(
    string Name,
    bool IsInternal
);

/// <summary>A stow_box. Every document id in it is a UUIDv7 (spec 010): there is no per-stow_box id type.</summary>
public record BoxInfo(
    string Name,
    string DatabaseName
);

/// <summary>
/// An index definition as <c>GET …/indexes</c> sends it (spec 009 R7.1): fields as objects in compound order, one
/// direction for the whole index, and the state. Physical layout is never on the wire.
/// </summary>
/// <param name="Fields">Field paths, in index order.</param>
public record IndexInfo(
    string Name,
    IReadOnlyList<string> Fields,
    IndexKind Kind,
    bool IsUnique,
    IndexState State,
    IReadOnlyList<IndexFieldDetail> FieldDetails,
    string Direction
);

public record IndexFieldDetail(
    short Position,
    string Path,
    string DeclaredType,
    string Collation,
    bool IsArray,
    bool IgnoreCase = false
);

/// <summary>What a stow_box can answer, as <c>_queryable</c> publishes it (V7; spec 009 R7.2).</summary>
public record QueryableInfo(
    string? Database,
    string Box,
    IReadOnlyList<QueryableField> Fields,
    IReadOnlyList<QueryableIndex> Indexes
);

/// <summary>A queryable field: <c>id</c>, or the leading field of a ready index (V46).</summary>
public record QueryableField(
    string Path,
    string Type,
    bool IsArray,
    bool IgnoreCase,
    string? Collation,
    IReadOnlyList<string> SupportedOperators,
    IReadOnlyList<string>? SupportedAggregates
);

public record QueryableIndex(
    string Name,
    string Kind,
    string? Direction,
    bool IsUnique,
    bool IgnoreCase,
    IReadOnlyList<string> Fields,
    IReadOnlyList<AggregatePrefix>? AggregatePrefixes
);

public record AggregatePrefix(string Field, IReadOnlyList<string> EqualityOn);

/// <summary>
/// One path observed by <c>_shape</c> (spec 011 R6): how many sampled documents hold it, the JSON types seen there with
/// their counts, and the declared type when an index names the path.
/// </summary>
public record ShapeFieldInfo(
    int Present,
    IReadOnlyDictionary<string, int> Types,
    bool Indexed,
    string? DeclaredType
);

/// <summary>The observed shape of the newest <see cref="SampleSize"/> documents; <see cref="Truncated"/> says paths were left out.</summary>
public record ShapeInfo(
    string Box,
    int SampleSize,
    bool Truncated,
    IReadOnlyDictionary<string, ShapeFieldInfo> Fields
);

public record PrincipalInfo(
    string Id,
    string CreatedAt,
    IReadOnlyDictionary<string, string> Grants,
    string Kind = "user"
);

public record CreatePrincipalResult(
    string Id,
    string Secret,
    string Token
);

// ---- Spec 005 / 006: physical backup, as the wire sends it (the client's own records, spec 008) ----

/// <summary>One database's copy in a backup set: its name when the backup began, size, files and sequence.</summary>
public record BackupDatabaseEntryInfo(string Name, long Bytes, int Files, long Sequence);

/// <summary>A database read at a backup's start and not in its set, and why (<c>dropped</c>, <c>replaced</c>).</summary>
public record BackupOmissionInfo(string Name, string Reason);

/// <summary>
/// A complete backup set. Each database is captured at its own moment; every write acknowledged before a database's
/// copy began is in the set.
/// </summary>
public record BackupSetInfo(
    string Id,
    string? Label,
    string Node,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    IReadOnlyList<BackupDatabaseEntryInfo> Databases,
    IReadOnlyList<BackupOmissionInfo> Omitted);

/// <summary>The sets of the backup root, newest first; <see cref="Stale"/> when a backup held the root and this is the last listing.</summary>
public record BackupListInfo(IReadOnlyList<BackupSetInfo> Sets, IReadOnlyList<string> Damaged, bool Stale);

/// <summary>The backup running now: when it started, databases done of the total, and the bytes copied.</summary>
public record BackupProgressInfo(DateTimeOffset Started, int DatabasesDone, int DatabasesTotal, long BytesCopied);

/// <summary>One database's verify result. A damaged database is a result, not an error.</summary>
public record DatabaseVerifyInfo(string Name, bool Ok, string? Problem);

/// <summary>What a quick or deep verify found.</summary>
public record BackupVerifyInfo(string SetId, bool Deep, bool Ok, IReadOnlyList<DatabaseVerifyInfo> Databases);

/// <summary>What a purge kept and deleted, by set id.</summary>
public record BackupPurgeInfo(IReadOnlyList<string> Kept, IReadOnlyList<string> Deleted, int EnginesDeleted);
