using System.Net.Http.Json;
using System.Text.Json;
using Stow.Client;

namespace Stow.Examples;

/// <summary>
/// What an example runs in (spec 018 design § 2): a connection from <c>STOWDB_URL</c> and <c>STOWDB_TOKEN</c>, and a
/// database of the example's own, with the shop's boxes declared from the model and seeded from
/// <c>examples/data/shop.json</c>. The database is dropped when the example ends.
/// </summary>
/// <remarks>
/// Seeding sends the file's documents as they are written, through the HTTP API, so both languages run on the same
/// bytes: a C# object cannot say "this field is absent" apart from "this field is null", and the file can. That is
/// set-up, not something an example shows.
/// </remarks>
public sealed class Scene : IAsyncDisposable
{
    private readonly HttpClient _http;

    private Scene(StowClient client, IStowDatabase shop, HttpClient http, string url, string token)
    {
        Client = client;
        Shop = shop;
        _http = http;
        Url = url;
        Token = token;
    }

    /// <summary>The connection, as an application holds it.</summary>
    public StowClient Client { get; }

    /// <summary>The example's own database, with the shop in it.</summary>
    public IStowDatabase Shop { get; }

    /// <summary>The server's address and the token, for an example that makes a connection of its own.</summary>
    public string Url { get; }

    public string Token { get; }

    /// <summary>What the example prints: the runner shows it, and a failing test reports it.</summary>
    public TextWriter Output { get; init; } = Console.Out;

    public static async Task<Scene> CreateAsync(string example, TextWriter? output = null, bool seed = true, CancellationToken ct = default)
    {
        var url = Environment.GetEnvironmentVariable("STOWDB_URL") ?? "http://127.0.0.1:5500";
        var token = Environment.GetEnvironmentVariable("STOWDB_TOKEN") ?? "stow_admin_admin";
        var client = StowClient.FromConnectionString($"Server={url};Token={token}");
        var http = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);

        var name = "ex-" + example.Replace('/', '-') + "-" + Guid.NewGuid().ToString("N")[..6];
        (await client.Admin.CreateDatabaseAsync(name, ct)).ValueOrThrow();
        var shop = client.GetDatabase(name);
        var scene = new Scene(client, shop, http, url, token) { Output = output ?? Console.Out };

        if (seed)
        {
            var report = await shop.DeclareAsync([typeof(Product), typeof(Customer), typeof(Order)], new DeclareOptions { WaitUntilReady = true }, ct);
            report.ThrowIfNotInAgreement();
            await scene.SeedAsync(ct);
        }

        return scene;
    }

    /// <summary>The shop's documents, sent to each box in one batch.</summary>
    private async Task SeedAsync(CancellationToken ct)
    {
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "shop.json"), ct));
        foreach (var box in file.RootElement.GetProperty("boxes").EnumerateObject())
        {
            using var response = await _http.PostAsJsonAsync(
                $"v2/dbs/{Shop.Name}/boxes/{box.Name}/documents/_batch",
                new { save = box.Value.GetProperty("documents") },
                ct);
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Fails the example when <paramref name="actual"/> is not <paramref name="expected"/>, naming both.</summary>
    public void ExpectList<T>(IEnumerable<T> actual, IEnumerable<T> expected, string what = "the answer")
    {
        var got = actual.ToList();
        var want = expected.ToList();
        if (!got.SequenceEqual(want))
        {
            throw new ExpectationFailed($"{what}: expected [{string.Join(", ", want)}], got [{string.Join(", ", got)}]");
        }

        Output.WriteLine($"{what}: {string.Join(", ", got)}");
    }

    /// <summary>Fails the example when <paramref name="actual"/> is not <paramref name="expected"/>.</summary>
    public void Expect<T>(T actual, T expected, string what = "the answer")
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new ExpectationFailed($"{what}: expected {expected}, got {actual}");
        }

        Output.WriteLine($"{what}: {actual}");
    }

    public async ValueTask DisposeAsync()
    {
        await Client.Admin.DropDatabaseAsync(Shop.Name);
        _http.Dispose();
        await Client.DisposeAsync();
    }
}
