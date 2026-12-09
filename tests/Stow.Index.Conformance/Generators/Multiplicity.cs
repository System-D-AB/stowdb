using System;
using System.Collections.Generic;
using Stow.Index.Conformance.Fixture;

namespace Stow.Index.Conformance.Generators;

/// <summary>One named index in a multiplicity configuration.</summary>
public sealed record NamedIndex(string Name, IReadOnlyList<IndexField> Fields);

/// <summary>
/// A way of naming one path with N indexes (038 R2.1). The dimension <c>037</c> exists because
/// nobody generated over it: explicit null and array elements written through a field named by
/// two or more indexes.
/// </summary>
public sealed record MultiplicityConfig(
    string Name,
    int ExpectedIndexCount,
    Func<string, TypeForm, IReadOnlyList<NamedIndex>> Build)
{
    public override string ToString() => Name;
}

public static class Multiplicity
{
    /// <summary>
    /// The compound partner field. Every generated document carries it so compound indexes have a
    /// second path to pair with; it is a plain scalar string regardless of the form under test.
    /// </summary>
    public const string AnchorField = "anchor";
    public const string AnchorType = "string";

    public static IReadOnlyList<MultiplicityConfig> Configs { get; } = new List<MultiplicityConfig>
    {
        new("single", 1, (p, f) => new List<NamedIndex>
        {
            new("idx_p", Single((p, f)))
        }),

        new("single_plus_compound", 2, (p, f) => new List<NamedIndex>
        {
            new("idx_p", Single((p, f))),
            new("idx_p_anchor", Compound((p, f), (AnchorField, AnchorForm)))
        }),

        new("single_plus_two_compounds", 3, (p, f) => new List<NamedIndex>
        {
            new("idx_p", Single((p, f))),
            new("idx_p_anchor", Compound((p, f), (AnchorField, AnchorForm))),
            new("idx_anchor_p", Compound((AnchorField, AnchorForm), (p, f)))
        }),

        new("compound_only", 2, (p, f) => new List<NamedIndex>
        {
            new("idx_p_anchor", Compound((p, f), (AnchorField, AnchorForm))),
            new("idx_anchor_p", Compound((AnchorField, AnchorForm), (p, f)))
        })
    };

    private static TypeForm AnchorForm => TypeForm.Scalar(TypeFamily.String);

    private static IReadOnlyList<IndexField> Single((string Path, TypeForm Form) field)
        => new[] { new IndexField(field.Path, field.Form.WireType, field.Form.IsArray) };

    private static IReadOnlyList<IndexField> Compound((string Path, TypeForm Form) first, (string Path, TypeForm Form) second)
        => new[]
        {
            new IndexField(first.Path, first.Form.WireType, first.Form.IsArray),
            new IndexField(second.Path, second.Form.WireType, second.Form.IsArray)
        };
}
