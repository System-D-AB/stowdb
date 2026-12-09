using System.Collections.Generic;

namespace Stow.Algebra;

/// <summary>
/// σ — a restriction. The set is V42's. Negation and aggregation exist so they
/// can be refused by name; they are not plannable.
/// </summary>
public abstract record Predicate;

public enum CompareOp
{
    Eq,
    Gt,
    Gte,
    Lt,
    Lte,
}

/// <summary>A wire value. The catalogue's slot type is a separate declaration.</summary>
public abstract record AlgebraValue
{
    public sealed record Bool(bool Value) : AlgebraValue;
    public sealed record Int(int Value) : AlgebraValue;
    public sealed record Long(long Value) : AlgebraValue;
    public sealed record Double(double Value) : AlgebraValue;
    public sealed record Decimal(decimal Value) : AlgebraValue;
    public sealed record String(string Value) : AlgebraValue;
    public sealed record Guid(System.Guid Value) : AlgebraValue;
    public sealed record DateTime(System.DateTime Value) : AlgebraValue;
}

public sealed record Compare(string Path, CompareOp Op, AlgebraValue Value) : Predicate;

/// <summary>One σ over one index: n point ranges, not n joins.</summary>
public sealed record InList(string Path, IReadOnlyList<AlgebraValue> Values) : Predicate;

public sealed record PrefixMatch(string Path, string Prefix) : Predicate;

/// <summary>Scalar or array. The catalogue's <c>IsArray</c> decides which algebra it is.</summary>
public sealed record Exists(string Path, bool Present) : Predicate;

/// <summary>
/// ⋉ — V42 <c>contains</c>. <paramref name="Value"/> is the element. There is no
/// ordinal: equal elements of one array are the same entry (207 A2).
/// </summary>
public sealed record ArrayContains(string Path, AlgebraValue? Value = null) : Predicate;

/// <summary>σ over the document id space.</summary>
public sealed record IdList(IReadOnlyList<AlgebraValue> Values) : Predicate;

/// <summary>Parsed only to be refused.</summary>
public sealed record Negation(Predicate Inner) : Predicate;

/// <summary>Parsed only to be refused: γ is not a restriction. It is <see cref="AggregateQuery"/> (algebra.md § 7).</summary>
public sealed record Aggregation(string Operator) : Predicate;

/// <summary>∧ / ∨ — V42 <c>all</c> / <c>any</c>.</summary>
public enum CompositionKind
{
    All,
    Any,
}

/// <summary>∧ / ∨ over restrictions. V42 <c>all</c> / <c>any</c>.</summary>
public sealed record Composition(CompositionKind Kind, IReadOnlyList<Predicate> Operands) : Predicate;
