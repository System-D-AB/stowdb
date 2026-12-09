using System;
using System.Collections.Generic;

namespace Stow.Client;

/// <summary>
/// Specifies the target stow_box name for a document type (D18, D41).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = true)]
public sealed class BoxAttribute : Attribute
{
    public string Name { get; }

    public BoxAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }
}

/// <summary>The direction of a whole index (V33.1).</summary>
public enum IndexDirection
{
    Ascending,
    Descending,
}

/// <summary>
/// Declares a single-field index on this property, of a <c>[Box]</c> type or of a class embedded in one (spec 013 R1.2):
/// on <c>Address.City</c> embedded as <c>ShipTo</c>, the index is on <c>shipTo.city</c>; on <c>OrderLine.Sku</c> embedded as
/// the array <c>Lines</c>, on <c>lines[].sku</c>. The analyzers read it at build
/// time; <see cref="IStowDatabase.DeclareAsync(System.Collections.Generic.IEnumerable{Type}, DeclareOptions?, System.Threading.CancellationToken)"/>
/// declares it. The field's path and declared type come from the property (R2).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class IndexedAttribute : Attribute
{
    /// <summary><see cref="IndexKind.Equality"/> (the default) or <see cref="IndexKind.Range"/>, and no other: uniqueness is
    /// <see cref="Unique"/>, a compound index is <see cref="IndexAttribute"/>, an array member is multikey by itself.</summary>
    public IndexKind Kind { get; init; } = IndexKind.Equality;

    public bool Unique { get; init; }

    /// <summary>Case-insensitive equality (V38); string members only.</summary>
    public bool IgnoreCase { get; init; }

    public IndexDirection Direction { get; init; }

    /// <summary>The index's name; without it, <c>ix_</c> and the field's path (R1.5).</summary>
    public string? Name { get; init; }
}

/// <summary>
/// Declares a compound index, of two or more fields, on a <c>[Box]</c> type over the named members, in order (spec 013
/// R1.3). A single-field index is <see cref="IndexedAttribute"/> on the property. Members are named
/// with <c>nameof</c>; a nested member as a dotted path (<c>"ShipTo.City"</c>); an array's elements with <c>[]</c>
/// (<c>"Lines[].Sku"</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = true)]
public sealed class IndexAttribute : Attribute
{
    public IndexAttribute(string name, params string[] members)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(members);
        Name = name;
        Members = members;
    }

    public string Name { get; }

    public IReadOnlyList<string> Members { get; }

    public bool Unique { get; init; }

    public bool IgnoreCase { get; init; }

    public IndexDirection Direction { get; init; }
}

/// <summary>
/// Marks the document's id property (spec 010 R2.1). Without it, the property named exactly <c>Id</c> is the id; no
/// other name is. The id is a <see cref="Guid"/> or a <see cref="string"/> holding a UUIDv7, and it is always stored
/// as <c>id</c>, whatever the property is called.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class StowIdAttribute : Attribute
{
}

/// <summary>
/// The name this property is stored under (spec 010 R3.1). It wins over <c>[JsonPropertyName]</c> and the naming
/// convention, so a type shared with other JSON uses (an API, a message) can keep a separate storage name.
/// Not allowed on the id property, whose name is always <c>id</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class StowFieldAttribute : Attribute
{
    public string Name { get; }

    public StowFieldAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }
}

/// <summary>Keeps this property out of the stored document and out of queries (spec 010 R3.3).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class StowIgnoreAttribute : Attribute
{
}
