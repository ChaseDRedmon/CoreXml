using System.Collections.Immutable;
using System.Composition;
using System.Text.Xml.Analyzers;
using System.Text.Xml.Analyzers.AspNetCore;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.CodeFixes.AspNetCore;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AspNetCoreXmlCodeFixProvider))]
[Shared]
public sealed class AspNetCoreXmlCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.PassContextDirectlyToAspNetCore,
        DiagnosticIds.DuplicateBclAndStxFormatters,
        DiagnosticIds.AspNetCoreSerializerContextAot,
        DiagnosticIds.MigrateAspNetCoreBclXmlFormatters,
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
            case DiagnosticIds.PassContextDirectlyToAspNetCore:
                if (node.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is { ArgumentList.Arguments.Count: 1 } optCreation)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Pass XmlSerializerContext directly",
                            ct => UnwrapSystemTextXmlOptionsAsync(context.Document, optCreation, ct),
                            equivalenceKey: "PassContextDirectlyToAspNetCore"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.DuplicateBclAndStxFormatters:
                if (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } dupCall
                    && CanSafelyRemoveLegacyFormatterCall(dupCall))
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Remove legacy BCL XML formatter registration",
                            ct => RemoveLegacyFormatterCallAsync(context.Document, dupCall, ct),
                            equivalenceKey: "DuplicateBclAndStxFormatters"),
                        diagnostic);
                }
                break;

            case DiagnosticIds.AspNetCoreSerializerContextAot:
                if (diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.FixKindProperty, out string? fixKind))
                {
                    if (string.Equals(fixKind, AspNetCoreXmlAnalyzer.FixKindPassContext, StringComparison.Ordinal)
                        && diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.ContextTypeFullNameProperty, out string? ctxFull)
                        && diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.ContextTypeShortNameProperty, out string? ctxShort)
                        && !string.IsNullOrEmpty(ctxFull)
                        && !string.IsNullOrEmpty(ctxShort)
                        && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } addCall)
                    {
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                $"Pass '{ctxShort}.Default'",
                                ct => PassContextToAddFormattersAsync(context.Document, addCall, ctxFull!, ctxShort!, ct),
                                equivalenceKey: "PassContextToAddFormatters"),
                            diagnostic);
                    }
                    else if (string.Equals(fixKind, AspNetCoreXmlAnalyzer.FixKindAddXmlSerializable, StringComparison.Ordinal)
                        && diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.ContextTypeFullNameProperty, out string? regCtx)
                        && diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.TargetTypeFullNameProperty, out string? regTargetFull)
                        && diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.TargetTypeShortNameProperty, out string? regTargetShort))
                    {
                        await CodeFixHelper.RegisterAddXmlSerializableFixAsync(
                            context,
                            diagnostic,
                            regCtx ?? string.Empty,
                            regTargetFull ?? string.Empty,
                            regTargetShort ?? string.Empty).ConfigureAwait(false);
                    }
                }
                break;

            case DiagnosticIds.MigrateAspNetCoreBclXmlFormatters:
                if (diagnostic.Properties.TryGetValue(AspNetCoreXmlAnalyzer.FixKindProperty, out string? migKind)
                    && string.Equals(migKind, AspNetCoreXmlAnalyzer.FixKindMigrateAddFormatters, StringComparison.Ordinal)
                    && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } bclAddCall)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            "Migrate to 'AddSystemTextXmlFormatters()'",
                            ct => RewriteAddXmlSerializerFormattersAsync(context.Document, bclAddCall, ct),
                            equivalenceKey: "MigrateAddXmlSerializerFormatters"),
                        diagnostic);
                }
                break;
        }
    }

    private static async Task<Document> UnwrapSystemTextXmlOptionsAsync(
        Document document,
        BaseObjectCreationExpressionSyntax optCreation,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || optCreation.ArgumentList is null || optCreation.ArgumentList.Arguments.Count != 1)
        {
            return document;
        }

        ExpressionSyntax innerContext = optCreation.ArgumentList.Arguments[0].Expression.WithTriviaFrom(optCreation);

        // If passed as a named `options:` argument, strip `options:` so it binds to the `context` overload
        if (optCreation.Parent is ArgumentSyntax { NameColon: not null } arg)
        {
            ArgumentSyntax updatedArg = arg.WithNameColon(null)
                .WithExpression(innerContext.WithoutLeadingTrivia())
                .WithTriviaFrom(arg);
            return document.WithSyntaxRoot(root.ReplaceNode(arg, updatedArg));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(optCreation, innerContext));
    }

    private static bool CanSafelyRemoveLegacyFormatterCall(InvocationExpressionSyntax bclCall)
    {
        if (bclCall.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        if (bclCall.Parent is ExpressionStatementSyntax exprStmt)
        {
            if (memberAccess.Expression is InvocationExpressionSyntax)
            {
                return true;
            }

            return exprStmt.Parent is BlockSyntax or GlobalStatementSyntax;
        }

        return true;
    }

    private static async Task<Document> RemoveLegacyFormatterCallAsync(
        Document document,
        InvocationExpressionSyntax bclCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || bclCall.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return document;
        }

        if (bclCall.Parent is ExpressionStatementSyntax exprStmt)
        {
            if (memberAccess.Expression is InvocationExpressionSyntax)
            {
                ExpressionSyntax receiverInv = memberAccess.Expression.WithTriviaFrom(bclCall);
                return document.WithSyntaxRoot(root.ReplaceNode(bclCall, receiverInv));
            }

            if (exprStmt.Parent is GlobalStatementSyntax globalStmt)
            {
                return document.WithSyntaxRoot(root.RemoveNode(globalStmt, SyntaxRemoveOptions.KeepNoTrivia)!);
            }

            if (exprStmt.Parent is BlockSyntax)
            {
                return document.WithSyntaxRoot(root.RemoveNode(exprStmt, SyntaxRemoveOptions.KeepNoTrivia)!);
            }

            return document;
        }

        ExpressionSyntax receiver = memberAccess.Expression.WithTriviaFrom(bclCall);
        return document.WithSyntaxRoot(root.ReplaceNode(bclCall, receiver));
    }

    private static async Task<Document> PassContextToAddFormattersAsync(
        Document document,
        InvocationExpressionSyntax addCall,
        string ctxFullName,
        string ctxShortName,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return document;
        }

        string ctxName = CodeFixHelper.IsNameInScope(model, addCall.SpanStart, ctxShortName, ctxFullName)
            ? ctxShortName
            : ctxFullName;

        ArgumentSyntax arg = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"{ctxName}.Default"));
        InvocationExpressionSyntax updated = addCall.WithArgumentList(
            SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(arg)));
        return document.WithSyntaxRoot(root.ReplaceNode(addCall, updated));
    }

    private static async Task<Document> RewriteAddXmlSerializerFormattersAsync(
        Document document,
        InvocationExpressionSyntax bclCall,
        CancellationToken cancellationToken)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax cu
            || bclCall.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return document;
        }

        MemberAccessExpressionSyntax updatedAccess = memberAccess.WithName(
            SyntaxFactory.IdentifierName("AddSystemTextXmlFormatters").WithTriviaFrom(memberAccess.Name));
        InvocationExpressionSyntax updatedCall = bclCall.WithExpression(updatedAccess);

        CompilationUnitSyntax updated = cu.ReplaceNode(bclCall, updatedCall);
        updated = CodeFixHelper.EnsureUsingDirective(updated, "System.Text.Xml.AspNetCore");
        return document.WithSyntaxRoot(updated);
    }
}
