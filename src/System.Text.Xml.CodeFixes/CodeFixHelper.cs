using Microsoft.CodeAnalysis;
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
}
