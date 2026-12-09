using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>The Schema pane (spec 007 R6): the observed shape beside what is queryable, as a view of its own.</summary>
public sealed class SchemaModel : ShellPage
{
    public SchemaModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    [BindProperty(SupportsGet = true)] public string Db { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Box { get; set; } = "";

    public ShapeDocumentDto? Shape { get; private set; }
    public QueryableDocumentDto? Queryable { get; private set; }
    public int IndexCount { get; private set; }
    public string IdType => Queryable?.Fields.FirstOrDefault(f => f.Name == "id")?.Type ?? "Guid";

    public sealed record Row(string Path, string Parent, string Leaf, int Present, int Nulls, List<(string Type, int Count)> Types, string? Index, string? Operators);

    public List<Row> Rows { get; private set; } = new();

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrEmpty(Db) || string.IsNullOrEmpty(Box)) return Redirect(Addresses.Server);
        var ct = HttpContext.RequestAborted;

        var q = await Client.GetQueryableAsync(Db, Box, ct);
        if (q.IsSuccess) Queryable = q.Data;
        var s = await Client.GetShapeAsync(Db, Box, ct);
        if (s.IsSuccess) Shape = s.Data; else Refused(s.Error, s.StatusCode, "Reading the shape");
        var ix = await Client.GetIndexesAsync(Db, Box, ct);
        if (ix.IsSuccess && ix.Data is { } list) IndexCount = list.Count;

        if (Shape is { } shape)
        {
            foreach (var (path, field) in shape.Fields.OrderBy(f => f.Key, System.StringComparer.Ordinal))
            {
                var dot = path.LastIndexOf('.');
                var nulls = field.Types.TryGetValue("null", out var n) ? n : 0;
                var types = field.Types.Where(t => t.Key != "null").OrderByDescending(t => t.Value).Select(t => (t.Key, t.Value)).ToList();
                var queryable = Queryable?.Fields.FirstOrDefault(f => f.Name == path);
                var index = queryable is null ? null : (Queryable?.Indexes.FirstOrDefault(i => i.Fields.Count > 0 && i.Fields[0] == path)?.Name ?? (path == "id" ? "id" : null));
                Rows.Add(new Row(path, dot > 0 ? path[..(dot + 1)] : "", dot > 0 ? path[(dot + 1)..] : path, field.Present, nulls, types,
                    queryable is null ? null : index ?? "indexed", queryable is null ? null : string.Join(", ", queryable.Operators)));
            }
        }

        return await PaneAsync("_SchemaPane", Addresses.Schema(Db, Box), $"{Box} · schema", signals, Db, Box,
            Shape is null ? null : [$"sampled {Shape.SampleSize:N0} documents"]);
    }
}
