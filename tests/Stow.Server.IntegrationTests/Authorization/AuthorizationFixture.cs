using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231: one server, two databases (<c>shop</c>, <c>other</c>) each with a stow_box and a document, and one user
/// per role on <c>shop</c>, plus a user with a grant only on <c>other</c> and one with no grants. Runs on the engine
/// under test (<c>STOW_ENGINE</c>).
/// </summary>
public sealed class AuthorizationFixture : IAsyncLifetime
{
    public const string Shop = "shop";
    public const string Other = "other";
    public const string Box = "orders";

    public StowLocal Server { get; private set; } = null!;

    public HttpClient Admin { get; private set; } = null!;

    public string ShopDocumentId { get; private set; } = "";

    public string OtherDocumentId { get; private set; } = "";

    /// <summary>The principals the matrix runs as: name → token. <c>admin</c> is the server admin.</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; private set; } = new Dictionary<string, string>();

    public async Task InitializeAsync()
    {
        Server = await StowLocal.StartAsync();
        Admin = Server.CreateClient();
        foreach (var database in new[] { Shop, Other })
        {
            await Must(Admin.PostAsync("/v2/dbs", Json($$"""{"name":"{{database}}"}""")));
            await Must(Admin.PostAsync($"/v2/dbs/{database}/boxes", Json($$"""{"name":"{{Box}}"}""")));
            await Must(Admin.PostAsync($"/v2/dbs/{database}/boxes/{Box}/indexes",
                Json("""{"name":"ix_status","fields":[{"path":"status","type":"string"}]}""")));
        }

        ShopDocumentId = await InsertAsync(Admin, Shop, """{"status":"paid"}""");
        OtherDocumentId = await InsertAsync(Admin, Other, """{"status":"secret"}""");

        var tokens = new Dictionary<string, string> { ["admin"] = Server.AdminToken };
        foreach (var (user, database, role) in new[]
                 {
                     ("owner", Shop, "owner"),
                     ("writer", Shop, "writer"),
                     ("reader", Shop, "reader"),
                     ("elsewhere", Other, "reader"),
                     ("nobody", (string)null, (string)null),
                 })
        {
            await Must(Admin.PostAsync("/v2/_users", Json($$"""{"name":"{{user}}","secret":"{{user}}-secret"}""")));
            if (database is not null)
            {
                await Must(Admin.PostAsync("/v2/_grants", Json($$"""{"id":"{{user}}","database":"{{database}}","role":"{{role}}"}""")));
            }

            tokens[user] = $"stow_{user}_{user}-secret";
        }

        Tokens = tokens;
    }

    public async Task DisposeAsync()
    {
        Admin?.Dispose();
        if (Server is not null)
        {
            await Server.DisposeAsync();
        }
    }

    public HttpClient As(string principal)
    {
        var client = Server.CreateUnauthenticatedClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Tokens[principal]);
        return client;
    }

    public static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    public static async Task<HttpResponseMessage> Must(Task<HttpResponseMessage> call)
    {
        var response = await call;
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return response;
    }

    public static async Task<string> InsertAsync(HttpClient client, string database, string body)
    {
        var response = await Must(client.PostAsync($"/v2/dbs/{database}/boxes/{Box}/documents", Json(body)));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetString()!;
    }

    public static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> call) => (await call).StatusCode;
}

[CollectionDefinition("Authorization")]
public sealed class AuthorizationCollection : ICollectionFixture<AuthorizationFixture>
{
}
