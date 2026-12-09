using System.Text.Json.Serialization;

namespace Stow.Client;

// The client's own copies of enums that cross the wire. Their counterparts are the enums of the same names in
// Stow.Engine on the server side; the two are held to STOW-PROTOCOL.md by ClientTypeAgreementTests (spec 008, R6).

/// <summary>
/// The type of index — determines the query shapes it supports.
/// Multikey entries use the ordinary index key layout, one entry per array value.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<IndexKind>))]
public enum IndexKind : byte
{
    Equality = 0,
    Range = 1,
    Unique = 2,
    Compound = 3,
    Multikey = 4,
}

/// <summary>
/// The lifecycle state of an index.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<IndexState>))]
public enum IndexState : byte
{
    Building = 0,
    Ready = 1,
    Failed = 4,
}
