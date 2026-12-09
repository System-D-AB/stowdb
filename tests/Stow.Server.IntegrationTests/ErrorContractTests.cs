using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Validates: v2-006 Group B — R7.1, R7.3, R7.4, R7.5.**
/// </summary>
public sealed class ErrorContractTests
{
    private static string ProtocolFilePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Stow.slnx")))
            dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, "engineering", "STOW-PROTOCOL.md");
    }

    private static IReadOnlyList<string> ParseCodeTable()
    {
        var md = File.ReadAllText(ProtocolFilePath());
        const string begin = "<!-- BEGIN ERROR CODES -->";
        const string end = "<!-- END ERROR CODES -->";
        var body = md[(md.IndexOf(begin, StringComparison.Ordinal) + begin.Length)
                      ..md.IndexOf(end, StringComparison.Ordinal)];

        return body.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith('|') && !l.StartsWith("|---", StringComparison.Ordinal))
            .Select(l => l.Trim('|').Split('|')[0].Trim().Trim('`', ' '))
            .Where(c => c.Length > 0 && !c.Equals("Code", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// **B4 — the code table is exhaustive, in both directions.**
    ///
    /// A table that drifts from the code is worse than no table, because clients branch on it.
    /// Checking only one direction would let the server emit an undocumented code (clients see
    /// something they cannot handle) or the file document a code that never fires (clients
    /// write dead branches).
    /// </summary>
    [Fact]
    public void Error_code_table_matches_the_codes_the_server_can_emit()
    {
        var documented = ParseCodeTable().ToHashSet(StringComparer.Ordinal);
        var emitted = StowErrorCodes.All.ToHashSet(StringComparer.Ordinal);

        documented.Except(emitted).Should().BeEmpty(
            "the protocol file documents a code the server cannot emit — clients would write a dead branch");
        emitted.Except(documented).Should().BeEmpty(
            "the server can emit a code the protocol file does not document — clients would meet something they cannot handle");
    }

    /// <summary>
    /// **B2 — `422` is distinct from `400`, per refusal class.**
    ///
    /// This is the split that decides whether a developer looks at their syntax or at their
    /// indexes. Mapped at the unit level because provoking each refusal over HTTP needs the
    /// query endpoints, which arrive in Group E.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusalCases))]
    public void Well_formed_but_refused_maps_to_422_not_400(Exception ex, string expectedCode)
    {
        var (status, error) = StowErrorMiddleware.Map(ex);

        status.Should().Be(HttpStatusCode.UnprocessableEntity,
            "the request was understood exactly as sent and refused — telling the caller it was "
            + "malformed sends them to the wrong problem");
        error.Code.Should().Be(expectedCode);
    }

    public static IEnumerable<object[]> RefusalCases()
    {
        yield return new object[]
        {
            new InvalidNameException("_system", "Database name cannot start with '_'"),
            StowErrorCodes.NameReserved
        };
        yield return new object[]
        {
            new ArgumentException("Box name '_query' is not allowed. Names beginning with '_' are reserved."),
            StowErrorCodes.NameReserved
        };
    }

    [Fact]
    public void Malformed_input_maps_to_400()
    {
        var (status, error) = StowErrorMiddleware.Map(new System.Text.Json.JsonException("bad"));

        status.Should().Be(HttpStatusCode.BadRequest);
        error.Code.Should().Be(StowErrorCodes.MalformedJson);
    }

    [Fact]
    public void A_concurrency_conflict_maps_to_409_with_a_remedy()
    {
        var (status, error) = StowErrorMiddleware.Map(
            new ConcurrencyException(StowId.New(), 5, 7));

        status.Should().Be(HttpStatusCode.Conflict);
        error.Code.Should().Be(StowErrorCodes.Conflict);
        error.Remedy.Should().NotBeNullOrWhiteSpace("a conflict always has a next action");
    }

    /// <summary>
    /// **B3 — no error body carries a token, a credential, or a raw internal exception.**
    ///
    /// An unexpected exception message is exactly the kind of thing that carries a path, a
    /// connection string or a token fragment, and the caller who triggered it may not even be
    /// authenticated.
    /// </summary>
    [Fact]
    public void An_unexpected_exception_never_leaks_its_message()
    {
        const string secret = "stow_admin_SUPERSECRETVALUE";
        var (status, error) = StowErrorMiddleware.Map(
            new InvalidCastException($"connection failed using {secret} at C:\\srv\\data"));

        status.Should().Be(HttpStatusCode.InternalServerError);
        error.Code.Should().Be(StowErrorCodes.InternalError);
        error.Message.Should().NotContain(secret);
        error.Message.Should().NotContain("C:\\");
        error.Message.Should().NotContain("InvalidCast");
    }

    /// <summary>**B3 over the wire — an unauthenticated request never echoes what was sent.**</summary>
    [Fact]
    public async System.Threading.Tasks.Task Unauthenticated_requests_do_not_echo_the_credential()
    {
        await using var stow = await Stow.Server.Local.StowLocal.StartAsync();
        using var client = stow.CreateUnauthenticatedClient();

        client.DefaultRequestHeaders.Add("Authorization", "Bearer stow_bogus_LEAKME");
        using var response = await client.GetAsync("/v2/_capabilities");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("LEAKME", "no response may echo a supplied credential");
    }
}
