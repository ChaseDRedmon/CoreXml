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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XPath2AndRelaxNgCodeFixProvider))]
[Shared]
public sealed class XPath2AndRelaxNgCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UncachedXPath2Compilation,
        DiagnosticIds.PreferTypedXPath2Evaluation,
        DiagnosticIds.InvalidRelaxNgOrNvdlResultCheck,
        DiagnosticIds.UncachedRelaxNgOrNvdlOrSyncValidation,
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
        if (!diagnostic.Properties.TryGetValue(XPath2AndRelaxNgAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        switch (fixKind)
        {
            case XPath2AndRelaxNgAnalyzer.FixKindHoistCompiled:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } compileCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Hoist to 'private static readonly' field",
                            ct => HoistCompiledAssetAsync(context.Document, compileCall, ct),
                            equivalenceKey: "HoistCompiledXPath2OrRelaxNgAsset"),
                        diagnostic);
                }
                break;

            case XPath2AndRelaxNgAnalyzer.FixKindHoistXPath2Extension:
                if (diagnostic.Properties.TryGetValue(XPath2AndRelaxNgAnalyzer.TargetMethodProperty, out string? extTarget)
                    && !string.IsNullOrEmpty(extTarget)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } extCall)
                {
                    bool hasNamespacesArg = diagnostic.Properties.TryGetValue(XPath2AndRelaxNgAnalyzer.HasNamespacesArgProperty, out string? hasNs)
                        && string.Equals(hasNs, "true", StringComparison.Ordinal);
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Hoist compiled 'XmlXPath2Expression' to 'private static readonly' field",
                            ct => HoistXPath2ExtensionCallAsync(context.Document, extCall, extTarget!, hasNamespacesArg, ct),
                            equivalenceKey: "HoistCompiledXPath2Extension"),
                        diagnostic);
                }
                break;

            case XPath2AndRelaxNgAnalyzer.FixKindTypedEvaluate:
                if (diagnostic.Properties.TryGetValue(XPath2AndRelaxNgAnalyzer.TargetMethodProperty, out string? targetMethod)
                    && !string.IsNullOrEmpty(targetMethod)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } outerCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{targetMethod}'",
                            ct => RewriteEvaluateAsTypedAsync(context.Document, outerCall, targetMethod!, ct),
                            equivalenceKey: "PreferTypedXPath2Evaluate"),
                        diagnostic);
                }
                break;

            case XPath2AndRelaxNgAnalyzer.FixKindUseIsValid:
                if (node.FirstAncestorOrSelf<BinaryExpressionSyntax>() is { } binExpr)
                {
                    bool isNegated = diagnostic.Properties.TryGetValue(XPath2AndRelaxNgAnalyzer.TargetMethodProperty, out string? polarity)
                        && string.Equals(polarity, "Negated", StringComparison.Ordinal);
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            isNegated ? "Use '!IsValid'" : "Use 'IsValid'",
                            ct => RewriteCountCheckToIsValidAsync(context.Document, binExpr, isNegated, ct),
                            equivalenceKey: "UseRelaxNgOrNvdlIsValid"),
                        diagnostic);
                }
                break;

            case XPath2AndRelaxNgAnalyzer.FixKindPassUtf8Bytes:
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
                            equivalenceKey: "PassUtf8BytesToRelaxNgOrNvdl"),
                        diagnostic);
                }
                break;

            case XPath2AndRelaxNgAnalyzer.FixKindValidateAsync:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } syncValidateCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Use 'await ValidateAsync'",
                            ct => RewriteSyncValidateToAsyncAsync(context.Document, syncValidateCall, ct),
                            equivalenceKey: "PreferRelaxNgOrNvdlValidateAsync"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> ReplaceExpressionAsync(
        Document document,
        SyntaxNode target,
        string replacementText,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(target);
        return document.WithSyntaxRoot(root.ReplaceNode(target, replacement));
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
            "XmlXPath2Expression" => "s_xpath2",
            "RelaxNgSchema" => "s_relaxNg",
            "NvdlSchema" => "s_nvdl",
            _ => "s_compiled",
        };

        string fieldName = ChooseUniqueFieldName(typeDecl, baseName);
        string indent = InferMemberIndent(typeDecl);

        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {fieldTypeName} {fieldName} = {compileCall.WithoutTrivia().ToString()};\n")!;

        TypeDeclarationSyntax updatedType = typeDecl
            .ReplaceNode(compileCall, SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(compileCall));
        updatedType = InsertStaticField(updatedType, fieldDecl);

        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, updatedType));
    }

    private static async Task<Document> HoistXPath2ExtensionCallAsync(
        Document document,
        InvocationExpressionSyntax extCall,
        string targetMethod,
        bool hasNamespacesArg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null || extCall.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return document;
        }

        TypeDeclarationSyntax? typeDecl = extCall.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        if (typeDecl is null || extCall.ArgumentList.Arguments.Count < 1)
        {
            return document;
        }

        const string shortName = "XmlXPath2Expression";
        const string fullName = "System.Text.Xml.XPath2.XmlXPath2Expression";
        string fieldTypeName = CodeFixHelper.IsNameInScope(model, typeDecl.OpenBraceToken.Span.End, shortName, fullName)
            ? shortName
            : fullName;

        string exprArgText = extCall.ArgumentList.Arguments[0].Expression.WithoutTrivia().ToString();
        string compileArgs = hasNamespacesArg && extCall.ArgumentList.Arguments.Count >= 2
            ? $"{exprArgText}, {extCall.ArgumentList.Arguments[1].Expression.WithoutTrivia().ToString()}"
            : exprArgText;

        string fieldName = ChooseUniqueFieldName(typeDecl, "s_xpath2");
        string indent = InferMemberIndent(typeDecl);
        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {fieldTypeName} {fieldName} = {fieldTypeName}.Compile({compileArgs});\n")!;

        string receiverText = memberAccess.Expression.WithoutTrivia().ToString();
        string replacementText = targetMethod switch
        {
            "Evaluate" => $"{fieldName}.Evaluate({receiverText})",
            "EvaluateNodes" => $"{fieldName}.EvaluateNodes({receiverText})",
            "EvaluateAsNodes" => $"{fieldName}.Evaluate({receiverText}).AsNodes()",
            _ => $"{fieldName}.Evaluate({receiverText})",
        };

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(extCall);
        TypeDeclarationSyntax updatedType = typeDecl.ReplaceNode(extCall, replacement);
        updatedType = InsertStaticField(updatedType, fieldDecl);

        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, updatedType));
    }

    private static async Task<Document> RewriteEvaluateAsTypedAsync(
        Document document,
        InvocationExpressionSyntax outerCall,
        string targetMethod,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null
            || outerCall.Expression is not MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax evalCall }
            || evalCall.Expression is not MemberAccessExpressionSyntax evalAccess)
        {
            return document;
        }

        MemberAccessExpressionSyntax newAccess = evalAccess.WithName(
            SyntaxFactory.IdentifierName(targetMethod).WithTriviaFrom(evalAccess.Name));
        InvocationExpressionSyntax replacement = evalCall.WithExpression(newAccess).WithTriviaFrom(outerCall);
        return document.WithSyntaxRoot(root.ReplaceNode(outerCall, replacement));
    }

    private static async Task<Document> RewriteCountCheckToIsValidAsync(
        Document document,
        BinaryExpressionSyntax binExpr,
        bool isNegated,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        MemberAccessExpressionSyntax? countAccess = UnwrapDiagnosticsCountAccess(binExpr.Left)
            ?? UnwrapDiagnosticsCountAccess(binExpr.Right);
        if (countAccess?.Expression is not MemberAccessExpressionSyntax collAccess)
        {
            return document;
        }

        string ownerExpr = collAccess.Expression.ToString();
        string replacementText = isNegated ? $"!{ownerExpr}.IsValid" : $"{ownerExpr}.IsValid";
        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(replacementText).WithTriviaFrom(binExpr);
        return document.WithSyntaxRoot(root.ReplaceNode(binExpr, replacement));
    }

    private static MemberAccessExpressionSyntax? UnwrapDiagnosticsCountAccess(ExpressionSyntax expr)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
        {
            expr = paren.Expression;
        }

        return expr is MemberAccessExpressionSyntax
        {
            Name.Identifier.ValueText: "Count",
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Diagnostics" }
        } countAccess
            ? countAccess
            : null;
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

    private static TypeDeclarationSyntax InsertStaticField(TypeDeclarationSyntax typeDecl, FieldDeclarationSyntax fieldDecl)
    {
        int insertIndex = 0;
        for (int i = 0; i < typeDecl.Members.Count; i++)
        {
            MemberDeclarationSyntax member = typeDecl.Members[i];
            if (member is FieldDeclarationSyntax or PropertyDeclarationSyntax
                && member.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                insertIndex = i + 1;
            }
        }

        return typeDecl.WithMembers(typeDecl.Members.Insert(insertIndex, fieldDecl));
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
