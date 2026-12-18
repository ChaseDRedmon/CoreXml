using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Http;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(HttpXmlCodeFixProvider))]
[Shared]
public sealed class HttpXmlCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UseHttpStreamingXmlWrite,
        DiagnosticIds.UseHttpStreamingXmlRead,
        DiagnosticIds.PreferHttpSerializerContext,
        DiagnosticIds.UnregisteredHttpContextType,
        DiagnosticIds.UndisposedHttpXmlResource,
        DiagnosticIds.ForwardHttpCancellationToken,
        DiagnosticIds.MigrateManualHttpBclXml,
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
            case DiagnosticIds.UseHttpStreamingXmlWrite:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.ReplacementMethodProperty, out string? replacement)
                    && !string.IsNullOrEmpty(replacement)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } postCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use streaming '{replacement}'",
                            ct => RewritePostStringContentAsync(context.Document, postCall, replacement!, ct),
                            equivalenceKey: "UseHttpStreamingXmlWrite"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UseHttpStreamingXmlRead:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.FixKindProperty, out string? readKind)
                    && !string.IsNullOrEmpty(readKind)
                    && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } readDecl)
                {
                    string title = string.Equals(readKind, HttpXmlAnalyzer.FixKindGetFromXml, StringComparison.Ordinal)
                        ? "Use streaming 'GetFromXmlAsync'"
                        : "Use streaming 'ReadFromXmlAsync'";
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            title,
                            ct => RewriteBufferedReadPairAsync(context.Document, readDecl, readKind!, ct),
                            equivalenceKey: "UseHttpStreamingXmlRead"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferHttpSerializerContext:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                    && diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                    && !string.IsNullOrEmpty(ctxFull)
                    && !string.IsNullOrEmpty(ctxShort)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } httpCall)
                {
                    bool isXmlContentCreate = diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.IsXmlContentCreateProperty, out string? flag)
                        && string.Equals(flag, "true", StringComparison.Ordinal);
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{ctxShort}.Default'",
                            ct => SwitchHttpCallToContextAsync(context.Document, httpCall, ctxFull!, ctxShort!, isXmlContentCreate, ct),
                            equivalenceKey: "PreferHttpSerializerContext"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UnregisteredHttpContextType:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.ContextTypeFullNameProperty, out string? regCtx)
                    && diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.TargetTypeFullNameProperty, out string? regTargetFull)
                    && diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.TargetTypeShortNameProperty, out string? regTargetShort))
                {
                    await CodeFixHelper.RegisterAddXmlSerializableFixAsync(
                        context,
                        diagnostic,
                        regCtx ?? string.Empty,
                        regTargetFull ?? string.Empty,
                        regTargetShort ?? string.Empty).ConfigureAwait(false);
                }
                break;

            case DiagnosticIds.UndisposedHttpXmlResource:
                if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } undisposedDecl
                    && undisposedDecl.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Add 'using' declaration",
                            ct => CodeFixHelper.AddUsingModifierAsync(context.Document, undisposedDecl, isAsync: false, ct),
                            equivalenceKey: "UndisposedHttpXmlResource"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.ForwardHttpCancellationToken:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.CancellationTokenParamProperty, out string? ctName)
                    && !string.IsNullOrEmpty(ctName)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } ctCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Forward '{ctName}'",
                            ct => ForwardCancellationTokenAsync(context.Document, ctCall, ctName!, ct),
                            equivalenceKey: "ForwardHttpCancellationToken"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.MigrateManualHttpBclXml:
                if (diagnostic.Properties.TryGetValue(HttpXmlAnalyzer.FixKindProperty, out string? bclKind)
                    && string.Equals(bclKind, HttpXmlAnalyzer.FixKindBclStreamRead, StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } streamDecl)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to streaming 'ReadFromXmlAsync'",
                            ct => RewriteBclStreamReadPairAsync(context.Document, streamDecl, ct),
                            equivalenceKey: "MigrateManualHttpBclXml"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> RewritePostStringContentAsync(
        Document document,
        InvocationExpressionSyntax postCall,
        string replacementMethod,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu
            || postCall.Expression is not MemberAccessExpressionSyntax memberAccess
            || postCall.ArgumentList.Arguments.Count < 2
            || postCall.ArgumentList.Arguments[1].Expression is not ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: >= 1 } strContent
            || strContent.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax serCall
            || serCall.ArgumentList.Arguments.Count < 1)
        {
            return document;
        }

        string clientExpr = memberAccess.Expression.ToString();
        string uriArg = postCall.ArgumentList.Arguments[0].Expression.ToString();
        string valueArg = serCall.ArgumentList.Arguments[0].Expression.ToString();
        string typeArgs = serCall.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax serGeneric }
            ? serGeneric.TypeArgumentList.ToString()
            : string.Empty;

        var newArgs = new List<string> { uriArg, valueArg };
        if (serCall.ArgumentList.Arguments.Count == 2)
        {
            newArgs.Add(serCall.ArgumentList.Arguments[1].Expression.ToString());
        }

        if (postCall.ArgumentList.Arguments.Count == 3)
        {
            string ctArg = postCall.ArgumentList.Arguments[2].Expression.ToString();
            newArgs.Add(serCall.ArgumentList.Arguments.Count == 2 ? ctArg : $"cancellationToken: {ctArg}");
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression($"{clientExpr}.{replacementMethod}{typeArgs}({string.Join(", ", newArgs)})")
            .WithTriviaFrom(postCall);

        CompilationUnitSyntax updated = cu.ReplaceNode(postCall, replacement);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Net.Http.Xml");
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteBufferedReadPairAsync(
        Document document,
        LocalDeclarationStatementSyntax readDecl,
        string fixKind,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu
            || readDecl.Parent is not BlockSyntax block)
        {
            return document;
        }

        int idx = block.Statements.IndexOf(readDecl);
        if (idx < 0 || idx + 1 >= block.Statements.Count)
        {
            return document;
        }

        StatementSyntax nextStmt = block.Statements[idx + 1];
        if (readDecl.Declaration.Variables.Count != 1
            || readDecl.Declaration.Variables[0].Initializer?.Value is not AwaitExpressionSyntax { Expression: InvocationExpressionSyntax readCall }
            || readCall.Expression is not MemberAccessExpressionSyntax readAccess)
        {
            return document;
        }

        InvocationExpressionSyntax? deserCall = nextStmt.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(static inv => inv.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Deserialize" } });
        if (deserCall?.Expression is not MemberAccessExpressionSyntax { Name: GenericNameSyntax deserGeneric })
        {
            return document;
        }

        string receiver = readAccess.Expression.ToString();
        string typeArgs = deserGeneric.TypeArgumentList.ToString();
        var args = new List<string>();

        bool isGet = string.Equals(fixKind, HttpXmlAnalyzer.FixKindGetFromXml, StringComparison.Ordinal);
        if (isGet)
        {
            if (readCall.ArgumentList.Arguments.Count < 1)
            {
                return document;
            }

            args.Add(readCall.ArgumentList.Arguments[0].Expression.ToString());
        }

        if (deserCall.ArgumentList.Arguments.Count == 2)
        {
            args.Add(deserCall.ArgumentList.Arguments[1].Expression.ToString());
        }

        int ctArgIdx = isGet ? 1 : 0;
        if (readCall.ArgumentList.Arguments.Count > ctArgIdx)
        {
            string ctArg = readCall.ArgumentList.Arguments[ctArgIdx].Expression.ToString();
            args.Add(deserCall.ArgumentList.Arguments.Count == 2 ? ctArg : $"cancellationToken: {ctArg}");
        }

        string methodName = isGet ? "GetFromXmlAsync" : "ReadFromXmlAsync";
        string awaitText = $"await {receiver}.{methodName}{typeArgs}({string.Join(", ", args)})";
        if (NeedsParenthesesAroundAwait(deserCall))
        {
            awaitText = $"({awaitText})";
        }

        ExpressionSyntax replacementExpr = SyntaxFactory.ParseExpression(awaitText)
            .WithTriviaFrom(deserCall);

        StatementSyntax updatedNext = nextStmt.ReplaceNode(deserCall, replacementExpr);
        SyntaxList<StatementSyntax> newStmts = block.Statements.RemoveAt(idx);
        newStmts = newStmts.Replace(newStmts[idx], updatedNext.WithLeadingTrivia(readDecl.GetLeadingTrivia()));
        BlockSyntax updatedBlock = block.WithStatements(newStmts);

        CompilationUnitSyntax updated = cu.ReplaceNode(block, updatedBlock);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Net.Http.Xml");
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteBclStreamReadPairAsync(
        Document document,
        LocalDeclarationStatementSyntax streamDecl,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu
            || streamDecl.Parent is not BlockSyntax block)
        {
            return document;
        }

        int idx = block.Statements.IndexOf(streamDecl);
        if (idx < 0 || idx + 1 >= block.Statements.Count)
        {
            return document;
        }

        StatementSyntax nextStmt = block.Statements[idx + 1];
        if (streamDecl.Declaration.Variables.Count != 1
            || streamDecl.Declaration.Variables[0].Initializer?.Value is not AwaitExpressionSyntax { Expression: InvocationExpressionSyntax readStreamCall }
            || readStreamCall.Expression is not MemberAccessExpressionSyntax readAccess)
        {
            return document;
        }

        InvocationExpressionSyntax? bclDeser = nextStmt.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(static inv => inv.Expression is MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Deserialize",
                Expression: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 }
            });
        if (bclDeser?.Expression is not MemberAccessExpressionSyntax
            {
                Expression: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } bclCreation
            }
            || bclCreation.ArgumentList.Arguments[0].Expression is not TypeOfExpressionSyntax typeOfExpr)
        {
            return document;
        }

        string contentExpr = readAccess.Expression.ToString();
        string typeText = typeOfExpr.Type.ToString();
        string ctPart = readStreamCall.ArgumentList.Arguments.Count == 1
            ? $"cancellationToken: {readStreamCall.ArgumentList.Arguments[0].Expression.ToString()}"
            : string.Empty;

        SyntaxNode nodeToReplace = bclDeser.Parent is CastExpressionSyntax castExpr ? castExpr : bclDeser;
        string awaitText = $"await {contentExpr}.ReadFromXmlAsync<{typeText}>({ctPart})";
        if (NeedsParenthesesAroundAwait(nodeToReplace))
        {
            awaitText = $"({awaitText})";
        }

        ExpressionSyntax replacementExpr = SyntaxFactory.ParseExpression(awaitText)
            .WithTriviaFrom(nodeToReplace);

        StatementSyntax updatedNext = nextStmt.ReplaceNode(nodeToReplace, replacementExpr);
        SyntaxList<StatementSyntax> newStmts = block.Statements.RemoveAt(idx);
        newStmts = newStmts.Replace(newStmts[idx], updatedNext.WithLeadingTrivia(streamDecl.GetLeadingTrivia()));
        BlockSyntax updatedBlock = block.WithStatements(newStmts);

        CompilationUnitSyntax updated = cu.ReplaceNode(block, updatedBlock);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Net.Http.Xml");
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> SwitchHttpCallToContextAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string ctxFullName,
        string ctxShortName,
        bool isXmlContentCreate,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        string ctxName = CodeFixHelper.IsNameInScope(semanticModel, invocation.SpanStart, ctxShortName, ctxFullName)
            ? ctxShortName
            : ctxFullName;
        ArgumentSyntax ctxArg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"{ctxName}.Default"));

        SeparatedSyntaxList<ArgumentSyntax> origArgs = invocation.ArgumentList.Arguments;
        var newArgs = new List<ArgumentSyntax>();

        if (isXmlContentCreate)
        {
            // XmlContent.Create<T>(inputValue, mediaType?, options?) -> XmlContent.Create<T>(inputValue, context, mediaType?)
            // XmlContent.Create(inputValue, inputType, mediaType?, options?) -> XmlContent.Create(inputValue, inputType, context, mediaType?)
            bool isNonGeneric = semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol resolvedMethod
                && !resolvedMethod.IsGenericMethod;
            int prefixCount = isNonGeneric ? 2 : 1;

            for (int i = 0; i < Math.Min(prefixCount, origArgs.Count); i++)
            {
                newArgs.Add(origArgs[i]);
            }

            newArgs.Add(ctxArg);

            // Preserve explicit mediaType argument (if present and non-options) AFTER context
            for (int i = prefixCount; i < origArgs.Count; i++)
            {
                ArgumentSyntax arg = origArgs[i];
                if (arg.NameColon is { Name.Identifier.ValueText: "options" })
                {
                    continue;
                }

                if (arg.NameColon is { Name.Identifier.ValueText: "mediaType" } || i == prefixCount)
                {
                    ITypeSymbol? argType = semanticModel.GetTypeInfo(arg.Expression, cancellationToken).ConvertedType
                        ?.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                    if (string.Equals(argType?.ToDisplayString(), "System.Text.Xml.XmlSerializerOptions", StringComparison.Ordinal)
                        || (arg.NameColon is null && arg.Expression.IsKind(SyntaxKind.NullLiteralExpression) && i > prefixCount))
                    {
                        continue;
                    }

                    newArgs.Add(arg);
                }
            }
        }
        else
        {
            // HttpClientXmlExtensions / HttpContentXmlExtensions: replace options arg or insert before cancellationToken
            bool inserted = false;
            foreach (ArgumentSyntax arg in origArgs)
            {
                ITypeSymbol? paramType = semanticModel.GetTypeInfo(arg.Expression, cancellationToken).ConvertedType
                    ?.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if (string.Equals(paramType?.ToDisplayString(), "System.Text.Xml.XmlSerializerOptions", StringComparison.Ordinal)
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
        }

        InvocationExpressionSyntax updated = invocation.WithArgumentList(
            invocation.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(newArgs)).NormalizeWhitespace());
        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updated));
    }

    private static async Task<Document> ForwardCancellationTokenAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string ctParamName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ArgumentSyntax ctArg = SyntaxFactory.Argument(
            SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("cancellationToken")),
            refKindKeyword: default,
            SyntaxFactory.IdentifierName(ctParamName)).NormalizeWhitespace();

        InvocationExpressionSyntax updated = invocation.WithArgumentList(
            invocation.ArgumentList.AddArguments(ctArg));
        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updated));
    }

    private static bool NeedsParenthesesAroundAwait(SyntaxNode node) =>
        node.Parent is MemberAccessExpressionSyntax
            or ConditionalAccessExpressionSyntax
            or PostfixUnaryExpressionSyntax
            or ElementAccessExpressionSyntax
            or InvocationExpressionSyntax
            or BinaryExpressionSyntax;
}
