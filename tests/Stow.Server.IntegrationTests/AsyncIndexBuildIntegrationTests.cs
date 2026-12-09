using System;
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

public sealed class AsyncIndexBuildIntegrationTests
{
    [Fact]
    public async Task Empty_Box_Index_Creation_Returns_201_Ready()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. Create stow_box
        var boxResp = await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"empty_coll"}""", Encoding.UTF8, "application/json"));
        boxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Create index on empty stow_box
        var idxPayload = """
        {
            "name": "idx_status",
            "kind": "equality",
            "fields": [{ "path": "status", "type": "string" }]
        }
        """;
        var idxResp = await client.PostAsync("/v2/dbs/default/boxes/empty_coll/indexes",
            new StringContent(idxPayload, Encoding.UTF8, "application/json"));
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var json = await idxResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("state").GetString().Should().Be("Ready");
    }

    [Fact]
    public async Task Non_Empty_Box_Index_Creation_Returns_Ready()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. Create stow_box
        var boxResp = await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"users_coll"}""", Encoding.UTF8, "application/json"));
        boxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Insert documents
        for (int i = 0; i < 20; i++)
        {
            await client.PostAsync("/v2/dbs/default/boxes/users_coll/documents",
                new StringContent($$"""{"id":"u{{i}}","role":"member","score":{{i}}}""", Encoding.UTF8, "application/json"));
        }

        // 3. Create index
        var idxPayload = """
        {
            "name": "idx_score",
            "kind": "equality",
            "fields": [{ "path": "score", "type": "number" }]
        }
        """;
        var idxResp = await client.PostAsync("/v2/dbs/default/boxes/users_coll/indexes",
            new StringContent(idxPayload, Encoding.UTF8, "application/json"));

        var err = await idxResp.Content.ReadAsStringAsync();
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created, err);

        // 4. Poll GET index to verify Ready
        var getResp = await client.GetAsync("/v2/dbs/default/boxes/users_coll/indexes/idx_score");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var getJson = await getResp.Content.ReadAsStringAsync();
        using var getDoc = JsonDocument.Parse(getJson);
        var state = getDoc.RootElement.GetProperty("state").GetString();
        state.Should().Be("Ready");
    }

    [Fact]
    public async Task Create_Index_With_Wait_Parameter_Returns_201_When_Complete()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. Create stow_box
        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"products"}""", Encoding.UTF8, "application/json"));

        // 2. Insert documents
        for (int i = 0; i < 15; i++)
        {
            await client.PostAsync("/v2/dbs/default/boxes/products/documents",
                new StringContent($$"""{"id":"p{{i}}","category":"books","price":{{i * 10}}}""", Encoding.UTF8, "application/json"));
        }

        // 3. Create index with wait=5s (R3.4)
        var idxPayload = """
        {
            "name": "idx_category",
            "kind": "equality",
            "fields": [{ "path": "category", "type": "string" }]
        }
        """;
        var idxResp = await client.PostAsync("/v2/dbs/default/boxes/products/indexes?wait=5s",
            new StringContent(idxPayload, Encoding.UTF8, "application/json"));

        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await idxResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("state").GetString().Should().Be("Ready");
    }
}
