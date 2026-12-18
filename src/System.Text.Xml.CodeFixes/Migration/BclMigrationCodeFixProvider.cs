using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Migration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Migration;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(BclMigrationCodeFixProvider))]
[Shared]
public sealed class BclMigrationCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.MigrateBclXmlSerializer,
        DiagnosticIds.MigrateDataContractSerializer,
        DiagnosticIds.MigrateXmlSerializerNamespaces,
        DiagnosticIds.MigrateXmlLinq,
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

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateBclXmlSerializer, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? xmlFixKind)
            && !string.IsNullOrEmpty(xmlFixKind)
            && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } xmlCall)
        {
            string title = string.Equals(xmlFixKind, BclSerializationMigrationAnalyzer.FixKindInlineSerialize, StringComparison.Ordinal)
                ? "Migrate to System.Text.Xml.XmlSerializer.Serialize"
                : "Migrate to System.Text.Xml.XmlSerializer.Deserialize";

            context.RegisterCodeFix(
                CodeAction.Create(
                    title,
                    ct => RewriteInlineSerializerCallAsync(context.Document, xmlCall, diagnostic, isDataContract: false, ct),
                    equivalenceKey: "MigrateBclXmlSerializer_" + xmlFixKind),
                diagnostic);
            return;
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateDataContractSerializer, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? dcFixKind)
            && !string.IsNullOrEmpty(dcFixKind)
            && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } dcCall)
        {
            string title = string.Equals(dcFixKind, BclSerializationMigrationAnalyzer.FixKindInlineDataContractWrite, StringComparison.Ordinal)
                ? "Migrate to System.Text.Xml.XmlSerializer.Serialize with DataContractXmlTypeInfoResolver"
                : "Migrate to System.Text.Xml.XmlSerializer.Deserialize with DataContractXmlTypeInfoResolver";

            context.RegisterCodeFix(
                CodeAction.Create(
                    title,
                    ct => RewriteInlineSerializerCallAsync(context.Document, dcCall, diagnostic, isDataContract: true, ct),
                    equivalenceKey: "MigrateDataContractSerializer_" + dcFixKind),
                diagnostic);
            return;
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateXmlSerializerNamespaces, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? nsFixKind)
            && string.Equals(nsFixKind, BclSerializationMigrationAnalyzer.FixKindNamespacesCtor, StringComparison.Ordinal)
            && node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } nsCreation)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Migrate to System.Text.Xml.Serialization.XmlSerializerNamespaces",
                    ct => RewriteNamespacesCreationAsync(context.Document, nsCreation, ct),
                    equivalenceKey: "MigrateXmlSerializerNamespaces"),
                diagnostic);
            return;
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateXmlLinq, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclDomAndReaderMigrationAnalyzer.ReplacementTargetProperty, out string? target)
            && !string.IsNullOrEmpty(target)
            && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } linqCall)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Migrate to {target}",
                    ct => RewriteLinqCallAsync(context.Document, linqCall, target!, ct),
                    equivalenceKey: "MigrateXmlLinq"),
                diagnostic);
        }
    }

    private static async Task<Document> RewriteInlineSerializerCallAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        Diagnostic diagnostic,
        bool isDataContract,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit)
        {
            return document;
        }

        if (!diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? fixKind)
            || string.IsNullOrEmpty(fixKind))
        {
            return document;
        }

        string? typeSyntaxText = TryExtractTypeOfSyntax(invocation);
        if (string.IsNullOrEmpty(typeSyntaxText)
            && (!diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.TargetTypeFullNameProperty, out typeSyntaxText)
                || string.IsNullOrEmpty(typeSyntaxText)))
        {
            return document;
        }

        bool useNonGeneric = diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.UseNonGenericOverloadProperty, out string? nonGenFlag)
            && string.Equals(nonGenFlag, "true", StringComparison.Ordinal);

        bool isWrite = string.Equals(fixKind, BclSerializationMigrationAnalyzer.FixKindInlineSerialize, StringComparison.Ordinal)
            || string.Equals(fixKind, BclSerializationMigrationAnalyzer.FixKindInlineDataContractWrite, StringComparison.Ordinal);

        SeparatedSyntaxList<ArgumentSyntax> origArgs = invocation.ArgumentList.Arguments;
        string expressionText;
        if (isWrite)
        {
            if (origArgs.Count != 2)
            {
                return document;
            }

            string streamArg = origArgs[0].Expression.ToString();
            string valueArg = origArgs[1].Expression.ToString();
            if (useNonGeneric)
            {
                expressionText = isDataContract
                    ? $"System.Text.Xml.XmlSerializer.Serialize({streamArg}, {valueArg}, typeof({typeSyntaxText}), System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"System.Text.Xml.XmlSerializer.Serialize({streamArg}, {valueArg}, typeof({typeSyntaxText}))";
            }
            else
            {
                expressionText = isDataContract
                    ? $"System.Text.Xml.XmlSerializer.Serialize<{typeSyntaxText}>({streamArg}, {valueArg}, System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"System.Text.Xml.XmlSerializer.Serialize<{typeSyntaxText}>({streamArg}, {valueArg})";
            }
        }
        else
        {
            if (origArgs.Count != 1)
            {
                return document;
            }

            string streamArg = origArgs[0].Expression.ToString();
            if (useNonGeneric)
            {
                expressionText = isDataContract
                    ? $"System.Text.Xml.XmlSerializer.Deserialize({streamArg}, typeof({typeSyntaxText}), System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"System.Text.Xml.XmlSerializer.Deserialize({streamArg}, typeof({typeSyntaxText}))";
            }
            else
            {
                expressionText = isDataContract
                    ? $"System.Text.Xml.XmlSerializer.Deserialize<{typeSyntaxText}>({streamArg}, System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"System.Text.Xml.XmlSerializer.Deserialize<{typeSyntaxText}>({streamArg})";
            }
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(expressionText)
            .WithTriviaFrom(invocation);

        CompilationUnitSyntax updated = compilationUnit.ReplaceNode(invocation, replacement);
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteNamespacesCreationAsync(
        Document document,
        ObjectCreationExpressionSyntax creation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit)
        {
            return document;
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression("new System.Text.Xml.Serialization.XmlSerializerNamespaces()")
            .WithTriviaFrom(creation);
        return document.WithSyntaxRoot(compilationUnit.ReplaceNode(creation, replacement));
    }

    private static async Task<Document> RewriteLinqCallAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string target,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit || invocation.ArgumentList.Arguments.Count != 1)
        {
            return document;
        }

        string arg = invocation.ArgumentList.Arguments[0].Expression.ToString();
        string qualifiedCall = target switch
        {
            BclDomAndReaderMigrationAnalyzer.TargetXmlElementNodeParse => $"System.Text.Xml.Nodes.XmlElementNode.Parse({arg})",
            BclDomAndReaderMigrationAnalyzer.TargetXmlDocumentNodeParse => $"System.Text.Xml.Nodes.XmlDocumentNode.Parse({arg})",
            BclDomAndReaderMigrationAnalyzer.TargetXmlNamespaceGet => $"System.Text.Xml.XmlNamespace.Get({arg})",
            _ => string.Empty,
        };

        if (string.IsNullOrEmpty(qualifiedCall))
        {
            return document;
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(qualifiedCall)
            .WithTriviaFrom(invocation);
        return document.WithSyntaxRoot(compilationUnit.ReplaceNode(invocation, replacement));
    }

    private static string? TryExtractTypeOfSyntax(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return null;
        }

        ExpressionSyntax receiver = memberAccess.Expression;
        while (receiver is ParenthesizedExpressionSyntax paren)
        {
            receiver = paren.Expression;
        }

        if (receiver is ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
            && creation.ArgumentList.Arguments[0].Expression is TypeOfExpressionSyntax typeOfExpr)
        {
            return typeOfExpr.Type.ToString();
        }

        return null;
    }
}
