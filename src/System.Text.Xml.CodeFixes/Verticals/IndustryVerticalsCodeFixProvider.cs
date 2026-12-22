using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Verticals;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Verticals;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(IndustryVerticalsCodeFixProvider))]
[Shared]
public sealed class IndustryVerticalsCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.CheckVerticalValidationOrDeliveryResult,
        DiagnosticIds.UncachedVerticalCompilationOrUtf8FastPath,
    ];

    public override FixAllProvider GetFixAllProvider() => VerticalFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (Diagnostic diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.FixKindProperty, out string? fixKind)
                || string.IsNullOrEmpty(fixKind))
            {
                continue;
            }

            SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

            switch (fixKind)
            {
                case IndustryVerticalsAnalyzer.FixKindReplaceCountWithPassMember:
                    if (diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.MemberNameProperty, out string? memberName)
                        && !string.IsNullOrEmpty(memberName)
                        && diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.CountOnLeftProperty, out string? countOnLeftStr)
                        && diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.IsNegatedProperty, out string? isNegatedStr)
                        && node.FirstAncestorOrSelf<BinaryExpressionSyntax>() is { } binExpr)
                    {
                        bool countOnLeft = string.Equals(countOnLeftStr, "true", StringComparison.Ordinal);
                        bool isNegated = string.Equals(isNegatedStr, "true", StringComparison.Ordinal);
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Use '{memberName}'",
                                ct => RewriteCountCheckToPassMemberAsync(context.Document, binExpr, memberName!, countOnLeft, isNegated, ct),
                                equivalenceKey: $"VerticalUsePassMember_{memberName}"),
                            diagnostic);
                    }
                    break;

                case IndustryVerticalsAnalyzer.FixKindUnwrapUtf8GetString:
                    if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } getStrCall)
                    {
                        diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.ReplacementParamNameProperty, out string? newParamName);
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                "Pass UTF-8 bytes directly",
                                ct => UnwrapUtf8GetStringAsync(context.Document, getStrCall, newParamName, ct),
                                equivalenceKey: "VerticalPassUtf8BytesDirectly"),
                            diagnostic);
                    }
                    break;

                case IndustryVerticalsAnalyzer.FixKindReplaceWriteToStringGetBytes:
                    if (diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.ReplacementMethodProperty, out string? replacementMethod)
                        && !string.IsNullOrEmpty(replacementMethod)
                        && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } getBytesCall
                        && getBytesCall.ArgumentList.Arguments[0].Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax innerAccess } innerCall)
                    {
                        InvocationExpressionSyntax updatedInner = innerCall.WithExpression(
                            innerAccess.WithName(SyntaxFactory.IdentifierName(replacementMethod!).WithTriviaFrom(innerAccess.Name)));
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Use '{replacementMethod}'",
                                ct => ReplaceNodeAsync(context.Document, getBytesCall, updatedInner.WithTriviaFrom(getBytesCall), ct),
                                equivalenceKey: "VerticalUseWriteToUtf8Bytes"),
                            diagnostic);
                    }
                    break;

                case IndustryVerticalsAnalyzer.FixKindHoistCompiled:
                    if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } compileCall)
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                "Hoist to 'private static readonly' field",
                                ct => HoistCompiledAssetAsync(context.Document, compileCall, ct),
                                equivalenceKey: HoistEquivalenceKey),
                            diagnostic);
                    }
                    break;
            }
        }
    }

    private const string HoistEquivalenceKey = "VerticalHoistCompiledAsset";

    private static async Task<Document> ReplaceNodeAsync(
        Document document,
        SyntaxNode target,
        SyntaxNode replacement,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        return root is null ? document : document.WithSyntaxRoot(root.ReplaceNode(target, replacement));
    }

    private static async Task<Document> UnwrapUtf8GetStringAsync(
        Document document,
        InvocationExpressionSyntax getStrCall,
        string? newParamName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax bytesExpr = getStrCall.ArgumentList.Arguments[0].Expression.WithoutTrivia().WithTriviaFrom(getStrCall);
        if (getStrCall.Parent is ArgumentSyntax { NameColon: not null } outerArg
            && !string.IsNullOrEmpty(newParamName))
        {
            ArgumentSyntax updatedArg = outerArg
                .WithNameColon(outerArg.NameColon.WithName(SyntaxFactory.IdentifierName(newParamName!).WithTriviaFrom(outerArg.NameColon.Name)))
                .WithExpression(bytesExpr);
            return document.WithSyntaxRoot(root.ReplaceNode(outerArg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(getStrCall, bytesExpr));
    }

    private static async Task<Document> RewriteCountCheckToPassMemberAsync(
        Document document,
        BinaryExpressionSyntax binExpr,
        string memberName,
        bool countOnLeft,
        bool isNegated,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax side = countOnLeft ? binExpr.Left : binExpr.Right;
        while (side is ParenthesizedExpressionSyntax paren)
        {
            side = paren.Expression;
        }

        if (side is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Count" } countAccess)
        {
            return document;
        }

        ExpressionSyntax collExpr = countAccess.Expression;
        while (collExpr is ParenthesizedExpressionSyntax paren)
        {
            collExpr = paren.Expression;
        }

        if (collExpr is not MemberAccessExpressionSyntax collAccess)
        {
            return document;
        }

        string ownerExpr = collAccess.Expression.WithoutTrivia().ToString();
        string replacementText = isNegated ? $"!{ownerExpr}.{memberName}" : $"{ownerExpr}.{memberName}";
        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(binExpr);
        return document.WithSyntaxRoot(root.ReplaceNode(binExpr, replacement));
    }

    private static async Task<Document> HoistCompiledAssetAsync(
        Document document,
        InvocationExpressionSyntax compileCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return document;
        }

        TypeDeclarationSyntax? typeDecl = compileCall.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        ITypeSymbol? exprType = model.GetTypeInfo(compileCall, cancellationToken).Type;
        if (typeDecl is not (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax) || exprType is null)
        {
            return document;
        }

        string shortName = exprType.Name;
        string fullName = exprType.ToDisplayString();
        string fieldTypeName = CodeFixHelper.IsNameInScope(model, typeDecl.OpenBraceToken.Span.End, shortName, fullName)
            ? shortName
            : fullName;

        string baseName = shortName switch
        {
            "FpmlRulePack" => "s_rulePack",
            "CvaCompiledDocument" => "s_cva",
            "CodeListTable" => "s_codeList",
            "XmlCompiledSchema" => "s_schema",
            "NiemIepdPackage" => "s_iepd",
            "XbrlDts" => "s_dts",
            _ => "s_compiled",
        };

        string fieldName = ChooseUniqueFieldName(typeDecl, model.GetDeclaredSymbol(typeDecl, cancellationToken), baseName);
        string indent = InferMemberIndent(typeDecl);

        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {fieldTypeName} {fieldName} = {compileCall.WithoutTrivia().ToString()};\n")!;

        TypeDeclarationSyntax updatedType = typeDecl
            .ReplaceNode(compileCall, SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(compileCall));
        int insertIndex = 0;
        for (int i = 0; i < updatedType.Members.Count; i++)
        {
            MemberDeclarationSyntax member = updatedType.Members[i];
            if (member is FieldDeclarationSyntax or PropertyDeclarationSyntax
                && member.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                insertIndex = i + 1;
            }
        }

        updatedType = updatedType.WithMembers(updatedType.Members.Insert(insertIndex, fieldDecl));
        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, updatedType));
    }

    private static string ChooseUniqueFieldName(TypeDeclarationSyntax typeDecl, INamedTypeSymbol? typeSymbol, string baseName)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
        if (typeSymbol is not null)
        {
            foreach (ISymbol sym in typeSymbol.GetMembers())
            {
                existing.Add(sym.Name);
            }
        }

        foreach (MemberDeclarationSyntax member in typeDecl.Members)
        {
            if (member is FieldDeclarationSyntax field)
            {
                foreach (VariableDeclaratorSyntax v in field.Declaration.Variables)
                {
                    existing.Add(v.Identifier.ValueText);
                }
            }
        }

        if (!existing.Contains(baseName))
        {
            return baseName;
        }

        for (int i = 2; ; i++)
        {
            string candidate = baseName + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string InferMemberIndent(TypeDeclarationSyntax typeDecl)
    {
        if (typeDecl.Members.Count > 0)
        {
            string lastWs = string.Empty;
            foreach (SyntaxTrivia t in typeDecl.Members[0].GetLeadingTrivia())
            {
                if (t.IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    lastWs = t.ToFullString();
                }
            }

            if (lastWs.Length > 0)
            {
                return lastWs;
            }
        }

        return "    ";
    }

    private sealed class VerticalFixAllProvider : FixAllProvider
    {
        public static readonly VerticalFixAllProvider Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
        {
            if (!string.Equals(fixAllContext.CodeActionEquivalenceKey, HoistEquivalenceKey, StringComparison.Ordinal))
            {
                return WellKnownFixAllProviders.BatchFixer.GetFixAsync(fixAllContext);
            }

            if (fixAllContext.Scope == FixAllScope.Document && fixAllContext.Document is not null)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    "Hoist all compiled vertical assets to 'private static readonly' fields",
                    ct => FixDocumentHoistsAsync(fixAllContext.Document, fixAllContext, ct),
                    equivalenceKey: HoistEquivalenceKey));
            }

            if (fixAllContext.Scope is FixAllScope.Project or FixAllScope.Solution)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    "Hoist all compiled vertical assets to 'private static readonly' fields",
                    ct => FixSolutionHoistsAsync(fixAllContext, ct),
                    equivalenceKey: HoistEquivalenceKey));
            }

            return Task.FromResult<CodeAction?>(null);
        }

        private static async Task<Document> FixDocumentHoistsAsync(
            Document document,
            FixAllContext context,
            CancellationToken cancellationToken)
        {
            IEnumerable<Diagnostic> diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
            return await ApplyHoistsAsync(document, diagnostics, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<Solution> FixSolutionHoistsAsync(
            FixAllContext context,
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
                    .Where(static d => IsHoistDiagnostic(d) && d.Location.SourceTree is not null)
                    .GroupBy(static d => d.Location.SourceTree!);

                foreach (IGrouping<SyntaxTree, Diagnostic> group in byTree)
                {
                    Document? doc = solution.GetDocument(group.Key);
                    if (doc is null)
                    {
                        continue;
                    }

                    Document updated = await ApplyHoistsAsync(doc, group, cancellationToken).ConfigureAwait(false);
                    solution = updated.Project.Solution;
                }
            }

            return solution;
        }

        private static bool IsHoistDiagnostic(Diagnostic diagnostic) =>
            string.Equals(diagnostic.Id, DiagnosticIds.UncachedVerticalCompilationOrUtf8FastPath, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.FixKindProperty, out string? fixKind)
            && string.Equals(fixKind, IndustryVerticalsAnalyzer.FixKindHoistCompiled, StringComparison.Ordinal);

        private static async Task<Document> ApplyHoistsAsync(
            Document document,
            IEnumerable<Diagnostic> diagnostics,
            CancellationToken cancellationToken)
        {
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                return document;
            }

            var seenSpans = new HashSet<Microsoft.CodeAnalysis.Text.TextSpan>();
            var targets = new List<InvocationExpressionSyntax>();
            foreach (Diagnostic diag in diagnostics.OrderBy(static d => d.Location.SourceSpan.Start))
            {
                if (!IsHoistDiagnostic(diag))
                {
                    continue;
                }

                SyntaxNode node = root.FindNode(diag.Location.SourceSpan, getInnermostNodeForTie: true);
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } call && seenSpans.Add(call.Span))
                {
                    targets.Add(call);
                }
            }

            if (targets.Count == 0)
            {
                return document;
            }

            document = document.WithSyntaxRoot(root.TrackNodes(targets));
            foreach (InvocationExpressionSyntax originalTarget in targets)
            {
                SyntaxNode? currentRoot = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                InvocationExpressionSyntax? currentTarget = currentRoot?.GetCurrentNode(originalTarget);
                if (currentTarget is not null)
                {
                    document = await HoistCompiledAssetAsync(document, currentTarget, cancellationToken).ConfigureAwait(false);
                }
            }

            return document;
        }
    }
}
