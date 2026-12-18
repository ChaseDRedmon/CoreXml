using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Cryptography;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlCryptographyCodeFixProvider))]
[Shared]
public sealed class XmlCryptographyCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UndisposedXmlCryptoResource,
        DiagnosticIds.InvalidXmlCryptoConfiguration,
        DiagnosticIds.PreferXmlCryptoSerializerContext,
        DiagnosticIds.UseStreamingCanonicalComputeDigest,
        DiagnosticIds.PreferAsyncOrFusedXmlCrypto,
        DiagnosticIds.MigrateLegacyXmlC14nAndUris,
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
            case DiagnosticIds.UndisposedXmlCryptoResource:
                if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } undisposedDecl
                    && undisposedDecl.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Add 'using' declaration",
                            ct => CodeFixHelper.AddUsingModifierAsync(context.Document, undisposedDecl, isAsync: false, ct),
                            equivalenceKey: "UndisposedXmlCryptoResource"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.InvalidXmlCryptoConfiguration:
                if (diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? cfgKind)
                    && string.Equals(cfgKind, XmlCryptographyAnalyzer.FixKindReplaceIdRule, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.ReplacementExpressionProperty, out string? idRuleExpr)
                    && !string.IsNullOrEmpty(idRuleExpr)
                    && node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { } idCreation)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{idRuleExpr}'",
                            ct => ReplaceNodeWithExpressionAsync(context.Document, idCreation, idRuleExpr!, ensureCryptoUsing: true, ct),
                            equivalenceKey: "ReplaceXmlIdAttributeRule"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferXmlCryptoSerializerContext:
                if (diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                    && !string.IsNullOrEmpty(ctxFull)
                    && !string.IsNullOrEmpty(ctxShort)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } serCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{ctxShort}.Default'",
                            ct => SwitchCryptoCallToContextAsync(context.Document, serCall, ctxFull!, ctxShort!, ct),
                            equivalenceKey: "PreferXmlCryptoSerializerContext"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UseStreamingCanonicalComputeDigest:
                if (diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.DigestAlgorithmProperty, out string? digestAlg)
                    && !string.IsNullOrEmpty(digestAlg)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } hashCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use streaming 'ComputeDigest(..., XmlDigestAlgorithm.{digestAlg})'",
                            ct => RewriteHashDataToComputeDigestAsync(context.Document, hashCall, digestAlg!, ct),
                            equivalenceKey: "UseStreamingComputeDigest"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferAsyncOrFusedXmlCrypto:
                if (diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? perfKind)
                    && string.Equals(perfKind, XmlCryptographyAnalyzer.FixKindAsyncStreamingSig, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.ReplacementExpressionProperty, out string? asyncTarget)
                    && !string.IsNullOrEmpty(asyncTarget)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } syncSigCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use 'await {asyncTarget}(...)'",
                            ct => RewriteSyncSigToAsyncAsync(context.Document, syncSigCall, asyncTarget!, ct),
                            equivalenceKey: "PreferAsyncStreamingSignature"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.MigrateLegacyXmlC14nAndUris:
                if (diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? migKind)
                    && string.Equals(migKind, XmlCryptographyAnalyzer.FixKindAlgorithmUri, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.ReplacementExpressionProperty, out string? uriReplacement)
                    && !string.IsNullOrEmpty(uriReplacement)
                    && node is ExpressionSyntax uriExpr)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Migrate to '{uriReplacement}'",
                            ct => ReplaceNodeWithExpressionAsync(context.Document, uriExpr, uriReplacement!, ensureCryptoUsing: true, ct),
                            equivalenceKey: "MigrateSignedXmlAlgorithmUri"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> ReplaceNodeWithExpressionAsync(
        Document document,
        SyntaxNode targetNode,
        string replacementExpr,
        bool ensureCryptoUsing,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document;
        }

        ExpressionSyntax expr = SyntaxFactory.ParseExpression(replacementExpr).WithTriviaFrom(targetNode);
        CompilationUnitSyntax updated = cu.ReplaceNode(targetNode, expr);
        if (ensureCryptoUsing)
        {
            updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.Cryptography");
        }

        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteHashDataToComputeDigestAsync(
        Document document,
        InvocationExpressionSyntax hashCall,
        string digestAlg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu
            || hashCall.ArgumentList.Arguments.Count != 1)
        {
            return document;
        }

        ExpressionSyntax argExpr = hashCall.ArgumentList.Arguments[0].Expression;
        while (argExpr is ParenthesizedExpressionSyntax or CastExpressionSyntax)
        {
            argExpr = argExpr is ParenthesizedExpressionSyntax paren
                ? paren.Expression
                : ((CastExpressionSyntax)argExpr).Expression;
        }

        if (argExpr is not InvocationExpressionSyntax innerCall
            || innerCall.Expression is not MemberAccessExpressionSyntax innerAccess
            || innerCall.ArgumentList.Arguments.Count < 1)
        {
            return document;
        }

        SeparatedSyntaxList<ArgumentSyntax> innerArgs = innerCall.ArgumentList.Arguments;
        ArgumentSyntax algArg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"XmlDigestAlgorithm.{digestAlg}"));

        // CanonicalizeToUtf8Bytes(utf8Xml, options?, ct?) -> ComputeDigest(utf8Xml, XmlDigestAlgorithm.Sha256, options?, ct?)
        // ApplyToUtf8Bytes(utf8Xml, filters, ...) -> ComputeDigest(utf8Xml, XmlDigestAlgorithm.Sha256, filters, ...)
        var newArgs = new List<ArgumentSyntax> { innerArgs[0], algArg };
        for (int i = 1; i < innerArgs.Count; i++)
        {
            newArgs.Add(innerArgs[i]);
        }

        MemberAccessExpressionSyntax newAccess = innerAccess.WithName(
            SyntaxFactory.IdentifierName("ComputeDigest").WithTriviaFrom(innerAccess.Name));
        InvocationExpressionSyntax replacement = innerCall
            .WithExpression(newAccess)
            .WithArgumentList(innerCall.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(newArgs)).NormalizeWhitespace())
            .WithTriviaFrom(hashCall);

        CompilationUnitSyntax updated = cu.ReplaceNode(hashCall, replacement);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.Cryptography");
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteSyncSigToAsyncAsync(
        Document document,
        InvocationExpressionSyntax syncCall,
        string asyncTarget,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document;
        }

        string text = $"await {asyncTarget}{syncCall.ArgumentList.ToString()}";
        if (syncCall.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or PostfixUnaryExpressionSyntax)
        {
            text = $"({text})";
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(text).WithTriviaFrom(syncCall);
        CompilationUnitSyntax updated = cu.ReplaceNode(syncCall, replacement);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.Cryptography");
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> SwitchCryptoCallToContextAsync(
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
        IMethodSymbol? method = model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;

        int optionsOrdinal = -1;
        if (method is not null)
        {
            for (int p = 0; p < method.Parameters.Length; p++)
            {
                string paramTypeName = method.Parameters[p].Type
                    .WithNullableAnnotation(NullableAnnotation.NotAnnotated)
                    .ToDisplayString();
                if (string.Equals(paramTypeName, "System.Text.Xml.XmlSerializerOptions", StringComparison.Ordinal))
                {
                    optionsOrdinal = p;
                    break;
                }
            }
        }

        var newArgs = new List<ArgumentSyntax>();
        bool inserted = false;
        for (int i = 0; i < origArgs.Count; i++)
        {
            ArgumentSyntax arg = origArgs[i];
            int paramOrdinal = i;
            if (arg.NameColon is not null && method is not null)
            {
                string argName = arg.NameColon.Name.Identifier.ValueText;
                for (int p = 0; p < method.Parameters.Length; p++)
                {
                    if (string.Equals(method.Parameters[p].Name, argName, StringComparison.Ordinal))
                    {
                        paramOrdinal = p;
                        break;
                    }
                }
            }

            if (optionsOrdinal >= 0)
            {
                if (paramOrdinal == optionsOrdinal)
                {
                    if (!inserted)
                    {
                        newArgs.Add(ctxArg);
                        inserted = true;
                    }
                }
                else if (!inserted && paramOrdinal > optionsOrdinal)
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
            else
            {
                ITypeSymbol? paramType = model.GetTypeInfo(arg.Expression, cancellationToken).ConvertedType
                    ?.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                string? paramFullName = paramType?.ToDisplayString();

                bool isSigningOrEncOptions = string.Equals(paramFullName, "System.Text.Xml.Cryptography.XmlSigningOptions", StringComparison.Ordinal)
                    || string.Equals(paramFullName, "System.Text.Xml.Cryptography.XmlEncryptionOptions", StringComparison.Ordinal);

                if (string.Equals(paramFullName, "System.Text.Xml.XmlSerializerOptions", StringComparison.Ordinal)
                    || arg.NameColon is { Name.Identifier.ValueText: "serializerOptions" }
                    || (!isSigningOrEncOptions && arg.NameColon is { Name.Identifier.ValueText: "options" } && paramFullName is null))
                {
                    if (!inserted)
                    {
                        newArgs.Add(ctxArg);
                        inserted = true;
                    }
                }
                else if (!inserted
                    && (isSigningOrEncOptions
                        || string.Equals(paramFullName, "System.Threading.CancellationToken", StringComparison.Ordinal)))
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
