using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Stow.Index.Conformance.Generators;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 Group H — coverage is reported and regressions in coverage are failures (R7). The
/// declaration refusal list is committed as its OWN file and asserted by set equality (R7.2 —
/// 036's B7 lesson: a baseline must be separate from the generated report, and a change that
/// starts refusing what it used to accept is a reviewed diff). Floors per dimension stop a
/// shrinking generator from turning the suite green by testing less (R7.3).
/// </summary>
[Trait("Dimension", "Coverage")]
public sealed class CoverageAndBaselineTests
{
    // H3 — floors per dimension.
    [Fact]
    public void Floors_PerDimension()
    {
        DeclarationSpace.AllCases.Count.Should().BeGreaterOrEqualTo(28, "declaration space floor");
        Multiplicity.Configs.Count.Should().BeGreaterOrEqualTo(4, "multiplicity floor (R2.1: 1, 2, 3 indexes + compound-only)");
        TypeForm.All.Count.Should().Be(8, "exactly eight type forms — four families, scalar AND array (R3.2)");
        DocumentShapes.ScalarShapes.Count.Should().BeGreaterOrEqualTo(3, "scalar shapes: value, null, absent");
        DocumentShapes.ArrayShapes.Count.Should().BeGreaterOrEqualTo(6, "array shapes add [], one, many, duplicates");
    }

    // H2 — committed refusal baseline, asserted by set equality.
    [Fact]
    public void DeclarationRefusals_MatchCommittedBaseline()
    {
        var actual = DeclarationSpace.AllCases
            .Where(c => c.Expected.Kind == ExpectedKind.Refused)
            .Select(c => $"{c.Id}:{c.Expected.ErrorCode}")
            .OrderBy(x => x)
            .ToList();

        var baselineFile = BaselinePath();
        File.Exists(baselineFile).Should().BeTrue("the refusal baseline is committed as its own file (R7.2)");

        var expected = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(baselineFile));
        actual.Should().BeEquivalentTo(expected,
            "a refusal that appears or disappears is a reviewed diff, not a quieter test run (R7.2)");
    }

    // H1 — coverage artifact per run: declarations generated / accepted / refused, multiplicity ×
    // shape combinations, and the recorded target. I5 — the artifact states the run context so a
    // partial or externally-targeted run cannot be mistaken for a full one.
    [Fact]
    public void CoverageArtifact_Emitted()
    {
        var declarations = DeclarationSpace.AllCases.Count;
        var accepted = DeclarationSpace.AllCases.Count(c => c.Expected.Kind == ExpectedKind.Accepted);
        var refused = declarations - accepted;

        var multiplicityCombos = Multiplicity.Configs.Count
            * TypeForm.All.Sum(f => (f.IsArray ? DocumentShapes.ArrayShapes : DocumentShapes.ScalarShapes).Count);

        var target = Environment.GetEnvironmentVariable("STOW_CONFORMANCE_TARGET");
        var runContext = target != null
            ? $"EXTERNAL target {target}, database {Fixture.IndexFixture.DatabaseName}"
            : "embedded SystemD.Crystal, one StowLocal per fixture";

        var report = $"""
            # Spec 038 — index conformance coverage

            > Emitted by `CoverageAndBaselineTests` on every run (H1). Run context: **{runContext}**.
            > A filtered run (`dotnet test --filter …`) executes only the matching classes; the
            > counts below describe the generated space, which the full run covers end to end.

            | dimension | count |
            |---|---|
            | declaration cases generated | {declarations} |
            | — expected accepted | {accepted} |
            | — expected refused | {refused} |
            | type forms | {TypeForm.All.Count} |
            | multiplicity × shape combinations | {multiplicityCombos} |
            | lifecycle transitions walked | 7 |

            Lifecycle: declare-on-empty, backfill-on-populated, overlapping declaration, drop →
            refuse, redeclare (slot reclaim), a change of index queryable throughout, slot-pool exhaustion
            + reclaim. See `Suites/LifecycleTests.cs`.
            """;

        Directory.CreateDirectory(SpecDir());
        File.WriteAllText(Path.Combine(SpecDir(), "index-coverage.md"), report);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the test must locate the repository root");
        return dir!.FullName;
    }

    private static string SpecDir()
        => Path.Combine(RepoRoot(), "artifacts", "conformance", "index");

    private static string BaselinePath()
        => Path.Combine(RepoRoot(), "tests", "Stow.Index.Conformance", "Matrix", "declaration-refusals-baseline.json");
}
