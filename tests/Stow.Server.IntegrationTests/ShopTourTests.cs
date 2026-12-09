using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Sample.Shop;
using Stow.Sample.Shop.Data;
using Stow.Server.Local;
using Xunit;
using Xunit.Abstractions;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 012 R7.1: the shop sample's whole tour against StowLocal at size small. Every step checks its own answer against
/// the generated data, so a wrong answer from the client or the server fails this test. It runs twice on one database:
/// the second run finds everything declared and seeded, and answers the same.
/// </summary>
public sealed class ShopTourTests(ITestOutputHelper log)
{
    [Fact]
    public async Task The_whole_tour_passes_and_passes_again_on_the_same_database()
    {
        await using var stow = await StowLocal.StartAsync();
        await using var client = StowClient.FromConnectionString($"Server={stow.ApiUri};Token={stow.AdminToken}");
        var data = new ShopData(ShopSize.Small, seed: 42);

        foreach (var run in new[] { "first", "second" })
        {
            var output = new StringWriter();
            var shop = await Setup.RunAsync(client, "shop", recreate: false, output);
            await new Tour(shop, data, output).RunAsync();
            log.WriteLine($"---- {run} run ----\n{output}");

            output.ToString().Should().Contain("All 15 steps answered as the data says.");
            if (run == "second")
            {
                output.ToString().Should().Contain("Database 'shop' exists.").And.Contain("already there").And.NotContain("Created   index");
            }
        }
    }
}
