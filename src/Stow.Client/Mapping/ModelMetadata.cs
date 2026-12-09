using System;
using System.Reflection;

namespace Stow.Client.Mapping;

public sealed class ModelMetadata<T>
{
    public string DefaultBoxName { get; }
    public IIdAccessor<T> IdAccessor { get; }

    public ModelMetadata()
    {
        var type = typeof(T);

        var boxAttr = type.GetCustomAttribute<BoxAttribute>();
        DefaultBoxName = boxAttr?.Name ?? PluralizeAndLower(type.Name);

        // A type names its stow_box, never its database: the handle it is used through decides (spec 014 R3).
        IdRules.Validate(type);   // spec 010 R2.2: refused when first used, by name
        IdAccessor = new IdAccessor<T>();
    }

    private static string PluralizeAndLower(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        var lower = name.ToLowerInvariant();

        if (lower.EndsWith('y') && !lower.EndsWith("ay") && !lower.EndsWith("ey") && !lower.EndsWith("oy") && !lower.EndsWith("uy"))
        {
            return lower[..^1] + "ies";
        }

        if (lower.EndsWith('s') || lower.EndsWith('x') || lower.EndsWith('z') || lower.EndsWith("ch") || lower.EndsWith("sh"))
        {
            return lower + "es";
        }

        return lower + "s";
    }
}

public static class ModelMetadataCache<T>
{
    // Lazy rather than a static initializer: a type that cannot be mapped is refused with its StowMappingException,
    // not a TypeInitializationException, and every later use is refused the same way.
    private static readonly Lazy<ModelMetadata<T>> Cache = new(() => new ModelMetadata<T>());

    public static ModelMetadata<T> Metadata => Cache.Value;
}
