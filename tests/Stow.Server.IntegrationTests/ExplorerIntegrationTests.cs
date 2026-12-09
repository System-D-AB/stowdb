using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;


namespace Stow.Server.IntegrationTests;

public class ExplorerIntegrationTests
{
    [Fact]
    public async Task Explorer_ServesStaticSpa_WithStrictCsp_R5_1_R5_4()
    {
        await using var mini = await StowLocal.StartAsync(new StowLocalOptions { EnableExplorer = true });
        using var client = mini.CreateClient();

        var response = await client.GetAsync("/");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType.MediaType.Should().Be("text/html");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("StowDB Explorer");

        response.Headers.Should().ContainKey("Content-Security-Policy");
        response.Headers.GetValues("Content-Security-Policy").First().Should().Contain("default-src 'self'");
    }
}
