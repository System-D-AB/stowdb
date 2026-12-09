using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public class StowLocalLifecycleTests
{
    [Fact]
    public async Task StowLocal_StartsAndStopsGracefully_R8()
    {
        string tempDir;
        string adminToken;

        await using (var mini = await StowLocal.StartAsync())
        {
            tempDir = mini.ServerOptions.DataDir;
            adminToken = mini.AdminToken;

            // R8.4, G4: AdminToken exposed
            adminToken.Should().NotBeNullOrWhiteSpace();
            adminToken.Should().StartWith("stow_");

            // R8.3, G3: Bound to loopback
            mini.ApiUri.Host.Should().Be("127.0.0.1");
            mini.ApiUri.Port.Should().BeGreaterThan(0);

            // R8.2, G2: Pre-wired client
            using var client = mini.CreateClient();
            var response = await client.GetAsync("/health/live");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var content = await response.Content.ReadAsStringAsync();
            content.Should().Contain("live");

            // R7.2, F2: Ready check
            var readyResponse = await client.GetAsync("/health/ready");
            readyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var readyContent = await readyResponse.Content.ReadAsStringAsync();
            readyContent.Should().Contain("ready");

            Directory.Exists(tempDir).Should().BeTrue();
        }

        // R8.3, G3: Temp directory deleted on dispose
        Directory.Exists(tempDir).Should().BeFalse();
    }
}
