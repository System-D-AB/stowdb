// Origin: Highway, tests/Highway.Server.Host.Tests/ConfigurationLoaderTests.cs (spec 002 design § 9).
using System;
using System.Collections;
using System.IO;
using FluentAssertions;
using Stow.Engine;
using Stow.Hosting;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>
/// Spec 002 R3: loading, precedence, unknown keys, path resolution, validation. Every test passes its own environment,
/// so the machine's can never change an assertion.
/// </summary>
public sealed class ConfigurationLoaderTests : IDisposable
{
    private static readonly Hashtable NoEnvironment = [];
    private readonly Scratch _scratch = new("conf");

    public void Dispose() => _scratch.Dispose();

    private string Write(string json) => _scratch.File(Path.Combine("config", "stowdb.json"), json);

    [Fact]
    public void NoFile_NoEnvironment_YieldsTheCodeDefaults()
    {
        var loaded = ConfigurationLoader.Load(null, NoEnvironment);

        loaded.SourcePath.Should().BeNull();
        loaded.Options.Api.Port.Should().Be(5000);
        loaded.Options.Api.Host.Should().Be("127.0.0.1");
        loaded.Options.Explorer.Enabled.Should().BeTrue();
        loaded.Options.Explorer.Port.Should().Be(5001);
        loaded.Options.DurabilityMode.Should().Be(DurabilityMode.Buffered);
        loaded.Options.Backup.Root.Should().BeNull();
        loaded.Options.Cluster.Should().BeNull("a server with no cluster section runs alone");
    }

    [Fact]
    public void AFile_OverridesDefaults()
    {
        var path = Write("""
            {
              "api": { "port": 7777, "host": "localhost" },
              "explorer": { "enabled": false },
              "durabilityMode": "strict",
              "syncIntervalMs": 20,
              "storage": { "blockCacheMb": 64 },
              "query": { "maxPageBytes": 1048576 },
              "rateLimit": { "enabled": true, "window": "00:00:05" },
              "backup": { "rateLimitBytesPerSecond": 1000000, "backgroundOperations": 4 }
            }
            """);

        var loaded = ConfigurationLoader.Load(path, NoEnvironment);

        loaded.SourcePath.Should().Be(Path.GetFullPath(path));
        loaded.Options.Api.Port.Should().Be(7777);
        loaded.Options.Api.Host.Should().Be("localhost");
        loaded.Options.Explorer.Enabled.Should().BeFalse();
        loaded.Options.DurabilityMode.Should().Be(DurabilityMode.Strict, "an enum is read by name, without regard to case");
        loaded.Options.SyncIntervalMs.Should().Be(20);
        loaded.Options.Storage.BlockCacheMb.Should().Be(64);
        loaded.Options.Storage.WriteBufferBudgetMb.Should().Be(512, "a key the file leaves out keeps its default");
        loaded.Options.Query.MaxPageBytes.Should().Be(1048576);
        loaded.Options.RateLimit.Window.Should().Be(TimeSpan.FromSeconds(5));
        loaded.Options.Backup.RateLimitBytesPerSecond.Should().Be(1000000);
        loaded.Options.Backup.BackgroundOperations.Should().Be(4);
    }

    [Fact]
    public void Comments_AndTrailingCommas_ArePermitted()
    {
        var path = Write("""
            {
              // an operator's note
              "api": {
                "port": 6600,   /* and another */
              },
            }
            """);

        ConfigurationLoader.Load(path, NoEnvironment).Options.Api.Port.Should().Be(6600);
    }

    [Fact]
    public void KeyNames_AreReadWithoutRegardToCase()
    {
        var path = Write("""{ "Api": { "Port": 6601 } }""");

        ConfigurationLoader.Load(path, NoEnvironment).Options.Api.Port.Should().Be(6601);
    }

    [Fact]
    public void ASectionWrittenAsNull_MeansItsDefaults()
    {
        var path = Write("""{ "storage": null, "backup": null, "api": { "tls": null } }""");

        var loaded = ConfigurationLoader.Load(path, NoEnvironment);

        loaded.Options.Storage.BlockCacheMb.Should().Be(256);
        loaded.Options.Backup.BackgroundOperations.Should().Be(2);
        loaded.Options.Api.Tls.Enabled.Should().BeFalse();
    }

    [Fact]
    public void AnUnknownKey_IsRefused_NamingEveryOne()
    {
        var path = Write("""{ "api": { "portt": 6600 }, "explorerr": {} }""");

        var act = () => ConfigurationLoader.Load(path, NoEnvironment);

        act.Should().Throw<ConfigurationException>().WithMessage("*stowdb.json*'api.portt'*'explorerr'*");
    }

    [Fact]
    public void AValueOfTheWrongKind_IsRefused_NamingTheFileAndTheKey()
    {
        var path = Write("""{ "api": { "port": "five thousand" } }""");

        var act = () => ConfigurationLoader.Load(path, NoEnvironment);

        act.Should().Throw<ConfigurationException>().WithMessage("*stowdb.json*api.port*");
    }

    [Fact]
    public void AFileThatIsNotJson_IsRefused_NamingTheFile()
    {
        var path = Write("{ \"api\": { ");

        var act = () => ConfigurationLoader.Load(path, NoEnvironment);

        act.Should().Throw<ConfigurationException>().WithMessage("*stowdb.json*");
    }

    [Fact]
    public void AMissingFile_IsRefused_NamingThePath()
    {
        var act = () => ConfigurationLoader.Load(Path.Combine(_scratch.Root, "absent.json"), NoEnvironment);

        act.Should().Throw<ConfigurationException>().WithMessage("*absent.json*");
    }

    [Fact]
    public void Precedence_IsFileUnderEnvironmentUnderCommandLine()
    {
        var path = Write("""{ "api": { "port": 1111 }, "syncIntervalMs": 10 }""");
        var environment = new Hashtable { ["STOWDB_API_PORT"] = "2222", ["STOWDB_SYNCINTERVALMS"] = "70" };

        // The command line beats the environment beats the file.
        var withCli = ConfigurationLoader.Load(path, environment, cliPort: 3333, cliBindAddress: "localhost");
        withCli.Options.Api.Port.Should().Be(3333);
        withCli.Options.Api.Host.Should().Be("localhost");
        withCli.Options.SyncIntervalMs.Should().Be(70, "the environment beats the file where the command line is silent");

        var withoutCli = ConfigurationLoader.Load(path, environment);
        withoutCli.Options.Api.Port.Should().Be(2222);

        var fileOnly = ConfigurationLoader.Load(path, NoEnvironment);
        fileOnly.Options.Api.Port.Should().Be(1111);
        fileOnly.Options.SyncIntervalMs.Should().Be(10);
    }

    [Fact]
    public void RelativePaths_FromTheFile_ResolveAgainstTheFilesDirectory()
    {
        var path = Write("""{ "dataDir": "../data", "backup": { "root": "../backups" } }""");

        var loaded = ConfigurationLoader.Load(path, NoEnvironment);

        // R2.4: the file is in config\, so these are the line's data\ and backups\.
        loaded.Options.DataDir.Should().Be(Path.Combine(_scratch.Root, "data"));
        loaded.Options.Backup.Root.Should().Be(Path.Combine(_scratch.Root, "backups"));
    }

    [Fact]
    public void ARelativeDataDir_FromTheEnvironmentOrTheCommandLine_ResolvesAgainstTheWorkingDirectory()
    {
        var path = Write("""{ "dataDir": "../data" }""");

        var fromEnvironment = ConfigurationLoader.Load(path, new Hashtable { ["STOWDB_DATADIR"] = "elsewhere" });
        fromEnvironment.Options.DataDir.Should().Be(
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "elsewhere")),
            "an environment value stands where the operator stands, not where the file lives");

        var fromCommandLine = ConfigurationLoader.Load(path, NoEnvironment, cliDataDir: "here");
        fromCommandLine.Options.DataDir.Should().Be(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "here")));
    }

    [Fact]
    public void AnAbsoluteDataDir_IsTakenAsItIs()
    {
        var absolute = Path.Combine(_scratch.Root, "absolute-store");
        var path = Write($$"""{ "dataDir": "{{absolute.Replace("\\", "\\\\")}}" }""");

        ConfigurationLoader.Load(path, NoEnvironment).Options.DataDir.Should().Be(Path.GetFullPath(absolute));
    }

    [Theory]
    [InlineData("""{ "api": { "port": 99999 } }""", "api.port")]
    [InlineData("""{ "api": { "host": "not an address" } }""", "api.host")]
    [InlineData("""{ "explorer": { "port": 5000 } }""", "explorer.port and api.port")]
    [InlineData("""{ "syncIntervalMs": 0 }""", "syncIntervalMs")]
    [InlineData("""{ "storage": { "blockCacheMb": 0 } }""", "storage.blockCacheMb")]
    [InlineData("""{ "query": { "maxPageBytes": 0 } }""", "MaxPageBytes")]
    [InlineData("""{ "api": { "tls": { "enabled": true } } }""", "api.tls.certificatePath")]
    [InlineData("""{ "api": { "tls": { "enabled": true, "certificatePath": "absent.pfx" } } }""", "absent.pfx")]
    [InlineData("""{ "backup": { "backgroundOperations": 0 } }""", "backup.backgroundOperations")]
    [InlineData("""{ "dataDir": "../data", "backup": { "root": "../data/backups" } }""", "inside the data directory")]
    [InlineData("""{ "cluster": { "name": "a" } }""", "The cluster cannot start")]
    public void AValueTheServerCannotStartWith_IsRefused_NamingTheKey(string json, string named)
    {
        var path = Write(json);

        var act = () => ConfigurationLoader.Load(path, NoEnvironment);

        act.Should().Throw<ConfigurationException>().Which.Message.Should().Contain(named);
    }

    [Fact]
    public void AnExplorerThatIsOff_IsNotChecked()
    {
        var path = Write("""{ "explorer": { "enabled": false, "port": 5000 } }""");

        ConfigurationLoader.Load(path, NoEnvironment).Options.Explorer.Enabled.Should().BeFalse();
    }

    [Fact]
    public void TheClusterSection_BindsOntoTheClusterOptions()
    {
        // Spec 003: the server executable maps its file's cluster section onto StowServerOptions.Cluster.
        var path = Write("""
            {
              "cluster": {
                "name": "a",
                "replicationEndpoint": "127.0.0.1:7401",
                "willingAfter": "00:00:05",
                "nodes": [
                  { "name": "a", "api": "http://127.0.0.1:6101", "replication": "127.0.0.1:7401", "priority": 1 },
                  { "name": "b", "api": "http://127.0.0.1:6102", "replication": "127.0.0.1:7402", "priority": 2 }
                ]
              }
            }
            """);

        // The secret belongs in the environment, never in the file (spec 003 R1.1).
        var loaded = ConfigurationLoader.Load(path, new Hashtable { ["STOWDB_CLUSTER_SECRET"] = "s3cret" });

        loaded.Options.Cluster.Should().NotBeNull();
        loaded.Options.Cluster.Name.Should().Be("a");
        loaded.Options.Cluster.Secret.Should().Be("s3cret");
        loaded.Options.Cluster.WillingAfter.Should().Be(TimeSpan.FromSeconds(5));
        loaded.Options.Cluster.Nodes.Should().HaveCount(2);
        loaded.Options.Cluster.Self.Priority.Should().Be(1);
    }
}
