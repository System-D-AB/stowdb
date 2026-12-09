using System;
using System.Collections.Generic;

namespace Stow.Explorer.Services;

/// <summary>
/// Spec 007 R4.2: the caller's role on a database, from <c>_whoami</c>'s grants, and whether it allows an action. The
/// order is the protocol's (<c>reader</c> &lt; <c>writer</c> &lt; <c>owner</c> &lt; <c>admin</c>); the role an action needs
/// is the protocol catalogue's <c>Auth</c> for its endpoint. An action the role does not allow is shown disabled, and the
/// server's refusal still decides.
/// </summary>
public static class Roles
{
    public const string Reader = "reader";
    public const string Writer = "writer";
    public const string Owner = "owner";
    public const string Admin = "admin";

    private static readonly Dictionary<string, int> Order = new(StringComparer.OrdinalIgnoreCase)
    {
        [Reader] = 1,
        [Writer] = 2,
        [Owner] = 3,
        [Admin] = 4,
    };

    /// <summary>The role held on <paramref name="database"/>: a grant on it, or the server admin's on <c>*</c>.</summary>
    public static string? On(WhoAmIResponse? who, string? database)
    {
        if (who?.DatabaseRoles is not { } grants)
        {
            return null;
        }

        if (grants.TryGetValue("*", out var server) && string.Equals(server, Admin, StringComparison.OrdinalIgnoreCase))
        {
            return Admin;
        }

        return database is not null && grants.TryGetValue(database, out var role) ? role : null;
    }

    public static bool IsServerAdmin(WhoAmIResponse? who) =>
        who?.DatabaseRoles is { } grants && grants.TryGetValue("*", out var role) && string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="held"/> is at least <paramref name="needed"/>.</summary>
    public static bool Allows(string? held, string needed) =>
        held is not null && Order.TryGetValue(held, out var h) && Order.TryGetValue(needed, out var n) && h >= n;
}
