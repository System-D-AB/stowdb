using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Execution conformance for every published query shape.**
///
/// <para><b>Why this exists.</b> A shape can be published and still fail over the wire: <c>in</c>,
/// <c>prefix</c> and <c>exists</c> once returned <b>HTTP 200 with zero rows</b>, and <c>all</c>/<c>any</c>
/// were refused by the planner as unindexed field names. These tests go through <c>QueryPlanner</c>
/// and the wire.</para>
///
/// <para><b>Returning 200-and-empty is worse than failing.</b> A caller cannot distinguish "no
/// documents match" from "this shape is not implemented". The numeric-slot defect at least
/// announced itself with a 500; these do not.</para>
///
/// <para>Each shape is a separate <c>[Theory]</c> case with an <b>exact expected row count</b>
/// against deliberately seeded data, so a regression names the shape rather than failing one
/// opaque assertion.</para>
/// </summary>
public sealed class QueryExecutionConformanceTests : IAsyncLifetime
{
    private StowLocal _server = null!;
    private HttpClient _client = null!;

    private const string Coll = "conf";
    private static string Url => $"/v2/dbs/default/boxes/{Coll}";
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

    // Seeded corpus — every expected count below is derived from exactly these six documents.
    //
    //  # | status   | total | createdAt  | active | tags          | note
    //  1 | paid     |   100 | 2026-08-01 | true   | [a, x1]       | present
    //  2 | paid     |   200 | 2026-08-02 | true   | [a, x2]       | explicit null
    //  3 | paid     |   300 | 2026-08-03 | false  | [a, x3]       | absent
    //  4 | shipped  |   400 | 2026-08-04 | true   | [b, x4]       | present
    //  5 | shipped  |   500 | 2026-08-05 | false  | [b, x5]       | absent
    //  6 | refunded |   600 | 2026-08-06 | true   | [c, x6]       | present
    private static readonly string[] Docs =
    [
        """{"status":"paid","total":100,"createdAt":"2026-08-01","active":true,"tags":["a","x1"],"note":"n1"}""",
        """{"status":"paid","total":200,"createdAt":"2026-08-02","active":true,"tags":["a","x2"],"note":null}""",
        """{"status":"paid","total":300,"createdAt":"2026-08-03","active":false,"tags":["a","x3"]}""",
        """{"status":"shipped","total":400,"createdAt":"2026-08-04","active":true,"tags":["b","x4"],"note":"n4"}""",
        """{"status":"shipped","total":500,"createdAt":"2026-08-05","active":false,"tags":["b","x5"]}""",
        """{"status":"refunded","total":600,"createdAt":"2026-08-06","active":true,"tags":["c","x6"],"note":"n6"}""",
    ];

    public async Task InitializeAsync()
    {
        _server = await StowLocal.StartAsync();
        _client = _server.CreateClient();

        (await _client.PostAsync("/v2/dbs/default/boxes",
            J($$"""{"name":"{{Coll}}"}"""))).StatusCode.Should().Be(HttpStatusCode.Created);

        foreach (var (name, spec) in new (string, string)[]
        {
            ("status",    """{"path":"status","type":"string"}"""),
            ("total",     """{"path":"total","type":"number"}"""),
            ("createdAt", """{"path":"createdAt","type":"string"}"""),
            ("active",    """{"path":"active","type":"boolean"}"""),
            ("note",      """{"path":"note","type":"string"}"""),
            ("tags",      """{"path":"tags","type":"string","isArray":true}"""),
        })
        {
            var r = await _client.PostAsync($"{Url}/indexes",
                J($$"""{"name":"ix_{{name}}","fields":[{{spec}}]}"""));
            r.StatusCode.Should().Be(HttpStatusCode.Created, $"index on '{name}' must be declarable");
        }

        // Covering compound for filter+sort. Before the sort-array fix this shape passed with no
        // compound at all, because the sort was silently dropped and it answered as filter-only.
        (await _client.PostAsync($"{Url}/indexes",
            J("""{"name":"ix_status_total_desc","direction":"desc","fields":[{"path":"status","type":"string"},{"path":"total","type":"number"}]}""")))
            .StatusCode.Should().Be(HttpStatusCode.Created, "filter+sort needs a covering compound (V32)");

        foreach (var doc in Docs)
        {
            (await _client.PostAsync($"{Url}/documents", J(doc)))
                .StatusCode.Should().Be(HttpStatusCode.Created, "seed documents must all land");
        }
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_server is not null) await _server.DisposeAsync();
    }

    public static IEnumerable<object[]> Shapes() =>
    [
        // shape id                query body                                                                     expected
        ["eq_string",             """{"where":{"status":"paid"},"take":20}""",                                     3],
        ["eq_numeric",            """{"where":{"total":300},"take":20}""",                                         1],
        ["eq_boolean",            """{"where":{"active":true},"take":20}""",                                       4],
        ["in_string",             """{"where":{"status":{"in":["paid","shipped"]}},"take":20}""",                  5],
        ["in_numeric",            """{"where":{"total":{"in":[100,600]}},"take":20}""",                            2],
        ["range_gt",              """{"where":{"total":{"gt":300}},"take":20}""",                                  3],
        ["range_gte_lte",         """{"where":{"total":{"gte":200,"lte":400}},"take":20}""",                       3],
        ["range_timestamp",       """{"where":{"createdAt":{"gte":"2026-08-04"}},"take":20}""",                    3],
        ["prefix",                """{"where":{"status":{"prefix":"pa"}},"take":20}""",                            3],
        ["exists_true",           """{"where":{"note":{"exists":true}},"take":20}""",                              4],
        ["exists_false",          """{"where":{"note":{"exists":false}},"take":20}""",                             2],
        ["contains_array",        """{"where":{"tags":{"contains":"a"}},"take":20}""",                             3],
        ["contains_array_unique", """{"where":{"tags":{"contains":"x4"}},"take":20}""",                            1],
        ["sort_desc_take",        """{"where":{"status":"paid"},"sort":[{"total":"desc"}],"take":2}""",            2],
        ["take_limits",           """{"where":{"status":"paid"},"take":1}""",                                      1],
        ["and_all",               """{"where":{"all":[{"status":"paid"},{"total":300}]},"take":20}""",             1],
        ["or_any",                """{"where":{"any":[{"total":100},{"total":600}]},"take":20}""",                 2],
        // Long-form spelling - what the Explorer builder posts. It reaches a different branch of
        // the planner than the short form above, so it is verified to agree with it.
        ["exists_true_longform",  """{"where":{"field":"note","operator":"exists","value":true},"take":20}""",     4],
        ["exists_false_longform", """{"where":{"field":"note","operator":"exists","value":false},"take":20}""",    2],
        ["exists_default_true",   """{"where":{"field":"note","operator":"exists"},"take":20}""",                  4],
    ];

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Published_shape_executes_and_returns_the_expected_rows(
        string shapeId, string query, int expected)
    {
        var response = await _client.PostAsync($"{Url}/_query", J(query));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            $"shape '{shapeId}' is published, so it must execute. Server said: {body}");

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("items").GetArrayLength().Should().Be(expected,
            $"shape '{shapeId}' must return the rows it matches. Returning 200 with the wrong count " +
            "is worse than an error: the caller cannot tell 'no matches' from 'not implemented'.");
    }

    /// <summary>
    /// An array field has no slot column - its elements live in the <c>_a</c> side table - so the
    /// slot-based exists plan read a column that is always NULL and called every document "absent".
    /// <c>tags exists true</c> returned nothing on a stow_box where every document has tags.
    /// </summary>
    [Fact]
    public async Task Exists_on_an_array_field_sees_the_element_rows()
    {
        var present = await _client.PostAsync($"{Url}/_query",
            J("""{"where":{"field":"tags","operator":"exists","value":true},"take":20}"""));
        present.StatusCode.Should().Be(HttpStatusCode.OK);
        using var withTags = JsonDocument.Parse(await present.Content.ReadAsStringAsync());
        var have = withTags.RootElement.GetProperty("items").GetArrayLength();
        have.Should().BeGreaterThan(0, "documents with array elements are present, not absent");

        var absent = await _client.PostAsync($"{Url}/_query",
            J("""{"where":{"field":"tags","operator":"exists","value":false},"take":20}"""));
        absent.StatusCode.Should().Be(HttpStatusCode.OK);
        using var without = JsonDocument.Parse(await absent.Content.ReadAsStringAsync());

        // Three-state (V24): present and absent partition the stow_box, they do not overlap.
        static IEnumerable<string> Ids(JsonElement root) =>
            root.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!);

        var haveIds = Ids(withTags.RootElement).ToHashSet();
        foreach (var id in Ids(without.RootElement))
        {
            haveIds.Should().NotContain(id,
                "a document cannot be both present and absent for the same field");
        }
    }

    /// <summary>
    /// Ordered comparisons were routed to the array-contains plan, which ignores the operator, so
    /// <c>tags lt "apparel"</c> returned exactly the rows <c>tags eq "apparel"</c> returns. Refusing
    /// is the honest answer until per-element ranges are specified and measured.
    /// </summary>
    [Theory]
    [InlineData("lt")]
    [InlineData("gt")]
    [InlineData("gte")]
    [InlineData("prefix")]
    public async Task Ordered_operators_on_an_array_field_refuse_rather_than_answer_as_equality(string op)
    {
        var response = await _client.PostAsync($"{Url}/_query",
            J($$"""{"where":{"field":"tags","operator":"{{op}}","value":"a"},"take":20}"""));

        ((int)response.StatusCode).Should().Be(400);
        (await response.Content.ReadAsStringAsync()).Should().Contain("contains",
            "the refusal must point at the operator that does work on an array");
    }

    /// <summary>
    /// <c>exists</c> is a yes/no question (V24), so a non-boolean value is a mistake in the query.
    /// It used to be coerced to <c>false</c>, which ran the "field is absent" plan and answered
    /// <c>exists:"pending"</c> with an empty 200 on a stow_box where every document has the
    /// field. A wrong answer that looks like an empty result is the worst failure this design has:
    /// the caller has no way to tell it from "nothing matched".
    /// </summary>
    [Theory]
    [InlineData("""{"where":{"field":"status","operator":"exists","value":"pending"},"take":20}""")]
    [InlineData("""{"where":{"field":"status","operator":"exists","value":0},"take":20}""")]
    [InlineData("""{"where":{"status":{"exists":"yes"}},"take":20}""")]
    public async Task Exists_with_a_non_boolean_value_refuses_instead_of_answering_empty(string query)
    {
        var response = await _client.PostAsync($"{Url}/_query", J(query));
        var body = await response.Content.ReadAsStringAsync();

        ((int)response.StatusCode).Should().Be(400,
            $"a non-boolean exists value must be refused, not silently read as false. Server said: {body}");

        body.Should().Contain("exists");
        body.Should().Contain("true", "the refusal must show the caller the shape that works");
    }

    /// <summary>
    /// The counterpart to the above: a shape that cannot be answered must **refuse by name**, and
    /// the refusal must say which index would fix it. Silence is the failure mode this design
    /// exists to avoid.
    /// </summary>
    [Fact]
    public async Task Unindexed_field_refuses_by_name_with_a_remedy()
    {
        var response = await _client.PostAsync($"{Url}/_query",
            J("""{"where":{"undeclared":"x"},"take":20}"""));

        ((int)response.StatusCode).Should().Be(422);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("index", "the refusal must name the remedy, not just decline");
    }
}
