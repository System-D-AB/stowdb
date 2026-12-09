using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Stow.Hosting;

/// <summary>
/// Refuses a configuration file that holds a key StowDB does not know (spec 002 R1.4, R7.1), naming every such key.
/// A mistyped security or server setting must fail loudly: a key read as nothing leaves the default in force, and
/// the operator believes otherwise.
/// </summary>
public static class ConfigurationValidator
{
    /// <summary>
    /// Checks every key of <paramref name="root"/>, the parsed file, against <see cref="ConfigurationSchema.KnownKeys"/>.
    /// Key names are compared without regard to case, as they are read.
    /// </summary>
    public static void Validate(JsonElement root, string source)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ConfigurationValidationException($"{source}: the configuration is a JSON object of settings, not {Describe(root.ValueKind)}.");
        }

        var unknown = new List<string>();
        Walk(root, "", unknown);
        if (unknown.Count > 0)
        {
            throw new ConfigurationValidationException(
                $"{source}: unknown configuration {(unknown.Count == 1 ? "key" : "keys")} {string.Join(", ", unknown)}. " +
                "A mistyped setting must fail loudly; `stowdbs --validate` prints every setting and its name.");
        }
    }

    private static void Walk(JsonElement element, string prefix, List<string> unknown)
    {
        foreach (var property in element.EnumerateObject())
        {
            var path = prefix + property.Name;
            var known = Normalise(path);
            if (!ConfigurationSchema.KnownKeys.Contains(known))
            {
                unknown.Add($"'{path}'");
                continue;
            }

            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Walk(property.Value, path + ".", unknown);
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            Walk(item, $"{path}.{index}.", unknown);
                        }

                        index++;
                    }

                    break;
            }
        }
    }

    /// <summary>An item's index is written <c>#</c> in the schema: <c>cluster.nodes.0.name</c> is <c>cluster.nodes.#.name</c>.</summary>
    private static string Normalise(string path)
    {
        var steps = path.Split('.');
        for (var i = 0; i < steps.Length; i++)
        {
            if (steps[i].Length > 0 && int.TryParse(steps[i], out _))
            {
                steps[i] = "#";
            }
        }

        return string.Join('.', steps);
    }

    private static string Describe(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Array => "a list",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.Null => "null",
        _ => "a single value",
    };
}
