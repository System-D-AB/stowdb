using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Stow.Client.Serialization;

namespace Stow.Client.Mapping;

/// <summary>A <c>[Box]</c> type's stow_box and the indexes its attributes declare (spec 013 R1, R2).</summary>
internal sealed record DesiredBox(string Box, IReadOnlyList<IndexDefinition> Indexes, IReadOnlyList<Type> Types);

/// <summary>R2.2: a member's CLR type as a declared index type, or a refusal by name.</summary>
internal static class DeclaredTypes
{
    public static (string Type, bool IsArray) Of(Type clr, StowSerializer serializer, string where)
    {
        var type = Nullable.GetUnderlyingType(clr) ?? clr;
        if (type != typeof(string) && ElementOf(type) is { } element)
        {
            var inner = Nullable.GetUnderlyingType(element) ?? element;
            if (inner != typeof(string) && ElementOf(inner) is not null)
            {
                throw new StowMappingException($"{where} is an array of arrays, which no index can hold (V19).");
            }

            return (Scalar(inner, serializer, where), true);
        }

        return (Scalar(type, serializer, where), false);
    }

    /// <summary>The element type of an array or an <see cref="IEnumerable{T}"/>; null for anything else, and for a dictionary.</summary>
    public static Type? ElementOf(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (type.GetInterfaces().Append(type).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>)))
        {
            return null;
        }

        var enumerable = type.GetInterfaces().Append(type)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    private static string Scalar(Type type, StowSerializer serializer, string where)
    {
        if (type == typeof(string) || type == typeof(char))
        {
            return IndexFieldType.String;
        }

        if (type == typeof(bool))
        {
            return IndexFieldType.Boolean;
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            return IndexFieldType.Timestamp;
        }

        if (type == typeof(Guid))
        {
            return IndexFieldType.Guid;
        }

        if (type.IsEnum)
        {
            // As the configured convention writes it: by name (the default) or as its number (spec 010 R4.4).
            var sample = JsonSerializer.SerializeToElement(Activator.CreateInstance(type), type, serializer.Options);
            return sample.ValueKind == JsonValueKind.String ? IndexFieldType.String : IndexFieldType.Number;
        }

        if (Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32
            or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal)
        {
            return IndexFieldType.Number;
        }

        throw new StowMappingException(
            $"{where} is a {type.Name}, which no index type holds. An index field is a string, a number, a boolean, an instant "
            + "(DateTime, DateTimeOffset), a Guid or an enum, or an array of one of them.");
    }
}

/// <summary>R1.5: the default name of a single-field index, from its wire path.</summary>
internal static class IndexNames
{
    public static string For(string path)
    {
        var name = new StringBuilder("ix_");
        foreach (var c in path.Replace("[]", "_", StringComparison.Ordinal).Replace('.', '_'))
        {
            if (c != '_' || name[^1] != '_')
            {
                name.Append(c);
            }
        }

        return name.ToString().TrimEnd('_');
    }
}

/// <summary>R1–R2: reads <c>[Indexed]</c> and <c>[Index]</c> from a <c>[Box]</c> type into the definitions a hand declaration would send.</summary>
internal static class ModelDeclarations
{
    public static string BoxOf(Type type) =>
        type.GetCustomAttribute<BoxAttribute>()?.Name
        ?? throw new StowMappingException($"{type.Name} has no [Box], so it names no stow_box to declare (spec 013 R1.1).");

    public static DesiredBox For(Type type, StowSerializer serializer)
    {
        var box = BoxOf(type);
        var map = serializer.Map(type);
        var indexes = new List<IndexDefinition>();

        // Single-field indexes are [Indexed] on a property: of the box type, or of a class embedded in it, at any depth
        // (spec 013 R1.2, amended: option A). An embedded class reached twice gives an index for each path.
        Walk(type, "", [type]);

        void Walk(Type current, string prefix, HashSet<Type> enclosing)
        {
            var currentMap = serializer.Map(current);
            foreach (var property in current.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var memberPath = prefix + property.Name;
                if (property.GetCustomAttribute<IndexedAttribute>() is { } indexed)
                {
                    var where = $"{type.Name}.{memberPath}";
                    if (indexed.Kind is not (IndexKind.Equality or IndexKind.Range))
                    {
                        throw new StowMappingException(indexed.Kind switch
                        {
                            IndexKind.Unique => $"{where}: write [Indexed(Unique = true)]; Unique is not a Kind (spec 013 R1.2).",
                            IndexKind.Compound => $"{where}: a compound index is [Index(name, members…)] on the type, not a Kind (spec 013 R1.2).",
                            _ => $"{where}: an array member is multikey by itself; Kind is Equality or Range (spec 013 R1.2).",
                        });
                    }

                    var field = Field(map, serializer, type, memberPath, indexed.IgnoreCase);
                    indexes.Add(Definition(indexed.Name ?? IndexNames.For(field.Path), indexed.Kind, indexed.Unique, indexed.Direction, [field]));
                    continue;
                }

                if (!currentMap.TryGet(property.Name, out var stored) || Embedded(stored.MemberType) is not { } embedded)
                {
                    continue;
                }

                if (enclosing.Contains(embedded.Type))
                {
                    continue;   // a type that contains itself: its indexes are declared where it first appears
                }

                Walk(embedded.Type, memberPath + (embedded.IsArray ? "[]." : "."), [.. enclosing, embedded.Type]);
            }
        }

        foreach (var compound in type.GetCustomAttributes<IndexAttribute>())
        {
            if (compound.Members.Count < 2)
            {
                throw new StowMappingException(compound.Members.Count == 0
                    ? $"{type.Name}: [Index(\"{compound.Name}\")] names no members."
                    : $"{type.Name}: [Index(\"{compound.Name}\")] names one member. A single-field index is [Indexed] on the property, also inside an embedded class; [Index] is for compound indexes (spec 013 R1.3).");
            }

            var fields = compound.Members.Select(m => Field(map, serializer, type, m, compound.IgnoreCase)).ToList();
            indexes.Add(Definition(compound.Name, IndexKind.Equality, compound.Unique, compound.Direction, fields));
        }

        var twice = indexes.GroupBy(i => i.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
        {
            throw new StowMappingException($"{type.Name} declares the index name '{twice.Key}' twice. Give one of them another Name.");
        }

        return new DesiredBox(box, indexes, [type]);
    }

    /// <summary>The class a member embeds, directly or as the elements of an array; null for a value the index types hold.</summary>
    private static (Type Type, bool IsArray)? Embedded(Type memberType)
    {
        var type = Nullable.GetUnderlyingType(memberType) ?? memberType;
        var isArray = false;
        if (type != typeof(string) && DeclaredTypes.ElementOf(type) is { } element)
        {
            type = Nullable.GetUnderlyingType(element) ?? element;
            isArray = true;
        }

        var scalar = type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(Guid) || type == typeof(object);
        if (scalar || type.IsInterface || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>)))
        {
            return null;
        }

        return type.IsClass || (type.IsValueType && !type.IsPrimitive) ? (type, isArray) : null;
    }

    private static IndexDefinition Definition(string name, IndexKind kind, bool unique, IndexDirection direction, List<IndexField> fields) => new()
    {
        Name = name,
        Kind = kind == IndexKind.Range ? "range" : "equality",
        IsUnique = unique,
        Direction = direction == IndexDirection.Descending ? "desc" : "asc",
        Fields = fields,
    };

    /// <summary>A member path (<c>"Lines[].Sku"</c>, <c>"ShipTo.City"</c>) as its wire path, declared type and array flag (R2.1, R2.2).</summary>
    private static IndexField Field(StowTypeMap root, StowSerializer serializer, Type owner, string members, bool ignoreCase)
    {
        var where = $"{owner.Name}.{members}";
        var map = root;
        var path = new StringBuilder();
        var crossesArray = false;
        Type current = owner;
        var segments = members.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            var elements = segment.EndsWith("[]", StringComparison.Ordinal);
            var name = elements ? segment[..^2] : segment;
            if (!map.TryGet(name, out var member))
            {
                throw new StowMappingException($"{where}: {current.Name} has no stored member '{name}'.");
            }

            path.Append(i == 0 ? "" : ".").Append(member.WireName);
            current = member.MemberType;
            if (elements)
            {
                current = DeclaredTypes.ElementOf(Nullable.GetUnderlyingType(current) ?? current)
                    ?? throw new StowMappingException($"{where}: '{name}' is not an array, so it has no '[]'.");
                path.Append("[]");
                crossesArray = true;
            }

            if (i < segments.Length - 1)
            {
                map = serializer.Map(Nullable.GetUnderlyingType(current) ?? current);
            }
        }

        var (type, isArray) = DeclaredTypes.Of(current, serializer, where);
        if (ignoreCase && type != IndexFieldType.String)
        {
            throw new StowMappingException($"{where} is a {type}; IgnoreCase applies to strings only (spec 013 R2.4).");
        }

        return new IndexField(path.ToString(), type, isArray || crossesArray) { IgnoreCase = ignoreCase };
    }
}
