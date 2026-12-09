using System;
using System.Collections.Generic;

namespace Stow.Engine;

// AsOf and HasDrift removed by V37 (2026-08-17): AsOf was the last row's sequence rather than a
// snapshot identity, nothing consumed it, and HasDrift had no basis without it. Paging keys on the
// document id, which is unique and immutable.
public sealed record QueryResult(
    IReadOnlyList<DocumentItem> Items,
    string ContinuationToken);

public sealed record DocumentItem(
    string Id,
    long Revision,
    long Sequence,
    byte[] Body,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

/// <param name="Plan">The chosen access path, as text. This is the complexity class V32 depends on.</param>
/// <summary>Spec 011 R6: what a sample of documents holds. <see cref="Truncated"/> says paths past the cap were not listed.</summary>
public sealed record ShapeResult(int SampleSize, bool Truncated, System.Collections.Generic.IReadOnlyList<ShapeField> Fields);

/// <summary>One observed path: how many sampled documents hold it, the JSON types seen, and its index type if declared.</summary>
public sealed record ShapeField(string Path, int Present, System.Collections.Generic.IReadOnlyDictionary<string, int> Types, string DeclaredType);

/// <summary>Spec 011 R4: a count, and whether counting finished (<c>eq</c>) or stopped at the bound (<c>gte</c>).</summary>
public sealed record CountResult(long Count, bool Exact);

/// <summary>Spec 011 R5: the plan, and nothing the planner does not know. <see cref="KeyRange"/> is the leading scan's bounds.</summary>
public sealed record QueryExplainResult(
    string Index,
    string Strategy,
    bool Covered,
    string Plan,
    ExplainKeyRange KeyRange = null);

/// <summary>The bounds of a scan over one field, as values a JSON writer can write; null bounds are open.</summary>
public sealed record ExplainKeyRange(string Field, object Gt, object Gte, object Lt, object Lte, System.Collections.Generic.IReadOnlyList<object> Eq = null);

public sealed record QueryableDescriptor(
    string Database,
    string Box,
    IReadOnlyList<QueryableFieldDescriptor> Fields,
    IReadOnlyList<QueryableIndexDescriptor> Indexes,
    long CatalogVersion = 0);

public sealed record QueryableFieldDescriptor(
    string Path,
    string Type,
    bool IsArray,
    IReadOnlyList<string> SupportedOperators,
    bool IgnoreCase = false,
    string Collation = "BINARY",
    IReadOnlyList<string> SupportedAggregates = null);

public sealed record QueryableIndexDescriptor(
    string Name,
    string Kind,
    SortDirection Direction,
    bool IsUnique,
    IReadOnlyList<string> Fields,
    bool IgnoreCase = false,
    IReadOnlyList<AggregatePrefix> AggregatePrefixes = null);

/// <summary>
/// 230 R2.8: <paramref name="Field"/> can be aggregated through this index once an equality filter fixes every field
/// of <paramref name="EqualityOn"/>.
/// </summary>
public sealed record AggregatePrefix(string Field, IReadOnlyList<string> EqualityOn);

/// <summary>230 R2.8: which aggregates a field or index serves, by the rule both engines plan by.</summary>
public static class AggregateSurface
{
    public static readonly IReadOnlyList<string> Operations = ["groupBy", "distinct", "min", "max"];

    /// <summary>
    /// The prefixes an index of fields <paramref name="fields"/> (with their array flags) serves: a field can be
    /// aggregated after the fields before it, when no field after it is an array (an array after it would count a
    /// document once per element).
    /// </summary>
    public static IReadOnlyList<AggregatePrefix> Prefixes(IReadOnlyList<(string Path, bool IsArray)> fields)
    {
        var prefixes = new List<AggregatePrefix>();
        for (var position = 0; position < fields.Count; position++)
        {
            var arrayAfter = false;
            for (var later = position + 1; later < fields.Count; later++)
            {
                arrayAfter |= fields[later].IsArray;
            }

            if (arrayAfter)
            {
                continue;
            }

            var before = new List<string>(position);
            for (var i = 0; i < position; i++)
            {
                before.Add(fields[i].Path);
            }

            prefixes.Add(new AggregatePrefix(fields[position].Path, before));
        }

        return prefixes;
    }
}
