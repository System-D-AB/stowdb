using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Stow.Server.Protocol;

/// <summary>
/// The one error envelope every endpoint uses (v2-006 B1, R7.2, protocol § 3).
///
/// **`Remedy` is not decoration.** C1 refuses queries that cannot be answered from an index,
/// and a refusal that does not say what would fix it converts a design property into an
/// obstacle. Where a remedy exists it is stated; where none does, the field is absent rather
/// than filled with an apology.
/// </summary>
public sealed class StowError
{
    public StowError(
        string code,
        string message,
        string box = null,
        string field = null,
        string remedy = null,
        string queryable = null,
        string primary = null,
        long? epoch = null,
        long? lag = null,
        int? position = null,
        string token = null)
    {
        Primary = primary;
        Epoch = epoch;
        Lag = lag;
        Position = position;
        Token = token;
        Code = code;
        Message = message;
        Box = box;
        Field = field;
        Remedy = remedy;
        Queryable = queryable;
    }

    /// <summary>Stable code from <see cref="StowErrorCodes"/>. Never reused, never renumbered.</summary>
    public string Code { get; }

    /// <summary>Human-readable and safe to display — never an internal exception message.</summary>
    public string Message { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Box { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Field { get; }

    /// <summary>What would make this request succeed. Absent when nothing would.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Remedy { get; }

    /// <summary>Link to the stow_box's capability document, so a refusal is explorable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Queryable { get; }

    /// <summary>Spec 003 R3.1: on <c>not_primary</c>, the primary's API URL when this node knows it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Primary { get; }

    /// <summary>Spec 003 R3.1: on <c>not_primary</c>, this node's epoch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Epoch { get; }

    /// <summary>Spec 004 R2.2: on <c>stale_read</c>, this node's lag in milliseconds, when it can tell.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Lag { get; }

    /// <summary>Spec 015 R3.1: 0-based UTF-16 character offset into a text <c>where</c> where the offending token starts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Position { get; }

    /// <summary>Spec 015 R3.1: the offending token in a text <c>where</c> refusal (truncated to 80 characters).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Token { get; }
}

/// <summary>
/// The stable error-code table (protocol § 3).
///
/// **Codes are never reused or renumbered.** A retired code keeps its row, because a client
/// somewhere still branches on it. `v2-006` B4 asserts this set is exhaustive against what the
/// server can actually emit — a table that drifts from the code is worse than no table, because
/// clients trust it.
/// </summary>
public static class StowErrorCodes
{
    public const string MalformedJson = "malformed_json";
    public const string InvalidParameter = "invalid_parameter";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string AlreadyExists = "already_exists";
    public const string DuplicateValue = "duplicate_value";

    /// <summary>235 R11.2: a write or WAL sync failed; the database refuses writes until the server restarts.</summary>
    public const string StorageFailed = "storage_failed";

    /// <summary>
    /// A batch carries more than one write for the same id (045 R4). Refused up front rather than
    /// letting an arbitrary worker decide which write wins.
    /// </summary>
    public const string DuplicateOperation = "duplicate_operation";

    public const string NameReserved = "name_reserved";
    public const string UnsupportedProtocolVersion = "unsupported_protocol_version";
    public const string NotReady = "not_ready";

    // Well-formed and refused (422). These are the C1 family: the request was understood
    // exactly as sent, and cannot be answered.
    public const string IndexRequired = "index_required";
    public const string WrongDirection = "wrong_direction";
    public const string BroadAggregate = "broad_aggregate";
    public const string SlotPoolExhausted = "slot_pool_exhausted";
    public const string ShapeRefused = "shape_refused";
    public const string MixedTypes = "mixed_types";
    public const string PayloadTooLarge = "payload_too_large";

    /// <summary>An indexed array exceeds the ordinal column's addressable range (047).</summary>
    public const string ArrayTooLarge = "array_too_large";
    public const string PreconditionFailed = "precondition_failed";
    public const string StaleRead = "stale_read";
    public const string FormatVersion = "format_version";
    public const string SortProbeLimit = "sort_probe_limit";
    public const string WriteQueueFull = "write_queue_full";
    public const string IgnoreCaseType = "ignore_case_type";
    public const string IgnoreCaseConflict = "ignore_case_conflict";
    public const string CollationNotSupported = "collation_not_supported";
    public const string NotSupported = "not_supported";
    public const string CollationMismatch = "collation_mismatch";
    public const string UniqueValueRequired = "unique_value_required";

    /// <summary>Spec 003: this node does not take the request; <c>primary</c> and <c>epoch</c> name the one to use, when known.</summary>
    public const string NotPrimary = "not_primary";

    /// <summary>Spec 003 R6.2: a takeover refused while the primary, or a higher-priority node, is available.</summary>
    public const string PrimaryAvailable = "primary_available";

    /// <summary>Spec 003 R6.3: a goodbye with no reachable successor.</summary>
    public const string SuccessorUnreachable = "successor_unreachable";

    /// <summary>Spec 003 R6.3: a goodbye timed out before the successor caught up; this node stays primary.</summary>
    public const string SuccessorBehind = "successor_behind";

    /// <summary>Spec 003 R6.3: this node stood down and the successor did not promote; the clients' next walk elects it.</summary>
    public const string HandoverIncomplete = "handover_incomplete";

    /// <summary>Spec 003 R8.2: a rejoin needs <c>cluster.quarantineRoot</c>, or <c>discardDivergent</c>.</summary>
    public const string QuarantineNotConfigured = "quarantine_not_configured";

    /// <summary>Spec 005 R1.2: no backup root is configured; <c>remedy</c> names the setting.</summary>
    public const string BackupNotConfigured = "backup_not_configured";

    /// <summary>Spec 005 R2.3: a backup holds the root; <c>message</c> names when it started, or that another process holds it.</summary>
    public const string BackupInProgress = "backup_in_progress";

    /// <summary>Spec 005 design § 4: the set's manifest, or a database's backup in it, is damaged; the restore is refused.</summary>
    public const string BackupDamaged = "backup_damaged";

    /// <summary>An unexpected server fault. Carries no detail; the detail is logged.</summary>
    public const string InternalError = "internal_error";

    /// <summary>Every code the server may emit. B4 asserts the protocol file matches exactly.</summary>
    public static IReadOnlyList<string> All { get; } = new[]
    {
        MalformedJson, InvalidParameter, Unauthenticated, Forbidden, NotFound, Conflict, AlreadyExists, DuplicateValue,
        StorageFailed,
        DuplicateOperation,
        NameReserved, UnsupportedProtocolVersion, NotReady, IndexRequired, WrongDirection,
        BroadAggregate, SlotPoolExhausted, ShapeRefused, MixedTypes, PayloadTooLarge, ArrayTooLarge,
        PreconditionFailed, StaleRead, FormatVersion, SortProbeLimit, WriteQueueFull,
        IgnoreCaseType, IgnoreCaseConflict, NotSupported, CollationNotSupported, CollationMismatch, UniqueValueRequired,
        NotPrimary, PrimaryAvailable, SuccessorUnreachable, SuccessorBehind, HandoverIncomplete, QuarantineNotConfigured,
        BackupNotConfigured, BackupInProgress, BackupDamaged,
        InternalError,
    };
}
