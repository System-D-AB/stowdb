using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 039 — index paths over arrays of objects, over HTTP.
///
/// <para>Every row of requirements § 1 is reproduced here. Two of them were wrong answers delivered as
/// successes (D-15: a scalar path through an array indexed as absent; D-16: a deep element sub-path
/// indexing nothing), two were refusals whose remedy sent the caller nowhere (D-13, D-14). Each
/// refusal's remedy is parsed from the response and executed on a fresh stow_box — the remedy has to
/// be the path that works (R3.4), not advice about one.</para>
/// </summary>
public sealed class Spec039PathGrammarTests : IAsyncLifetime
{
    private StowLocal _stow = null!;
    private HttpClient _client = null!;
    private static int _seq;

    private const string LineItems = """{"items":[{"sku":"S1","qty":2},{"sku":"H7","qty":5}]}""";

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

    private async Task<string> NewBoxAsync()
    {
        var name = $"p{Interlocked.Increment(ref _seq)}";
        var response = await _client.PostAsync("/v2/dbs/default/boxes", Json($$"""{"name":"{{name}}"}"""));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return name;
    }

    private Task<HttpResponseMessage> DeclareAsync(string box, string path, string type, bool isArray)
        => _client.PostAsync($"/v2/dbs/default/boxes/{box}/indexes",
            Json($$"""{"name":"ix","fields":[{"path":"{{path}}","type":"{{type}}","isArray":{{(isArray ? "true" : "false")}}}]}"""));

    private Task<HttpResponseMessage> WriteAsync(string box, string body)
        => _client.PostAsync($"/v2/dbs/default/boxes/{box}/documents", Json(body));

    private async Task<int> CountAsync(string box, string path, string op, string valueJson)
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{box}/_query",
            Json($$$"""{"where":{"field":"{{{path}}}","operator":"{{{op}}}","value":{{{valueJson}}}}}"""));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("items").GetArrayLength();
    }

    private static async Task<(string Code, string Field, string Message, string Remedy, string Body)> ErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        string Get(string p) => doc.RootElement.TryGetProperty(p, out var e) ? e.GetString() : null;
        return (Get("code"), Get("field"), Get("message"), Get("remedy"), body);
    }

    /// <summary>The first quoted path carrying the [] marker — the remedy's machine-usable part.</summary>
    private static string SuggestedPath(string remedy)
    {
        var m = Regex.Match(remedy ?? "", @"'([^']*\[\][^']*)'");
        m.Success.Should().BeTrue($"the remedy must name a working path with the [] marker, got: {remedy}");
        return m.Groups[1].Value;
    }

    /// <summary>R3.4 — execute the remedy on a fresh stow_box: declare the suggested path, write the
    /// same document, and find it.</summary>
    private async Task RemedyWorksAsync(string remedy, string type, string body, string valueJson)
    {
        var path = SuggestedPath(remedy);
        var box = await NewBoxAsync();

        var declared = await DeclareAsync(box, path, type, isArray: true);
        declared.IsSuccessStatusCode.Should().BeTrue(await declared.Content.ReadAsStringAsync());

        var written = await WriteAsync(box, body);
        written.IsSuccessStatusCode.Should().BeTrue(await written.Content.ReadAsStringAsync());

        (await CountAsync(box, path, "contains", valueJson)).Should().Be(1, $"the remedy's path '{path}' must find the document");
    }

    private static void NoInternals(string body) =>
        body.Should().NotContainAny("INTEG_", "RDB$", "_N\"", "_A\"", "SELECT ", "INSERT ", "-803");

    // ---------------------------------------------------------------------------------------------

    // D-15 / R1.1 — was: declared 201, written 200, `eq` found nothing, `exists false` found the document.
    [Fact]
    public async Task D15_ScalarPathThroughAnArray_WriteRefusesByName_AndTheRemedyWorks()
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, "items.sku", "string", isArray: false)).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await WriteAsync(box, LineItems);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (code, field, message, remedy, body) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        field.Should().Be("items.sku");
        message.Should().Contain("'items'");
        SuggestedPath(remedy).Should().Be("items[].sku");
        NoInternals(body);

        (await CountAsync(box, "items.sku", "exists", "false")).Should().Be(0,
            "the refused document must not have been stored and indexed as absent");

        await RemedyWorksAsync(remedy, "string", LineItems, "\"S1\"");
    }

    // D-15 / R1.2 — backfill shares the extractor: a populated stow_box refuses the declaration and
    // leaves no half-declared index.
    [Fact]
    public async Task D15_ScalarPathThroughAnArray_OnPopulatedBox_RefusesTheDeclaration()
    {
        var box = await NewBoxAsync();
        (await WriteAsync(box, LineItems)).IsSuccessStatusCode.Should().BeTrue();

        var response = await DeclareAsync(box, "items.sku", "string", isArray: false);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (code, _, _, remedy, _) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        SuggestedPath(remedy).Should().Be("items[].sku");

        var list = await _client.GetStringAsync($"/v2/dbs/default/boxes/{box}/indexes");
        list.Should().NotContain("items.sku", "a refused declaration leaves nothing behind");
    }

    // D-13 / R3.1–R3.2 — decision D-E refuses this at the write; the refusal now says where the array
    // is instead of calling it nested, and names the working path.
    [Fact]
    public async Task D13_ArrayPathWithoutMarker_RefusalNamesTheArray_AndTheRemedyWorks()
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, "items.sku", "string", isArray: true)).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await WriteAsync(box, LineItems);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (code, _, message, remedy, body) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        message.Should().NotContainEquivalentOf("nested", "one array with a missing marker is not an array inside an array");
        SuggestedPath(remedy).Should().Be("items[].sku");
        NoInternals(body);

        await RemedyWorksAsync(remedy, "string", LineItems, "\"S1\"");
    }

    // D-14 / R3.3 — object elements under a scalar-typed array index.
    [Fact]
    public async Task D14_ObjectElementsUnderAScalarArrayIndex_RemedyNamesAFieldInsideThem_AndWorks()
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, "items", "string", isArray: true)).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await WriteAsync(box, LineItems);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, _, _, remedy, body) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        SuggestedPath(remedy).Should().Be("items[].sku");
        NoInternals(body);

        await RemedyWorksAsync(remedy, "string", LineItems, "\"S1\"");
    }

    // D-16 / R2 — was: declared 201, written 200, matched nothing, not even `exists true`.
    [Fact]
    public async Task D16_DeepElementSubPath_IndexesAndAnswers()
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, "items[].product.sku", "string", isArray: true)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await WriteAsync(box, """{"items":[{"product":{"sku":"S1"}},{"product":{"sku":"H7"}}]}""")).IsSuccessStatusCode.Should().BeTrue();
        (await WriteAsync(box, """{"items":[{"product":{"sku":"Z9"}}]}""")).IsSuccessStatusCode.Should().BeTrue();

        (await CountAsync(box, "items[].product.sku", "contains", "\"S1\"")).Should().Be(1);
        (await CountAsync(box, "items[].product.sku", "contains", "\"Z9\"")).Should().Be(1);
        (await CountAsync(box, "items[].product.sku", "contains", "\"NOPE\"")).Should().Be(0);
        (await CountAsync(box, "items[].product.sku", "exists", "true")).Should().Be(2);
    }

    // R2.2 — the element sub-path reaching another array is an array inside an array.
    [Fact]
    public async Task ElementSubPathReachingAnArray_IsRefusedAsNested()
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, "items[].variants.sku", "string", isArray: true)).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await WriteAsync(box, """{"items":[{"variants":[{"sku":"S1"}]}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (code, _, _, remedy, body) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        remedy.Should().NotBeNullOrWhiteSpace();
        NoInternals(body);
    }

    // Requirements § 1 "must stay so" — the shapes that already worked keep working.
    [Theory]
    [InlineData("items[].sku", "string", false, LineItems, "contains", "\"S1\"")]
    [InlineData("items[].qty", "number", false, LineItems, "contains", "5")]
    [InlineData("order.items[].sku", "string", false, """{"order":{"items":[{"sku":"S1"}]}}""", "contains", "\"S1\"")]
    [InlineData("items.sku", "string", true, """{"items":{"sku":"S1"}}""", "eq", "\"S1\"")]
    [InlineData("items.sku", "string", false, """{"items":{"sku":["S1","H7"]}}""", "contains", "\"S1\"")]
    public async Task LegitimateShapes_StillAnswer(string path, string type, bool scalar, string body, string op, string valueJson)
    {
        var box = await NewBoxAsync();
        (await DeclareAsync(box, path, type, isArray: !scalar)).StatusCode.Should().Be(HttpStatusCode.Created);

        var written = await WriteAsync(box, body);
        written.IsSuccessStatusCode.Should().BeTrue(await written.Content.ReadAsStringAsync());

        (await CountAsync(box, path, op, valueJson)).Should().Be(1);
    }
}
