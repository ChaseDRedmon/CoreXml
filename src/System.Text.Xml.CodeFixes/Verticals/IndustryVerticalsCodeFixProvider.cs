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

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        Diagnostic diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        switch (fixKind)
        {
            case IndustryVerticalsAnalyzer.FixKindReplaceCountWithPassMember:
                if (diagnostic.Properties.TryGetValue(IndustryVerticalsAnalyzer.MemberNameProperty, out string? memberName)
                    && !string.IsNullOrEmpty(memberName)
                    && node.FirstAncestorOrSelf<BinaryExpressionSyntax>() is { } binExpr)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use '{memberName}'",
                            ct => RewriteCountCheckToPassMemberAsync(context.Document, binExpr, memberName!, ct),
                            equivalenceKey: $"VerticalUsePassMember_{memberName}"),
                        diagnostic);
                }
                break;

            case IndustryVerticalsAnalyzer.FixKindUnwrapUtf8GetString:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } getStrCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Pass UTF-8 bytes directly",
                            ct => ReplaceNodeTextAsync(
                                context.Document,
                                getStrCall,
                                getStrCall.ArgumentList.Arguments[0].Expression.ToString(),
                                ct),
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
                            equivalenceKey: "VerticalHoistCompiledAsset"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> ReplaceNodeAsync(
        Document document,
        SyntaxNode target,
        SyntaxNode replacement,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        return root is null ? document : document.WithSyntaxRoot(root.ReplaceNode(target, replacement));
    }

    private static async Task<Document> ReplaceNodeTextAsync(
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

    private static async Task<Document> RewriteCountCheckToPassMemberAsync(
        Document document,
        BinaryExpressionSyntax binExpr,
        string memberName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        MemberAccessExpressionSyntax? countAccess;
        bool countOnLeft;
        if (binExpr.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Count" } leftCount)
        {
            countAccess = leftCount;
            countOnLeft = true;
        }
        else if (binExpr.Right is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Count" } rightCount)
        {
            countAccess = rightCount;
            countOnLeft = false;
        }
        else
        {
            return document;
        }

        if (countAccess.Expression is not MemberAccessExpressionSyntax collAccess)
        {
            return document;
        }

        bool isNegated = binExpr.Kind() switch
        {
            SyntaxKind.EqualsExpression => false,
            SyntaxKind.NotEqualsExpression => true,
            SyntaxKind.GreaterThanExpression when countOnLeft => true,
            SyntaxKind.LessThanExpression when !countOnLeft => true,
            SyntaxKind.LessThanOrEqualExpression when countOnLeft => false,
            SyntaxKind.GreaterThanOrEqualExpression when !countOnLeft => false,
            _ => false,
        };

        string ownerExpr = collAccess.Expression.ToString();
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
            "FpmlRulePack" => "s_rulePack",
            "CvaCompiledDocument" => "s_cva",
            "CodeListTable" => "s_codeList",
            "XmlCompiledSchema" => "s_schema",
            "NiemIepdPackage" => "s_iepd",
            "XbrlDts" => "s_dts",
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
