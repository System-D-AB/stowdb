using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Explorer.Services;

namespace Stow.Explorer.Shell;

/// <summary>
/// Builds the shell's model for a request: the tree from what the caller may open (server-filtered, R6.2), and the
/// tab strip from the <see cref="ShellSignals"/> the client sent plus the address being shown (R6.3). The server
/// stores nothing between requests (R1.4).
/// </summary>
public sealed class ShellBuilder
{
    private readonly StowApiClient _client;
    private readonly ExplorerSession _session;

    public ShellBuilder(StowApiClient client, ExplorerSession session)
    {
        _client = client;
        _session = session;
    }

    public async Task<ShellModel> BuildAsync(
        string address,
        ShellSignals? signals,
        string? db,
        string? box,
        string title,
        IReadOnlyList<string>? status = null,
        string? treeFilter = null,
        bool principals = false,
        bool operations = false,
        bool anotherTab = false,
        CancellationToken ct = default)
    {
        var tree = await TreeAsync(db, box, treeFilter, principals, operations, ct);
        var tabs = Tabs(signals, db, box, address, anotherTab);
        return new ShellModel
        {
            ServerUrl = _session.ServerUrl ?? "",
            Who = _session.WhoAmI,
            Tree = tree,
            Tabs = tabs,
            Address = address,
            Title = title,
            Db = db,
            Box = box,
            StatusFacts = status ?? [],
        };
    }

    public async Task<TreeModel> TreeAsync(string? db, string? box, string? filter, bool principals, bool operations, CancellationToken ct)
    {
        var databases = new List<TreeDatabase>();
        var dbRes = await _client.GetDatabasesAsync(ct);
        if (dbRes.IsSuccess && dbRes.Data is { } list)
        {
            foreach (var item in list.OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                List<BoxItem>? boxes = null;
                var expanded = string.Equals(item.Name, db, StringComparison.Ordinal);
                if (expanded || !string.IsNullOrEmpty(filter))
                {
                    var boxRes = await _client.GetBoxesAsync(item.Name, ct);
                    boxes = boxRes.IsSuccess && boxRes.Data is { } b ? b : new List<BoxItem>();
                }

                if (!string.IsNullOrEmpty(filter))
                {
                    // The filter is applied here, over the same model the tree shows (design § 5), never on the client.
                    var dbMatches = item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
                    boxes = boxes!.Where(x => dbMatches || x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (!dbMatches && boxes.Count == 0) continue;
                }

                databases.Add(new TreeDatabase { Name = item.Name, IsInternal = item.IsInternal, Boxes = boxes });
            }
        }

        return new TreeModel
        {
            ServerUrl = _session.ServerUrl ?? "",
            Databases = databases,
            SelectedDb = db,
            SelectedBox = box,
            ServerSelected = db is null && !principals && !operations,
            Filter = filter,
            PrincipalsSelected = principals,
            OperationsSelected = operations,
        };
    }

    /// <summary>The children of one database, for a lazy expand.</summary>
    public async Task<TreeDatabase> DatabaseNodeAsync(string db, CancellationToken ct)
    {
        var boxRes = await _client.GetBoxesAsync(db, ct);
        return new TreeDatabase { Name = db, Boxes = boxRes.IsSuccess && boxRes.Data is { } b ? b : new List<BoxItem>() };
    }

    /// <summary>
    /// The strip from the signal's tabs with the shown address upserted into the selected tab (R6.3). A full page
    /// load has no signals, so it shows the one tab the address names; the agent then asks for the strip again
    /// with its persisted tabs.
    /// </summary>
    public static TabsModel Tabs(ShellSignals? signals, string? db, string? box, string address, bool another = false)
    {
        var tabs = Normalise(signals?.Tabs);
        var existing = another ? -1 : tabs.FindIndex(t => t.Is(db, box));
        int selected;
        if (existing >= 0)
        {
            // The stow_box is already open: select its tab and remember the address it now shows.
            selected = existing;
            tabs[selected] = tabs[selected] with { Url = address };
        }
        else if (!another && tabs.Count > 0)
        {
            // Open here (R6.3): the selected tab shows the new view.
            selected = Math.Clamp(signals?.Selected ?? 0, 0, tabs.Count - 1);
            tabs[selected] = new OpenTab(db, box, address);
        }
        else if (tabs.Count < MaxTabs)
        {
            tabs.Add(new OpenTab(db, box, address));
            selected = tabs.Count - 1;
        }
        else
        {
            // At the cap (design § 11): the newest tab is replaced rather than a twenty-first added.
            tabs[^1] = new OpenTab(db, box, address);
            selected = tabs.Count - 1;
        }

        return View(tabs, selected);
    }

    public static TabsModel View(List<OpenTab> tabs, int selected)
    {
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        var views = new List<TabView>();
        for (var i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            ordinals[t.Key] = ordinals.TryGetValue(t.Key, out var n) ? n + 1 : 1;
            var (title, subtitle) = t.Db is null ? ("Server", "") : t.Box is null ? (t.Db, "") : (t.Box, t.Db + " ›");
            views.Add(new TabView(t, i == selected, ordinals[t.Key], title, subtitle));
        }

        return new TabsModel { Tabs = views };
    }

    /// <summary>Signals are user input: drop anything malformed, cap the count (design § 11), keep only local addresses.</summary>
    public static List<OpenTab> Normalise(IEnumerable<OpenTab>? tabs) =>
        (tabs ?? [])
            .Where(t => t is not null && Addresses.IsLocal(t.Url) && (t.Db is not null || t.Box is null))
            .Take(MaxTabs)
            .ToList();

    public const int MaxTabs = 20;

    public static List<OpenTab> ToSignal(TabsModel model) => model.Tabs.Select(v => v.Tab).ToList();

    public static int SelectedOf(TabsModel model) => Math.Max(0, model.Tabs.FindIndex(v => v.Selected));

    /// <summary>The signal patch that keeps the client's tabs in step with the strip just rendered.</summary>
    public static object Signal(TabsModel model) => new { tabs = ToSignal(model), selected = SelectedOf(model) };

    /// <summary>As <see cref="Signal(TabsModel)"/>, and clears the unsent-draft mark unless an editor is still open.</summary>
    public static object Signal(TabsModel model, bool editorOpen) => editorOpen
        ? Signal(model)
        : new { tabs = ToSignal(model), selected = SelectedOf(model), draftDirty = false };
}
