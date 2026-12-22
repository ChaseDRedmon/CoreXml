using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.SvgAndTrivia;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TriviaAndLocalizationAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string FixKindUseUtf8XmlWriter = "UseUtf8XmlWriter";
    public const string FixKindUseSetTargetText = "UseSetTargetText";
    public const string FixKindUseSetString = "UseSetString";
    public const string FixKindEnableEscape = "EnableEscape";
    public const string FixKindAvoidUtf8GetString = "AvoidUtf8GetString";
    public const string FixKindUseUtf8GetAttribute = "UseUtf8GetAttribute";

    private static readonly ImmutableHashSet<string> s_patcherMutationMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "SetAttribute",
        "ReplaceAttributeValue",
        "ReplaceElementText",
        "RemoveElement",
        "RemoveAttribute",
        "InsertElementAfter",
        "InsertElementBefore");

    private static readonly ImmutableHashSet<string> s_patcherOutputMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "SaveMinimalDiff",
        "ToUtf8Bytes",
        "ToXmlString");

    private static readonly ImmutableHashSet<string> s_documentOutputMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Save",
        "ToUtf8Bytes",
        "ToXmlString");

    private static readonly DiagnosticDescriptor s_rawXmlInjectionRule = new(
        DiagnosticIds.RawXmlInjectionRisk,
        "Avoid raw XML injection or disabled escaping in patcher and localization APIs",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.RawXmlInjectionRisk));

    private static readonly DiagnosticDescriptor s_discardedPatcherRule = new(
        DiagnosticIds.DiscardedXmlSpanPatcherEdits,
        "Emit output from XmlSpanPatcher instead of original XmlTriviaDocument or discarding edits",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DiscardedXmlSpanPatcherEdits));

    private static readonly DiagnosticDescriptor s_triviaUtf8FastPathRule = new(
        DiagnosticIds.TriviaUtf8FastPath,
        "Pass UTF-8 bytes directly to XmlTriviaDocument.Parse and use UTF-8 GetAttribute in loops",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.TriviaUtf8FastPath));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_rawXmlInjectionRule,
        s_discardedPatcherRule,
        s_triviaUtf8FastPathRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            INamedTypeSymbol? xmlTriviaDocType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Trivia.XmlTriviaDocument");
            INamedTypeSymbol? xmlTriviaElemType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Trivia.XmlTriviaElement");
            INamedTypeSymbol? xmlSpanPatcherType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Trivia.XmlSpanPatcher");
            INamedTypeSymbol? xliff12DocType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Localization.Xliff12Document");
            INamedTypeSymbol? xliff2DocType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Localization.Xliff2Document");
            INamedTypeSymbol? androidEditorType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Localization.AndroidResourceXmlEditor");

            if (xmlTriviaDocType is null
                && xmlTriviaElemType is null
                && xmlSpanPatcherType is null
                && xliff12DocType is null
                && xliff2DocType is null
                && androidEditorType is null)
            {
                return;
            }

            INamedTypeSymbol? encodingType = startContext.Compilation.GetTypeByMetadataName("System.Text.Encoding");

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    xmlTriviaDocType,
                    xmlTriviaElemType,
                    xmlSpanPatcherType,
                    xliff12DocType,
                    xliff2DocType,
                    androidEditorType,
                    encodingType),
                OperationKind.Invocation);

            if (xmlSpanPatcherType is not null && xmlTriviaDocType is not null)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzePatcherUsage(ctx, xmlSpanPatcherType, xmlTriviaDocType));
            }
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? xmlTriviaDocType,
        INamedTypeSymbol? xmlTriviaElemType,
        INamedTypeSymbol? xmlSpanPatcherType,
        INamedTypeSymbol? xliff12DocType,
        INamedTypeSymbol? xliff2DocType,
        INamedTypeSymbol? androidEditorType,
        INamedTypeSymbol? encodingType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containingType = method.ContainingType;
        if (containingType is null)
        {
            return;
        }

        // STX8020: XmlSpanPatcher.InsertElementAfter/Before(anchor, string rawXmlFragment)
        if (xmlSpanPatcherType is not null
            && SymbolEqualityComparer.Default.Equals(containingType, xmlSpanPatcherType)
            && (string.Equals(method.Name, "InsertElementAfter", StringComparison.Ordinal)
                || string.Equals(method.Name, "InsertElementBefore", StringComparison.Ordinal)))
        {
            IArgumentOperation? rawArg = FindArgumentByParameterName(invocation, "rawXmlFragment");
            if (rawArg is not null
                && rawArg.Parameter?.Type.SpecialType == SpecialType.System_String
                && !UnwrapConversion(rawArg.Value).ConstantValue.HasValue)
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindUseUtf8XmlWriter);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_rawXmlInjectionRule,
                    rawArg.Syntax.GetLocation(),
                    props,
                    $"Avoid passing a non-constant raw XML string to 'XmlSpanPatcher.{method.Name}'; use the auto-escaping 'Action<Utf8XmlWriter>' overload to prevent XML injection"));
            }

            return;
        }

        // STX8020: Xliff12Document.SetTargetRawXml / Xliff2Document.SetTargetRawXml
        if (((xliff12DocType is not null && SymbolEqualityComparer.Default.Equals(containingType, xliff12DocType))
                || (xliff2DocType is not null && SymbolEqualityComparer.Default.Equals(containingType, xliff2DocType)))
            && string.Equals(method.Name, "SetTargetRawXml", StringComparison.Ordinal))
        {
            IArgumentOperation? rawArg = FindArgumentByParameterName(invocation, "targetInnerXml");
            if (rawArg is not null && !UnwrapConversion(rawArg.Value).ConstantValue.HasValue)
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindUseSetTargetText);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_rawXmlInjectionRule,
                    rawArg.Syntax.GetLocation(),
                    props,
                    $"Avoid passing a non-constant raw XML string to '{containingType.Name}.SetTargetRawXml'; use 'SetTargetText' for auto-escaped text to prevent XML injection"));
            }

            return;
        }

        // STX8020: AndroidResourceXmlEditor.SetStringWithPlaceholders / AddString(..., escape: false) / SetString(..., escape: false)
        if (androidEditorType is not null && SymbolEqualityComparer.Default.Equals(containingType, androidEditorType))
        {
            if (string.Equals(method.Name, "SetStringWithPlaceholders", StringComparison.Ordinal))
            {
                IArgumentOperation? rawArg = FindArgumentByParameterName(invocation, "rawInnerXml");
                if (rawArg is not null && !UnwrapConversion(rawArg.Value).ConstantValue.HasValue)
                {
                    ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                        .Add(FixKindProperty, FixKindUseSetString);
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_rawXmlInjectionRule,
                        rawArg.Syntax.GetLocation(),
                        props,
                        "Avoid passing a non-constant raw XML string to 'AndroidResourceXmlEditor.SetStringWithPlaceholders'; use 'SetString' for escaped text to prevent XML injection"));
                }

                return;
            }

            if (string.Equals(method.Name, "AddString", StringComparison.Ordinal)
                || string.Equals(method.Name, "SetString", StringComparison.Ordinal))
            {
                IArgumentOperation? escapeArg = FindArgumentByParameterName(invocation, "escape");
                if (escapeArg is not null
                    && UnwrapConversion(escapeArg.Value).ConstantValue is { HasValue: true, Value: false })
                {
                    ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                        .Add(FixKindProperty, FixKindEnableEscape);
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_rawXmlInjectionRule,
                        escapeArg.Syntax.GetLocation(),
                        props,
                        $"Passing 'escape: false' to 'AndroidResourceXmlEditor.{method.Name}' disables Android resource escaping and risks malformed output or injection"));
                }

                return;
            }
        }

        // STX8022: XmlTriviaDocument.Parse(Encoding.UTF8.GetString(bytes), ...)
        if (xmlTriviaDocType is not null
            && encodingType is not null
            && SymbolEqualityComparer.Default.Equals(containingType, xmlTriviaDocType)
            && string.Equals(method.Name, "Parse", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
            && IsUtf8GetStringSingleArgCall(UnwrapConversion(invocation.Arguments[0].Value), encodingType))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindAvoidUtf8GetString);
            context.ReportDiagnostic(Diagnostic.Create(
                s_triviaUtf8FastPathRule,
                invocation.Syntax.GetLocation(),
                props,
                "Pass UTF-8 bytes directly to 'XmlTriviaDocument.Parse' instead of allocating an intermediate string via 'Encoding.UTF8.GetString'"));
            return;
        }

        // STX8022: XmlTriviaElement.GetAttribute("ascii") inside a loop
        if (xmlTriviaElemType is not null
            && SymbolEqualityComparer.Default.Equals(containingType, xmlTriviaElemType)
            && string.Equals(method.Name, "GetAttribute", StringComparison.Ordinal)
            && invocation.Arguments.Length == 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
            && UnwrapConversion(invocation.Arguments[0].Value).ConstantValue is { HasValue: true, Value: string attrName }
            && IsAscii(attrName)
            && IsInsideLoop(invocation.Syntax))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindUseUtf8GetAttribute);
            context.ReportDiagnostic(Diagnostic.Create(
                s_triviaUtf8FastPathRule,
                invocation.Syntax.GetLocation(),
                props,
                $"Use UTF-8 'GetAttribute(\"{attrName}\"u8)' inside loops instead of encoding the string attribute name on every iteration"));
        }
    }

    private sealed class PatcherState
    {
        public PatcherState(ISymbol? sourceDocumentSymbol)
        {
            SourceDocumentSymbol = sourceDocumentSymbol;
        }

        public ISymbol? SourceDocumentSymbol { get; }
        public IInvocationOperation? FirstMutation { get; set; }
        public bool HasOutputCall { get; set; }
        public bool Escapes { get; set; }
    }

    private readonly struct PatcherDef(int availableFrom, SyntaxNode defSyntax, BlockSyntax? directOwnerBlock, PatcherState state)
    {
        public int AvailableFrom { get; } = availableFrom;
        public SyntaxNode DefSyntax { get; } = defSyntax;
        public BlockSyntax? DirectOwnerBlock { get; } = directOwnerBlock;
        public PatcherState State { get; } = state;
    }

    private static void AnalyzePatcherUsage(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol xmlSpanPatcherType,
        INamedTypeSymbol xmlTriviaDocType)
    {
        var localPatchers = new Dictionary<ILocalSymbol, List<PatcherDef>>(SymbolEqualityComparer.Default);
        var inlinePatchers = new Dictionary<IObjectCreationOperation, PatcherState>();
        var docOutputs = new List<IInvocationOperation>();

        // Pass 1: collect all local and inline XmlSpanPatcher definitions across all operation blocks.
        foreach (IOperation block in context.OperationBlocks)
        {
            foreach (IOperation op in block.DescendantsAndSelf())
            {
                switch (op)
                {
                    case IVariableDeclaratorOperation declarator
                        when declarator.Initializer is not null
                        && UnwrapFluentChain(declarator.Initializer.Value, xmlSpanPatcherType) is IObjectCreationOperation creation
                        && SymbolEqualityComparer.Default.Equals(creation.Type, xmlSpanPatcherType):
                    {
                        ISymbol? docSym = ExtractDocumentSymbol(creation);
                        var state = new PatcherState(docSym);
                        BlockSyntax? ownerBlock = declarator.Syntax.Parent is VariableDeclarationSyntax
                            {
                                Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax declBlock }
                            }
                            ? declBlock
                            : null;
                        AddLocalPatcherDef(
                            localPatchers,
                            declarator.Symbol,
                            new PatcherDef(declarator.Syntax.Span.End, declarator.Syntax, ownerBlock, state));
                        inlinePatchers[creation] = state;
                        break;
                    }

                    case ISimpleAssignmentOperation assign
                        when assign.Target is ILocalReferenceOperation targetLocal
                        && SymbolEqualityComparer.Default.Equals(targetLocal.Type, xmlSpanPatcherType):
                    {
                        IOperation rhs = UnwrapFluentChain(assign.Value, xmlSpanPatcherType);
                        if (rhs is IObjectCreationOperation creation && SymbolEqualityComparer.Default.Equals(creation.Type, xmlSpanPatcherType))
                        {
                            ISymbol? docSym = ExtractDocumentSymbol(creation);
                            var state = new PatcherState(docSym);
                            BlockSyntax? ownerBlock = assign.Syntax.Parent is ExpressionStatementSyntax { Parent: BlockSyntax assignBlock }
                                ? assignBlock
                                : null;
                            AddLocalPatcherDef(
                                localPatchers,
                                targetLocal.Local,
                                new PatcherDef(assign.Syntax.Span.End, assign.Syntax, ownerBlock, state));
                            inlinePatchers[creation] = state;
                        }

                        break;
                    }
                }
            }
        }

        foreach (List<PatcherDef> list in localPatchers.Values)
        {
            list.Sort(static (a, b) => a.AvailableFrom.CompareTo(b.AvailableFrom));
        }

        var reachableStates = new List<PatcherState>();

        // Pass 2: attribute mutations, outputs, document outputs, and escapes to all reachable states.
        foreach (IOperation block in context.OperationBlocks)
        {
            foreach (IOperation op in block.DescendantsAndSelf())
            {
                switch (op)
                {
                    case IInvocationOperation inv:
                    {
                        IMethodSymbol method = inv.TargetMethod;
                        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, xmlSpanPatcherType))
                        {
                            if (s_patcherMutationMethods.Contains(method.Name))
                            {
                                CollectReachablePatcherStates(inv.Instance, inv.Syntax, xmlSpanPatcherType, localPatchers, inlinePatchers, reachableStates);
                                foreach (PatcherState state in reachableStates)
                                {
                                    if (state.FirstMutation is null || inv.Syntax.SpanStart < state.FirstMutation.Syntax.SpanStart)
                                    {
                                        state.FirstMutation = inv;
                                    }
                                }
                            }
                            else if (s_patcherOutputMethods.Contains(method.Name))
                            {
                                CollectReachablePatcherStates(inv.Instance, inv.Syntax, xmlSpanPatcherType, localPatchers, inlinePatchers, reachableStates);
                                foreach (PatcherState state in reachableStates)
                                {
                                    state.HasOutputCall = true;
                                }
                            }
                        }
                        else if (SymbolEqualityComparer.Default.Equals(method.ContainingType, xmlTriviaDocType)
                            && s_documentOutputMethods.Contains(method.Name))
                        {
                            docOutputs.Add(inv);
                        }

                        // Check if any local patcher escapes as a method argument
                        foreach (IArgumentOperation arg in inv.Arguments)
                        {
                            MarkIfEscaped(arg.Value, arg.Syntax, localPatchers, inlinePatchers, reachableStates);
                        }

                        break;
                    }

                    case IReturnOperation ret when ret.ReturnedValue is not null:
                        MarkIfEscaped(ret.ReturnedValue, ret.ReturnedValue.Syntax, localPatchers, inlinePatchers, reachableStates);
                        break;

                    case ISimpleAssignmentOperation assign:
                    {
                        IOperation rhsRoot = UnwrapFluentChain(assign.Value, xmlSpanPatcherType);
                        bool isLocalPatcherAssignment = assign.Target is ILocalReferenceOperation tgtLocal
                            && SymbolEqualityComparer.Default.Equals(tgtLocal.Type, xmlSpanPatcherType)
                            && ((rhsRoot is ILocalReferenceOperation rhsLocal
                                    && SymbolEqualityComparer.Default.Equals(tgtLocal.Local, rhsLocal.Local))
                                || (rhsRoot is IObjectCreationOperation rhsCreation
                                    && SymbolEqualityComparer.Default.Equals(rhsCreation.Type, xmlSpanPatcherType)));
                        if (!isLocalPatcherAssignment)
                        {
                            MarkIfEscaped(assign.Value, assign.Value.Syntax, localPatchers, inlinePatchers, reachableStates);
                        }

                        break;
                    }

                    case IVariableDeclaratorOperation declarator when declarator.Initializer is not null:
                    {
                        IOperation rhsRoot = UnwrapFluentChain(declarator.Initializer.Value, xmlSpanPatcherType);
                        if (rhsRoot is ILocalReferenceOperation localRef)
                        {
                            GetReachablePatcherStates(localPatchers, localRef.Local, rhsRoot.Syntax, reachableStates);
                            foreach (PatcherState state in reachableStates)
                            {
                                state.Escapes = true;
                            }
                        }

                        break;
                    }
                }
            }
        }

        // Report STX8021 on local and inline patchers
        var reportedDocs = new HashSet<IInvocationOperation>();
        var reportedStates = new HashSet<PatcherState>();
        foreach (KeyValuePair<ILocalSymbol, List<PatcherDef>> entry in localPatchers)
        {
            foreach (PatcherDef def in entry.Value)
            {
                if (reportedStates.Add(def.State))
                {
                    ReportIfDiscardedOrSavedOriginal(context, entry.Key, def.State, docOutputs, reportedDocs, xmlSpanPatcherType);
                }
            }
        }

        foreach (PatcherState state in inlinePatchers.Values)
        {
            if (reportedStates.Add(state))
            {
                ReportIfDiscardedOrSavedOriginal(context, patcherLocal: null, state, docOutputs, reportedDocs, xmlSpanPatcherType);
            }
        }
    }

    private static void ReportIfDiscardedOrSavedOriginal(
        OperationBlockAnalysisContext context,
        ILocalSymbol? patcherLocal,
        PatcherState state,
        List<IInvocationOperation> docOutputs,
        HashSet<IInvocationOperation> reportedDocs,
        INamedTypeSymbol xmlSpanPatcherType)
    {
        if (state.FirstMutation is null || state.HasOutputCall || state.Escapes)
        {
            return;
        }

        bool reportedOriginalDocSave = false;
        foreach (IInvocationOperation docOut in docOutputs)
        {
            if (docOut.Syntax.SpanStart <= state.FirstMutation.Syntax.SpanStart)
            {
                continue;
            }

            if (MatchesPatcherDocument(docOut.Instance, patcherLocal, state.SourceDocumentSymbol, xmlSpanPatcherType))
            {
                if (reportedDocs.Add(docOut))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_discardedPatcherRule,
                        docOut.Syntax.GetLocation(),
                        $"Calling 'XmlTriviaDocument.{docOut.TargetMethod.Name}' emits the unmodified original document; call 'SaveMinimalDiff', 'ToUtf8Bytes', or 'ToXmlString' on the 'XmlSpanPatcher' instead"));
                }

                reportedOriginalDocSave = true;
            }
        }

        if (!reportedOriginalDocSave)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_discardedPatcherRule,
                state.FirstMutation.Syntax.GetLocation(),
                "Edits queued on 'XmlSpanPatcher' are discarded without calling 'SaveMinimalDiff', 'ToUtf8Bytes', or 'ToXmlString'"));
        }
    }

    private static bool MatchesPatcherDocument(
        IOperation? instance,
        ILocalSymbol? patcherLocal,
        ISymbol? sourceDocumentSymbol,
        INamedTypeSymbol xmlSpanPatcherType)
    {
        if (instance is null)
        {
            return false;
        }

        IOperation unwrapped = UnwrapConversion(instance);
        if (patcherLocal is not null
            && unwrapped is IPropertyReferenceOperation propRef
            && string.Equals(propRef.Property.Name, "Document", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, xmlSpanPatcherType)
            && propRef.Instance is not null
            && UnwrapConversion(propRef.Instance) is ILocalReferenceOperation patcherRef
            && SymbolEqualityComparer.Default.Equals(patcherRef.Local, patcherLocal))
        {
            return true;
        }

        if (sourceDocumentSymbol is not null)
        {
            ISymbol? docSym = ExtractSymbol(unwrapped);
            if (docSym is not null && SymbolEqualityComparer.Default.Equals(docSym, sourceDocumentSymbol))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddLocalPatcherDef(
        Dictionary<ILocalSymbol, List<PatcherDef>> localPatchers,
        ILocalSymbol local,
        PatcherDef def)
    {
        if (!localPatchers.TryGetValue(local, out List<PatcherDef>? list))
        {
            list = [];
            localPatchers[local] = list;
        }

        list.Add(def);
    }

    private static void GetReachablePatcherStates(
        Dictionary<ILocalSymbol, List<PatcherDef>> localPatchers,
        ILocalSymbol local,
        SyntaxNode useNode,
        List<PatcherState> results)
    {
        results.Clear();
        if (!localPatchers.TryGetValue(local, out List<PatcherDef>? list))
        {
            return;
        }

        for (int i = list.Count - 1; i >= 0; i--)
        {
            PatcherDef def = list[i];
            if (def.AvailableFrom > useNode.SpanStart)
            {
                continue;
            }

            if (AreInMutuallyExclusiveBranches(def.DefSyntax, useNode))
            {
                continue;
            }

            results.Add(def.State);
            if (IsDominatingBlock(def.DirectOwnerBlock, useNode))
            {
                break;
            }
        }
    }

    private static bool IsDominatingBlock(BlockSyntax? defBlock, SyntaxNode useNode)
    {
        if (defBlock is null)
        {
            return false;
        }

        for (SyntaxNode? cur = useNode.Parent; cur is not null; cur = cur.Parent)
        {
            if (ReferenceEquals(cur, defBlock))
            {
                return true;
            }

            if (cur is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            {
                return false;
            }
        }

        return false;
    }

    private static bool AreInMutuallyExclusiveBranches(SyntaxNode first, SyntaxNode second)
    {
        var firstAncestors = new HashSet<SyntaxNode>();
        for (SyntaxNode? cur = first.Parent; cur is not null; cur = cur.Parent)
        {
            firstAncestors.Add(cur);
        }

        for (SyntaxNode? cur = second.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IfStatementSyntax ifStmt && firstAncestors.Contains(ifStmt))
            {
                bool firstInThen = ifStmt.Statement.Span.Contains(first.Span);
                bool firstInElse = ifStmt.Else is not null && ifStmt.Else.Span.Contains(first.Span);
                bool secondInThen = ifStmt.Statement.Span.Contains(second.Span);
                bool secondInElse = ifStmt.Else is not null && ifStmt.Else.Span.Contains(second.Span);
                if ((firstInThen && secondInElse) || (firstInElse && secondInThen))
                {
                    return true;
                }
            }
            else if (cur is SwitchSectionSyntax secondSection
                && cur.Parent is SwitchStatementSyntax switchStmt
                && firstAncestors.Contains(switchStmt)
                && !HasDirectGotoCaseOrDefault(switchStmt))
            {
                SwitchSectionSyntax? firstSection = switchStmt.Sections.FirstOrDefault(s => s.Span.Contains(first.Span));
                if (firstSection is not null && !ReferenceEquals(firstSection, secondSection))
                {
                    return true;
                }
            }
            else if (cur is CatchClauseSyntax secondCatch
                && secondCatch.Block.Span.Contains(second.Span)
                && cur.Parent is TryStatementSyntax tryStmt
                && firstAncestors.Contains(tryStmt))
            {
                CatchClauseSyntax? firstCatch = tryStmt.Catches.FirstOrDefault(c => c.Block.Span.Contains(first.Span));
                if (firstCatch is not null && !ReferenceEquals(firstCatch, secondCatch))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasDirectGotoCaseOrDefault(SwitchStatementSyntax switchStmt)
    {
        foreach (SwitchSectionSyntax section in switchStmt.Sections)
        {
            foreach (SyntaxNode descendant in section.DescendantNodes(
                static n => n is not SwitchStatementSyntax and not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
            {
                if (descendant is GotoStatementSyntax gotoStmt
                    && gotoStmt.Kind() is SyntaxKind.GotoCaseStatement or SyntaxKind.GotoDefaultStatement)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void CollectReachablePatcherStates(
        IOperation? instance,
        SyntaxNode useNode,
        INamedTypeSymbol xmlSpanPatcherType,
        Dictionary<ILocalSymbol, List<PatcherDef>> localPatchers,
        Dictionary<IObjectCreationOperation, PatcherState> inlinePatchers,
        List<PatcherState> results)
    {
        results.Clear();
        if (instance is null)
        {
            return;
        }

        IOperation root = UnwrapFluentChain(instance, xmlSpanPatcherType);
        if (root is ILocalReferenceOperation localRef)
        {
            GetReachablePatcherStates(localPatchers, localRef.Local, useNode, results);
            return;
        }

        if (root is IObjectCreationOperation creation
            && SymbolEqualityComparer.Default.Equals(creation.Type, xmlSpanPatcherType))
        {
            if (!inlinePatchers.TryGetValue(creation, out PatcherState? state))
            {
                state = new PatcherState(ExtractDocumentSymbol(creation));
                inlinePatchers[creation] = state;
            }

            results.Add(state);
        }
    }

    private static void MarkIfEscaped(
        IOperation value,
        SyntaxNode useNode,
        Dictionary<ILocalSymbol, List<PatcherDef>> localPatchers,
        Dictionary<IObjectCreationOperation, PatcherState> inlinePatchers,
        List<PatcherState> reachableStates)
    {
        IOperation unwrapped = UnwrapConversion(value);
        if (unwrapped is ILocalReferenceOperation localRef)
        {
            GetReachablePatcherStates(localPatchers, localRef.Local, useNode, reachableStates);
            foreach (PatcherState localState in reachableStates)
            {
                localState.Escapes = true;
            }

            return;
        }

        if (unwrapped is IObjectCreationOperation creation
            && inlinePatchers.TryGetValue(creation, out PatcherState? inlineState))
        {
            inlineState.Escapes = true;
            return;
        }

        if (unwrapped is IInvocationOperation inv
            && inv.TargetMethod.ContainingType is { } ct
            && string.Equals(ct.Name, "XmlSpanPatcher", StringComparison.Ordinal)
            && s_patcherMutationMethods.Contains(inv.TargetMethod.Name))
        {
            IOperation root = UnwrapFluentChain(inv, ct);
            if (root is ILocalReferenceOperation rootLocal)
            {
                GetReachablePatcherStates(localPatchers, rootLocal.Local, useNode, reachableStates);
                foreach (PatcherState rootLocalState in reachableStates)
                {
                    rootLocalState.Escapes = true;
                }
            }
            else if (root is IObjectCreationOperation rootCreation
                && inlinePatchers.TryGetValue(rootCreation, out PatcherState? rootInlineState))
            {
                rootInlineState.Escapes = true;
            }
        }
    }

    private static IOperation UnwrapFluentChain(IOperation op, INamedTypeSymbol xmlSpanPatcherType)
    {
        IOperation current = UnwrapConversion(op);
        while (current is IInvocationOperation inv
            && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, xmlSpanPatcherType)
            && s_patcherMutationMethods.Contains(inv.TargetMethod.Name)
            && inv.Instance is not null)
        {
            current = UnwrapConversion(inv.Instance);
        }

        return current;
    }

    private static ISymbol? ExtractDocumentSymbol(IObjectCreationOperation patcherCreation)
    {
        if (patcherCreation.Arguments.Length != 1)
        {
            return null;
        }

        return ExtractSymbol(UnwrapConversion(patcherCreation.Arguments[0].Value));
    }

    private static ISymbol? ExtractSymbol(IOperation op) =>
        op switch
        {
            ILocalReferenceOperation localRef => localRef.Local,
            IParameterReferenceOperation paramRef => paramRef.Parameter,
            IFieldReferenceOperation fieldRef => fieldRef.Field,
            IPropertyReferenceOperation propRef => propRef.Property,
            _ => null,
        };

    private static IArgumentOperation? FindArgumentByParameterName(IInvocationOperation invocation, string parameterName)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is not null && string.Equals(arg.Parameter.Name, parameterName, StringComparison.Ordinal))
            {
                return arg;
            }
        }

        return null;
    }

    private static bool IsUtf8GetStringSingleArgCall(IOperation op, INamedTypeSymbol encodingType)
    {
        if (op is not IInvocationOperation inv
            || !string.Equals(inv.TargetMethod.Name, "GetString", StringComparison.Ordinal)
            || inv.Arguments.Length != 1
            || !DerivesFromOrEquals(inv.TargetMethod.ContainingType, encodingType)
            || inv.Instance is not IPropertyReferenceOperation propRef
            || !string.Equals(propRef.Property.Name, "UTF8", StringComparison.Ordinal)
            || !SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, encodingType))
        {
            return false;
        }

        ITypeSymbol? argType = UnwrapConversion(inv.Arguments[0].Value).Type;
        return argType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            || (argType is INamedTypeSymbol { Name: "ReadOnlySpan" or "Span", TypeArguments.Length: 1 } spanType
                && spanType.TypeArguments[0].SpecialType == SpecialType.System_Byte);
    }

    private static bool IsAscii(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] >= 128)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInsideLoop(SyntaxNode node)
    {
        SyntaxNode? current = node.Parent;
        while (current is not null)
        {
            if (current is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax)
            {
                return false;
            }

            current = current.Parent;
        }

        return false;
    }

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static bool DerivesFromOrEquals(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
