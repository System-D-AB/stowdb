// Origin: Highway, tests/Highway.Server.Host.Tests/HostArgumentsTests.cs (spec 002 design § 9).
using System;
using FluentAssertions;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>Spec 002 R1.3 to R1.6: every verb, every override, every refusal of the command line.</summary>
public class HostArgumentsTests
{
    [Theory]
    [InlineData("--install")]
    [InlineData("--uninstall")]
    [InlineData("--status")]
    [InlineData("--start")]
    [InlineData("--stop")]
    public void AVerbInFirstPosition_IsTheVerb(string verb)
    {
        var parsed = HostArguments.Parse([verb]);

        parsed.Verb.Should().Be(verb);
    }

    [Fact]
    public void InstallAcceptsTheStartModifier()
    {
        var parsed = HostArguments.Parse(["--install", "--start", "--config", "config/stowdb.json"]);

        parsed.Verb.Should().Be("--install");
        parsed.StartAfterInstall.Should().BeTrue();
        parsed.ConfigPath.Should().EndWith("stowdb.json");
        System.IO.Path.IsPathFullyQualified(parsed.ConfigPath!).Should().BeTrue("the service is started from System32, so the path it is given is absolute");
    }

    [Fact]
    public void StartAlone_IsTheStartVerb_NotAModifier()
    {
        var parsed = HostArguments.Parse(["--start"]);

        parsed.Verb.Should().Be("--start");
        parsed.StartAfterInstall.Should().BeFalse();
    }

    [Fact]
    public void ValueFlags_ConsumeTheirValue()
    {
        var parsed = HostArguments.Parse(["--config", "config/stowdb.json", "--port", "5100", "--bind", "0.0.0.0", "--data-dir", "d:"]);

        parsed.ConfigPath.Should().EndWith("stowdb.json");
        parsed.Port.Should().Be(5100);
        parsed.BindAddress.Should().Be("0.0.0.0");
        parsed.DataDir.Should().Be("d:");
        parsed.Verb.Should().BeNull();
    }

    [Fact]
    public void ServiceIdentityFlags_RideWithAVerb()
    {
        var parsed = HostArguments.Parse(["--install", "--service-name", "StowDB-5100", "--service-display", "StowDB Server (5100)"]);

        parsed.ServiceName.Should().Be("StowDB-5100");
        parsed.ServiceDisplayName.Should().Be("StowDB Server (5100)");
    }

    [Fact]
    public void VersionAndValidate_AreRecognised()
    {
        HostArguments.Parse(["--version"]).ShowVersion.Should().BeTrue();
        HostArguments.Parse(["--validate", "--config", "x.json"]).Validate.Should().BeTrue();
    }

    [Fact]
    public void AnUnknownArgument_IsNamed()
    {
        var act = () => HostArguments.Parse(["--frobnicate"]);

        act.Should().Throw<CommandLineException>().WithMessage("*--frobnicate*");
    }

    [Theory]
    [InlineData("--promote")]
    [InlineData("--goodbye")]
    [InlineData("--drain-and-stop")]
    [InlineData("--compact")]
    [InlineData("--wipe-data")]
    public void HighwaysOtherVerbs_AreNotStowdbs(string argument)
    {
        // Design § 2: the cluster verbs are not built here, and offline work is the tools'.
        var act = () => HostArguments.Parse([argument]);

        act.Should().Throw<CommandLineException>().WithMessage($"*{argument}*");
    }

    [Fact]
    public void AMissingValue_IsNamed()
    {
        var act = () => HostArguments.Parse(["--config"]);

        act.Should().Throw<CommandLineException>().WithMessage("*--config*requires a value*");
    }

    [Fact]
    public void ANonNumericPort_IsNamed()
    {
        var act = () => HostArguments.Parse(["--port", "six"]);

        act.Should().Throw<CommandLineException>().WithMessage("*--port*'six'*");
    }

    [Theory]
    [InlineData("--port", "5100")]
    [InlineData("--bind", "0.0.0.0")]
    [InlineData("--data-dir", "d:")]
    public void ARunOverride_CannotRideWithAVerb_AndBothAreNamed(string flag, string value)
    {
        var act = () => HostArguments.Parse(["--install", flag, value]);

        act.Should().Throw<CommandLineException>().WithMessage($"*{flag}*--install*");
    }

    [Fact]
    public void Validate_CannotRideWithAVerb()
    {
        var act = () => HostArguments.Parse(["--stop", "--validate"]);

        act.Should().Throw<CommandLineException>().WithMessage("*--validate*--stop*");
    }

    [Fact]
    public void NoArguments_IsRunMode()
    {
        var parsed = HostArguments.Parse([]);

        parsed.Verb.Should().BeNull();
        parsed.ShowVersion.Should().BeFalse();
        parsed.Validate.Should().BeFalse();
    }
}
