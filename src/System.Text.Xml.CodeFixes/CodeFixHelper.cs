using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes;

internal static class CodeFixHelper
{
    public static CompilationUnitSyntax EnsureUsingDirective(CompilationUnitSyntax root, string namespaceName)
    {
        foreach (UsingDirectiveSyntax existing in root.Usings)
        {
            if (existing.Alias is null
                && existing.StaticKeyword.IsKind(SyntaxKind.None)
                && string.Equals(existing.Name?.ToString(), namespaceName, StringComparison.Ordinal))
            {
                return root;
            }
        }

        UsingDirectiveSyntax directive = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(namespaceName))
            .NormalizeWhitespace()
            .WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed);
        return root.AddUsings(directive);
    }

    public static async Task<Document> AddUsingModifierAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        bool isAsync,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        SyntaxTriviaList leading = localDecl.GetLeadingTrivia();
        LocalDeclarationStatementSyntax updated;
        if (isAsync)
        {
            if (!localDecl.AwaitKeyword.IsKind(SyntaxKind.None))
            {
                return document;
            }

            SyntaxToken awaitToken = SyntaxFactory.Token(leading, SyntaxKind.AwaitKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
            SyntaxToken usingToken = SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.UsingKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
            updated = localDecl
                .WithoutLeadingTrivia()
                .WithAwaitKeyword(awaitToken)
                .WithUsingKeyword(usingToken);
        }
        else
        {
            if (!localDecl.UsingKeyword.IsKind(SyntaxKind.None))
            {
                return document;
            }

            SyntaxToken usingToken = SyntaxFactory.Token(leading, SyntaxKind.UsingKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
            updated = localDecl
                .WithoutLeadingTrivia()
                .WithUsingKeyword(usingToken);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(localDecl, updated));
    }

    public static async Task RegisterAddXmlSerializableFixAsync(
        CodeFixContext context,
        Diagnostic diagnostic,
        string contextMetadataName,
        string targetFullName,
        string targetShortName)
    {
        if (string.IsNullOrEmpty(contextMetadataName) || string.IsNullOrEmpty(targetFullName))
        {
            return;
        }

        // Search the current project (starting with current document) for the context class declaration
        Document? targetDoc = null;
        ClassDeclarationSyntax? contextClass = null;
        SemanticModel? targetModel = null;

        IEnumerable<Document> candidates = [context.Document, .. context.Document.Project.Documents.Where(d => d.Id != context.Document.Id)];
        foreach (Document doc in candidates)
        {
            SyntaxNode? docRoot = await doc.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
            if (docRoot is null)
            {
                continue;
            }

            SemanticModel? model = await doc.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            if (model is null)
            {
                continue;
            }

            foreach (ClassDeclarationSyntax decl in docRoot.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl, context.CancellationToken) is INamedTypeSymbol sym
                    && string.Equals(sym.ToDisplayString(), contextMetadataName, StringComparison.Ordinal))
                {
                    targetDoc = doc;
                    contextClass = decl;
                    targetModel = model;
                    break;
                }
            }

            if (contextClass is not null)
            {
                break;
            }
        }

        if (targetDoc is null || contextClass is null || targetModel is null)
        {
            return;
        }

        string typeArgName = targetFullName;
        if (!string.IsNullOrEmpty(targetShortName))
        {
            ImmutableArray<ISymbol> lookups = targetModel.LookupNamespacesAndTypes(contextClass.SpanStart, name: targetShortName);
            if (lookups.Length == 1 && string.Equals(lookups[0].ToDisplayString(), targetFullName, StringComparison.Ordinal))
            {
                typeArgName = targetShortName;
            }
        }

        Document resolvedDoc = targetDoc;
        ClassDeclarationSyntax resolvedClass = contextClass;
        context.RegisterCodeFix(
            CodeAction.Create(
                $"Add [XmlSerializable(typeof({typeArgName}))] to '{resolvedClass.Identifier.ValueText}'",
                ct => AddXmlSerializableAttributeAsync(resolvedDoc, resolvedClass, typeArgName, ct),
                equivalenceKey: $"AddXmlSerializable_{contextMetadataName}_{targetFullName}"),
            diagnostic);
    }

    private static async Task<Solution> AddXmlSerializableAttributeAsync(
        Document document,
        ClassDeclarationSyntax contextClass,
        string targetTypeName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu)
        {
            return document.Project.Solution;
        }

        SyntaxTriviaList leading = contextClass.AttributeLists.Count > 0
            ? contextClass.AttributeLists[0].GetLeadingTrivia()
            : contextClass.GetLeadingTrivia();

        string indent = string.Empty;
        foreach (SyntaxTrivia t in leading)
        {
            if (t.IsKind(SyntaxKind.WhitespaceTrivia))
            {
                indent = t.ToFullString();
            }
        }

        AttributeSyntax newAttr = SyntaxFactory.Attribute(
            SyntaxFactory.IdentifierName("XmlSerializable"),
            SyntaxFactory.AttributeArgumentList(
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.AttributeArgument(
                        SyntaxFactory.TypeOfExpression(SyntaxFactory.ParseTypeName(targetTypeName))))))
            .NormalizeWhitespace();

        AttributeListSyntax attrList = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(newAttr))
            .WithLeadingTrivia(SyntaxFactory.Whitespace(indent))
            .WithTrailingTrivia(SyntaxFactory.LineFeed);

        ClassDeclarationSyntax updatedClass = contextClass.AddAttributeLists(attrList);
        CompilationUnitSyntax updatedRoot = cu.ReplaceNode(contextClass, updatedClass);
        updatedRoot = EnsureUsingDirective(updatedRoot, "System.Text.Xml.Serialization");
        return document.WithSyntaxRoot(updatedRoot).Project.Solution;
    }

    public static bool IsNameInScope(SemanticModel semanticModel, int position, string simpleName, string expectedFullName)
    {
        ImmutableArray<ISymbol> lookups = semanticModel.LookupNamespacesAndTypes(position, name: simpleName);
        return lookups.Length == 1 && string.Equals(lookups[0].ToDisplayString(), expectedFullName, StringComparison.Ordinal);
    }
}
