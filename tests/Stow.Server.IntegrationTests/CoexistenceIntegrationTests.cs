using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public sealed class CoexistenceIntegrationTests
{
    [Fact]
    public async Task TwoInstances_DifferentDirectories_RunSimultaneously_R5_1_R5_4_D4()
    {
        var tempDir1 = Path.Combine(Path.GetTempPath(), "stow-coex-1-" + Guid.NewGuid().ToString("N"));
        var tempDir2 = Path.Combine(Path.GetTempPath(), "stow-coex-2-" + Guid.NewGuid().ToString("N"));

        try
        {
            await using var server1 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir1,
                Port = 0
            });

            await using var server2 = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = tempDir2,
                Port = 0
            });

            // Both servers run independently
            var client1 = server1.CreateClient();
            var res1 = await client1.GetAsync("/health/live");
            res1.StatusCode.Should().Be(HttpStatusCode.OK);

            var client2 = server2.CreateClient();
            var res2 = await client2.GetAsync("/health/live");
            res2.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            try { if (Directory.Exists(tempDir1)) Directory.Delete(tempDir1, true); } catch { }
            try { if (Directory.Exists(tempDir2)) Directory.Delete(tempDir2, true); } catch { }
        }
    }

}
