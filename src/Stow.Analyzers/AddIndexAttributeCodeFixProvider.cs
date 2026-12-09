using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Stow.Analyzers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddIndexAttributeCodeFixProvider)), Shared]
public sealed class AddIndexAttributeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.UnindexedFieldRule.Id, DiagnosticDescriptors.NonRangeSortRule.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root == null) return;

        var diagnostic = context.Diagnostics.First();
        var diagnosticSpan = diagnostic.Location.SourceSpan;

        var node = root.FindNode(diagnosticSpan);
        var memberAccess = node as MemberAccessExpressionSyntax ?? node.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault();
        if (memberAccess == null) return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel == null) return;

        var propertySymbol = semanticModel.GetSymbolInfo(memberAccess).Symbol as IPropertySymbol;
        if (propertySymbol == null) return;

        var declaringSyntaxRef = propertySymbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (declaringSyntaxRef == null) return;

        var propertyDecl = await declaringSyntaxRef.GetSyntaxAsync(context.CancellationToken).ConfigureAwait(false) as PropertyDeclarationSyntax;
        if (propertyDecl == null) return;

        var indexKind = diagnostic.Id == DiagnosticDescriptors.NonRangeSortRule.Id ? "range" : "equality";
        var title = indexKind == "range" ? "Add [Indexed(Kind = IndexKind.Range)] attribute" : "Add [Indexed] attribute";

        context.RegisterCodeFix(
            CodeAction.Create(
                title: title,
                createChangedDocument: c => AddIndexedAttributeAsync(context.Document, propertyDecl, indexKind, c),
                equivalenceKey: title),
            diagnostic);
    }

    private static async Task<Document> AddIndexedAttributeAsync(
        Document document,
        PropertyDeclarationSyntax propertyDecl,
        string kind,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root == null) return document;

        AttributeSyntax attribute;
        if (kind == "range")
        {
            var arg = SyntaxFactory.AttributeArgument(
                SyntaxFactory.NameEquals("Kind"),
                null,
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.IdentifierName("IndexKind"),
                    SyntaxFactory.IdentifierName("Range")));
            var argList = SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(arg));
            attribute = SyntaxFactory.Attribute(SyntaxFactory.IdentifierName("Indexed"), argList);
        }
        else
        {
            attribute = SyntaxFactory.Attribute(SyntaxFactory.IdentifierName("Indexed"));
        }

        var attributeList = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));
        var newPropertyDecl = propertyDecl.AddAttributeLists(attributeList);

        var newRoot = root.ReplaceNode(propertyDecl, newPropertyDecl);
        return document.WithSyntaxRoot(newRoot);
    }
}
