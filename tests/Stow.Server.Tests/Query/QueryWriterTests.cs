#nullable enable

using System;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

/// <summary>
/// Spec 015 R4.1: <see cref="QueryWriter"/> writes parsed queries back in canonical JSON form and round-trips cleanly
/// through <see cref="QueryParser"/>.
/// </summary>
public sealed class QueryWriterTests
{
    [Theory]
    [InlineData(
        """{"where":{"field":"status","operator":"eq","value":"paid"}}""",
        """{"where":{"status":"paid"},"take":50}""")]
    [InlineData(
        """{"where":{"field":"total","operator":"range","gte":50,"lt":500}}""",
        """{"where":{"total":{"gte":50,"lt":500}},"take":50}""")]
    [InlineData(
        """{"where":{"total":{"gte":100}}}""",
        """{"where":{"total":{"gte":100}},"take":50}""")]
    [InlineData(
        """{"where":{"and":[{"status":"paid"},{"or":[{"tier":"gold"},{"total":{"gte":1000}}]}]}}""",
        """{"where":{"all":[{"status":"paid"},{"any":[{"tier":"gold"},{"total":{"gte":1000}}]}]},"take":50}""")]
    [InlineData(
        """{"where":{"all":[{"status":"paid"}]},"sort":"-createdAt","take":25,"select":["status","total"],"explain":true}""",
        """{"where":{"status":"paid"},"sort":{"createdAt":"desc"},"take":25,"select":["status","total"],"explain":true}""")]
    [InlineData(
        """{"ids":["01913f424f817290a3963c582098b6c0"],"take":10}""",
        """{"take":10,"ids":["01913f424f817290a3963c582098b6c0"]}""")]
    public void NormalisesAlternateJsonFormsToCanonicalJson(string inputJson, string expectedCanonical)
    {
        var parsed = QueryParser.Parse(inputJson, QueryParseMode.Explain);
        var actual = QueryWriter.ToCanonicalJsonString(parsed);

        actual.Should().Be(expectedCanonical);
        QueryParser.Parse(actual, QueryParseMode.Explain).Should().Be(parsed);
    }

    [Fact]
    public void PreservesClientContinuationTokenWhenRawAfterSupplied()
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"lastId":"01913f424f817290a3963c582098b6c0"}"""));
        var input = $$"""{"where":"status eq paid","after":"{{token}}","take":20}""";
        var parsed = QueryParser.Parse(input);

        var written = QueryWriter.ToCanonicalJson(parsed, token);
        written.GetProperty("after").GetString().Should().Be(token);
        QueryParser.Parse(written).Should().Be(parsed);
    }

    [Theory]
    [InlineData("field eq abc")]
    [InlineData("operator eq \"eq\"")]
    [InlineData("all gte 10 and all lt 20")]
    public void EscapesReservedFilterKeyNamesToLongFormAndRoundTrips(string textWhere)
    {
        var parsed = QueryParser.Parse($$"""{"where":{{JsonSerializer.Serialize(textWhere)}}}""");
        var canonical = QueryWriter.ToCanonicalJson(parsed);

        QueryParser.Parse(canonical).Should().Be(parsed);
    }

    [Fact]
    public void EscapesDollarPrefixedFieldNameToLongFormAndRoundTrips()
    {
        var parsed = QueryParser.Parse("""{"where":{"field":"$custom","operator":"eq","value":1}}""");
        var canonical = QueryWriter.ToCanonicalJson(parsed);

        QueryParser.Parse(canonical).Should().Be(parsed);
    }

    [Fact]
    public void EscapesFieldNamedFieldInSortAndRoundTrips()
    {
        var parsed = QueryParser.Parse("""{"sort":"-field","take":5}""");
        var canonical = QueryWriter.ToCanonicalJson(parsed);

        canonical.GetProperty("sort").GetProperty("field").GetString().Should().Be("field");
        canonical.GetProperty("sort").GetProperty("direction").GetString().Should().Be("desc");
        QueryParser.Parse(canonical).Should().Be(parsed);
    }
}
