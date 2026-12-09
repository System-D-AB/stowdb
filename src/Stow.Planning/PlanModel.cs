using System.Collections.Generic;
using Stow.Algebra;
using Stow.Layout;

namespace Stow.Planning;

public abstract record PlanOutcome;

/// <summary>
/// A plan. <see cref="CatalogVersion"/> and any index id stay on the object.
/// <see cref="Explain"/> is the text a caller can see, and it carries aliases.
/// Selection is arbitrary until spec 212; the text says so.
/// </summary>
public sealed record PlannedQuery(
    AlgebraQuery Query,
    PlanNode Root,
    int CatalogVersion,
    string Explain) : PlanOutcome;

public sealed record RefusedQuery(AlgebraQuery Query, string Message) : PlanOutcome;

public abstract record PlanNode
{
    public abstract string Shape { get; }
}

/// <summary>
/// σ. <paramref name="Ordered"/> says whether the rows arrive in document-id order, which
/// they do only when the range pins <b>every</b> key field — entries are ordered by
/// (value, id), so a partially pinned compound prefix still varies in its trailing fields.
/// The sorted merges in ∧ and ∨ depend on this being right; 210 found a plan labelled
/// "eq" over two fields of a three-field index returning nothing at all.
/// </summary>
public sealed record SigmaNode(string Alias, int IndexId, string Bound, KeyRange Range, bool Ordered) : PlanNode
{
    public override string Shape => "sigma";
}

/// <summary>One σ. The points are ranges on a single index, unioned by document id.</summary>
public sealed record InNode(string Alias, int IndexId, IReadOnlyList<KeyRange> Points, bool Ordered) : PlanNode
{
    public override string Shape => "sigma-in";
}

/// <summary>
/// ⋉ over an array index. <paramref name="CrossesValues"/> is true when the seek covers more than one
/// element value (array <c>exists</c>), so a document can repeat and the stream is not id-ordered.
/// <c>contains</c> seeks one value and leaves it false. Stated by the planner, never guessed from key length.
/// </summary>
public sealed record SemiJoinNode(string Alias, int IndexId, KeyRange Seek, bool CrossesValues = false) : PlanNode
{
    public override string Shape => "semi-join";
}

public sealed record AntiJoinNode(string Alias, int IndexId, KeyRange Span) : PlanNode
{
    public override string Shape => "anti-join";
}

public sealed record ExistsRangeNode(string Alias, int IndexId, KeyRange Range, bool Present) : PlanNode
{
    public override string Shape => "exists-range";
}

public sealed record UnionNode(IReadOnlyList<PlanNode> Inputs) : PlanNode
{
    public override string Shape => "union";
}

public sealed record IntersectNode(IReadOnlyList<PlanNode> Inputs, bool DriveFromSmaller = false) : PlanNode
{
    public override string Shape => "intersect";
}

/// <summary>
/// τ. <paramref name="Direction"/> is carried because 205 C7 encodes descending components
/// by complementing their bytes, so the layout can serve a mixed-direction sort. A plan that dropped the direction threw that capability away
/// between the encoder that built it and the executor that would use it.
/// </summary>
public sealed record SortNode(PlanNode Input, string Path, Stow.Algebra.SortDirection Direction) : PlanNode
{
    public override string Shape => "sort";
}

public sealed record TakeNode(PlanNode Input, int Limit) : PlanNode
{
    public override string Shape => "take";
}

public sealed record AfterNode(PlanNode Input, string Token) : PlanNode
{
    public override string Shape => "after";
}

public sealed record ProjectNode(PlanNode Input, bool Covered) : PlanNode
{
    public override string Shape => "project";
}

public sealed record BoxNode(string Box) : PlanNode
{
    public override string Shape => "box";
}

public sealed record IdNode(string Box, IReadOnlyList<AlgebraValue> Values) : PlanNode
{
    public int Count => Values.Count;

    public override string Shape => "ids";
}

public static class PlanText
{
    public static string Explain(PlanNode root) => Explain(root, costed: false, notes: null);

    public static string Explain(PlanNode root, bool costed, IReadOnlyList<string>? notes)
    {
        var text = Describe(root);
        if (notes is { Count: > 0 })
        {
            text += "\n" + string.Join("\n", notes);
        }

        if (!costed)
        {
            text += "\nselection is arbitrary until cost (212); this plan is one that works";
        }

        return text;
    }

    public static string Describe(PlanNode node) => node switch
    {
        SigmaNode sigma => $"sigma {sigma.Alias} {sigma.Bound}",
        InNode list => $"sigma-in {list.Alias} points={list.Points.Count}",
        SemiJoinNode semi => $"semi-join {semi.Alias}",
        AntiJoinNode anti => $"anti-join {anti.Alias}",
        ExistsRangeNode exists => $"exists-range {exists.Alias} present={exists.Present}",
        UnionNode union => "union " + Join(union.Inputs),
        IntersectNode intersect => (intersect.DriveFromSmaller ? "intersect drive " : "intersect ") + Join(intersect.Inputs),
        SortNode sort => $"sort {sort.Path} {Describe(sort.Input)}",
        TakeNode take => $"take {take.Limit} {Describe(take.Input)}",
        AfterNode after => $"after {Describe(after.Input)}",
        ProjectNode project => $"project covered={project.Covered} {Describe(project.Input)}",
        BoxNode box => $"box {box.Box}",
        IdNode ids => $"ids {ids.Box} count={ids.Count}",
        _ => node.Shape,
    };

    public static PlanNode Core(PlanNode node) => node switch
    {
        TakeNode take => Core(take.Input),
        ProjectNode project => Core(project.Input),
        SortNode sort => Core(sort.Input),
        AfterNode after => Core(after.Input),
        _ => node,
    };

    private static string Join(IReadOnlyList<PlanNode> inputs)
    {
        var text = new string[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            text[i] = Describe(inputs[i]);
        }

        return string.Join(" | ", text);
    }
}
