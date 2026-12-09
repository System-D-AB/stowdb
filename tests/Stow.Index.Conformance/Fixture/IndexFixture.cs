using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Index.Conformance.Fixture;

/// <summary>
/// Root fixture for the index conformance suite (038 R9.1, 036 R0).
///
/// Default: one StowLocal over embedded SystemD.Crystal in a temp directory; the credential is supplied
/// by <see cref="StowLocal.CreateClient"/> and nothing token-shaped is visible to test bodies.
///
/// On demand (R10.3): set <c>STOW_CONFORMANCE_TARGET</c> to a running server's base URL and the
/// suite talks to it instead of starting its own instance. Safety (R10.4): against an external
/// target the fixture creates its own uniquely named database, works only inside it, drops it on
/// completion, and refuses to start if that database already exists. It never declares an index
/// on, writes to, or drops a stow_box it did not create.
/// </summary>
public sealed class IndexFixture : IAsyncLifetime
{
    public const string TargetEnvironmentVariable = "STOW_CONFORMANCE_TARGET";

    /// <summary>
    /// The bearer token for an external target (R10.3). A server that requires authentication refuses an
    /// anonymous run, so the token travels with the target: <c>STOW_CONFORMANCE_TOKEN=stow_{id}_{secret}</c>.
    /// </summary>
    public const string TokenEnvironmentVariable = "STOW_CONFORMANCE_TOKEN";

    /// <summary>The database this run owns. Set during initialization; embedded runs use the
    /// constant name, external runs use a unique one (R10.4).</summary>
    public static string DatabaseName { get; private set; } = "ixconf";

    private StowLocal _stowLocal;
    private bool _ownsDatabase;

    public HttpClient Client { get; private set; }
    public Uri ApiUri => _stowLocal?.ApiUri;

    public async Task InitializeAsync()
    {
        var target = Environment.GetEnvironmentVariable(TargetEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(target))
        {
            _stowLocal = await StowLocal.StartAsync(new StowLocalOptions { Port = 0 });
            Client = _stowLocal.CreateClient();
            DatabaseName = "ixconf";

            var dbResp = await Client.PostAsync("/v2/dbs", JsonContent(new { name = DatabaseName }));
            if (!dbResp.IsSuccessStatusCode)
            {
                var err = await dbResp.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Failed to create database '{DatabaseName}': {err}");
            }
            _ownsDatabase = true;
            return;
        }

        // R10.3 — run against a server that is already up.
        Client = new HttpClient { BaseAddress = new Uri(target.TrimEnd('/') + "/") };
        var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(token))
        {
            Client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token.Trim());
        }
        DatabaseName = "ixconf_" + Guid.NewGuid().ToString("N")[..12];

        var create = await Client.PostAsync("/v2/dbs", JsonContent(new { name = DatabaseName }));
        if (!create.IsSuccessStatusCode)
        {
            var err = await create.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"Refusing to run against '{target}': could not create a unique database '{DatabaseName}' " +
                $"(the suite only works inside a database it created — R10.4). Response: {create.StatusCode} {err}");
        }

        // R10.4 — refuse to run if the database already existed: a successful create above proves
        // it did not. Verify it is visible, so a silent no-op create cannot pass unnoticed.
        var list = await Client.GetAsync("/v2/dbs");
        if (list.IsSuccessStatusCode)
        {
            var body = await list.Content.ReadAsStringAsync();
            body.Should().Contain(DatabaseName,
                "the suite's own database must exist before any test runs (R10.4)");
        }
        _ownsDatabase = true;
    }

    public async Task DisposeAsync()
    {
        if (_ownsDatabase && Client != null)
        {
            try
            {
                await Client.DeleteAsync($"/v2/dbs/{DatabaseName}");
            }
            catch
            {
                // Best effort: an embedded temp directory dies with the process anyway; an
                // external database left behind is visible by name (ixconf_*) for manual cleanup.
            }
        }

        Client?.Dispose();
        if (_stowLocal != null)
        {
            await _stowLocal.DisposeAsync();
        }
    }

    internal static StringContent JsonContent(object payload)
        => new(
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            Encoding.UTF8,
            "application/json");
}

[CollectionDefinition("IndexConformance", DisableParallelization = true)]
public class IndexConformanceCollection : ICollectionFixture<IndexFixture>
{
    // The suite shares one server and runs its classes sequentially (036 design § 6). Concurrency over embedded buys nothing
    // (2026-08-17 measurement) and removing it removes a class of flakiness.
}
