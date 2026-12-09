using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>The server pane: databases (spec 007 R8.1), on the 007-0 base.</summary>
public sealed class ServerModel : ShellPage
{
    public ServerModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    public List<DatabaseItem> Databases { get; private set; } = new();
    public string ServerUrl => Session.ServerUrl ?? "";
    public bool IsLocal => ShellModel?.IsLocal ?? true;
    public bool IsAdmin => Roles.IsServerAdmin(Session.WhoAmI);

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var res = await Client.GetDatabasesAsync(HttpContext.RequestAborted);
        if (res.IsSuccess && res.Data is { } list) Databases = list;
        else Refused(res.Error, res.StatusCode, "Listing the databases");
        return await PaneAsync("_ServerPane", Addresses.Server, "Databases", signals);
    }

    public async Task<IActionResult> OnPostCreateAsync(string? name, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (string.IsNullOrWhiteSpace(name))
        {
            Notices.Add(Notice.Invalid("Nothing created", "A database needs a name."));
            return await OnGetAsync(signals);
        }

        var res = await Client.CreateDatabaseAsync(name.Trim(), HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Creating the database");
        else Notices.Add(Notice.Success($"Database {name.Trim()} created"));
        return await OnGetAsync(signals);
    }

    public async Task<IActionResult> OnPostDropAsync(string name, string? typed, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (!string.Equals(typed, name, StringComparison.Ordinal))
        {
            Notices.Add(Notice.Invalid("Not dropped", $"The name typed did not match {name}."));
            return await OnGetAsync(signals);
        }

        var res = await Client.DropDatabaseAsync(name, HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Dropping the database");
        else Notices.Add(Notice.Success($"Database {name} dropped"));
        return await OnGetAsync(signals);
    }
}
