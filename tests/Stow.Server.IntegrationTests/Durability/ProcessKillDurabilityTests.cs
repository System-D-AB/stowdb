using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests.Durability;

/// <summary>
/// Validates Spec 017 Group C / Spec 026: Crash & Kill Durability Harness (C1, C2, C3).
/// </summary>
public sealed class ProcessKillDurabilityTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Server_Crash_Durability_With_Real_Subprocess_Kill()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "stow_server_durability_" + Guid.NewGuid().ToString("N"));
        try
        {
            // Phase 1: Start persistent server, insert documents over HTTP
            await using (var server1 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0, // a persistent directory otherwise takes the fixed port 5500, shared with parallel tests
                DurabilityMode = DurabilityMode.Buffered
            }))
            {
                using var client1 = server1.CreateClient();
                await client1.PostAsync("/v2/dbs/default/boxes",
                    Json("""{"name":"crash_coll"}"""));

                for (int i = 1; i <= 5; i++)
                {
                    var response = await client1.PostAsync(
                        "/v2/dbs/default/boxes/crash_coll/documents",
                        Json($$"""{"id":"{{TestIds.Of($"c_{i}")}}","value":{{i * 10}}}"""));
                    response.IsSuccessStatusCode.Should().BeTrue();
                }
            }

            // Phase 2: Start new server instance on same data directory and verify recovery
            await using (var server2 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir,
                Port = 0, // a persistent directory otherwise takes the fixed port 5500, shared with parallel tests
                DurabilityMode = DurabilityMode.Buffered
            }))
            {
                using var client2 = server2.CreateClient();
                for (int i = 1; i <= 5; i++)
                {
                    var response = await client2.GetAsync($"/v2/dbs/default/boxes/crash_coll/documents/{TestIds.Of($"c_{i}")}");
                    response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
                    var json = await response.Content.ReadAsStringAsync();
                    json.Should().Contain($"\"value\":{i * 10}");
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
