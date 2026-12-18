using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.CoreWCF;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.CoreWCF;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CoreWcfCodeFixProvider))]
[Shared]
public sealed class CoreWcfCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.InvalidUseSystemTextXmlUsage,
        DiagnosticIds.PreferCoreWcfContextAndFaultFormatting,
        DiagnosticIds.MigrateStockCoreWcfToStx,
        DiagnosticIds.SecurityMiddlewareRegisteredAfterServiceModel,
        DiagnosticIds.UndisposedSoapSecurityResource,
        DiagnosticIds.InvalidSoapSecurityOptions,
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
            case DiagnosticIds.InvalidUseSystemTextXmlUsage:
                if (diagnostic.Properties.TryGetValue(CoreWcfXmlAnalyzer.FixKindProperty, out string? usageKind)
                    && string.Equals(usageKind, CoreWcfXmlAnalyzer.FixKindRemovePreserveRefs, StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<AttributeSyntax>() is { } preserveAttr)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Remove PreserveObjectReferences = true",
                            ct => RemoveNamedAttributeArgAsync(context.Document, preserveAttr, "PreserveObjectReferences", ct),
                            equivalenceKey: "RemovePreserveObjectReferences"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferCoreWcfContextAndFaultFormatting:
                if (diagnostic.Properties.TryGetValue(CoreWcfXmlAnalyzer.FixKindProperty, out string? prefKind)
                    && node.FirstAncestorOrSelf<AttributeSyntax>() is { } useStxAttr)
                {
                    if (string.Equals(prefKind, CoreWcfXmlAnalyzer.FixKindPassContextType, StringComparison.Ordinal)
                        && diagnostic.Properties.TryGetValue(CoreWcfXmlAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                        && diagnostic.Properties.TryGetValue(CoreWcfXmlAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                        && !string.IsNullOrEmpty(ctxFull)
                        && !string.IsNullOrEmpty(ctxShort))
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Pass 'typeof({ctxShort})' to [UseSystemTextXml]",
                                ct => AddContextTypeToUseStxAsync(context.Document, useStxAttr, ctxFull!, ctxShort!, ct),
                                equivalenceKey: "PassContextTypeToUseSystemTextXml"),
                            diagnostic);
                    }
                    else if (string.Equals(prefKind, CoreWcfXmlAnalyzer.FixKindEnableFormatFaults, StringComparison.Ordinal))
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                "Set FormatFaults = true",
                                ct => AddNamedBoolAttributeArgAsync(context.Document, useStxAttr, "FormatFaults", ct),
                                equivalenceKey: "EnableCoreWcfFormatFaults"),
                            diagnostic);
                    }
                }
                break;

            case DiagnosticIds.MigrateStockCoreWcfToStx:
                if (diagnostic.Properties.TryGetValue(CoreWcfXmlAnalyzer.FixKindProperty, out string? migKind)
                    && string.Equals(migKind, CoreWcfXmlAnalyzer.FixKindMigrateMtom, StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } mtomCreation)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to 'StxMtomMessageEncodingBindingElement'",
                            ct => MigrateMtomBindingElementAsync(context.Document, mtomCreation, ct),
                            equivalenceKey: "MigrateMtomBindingElement"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.SecurityMiddlewareRegisteredAfterServiceModel:
                if (node.FirstAncestorOrSelf<StatementSyntax>() is { Parent: BlockSyntax block } secStmt
                    && FindUseServiceModelStatementIndex(block, secStmt) is int svcIdx and >= 0
                    && !ReferencesLocalDeclaredBetween(block, svcIdx, block.Statements.IndexOf(secStmt), secStmt))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Move security middleware before UseServiceModel",
                            ct => MoveMiddlewareBeforeServiceModelAsync(context.Document, secStmt, ct),
                            equivalenceKey: "MoveSecurityMiddlewareBeforeServiceModel"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UndisposedSoapSecurityResource:
                if (node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } undisposedDecl
                    && undisposedDecl.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Add 'using' declaration",
                            ct => CodeFixHelper.AddUsingModifierAsync(context.Document, undisposedDecl, isAsync: false, ct),
                            equivalenceKey: "UndisposedSoapSecurityResource"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.InvalidSoapSecurityOptions:
                if (diagnostic.Properties.TryGetValue(CoreWcfSecurityAnalyzer.FixKindProperty, out string? secOptKind)
                    && string.Equals(secOptKind, CoreWcfSecurityAnalyzer.FixKindSetWsTrust14, StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { Initializer: not null } rstCreation)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Set Version = WsTrustVersion.WsTrust14",
                            ct => SetWsTrust14Async(context.Document, rstCreation, ct),
                            equivalenceKey: "SetWsTrustVersion14"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> RemoveNamedAttributeArgAsync(
        Document document,
        AttributeSyntax attr,
        string propName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || attr.ArgumentList is null)
        {
            return document;
        }

        var remaining = attr.ArgumentList.Arguments
            .Where(a => !string.Equals(a.NameEquals?.Name.Identifier.ValueText, propName, StringComparison.Ordinal))
            .ToList();

        AttributeSyntax updated = remaining.Count > 0
            ? attr.WithArgumentList(SyntaxFactory.AttributeArgumentList(SyntaxFactory.SeparatedList(remaining)).NormalizeWhitespace())
            : attr.WithArgumentList(null);

        return document.WithSyntaxRoot(root.ReplaceNode(attr, updated));
    }

    private static async Task<Document> AddContextTypeToUseStxAsync(
        Document document,
        AttributeSyntax attr,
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

        string typeName = CodeFixHelper.IsNameInScope(model, attr.SpanStart, ctxShortName, ctxFullName)
            ? ctxShortName
            : ctxFullName;

        AttributeArgumentSyntax typeOfArg = SyntaxFactory.AttributeArgument(
            SyntaxFactory.TypeOfExpression(SyntaxFactory.ParseTypeName(typeName))).NormalizeWhitespace();

        var newArgs = new List<AttributeArgumentSyntax> { typeOfArg };
        if (attr.ArgumentList is not null)
        {
            foreach (AttributeArgumentSyntax existing in attr.ArgumentList.Arguments)
            {
                // Strip any prior positional context-type arg or `SerializerContextType = null` named arg
                if (existing.NameEquals is null
                    || string.Equals(existing.NameEquals.Name.Identifier.ValueText, "SerializerContextType", StringComparison.Ordinal))
                {
                    continue;
                }

                newArgs.Add(existing);
            }
        }

        AttributeSyntax updated = attr.WithArgumentList(
            SyntaxFactory.AttributeArgumentList(SyntaxFactory.SeparatedList(newArgs)).NormalizeWhitespace());
        return document.WithSyntaxRoot(root.ReplaceNode(attr, updated));
    }

    private static async Task<Document> AddNamedBoolAttributeArgAsync(
        Document document,
        AttributeSyntax attr,
        string propName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        AttributeArgumentSyntax newArg = SyntaxFactory.AttributeArgument(
            SyntaxFactory.NameEquals(SyntaxFactory.IdentifierName(propName)),
            nameColon: null,
            SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression)).NormalizeWhitespace();

        AttributeArgumentListSyntax updatedList;
        if (attr.ArgumentList is not null)
        {
            AttributeArgumentSyntax? existing = attr.ArgumentList.Arguments.FirstOrDefault(
                a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, propName, StringComparison.Ordinal));
            updatedList = existing is not null
                ? attr.ArgumentList.WithArguments(attr.ArgumentList.Arguments.Replace(existing, newArg))
                : attr.ArgumentList.AddArguments(newArg);
        }
        else
        {
            updatedList = SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(newArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(attr, attr.WithArgumentList(updatedList)));
    }

    private static async Task<Document> MigrateMtomBindingElementAsync(
        Document document,
        ObjectCreationExpressionSyntax creation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document;
        }

        ObjectCreationExpressionSyntax updatedCreation = creation.WithType(
            SyntaxFactory.IdentifierName("StxMtomMessageEncodingBindingElement").WithTriviaFrom(creation.Type));
        CompilationUnitSyntax updated = cu.ReplaceNode(creation, updatedCreation);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.CoreWCF");
        return document.WithSyntaxRoot(updated);
    }

    private static int FindUseServiceModelStatementIndex(BlockSyntax block, StatementSyntax secStmt)
    {
        int secIdx = block.Statements.IndexOf(secStmt);
        if (secIdx <= 0)
        {
            return -1;
        }

        for (int i = 0; i < secIdx; i++)
        {
            if (block.Statements[i].DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Any(static inv => inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UseServiceModel" }))
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<Document> MoveMiddlewareBeforeServiceModelAsync(
        Document document,
        StatementSyntax secStmt,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || secStmt.Parent is not BlockSyntax block)
        {
            return document;
        }

        int targetIdx = FindUseServiceModelStatementIndex(block, secStmt);
        int secIdx = block.Statements.IndexOf(secStmt);
        if (targetIdx < 0 || secIdx <= targetIdx)
        {
            return document;
        }

        SyntaxList<StatementSyntax> updatedStmts = block.Statements.RemoveAt(secIdx).Insert(targetIdx, secStmt);
        return document.WithSyntaxRoot(root.ReplaceNode(block, block.WithStatements(updatedStmts)));
    }

    private static bool ReferencesLocalDeclaredBetween(BlockSyntax block, int startIdx, int endIdx, StatementSyntax secStmt)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        for (int i = startIdx; i < endIdx; i++)
        {
            foreach (SyntaxNode descendant in block.Statements[i].DescendantNodesAndSelf())
            {
                if (descendant is VariableDeclaratorSyntax v)
                {
                    declared.Add(v.Identifier.ValueText);
                }
                else if (descendant is SingleVariableDesignationSyntax d)
                {
                    declared.Add(d.Identifier.ValueText);
                }
                else if (descendant is LocalFunctionStatementSyntax lf)
                {
                    declared.Add(lf.Identifier.ValueText);
                }
            }
        }

        if (declared.Count == 0)
        {
            return false;
        }

        foreach (IdentifierNameSyntax id in secStmt.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (declared.Contains(id.Identifier.ValueText))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<Document> SetWsTrust14Async(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu || creation.Initializer is null)
        {
            return document;
        }

        ExpressionSyntax versionAssign = SyntaxFactory.ParseExpression("Version = WsTrustVersion.WsTrust14");
        SeparatedSyntaxList<ExpressionSyntax> exprs = creation.Initializer.Expressions;
        ExpressionSyntax? existing = exprs.FirstOrDefault(
            static e => e is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "Version" } });

        SeparatedSyntaxList<ExpressionSyntax> updatedExprs = existing is not null
            ? exprs.Replace(existing, versionAssign.WithTriviaFrom(existing))
            : exprs.Add(versionAssign.WithLeadingTrivia(SyntaxFactory.Space));

        InitializerExpressionSyntax updatedInit = creation.Initializer.WithExpressions(updatedExprs);
        CompilationUnitSyntax updated = cu.ReplaceNode(creation.Initializer, updatedInit);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.CoreWCF.Security");
        return document.WithSyntaxRoot(updated);
    }
}
