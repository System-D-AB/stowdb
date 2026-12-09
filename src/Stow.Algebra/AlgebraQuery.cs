using System.Collections.Generic;

namespace Stow.Algebra;

/// <summary>
/// One query in the restricted algebra. <see cref="Box"/> and <see cref="Select"/>
/// are V42's relation and projection; they were unnamed on the skeleton.
/// </summary>
public sealed record AlgebraQuery(
    Predicate? Where,
    SortKey? Sort,
    int Take,
    string? After,
    string Box = "",
    IReadOnlyList<string>? Select = null);

/// <summary>StowDB publishes this as <c>maxPredicateFanout</c>. Over the cap is a refusal.</summary>
public static class SurfaceCapabilities
{
    public const int MaxPredicateFanout = 32;

    public const string Published = "maxPredicateFanout: 32";
}
