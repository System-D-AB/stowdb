using System.Text.Json.Serialization;

namespace Stow.Server.Auth;

/// <summary>
/// Authorisation roles in StowDB (R4.2).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<StowRole>))]
public enum StowRole
{
    /// <summary>Read only — point reads, queries, and _queryable (schema disclosure).</summary>
    Reader = 1,

    /// <summary>DML only — insert, update, delete, and read. Cannot create or drop indexes or stow_boxes.</summary>
    Writer = 2,

    /// <summary>DDL + DML for a specific database — create/drop stow_boxes and indexes, plus writer permissions.</summary>
    Owner = 3,

    /// <summary>System-wide administrator — all databases, users and grants.</summary>
    Admin = 4
}
