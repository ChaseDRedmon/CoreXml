using System.Collections.Immutable;
using System.Composition;
using CoreXml.Analyzers;
using CoreXml.Analyzers.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CoreXml.CodeFixes.Cryptography;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlCryptographyCodeFixProvider))]
[Shared]
public sealed class XmlCryptographyCodeFixProvider : CodeFixProvider
{
    private const string CryptoNamespace = "CoreXml.Cryptography";
    private const string ReplaceIdRuleEquivalenceKey = "ReplaceXmlIdAttributeRule";
    private const string UseStreamingComputeDigestEquivalenceKey = "UseStreamingComputeDigest";
    private const string PreferAsyncStreamingSignatureEquivalenceKey = "PreferAsyncStreamingSignature";
    private const string MigrateSignedXmlAlgorithmUriEquivalenceKey = "MigrateSignedXmlAlgorithmUri";

    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UndisposedXmlCryptoResource,
        DiagnosticIds.InvalidXmlCryptoConfiguration,
        DiagnosticIds.PreferXmlCryptoSerializerContext,
        DiagnosticIds.UseStreamingCanonicalComputeDigest,
        DiagnosticIds.PreferAsyncOrFusedXmlCrypto,
        DiagnosticIds.MigrateLegacyXmlC14nAndUris,
    ];

    public override FixAllProvider GetFixAllProvider() => XmlCryptographyFixAllProvider.Instance;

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
                            equivalenceKey: ReplaceIdRuleEquivalenceKey),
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
                            equivalenceKey: UseStreamingComputeDigestEquivalenceKey),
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
                            equivalenceKey: PreferAsyncStreamingSignatureEquivalenceKey),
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
                            equivalenceKey: MigrateSignedXmlAlgorithmUriEquivalenceKey),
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
            updated = CodeFixHelper.EnsureUsingDirective(updated, CryptoNamespace);
        }

        return document.WithSyntaxRoot(updated);
    }

    private static InvocationExpressionSyntax? TryBuildComputeDigestReplacement(
        InvocationExpressionSyntax hashCall,
        string digestAlg)
    {
        if (hashCall.ArgumentList.Arguments.Count != 1)
        {
            return null;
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
            return null;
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
        return innerCall
            .WithExpression(newAccess)
            .WithArgumentList(innerCall.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(newArgs)).NormalizeWhitespace())
            .WithTriviaFrom(hashCall);
    }

    private static async Task<Document> RewriteHashDataToComputeDigestAsync(
        Document document,
        InvocationExpressionSyntax hashCall,
        string digestAlg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document;
        }

        InvocationExpressionSyntax? replacement = TryBuildComputeDigestReplacement(hashCall, digestAlg);
        if (replacement is null)
        {
            return document;
        }

        CompilationUnitSyntax updated = cu.ReplaceNode(hashCall, replacement);
        updated = CodeFixHelper.EnsureUsingDirective(updated, CryptoNamespace);
        return document.WithSyntaxRoot(updated);
    }

    private static ExpressionSyntax BuildSyncSigToAsyncReplacement(
        InvocationExpressionSyntax syncCall,
        string asyncTarget)
    {
        string text = $"await {asyncTarget}{syncCall.ArgumentList.ToString()}";
        if (syncCall.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or PostfixUnaryExpressionSyntax)
        {
            text = $"({text})";
        }

        return SyntaxFactory.ParseExpression(text).WithTriviaFrom(syncCall);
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

        ExpressionSyntax replacement = BuildSyncSigToAsyncReplacement(syncCall, asyncTarget);
        CompilationUnitSyntax updated = cu.ReplaceNode(syncCall, replacement);
        updated = CodeFixHelper.EnsureUsingDirective(updated, CryptoNamespace);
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
                if (string.Equals(paramTypeName, "CoreXml.XmlSerializerOptions", StringComparison.Ordinal))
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

                bool isSigningOrEncOptions = string.Equals(paramFullName, "CoreXml.Cryptography.XmlSigningOptions", StringComparison.Ordinal)
                    || string.Equals(paramFullName, "CoreXml.Cryptography.XmlEncryptionOptions", StringComparison.Ordinal);

                if (string.Equals(paramFullName, "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)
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

    private sealed class XmlCryptographyFixAllProvider : FixAllProvider
    {
        public static readonly XmlCryptographyFixAllProvider Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
        {
            string? equivalenceKey = fixAllContext.CodeActionEquivalenceKey;
            if (!IsUsingAddingFix(equivalenceKey))
            {
                return WellKnownFixAllProviders.BatchFixer.GetFixAsync(fixAllContext);
            }

            string title = equivalenceKey switch
            {
                MigrateSignedXmlAlgorithmUriEquivalenceKey => "Migrate all legacy XML cryptography algorithm URIs",
                ReplaceIdRuleEquivalenceKey => "Replace all XmlIdAttributeRule instances with built-in singletons",
                UseStreamingComputeDigestEquivalenceKey => "Use streaming ComputeDigest for all canonicalization hashes",
                PreferAsyncStreamingSignatureEquivalenceKey => "Use async streaming XML signature APIs",
                _ => "Fix all CoreXml.Cryptography diagnostics",
            };

            if (fixAllContext.Scope == FixAllScope.Document && fixAllContext.Document is not null)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    title,
                    ct => FixDocumentAsync(fixAllContext.Document, fixAllContext, equivalenceKey!, ct),
                    equivalenceKey: equivalenceKey));
            }

            if (fixAllContext.Scope is FixAllScope.Project or FixAllScope.Solution)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    title,
                    ct => FixSolutionAsync(fixAllContext, equivalenceKey!, ct),
                    equivalenceKey: equivalenceKey));
            }

            return Task.FromResult<CodeAction?>(null);
        }

        private static bool IsUsingAddingFix(string? equivalenceKey) =>
            string.Equals(equivalenceKey, MigrateSignedXmlAlgorithmUriEquivalenceKey, StringComparison.Ordinal)
            || string.Equals(equivalenceKey, ReplaceIdRuleEquivalenceKey, StringComparison.Ordinal)
            || string.Equals(equivalenceKey, UseStreamingComputeDigestEquivalenceKey, StringComparison.Ordinal)
            || string.Equals(equivalenceKey, PreferAsyncStreamingSignatureEquivalenceKey, StringComparison.Ordinal);

        private static async Task<Document> FixDocumentAsync(
            Document document,
            FixAllContext context,
            string equivalenceKey,
            CancellationToken cancellationToken)
        {
            IEnumerable<Diagnostic> diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
            return await ApplyToDocumentAsync(document, diagnostics, equivalenceKey, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<Solution> FixSolutionAsync(
            FixAllContext context,
            string equivalenceKey,
            CancellationToken cancellationToken)
        {
            Solution solution = context.Solution;
            IEnumerable<Project> projects = context.Scope == FixAllScope.Project
                ? [context.Project]
                : solution.Projects;

            foreach (Project project in projects)
            {
                IEnumerable<Diagnostic> diagnostics = await context.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
                var byTree = diagnostics
                    .Where(d => MatchesEquivalenceKey(d, equivalenceKey) && d.Location.SourceTree is not null)
                    .GroupBy(static d => d.Location.SourceTree!);

                foreach (IGrouping<SyntaxTree, Diagnostic> group in byTree)
                {
                    DocumentId? docId = context.Solution.GetDocumentId(group.Key);
                    Document? doc = docId is null ? null : solution.GetDocument(docId);
                    if (doc is null)
                    {
                        continue;
                    }

                    Document updated = await ApplyToDocumentAsync(doc, group, equivalenceKey, cancellationToken).ConfigureAwait(false);
                    solution = updated.Project.Solution;
                }
            }

            return solution;
        }

        private static bool MatchesEquivalenceKey(Diagnostic diagnostic, string equivalenceKey)
        {
            if (string.Equals(equivalenceKey, MigrateSignedXmlAlgorithmUriEquivalenceKey, StringComparison.Ordinal))
            {
                return string.Equals(diagnostic.Id, DiagnosticIds.MigrateLegacyXmlC14nAndUris, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? migKind)
                    && string.Equals(migKind, XmlCryptographyAnalyzer.FixKindAlgorithmUri, StringComparison.Ordinal);
            }

            if (string.Equals(equivalenceKey, ReplaceIdRuleEquivalenceKey, StringComparison.Ordinal))
            {
                return string.Equals(diagnostic.Id, DiagnosticIds.InvalidXmlCryptoConfiguration, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? cfgKind)
                    && string.Equals(cfgKind, XmlCryptographyAnalyzer.FixKindReplaceIdRule, StringComparison.Ordinal);
            }

            if (string.Equals(equivalenceKey, UseStreamingComputeDigestEquivalenceKey, StringComparison.Ordinal))
            {
                return string.Equals(diagnostic.Id, DiagnosticIds.UseStreamingCanonicalComputeDigest, StringComparison.Ordinal);
            }

            if (string.Equals(equivalenceKey, PreferAsyncStreamingSignatureEquivalenceKey, StringComparison.Ordinal))
            {
                return string.Equals(diagnostic.Id, DiagnosticIds.PreferAsyncOrFusedXmlCrypto, StringComparison.Ordinal)
                    && diagnostic.Properties.TryGetValue(XmlCryptographyAnalyzer.FixKindProperty, out string? perfKind)
                    && string.Equals(perfKind, XmlCryptographyAnalyzer.FixKindAsyncStreamingSig, StringComparison.Ordinal);
            }

            return false;
        }

        private static async Task<Document> ApplyToDocumentAsync(
            Document document,
            IEnumerable<Diagnostic> diagnostics,
            string equivalenceKey,
            CancellationToken cancellationToken)
        {
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root is not CompilationUnitSyntax cu)
            {
                return document;
            }

            if (string.Equals(equivalenceKey, MigrateSignedXmlAlgorithmUriEquivalenceKey, StringComparison.Ordinal)
                || string.Equals(equivalenceKey, ReplaceIdRuleEquivalenceKey, StringComparison.Ordinal))
            {
                var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
                foreach (Diagnostic diag in diagnostics.OrderBy(static d => d.Location.SourceSpan.Start))
                {
                    if (!MatchesEquivalenceKey(diag, equivalenceKey)
                        || !diag.Properties.TryGetValue(XmlCryptographyAnalyzer.ReplacementExpressionProperty, out string? replacementExpr)
                        || string.IsNullOrEmpty(replacementExpr))
                    {
                        continue;
                    }

                    SyntaxNode node = cu.FindNode(diag.Location.SourceSpan, getInnermostNodeForTie: true);
                    SyntaxNode? target = string.Equals(equivalenceKey, ReplaceIdRuleEquivalenceKey, StringComparison.Ordinal)
                        ? node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>()
                        : node as ExpressionSyntax;

                    if (target is not null && !replacements.ContainsKey(target))
                    {
                        replacements[target] = SyntaxFactory.ParseExpression(replacementExpr!).WithTriviaFrom(target);
                    }
                }

                if (replacements.Count == 0)
                {
                    return document;
                }

                CompilationUnitSyntax updated = cu.ReplaceNodes(replacements.Keys, (orig, _) => replacements[orig]);
                updated = CodeFixHelper.EnsureUsingDirective(updated, CryptoNamespace);
                return document.WithSyntaxRoot(updated);
            }

            var seenSpans = new HashSet<Microsoft.CodeAnalysis.Text.TextSpan>();
            var targets = new List<(InvocationExpressionSyntax Call, string Arg)>();
            // Order innermost-first so nested invocations are rewritten before any enclosing call is reparsed.
            foreach (Diagnostic diag in diagnostics
                .OrderByDescending(static d => d.Location.SourceSpan.Start)
                .ThenBy(static d => d.Location.SourceSpan.Length))
            {
                if (!MatchesEquivalenceKey(diag, equivalenceKey))
                {
                    continue;
                }

                string? propValue = string.Equals(equivalenceKey, UseStreamingComputeDigestEquivalenceKey, StringComparison.Ordinal)
                    ? (diag.Properties.TryGetValue(XmlCryptographyAnalyzer.DigestAlgorithmProperty, out string? digestAlg) ? digestAlg : null)
                    : (diag.Properties.TryGetValue(XmlCryptographyAnalyzer.ReplacementExpressionProperty, out string? asyncTarget) ? asyncTarget : null);

                if (string.IsNullOrEmpty(propValue))
                {
                    continue;
                }

                SyntaxNode node = cu.FindNode(diag.Location.SourceSpan, getInnermostNodeForTie: true);
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } call && seenSpans.Add(call.Span))
                {
                    targets.Add((call, propValue!));
                }
            }

            if (targets.Count == 0)
            {
                return document;
            }

            CompilationUnitSyntax trackedRoot = cu.TrackNodes(targets.Select(static t => t.Call));
            bool changed = false;
            foreach ((InvocationExpressionSyntax originalCall, string arg) in targets)
            {
                InvocationExpressionSyntax? currentCall = trackedRoot.GetCurrentNode(originalCall);
                if (currentCall is null)
                {
                    continue;
                }

                SyntaxNode? replacement = string.Equals(equivalenceKey, UseStreamingComputeDigestEquivalenceKey, StringComparison.Ordinal)
                    ? TryBuildComputeDigestReplacement(currentCall, arg)
                    : BuildSyncSigToAsyncReplacement(currentCall, arg);

                if (replacement is not null)
                {
                    trackedRoot = trackedRoot.ReplaceNode(currentCall, replacement);
                    changed = true;
                }
            }

            if (!changed)
            {
                return document;
            }

            trackedRoot = CodeFixHelper.EnsureUsingDirective(trackedRoot, CryptoNamespace);
            return document.WithSyntaxRoot(trackedRoot);
        }
    }
}
