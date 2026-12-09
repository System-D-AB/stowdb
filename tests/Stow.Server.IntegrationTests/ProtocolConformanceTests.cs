using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Validates: v2-006 R1.2, tasks A2 and A3.**
///
/// `STOW-PROTOCOL.md` is only authoritative if something enforces it. These tests parse the
/// catalogue and check a running server **in both directions**:
///
/// 1. **Documented → exists** (A2). Every documented endpoint answers.
/// 2. **Exists → documented** (A3). Every route the server exposes appears in the file.
///    **An undocumented route fails the build.**
///
/// Direction 2 is the one that carries the weight. Direction 1 alone would be satisfied by a
/// protocol file written *after* the endpoints — a transcription of whatever was built, which
/// is exactly what this discipline exists to prevent. Only direction 2 makes the file a
/// contract the server must satisfy rather than a description of it.
///
/// **Conformance Scope Note (Spec 021 B7, F11.2)**: This test verifies endpoint routes and HTTP methods.
/// It does not exhaustively validate request body / query parameter schemas (e.g. `sort`, `select`).
/// Detailed request parameter constraints are enforced by endpoint integration tests and documented in `STOW-PROTOCOL.md`.
/// </summary>
public sealed class ProtocolConformanceTests
{
    /// <summary>
    /// Routes deliberately outside the protocol contract.
    ///
    /// The explorer's static assets are **UI hosting, not protocol** — served on a separate
    /// listener, and as of V22 belonging to a separate application entirely. This list exists
    /// so the exclusion is explicit and reviewable; anything not named here must be documented.
    /// </summary>
    private static readonly string[] NonProtocolRoutes =
    {
        "/",            // explorer SPA shell
        "/index.html",  // explorer SPA shell
        "/openapi/{documentName}.json", // the generated document itself
    };

    private static string ProtocolFilePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Stow.slnx")))
            dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root must be locatable to read the protocol file");
        return Path.Combine(dir!, "engineering", "STOW-PROTOCOL.md");
    }

    /// <summary>
    /// Extracts the catalogue rows between the fences. Parsing a fenced region rather than
    /// "every table in the file" means prose tables cannot accidentally become contract.
    /// </summary>
    internal static IReadOnlyList<(string Method, string Path)> ParseCatalogue(string markdown)
    {
        const string begin = "<!-- BEGIN ENDPOINT CATALOGUE -->";
        const string end = "<!-- END ENDPOINT CATALOGUE -->";

        var from = markdown.IndexOf(begin, StringComparison.Ordinal);
        var to = markdown.IndexOf(end, StringComparison.Ordinal);
        from.Should().BeGreaterThan(-1, "the catalogue must be fenced so the parser is unambiguous");
        to.Should().BeGreaterThan(from);

        var body = markdown[(from + begin.Length)..to];
        var rows = new List<(string, string)>();

        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('|')) continue;
            if (trimmed.StartsWith("|---", StringComparison.Ordinal)) continue;

            var cells = trimmed.Trim('|').Split('|');
            if (cells.Length < 2) continue;

            var method = cells[0].Trim().Trim('`', ' ');
            var path = cells[1].Trim().Trim('`', ' ');

            if (method.Equals("Method", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(method) || !path.StartsWith('/')) continue;

            rows.Add((method.ToUpperInvariant(), path));
        }

        return rows;
    }

    /// <summary>Normalises `{id}`-style parameters so both sides compare on shape, not names.</summary>
    private static string Normalise(string path)
    {
        var p = Regex.Replace(path, @"\{[^}]*\}", "{}");
        p = "/" + p.Trim('/');
        return p;
    }

    [Fact]
    public void Catalogue_is_parseable_and_not_empty()
    {
        var rows = ParseCatalogue(File.ReadAllText(ProtocolFilePath()));

        rows.Should().NotBeEmpty("an empty catalogue would make both conformance directions vacuous");
        rows.Should().OnlyHaveUniqueItems("a duplicated row means two definitions of one endpoint");
    }

    /// <summary>**A2 — documented → exists.**</summary>
    [Fact]
    public async Task Every_documented_endpoint_answers_on_a_running_server()
    {
        var rows = ParseCatalogue(File.ReadAllText(ProtocolFilePath()));

        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateClient();

        var missing = new List<string>();

        foreach (var (method, path) in rows)
        {
            if (method != "GET") continue;           // Groups C-F add the mutating verbs
            if (path.Contains('{')) continue;        // parameterised paths need fixtures; C onward

            using var response = await client.GetAsync(path);

            // Anything except "no such route" proves the endpoint exists. A 401 or 503 is the
            // endpoint answering; only 404 means it is absent.
            if (response.StatusCode == HttpStatusCode.NotFound)
                missing.Add($"{method} {path}");
        }

        missing.Should().BeEmpty(
            "every endpoint documented in STOW-PROTOCOL.md must exist on a running server (R1.2)");
    }

    /// <summary>
    /// **A3 — exists → documented.** The direction that prevents undocumented surface.
    /// </summary>
    [Fact]
    public async Task Every_route_the_server_exposes_is_documented()
    {
        var documented = ParseCatalogue(File.ReadAllText(ProtocolFilePath()))
            .Select(r => $"{r.Method} {Normalise(r.Path)}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using var stow = await StowLocal.StartAsync();

        var dataSource = stow.Services.GetRequiredService<EndpointDataSource>();
        var undocumented = new List<string>();

        foreach (var endpoint in dataSource.Endpoints.OfType<RouteEndpoint>())
        {
            var raw = "/" + endpoint.RoutePattern.RawText?.Trim('/');
            if (NonProtocolRoutes.Contains(raw, StringComparer.OrdinalIgnoreCase)) continue;

            var methods = endpoint.Metadata
                .GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods
                ?? new[] { "GET" };

            foreach (var method in methods)
            {
                var key = $"{method.ToUpperInvariant()} {Normalise(raw)}";
                if (!documented.Contains(key))
                    undocumented.Add(key);
            }
        }

        undocumented.Should().BeEmpty(
            "every endpoint the server exposes must appear in STOW-PROTOCOL.md (R1.2). "
            + "An undocumented route is surface no client can discover and no conformance test "
            + "can check — add it to the catalogue in the same change that adds the endpoint.");
    }

    /// <summary>**A5 — capabilities answers unauthenticated, so a version mismatch fails fast.**</summary>
    [Fact]
    public async Task Capabilities_answers_without_a_credential()
    {
        await using var stow = await StowLocal.StartAsync();
        using var anonymous = stow.CreateUnauthenticatedClient();

        using var response = await anonymous.GetAsync("/v2/_capabilities");

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "a client must be able to discover protocol compatibility before authenticating — "
            + "a version mismatch that presents as 401 sends the developer to the wrong problem");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain(CapabilitiesEndpoint.ProtocolVersion);
        body.Should().NotContain(stow.AdminToken, "no response may echo a credential");
    }
}
