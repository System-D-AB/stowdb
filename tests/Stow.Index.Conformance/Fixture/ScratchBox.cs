using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace Stow.Index.Conformance.Fixture;

/// <summary>
/// Scratch stow_box lifecycle for the index conformance suite (038 design § 1):
/// create → declare → assert → drop, per case. One stow_box per (type, config); the suite
/// drops stow_boxes rather than accumulating them (R9.3, RDB$FORMATS ceiling).
/// </summary>
public static class ScratchBox
{
    /// <summary>Result of a single HTTP round trip, in terms the invariance assertions compare.</summary>
    public sealed record Outcome(HttpStatusCode Status, string ErrorCode, string Body)
    {
        public bool IsSuccess => (int)Status >= 200 && (int)Status < 300;

        public string Describe()
            => IsSuccess ? $"{(int)Status}" : $"{(int)Status} {ErrorCode ?? "no_code"}";
    }

    public static async Task CreateAsync(HttpClient client, string db, string box)
    {
        var reply = await client.PostAsync(
            $"/v2/dbs/{db}/boxes",
            IndexFixture.JsonContent(new { name = box }));
        if (!reply.IsSuccessStatusCode)
        {
            var err = await reply.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Failed to create box '{box}': {err}");
        }
    }

    /// <summary>
    /// Declares one index. Returns the raw outcome; callers decide whether acceptance was required.
    /// Wire shape: { name, fields: [{ path, type, isArray }], direction?, unique? }.
    /// </summary>
    public static async Task<Outcome> DeclareIndexAsync(
        HttpClient client,
        string db,
        string box,
        string name,
        IReadOnlyList<IndexField> fields,
        string direction = null,
        bool unique = false)
    {
        var payload = new Dictionary<string, object>
        {
            ["name"] = name,
            ["fields"] = fields,
            ["unique"] = unique
        };
        if (direction != null) payload["direction"] = direction;

        var reply = await client.PostAsync(
            $"/v2/dbs/{db}/boxes/{box}/indexes",
            IndexFixture.JsonContent(payload));
        return await OutcomeOfAsync(reply);
    }

    /// <summary>
    /// Declares one index from a complete wire payload (generator-driven cases). Returns the raw
    /// outcome; callers decide whether acceptance was required.
    /// </summary>
    public static async Task<Outcome> DeclareIndexRawAsync(HttpClient client, string db, string box, object payload)
    {
        var reply = await client.PostAsync(
            $"/v2/dbs/{db}/boxes/{box}/indexes",
            IndexFixture.JsonContent(payload));
        return await OutcomeOfAsync(reply);
    }

    /// <summary>
    /// Anti-vacuity guard (design § 10): assert the declaration count from GET /indexes BEFORE
    /// any shape assertion, so an invariance test cannot pass because a config silently declared
    /// fewer indexes than intended.
    /// </summary>
    public static async Task AssertDeclaredIndexCountAsync(HttpClient client, string db, string box, int expected)
    {
        var reply = await client.GetAsync($"/v2/dbs/{db}/boxes/{box}/indexes");
        reply.StatusCode.Should().Be(HttpStatusCode.OK, $"GET /indexes must answer for '{box}'");

        var body = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        int count = 0;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            count = doc.RootElement.GetArrayLength();
        }
        else if (doc.RootElement.TryGetProperty("indexes", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            count = arr.GetArrayLength();
        }

        count.Should().Be(expected,
            $"box '{box}' must hold exactly {expected} declared index(es) before shape assertions run — " +
            "an invariance test over a config that silently declared fewer indexes is vacuous");
    }

    /// <summary>Writes a document under a readable test key, as its UUIDv7 (spec 010; see <see cref="Stow.Tests.Shared.TestIds"/>).</summary>
    public static async Task<Outcome> PutDocumentAsync(HttpClient client, string db, string box, string id, string json)
    {
        id = Guid.TryParse(id, out _) ? id : Stow.Tests.Shared.TestIds.Of(id);
        var reply = await client.PutAsync(
            $"/v2/dbs/{db}/boxes/{box}/documents/{id}",
            new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        return await OutcomeOfAsync(reply);
    }

    public static async Task DropAsync(HttpClient client, string db, string box)
    {
        var reply = await client.DeleteAsync($"/v2/dbs/{db}/boxes/{box}");
        if (!reply.IsSuccessStatusCode)
        {
            var err = await reply.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Failed to drop box '{box}': {err}");
        }
    }

    public static async Task<Outcome> OutcomeOfAsync(HttpResponseMessage reply)
    {
        var body = await reply.Content.ReadAsStringAsync();
        string code = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("code", out var codeEl) &&
                codeEl.ValueKind == JsonValueKind.String)
            {
                code = codeEl.GetString();
            }
        }
        catch (JsonException)
        {
            // Non-JSON bodies carry no error code; the status still compares.
        }

        return new Outcome(reply.StatusCode, code, body);
    }
}

/// <summary>One field of an index declaration, serialized to the wire shape verbatim.</summary>
public sealed record IndexField(string path, string type, bool isArray = false);
