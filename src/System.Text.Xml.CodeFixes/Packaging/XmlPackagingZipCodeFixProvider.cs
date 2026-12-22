using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Packaging;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Packaging;

/// <summary>Provides automated Roslyn code fixes for <c>STX8003</c> and <c>STX8004</c>.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlPackagingZipCodeFixProvider))]
[Shared]
public sealed class XmlPackagingZipCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.MissingZipWriterCompletion,
        DiagnosticIds.PreferStreamingZipPartXml,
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
        if (!diagnostic.Properties.TryGetValue(XmlPackagingZipAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        switch (diagnostic.Id)
        {
            case DiagnosticIds.MissingZipWriterCompletion:
                RegisterStx8003Fix(context, diagnostic, node, fixKind!);
                break;

            case DiagnosticIds.PreferStreamingZipPartXml:
                RegisterStx8004Fix(context, diagnostic, node, fixKind!);
                break;
        }
    }

    private static void RegisterStx8003Fix(
        CodeFixContext context,
        Diagnostic diagnostic,
        SyntaxNode node,
        string fixKind)
    {
        switch (fixKind)
        {
            case XmlPackagingZipAnalyzer.FixKindInsertFinish:
                if (diagnostic.Properties.TryGetValue(XmlPackagingZipAnalyzer.WriterNameProperty, out string? finishWriter)
                    && !string.IsNullOrEmpty(finishWriter)
                    && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { Parent: BlockSyntax } finishDecl)
                {
                    string callText = $"{finishWriter}.Finish();";
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Insert '{callText}'",
                            ct => InsertCompletionCallAsync(context.Document, finishDecl, finishWriter!, callText, ct),
                            equivalenceKey: "STX8003_Finish"),
                        diagnostic);
                }
                break;

            case XmlPackagingZipAnalyzer.FixKindInsertCompleteAsync:
                if (diagnostic.Properties.TryGetValue(XmlPackagingZipAnalyzer.WriterNameProperty, out string? asyncWriter)
                    && !string.IsNullOrEmpty(asyncWriter)
                    && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { Parent: BlockSyntax } asyncDecl)
                {
                    string callText = $"await {asyncWriter}.CompleteAsync();";
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Insert '{callText}'",
                            ct => InsertCompletionCallAsync(context.Document, asyncDecl, asyncWriter!, callText, ct),
                            equivalenceKey: "STX8003_CompleteAsync"),
                        diagnostic);
                }
                break;

            case XmlPackagingZipAnalyzer.FixKindReplaceCompleteWithAsync:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } syncCompleteCall
                    && diagnostic.Properties.TryGetValue(XmlPackagingZipAnalyzer.WriterNameProperty, out string? replaceWriter)
                    && !string.IsNullOrEmpty(replaceWriter))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Replace with 'await {replaceWriter}.CompleteAsync()'",
                            ct => ReplaceCompleteWithAsyncAsync(context.Document, syncCompleteCall, ct),
                            equivalenceKey: "STX8003_ReplaceCompleteWithAsync"),
                        diagnostic);
                }
                break;

            case XmlPackagingZipAnalyzer.FixKindAddAwaitUsing:
                if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } addDecl
                    && addDecl.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Add 'await using' declaration",
                            ct => CodeFixHelper.AddUsingModifierAsync(context.Document, addDecl, isAsync: true, ct),
                            equivalenceKey: "STX8003_AwaitUsing"),
                        diagnostic);
                }
                break;

            case XmlPackagingZipAnalyzer.FixKindConvertToAwaitUsing:
                if (node.FirstAncestorOrSelf<UsingStatementSyntax>() is { } usingStmt
                    && usingStmt.AwaitKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Convert 'using' to 'await using'",
                            ct => ConvertUsingStatementToAwaitAsync(context.Document, usingStmt, ct),
                            equivalenceKey: "STX8003_AwaitUsing"),
                        diagnostic);
                }
                else if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } usingDecl
                    && !usingDecl.UsingKeyword.IsKind(SyntaxKind.None)
                    && usingDecl.AwaitKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Convert 'using' to 'await using'",
                            ct => ConvertUsingDeclarationToAwaitAsync(context.Document, usingDecl, ct),
                            equivalenceKey: "STX8003_AwaitUsing"),
                        diagnostic);
                }
                break;
        }
    }

    private static void RegisterStx8004Fix(
        CodeFixContext context,
        Diagnostic diagnostic,
        SyntaxNode node,
        string fixKind)
    {
        if (!diagnostic.Properties.TryGetValue(XmlPackagingZipAnalyzer.ReplacementMethodProperty, out string? replacementMethod)
            || string.IsNullOrEmpty(replacementMethod))
        {
            return;
        }

        if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } invocation)
        {
            return;
        }

        switch (fixKind)
        {
            case XmlPackagingZipAnalyzer.FixKindReplaceReadDocWithReader:
                context.RegisterCodeFix(
                    CodeAction.Create(
                        $"Use streaming '{replacementMethod}'",
                        ct => ReplaceInvocationMethodNameAsync(context.Document, invocation, replacementMethod!, ct),
                        equivalenceKey: "STX8004_UseStreamingReader"),
                    diagnostic);
                break;

            case XmlPackagingZipAnalyzer.FixKindReplaceDomParseGetString:
                context.RegisterCodeFix(
                    CodeAction.Create(
                        $"Use '{replacementMethod}' instead of decoding UTF-8 string",
                        ct => ReplaceDomParseGetStringAsync(context.Document, invocation, replacementMethod!, ct),
                        equivalenceKey: "STX8004_UseReadPartXmlDocument"),
                    diagnostic);
                break;
        }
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

    private static async Task<Document> ReplaceCompleteWithAsyncAsync(
        Document document,
        InvocationExpressionSyntax syncCompleteCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || syncCompleteCall.Expression is not MemberAccessExpressionSyntax ma)
        {
            return document;
        }

        MemberAccessExpressionSyntax newMa = ma.WithName(
            SyntaxFactory.IdentifierName("CompleteAsync").WithTriviaFrom(ma.Name));
        InvocationExpressionSyntax newCall = syncCompleteCall
            .WithExpression(newMa)
            .WithoutTrivia();
        AwaitExpressionSyntax awaitExpr = SyntaxFactory.AwaitExpression(
            SyntaxFactory.Token(syncCompleteCall.GetLeadingTrivia(), SyntaxKind.AwaitKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)),
            newCall)
            .WithTrailingTrivia(syncCompleteCall.GetTrailingTrivia());

        return document.WithSyntaxRoot(root.ReplaceNode(syncCompleteCall, awaitExpr));
    }

    private static async Task<Document> ConvertUsingDeclarationToAwaitAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || !localDecl.AwaitKeyword.IsKind(SyntaxKind.None))
        {
            return document;
        }

        SyntaxTriviaList leading = localDecl.UsingKeyword.LeadingTrivia;
        SyntaxToken awaitToken = SyntaxFactory.Token(leading, SyntaxKind.AwaitKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
        SyntaxToken usingToken = localDecl.UsingKeyword.WithLeadingTrivia(SyntaxTriviaList.Empty);
        LocalDeclarationStatementSyntax updated = localDecl
            .WithAwaitKeyword(awaitToken)
            .WithUsingKeyword(usingToken);

        return document.WithSyntaxRoot(root.ReplaceNode(localDecl, updated));
    }

    private static async Task<Document> ConvertUsingStatementToAwaitAsync(
        Document document,
        UsingStatementSyntax usingStmt,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || !usingStmt.AwaitKeyword.IsKind(SyntaxKind.None))
        {
            return document;
        }

        SyntaxTriviaList leading = usingStmt.UsingKeyword.LeadingTrivia;
        SyntaxToken awaitToken = SyntaxFactory.Token(leading, SyntaxKind.AwaitKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
        SyntaxToken usingToken = usingStmt.UsingKeyword.WithLeadingTrivia(SyntaxTriviaList.Empty);
        UsingStatementSyntax updated = usingStmt
            .WithAwaitKeyword(awaitToken)
            .WithUsingKeyword(usingToken);

        return document.WithSyntaxRoot(root.ReplaceNode(usingStmt, updated));
    }

    private static async Task<Document> ReplaceInvocationMethodNameAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string replacementMethod,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || invocation.Expression is not MemberAccessExpressionSyntax ma)
        {
            return document;
        }

        MemberAccessExpressionSyntax updatedMa = ma.WithName(
            SyntaxFactory.IdentifierName(replacementMethod).WithTriviaFrom(ma.Name));
        return document.WithSyntaxRoot(root.ReplaceNode(ma, updatedMa));
    }

    private static async Task<Document> ReplaceDomParseGetStringAsync(
        Document document,
        InvocationExpressionSyntax domParseCall,
        string readDocMethod,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || domParseCall.ArgumentList.Arguments.Count == 0)
        {
            return document;
        }

        if (domParseCall.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax getStringCall
            || getStringCall.ArgumentList.Arguments.Count != 1
            || getStringCall.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax readBytesCall
            || readBytesCall.Expression is not MemberAccessExpressionSyntax readBytesMa)
        {
            return document;
        }

        SeparatedSyntaxList<ArgumentSyntax> newArgs = readBytesCall.ArgumentList.Arguments;
        if (domParseCall.ArgumentList.Arguments.Count == 2)
        {
            ArgumentSyntax optionsArg = domParseCall.ArgumentList.Arguments[1];
            newArgs = newArgs.Add(optionsArg.WithLeadingTrivia(SyntaxFactory.Space));
        }

        MemberAccessExpressionSyntax updatedMa = readBytesMa.WithName(
            SyntaxFactory.IdentifierName(readDocMethod).WithTriviaFrom(readBytesMa.Name));
        InvocationExpressionSyntax replacement = SyntaxFactory.InvocationExpression(
            updatedMa,
            SyntaxFactory.ArgumentList(newArgs))
            .WithTriviaFrom(domParseCall);

        return document.WithSyntaxRoot(root.ReplaceNode(domParseCall, replacement));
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
