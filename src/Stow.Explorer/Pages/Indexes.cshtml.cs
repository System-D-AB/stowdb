using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>
/// The Indexes pane (spec 007 R7): definitions joined to what each answers, one Create entry point as a side panel
/// at <c>?create=1</c>, drop with the capability-loss named.
/// </summary>
public sealed class IndexesModel : ShellPage
{
    private readonly IndexBuildWatcher _watcher;

    public IndexesModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments, IndexBuildWatcher watcher)
        : base(client, session, shell, fragments)
    {
        _watcher = watcher;
    }

    [BindProperty(SupportsGet = true)] public string Db { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Box { get; set; } = "";
    [BindProperty(SupportsGet = true)] public bool Create { get; set; }
    /// <summary>How many field rows the create form shows; "Add field" is a link to one more (no script needed).</summary>
    [BindProperty(SupportsGet = true)] public int Fields { get; set; } = 1;

    public List<IndexItemDto> Indexes { get; private set; } = new();
    public QueryableDocumentDto? Queryable { get; private set; }
    public ShapeDocumentDto? Shape { get; private set; }
    public string IdType => Queryable?.Fields.FirstOrDefault(f => f.Name == "id")?.Type ?? "Guid";
    public bool CanOwn => Roles.Allows(Roles.On(Session.WhoAmI, Db), Roles.Owner);

    /// <summary>The form's state after a refusal, so what was typed is not lost.</summary>
    public Dictionary<string, string> Draft { get; } = new();

    public string Address(bool? create = null, int? fields = null) => Addresses.With("/indexes", new()
    {
        ["db"] = Db, ["box"] = Box,
        ["create"] = (create ?? Create) ? "true" : null,
        ["fields"] = (create ?? Create) && (fields ?? Fields) > 1 ? (fields ?? Fields).ToString() : null,
    });

    public IEnumerable<string> ShapePaths => Shape?.Fields.Keys.OrderBy(k => k, StringComparer.Ordinal) ?? Enumerable.Empty<string>();

    /// <summary>What <c>_queryable</c> says this index answers (007 R7.1).</summary>
    public string Answers(IndexItemDto ix)
    {
        var lead = ix.Fields.FirstOrDefault();
        var field = Queryable?.Fields.FirstOrDefault(f => f.Name == lead);
        return field is null ? (ix.State.Equals("Ready", StringComparison.OrdinalIgnoreCase) ? "—" : "waits for the build") : string.Join(", ", field.Operators);
    }

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrEmpty(Db) || string.IsNullOrEmpty(Box)) return Redirect(Addresses.Server);
        Fields = Math.Clamp(Fields, 1, 8);
        var ct = HttpContext.RequestAborted;
        var ix = await Client.GetIndexesAsync(Db, Box, ct);
        if (ix.IsSuccess && ix.Data is { } list) Indexes = list; else Refused(ix.Error, ix.StatusCode, "Listing the indexes");
        var q = await Client.GetQueryableAsync(Db, Box, ct);
        if (q.IsSuccess) Queryable = q.Data;
        foreach (var building in Indexes.Where(i => !i.State.Equals("Ready", StringComparison.OrdinalIgnoreCase)))
        {
            await _watcher.WatchAsync(Session.Principal, Session.ServerUrl, Session.Token, Db, Box, building.Name, ct);
        }
        if (Create)
        {
            var s = await Client.GetShapeAsync(Db, Box, ct);
            if (s.IsSuccess) Shape = s.Data;
        }

        return await PaneAsync("_IndexesPane", Address(), $"{Box} · indexes", signals, Db, Box, [$"{Indexes.Count} indexes"]);
    }

    public async Task<IActionResult> OnPostCreateAsync(string db, string box, string? indexName, string[] fieldPaths, string[] fieldTypes, string? kind, string? direction, bool unique, bool ignoreCase, [FromSignals] ShellSignals signals)
    {
        Db = db; Box = box;
        if (!SignedIn) return ToConnect();

        var fields = new List<object>();
        for (var i = 0; i < fieldPaths.Length; i++)
        {
            var p = fieldPaths[i]?.Trim();
            if (string.IsNullOrEmpty(p)) continue;
            var t = i < fieldTypes.Length && !string.IsNullOrWhiteSpace(fieldTypes[i]) ? fieldTypes[i].Trim() : "string";
            fields.Add(new { path = p, type = t });
        }

        if (fields.Count == 0)
        {
            Notices.Add(Notice.Invalid("Nothing declared", "Name at least one field to index."));
            Create = true;
            return await OnGetAsync(signals);
        }

        // A blank name is named as the client names one (spec 013): ix_ and the paths, with . and [] written as _.
        var name = !string.IsNullOrWhiteSpace(indexName)
            ? indexName.Trim()
            : "ix_" + string.Join("_", fieldPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => PathToNamePart(p.Trim())));

        var req = new
        {
            name,
            fields,
            kind = string.IsNullOrWhiteSpace(kind) ? "equality" : kind,
            direction = string.IsNullOrWhiteSpace(direction) ? "asc" : direction,
            unique,
            ignoreCase,
        };
        var res = await Client.CreateIndexAsync(db, box, req, HttpContext.RequestAborted);
        if (!res.IsSuccess)
        {
            Refused(res.Error, res.StatusCode, "Creating the index");
            Create = true;
            Fields = Math.Max(1, fieldPaths.Length);
            Draft["indexName"] = indexName ?? "";
            for (var i = 0; i < fieldPaths.Length; i++) { Draft[$"path{i}"] = fieldPaths[i] ?? ""; Draft[$"type{i}"] = i < fieldTypes.Length ? fieldTypes[i] : "string"; }
            Draft["kind"] = kind ?? "equality"; Draft["direction"] = direction ?? "asc";
            return await OnGetAsync(signals);
        }

        Notices.Add(Notice.Success($"Index {name} declared", res.StatusCode == 202 ? "It is building; the list shows its progress." : null));
        await _watcher.WatchAsync(Session.Principal, Session.ServerUrl, Session.Token, Db, Box, name, HttpContext.RequestAborted);
        Create = false;
        return await OnGetAsync(signals);
    }

    /// <summary><c>home.city</c> → <c>home_city</c>, <c>tags[]</c> → <c>tags</c>.</summary>
    private static string PathToNamePart(string path) =>
        path.Replace(".", "_").Replace("[]", "");

    public async Task<IActionResult> OnPostDropAsync(string db, string box, string name, [FromSignals] ShellSignals signals)
    {
        Db = db; Box = box;
        if (!SignedIn) return ToConnect();
        var res = await Client.DropIndexAsync(db, box, name, HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Dropping the index");
        else Notices.Add(Notice.Success($"Index {name} dropped"));
        return await OnGetAsync(signals);
    }
}
