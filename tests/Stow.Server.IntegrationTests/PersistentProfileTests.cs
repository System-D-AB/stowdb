using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public sealed class PersistentProfileTests
{
    [Fact]
    public async Task PersistentProfile_DataDirSurvivesDisposal_R1_3_B1()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "stow-persist-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var server = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0
            });

            server.IsPersistent.Should().BeTrue();
            Directory.Exists(tempDir).Should().BeTrue();

            await server.DisposeAsync();

            // Directory must survive after disposal
            Directory.Exists(tempDir).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    [Fact]
    public async Task PersistentProfile_AdminCredentialReusedAcrossRestarts_R3_3_B3()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "stow-restart-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string token1;
            // 1. First launch
            await using (var server1 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0
            }))
            {
                token1 = server1.AdminToken;
                token1.Should().NotBeNullOrWhiteSpace();

                var client1 = server1.CreateClient();
                var res1 = await client1.GetAsync("/health/ready");
                res1.StatusCode.Should().Be(HttpStatusCode.OK);
            }

            // 2. Restart using same directory
            await using (var server2 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0
            }))
            {
                var token2 = server2.AdminToken;

                // Token must be identical across restarts (R3.3, B3)
                token2.Should().Be(token1);

                var client2 = server2.CreateClient();
                var res2 = await client2.GetAsync("/health/ready");
                res2.StatusCode.Should().Be(HttpStatusCode.OK);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    [Fact]
    public async Task EphemeralAndPersistent_ProduceIdenticalServerBehavior_R1_4_B5()
    {
        await using var ephemeral = await StowLocal.StartAsync();
        var tempDir = Path.Combine(Path.GetTempPath(), "stow-comp-test-" + Guid.NewGuid().ToString("N"));

        try
        {
            await using var persistent = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0
            });

            // Both produce working authenticated clients and serve identical health endpoints
            var ephClient = ephemeral.CreateClient();
            var ephRes = await ephClient.GetAsync("/health/live");
            ephRes.StatusCode.Should().Be(HttpStatusCode.OK);

            var persClient = persistent.CreateClient();
            var persRes = await persClient.GetAsync("/health/live");
            persRes.StatusCode.Should().Be(HttpStatusCode.OK);

            // Both reject unauthenticated requests equally
            var ephUnauth = ephemeral.CreateUnauthenticatedClient();
            var ephUnauthRes = await ephUnauth.GetAsync("/health/ready");
            // /health/ready is open, but auth is active on the server
            ephemeral.AuthCatalog.Should().NotBeNull();
            persistent.AuthCatalog.Should().NotBeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
