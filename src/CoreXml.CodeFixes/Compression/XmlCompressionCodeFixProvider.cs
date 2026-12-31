using System.Collections.Immutable;
using System.Composition;
using CoreXml.Analyzers;
using CoreXml.Analyzers.Compression;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.CodeFixes.Compression;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlCompressionCodeFixProvider))]
[Shared]
public sealed class XmlCompressionCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UnboundedZstdDecompression,
        DiagnosticIds.UndisposedZstdResource,
        DiagnosticIds.MissingZstdWriterCompletion,
        DiagnosticIds.PreferZstdSerializerContext,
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

        switch (diagnostic.Id)
        {
            case DiagnosticIds.UnboundedZstdDecompression:
                if ((!diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.TargetKindProperty, out string? targetKind)
                        || string.Equals(targetKind, XmlCompressionAnalyzer.TargetKindPipeReader, StringComparison.Ordinal))
                    && node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { ArgumentList: not null } readerCreation)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Add finite maxDecompressedBytes limit",
                            ct => AddMaxDecompressedBytesAsync(context.Document, readerCreation, ct),
                            equivalenceKey: "AddMaxDecompressedBytes"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UndisposedZstdResource:
                if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } localDecl)
                {
                    bool needsAwaitUsing = diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.NeedsAwaitUsingProperty, out string? flag)
                        && string.Equals(flag, "true", StringComparison.Ordinal);

                    string title = needsAwaitUsing
                        ? (localDecl.UsingKeyword.IsKind(SyntaxKind.None) ? "Add 'await using' declaration" : "Convert 'using' to 'await using'")
                        : "Add 'using' declaration";

                    context.RegisterCodeFix(
                        CodeAction.Create(
                            title,
                            ct => FixZstdDisposalAsync(context.Document, localDecl, needsAwaitUsing, ct),
                            equivalenceKey: needsAwaitUsing ? "ZstdAwaitUsing" : "ZstdUsing"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.MissingZstdWriterCompletion:
                if (diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.WriterNameProperty, out string? writerName)
                    && !string.IsNullOrEmpty(writerName)
                    && node.FirstAncestorOrSelf<StatementSyntax>() is { Parent: BlockSyntax } stmt and not ReturnStatementSyntax)
                {
                    bool isAsyncCall = !diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.IsAsyncCallProperty, out string? asyncFlag)
                        || string.Equals(asyncFlag, "true", StringComparison.Ordinal);
                    string callStmt = isAsyncCall ? $"await {writerName}.CompleteAsync();" : $"{writerName}.Complete();";
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Insert '{callStmt}'",
                            ct => InsertCompleteStatementAsync(context.Document, stmt, callStmt, ct),
                            equivalenceKey: "InsertZstdCompleteAsync"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferZstdSerializerContext:
                if (diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                    && diagnostic.Properties.TryGetValue(XmlCompressionAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                    && !string.IsNullOrEmpty(ctxFull)
                    && !string.IsNullOrEmpty(ctxShort)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } serCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{ctxShort}.Default'",
                            ct => SwitchZstdSerializeToContextAsync(context.Document, serCall, ctxFull!, ctxShort!, ct),
                            equivalenceKey: "PreferZstdSerializerContext"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> AddMaxDecompressedBytesAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || creation.ArgumentList is null)
        {
            return document;
        }

        ArgumentSyntax limitArg = SyntaxFactory.Argument(
            SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("maxDecompressedBytes")),
            refKindKeyword: default,
            SyntaxFactory.ParseExpression("64L * 1024 * 1024")).NormalizeWhitespace();

        SeparatedSyntaxList<ArgumentSyntax> origArgs = creation.ArgumentList.Arguments;
        ArgumentListSyntax updatedArgs;

        // Replace existing explicit maxDecompressedBytes (named or 4th positional) if present; otherwise append named arg.
        ArgumentSyntax? existing = null;
        for (int i = 0; i < origArgs.Count; i++)
        {
            if (origArgs[i].NameColon is { Name.Identifier.ValueText: "maxDecompressedBytes" } || (i == 3 && origArgs[i].NameColon is null))
            {
                existing = origArgs[i];
                break;
            }
        }

        if (existing is not null)
        {
            updatedArgs = creation.ArgumentList.WithArguments(origArgs.Replace(existing, limitArg));
        }
        else
        {
            // When the 2-argument ZstandardPipeReader(PipeReader source, bool leaveOpen) overload is called
            // positionally, adding named maxDecompressedBytes switches to the 4-argument constructor where
            // parameter #2 is ZstandardDecompressionOptions?. Qualify the 2nd argument as `leaveOpen:`.
            if (origArgs.Count == 2 && origArgs[1].NameColon is null)
            {
                SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                if (model?.GetOperation(creation, cancellationToken) is IObjectCreationOperation { Constructor.Parameters: { Length: 2 } ctorParams }
                    && string.Equals(ctorParams[1].Name, "leaveOpen", StringComparison.Ordinal))
                {
                    ArgumentSyntax leaveOpenArg = origArgs[1];
                    SyntaxTriviaList leading = leaveOpenArg.GetLeadingTrivia();
                    ArgumentSyntax namedLeaveOpenArg = leaveOpenArg
                        .WithLeadingTrivia(SyntaxTriviaList.Empty)
                        .WithNameColon(
                            SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("leaveOpen"))
                                .WithLeadingTrivia(leading)
                                .WithTrailingTrivia(SyntaxFactory.Space));
                    origArgs = origArgs.Replace(leaveOpenArg, namedLeaveOpenArg);
                }
            }

            updatedArgs = creation.ArgumentList.WithArguments(origArgs).AddArguments(limitArg);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(creation, creation.WithArgumentList(updatedArgs)));
    }

    private static async Task<Document> FixZstdDisposalAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        bool needsAwaitUsing,
        CancellationToken cancellationToken)
    {
        if (!needsAwaitUsing || localDecl.UsingKeyword.IsKind(SyntaxKind.None))
        {
            return await CodeFixHelper.AddUsingModifierAsync(document, localDecl, needsAwaitUsing, cancellationToken).ConfigureAwait(false);
        }

        // Convert synchronous `using ...` to `await using ...`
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

    private static async Task<Document> InsertCompleteStatementAsync(
        Document document,
        StatementSyntax serializeStmt,
        string completeCallStatement,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || serializeStmt.Parent is not BlockSyntax block)
        {
            return document;
        }

        int idx = block.Statements.IndexOf(serializeStmt);
        if (idx < 0)
        {
            return document;
        }

        string indent = string.Empty;
        foreach (SyntaxTrivia t in serializeStmt.GetLeadingTrivia())
        {
            if (t.IsKind(SyntaxKind.WhitespaceTrivia))
            {
                indent = t.ToFullString();
            }
        }

        StatementSyntax completeStmt = SyntaxFactory.ParseStatement($"{indent}{completeCallStatement}\n");
        BlockSyntax updatedBlock = block.WithStatements(block.Statements.Insert(idx + 1, completeStmt));
        return document.WithSyntaxRoot(root.ReplaceNode(block, updatedBlock));
    }

    private static async Task<Document> SwitchZstdSerializeToContextAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string ctxFullName,
        string ctxShortName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return document;
        }

        string ctxName = CodeFixHelper.IsNameInScope(model, invocation.SpanStart, ctxShortName, ctxFullName)
            ? ctxShortName
            : ctxFullName;

        ArgumentSyntax ctxArg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"{ctxName}.Default"));
        SeparatedSyntaxList<ArgumentSyntax> origArgs = invocation.ArgumentList.Arguments;
        var newArgs = new List<ArgumentSyntax>();

        bool inserted = false;
        foreach (ArgumentSyntax arg in origArgs)
        {
            ITypeSymbol? paramType = model.GetTypeInfo(arg.Expression, cancellationToken).ConvertedType
                ?.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (string.Equals(paramType?.ToDisplayString(), "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)
                || arg.NameColon is { Name.Identifier.ValueText: "options" })
            {
                if (!inserted)
                {
                    newArgs.Add(ctxArg);
                    inserted = true;
                }
            }
            else if (!inserted
                && (string.Equals(paramType?.ToDisplayString(), "System.Threading.CancellationToken", StringComparison.Ordinal)
                    || arg.NameColon is { Name.Identifier.ValueText: "cancellationToken" }))
            {
                newArgs.Add(ctxArg);
                newArgs.Add(arg);
                inserted = true;
            }
            else
            {
                newArgs.Add(arg);
            }
        }

        if (!inserted)
        {
            newArgs.Add(ctxArg);
        }

        InvocationExpressionSyntax updated = invocation.WithArgumentList(
            invocation.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(newArgs)).NormalizeWhitespace());
        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updated));
    }
}
