using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.SvgAndTrivia;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.CodeFixes.SvgAndTrivia;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SvgAndTriviaCodeFixProvider))]
[Shared]
public sealed class SvgAndTriviaCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UncachedOrDecodedSvgSanitizer,
        DiagnosticIds.RawXmlInjectionRisk,
        DiagnosticIds.TriviaUtf8FastPath,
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
            case DiagnosticIds.UncachedOrDecodedSvgSanitizer:
                await RegisterSvgSanitizerFixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.RawXmlInjectionRisk:
                await RegisterRawXmlFixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.TriviaUtf8FastPath:
                RegisterTriviaFastPathFix(context, diagnostic, node);
                break;
        }
    }

    private static async Task RegisterSvgSanitizerFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!diagnostic.Properties.TryGetValue(SvgSanitizerAnalyzer.FixKindProperty, out string? fixKind))
        {
            return;
        }

        if (string.Equals(fixKind, SvgSanitizerAnalyzer.FixKindHoistSanitizer, StringComparison.Ordinal))
        {
            BaseObjectCreationExpressionSyntax? creation = node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>();
            TypeDeclarationSyntax? containingType = creation?.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (creation is null || containingType is null || containingType is InterfaceDeclarationSyntax)
            {
                return;
            }

            SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            INamedTypeSymbol? containingTypeSymbol = model?.GetDeclaredSymbol(containingType, context.CancellationToken);
            if (model is null || !CanSafelyHoistCreation(creation, model, containingTypeSymbol, context.CancellationToken))
            {
                return;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Cache in static readonly SvgSanitizer field",
                    ct => HoistSanitizerAsync(context.Document, creation, containingType, ct),
                    equivalenceKey: "CacheSvgSanitizer"),
                diagnostic);
            return;
        }

        if (string.Equals(fixKind, SvgSanitizerAnalyzer.FixKindAvoidUtf8GetString, StringComparison.Ordinal))
        {
            InvocationExpressionSyntax? outerCall = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (outerCall is null
                || outerCall.ArgumentList.Arguments.Count < 1
                || outerCall.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax getStringCall
                || getStringCall.ArgumentList.Arguments.Count != 1)
            {
                return;
            }

            SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
            if (model is null || !CanChangeSanitizeReturnToByteArray(outerCall, model, context.CancellationToken))
            {
                return;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Pass UTF-8 bytes directly",
                    ct => AvoidUtf8GetStringAsync(context.Document, outerCall.ArgumentList.Arguments[0], getStringCall, "svg", "utf8Svg", ct),
                    equivalenceKey: "SvgSanitizerAvoidUtf8GetString"),
                diagnostic);
        }
    }

    private static async Task RegisterRawXmlFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!diagnostic.Properties.TryGetValue(TriviaAndLocalizationAnalyzer.FixKindProperty, out string? fixKind))
        {
            return;
        }

        switch (fixKind)
        {
            case TriviaAndLocalizationAnalyzer.FixKindUseUtf8XmlWriter:
            {
                ArgumentSyntax? rawArg = node.FirstAncestorOrSelf<ArgumentSyntax>();
                if (rawArg is null)
                {
                    return;
                }

                if (!TryExtractSimpleWrappedElement(rawArg.Expression, out string? tagName, out ExpressionSyntax? innerExpr))
                {
                    return;
                }

                SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
                if (model is null)
                {
                    return;
                }

                TypeInfo innerTypeInfo = model.GetTypeInfo(innerExpr!, context.CancellationToken);
                ITypeSymbol? innerType = innerTypeInfo.Type;
                string exprText = innerExpr!.WithoutTrivia().ToString();
                string valueText;
                if (innerType is not null && innerType.SpecialType == SpecialType.System_String)
                {
                    valueText = innerTypeInfo.Nullability.FlowState == NullableFlowState.NotNull
                        ? exprText
                        : $"(({exprText}) ?? string.Empty)";
                }
                else if (innerType is not null
                    && innerType.IsValueType
                    && innerType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                {
                    valueText = $"({exprText}).ToString()";
                }
                else
                {
                    valueText = $"(({exprText})?.ToString() ?? string.Empty)";
                }

                string writerParamName = ChooseUniqueWriterParamName(model, rawArg.SpanStart);

                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Use auto-escaping Action<Utf8XmlWriter> overload",
                        ct => RewriteToUtf8XmlWriterAsync(context.Document, rawArg, tagName!, valueText, writerParamName, ct),
                        equivalenceKey: "UseUtf8XmlWriter"),
                    diagnostic);
                break;
            }

            case TriviaAndLocalizationAnalyzer.FixKindUseSetTargetText:
            {
                ArgumentSyntax? rawArg = node.FirstAncestorOrSelf<ArgumentSyntax>();
                InvocationExpressionSyntax? invocation = rawArg?.FirstAncestorOrSelf<InvocationExpressionSyntax>();
                if (rawArg is null || invocation?.Expression is not MemberAccessExpressionSyntax ma)
                {
                    return;
                }

                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Use 'SetTargetText'",
                        ct => RewriteSetTargetRawXmlAsync(context.Document, invocation, ma, rawArg, ct),
                        equivalenceKey: "UseSetTargetText"),
                    diagnostic);
                break;
            }

            case TriviaAndLocalizationAnalyzer.FixKindUseSetString:
            {
                ArgumentSyntax? rawArg = node.FirstAncestorOrSelf<ArgumentSyntax>();
                InvocationExpressionSyntax? invocation = rawArg?.FirstAncestorOrSelf<InvocationExpressionSyntax>();
                if (rawArg is null || invocation?.Expression is not MemberAccessExpressionSyntax ma)
                {
                    return;
                }

                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Use 'SetString'",
                        ct => RewriteSetStringWithPlaceholdersAsync(context.Document, invocation, ma, rawArg, ct),
                        equivalenceKey: "UseSetString"),
                    diagnostic);
                break;
            }

            case TriviaAndLocalizationAnalyzer.FixKindEnableEscape:
            {
                ArgumentSyntax? escapeArg = node.FirstAncestorOrSelf<ArgumentSyntax>();
                if (escapeArg is null)
                {
                    return;
                }

                context.RegisterCodeFix(
                    CodeAction.Create(
                        "Set 'escape' to true",
                        ct => ReplaceExpressionAsync(
                            context.Document,
                            escapeArg.Expression,
                            SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression).WithTriviaFrom(escapeArg.Expression),
                            ct),
                        equivalenceKey: "EnableAndroidEscape"),
                    diagnostic);
                break;
            }
        }
    }

    private static void RegisterTriviaFastPathFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!diagnostic.Properties.TryGetValue(TriviaAndLocalizationAnalyzer.FixKindProperty, out string? fixKind))
        {
            return;
        }

        if (string.Equals(fixKind, TriviaAndLocalizationAnalyzer.FixKindAvoidUtf8GetString, StringComparison.Ordinal))
        {
            InvocationExpressionSyntax? outerCall = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (outerCall is null
                || outerCall.ArgumentList.Arguments.Count < 1
                || outerCall.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax getStringCall
                || getStringCall.ArgumentList.Arguments.Count != 1)
            {
                return;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Pass UTF-8 bytes directly",
                    ct => AvoidUtf8GetStringAsync(context.Document, outerCall.ArgumentList.Arguments[0], getStringCall, "xml", "utf8Xml", ct),
                    equivalenceKey: "TriviaAvoidUtf8GetString"),
                diagnostic);
            return;
        }

        if (string.Equals(fixKind, TriviaAndLocalizationAnalyzer.FixKindUseUtf8GetAttribute, StringComparison.Ordinal))
        {
            if (!SupportsUtf8StringLiterals(node.SyntaxTree))
            {
                return;
            }

            InvocationExpressionSyntax? invocation = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocation is null
                || invocation.ArgumentList.Arguments.Count != 1
                || invocation.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax lit
                || !lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                return;
            }

            ArgumentSyntax arg = invocation.ArgumentList.Arguments[0];
            ExpressionSyntax utf8Lit = SyntaxFactory.ParseExpression(lit.Token.Text + "u8").WithTriviaFrom(lit);
            ArgumentSyntax updatedArg = arg.WithExpression(utf8Lit);
            if (arg.NameColon is { Name.Identifier.ValueText: "name" })
            {
                updatedArg = updatedArg.WithNameColon(
                    arg.NameColon.WithName(SyntaxFactory.IdentifierName("utf8Name").WithTriviaFrom(arg.NameColon.Name)));
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Use UTF-8 string literal (...u8)",
                    ct => ReplaceNodeAsync(context.Document, arg, updatedArg, ct),
                    equivalenceKey: "UseUtf8GetAttribute"),
                diagnostic);
        }
    }

    private static bool CanSafelyHoistCreation(
        BaseObjectCreationExpressionSyntax creation,
        SemanticModel model,
        INamedTypeSymbol? containingTypeSymbol,
        CancellationToken cancellationToken)
    {
        foreach (IdentifierNameSyntax id in creation.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Parent is AssignmentExpressionSyntax assign && ReferenceEquals(assign.Left, id))
            {
                continue;
            }

            ISymbol? sym = model.GetSymbolInfo(id, cancellationToken).Symbol;
            if (sym is ILocalSymbol or IParameterSymbol)
            {
                return false;
            }

            if (sym is IFieldSymbol field)
            {
                if (!field.IsStatic
                    || (containingTypeSymbol is not null && !field.IsConst && SymbolEqualityComparer.Default.Equals(field.ContainingType, containingTypeSymbol)))
                {
                    return false;
                }
            }
            else if (sym is IPropertySymbol or IMethodSymbol)
            {
                if (!sym.IsStatic
                    || (containingTypeSymbol is not null && SymbolEqualityComparer.Default.Equals(sym.ContainingType, containingTypeSymbol)))
                {
                    return false;
                }
            }
        }

        if (creation.DescendantNodes().Any(static n => n is ThisExpressionSyntax or BaseExpressionSyntax))
        {
            return false;
        }

        return true;
    }

    private static async Task<Document> HoistSanitizerAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        TypeDeclarationSyntax containingType,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        string typeName = CodeFixHelper.IsNameInScope(model!, containingType.SpanStart, "SvgSanitizer", "System.Text.Xml.Svg.Sanitizer.SvgSanitizer")
            ? "SvgSanitizer"
            : "System.Text.Xml.Svg.Sanitizer.SvgSanitizer";

        string fieldName = ChooseUniqueFieldName(containingType, "s_sanitizer");
        string memberIndent = GetMemberIndent(containingType);
        string fieldSource = $"{memberIndent}private static readonly {typeName} {fieldName} = {creation.WithoutTrivia().ToFullString()};\n";
        MemberDeclarationSyntax fieldDecl = SyntaxFactory.ParseMemberDeclaration(fieldSource)!;

        var replacement = SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(creation);
        TypeDeclarationSyntax updatedType = containingType.ReplaceNode(creation, replacement);
        updatedType = updatedType.WithMembers(updatedType.Members.Insert(0, fieldDecl));
        return document.WithSyntaxRoot(root.ReplaceNode(containingType, updatedType));
    }

    private static bool CanChangeSanitizeReturnToByteArray(
        InvocationExpressionSyntax outerCall,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (outerCall.Parent is ExpressionStatementSyntax)
        {
            return true;
        }

        if (outerCall.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_" } })
        {
            return true;
        }

        if (outerCall.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
            && declarator.Parent is VariableDeclarationSyntax { Type.IsVar: true })
        {
            ISymbol? localSym = model.GetDeclaredSymbol(declarator, cancellationToken);
            BlockSyntax? enclosingBlock = declarator.FirstAncestorOrSelf<BlockSyntax>();
            if (localSym is ILocalSymbol && enclosingBlock is not null)
            {
                foreach (IdentifierNameSyntax id in enclosingBlock.DescendantNodes().OfType<IdentifierNameSyntax>())
                {
                    if (!string.Equals(id.Identifier.ValueText, declarator.Identifier.ValueText, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id, cancellationToken).Symbol, localSym))
                    {
                        continue;
                    }

                    return false;
                }

                return true;
            }
        }

        return false;
    }

    private static async Task<Document> AvoidUtf8GetStringAsync(
        Document document,
        ArgumentSyntax outerArg,
        InvocationExpressionSyntax getStringCall,
        string oldParamName,
        string newParamName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax bytesExpr = getStringCall.ArgumentList.Arguments[0].Expression.WithoutTrivia().WithTriviaFrom(getStringCall);
        if (outerArg.NameColon is { Name.Identifier.ValueText: var actualName }
            && string.Equals(actualName, oldParamName, StringComparison.Ordinal))
        {
            ArgumentSyntax updatedArg = outerArg
                .WithNameColon(outerArg.NameColon.WithName(SyntaxFactory.IdentifierName(newParamName).WithTriviaFrom(outerArg.NameColon.Name)))
                .WithExpression(bytesExpr);
            return document.WithSyntaxRoot(root.ReplaceNode(outerArg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(getStringCall, bytesExpr));
    }

    private static bool TryExtractSimpleWrappedElement(
        ExpressionSyntax expr,
        out string? tagName,
        out ExpressionSyntax? innerExpr)
    {
        tagName = null;
        innerExpr = null;

        if (expr is InterpolatedStringExpressionSyntax interpolated
            && interpolated.Contents.Count == 3
            && interpolated.Contents[0] is InterpolatedStringTextSyntax openText
            && interpolated.Contents[1] is InterpolationSyntax { AlignmentClause: null, FormatClause: null } interpolation
            && interpolated.Contents[2] is InterpolatedStringTextSyntax closeText)
        {
            if (TryMatchMatchingTagPair(openText.TextToken.ValueText, closeText.TextToken.ValueText, out tagName))
            {
                innerExpr = interpolation.Expression;
                return true;
            }
        }

        if (expr is BinaryExpressionSyntax outerAdd
            && outerAdd.IsKind(SyntaxKind.AddExpression)
            && outerAdd.Left is BinaryExpressionSyntax innerAdd
            && innerAdd.IsKind(SyntaxKind.AddExpression)
            && innerAdd.Left is LiteralExpressionSyntax openLit
            && openLit.IsKind(SyntaxKind.StringLiteralExpression)
            && outerAdd.Right is LiteralExpressionSyntax closeLit
            && closeLit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            if (TryMatchMatchingTagPair(openLit.Token.ValueText, closeLit.Token.ValueText, out tagName))
            {
                innerExpr = innerAdd.Right;
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchMatchingTagPair(string openText, string closeText, out string? tagName)
    {
        tagName = null;
        if (openText.Length < 3 || closeText.Length < 4)
        {
            return false;
        }

        if (openText[0] != '<' || openText[openText.Length - 1] != '>')
        {
            return false;
        }

        if (closeText[0] != '<' || closeText[1] != '/' || closeText[closeText.Length - 1] != '>')
        {
            return false;
        }

        string openTag = openText.Substring(1, openText.Length - 2);
        string closeTag = closeText.Substring(2, closeText.Length - 3);
        if (!string.Equals(openTag, closeTag, StringComparison.Ordinal))
        {
            return false;
        }

        int colonIdx = openTag.IndexOf(':');
        if (colonIdx >= 0)
        {
            if (openTag.IndexOf(':', colonIdx + 1) >= 0)
            {
                return false;
            }

            string prefix = openTag.Substring(0, colonIdx);
            string local = openTag.Substring(colonIdx + 1);
            if (!XmlNameValidator.IsValidNCName(prefix) || !XmlNameValidator.IsValidNCName(local))
            {
                return false;
            }
        }
        else if (!XmlNameValidator.IsValidNCName(openTag))
        {
            return false;
        }

        tagName = openTag;
        return true;
    }

    private static async Task<Document> RewriteToUtf8XmlWriterAsync(
        Document document,
        ArgumentSyntax rawArg,
        string tagName,
        string valueText,
        string writerParamName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        string escapedTag = SymbolDisplay.FormatLiteral(tagName, quote: true);
        ExpressionSyntax lambda = SyntaxFactory.ParseExpression(
            $"{writerParamName} => {{ {writerParamName}.StartElement({escapedTag}); {writerParamName}.Text({valueText}); {writerParamName}.FullEndElement(); }}")
            .WithTriviaFrom(rawArg.Expression);

        ArgumentSyntax updatedArg = rawArg.WithExpression(lambda);
        if (rawArg.NameColon is { Name.Identifier.ValueText: "rawXmlFragment" })
        {
            updatedArg = updatedArg.WithNameColon(
                rawArg.NameColon.WithName(SyntaxFactory.IdentifierName("writeFragment").WithTriviaFrom(rawArg.NameColon.Name)));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(rawArg, updatedArg));
    }

    private static string ChooseUniqueWriterParamName(SemanticModel model, int position)
    {
        var used = new HashSet<string>(
            model.LookupSymbols(position).Select(static s => s.Name),
            StringComparer.Ordinal);
        if (!used.Contains("writer"))
        {
            return "writer";
        }

        if (!used.Contains("xmlWriter"))
        {
            return "xmlWriter";
        }

        for (int i = 2; ; i++)
        {
            string candidate = "w" + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static async Task<Document> RewriteSetTargetRawXmlAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        MemberAccessExpressionSyntax ma,
        ArgumentSyntax rawArg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ArgumentSyntax updatedArg = rawArg;
        if (rawArg.NameColon is { Name.Identifier.ValueText: "targetInnerXml" })
        {
            updatedArg = rawArg.WithNameColon(
                rawArg.NameColon.WithName(SyntaxFactory.IdentifierName("targetText").WithTriviaFrom(rawArg.NameColon.Name)));
        }

        InvocationExpressionSyntax updatedInv = invocation
            .ReplaceNode(rawArg, updatedArg)
            .WithExpression(ma.WithName(SyntaxFactory.IdentifierName("SetTargetText").WithTriviaFrom(ma.Name)));

        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updatedInv));
    }

    private static async Task<Document> RewriteSetStringWithPlaceholdersAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        MemberAccessExpressionSyntax ma,
        ArgumentSyntax rawArg,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;
        var newArgs = new List<ArgumentSyntax>(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            ArgumentSyntax current = args[i];
            if (ReferenceEquals(current, rawArg) && current.NameColon is { Name.Identifier.ValueText: "rawInnerXml" })
            {
                current = current.WithNameColon(
                    current.NameColon.WithName(SyntaxFactory.IdentifierName("text").WithTriviaFrom(current.NameColon.Name)));
            }
            else if (i == 2 && current.NameColon is null)
            {
                current = current.WithNameColon(
                    SyntaxFactory.NameColon("translatable").WithTrailingTrivia(SyntaxFactory.Space));
            }

            newArgs.Add(current);
        }

        InvocationExpressionSyntax updatedInv = invocation
            .WithExpression(ma.WithName(SyntaxFactory.IdentifierName("SetString").WithTriviaFrom(ma.Name)))
            .WithArgumentList(invocation.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(newArgs, args.GetSeparators())));

        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updatedInv));
    }

    private static async Task<Document> ReplaceExpressionAsync(
        Document document,
        ExpressionSyntax oldExpr,
        ExpressionSyntax newExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        return root is null ? document : document.WithSyntaxRoot(root.ReplaceNode(oldExpr, newExpr));
    }

    private static async Task<Document> ReplaceNodeAsync(
        Document document,
        SyntaxNode oldNode,
        SyntaxNode newNode,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        return root is null ? document : document.WithSyntaxRoot(root.ReplaceNode(oldNode, newNode));
    }

    private static bool SupportsUtf8StringLiterals(SyntaxTree tree) =>
        tree.Options is CSharpParseOptions { LanguageVersion: >= LanguageVersion.CSharp11 };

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

    private static string GetMemberIndent(TypeDeclarationSyntax typeDecl)
    {
        if (typeDecl.Members.Count > 0)
        {
            foreach (SyntaxTrivia trivia in typeDecl.Members[0].GetLeadingTrivia())
            {
                if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    return trivia.ToFullString();
                }
            }
        }

        return "    ";
    }
}
