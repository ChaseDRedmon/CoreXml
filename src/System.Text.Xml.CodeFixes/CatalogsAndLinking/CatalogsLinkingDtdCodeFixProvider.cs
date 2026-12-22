using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.CatalogsAndLinking;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.CatalogsAndLinking;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CatalogsLinkingDtdCodeFixProvider))]
[Shared]
public sealed class CatalogsLinkingDtdCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.CatalogLinkingDtdPerformance,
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
        if (!diagnostic.Properties.TryGetValue(CatalogsLinkingDtdAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        switch (fixKind)
        {
            case CatalogsLinkingDtdAnalyzer.FixKindHoistCatalog:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } loadCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Hoist to 'private static readonly' field",
                            ct => HoistCatalogAsync(context.Document, loadCall, ct),
                            equivalenceKey: "HoistXmlCatalog"),
                        diagnostic);
                }
                break;

            case CatalogsLinkingDtdAnalyzer.FixKindUnwrapXmlDocumentParse:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: >= 1 } xlinkCall
                    && xlinkCall.ArgumentList.Arguments[0].Expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: >= 1 })
                {
                    bool appendSpan = diagnostic.Properties.TryGetValue(CatalogsLinkingDtdAnalyzer.AppendSpanProperty, out string? appendFlag)
                        && string.Equals(appendFlag, "true", StringComparison.Ordinal);
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Parse XLinkGraph directly from UTF-8 bytes",
                            ct => UnwrapXmlDocumentParseAsync(context.Document, xlinkCall, appendSpan, ct),
                            equivalenceKey: "UnwrapXLinkXmlDocumentParse"),
                        diagnostic);
                }
                break;

            case CatalogsLinkingDtdAnalyzer.FixKindPassUtf8Bytes:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } getStrCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Pass UTF-8 bytes directly",
                            ct => PassUtf8BytesDirectlyAsync(context.Document, getStrCall, ct),
                            equivalenceKey: "PassUtf8BytesDirectly"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> HoistCatalogAsync(
        Document document,
        InvocationExpressionSyntax loadCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return document;
        }

        TypeDeclarationSyntax? typeDecl = loadCall.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        ITypeSymbol? exprType = model.GetTypeInfo(loadCall, cancellationToken).Type;
        if (typeDecl is null || exprType is null)
        {
            return document;
        }

        string shortName = exprType.Name;
        string fullName = exprType.ToDisplayString();
        string fieldTypeName = CodeFixHelper.IsNameInScope(model, typeDecl.OpenBraceToken.Span.End, shortName, fullName)
            ? shortName
            : fullName;

        string fieldName = ChooseUniqueFieldName(typeDecl, "s_catalog");
        string indent = InferMemberIndent(typeDecl);

        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {fieldTypeName} {fieldName} = {loadCall.WithoutTrivia().ToString()};\n")!;

        TypeDeclarationSyntax updatedType = typeDecl
            .ReplaceNode(loadCall, SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(loadCall));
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

    private static async Task<Document> UnwrapXmlDocumentParseAsync(
        Document document,
        InvocationExpressionSyntax xlinkCall,
        bool appendSpan,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null
            || xlinkCall.ArgumentList.Arguments.Count < 1
            || xlinkCall.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax docParseCall
            || docParseCall.ArgumentList.Arguments.Count < 1)
        {
            return document;
        }

        ExpressionSyntax bytesExpr = docParseCall.ArgumentList.Arguments[0].Expression.WithoutTrivia();
        ExpressionSyntax replacement;
        if (appendSpan)
        {
            string exprText = bytesExpr is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
                ? $"{bytesExpr.ToString()}.Span"
                : $"({bytesExpr.ToString()}).Span";
            replacement = SyntaxFactory.ParseExpression(exprText).WithTriviaFrom(docParseCall);
        }
        else
        {
            replacement = bytesExpr.WithTriviaFrom(docParseCall);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(docParseCall, replacement));
    }

    private static async Task<Document> PassUtf8BytesDirectlyAsync(
        Document document,
        InvocationExpressionSyntax getStringCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || getStringCall.Parent is not ArgumentSyntax outerArg)
        {
            return document;
        }

        ExpressionSyntax bytesExpr = getStringCall.ArgumentList.Arguments[0].Expression.WithoutTrivia().WithTriviaFrom(getStringCall);
        if (outerArg.NameColon is { Name.Identifier.ValueText: "xml" })
        {
            ArgumentSyntax updatedArg = outerArg
                .WithNameColon(outerArg.NameColon.WithName(SyntaxFactory.IdentifierName("utf8Xml").WithTriviaFrom(outerArg.NameColon.Name)))
                .WithExpression(bytesExpr);
            return document.WithSyntaxRoot(root.ReplaceNode(outerArg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(getStringCall, bytesExpr));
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
            string candidate = baseName + i.ToString(CultureInfo.InvariantCulture);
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
