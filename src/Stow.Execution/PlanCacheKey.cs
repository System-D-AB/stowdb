using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Stow.Planning;

namespace Stow.Execution;

/// <summary>
/// (shape, resolved index ids, catalog_version). Literals are not part of the key,
/// and aliases are not either: a V13 repoint changes the id, so the old entry is a
/// different key.
/// <para>
/// <b>Do not cache yet.</b> Spec 203 measured the general-purpose planner tried then (retired, V58) at 831 ms cold
/// and about 0.9 ms warm; StowDB's own planner is cheaper still. A warm re-plan is under 2% of V32's 50 ms budget, and the key cannot carry
/// the literals an <c>in</c> of 556 values would need without either storing them
/// (no reuse) or dropping them (a wrong plan). The invalidation surface is the thing
/// this project has already been bitten by. The key is recorded so a later cache
/// cannot be keyed on the alias. <see cref="QueryExecutor"/> does not look one up.
/// </para>
/// </summary>
public sealed record PlanCacheKey(string Shape, string ResolvedIds, int CatalogVersion)
{
    public static PlanCacheKey From(PlannedQuery plan)
    {
        var shape = new StringBuilder();
        var ids = new List<int>();
        Walk(plan.Root, shape, ids);
        ids.Sort();
        return new PlanCacheKey(shape.ToString(), string.Join(',', ids), plan.CatalogVersion);
    }

    private static void Walk(PlanNode node, StringBuilder shape, List<int> ids)
    {
        switch (node)
        {
            case SigmaNode sigma:
                shape.Append("sigma ");
                ids.Add(sigma.IndexId);
                break;
            case InNode list:
                shape.Append("sigma-in ");
                ids.Add(list.IndexId);
                break;
            case SemiJoinNode semi:
                shape.Append("semi-join ");
                ids.Add(semi.IndexId);
                break;
            case AntiJoinNode anti:
                shape.Append("anti-join ");
                ids.Add(anti.IndexId);
                break;
            case ExistsRangeNode exists:
                shape.Append("exists-range ");
                ids.Add(exists.IndexId);
                break;
            case UnionNode union:
                shape.Append("union ");
                foreach (var input in union.Inputs)
                {
                    Walk(input, shape, ids);
                }

                break;
            case IntersectNode intersect:
                shape.Append(intersect.DriveFromSmaller ? "intersect drive " : "intersect ");
                foreach (var input in intersect.Inputs)
                {
                    Walk(input, shape, ids);
                }

                break;
            case SortNode sort:
                shape.Append(CultureInfo.InvariantCulture, $"sort:{sort.Path} ");
                Walk(sort.Input, shape, ids);
                break;
            case TakeNode take:
                shape.Append("limit ");
                Walk(take.Input, shape, ids);
                break;
            case AfterNode after:
                shape.Append("limit ");
                Walk(after.Input, shape, ids);
                break;
            case ProjectNode project:
                shape.Append("project ");
                Walk(project.Input, shape, ids);
                break;
            case BoxNode:
                shape.Append("box ");
                break;
            case IdNode:
                shape.Append("ids ");
                break;
            default:
                shape.Append(node.Shape);
                shape.Append(' ');
                break;
        }
    }
}
