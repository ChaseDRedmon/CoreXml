using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Json;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlJsonCodeFixProvider))]
[Shared]
public sealed class XmlJsonCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UncachedXmlJsonTranscoder,
        DiagnosticIds.PreferXmlJsonFromContext,
        DiagnosticIds.UnsupportedXmlJsonMetadataModel,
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
            case DiagnosticIds.UncachedXmlJsonTranscoder:
                if (diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.CanHoistProperty, out string? hoistFlag)
                    && string.Equals(hoistFlag, "true", StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<ExpressionSyntax>() is { } expr
                    && expr.FirstAncestorOrSelf<TypeDeclarationSyntax>() is ClassDeclarationSyntax or StructDeclarationSyntax)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Hoist to 'private static readonly' field",
                            ct => HoistToStaticFieldAsync(context.Document, expr, ct),
                            equivalenceKey: "HoistXmlJsonTranscoder"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.PreferXmlJsonFromContext:
                if (diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                    && diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                    && !string.IsNullOrEmpty(ctxFull)
                    && !string.IsNullOrEmpty(ctxShort)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } fromOptionsCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            $"Use 'XmlJsonTranscoder.FromContext' with '{ctxShort}.Default'",
                            ct => RewriteFromOptionsToFromContextAsync(context.Document, fromOptionsCall, ctxFull!, ctxShort!, ct),
                            equivalenceKey: "PreferXmlJsonFromContext"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.UnsupportedXmlJsonMetadataModel:
                if (diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.ContextTypeFullNameProperty, out string? regCtx)
                    && diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.TargetTypeFullNameProperty, out string? regTargetFull)
                    && diagnostic.Properties.TryGetValue(XmlJsonAnalyzer.TargetTypeShortNameProperty, out string? regTargetShort))
                {
                    await CodeFixHelper.RegisterAddXmlSerializableFixAsync(
                        context,
                        diagnostic,
                        regCtx ?? string.Empty,
                        regTargetFull ?? string.Empty,
                        regTargetShort ?? string.Empty).ConfigureAwait(false);
                }
                break;
        }
    }

    private static async Task<Document> HoistToStaticFieldAsync(
        Document document,
        ExpressionSyntax targetExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return document;
        }

        TypeDeclarationSyntax? typeDecl = targetExpr.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        if (typeDecl is null)
        {
            return document;
        }

        ITypeSymbol? exprType = model.GetTypeInfo(targetExpr, cancellationToken).Type;
        if (exprType is null)
        {
            return document;
        }

        string typeShort = exprType.Name;
        string typeFull = exprType.ToDisplayString();
        string fieldTypeName = CodeFixHelper.IsNameInScope(model, typeDecl.OpenBraceToken.Span.End, typeShort, typeFull)
            ? typeShort
            : typeFull;

        string baseName = string.Equals(typeShort, "FhirDirectoryBridge", StringComparison.Ordinal)
            ? "s_fhirBridge"
            : "s_transcoder";
        string fieldName = ChooseUniqueFieldName(typeDecl, baseName);

        string indent = InferMemberIndent(typeDecl);
        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {fieldTypeName} {fieldName} = {targetExpr.WithoutTrivia().ToString()};\n")!;

        TypeDeclarationSyntax updatedType = typeDecl
            .ReplaceNode(targetExpr, SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(targetExpr));
        updatedType = updatedType.WithMembers(updatedType.Members.Insert(0, fieldDecl));

        return document.WithSyntaxRoot(root.ReplaceNode(typeDecl, updatedType));
    }

    private static async Task<Document> RewriteFromOptionsToFromContextAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string ctxFullName,
        string ctxShortName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null
            || model is null
            || invocation.Expression is not MemberAccessExpressionSyntax { Name: GenericNameSyntax genericName } memberAccess
            || invocation.ArgumentList.Arguments.Count < 1)
        {
            return document;
        }

        string ctxName = CodeFixHelper.IsNameInScope(model, invocation.SpanStart, ctxShortName, ctxFullName)
            ? ctxShortName
            : ctxFullName;

        GenericNameSyntax newName = genericName.WithIdentifier(SyntaxFactory.Identifier("FromContext"));
        MemberAccessExpressionSyntax newAccess = memberAccess.WithName(newName);

        SeparatedSyntaxList<ArgumentSyntax> origArgs = invocation.ArgumentList.Arguments;
        int targetIndex = -1;
        for (int i = 0; i < origArgs.Count; i++)
        {
            if (origArgs[i].NameColon is { Name.Identifier.ValueText: "serializerOptions" })
            {
                targetIndex = i;
                break;
            }
        }

        if (targetIndex < 0 && origArgs[0].NameColon is null)
        {
            targetIndex = 0;
        }

        if (targetIndex < 0)
        {
            return document;
        }

        bool keepNamed = origArgs[targetIndex].NameColon is not null;
        ArgumentSyntax ctxArg = keepNamed
            ? SyntaxFactory.Argument(
                SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("context")),
                refKindKeyword: default,
                SyntaxFactory.ParseExpression($"{ctxName}.Default")).NormalizeWhitespace()
            : SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"{ctxName}.Default"));

        SeparatedSyntaxList<ArgumentSyntax> newArgs = origArgs.Replace(origArgs[targetIndex], ctxArg);

        InvocationExpressionSyntax updated = invocation
            .WithExpression(newAccess)
            .WithArgumentList(invocation.ArgumentList.WithArguments(newArgs).NormalizeWhitespace());

        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updated));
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
