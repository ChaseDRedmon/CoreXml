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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CoreUtf8ReaderCodeFixProvider))]
[Shared]
public sealed class CoreUtf8ReaderCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [DiagnosticIds.UnsafeUtf8ReaderSpanAccess];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        Diagnostic diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue(CoreUtf8ReaderAnalyzer.PatternKindProperty, out string? pattern)
            || !string.Equals(pattern, CoreUtf8ReaderAnalyzer.PatternValueSpanSequenceEqual, StringComparison.Ordinal))
        {
            return;
        }

        InvocationExpressionSyntax? invocation = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null
            || invocation.Expression is not MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: ExpressionSyntax readerExpr } }
            || invocation.ArgumentList.Arguments.Count != 1)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Use ValueTextEquals(...)",
                ct => ReplaceWithValueTextEqualsAsync(context.Document, invocation, readerExpr, invocation.ArgumentList.Arguments[0], ct),
                equivalenceKey: "UseValueTextEquals"),
            diagnostic);
    }

    private static async Task<Document> ReplaceWithValueTextEqualsAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        ExpressionSyntax readerExpr,
        ArgumentSyntax expectedArg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        InvocationExpressionSyntax replacement = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                readerExpr.WithoutTrivia(),
                SyntaxFactory.IdentifierName("ValueTextEquals")),
            SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(expectedArg.Expression.WithoutTrivia()))))
            .WithTriviaFrom(invocation);

        return document.WithSyntaxRoot(root.ReplaceNode(invocation, replacement));
    }
}
