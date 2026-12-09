using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Server.Auth;
using Stow.Server.Engine;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231 R7.1: every endpoint the server maps declares its access, and the declaration is the protocol catalogue's
/// <c>Auth</c> column, in both directions. The server cannot serve a route whose access nobody wrote down, and the
/// document cannot promise an access the server does not enforce.
/// </summary>
public sealed class AccessDeclarationTests
{
    private static readonly string[] NonProtocolRoutes = ["/", "/index.html", "/openapi/{documentName}.json"];

    [Fact]
    public async Task Every_endpoint_declares_the_access_the_catalogue_states()
    {
        var rows = CatalogueAccess.Read().ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var catalogue = rows.ToDictionary(r => r.Key, r => r.Value.Auth, StringComparer.OrdinalIgnoreCase);
        await using var stow = await StowLocal.StartAsync();
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in stow.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var raw = "/" + endpoint.RoutePattern.RawText?.Trim('/');
            if (NonProtocolRoutes.Contains(raw, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var access = endpoint.Metadata.GetMetadata<StowAccess>();
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var key = $"{method.ToUpperInvariant()} {CatalogueAccess.Normalise(raw)}";
                seen.Add(key);
                if (access is null)
                {
                    problems.Add($"{key}: declares no access");
                }
                else if (!catalogue.TryGetValue(key, out var documented))
                {
                    problems.Add($"{key}: not in the catalogue");
                }
                else if (documented != access.CatalogueName)
                {
                    problems.Add($"{key}: declares '{access.CatalogueName}', the catalogue says '{documented}'");
                }
                else if (rows[key].Class != access.ClassName)
                {
                    // Spec 004 R1.5: every route has one class, and it is the catalogue's.
                    problems.Add($"{key}: is a {access.ClassName} route, the catalogue says '{rows[key].Class}'");
                }
            }
        }

        problems.AddRange(catalogue.Keys.Where(k => !seen.Contains(k)).Select(k => $"{k}: in the catalogue, not mapped"));
        problems.Should().BeEmpty();
    }

    /// <summary>R8.2–R8.3: a handler's engine is the per-request guard; the engine itself is not resolvable by handlers.</summary>
    [Fact]
    public async Task Handlers_resolve_the_guard_never_the_engine_itself()
    {
        await using var stow = await StowLocal.StartAsync();
        using var scope = stow.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Stow.Engine.IStowEngine>().Should().BeOfType<AuthorizingStowEngine>();
    }
}
