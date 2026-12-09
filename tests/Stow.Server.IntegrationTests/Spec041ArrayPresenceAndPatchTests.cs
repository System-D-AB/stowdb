using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 041 over HTTP.
///
/// <para><b>Array presence (V40, V24).</b> `exists` on an array: <c>[]</c> and
/// <c>null</c> are present; for a path into elements, present means at least one element has the
/// field. Before this spec both <c>[]</c> and <c>null</c> read as absent.</para>
///
/// <para><b>Strict PATCH (D-10).</b> The endpoint read only <c>set</c> and <c>remove</c> and ignored
/// the rest, answering <c>200 updated</c> for bodies that changed nothing. Every refused body here is
/// re-read to prove nothing was written.</para>
/// </summary>
public sealed class Spec041ArrayPresenceAndPatchTests : IAsyncLifetime
{
    private StowLocal _stow = null!;
    private HttpClient _client = null!;
    private static int _seq;

    public async Task InitializeAsync()
    {
        _stow = await StowLocal.StartAsync();
        _client = _stow.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_stow is not null) await _stow.DisposeAsync();
    }

    // ---------------------------------------------------------------------------------------------

    private static StringContent Json(string s) => new(s, Encoding.UTF8, "application/json");
    private static string Url(string box) => $"/v2/dbs/default/boxes/{box}";

    private async Task<string> NewBoxAsync()
    {
        var name = $"a{Interlocked.Increment(ref _seq)}";
        var response = await _client.PostAsync("/v2/dbs/default/boxes", Json($$"""{"name":"{{name}}"}"""));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return name;
    }

    private async Task DeclareAsync(string box, string name, string fieldsJson)
    {
        var response = await _client.PostAsync($"{Url(box)}/indexes", Json($$"""{"name":"{{name}}","fields":{{fieldsJson}}}"""));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task PutAsync(string box, string id, string body)
    {
        var response = await _client.PutAsync($"{Url(box)}/documents/{TestIds.Of(id)}", Json(body));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task<string[]> IdsAsync(string box, string whereJson)
    {
        var response = await _client.PostAsync($"{Url(box)}/_query", Json($$"""{"where":{{whereJson}},"take":100}"""));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("items").EnumerateArray()
            .Select(i => TestIds.KeyOf(i.GetProperty("id").GetString()!)).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    private static string[] Sorted(params string[] ids) => ids.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    // ---------------------------------------------------------------------------------------------
    // Array presence
    // ---------------------------------------------------------------------------------------------

    // V40 table, bare array path. Was: exists true = ["has"], exists false = [absent, empty, null].

    // V40 table, path into elements: present means at least one element has the field.

    // R1.6 — each transition answered correctly immediately after the write.

    // Found while landing 041: _n is shared by scalar and array fields, and a01 and s01 both mapped
    // to slot_id 1, so a null marker for one read as the other's. Pre-existing in the array exists
    // plan (status: null made tags exists true); made visible by the new null-array marker. M19.

    // R1.5 — backfill shares the extractor.

    // 037 R1 still holds with the markers: a path in two indexes writes and answers the same.

    // ---------------------------------------------------------------------------------------------
    // Strict PATCH
    // ---------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> RefusedPatches() =>
    [
        ["""{"inc":{"views":1}}""", "inc", "read the document"],
        ["""{"sett":{"views":2}}""", "sett", "Did you mean 'set'?"],
        ["""{"remove":"views"}""", "remove", "array"],
        ["""{"remove":[1]}""", "remove[0]", "field"],
        ["""{"remove":[""]}""", "remove[0]", "field"],
        ["""{"set":[1]}""", "set", "set"],
        ["""{"set":{"address.city":"Oslo"}}""", "set.address.city", "'address'"],
        ["""{"remove":["address.city"]}""", "remove[0]", "'address'"],
        ["""{"set":{"views":2},"remove":["views"]}""", "views", "not both"],
        ["""{}""", "", "set"],
        ["""[{"set":{"views":2}}]""", "", "object"],
    ];

    // D-10 — each refused body is re-read: document and revision unchanged.
    [Theory]
    [MemberData(nameof(RefusedPatches))]
    public async Task Patch_OutsideTheGrammar_RefusesByName_AndWritesNothing(string patch, string field, string remedyContains)
    {
        var c = await NewBoxAsync();
        const string original = """{"views":1,"note":"n","address":{"city":"Bergen"}}""";
        await PutAsync(c, "p", original);
        var before = await _client.GetAsync($"{Url(c)}/documents/{TestIds.Of("p")}");
        var etagBefore = before.Headers.ETag?.Tag;
        var bodyBefore = await before.Content.ReadAsStringAsync();

        var response = await _client.PatchAsync($"{Url(c)}/documents/{TestIds.Of("p")}", Json(patch));

        var errorBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, errorBody);
        using (var err = JsonDocument.Parse(errorBody))
        {
            err.RootElement.GetProperty("code").GetString().Should().Be("invalid_parameter");
            err.RootElement.GetProperty("field").GetString().Should().Be(field);
            var explanation = err.RootElement.GetProperty("message").GetString() + " " + err.RootElement.GetProperty("remedy").GetString();
            explanation.Should().ContainEquivalentOf(remedyContains);
        }

        var after = await _client.GetAsync($"{Url(c)}/documents/{TestIds.Of("p")}");
        after.Headers.ETag?.Tag.Should().Be(etagBefore, "a refused PATCH must not bump the revision");
        (await after.Content.ReadAsStringAsync()).Should().Be(bodyBefore);
    }

    // R2.7 — validated before lookup.
    [Fact]
    public async Task Patch_MalformedBody_OnMissingDocument_Is400()
    {
        var c = await NewBoxAsync();
        var response = await _client.PatchAsync($"{Url(c)}/documents/{TestIds.Of("missing")}", Json("""{"inc":{"views":1}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // R2.6 — valid PATCH unchanged, including null meaning present-and-null.
    [Fact]
    public async Task Patch_WithinTheGrammar_BehavesAsBefore()
    {
        var c = await NewBoxAsync();
        await DeclareAsync(c, "ix_note", """[{"path":"note","type":"string"}]""");
        await PutAsync(c, "p", """{"views":1,"note":"n","gone":true}""");

        var response = await _client.PatchAsync($"{Url(c)}/documents/{TestIds.Of("p")}", Json("""{"set":{"views":2,"note":null},"remove":["gone"]}"""));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var doc = JsonDocument.Parse(await _client.GetStringAsync($"{Url(c)}/documents/{TestIds.Of("p")}"));
        doc.RootElement.GetProperty("views").GetInt32().Should().Be(2);
        doc.RootElement.GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);
        doc.RootElement.TryGetProperty("gone", out _).Should().BeFalse();

        (await IdsAsync(c, """{"note":{"exists":true}}""")).Should().Equal("p");
    }
}
