using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Client.Tests.Conventions;

/// <summary>
/// One real StowLocal for the spec 010 tests. The raw <see cref="HttpClient"/> only observes what was stored and declares
/// indexes; every action under test goes through the client.
/// </summary>
public sealed class ConventionsFixture : IAsyncLifetime
{
    public const string Database = "conventions";

    private StowLocal _server = null!;

    public HttpClient Raw { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _server = await StowLocal.StartAsync();
        Raw = _server.CreateClient();
        (await Raw.PostAsync("/v2/dbs", Json(new { name = Database }))).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        Raw.Dispose();
        await _server.DisposeAsync();
    }

    /// <summary>A connection string to this server (spec 014), with the admin token unless another is given.</summary>
    public string ConnectionString(string database, string? token = null) =>
        $"Server={_server.ApiUri};Database={database};Token={token ?? _server.AdminToken}";

    public StowClient Client(Action<StowClientOptions>? configure = null)
    {
        var options = new StowClientOptions { BaseUrl = _server.ApiUri.ToString(), AuthToken = _server.AdminToken };
        configure?.Invoke(options);
        return new StowClient(options);
    }

    /// <summary>A new stow_box, with an index on each given wire path.</summary>
    public async Task<string> Box(params (string Path, string Type)[] indexes)
    {
        var box = "b" + Guid.NewGuid().ToString("N")[..10];
        (await Raw.PostAsync($"/v2/dbs/{Database}/boxes", Json(new { name = box }))).EnsureSuccessStatusCode();
        foreach (var (path, type) in indexes)
        {
            var response = await Raw.PostAsync($"/v2/dbs/{Database}/boxes/{box}/indexes?wait=true",
                Json(new { name = "ix_" + path.Replace('.', '_'), fields = new[] { new { path, type } } }));
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        }

        return box;
    }

    /// <summary>The stored body of one document, exactly as the server holds it.</summary>
    public async Task<JsonElement> Stored(string box, StowId id)
    {
        var text = await Raw.GetStringAsync($"/v2/dbs/{Database}/boxes/{box}/documents/{id}/raw");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Every stored body in a stow_box.</summary>
    public async Task<JsonElement[]> All(string box)
    {
        using var doc = JsonDocument.Parse(await Raw.GetStringAsync($"/v2/dbs/{Database}/boxes/{box}/documents?take=100"));
        var list = new System.Collections.Generic.List<JsonElement>();
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            list.Add(item.GetProperty("document").Clone());
        }

        return list.ToArray();
    }

    public static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
}

[CollectionDefinition(Name)]
public sealed class ConventionsCollection : ICollectionFixture<ConventionsFixture>
{
    public const string Name = "conventions";
}
