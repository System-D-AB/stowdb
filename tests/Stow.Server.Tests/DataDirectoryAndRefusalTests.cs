using System;
using System.IO;
using FluentAssertions;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Stow.Server.Local.LocalConsole;
using Xunit;

namespace Stow.Server.Tests;

public sealed class DataDirectoryAndRefusalTests
{
    [Fact]
    public void Resolve_ReturnsAbsolutePath_R4_1_C1()
    {
        var resolved = DataDirectory.Resolve("./test-dir");
        Path.IsPathRooted(resolved).Should().BeTrue();
    }

    [Fact]
    public void ValidatePath_RefusesCloudSyncedPath_R4_3_C2()
    {
        var cloudPath = @"C:\Users\test\OneDrive\Documents\mydb";
        var act = () => DataDirectory.ValidatePath(cloudPath, allowCloudSync: false);

        act.Should().Throw<DataDirectoryException>()
            .WithMessage("*Cloud-synced path refused*OneDrive*--allow-cloud-sync*");
    }

    [Fact]
    public void ValidatePath_AllowsCloudSyncedPath_WhenOverridden_R4_3_C2()
    {
        var cloudPath = @"C:\Users\test\OneDrive\Documents\mydb";
        var act = () => DataDirectory.ValidatePath(cloudPath, allowCloudSync: true);

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidatePath_RefusesUncPath_R4_4_C3()
    {
        var uncPath = @"\\networkshare\stowdb\data";
        var act = () => DataDirectory.ValidatePath(uncPath, allowNetworkPath: false);

        act.Should().Throw<DataDirectoryException>()
            .WithMessage("*Network or UNC path refused*--allow-network-path*");
    }

    [Fact]
    public void ValidatePath_AllowsUncPath_WhenOverridden_R4_4_C3()
    {
        var uncPath = @"\\networkshare\stowdb\data";
        var act = () => DataDirectory.ValidatePath(uncPath, allowNetworkPath: true);

        act.Should().NotThrow();
    }

    [Fact]
    public void CommandLine_Precedence_CliOverridesEnv_R2_4_E4()
    {
        Environment.SetEnvironmentVariable("STOWDB_PORT", "6000");
        try
        {
            var parsed = CommandLine.Parse(new[] { "--port", "7000" });
            parsed.Port.Should().Be(7000);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STOWDB_PORT", null);
        }
    }

    [Fact]
    public void CommandLine_RefusesNonLoopbackHost_R3_1_R3_4_E6()
    {
        var act = () => CommandLine.Parse(new[] { "--host", "0.0.0.0" });

        act.Should().Throw<DataDirectoryException>()
            .WithMessage("*Binding a custom network interface is not supported in StowDB.Local*install the StowDB server*");
    }
}
