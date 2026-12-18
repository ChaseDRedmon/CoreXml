using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.SourceGeneration;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SourceGenerationCodeFixProvider))]
[Shared]
public sealed class SourceGenerationCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.InvalidSerializerContext,
        DiagnosticIds.InvalidGeneratedMetadataMember,
        DiagnosticIds.InvalidGenerationMode,
        DiagnosticIds.InvalidGeneratedRuntimeSetting,
        DiagnosticIds.RedundantClosedHierarchyInference,
        DiagnosticIds.UnregisteredContextType,
        DiagnosticIds.MetadataModeDisablesFastHandlers,
        DiagnosticIds.PreserveObjectReferencesRequiresDataContract,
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
            case DiagnosticIds.InvalidSerializerContext:
                RegisterStxg001Fix(context, diagnostic, node);
                break;

            case DiagnosticIds.InvalidGeneratedMetadataMember:
                RegisterStxg003Fix(context, diagnostic, node);
                break;

            case DiagnosticIds.InvalidGenerationMode:
                RegisterStxg004Fix(context, diagnostic, node);
                break;

            case DiagnosticIds.InvalidGeneratedRuntimeSetting:
                await RegisterStxg005FixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.RedundantClosedHierarchyInference:
                RegisterStxg008Fix(context, diagnostic, root, node);
                break;

            case DiagnosticIds.UnregisteredContextType:
                await RegisterAddXmlSerializableFixAsync(context, diagnostic, root).ConfigureAwait(false);
                break;

            case DiagnosticIds.MetadataModeDisablesFastHandlers:
                RegisterSwitchGenerationModeToDefaultFix(context, diagnostic, node);
                break;

            case DiagnosticIds.PreserveObjectReferencesRequiresDataContract:
                RegisterAddOrUpdateUseDataContractFix(context, diagnostic, node);
                break;
        }
    }

    private static void RegisterStxg001Fix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        ClassDeclarationSyntax? classDecl = node.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (classDecl is null)
        {
            return;
        }

        bool needsPublic = !classDecl.Modifiers.Any(SyntaxKind.PublicKeyword);
        bool needsPartial = !classDecl.Modifiers.Any(SyntaxKind.PartialKeyword);
        bool hasAbstract = classDecl.Modifiers.Any(SyntaxKind.AbstractKeyword);
        bool hasFile = classDecl.Modifiers.Any(SyntaxKind.FileKeyword);

        if (!needsPublic && !needsPartial && !hasAbstract && !hasFile)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Make context 'public partial' concrete class",
                ct => FixContextClassModifiersAsync(context.Document, classDecl, ct),
                equivalenceKey: "FixContextClassModifiers"),
            diagnostic);
    }

    private static async Task<Document> FixContextClassModifiersAsync(
        Document document,
        ClassDeclarationSyntax classDecl,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        // Preserve leading trivia (indentation & comments) on the first modifier or `class` keyword regardless of AttributeLists
        SyntaxTriviaList modifierLeading = classDecl.Modifiers.Count > 0
            ? classDecl.Modifiers[0].LeadingTrivia
            : classDecl.Keyword.LeadingTrivia;

        var modifiers = new List<SyntaxToken>
        {
            SyntaxFactory.Token(modifierLeading, SyntaxKind.PublicKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)),
        };

        foreach (SyntaxToken mod in classDecl.Modifiers)
        {
            if (mod.IsKind(SyntaxKind.PublicKeyword)
                || mod.IsKind(SyntaxKind.InternalKeyword)
                || mod.IsKind(SyntaxKind.PrivateKeyword)
                || mod.IsKind(SyntaxKind.ProtectedKeyword)
                || mod.IsKind(SyntaxKind.FileKeyword)
                || mod.IsKind(SyntaxKind.AbstractKeyword)
                || mod.IsKind(SyntaxKind.PartialKeyword))
            {
                continue;
            }

            modifiers.Add(mod.WithLeadingTrivia(SyntaxTriviaList.Empty).WithTrailingTrivia(SyntaxFactory.Space));
        }

        modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword).WithTrailingTrivia(SyntaxFactory.Space));

        ClassDeclarationSyntax updated = classDecl
            .WithModifiers(SyntaxFactory.TokenList(modifiers))
            .WithKeyword(classDecl.Keyword.WithLeadingTrivia(SyntaxTriviaList.Empty));

        return document.WithSyntaxRoot(root.ReplaceNode(classDecl, updated));
    }

    private static void RegisterStxg003Fix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        // STXG003 may be reported directly on an [XmlSerializable] attribute OR on the context ClassDeclarationSyntax
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attr is null && node.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } contextClass)
        {
            attr = FindCollidingSerializableAttribute(contextClass);
        }

        if (attr?.ArgumentList is null || attr.ArgumentList.Arguments.Count == 0)
        {
            return;
        }

        if (attr.ArgumentList.Arguments.Any(static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "TypeInfoPropertyName", StringComparison.Ordinal)))
        {
            return;
        }

        if (attr.ArgumentList.Arguments[0].Expression is TypeOfExpressionSyntax typeOfExpr)
        {
            string suggestedName = SanitizeTypeInfoName(typeOfExpr.Type.ToString()) + "TypeInfo";
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Add TypeInfoPropertyName = \"{suggestedName}\"",
                    ct => AddOrUpdateNamedAttributeArgumentAsync(
                        context.Document,
                        attr,
                        "TypeInfoPropertyName",
                        SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(suggestedName)),
                        ct),
                    equivalenceKey: "AddTypeInfoPropertyName"),
                diagnostic);
        }
    }

    private static AttributeSyntax? FindCollidingSerializableAttribute(ClassDeclarationSyntax contextClass)
    {
        var seenShortNames = new HashSet<string>(StringComparer.Ordinal);
        AttributeSyntax? firstWithoutOverride = null;

        foreach (AttributeListSyntax list in contextClass.AttributeLists)
        {
            foreach (AttributeSyntax attr in list.Attributes)
            {
                string attrName = attr.Name.ToString();
                if (!attrName.EndsWith("XmlSerializable", StringComparison.Ordinal)
                    && !attrName.EndsWith("XmlSerializableAttribute", StringComparison.Ordinal))
                {
                    continue;
                }

                if (attr.ArgumentList is null || attr.ArgumentList.Arguments.Count == 0)
                {
                    continue;
                }

                bool hasExplicitName = attr.ArgumentList.Arguments.Any(
                    static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "TypeInfoPropertyName", StringComparison.Ordinal));
                if (hasExplicitName)
                {
                    continue;
                }

                firstWithoutOverride ??= attr;
                if (attr.ArgumentList.Arguments[0].Expression is TypeOfExpressionSyntax typeOfExpr)
                {
                    string shortTypeName = ExtractSimpleTypeName(typeOfExpr.Type);
                    if (!seenShortNames.Add(shortTypeName))
                    {
                        return attr;
                    }
                }
            }
        }

        return firstWithoutOverride;
    }

    private static string ExtractSimpleTypeName(TypeSyntax type) =>
        type switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => type.ToString(),
        };

    private static void RegisterStxg004Fix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attr?.ArgumentList is null)
        {
            return;
        }

        AttributeArgumentSyntax? genModeArg = attr.ArgumentList.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "GenerationMode", StringComparison.Ordinal));
        if (genModeArg is not null)
        {
            ExpressionSyntax replacement = BuildDefaultGenerationModeExpression(genModeArg.Expression);
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Use XmlSourceGenerationMode.Default",
                    ct => ReplaceAttributeArgumentExpressionAsync(context.Document, genModeArg, replacement, ct),
                    equivalenceKey: "UseDefaultGenerationMode"),
                diagnostic);
        }
    }

    private static async Task RegisterStxg005FixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        // Per-property invalid-value STXG005 diagnostics target an AttributeArgumentSyntax;
        // cross-property conflicts (IgnoreNullValues+DefaultIgnoreCondition, Xml11+Fourth) target the AttributeSyntax itself.
        if (node.FirstAncestorOrSelf<AttributeArgumentSyntax>() is not null)
        {
            return;
        }

        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attr?.ArgumentList is null)
        {
            return;
        }

        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return;
        }

        AttributeArgumentSyntax? ignoreNullArg = attr.ArgumentList.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "IgnoreNullValues", StringComparison.Ordinal));
        AttributeArgumentSyntax? defaultIgnoreArg = attr.ArgumentList.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "DefaultIgnoreCondition", StringComparison.Ordinal));

        if (ignoreNullArg is not null
            && defaultIgnoreArg is not null
            && model.GetConstantValue(ignoreNullArg.Expression, context.CancellationToken) is { HasValue: true, Value: true }
            && model.GetConstantValue(defaultIgnoreArg.Expression, context.CancellationToken) is { HasValue: true, Value: int condVal }
            && condVal is 2 or 3) // WhenWritingDefault (2) or WhenWritingNull (3)
        {
            RegisterRemoveNamedArgFix(context, diagnostic, attr, "IgnoreNullValues", "Remove conflicting IgnoreNullValues");
            return;
        }

        AttributeArgumentSyntax? xmlEditionArg = attr.ArgumentList.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "XmlEdition", StringComparison.Ordinal));
        AttributeArgumentSyntax? xmlVersionArg = attr.ArgumentList.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "XmlVersion", StringComparison.Ordinal));

        if (xmlEditionArg is not null
            && xmlVersionArg is not null
            && model.GetConstantValue(xmlVersionArg.Expression, context.CancellationToken) is { HasValue: true, Value: int verVal }
            && verVal == 1 // XmlVersion.Xml11
            && model.GetConstantValue(xmlEditionArg.Expression, context.CancellationToken) is { HasValue: true, Value: int edVal }
            && edVal == 4) // Xml10Edition.Fourth
        {
            RegisterRemoveNamedArgFix(context, diagnostic, attr, "XmlEdition", "Remove conflicting XmlEdition");
        }
    }

    private static void RegisterStxg008Fix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode root, SyntaxNode node)
    {
        // STXG008 may be reported on an attribute or on the model TypeDeclarationSyntax.
        // First inspect attributes on the diagnosed type itself, then fall back specifically to [XmlSourceGenerationOptions].
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attr is null && node.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } modelType)
        {
            foreach (AttributeListSyntax list in modelType.AttributeLists)
            {
                foreach (AttributeSyntax candidate in list.Attributes)
                {
                    if (candidate.ArgumentList is not null
                        && candidate.ArgumentList.Arguments.Any(static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "InferClosedTypePolymorphism", StringComparison.Ordinal)))
                    {
                        attr = candidate;
                        break;
                    }
                }

                if (attr is not null)
                {
                    break;
                }
            }
        }

        if (attr is null)
        {
            foreach (AttributeSyntax candidate in root.DescendantNodes().OfType<AttributeSyntax>())
            {
                string attrName = candidate.Name.ToString();
                if ((attrName.EndsWith("XmlSourceGenerationOptions", StringComparison.Ordinal)
                        || attrName.EndsWith("XmlSourceGenerationOptionsAttribute", StringComparison.Ordinal))
                    && candidate.ArgumentList is not null
                    && candidate.ArgumentList.Arguments.Any(static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "InferClosedTypePolymorphism", StringComparison.Ordinal)))
                {
                    attr = candidate;
                    break;
                }
            }
        }

        if (attr is not null)
        {
            RegisterRemoveNamedArgFix(context, diagnostic, attr, "InferClosedTypePolymorphism", "Remove redundant InferClosedTypePolymorphism");
        }
    }

    private static void RegisterSwitchGenerationModeToDefaultFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        AttributeArgumentSyntax? genModeArg = attr?.ArgumentList?.Arguments.FirstOrDefault(
            static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "GenerationMode", StringComparison.Ordinal));
        if (genModeArg is null)
        {
            return;
        }

        ExpressionSyntax replacement = BuildDefaultGenerationModeExpression(genModeArg.Expression);
        context.RegisterCodeFix(
            CodeAction.Create(
                "Use XmlSourceGenerationMode.Default",
                ct => ReplaceAttributeArgumentExpressionAsync(context.Document, genModeArg, replacement, ct),
                equivalenceKey: "UseDefaultGenerationMode"),
            diagnostic);
    }

    private static ExpressionSyntax BuildDefaultGenerationModeExpression(ExpressionSyntax existingExpr) =>
        existingExpr is MemberAccessExpressionSyntax ma
            ? ma.WithName(SyntaxFactory.IdentifierName("Default"))
            : SyntaxFactory.ParseExpression("XmlSourceGenerationMode.Default");

    private static void RegisterAddOrUpdateUseDataContractFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attr is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Set UseDataContractAttributes = true",
                ct => AddOrUpdateNamedAttributeArgumentAsync(
                    context.Document,
                    attr,
                    "UseDataContractAttributes",
                    SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression),
                    ct),
                equivalenceKey: "SetUseDataContractAttributes"),
            diagnostic);
    }

    private static async Task RegisterAddXmlSerializableFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode root)
    {
        if (!diagnostic.Properties.TryGetValue(SourceGenerationCompanionAnalyzer.ContextMetadataNameProperty, out string? contextMetadataName)
            || !diagnostic.Properties.TryGetValue(SourceGenerationCompanionAnalyzer.TargetFullTypeNameProperty, out string? targetFullName)
            || !diagnostic.Properties.TryGetValue(SourceGenerationCompanionAnalyzer.TargetShortTypeNameProperty, out string? targetShortName)
            || string.IsNullOrEmpty(contextMetadataName)
            || string.IsNullOrEmpty(targetFullName)
            || string.IsNullOrEmpty(targetShortName))
        {
            return;
        }

        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return;
        }

        // Match the exact context INamedTypeSymbol in this document (not just by Identifier text)
        ClassDeclarationSyntax? contextClass = null;
        foreach (ClassDeclarationSyntax candidate in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(candidate, context.CancellationToken) is INamedTypeSymbol sym
                && string.Equals(sym.ToDisplayString(), contextMetadataName, StringComparison.Ordinal))
            {
                contextClass = candidate;
                break;
            }
        }

        if (contextClass is null)
        {
            return;
        }

        // Use short name if unambiguous in scope at the context declaration, otherwise use full name
        string typeArgName = targetFullName!;
        ImmutableArray<ISymbol> lookups = model.LookupNamespacesAndTypes(contextClass.SpanStart, name: targetShortName!);
        if (lookups.Length == 1 && string.Equals(lookups[0].ToDisplayString(), targetFullName, StringComparison.Ordinal))
        {
            typeArgName = targetShortName!;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Add [XmlSerializable(typeof({typeArgName}))] to '{contextClass.Identifier.ValueText}'",
                ct => AddXmlSerializableAttributeAsync(context.Document, contextClass, typeArgName, ct),
                equivalenceKey: $"AddXmlSerializable_{contextMetadataName}_{targetFullName}"),
            diagnostic);
    }

    private static async Task<Document> AddXmlSerializableAttributeAsync(
        Document document,
        ClassDeclarationSyntax contextClass,
        string targetTypeName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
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
        return document.WithSyntaxRoot(root.ReplaceNode(contextClass, updatedClass));
    }

    private static void RegisterRemoveNamedArgFix(
        CodeFixContext context,
        Diagnostic diagnostic,
        SyntaxNode node,
        string propertyName,
        string title)
    {
        AttributeSyntax? attr = node.FirstAncestorOrSelf<AttributeSyntax>();
        AttributeArgumentSyntax? arg = attr?.ArgumentList?.Arguments.FirstOrDefault(
            a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, propertyName, StringComparison.Ordinal));
        if (attr is null || arg is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title,
                ct => RemoveAttributeArgumentAsync(context.Document, attr, arg, ct),
                equivalenceKey: "RemoveAttributeArg_" + propertyName),
            diagnostic);
    }

    private static async Task<Document> RemoveAttributeArgumentAsync(
        Document document,
        AttributeSyntax attr,
        AttributeArgumentSyntax arg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || attr.ArgumentList is null)
        {
            return document;
        }

        SeparatedSyntaxList<AttributeArgumentSyntax> updatedArgs = attr.ArgumentList.Arguments.Remove(arg);
        if (updatedArgs.Count == 0 && attr.Parent is AttributeListSyntax attrList)
        {
            if (attrList.Attributes.Count == 1)
            {
                return document.WithSyntaxRoot(root.RemoveNode(attrList, SyntaxRemoveOptions.KeepNoTrivia)!);
            }

            return document.WithSyntaxRoot(root.ReplaceNode(attrList, attrList.WithAttributes(attrList.Attributes.Remove(attr))));
        }

        AttributeSyntax updatedAttr = attr.WithArgumentList(attr.ArgumentList.WithArguments(updatedArgs).NormalizeWhitespace());
        return document.WithSyntaxRoot(root.ReplaceNode(attr, updatedAttr));
    }

    private static async Task<Document> AddOrUpdateNamedAttributeArgumentAsync(
        Document document,
        AttributeSyntax attr,
        string propertyName,
        ExpressionSyntax valueExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        // If the named argument already exists (e.g., UseDataContractAttributes = false), update it in place
        AttributeArgumentSyntax? existing = attr.ArgumentList?.Arguments.FirstOrDefault(
            a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, propertyName, StringComparison.Ordinal));
        if (existing is not null)
        {
            AttributeArgumentSyntax replaced = existing.WithExpression(valueExpr.WithTriviaFrom(existing.Expression));
            return document.WithSyntaxRoot(root.ReplaceNode(existing, replaced));
        }

        AttributeArgumentSyntax newArg = SyntaxFactory.AttributeArgument(
            SyntaxFactory.NameEquals(SyntaxFactory.IdentifierName(propertyName)),
            nameColon: null,
            valueExpr).NormalizeWhitespace();

        AttributeArgumentListSyntax argList = attr.ArgumentList is null
            ? SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(newArg))
            : attr.ArgumentList.AddArguments(newArg.WithLeadingTrivia(SyntaxFactory.Space));

        AttributeSyntax updatedAttr = attr.WithArgumentList(argList);
        return document.WithSyntaxRoot(root.ReplaceNode(attr, updatedAttr));
    }

    private static async Task<Document> ReplaceAttributeArgumentExpressionAsync(
        Document document,
        AttributeArgumentSyntax arg,
        ExpressionSyntax newExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        AttributeArgumentSyntax updatedArg = arg.WithExpression(newExpr.WithTriviaFrom(arg.Expression));
        return document.WithSyntaxRoot(root.ReplaceNode(arg, updatedArg));
    }

    private static string SanitizeTypeInfoName(string raw)
    {
        var chars = new List<char>(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                chars.Add(c);
            }
        }

        return chars.Count > 0 ? new string(chars.ToArray()) : "Model";
    }
}
