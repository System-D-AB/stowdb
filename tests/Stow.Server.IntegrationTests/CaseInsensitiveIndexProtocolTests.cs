using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public sealed class CaseInsensitiveIndexProtocolTests
{
    [Fact]
    public async Task CreateIndex_IgnoreCase_RoundTripsOnGet_AndQueryable()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateClient();

        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"customers"}""", Encoding.UTF8, "application/json"));

        var create = await client.PostAsync("/v2/dbs/default/boxes/customers/indexes",
            new StringContent("""
            {
              "name": "ix_email",
              "fields": [{ "path": "email", "type": "string" }],
              "ignoreCase": true,
              "unique": true
            }
            """, Encoding.UTF8, "application/json"));
        create.StatusCode.Should().Be(HttpStatusCode.Created);

        var createdJson = await create.Content.ReadAsStringAsync();
        using (var created = JsonDocument.Parse(createdJson))
        {
            var field = created.RootElement.GetProperty("fields")[0];
            field.GetProperty("ignoreCase").GetBoolean().Should().BeTrue();
            field.GetProperty("collation").GetString().Should().Be("FOLD_INVARIANT");
        }

        var get = await client.GetStringAsync("/v2/dbs/default/boxes/customers/indexes/ix_email");
        using (var doc = JsonDocument.Parse(get))
        {
            doc.RootElement.GetProperty("fields")[0].GetProperty("ignoreCase").GetBoolean().Should().BeTrue();
        }

        var queryable = await client.GetStringAsync("/v2/dbs/default/boxes/customers/_queryable");
        using (var q = JsonDocument.Parse(queryable))
        {
            var email = q.RootElement.GetProperty("fields").EnumerateArray()
                .Single(f => f.GetProperty("path").GetString() == "email");
            email.GetProperty("ignoreCase").GetBoolean().Should().BeTrue();
            email.GetProperty("collation").GetString().Should().Be("FOLD_INVARIANT");
        }

        var save = await client.PostAsync("/v2/dbs/default/boxes/customers/documents",
            new StringContent("""{"email":"ABC@X.com"}""", Encoding.UTF8, "application/json"));
        save.IsSuccessStatusCode.Should().BeTrue(await save.Content.ReadAsStringAsync());

        var query = await client.PostAsync("/v2/dbs/default/boxes/customers/_query",
            new StringContent("""{"where":{"email":"abc@x.com"}}""", Encoding.UTF8, "application/json"));
        query.StatusCode.Should().Be(HttpStatusCode.OK);
        var qBody = await query.Content.ReadAsStringAsync();
        qBody.Should().Contain("ABC@X.com");
    }

    [Fact]
    public async Task Capabilities_PublishesIgnoreCaseConvention()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateUnauthenticatedClient();
        var json = await client.GetStringAsync("/v2/_capabilities");
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("ignoreCaseRecommendedMaxChars").GetInt32().Should().Be(80);
        doc.RootElement.GetProperty("ignoreCaseSlotMaxBytes").GetInt32().Should().Be(255);
        doc.RootElement.GetProperty("ignoreCaseImplementation").GetString().Should().Be("fold_invariant");
        json.Should().Contain(CapabilitiesEndpoint.ProtocolVersion);
    }

    [Fact]
    public async Task UnicodeCi_Is422()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateClient();
        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"t"}""", Encoding.UTF8, "application/json"));

        var response = await client.PostAsync("/v2/dbs/default/boxes/t/indexes",
            new StringContent("""
            { "name": "ix_n", "fields": [{ "path": "n", "type": "string", "collation": "UNICODE_CI" }] }
            """, Encoding.UTF8, "application/json"));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("collation_not_supported");
    }
}
