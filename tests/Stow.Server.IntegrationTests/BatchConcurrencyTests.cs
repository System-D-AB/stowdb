using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 045 — `_batch` behaviour over the wire.
///
/// <para>The mechanism itself (that a batch shares gate transactions rather than taking one per
/// document) is asserted in <c>Spec045BatchTests</c>, which sits in the storage suite because it
/// needs the <c>WriteGateMetrics</c> seam. What belongs here is what a client can observe: a
/// maximal batch does not self-inflict a 503, concurrent batches do not starve each other, and a
/// batch carrying two writes for one id is refused by name with nothing applied.</para>
/// </summary>
public sealed class BatchConcurrencyTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client, string BatchUrl)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents/_batch");
    }

    /// <summary>Test key <paramref name="n"/> as a UUIDv7 id (spec 010; see <see cref="TestIds"/>).</summary>
    private static string Id(int n) => TestIds.Of(n.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Replaces each <c>#n</c> in a payload with the quoted id of key n.</summary>
    private static string Ids(string template) =>
        System.Text.RegularExpressions.Regex.Replace(template, @"#(\d+)", m => $"\"{Id(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))}\"");

    private static string SaveBatch(IEnumerable<int> ids) =>
        "{\"save\":[" + string.Join(",", ids.Select(i => $"{{\"id\":\"{Id(i)}\",\"n\":{i}}}")) + "]}";

    /// <summary>R2.1 / C1 — a maximal batch must not 503 on an idle server.</summary>
    [Fact]
    public async Task Maximal_batch_does_not_exhaust_the_write_queue()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_maximal");
        await using var _ = stow;
        using var __ = client;

        // The endpoint cap and the gate's queue capacity are both 1 000. Enqueuing all of them at
        // once would leave zero headroom; the windowing is what stops this being a self-inflicted 503.
        var response = await client.PostAsync(batchUrl, Json(SaveBatch(Enumerable.Range(1, 1000))));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var saved = doc.RootElement.GetProperty("save").EnumerateArray().ToList();
        saved.Should().HaveCount(1000);
        saved.Should().OnlyContain(r => r.GetProperty("success").GetBoolean(),
            "no operation should fail on an idle server");
    }

    /// <summary>R2.3 / C3 — two large concurrent batches both complete; neither starves.</summary>
    [Fact]
    public async Task Concurrent_batches_both_complete()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_concurrent");
        await using var _ = stow;
        using var __ = client;

        var first = client.PostAsync(batchUrl, Json(SaveBatch(Enumerable.Range(1, 500))));
        var second = client.PostAsync(batchUrl, Json(SaveBatch(Enumerable.Range(501, 500))));

        var responses = await Task.WhenAll(first, second);

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
    }

    // ---- R4: duplicate write ids refused by name, nothing applied -------------------------------

    [Theory]
    [InlineData("{\"save\":[{\"id\":#1,\"n\":1},{\"id\":#1,\"n\":2}]}", "save twice")]
    [InlineData("{\"delete\":[#1,#1]}", "delete twice")]
    [InlineData("{\"save\":[{\"id\":#1,\"n\":1}],\"delete\":[#1]}", "save and delete")]
    public async Task Duplicate_write_ids_are_refused_by_name(string payload, string why)
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_dup_" + why.Replace(' ', '_'));
        await using var _ = stow;
        using var __ = client;

        var response = await client.PostAsync(batchUrl, Json(Ids(payload)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, why);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("code").GetString().Should().Be("duplicate_operation");
        doc.RootElement.GetProperty("message").GetString().Should().Contain(Id(1),
            "the refusal must name the offending id, not just report that one exists");
    }

    /// <summary>
    /// A refusal that half-applied the batch would be worse than the defect it replaces.
    /// </summary>
    [Fact]
    public async Task Duplicate_refusal_writes_nothing()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_dup_atomic");
        await using var _ = stow;
        using var __ = client;

        var response = await client.PostAsync(batchUrl,
            Json(Ids("{\"save\":[{\"id\":#7,\"n\":1},{\"id\":#8,\"n\":2},{\"id\":#7,\"n\":3}]}")));
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Id 8 is not a duplicate, but it shares the refused batch and must not have been written.
        var probe = await client.GetAsync($"/v2/dbs/default/boxes/batch_dup_atomic/documents/{Id(8)}");
        probe.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the batch was refused before anything was enqueued");
    }

    /// <summary>The same id read twice is order-independent and must not be refused.</summary>
    [Fact]
    public async Task Duplicate_get_ids_are_allowed()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_dup_get");
        await using var _ = stow;
        using var __ = client;

        await client.PostAsync(batchUrl, Json(Ids("{\"save\":[{\"id\":#5,\"n\":1}]}")));

        var response = await client.PostAsync(batchUrl, Json(Ids("{\"get\":[#5,#5]}")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("get").EnumerateArray().Should().HaveCount(2);
    }
}
