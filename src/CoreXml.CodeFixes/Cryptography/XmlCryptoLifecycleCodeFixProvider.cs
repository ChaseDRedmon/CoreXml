using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using CoreXml.Analyzers;
using CoreXml.Analyzers.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CoreXml.CodeFixes.Cryptography;

/// <summary>Provides deterministic Roslyn code fixes for <c>CXML9001</c>, <c>CXML9002</c>, <c>CXML9003</c>, <c>CXML9005</c>, and <c>CXML9007</c>.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XmlCryptoLifecycleCodeFixProvider))]
[Shared]
public sealed class XmlCryptoLifecycleCodeFixProvider : CodeFixProvider
{
    private const string LegacyNamespace = "CoreXml.Cryptography.Legacy";
    private const string LegacyProfilesMetadataName = "CoreXml.Cryptography.Legacy.XmlLegacyProfiles";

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
                INamedTypeSymbol? legacyProfilesType = semanticModel?.Compilation.GetTypeByMetadataName(LegacyProfilesMetadataName);
                const string prefix = LegacyProfilesMetadataName + ".";
                if (legacyProfilesType is not null &&
                    legacyMirror!.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string mirrorShortName = legacyMirror.Substring(prefix.Length);
                    bool isInvocation = memberAccess.Parent is InvocationExpressionSyntax inv &&
                        ReferenceEquals(inv.Expression, memberAccess);
                    if (SyntaxFacts.IsValidIdentifier(mirrorShortName) &&
                        (isInvocation
                            ? IsCallableMember(legacyProfilesType, mirrorShortName)
                            : IsAccessibleStaticValueMember(legacyProfilesType, mirrorShortName)))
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
        else if (string.Equals(fixKind, XmlCryptoLifecycleAnalyzer.FixKindAddProfileInitializer, StringComparison.Ordinal) &&
            diagnostic.Properties.TryGetValue(XmlCryptoLifecycleAnalyzer.ProfilePropertyNameProperty, out string? propName) &&
            !string.IsNullOrWhiteSpace(propName) &&
            node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { } creation)
        {
            diagnostic.Properties.TryGetValue(XmlCryptoLifecycleAnalyzer.RequiredNamespaceProperty, out string? requiredNs);
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Set '{propName} = {replacement}'",
                    ct => SetProfileInitializerAsync(context.Document, root, creation, propName!, replacement!, requiredNs, ct),
                    equivalenceKey: $"STX9_SetProfile_{propName}_{replacement}"),
                diagnostic);
        }
    }

    private static Task<Document> SetProfileInitializerAsync(
        Document document,
        SyntaxNode root,
        BaseObjectCreationExpressionSyntax creation,
        string propertyName,
        string replacementExpr,
        string? requiredNamespace,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExpressionSyntax parsedValue = SyntaxFactory.ParseExpression(replacementExpr);
        BaseObjectCreationExpressionSyntax updatedCreation;

        if (creation.Initializer is { } initializer && initializer.IsKind(SyntaxKind.ObjectInitializerExpression))
        {
            AssignmentExpressionSyntax? existingAssign = null;
            foreach (ExpressionSyntax expr in initializer.Expressions)
            {
                if (expr is AssignmentExpressionSyntax { Left: IdentifierNameSyntax leftId } assign &&
                    string.Equals(leftId.Identifier.ValueText, propertyName, StringComparison.Ordinal))
                {
                    existingAssign = assign;
                    break;
                }
            }

            if (existingAssign is not null)
            {
                AssignmentExpressionSyntax replacedAssign = existingAssign.WithRight(parsedValue.WithTriviaFrom(existingAssign.Right));
                InitializerExpressionSyntax updatedInit = initializer.WithExpressions(initializer.Expressions.Replace(existingAssign, replacedAssign));
                updatedCreation = creation.WithInitializer(updatedInit);
            }
            else
            {
                AssignmentExpressionSyntax newAssign = SyntaxFactory.AssignmentExpression(
                    SyntaxKind.SimpleAssignmentExpression,
                    SyntaxFactory.IdentifierName(propertyName),
                    parsedValue).NormalizeWhitespace();
                InitializerExpressionSyntax updatedInit = initializer.AddExpressions(newAssign);
                updatedCreation = creation.WithInitializer(updatedInit);
            }
        }
        else
        {
            AssignmentExpressionSyntax newAssign = SyntaxFactory.AssignmentExpression(
                SyntaxKind.SimpleAssignmentExpression,
                SyntaxFactory.IdentifierName(propertyName).WithTrailingTrivia(SyntaxFactory.Space),
                SyntaxFactory.Token(SyntaxKind.EqualsToken).WithTrailingTrivia(SyntaxFactory.Space),
                parsedValue.WithoutLeadingTrivia());
            InitializerExpressionSyntax newInit = SyntaxFactory.InitializerExpression(
                SyntaxKind.ObjectInitializerExpression,
                SyntaxFactory.Token(SyntaxKind.OpenBraceToken).WithTrailingTrivia(SyntaxFactory.Space),
                SyntaxFactory.SingletonSeparatedList<ExpressionSyntax>(newAssign),
                SyntaxFactory.Token(SyntaxKind.CloseBraceToken).WithLeadingTrivia(SyntaxFactory.Space));
            BaseObjectCreationExpressionSyntax baseCreation = creation;
            if (creation is ObjectCreationExpressionSyntax oc && oc.ArgumentList is { Arguments.Count: 0 })
            {
                baseCreation = oc.WithArgumentList(null).WithType(oc.Type.WithTrailingTrivia(SyntaxTriviaList.Empty));
            }
            else if (creation.ArgumentList is null)
            {
                baseCreation = creation.WithTrailingTrivia(SyntaxTriviaList.Empty);
            }
            updatedCreation = baseCreation.WithInitializer(newInit.WithLeadingTrivia(SyntaxFactory.Space));
        }

        SyntaxNode updatedRoot = root.ReplaceNode(creation, updatedCreation);
        if (!string.IsNullOrWhiteSpace(requiredNamespace) && updatedRoot is CompilationUnitSyntax cu)
        {
            updatedRoot = CodeFixHelper.EnsureUsingDirective(cu, requiredNamespace!);
        }

        return Task.FromResult(document.WithSyntaxRoot(updatedRoot));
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

    private static bool IsCallableMember(INamedTypeSymbol type, string memberName)
    {
        foreach (ISymbol member in type.GetMembers(memberName))
        {
            if (!member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (member is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary)
                return true;
            if (member is IPropertySymbol prop && prop.GetMethod?.DeclaredAccessibility == Accessibility.Public && prop.Type.TypeKind == TypeKind.Delegate)
                return true;
            if (member is IFieldSymbol field && field.Type.TypeKind == TypeKind.Delegate)
                return true;
        }

        return false;
    }

    private static bool IsAccessibleStaticValueMember(INamedTypeSymbol type, string memberName)
    {
        foreach (ISymbol member in type.GetMembers(memberName))
        {
            if (!member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (member is IPropertySymbol prop && prop.GetMethod?.DeclaredAccessibility == Accessibility.Public)
                return true;
            if (member is IFieldSymbol)
                return true;
        }

        return false;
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
