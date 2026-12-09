using FluentAssertions;
using Stow.Engine;
using Xunit;

namespace Stow.Server.Tests;

/// <summary>
/// **Validates: v2-006 A6, protocol § 1.**
///
/// The rule exists so that a stow_box named `_query` can never make
/// `/v2/dbs/d/boxes/_query/_query` ambiguous. It is enforced at creation because
/// that is the only moment it is cheap — afterwards the stow_box holds data and the
/// ambiguity is a migration rather than an error message.
/// </summary>
public sealed class ReservedNamesTests
{
    [Theory]
    [InlineData("_query")]
    [InlineData("_queryable")]
    [InlineData("_capabilities")]
    [InlineData("_")]
    public void Underscore_prefixed_names_are_refused(string name)
    {
        ReservedNames.IsAllowed(name, out var reason).Should().BeFalse();
        reason.Should().Contain("reserved",
            "the refusal must say why, in the protocol's voice — a bare 'invalid name' teaches nothing");
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("order_items")]      // underscore is only reserved in the leading position
    [InlineData("Orders2")]
    public void Ordinary_names_are_allowed(string name)
    {
        ReservedNames.IsAllowed(name, out _).Should().BeTrue();
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData("a#b")]
    [InlineData("a%b")]
    [InlineData("a b")]
    [InlineData("")]
    [InlineData("   ")]
    public void Names_that_would_change_how_a_path_parses_are_refused(string name)
    {
        ReservedNames.IsAllowed(name, out var reason).Should().BeFalse();
        reason.Should().NotBeNullOrWhiteSpace();
    }
}
