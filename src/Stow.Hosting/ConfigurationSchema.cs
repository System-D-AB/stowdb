using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Stow.Hosting;

/// <summary>
/// One setting of <see cref="StowServerOptions"/>: its dotted path as <c>stowdb.json</c> writes it
/// (<c>api.tls.certificatePath</c>), the sections walked from the root to the object that owns it, and the property.
/// </summary>
public sealed record ConfigurationLeaf(string Path, IReadOnlyList<PropertyInfo> Sections, PropertyInfo Property)
{
    /// <summary>The value type, with <c>Nullable&lt;T&gt;</c> unwrapped.</summary>
    public Type ValueType => Nullable.GetUnderlyingType(Property.PropertyType) ?? Property.PropertyType;

    /// <summary>Whether <c>--validate</c> masks the value and no log ever carries it (spec 002 R3.4).</summary>
    public bool IsSecret =>
        Path.EndsWith(".certificatePassword", StringComparison.OrdinalIgnoreCase)
        || Path.Equals("cluster.secret", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the value is a path, resolved against the configuration file's directory (R2.4).</summary>
    public bool IsPath =>
        Path.Equals("dataDir", StringComparison.OrdinalIgnoreCase)
        || Path.Equals("backup.root", StringComparison.OrdinalIgnoreCase)
        || Path.Equals("cluster.quarantineRoot", StringComparison.OrdinalIgnoreCase)
        || Path.EndsWith(".certificatePath", StringComparison.OrdinalIgnoreCase);

    /// <summary>The value on <paramref name="options"/>, or <paramref name="set"/> false when a section on the way is not set.</summary>
    public object? Read(StowServerOptions options, out bool set)
    {
        object? owner = options;
        foreach (var section in Sections)
        {
            owner = section.GetValue(owner);
            if (owner is null)
            {
                set = false;
                return null;
            }
        }

        set = true;
        return Property.GetValue(owner);
    }

    /// <summary>Sets the value, creating a section on the way that was not set (the cluster, set by one variable).</summary>
    public void Write(StowServerOptions options, object? value)
    {
        object owner = options;
        foreach (var section in Sections)
        {
            var next = section.GetValue(owner);
            if (next is null)
            {
                next = Activator.CreateInstance(section.PropertyType)!;
                section.SetValue(owner, next);
            }

            owner = next;
        }

        Property.SetValue(owner, value);
    }
}

/// <summary>
/// The shape of <c>stowdb.json</c>, read once by reflection from <see cref="StowServerOptions"/>: every leaf, and
/// every key a file may hold. The environment overrides, the printer and the unknown-key check all use this one
/// list, so a setting added to the options is a setting of all three.
/// </summary>
public static class ConfigurationSchema
{
    /// <summary>Every leaf, in the order the options declare them.</summary>
    public static IReadOnlyList<ConfigurationLeaf> Leaves { get; }

    /// <summary>
    /// Every key path a file may hold: the leaves, the sections, and the keys of a listed item with its index written
    /// <c>#</c> (<c>cluster.nodes.#.name</c>).
    /// </summary>
    public static IReadOnlySet<string> KnownKeys { get; }

    static ConfigurationSchema()
    {
        var leaves = new List<ConfigurationLeaf>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(typeof(StowServerOptions), [], "", leaves, keys);
        Leaves = leaves;
        KnownKeys = keys;
    }

    public static ConfigurationLeaf? Find(string path) =>
        Leaves.FirstOrDefault(leaf => leaf.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private static void Walk(Type type, PropertyInfo[] sections, string prefix, List<ConfigurationLeaf>? leaves, HashSet<string> keys)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
            {
                continue;
            }

            var path = prefix + JsonName(property.Name);
            var valueType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            keys.Add(path);

            if (valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof(List<>))
            {
                // A list is the file's alone: one variable cannot address its items.
                var item = valueType.GetGenericArguments()[0];
                if (IsSection(item))
                {
                    Walk(item, [], path + ".#.", leaves: null, keys);
                }

                continue;
            }

            if (IsSection(valueType))
            {
                Walk(valueType, [.. sections, property], path + ".", leaves, keys);
                continue;
            }

            leaves?.Add(new ConfigurationLeaf(path, sections, property));
        }
    }

    private static bool IsSection(Type type) => type.IsClass && type.Namespace == typeof(StowServerOptions).Namespace;

    /// <summary>The JSON name of a member: camel case.</summary>
    private static string JsonName(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
