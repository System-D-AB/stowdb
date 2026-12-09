using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Vaxel;

namespace Stow.Explorer.Shell;

/// <summary>
/// The base of every signed-in page (spec 007-0 design § 2, "how to build a screen"). A page model reads the API,
/// fills its properties, and returns <see cref="PaneAsync"/>: as a full page the layout draws the shell around the
/// pane partial; as a patch the same partial goes into <c>#pane</c> with the tree, tabs, notices and status
/// re-rendered from the same models (R1.5). Refusals are collected in <see cref="Notices"/> and rendered by the shell
/// (R1.6).
/// </summary>
public abstract class ShellPage : PageModel
{
    protected ShellPage(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
    {
        Client = client;
        Session = session;
        Shell = shell;
        Fragments = fragments;
    }

    protected StowApiClient Client { get; }
    protected ExplorerSession Session { get; }
    protected ShellBuilder Shell { get; }
    protected IFragmentComposer Fragments { get; }

    /// <summary>Notices for this response: refusals and outcomes, oldest first.</summary>
    public List<Notice> Notices { get; } = new();

    /// <summary>The shell as built for this response; the layout reads it.</summary>
    public ShellModel? ShellModel { get; private set; }

    /// <summary>The partial that is this page's pane, rendered by the layout and by the patch alike.</summary>
    public string PanePartial { get; private set; } = "";

    protected bool SignedIn => Session.IsAuthenticated;

    /// <summary>Set by a pane that renders an open editor, so the unsent-draft mark is not cleared by its patch.</summary>
    protected bool EditorStaysOpen { get; set; }

    protected IActionResult ToConnect() => RedirectToPage("/Connect");

    protected void Refused(ErrorEnvelope? error, int status, string what, string? linkHref = null, string? linkText = null) =>
        Notices.Add(Notice.Refusal(error, status, what, linkHref, linkText));

    /// <summary>
    /// Renders this page's pane: the whole page on a browser navigation, the regions as a patch when the agent asked.
    /// <paramref name="address"/> is the Explorer address this view lives at (R1.7); it is pushed to history on a patch.
    /// </summary>
    protected async Task<IActionResult> PaneAsync(
        string panePartial,
        string address,
        string title,
        ShellSignals? signals,
        string? db = null,
        string? box = null,
        IReadOnlyList<string>? status = null,
        bool principals = false,
        bool operations = false)
    {
        Session.Touch();
        PanePartial = panePartial;
        // ?newtab=1 on any pane address opens it in another tab (R6.3: Open in new tab, Duplicate); the address pushed never carries it.
        var another = string.Equals(Request.Query["newtab"], "1", System.StringComparison.Ordinal);
        ShellModel = await Shell.BuildAsync(address, signals, db, box, title, status, treeFilter: null, principals, operations, another, HttpContext.RequestAborted);
        ViewData["Shell"] = ShellModel;
        ViewData["Notices"] = Notices;
        ViewData["Title"] = title;

        return await Vaxel.Vaxel.PageOrPatch(HttpContext,
            page: () => Page(),
            patch: async () =>
            {
                var worst = Notices.Select(n => n.Status).DefaultIfEmpty(0).Max();
                var patch = worst >= 400 ? Patch.Status(worst) : Patch.Ok();
                // On Back/Forward the agent re-requests the restored address (VX-History: restore); pushing it again
                // would discard the forward entry, so the address is pushed only for a navigation the user made.
                var restoring = HttpContext.RequestServices.GetRequiredService<IVaxelRequest>().IsHistoryRestore;
                patch = patch
                    .Replace(Regions.Target(Regions.Pane), await Fragments.PartialAsync(panePartial, this))
                    .Replace(Regions.Target(Regions.Tree), await Fragments.PartialAsync("_Tree", ShellModel.Tree))
                    .Replace(Regions.Target(Regions.Tabs), await Fragments.PartialAsync("_TabStrip", ShellModel.Tabs))
                    .Replace(Regions.Target(Regions.Notices), await Fragments.PartialAsync("_Notices", Notices))
                    .Replace(Regions.Target(Regions.Status), await Fragments.PartialAsync("_Status", ShellModel))
                    .Signals(ShellBuilder.Signal(ShellModel.Tabs, EditorStaysOpen))
                    .Title(title + " · StowDB Explorer");
                return restoring ? patch : patch.PushUrl(address);
            });
    }
}
