using System;
using System.Text.Json.Serialization;

namespace Stow.Engine;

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
/// Sort direction for each field in an index.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SortDirection>))]
public enum SortDirection : byte
{
    Ascending = 0,
    Descending = 1,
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

/// <summary>
/// The durability mode of the database engine (Spec 017 R1.1).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DurabilityMode>))]
public enum DurabilityMode : byte
{
    Buffered = 0,
    Interval = 1,
    Strict = 2,
}
