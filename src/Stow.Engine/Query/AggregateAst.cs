using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Stow.Engine;

/// <summary>The aggregates StowDB answers (algebra.md § 7, spec 230).</summary>
public enum AggregateOperation
{
    GroupBy,
    Distinct,
    Min,
    Max,
}

/// <summary>
/// The 50 ms guard (V32, 230 R6). Set once in the server's options and carried by every request, so both engines
/// enforce one configuration. An aggregate past either limit is refused, never answered partially.
/// </summary>
public sealed record AggregateLimits(int MaxGroups, long MaxEntries)
{
    /// <summary>
    /// 230 R6.5: 1 000 groups, and 250 000 index entries walked by one <c>groupBy</c>. The entry limit is chosen,
    /// not measured: a key-only walk of that size is well inside 50 ms on the ordered layout, and it is a setting.
    /// </summary>
    public static AggregateLimits Default { get; } = new(1_000, 250_000);
}

/// <summary>One aggregate over the documents <see cref="Where"/> selects (algebra.md § 7.1).</summary>
public sealed record AggregateRequest(
    AggregateOperation Operation,
    string Field,
    Filter? Where,
    AggregateLimits Limits);

/// <summary>
/// One group of <c>groupBy</c>. <see cref="Key"/> is a value of the declared type (<c>string</c>, <c>decimal</c>,
/// <c>bool</c>, UTC <c>DateTime</c>, <c>Guid</c>) or <c>null</c> for the documents with no value (algebra § 7.3).
/// </summary>
public sealed record AggregateGroup(object? Key, long Count);

/// <summary>
/// The answer: <see cref="Groups"/> for <c>groupBy</c>, <see cref="Values"/> for <c>distinct</c>, <see cref="Value"/>
/// for <c>min</c> and <c>max</c>. Keys are in ascending order under algebra § 2, <c>null</c> first.
/// </summary>
public sealed record AggregateResult(
    AggregateOperation Operation,
    string Field,
    IReadOnlyList<AggregateGroup> Groups,
    IReadOnlyList<object?> Values,
    object? Value)
{
    public static AggregateResult ForGroups(string field, IReadOnlyList<AggregateGroup> groups) =>
        new(AggregateOperation.GroupBy, field, groups, [], null);

    public static AggregateResult ForDistinct(string field, IReadOnlyList<object?> values) =>
        new(AggregateOperation.Distinct, field, [], values, null);

    public static AggregateResult ForExtreme(AggregateOperation operation, string field, object? value) =>
        new(operation, field, [], [], value);
}
