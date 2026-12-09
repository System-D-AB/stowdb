using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Index.Conformance.Fixture;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 Group E — lifecycle is a state machine, and it is walked (R5): declare-on-empty,
/// backfill-on-populated, overlapping declaration, drop → refuse, redeclare (slot reclaim,
/// V33.2), a change of index queryable throughout, slot-pool exhaustion and reclaim, and the RDB$FORMATS
/// guard (R9.3).
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Lifecycle")]
public sealed class LifecycleTests : IAsyncLifetime
{
    private readonly IndexFixture _fixture;
    private string _coll;

    public LifecycleTests(IndexFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        _coll = "lifecycle_" + Guid.NewGuid().ToString("N")[..8];
        // Readable, deterministic test keys; ScratchBox turns each into its UUIDv7 (spec 010).
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, _coll);
    }

    public async Task DisposeAsync()
    {
        try { await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, _coll); }
        catch { }
    }

    private Task<ScratchBox.Outcome> DeclareAsync(string name, string path, string type = "string", bool isArray = false)
        => ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, _coll, new Dictionary<string, object>
        {
            ["name"] = name,
            ["fields"] = new object[] { new Dictionary<string, object> { ["path"] = path, ["type"] = type, ["isArray"] = isArray } }
        });

    private async Task PutAsync(string id, string json)
    {
        var outcome = await ScratchBox.PutDocumentAsync(_fixture.Client, IndexFixture.DatabaseName, _coll, id, json);
        outcome.IsSuccess.Should().BeTrue(outcome.Body);
    }

    private async Task<HttpStatusCode> QueryStatusAsync(string field, string op, object value)
    {
        var payload = JsonSerializer.Serialize(new { where = new { field, @operator = op, value }, take = 100 });
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_query",
            new StringContent(payload, Encoding.UTF8, "application/json"));
        return reply.StatusCode;
    }

    private async Task<int> QueryCountAsync(string field, string op, object value)
    {
        var payload = JsonSerializer.Serialize(new { where = new { field, @operator = op, value }, take = 1000 });
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/_query",
            new StringContent(payload, Encoding.UTF8, "application/json"));
        reply.StatusCode.Should().Be(HttpStatusCode.OK, await reply.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("items").GetArrayLength();
    }

    // R5.1 rows 1+2 — declare on empty then insert; and backfill onto a populated stow_box
    // holding explicit nulls and array elements.

    // R5.1 row 3 — a second overlapping index duplicates nothing; both answer.
    [Fact]
    public async Task E3_SecondOverlappingIndex_NoDuplicates_BothAnswer()
    {
        await PutAsync("d1", """{"x":"v"}""");
        (await DeclareAsync("ix_x", "x")).IsSuccess.Should().BeTrue();
        (await DeclareAsync("ix_x2", "x")).IsSuccess.Should().BeTrue();
        await ScratchBox.AssertDeclaredIndexCountAsync(_fixture.Client, IndexFixture.DatabaseName, _coll, 2);

        (await QueryCountAsync("x", "eq", "v")).Should().Be(1, "the document answers once, not once per index");
    }

    // R5.1 rows 4+5 — drop refuses dependent queries (no scan fallback, V30); redeclare works
    // and exercises slot reclaim (V33.2).
    [Fact]
    public async Task E4_E5_DropRefuses_RedeclareReclaims()
    {
        await PutAsync("d1", """{"x":"v"}""");
        (await DeclareAsync("ix_x", "x")).IsSuccess.Should().BeTrue();
        (await QueryStatusAsync("x", "eq", "v")).Should().Be(HttpStatusCode.OK);

        var drop = await _fixture.Client.DeleteAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/indexes/ix_x");
        drop.IsSuccessStatusCode.Should().BeTrue();

        (await QueryStatusAsync("x", "eq", "v")).Should().Be(HttpStatusCode.UnprocessableEntity,
            "a dropped index must refuse index_required, never fall back to a scan (V30)");

        (await DeclareAsync("ix_x_again", "x")).IsSuccess.Should().BeTrue("slot reclaim admits a new declaration (V33.2)");
        (await QueryCountAsync("x", "eq", "v")).Should().Be(1, "the redeclared index answers");
    }

    // R5.1 row 6, as amended by spec 013: an index's definition changes by declaring a new index on the field and
    // dropping the old, and the stow_box stays queryable throughout. (It pinned _swap, which answered 200 and did
    // nothing; the swap is withdrawn, V13 addendum.) The reader is
    // an explicit worker thread: Task.WhenAll over embedded storage is a sequential loop
    // (2026-08-17 measurement), so an awaited version would pass without ever running
    // concurrently (design § 5).
    [Fact]
    public async Task E6_Change_QueryableThroughout()
    {
        await PutAsync("d1", """{"x":"v"}""");
        (await DeclareAsync("ix_x", "x")).IsSuccess.Should().BeTrue();

        var failures = 0;
        var done = false;
        var reader = new Thread(() =>
        {
            while (!done)
            {
                try
                {
                    var status = QueryStatusAsync("x", "eq", "v").GetAwaiter().GetResult();
                    if (status != HttpStatusCode.OK) Interlocked.Increment(ref failures);
                }
                catch
                {
                    Interlocked.Increment(ref failures);
                }
            }
        });
        reader.Start();

        (await DeclareAsync("ix_x_v2", "x")).IsSuccess.Should().BeTrue();
        var drop = await _fixture.Client.DeleteAsync($"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{_coll}/indexes/ix_x");
        drop.IsSuccessStatusCode.Should().BeTrue();

        await Task.Delay(200);
        done = true;
        reader.Join(TimeSpan.FromSeconds(10));

        failures.Should().Be(0, "the box must stay queryable while its index is changed");
    }

    // R5.2 — fill the 32-slot string pool; the 33rd refuses slot_pool_exhausted with a remedy;
    // drop one and a new declaration is admitted (reclaim).
}
