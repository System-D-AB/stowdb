using System;
using System.Collections.Generic;
using System.Globalization;
using Stow.Layout;
using Stow.Layout.Catalog;

namespace Stow.Planning;

/// <summary>
/// Ranks candidates with <see cref="PlanCost"/>. No branch names a query shape.
/// </summary>
public static class AccessChoice
{
    public static IndexDefinition Pick(
        IReadOnlyList<IndexDefinition> ready,
        Func<IndexDefinition, ulong?> bytesOf,
        List<string>? notes)
    {
        ArgumentNullException.ThrowIfNull(ready);
        ArgumentNullException.ThrowIfNull(bytesOf);
        if (ready.Count == 0)
        {
            throw new ArgumentException("no index to rank", nameof(ready));
        }

        var best = 0;
        var bestBytes = bytesOf(ready[0]);
        var bestCost = CostOf(bestBytes);
        for (var i = 1; i < ready.Count; i++)
        {
            var bytes = bytesOf(ready[i]);
            var cost = CostOf(bytes);
            if (cost < bestCost)
            {
                Reject(notes, ready[best].Name, bestBytes, bestCost);
                best = i;
                bestBytes = bytes;
                bestCost = cost;
            }
            else
            {
                Reject(notes, ready[i].Name, bytes, cost);
            }
        }

        if (ready.Count > 1 && notes != null)
        {
            notes.Add(Chosen(ready[best].Name, bestBytes, bestCost));
        }

        return ready[best];
    }

    /// <summary>
    /// Sorted merge pays <see cref="PlanCost.SortWeight"/> on every byte that is
    /// not already in id order. Driving from the smaller side scans both and
    /// sorts neither. Equal cost keeps the merge, which is id-ordered.
    /// </summary>
    public static bool DriveIsCheaper(double unorderedBytes, double scannedBytes)
    {
        var scan = PlanCost.Of(scannedBytes, seeks: 2, sorts: false, fetchesBody: false);
        var merge = scan + (unorderedBytes * PlanCost.SortWeight);
        return merge > scan;
    }

    public static PlanNode PreferSmallerDrive(PlanNode root, IRangeStatistics statistics, List<string> notes)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(notes);
        return Rewrite(root, statistics, notes);
    }

    private static PlanNode Rewrite(PlanNode node, IRangeStatistics statistics, List<string> notes) =>
        node switch
        {
            AfterNode => node,
            TakeNode take => take with { Input = Rewrite(take.Input, statistics, notes) },
            SortNode sort => sort with { Input = Rewrite(sort.Input, statistics, notes) },
            ProjectNode project => project with { Input = Rewrite(project.Input, statistics, notes) },
            IntersectNode intersect => Choose(intersect, statistics, notes),
            _ => node,
        };

    private static IntersectNode Choose(IntersectNode intersect, IRangeStatistics statistics, List<string> notes)
    {
        if (intersect.DriveFromSmaller || intersect.Inputs.Count < 2)
        {
            return intersect;
        }

        var sized = new (PlanNode Node, ulong Bytes, bool Ordered)[intersect.Inputs.Count];
        double scanned = 0;
        double unordered = 0;
        for (var i = 0; i < intersect.Inputs.Count; i++)
        {
            var child = intersect.Inputs[i];
            var bytes = BytesOf(child, statistics) ?? ulong.MaxValue;
            var ordered = AlgebraPlanner.YieldsDocumentIdOrder(child);
            sized[i] = (child, bytes, ordered);
            var asDouble = bytes == ulong.MaxValue ? 0d : bytes;
            scanned += asDouble;
            if (!ordered)
            {
                unordered += asDouble;
            }
        }

        var merge = PlanCost.Of(scanned, seeks: sized.Length, sorts: false, fetchesBody: false)
            + (unordered * PlanCost.SortWeight);
        var drive = PlanCost.Of(scanned, seeks: sized.Length, sorts: false, fetchesBody: false);
        var estimate = unordered.ToString("F0", CultureInfo.InvariantCulture);
        if (!DriveIsCheaper(unordered, scanned))
        {
            notes.Add("chosen: sorted-merge est_bytes=" + estimate + " cost=" + merge.ToString("F1", CultureInfo.InvariantCulture));
            notes.Add("rejected: drive-from-smaller est_bytes=" + estimate + " cost=" + drive.ToString("F1", CultureInfo.InvariantCulture));
            return intersect;
        }

        Array.Sort(sized, static (left, right) => left.Bytes.CompareTo(right.Bytes));
        var inputs = new PlanNode[sized.Length];
        for (var i = 0; i < sized.Length; i++)
        {
            inputs[i] = sized[i].Node;
        }

        notes.Add("chosen: drive-from-smaller est_bytes=" + estimate + " cost=" + drive.ToString("F1", CultureInfo.InvariantCulture));
        notes.Add("rejected: sorted-merge est_bytes=" + estimate + " cost=" + merge.ToString("F1", CultureInfo.InvariantCulture));
        return new IntersectNode(inputs, true);
    }

    internal static ulong? BytesOf(PlanNode node, IRangeStatistics statistics) => node switch
    {
        SigmaNode sigma => statistics.ApproximateBytes(sigma.Range),
        SemiJoinNode semi => statistics.ApproximateBytes(semi.Seek),
        AntiJoinNode anti => statistics.ApproximateBytes(anti.Span),
        ExistsRangeNode exists => statistics.ApproximateBytes(exists.Range),
        InNode list => Sum(list.Points, statistics),
        UnionNode union => Sum(union.Inputs, statistics),
        IntersectNode intersect => Sum(intersect.Inputs, statistics),
        _ => null,
    };

    private static ulong? Sum(IReadOnlyList<KeyRange> ranges, IRangeStatistics statistics)
    {
        ulong total = 0;
        foreach (var range in ranges)
        {
            var bytes = statistics.ApproximateBytes(range);
            if (bytes is null)
            {
                return null;
            }

            total += bytes.Value;
        }

        return total;
    }

    private static ulong? Sum(IReadOnlyList<PlanNode> nodes, IRangeStatistics statistics)
    {
        ulong total = 0;
        foreach (var node in nodes)
        {
            var bytes = BytesOf(node, statistics);
            if (bytes is null)
            {
                return null;
            }

            total += bytes.Value;
        }

        return total;
    }

    private static double CostOf(ulong? bytes) =>
        PlanCost.Of(bytes ?? ulong.MaxValue, seeks: 1, sorts: false, fetchesBody: false);

    private static void Reject(List<string>? notes, string name, ulong? bytes, double cost)
    {
        if (notes is null)
        {
            return;
        }

        notes.Add(
            "rejected: " + name
            + " bytes=" + (bytes?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
            + " cost=" + cost.ToString("F1", CultureInfo.InvariantCulture));
    }

    private static string Chosen(string name, ulong? bytes, double cost) =>
        "chosen: " + name
        + " bytes=" + (bytes?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
        + " cost=" + cost.ToString("F1", CultureInfo.InvariantCulture);
}
