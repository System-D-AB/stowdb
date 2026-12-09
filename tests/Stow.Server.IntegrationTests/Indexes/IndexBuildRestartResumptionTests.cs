using System;
using System.IO;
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

namespace Stow.Server.IntegrationTests.Indexes;

public sealed class IndexBuildRestartResumptionTests
{
    [Fact]
    public async Task Building_Index_Is_Resumed_And_Completed_Across_Server_Restart()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "stow_resume_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);

        try
        {
            // Session 1: Create stow_box and insert 50 docs
            {
                await using var server = await StowLocal.StartAsync(new StowLocalOptions { DataDir = dataDir, Port = 0 });
                using var client = server.CreateClient();

                await client.PostAsync("/v2/dbs/default/boxes",
                    new StringContent("""{"name":"inventory"}""", Encoding.UTF8, "application/json"));

                for (int i = 0; i < 50; i++)
                {
                    await client.PostAsync("/v2/dbs/default/boxes/inventory/documents",
                        new StringContent($$"""{"id":"{{TestIds.Of($"sku_{i:D4}")}}","sku":"SKU_{{i:D4}}","qty":{{i * 2}}}""", Encoding.UTF8, "application/json"));
                }

                // Create index with async build
                var idxPayload = """
                {
                    "name": "idx_sku",
                    "kind": "equality",
                    "fields": [{ "path": "sku", "type": "string" }]
                }
                """;
                var idxResp = await client.PostAsync("/v2/dbs/default/boxes/inventory/indexes",
                    new StringContent(idxPayload, Encoding.UTF8, "application/json"));
                idxResp.StatusCode.Should().BeOneOf(HttpStatusCode.Created, HttpStatusCode.Accepted);
            }

            // Session 2: Reopen persistent directory — IndexBuildService should resume and complete
            {
                await using var server2 = await StowLocal.StartAsync(new StowLocalOptions { DataDir = dataDir, Port = 0 });
                using var client2 = server2.CreateClient();

                string state = "Building";
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    await Task.Delay(50);
                    var getResp = await client2.GetAsync("/v2/dbs/default/boxes/inventory/indexes/idx_sku");
                    if (getResp.StatusCode == HttpStatusCode.OK)
                    {
                        var getJson = await getResp.Content.ReadAsStringAsync();
                        using var getDoc = JsonDocument.Parse(getJson);
                        state = getDoc.RootElement.GetProperty("state").GetString();
                        if (state == "Ready")
                            break;
                    }
                }

                state.Should().Be("Ready");

                // Verify query using resumed index works and returns all items
                var queryBody = """
                {
                    "where": { "field": "sku", "operator": "eq", "value": "SKU_0025" }
                }
                """;
                var queryResp = await client2.PostAsync("/v2/dbs/default/boxes/inventory/_query",
                    new StringContent(queryBody, Encoding.UTF8, "application/json"));
                var queryJson = await queryResp.Content.ReadAsStringAsync();
                queryResp.StatusCode.Should().Be(HttpStatusCode.OK, queryJson);
                using var qDoc = JsonDocument.Parse(queryJson);
                var items = qDoc.RootElement.GetProperty("items");
                items.GetArrayLength().Should().Be(1);
                TestIds.KeyOf(items[0].GetProperty("id").GetString()!).Should().Be("sku_0025");
            }
        }
        finally
        {
            if (Directory.Exists(dataDir))
            {
                try { Directory.Delete(dataDir, true); } catch { }
            }
        }
    }
}
