using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>The database pane: its stow_boxes (spec 007 R8.2), on the 007-0 base.</summary>
public sealed class DbModel : ShellPage
{
    public DbModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    [BindProperty(SupportsGet = true)]
    public string Db { get; set; } = "";

    public List<BoxItem> Boxes { get; private set; } = new();
    public string? RoleHere => Roles.On(Session.WhoAmI, Db);
    public bool CanOwn => Roles.Allows(RoleHere, Roles.Owner);

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrEmpty(Db)) return Redirect(Addresses.Server);

        var res = await Client.GetBoxesAsync(Db, HttpContext.RequestAborted);
        if (res.IsSuccess && res.Data is { } list) Boxes = list;
        else Refused(res.Error, res.StatusCode, $"Listing the boxes of {Db}");
        return await PaneAsync("_DbPane", Addresses.Db(Db), Db, signals, db: Db);
    }

    public async Task<IActionResult> OnPostCreateAsync(string db, string? name, string? idType, [FromSignals] ShellSignals signals)
    {
        Db = db;
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrWhiteSpace(name))
        {
            Notices.Add(Notice.Invalid("Nothing created", "A box needs a name."));
            return await OnGetAsync(signals);
        }

        // The client's CreateBoxAsync takes the name only today; the id type is the client's default (Guid). Recorded in tasks.md.
        var res = await Client.CreateBoxAsync(db, name.Trim(), HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Creating the box");
        else Notices.Add(Notice.Success($"Box {name.Trim()} created"));
        return await OnGetAsync(signals);
    }

    public async Task<IActionResult> OnPostDropAsync(string db, string name, string? typed, [FromSignals] ShellSignals signals)
    {
        Db = db;
        if (!SignedIn) return ToConnect();
        if (!string.Equals(typed, name, StringComparison.Ordinal))
        {
            Notices.Add(Notice.Invalid("Not dropped", $"The name typed did not match {name}."));
            return await OnGetAsync(signals);
        }

        var res = await Client.DropBoxAsync(db, name, HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Dropping the box");
        else Notices.Add(Notice.Success($"Box {name} dropped"));
        return await OnGetAsync(signals);
    }
}
