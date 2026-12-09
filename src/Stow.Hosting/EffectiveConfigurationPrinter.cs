// Origin: Highway, src/Highway.Server.Host/Configuration/EffectiveConfigurationPrinter.cs (spec 002 design § 2).
// Changed: the lines come from ConfigurationSchema, one per leaf, each with its full dotted key.
using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Stow.Hosting;

/// <summary>
/// Prints the effective configuration for <c>stowdbs --validate</c> (spec 002 R1.4), with secrets masked: a password
/// on a console is a password in a screen-share, a log aggregator and a support ticket.
///
/// <para><b>The line format is a contract.</b> Each setting is one line, <c>  {key} : {value}</c>, with the key's
/// full dotted path. The service scripts read <c>api.port</c>, <c>explorer.enabled</c> and <c>explorer.port</c> from
/// these lines to refuse a port already held (R4.4, R5.2).</para>
/// </summary>
public static class EffectiveConfigurationPrinter
{
    public const string Masked = "********";
    public const string NotSet = "(not set)";

    public static void Print(StowServerOptions options, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(writer);
        var width = ConfigurationSchema.Leaves.Max(leaf => leaf.Path.Length);
        writer.WriteLine("Effective configuration (secrets masked):");
        writer.WriteLine();
        string? section = null;
        foreach (var leaf in ConfigurationSchema.Leaves)
        {
            var value = leaf.Read(options, out var set);
            if (!set)
            {
                continue;   // a section that is not set (the cluster) is one line, below
            }

            var first = leaf.Path.Split('.')[0];
            if (section is not null && first != section)
            {
                writer.WriteLine();
            }

            section = first;
            writer.WriteLine($"  {leaf.Path.PadRight(width)} : {Format(leaf, value)}");
        }

        writer.WriteLine();
        if (options.Cluster is null)
        {
            writer.WriteLine($"  {"cluster".PadRight(width)} : {NotSet}, the server runs alone");
            return;
        }

        foreach (var node in options.Cluster.Nodes)
        {
            writer.WriteLine($"  {"cluster.nodes".PadRight(width)} : {node.Name} priority {node.Priority}, api {node.Api}, replication {node.Replication}");
        }
    }

    private static string Format(ConfigurationLeaf leaf, object? value)
    {
        var empty = value is null || (value is string text && text.Length == 0);
        if (leaf.IsSecret)
        {
            return empty ? NotSet : Masked;
        }

        return value switch
        {
            null => NotSet,
            string s when s.Length == 0 => NotSet,
            TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? NotSet,
        };
    }
}
