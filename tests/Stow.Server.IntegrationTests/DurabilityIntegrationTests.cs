using System;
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

public sealed class DurabilityIntegrationTests
{
    [Fact]
    public async Task Capabilities_Publishes_Default_Buffered_Durability_Mode()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        var response = await client.GetAsync("/v2/_capabilities");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        var durability = doc.RootElement.GetProperty("durability");
        durability.GetProperty("mode").GetString().Should().Be("buffered");
        durability.TryGetProperty("syncIntervalMs", out var intervalProp).Should().BeTrue();
        intervalProp.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Capabilities_Publishes_Interval_Durability_Mode_With_SyncInterval()
    {
        await using var server = await StowLocal.StartAsync(new StowLocalOptions
        {
            DurabilityMode = DurabilityMode.Interval,
            SyncIntervalMs = 75
        });
        using var client = server.CreateClient();

        var response = await client.GetAsync("/v2/_capabilities");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        var durability = doc.RootElement.GetProperty("durability");
        durability.GetProperty("mode").GetString().Should().Be("interval");
        durability.GetProperty("syncIntervalMs").GetInt32().Should().Be(75);
    }

    [Fact]
    public async Task Capabilities_Publishes_Strict_Durability_Mode()
    {
        await using var server = await StowLocal.StartAsync(new StowLocalOptions
        {
            DurabilityMode = DurabilityMode.Strict
        });
        using var client = server.CreateClient();

        var response = await client.GetAsync("/v2/_capabilities");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        var durability = doc.RootElement.GetProperty("durability");
        durability.GetProperty("mode").GetString().Should().Be("strict");
        durability.TryGetProperty("syncIntervalMs", out var intervalProp).Should().BeTrue();
        intervalProp.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(DurabilityMode.Buffered)]
    [InlineData(DurabilityMode.Interval)]
    [InlineData(DurabilityMode.Strict)]
    public async Task Writes_And_Reads_Succeed_Across_All_Durability_Modes(DurabilityMode mode)
    {
        await using var server = await StowLocal.StartAsync(new StowLocalOptions
        {
            DurabilityMode = mode,
            SyncIntervalMs = 20
        });
        using var client = server.CreateClient();

        // 1. Create stow_box
        var boxResp = await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"durability_items"}""", Encoding.UTF8, "application/json"));
        boxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Insert document
        var docResp = await client.PostAsync("/v2/dbs/default/boxes/durability_items/documents",
            new StringContent($$"""{"id":"{{TestIds.Of("item_1")}}","title":"Durable Item","count":42}""", Encoding.UTF8, "application/json"));
        docResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 3. Read document
        var readResp = await client.GetAsync($"/v2/dbs/default/boxes/durability_items/documents/{TestIds.Of("item_1")}");
        readResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await readResp.Content.ReadAsStringAsync();
        body.Should().Contain("Durable Item");
    }
}
