namespace Stow.Algebra;

/// <summary>γ (algebra.md § 7): the aggregates the algebra defines.</summary>
public enum AggregateOp
{
    /// <summary>One group per key of the field, counting the documents holding it; <c>null</c> for no value.</summary>
    GroupBy,

    /// <summary>The keys of <see cref="GroupBy"/>, without counts.</summary>
    Distinct,

    /// <summary>The least value of the field over the selected documents, or none.</summary>
    Min,

    /// <summary>The greatest value of the field over the selected documents, or none.</summary>
    Max,
}

/// <summary>
/// γ_op,f(σ_p(D_b)): one aggregate of <see cref="Field"/> over the documents <see cref="Where"/> selects in
/// <see cref="Box"/> (algebra.md § 7.1).
/// </summary>
public sealed record AggregateQuery(AggregateOp Op, string Field, Predicate? Where, string Box = "");
