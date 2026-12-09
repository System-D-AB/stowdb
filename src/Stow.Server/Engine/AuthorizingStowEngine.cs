using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Protocol;

namespace Stow.Server.Engine;

/// <summary>
/// Spec 231, the enforcing layer (V56): the <see cref="IStowEngine"/> a request handler receives. It is built per request
/// from the principal and the role <see cref="AccessMiddleware"/> decided, and it opens only databases the caller
/// holds that role on, <b>whatever the handler asks for</b>. A handler that opened another database than its URL names
/// cannot cross databases. Storage never sees a principal (V17, spec 025): the engine it wraps is unchanged.
/// <para>
/// Background services (index builds, metrics, health) hold the engine itself, which handlers cannot resolve.
/// </para>
/// </summary>
public sealed class AuthorizingStowEngine : IStowEngine
{
    private readonly IStowEngine _inner;
    private readonly Principal _principal;
    private readonly StowRole _required;

    public AuthorizingStowEngine(IStowEngine inner, Principal principal, StowRole? requiredRole)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _principal = principal;
        _required = requiredRole ?? StowRole.Reader;
    }

    public string DataDirectory => _inner.DataDirectory;

    public bool IsOpen => _inner.IsOpen;

    public Task CreateDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        RequireServerAdmin("create a database");
        return _inner.CreateDatabaseAsync(name, cancellationToken);
    }

    public Task DropDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        RequireServerAdmin("drop a database");
        return _inner.DropDatabaseAsync(name, cancellationToken);
    }

    /// <summary>Only the databases the caller holds a grant on (231 R2.3); every database for the server admin.</summary>
    public async Task<IReadOnlyList<DatabaseInfo>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        var principal = RequirePrincipal();
        var all = await _inner.ListDatabasesAsync(cancellationToken).ConfigureAwait(false);
        return principal.IsAdmin ? all : all.Where(d => principal.GetRole(d.Name) is not null).ToList();
    }

    /// <summary>No grant → as if the database did not exist; a lower role than the request needs → forbidden.</summary>
    public Task<IStowDatabase> OpenDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        var principal = RequirePrincipal();
        var role = principal.GetRole(name);
        if (role is null)
        {
            throw new DatabaseNotFoundException(name);
        }

        if (role.Value < _required)
        {
            throw new UnauthorizedException(
                $"Database '{name}' needs the {_required.ToString().ToLowerInvariant()} role for this request; this credential holds {role.Value.ToString().ToLowerInvariant()}.");
        }

        return _inner.OpenDatabaseAsync(name, cancellationToken);
    }

    /// <summary>The engine outlives the request: a scoped wrapper never disposes it.</summary>
    public void Dispose()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Principal RequirePrincipal() => _principal ?? throw new UnauthenticatedException();

    private void RequireServerAdmin(string what)
    {
        if (!RequirePrincipal().IsAdmin)
        {
            throw new UnauthorizedException($"Only the server admin may {what}.");
        }
    }
}
