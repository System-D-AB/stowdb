using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Validates: v2-006 Group D — R2.1–R2.3, D1–D4 (Batch endpoints).
/// </summary>
public sealed class BatchEndpointTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client, string BatchUrl)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents/_batch");
    }

    [Fact]
    public async Task Batch_save_then_get_returns_per_document_results()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_save_get");
        await using var _ = stow;
        using var __ = client;

        var (alice, bob, missing) = (TestIds.Of("101"), TestIds.Of("102"), TestIds.Of("999"));
        var savePayload = $$"""
        {
            "save": [
                { "id": "{{alice}}", "name": "Alice", "score": 95 },
                { "id": "{{bob}}", "name": "Bob", "score": 88 }
            ]
        }
        """;

        using var saveResp = await client.PostAsync(batchUrl, Json(savePayload));
        saveResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var saveBody = await saveResp.Content.ReadAsStringAsync();
        saveBody.Should().Contain(alice).And.Contain(bob);

        var getPayload = $$"""
        {
            "get": ["{{alice}}", "{{bob}}", "{{missing}}"]
        }
        """;

        using var getResp = await client.PostAsync(batchUrl, Json(getPayload));
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var getBody = await getResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(getBody);
        var getArr = doc.RootElement.GetProperty("get");
        getArr.GetArrayLength().Should().Be(3);

        getArr[0].GetProperty("found").GetBoolean().Should().BeTrue();
        getArr[0].GetProperty("document").GetProperty("name").GetString().Should().Be("Alice");

        getArr[1].GetProperty("found").GetBoolean().Should().BeTrue();
        getArr[1].GetProperty("document").GetProperty("name").GetString().Should().Be("Bob");

        getArr[2].GetProperty("found").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Batch_exceeding_max_cap_is_refused_with_422()
    {
        var (stow, client, batchUrl) = await SetupAsync("batch_cap");
        await using var _ = stow;
        using var __ = client;

        var items = new StringBuilder();
        for (int i = 0; i < 1005; i++)
        {
            if (i > 0) items.Append(',');
            items.Append($"\"{TestIds.Of(i.ToString(System.Globalization.CultureInfo.InvariantCulture))}\"");
        }

        var payload = $"{{\"get\": [{items}]}}";
        using var response = await client.PostAsync(batchUrl, Json(payload));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("payload_too_large");
    }
}
