using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreLifetimeAnalyzer : DiagnosticAnalyzer
{
    public const string CompletionMethodProperty = "CompletionMethod";
    public const string AsyncDisposeProperty = "AsyncDispose";
    public const string CanInsertAwaitCompletionProperty = "CanInsertAwaitCompletion";

    private static readonly DiagnosticDescriptor s_undisposedResourceRule = new(
        DiagnosticIds.UndisposedXmlResource,
        "Dispose pooled or owned System.Text.Xml resource",
        "Local '{0}' of type '{1}' owns pooled or unmanaged resources and should be disposed with 'using'",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UndisposedXmlResource));

    private static readonly DiagnosticDescriptor s_escapingDomViewRule = new(
        DiagnosticIds.EscapingDomView,
        "Do not escape XmlDocument view past using scope",
        "'{0}' is a non-owning view tied to disposed XmlDocument '{1}'; materialize via ToElementNode() or Deserialize<T>() before leaving scope",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.EscapingDomView));

    private static readonly DiagnosticDescriptor s_missingWriterCompletionRule = new(
        DiagnosticIds.MissingWriterCompletion,
        "Complete System.Text.Xml streaming writer before disposing",
        "Call '{0}' on '{1}' before disposal to flush and close the XML output",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MissingWriterCompletion));

    private static readonly DiagnosticDescriptor s_multipleAsyncEnumerableRule = new(
        DiagnosticIds.MultipleAsyncEnumerableEnumeration,
        "Do not enumerate DeserializeAsyncEnumerable more than once",
        "'{0}' is a single-use async sequence from XmlSerializer.DeserializeAsyncEnumerable and throws InvalidOperationException if enumerated again",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MultipleAsyncEnumerableEnumeration));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_undisposedResourceRule,
        s_escapingDomViewRule,
        s_missingWriterCompletionRule,
        s_multipleAsyncEnumerableRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            if (!symbols.HasCore)
            {
                return;
            }

            INamedTypeSymbol? nsResolverType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Utf8XmlNamespaceResolver");
            INamedTypeSymbol? baseScopeType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XmlBaseScope");
            INamedTypeSymbol? base64DecoderType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Utf8XmlBase64Decoder");
            INamedTypeSymbol? mtomReaderType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Mtom.XmlMtomPackageReader");
            INamedTypeSymbol? mtomWriterType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Mtom.XmlMtomPackageWriter");
            INamedTypeSymbol? mtomResultType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Mtom.XmlMtomDeserializationResult`1");
            INamedTypeSymbol? externalResourceType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XmlExternalResource");
            INamedTypeSymbol? includeResourceType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XInclude.XmlIncludeResource");
            INamedTypeSymbol? transcodingStreamType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XmlTranscodingWriteStream");
            INamedTypeSymbol? iAsyncDisposableType = startContext.Compilation.GetTypeByMetadataName("System.IAsyncDisposable");

            var trackedDisposableTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            AddIfNotNull(trackedDisposableTypes, symbols.StxDomXmlDocument);
            AddIfNotNull(trackedDisposableTypes, symbols.StxUtf8XmlWriter);
            AddIfNotNull(trackedDisposableTypes, symbols.StxUtf8XmlStreamWriter);
            AddIfNotNull(trackedDisposableTypes, nsResolverType);
            AddIfNotNull(trackedDisposableTypes, baseScopeType);
            AddIfNotNull(trackedDisposableTypes, base64DecoderType);
            AddIfNotNull(trackedDisposableTypes, mtomReaderType);
            AddIfNotNull(trackedDisposableTypes, mtomWriterType);
            AddIfNotNull(trackedDisposableTypes, mtomResultType);
            AddIfNotNull(trackedDisposableTypes, externalResourceType);
            AddIfNotNull(trackedDisposableTypes, includeResourceType);
            AddIfNotNull(trackedDisposableTypes, transcodingStreamType);

            var completionMethodsByType = new Dictionary<INamedTypeSymbol, (string? SyncMethod, string? AsyncMethod)>(SymbolEqualityComparer.Default);
            if (symbols.StxUtf8XmlWriter is not null)
            {
                completionMethodsByType[symbols.StxUtf8XmlWriter] = ("Complete", null);
            }

            if (symbols.StxUtf8XmlStreamWriter is not null)
            {
                // Utf8XmlStreamWriter has only CompleteAsync(CancellationToken = default), no synchronous Complete().
                completionMethodsByType[symbols.StxUtf8XmlStreamWriter] = (null, "CompleteAsync");
            }

            if (mtomWriterType is not null)
            {
                completionMethodsByType[mtomWriterType] = ("Complete", "CompleteAsync");
            }

            if (transcodingStreamType is not null)
            {
                completionMethodsByType[transcodingStreamType] = ("Finish", "FinishAsync");
            }

            startContext.RegisterOperationBlockAction(ctx =>
            {
                foreach (IOperation block in ctx.OperationBlocks)
                {
                    AnalyzeBlock(ctx, block, symbols, trackedDisposableTypes, completionMethodsByType, iAsyncDisposableType);
                }
            });
        });
    }

    private static void AnalyzeBlock(
        OperationBlockAnalysisContext context,
        IOperation block,
        WellKnownSymbols symbols,
        HashSet<INamedTypeSymbol> trackedDisposableTypes,
        Dictionary<INamedTypeSymbol, (string? SyncMethod, string? AsyncMethod)> completionMethodsByType,
        INamedTypeSymbol? iAsyncDisposableType)
    {
        Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type, bool IsUsing)>? ownedLocals = null;
        HashSet<ILocalSymbol>? disposedOrEscaped = null;
        HashSet<ILocalSymbol>? completedOrPassed = null;
        Dictionary<ILocalSymbol, SyntaxNode>? usingDomDocs = null;
        Dictionary<ILocalSymbol, ILocalSymbol>? viewDerivedFromDoc = null;
        HashSet<ILocalSymbol>? asyncSeqLocals = null;
        Dictionary<ILocalSymbol, List<SyntaxNode>>? asyncSeqEnumerations = null;
        Dictionary<ILocalSymbol, List<int>>? asyncSeqReassignments = null;

        // Single pass: declarations always precede references in C#, so we collect tracked locals,
        // using XmlDocuments, DeserializeAsyncEnumerable locals, and track disposal/completion/escapes together.
        foreach (IOperation op in block.Descendants())
        {
            switch (op)
            {
                case IVariableDeclaratorOperation decl when decl.Initializer is not null:
                    IOperation initVal = UnwrapAwaitAndConversion(decl.Initializer.Value);
                    if (decl.Symbol.Type is INamedTypeSymbol localType)
                    {
                        INamedTypeSymbol lookupType = localType.IsGenericType ? localType.OriginalDefinition : localType;
                        if (trackedDisposableTypes.Contains(lookupType) && IsOwningCreationOrFactory(initVal, lookupType))
                        {
                            bool isUsing = IsDeclaredInUsing(decl);
                            ownedLocals ??= new Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type, bool IsUsing)>(SymbolEqualityComparer.Default);
                            ownedLocals[decl.Symbol] = (decl, localType, isUsing);
                            if (isUsing && SymbolEqualityComparer.Default.Equals(localType, symbols.StxDomXmlDocument))
                            {
                                usingDomDocs ??= new Dictionary<ILocalSymbol, SyntaxNode>(SymbolEqualityComparer.Default);
                                usingDomDocs[decl.Symbol] = GetUsingScope(decl);
                            }
                        }

                        if (usingDomDocs is not null
                            && IsDomViewType(localType, symbols)
                            && TryFindSourceDomDoc(decl.Initializer.Value, usingDomDocs, viewDerivedFromDoc, out ILocalSymbol? sourceDoc))
                        {
                            viewDerivedFromDoc ??= new Dictionary<ILocalSymbol, ILocalSymbol>(SymbolEqualityComparer.Default);
                            viewDerivedFromDoc[decl.Symbol] = sourceDoc!;
                        }
                    }

                    if (initVal is IInvocationOperation initCall
                        && SymbolEqualityComparer.Default.Equals(initCall.TargetMethod.ContainingType, symbols.StxXmlSerializer)
                        && string.Equals(initCall.TargetMethod.Name, "DeserializeAsyncEnumerable", StringComparison.Ordinal))
                    {
                        asyncSeqLocals ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
                        asyncSeqLocals.Add(decl.Symbol);
                    }
                    break;

                case IUsingOperation usingOp when ownedLocals is not null:
                    // Handle `using (existingLocal) { ... }`
                    if (usingOp.Resources is ILocalReferenceOperation usingLocal && ownedLocals.ContainsKey(usingLocal.Local))
                    {
                        (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(usingLocal.Local);
                    }
                    else if (usingOp.Resources is IExpressionStatementOperation { Operation: ILocalReferenceOperation exprLocal }
                        && ownedLocals.ContainsKey(exprLocal.Local))
                    {
                        (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(exprLocal.Local);
                    }
                    break;

                case IObjectCreationOperation objCreation when ownedLocals is not null:
                    // Passing a disposable local into a constructor (e.g., new StreamWriter(transcoding)) may transfer ownership
                    foreach (IArgumentOperation arg in objCreation.Arguments)
                    {
                        if (UnwrapConversion(arg.Value) is ILocalReferenceOperation argLocal && ownedLocals.ContainsKey(argLocal.Local))
                        {
                            (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(argLocal.Local);
                            if (arg.Parameter is not null && SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, argLocal.Type))
                            {
                                (completedOrPassed ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(argLocal.Local);
                            }
                        }
                    }
                    break;

                case IInvocationOperation invocation when ownedLocals is not null || asyncSeqLocals is not null:
                    if (invocation.Instance is ILocalReferenceOperation instLocal)
                    {
                        string name = invocation.TargetMethod.Name;
                        if (ownedLocals is not null && ownedLocals.ContainsKey(instLocal.Local))
                        {
                            if (string.Equals(name, "Dispose", StringComparison.Ordinal)
                                || string.Equals(name, "DisposeAsync", StringComparison.Ordinal))
                            {
                                (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(instLocal.Local);
                            }

                            if (string.Equals(name, "Complete", StringComparison.Ordinal)
                                || string.Equals(name, "CompleteAsync", StringComparison.Ordinal)
                                || string.Equals(name, "Finish", StringComparison.Ordinal)
                                || string.Equals(name, "FinishAsync", StringComparison.Ordinal))
                            {
                                (completedOrPassed ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(instLocal.Local);
                            }
                        }

                        if (asyncSeqLocals is not null
                            && string.Equals(name, "GetAsyncEnumerator", StringComparison.Ordinal)
                            && asyncSeqLocals.Contains(instLocal.Local))
                        {
                            asyncSeqEnumerations ??= new Dictionary<ILocalSymbol, List<SyntaxNode>>(SymbolEqualityComparer.Default);
                            RecordEnumeration(asyncSeqEnumerations, instLocal.Local, invocation.Syntax);
                        }
                    }

                    if (ownedLocals is not null)
                    {
                        foreach (IArgumentOperation arg in invocation.Arguments)
                        {
                            if (UnwrapConversion(arg.Value) is ILocalReferenceOperation argLocal && ownedLocals.ContainsKey(argLocal.Local))
                            {
                                (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(argLocal.Local);
                                // Only treat passing as potentially completing if parameter accepts the concrete writer type
                                // (e.g., passing XmlTranscodingWriteStream as Stream to XmlSerializer.Serialize does NOT call Finish())
                                if (arg.Parameter is not null && SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, argLocal.Type))
                                {
                                    (completedOrPassed ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(argLocal.Local);
                                }
                            }
                        }
                    }
                    break;

                case IReturnOperation ret when ret.ReturnedValue is not null && (ownedLocals is not null || usingDomDocs is not null):
                    IOperation retVal = UnwrapConversion(ret.ReturnedValue);
                    if (ownedLocals is not null && retVal is ILocalReferenceOperation retLocal && ownedLocals.ContainsKey(retLocal.Local))
                    {
                        (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(retLocal.Local);
                        (completedOrPassed ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(retLocal.Local);
                    }

                    // STX1008: Returning a DOM view derived from a using XmlDocument
                    if (usingDomDocs is not null
                        && retVal.Type is INamedTypeSymbol retType
                        && IsDomViewType(retType, symbols)
                        && TryFindSourceDomDoc(retVal, usingDomDocs, viewDerivedFromDoc, out ILocalSymbol? escapedDoc))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_escapingDomViewRule,
                            ret.ReturnedValue.Syntax.GetLocation(),
                            retType.Name,
                            escapedDoc!.Name));
                    }
                    break;

                case ISimpleAssignmentOperation assign when ownedLocals is not null || asyncSeqLocals is not null || usingDomDocs is not null:
                    if (asyncSeqLocals is not null
                        && assign.Target is ILocalReferenceOperation reassignedLocal
                        && asyncSeqLocals.Contains(reassignedLocal.Local))
                    {
                        asyncSeqReassignments ??= new Dictionary<ILocalSymbol, List<int>>(SymbolEqualityComparer.Default);
                        if (!asyncSeqReassignments.TryGetValue(reassignedLocal.Local, out List<int>? rlist))
                        {
                            rlist = [];
                            asyncSeqReassignments[reassignedLocal.Local] = rlist;
                        }

                        rlist.Add(assign.Syntax.SpanStart);
                    }

                    IOperation assignVal = UnwrapConversion(assign.Value);
                    if (ownedLocals is not null
                        && assignVal is ILocalReferenceOperation assignedLocal
                        && assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation
                        && ownedLocals.ContainsKey(assignedLocal.Local))
                    {
                        (disposedOrEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(assignedLocal.Local);
                        // Only treat field/property assignment as potentially completing if target holds the concrete writer type
                        if (SymbolEqualityComparer.Default.Equals(assign.Target.Type, assignedLocal.Type))
                        {
                            (completedOrPassed ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(assignedLocal.Local);
                        }
                    }

                    // STX1008: Storing a DOM view into a field/property/out parameter or outer local outside the using scope
                    if (usingDomDocs is not null
                        && assignVal.Type is INamedTypeSymbol assignType
                        && IsDomViewType(assignType, symbols)
                        && TryFindSourceDomDoc(assignVal, usingDomDocs, viewDerivedFromDoc, out ILocalSymbol? escapedAssignDoc))
                    {
                        bool escapesScope = assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation;
                        if (!escapesScope
                            && assign.Target is ILocalReferenceOperation targetLocal
                            && targetLocal.Local.DeclaringSyntaxReferences.Length > 0
                            && usingDomDocs.TryGetValue(escapedAssignDoc!, out SyntaxNode? docScope))
                        {
                            SyntaxNode targetDecl = targetLocal.Local.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken);
                            escapesScope = !docScope.Span.Contains(targetDecl.Span);
                        }

                        if (escapesScope)
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_escapingDomViewRule,
                                assign.Value.Syntax.GetLocation(),
                                assignType.Name,
                                escapedAssignDoc!.Name));
                        }
                    }
                    break;

                case IForEachLoopOperation foreachLoop when asyncSeqLocals is not null:
                    if (foreachLoop.IsAsynchronous
                        && UnwrapConversion(foreachLoop.Collection) is ILocalReferenceOperation seqLocal
                        && asyncSeqLocals.Contains(seqLocal.Local))
                    {
                        asyncSeqEnumerations ??= new Dictionary<ILocalSymbol, List<SyntaxNode>>(SymbolEqualityComparer.Default);
                        RecordEnumeration(asyncSeqEnumerations, seqLocal.Local, foreachLoop.Collection.Syntax);
                    }
                    break;
            }
        }

        // Report STX1007 (undisposed resources) and STX1009 (missing writer completion)
        if (ownedLocals is not null)
        {
            foreach (KeyValuePair<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type, bool IsUsing)> entry in ownedLocals)
            {
                ILocalSymbol local = entry.Key;
                IVariableDeclaratorOperation decl = entry.Value.Decl;
                INamedTypeSymbol type = entry.Value.Type;
                bool isUsing = entry.Value.IsUsing;
                bool localIsInAsyncCallable = IsInAsyncCallable(decl.Syntax);

                if (!isUsing && (disposedOrEscaped is null || !disposedOrEscaped.Contains(local)))
                {
                    bool preferAsyncDispose = localIsInAsyncCallable
                        && iAsyncDisposableType is not null
                        && type.AllInterfaces.Contains(iAsyncDisposableType, SymbolEqualityComparer.Default);
                    ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                        .Add(AsyncDisposeProperty, preferAsyncDispose ? "true" : "false");

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_undisposedResourceRule,
                        decl.Syntax.GetLocation(),
                        props,
                        local.Name,
                        type.Name));
                }

                INamedTypeSymbol lookupType = type.IsGenericType ? type.OriginalDefinition : type;
                if (completionMethodsByType.TryGetValue(lookupType, out (string? SyncMethod, string? AsyncMethod) completion)
                    && (completedOrPassed is null || !completedOrPassed.Contains(local)))
                {
                    string preferredCall;
                    bool canInsertCodeFix;
                    if (localIsInAsyncCallable && completion.AsyncMethod is not null)
                    {
                        preferredCall = completion.AsyncMethod;
                        canInsertCodeFix = true;
                    }
                    else if (completion.SyncMethod is not null)
                    {
                        preferredCall = completion.SyncMethod;
                        canInsertCodeFix = true;
                    }
                    else
                    {
                        // Async-only completion (e.g. Utf8XmlStreamWriter.CompleteAsync) inside a non-async method:
                        // report diagnostic for CompleteAsync(), but do not emit a broken `await` code fix.
                        preferredCall = completion.AsyncMethod!;
                        canInsertCodeFix = false;
                    }

                    ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                        .Add(CompletionMethodProperty, preferredCall)
                        .Add(CanInsertAwaitCompletionProperty, canInsertCodeFix ? "true" : "false");

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_missingWriterCompletionRule,
                        decl.Syntax.GetLocation(),
                        props,
                        preferredCall + "()",
                        local.Name));
                }
            }
        }

        // Report STX1011 (multiple async enumerable enumeration) excluding mutually exclusive branches and reassignments
        if (asyncSeqEnumerations is not null)
        {
            foreach (KeyValuePair<ILocalSymbol, List<SyntaxNode>> entry in asyncSeqEnumerations)
            {
                List<SyntaxNode> uses = entry.Value;
                if (uses.Count <= 1)
                {
                    continue;
                }

                List<int>? reassigns = null;
                asyncSeqReassignments?.TryGetValue(entry.Key, out reassigns);
                for (int i = 1; i < uses.Count; i++)
                {
                    SyntaxNode current = uses[i];
                    bool hasDominator = false;
                    for (int j = 0; j < i; j++)
                    {
                        SyntaxNode prev = uses[j];
                        if (AreMutuallyExclusive(prev, current))
                        {
                            continue;
                        }

                        if (reassigns is not null && reassigns.Exists(p => p > prev.Span.End && p < current.SpanStart))
                        {
                            continue;
                        }

                        hasDominator = true;
                        break;
                    }

                    if (hasDominator)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_multipleAsyncEnumerableRule,
                            current.GetLocation(),
                            entry.Key.Name));
                    }
                }
            }
        }
    }

    private static bool IsInAsyncCallable(SyntaxNode node)
    {
        SyntaxNode? current = node.Parent;
        while (current is not null)
        {
            switch (current)
            {
                case AnonymousFunctionExpressionSyntax anon:
                    return !anon.AsyncKeyword.IsKind(SyntaxKind.None);
                case LocalFunctionStatementSyntax localFunc:
                    return localFunc.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case MethodDeclarationSyntax method:
                    return method.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case AccessorDeclarationSyntax:
                case ConstructorDeclarationSyntax:
                case DestructorDeclarationSyntax:
                    return false;
            }

            current = current.Parent;
        }

        return false;
    }

    private static bool AreMutuallyExclusive(SyntaxNode first, SyntaxNode second)
    {
        // Walk ancestors of `first` to see if `first` and `second` sit in opposite branches of an if/else or switch
        var firstAncestors = new HashSet<SyntaxNode>(first.Ancestors());
        SyntaxNode? current = second;
        while (current is not null)
        {
            if (current.Parent is IfStatementSyntax ifStmt && firstAncestors.Contains(ifStmt))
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

            if (current is SwitchSectionSyntax secondSection
                && current.Parent is SwitchStatementSyntax switchStmt
                && firstAncestors.Contains(switchStmt))
            {
                SwitchSectionSyntax? firstSection = switchStmt.Sections.FirstOrDefault(s => s.Span.Contains(first.Span));
                if (firstSection is not null && !ReferenceEquals(firstSection, secondSection))
                {
                    return true;
                }
            }

            current = current.Parent;
        }

        return false;
    }

    private static bool IsOwningCreationOrFactory(IOperation value, INamedTypeSymbol expectedType)
    {
        if (value is IObjectCreationOperation)
        {
            return true;
        }

        if (value is IInvocationOperation invocation)
        {
            string name = invocation.TargetMethod.Name;
            return name.StartsWith("Parse", StringComparison.Ordinal)
                || name.StartsWith("From", StringComparison.Ordinal)
                || name.StartsWith("Create", StringComparison.Ordinal)
                || name.StartsWith("Deserialize", StringComparison.Ordinal)
                || name.StartsWith("ProcessToDocument", StringComparison.Ordinal)
                || SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, expectedType);
        }

        return false;
    }

    private static bool IsDeclaredInUsing(IVariableDeclaratorOperation decl)
    {
        SyntaxNode? current = decl.Syntax;
        while (current is not null)
        {
            if (current is UsingStatementSyntax)
            {
                return true;
            }

            if (current is LocalDeclarationStatementSyntax localDecl)
            {
                return !localDecl.UsingKeyword.IsKind(SyntaxKind.None);
            }

            current = current.Parent;
        }

        return false;
    }

    private static SyntaxNode GetUsingScope(IVariableDeclaratorOperation decl)
    {
        SyntaxNode? current = decl.Syntax;
        while (current is not null)
        {
            if (current is UsingStatementSyntax usingStmt)
            {
                return usingStmt;
            }

            if (current is LocalDeclarationStatementSyntax localDecl && localDecl.Parent is not null)
            {
                return localDecl.Parent;
            }

            current = current.Parent;
        }

        return decl.Syntax;
    }

    private static bool IsDomViewType(INamedTypeSymbol type, WellKnownSymbols symbols) =>
        SymbolEqualityComparer.Default.Equals(type, symbols.StxXmlElementView)
        || SymbolEqualityComparer.Default.Equals(type, symbols.StxXmlAttributeView)
        || SymbolEqualityComparer.Default.Equals(type, symbols.StxXmlNodeView);

    private static bool TryFindSourceDomDoc(
        IOperation operation,
        Dictionary<ILocalSymbol, SyntaxNode> usingDomDocs,
        Dictionary<ILocalSymbol, ILocalSymbol>? viewDerivedFromDoc,
        out ILocalSymbol? sourceDoc)
    {
        IOperation? current = UnwrapConversion(operation);
        while (current is not null)
        {
            switch (current)
            {
                case ILocalReferenceOperation localRef:
                    if (usingDomDocs.ContainsKey(localRef.Local))
                    {
                        sourceDoc = localRef.Local;
                        return true;
                    }

                    if (viewDerivedFromDoc is not null && viewDerivedFromDoc.TryGetValue(localRef.Local, out sourceDoc))
                    {
                        return true;
                    }

                    sourceDoc = null;
                    return false;

                case IPropertyReferenceOperation propRef:
                    current = propRef.Instance is not null ? UnwrapConversion(propRef.Instance) : null;
                    break;

                case IInvocationOperation inv:
                    current = inv.Instance is not null ? UnwrapConversion(inv.Instance) : null;
                    break;

                case IConditionalAccessOperation condAccess:
                    current = UnwrapConversion(condAccess.Operation);
                    break;

                default:
                    sourceDoc = null;
                    return false;
            }
        }

        sourceDoc = null;
        return false;
    }

    private static void RecordEnumeration(Dictionary<ILocalSymbol, List<SyntaxNode>> map, ILocalSymbol local, SyntaxNode node)
    {
        if (!map.TryGetValue(local, out List<SyntaxNode>? list))
        {
            list = [];
            map[local] = list;
        }

        list.Add(node);
    }

    private static void AddIfNotNull(HashSet<INamedTypeSymbol> set, INamedTypeSymbol? symbol)
    {
        if (symbol is not null)
        {
            set.Add(symbol);
        }
    }

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static IOperation UnwrapAwaitAndConversion(IOperation op)
    {
        while (true)
        {
            if (op is IConversionOperation conv)
            {
                op = conv.Operand;
            }
            else if (op is IAwaitOperation awaitOp)
            {
                op = awaitOp.Operation;
            }
            else
            {
                return op;
            }
        }
    }
}
