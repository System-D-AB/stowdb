namespace Stow.Execution;

/// <summary>
/// The executor's operator set. V42 closes it (204.2, 209 R1).
/// Adding a member is a V-decision; <c>OperatorCountTests</c> is the tripwire.
/// </summary>
public enum OperatorKind
{
    RangeScan,
    SemiJoin,
    AntiJoin,
    Intersect,
    Union,
    Sort,
    Project,
    Limit,
}

public static class OperatorSet
{
    public const int Count = 8;

    public static readonly string[] Names =
    [
        "range-scan",
        "semi-join",
        "anti-join",
        "intersect",
        "union",
        "sort",
        "project",
        "limit",
    ];
}
