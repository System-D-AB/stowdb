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
/// The shell's own handlers (spec 007-0 R6): the tree filter, the tab strip from the persisted tabs, closing tabs,
/// dismissing notices, the theme, the palette. Each is a real form or link; with script off it ends in a redirect to
/// the address it was asked from.
/// </summary>
public sealed class ShellActionsModel : ShellPage
{
    public ShellActionsModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    public string? Filter { get; private set; }

    private string Back(string? url) => Addresses.IsLocal(url) ? url! : Addresses.Server;

    /// <summary>GET /shell?handler=Tree&filter=: the tree, filtered on the server (R6.2).</summary>
    public async Task<IActionResult> OnGetTreeAsync(string? filter, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        Filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        var tree = await Shell.TreeAsync(null, null, Filter, false, false, HttpContext.RequestAborted);
        return await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: async () =>
            {
                ViewData["Shell"] = await Shell.BuildAsync("/shell?handler=Tree", signals, null, null, "Tree", treeFilter: Filter, ct: HttpContext.RequestAborted);
                return Page();
            },
            patch: async () => Patch.Ok().Replace(Regions.Target(Regions.Tree), await Fragments.PartialAsync("_Tree", tree)));
    }

    /// <summary>GET /shell?handler=Tabs&url=: the same, by address.</summary>
    public async Task<IActionResult> OnGetTabsAsync(string? url, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var (db, box) = Locate(url);
        var tabs = ShellBuilder.Tabs(signals, db, box, Back(url));
        return await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Redirect(Back(url)),
            patch: async () => Patch.Ok()
                .Replace(Regions.Target(Regions.Tabs), await Fragments.PartialAsync("_TabStrip", tabs))
                .Signals(ShellBuilder.Signal(tabs)));
    }

    /// <summary>GET /shell?handler=Jump&q=: the palette's results, filtered on the server (R6.7).</summary>
    public async Task<IActionResult> OnGetJumpAsync(string? q, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var tree = await Shell.TreeAsync(null, null, string.IsNullOrWhiteSpace(q) ? null : q.Trim(), false, false, HttpContext.RequestAborted);
        return await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Redirect(Addresses.Server),
            patch: async () => Patch.Ok().Replace("#palette-results", await Fragments.PartialAsync("_JumpResults", tree)));
    }

    public Task<IActionResult> OnPostCloseAsync(int index, string? url, [FromSignals] ShellSignals signals) =>
        CloseAsync(url, signals, tabs => tabs.Where((_, i) => i != index).ToList(), index);

    public Task<IActionResult> OnPostCloseOthersAsync(int index, string? url, [FromSignals] ShellSignals signals) =>
        CloseAsync(url, signals, tabs => index >= 0 && index < tabs.Count ? [tabs[index]] : tabs, -1);

    public Task<IActionResult> OnPostCloseAllAsync(string? url, [FromSignals] ShellSignals signals) =>
        CloseAsync(url, signals, _ => new List<OpenTab>(), -1);

    private async Task<IActionResult> CloseAsync(string? url, ShellSignals signals, System.Func<List<OpenTab>, List<OpenTab>> change, int closedIndex)
    {
        if (!SignedIn) return ToConnect();
        var before = ShellBuilder.Normalise(signals.Tabs);
        var (db, box) = Locate(url);
        var selectedBefore = before.FindIndex(t => t.Is(db, box));
        var after = change(before);
        var stillOpen = after.FindIndex(t => t.Is(db, box));

        // The shown pane's tab survived: the strip changes, the pane stays. Otherwise go to a neighbour, or the server.
        if (stillOpen >= 0)
        {
            var view = ShellBuilder.View(after, stillOpen);
            return await Vaxel.Vaxel.PageOrPatch(HttpContext,
                page: () => Redirect(Back(url)),
                patch: async () => Patch.Ok()
                    .Replace(Regions.Target(Regions.Tabs), await Fragments.PartialAsync("_TabStrip", view))
                    .Signals(ShellBuilder.Signal(view)));
        }

        var neighbour = after.Count == 0 ? null : after[System.Math.Clamp(closedIndex < 0 ? 0 : closedIndex - 1, 0, after.Count - 1)];
        var target = neighbour?.Url ?? Addresses.Server;
        return Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Redirect(target),
            patch: () => Patch.Ok().Signals(new { tabs = after, selected = 0 }).Redirect(target));
    }

    /// <summary>POST /shell?handler=Dismiss: an empty notices region.</summary>
    public async Task<IActionResult> OnPostDismissAsync(string? url) =>
        await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Redirect(Back(url)),
            patch: async () => Patch.Ok().Replace(Regions.Target(Regions.Notices), await Fragments.PartialAsync("_Notices", new List<Notice>())));

    /// <summary>POST /shell?handler=Theme: cycles auto → light → dark, as a signal the agent persists; the page branch cannot remember it.</summary>
    public async Task<IActionResult> OnPostThemeAsync(string? url, [FromSignals] ShellSignals signals)
    {
        var next = signals.Theme switch { "light" => "dark", "dark" => "auto", _ => "light" };
        return await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Redirect(Back(url)),
            patch: async () => Patch.Ok()
                .Signals(new { theme = next })
                .Replace(Regions.Target(Regions.Notices), await Fragments.PartialAsync("_Notices", new List<Notice> { Notice.Info($"Theme: {next}") })));
    }

    /// <summary>The database and stow_box an Explorer address names, for the strip (never authority: only what to draw).</summary>
    private static (string? Db, string? Box) Locate(string? url)
    {
        if (!Addresses.IsLocal(url)) return (null, null);
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url!.Contains('?') ? url[url.IndexOf('?')..] : "");
        var db = q.TryGetValue("db", out var d) ? d.ToString() : null;
        var box = q.TryGetValue("box", out var b) ? b.ToString() : null;
        return (string.IsNullOrEmpty(db) ? null : db, string.IsNullOrEmpty(box) ? null : box);
    }
}
