using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Validates: v2-006 Group E — R6.1–R6.18, E1–E17 (Query and discovery endpoints).
/// </summary>
public sealed class QueryEndpointTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client)> SetupWithDataAsync()
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync("users");
        var client = stow.CreateClient();

        // Insert sample documents
        var batchPayload = """
        {
            "save": [
                { "name": "Alice", "status": "active", "age": 30 },
                { "name": "Bob", "status": "pending", "age": 25 },
                { "name": "Charlie", "status": "active", "age": 35 }
            ]
        }
        """;
        await client.PostAsync("/v2/dbs/default/boxes/users/documents/_batch", Json(batchPayload));

        // Declare index on status
        var idxPayload = """
        {
            "name": "idx_status",
            "kind": "Equality",
            "fields": [{ "path": "status", "type": "string" }]
        }
        """;
        await client.PostAsync("/v2/dbs/default/boxes/users/indexes", Json(idxPayload));

        return (stow, client);
    }

    [Fact]
    public async Task Query_by_indexed_field_returns_matching_documents()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        var query = """
        {
            "where": { "status": "active" },
            "take": 10
        }
        """;

        using var response = await client.PostAsync("/v2/dbs/default/boxes/users/_query", Json(query));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(2);

        var names = items.EnumerateArray().Select(i => i.GetProperty("document").GetProperty("name").GetString()).ToList();
        names.Should().Contain("Alice").And.Contain("Charlie");
    }

    [Fact]
    public async Task Query_unindexed_field_is_refused_with_422_and_remedy()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        var query = """
        {
            "where": { "age": 30 },
            "take": 10
        }
        """;

        using var response = await client.PostAsync("/v2/dbs/default/boxes/users/_query", Json(query));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("index_required");
        body.Should().Contain("remedy");
    }

    [Fact]
    public async Task Count_query_returns_accurate_count()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        var query = """
        {
            "where": { "status": "active" }
        }
        """;

        using var response = await client.PostAsync("/v2/dbs/default/boxes/users/_count", Json(query));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("count").GetInt64().Should().Be(2);
    }

    [Fact]
    public async Task Queryable_endpoint_returns_catalog_queryability()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        using var response = await client.GetAsync("/v2/dbs/default/boxes/users/_queryable");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("box").GetString().Should().Be("users");
        doc.RootElement.TryGetProperty("indexes", out var idxArr).Should().BeTrue();
        idxArr.GetArrayLength().Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Shape_endpoint_reports_what_the_documents_hold()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        using var response = await client.GetAsync("/v2/dbs/default/boxes/users/_shape");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("box").GetString().Should().Be("users");
        doc.RootElement.TryGetProperty("fields", out var fields).Should().BeTrue();
        // Spec 011 R6: observed from the three documents, not a constant.
        doc.RootElement.GetProperty("sampleSize").GetInt32().Should().Be(3);
        fields.TryGetProperty("status", out var statusField).Should().BeTrue();
        statusField.GetProperty("present").GetInt32().Should().Be(3);
        statusField.GetProperty("types").GetProperty("string").GetInt32().Should().Be(3);
        statusField.GetProperty("indexed").GetBoolean().Should().BeTrue();
        fields.GetProperty("age").GetProperty("types").GetProperty("number").GetInt32().Should().Be(3);
        fields.GetProperty("age").TryGetProperty("indexed", out var unindexed).Should().BeFalse();
    }

    [Fact]
    public async Task Explain_endpoint_returns_deterministic_plan()
    {
        var (stow, client) = await SetupWithDataAsync();
        await using var _ = stow;
        using var __ = client;

        var query = """
        {
            "where": { "status": "active" },
            "take": 10
        }
        """;

        using var response = await client.PostAsync("/v2/dbs/default/boxes/users/_explain", Json(query));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        // Spec 011 R5: the plan, and nothing invented.
        root.GetProperty("index").GetString().Should().Be("idx_status");
        root.GetProperty("covered").GetBoolean().Should().BeFalse();
        root.GetProperty("keyRange").GetProperty("eq")[0].GetString().Should().Be("active");
        foreach (var invented in new[] { "index_id", "kind", "direction", "estimated_matches" })
        {
            root.TryGetProperty(invented, out var present).Should().BeFalse(invented);
        }
    }

    // Query_pagination_drift_is_detected_and_reported removed by V37 (2026-08-17):
    // drift reported movement past a page's asOf, and there is no asOf. Ids are unique
    // and immutable, so a resumed page cannot skip or repeat - see PagingTokenTests.
}
