using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Cryptography;

/// <summary>Provides deterministic Roslyn code fixes for <c>STX9001</c>, <c>STX9002</c>, <c>STX9003</c>, <c>STX9005</c>, and <c>STX9007</c>.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlCryptoLifecycleCodeFixProvider))]
[Shared]
public sealed class XmlCryptoLifecycleCodeFixProvider : CodeFixProvider
{
    private const string LegacyNamespace = "System.Text.Xml.Cryptography.Legacy";
    private const string LegacyProfilesMetadataName = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles";

    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.DeprecatedXmlSecurityProfile,
        DiagnosticIds.ClassicalKeyBelowStrictFloor,
        DiagnosticIds.DeprecatedXmlCryptoAlgorithm,
        DiagnosticIds.PreferPssOrEcdsaOverRsaPkcs1,
        DiagnosticIds.DeprecatedLegacyCryptoApi,
    ];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        Diagnostic diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue(XmlCryptoLifecycleAnalyzer.FixKindProperty, out string? fixKind) ||
            !diagnostic.Properties.TryGetValue(XmlCryptoLifecycleAnalyzer.ReplacementNameProperty, out string? replacement) ||
            string.IsNullOrWhiteSpace(replacement))
        {
            return;
        }

        SyntaxNode node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);

        if (string.Equals(fixKind, XmlCryptoLifecycleAnalyzer.FixKindReplaceMember, StringComparison.Ordinal) &&
            node is IdentifierNameSyntax idName)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Replace with '{replacement}'",
                    ct => ReplaceIdentifierAsync(context.Document, root, idName, replacement!, ct),
                    equivalenceKey: $"STX9_Replace_{diagnostic.Id}_{replacement}"),
                diagnostic);

            if (string.Equals(diagnostic.Id, DiagnosticIds.DeprecatedXmlSecurityProfile, StringComparison.Ordinal) &&
                diagnostic.Properties.TryGetValue(XmlCryptoLifecycleAnalyzer.LegacyMirrorProperty, out string? legacyMirror) &&
                !string.IsNullOrWhiteSpace(legacyMirror) &&
                idName.Parent is MemberAccessExpressionSyntax memberAccess &&
                ReferenceEquals(memberAccess.Name, idName))
            {
                SemanticModel? semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
                if (semanticModel?.Compilation.GetTypeByMetadataName(LegacyProfilesMetadataName) is not null)
                {
                    int lastDot = legacyMirror!.LastIndexOf('.');
                    string mirrorShortName = lastDot >= 0 ? legacyMirror.Substring(lastDot + 1) : legacyMirror;
                    if (!string.IsNullOrWhiteSpace(mirrorShortName))
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Migrate to Legacy mirror '{mirrorShortName}' (partner-locked interop)",
                                ct => ReplaceWithLegacyMirrorAsync(context.Document, root, memberAccess, mirrorShortName, ct),
                                equivalenceKey: $"STX9_LegacyMirror_{mirrorShortName}"),
                            diagnostic);
                    }
                }
            }
        }
        else if (string.Equals(fixKind, XmlCryptoLifecycleAnalyzer.FixKindRaiseRsaLiteral, StringComparison.Ordinal) &&
            node is ExpressionSyntax expr)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Raise RSA key size to {replacement} bits",
                    ct => ReplaceWithNumericLiteralAsync(context.Document, root, expr, int.Parse(replacement!, CultureInfo.InvariantCulture), ct),
                    equivalenceKey: $"STX9_RaiseRsa_{replacement}"),
                diagnostic);
        }
    }

    private static Task<Document> ReplaceIdentifierAsync(
        Document document,
        SyntaxNode root,
        IdentifierNameSyntax target,
        string replacementName,
        CancellationToken cancellationToken)
    {
        IdentifierNameSyntax updated = SyntaxFactory.IdentifierName(replacementName).WithTriviaFrom(target);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(target, updated)));
    }

    private static Task<Document> ReplaceWithLegacyMirrorAsync(
        Document document,
        SyntaxNode root,
        MemberAccessExpressionSyntax target,
        string mirrorShortName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MemberAccessExpressionSyntax replacement = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.IdentifierName("XmlLegacyProfiles"),
            SyntaxFactory.IdentifierName(mirrorShortName))
            .WithTriviaFrom(target);

        SyntaxNode updatedRoot = root.ReplaceNode(target, replacement);
        if (updatedRoot is CompilationUnitSyntax cu)
        {
            updatedRoot = CodeFixHelper.EnsureUsingDirective(cu, LegacyNamespace);
        }

        return Task.FromResult(document.WithSyntaxRoot(updatedRoot));
    }

    private static Task<Document> ReplaceWithNumericLiteralAsync(
        Document document,
        SyntaxNode root,
        ExpressionSyntax target,
        int value,
        CancellationToken cancellationToken)
    {
        LiteralExpressionSyntax literal = SyntaxFactory.LiteralExpression(
            SyntaxKind.NumericLiteralExpression,
            SyntaxFactory.Literal(value)).WithTriviaFrom(target);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(target, literal)));
    }
}
