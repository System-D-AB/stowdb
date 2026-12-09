using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Stow.Hosting;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>Spec 002 R3.3: a variable for every leaf, by the rule, and an unknown <c>STOWDB_*</c> variable ignored.</summary>
public class EnvironmentOverridesTests
{
    public static IEnumerable<object[]> Leaves() => ConfigurationSchema.Leaves.Select(leaf => new object[] { leaf.Path });

    /// <summary>A value of the leaf's type that is not its default, as an operator would type it.</summary>
    private static (string Text, object Value) Sample(ConfigurationLeaf leaf)
    {
        var type = leaf.ValueType;
        if (type == typeof(string)) return ("from-the-environment", "from-the-environment");
        if (type == typeof(int)) return ("4321", 4321);
        if (type == typeof(long)) return ("4321000", 4321000L);
        if (type == typeof(TimeSpan)) return ("00:00:42", TimeSpan.FromSeconds(42));
        if (type == typeof(bool))
        {
            var flipped = !(bool)(leaf.Read(new StowServerOptions(), out var set) is { } current && set ? current : false);
            return (flipped ? "true" : "false", flipped);
        }

        if (type.IsEnum)
        {
            var last = Enum.GetValues(type).Cast<object>().Last();
            return (last.ToString()!.ToLowerInvariant(), last);
        }

        throw new InvalidOperationException($"No sample for {leaf.Path} of type {type.Name}: the override cannot set it.");
    }

    [Theory]
    [MemberData(nameof(Leaves))]
    public void EveryLeaf_HasAVariable_NamedByTheRule(string path)
    {
        var leaf = ConfigurationSchema.Find(path)!;
        var variable = "STOWDB_" + path.Replace('.', '_').ToUpperInvariant();
        EnvironmentOverrides.EnvironmentName(path).Should().Be(variable);
        EnvironmentOverrides.KnownNames.Should().Contain(variable);

        var (text, value) = Sample(leaf);
        var options = new StowServerOptions();
        var touched = new HashSet<string>();
        EnvironmentOverrides.Apply(options, new Hashtable { [variable] = text }, touched);

        leaf.Read(options, out var set).Should().Be(value, $"{variable}={text} sets {path}");
        set.Should().BeTrue();
        touched.Should().Equal(path);
    }

    [Fact]
    public void TheSchema_HoldsTheSettingsAnOperatorSets()
    {
        ConfigurationSchema.Leaves.Select(l => l.Path).Should().Contain(
        [
            "dataDir", "durabilityMode", "syncIntervalMs", "api.host", "api.port", "api.tls.certificatePassword",
            "explorer.enabled", "explorer.port", "storage.blockCacheMb", "query.maxPageBytes", "aggregates.maxGroups",
            "rateLimit.window", "backup.root", "backup.rateLimitBytesPerSecond", "cluster.secret",
        ]);

        // Certificates given in code, computed values and lists are not settings a variable can carry.
        ConfigurationSchema.Leaves.Select(l => l.Path).Should().NotContain(
            ["api.tls.certificate", "api.isLoopback", "backup.isConfigured", "cluster.nodes", "cluster.self", "cluster.tls"]);
        ConfigurationSchema.KnownKeys.Should().Contain(["cluster.nodes", "cluster.nodes.#.name", "cluster.nodes.#.priority"]);
    }

    [Fact]
    public void VariableNames_AreMatchedWithoutRegardToCase()
    {
        var options = new StowServerOptions();

        EnvironmentOverrides.Apply(options, new Hashtable { ["stowdb_api_port"] = "5123" });

        options.Api.Port.Should().Be(5123);
    }

    [Fact]
    public void AnUnknownStowdbVariable_IsIgnored()
    {
        var options = new StowServerOptions();
        var environment = new Hashtable
        {
            ["STOWDB_TOKEN"] = "stow_a_b",          // the tools'
            ["STOWDB_CONFIG"] = "somewhere.json",   // the tools'
            ["STOWDB_ADMIN_TOKEN"] = "stow_a_b",    // the first start's
            ["STOWDB_API_PORTT"] = "1",             // a typing mistake in shared space
            ["PATH"] = "x",
        };

        var act = () => EnvironmentOverrides.Apply(options, environment);

        act.Should().NotThrow();
        options.Api.Port.Should().Be(5000);
    }

    [Theory]
    [InlineData("STOWDB_API_PORT", "five", "api.port")]
    [InlineData("STOWDB_EXPLORER_ENABLED", "yes", "explorer.enabled")]
    [InlineData("STOWDB_RATELIMIT_WINDOW", "5", "not a duration")]
    [InlineData("STOWDB_DURABILITYMODE", "careful", "Buffered, Interval, Strict")]
    public void AValueThatCannotBeRead_IsRefused_NamingTheVariable(string variable, string value, string named)
    {
        var act = () => EnvironmentOverrides.Apply(new StowServerOptions(), new Hashtable { [variable] = value });

        act.Should().Throw<ConfigurationException>().Which.Message.Should().Contain(variable).And.Contain(named);
    }

    [Fact]
    public void OneClusterVariable_MakesTheSection()
    {
        var options = new StowServerOptions();

        EnvironmentOverrides.Apply(options, new Hashtable { ["STOWDB_CLUSTER_SECRET"] = "s" });

        options.Cluster.Should().NotBeNull();
        options.Cluster.Secret.Should().Be("s");
    }
}

/// <summary>Spec 002 R1.4, R3.4: every leaf printed, secrets masked, and the port lines in the format the scripts read.</summary>
public class EffectiveConfigurationPrinterTests
{
    private static string Print(StowServerOptions options)
    {
        var writer = new StringWriter();
        EffectiveConfigurationPrinter.Print(options, writer);
        return writer.ToString();
    }

    [Fact]
    public void Secrets_AreMasked_AndNeverPrinted()
    {
        var options = new StowServerOptions();
        options.Api.Tls.CertificatePassword = "hunter2";
        options.Explorer.Tls.CertificatePassword = "hunter3";
        options.Cluster = new ClusterOptions { Name = "a", Secret = "hunter4" };

        var printed = Print(options);

        printed.Should().NotContain("hunter", "a password on a console is a password in a screen-share");
        Regex.Matches(printed, Regex.Escape(EffectiveConfigurationPrinter.Masked)).Should().HaveCount(3);
        printed.Should().MatchRegex(@"(?m)^\s+api\.tls\.certificatePassword\s+: \*{8}\r?$");
        printed.Should().MatchRegex(@"(?m)^\s+cluster\.secret\s+: \*{8}\r?$");
    }

    [Fact]
    public void ASecretThatIsNotSet_SaysSo_RatherThanLookSet()
    {
        Print(new StowServerOptions()).Should().MatchRegex(@"(?m)^\s+api\.tls\.certificatePassword\s+: \(not set\)\r?$");
    }

    [Fact]
    public void ThePortLines_AreInTheFormatTheServiceScriptsRead()
    {
        var options = new StowServerOptions();
        options.Api.Port = 5100;
        options.Explorer.Port = 5101;

        var printed = Print(options);

        // scripts/install-service.ps1 and .sh read exactly these (design § 7).
        Regex.Match(printed, @"(?m)^\s+api\.port\s+:\s+(\d+)").Groups[1].Value.Should().Be("5100");
        Regex.Match(printed, @"(?m)^\s+explorer\.port\s+:\s+(\d+)").Groups[1].Value.Should().Be("5101");
        printed.Should().MatchRegex(@"(?m)^\s+explorer\.enabled\s+:\s+True");
    }

    [Fact]
    public void EveryLeafThatIsSet_IsPrinted_WithItsFullKey()
    {
        var printed = Print(new StowServerOptions());

        foreach (var leaf in ConfigurationSchema.Leaves.Where(l => !l.Path.StartsWith("cluster.", StringComparison.Ordinal)))
        {
            printed.Should().MatchRegex($@"(?m)^\s+{Regex.Escape(leaf.Path)}\s+: ", $"{leaf.Path} is a setting in force");
        }

        printed.Should().Contain("the server runs alone", "with no cluster section, that is what is in force");
    }
}

/// <summary>
/// Spec 002 design § 8: the shipped <c>config/stowdb.json</c> lists every leaf, and every default in it is the code's.
/// </summary>
public class ShippedConfigurationTests
{
    /// <summary>
    /// The leaves whose shipped value is deliberately not the code's default: the two the layout decides. The code has
    /// no data directory and no backup root of its own; the archive has <c>data\</c> and <c>backups\</c>.
    /// </summary>
    private static readonly Dictionary<string, string> ShippedAsLayout = new()
    {
        ["dataDir"] = "../data",
        ["backup.root"] = "../backups",
    };

    private static string ShippedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "config", "stowdb.json");
    }

    private static JsonElement? Find(JsonElement root, string path)
    {
        var current = root;
        foreach (var step in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(step, out current))
            {
                return null;
            }
        }

        return current;
    }

    [Fact]
    public void ItListsEveryLeaf_AndEveryDefaultIsTheCodes()
    {
        using var shipped = JsonDocument.Parse(
            File.ReadAllText(ShippedPath()),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var defaults = new StowServerOptions();

        // The cluster is the one section the file does not list: a fresh install runs alone (spec 003 R14.1).
        foreach (var leaf in ConfigurationSchema.Leaves.Where(l => !l.Path.StartsWith("cluster.", StringComparison.Ordinal)))
        {
            var found = Find(shipped.RootElement, leaf.Path);
            found.Should().NotBeNull($"the shipped file states every setting, and '{leaf.Path}' is one");
            var value = found!.Value;

            if (ShippedAsLayout.TryGetValue(leaf.Path, out var layout))
            {
                value.GetString().Should().Be(layout, $"'{leaf.Path}' is the archive's own folder");
                continue;
            }

            var expected = leaf.Read(defaults, out _);
            var because = $"'{leaf.Path}' in the shipped file is the code's default";
            switch (expected)
            {
                case null: value.ValueKind.Should().Be(JsonValueKind.Null, because); break;
                case string text: value.GetString().Should().Be(text, because); break;
                case bool flag: value.GetBoolean().Should().Be(flag, because); break;
                case int number: value.GetInt32().Should().Be(number, because); break;
                case long number: value.GetInt64().Should().Be(number, because); break;
                case TimeSpan duration: value.GetString().Should().Be(duration.ToString("c", CultureInfo.InvariantCulture), because); break;
                case Enum name: value.GetString().Should().Be(name.ToString(), because); break;
                default: throw new InvalidOperationException($"No comparison for {leaf.Path} of type {expected.GetType().Name}.");
            }
        }
    }

    [Fact]
    public void ItLoads_AsTheServerLoadsIt()
    {
        var loaded = ConfigurationLoader.Load(ShippedPath(), new Hashtable());

        var config = Path.GetDirectoryName(ShippedPath())!;
        loaded.Options.DataDir.Should().Be(Path.GetFullPath(Path.Combine(config, "..", "data")));
        loaded.Options.Backup.Root.Should().Be(Path.GetFullPath(Path.Combine(config, "..", "backups")));
        loaded.Options.Api.Port.Should().Be(5000, "stowdbs serves the code's default ports (open question 1)");
        loaded.Options.Explorer.Port.Should().Be(5001);
        loaded.Options.Api.IsLoopback.Should().BeTrue();
        loaded.Options.Cluster.Should().BeNull();
    }
}
