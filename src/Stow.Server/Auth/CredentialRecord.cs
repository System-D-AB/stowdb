using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Server.Auth;

/// <summary>
/// Stored credential record in the catalog CF (R3.2, R4.5, C38).
/// Keys in catalog CF: auth|cred|{id}
/// </summary>
public sealed class CredentialRecord
{
    public string Id { get; set; }
    public PrincipalKind Kind { get; set; } = PrincipalKind.User;
    public byte[] Salt { get; set; }
    public byte[] Hash { get; set; }

    /// <summary>How <see cref="Hash"/> was made (V57). A record created now is the current scheme.</summary>
    public string HashScheme { get; set; } = TokenHasher.CurrentScheme;
    public Dictionary<string, StowRole> Grants { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Principal ToPrincipal()
    {
        return new Principal(Id, Kind, Grants);
    }
}

