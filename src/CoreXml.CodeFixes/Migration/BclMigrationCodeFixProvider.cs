using System.Collections.Immutable;
using System.Composition;
using CoreXml.Analyzers;
using CoreXml.Analyzers.Migration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.CodeFixes.Migration;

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
        DiagnosticIds.MigrateBclXmlDocument,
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
            && !string.IsNullOrEmpty(xmlFixKind))
        {
            if (string.Equals(xmlFixKind, BclSerializationMigrationAnalyzer.FixKindLocalSerializer, StringComparison.Ordinal)
                && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } xmlLocalDecl)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Migrate local XmlSerializer to static CoreXml.XmlSerializer calls",
                        ct => RewriteLocalSerializerAsync(context.Document, xmlLocalDecl, isDataContract: false, ct),
                        equivalenceKey: "MigrateBclXmlSerializer_LocalSerializer"),
                    diagnostic);
                return;
            }

            if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } xmlCall)
            {
                string title = string.Equals(xmlFixKind, BclSerializationMigrationAnalyzer.FixKindInlineSerialize, StringComparison.Ordinal)
                    ? "Migrate to CoreXml.XmlSerializer.Serialize"
                    : "Migrate to CoreXml.XmlSerializer.Deserialize";

                context.RegisterCodeFix(
                    CodeAction.Create(
                        title,
                        ct => RewriteInlineSerializerCallAsync(context.Document, xmlCall, diagnostic, isDataContract: false, ct),
                        equivalenceKey: "MigrateBclXmlSerializer_" + xmlFixKind),
                    diagnostic);
                return;
            }
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateDataContractSerializer, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? dcFixKind)
            && !string.IsNullOrEmpty(dcFixKind))
        {
            if (string.Equals(dcFixKind, BclSerializationMigrationAnalyzer.FixKindLocalDataContract, StringComparison.Ordinal)
                && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } dcLocalDecl)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Migrate local DataContractSerializer to static CoreXml.XmlSerializer calls",
                        ct => RewriteLocalSerializerAsync(context.Document, dcLocalDecl, isDataContract: true, ct),
                        equivalenceKey: "MigrateDataContractSerializer_LocalDataContract"),
                    diagnostic);
                return;
            }

            if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } dcCall)
            {
                string title = string.Equals(dcFixKind, BclSerializationMigrationAnalyzer.FixKindInlineDataContractWrite, StringComparison.Ordinal)
                    ? "Migrate to CoreXml.XmlSerializer.Serialize with DataContractXmlTypeInfoResolver"
                    : "Migrate to CoreXml.XmlSerializer.Deserialize with DataContractXmlTypeInfoResolver";

                context.RegisterCodeFix(
                    CodeAction.Create(
                        title,
                        ct => RewriteInlineSerializerCallAsync(context.Document, dcCall, diagnostic, isDataContract: true, ct),
                        equivalenceKey: "MigrateDataContractSerializer_" + dcFixKind),
                    diagnostic);
                return;
            }
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateXmlSerializerNamespaces, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclSerializationMigrationAnalyzer.FixKindProperty, out string? nsFixKind)
            && string.Equals(nsFixKind, BclSerializationMigrationAnalyzer.FixKindNamespacesCtor, StringComparison.Ordinal)
            && node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } nsCreation)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Migrate to CoreXml.Serialization.XmlSerializerNamespaces",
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
            return;
        }

        if (string.Equals(diagnostic.Id, DiagnosticIds.MigrateBclXmlDocument, StringComparison.Ordinal)
            && diagnostic.Properties.TryGetValue(BclDomAndReaderMigrationAnalyzer.FixKindProperty, out string? docFixKind)
            && string.Equals(docFixKind, BclDomAndReaderMigrationAnalyzer.FixKindXmlDocumentLoad, StringComparison.Ordinal)
            && node.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>() is { } docLocalDecl)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Migrate to pooled CoreXml.Dom.XmlDocument.Parse",
                    ct => RewriteXmlDocumentLoadAsync(context.Document, docLocalDecl, ct),
                    equivalenceKey: "MigrateBclXmlDocument_Load"),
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
                    ? $"CoreXml.XmlSerializer.Serialize({streamArg}, {valueArg}, typeof({typeSyntaxText}), CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"CoreXml.XmlSerializer.Serialize({streamArg}, {valueArg}, typeof({typeSyntaxText}))";
            }
            else
            {
                expressionText = isDataContract
                    ? $"CoreXml.XmlSerializer.Serialize<{typeSyntaxText}>({streamArg}, {valueArg}, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"CoreXml.XmlSerializer.Serialize<{typeSyntaxText}>({streamArg}, {valueArg})";
            }
        }
        else
        {
            if (origArgs.Count != 1)
            {
                return document;
            }

            string inputArg;
            if (string.Equals(fixKind, BclSerializationMigrationAnalyzer.FixKindInlineDeserializeStringReader, StringComparison.Ordinal))
            {
                string? extracted = TryExtractStringReaderArg(origArgs[0].Expression);
                if (extracted is null)
                {
                    return document;
                }

                inputArg = extracted;
            }
            else
            {
                inputArg = origArgs[0].Expression.ToString();
            }

            expressionText = BuildStaticCallExpression(typeSyntaxText!, isWrite: false, isDataContract, useNonGeneric, inputArg, valueArg: null);
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(expressionText)
            .WithTriviaFrom(invocation);

        CompilationUnitSyntax updated = compilationUnit.ReplaceNode(invocation, replacement);
        return document.WithSyntaxRoot(updated);
    }

    private static async Task<Document> RewriteLocalSerializerAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        bool isDataContract,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit
            || semanticModel is null
            || localDecl.Parent is not BlockSyntax block
            || localDecl.Declaration.Variables.Count != 1)
        {
            return document;
        }

        VariableDeclaratorSyntax declarator = localDecl.Declaration.Variables[0];
        if (semanticModel.GetDeclaredSymbol(declarator, cancellationToken) is not ILocalSymbol localSymbol
            || declarator.Initializer?.Value is not BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
            || creation.ArgumentList.Arguments[0].Expression is not TypeOfExpressionSyntax typeOfExpr)
        {
            return document;
        }

        INamedTypeSymbol? streamType = semanticModel.Compilation.GetTypeByMetadataName("System.IO.Stream");
        INamedTypeSymbol? stringReaderType = semanticModel.Compilation.GetTypeByMetadataName("System.IO.StringReader");
        if (streamType is null)
        {
            return document;
        }

        ITypeSymbol? targetType = semanticModel.GetTypeInfo(typeOfExpr.Type, cancellationToken).Type;
        if (targetType is null)
        {
            return document;
        }

        string typeSyntaxText = typeOfExpr.Type.ToString();
        string writeMethodName = isDataContract ? "WriteObject" : "Serialize";
        string readMethodName = isDataContract ? "ReadObject" : "Deserialize";
        var replacements = new Dictionary<SyntaxNode, SyntaxNode>();

        foreach (InvocationExpressionSyntax callSyntax in block.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (callSyntax.Expression is not MemberAccessExpressionSyntax memberAccess
                || !SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(memberAccess.Expression, cancellationToken).Symbol, localSymbol))
            {
                continue;
            }

            if (semanticModel.GetOperation(callSyntax, cancellationToken) is not IInvocationOperation callOp
                || !BclSerializationMigrationAnalyzer.TryMatchSerializerMethodCall(
                    semanticModel.Compilation,
                    callOp,
                    targetType,
                    streamType,
                    stringReaderType,
                    writeMethodName,
                    readMethodName,
                    allowStringReader: !isDataContract,
                    out bool isWrite,
                    out bool isStringReader,
                    out bool useNonGeneric))
            {
                return document;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = callSyntax.ArgumentList.Arguments;
            string inputArg;
            string? valueArg = null;
            if (isWrite)
            {
                inputArg = args[0].Expression.ToString();
                valueArg = args[1].Expression.ToString();
            }
            else if (isStringReader)
            {
                string? extracted = TryExtractStringReaderArg(args[0].Expression);
                if (extracted is null)
                {
                    return document;
                }

                inputArg = extracted;
            }
            else
            {
                inputArg = args[0].Expression.ToString();
            }

            string exprText = BuildStaticCallExpression(typeSyntaxText, isWrite, isDataContract, useNonGeneric, inputArg, valueArg);
            replacements[callSyntax] = SyntaxFactory.ParseExpression(exprText).WithTriviaFrom(callSyntax);
        }

        if (replacements.Count == 0)
        {
            return document;
        }

        bool hasSignificantTrivia = localDecl.GetLeadingTrivia().Any(static t =>
            t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia) || t.IsDirective);
        SyntaxRemoveOptions removeOptions = hasSignificantTrivia
            ? SyntaxRemoveOptions.KeepLeadingTrivia
            : SyntaxRemoveOptions.KeepNoTrivia;

        CompilationUnitSyntax tracked = compilationUnit.TrackNodes(replacements.Keys.Append(localDecl));
        foreach (KeyValuePair<SyntaxNode, SyntaxNode> entry in replacements)
        {
            SyntaxNode? current = tracked.GetCurrentNode(entry.Key);
            if (current is not null)
            {
                tracked = tracked.ReplaceNode(current, entry.Value);
            }
        }

        LocalDeclarationStatementSyntax? currentLocalDecl = tracked.GetCurrentNode(localDecl);
        if (currentLocalDecl is not null)
        {
            tracked = tracked.RemoveNode(currentLocalDecl, removeOptions) ?? tracked;
        }

        return document.WithSyntaxRoot(tracked);
    }

    private static string BuildStaticCallExpression(
        string typeSyntaxText,
        bool isWrite,
        bool isDataContract,
        bool useNonGeneric,
        string inputArg,
        string? valueArg)
    {
        if (isWrite)
        {
            if (useNonGeneric)
            {
                return isDataContract
                    ? $"CoreXml.XmlSerializer.Serialize({inputArg}, {valueArg}, typeof({typeSyntaxText}), CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                    : $"CoreXml.XmlSerializer.Serialize({inputArg}, {valueArg}, typeof({typeSyntaxText}))";
            }

            return isDataContract
                ? $"CoreXml.XmlSerializer.Serialize<{typeSyntaxText}>({inputArg}, {valueArg}, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                : $"CoreXml.XmlSerializer.Serialize<{typeSyntaxText}>({inputArg}, {valueArg})";
        }

        if (useNonGeneric)
        {
            return isDataContract
                ? $"CoreXml.XmlSerializer.Deserialize({inputArg}, typeof({typeSyntaxText}), CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
                : $"CoreXml.XmlSerializer.Deserialize({inputArg}, typeof({typeSyntaxText}))";
        }

        return isDataContract
            ? $"CoreXml.XmlSerializer.Deserialize<{typeSyntaxText}>({inputArg}, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions())"
            : $"CoreXml.XmlSerializer.Deserialize<{typeSyntaxText}>({inputArg})";
    }

    private static string? TryExtractStringReaderArg(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
        {
            expression = paren.Expression;
        }

        if (expression is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } srCtor)
        {
            return srCtor.ArgumentList.Arguments[0].Expression.ToString();
        }

        return null;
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

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression("new CoreXml.Serialization.XmlSerializerNamespaces()")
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
        if (root is not CompilationUnitSyntax compilationUnit)
        {
            return document;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;
        string qualifiedCall;
        if (string.Equals(target, BclDomAndReaderMigrationAnalyzer.TargetXmlExpandedNameGet, StringComparison.Ordinal))
        {
            qualifiedCall = args.Count switch
            {
                1 => $"CoreXml.XmlExpandedName.Get({args[0].Expression.ToString()})",
                2 => $"CoreXml.XmlExpandedName.Get({args[0].Expression.ToString()}, {args[1].Expression.ToString()})",
                _ => string.Empty,
            };
        }
        else if (args.Count == 1)
        {
            string arg = args[0].Expression.ToString();
            qualifiedCall = target switch
            {
                BclDomAndReaderMigrationAnalyzer.TargetXmlElementNodeParse => $"CoreXml.Nodes.XmlElementNode.Parse({arg})",
                BclDomAndReaderMigrationAnalyzer.TargetXmlDocumentNodeParse => $"CoreXml.Nodes.XmlDocumentNode.Parse({arg})",
                BclDomAndReaderMigrationAnalyzer.TargetXmlNamespaceGet => $"CoreXml.XmlNamespace.Get({arg})",
                _ => string.Empty,
            };
        }
        else
        {
            qualifiedCall = string.Empty;
        }

        if (string.IsNullOrEmpty(qualifiedCall))
        {
            return document;
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(qualifiedCall)
            .WithTriviaFrom(invocation);
        return document.WithSyntaxRoot(compilationUnit.ReplaceNode(invocation, replacement));
    }

    private static async Task<Document> RewriteXmlDocumentLoadAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax compilationUnit
            || semanticModel is null
            || localDecl.Parent is not BlockSyntax block
            || localDecl.Declaration.Variables.Count != 1)
        {
            return document;
        }

        int idx = block.Statements.IndexOf(localDecl);
        if (idx < 0 || idx + 1 >= block.Statements.Count
            || block.Statements[idx + 1] is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax loadCall } loadStmt
            || loadCall.ArgumentList.Arguments.Count != 1)
        {
            return document;
        }

        VariableDeclaratorSyntax declarator = localDecl.Declaration.Variables[0];
        if (semanticModel.GetDeclaredSymbol(declarator, cancellationToken) is not ILocalSymbol localSymbol)
        {
            return document;
        }

        string localName = declarator.Identifier.ValueText;
        string loadArg = loadCall.ArgumentList.Arguments[0].Expression.ToString();
        var replacements = new Dictionary<SyntaxNode, SyntaxNode>();

        foreach (SyntaxNode descendant in block.DescendantNodes())
        {
            if (descendant is ConditionalAccessExpressionSyntax condAccess
                && IsDocumentElementAccess(condAccess.Expression, localSymbol, semanticModel, cancellationToken))
            {
                string? rewritten = TryRewriteDocumentElementTail(localName, condAccess.WhenNotNull);
                if (rewritten is not null)
                {
                    replacements[condAccess] = SyntaxFactory.ParseExpression(rewritten).WithTriviaFrom(condAccess);
                }
            }
            else if (descendant is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax invAccess } invExpr
                && IsDocumentElementAccess(invAccess.Expression, localSymbol, semanticModel, cancellationToken)
                && string.Equals(invAccess.Name.Identifier.ValueText, "GetAttribute", StringComparison.Ordinal)
                && invExpr.ArgumentList.Arguments.Count == 1)
            {
                string attrArg = invExpr.ArgumentList.Arguments[0].Expression.ToString();
                replacements[invExpr] = SyntaxFactory.ParseExpression($"{localName}.RootElement.GetAttribute({attrArg})").WithTriviaFrom(invExpr);
            }
            else if (descendant is MemberAccessExpressionSyntax memberAccess
                && memberAccess.Parent is not InvocationExpressionSyntax
                && IsDocumentElementAccess(memberAccess.Expression, localSymbol, semanticModel, cancellationToken))
            {
                string? rewrittenMember = memberAccess.Name.Identifier.ValueText switch
                {
                    "LocalName" => $"{localName}.RootElement.LocalName",
                    "NamespaceURI" => $"{localName}.RootElement.NamespaceUri",
                    "InnerText" => $"{localName}.RootElement.GetInnerText()",
                    _ => null,
                };
                if (rewrittenMember is not null)
                {
                    replacements[memberAccess] = SyntaxFactory.ParseExpression(rewrittenMember).WithTriviaFrom(memberAccess);
                }
            }
        }

        StatementSyntax parseStmt = SyntaxFactory.ParseStatement($"using var {localName} = CoreXml.Dom.XmlDocument.Parse({loadArg});")
            .WithLeadingTrivia(localDecl.GetLeadingTrivia())
            .WithTrailingTrivia(loadStmt.GetTrailingTrivia());

        CompilationUnitSyntax tracked = compilationUnit.TrackNodes(replacements.Keys.Append(localDecl).Append(loadStmt));
        foreach (KeyValuePair<SyntaxNode, SyntaxNode> entry in replacements)
        {
            SyntaxNode? current = tracked.GetCurrentNode(entry.Key);
            if (current is not null)
            {
                tracked = tracked.ReplaceNode(current, entry.Value);
            }
        }

        LocalDeclarationStatementSyntax? currentLocalDecl = tracked.GetCurrentNode(localDecl);
        if (currentLocalDecl is not null)
        {
            tracked = tracked.ReplaceNode(currentLocalDecl, parseStmt);
        }

        ExpressionStatementSyntax? currentLoadStmt = tracked.GetCurrentNode(loadStmt);
        if (currentLoadStmt is not null)
        {
            bool loadHasSignificantTrivia = currentLoadStmt.GetLeadingTrivia().Any(static t =>
                t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia) || t.IsDirective);
            SyntaxRemoveOptions loadRemoveOptions = loadHasSignificantTrivia
                ? SyntaxRemoveOptions.KeepLeadingTrivia
                : SyntaxRemoveOptions.KeepNoTrivia;
            tracked = tracked.RemoveNode(currentLoadStmt, loadRemoveOptions) ?? tracked;
        }

        return document.WithSyntaxRoot(tracked);
    }

    private static bool IsDocumentElementAccess(
        ExpressionSyntax expr,
        ILocalSymbol localSymbol,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        while (expr is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax)
        {
            if (expr is ParenthesizedExpressionSyntax paren)
            {
                expr = paren.Expression;
            }
            else if (expr is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                expr = postfix.Operand;
            }
            else
            {
                break;
            }
        }

        return expr is MemberAccessExpressionSyntax access
            && string.Equals(access.Name.Identifier.ValueText, "DocumentElement", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(access.Expression, cancellationToken).Symbol, localSymbol);
    }

    private static string? TryRewriteDocumentElementTail(string localName, ExpressionSyntax whenNotNull) =>
        whenNotNull switch
        {
            InvocationExpressionSyntax
            {
                Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "GetAttribute" },
                ArgumentList.Arguments.Count: 1
            } inv => $"{localName}.RootElement.GetAttribute({inv.ArgumentList.Arguments[0].Expression.ToString()})",
            MemberBindingExpressionSyntax { Name.Identifier.ValueText: "LocalName" } => $"{localName}.RootElement.LocalName",
            MemberBindingExpressionSyntax { Name.Identifier.ValueText: "NamespaceURI" } => $"{localName}.RootElement.NamespaceUri",
            MemberBindingExpressionSyntax { Name.Identifier.ValueText: "InnerText" } => $"{localName}.RootElement.GetInnerText()",
            _ => null,
        };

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
