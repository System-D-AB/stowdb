using System;

namespace Stow.Server.Auth;

/// <summary>
/// Authorisation exception thrown when principal does not have permission for operation.
/// </summary>
public sealed class UnauthorizedException : Exception
{
    public UnauthorizedException(string message) : base(message) { }
}

/// <summary>
/// Engine-boundary authorizer interface (R4.4, C3).
/// </summary>
public interface IAuthorizer
{
    bool Authorize(Principal principal, string database, StowOperation operation);
    void EnsureAuthorized(Principal principal, string database, StowOperation operation);
}

/// <summary>
/// Engine-boundary authorizer implementation.
/// Enforces data-level isolation at database granularity (R4.1–R4.6, C3, C4).
/// </summary>
public sealed class Authorizer : IAuthorizer
{
    public bool Authorize(Principal principal, string database, StowOperation operation)
    {
        if (principal == null)
            return false;

        // SystemAdmin role can do any operation across any database
        if (principal.IsAdmin)
            return true;

        // Unclassified operation is DENIED by default (C3, C4)
        if (operation == StowOperation.Unclassified)
            return false;

        // SystemAdmin operation requires global admin
        if (operation == StowOperation.SystemAdmin)
            return false;

        // For database operations, get the role for this specific database
        var role = principal.GetRole(database);
        if (role == null)
            return false;

        return role.Value switch
        {
            StowRole.Admin => true,

            StowRole.Owner => operation switch
            {
                StowOperation.PointRead => true,
                StowOperation.Query => true,
                StowOperation.SchemaRead => true,
                StowOperation.Write => true,
                StowOperation.Delete => true,
                StowOperation.SchemaWrite => true,
                _ => false
            },

            StowRole.Writer => operation switch
            {
                StowOperation.PointRead => true,
                StowOperation.Query => true,
                StowOperation.SchemaRead => true,
                StowOperation.Write => true,
                StowOperation.Delete => true,
                StowOperation.SchemaWrite => false, // R4.3: Writer cannot create or drop boxes/indexes
                _ => false
            },

            StowRole.Reader => operation switch
            {
                StowOperation.PointRead => true,
                StowOperation.Query => true,
                StowOperation.SchemaRead => true, // R4.6: _queryable requires reader
                StowOperation.Write => false,
                StowOperation.Delete => false,
                StowOperation.SchemaWrite => false,
                _ => false
            },

            _ => false
        };
    }

    public void EnsureAuthorized(Principal principal, string database, StowOperation operation)
    {
        if (!Authorize(principal, database, operation))
        {
            throw new UnauthorizedException(
                $"Principal '{principal?.Name ?? "anonymous"}' is not authorized for operation '{operation}' on database '{database ?? "*"}' (R4.4).");
        }
    }
}
