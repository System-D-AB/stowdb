using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Stow.Server.Local;
using Xunit;

namespace Stow.Http.Conformance.Fixture;

/// <summary>
/// Root fixture for the HTTP conformance suite (R0, R12.1).
/// Starts one StowLocal instance over embedded SystemD.Crystal in a temp directory.
/// Exposes HttpClient and API base URI with NO credentials or tokens visible to test bodies.
/// <para>
/// Or runs against a server that is already up, as the index conformance suite can:
/// <c>STOW_CONFORMANCE_TARGET</c> is its base URL and <c>STOW_CONFORMANCE_TOKEN</c> its bearer token. The server
/// must be fresh: this suite names its own databases and stow_boxes.
/// </para>
/// </summary>
public sealed class StowHttpFixture : IAsyncLifetime
{
    public const string TargetEnvironmentVariable = "STOW_CONFORMANCE_TARGET";
    public const string TokenEnvironmentVariable = "STOW_CONFORMANCE_TOKEN";

    private StowLocal _stowLocal;
    private Uri _external;

    public HttpClient Client { get; private set; }
    public Uri ApiUri => _stowLocal?.ApiUri ?? _external;

    public async Task InitializeAsync()
    {
        var target = Environment.GetEnvironmentVariable(TargetEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(target))
        {
            _external = new Uri(target.TrimEnd('/') + "/");
            Client = new HttpClient { BaseAddress = _external };
            var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(token))
            {
                Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }

            return;
        }

        _stowLocal = await StowLocal.StartAsync(new StowLocalOptions
        {
            Port = 0 // Ephemeral port & temp directory
        });

        Client = _stowLocal.CreateClient();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_stowLocal != null)
        {
            await _stowLocal.DisposeAsync();
        }
    }
}
