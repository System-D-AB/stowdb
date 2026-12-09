// Origin: Highway, src/Highway.Server.Host/Configuration/EnvironmentOverrides.cs (spec 002 design § 2). Changed: the
// prefix, the leaves come from ConfigurationSchema, and there are no aliases.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Stow.Hosting;

/// <summary>
/// Environment-variable overrides (spec 002 R3.3). Every leaf key of the configuration has one variable:
/// <c>STOWDB_</c> plus the dotted path with dots as underscores, upper-cased, so <c>api.port</c> is
/// <c>STOWDB_API_PORT</c> and <c>cluster.secret</c> is <c>STOWDB_CLUSTER_SECRET</c>.
///
/// <para>An unknown <c>STOWDB_*</c> variable is ignored, not an error: the process environment is shared space
/// (<c>STOWDB_TOKEN</c>, <c>STOWDB_CONFIG</c> and <c>STOWDB_ADMIN_TOKEN</c> are not settings of the file), and a hard
/// failure there would break innocent shells. The JSON file, which the operator fully owns, is the strict one.</para>
/// </summary>
public static class EnvironmentOverrides
{
    public const string Prefix = "STOWDB_";

    public static string EnvironmentName(string path) => Prefix + path.Replace('.', '_').ToUpperInvariant();

    /// <summary>Every variable name this loader understands.</summary>
    public static IReadOnlyCollection<string> KnownNames { get; } =
        ConfigurationSchema.Leaves.Select(leaf => EnvironmentName(leaf.Path)).ToArray();

    /// <summary>
    /// Applies every recognised <c>STOWDB_*</c> variable in <paramref name="environment"/> to
    /// <paramref name="options"/>. <paramref name="overriddenPaths"/>, when given, receives the dotted path of each key
    /// an override touched: the loader resolves such a relative path against the working directory, not the file's.
    /// </summary>
    public static void Apply(StowServerOptions options, IDictionary environment, HashSet<string>? overriddenPaths = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        foreach (DictionaryEntry entry in environment)
        {
            if (entry.Key is not string name || !name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var leaf = ConfigurationSchema.Leaves.FirstOrDefault(
                candidate => string.Equals(EnvironmentName(candidate.Path), name, StringComparison.OrdinalIgnoreCase));
            if (leaf is null)
            {
                continue;   // unknown STOWDB_* variables are ignored: see the class's remarks
            }

            leaf.Write(options, Convert(entry.Value as string, leaf, name));
            overriddenPaths?.Add(leaf.Path);
        }
    }

    private static object? Convert(string? raw, ConfigurationLeaf leaf, string variable)
    {
        if (raw is null)
        {
            throw new ConfigurationException($"{variable} has no value.");
        }

        var type = leaf.ValueType;
        try
        {
            if (type == typeof(string))
            {
                return raw;
            }

            if (type == typeof(int))
            {
                return int.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }

            if (type == typeof(long))
            {
                return long.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }

            if (type == typeof(bool))
            {
                return bool.Parse(raw);
            }

            if (type == typeof(TimeSpan))
            {
                // Require the explicit form: a bare number would silently mean days.
                if (!raw.Contains(':') || !TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out var duration))
                {
                    throw new ConfigurationException($"{variable}: '{raw}' is not a duration. Use \"hh:mm:ss\", for example \"00:00:07\".");
                }

                return duration;
            }

            if (type.IsEnum)
            {
                return Enum.Parse(type, raw, ignoreCase: true);
            }
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
        {
            var allowed = type.IsEnum ? $" It is one of: {string.Join(", ", Enum.GetNames(type))}." : "";
            throw new ConfigurationException($"{variable}: '{raw}' is not a valid value for {leaf.Path} ({Describe(type)}).{allowed}");
        }

        throw new ConfigurationException($"{variable}: {leaf.Path} cannot be set from the environment.");
    }

    private static string Describe(Type type) =>
        type == typeof(int) || type == typeof(long) ? "a whole number"
        : type == typeof(bool) ? "true or false"
        : type.IsEnum ? "a name"
        : type.Name;
}
