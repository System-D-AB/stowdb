using System.Text.Json;
using FluentAssertions;
using Stow.Hosting;
using Xunit;

namespace Stow.Server.Tests;

/// <summary>R7.1, spec 002 R1.4: a configuration file that holds a key StowDB does not know is refused, naming the key.</summary>
public class ConfigurationValidationTests
{
    [Fact]
    public void KnownConfigurationKeys_PassValidation()
    {
        using var config = JsonDocument.Parse("""
            {
              "dataDir": "data/stowdb",
              "api": { "host": "127.0.0.1", "port": 5000, "tls": { "enabled": false } },
              "explorer": { "enabled": true, "host": "127.0.0.1", "port": 5001 },
              "rateLimit": { "enabled": true, "permitLimit": 100 }
            }
            """);

        var act = () => ConfigurationValidator.Validate(config.RootElement, "stowdb.json");

        act.Should().NotThrow();
    }

    [Fact]
    public void KeyNames_AreMatchedWithoutRegardToCase_AsTheyAreRead()
    {
        using var config = JsonDocument.Parse("""{ "DataDir": "data", "Api": { "Port": 5000 } }""");

        var act = () => ConfigurationValidator.Validate(config.RootElement, "stowdb.json");

        act.Should().NotThrow();
    }

    [Fact]
    public void UnknownConfigurationKey_ThrowsConfigurationValidationException()
    {
        using var config = JsonDocument.Parse("""
            { "dataDir": "data/stowdb", "mispelledKey": true, "api": { "host": "127.0.0.1", "prot": 5000 } }
            """);

        var act = () => ConfigurationValidator.Validate(config.RootElement, "stowdb.json");

        act.Should().Throw<ConfigurationValidationException>()
            .WithMessage("stowdb.json: unknown configuration keys*'mispelledKey'*'api.prot'*");
    }

    [Fact]
    public void AFileThatIsNotAnObject_IsRefused()
    {
        using var config = JsonDocument.Parse("[]");

        var act = () => ConfigurationValidator.Validate(config.RootElement, "stowdb.json");

        act.Should().Throw<ConfigurationValidationException>().WithMessage("*JSON object of settings*");
    }
}
