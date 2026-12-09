using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Corpus;
using Stow.Http.Conformance.Fixture;
using Xunit;

namespace Stow.Http.Conformance.Matrix;

/// <summary>
/// Verifies query matrix floor, committed refusal baseline, and run determinism (Tasks B7, B8, H2 / R2.4, R12.2).
/// </summary>
[Collection("SharedCorpus")]
public sealed class MatrixCoverageTests
{
    private readonly SharedCorpusFixture _fixture;

    public MatrixCoverageTests(SharedCorpusFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(Corpus.Corpus.Boxes.Orders, 40)]
    [InlineData(Corpus.Corpus.Boxes.Products, 40)]
    [InlineData(Corpus.Corpus.Boxes.Customers, 20)]
    [InlineData(Corpus.Corpus.Boxes.Ledger, 20)]
    public async Task Matrix_GeneratedShapes_MeetsOrExceedsFloor(string box, int minimumFloor)
    {
        var corpus = Corpus.Corpus.AllBoxes[box];
        var shapes = await QueryableMatrix.GenerateForBoxAsync(_fixture.Client, box, corpus);

        shapes.Count.Should().BeGreaterThanOrEqualTo(
            minimumFloor,
            $"Box '{box}' query matrix must contain at least {minimumFloor} shapes to prevent regression");
    }

    [Fact]
    public async Task B7_RefusalList_IsGeneratedAndCommitted()
    {
        var allResults = new List<ClassificationResult>();
        var stats = new List<BoxMatrixStats>();

        foreach (var (boxName, corpus) in Corpus.Corpus.AllBoxes)
        {
            var idToKey = _fixture.IdToKey[boxName];
            var shapes = await QueryableMatrix.GenerateForBoxAsync(_fixture.Client, boxName, corpus, idToKey);
            bool isIc = boxName == Corpus.Corpus.Boxes.Customers;

            int correct = 0, refAdv = 0, refUnadv = 0, wrong = 0, s5xx = 0;

            foreach (var shape in shapes)
            {
                var res = await QueryMatrixClassifier.ClassifyAsync(_fixture.Client, shape, corpus, idToKey, isIc);
                allResults.Add(res);

                switch (res.Outcome)
                {
                    case MatrixOutcome.Pass: correct++; break;
                    case MatrixOutcome.RefusedAdvertised: refAdv++; break;
                    case MatrixOutcome.RefusedUnadvertised: refUnadv++; break;
                    case MatrixOutcome.WrongRows: wrong++; break;
                    case MatrixOutcome.ServerError: s5xx++; break;
                }
            }

            stats.Add(new BoxMatrixStats(boxName, shapes.Count, correct, refAdv, refUnadv, wrong, s5xx));
        }

        // Emit matrix coverage report
        MatrixCoverageReport.EmitReport(stats, allResults);

        var unadvertisedRefusals = allResults.Where(r => r.Outcome == MatrixOutcome.RefusedUnadvertised).ToList();
        unadvertisedRefusals.Should().NotBeEmpty("There should be unadvertised refused shapes in matrix");
        unadvertisedRefusals.All(r => !string.IsNullOrEmpty(r.ErrorCode) && !string.IsNullOrEmpty(r.Remedy)).Should().BeTrue("All refusals must carry code and remedy");

        // Assert against committed baseline file
        var actualRefusalIds = unadvertisedRefusals.Select(r => r.Shape.StableId).OrderBy(x => x).ToList();

        var baseDir = System.AppContext.BaseDirectory;
        var dir = new System.IO.DirectoryInfo(baseDir);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        if (dir != null)
        {
            // 229 R15.3: one committed baseline.
            var baselineName = "unadvertised-refusals-baseline.json";
            var baselineFile = System.IO.Path.Combine(dir.FullName, "tests", "Stow.Http.Conformance", "Matrix", baselineName);
            if (!System.IO.File.Exists(baselineFile))
            {
                var baselineJson = System.Text.Json.JsonSerializer.Serialize(actualRefusalIds, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(baselineFile, baselineJson);
            }
            else
            {
                var baselineJson = System.IO.File.ReadAllText(baselineFile);
                var expectedBaseline = System.Text.Json.JsonSerializer.Deserialize<List<string>>(baselineJson);
                var missingInActual = expectedBaseline.Except(actualRefusalIds).ToList();
                var extraInActual = actualRefusalIds.Except(expectedBaseline).ToList();
                var diffMsg = $"Missing in actual: [{string.Join(", ", missingInActual)}], Extra in actual: [{string.Join(", ", extraInActual)}]";
                actualRefusalIds.Should().Equal(expectedBaseline, $"Unadvertised refusals must match committed baseline. Diff: {diffMsg} (R2.4, B7).");
            }
        }
    }

    [Fact]
    public async Task H2_Determinism_TwoConsecutiveRuns_ProduceIdenticalClassifications()
    {
        var boxName = Corpus.Corpus.Boxes.Orders;
        var corpus = Corpus.Corpus.AllBoxes[boxName];
        var idToKey = _fixture.IdToKey[boxName];

        var shapes = (await QueryableMatrix.GenerateForBoxAsync(_fixture.Client, boxName, corpus, idToKey)).Take(20).ToList();

        var run1 = new List<ClassificationResult>();
        foreach (var shape in shapes)
        {
            run1.Add(await QueryMatrixClassifier.ClassifyAsync(_fixture.Client, shape, corpus, idToKey));
        }

        var run2 = new List<ClassificationResult>();
        foreach (var shape in shapes)
        {
            run2.Add(await QueryMatrixClassifier.ClassifyAsync(_fixture.Client, shape, corpus, idToKey));
        }

        run1.Count.Should().Be(run2.Count);
        for (int i = 0; i < run1.Count; i++)
        {
            run1[i].Outcome.Should().Be(run2[i].Outcome, $"Shape {run1[i].Shape.StableId} must produce deterministic outcome (R12.2)");
            run1[i].StatusCode.Should().Be(run2[i].StatusCode, $"Shape {run1[i].Shape.StableId} must produce deterministic status code");
            run1[i].ActualKeys.Should().Equal(run2[i].ActualKeys, $"Shape {run1[i].Shape.StableId} must produce deterministic row sequences");
        }
    }
}
