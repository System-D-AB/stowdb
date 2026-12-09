using System.Collections.Generic;
using System.Text.Json;
using FluentAssertions;
using Stow.Http.Conformance.Corpus;
using Xunit;

namespace Stow.Http.Conformance.Oracle;

/// <summary>
/// Self-tests for the independent QueryOracle over tiny hand-verifiable corpora (R1.2 / Task B3).
/// </summary>
public sealed class OracleSelfTests
{
    private static readonly List<CorpusDocument> SampleCorpus = new()
    {
        new("doc.1", """{"status":"pending","tags":["apparel","sale"],"score":10,"active":true,"note":null}"""),
        new("doc.2", """{"status":"delivered","tags":["apparel"],"score":25,"active":false,"note":"urgent"}"""),
        new("doc.3", """{"status":"pending","tags":[],"score":0,"active":true}"""), // note is absent
        new("doc.4", """{"status":"shipped","tags":["home"],"score":-5,"active":false,"note":"regular"}"""),
        new("doc.5", """{"status":"pending","tags":["home","sale"],"score":100,"active":true,"note":"done"}""")
    };

    [Fact]
    public void Oracle_EvaluatesScalarEquality()
    {
        var query = JsonDocument.Parse("""{"where":{"field":"status","operator":"eq","value":"pending"}}""").RootElement;
        var results = QueryOracle.Evaluate(SampleCorpus, query);

        results.Should().BeEquivalentTo(new[] { "doc.1", "doc.3", "doc.5" });
    }

    [Fact]
    public void Oracle_EvaluatesArrayEqualityAndContains()
    {
        var eqQuery = JsonDocument.Parse("""{"where":{"field":"tags","operator":"eq","value":"sale"}}""").RootElement;
        var containsQuery = JsonDocument.Parse("""{"where":{"field":"tags","operator":"contains","value":"sale"}}""").RootElement;

        var eqResults = QueryOracle.Evaluate(SampleCorpus, eqQuery);
        var containsResults = QueryOracle.Evaluate(SampleCorpus, containsQuery);

        eqResults.Should().BeEquivalentTo(new[] { "doc.1", "doc.5" });
        containsResults.Should().BeEquivalentTo(new[] { "doc.1", "doc.5" });
    }

    [Fact]
    public void Oracle_EvaluatesThreeStateExists()
    {
        // exists: true -> present with value OR present and null (V24)
        var existsTrue = JsonDocument.Parse("""{"where":{"field":"note","operator":"exists","value":true}}""").RootElement;
        var existsFalse = JsonDocument.Parse("""{"where":{"field":"note","operator":"exists","value":false}}""").RootElement;

        var trueResults = QueryOracle.Evaluate(SampleCorpus, existsTrue);
        var falseResults = QueryOracle.Evaluate(SampleCorpus, existsFalse);

        trueResults.Should().BeEquivalentTo(new[] { "doc.1", "doc.2", "doc.4", "doc.5" });
        falseResults.Should().BeEquivalentTo(new[] { "doc.3" }); // doc.3 is absent
    }

    [Fact]
    public void Oracle_EvaluatesNumericRanges()
    {
        var gtQuery = JsonDocument.Parse("""{"where":{"field":"score","operator":"gt","value":10}}""").RootElement;
        var lteQuery = JsonDocument.Parse("""{"where":{"field":"score","operator":"lte","value":0}}""").RootElement;

        var gtResults = QueryOracle.Evaluate(SampleCorpus, gtQuery);
        var lteResults = QueryOracle.Evaluate(SampleCorpus, lteQuery);

        gtResults.Should().BeEquivalentTo(new[] { "doc.2", "doc.5" });
        lteResults.Should().BeEquivalentTo(new[] { "doc.3", "doc.4" });
    }

    [Fact]
    public void Oracle_EvaluatesAllAndAnyComposition()
    {
        var allQuery = JsonDocument.Parse("""
        {
            "where": {
                "all": [
                    { "field": "status", "operator": "eq", "value": "pending" },
                    { "field": "score", "operator": "gt", "value": 50 }
                ]
            }
        }
        """).RootElement;

        var anyQuery = JsonDocument.Parse("""
        {
            "where": {
                "any": [
                    { "field": "status", "operator": "eq", "value": "delivered" },
                    { "field": "score", "operator": "lt", "value": 0 }
                ]
            }
        }
        """).RootElement;

        var allResults = QueryOracle.Evaluate(SampleCorpus, allQuery);
        var anyResults = QueryOracle.Evaluate(SampleCorpus, anyQuery);

        allResults.Should().BeEquivalentTo(new[] { "doc.5" });
        anyResults.Should().BeEquivalentTo(new[] { "doc.2", "doc.4" });
    }

    [Fact]
    public void Oracle_EvaluatesSortAndTake()
    {
        var query = JsonDocument.Parse("""
        {
            "where": { "field": "status", "operator": "eq", "value": "pending" },
            "sort": { "field": "score", "direction": "desc" },
            "take": 2
        }
        """).RootElement;

        var results = QueryOracle.Evaluate(SampleCorpus, query);

        // doc.5 (100) -> doc.1 (10) -> doc.3 (0), take 2 -> [doc.5, doc.1]
        results.Should().Equal(new[] { "doc.5", "doc.1" });
    }

    [Fact]
    public void Oracle_CrossTypeComparison_MatchesNothing()
    {
        var crossQuery = JsonDocument.Parse("""{"where":{"field":"score","operator":"gt","value":"not-a-number"}}""").RootElement;
        var results = QueryOracle.Evaluate(SampleCorpus, crossQuery);

        results.Should().BeEmpty();
    }

    [Fact]
    public void Oracle_EvaluatesMultiFieldShorthand()
    {
        var query = JsonDocument.Parse("""{"where":{"status":"pending","score":10}}""").RootElement;
        var results = QueryOracle.Evaluate(SampleCorpus, query);

        results.Should().BeEquivalentTo(new[] { "doc.1" });
    }

    [Fact]
    public void Oracle_EvaluatesNestedComposition_AndSynonyms()
    {
        var nestedAllAny = JsonDocument.Parse("""
        {
            "where": {
                "all": [
                    { "status": "pending" },
                    { "any": [ { "score": 10 }, { "score": 100 } ] }
                ]
            }
        }
        """).RootElement;

        var nestedAndOr = JsonDocument.Parse("""
        {
            "where": {
                "and": [
                    { "status": "pending" },
                    { "or": [ { "score": 10 }, { "score": 100 } ] }
                ]
            }
        }
        """).RootElement;

        var allAnyResults = QueryOracle.Evaluate(SampleCorpus, nestedAllAny);
        var andOrResults = QueryOracle.Evaluate(SampleCorpus, nestedAndOr);

        allAnyResults.Should().BeEquivalentTo(new[] { "doc.1", "doc.5" });
        andOrResults.Should().BeEquivalentTo(new[] { "doc.1", "doc.5" });
    }
}
