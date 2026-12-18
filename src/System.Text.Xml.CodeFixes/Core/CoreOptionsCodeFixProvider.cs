using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Core;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CoreOptionsCodeFixProvider))]
[Shared]
public sealed class CoreOptionsCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.InvalidXmlOptions,
        DiagnosticIds.NonAotXmlSerializableConverterFactory,
    ];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        Diagnostic diagnostic = context.Diagnostics[0];
        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        if (string.Equals(diagnostic.Id, DiagnosticIds.InvalidXmlOptions, StringComparison.Ordinal))
        {
            if (diagnostic.Properties.TryGetValue(CoreOptionsAnalyzer.ConflictKindProperty, out string? conflictKind)
                && conflictKind is CoreOptionsAnalyzer.ConflictIgnoreNullValues
                    or CoreOptionsAnalyzer.ConflictIgnoreReferenceCycles
                    or CoreOptionsAnalyzer.ConflictXml11FourthEdition)
            {
                AssignmentExpressionSyntax? assignment = node.FirstAncestorOrSelf<AssignmentExpressionSyntax>();
                if (assignment?.Parent is InitializerExpressionSyntax)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Remove conflicting '{assignment.Left.ToString()}' initializer",
                            ct => RemoveInitializerExpressionAsync(context.Document, assignment, ct),
                            equivalenceKey: "RemoveConflictingXmlOption_" + conflictKind),
                        diagnostic);
                }
            }
        }
        else if (string.Equals(diagnostic.Id, DiagnosticIds.NonAotXmlSerializableConverterFactory, StringComparison.Ordinal))
        {
            BaseObjectCreationExpressionSyntax? creation = node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>();
            if (creation is not null)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Use XmlSerializableConverterFactory.CreateAotSafe()",
                        ct => ReplaceWithCreateAotSafeAsync(context.Document, creation, ct),
                        equivalenceKey: "UseCreateAotSafe"),
                    diagnostic);
            }
        }
    }

    private static async Task<Document> RemoveInitializerExpressionAsync(
        Document document,
        AssignmentExpressionSyntax assignment,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || assignment.Parent is not InitializerExpressionSyntax initializer)
        {
            return document;
        }

        int index = initializer.Expressions.IndexOf(assignment);
        if (index < 0)
        {
            return document;
        }

        SyntaxTriviaList removedTrailing = assignment.GetTrailingTrivia();
        bool wasLastWithoutTrailingComma = index == initializer.Expressions.Count - 1
            && initializer.Expressions.SeparatorCount < initializer.Expressions.Count;

        SeparatedSyntaxList<ExpressionSyntax> updatedExpressions = initializer.Expressions.RemoveAt(index);

        // Preserve trailing newline trivia when removing the last item of a multi-line initializer with no trailing comma
        if (wasLastWithoutTrailingComma && updatedExpressions.Count > 0)
        {
            int newLastIndex = updatedExpressions.Count - 1;
            ExpressionSyntax newLast = updatedExpressions[newLastIndex];
            if (!newLast.GetTrailingTrivia().Any(static t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
            {
                updatedExpressions = updatedExpressions.Replace(newLast, newLast.WithTrailingTrivia(removedTrailing));
            }
        }

        InitializerExpressionSyntax updatedInitializer = initializer.WithExpressions(updatedExpressions);
        return document.WithSyntaxRoot(root.ReplaceNode(initializer, updatedInitializer));
    }

    private static async Task<Document> ReplaceWithCreateAotSafeAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        string typeText;
        if (creation is ObjectCreationExpressionSyntax explicitCreation)
        {
            typeText = explicitCreation.Type.ToString();
        }
        else if (semanticModel is not null
            && semanticModel.LookupNamespacesAndTypes(creation.SpanStart, name: "XmlSerializableConverterFactory").Length > 0)
        {
            typeText = "XmlSerializableConverterFactory";
        }
        else
        {
            typeText = "System.Text.Xml.Serialization.XmlSerializableConverterFactory";
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression($"{typeText}.CreateAotSafe()")
            .WithTriviaFrom(creation);

        return document.WithSyntaxRoot(root.ReplaceNode(creation, replacement));
    }
}
