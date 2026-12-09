using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client;

/// <summary>
/// Turns a C# member name into the field name a document is stored under, when neither <see cref="StowFieldAttribute"/>
/// nor <c>[JsonPropertyName]</c> names it (spec 010 R3.1). It applies to property names only, never to values.
/// </summary>
public interface INamingConvention
{
    string Name(string memberName);
}

/// <summary>How enum values are written (spec 010 R4.2). Values are never transformed: a name is written as declared.</summary>
public interface IEnumConvention
{
    /// <summary>The converter that writes enums, or null to write them as numbers.</summary>
    JsonConverter? CreateConverter();
}

/// <summary>The built-in naming conventions.</summary>
public static class NamingConventions
{
    /// <summary><c>UserName</c> → <c>userName</c>. The default.</summary>
    public static INamingConvention CamelCase { get; } = new CamelCaseNaming();

    /// <summary><c>UserName</c> → <c>UserName</c>.</summary>
    public static INamingConvention AsDeclared { get; } = new AsDeclaredNaming();

    private sealed class CamelCaseNaming : INamingConvention
    {
        public string Name(string memberName) => JsonNamingPolicy.CamelCase.ConvertName(memberName);
    }

    private sealed class AsDeclaredNaming : INamingConvention
    {
        public string Name(string memberName) => memberName;
    }
}

/// <summary>The built-in enum conventions.</summary>
public static class EnumConventions
{
    /// <summary>The member name exactly as declared: <c>Admin</c> → <c>"Admin"</c>, <c>admin</c> → <c>"admin"</c>. The default.</summary>
    public static IEnumConvention Name { get; } = new NameEnums();

    /// <summary>The underlying number.</summary>
    public static IEnumConvention Number { get; } = new NumberEnums();

    private sealed class NameEnums : IEnumConvention
    {
        // No naming policy: the declared name is the value (spec 010 R4.4).
        public JsonConverter? CreateConverter() => new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false);
    }

    private sealed class NumberEnums : IEnumConvention
    {
        public JsonConverter? CreateConverter() => null;
    }
}

/// <summary>
/// What an application may change about how its documents are written (spec 010 R4.2). The rules that other languages
/// and the server depend on are not conventions: the id, nulls, Guids and dates are fixed (R4.5).
/// </summary>
public sealed class StowConventions
{
    public INamingConvention Naming { get; set; } = NamingConventions.CamelCase;

    public IEnumConvention Enums { get; set; } = EnumConventions.Name;
}
