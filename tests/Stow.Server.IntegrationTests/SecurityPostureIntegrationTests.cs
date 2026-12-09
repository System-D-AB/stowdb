using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Auth;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public class SecurityPostureIntegrationTests
{

    [Fact]
    public async Task Server_NeverEchoesToken_InErrorResponses_I1_DoD3()
    {
        await using var mini = await StowLocal.StartAsync();

        using var client = new HttpClient { BaseAddress = mini.ApiUri };
        var bogusSecret = "MySensitiveSecretPassword123456789";
        var invalidToken = $"stow_nonexistent_{bogusSecret}";

        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", invalidToken);

        // Access an endpoint
        var response = await client.GetAsync("/health/live");
        var content = await response.Content.ReadAsStringAsync();

        // R3.2, DoD3: The raw token/secret must NEVER appear in the response body
        content.Should().NotContain(bogusSecret);
        content.Should().NotContain(invalidToken);
    }
}
