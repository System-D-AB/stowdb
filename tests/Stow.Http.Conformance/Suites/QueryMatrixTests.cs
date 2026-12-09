using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Corpus;
using Stow.Http.Conformance.Fixture;
using Stow.Http.Conformance.Matrix;
using Xunit;

namespace Stow.Http.Conformance.Suites;

/// <summary>
/// Executes the complete query matrix generated from _queryable across all four domain stow_boxes (Task B6 / R2, R3, R7.1, R7.2).
/// Enforces the strict two-bucket rule: answered correctly or refused by name with an actionable remedy.
/// </summary>
[Collection("SharedCorpus")]
public sealed class QueryMatrixTests
{
    private readonly SharedCorpusFixture _fixture;
    private static readonly List<BoxMatrixStats> AccumulatedStats = new();
    private static readonly List<ClassificationResult> AccumulatedResults = new();
    private static readonly object SyncLock = new();

    public QueryMatrixTests(SharedCorpusFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Orders_QueryMatrix_CompliesWithTwoBucketRule()
    {
        await ExecuteMatrixForBoxAsync(Corpus.Corpus.Boxes.Orders, Corpus.Corpus.OrdersDocuments);
    }

    [Fact]
    public async Task Products_QueryMatrix_CompliesWithTwoBucketRule()
    {
        await ExecuteMatrixForBoxAsync(Corpus.Corpus.Boxes.Products, Corpus.Corpus.ProductsDocuments);
    }

    [Fact]
    public async Task Customers_QueryMatrix_CompliesWithTwoBucketRule()
    {
        await ExecuteMatrixForBoxAsync(Corpus.Corpus.Boxes.Customers, Corpus.Corpus.CustomersDocuments);
    }

    [Fact]
    public async Task Ledger_QueryMatrix_CompliesWithTwoBucketRule()
    {
        await ExecuteMatrixForBoxAsync(Corpus.Corpus.Boxes.Ledger, Corpus.Corpus.LedgerDocuments);
    }

    private async Task ExecuteMatrixForBoxAsync(string boxName, IReadOnlyList<CorpusDocument> corpus)
    {
        var idToKey = _fixture.IdToKey[boxName];
        var shapes = await QueryableMatrix.GenerateForBoxAsync(_fixture.Client, boxName, corpus, idToKey);
        shapes.Should().NotBeEmpty($"_queryable must produce query shapes for box '{boxName}'");
        var failures = new List<string>();
        var results = new List<ClassificationResult>();

        int correct = 0;
        int refAdv = 0;
        int refUnadv = 0;
        int wrong = 0;
        int s5xx = 0;

        foreach (var shape in shapes)
        {
            var classification = await QueryMatrixClassifier.ClassifyAsync(_fixture.Client, shape, corpus, idToKey, shape.IgnoreCase);
            results.Add(classification);

            switch (classification.Outcome)
            {
                case MatrixOutcome.Pass:
                    correct++;
                    break;
                case MatrixOutcome.RefusedUnadvertised:
                    refUnadv++;
                    break;
                case MatrixOutcome.RefusedAdvertised:
                    refAdv++;
                    failures.Add(classification.FailureMessage);
                    break;
                case MatrixOutcome.WrongRows:
                    wrong++;
                    failures.Add(classification.FailureMessage);
                    break;
                case MatrixOutcome.ServerError:
                    s5xx++;
                    failures.Add(classification.FailureMessage);
                    break;
                case MatrixOutcome.MalformedRefusal:
                    failures.Add(classification.FailureMessage);
                    break;
            }
        }

        var stat = new BoxMatrixStats(boxName, shapes.Count, correct, refAdv, refUnadv, wrong, s5xx);

        lock (SyncLock)
        {
            AccumulatedStats.RemoveAll(s => s.Box == boxName);
            AccumulatedStats.Add(stat);

            AccumulatedResults.RemoveAll(r => r.Shape.Box == boxName);
            AccumulatedResults.AddRange(results);

            MatrixCoverageReport.EmitReport(AccumulatedStats, AccumulatedResults);
        }

        failures.Should().BeEmpty(
            $"Every query shape on '{boxName}' must pass the two-bucket rule (got {failures.Count} failures out of {shapes.Count} executed shapes):\n\n" +
            string.Join("\n----------------------------------------\n", failures));
    }
}
