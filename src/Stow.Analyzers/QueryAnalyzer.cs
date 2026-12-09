using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stow.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class QueryAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.UnindexedFieldRule,
            DiagnosticDescriptors.UnsupportedExpressionRule,
            DiagnosticDescriptors.NonRangeSortRule,
            DiagnosticDescriptors.RangeFilterSortMismatchRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
            return;

        var methodName = memberAccess.Name.Identifier.Text;
        if (methodName is not ("Where" or "OrderBy" or "OrderByDescending"))
            return;

        var methodSymbol = (context.SemanticModel.GetSymbolInfo(invocation).Symbol ??
                            context.SemanticModel.GetSymbolInfo(memberAccess).Symbol) as IMethodSymbol;
        if (methodSymbol == null)
            return;

        var typeName = methodSymbol.ContainingType?.Name ?? methodSymbol.ReceiverType?.Name ?? string.Empty;
        if (!typeName.Contains("StowQuery"))
            return;

        if (invocation.ArgumentList.Arguments.Count == 0)
            return;

        var argSyntax = invocation.ArgumentList.Arguments[0].Expression;
        if (argSyntax is not LambdaExpressionSyntax lambda)
            return;

        if (methodName == "Where")
        {
            AnalyzeWhereLambda(context, lambda);
        }
        else if (methodName is "OrderBy" or "OrderByDescending")
        {
            AnalyzeSortLambda(context, lambda);
        }
    }

    private static void AnalyzeWhereLambda(SyntaxNodeAnalysisContext context, LambdaExpressionSyntax lambda)
    {
        var body = lambda.Body;

        // Check for unsupported negation !x.Property
        foreach (var prefixUnary in body.DescendantNodesAndSelf().OfType<PrefixUnaryExpressionSyntax>())
        {
            if (prefixUnary.IsKind(SyntaxKind.LogicalNotExpression))
            {
                var diagnostic = Diagnostic.Create(
                    DiagnosticDescriptors.UnsupportedExpressionRule,
                    prefixUnary.GetLocation(),
                    prefixUnary.ToString());
                context.ReportDiagnostic(diagnostic);
            }
        }

        // Check for property accesses and verify [Indexed] attribute
        foreach (var member in body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>())
        {
            var symbol = context.SemanticModel.GetSymbolInfo(member).Symbol;
            if (symbol is IPropertySymbol propertySymbol)
            {
                var docType = propertySymbol.ContainingType;
                if (docType != null && docType.TypeKind == TypeKind.Class)
                {
                    // If property is Id, it is inherently indexed
                    if (propertySymbol.Name.Equals("Id", System.StringComparison.OrdinalIgnoreCase) ||
                        HasAttribute(propertySymbol, "StowIdAttribute") ||
                        HasAttribute(propertySymbol, "KeyAttribute"))
                    {
                        continue;
                    }

                    if (!HasAttribute(propertySymbol, "IndexedAttribute") && !LeadsCompound(docType, propertySymbol.Name))
                    {
                        var diagnostic = Diagnostic.Create(
                            DiagnosticDescriptors.UnindexedFieldRule,
                            member.GetLocation(),
                            propertySymbol.Name,
                            docType.Name);
                        context.ReportDiagnostic(diagnostic);
                    }
                }
            }
        }
    }

    private static void AnalyzeSortLambda(SyntaxNodeAnalysisContext context, LambdaExpressionSyntax lambda)
    {
        var body = lambda.Body;
        var member = body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault();
        if (member == null) return;

        var symbol = context.SemanticModel.GetSymbolInfo(member).Symbol;
        if (symbol is IPropertySymbol propertySymbol)
        {
            var docType = propertySymbol.ContainingType;
            if (docType != null)
            {
                // Id is inherently ordered
                if (propertySymbol.Name.Equals("Id", System.StringComparison.OrdinalIgnoreCase))
                    return;

                var indexAttr = propertySymbol.GetAttributes()
                    .FirstOrDefault(a => a.AttributeClass?.Name is "IndexedAttribute" or "Indexed");

                // Spec 013 R9.1: [Indexed(Kind = IndexKind.Range)], or an [Index] that holds the member.
                bool isRange = InCompound(docType, propertySymbol.Name);
                if (indexAttr != null)
                {
                    var kind = indexAttr.NamedArguments.FirstOrDefault(n => n.Key == "Kind").Value.Value;
                    if (kind is not null && System.Convert.ToInt32(kind) == 1)
                    {
                        isRange = true;
                    }
                }

                if (!isRange)
                {
                    var diagnostic = Diagnostic.Create(
                        DiagnosticDescriptors.NonRangeSortRule,
                        member.GetLocation(),
                        propertySymbol.Name,
                        docType.Name);
                    context.ReportDiagnostic(diagnostic);
                }

                // Check if there is a preceding Where with a Range comparison on a different field (STOW005)
                var parentInvocation = (context.Node as InvocationExpressionSyntax)?.Expression as MemberAccessExpressionSyntax;
                if (parentInvocation?.Expression is InvocationExpressionSyntax chainedInvocation)
                {
                    if (chainedInvocation.Expression is MemberAccessExpressionSyntax chainedMember &&
                        chainedMember.Name.Identifier.Text == "Where" &&
                        chainedInvocation.ArgumentList.Arguments.Count > 0 &&
                        chainedInvocation.ArgumentList.Arguments[0].Expression is LambdaExpressionSyntax whereLambda)
                    {
                        foreach (var binary in whereLambda.Body.DescendantNodesAndSelf().OfType<BinaryExpressionSyntax>())
                        {
                            if (binary.IsKind(SyntaxKind.GreaterThanExpression) ||
                                binary.IsKind(SyntaxKind.GreaterThanOrEqualExpression) ||
                                binary.IsKind(SyntaxKind.LessThanExpression) ||
                                binary.IsKind(SyntaxKind.LessThanOrEqualExpression))
                            {
                                var whereProp = binary.DescendantNodes().OfType<MemberAccessExpressionSyntax>().FirstOrDefault();
                                if (whereProp != null)
                                {
                                    var whereSymbol = context.SemanticModel.GetSymbolInfo(whereProp).Symbol as IPropertySymbol;
                                    if (whereSymbol != null && !string.Equals(whereSymbol.Name, propertySymbol.Name, System.StringComparison.Ordinal))
                                    {
                                        var diagnostic = Diagnostic.Create(
                                            DiagnosticDescriptors.RangeFilterSortMismatchRule,
                                            context.Node.GetLocation(),
                                            whereSymbol.Name,
                                            propertySymbol.Name);
                                        context.ReportDiagnostic(diagnostic);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>The member lists of the type's compound [Index] declarations, each a list of top-level member names.</summary>
    private static System.Collections.Generic.IEnumerable<string[]> Compounds(INamedTypeSymbol type) =>
        type.GetAttributes()
            .Where(a => a.AttributeClass?.Name is "IndexAttribute" && a.ConstructorArguments.Length > 1)
            .Select(a => a.ConstructorArguments[1].Values.Select(v => (v.Value as string ?? "").Split('.')[0].Replace("[]", "")).ToArray());

    private static bool LeadsCompound(INamedTypeSymbol type, string member) =>
        Compounds(type).Any(m => m.Length > 0 && m[0] == member);

    private static bool InCompound(INamedTypeSymbol type, string member) =>
        Compounds(type).Any(m => m.Contains(member));

    private static bool HasAttribute(ISymbol symbol, string attributeName)
    {
        var targetName = attributeName.EndsWith("Attribute") ? attributeName.Substring(0, attributeName.Length - 9) : attributeName;
        return symbol.GetAttributes().Any(a =>
        {
            var name = a.AttributeClass?.Name ?? string.Empty;
            var unadorned = name.EndsWith("Attribute") ? name.Substring(0, name.Length - 9) : name;
            return string.Equals(unadorned, targetName, System.StringComparison.OrdinalIgnoreCase);
        });
    }
}
