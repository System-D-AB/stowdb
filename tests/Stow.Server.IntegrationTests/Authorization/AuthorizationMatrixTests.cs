using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using static Stow.Server.IntegrationTests.Authorization.AuthorizationFixture;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231 R7.2: every route in the protocol catalogue × every kind of caller, on a live server, on the engine under
/// test. The expected outcome is computed from the catalogue's <c>Auth</c> column and the caller's role on <c>shop</c>,
/// so a route added to the catalogue is in the matrix without editing this test.
/// <list type="bullet">
/// <item>Refused callers must get exactly <c>401</c> (no credential), <c>404</c> (no grant on the database, the same body
/// as a missing one) or <c>403</c> (a lower role).</item>
/// <item>Admitted callers must not be refused by authorization: no <c>401</c>, no <c>403</c>, and no "database does
/// not exist" for <c>shop</c>. Whatever the endpoint then answers (a 400 for a body it dislikes, a 404 for a missing
/// document) is the endpoint's business.</item>
/// <item>Routes that destroy shared state (drops, deletes, grants, import, backup) are run only for callers that must
/// be refused; their admitted behaviour is covered by their own tests.</item>
/// </list>
/// </summary>
[Collection("Authorization")]
public sealed class AuthorizationMatrixTests
{
    private static readonly string[] Callers = ["anonymous", "admin", "owner", "writer", "reader", "elsewhere", "nobody"];

    private static readonly Dictionary<string, int> Rank = new()
    {
        ["reader"] = 1, ["writer"] = 2, ["owner"] = 3, ["admin"] = 4,
    };

    private static readonly HashSet<string> Destructive = new(StringComparer.OrdinalIgnoreCase)
    {
        "DELETE /v2/dbs/{}",
        "DELETE /v2/dbs/{}/boxes/{}",
        "POST /v2/dbs/{}/boxes/{}/_rename",
        "DELETE /v2/dbs/{}/boxes/{}/indexes/{}",
        "DELETE /v2/dbs/{}/boxes/{}/documents/{}",
        "DELETE /v2/_users/{}",
        "POST /v2/_grants",
        "DELETE /v2/_grants/{}/{}",
        "POST /v2/dbs/{}/_import",
        "POST /v2/_backups",
        "DELETE /v2/_backups/_running",
        "POST /v2/_backups/_purge",
        "POST /v2/_backups/{}/_restore",
        "POST /v2/dbs/{}/_swap",
    };

    private static int _sequence;
    private readonly AuthorizationFixture _fixture;

    public AuthorizationMatrixTests(AuthorizationFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Every_route_answers_every_caller_as_the_catalogue_says()
    {
        var failures = new List<string>();
        var checkedCount = 0;
        foreach (var row in CatalogueAccess.Read())
        {
            foreach (var caller in Callers)
            {
                var admitted = Admitted(row.Auth, caller);
                if (admitted && Destructive.Contains(row.Key))
                {
                    continue;
                }

                using var client = caller == "anonymous" ? _fixture.Server.CreateUnauthenticatedClient() : _fixture.As(caller);
                using var response = await SendAsync(client, row, caller);
                var body = await response.Content.ReadAsStringAsync();
                checkedCount++;
                var verdict = admitted ? AdmittedProblem(response, body) : RefusedProblem(row, caller, response);
                if (verdict is not null)
                {
                    failures.Add($"{row.Method} {row.Path} as {caller} ({row.Auth}): {verdict}; body {Trim(body)}");
                }
            }
        }

        checkedCount.Should().BeGreaterThan(150, "the matrix must actually run");
        failures.Should().BeEmpty();
    }

    /// <summary>Whether the catalogue admits the caller. Every database route here addresses <c>shop</c>.</summary>
    private static bool Admitted(string auth, string caller)
    {
        if (auth == "none")
        {
            return true;
        }

        if (caller == "anonymous")
        {
            // /stats admits loopback callers, as the catalogue documents; the matrix runs on loopback.
            return false;
        }

        return auth switch
        {
            // Spec 003: node-to-node routes admit only the cluster secret's signature, never a user.
            "cluster" => false,
            "self" => true,
            "admin" => caller == "admin",
            _ => caller == "admin" || (Rank.TryGetValue(caller, out var held) && held >= Rank[auth]),
        };
    }

    private static string AdmittedProblem(HttpResponseMessage response, string body)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return $"admitted caller was refused with {(int)response.StatusCode}";
        }

        if (response.StatusCode == HttpStatusCode.NotFound && body.Contains($"Database '{Shop}' does not exist", StringComparison.Ordinal))
        {
            return "admitted caller was told the database does not exist";
        }

        return null;
    }

    private static string RefusedProblem(CatalogueAccess.Row row, string caller, HttpResponseMessage response)
    {
        if (row.Path.StartsWith("/stats", StringComparison.Ordinal))
        {
            // Loopback admits anyone to /stats (documented); a refusal here is not expected either.
            return null;
        }

        var expected = caller == "anonymous" || row.Auth == "cluster"
            ? HttpStatusCode.Unauthorized
            : row.Path.Contains("{db}", StringComparison.Ordinal) && row.Auth is "reader" or "writer" or "owner" && caller is "elsewhere" or "nobody"
                ? HttpStatusCode.NotFound
                : HttpStatusCode.Forbidden;
        return response.StatusCode == expected ? null : $"expected {(int)expected}, got {(int)response.StatusCode}";
    }

    private Task<HttpResponseMessage> SendAsync(HttpClient client, CatalogueAccess.Row row, string caller)
    {
        var n = Interlocked.Increment(ref _sequence);
        var path = row.Path
            .Replace("{db}", Shop, StringComparison.Ordinal)
            .Replace("{box}", Box, StringComparison.Ordinal)
            .Replace("{name}", "ix_status", StringComparison.Ordinal);
        path = path.StartsWith("/v2/_users/", StringComparison.Ordinal) ? path.Replace("{id}", "nobody", StringComparison.Ordinal)
            : path.StartsWith("/v2/_grants/", StringComparison.Ordinal) ? path.Replace("{id}", "elsewhere", StringComparison.Ordinal)
            : path.Replace("{id}", _fixture.ShopDocumentId, StringComparison.Ordinal);

        var body = BodyFor(row, caller, n);
        var request = new HttpRequestMessage(new HttpMethod(row.Method), path);
        if (body is not null)
        {
            request.Content = Json(body);
        }

        return client.SendAsync(request);
    }

    private static string BodyFor(CatalogueAccess.Row row, string caller, int n) => (row.Method, CatalogueAccess.Normalise(row.Path)) switch
    {
        ("POST", "/v2/dbs") => $$"""{"name":"m{{n}}"}""",
        ("POST", "/v2/dbs/{}/boxes") => $$"""{"name":"c{{n}}"}""",
        ("POST", "/v2/dbs/{}/boxes/{}/indexes") => $$"""{"name":"ix{{n}}","fields":[{"path":"f{{n}}","type":"string"}]}""",
        ("POST", "/v2/dbs/{}/boxes/{}/documents") => """{"status":"new"}""",
        ("PUT", "/v2/dbs/{}/boxes/{}/documents/{}") => """{"status":"put"}""",
        ("PATCH", "/v2/dbs/{}/boxes/{}/documents/{}") => """{"set":{"status":"patched"}}""",
        ("POST", "/v2/dbs/{}/boxes/{}/documents/_batch") => "{\"get\":[]}",
        ("POST", "/v2/dbs/{}/boxes/{}/_aggregate") => """{"groupBy":"status"}""",
        ("POST", "/v2/dbs/{}/boxes/{}/_query") => """{"where":{"status":"paid"}}""",
        ("POST", "/v2/dbs/{}/boxes/{}/_count") => """{"where":{"status":"paid"}}""",
        ("POST", "/v2/dbs/{}/boxes/{}/_explain") => """{"where":{"status":"paid"}}""",
        ("POST", "/v2/dbs/{}/boxes/{}/_rename") => """{"name":"renamed"}""",
        ("POST", "/v2/_users") => $$"""{"name":"u{{n}}","secret":"pw"}""",
        ("POST", "/v2/_grants") => """{"id":"nobody","database":"shop","role":"admin"}""",
        ("POST", _) => "{}",
        _ => null,
    };

    private static string Trim(string body) => body.Length > 160 ? body[..160] : body;
}
