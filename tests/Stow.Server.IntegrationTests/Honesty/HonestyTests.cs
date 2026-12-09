using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests.Honesty;

/// <summary>
/// Spec 011: one test per defect T1–T5, D1–D3, A1–A5 (R10.1). A typed value is exactly its type, a declaration is one
/// spelling or a refusal, and an answer holds only what the server knows.
/// </summary>
public sealed class HonestyTests
{
    private const string Db = "default";

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private sealed class Server(StowLocal stow, HttpClient client, string box) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public string Box { get; } = box;
        public string Docs => $"/v2/dbs/{Db}/boxes/{Box}/documents";
        public string Of(string op) => $"/v2/dbs/{Db}/boxes/{Box}/{op}";

        public Task<HttpResponseMessage> Index(string body) => Client.PostAsync(Of("indexes"), Json(body));

        public async Task Declare(string name, string path, string type, bool unique = false) =>
            (await Index($$"""{"name":"{{name}}","unique":{{(unique ? "true" : "false")}},"fields":[{"path":"{{path}}","type":"{{type}}"}]}"""))
                .StatusCode.Should().Be(HttpStatusCode.Created);

        public Task<HttpResponseMessage> Insert(string body) => Client.PostAsync(Docs, Json(body));

        public async Task<JsonElement> Post(string op, string body, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var reply = await Client.PostAsync(Of(op), Json(body));
            var text = await reply.Content.ReadAsStringAsync();
            reply.StatusCode.Should().Be(expected, text);
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await stow.DisposeAsync();
        }
    }

    private static async Task<Server> Start(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync(Db);
        await db.CreateBoxAsync(box);
        return new Server(stow, stow.CreateClient(), box);
    }

    private static async Task<JsonElement> Error(HttpResponseMessage reply, HttpStatusCode status)
    {
        var text = await reply.Content.ReadAsStringAsync();
        reply.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Where(string field, string op, string value) =>
        $$$"""{"where":{"field":"{{{field}}}","operator":"{{{op}}}","value":{{{value}}}}}""";

    // ---- T: values ----

    [Fact]
    public async Task T1_a_number_is_not_a_string()
    {
        await using var s = await Start("t1");
        await s.Declare("by_code", "code", "string");

        (await Error(await s.Insert("""{"code":5}"""), HttpStatusCode.BadRequest)).GetProperty("field").GetString().Should().Be("code");
        (await Error(await s.Insert("""{"code":true}"""), HttpStatusCode.BadRequest)).GetProperty("code").GetString().Should().Be("invalid_parameter");
        (await s.Insert("""{"code":"5"}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        await s.Post("_query", Where("code", "eq", "5"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task T2_a_timestamp_names_an_instant()
    {
        await using var s = await Start("t2");
        await s.Declare("by_at", "at", "timestamp");

        await Error(await s.Insert("""{"at":"2026-10-24T10:00:00"}"""), HttpStatusCode.BadRequest);
        await Error(await s.Insert("""{"at":"10/24/2026"}"""), HttpStatusCode.BadRequest);
        (await s.Insert("""{"at":"2026-10-24T10:00:00Z"}""")).StatusCode.Should().Be(HttpStatusCode.Created);

        (await s.Post("_query", Where("at", "eq", "\"2026-10-24T12:00:00+02:00\""))).GetProperty("items").GetArrayLength().Should().Be(1);
        await s.Post("_query", Where("at", "eq", "\"2026-10-24T10:00:00\""), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task T3_a_guid_is_one_value_in_every_spelling()
    {
        await using var s = await Start("t3");
        await s.Declare("by_ref", "ref", "guid", unique: true);
        var g = Guid.NewGuid();

        (await s.Insert($$"""{"ref":"{{g:D}}"}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await s.Post("_query", Where("ref", "eq", $"\"{g:N}\""))).GetProperty("items").GetArrayLength().Should().Be(1);
        (await s.Post("_query", Where("ref", "eq", $"\"{g.ToString("D").ToUpperInvariant()}\""))).GetProperty("items").GetArrayLength().Should().Be(1);
        await Error(await s.Insert($$"""{"ref":"{{g:N}}"}"""), HttpStatusCode.Conflict);
        await Error(await s.Insert("""{"ref":"not-a-guid"}"""), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task T4_an_id_in_a_query_is_the_id_in_any_spelling()
    {
        await using var s = await Start("t4");
        var id = TestIds.Of("4");
        (await s.Insert($$"""{"id":"{{id}}","n":1}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        var hyphenated = Guid.Parse(id).ToString("D");

        (await s.Post("_query", Where("id", "eq", $"\"{hyphenated}\""))).GetProperty("items").GetArrayLength().Should().Be(1);
        (await s.Post("_query", $$"""{"ids":["{{hyphenated}}"]}""")).GetProperty("items").GetArrayLength().Should().Be(1);
        await s.Post("_query", Where("id", "eq", "\"x\""), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task T5_a_field_is_named_by_its_exact_path()
    {
        await using var s = await Start("t5");
        await s.Declare("by_user", "userName", "string");

        var refused = await s.Post("_query", Where("UserName", "eq", "\"a\""), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("index_required");
        refused.GetProperty("remedy").GetString().Should().Contain("userName");

        await s.Declare("by_user_upper", "UserName", "string");
        (await s.Insert("""{"userName":"a","UserName":"b"}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await s.Post("_query", Where("UserName", "eq", "\"a\""))).GetProperty("items").GetArrayLength().Should().Be(0);
        (await s.Post("_query", Where("UserName", "eq", "\"b\""))).GetProperty("items").GetArrayLength().Should().Be(1);
    }

    // ---- D: declarations ----

    [Theory]
    [InlineData("""{"name":"i","kind":"Spatial","fields":[{"path":"a","type":"string"}]}""", "kind")]
    [InlineData("""{"name":"i","fields":[{"path":"a","type":"numeric"}]}""", "numeric")]
    [InlineData("""{"name":"i","fields":[{"path":"a","declaredType":"string"}]}""", "declaredType")]
    [InlineData("""{"name":"i","uniq":true,"fields":[{"path":"a","type":"string"}]}""", "uniq")]
    [InlineData("""{"name":"i","fields":["a"]}""", "fields")]
    [InlineData("""{"name":"i","path":"a","type":"string"}""", "path")]
    public async Task D_a_declaration_is_one_spelling_or_a_refusal(string body, string named)
    {
        await using var s = await Start("d" + Math.Abs(body.GetHashCode() % 10000));
        var refusal = await Error(await s.Index(body), HttpStatusCode.BadRequest);
        refusal.GetProperty("code").GetString().Should().Be("invalid_parameter");
        refusal.GetRawText().Should().Contain(named);
    }

    // ---- A: answers ----

    [Fact]
    public async Task A1_a_count_states_its_relation()
    {
        await using var s = await Start("a1");
        await s.Declare("by_k", "k", "string");
        (await s.Insert("""{"k":"x"}""")).StatusCode.Should().Be(HttpStatusCode.Created);

        var count = await s.Post("_count", Where("k", "eq", "\"x\""));
        count.GetProperty("count").GetInt64().Should().Be(1);
        count.GetProperty("relation").GetString().Should().Be("eq");
    }

    [Fact]
    public async Task A1_a_count_that_reaches_its_bound_says_gte_and_stops()
    {
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        var db = await stow.Engine.OpenDatabaseAsync(Db);
        await db.CreateBoxAsync("a1b");
        using var client = stow.CreateClient();
        (await client.PostAsync($"/v2/dbs/{Db}/boxes/a1b/indexes", Json("""{"name":"by_k","fields":[{"path":"k","type":"string"}]}""")))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        for (var i = 0; i < 25; i++)
        {
            (await client.PostAsync($"/v2/dbs/{Db}/boxes/a1b/documents", Json("""{"k":"x"}"""))).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var query = Stow.Server.Protocol.QueryParser.Parse("""{"where":{"field":"k","operator":"eq","value":"x"}}""", Stow.Engine.QueryParseMode.Count);
        (await db.CountAsync("a1b", query, bound: 10)).Should().Be(new Stow.Engine.CountResult(10, Exact: false));
        (await db.CountAsync("a1b", query, bound: 25)).Should().Be(new Stow.Engine.CountResult(25, Exact: true));

        var capabilities = JsonDocument.Parse(await client.GetStringAsync("/v2/_capabilities")).RootElement;
        capabilities.GetProperty("query").GetProperty("countBound").GetInt64().Should().Be(10_000);
        capabilities.GetProperty("query").GetProperty("shapeSample").GetInt32().Should().Be(1_000);
    }

    [Fact]
    public async Task Whoami_writes_roles_as_the_protocol_names_them()
    {
        // Found by the shop sample (spec 012): the client refuses a role it does not know, and the server wrote "Admin".
        await using var s = await Start("who");
        var me = JsonDocument.Parse(await s.Client.GetStringAsync("/v2/_whoami")).RootElement;
        me.GetProperty("grants").EnumerateObject().Select(g => g.Value.GetString()).Should().OnlyContain(r => r == "admin" || r == "owner" || r == "writer" || r == "reader");
    }

    [Fact]
    public async Task A2_explain_holds_only_the_plan()
    {
        await using var s = await Start("a2");
        await s.Declare("by_n", "n", "number");

        var plan = await s.Post("_explain", """{"where":{"field":"n","operator":"gte","value":3}}""");
        foreach (var invented in new[] { "index_id", "estimated_matches", "kind", "direction" })
        {
            plan.TryGetProperty(invented, out _).Should().BeFalse(invented);
        }

        plan.GetProperty("index").GetString().Should().Be("by_n");
        plan.GetProperty("keyRange").GetProperty("gte").GetDecimal().Should().Be(3);
    }

    [Fact]
    public async Task A3_shape_is_observed()
    {
        await using var s = await Start("a3");
        await s.Declare("by_status", "status", "string");
        (await s.Insert("""{"status":"a","note":"x","lines":[{"sku":"s1"}]}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await s.Insert("""{"status":"b","note":null}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await s.Insert("""{"status":"c"}""")).StatusCode.Should().Be(HttpStatusCode.Created);

        using var reply = await s.Client.GetAsync(s.Of("_shape"));
        var shape = JsonDocument.Parse(await reply.Content.ReadAsStringAsync()).RootElement;
        shape.GetProperty("sampleSize").GetInt32().Should().Be(3);
        var fields = shape.GetProperty("fields");
        fields.GetProperty("note").GetProperty("present").GetInt32().Should().Be(2);
        fields.GetProperty("note").GetProperty("types").GetProperty("null").GetInt32().Should().Be(1);
        fields.GetProperty("lines[].sku").GetProperty("present").GetInt32().Should().Be(1);
        fields.GetProperty("status").GetProperty("indexed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A4_an_insert_over_an_existing_id_says_it_exists()
    {
        await using var s = await Start("a4");
        var id = TestIds.Of("44");
        (await s.Insert($$"""{"id":"{{id}}"}""")).StatusCode.Should().Be(HttpStatusCode.Created);

        var refusal = await Error(await s.Insert($$"""{"id":"{{id}}"}"""), HttpStatusCode.Conflict);
        refusal.GetProperty("code").GetString().Should().Be("already_exists");
        refusal.GetProperty("message").GetString().Should().Contain(id);

        var batch = await s.Post("documents/_batch", $$"""{"insert":[{"id":"{{id}}"}]}""");
        batch.GetProperty("insert")[0].GetProperty("errorCode").GetString().Should().Be("already_exists");
    }

    [Fact]
    public async Task A4_a_duplicate_unique_value_has_its_own_code()
    {
        await using var s = await Start("a4u");
        await s.Declare("u_email", "email", "string", unique: true);
        (await s.Insert("""{"email":"a@x"}""")).StatusCode.Should().Be(HttpStatusCode.Created);

        var refusal = await Error(await s.Insert("""{"email":"a@x"}"""), HttpStatusCode.Conflict);
        refusal.GetProperty("code").GetString().Should().Be("duplicate_value");
        refusal.GetProperty("message").GetString().Should().Contain("u_email");
    }

    [Fact]
    public async Task A5_the_document_list_offers_next_only_when_more_follow()
    {
        await using var s = await Start("a5");
        for (var i = 0; i < 3; i++)
        {
            (await s.Insert("""{"n":1}""")).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var exact = JsonDocument.Parse(await s.Client.GetStringAsync($"{s.Docs}?take=3")).RootElement;
        exact.GetProperty("items").GetArrayLength().Should().Be(3);
        exact.TryGetProperty("next", out _).Should().BeFalse();
        exact.TryGetProperty("hasMore", out _).Should().BeFalse();

        var first = JsonDocument.Parse(await s.Client.GetStringAsync($"{s.Docs}?take=2")).RootElement;
        var next = first.GetProperty("next").GetString();
        var rest = JsonDocument.Parse(await s.Client.GetStringAsync($"{s.Docs}?take=2&after={next}")).RootElement;
        rest.GetProperty("items").GetArrayLength().Should().Be(1);
        rest.TryGetProperty("next", out _).Should().BeFalse();
    }
}
