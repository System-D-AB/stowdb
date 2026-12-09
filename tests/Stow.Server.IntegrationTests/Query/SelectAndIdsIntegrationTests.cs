using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Client;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests.Query;

public sealed class SelectAndIdsIntegrationTests
{
    private sealed record Customer(string Id, string Name, int Age, string Status);

    [Fact]
    public async Task Query_With_Select_Projects_Only_Requested_Fields()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. Create stow_box with index on name
        var createBox = await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"customers"}""", Encoding.UTF8, "application/json"));
        createBox.StatusCode.Should().Be(HttpStatusCode.Created);

        var createIdx = await client.PostAsync("/v2/dbs/default/boxes/customers/indexes",
            new StringContent("""{"name":"idx_name","kind": "equality","fields":[{"path":"name","type": "string"}]}""", Encoding.UTF8, "application/json"));
        createIdx.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Insert document
        var insertDoc = await client.PostAsync("/v2/dbs/default/boxes/customers/documents",
            new StringContent($$"""{"id":"{{TestIds.Of("c1")}}","name":"Alice","age":30,"status":"active","extra":"ignored"}""", Encoding.UTF8, "application/json"));
        insertDoc.StatusCode.Should().Be(HttpStatusCode.Created);

        // 3. Query with select: ["name", "age"]
        var queryBody = """
        {
            "where": { "field": "name", "operator": "eq", "value": "Alice" },
            "select": ["name", "age"]
        }
        """;
        var queryResp = await client.PostAsync("/v2/dbs/default/boxes/customers/_query",
            new StringContent(queryBody, Encoding.UTF8, "application/json"));
        queryResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await queryResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(1);

        var item = items[0];
        TestIds.KeyOf(item.GetProperty("id").GetString()!).Should().Be("c1");
        item.GetProperty("revision").GetInt64().Should().BeGreaterThan(0);

        var itemDoc = item.GetProperty("document");
        itemDoc.GetProperty("name").GetString().Should().Be("Alice");
        itemDoc.GetProperty("age").GetInt32().Should().Be(30);
        itemDoc.TryGetProperty("status", out _).Should().BeFalse();
        itemDoc.TryGetProperty("extra", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Query_With_Ids_Resolves_Point_Lookups_And_Honours_Select()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. Create stow_box
        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"items"}""", Encoding.UTF8, "application/json"));

        // 2. Insert 2 documents
        await client.PostAsync("/v2/dbs/default/boxes/items/documents",
            new StringContent($$"""{"id":"{{TestIds.Of("item1")}}","name":"Gadget","price":99}""", Encoding.UTF8, "application/json"));
        await client.PostAsync("/v2/dbs/default/boxes/items/documents",
            new StringContent($$"""{"id":"{{TestIds.Of("item2")}}","name":"Gizmo","price":49}""", Encoding.UTF8, "application/json"));

        // 3. Query with ids and select
        var queryBody = $$"""
        {
            "ids": ["{{TestIds.Of("item1")}}", "{{TestIds.Of("item2")}}"],
            "select": ["price"]
        }
        """;
        var queryResp = await client.PostAsync("/v2/dbs/default/boxes/items/_query",
            new StringContent(queryBody, Encoding.UTF8, "application/json"));
        queryResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await queryResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(2);

        var doc1 = items[0].GetProperty("document");
        doc1.GetProperty("price").GetInt32().Should().Be(99);
        doc1.TryGetProperty("name", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Query_With_Ids_And_Predicates_Is_Refused_As_Invalid_Parameter()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"conflict_coll"}""", Encoding.UTF8, "application/json"));

        var conflictBody = $$"""
        {
            "ids": ["{{TestIds.Of("item1")}}"],
            "where": { "field": "name", "value": "test" }
        }
        """;
        var response = await client.PostAsync("/v2/dbs/default/boxes/conflict_coll/_query",
            new StringContent(conflictBody, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var err = await response.Content.ReadAsStringAsync();
        err.Should().Contain("invalid_parameter");
    }

    public sealed class CustomerRecord
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
        public string Status { get; set; } = string.Empty;
    }

    [Fact]
    public async Task End_To_End_Typed_Client_Select_And_ByIds()
    {
        await using var server = await StowLocal.StartAsync();
        var http = server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", server.AdminToken);

        await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/v2/dbs", new { name = "test_db" });
        await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/v2/dbs/test_db/boxes", new { name = "customer_records" });

        using var client = new StowClient(new StowClientOptions
        {
            BaseUrl = server.ApiUri.ToString(),
            AuthToken = server.AdminToken,
        }, server.CreateClient());

        var box = client.GetDatabase("test_db").Box<CustomerRecord>("customer_records");
        var idxRes = await box.CreateIndexAsync(new IndexDefinition("status", "equality", unique: false));
        idxRes.IsSuccess.Should().BeTrue();

        var id1 = Guid.CreateVersion7();
        var id2 = Guid.CreateVersion7();

        await box.SaveAsync(new CustomerRecord { Id = id1, Name = "Carol", Age = 25, Status = "gold" });
        await box.SaveAsync(new CustomerRecord { Id = id2, Name = "Dave", Age = 40, Status = "silver" });

        // Test client .Select()
        var selected = await box.Query()
            .Where(x => x.Status == "gold")
            .Select("Name", "Status")
            .ToListAsync();

        selected.Should().HaveCount(1);
        selected[0].Name.Should().Be("Carol");
        selected[0].Status.Should().Be("gold");

        // Test client .ByIds()
        var byIds = await box.Query()
            .ByIds(id1.ToString("N"), id2.ToString("N"))
            .ToListAsync();

        byIds.Should().HaveCount(2);
    }
}
