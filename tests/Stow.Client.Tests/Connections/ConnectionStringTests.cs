using System;
using FluentAssertions;
using Xunit;

namespace Stow.Client.Tests.Connections;

/// <summary>Spec 014 R4: key=value pairs, one name per key, refused by name, the token never shown.</summary>
public sealed class ConnectionStringTests
{
    [Fact]
    public void Every_key_is_read()
    {
        var cs = StowConnectionString.Parse("Server=https://db1.test:5500;Database=shop;Token=s3cret;Timeout=12;Retries=1;");

        cs.Server.Should().Be(new Uri("https://db1.test:5500"));
        cs.Database.Should().Be("shop");
        cs.Token.Should().Be("s3cret");
        cs.Timeout.Should().Be(TimeSpan.FromSeconds(12));
        cs.Retries.Should().Be(1);
    }

    [Fact]
    public void Keys_ignore_case_and_defaults_fill_the_rest()
    {
        var cs = StowConnectionString.Parse(" server = http://db1.test:5500 ; DATABASE=shop ");

        cs.Server.Should().Be(new Uri("http://db1.test:5500"));
        cs.Database.Should().Be("shop");
        cs.Token.Should().BeNull();
        cs.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        cs.Retries.Should().Be(3);
    }

    [Theory]
    [InlineData("Database=shop", "Server")]
    [InlineData("Server=http://a.test;Host=x", "Host")]
    [InlineData("Server=http://a.test;Server=http://b.test", "Server")]
    [InlineData("Server=ftp://a.test", "Server")]
    [InlineData("Server=http://a.test;Timeout=soon", "Timeout")]
    [InlineData("Server=http://a.test;Timeout=0", "Timeout")]
    [InlineData("Server=http://a.test;Retries=-1", "Retries")]
    [InlineData("Server=http://a.test;Token", "Token")]
    public void A_bad_string_is_refused_naming_the_key(string text, string key)
    {
        var act = () => StowConnectionString.Parse(text);
        act.Should().Throw<ArgumentException>().WithMessage($"*{key}*");
    }

    [Fact]
    public void The_token_never_appears_in_a_message_or_in_ToString()
    {
        var act = () => StowConnectionString.Parse("Server=http://a.test;Token=s3cret;Timeout=x");
        act.Should().Throw<ArgumentException>().Which.Message.Should().NotContain("s3cret");

        StowConnectionString.Parse("Server=http://a.test;Token=s3cret").ToString().Should().NotContain("s3cret").And.Contain("Token=***");
    }
}
