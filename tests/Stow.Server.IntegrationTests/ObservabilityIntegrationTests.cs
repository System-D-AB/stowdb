using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public sealed class ObservabilityIntegrationTests
{
    [Fact]
    public async Task Health_And_Ready_Endpoints_Return_200_OK()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        // 1. /health/live
        using var healthResp = await client.GetAsync("/health/live");
        healthResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var healthBody = await healthResp.Content.ReadAsStringAsync();
        healthBody.Should().Contain("live");

        // 2. /health/ready
        using var readyResp = await client.GetAsync("/health/ready");
        readyResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var readyBody = await readyResp.Content.ReadAsStringAsync();
        readyBody.Should().Contain("ready");
    }

    [Fact]
    public async Task Stats_Endpoint_Returns_Structured_Metrics_Document()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        using var statsResp = await client.GetAsync("/stats");
        statsResp.StatusCode.Should().Be(HttpStatusCode.OK);

        statsResp.Headers.CacheControl?.MaxAge.Should().Be(TimeSpan.FromSeconds(5));

        var body = await statsResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.TryGetProperty("server", out var serverEl).Should().BeTrue();
        serverEl.TryGetProperty("uptime_seconds", out _).Should().BeTrue();
        serverEl.TryGetProperty("data_directory", out _).Should().BeTrue();

        root.TryGetProperty("engine", out var engineEl).Should().BeTrue();
        engineEl.TryGetProperty("open", out _).Should().BeTrue();
        engineEl.TryGetProperty("block_cache", out _).Should().BeTrue();

        root.TryGetProperty("boxes", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Stats_Slow_Endpoint_Returns_Recorded_Slow_Operations()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = server.CreateClient();

        using var slowResp = await client.GetAsync("/stats/slow");
        slowResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await slowResp.Content.ReadAsStringAsync();
        body.Should().StartWith("[");
    }
}
