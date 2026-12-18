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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CoreLifetimeCodeFixProvider))]
[Shared]
public sealed class CoreLifetimeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UndisposedXmlResource,
        DiagnosticIds.EscapingDomView,
        DiagnosticIds.MissingWriterCompletion,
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

        if (string.Equals(diagnostic.Id, DiagnosticIds.UndisposedXmlResource, StringComparison.Ordinal))
        {
            LocalDeclarationStatementSyntax? localDecl = node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>();
            if (localDecl is not null && localDecl.UsingKeyword.IsKind(SyntaxKind.None))
            {
                bool useAwaitUsing = diagnostic.Properties.TryGetValue(CoreLifetimeAnalyzer.AsyncDisposeProperty, out string? asyncFlag)
                    && string.Equals(asyncFlag, "true", StringComparison.Ordinal);

                context.RegisterCodeFix(
                    CodeAction.Create(
                        useAwaitUsing ? "Add 'await using' declaration" : "Add 'using' declaration",
                        ct => AddUsingDeclarationAsync(context.Document, localDecl, useAwaitUsing, ct),
                        equivalenceKey: useAwaitUsing ? "AddAwaitUsing" : "AddUsing"),
                    diagnostic);
            }
        }
        else if (string.Equals(diagnostic.Id, DiagnosticIds.EscapingDomView, StringComparison.Ordinal))
        {
            ExpressionSyntax? expr = node.FirstAncestorOrSelf<ExpressionSyntax>();
            SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            if (expr is not null && model is not null)
            {
                TypeInfo typeInfo = model.GetTypeInfo(expr, context.CancellationToken);
                ITypeSymbol? exprType = typeInfo.Type;
                INamedTypeSymbol? elementNodeType = model.Compilation.GetTypeByMetadataName("System.Text.Xml.Nodes.XmlElementNode");
                if (exprType is not null
                    && elementNodeType is not null
                    && string.Equals(exprType.ToDisplayString(), "System.Text.Xml.Dom.XmlElementView", StringComparison.Ordinal)
                    && IsElementNodeCompatibleWithTarget(model.Compilation, typeInfo.ConvertedType, elementNodeType))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Materialize via .ToElementNode()",
                            ct => AppendToElementNodeAsync(context.Document, expr, ct),
                            equivalenceKey: "MaterializeToElementNode"),
                        diagnostic);
                }
            }
        }
        else if (string.Equals(diagnostic.Id, DiagnosticIds.MissingWriterCompletion, StringComparison.Ordinal))
        {
            if (diagnostic.Properties.TryGetValue(CoreLifetimeAnalyzer.CanInsertAwaitCompletionProperty, out string? canInsert)
                && string.Equals(canInsert, "false", StringComparison.Ordinal))
            {
                return;
            }

            VariableDeclaratorSyntax? declarator = node.FirstAncestorOrSelf<VariableDeclaratorSyntax>();
            LocalDeclarationStatementSyntax? localDecl = declarator?.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>();
            if (declarator is not null
                && localDecl?.Parent is BlockSyntax
                && diagnostic.Properties.TryGetValue(CoreLifetimeAnalyzer.CompletionMethodProperty, out string? methodName)
                && !string.IsNullOrEmpty(methodName))
            {
                bool isAsync = methodName!.EndsWith("Async", StringComparison.Ordinal);
                string callText = isAsync
                    ? $"await {declarator.Identifier.ValueText}.{methodName}();"
                    : $"{declarator.Identifier.ValueText}.{methodName}();";

                context.RegisterCodeFix(
                    CodeAction.Create(
                        $"Insert '{callText}'",
                        ct => InsertCompletionCallAsync(context.Document, localDecl, declarator.Identifier.ValueText, callText, ct),
                        equivalenceKey: "InsertWriterCompletion_" + methodName),
                    diagnostic);
            }
        }
    }

    private static bool IsElementNodeCompatibleWithTarget(Compilation compilation, ITypeSymbol? targetType, INamedTypeSymbol elementNodeType)
    {
        if (targetType is null)
        {
            return false;
        }

        // Only offer .ToElementNode() when the target accepts XmlElementNode (e.g. object, XmlNode, XmlElementNode)
        Conversion conv = compilation.ClassifyConversion(elementNodeType, targetType);
        return conv.IsImplicit;
    }

    private static async Task<Document> AddUsingDeclarationAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        bool useAwaitUsing,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        SyntaxTriviaList leading = localDecl.GetLeadingTrivia();
        LocalDeclarationStatementSyntax stripped = localDecl.WithLeadingTrivia(SyntaxTriviaList.Empty);

        LocalDeclarationStatementSyntax updated;
        if (useAwaitUsing)
        {
            updated = stripped
                .WithAwaitKeyword(SyntaxFactory.Token(leading, SyntaxKind.AwaitKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)))
                .WithUsingKeyword(SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.UsingKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)));
        }
        else
        {
            updated = stripped
                .WithUsingKeyword(SyntaxFactory.Token(leading, SyntaxKind.UsingKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(localDecl, updated));
    }

    private static async Task<Document> AppendToElementNodeAsync(
        Document document,
        ExpressionSyntax expr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax receiver = expr.WithoutTrivia();
        if (receiver is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax or ParenthesizedExpressionSyntax))
        {
            receiver = SyntaxFactory.ParenthesizedExpression(receiver);
        }

        ExpressionSyntax replacement = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                receiver,
                SyntaxFactory.IdentifierName("ToElementNode")))
            .WithTriviaFrom(expr);

        return document.WithSyntaxRoot(root.ReplaceNode(expr, replacement));
    }

    private static async Task<Document> InsertCompletionCallAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        string localName,
        string callText,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || localDecl.Parent is not BlockSyntax block)
        {
            return document;
        }

        int declIndex = block.Statements.IndexOf(localDecl);
        if (declIndex < 0)
        {
            return document;
        }

        int insertAfterIndex = declIndex;
        for (int i = declIndex + 1; i < block.Statements.Count; i++)
        {
            StatementSyntax stmt = block.Statements[i];
            if (stmt is ReturnStatementSyntax || IsDisposeCallOnLocal(stmt, localName))
            {
                break;
            }

            if (stmt.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && string.Equals(t.ValueText, localName, StringComparison.Ordinal)))
            {
                insertAfterIndex = i;
            }
        }

        StatementSyntax anchor = block.Statements[insertAfterIndex];
        StatementSyntax completionStmt = SyntaxFactory.ParseStatement(callText)
            .WithLeadingTrivia(anchor.GetLeadingTrivia())
            .WithTrailingTrivia(anchor.GetTrailingTrivia());

        BlockSyntax updatedBlock = block.WithStatements(block.Statements.Insert(insertAfterIndex + 1, completionStmt));
        return document.WithSyntaxRoot(root.ReplaceNode(block, updatedBlock));
    }

    private static bool IsDisposeCallOnLocal(StatementSyntax stmt, string localName)
    {
        foreach (InvocationExpressionSyntax inv in stmt.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (inv.Expression is MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.ValueText: string target },
                    Name.Identifier.ValueText: "Dispose" or "DisposeAsync"
                }
                && string.Equals(target, localName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
