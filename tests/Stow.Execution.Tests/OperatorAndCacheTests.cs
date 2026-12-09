using System;
using System.IO;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Execution.Tests;

public sealed class OperatorAndCacheTests
{
    /// <summary>
    /// 204.2: the executor grows linearly with an operator set V42 closes.
    /// Adding an operator is a V-decision (209 R1.2). This count is the tripwire.
    /// </summary>
    [Fact]
    public void The_operator_set_is_eight_and_changing_it_is_a_V_decision()
    {
        Enum.GetValues<OperatorKind>().Should().HaveCount(8);
        OperatorSet.Count.Should().Be(8);
        OperatorSet.Names.Should().Equal(
            "range-scan",
            "semi-join",
            "anti-join",
            "intersect",
            "union",
            "sort",
            "project",
            "limit");
    }

    [Fact]
    public void The_cache_key_ignores_literals_and_changes_when_the_index_id_changes()
    {
        var catalog = ExecutionHost.Articles();
        var first = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var one = ExecutionHost.Plan(catalog, ExecutionHost.Query(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1))));
        var two = ExecutionHost.Plan(catalog, ExecutionHost.Query(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(2))));

        PlanCacheKey.From(one).Should().Be(PlanCacheKey.From(two));
        PlanCacheKey.From(one).ResolvedIds.Should().Be(first.IndexId.ToString());

        catalog.DeclareIndex("by_site_next", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.Repoint("by_site", "by_site_next");
        var repointed = ExecutionHost.Plan(catalog, ExecutionHost.Query(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1))));

        PlanCacheKey.From(repointed).ResolvedIds.Should().NotBe(PlanCacheKey.From(one).ResolvedIds);
        PlanCacheKey.From(repointed).Shape.Should().Be(PlanCacheKey.From(one).Shape);
    }

    [Fact]
    public void The_executor_does_not_cache_plans()
    {
        var root = RepoRoot();
        var key = File.ReadAllText(Path.Combine(root, "src", "Stow.Execution", "PlanCacheKey.cs"));
        var executor = File.ReadAllText(Path.Combine(root, "src", "Stow.Execution", "QueryExecutor.cs"));

        key.Should().Contain("Do not cache yet");
        key.Should().Contain("831");
        key.Should().Contain("0.9");
        executor.Should().Contain("Plans are not cached");
        executor.Should().NotContain("Dictionary<PlanCacheKey");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}
