namespace Stow.Server.Auth;

/// <summary>
/// Classified database operations for authorization enforcement at engine boundary (R4.4, C3).
/// </summary>
public enum StowOperation
{
    /// <summary>Unclassified operation — DENIED by default (C3, C4).</summary>
    Unclassified = 0,

    /// <summary>Point get by ID (requires Reader, Writer, Owner, or Admin).</summary>
    PointRead = 1,

    /// <summary>Indexed query / scan (requires Reader, Writer, Owner, or Admin).</summary>
    Query = 2,

    /// <summary>Schema capability disclosure (_queryable) (requires Reader, Writer, Owner, or Admin) (R4.6).</summary>
    SchemaRead = 3,

    /// <summary>Insert or update document (requires Writer, Owner, or Admin).</summary>
    Write = 4,

    /// <summary>Delete document (requires Writer, Owner, or Admin).</summary>
    Delete = 5,

    /// <summary>DDL: create/drop stow_box or index (requires Owner or Admin) (R4.3).</summary>
    SchemaWrite = 6,

    /// <summary>System administration: manage credentials, server configuration (requires Admin).</summary>
    SystemAdmin = 8
}
