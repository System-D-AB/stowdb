using System;
using System.Linq;
using System.Reflection;

namespace Stow.Client.Mapping;

/// <summary>
/// Which member is a document's id (spec 010 R2.1, R2.2): the property marked <see cref="StowIdAttribute"/>, else the
/// property named exactly <c>Id</c>. Nothing else is ever the id; a type with neither has no id property and the server
/// makes its id.
/// </summary>
internal static class IdRules
{
    public const string WireName = "id";

    public static PropertyInfo? Find(Type type)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        return properties.FirstOrDefault(p => p.IsDefined(typeof(StowIdAttribute), inherit: true))
            ?? properties.FirstOrDefault(p => p.Name == "Id");
    }

    public static bool IsIdType(Type type) => type == typeof(Guid) || type == typeof(string);

    /// <summary>Refuses, by name, a document type whose id cannot be mapped.</summary>
    public static void Validate(Type type)
    {
        var marked = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.IsDefined(typeof(StowIdAttribute), inherit: true))
            .Select(p => p.Name)
            .ToList();
        if (marked.Count > 1)
        {
            throw new StowMappingException(
                $"{type.Name} marks {string.Join(" and ", marked)} with [StowId]. A document has one id property.");
        }

        var markedField = type.GetFields(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(f => f.IsDefined(typeof(StowIdAttribute), inherit: true));
        if (markedField is not null)
        {
            throw new StowMappingException(
                $"{type.Name}.{markedField.Name} is a field marked [StowId]. The id must be a property, of type Guid or string.");
        }

        var id = Find(type);
        if (id is null)
        {
            return;
        }

        if (!IsIdType(id.PropertyType))
        {
            throw new StowMappingException(
                $"{type.Name}.{id.Name} is the id property but is a {id.PropertyType.Name}. A StowDB id is a UUIDv7, held in a "
                + "Guid or a string property.");
        }

        if (id.IsDefined(typeof(StowFieldAttribute), inherit: true))
        {
            throw new StowMappingException(
                $"{type.Name}.{id.Name} is the id property and also has [StowField]. The id is always stored as 'id'.");
        }
    }
}
