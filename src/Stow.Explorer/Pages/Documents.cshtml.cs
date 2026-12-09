using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Components;
using Stow.Explorer.Rendering;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>
/// The Documents pane (spec 007 R4, R5) on the 007-0 base: one query bar built from <c>_queryable</c>, the body shown
/// as sent, keyset paging, three views, and the editor as a side panel at its own address (<c>?edit=</c>,
/// <c>?new=1</c>, <c>?clone=</c>) so it works as a page.
/// </summary>
public sealed class DocumentsModel : ShellPage
{
    public DocumentsModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    [BindProperty(SupportsGet = true)] public string Db { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Box { get; set; } = "";
    [BindProperty(SupportsGet = true)] public int Take { get; set; } = 25;
    [BindProperty(SupportsGet = true)] public string? After { get; set; }
    /// <summary>The query line (spec 016 R1): a text <c>where</c> (015) or a JSON object, sent as written.</summary>
    [BindProperty(SupportsGet = true)] public string? Where { get; set; }
    // The old address (field, op, value) is read once and redirected to a line (016 R1.2); nothing writes them back.
    [BindProperty(SupportsGet = true)] public string? Field { get; set; }
    [BindProperty(SupportsGet = true)] public string? Op { get; set; }
    [BindProperty(SupportsGet = true)] public string? Value { get; set; }
    [BindProperty(SupportsGet = true)] public string? Sort { get; set; }
    [BindProperty(SupportsGet = true)] public string? Dir { get; set; }
    [BindProperty(SupportsGet = true)] public string? Raw { get; set; }
    [BindProperty(SupportsGet = true)] public bool RawEdited { get; set; }
    [BindProperty(SupportsGet = true)] public bool Count { get; set; }
    /// <summary>table, list or json; part of the address, so part of the tab's state.</summary>
    [BindProperty(SupportsGet = true)] public string V { get; set; } = "table";
    [BindProperty(SupportsGet = true)] public string? Edit { get; set; }
    [BindProperty(SupportsGet = true)] public string? Clone { get; set; }
    [BindProperty(SupportsGet = true)] public bool New { get; set; }

    public QueryableDocumentDto? Queryable { get; private set; }
    public QueryResultDto? Result { get; private set; }
    public ExplainResultDto? Explain { get; private set; }
    public CountResultDto? Counted { get; private set; }
    public List<IndexItemDto> Indexes { get; private set; } = new();
    public List<string> Columns { get; private set; } = new();
    public string Dispatched { get; private set; } = "";
    public string WireMethod { get; private set; } = "GET";
    public string WirePathShown { get; private set; } = "";

    /// <summary>The editor, when the address asks for one.</summary>
    public Editor? EditorOpen { get; private set; }

    public sealed record Editor(string Title, string? Id, string Body, long? Revision, string? Error = null, string? Stored = null);

    public string? RoleHere => Roles.On(Session.WhoAmI, Db);
    public bool CanWrite => Roles.Allows(RoleHere, Roles.Writer);
    public bool CanOwn => Roles.Allows(RoleHere, Roles.Owner);
    public string IdType => Queryable?.Fields.FirstOrDefault(f => f.Name == "id")?.Type ?? "Guid";
    public string ServerUrl => Session.ServerUrl ?? "";

    private static readonly JsonSerializerOptions WireShape = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>This view's address (R1.7): the query, page, view and editor, all as query string.</summary>
    public string Address(string? after = null, string? view = null, bool keepEditor = true) =>
        Addresses.Documents(Db, Box, new Dictionary<string, string?>
        {
            ["v"] = (view ?? V) == "table" ? null : (view ?? V),
            ["take"] = Take == 25 ? null : Take.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["where"] = string.IsNullOrWhiteSpace(Where) ? null : Where, ["sort"] = Sort, ["dir"] = Dir,
            ["raw"] = RawEdited ? Raw : null, ["rawEdited"] = RawEdited ? "true" : null,
            ["count"] = Count ? "true" : null,
            ["after"] = after,
            // Booleans travel as "true": the model binder reads "true"/"false", not "1".
            ["edit"] = keepEditor ? Edit : null, ["clone"] = keepEditor ? Clone : null, ["new"] = keepEditor && New ? "true" : null,
        });

    public string NextHref => Result?.Next is { Length: > 0 } n ? Address(n) : "";
    public string FirstHref => Address(null);
    public string ViewHref(string view) => Address(After, view);
    public string EditorHref(string kind, string? id) => Address(After) is var a
        ? Addresses.Documents(Db, Box, QueryOf(a, kind, id)) : "";

    private Dictionary<string, string?> QueryOf(string address, string kind, string? id)
    {
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(address[(address.IndexOf('?') + 1)..])
            .ToDictionary(p => p.Key, p => (string?)p.Value.ToString());
        q.Remove("edit");
        q.Remove("clone");
        q.Remove("new");
        q[kind] = id ?? "true";
        return q;
    }

    private static readonly string[] IdKeys = ["id", "Id"];

    public string FieldTypeOf(string? field) =>
        (Queryable?.Fields?.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal))?.Type ?? "string").ToLowerInvariant();

    /// <summary>Orders an index serves (007 R5.2): id, and each index's first field in its declared direction.</summary>
    public IEnumerable<(string Field, string Dir)> SortChoices()
    {
        yield return ("id", "asc");
        foreach (var ix in Indexes.Where(i => i.Fields.Count > 0))
        {
            yield return (ix.Fields[0], string.IsNullOrEmpty(ix.Direction) ? "asc" : ix.Direction.ToLowerInvariant());
        }
    }

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrEmpty(Db) || string.IsNullOrEmpty(Box)) return Redirect(Addresses.Server);
        var ct = HttpContext.RequestAborted;
        V = V is "list" or "json" ? V : "table";
        Take = Take is 10 or 25 or 50 or 100 ? Take : 25;
        if (Sort == "id") { Sort = null; Dir = null; }

        var q = await Client.GetQueryableAsync(Db, Box, ct);
        if (q.IsSuccess) Queryable = q.Data; else Refused(q.Error, q.StatusCode, "Reading what the box can answer");

        // An address from before the query line (?field=&op=&value=) is answered by the equivalent line, once (016 R1.2).
        if (!string.IsNullOrEmpty(Field) && !string.IsNullOrEmpty(Op) && string.IsNullOrWhiteSpace(Where))
        {
            Where = LineOf(Field, Op, Value);
            Field = null; Op = null; Value = null;
            return Redirect(Address(After));
        }
        var ix = await Client.GetIndexesAsync(Db, Box, ct);
        if (ix.IsSuccess && ix.Data is { } list) Indexes = list;

        await RunAsync(ct);
        await EditorAsync(ct);

        var facts = new List<string>();
        if (Result?.Items is { } rows)
        {
            facts.Add(rows.Count == 1 ? "1 row" : $"{rows.Count} rows");
            facts.Add(string.IsNullOrEmpty(Result.Next) ? "last page" : "more follow");
        }

        if (Counted is { } c) facts.Add(c.Relation == "gte" ? $"count ≥ {c.Count:N0}" : $"count {c.Count:N0}");
        if (Explain?.Index is { Length: > 0 } index) facts.Add(index == "id" ? "by the primary key" : $"by index {index}");

        EditorStaysOpen = EditorOpen is not null;
        return await PaneAsync("_DocumentsPane", Address(After), $"{Box} · documents", signals, Db, Box, facts);
    }

    private async Task RunAsync(System.Threading.CancellationToken ct)
    {
        var path = $"/v2/dbs/{Db}/boxes/{Box}";
        if (RawEdited && !string.IsNullOrWhiteSpace(Raw))
        {
            // Edited as JSON: sent as written (007 R5.3).
            WireMethod = "POST"; WirePathShown = path + "/_query"; Dispatched = Raw!;
            var res = await Client.ExecuteQueryAsync(Db, Box, Raw!, ct);
            if (res.IsSuccess && res.Data is { } data) Result = data; else Refused(res.Error, res.StatusCode, "The query", Addresses.Indexes(Db, Box), "Indexes");
        }
        else if (!string.IsNullOrWhiteSpace(Where))
        {
            // The line goes as written (016 R1.4): text stays a string for the server to parse (015); a line that
            // begins with `{` is a JSON object, and is refused here, naming the JSON error, when it is not JSON.
            var line = Where!.Trim();
            object? where = line;
            if (line.StartsWith('{'))
            {
                try { where = JsonNodeParse(line); }
                catch (JsonException ex)
                {
                    Notices.Add(Notice.Invalid("The query", $"Not valid JSON, so nothing was sent: {ex.Message}"));
                    return;
                }
            }

            var body = new Dictionary<string, object?>
            {
                ["where"] = where,
                ["take"] = Take,
            };
            if (!string.IsNullOrEmpty(After)) body["after"] = After;
            if (!string.IsNullOrEmpty(Sort) && Sort != "id")
            {
                body["sort"] = new[] { new Dictionary<string, string> { [Sort] = string.IsNullOrEmpty(Dir) ? "asc" : Dir } };
            }

            WireMethod = "POST"; WirePathShown = path + "/_query"; Dispatched = JsonSerializer.Serialize(body, WireShape);
            var res = await Client.ExecuteQueryAsync(Db, Box, body, ct);
            if (res.IsSuccess && res.Data is { } data) Result = data; else Refused(res.Error, res.StatusCode, "The query", Addresses.Indexes(Db, Box), "Indexes");
        }
        else
        {
            WireMethod = "GET"; WirePathShown = path + $"/documents?take={Take}" + (After is null ? "" : "&after=" + Uri.EscapeDataString(After));
            Dispatched = "";
            var res = await Client.GetDocumentsAsync(Db, Box, Take, After, ct);
            if (res.IsSuccess && res.Data is { } data) Result = data; else Refused(res.Error, res.StatusCode, "Listing the documents");
        }

        var explainBody = Dispatched.Length > 0 ? Dispatched : JsonSerializer.Serialize(new { take = Take, after = After }, WireShape);
        var explain = await Client.ExecuteExplainAsync(Db, Box, explainBody, ct);
        if (explain.IsSuccess) Explain = explain.Data;

        if (Count)
        {
            string whereOnly = "{}";
            try
            {
                if (JsonNodeParse(explainBody) is { } node && node["where"] is { } where)
                {
                    whereOnly = new System.Text.Json.Nodes.JsonObject { ["where"] = where.DeepClone() }.ToJsonString();
                }
            }
            catch (JsonException) { }

            var counted = await Client.ExecuteCountAsync(Db, Box, whereOnly, ct);
            if (counted.IsSuccess) Counted = counted.Data; else Refused(counted.Error, counted.StatusCode, "Counting");
        }

        if (Result?.Items is { Count: > 0 } items)
        {
            var cols = new HashSet<string>(StringComparer.Ordinal) { "id" };
            foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
            {
                foreach (var prop in item.EnumerateObject()) cols.Add(prop.Name);
            }

            Columns = cols.OrderBy(c => c == "id" ? "" : c, StringComparer.Ordinal).ToList();
        }
    }

    private static System.Text.Json.Nodes.JsonObject? JsonNodeParse(string json) =>
        System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;

    private async Task EditorAsync(System.Threading.CancellationToken ct)
    {
        if (New)
        {
            EditorOpen ??= new Editor("Insert document", null, "{\n  \n}", null);
        }
        else if (!string.IsNullOrEmpty(Edit) || !string.IsNullOrEmpty(Clone))
        {
            var id = Edit ?? Clone!;
            var doc = await Client.GetDocumentAsync(Db, Box, id, ct);
            if (!doc.IsSuccess || doc.Data is null)
            {
                Refused(doc.Error, doc.StatusCode, $"Reading document {id}");
                return;
            }

            // The editor opens on the stored bytes (…/raw), pretty-printed; the revision comes from the document read.
            var raw = await Client.GetDocumentRawAsync(Db, Box, id, ct);
            var body = Pretty(raw.IsSuccess && raw.Data is { Length: > 0 } ? raw.Data : "{}");
            EditorOpen ??= Edit is not null
                ? new Editor($"Edit …{ValueRenderer.ShortId(id)}", id, body, doc.Data.Revision)
                : new Editor("Clone as a new document", null, StripId(body), null);
        }
    }

    private static string Pretty(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(parsed.RootElement, WireShape);
        }
        catch (JsonException) { return json; }
    }

    private static string StripId(string json)
    {
        try
        {
            var node = JsonNodeParse(json);
            if (node is null) return json;
            foreach (var idKey in IdKeys) node.Remove(idKey);
            return node.ToJsonString(WireShape);
        }
        catch (JsonException) { return json; }
    }

    /// <summary>Insert, or save with If-Match (007 R1.3): a 409 shows the stored version beside the text (R5.6).</summary>
    public async Task<IActionResult> OnPostSaveAsync(string db, string box, string? id, string body, long? revision, [FromSignals] ShellSignals signals)
    {
        Db = db; Box = box;
        if (!SignedIn) return ToConnect();
        var ct = HttpContext.RequestAborted;
        var title = id is null ? "Insert document" : $"Edit …{ValueRenderer.ShortId(id)}";

        if (string.IsNullOrWhiteSpace(body))
        {
            EditorOpen = new Editor(title, id, body ?? "", revision, "The document is empty, so nothing was sent.");
            return await ReopenAsync(id, signals);
        }

        try { using var _ = JsonDocument.Parse(body); }
        catch (JsonException ex)
        {
            EditorOpen = new Editor(title, id, body, revision, $"Not valid JSON, so nothing was sent: {ex.Message}");
            return await ReopenAsync(id, signals);
        }

        if (id is null)
        {
            var res = await Client.CreateDocumentAsync(db, box, body, ct);
            if (!res.IsSuccess)
            {
                Refused(res.Error, res.StatusCode, "Inserting the document");
                EditorOpen = new Editor(title, null, body, null);
                return await ReopenAsync(null, signals);
            }

            Notices.Add(Notice.Success("Document inserted"));
        }
        else
        {
            var res = await Client.SaveDocumentAsync(db, box, id, body, revision?.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            if (!res.IsSuccess)
            {
                Refused(res.Error, res.StatusCode, "Saving the document");
                string? stored = null;
                if (res.StatusCode == 409)
                {
                    var now = await Client.GetDocumentAsync(db, box, id, ct);
                    var nowRaw = await Client.GetDocumentRawAsync(db, box, id, ct);
                    if (now.IsSuccess && now.Data is { } d && nowRaw.IsSuccess)
                    {
                        stored = Pretty(nowRaw.Data ?? "{}");
                        revision = d.Revision;
                    }
                }

                EditorOpen = new Editor(title, id, body, revision, stored is null ? null : "Changed after you opened it. The stored version is beside yours; reload it into the editor, or cancel.", stored);
                return await ReopenAsync(id, signals);
            }

            Notices.Add(Notice.Success($"Document …{ValueRenderer.ShortId(id)} saved"));
        }

        Edit = null; Clone = null; New = false;
        return await OnGetAsync(signals);
    }

    private Task<IActionResult> ReopenAsync(string? id, ShellSignals signals)
    {
        if (id is null) New = true; else Edit = id;
        return OnGetAsync(signals);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string db, string box, string id, long? revision, [FromSignals] ShellSignals signals)
    {
        Db = db; Box = box;
        if (!SignedIn) return ToConnect();
        var res = await Client.DeleteDocumentAsync(db, box, id, revision?.ToString(System.Globalization.CultureInfo.InvariantCulture), HttpContext.RequestAborted);
        if (!res.IsSuccess)
        {
            Refused(res.Error, res.StatusCode, res.StatusCode == 409 ? $"Document …{ValueRenderer.ShortId(id)} changed after this page showed it, so it was not deleted" : "Deleting the document");
        }
        else Notices.Add(Notice.Success($"Document …{ValueRenderer.ShortId(id)} deleted"));
        return await OnGetAsync(signals);
    }

    /// <summary>GET …/documents/{id}/raw: the stored bytes, for Copy JSON (007 R4.6).</summary>
    public async Task<IActionResult> OnGetRawAsync(string db, string box, string id)
    {
        if (!SignedIn) return Unauthorized();
        var res = await Client.GetDocumentRawAsync(db, box, id, HttpContext.RequestAborted);
        return res.IsSuccess ? Content(res.Data ?? "", "application/json") : StatusCode(res.StatusCode == 0 ? 502 : res.StatusCode);
    }

    /// <summary>
    /// The text line for an old <c>field</c>/<c>op</c>/<c>value</c> address (016 R1.2). A value is a bare word unless
    /// it needs quotes: it has spaces or a reserved character, or it is a number meant as text on a string field.
    /// </summary>
    private string LineOf(string field, string op, string? text)
    {
        if (op == "exists") return $"{field} exists {(string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) ? "false" : "true")}";
        var type = FieldTypeOf(field);
        string One(string item)
        {
            var needsQuotes = item.Length == 0
                || item.IndexOfAny([' ', '\t', '(', ')', '[', ']', ',', '"']) >= 0
                || (type == "string" && (double.TryParse(item, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
                    || item.Equals("true", StringComparison.OrdinalIgnoreCase) || item.Equals("false", StringComparison.OrdinalIgnoreCase)));
            return needsQuotes ? JsonSerializer.Serialize(item) : item;
        }

        if (op == "in")
        {
            var items = (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return $"{field} in [{string.Join(", ", items.Select(One))}]";
        }

        return $"{field} {op} {One(text ?? "")}";
    }
}
