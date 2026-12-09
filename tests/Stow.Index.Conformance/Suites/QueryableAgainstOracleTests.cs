using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Index.Conformance.Fixture;
using Stow.Index.Conformance.Oracle;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 G3 — _queryable is cross-checked AGAINST the answerability oracle rather than trusted.
/// It is the sole source of 036's matrix, and it once advertised "type": "banana" — two
/// independent statements of what a stow_box can answer must agree, and when they disagree
/// the disagreement is visible.
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Oracle")]
public sealed class QueryableAgainstOracleTests : IAsyncLifetime
{
    private readonly IndexFixture _fixture;
    private string _coll;

    private static readonly (string Name, string Direction, (string Path, bool IsArray)[] Fields)[] Declared =
    {
        ("ix_status", "asc", new[] { ("status", false) }),
        ("ix_tags", "asc", new[] { ("tags", true) }),
        ("ix_status_created", "desc", new[] { ("status", false), ("createdAt", false) })
    };

    public QueryableAgainstOracleTests(IndexFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        _coll = "oracle_xq_" + Guid.NewGuid().ToString("N")[..8];
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, _coll);
        foreach (var (name, direction, fields) in Declared)
        {
            var outcome = await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, _coll,
                new Dictionary<string, object>
                {
                    ["name"] = name,
                    ["direction"] = direction,
                    ["fields"] = fields.Select(f => new Dictionary<string, object>
                    {
                        ["path"] = f.Path,
                        ["type"] = "string",
                        ["isArray"] = f.IsArray
                    }).ToArray()
                });
            outcome.IsSuccess.Should().BeTrue(outcome.Body);
        }
    }

    public async Task DisposeAsync()
    {
        try { await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, _coll); }
        catch { }
    }

    private IReadOnlyList<DeclaredIndex> OracleDeclarations()
        => Declared.Select(d => new DeclaredIndex(
                d.Name,
                d.Direction,
                d.Fields.Select(f => new DeclaredField(f.Path, f.IsArray)).ToList()))
            .ToList();

    [Fact]
    public async Task G3_EveryAdvertisedOperator_IsAnswerable_PerTheOracle()
    {
        var reply = await _fixture.Client.GetAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_queryable");
        reply.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());

        var declarations = OracleDeclarations();
        var checkedOperators = 0;

        foreach (var field in doc.RootElement.GetProperty("fields").EnumerateArray())
        {
            var path = field.GetProperty("path").GetString();
            if (path == "id") continue; // the id is a primary key, not an indexed field

            field.GetProperty("supportedOperators").EnumerateArray().Should().NotBeEmpty(
                $"'{path}' is indexed; _queryable must publish what it can answer (V7)");

            foreach (var opEl in field.GetProperty("supportedOperators").EnumerateArray())
            {
                var op = opEl.GetString();
                AnswerabilityOracle.Predict(declarations, new ShapeProbe(path, op))
                    .Should().Be(AnswerabilityVerdict.Answers,
                        $"_queryable advertises '{op}' on '{path}' — the oracle must agree it is answerable (G3)");
                checkedOperators++;
            }
        }

        checkedOperators.Should().BePositive("the cross-check must actually check advertised operators");
    }

    [Fact]
    public async Task G3_OperatorsTheOracleRefuses_AreNotAdvertised_OnArrays()
    {
        var reply = await _fixture.Client.GetAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_queryable");
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());

        var declarations = OracleDeclarations();
        var tags = doc.RootElement.GetProperty("fields").EnumerateArray()
            .First(f => f.GetProperty("path").GetString() == "tags");

        foreach (var opEl in tags.GetProperty("supportedOperators").EnumerateArray())
        {
            var op = opEl.GetString();
            AnswerabilityOracle.Predict(declarations, new ShapeProbe("tags", op))
                .Should().NotBe(AnswerabilityVerdict.RefusesUnsupportedOperator,
                    $"'{op}' on an array is refused by the decision record (D-C) and must not be advertised (V7 honesty)");
        }
    }

    [Fact]
    public async Task G3_IndexList_MatchesDeclarations_NamesAndDirections()
    {
        var reply = await _fixture.Client.GetAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_queryable");
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());

        var published = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var idx in doc.RootElement.GetProperty("indexes").EnumerateArray())
        {
            var name = idx.GetProperty("name").GetString();
            var dir = idx.TryGetProperty("direction", out var dEl) ? dEl.GetString() : "Ascending";
            published[name] = dir;
        }

        foreach (var (name, direction, _) in Declared)
        {
            published.Should().ContainKey(name, "a declared index must be published (V7)");
            var expectedDir = direction == "desc" ? "Descending" : "Ascending";
            published[name].Should().Be(expectedDir, $"'{name}' is declared {direction} — V33.1 direction is published");
        }
    }

    [Fact]
    public async Task G3_UnindexedField_IsRefused_ByEngine_AsOraclePredicts()
    {
        // The oracle says 'ghost' refuses index_required; the engine must agree.
        AnswerabilityOracle.Predict(OracleDeclarations(), new ShapeProbe("ghost", "eq"))
            .Should().Be(AnswerabilityVerdict.RefusesIndexRequired);

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_query",
            new StringContent("""{"where":{"field":"ghost","operator":"eq","value":"x"},"take":10}""",
                System.Text.Encoding.UTF8, "application/json"));

        reply.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be("index_required",
            "engine and oracle must agree on what is answerable (G3)");
    }
}
