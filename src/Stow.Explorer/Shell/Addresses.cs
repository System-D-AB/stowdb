using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.WebUtilities;

namespace Stow.Explorer.Shell;

/// <summary>
/// Spec 007-0 R1.7, design § 5a: the Explorer's own address scheme. One route per pane kind, everything else as query
/// string, so a page model binds <c>db</c>, <c>box</c> and the rest as ordinary parameters. These are browser
/// addresses; the wire path a pane talks to is shown by <c>_WirePath</c>, never put in an <c>href</c>.
/// </summary>
public static class Addresses
{
    public const string Server = "/server";
    public const string Principals = "/principals";
    public const string Operations = "/operations";

    public static string Db(string db) => With("/db", new() { ["db"] = db });

    public static string Documents(string db, string box, IDictionary<string, string?>? query = null)
    {
        var q = new Dictionary<string, string?> { ["db"] = db, ["box"] = box };
        if (query is not null)
        {
            foreach (var (k, v) in query) q[k] = v;
        }

        return With("/documents", q);
    }

    public static string Schema(string db, string box) => With("/schema", new() { ["db"] = db, ["box"] = box });

    public static string Indexes(string db, string box) => With("/indexes", new() { ["db"] = db, ["box"] = box });

    /// <summary>The pane address for a tab: the server pane, a database pane or a stow_box's documents.</summary>
    public static string For(string? db, string? box) =>
        db is null ? Server : box is null ? Db(db) : Documents(db, box);

    public static string With(string path, Dictionary<string, string?> query) =>
        QueryHelpers.AddQueryString(path, query.Where(p => !string.IsNullOrEmpty(p.Value)));

    /// <summary>Only a site-relative address is ever stored or pushed (R2, no open redirects through a tab).</summary>
    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal);
}
