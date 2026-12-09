namespace Stow.Algebra;

/// <summary>τ direction. V42 <c>sort</c>.</summary>
public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>τ — V42 <c>sort</c>. Ordering is part of the restricted algebra, not Codd's.</summary>
public sealed record SortKey(string Path, SortDirection Direction);
