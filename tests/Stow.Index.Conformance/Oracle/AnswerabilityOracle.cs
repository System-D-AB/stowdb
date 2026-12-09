using System;
using System.Collections.Generic;
using System.Linq;

namespace Stow.Index.Conformance.Oracle;

public enum AnswerabilityVerdict
{
    Answers,
    RefusesIndexRequired,
    RefusesWrongDirection,
    RefusesUnsupportedOperator
}

/// <summary>An index as declared — the oracle's only input.</summary>
public sealed record DeclaredIndex(
    string Name,
    string Direction,               // "asc" | "desc" — whole index (V33.1)
    IReadOnlyList<DeclaredField> Fields);

public sealed record DeclaredField(string Path, bool IsArray);

/// <summary>A shape probe: one predicate, optionally plus a sort.</summary>
public sealed record ShapeProbe(string Field, string Op, string SortField = null, string SortDirection = "asc");

/// <summary>
/// 038 Group G — the answerability oracle. Given a declaration set, predicts WHETHER a shape is
/// answerable at all. Rules come from the decision record — V30 (closed surface: unindexed
/// refuses), V33.1 (direction is whole-index: the opposite refuses wrong_direction), decision
/// D-C (ordered operators on array elements stay refused) — NOT from <c>QueryPlanner</c>.
/// An oracle derived from the thing it checks agrees with every bug in it.
/// </summary>
public static class AnswerabilityOracle
{
    private static readonly HashSet<string> ScalarOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "eq", "in", "prefix", "gt", "gte", "lt", "lte", "exists"
    };

    private static readonly HashSet<string> ArrayOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "eq", "contains", "exists"
    };

    public static AnswerabilityVerdict Predict(IReadOnlyList<DeclaredIndex> indexes, ShapeProbe shape)
    {
        var matching = indexes
            .Where(i => i.Fields.Any(f => string.Equals(f.Path, shape.Field, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matching.Count == 0)
        {
            return AnswerabilityVerdict.RefusesIndexRequired;
        }

        var field = matching.SelectMany(i => i.Fields)
            .First(f => string.Equals(f.Path, shape.Field, StringComparison.OrdinalIgnoreCase));

        var ops = field.IsArray ? ArrayOps : ScalarOps;
        if (!ops.Contains(shape.Op ?? "eq"))
        {
            // Ordered operators on array elements stay refused until measured (decision D-C);
            // unknown operators are outside the closed surface (V30).
            return AnswerabilityVerdict.RefusesUnsupportedOperator;
        }

        if (string.IsNullOrEmpty(shape.SortField))
        {
            return AnswerabilityVerdict.Answers;
        }

        // Sort: a single-field sort needs an index on the sort field in that direction; a
        // filter+sort needs a covering compound (filter, sort) in that direction (V33.1).
        var wantsDesc = string.Equals(shape.SortDirection, "desc", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(shape.SortField, shape.Field, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(shape.Field))
        {
            var single = indexes.FirstOrDefault(i =>
                i.Fields.Count == 1 &&
                string.Equals(i.Fields[0].Path, shape.SortField, StringComparison.OrdinalIgnoreCase));
            if (single == null) return AnswerabilityVerdict.RefusesIndexRequired;
            return DirectionMatches(single.Direction, wantsDesc)
                ? AnswerabilityVerdict.Answers
                : AnswerabilityVerdict.RefusesWrongDirection;
        }

        var compound = indexes.FirstOrDefault(i =>
            i.Fields.Count >= 2 &&
            string.Equals(i.Fields[0].Path, shape.Field, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(i.Fields[1].Path, shape.SortField, StringComparison.OrdinalIgnoreCase));

        if (compound == null)
        {
            // A sort against another field with only the filter field indexed needs a covering
            // compound to keep the V32 budget — the surface refuses it by name.
            return AnswerabilityVerdict.RefusesIndexRequired;
        }

        return DirectionMatches(compound.Direction, wantsDesc)
            ? AnswerabilityVerdict.Answers
            : AnswerabilityVerdict.RefusesWrongDirection;
    }

    private static bool DirectionMatches(string declared, bool wantsDesc)
        => string.Equals(declared, wantsDesc ? "desc" : "asc", StringComparison.OrdinalIgnoreCase);
}
