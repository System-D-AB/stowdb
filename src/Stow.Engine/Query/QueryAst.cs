using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Stow.Engine;

/// <summary>
/// Mode of query parsing deciding which top-level keys are permitted (R2.1, R2.9).
/// </summary>
public enum QueryParseMode
{
    Query = 1,
    Count = 2,
    Explain = 3
}

/// <summary>
/// A typed, immutable query parsed once at the boundary (design § 2).
/// </summary>
public sealed record Query(
    Filter? Where,
    SortKey? Sort,
    int Take = 50,
    string? After = null,
    IReadOnlyList<string>? Select = null,
    IReadOnlyList<QueryValue>? Ids = null,
    bool Explain = false)
{
    public bool Equals(Query? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        if (!Equals(Where, other.Where)) return false;
        if (!Equals(Sort, other.Sort)) return false;
        if (Take != other.Take) return false;
        if (After != other.After) return false;
        if (Explain != other.Explain) return false;

        if (!SequenceEquals(Select, other.Select)) return false;
        if (!SequenceEquals(Ids, other.Ids)) return false;

        return true;
    }

    private static bool SequenceEquals<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) return false;
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Where);
        hash.Add(Sort);
        hash.Add(Take);
        hash.Add(After);
        hash.Add(Explain);
        if (Select is not null) foreach (var s in Select) hash.Add(s);
        if (Ids is not null) foreach (var id in Ids) hash.Add(id);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Base class for all filter nodes in the query tree.
/// </summary>
public abstract record Filter;

/// <summary>
/// Logical AND of multiple filter conditions.
/// </summary>
public sealed record AllOf(IReadOnlyList<Filter> Children) : Filter
{
    public bool Equals(AllOf? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Children.Count != other.Children.Count) return false;
        for (int i = 0; i < Children.Count; i++)
        {
            if (!Children[i].Equals(other.Children[i])) return false;
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var c in Children) hash.Add(c);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Logical OR of multiple filter conditions.
/// </summary>
public sealed record AnyOf(IReadOnlyList<Filter> Children) : Filter
{
    public bool Equals(AnyOf? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Children.Count != other.Children.Count) return false;
        for (int i = 0; i < Children.Count; i++)
        {
            if (!Children[i].Equals(other.Children[i])) return false;
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var c in Children) hash.Add(c);
        return hash.ToHashCode();
    }
}

/// <summary>
/// A single field predicate comparison.
/// </summary>
public sealed record Predicate(string Path, QueryOperator Op, QueryValue Value) : Filter;

/// <summary>
/// A range predicate on a single field with one or two bounds.
/// </summary>
public sealed record RangePredicate(string Path, Bound? Lower, Bound? Upper) : Filter;

/// <summary>
/// A single range bound.
/// </summary>
public sealed record Bound(bool Inclusive, QueryValue Value);

/// <summary>
/// Sort specification for at most one field.
/// </summary>
public sealed record SortKey(string Path, SortDirection Direction);

/// <summary>
/// The closed set of query operators supported by StowDB (R2.3).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<QueryOperator>))]
public enum QueryOperator
{
    Eq,
    In,
    Prefix,
    Gt,
    Gte,
    Lt,
    Lte,
    Exists,
    Contains
}

/// <summary>
/// A JSON scalar or array value typed once during parsing. No JsonElement survives parsing.
/// </summary>
public abstract record QueryValue
{
    public abstract object? ToClrValue();
}

public sealed record StringValue(string Value) : QueryValue
{
    public override object ToClrValue() => Value;
    public override string ToString() => Value;
}

public sealed record NumberValue(decimal Value) : QueryValue
{
    public override object ToClrValue() => Value;
    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record BoolValue(bool Value) : QueryValue
{
    public override object ToClrValue() => Value;
    public override string ToString() => Value ? "true" : "false";
}

public sealed record ListValue(IReadOnlyList<QueryValue> Items) : QueryValue
{
    public override object ToClrValue()
    {
        var arr = new object?[Items.Count];
        for (int i = 0; i < Items.Count; i++)
        {
            arr[i] = Items[i].ToClrValue();
        }
        return arr;
    }

    public bool Equals(ListValue? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Items.Count != other.Items.Count) return false;
        for (int i = 0; i < Items.Count; i++)
        {
            if (!Items[i].Equals(other.Items[i])) return false;
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in Items) hash.Add(item);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Raised when a query body violates the StowDB query grammar (design § 3).
/// </summary>
public sealed class QueryParseException : InvalidParameterException
{
    public string Code { get; }
    public string Path => Field ?? "";
    public int? Position { get; }
    public string? Token { get; }

    public QueryParseException(
        string code,
        string message,
        string path,
        string? remedy = null,
        int? position = null,
        string? token = null)
        : base(message, field: path, remedy: remedy)
    {
        Code = code;
        Position = position;
        Token = token;
    }
}
