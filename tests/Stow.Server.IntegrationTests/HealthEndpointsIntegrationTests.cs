using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Stow.Server.Local;
using Stow.Server.Services;
using Xunit;

namespace Stow.Server.IntegrationTests;

public class HealthEndpointsIntegrationTests
{
    [Fact]
    public async Task HealthEndpoints_LivenessAndReadiness_R7_2_F2()
    {
        await using var mini = await StowLocal.StartAsync();
        using var client = mini.CreateClient();

        // 1. Liveness: Process is up
        var liveRes = await client.GetAsync("/health/live");
        liveRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var liveBody = await liveRes.Content.ReadAsStringAsync();
        liveBody.Should().Contain("live");

        // 2. Readiness: Store is open & appliers within lag
        var readyRes = await client.GetAsync("/health/ready");
        readyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var readyBody = await readyRes.Content.ReadAsStringAsync();
        readyBody.Should().Contain("ready");
    }
}
