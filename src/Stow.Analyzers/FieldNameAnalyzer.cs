using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stow.Analyzers;

/// <summary>
/// STOW006: [StowField] and [JsonPropertyName] on one property name it differently (spec 010 R3.4). [StowField] wins for
/// StowDB, so the property is stored under one name and serialised elsewhere under another; that should be deliberate.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FieldNameAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.FieldNameConflictRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        var stowName = NameFrom(property, "StowFieldAttribute");
        var jsonName = NameFrom(property, "JsonPropertyNameAttribute");

        if (stowName == null || jsonName == null || stowName == jsonName)
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.FieldNameConflictRule,
            property.Locations.FirstOrDefault(),
            property.Name, stowName, jsonName));
    }

    private static string NameFrom(IPropertySymbol property, string attribute) =>
        property.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name == attribute)?
            .ConstructorArguments.FirstOrDefault().Value as string;
}
