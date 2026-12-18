using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.QueryAndValidation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.QueryAndValidation;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(QueryAndValidationCodeFixProvider))]
[Shared]
public sealed class QueryAndValidationCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.InvalidXPathNamespaceOrOptions,
        DiagnosticIds.UncachedXPathCompilationOrDocument,
        DiagnosticIds.PreferTypedXPathEvaluation,
        DiagnosticIds.MigrateLegacyBclXPath,
        DiagnosticIds.InvalidSchemaValidationCheckOrOptions,
        DiagnosticIds.UncachedSchemaCompilationOrOptions,
        DiagnosticIds.PreferUtf8OrAsyncSchemaValidation,
        DiagnosticIds.MigrateLegacyBclXmlSchema,
        DiagnosticIds.InvalidSchematronReportCheckOrOptions,
        DiagnosticIds.UnsafeSchematronResolverOrMissingToken,
        DiagnosticIds.UncachedSchematronCompilationOrDocument,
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
        if (!diagnostic.Properties.TryGetValue(XPathSchemaSchematronAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        switch (fixKind)
        {
            case XPathSchemaSchematronAnalyzer.FixKindNewNamespaceContext:
                // Diagnostic is reported on the exact Empty property reference syntax (`XmlNamespaceContext.Empty` or `Empty` under `using static`)
                if (node is ExpressionSyntax emptyExpr)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Replace with 'new XmlNamespaceContext()'",
                            ct => ReplaceExpressionAsync(context.Document, emptyExpr, "new XmlNamespaceContext()", ensureNamespace: "System.Text.Xml.XPath", ct),
                            equivalenceKey: "ReplaceEmptyNamespaceContext"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindHoistCompiled:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } compileCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Hoist to 'private static readonly' field",
                            ct => HoistCompiledAssetAsync(context.Document, compileCall, ct),
                            equivalenceKey: "HoistCompiledXmlAsset"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindTypedEvaluate:
                if (diagnostic.Properties.TryGetValue(XPathSchemaSchematronAnalyzer.TargetMethodProperty, out string? targetMethod)
                    && !string.IsNullOrEmpty(targetMethod)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } outerAsCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{targetMethod}'",
                            ct => RewriteEvaluateAsTypedAsync(context.Document, outerAsCall, targetMethod!, ct),
                            equivalenceKey: "PreferTypedEvaluate"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindSelectSingleNode:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } firstOrDefaultCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Use 'SelectSingleNode'",
                            ct => RewriteSelectNodesFirstOrDefaultAsync(context.Document, firstOrDefaultCall, ct),
                            equivalenceKey: "PreferSelectSingleNode"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindMigrateXPathCompile:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } bclCompile)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to 'System.Text.Xml.XPath.XmlXPathExpression.Compile'",
                            ct => ReplaceExpressionAsync(
                                context.Document,
                                bclCompile,
                                $"System.Text.Xml.XPath.XmlXPathExpression.Compile({bclCompile.ArgumentList.Arguments[0].Expression.ToString()})",
                                ct),
                            equivalenceKey: "MigrateBclXPathCompile"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindMigrateXmlNsManager:
                if (node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } nsMgrCtor)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to 'new System.Text.Xml.XPath.XmlNamespaceContext()'",
                            ct => ReplaceExpressionAsync(
                                context.Document,
                                nsMgrCtor,
                                "new System.Text.Xml.XPath.XmlNamespaceContext()",
                                ct),
                            equivalenceKey: "MigrateXmlNamespaceManager"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindUseIsValid:
                if (node.FirstAncestorOrSelf<BinaryExpressionSyntax>() is { } binExpr)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Use 'IsValid'",
                            ct => RewriteCountCheckToIsValidAsync(context.Document, binExpr, ct),
                            equivalenceKey: "UseValidationIsValid"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindPassNullOptions:
                if (node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { } defaultOptsCtor)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Pass 'null' instead of default options",
                            ct => ReplaceExpressionAsync(context.Document, defaultOptsCtor, "null", ct),
                            equivalenceKey: "PassNullSchemaOptions"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindPassUtf8Bytes:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } getStrCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Pass UTF-8 bytes directly",
                            ct => ReplaceExpressionAsync(
                                context.Document,
                                getStrCall,
                                getStrCall.ArgumentList.Arguments[0].Expression.ToString(),
                                ct),
                            equivalenceKey: "PassUtf8BytesDirectly"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindValidateAsync:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } syncValidateCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Use 'await ValidateAsync'",
                            ct => RewriteSyncValidateToAsyncAsync(context.Document, syncValidateCall, ct),
                            equivalenceKey: "PreferValidateAsync"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindMigrateSchemaSet:
                if (node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } bclSchemaSetCtor)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to 'new System.Text.Xml.Schema.XmlSchemaSet()'",
                            ct => ReplaceExpressionAsync(
                                context.Document,
                                bclSchemaSetCtor,
                                "new System.Text.Xml.Schema.XmlSchemaSet()",
                                ct),
                            equivalenceKey: "MigrateBclSchemaSet"),
                        diagnostic);
                }
                break;

            case XPathSchemaSchematronAnalyzer.FixKindForwardSchematronCt:
                if (diagnostic.Properties.TryGetValue(XPathSchemaSchematronAnalyzer.CancellationTokenParamProperty, out string? ctName)
                    && !string.IsNullOrEmpty(ctName)
                    && node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { } schOptsCtor)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Set CancellationToken = {ctName}",
                            ct => AddCancellationTokenInitializerAsync(context.Document, schOptsCtor, ctName!, ct),
                            equivalenceKey: "ForwardSchematronCancellationToken"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> ReplaceExpressionAsync(
        Document document,
        SyntaxNode target,
        string replacementText,
        CancellationToken cancellationToken) =>
        await ReplaceExpressionAsync(document, target, replacementText, ensureNamespace: null, cancellationToken).ConfigureAwait(false);

    private static async Task<Document> ReplaceExpressionAsync(
        Document document,
        SyntaxNode target,
        string replacementText,
        string? ensureNamespace,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document;
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(target);
        CompilationUnitSyntax updated = cu.ReplaceNode(target, replacement);
        if (!string.IsNullOrEmpty(ensureNamespace))
        {
            updated = CodeFixHelper.EnsureUsingDirective(updated, ensureNamespace!);
        }

        return document.WithSyntaxRoot(updated);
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
        if (typeDecl is null || exprType is null)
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
            "XmlXPathExpression" => "s_xpath",
            "XmlCompiledSchema" => "s_schema",
            "SchematronSchema" => "s_schematron",
            _ => "s_compiled",
        };

        string fieldName = ChooseUniqueFieldName(typeDecl, baseName);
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

    private static async Task<Document> RewriteEvaluateAsTypedAsync(
        Document document,
        InvocationExpressionSyntax outerAsCall,
        string targetMethod,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null
            || outerAsCall.Expression is not MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax evalCall }
            || evalCall.Expression is not MemberAccessExpressionSyntax evalAccess)
        {
            return document;
        }

        MemberAccessExpressionSyntax newAccess = evalAccess.WithName(
            SyntaxFactory.IdentifierName(targetMethod).WithTriviaFrom(evalAccess.Name));
        InvocationExpressionSyntax replacement = evalCall.WithExpression(newAccess).WithTriviaFrom(outerAsCall);
        return document.WithSyntaxRoot(root.ReplaceNode(outerAsCall, replacement));
    }

    private static async Task<Document> RewriteSelectNodesFirstOrDefaultAsync(
        Document document,
        InvocationExpressionSyntax firstOrDefaultCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null
            || firstOrDefaultCall.Expression is not MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax selectNodesCall }
            || selectNodesCall.Expression is not MemberAccessExpressionSyntax selectAccess)
        {
            return document;
        }

        MemberAccessExpressionSyntax newAccess = selectAccess.WithName(
            SyntaxFactory.IdentifierName("SelectSingleNode").WithTriviaFrom(selectAccess.Name));
        InvocationExpressionSyntax replacement = selectNodesCall.WithExpression(newAccess).WithTriviaFrom(firstOrDefaultCall);
        return document.WithSyntaxRoot(root.ReplaceNode(firstOrDefaultCall, replacement));
    }

    private static async Task<Document> RewriteCountCheckToIsValidAsync(
        Document document,
        BinaryExpressionSyntax binExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        MemberAccessExpressionSyntax? countAccess = binExpr.Left as MemberAccessExpressionSyntax
            ?? binExpr.Right as MemberAccessExpressionSyntax;
        if (countAccess?.Expression is not MemberAccessExpressionSyntax collAccess)
        {
            return document;
        }

        string ownerExpr = collAccess.Expression.ToString();
        bool isNegated = binExpr.IsKind(SyntaxKind.NotEqualsExpression);
        string replacementText = isNegated ? $"!{ownerExpr}.IsValid" : $"{ownerExpr}.IsValid";
        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(binExpr);
        return document.WithSyntaxRoot(root.ReplaceNode(binExpr, replacement));
    }

    private static async Task<Document> RewriteSyncValidateToAsyncAsync(
        Document document,
        InvocationExpressionSyntax validateCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || validateCall.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return document;
        }

        MemberAccessExpressionSyntax newAccess = memberAccess.WithName(
            SyntaxFactory.IdentifierName("ValidateAsync").WithTriviaFrom(memberAccess.Name));
        InvocationExpressionSyntax asyncCall = validateCall.WithExpression(newAccess);
        string text = $"await {asyncCall.WithoutTrivia().ToString()}";
        if (validateCall.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or PostfixUnaryExpressionSyntax)
        {
            text = $"({text})";
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(text).WithTriviaFrom(validateCall);
        return document.WithSyntaxRoot(root.ReplaceNode(validateCall, replacement));
    }

    private static async Task<Document> AddCancellationTokenInitializerAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        string ctParamName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax ctAssign = SyntaxFactory.ParseExpression($"CancellationToken = {ctParamName}");
        BaseObjectCreationExpressionSyntax updated;
        if (creation.Initializer is not null)
        {
            InitializerExpressionSyntax updatedInit = creation.Initializer.WithExpressions(
                creation.Initializer.Expressions.Add(ctAssign.WithLeadingTrivia(SyntaxFactory.Space)));
            updated = creation.WithInitializer(updatedInit);
        }
        else
        {
            InitializerExpressionSyntax newInit = SyntaxFactory.InitializerExpression(
                SyntaxKind.ObjectInitializerExpression,
                SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.OpenBraceToken, SyntaxFactory.TriviaList(SyntaxFactory.Space)),
                SyntaxFactory.SingletonSeparatedList(ctAssign),
                SyntaxFactory.Token(SyntaxFactory.TriviaList(SyntaxFactory.Space), SyntaxKind.CloseBraceToken, SyntaxTriviaList.Empty))
                .WithLeadingTrivia(SyntaxFactory.Space);
            updated = creation.WithInitializer(newInit);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(creation, updated));
    }

    private static string ChooseUniqueFieldName(TypeDeclarationSyntax typeDecl, string baseName)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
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
}
