using System.Collections.Generic;
using System.Linq;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Wire representations of index metadata.
///
/// <para><b>Why these exist (V35.3).</b> The engine records <see cref="IndexInfo"/> and
/// <see cref="IndexFieldInfo"/> were previously serialised straight to HTTP. That leaked
/// <c>slot</c> — a Model S physical-layout detail (spec 024 § 13) — onto the public wire, and it
/// made every engine-side field addition a silent wire change. <c>IStowEngine</c> is a layering
/// seam, so storage records do not cross it into a response body.</para>
///
/// <para><b>Why <c>slot</c> is not published.</b> A slot is the physical column backing a field
/// (<c>s01</c>, <c>n03</c>). Under V33.2 a slot may be reclaimed and reassigned over the life of a
/// stow_box, so its identity is not stable and a client that persisted it would be silently
/// wrong. Slot occupancy is an operator concern; it belongs in <c>_explain</c> or an admin
/// diagnostic view, not in every index listing.</para>
///
/// <para>Enum casing is preserved exactly as the engine emits it (<c>Ready</c>, <c>Equality</c>,
/// <c>Ascending</c>). Normalising it is a deliberate protocol change, not a side effect of this
/// fix.</para>
/// </summary>
public sealed record IndexFieldWire(
    short Position,
    string Path,
    string DeclaredType,
    string Collation,
    bool IsArray,
    bool IgnoreCase = false)
{
    public static IndexFieldWire From(IndexFieldInfo f) =>
        new(f.Position, f.Path, f.DeclaredType, f.Collation, f.IsArray,
            IndexCollation.IsFoldInvariant(f.Collation));
}

public sealed record IndexWire(
    string Name,
    IndexKind Kind,
    IndexState State,
    SortDirection Direction,
    bool Unique,
    IReadOnlyList<IndexFieldWire> Fields)
{
    public static IndexWire From(IndexInfo i) =>
        new(i.Name, i.Kind, i.State, i.Direction, i.Unique,
            (i.Fields ?? []).Select(IndexFieldWire.From).ToList());

    public static IReadOnlyList<IndexWire> From(IReadOnlyList<IndexInfo> indexes) =>
        (indexes ?? []).Select(From).ToList();
}
