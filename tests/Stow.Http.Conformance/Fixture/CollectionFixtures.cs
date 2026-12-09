using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Stow.Http.Conformance.Corpus;
using Xunit;

namespace Stow.Http.Conformance.Fixture;

[CollectionDefinition("SharedCorpus", DisableParallelization = true)]
public class SharedCorpusCollection : ICollectionFixture<SharedCorpusFixture>
{
}

/// <summary>
/// Shared stow_box fixture seeded once for read-only conformance test suites (R12.3).
/// </summary>
public sealed class SharedCorpusFixture : IAsyncLifetime
{
    private readonly StowHttpFixture _serverFixture = new();

    public HttpClient Client => _serverFixture.Client;
    public Uri ApiUri => _serverFixture.ApiUri;

    public Dictionary<string, Dictionary<string, string>> KeyToId { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, string>> IdToKey { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, string>> DocumentBodies { get; } = new(StringComparer.OrdinalIgnoreCase);

    public async Task InitializeAsync()
    {
        await _serverFixture.InitializeAsync();
        await SeedCorpusAsync();
    }

    internal static readonly JsonSerializerOptions CamelCaseOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private async Task SeedCorpusAsync()
    {
        // 1. Create Database
        var createDbContent = new StringContent(
            JsonSerializer.Serialize(new { name = Corpus.Corpus.DatabaseName }, CamelCaseOpts),
            Encoding.UTF8,
            "application/json");

        var dbResp = await Client.PostAsync("/v2/dbs", createDbContent);
        if (!dbResp.IsSuccessStatusCode)
        {
            var err = await dbResp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Failed to create database '{Corpus.Corpus.DatabaseName}': {err}");
        }

        // 2. Create stow_boxes & Indexes
        foreach (var (boxName, docs) in Corpus.Corpus.AllBoxes)
        {
            KeyToId[boxName] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IdToKey[boxName] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DocumentBodies[boxName] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var createCollContent = new StringContent(
                JsonSerializer.Serialize(new { name = boxName }, CamelCaseOpts),
                Encoding.UTF8,
                "application/json");

            var boxResp = await Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes", createCollContent);
            if (!boxResp.IsSuccessStatusCode)
            {
                var err = await boxResp.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Failed to create box '{boxName}': {err}");
            }

            // Declare Indexes
            if (Corpus.Corpus.IndexDefinitions.TryGetValue(boxName, out var indexes))
            {
                foreach (var idx in indexes)
                {
                    var indexPayload = new
                    {
                        name = idx.Name,
                        direction = idx.Fields[0].Direction,
                        unique = idx.Unique,
                        ignoreCase = idx.IgnoreCase,
                        // Spec 011 R3: the array flag and the type belong to each field; direction to the index.
                        fields = idx.Fields.Select(f => new { path = f.Path, type = f.Type, isArray = f.IsArray, ignoreCase = f.IgnoreCase }).ToArray()
                    };

                    var idxContent = new StringContent(
                        JsonSerializer.Serialize(indexPayload, CamelCaseOpts),
                        Encoding.UTF8,
                        "application/json");

                    var idxResp = await Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{boxName}/indexes", idxContent);
                    if (!idxResp.IsSuccessStatusCode)
                    {
                        var err = await idxResp.Content.ReadAsStringAsync();
                        throw new InvalidOperationException($"Failed to create index '{idx.Name}' on '{boxName}': {err}");
                    }
                }
            }

            // 3. Insert Documents
            foreach (var doc in docs)
            {
                var docContent = new StringContent(doc.Json, Encoding.UTF8, "application/json");
                var docResp = await Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{boxName}/documents", docContent);
                if (!docResp.IsSuccessStatusCode)
                {
                    var err = await docResp.Content.ReadAsStringAsync();
                    throw new InvalidOperationException($"Failed to insert document '{doc.Key}' into '{boxName}': {err}");
                }

                var respJson = await docResp.Content.ReadAsStringAsync();
                using var jsonDoc = JsonDocument.Parse(respJson);
                var assignedId = jsonDoc.RootElement.GetProperty("id").GetString()!;

                KeyToId[boxName][doc.Key] = assignedId;
                IdToKey[boxName][assignedId] = doc.Key;
                DocumentBodies[boxName][assignedId] = doc.Json;
            }
        }
    }

    public async Task DisposeAsync()
    {
        await _serverFixture.DisposeAsync();
    }
}

/// <summary>
/// Scratch stow_box fixture for tests that mutate state (R12.3).
/// Creates an isolated stow_box in the same server instance and drops it upon disposal.
/// </summary>
public sealed class ScratchBoxFixture : IAsyncLifetime
{
    private readonly StowHttpFixture _serverFixture = new();

    public HttpClient Client => _serverFixture.Client;
    public Uri ApiUri => _serverFixture.ApiUri;
    public string DatabaseName { get; } = "scratch_db_" + Guid.NewGuid().ToString("N")[..8];
    public string BoxName { get; } = "scratch_coll_" + Guid.NewGuid().ToString("N")[..8];

    public async Task InitializeAsync()
    {
        await _serverFixture.InitializeAsync();

        // Create scratch database
        var dbContent = new StringContent(
            JsonSerializer.Serialize(new { name = DatabaseName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        await Client.PostAsync("/v2/dbs", dbContent);

        // Create scratch stow_box
        var boxContent = new StringContent(
            JsonSerializer.Serialize(new { name = BoxName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        await Client.PostAsync($"/v2/dbs/{DatabaseName}/boxes", boxContent);
    }

    public async Task DisposeAsync()
    {
        try
        {
            await Client.DeleteAsync($"/v2/dbs/{DatabaseName}");
        }
        catch
        {
            // Best effort cleanup
        }
        await _serverFixture.DisposeAsync();
    }
}
