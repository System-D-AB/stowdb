using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stow.Analyzers;

/// <summary>
/// The analyzer's copy of spec 013's derivation rules (R1.5, R2.2). The analyzer cannot call the client, so it keeps
/// these, and <c>Stow.Analyzers.Tests</c> holds them equal to the client's <c>DeclaredTypes</c> and <c>IndexNames</c>.
/// </summary>
public static class DeclarationRules
{
    /// <summary>The declared index type of a member type, and whether it is an array; null when no index holds it.</summary>
    public static (string Type, bool IsArray)? DeclaredTypeOf(ITypeSymbol type)
    {
        type = Unwrap(type);
        if (type.SpecialType != SpecialType.System_String && ElementOf(type) is { } element)
        {
            var inner = Unwrap(element);
            if (inner.SpecialType != SpecialType.System_String && ElementOf(inner) is not null)
            {
                return null;
            }

            return Scalar(inner) is { } t ? (t, true) : null;
        }

        return Scalar(type) is { } s ? (s, false) : null;
    }

    /// <summary><c>ix_</c> and the wire path, <c>.</c> and <c>[]</c> as <c>_</c>, runs of <c>_</c> once.</summary>
    public static string IndexName(string path)
    {
        var name = new StringBuilder("ix_");
        foreach (var c in path.Replace("[]", "_").Replace('.', '_'))
        {
            if (c != '_' || name[name.Length - 1] != '_')
            {
                name.Append(c);
            }
        }

        return name.ToString().TrimEnd('_');
    }

    /// <summary>The wire name under the default convention: [StowField], then [JsonPropertyName], then camelCase (spec 010 R3.1).</summary>
    public static string WireName(IPropertySymbol property)
    {
        foreach (var attribute in property.GetAttributes())
        {
            if (attribute.AttributeClass?.Name is "StowFieldAttribute" && attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string stow)
            {
                return stow;
            }
        }

        foreach (var attribute in property.GetAttributes())
        {
            if (attribute.AttributeClass?.Name is "JsonPropertyNameAttribute" && attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string json)
            {
                return json;
            }
        }

        var name = property.Name;
        return name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static ITypeSymbol Unwrap(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    internal static ITypeSymbol? ElementOf(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        var all = type.AllInterfaces.ToList();
        if (type is INamedTypeSymbol named)
        {
            all.Add(named);
        }
        if (all.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>"))
        {
            return null;
        }

        return all.FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
    }

    private static string? Scalar(ITypeSymbol type)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_Char:
                return "string";
            case SpecialType.System_Boolean:
                return "boolean";
            case SpecialType.System_DateTime:
                return "timestamp";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return "number";
        }

        var name = type.ToDisplayString();
        if (name is "System.DateTimeOffset")
        {
            return "timestamp";
        }

        if (name is "System.Guid")
        {
            return "guid";
        }

        // An enum is written by name under the default convention; the client asks its configured convention.
        return type.TypeKind == TypeKind.Enum ? "string" : null;
    }
}

/// <summary>
/// STOW007 and STOW008 (spec 013 R9.2, R9.3): what the client would refuse when it reads a <c>[Box]</c> type's index
/// declarations, reported at build time instead.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeclarationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.UnindexableMemberRule, DiagnosticDescriptors.IndexDeclarationRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ClassDeclaration);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration) is not { } type)
        {
            return;
        }

        // STOW007 on every class: [Indexed] may sit on a [Box] type or on a class embedded in one (spec 013, option A).
        foreach (var property in type.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic))
        {
            var indexed = Indexed(property);
            if (indexed is null)
            {
                continue;
            }

            var location = property.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation();
            var declared = DeclarationRules.DeclaredTypeOf(property.Type);
            if (declared is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnindexableMemberRule, location,
                    $"{type.Name}.{property.Name} is a {property.Type.ToDisplayString()}, which no index type holds"));
                continue;
            }

            if (Named<bool>(indexed, "IgnoreCase") && declared.Value.Type != "string")
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnindexableMemberRule, location,
                    $"{type.Name}.{property.Name} is a {declared.Value.Type}; IgnoreCase applies to strings only"));
            }

            var kind = indexed.NamedArguments.FirstOrDefault(n => n.Key == "Kind").Value.Value;
            if (kind is not null && Convert.ToInt32(kind) is not (0 or 1))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnindexableMemberRule, location,
                    $"{type.Name}.{property.Name}: Kind is Equality or Range; uniqueness is Unique = true, a compound index is [Index], an array member is multikey by itself"));
            }
        }

        if (!type.GetAttributes().Any(a => a.AttributeClass?.Name is "BoxAttribute"))
        {
            return;
        }

        // The box's index names: its own and its embedded classes' [Indexed], by path, and its compound [Index].
        var names = new List<string>();
        Walk(type, "", new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { type });

        void Walk(ITypeSymbol current, string prefix, HashSet<ITypeSymbol> enclosing)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public))
            {
                var path = prefix + DeclarationRules.WireName(property);
                if (Indexed(property) is { } indexed)
                {
                    names.Add(indexed.NamedArguments.FirstOrDefault(n => n.Key == "Name").Value.Value as string ?? DeclarationRules.IndexName(path));
                    continue;
                }

                if (Embedded(property.Type) is { } embedded && enclosing.Add(embedded.Type))
                {
                    Walk(embedded.Type, path + (embedded.IsArray ? "[]." : "."), enclosing);
                    enclosing.Remove(embedded.Type);
                }
            }
        }

        foreach (var compound in type.GetAttributes().Where(a => a.AttributeClass?.Name is "IndexAttribute"))
        {
            var location = compound.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? declaration.Identifier.GetLocation();
            var name = compound.ConstructorArguments.Length > 0 ? compound.ConstructorArguments[0].Value as string : null;
            if (name is not null)
            {
                names.Add(name);
            }

            var members = compound.ConstructorArguments.Length > 1 ? compound.ConstructorArguments[1].Values : ImmutableArray<TypedConstant>.Empty;
            if (members.Length < 2)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.IndexDeclarationRule, location,
                    $"[Index(\"{name}\")] on {type.Name} names {(members.Length == 0 ? "no member" : "one member")}; a single-field index is [Indexed] on the property, also inside an embedded class"));
            }

            foreach (var member in members.Select(m => m.Value as string).Where(m => m is not null))
            {
                if (Resolve(type, member!) is { } missing)
                {
                    context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.IndexDeclarationRule, location,
                        $"[Index] on {type.Name} names '{member}', but {missing}"));
                }
            }
        }

        foreach (var twice in names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.IndexDeclarationRule, declaration.Identifier.GetLocation(),
                $"{type.Name} declares the index name '{twice.Key}' more than once"));
        }
    }

    private static AttributeData? Indexed(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name is "IndexedAttribute");

    /// <summary>The class a member embeds, directly or as array elements; null for a value the index types hold, or a dictionary.</summary>
    private static (ITypeSymbol Type, bool IsArray)? Embedded(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        var isArray = false;
        if (type.SpecialType != SpecialType.System_String && DeclarationRules.ElementOf(type) is { } element)
        {
            type = element;
            isArray = true;
        }

        if (DeclarationRules.DeclaredTypeOf(type) is not null || type.SpecialType == SpecialType.System_Object
            || type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.SpecialType != SpecialType.None
            || type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>"))
        {
            return null;
        }

        return (type, isArray);
    }

    /// <summary>Null when a member path (<c>"Lines[].Sku"</c>) resolves on <paramref name="owner"/>; otherwise why not.</summary>
    private static string? Resolve(ITypeSymbol owner, string path)
    {
        ITypeSymbol current = owner;
        foreach (var segment in path.Split('.'))
        {
            var elements = segment.EndsWith("[]", StringComparison.Ordinal);
            var name = elements ? segment.Substring(0, segment.Length - 2) : segment;
            var property = current.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            if (property is null)
            {
                return $"{current.Name} has no property '{name}'";
            }

            current = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : property.Type;
            if (elements)
            {
                var element = DeclarationRules.ElementOf(current);
                if (element is null)
                {
                    return $"'{name}' is not an array";
                }

                current = element;
            }
        }

        return null;
    }

    private static T Named<T>(AttributeData attribute, string name) =>
        attribute.NamedArguments.FirstOrDefault(n => n.Key == name).Value.Value is T value ? value : default!;
}
