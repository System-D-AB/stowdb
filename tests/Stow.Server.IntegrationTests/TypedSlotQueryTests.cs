using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Regression: queries on non-string indexed fields returned HTTP 500.**
///
/// <para>A numeric, timestamp or boolean predicate must bind as its declared type, not as the string
/// form of the JSON value, and answer with the matching rows.</para>
///
/// <para><b>Why these tests execute.</b> A shape can plan perfectly and still throw when bound, so
/// these tests run the query over the wire and check the rows.</para>
/// </summary>
public sealed class TypedSlotQueryTests
{
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

    private static async Task<HttpClient> SetupAsync(StowLocal server, string box, string field, string type)
    {
        var client = server.CreateClient();

        var c = await client.PostAsync("/v2/dbs/default/boxes",
            J($$"""{"name":"{{box}}"}"""));
        c.StatusCode.Should().Be(HttpStatusCode.Created);

        var idx = await client.PostAsync($"/v2/dbs/default/boxes/{box}/indexes",
            J($$"""{"name":"ix_{{field}}","fields":[{"path":"{{field}}","type":"{{type}}"}]}"""));
        idx.StatusCode.Should().Be(HttpStatusCode.Created);

        return client;
    }

    [Fact]
    public async Task Numeric_predicate_is_queryable_and_does_not_500()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SetupAsync(server, "priced", "price", "number");

        foreach (var price in new[] { 10, 250, 4000 })
        {
            var w = await client.PostAsync("/v2/dbs/default/boxes/priced/documents",
                J($$"""{"price":{{price}},"label":"p{{price}}"}"""));
            w.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var r = await client.PostAsync("/v2/dbs/default/boxes/priced/_query",
            J("""{"where":{"price":250},"take":10}"""));

        r.StatusCode.Should().Be(HttpStatusCode.OK,
            "a numeric predicate must bind as a number, not a string");

        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var items = doc.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(1, "exactly one document has price 250");
        items[0].GetProperty("document").GetProperty("label").GetString().Should().Be("p250");
    }

    [Fact]
    public async Task Boolean_predicate_is_queryable_and_does_not_500()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SetupAsync(server, "flagged", "inStock", "boolean");

        await client.PostAsync("/v2/dbs/default/boxes/flagged/documents",
            J("""{"inStock":true,"sku":"yes"}"""));
        await client.PostAsync("/v2/dbs/default/boxes/flagged/documents",
            J("""{"inStock":false,"sku":"no"}"""));

        var r = await client.PostAsync("/v2/dbs/default/boxes/flagged/_query",
            J("""{"where":{"inStock":true},"take":10}"""));

        r.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var items = doc.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("document").GetProperty("sku").GetString().Should().Be("yes");
    }

    /// <summary>
    /// A non-numeric value against a numeric slot must **refuse by name**, not surface a provider
    /// cast error as a 500. "Refuse by name, never silently" applies to type errors too.
    /// </summary>
    [Fact]
    public async Task Non_numeric_value_against_a_numeric_slot_is_refused_not_500()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SetupAsync(server, "typed", "amount", "number");

        await client.PostAsync("/v2/dbs/default/boxes/typed/documents",
            J("""{"amount":42}"""));

        var r = await client.PostAsync("/v2/dbs/default/boxes/typed/_query",
            J("""{"where":{"amount":"not-a-number"},"take":10}"""));

        ((int)r.StatusCode).Should().BeLessThan(500,
            "a bad predicate type is the caller's error and must be refused by name, not a 500");

        var body = await r.Content.ReadAsStringAsync();
        body.Should().NotContain("InvalidCastException",
            "a provider exception must never reach the client");
    }
}
