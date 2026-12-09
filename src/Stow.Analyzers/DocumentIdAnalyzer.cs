using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stow.Analyzers;

/// <summary>
/// STOW004: the id rules of spec 010 R2, reported at build time where the client would refuse the type, or quietly treat
/// a would-be id as an ordinary field. The id is the property marked [StowId], else the property named exactly Id; it is
/// a Guid or a string; it is always stored as 'id'. A document type may have no id property at all.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DocumentIdAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.IdMappingRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeClassDeclaration, SyntaxKind.ClassDeclaration);
    }

    private static void AnalyzeClassDeclaration(SyntaxNodeAnalysisContext context)
    {
        var classDeclaration = (ClassDeclarationSyntax)context.Node;
        var classSymbol = context.SemanticModel.GetDeclaredSymbol(classDeclaration);

        if (classSymbol == null || classSymbol.IsAbstract)
            return;

        // Document types are the ones that declare their stow_box.
        var hasBoxAttr = classSymbol.GetAttributes().Any(a =>
            a.AttributeClass?.Name is "BoxAttribute" or "Box");

        if (!hasBoxAttr)
            return;

        var properties = classSymbol.GetMembers().OfType<IPropertySymbol>()
            .Where(p => p.DeclaredAccessibility == Accessibility.Public && !p.IsStatic)
            .ToList();

        var marked = properties.Where(p => HasAttribute(p, "StowIdAttribute", "StowId")).ToList();
        if (marked.Count > 1)
        {
            Report(context, classDeclaration,
                $"'{classSymbol.Name}' marks {string.Join(" and ", marked.Select(p => p.Name))} with [StowId]. A document has one id property.");
            return;
        }

        var id = marked.FirstOrDefault() ?? properties.FirstOrDefault(p => p.Name == "Id");
        if (id == null)
        {
            // An id-less type is allowed; but a property named like an id is probably meant to be one.
            var lookalike = properties.FirstOrDefault(p => p.Name == classSymbol.Name + "Id");
            if (lookalike != null)
            {
                Report(context, classDeclaration,
                    $"'{classSymbol.Name}' has no Id property, so '{lookalike.Name}' is an ordinary field and the server makes the id. "
                    + $"Mark '{lookalike.Name}' with [StowId] if it is the id.");
            }

            return;
        }

        var typeName = id.Type.ToDisplayString();
        if (typeName is not ("System.Guid" or "string"))
        {
            Report(context, classDeclaration,
                $"'{classSymbol.Name}.{id.Name}' is the id but is a {id.Type.Name}. A StowDB id is a UUIDv7, held in a Guid or a string property.");
            return;
        }

        if (HasAttribute(id, "StowFieldAttribute", "StowField"))
        {
            Report(context, classDeclaration,
                $"'{classSymbol.Name}.{id.Name}' is the id and also has [StowField]. The id is always stored as 'id'.");
        }
    }

    private static bool HasAttribute(ISymbol symbol, params string[] names) =>
        symbol.GetAttributes().Any(a => names.Contains(a.AttributeClass?.Name));

    private static void Report(SyntaxNodeAnalysisContext context, ClassDeclarationSyntax declaration, string message) =>
        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.IdMappingRule, declaration.Identifier.GetLocation(), message));
}
