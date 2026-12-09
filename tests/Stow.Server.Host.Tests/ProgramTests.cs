// Origin: Highway, tests/Highway.Server.Host.Tests/ProgramTests.cs and ProgramValidateTests.cs (spec 002 design § 9).
using System;
using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Hosting;
using Stow.Storage.Crystal;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>
/// Spec 002 R1.3, R1.4, R1.7, R3.2: the executable's own entry point, in this process: <c>--version</c>,
/// <c>--validate</c>, discovery, and every exit code that needs no service manager.
/// </summary>
public sealed class ProgramTests : IDisposable
{
    private readonly Scratch _scratch = new("prog");

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Version_PrintsTheProductTheStorageFormatAndTheRuntime()
    {
        var (exit, output, _) = await Stowdbs.RunAsync("--version");

        exit.Should().Be(ExitCodes.Success);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines[0].Should().MatchRegex(@"^stowdbs \d+\.\d+\.\d+");
        lines[1].Should().Be($"storage format : {CrystalEngine.StorageFormat}", "both numbers come from code, never typed");
        lines[1].Should().MatchRegex(@"SystemD\.Crystal \S+ / layout \d+$");
        lines[2].Should().Be($"runtime        : {RuntimeInformation.RuntimeIdentifier}");
    }

    [Fact]
    public async Task AnUnknownArgument_ExitsOne_ListingTheKnownOnes()
    {
        var (exit, _, error) = await Stowdbs.RunAsync("--frobnicate");

        exit.Should().Be(ExitCodes.Unexpected);
        error.Should().Contain("--frobnicate").And.Contain("Known arguments:").And.Contain("--validate").And.Contain("--install");
    }

    [Fact]
    public async Task AVerbWithARunOverride_IsRefused_NamingBoth()
    {
        var (exit, _, error) = await Stowdbs.RunAsync("--install", "--port", "5100");

        exit.Should().Be(ExitCodes.Unexpected);
        error.Should().Contain("--port").And.Contain("--install");
    }

    [Fact]
    public async Task Validate_PrintsTheEffectiveConfiguration_Masked_AndOpensNothing()
    {
        var path = _scratch.File(Path.Combine("config", "stowdb.json"), """
            { "dataDir": "../data", "api": { "port": 7200 }, "cluster": null }
            """);
        var environment = new Hashtable { ["STOWDB_EXPLORER_TLS_CERTIFICATEPASSWORD"] = "hunter2" };

        var (exit, output, _) = await Stowdbs.RunAsync(environment, "--validate", "--config", path);

        exit.Should().Be(ExitCodes.Success);
        output.Should().Contain($"Configuration file: {path}");
        output.Should().MatchRegex(@"(?m)^\s+api\.port\s+: 7200");
        output.Should().NotContain("hunter2").And.Contain("********");
        Directory.Exists(Path.Combine(_scratch.Root, "data")).Should().BeFalse("--validate opens nothing and creates nothing");
        File.Exists(Path.Combine(_scratch.Root, "config", "admin.token")).Should().BeFalse();
    }

    [Fact]
    public async Task Validate_TakesTheCommandLineOverrides()
    {
        var (exit, output, _) = await Stowdbs.RunAsync("--validate", "--port", "5123", "--bind", "localhost", "--data-dir", _scratch.Root);

        exit.Should().Be(ExitCodes.Success);
        output.Should().MatchRegex(@"(?m)^\s+api\.port\s+: 5123").And.MatchRegex(@"(?m)^\s+api\.host\s+: localhost");
        output.Should().Contain(_scratch.Root);
    }

    [Fact]
    public async Task Validate_WithAnUnknownKey_ExitsTwo_NamingTheKey()
    {
        var path = _scratch.File("stowdb.json", """{ "api": { "portt": 6600 } }""");

        var (exit, _, error) = await Stowdbs.RunAsync("--validate", "--config", path);

        exit.Should().Be(ExitCodes.ConfigurationInvalid);
        error.Should().Contain("api.portt");
    }

    [Fact]
    public async Task Validate_WithAValueOutOfRange_ExitsTwo_NamingTheKey()
    {
        var path = _scratch.File("stowdb.json", """{ "api": { "port": 99999 } }""");

        var (exit, _, error) = await Stowdbs.RunAsync("--validate", "--config", path);

        exit.Should().Be(ExitCodes.ConfigurationInvalid);
        error.Should().Contain("api.port");
    }

    [Fact]
    public async Task Validate_WithAMissingFile_ExitsTwo_NamingThePath()
    {
        var (exit, _, error) = await Stowdbs.RunAsync("--validate", "--config", Path.Combine(_scratch.Root, "absent.json"));

        exit.Should().Be(ExitCodes.ConfigurationInvalid);
        error.Should().Contain("absent.json");
    }

    [Fact]
    public async Task ADataDirectoryOfAnotherFormat_ExitsThree_NamingIt()
    {
        // R1.7, R9.2: a server pointed at data it does not read refuses by name. A folder holding files that are not
        // a store's is what another line's data, or anything else, looks like to this build.
        var data = _scratch.Sub("data");
        File.WriteAllText(Path.Combine(data, "something.txt"), "not a store");
        var config = _scratch.File(Path.Combine("config", "stowdb.json"),
            $$"""{ "dataDir": "../data", "api": { "port": {{FreePort.Find()}} }, "explorer": { "enabled": false } }""");

        var (exit, _, error) = await Stowdbs.RunAsync("--config", config);

        exit.Should().Be(ExitCodes.DataDirectoryUnusable, error);
        error.Should().Contain(data);
        File.Exists(Path.Combine(_scratch.Root, "config", "admin.token")).Should().BeFalse("nothing was started");
    }

    [Fact]
    public async Task ADataDirectoryWhoseParentIsMissing_ExitsThree()
    {
        var config = _scratch.File("stowdb.json",
            $$"""{ "dataDir": "missing/parent/data", "api": { "port": {{FreePort.Find()}} }, "explorer": { "enabled": false } }""");

        var (exit, _, error) = await Stowdbs.RunAsync("--config", config);

        exit.Should().Be(ExitCodes.DataDirectoryUnusable, error);
        error.Should().Contain("Parent directory does not exist");
    }

    [Fact]
    public async Task ANonLoopbackAddressWithoutTls_ExitsTwo()
    {
        // The security posture is the server's (R2.4 of the host document): plaintext beyond loopback is refused.
        var config = _scratch.File(Path.Combine("config", "stowdb.json"),
            $$"""{ "dataDir": "../data", "api": { "host": "0.0.0.0", "port": {{FreePort.Find()}} }, "explorer": { "enabled": false } }""");
        _scratch.Sub("data");

        var (exit, _, error) = await Stowdbs.RunAsync("--config", config);

        exit.Should().Be(ExitCodes.ConfigurationInvalid, error);
        error.Should().Contain("TLS");
    }

    [Fact]
    public void Discovery_FindsTheFileInTheWorkingDirectory_ThenItsConfigFolder()
    {
        // The tests of this assembly run one at a time, so changing the working directory cannot race another.
        var original = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(_scratch.Root);
            Program.DiscoverConfigFile().Should().BeNull("nothing exists yet, here or beside the test host");

            var inConfig = _scratch.File(Path.Combine("config", "stowdb.json"), "{}");
            Program.DiscoverConfigFile().Should().Be(inConfig, "config/stowdb.json is the distribution's layout");

            var here = _scratch.File("stowdb.json", "{}");
            Program.DiscoverConfigFile().Should().Be(here, "a file in the working directory beats config/: the operator's copy wins");
        }
        finally
        {
            Directory.SetCurrentDirectory(original);
        }
    }

    [Fact]
    public void Discovery_FallsBackToTheExecutablesFolder_ThenItsConfigFolder()
    {
        var original = Directory.GetCurrentDirectory();
        var besideConfig = Path.Combine(AppContext.BaseDirectory, "config", "stowdb.json");
        var beside = Path.Combine(AppContext.BaseDirectory, "stowdb.json");
        try
        {
            Directory.SetCurrentDirectory(_scratch.Root);
            Directory.CreateDirectory(Path.GetDirectoryName(besideConfig)!);
            File.WriteAllText(besideConfig, "{}");
            Program.DiscoverConfigFile().Should().Be(besideConfig);

            File.WriteAllText(beside, "{}");
            Program.DiscoverConfigFile().Should().Be(beside, "beside the executable comes before its config/ folder");
        }
        finally
        {
            Directory.SetCurrentDirectory(original);
            File.Delete(beside);
            File.Delete(besideConfig);
        }
    }

    [Fact]
    public async Task ServiceVerbs_OffWindows_ExitSix_AndOnWindows_AskTheServiceManager()
    {
        // A name no service has: --status then says so and succeeds, without elevation and without touching anything.
        var (exit, output, error) = await Stowdbs.RunAsync("--status", "--service-name", "StowDB-Test-" + Guid.NewGuid().ToString("N")[..8]);

        if (OperatingSystem.IsWindows())
        {
            exit.Should().Be(ExitCodes.Success, error);
            output.Should().Contain("is not installed");
        }
        else
        {
            exit.Should().Be(ExitCodes.PlatformUnsupported);
            error.Should().Contain("install-service.sh");
        }
    }

    [Fact]
    public async Task AServiceNameWithACharacterItCannotHold_IsRefused()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (exit, _, error) = await Stowdbs.RunAsync("--status", "--service-name", "Stow DB");

        exit.Should().Be(ExitCodes.Unexpected);
        error.Should().Contain("--service-name").And.Contain("Stow DB");
    }

    [Fact]
    public async Task Install_WithoutElevation_ExitsFour()
    {
        if (!OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;   // elevated, the verb would really install a service: the scripts' manual check covers that (F3)
        }

        var (exit, _, error) = await Stowdbs.RunAsync("--install", "--service-name", "StowDB-Test-" + Guid.NewGuid().ToString("N")[..8]);

        exit.Should().Be(ExitCodes.PrivilegeInsufficient);
        error.Should().Contain("Administrator");
    }
}
