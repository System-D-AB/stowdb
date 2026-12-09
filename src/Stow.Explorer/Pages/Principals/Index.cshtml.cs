using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages.Principals;

public sealed class IndexModel : ShellPage
{
    public IndexModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments)
        : base(client, session, shell, fragments) { }

    public List<UserItemDto> Users { get; private set; } = new();
    public List<DatabaseItem> Databases { get; private set; } = new();
    public string? NewlyMintedToken { get; private set; }
    public string? NewlyMintedId { get; private set; }
    public bool IsAdmin => Roles.IsServerAdmin(Session.WhoAmI);

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var ct = HttpContext.RequestAborted;
        var users = await Client.GetUsersAsync(ct);
        if (users.IsSuccess && users.Data is { } u) Users = u;
        else Refused(users.Error, users.StatusCode, "Listing the users");
        var dbs = await Client.GetDatabasesAsync(ct);
        if (dbs.IsSuccess && dbs.Data is { } d) Databases = d;
        return await PaneAsync("_PrincipalsPane", Addresses.Principals, "Principals", signals, principals: true);
    }

    public async Task<IActionResult> OnPostCreateUserAsync(string id, string secret, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var res = await Client.CreateUserAsync(id.Trim(), secret.Trim(), HttpContext.RequestAborted);
        if (res.IsSuccess && res.Data is { } made)
        {
            NewlyMintedId = made.Id;
            NewlyMintedToken = made.Token;
            Notices.Add(Notice.Success($"User {made.Id} created", "The token is shown once, above the list."));
        }
        else Refused(res.Error, res.StatusCode, "Creating the user");
        return await OnGetAsync(signals);
    }

    public async Task<IActionResult> OnPostRevokeUserAsync(string id, string? typed, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        if (!string.Equals(typed, id, StringComparison.Ordinal))
        {
            Notices.Add(Notice.Invalid("Not deleted", $"The name typed did not match {id}."));
            return await OnGetAsync(signals);
        }

        var res = await Client.RevokeUserAsync(id, HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Deleting the user");
        else Notices.Add(Notice.Success($"User {id} deleted"));
        return await OnGetAsync(signals);
    }

    /// <summary>A grant per database as reader, writer or owner; admin exists only on *, so it is granted there (007 R9.2).</summary>
    public async Task<IActionResult> OnPostGrantRoleAsync(string id, string? database, string role, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var target = role == Roles.Admin ? "*" : (database ?? "").Trim();
        var res = await Client.GrantRoleAsync(id.Trim(), target, role.Trim(), HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Granting the role");
        else Notices.Add(Notice.Success($"{role} granted to {id.Trim()} on {target}"));
        return await OnGetAsync(signals);
    }

    public async Task<IActionResult> OnPostRevokeGrantAsync(string id, string database, [FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var res = await Client.RevokeGrantAsync(id, database, HttpContext.RequestAborted);
        if (!res.IsSuccess) Refused(res.Error, res.StatusCode, "Revoking the grant");
        else Notices.Add(Notice.Success($"Grant on {database} revoked from {id}"));
        return await OnGetAsync(signals);
    }
}
