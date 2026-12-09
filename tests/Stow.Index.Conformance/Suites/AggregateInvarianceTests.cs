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
/// Spec 230 H2. The answer to an aggregate is the definition's (algebra.md § 7), so it cannot depend on which index
/// serves it: single ascending, single descending, leading a compound, second in a compound behind an equality that
/// every document satisfies, and unique. Each configuration is its own stow_box with the same documents.
/// </summary>
[Collection("IndexConformance")]
public sealed class AggregateInvarianceTests
{
    private static int _sequence;

    private static readonly string[] Documents =
    [
        """{"grp":"g","score":3,"label":"b"}""",
        """{"grp":"g","score":1,"label":"a"}""",
        """{"grp":"g","score":1.0,"label":"c"}""",
        """{"grp":"g","score":null,"label":"d"}""",
        """{"grp":"g","label":"e"}""",
        """{"grp":"g","score":-2,"label":"f"}""",
        """{"grp":"g","score":3,"label":"h"}""",
        """{"grp":"g","score":7.5,"label":"i"}""",
    ];

    private readonly IndexFixture _fixture;

    public AggregateInvarianceTests(IndexFixture fixture) => _fixture = fixture;

    private static readonly (string Name, Func<string, object> Index, string Where)[] Configurations =
    [
        ("single ascending", _ => new { name = "ix", fields = new[] { new IndexField("score", "number") } }, null),
        ("single descending", _ => new { name = "ix", direction = "descending", fields = new[] { new IndexField("score", "number") } }, null),
        ("leading a compound", _ => new { name = "ix", fields = new[] { new IndexField("score", "number"), new IndexField("label", "string") } }, null),
        ("second behind an equality", _ => new { name = "ix", fields = new[] { new IndexField("grp", "string"), new IndexField("score", "number") } }, "\"where\":{\"grp\":\"g\"},"),
    ];

    [Theory]
    [InlineData("groupBy", "null:2 -2:1 1:2 3:2 7.5:1")]
    [InlineData("distinct", "null -2 1 3 7.5")]
    [InlineData("min", "-2")]
    [InlineData("max", "7.5")]
    public async Task The_same_aggregate_gives_the_same_answer_under_every_serving_index(string operation, string expected)
    {
        foreach (var (name, index, where) in Configurations)
        {
            var box = await SeedAsync(index(name));
            var answer = await AggregateAsync(box, "{" + where + $"\"{operation}\":\"score\"}}");
            answer.Should().Be(expected, $"{operation} under '{name}' must be § 7's answer");
        }
    }

    [Theory]
    [InlineData("groupBy", "\"a\":1 \"b\":1 \"c\":1 \"d\":1 \"e\":1 \"f\":1 \"h\":1 \"i\":1")]
    [InlineData("min", "\"a\"")]
    [InlineData("max", "\"i\"")]
    public async Task A_unique_index_answers_like_any_other(string operation, string expected)
    {
        var box = await SeedAsync(new { name = "ix", unique = true, fields = new[] { new IndexField("label", "string") } });
        (await AggregateAsync(box, $"{{\"{operation}\":\"label\"}}")).Should().Be(expected);
    }

    private async Task<string> SeedAsync(object index)
    {
        var box = "agg" + Interlocked.Increment(ref _sequence);
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, box);
        var declared = await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, box, index);
        declared.IsSuccess.Should().BeTrue(declared.Body);
        foreach (var document in Documents)
        {
            var reply = await _fixture.Client.PostAsync(
                $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{box}/documents",
                new StringContent(document, Encoding.UTF8, "application/json"));
            reply.IsSuccessStatusCode.Should().BeTrue(await reply.Content.ReadAsStringAsync());
        }

        return box;
    }

    private async Task<string> AggregateAsync(string box, string body)
    {
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{box}/_aggregate",
            new StringContent(body, Encoding.UTF8, "application/json"));
        var text = await reply.Content.ReadAsStringAsync();
        reply.StatusCode.Should().Be(HttpStatusCode.OK, $"{body}: {text}");
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        return root.GetProperty("aggregate").GetString() switch
        {
            "groupBy" => string.Join(" ", root.GetProperty("groups").EnumerateArray().Select(g => Key(g.GetProperty("key")) + ":" + g.GetProperty("count").GetInt64())),
            "distinct" => string.Join(" ", root.GetProperty("values").EnumerateArray().Select(Key)),
            _ => Key(root.GetProperty("value")),
        };
    }

    private static string Key(JsonElement key) => key.ValueKind == JsonValueKind.String ? "\"" + key.GetString() + "\"" : key.GetRawText();
}
