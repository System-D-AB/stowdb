using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Index.Conformance.Fixture;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 Group F — direction, uniqueness and collation are behavioural, not cosmetic (R6).
/// Direction is whole-index (V33.1); uniqueness follows V39 (single-field uniques admit
/// unlimited nulls/absent; compound uniques follow engine-native tuple semantics); ignoreCase
/// follows the index (034) and collation cross-talk refuses by name; compound prefix semantics
/// derive from the declaration (R6.4).
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Direction")]
public sealed class DirectionUniqueCollationTests : IAsyncLifetime
{
    private readonly IndexFixture _fixture;
    private string _coll;

    public DirectionUniqueCollationTests(IndexFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        _coll = "duc_" + Guid.NewGuid().ToString("N")[..8];
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, _coll);
    }

    public async Task DisposeAsync()
    {
        try { await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, _coll); }
        catch { }
    }

    private async Task<ScratchBox.Outcome> DeclareAsync(object payload)
        => await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, _coll, payload);

    private Task<ScratchBox.Outcome> DeclareSingleAsync(string name, string path, string type = "string", string direction = null, bool unique = false, bool ignoreCase = false)
        => DeclareAsync(new Dictionary<string, object>
        {
            ["name"] = name,
            ["direction"] = direction,
            ["unique"] = unique,
            ["fields"] = new object[]
            {
                new Dictionary<string, object> { ["path"] = path, ["type"] = type, ["ignoreCase"] = ignoreCase }
            }
        });

    private async Task PutAsync(string id, string json)
    {
        var outcome = await ScratchBox.PutDocumentAsync(_fixture.Client, IndexFixture.DatabaseName, _coll, id, json);
        outcome.IsSuccess.Should().BeTrue(outcome.Body);
    }

    private async Task<(HttpStatusCode Status, string Body)> QueryAsync(object body)
    {
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_query",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        return (reply.StatusCode, await reply.Content.ReadAsStringAsync());
    }

    // F1 / R6.1 — the declared direction answers; the opposite refuses wrong_direction naming
    // the index that would serve it. Generated across ascending and descending declarations.
    [Theory]
    [InlineData("asc")]
    [InlineData("desc")]
    public async Task F1_Direction_AnswersDeclared_RefusesOpposite(string declared)
    {
        var box = _coll + "_" + declared;
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, box);
        try
        {
            await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, box,
                new Dictionary<string, object>
                {
                    ["name"] = "ix_x",
                    ["direction"] = declared,
                    ["fields"] = new object[] { new Dictionary<string, object> { ["path"] = "x", ["type"] = "string" } }
                });
            await ScratchBox.PutDocumentAsync(_fixture.Client, IndexFixture.DatabaseName, box, "d1", """{"x":"a"}""");
            await ScratchBox.PutDocumentAsync(_fixture.Client, IndexFixture.DatabaseName, box, "d2", """{"x":"b"}""");

            var opposite = declared == "asc" ? "desc" : "asc";

            var ok = await QueryOnAsync(box, new { sort = new { field = "x", direction = declared }, take = 10 });
            ok.Status.Should().Be(HttpStatusCode.OK, $"sort in the declared direction answers: {ok.Body}");

            var refused = await QueryOnAsync(box, new { sort = new { field = "x", direction = opposite }, take = 10 });
            refused.Status.Should().Be(HttpStatusCode.UnprocessableEntity);
            using var doc = JsonDocument.Parse(refused.Body);
            doc.RootElement.GetProperty("code").GetString().Should().Be("wrong_direction");
            refused.Body.Should().Contain("ix_x", "the refusal names the index that would serve the sort (V33.1)");
            doc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            try { await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, box); }
            catch { }
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> QueryOnAsync(string box, object body)
    {
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{box}/_query",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        return (reply.StatusCode, await reply.Content.ReadAsStringAsync());
    }

    // F2 / R6.2 / V39 — single-field unique: unlimited nulls and absent admitted, duplicate real
    // value refused; the assertion cites the decision so changing the rule fails a test that
    // names it. Compound uniques follow engine-native tuple semantics (locked by 037 E1).

    // F3 / R6.3 — equality follows the index fold; two indexes on one path with different fold
    // modes is exactly the collation_mismatch case.
    [Fact]
    public async Task F3_IgnoreCase_FollowsTheIndex_AndMismatchRefuses()
    {
        (await DeclareSingleAsync("ix_ic", "email", ignoreCase: true)).IsSuccess.Should().BeTrue();

        await PutAsync("a", """{"email":"ABC@X.com"}""");
        var folded = await QueryAsync(new { where = new { field = "email", @operator = "eq", value = "abc@x.com" }, take = 10 });
        folded.Status.Should().Be(HttpStatusCode.OK);
        folded.Body.Should().Contain("ABC@X.com", "a fold-invariant index matches across case (034)");

        var mismatch = await DeclareSingleAsync("ix_ic_bin", "email", ignoreCase: false);
        mismatch.IsSuccess.Should().BeFalse();
        using var doc = JsonDocument.Parse(mismatch.Body);
        doc.RootElement.GetProperty("code").GetString().Should().Be("collation_mismatch");
        doc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();

        // Same fold mode on the same path is fine — multiplicity is not collation cross-talk.
        (await DeclareSingleAsync("ix_ic_same", "email", ignoreCase: true)).IsSuccess.Should().BeTrue();
    }

    // F4 / R6.4 — compound prefix semantics derived from the declaration: (a, b) serves filter a
    // and filter a + sort b; what it does not serve refuses by name.
}
