using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.Core;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CorePerformanceCodeFixProvider))]
[Shared]
public sealed class CorePerformanceCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.UncachedXmlSerializerOptions,
        DiagnosticIds.PreferSerializerContextOverload,
        DiagnosticIds.PassSerializerContextDirectly,
        DiagnosticIds.UseSerializeToUtf8Bytes,
        DiagnosticIds.AvoidUtf8StringDecodeBeforeParse,
        DiagnosticIds.UseAllocationFreeUtf8Equals,
        DiagnosticIds.AvoidUtf16TagInWriterLoop,
        DiagnosticIds.PreferHttpPipesOverBodyStreams,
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
            case DiagnosticIds.UncachedXmlSerializerOptions:
                await RegisterHoistOptionsFixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.PreferSerializerContextOverload:
                await RegisterPassContextFixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.PassSerializerContextDirectly:
                RegisterUnwrapTypeInfoResolverFix(context, diagnostic, node);
                break;

            case DiagnosticIds.UseSerializeToUtf8Bytes:
                RegisterSerializeToUtf8BytesFix(context, diagnostic, node);
                break;

            case DiagnosticIds.AvoidUtf8StringDecodeBeforeParse:
                RegisterAvoidUtf8GetStringFix(context, diagnostic, node);
                break;

            case DiagnosticIds.UseAllocationFreeUtf8Equals:
                await RegisterUtf8EqualsFixAsync(context, diagnostic, node).ConfigureAwait(false);
                break;

            case DiagnosticIds.AvoidUtf16TagInWriterLoop:
                RegisterStartElementUtf8Fix(context, diagnostic, node);
                break;

            case DiagnosticIds.PreferHttpPipesOverBodyStreams:
                RegisterHttpPipeFix(context, diagnostic, node);
                break;
        }
    }

    private static async Task RegisterHoistOptionsFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        BaseObjectCreationExpressionSyntax? creation = node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>();
        TypeDeclarationSyntax? containingType = creation?.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        if (creation is null
            || containingType is null
            || containingType is InterfaceDeclarationSyntax)
        {
            return;
        }

        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (model is null || !CanSafelyHoistCreation(creation, model, context.CancellationToken))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Cache in static readonly XmlSerializerOptions field",
                ct => HoistOptionsAsync(context.Document, creation, containingType, ct),
                equivalenceKey: "CacheXmlSerializerOptions"),
            diagnostic);
    }

    private static bool CanSafelyHoistCreation(
        BaseObjectCreationExpressionSyntax creation,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        // Do not hoist if directly returned from a method/property (caller might mutate the returned instance)
        if (creation.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax)
        {
            return false;
        }

        // If assigned to a local variable, verify the local is never mutated or returned
        if (creation.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator })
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

                    // Reject post-init mutation (opts.Prop = ..., opts.Converters.Add(...)) or returning the local
                    if (id.Parent is ReturnStatementSyntax)
                    {
                        return false;
                    }

                    if (id.Parent is MemberAccessExpressionSyntax ma)
                    {
                        if (ma.Parent is AssignmentExpressionSyntax assign && ReferenceEquals(assign.Left, ma))
                        {
                            return false;
                        }

                        if (string.Equals(ma.Name.Identifier.ValueText, "Converters", StringComparison.Ordinal)
                            || string.Equals(ma.Name.Identifier.ValueText, "Namespaces", StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                }
            }
        }

        // Only hoist if the creation has no references to local variables, parameters, or instance members
        foreach (IdentifierNameSyntax id in creation.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Parent is AssignmentExpressionSyntax assign && ReferenceEquals(assign.Left, id))
            {
                continue;
            }

            ISymbol? sym = model.GetSymbolInfo(id, cancellationToken).Symbol;
            if (sym is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol)
            {
                return false;
            }

            if (sym is IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false } or IMethodSymbol { IsStatic: false })
            {
                return false;
            }
        }

        return !creation.DescendantNodes().Any(static n => n is ThisExpressionSyntax or BaseExpressionSyntax);
    }

    private static async Task<Document> HoistOptionsAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        TypeDeclarationSyntax containingType,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        string optionsTypeName = ResolveTypeNameForPosition(
            model,
            containingType.SpanStart,
            "XmlSerializerOptions",
            "System.Text.Xml.XmlSerializerOptions");

        string fieldName = ChooseUniqueFieldName(containingType, "s_xmlSerializerOptions");
        ExpressionSyntax initExpr = creation is ImplicitObjectCreationExpressionSyntax
            ? SyntaxFactory.ObjectCreationExpression(SyntaxFactory.ParseTypeName(optionsTypeName))
                .WithArgumentList(creation.ArgumentList)
                .WithInitializer(creation.Initializer)
                .NormalizeWhitespace()
            : creation.WithoutTrivia();

        string indent = GetMemberIndent(containingType);
        FieldDeclarationSyntax fieldDecl = (FieldDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"{indent}private static readonly {optionsTypeName} {fieldName} = {initExpr.ToFullString()};\n")!;

        TypeDeclarationSyntax updatedType = containingType
            .ReplaceNode(creation, SyntaxFactory.IdentifierName(fieldName).WithTriviaFrom(creation));

        updatedType = updatedType.WithMembers(updatedType.Members.Insert(0, fieldDecl));
        return document.WithSyntaxRoot(root.ReplaceNode(containingType, updatedType));
    }

    private static async Task RegisterPassContextFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.ContextFullNameProperty, out string? ctxFullName)
            || !diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.ContextShortNameProperty, out string? ctxShortName)
            || string.IsNullOrEmpty(ctxFullName)
            || string.IsNullOrEmpty(ctxShortName))
        {
            return;
        }

        InvocationExpressionSyntax? invocation = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null)
        {
            return;
        }

        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        string resolvedTypeName = ResolveTypeNameForPosition(model, invocation.SpanStart, ctxShortName!, ctxFullName!);

        int? explicitOptionsIndex = null;
        if (diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.OptionsArgIndexProperty, out string? idxStr)
            && int.TryParse(idxStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedIdx))
        {
            explicitOptionsIndex = parsedIdx;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Pass '{resolvedTypeName}.Default'",
                ct => PassContextAsync(context.Document, invocation, resolvedTypeName, explicitOptionsIndex, ct),
                equivalenceKey: "PassSerializerContext_" + ctxFullName),
            diagnostic);
    }

    private static async Task<Document> PassContextAsync(
        Document document,
        InvocationExpressionSyntax invocation,
        string resolvedTypeName,
        int? explicitOptionsIndex,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ArgumentSyntax ctxArg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression(resolvedTypeName + ".Default"));
        SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;

        if (explicitOptionsIndex.HasValue && explicitOptionsIndex.Value >= 0 && explicitOptionsIndex.Value < args.Count)
        {
            ArgumentSyntax oldArg = args[explicitOptionsIndex.Value];
            args = args.Replace(oldArg, ctxArg.WithTriviaFrom(oldArg));
        }
        else
        {
            args = args.Add(ctxArg.WithLeadingTrivia(SyntaxFactory.Space));
        }

        InvocationExpressionSyntax updated = invocation.WithArgumentList(invocation.ArgumentList.WithArguments(args));
        return document.WithSyntaxRoot(root.ReplaceNode(invocation, updated));
    }

    private static void RegisterUnwrapTypeInfoResolverFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        BaseObjectCreationExpressionSyntax? creation = node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>();
        if (creation?.Initializer is not { Expressions.Count: 1 }
            || creation.Initializer.Expressions[0] is not AssignmentExpressionSyntax assign)
        {
            return;
        }

        ExpressionSyntax contextExpr = assign.Right;
        context.RegisterCodeFix(
            CodeAction.Create(
                $"Pass '{contextExpr.ToString()}' directly",
                ct => UnwrapTypeInfoResolverAsync(context.Document, creation, contextExpr, ct),
                equivalenceKey: "PassContextDirectly"),
            diagnostic);
    }

    private static async Task<Document> UnwrapTypeInfoResolverAsync(
        Document document,
        BaseObjectCreationExpressionSyntax creation,
        ExpressionSyntax contextExpr,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax newExpr = contextExpr.WithoutTrivia().WithTriviaFrom(creation);
        if (creation.Parent is ArgumentSyntax arg && arg.NameColon is { Name.Identifier.ValueText: "options" })
        {
            ArgumentSyntax updatedArg = arg
                .WithNameColon(arg.NameColon.WithName(SyntaxFactory.IdentifierName("context").WithTriviaFrom(arg.NameColon.Name)))
                .WithExpression(newExpr);
            return document.WithSyntaxRoot(root.ReplaceNode(arg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(creation, newExpr));
    }

    private static void RegisterSerializeToUtf8BytesFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        InvocationExpressionSyntax? outerGetBytes = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (outerGetBytes is null
            || outerGetBytes.ArgumentList.Arguments.Count != 1
            || outerGetBytes.ArgumentList.Arguments[0].Expression is not InvocationExpressionSyntax innerSerialize
            || innerSerialize.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return;
        }

        SimpleNameSyntax newName = memberAccess.Name is GenericNameSyntax generic
            ? generic.WithIdentifier(SyntaxFactory.Identifier("SerializeToUtf8Bytes"))
            : SyntaxFactory.IdentifierName("SerializeToUtf8Bytes");

        InvocationExpressionSyntax replacement = innerSerialize
            .WithExpression(memberAccess.WithName(newName))
            .WithTriviaFrom(outerGetBytes);

        context.RegisterCodeFix(
            CodeAction.Create(
                "Use XmlSerializer.SerializeToUtf8Bytes(...)",
                ct => ReplaceNodeAsync(context.Document, outerGetBytes, replacement, ct),
                equivalenceKey: "UseSerializeToUtf8Bytes"),
            diagnostic);
    }

    private static void RegisterAvoidUtf8GetStringFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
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
                ct => AvoidUtf8GetStringAsync(context.Document, outerCall.ArgumentList.Arguments[0], getStringCall, ct),
                equivalenceKey: "AvoidUtf8GetString"),
            diagnostic);
    }

    private static async Task<Document> AvoidUtf8GetStringAsync(
        Document document,
        ArgumentSyntax outerArg,
        InvocationExpressionSyntax getStringCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax bytesExpr = getStringCall.ArgumentList.Arguments[0].Expression.WithoutTrivia().WithTriviaFrom(getStringCall);
        if (outerArg.NameColon is { Name.Identifier.ValueText: "xml" })
        {
            ArgumentSyntax updatedArg = outerArg
                .WithNameColon(outerArg.NameColon.WithName(SyntaxFactory.IdentifierName("utf8Xml").WithTriviaFrom(outerArg.NameColon.Name)))
                .WithExpression(bytesExpr);
            return document.WithSyntaxRoot(root.ReplaceNode(outerArg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(getStringCall, bytesExpr));
    }

    private static async Task RegisterUtf8EqualsFixAsync(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!SupportsUtf8StringLiterals(node.SyntaxTree))
        {
            return;
        }

        if (!diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.ReplacementMethodProperty, out string? helperMethod)
            || string.IsNullOrEmpty(helperMethod))
        {
            return;
        }

        bool isNegated = diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.NegateProperty, out string? neg)
            && string.Equals(neg, "true", StringComparison.Ordinal);

        ExpressionSyntax? targetExpr = node is BinaryExpressionSyntax or InvocationExpressionSyntax
            ? (ExpressionSyntax)node
            : node.Ancestors().OfType<ExpressionSyntax>().FirstOrDefault(static n => n is BinaryExpressionSyntax or InvocationExpressionSyntax);
        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (targetExpr is null || model is null)
        {
            return;
        }

        if (!TryExtractUtf8EqualsParts(targetExpr, model, context.CancellationToken, out ExpressionSyntax? receiver, out LiteralExpressionSyntax? literal)
            || !IsValidUtf8StringLiteral(literal!))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Use {helperMethod}(\"...\"u8)",
                ct => RewriteUtf8EqualsAsync(context.Document, targetExpr, receiver!, literal!, helperMethod!, isNegated, ct),
                equivalenceKey: "UseUtf8Equals_" + helperMethod),
            diagnostic);
    }

    private static bool TryExtractUtf8EqualsParts(
        ExpressionSyntax targetExpr,
        SemanticModel model,
        CancellationToken cancellationToken,
        out ExpressionSyntax? receiver,
        out LiteralExpressionSyntax? stringLiteral)
    {
        receiver = null;
        stringLiteral = null;

        ExpressionSyntax? left = null;
        ExpressionSyntax? right = null;
        if (targetExpr is BinaryExpressionSyntax bin)
        {
            left = bin.Left;
            right = bin.Right;
        }
        else if (targetExpr is InvocationExpressionSyntax inv)
        {
            IMethodSymbol? sym = model.GetSymbolInfo(inv, cancellationToken).Symbol as IMethodSymbol;
            if (sym is not null && sym.IsStatic && inv.ArgumentList.Arguments.Count is 2 or 3)
            {
                left = inv.ArgumentList.Arguments[0].Expression;
                right = inv.ArgumentList.Arguments[1].Expression;
            }
            else if (sym is not null && !sym.IsStatic && inv.Expression is MemberAccessExpressionSyntax ma && inv.ArgumentList.Arguments.Count is 1 or 2)
            {
                left = ma.Expression;
                right = inv.ArgumentList.Arguments[0].Expression;
            }
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (right is LiteralExpressionSyntax litR && litR.IsKind(SyntaxKind.StringLiteralExpression))
        {
            receiver = ExtractViewOrReaderReceiver(left);
            stringLiteral = litR;
        }
        else if (left is LiteralExpressionSyntax litL && litL.IsKind(SyntaxKind.StringLiteralExpression))
        {
            receiver = ExtractViewOrReaderReceiver(right);
            stringLiteral = litL;
        }

        return receiver is not null && stringLiteral is not null;
    }

    private static async Task<Document> RewriteUtf8EqualsAsync(
        Document document,
        ExpressionSyntax targetExpr,
        ExpressionSyntax receiver,
        LiteralExpressionSyntax stringLiteral,
        string helperMethod,
        bool isNegated,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax utf8Lit = SyntaxFactory.ParseExpression(stringLiteral.Token.Text + "u8");
        ExpressionSyntax call = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                receiver.WithoutTrivia(),
                SyntaxFactory.IdentifierName(helperMethod)),
            SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(utf8Lit))));

        if (isNegated)
        {
            call = SyntaxFactory.PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, call);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(targetExpr, call.WithTriviaFrom(targetExpr)));
    }

    private static ExpressionSyntax? ExtractViewOrReaderReceiver(ExpressionSyntax expr) =>
        expr switch
        {
            MemberAccessExpressionSyntax ma => ma.Expression,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma } => ma.Expression,
            _ => null,
        };

    private static void RegisterStartElementUtf8Fix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!SupportsUtf8StringLiterals(node.SyntaxTree))
        {
            return;
        }

        if (!diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.ReplacementMethodProperty, out string? replacementMethod)
            || !string.Equals(replacementMethod, "StartElementUtf8", StringComparison.Ordinal))
        {
            return;
        }

        InvocationExpressionSyntax? invocation = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null
            || invocation.Expression is not MemberAccessExpressionSyntax ma
            || invocation.ArgumentList.Arguments.Count != 1
            || invocation.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax lit
            || !IsValidUtf8StringLiteral(lit))
        {
            return;
        }

        ExpressionSyntax utf8Lit = SyntaxFactory.ParseExpression(lit.Token.Text + "u8");
        InvocationExpressionSyntax replacement = invocation
            .WithExpression(ma.WithName(SyntaxFactory.IdentifierName("StartElementUtf8")))
            .WithArgumentList(SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(utf8Lit))))
            .WithTriviaFrom(invocation);

        context.RegisterCodeFix(
            CodeAction.Create(
                "Use StartElementUtf8(...u8)",
                ct => ReplaceNodeAsync(context.Document, invocation, replacement, ct),
                equivalenceKey: "UseStartElementUtf8"),
            diagnostic);
    }

    private static void RegisterHttpPipeFix(CodeFixContext context, Diagnostic diagnostic, SyntaxNode node)
    {
        if (!diagnostic.Properties.TryGetValue(CorePerformanceAnalyzer.PipeMemberProperty, out string? pipeMember)
            || string.IsNullOrEmpty(pipeMember))
        {
            return;
        }

        // Only match the exact Body expression inside the diagnostic span (MemberAccess or unqualified IdentifierName)
        ExpressionSyntax? bodyExpr = node as ExpressionSyntax;
        if (bodyExpr is IdentifierNameSyntax id && id.Parent is MemberAccessExpressionSyntax parentMa && ReferenceEquals(parentMa.Name, id))
        {
            bodyExpr = parentMa;
        }

        if (bodyExpr is not (MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Body" } or IdentifierNameSyntax { Identifier.ValueText: "Body" }))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Use '{pipeMember}'",
                ct => RewriteHttpPipeAsync(context.Document, bodyExpr, pipeMember!, ct),
                equivalenceKey: "UseHttpPipe_" + pipeMember),
            diagnostic);
    }

    private static async Task<Document> RewriteHttpPipeAsync(
        Document document,
        ExpressionSyntax bodyExpr,
        string pipeMember,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        ExpressionSyntax replacement = bodyExpr switch
        {
            MemberAccessExpressionSyntax ma => ma.WithName(SyntaxFactory.IdentifierName(pipeMember).WithTriviaFrom(ma.Name)),
            IdentifierNameSyntax id => SyntaxFactory.IdentifierName(pipeMember).WithTriviaFrom(id),
            _ => bodyExpr,
        };

        if (bodyExpr.Parent is ArgumentSyntax arg && arg.NameColon is { Name.Identifier.ValueText: "xml" })
        {
            ArgumentSyntax updatedArg = arg
                .WithNameColon(arg.NameColon.WithName(SyntaxFactory.IdentifierName("utf8Xml").WithTriviaFrom(arg.NameColon.Name)))
                .WithExpression(replacement);
            return document.WithSyntaxRoot(root.ReplaceNode(arg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(bodyExpr, replacement));
    }

    private static bool SupportsUtf8StringLiterals(SyntaxTree tree) =>
        tree.Options is not CSharpParseOptions csOptions || csOptions.LanguageVersion >= LanguageVersion.CSharp11;

    private static bool IsValidUtf8StringLiteral(LiteralExpressionSyntax literal)
    {
        if (!literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return false;
        }

        // Reject unpaired UTF-16 surrogates (invalid in u8 literals: CS9008)
        string text = literal.Token.ValueText;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveTypeNameForPosition(SemanticModel? model, int position, string shortName, string fullName)
    {
        if (model is not null)
        {
            ImmutableArray<ISymbol> matches = model.LookupNamespacesAndTypes(position, name: shortName);
            if (matches.Length == 1 && string.Equals(matches[0].ToDisplayString(), fullName, StringComparison.Ordinal))
            {
                return shortName;
            }
        }

        return fullName;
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
