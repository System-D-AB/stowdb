using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Stow.Server.Auth;

/// <summary>
/// Principal kind: User or Node (R3.4, B5).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrincipalKind>))]
public enum PrincipalKind
{
    User = 1,
    Node = 2
}

/// <summary>
/// Authenticated identity carrying name, principal kind, and database-scoped grants (R3.1, R4.1).
/// </summary>
public sealed class Principal
{
    public string Name { get; }
    public PrincipalKind Kind { get; }
    public IReadOnlyDictionary<string, StowRole> Grants { get; }

    public Principal(string name, PrincipalKind kind, IDictionary<string, StowRole> grants)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Kind = kind;
        Grants = new ReadOnlyDictionary<string, StowRole>(grants ?? new Dictionary<string, StowRole>());
    }

    /// <summary>
    /// Checks if this principal holds global system admin rights.
    /// </summary>
    public bool IsAdmin =>
        Grants.TryGetValue("*", out var r) && r == StowRole.Admin;

    /// <summary>
    /// Gets the role granted to this principal for a specific database.
    /// </summary>
    public StowRole? GetRole(string database)
    {
        if (IsAdmin)
            return StowRole.Admin;

        if (string.IsNullOrEmpty(database))
            return null;

        if (Grants.TryGetValue(database, out var role))
            return role;

        return null;
    }
}
