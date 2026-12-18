using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Core;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CoreAttributeNamespaceCodeFixProvider))]
[Shared]
public sealed class CoreAttributeNamespaceCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "MigrateToStxSerializationAttribute";

    public override ImmutableArray<string> FixableDiagnosticIds => [DiagnosticIds.LegacySerializationAttributeIgnored];

    public override FixAllProvider GetFixAllProvider() => StxAttributeFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        Diagnostic diagnostic = context.Diagnostics[0];
        AttributeSyntax? attribute = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<AttributeSyntax>();
        if (attribute is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Migrate to System.Text.Xml.Serialization attribute",
                ct => MigrateAttributesAsync(context.Document, [attribute], ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static async Task<Document> MigrateAttributesAsync(
        Document document,
        IReadOnlyList<AttributeSyntax> attributes,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit || semanticModel is null || attributes.Count == 0)
        {
            return document;
        }

        bool anyUnqualified = false;
        var byList = new Dictionary<AttributeListSyntax, List<AttributeSyntax>>();
        foreach (AttributeSyntax attr in attributes)
        {
            if (attr.Parent is AttributeListSyntax list)
            {
                if (!byList.TryGetValue(list, out List<AttributeSyntax>? bucket))
                {
                    bucket = [];
                    byList[list] = bucket;
                }

                bucket.Add(attr);
            }
        }

        var replacements = new Dictionary<AttributeListSyntax, AttributeListSyntax>();
        foreach (KeyValuePair<AttributeListSyntax, List<AttributeSyntax>> entry in byList)
        {
            AttributeListSyntax origList = entry.Key;
            var newAttrs = new List<AttributeSyntax>();
            foreach (AttributeSyntax existing in origList.Attributes)
            {
                if (!entry.Value.Contains(existing))
                {
                    newAttrs.Add(existing);
                    continue;
                }

                bool legacyInScope = IsLegacyNamespaceInScope(compilationUnit, existing, semanticModel);
                if (!legacyInScope)
                {
                    anyUnqualified = true;
                }

                RewriteAttribute(existing, semanticModel, legacyInScope, cancellationToken, out AttributeSyntax rewritten, out AttributeSyntax? orderAttr);
                newAttrs.Add(rewritten);
                if (orderAttr is not null)
                {
                    newAttrs.Add(orderAttr);
                }
            }

            replacements[origList] = origList.WithAttributes(SyntaxFactory.SeparatedList(newAttrs));
        }

        CompilationUnitSyntax updatedRoot = compilationUnit.ReplaceNodes(
            replacements.Keys,
            (orig, _) => replacements[orig]);

        if (anyUnqualified)
        {
            updatedRoot = CodeFixHelper.EnsureUsingDirective(updatedRoot, "System.Text.Xml.Serialization");
        }

        return document.WithSyntaxRoot(updatedRoot);
    }

    private static void RewriteAttribute(
        AttributeSyntax attribute,
        SemanticModel semanticModel,
        bool qualifyWithNamespace,
        CancellationToken cancellationToken,
        out AttributeSyntax rewritten,
        out AttributeSyntax? orderAttr)
    {
        string shortName = ExtractShortName(attribute, semanticModel, cancellationToken);
        bool isElementOnCollection = IsXmlElementOnCollection(attribute, semanticModel, shortName);
        bool preservesIsNullable = string.Equals(shortName, "XmlArray", StringComparison.Ordinal)
            || string.Equals(shortName, "XmlArrayItem", StringComparison.Ordinal);
        bool isXmlAnyElement = string.Equals(shortName, "XmlAnyElement", StringComparison.Ordinal);
        bool requiresNameCtorArg = string.Equals(shortName, "XmlRoot", StringComparison.Ordinal)
            || string.Equals(shortName, "XmlAttribute", StringComparison.Ordinal);
        bool targetIsProperty = attribute.Parent?.Parent is PropertyDeclarationSyntax;

        ExpressionSyntax? positionalNameArg = null;
        ExpressionSyntax? anyElemNsArg = null;
        ExpressionSyntax? orderArg = null;
        var keptArgs = new List<AttributeArgumentSyntax>();
        bool hasPositionalString = false;

        if (attribute.ArgumentList is not null)
        {
            foreach (AttributeArgumentSyntax arg in attribute.ArgumentList.Arguments)
            {
                if (arg.NameEquals is { Name.Identifier.ValueText: string propName })
                {
                    if (string.Equals(propName, "ElementName", StringComparison.Ordinal)
                        || string.Equals(propName, "AttributeName", StringComparison.Ordinal))
                    {
                        positionalNameArg = arg.Expression;
                        continue;
                    }

                    if (isXmlAnyElement && string.Equals(propName, "Name", StringComparison.Ordinal))
                    {
                        positionalNameArg = arg.Expression;
                        continue;
                    }

                    if (isXmlAnyElement && string.Equals(propName, "Namespace", StringComparison.Ordinal))
                    {
                        anyElemNsArg = arg.Expression;
                        continue;
                    }

                    if (string.Equals(propName, "Order", StringComparison.Ordinal))
                    {
                        orderArg = arg.Expression;
                        continue;
                    }

                    if (string.Equals(propName, "IsNullable", StringComparison.Ordinal) && !preservesIsNullable)
                    {
                        continue;
                    }

                    if (string.Equals(propName, "DataType", StringComparison.Ordinal))
                    {
                        continue;
                    }
                }
                else if (arg.NameColon is null && keptArgs.Count == 0)
                {
                    TypeInfo argType = semanticModel.GetTypeInfo(arg.Expression, cancellationToken);
                    if (argType.Type?.SpecialType == SpecialType.System_String)
                    {
                        hasPositionalString = true;
                    }
                }

                keptArgs.Add(arg);
            }
        }

        var finalArgs = new List<AttributeArgumentSyntax>();
        if (positionalNameArg is not null && !hasPositionalString)
        {
            finalArgs.Add(SyntaxFactory.AttributeArgument(positionalNameArg));
            if (isXmlAnyElement && anyElemNsArg is not null)
            {
                finalArgs.Add(SyntaxFactory.AttributeArgument(anyElemNsArg));
            }
        }
        else if (requiresNameCtorArg && !hasPositionalString)
        {
            // System.Text.Xml.Serialization.XmlRootAttribute and XmlAttributeAttribute require a name argument
            string? inferredName = InferTargetDeclarationName(attribute);
            if (!string.IsNullOrEmpty(inferredName))
            {
                finalArgs.Add(SyntaxFactory.AttributeArgument(
                    SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(inferredName!))));
            }
        }

        finalArgs.AddRange(keptArgs);

        if (isXmlAnyElement && anyElemNsArg is not null && hasPositionalString && finalArgs.Count == 1)
        {
            finalArgs.Add(SyntaxFactory.AttributeArgument(anyElemNsArg));
        }

        if (isElementOnCollection && !finalArgs.Exists(static a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "IsUnwrapped", StringComparison.Ordinal)))
        {
            finalArgs.Add(SyntaxFactory.AttributeArgument(
                SyntaxFactory.NameEquals(SyntaxFactory.IdentifierName("IsUnwrapped")),
                nameColon: null,
                SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression)).NormalizeWhitespace());
        }

        NameSyntax newAttrName = qualifyWithNamespace
            ? SyntaxFactory.ParseName("System.Text.Xml.Serialization." + shortName)
            : SyntaxFactory.IdentifierName(shortName);

        AttributeArgumentListSyntax? newArgList = finalArgs.Count > 0
            ? SyntaxFactory.AttributeArgumentList(SyntaxFactory.SeparatedList(finalArgs))
            : null;

        rewritten = SyntaxFactory.Attribute(newAttrName, newArgList)
            .NormalizeWhitespace()
            .WithTriviaFrom(attribute);

        // XmlPropertyOrderAttribute targets AttributeTargets.Property only
        if (orderArg is not null && targetIsProperty)
        {
            NameSyntax orderAttrName = qualifyWithNamespace
                ? SyntaxFactory.ParseName("System.Text.Xml.Serialization.XmlPropertyOrder")
                : SyntaxFactory.IdentifierName("XmlPropertyOrder");
            orderAttr = SyntaxFactory.Attribute(
                orderAttrName,
                SyntaxFactory.AttributeArgumentList(
                    SyntaxFactory.SingletonSeparatedList(SyntaxFactory.AttributeArgument(orderArg))))
                .NormalizeWhitespace()
                .WithLeadingTrivia(SyntaxFactory.Space);
        }
        else
        {
            orderAttr = null;
        }
    }

    private static string? InferTargetDeclarationName(AttributeSyntax attribute) =>
        attribute.Parent?.Parent switch
        {
            BaseTypeDeclarationSyntax typeDecl => typeDecl.Identifier.ValueText,
            PropertyDeclarationSyntax propDecl => propDecl.Identifier.ValueText,
            FieldDeclarationSyntax fieldDecl when fieldDecl.Declaration.Variables.Count == 1
                => fieldDecl.Declaration.Variables[0].Identifier.ValueText,
            _ => null,
        };

    private static string ExtractShortName(AttributeSyntax attribute, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        if (semanticModel.GetTypeInfo(attribute, cancellationToken).Type is INamedTypeSymbol attrType)
        {
            string metaName = attrType.Name;
            return metaName.EndsWith("Attribute", StringComparison.Ordinal) && metaName.Length > "Attribute".Length
                ? metaName.Substring(0, metaName.Length - "Attribute".Length)
                : metaName;
        }

        string raw = attribute.Name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => attribute.Name.ToString(),
        };

        if (string.Equals(raw, "XmlAttribute", StringComparison.Ordinal))
        {
            return raw;
        }

        return raw.EndsWith("Attribute", StringComparison.Ordinal) && raw.Length > "Attribute".Length
            ? raw.Substring(0, raw.Length - "Attribute".Length)
            : raw;
    }

    private static bool IsXmlElementOnCollection(AttributeSyntax attribute, SemanticModel semanticModel, string shortName)
    {
        if (!string.Equals(shortName, "XmlElement", StringComparison.Ordinal))
        {
            return false;
        }

        SyntaxNode? targetMember = attribute.Parent?.Parent;
        ITypeSymbol? memberType = targetMember switch
        {
            PropertyDeclarationSyntax prop => semanticModel.GetDeclaredSymbol(prop)?.Type,
            FieldDeclarationSyntax field when field.Declaration.Variables.Count == 1
                => (semanticModel.GetDeclaredSymbol(field.Declaration.Variables[0]) as IFieldSymbol)?.Type,
            _ => null,
        };

        if (memberType is null || memberType.SpecialType == SpecialType.System_String)
        {
            return false;
        }

        if (memberType is IArrayTypeSymbol arrayType)
        {
            return arrayType.ElementType.SpecialType != SpecialType.System_Byte;
        }

        INamedTypeSymbol? enumerable = semanticModel.Compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable);
        return enumerable is not null && memberType.AllInterfaces.Contains(enumerable, SymbolEqualityComparer.Default);
    }

    private static bool IsLegacyNamespaceInScope(CompilationUnitSyntax root, SyntaxNode positionNode, SemanticModel semanticModel)
    {
        if (HasUsing(root.Usings, "System.Xml.Serialization"))
        {
            return true;
        }

        foreach (SyntaxNode ancestor in positionNode.Ancestors())
        {
            if (ancestor is BaseNamespaceDeclarationSyntax nsDecl && HasUsing(nsDecl.Usings, "System.Xml.Serialization"))
            {
                return true;
            }
        }

        // Catch `global using System.Xml.Serialization;` via semantic lookup
        foreach (ISymbol symbol in semanticModel.LookupNamespacesAndTypes(positionNode.SpanStart, name: "XmlRootAttribute"))
        {
            if (string.Equals(symbol.ContainingNamespace?.ToDisplayString(), "System.Xml.Serialization", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUsing(SyntaxList<UsingDirectiveSyntax> usings, string ns)
    {
        foreach (UsingDirectiveSyntax u in usings)
        {
            if (u.Alias is null && string.Equals(u.Name?.ToString(), ns, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class StxAttributeFixAllProvider : FixAllProvider
    {
        public static readonly StxAttributeFixAllProvider Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
        {
            if (fixAllContext.Scope == FixAllScope.Document && fixAllContext.Document is not null)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    "Migrate all System.Xml.Serialization attributes in document",
                    ct => FixDocumentAsync(fixAllContext.Document, fixAllContext, ct),
                    equivalenceKey: EquivalenceKey));
            }

            if (fixAllContext.Scope is FixAllScope.Project or FixAllScope.Solution)
            {
                return Task.FromResult<CodeAction?>(CodeAction.Create(
                    "Migrate all System.Xml.Serialization attributes",
                    ct => FixSolutionAsync(fixAllContext, ct),
                    equivalenceKey: EquivalenceKey));
            }

            return Task.FromResult<CodeAction?>(null);
        }

        private static async Task<Document> FixDocumentAsync(Document document, FixAllContext context, CancellationToken cancellationToken)
        {
            IEnumerable<Diagnostic> diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                return document;
            }

            var attrs = new List<AttributeSyntax>();
            foreach (Diagnostic diag in diagnostics)
            {
                if (string.Equals(diag.Id, DiagnosticIds.LegacySerializationAttributeIgnored, StringComparison.Ordinal)
                    && root.FindNode(diag.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<AttributeSyntax>() is { } attr)
                {
                    attrs.Add(attr);
                }
            }

            return await MigrateAttributesAsync(document, attrs, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<Solution> FixSolutionAsync(FixAllContext context, CancellationToken cancellationToken)
        {
            Solution solution = context.Solution;
            IEnumerable<Project> projects = context.Scope == FixAllScope.Project
                ? [context.Project]
                : solution.Projects;

            foreach (Project project in projects)
            {
                IEnumerable<Diagnostic> diagnostics = await context.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
                var byTree = diagnostics
                    .Where(static d => string.Equals(d.Id, DiagnosticIds.LegacySerializationAttributeIgnored, StringComparison.Ordinal) && d.Location.SourceTree is not null)
                    .GroupBy(static d => d.Location.SourceTree!);

                foreach (IGrouping<SyntaxTree, Diagnostic> group in byTree)
                {
                    Document? doc = solution.GetDocument(group.Key);
                    if (doc is null)
                    {
                        continue;
                    }

                    SyntaxNode? root = await doc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                    if (root is null)
                    {
                        continue;
                    }

                    var attrs = new List<AttributeSyntax>();
                    foreach (Diagnostic diag in group)
                    {
                        if (root.FindNode(diag.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<AttributeSyntax>() is { } attr)
                        {
                            attrs.Add(attr);
                        }
                    }

                    Document updated = await MigrateAttributesAsync(doc, attrs, cancellationToken).ConfigureAwait(false);
                    solution = updated.Project.Solution;
                }
            }

            return solution;
        }
    }
}
