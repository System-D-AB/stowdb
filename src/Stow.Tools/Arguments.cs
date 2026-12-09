using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Stow.Tools;

/// <summary>A command line the operator got wrong. Exit 2, and the message says what to give.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A verb's command line: positional words, and options. An option is <c>--name value</c>, <c>--name=value</c> or a
/// flag. Every option a verb does not read is refused by name, so a misspelling never passes silently.
/// </summary>
public sealed class Arguments
{
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal)
    {
        "deep", "dry-run", "yes", "json", "online", "offline", "help",
    };

    /// <summary>Whether <paramref name="name"/>, without its dashes, is an option that takes no value.</summary>
    public static bool IsFlag(string name) => Flags.Contains(name);

    private readonly Dictionary<string, List<string>> _options = new(StringComparer.Ordinal);
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);

    public Arguments(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                Positional.Add(arg);
                continue;
            }

            var name = arg[2..];
            string? value = null;
            var equals = name.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                value = name[(equals + 1)..];
                name = name[..equals];
            }
            else if (!Flags.Contains(name))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new UsageException($"--{name} needs a value.");
                }

                value = args[++i];
            }

            if (!_options.TryGetValue(name, out var values))
            {
                _options[name] = values = [];
            }

            values.Add(value ?? "true");
        }
    }

    public List<string> Positional { get; } = [];

    public string? Option(string name)
    {
        _read.Add(name);
        return _options.TryGetValue(name, out var values) ? values[^1] : null;
    }

    public IReadOnlyList<string> Options(string name)
    {
        _read.Add(name);
        return _options.TryGetValue(name, out var values) ? values : [];
    }

    public bool Flag(string name)
    {
        _read.Add(name);
        return _options.TryGetValue(name, out var values) && values[^1] is not "false";
    }

    public string Required(string name, string what) =>
        Option(name) ?? throw new UsageException($"--{name} is required: {what}.");

    public int? Int(string name)
    {
        var text = Option(name);
        if (text is null)
        {
            return null;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException($"--{name} is '{text}'; give a whole number.");
    }

    public double? Number(string name)
    {
        var text = Option(name);
        if (text is null)
        {
            return null;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new UsageException($"--{name} is '{text}'; give a number above 0.");
    }

    /// <summary>The <paramref name="index"/>th positional word, or a refusal naming it.</summary>
    public string Word(int index, string what) =>
        index < Positional.Count ? Positional[index] : throw new UsageException($"Give {what}.");

    /// <summary>Refuses every option the verb did not read, and positional words past <paramref name="words"/>.</summary>
    public void EnsureAllRead(int words)
    {
        var unknown = _options.Keys.Where(k => !_read.Contains(k)).Select(k => "--" + k).ToList();
        if (unknown.Count > 0)
        {
            throw new UsageException($"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not an option" : "are not options")} of this verb. See --help.");
        }

        if (Positional.Count > words)
        {
            throw new UsageException($"'{Positional[words]}' was not expected here. See --help.");
        }
    }
}
