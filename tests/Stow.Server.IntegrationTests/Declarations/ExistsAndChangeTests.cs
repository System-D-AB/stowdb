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
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Declarations;

/// <summary>
/// Spec 013 R8 (an existing database, stow_box or index answers already_exists, not conflict) and R6 (an index's
/// definition changes by declaring a new index and dropping the old: queries and writes are answered throughout, and a
/// query planned on an index dropped before it read is planned again, never failed).
/// </summary>
public sealed class ExistsAndChangeTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client)> Start(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient());
    }

    private static async Task<JsonElement> Body(HttpResponseMessage reply, HttpStatusCode expected)
    {
        var text = await reply.Content.ReadAsStringAsync();
        reply.StatusCode.Should().Be(expected, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<int> Count(HttpClient client, string box, string field, string value)
    {
        var reply = await client.PostAsync($"/v2/dbs/default/boxes/{box}/_query",
            Json($$"""{"where":{"field":"{{field}}","operator":"eq","value":"{{value}}"},"take":100}"""));
        return (await Body(reply, HttpStatusCode.OK)).GetProperty("items").GetArrayLength();
    }

    [Fact]
    public async Task Existing_names_answer_already_exists()
    {
        var (stow, client) = await Start("ex");
        await using var _ = stow;
        using var __ = client;

        (await Body(await client.PostAsync("/v2/dbs", Json("""{"name":"default"}""")), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("already_exists");
        (await Body(await client.PostAsync("/v2/dbs/default/boxes", Json("""{"name":"ex"}""")), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("already_exists");

        var index = """{"name":"ix_a","fields":[{"path":"a","type":"string"}]}""";
        await Body(await client.PostAsync("/v2/dbs/default/boxes/ex/indexes", Json(index)), HttpStatusCode.Created);
        (await Body(await client.PostAsync("/v2/dbs/default/boxes/ex/indexes", Json(index)), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("already_exists");
    }

    [Fact]
    public async Task Queries_and_writes_while_indexes_are_declared_and_dropped_are_all_answered()
    {
        var (stow, client) = await Start("sc");
        await using var _ = stow;
        using var __ = client;
        var indexes = "/v2/dbs/default/boxes/sc/indexes";
        await Body(await client.PostAsync(indexes, Json("""{"name":"ix_k","fields":[{"path":"k","type":"string"}]}""")), HttpStatusCode.Created);

        using var stop = new CancellationTokenSource();
        var failures = new List<string>();
        var load = Task.Run(async () =>
        {
            using var c = stow.CreateClient();
            var n = 0;
            while (!stop.IsCancellationRequested)
            {
                var w = await c.PostAsync("/v2/dbs/default/boxes/sc/documents", Json($$"""{"k":"v","n":{{n++}}}"""));
                var q = await c.PostAsync("/v2/dbs/default/boxes/sc/_query", Json("""{"where":{"field":"k","operator":"eq","value":"v"},"take":1}"""));
                if (!w.IsSuccessStatusCode) lock (failures) failures.Add("write " + (int)w.StatusCode);
                if (!q.IsSuccessStatusCode)
                {
                    var why = await q.Content.ReadAsStringAsync();
                    lock (failures) failures.Add("query " + (int)q.StatusCode + " " + why);
                }
            }
        });

        // Change the index five times: declare the new one beside the old, then drop the old.
        var current = "ix_k";
        for (var i = 1; i <= 5; i++)
        {
            var next = $"ix_k_v{i}";
            await Body(await client.PostAsync(indexes, Json($$"""{"name":"{{next}}","fields":[{"path":"k","type":"string"}]}""")), HttpStatusCode.Created);
            (await client.DeleteAsync($"{indexes}/{current}")).IsSuccessStatusCode.Should().BeTrue();
            current = next;
        }

        stop.Cancel();
        await load;
        failures.Should().BeEmpty();
    }
}
