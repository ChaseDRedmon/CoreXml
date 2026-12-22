using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Packaging;

/// <summary>
/// Analyzes <c>System.Text.Xml.Packaging.Zip</c> security, usage, performance, and migration rules
/// (<c>STX8001</c>–<c>STX8005</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlPackagingZipAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string WriterNameProperty = "WriterName";
    public const string ReplacementMethodProperty = "ReplacementMethod";
    public const string FixKindInsertFinish = "InsertFinish";
    public const string FixKindInsertCompleteAsync = "InsertCompleteAsync";
    public const string FixKindReplaceCompleteWithAsync = "ReplaceCompleteWithAsync";
    public const string FixKindAddAwaitUsing = "AddAwaitUsing";
    public const string FixKindConvertToAwaitUsing = "ConvertToAwaitUsing";
    public const string FixKindReplaceReadDocWithReader = "ReplaceReadDocWithReader";
    public const string FixKindReplaceDomParseGetString = "ReplaceDomParseGetString";

    private static readonly DiagnosticDescriptor s_unsafeOptInRule = new(
        DiagnosticIds.UnsafeZipOrOpcOptIn,
        "Review dangerous ZIP/OPC security opt-ins and unbounded zip-bomb limits",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeZipOrOpcOptIn));

    private static readonly DiagnosticDescriptor s_invalidOrderingOrOverlapRule = new(
        DiagnosticIds.InvalidZipEntryOrderingOrOverlap,
        "Invalid stored-first entry ordering or overlapping part stream/writer on ZIP/OPC writer",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidZipEntryOrderingOrOverlap));

    private static readonly DiagnosticDescriptor s_missingWriterCompletionRule = new(
        DiagnosticIds.MissingZipWriterCompletion,
        "Call Finish() on ZIP/OPC writer or use await using and CompleteAsync() for async XmlZipXmlPartWriter",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MissingZipWriterCompletion));

    private static readonly DiagnosticDescriptor s_preferStreamingRule = new(
        DiagnosticIds.PreferStreamingZipPartXml,
        "Prefer streaming OpenPartXmlReader/OpenPartXmlWriter over full-part buffering or UTF-16 decoding",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferStreamingZipPartXml));

    private static readonly DiagnosticDescriptor s_migrateBclPackagingRule = new(
        DiagnosticIds.MigrateBclPackagingOrZip,
        "Migrate System.IO.Packaging.Package or ZipArchive with XML APIs to System.Text.Xml.Packaging.Zip",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateBclPackagingOrZip));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_unsafeOptInRule,
        s_invalidOrderingOrOverlapRule,
        s_missingWriterCompletionRule,
        s_preferStreamingRule,
        s_migrateBclPackagingRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            Compilation compilation = startContext.Compilation;

            var zipSymbols = PackagingZipSymbols.Create(compilation);
            if (zipSymbols.HasPackagingZip)
            {
                if (zipSymbols.OpcPackageOptions is not null || zipSymbols.XmlZipPackageLimits is not null)
                {
                    startContext.RegisterOperationAction(
                        ctx => AnalyzeSecurityAssignment(ctx, zipSymbols),
                        OperationKind.SimpleAssignment);
                }

                if (zipSymbols.OpcPackageWriter is not null
                    || zipSymbols.XmlZipPackageWriter is not null
                    || zipSymbols.XmlZipXmlPartWriter is not null)
                {
                    startContext.RegisterOperationBlockAction(
                        ctx => AnalyzeWriterBlock(ctx, zipSymbols));
                }

                if (zipSymbols.OpcPackageReader is not null
                    || zipSymbols.XmlZipPackageReader is not null
                    || zipSymbols.OpcPackageWriter is not null
                    || zipSymbols.XmlZipPackageWriter is not null)
                {
                    startContext.RegisterOperationAction(
                        ctx => AnalyzeStreamingPerformanceInvocation(ctx, zipSymbols),
                        OperationKind.Invocation);
                }
            }

            var migrationSymbols = MigrationSymbols.Create(compilation);
            if (migrationSymbols.ShouldAnalyze)
            {
                if (migrationSymbols.BclPackage is not null)
                {
                    startContext.RegisterOperationAction(
                        ctx => AnalyzeBclPackageInvocation(ctx, migrationSymbols.BclPackage),
                        OperationKind.Invocation);
                }

                if (migrationSymbols.BclZipArchive is not null && migrationSymbols.HasAnyXmlType)
                {
                    startContext.RegisterOperationBlockAction(
                        ctx => AnalyzeZipArchiveWithXmlBlock(ctx, migrationSymbols));
                }
            }
        });
    }

    // STX8001: Dangerous ZIP/OPC opt-ins and unbounded zip-bomb limits
    private static void AnalyzeSecurityAssignment(OperationAnalysisContext context, PackagingZipSymbols symbols)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation propRef)
        {
            return;
        }

        INamedTypeSymbol? containingType = propRef.Property.ContainingType;
        string propName = propRef.Property.Name;

        if (symbols.OpcPackageOptions is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.OpcPackageOptions))
        {
            if (string.Equals(propName, "AllowExternalRelationships", StringComparison.Ordinal)
                && IsConstantTrue(assignment.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "Enabling 'OpcPackageOptions.AllowExternalRelationships' weakens SSRF and remote template injection protections; keep it false unless external targets are strictly validated"));
            }
            else if (string.Equals(propName, "AllowInterleavedPieceParts", StringComparison.Ordinal)
                && IsConstantTrue(assignment.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "Enabling 'OpcPackageOptions.AllowInterleavedPieceParts' expands ECMA-376 part parsing surface; keep it false unless interleaved piece parts are explicitly required"));
            }

            return;
        }

        if (symbols.XmlZipPackageLimits is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlZipPackageLimits))
        {
            if (string.Equals(propName, "AllowNestedArchives", StringComparison.Ordinal)
                && IsConstantTrue(assignment.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "Enabling 'XmlZipPackageLimits.AllowNestedArchives' permits nested archive payloads; keep it false for untrusted input"));
            }
            else if (string.Equals(propName, "MaxCompressionRatio", StringComparison.Ordinal)
                && TryGetConstantDouble(assignment.Value, out double ratio)
                && (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0.0))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "'XmlZipPackageLimits.MaxCompressionRatio' must be a finite positive limit to defend against decompression bombs"));
            }
            else if (string.Equals(propName, "MaxEntryBytes", StringComparison.Ordinal)
                && TryGetConstantInt64(assignment.Value, out long maxEntryBytes)
                && (maxEntryBytes <= 0 || maxEntryBytes == long.MaxValue))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "'XmlZipPackageLimits.MaxEntryBytes' must be a bounded positive limit (not <= 0 or long.MaxValue) to defend against decompression bombs"));
            }
            else if (string.Equals(propName, "MaxTotalBytes", StringComparison.Ordinal)
                && TryGetConstantInt64(assignment.Value, out long maxTotalBytes)
                && (maxTotalBytes <= 0 || maxTotalBytes == long.MaxValue))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "'XmlZipPackageLimits.MaxTotalBytes' must be a bounded positive limit (not <= 0 or long.MaxValue) to defend against decompression bombs"));
            }
            else if (string.Equals(propName, "MaxEntries", StringComparison.Ordinal)
                && TryGetConstantInt32(assignment.Value, out int maxEntries)
                && (maxEntries <= 0 || maxEntries == int.MaxValue))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assignment.Syntax.GetLocation(),
                    "'XmlZipPackageLimits.MaxEntries' must be a bounded positive limit (not <= 0 or int.MaxValue) to defend against zip-bomb archives"));
            }
        }
    }

    // STX8002 (ordering/overlap) & STX8003 (explicit Finish / await using + CompleteAsync)
    private static void AnalyzeWriterBlock(OperationBlockAnalysisContext context, PackagingZipSymbols symbols)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)>? packageWriters = null;
            HashSet<ILocalSymbol>? finishedWriters = null;
            HashSet<ILocalSymbol>? escapedPackageWriters = null;

            Dictionary<ILocalSymbol, PartWriterState>? partWriters = null;
            Dictionary<ISymbol, List<WriterEntryWrite>>? entryWritesByWriter = null;
            List<OpenEntryRecord>? openEntries = null;
            Dictionary<ISymbol, List<int>>? writerReassignments = null;
            Dictionary<ILocalSymbol, List<DisposeSite>>? streamDisposes = null;

            foreach (IOperation op in block.Descendants())
            {
                switch (op)
                {
                    case IVariableDeclaratorOperation decl when decl.Initializer is not null:
                        IOperation initVal = UnwrapAwaitAndConversion(decl.Initializer.Value);
                        if (decl.Symbol.Type is INamedTypeSymbol localType)
                        {
                            if (IsPackageWriterType(localType, symbols)
                                && IsPackageWriterFactoryCall(initVal, localType))
                            {
                                packageWriters ??= new Dictionary<ILocalSymbol, (IVariableDeclaratorOperation, INamedTypeSymbol)>(SymbolEqualityComparer.Default);
                                packageWriters[decl.Symbol] = (decl, localType);
                            }

                            if (symbols.XmlZipXmlPartWriter is not null
                                && SymbolEqualityComparer.Default.Equals(localType, symbols.XmlZipXmlPartWriter)
                                && IsOpenPartWriterCall(initVal, symbols))
                            {
                                partWriters ??= new Dictionary<ILocalSymbol, PartWriterState>(SymbolEqualityComparer.Default);
                                partWriters[decl.Symbol] = new PartWriterState(decl);
                            }
                        }

                        if (initVal is IInvocationOperation openInitInv
                            && IsEntryOpenMethod(openInitInv.TargetMethod, symbols, out bool _)
                            && TryGetReceiverSymbol(openInitInv.Instance, out ISymbol? initWriterSym))
                        {
                            SyntaxNode? scope = GetActiveResourceScope(decl);
                            if (scope is not null)
                            {
                                openEntries ??= [];
                                openEntries.Add(new OpenEntryRecord(decl.Symbol, initWriterSym!, openInitInv, scope));
                            }
                        }
                        break;

                    case ISimpleAssignmentOperation assign:
                        if (assign.Target is ILocalReferenceOperation targetLocal)
                        {
                            if (IsPackageWriterType(targetLocal.Local.Type, symbols))
                            {
                                writerReassignments ??= new Dictionary<ISymbol, List<int>>(SymbolEqualityComparer.Default);
                                RecordReassignment(writerReassignments, targetLocal.Local, assign.Syntax.SpanStart);
                            }
                        }

                        IOperation assignedVal = UnwrapConversion(assign.Value);
                        if (assignedVal is ILocalReferenceOperation assignedLocal
                            && assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation)
                        {
                            if (packageWriters is not null && packageWriters.ContainsKey(assignedLocal.Local))
                            {
                                (escapedPackageWriters ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(assignedLocal.Local);
                            }

                            if (partWriters is not null && partWriters.TryGetValue(assignedLocal.Local, out PartWriterState? escapedPw))
                            {
                                escapedPw.Escaped = true;
                            }
                        }
                        break;

                    case IReturnOperation ret when ret.ReturnedValue is not null:
                        IOperation retVal = UnwrapConversion(ret.ReturnedValue);
                        if (retVal is ILocalReferenceOperation retLocal)
                        {
                            if (packageWriters is not null && packageWriters.ContainsKey(retLocal.Local))
                            {
                                (escapedPackageWriters ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(retLocal.Local);
                            }

                            if (partWriters is not null && partWriters.TryGetValue(retLocal.Local, out PartWriterState? retPw))
                            {
                                retPw.Escaped = true;
                            }
                        }
                        break;

                    case IUsingOperation usingOp:
                        if (GetSingleUsingResourceLocal(usingOp) is ILocalSymbol usingResLocal)
                        {
                            streamDisposes ??= new Dictionary<ILocalSymbol, List<DisposeSite>>(SymbolEqualityComparer.Default);
                            RecordDispose(streamDisposes, usingResLocal, usingOp.Syntax.Span.End, usingOp.Syntax);
                        }
                        break;

                    case IInvocationOperation inv:
                        HandleWriterInvocation(
                            inv,
                            symbols,
                            packageWriters,
                            ref finishedWriters,
                            ref escapedPackageWriters,
                            partWriters,
                            ref entryWritesByWriter,
                            ref streamDisposes);
                        break;
                }
            }

            // Evaluate STX8002 (a): WriteStoredFirstEntry after another entry write (or duplicate WriteStoredFirstEntry)
            if (entryWritesByWriter is not null)
            {
                ReportStoredFirstOrderingViolations(context, entryWritesByWriter, writerReassignments);
            }

            // Evaluate STX8002 (b): Opening a second part stream/writer while an earlier one is still open
            if (openEntries is not null && entryWritesByWriter is not null)
            {
                ReportOverlappingPartWriterViolations(context, openEntries, entryWritesByWriter, streamDisposes, writerReassignments);
            }

            // Evaluate STX8003 (a): Explicit Finish() on OpcPackageWriter / XmlZipPackageWriter
            if (packageWriters is not null)
            {
                ReportMissingPackageFinish(context, packageWriters, finishedWriters, escapedPackageWriters);
            }

            // Evaluate STX8003 (b): await using + await CompleteAsync() on XmlZipXmlPartWriter when *Async methods are called
            if (partWriters is not null)
            {
                ReportAsyncPartWriterLifecycle(context, partWriters);
            }
        }
    }

    private static void HandleWriterInvocation(
        IInvocationOperation inv,
        PackagingZipSymbols symbols,
        Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)>? packageWriters,
        ref HashSet<ILocalSymbol>? finishedWriters,
        ref HashSet<ILocalSymbol>? escapedPackageWriters,
        Dictionary<ILocalSymbol, PartWriterState>? partWriters,
        ref Dictionary<ISymbol, List<WriterEntryWrite>>? entryWritesByWriter,
        ref Dictionary<ILocalSymbol, List<DisposeSite>>? streamDisposes)
    {
        IMethodSymbol method = inv.TargetMethod;
        string methodName = method.Name;

        // Track explicit Dispose / DisposeAsync / Close on locals for STX8002 overlap suppression
        if (inv.Instance is not null
            && UnwrapConversion(inv.Instance) is ILocalReferenceOperation disposedLocalRef
            && methodName is "Dispose" or "DisposeAsync" or "Close")
        {
            streamDisposes ??= new Dictionary<ILocalSymbol, List<DisposeSite>>(SymbolEqualityComparer.Default);
            RecordDispose(streamDisposes, disposedLocalRef.Local, inv.Syntax.Span.End, inv.Syntax);
        }

        // Track Finish() on OpcPackageWriter / XmlZipPackageWriter (STX8003)
        if (packageWriters is not null
            && inv.Instance is ILocalReferenceOperation instLocal
            && packageWriters.ContainsKey(instLocal.Local)
            && string.Equals(methodName, "Finish", StringComparison.Ordinal))
        {
            (finishedWriters ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(instLocal.Local);
        }

        // Track escaping package writers / part writers passed to methods taking the concrete writer type
        if (packageWriters is not null || partWriters is not null)
        {
            foreach (IArgumentOperation arg in inv.Arguments)
            {
                if (UnwrapConversion(arg.Value) is ILocalReferenceOperation argLocal
                    && arg.Parameter is not null
                    && SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, argLocal.Local.Type))
                {
                    if (packageWriters is not null && packageWriters.ContainsKey(argLocal.Local))
                    {
                        (escapedPackageWriters ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(argLocal.Local);
                    }

                    if (partWriters is not null && partWriters.TryGetValue(argLocal.Local, out PartWriterState? passedPw))
                    {
                        passedPw.Escaped = true;
                    }
                }
            }
        }

        // Track XmlZipXmlPartWriter async calls and completion calls (STX8003)
        if (partWriters is not null
            && symbols.XmlZipXmlPartWriter is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.XmlZipXmlPartWriter)
            && inv.Instance is not null
            && UnwrapConversion(inv.Instance) is ILocalReferenceOperation pwLocalRef
            && partWriters.TryGetValue(pwLocalRef.Local, out PartWriterState? pwState))
        {
            if (string.Equals(methodName, "CompleteAsync", StringComparison.Ordinal))
            {
                pwState.UsesAsync = true;
                pwState.HasCompleteAsync = true;
            }
            else if (string.Equals(methodName, "Complete", StringComparison.Ordinal))
            {
                pwState.SyncCompleteInvocations ??= [];
                pwState.SyncCompleteInvocations.Add(inv);
            }
            else if (!string.Equals(methodName, "DisposeAsync", StringComparison.Ordinal)
                && methodName.EndsWith("Async", StringComparison.Ordinal))
            {
                pwState.UsesAsync = true;
            }
        }

        // Track entry-writing/opening invocations on XmlZipPackageWriter / OpcPackageWriter (STX8002)
        if (IsAnyEntryWriteMethod(method, symbols, out EntryWriteKind writeKind)
            && TryGetReceiverSymbol(inv.Instance, out ISymbol? writerSymbol))
        {
            entryWritesByWriter ??= new Dictionary<ISymbol, List<WriterEntryWrite>>(SymbolEqualityComparer.Default);
            if (!entryWritesByWriter.TryGetValue(writerSymbol!, out List<WriterEntryWrite>? list))
            {
                list = [];
                entryWritesByWriter[writerSymbol!] = list;
            }

            list.Add(new WriterEntryWrite(writeKind, inv));
        }
    }

    private static void ReportStoredFirstOrderingViolations(
        OperationBlockAnalysisContext context,
        Dictionary<ISymbol, List<WriterEntryWrite>> entryWritesByWriter,
        Dictionary<ISymbol, List<int>>? writerReassignments)
    {
        foreach (KeyValuePair<ISymbol, List<WriterEntryWrite>> kvp in entryWritesByWriter)
        {
            List<WriterEntryWrite> writes = kvp.Value;
            if (writes.Count < 2)
            {
                continue;
            }

            List<int>? reassigns = null;
            writerReassignments?.TryGetValue(kvp.Key, out reassigns);

            writes.Sort(static (a, b) => a.Invocation.Syntax.SpanStart.CompareTo(b.Invocation.Syntax.SpanStart));

            for (int i = 1; i < writes.Count; i++)
            {
                WriterEntryWrite current = writes[i];
                if (current.Kind != EntryWriteKind.WriteStoredFirstEntry)
                {
                    continue;
                }

                for (int j = 0; j < i; j++)
                {
                    WriterEntryWrite prior = writes[j];
                    if (prior.Kind is not (EntryWriteKind.AddEntry or EntryWriteKind.OpenEntryStream or EntryWriteKind.OpenXmlWriter or EntryWriteKind.WriteStoredFirstEntry))
                    {
                        continue;
                    }

                    if (AreMutuallyExclusive(prior.Invocation.Syntax, current.Invocation.Syntax))
                    {
                        continue;
                    }

                    if (HasPositionBetween(reassigns, prior.Invocation.Syntax.Span.End, current.Invocation.Syntax.SpanStart))
                    {
                        continue;
                    }

                    string msg = prior.Kind == EntryWriteKind.WriteStoredFirstEntry
                        ? "'WriteStoredFirstEntry' can only be called once as the first entry of a ZIP container"
                        : "'WriteStoredFirstEntry' must be called before any other entry is written via 'AddEntry', 'OpenEntryStream', or 'OpenXmlWriter'";
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOrderingOrOverlapRule,
                        current.Invocation.Syntax.GetLocation(),
                        msg));
                    break;
                }
            }
        }
    }

    private static void ReportOverlappingPartWriterViolations(
        OperationBlockAnalysisContext context,
        List<OpenEntryRecord> openEntries,
        Dictionary<ISymbol, List<WriterEntryWrite>> entryWritesByWriter,
        Dictionary<ILocalSymbol, List<DisposeSite>>? streamDisposes,
        Dictionary<ISymbol, List<int>>? writerReassignments)
    {
        var reportedInvocations = new HashSet<SyntaxNode>();

        foreach (OpenEntryRecord open in openEntries)
        {
            if (!entryWritesByWriter.TryGetValue(open.WriterSymbol, out List<WriterEntryWrite>? writes))
            {
                continue;
            }

            List<DisposeSite>? disposes = null;
            streamDisposes?.TryGetValue(open.EntryLocal, out disposes);
            List<int>? reassigns = null;
            writerReassignments?.TryGetValue(open.WriterSymbol, out reassigns);

            foreach (WriterEntryWrite next in writes)
            {
                if (ReferenceEquals(next.Invocation, open.OpenInvocation))
                {
                    continue;
                }

                SyntaxNode nextSyntax = next.Invocation.Syntax;
                if (nextSyntax.SpanStart <= open.OpenInvocation.Syntax.Span.End)
                {
                    continue;
                }

                if (!open.ActiveScope.Span.Contains(nextSyntax.Span))
                {
                    continue;
                }

                if (reportedInvocations.Contains(nextSyntax))
                {
                    continue;
                }

                if (AreMutuallyExclusive(open.OpenInvocation.Syntax, nextSyntax))
                {
                    continue;
                }

                if (HasPositionBetween(reassigns, open.OpenInvocation.Syntax.Span.End, nextSyntax.SpanStart))
                {
                    continue;
                }

                if (IsDisposedBefore(disposes, open.OpenInvocation.Syntax.Span.End, nextSyntax))
                {
                    continue;
                }

                reportedInvocations.Add(nextSyntax);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidOrderingOrOverlapRule,
                    nextSyntax.GetLocation(),
                    $"Cannot invoke '{next.Invocation.TargetMethod.Name}' while earlier entry stream/writer '{open.EntryLocal.Name}' is still open; dispose '{open.EntryLocal.Name}' first"));
            }
        }
    }

    private static void ReportMissingPackageFinish(
        OperationBlockAnalysisContext context,
        Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)> packageWriters,
        HashSet<ILocalSymbol>? finishedWriters,
        HashSet<ILocalSymbol>? escapedPackageWriters)
    {
        foreach (KeyValuePair<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)> entry in packageWriters)
        {
            ILocalSymbol local = entry.Key;
            if ((finishedWriters is not null && finishedWriters.Contains(local))
                || (escapedPackageWriters is not null && escapedPackageWriters.Contains(local)))
            {
                continue;
            }

            bool canInsert = entry.Value.Decl.Syntax.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>()?.Parent is BlockSyntax;
            ImmutableDictionary<string, string?> props = canInsert
                ? ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindInsertFinish)
                    .Add(WriterNameProperty, local.Name)
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(
                s_missingWriterCompletionRule,
                entry.Value.Decl.Syntax.GetLocation(),
                props,
                $"Call '{local.Name}.Finish()' explicitly before disposal so central directory and manifest errors are not deferred to Dispose()"));
        }
    }

    private static void ReportAsyncPartWriterLifecycle(
        OperationBlockAnalysisContext context,
        Dictionary<ILocalSymbol, PartWriterState> partWriters)
    {
        foreach (KeyValuePair<ILocalSymbol, PartWriterState> entry in partWriters)
        {
            ILocalSymbol local = entry.Key;
            PartWriterState state = entry.Value;
            if (!state.UsesAsync || state.Escaped)
            {
                continue;
            }

            SyntaxNode declSyntax = state.Declarator.Syntax;
            bool isAsyncCallable = IsInAsyncCallable(declSyntax);
            bool hasAwaitUsing = HasAwaitUsing(declSyntax, out bool hasSyncUsing, out Location? usingLocation);

            if (!hasAwaitUsing)
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty;
                if (isAsyncCallable)
                {
                    string fixKind = hasSyncUsing ? FixKindConvertToAwaitUsing : FixKindAddAwaitUsing;
                    props = props.Add(FixKindProperty, fixKind);
                }

                string msg = hasSyncUsing
                    ? $"Use 'await using' instead of synchronous 'using' for '{local.Name}' when calling asynchronous XmlZipXmlPartWriter methods"
                    : $"Dispose '{local.Name}' with 'await using' when calling asynchronous XmlZipXmlPartWriter methods";

                context.ReportDiagnostic(Diagnostic.Create(
                    s_missingWriterCompletionRule,
                    usingLocation ?? declSyntax.GetLocation(),
                    props,
                    msg));
            }

            if (state.SyncCompleteInvocations is not null)
            {
                foreach (IInvocationOperation syncComplete in state.SyncCompleteInvocations)
                {
                    ImmutableDictionary<string, string?> props = isAsyncCallable
                        ? ImmutableDictionary<string, string?>.Empty
                            .Add(FixKindProperty, FixKindReplaceCompleteWithAsync)
                            .Add(WriterNameProperty, local.Name)
                        : ImmutableDictionary<string, string?>.Empty;

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_missingWriterCompletionRule,
                        syncComplete.Syntax.GetLocation(),
                        props,
                        $"Use 'await {local.Name}.CompleteAsync()' instead of synchronous '{local.Name}.Complete()' after asynchronous XmlZipXmlPartWriter calls"));
                }
            }
            else if (!state.HasCompleteAsync)
            {
                bool canInsert = isAsyncCallable
                    && declSyntax.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>()?.Parent is BlockSyntax;
                ImmutableDictionary<string, string?> props = canInsert
                    ? ImmutableDictionary<string, string?>.Empty
                        .Add(FixKindProperty, FixKindInsertCompleteAsync)
                        .Add(WriterNameProperty, local.Name)
                    : ImmutableDictionary<string, string?>.Empty;

                context.ReportDiagnostic(Diagnostic.Create(
                    s_missingWriterCompletionRule,
                    declSyntax.GetLocation(),
                    props,
                    $"Call 'await {local.Name}.CompleteAsync()' before disposal when using asynchronous XmlZipXmlPartWriter methods"));
            }
        }
    }

    // STX8004: Prefer streaming OpenPartXmlReader/OpenXmlReader/OpenPartXmlWriter/OpenXmlWriter
    private static void AnalyzeStreamingPerformanceInvocation(
        OperationAnalysisContext context,
        PackagingZipSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containingType = method.ContainingType;

        // Pattern A: Encoding.UTF8.GetString(reader.ReadPartBytes(...)) or reader.ReadEntryBytes(...)
        if (symbols.EncodingType is not null
            && string.Equals(method.Name, "GetString", StringComparison.Ordinal)
            && DerivesFromOrEquals(containingType, symbols.EncodingType)
            && IsUtf8EncodingExpression(invocation.Instance, symbols.EncodingType)
            && invocation.Arguments.Length == 1)
        {
            IOperation argVal = UnwrapConversion(invocation.Arguments[0].Value);
            if (TryMatchReadBytesCall(argVal, symbols, out IInvocationOperation? readBytesCall, out string? streamingReaderMethod))
            {
                // If wrapped inside Dom.XmlDocument.Parse(Encoding.UTF8.GetString(reader.ReadPartBytes(path[, opts]))),
                // offer a safe, compiling rewrite to reader.ReadPartXmlDocument(path[, opts]) (or ReadXmlDocument).
                if (IsInsideDomDocumentParse(invocation, symbols, out IInvocationOperation? domParseCall, out string? readDocMethod))
                {
                    // Dom.XmlDocument.Parse(string, Utf8XmlReaderOptions = default, int maxDocumentBytes = ...)
                    // has 3 IOperation arguments (with defaults materialized), so check Parameter.Type and DefaultValue.
                    bool canAutoFix = domParseCall!.Arguments.Length == 3
                        && symbols.Utf8XmlReaderOptions is not null
                        && SymbolEqualityComparer.Default.Equals(domParseCall.Arguments[1].Parameter?.Type, symbols.Utf8XmlReaderOptions)
                        && domParseCall.Arguments[2].ArgumentKind == ArgumentKind.DefaultValue;
                    ImmutableDictionary<string, string?> props = canAutoFix
                        ? ImmutableDictionary<string, string?>.Empty
                            .Add(FixKindProperty, FixKindReplaceDomParseGetString)
                            .Add(ReplacementMethodProperty, readDocMethod!)
                        : ImmutableDictionary<string, string?>.Empty;

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_preferStreamingRule,
                        domParseCall.Syntax.GetLocation(),
                        props,
                        $"Avoid buffering UTF-8 bytes and decoding to string before 'XmlDocument.Parse'; use '{readDocMethod}' or streaming '{streamingReaderMethod}'"));
                    return;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferStreamingRule,
                    invocation.Syntax.GetLocation(),
                    $"Avoid buffering '{readBytesCall!.TargetMethod.Name}' and decoding via 'Encoding.UTF8.GetString'; prefer streaming '{streamingReaderMethod}' when streaming suffices"));
                return;
            }
        }

        // Pattern B: OpcPackageReader.ReadPartXmlDocument(...) / XmlZipPackageReader.ReadXmlDocument(...)
        bool isOpcReadDoc = symbols.OpcPackageReader is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.OpcPackageReader)
            && string.Equals(method.Name, "ReadPartXmlDocument", StringComparison.Ordinal);
        bool isZipReadDoc = symbols.XmlZipPackageReader is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlZipPackageReader)
            && string.Equals(method.Name, "ReadXmlDocument", StringComparison.Ordinal);

        if (isOpcReadDoc || isZipReadDoc)
        {
            // When directly returned or assigned to a field/property, caller explicitly requires XmlDocument.
            if (IsDirectlyReturnedOrStoredExternally(invocation))
            {
                return;
            }

            string replacementMethod = isOpcReadDoc ? "OpenPartXmlReader" : "OpenXmlReader";
            ImmutableDictionary<string, string?> props = CanReplaceReadDocWithStreamingReader(invocation)
                ? ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindReplaceReadDocWithReader)
                    .Add(ReplacementMethodProperty, replacementMethod)
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(
                s_preferStreamingRule,
                invocation.Syntax.GetLocation(),
                props,
                $"Prefer streaming '{replacementMethod}' over '{method.Name}' when full DOM materialization is not required"));
            return;
        }

        // Pattern C: writer.AddPart(path, xmlContentType, Encoding.UTF8.GetBytes(...)) or writer.AddEntry("*.xml", Encoding.UTF8.GetBytes(...))
        if (symbols.EncodingType is not null)
        {
            bool isOpcAddPart = symbols.OpcPackageWriter is not null
                && SymbolEqualityComparer.Default.Equals(containingType, symbols.OpcPackageWriter)
                && string.Equals(method.Name, "AddPart", StringComparison.Ordinal)
                && invocation.Arguments.Length >= 3
                && IsXmlContentTypeConstant(invocation.Arguments[1].Value)
                && IsUtf8GetBytesCall(invocation.Arguments[2].Value, symbols.EncodingType);

            bool isZipAddEntry = symbols.XmlZipPackageWriter is not null
                && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlZipPackageWriter)
                && string.Equals(method.Name, "AddEntry", StringComparison.Ordinal)
                && invocation.Arguments.Length >= 2
                && IsXmlPathConstant(invocation.Arguments[0].Value)
                && IsUtf8GetBytesCall(invocation.Arguments[1].Value, symbols.EncodingType);

            if (isOpcAddPart || isZipAddEntry)
            {
                string writerMethod = isOpcAddPart ? "OpenPartXmlWriter" : "OpenXmlWriter";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferStreamingRule,
                    invocation.Syntax.GetLocation(),
                    $"Prefer streaming '{writerMethod}' over '{method.Name}' with 'Encoding.UTF8.GetBytes' to avoid buffering full XML payloads"));
            }
        }
    }

    // STX8005: Migrate System.IO.Packaging.Package or ZipArchive paired with XML APIs
    private static void AnalyzeBclPackageInvocation(OperationAnalysisContext context, INamedTypeSymbol bclPackageType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, bclPackageType)
            && string.Equals(invocation.TargetMethod.Name, "Open", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclPackagingRule,
                invocation.Syntax.GetLocation(),
                "Consider migrating 'System.IO.Packaging.Package' to bounded, zero-trust 'System.Text.Xml.Packaging.Zip.OpcPackageReader' or 'OpcPackageWriter'"));
        }
    }

    private static void AnalyzeZipArchiveWithXmlBlock(OperationBlockAnalysisContext context, MigrationSymbols symbols)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            List<IObjectCreationOperation>? zipCreations = null;
            bool usesXml = false;

            foreach (IOperation op in block.Descendants())
            {
                switch (op)
                {
                    case IObjectCreationOperation creation:
                        if (SymbolEqualityComparer.Default.Equals(creation.Type, symbols.BclZipArchive))
                        {
                            (zipCreations ??= []).Add(creation);
                        }
                        else if (symbols.IsXmlType(creation.Type))
                        {
                            usesXml = true;
                        }
                        break;

                    case IInvocationOperation inv:
                        if (symbols.IsXmlType(inv.TargetMethod.ContainingType)
                            || symbols.IsXmlType(inv.TargetMethod.ReturnType))
                        {
                            usesXml = true;
                        }
                        break;

                    case IVariableDeclaratorOperation decl:
                        if (symbols.IsXmlType(decl.Symbol.Type))
                        {
                            usesXml = true;
                        }
                        break;
                }
            }

            if (!usesXml || zipCreations is null)
            {
                continue;
            }

            foreach (IObjectCreationOperation zipCreation in zipCreations)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateBclPackagingRule,
                    zipCreation.Syntax.GetLocation(),
                    "Consider migrating 'System.IO.Compression.ZipArchive' paired with XML APIs to bounded, zero-trust 'XmlZipPackageReader'/'XmlZipPackageWriter' (or 'OpcPackageReader'/'OpcPackageWriter' for OPC containers)"));
            }
        }
    }

    private static bool TryMatchReadBytesCall(
        IOperation argVal,
        PackagingZipSymbols symbols,
        out IInvocationOperation? readBytesCall,
        out string? streamingReaderMethod)
    {
        readBytesCall = null;
        streamingReaderMethod = null;

        if (argVal is IInvocationOperation inv)
        {
            if (IsReadBytesMethod(inv.TargetMethod, symbols, out streamingReaderMethod))
            {
                readBytesCall = inv;
                return true;
            }
        }
        else if (argVal is ILocalReferenceOperation localRef)
        {
            // Follow single-local initialization: var bytes = reader.ReadPartBytes(path); var xml = Encoding.UTF8.GetString(bytes);
            if (localRef.Local.DeclaringSyntaxReferences.Length == 1
                && localRef.Local.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } initExpr }
                && argVal.SemanticModel is not null)
            {
                IOperation? initOp = argVal.SemanticModel.GetOperation(initExpr);
                if (initOp is not null && UnwrapConversion(initOp) is IInvocationOperation initInv
                    && IsReadBytesMethod(initInv.TargetMethod, symbols, out streamingReaderMethod))
                {
                    readBytesCall = initInv;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsReadBytesMethod(IMethodSymbol method, PackagingZipSymbols symbols, out string? streamingReaderMethod)
    {
        if (symbols.OpcPackageReader is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.OpcPackageReader)
            && string.Equals(method.Name, "ReadPartBytes", StringComparison.Ordinal))
        {
            streamingReaderMethod = "OpenPartXmlReader";
            return true;
        }

        if (symbols.XmlZipPackageReader is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.XmlZipPackageReader)
            && string.Equals(method.Name, "ReadEntryBytes", StringComparison.Ordinal))
        {
            streamingReaderMethod = "OpenXmlReader";
            return true;
        }

        streamingReaderMethod = null;
        return false;
    }

    private static bool IsInsideDomDocumentParse(
        IInvocationOperation getStringCall,
        PackagingZipSymbols symbols,
        out IInvocationOperation? parseCall,
        out string? readDocMethod)
    {
        parseCall = null;
        readDocMethod = null;

        if (symbols.StxDomXmlDocument is null)
        {
            return false;
        }

        IOperation? parent = getStringCall.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        if (parent is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation inv }
            && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxDomXmlDocument)
            && string.Equals(inv.TargetMethod.Name, "Parse", StringComparison.Ordinal))
        {
            IOperation argVal = UnwrapConversion(getStringCall.Arguments[0].Value);
            if (argVal is IInvocationOperation directReadInv)
            {
                if (symbols.OpcPackageReader is not null
                    && SymbolEqualityComparer.Default.Equals(directReadInv.TargetMethod.ContainingType, symbols.OpcPackageReader)
                    && string.Equals(directReadInv.TargetMethod.Name, "ReadPartBytes", StringComparison.Ordinal))
                {
                    parseCall = inv;
                    readDocMethod = "ReadPartXmlDocument";
                    return true;
                }

                if (symbols.XmlZipPackageReader is not null
                    && SymbolEqualityComparer.Default.Equals(directReadInv.TargetMethod.ContainingType, symbols.XmlZipPackageReader)
                    && string.Equals(directReadInv.TargetMethod.Name, "ReadEntryBytes", StringComparison.Ordinal))
                {
                    parseCall = inv;
                    readDocMethod = "ReadXmlDocument";
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsDirectlyReturnedOrStoredExternally(IInvocationOperation invocation)
    {
        IOperation? parent = invocation.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent is IReturnOperation
            || (parent is ISimpleAssignmentOperation assign
                && assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation);
    }

    private static bool CanReplaceReadDocWithStreamingReader(IInvocationOperation invocation)
    {
        if (invocation.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax { Type.IsVar: true }
                }
            })
        {
            return false;
        }

        if (invocation.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = invocation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            // Allow discard assignment: _ = doc;
            if (localRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discardAssign
                && ReferenceEquals(discardAssign.Value, localRef))
            {
                continue;
            }

            // Allow explicit doc.Dispose()
            if (localRef.Parent is IInvocationOperation call
                && ReferenceEquals(call.Instance, localRef)
                && string.Equals(call.TargetMethod.Name, "Dispose", StringComparison.Ordinal)
                && call.Arguments.Length == 0)
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool IsPackageWriterType(ITypeSymbol type, PackagingZipSymbols symbols) =>
        (symbols.OpcPackageWriter is not null && SymbolEqualityComparer.Default.Equals(type, symbols.OpcPackageWriter))
        || (symbols.XmlZipPackageWriter is not null && SymbolEqualityComparer.Default.Equals(type, symbols.XmlZipPackageWriter));

    private static bool IsPackageWriterFactoryCall(IOperation value, INamedTypeSymbol expectedType) =>
        value is IInvocationOperation inv
        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, expectedType)
        && string.Equals(inv.TargetMethod.Name, "Create", StringComparison.Ordinal);

    private static bool IsOpenPartWriterCall(IOperation value, PackagingZipSymbols symbols)
    {
        if (value is not IInvocationOperation inv)
        {
            return false;
        }

        return (symbols.OpcPackageWriter is not null
                && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.OpcPackageWriter)
                && string.Equals(inv.TargetMethod.Name, "OpenPartXmlWriter", StringComparison.Ordinal))
            || (symbols.XmlZipPackageWriter is not null
                && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.XmlZipPackageWriter)
                && string.Equals(inv.TargetMethod.Name, "OpenXmlWriter", StringComparison.Ordinal));
    }

    private static bool IsEntryOpenMethod(IMethodSymbol method, PackagingZipSymbols symbols, out bool isOpc)
    {
        if (symbols.OpcPackageWriter is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.OpcPackageWriter)
            && method.Name is "OpenPartStream" or "OpenPartXmlWriter")
        {
            isOpc = true;
            return true;
        }

        if (symbols.XmlZipPackageWriter is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.XmlZipPackageWriter)
            && method.Name is "OpenEntryStream" or "OpenXmlWriter")
        {
            isOpc = false;
            return true;
        }

        isOpc = false;
        return false;
    }

    private static bool IsAnyEntryWriteMethod(IMethodSymbol method, PackagingZipSymbols symbols, out EntryWriteKind kind)
    {
        if (symbols.XmlZipPackageWriter is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.XmlZipPackageWriter))
        {
            switch (method.Name)
            {
                case "WriteStoredFirstEntry":
                    kind = EntryWriteKind.WriteStoredFirstEntry;
                    return true;
                case "AddEntry":
                    kind = EntryWriteKind.AddEntry;
                    return true;
                case "OpenEntryStream":
                    kind = EntryWriteKind.OpenEntryStream;
                    return true;
                case "OpenXmlWriter":
                    kind = EntryWriteKind.OpenXmlWriter;
                    return true;
            }
        }

        if (symbols.OpcPackageWriter is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.OpcPackageWriter))
        {
            switch (method.Name)
            {
                case "AddPart":
                    kind = EntryWriteKind.AddPart;
                    return true;
                case "OpenPartStream":
                    kind = EntryWriteKind.OpenPartStream;
                    return true;
                case "OpenPartXmlWriter":
                    kind = EntryWriteKind.OpenPartXmlWriter;
                    return true;
            }
        }

        kind = EntryWriteKind.None;
        return false;
    }

    private static bool TryGetReceiverSymbol(IOperation? instance, out ISymbol? symbol)
    {
        symbol = null;
        if (instance is null)
        {
            return false;
        }

        IOperation unwrapped = UnwrapConversion(instance);
        switch (unwrapped)
        {
            case ILocalReferenceOperation localRef:
                symbol = localRef.Local;
                return true;
            case IParameterReferenceOperation paramRef:
                symbol = paramRef.Parameter;
                return true;
            default:
                return false;
        }
    }

    private static SyntaxNode? GetActiveResourceScope(IVariableDeclaratorOperation decl)
    {
        for (SyntaxNode? current = decl.Syntax; current is not null; current = current.Parent)
        {
            if (current is UsingStatementSyntax usingStmt)
            {
                return usingStmt.Statement;
            }

            if (current is LocalDeclarationStatementSyntax localDecl)
            {
                return localDecl.Parent;
            }
        }

        return null;
    }

    private static ILocalSymbol? GetSingleUsingResourceLocal(IUsingOperation usingOp)
    {
        if (usingOp.Resources is ILocalReferenceOperation localRef)
        {
            return localRef.Local;
        }

        if (usingOp.Resources is IExpressionStatementOperation { Operation: ILocalReferenceOperation exprLocal })
        {
            return exprLocal.Local;
        }

        return null;
    }

    private static bool HasAwaitUsing(SyntaxNode declSyntax, out bool hasSyncUsing, out Location? usingLocation)
    {
        hasSyncUsing = false;
        usingLocation = null;

        for (SyntaxNode? current = declSyntax; current is not null; current = current.Parent)
        {
            if (current is UsingStatementSyntax usingStmt)
            {
                usingLocation = usingStmt.UsingKeyword.GetLocation();
                if (!usingStmt.AwaitKeyword.IsKind(SyntaxKind.None))
                {
                    return true;
                }

                hasSyncUsing = true;
                return false;
            }

            if (current is LocalDeclarationStatementSyntax localDecl)
            {
                if (!localDecl.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    usingLocation = localDecl.UsingKeyword.GetLocation();
                    if (!localDecl.AwaitKeyword.IsKind(SyntaxKind.None))
                    {
                        return true;
                    }

                    hasSyncUsing = true;
                }

                return false;
            }
        }

        return false;
    }

    private static bool IsInAsyncCallable(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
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
        }

        return false;
    }

    private static bool IsDisposedBefore(List<DisposeSite>? disposes, int openEnd, SyntaxNode nextSyntax)
    {
        if (disposes is null)
        {
            return false;
        }

        foreach (DisposeSite site in disposes)
        {
            if (site.EndPosition <= openEnd || site.EndPosition > nextSyntax.SpanStart)
            {
                continue;
            }

            // Ensure disposal is not hidden in an unrelated branch (e.g., an if/else that might not run)
            if (AreMutuallyExclusive(site.Node, nextSyntax))
            {
                continue;
            }

            if (IsInDominatingPosition(site.Node, nextSyntax))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInDominatingPosition(SyntaxNode earlier, SyntaxNode later)
    {
        BlockSyntax? earlierBlock = earlier.FirstAncestorOrSelf<BlockSyntax>();
        if (earlierBlock is null)
        {
            return false;
        }

        // Direct block containment: earlier's block encloses later (covers `s.Dispose();` before `next`,
        // or `s.Dispose();` before an `if (...) { next }` in the same block).
        if (earlierBlock.Span.Contains(later.Span))
        {
            return true;
        }

        // Handle `try { ... } finally { s.Dispose(); } next;`
        if (earlier.FirstAncestorOrSelf<FinallyClauseSyntax>() is { Parent: TryStatementSyntax tryStmt }
            && tryStmt.Parent is BlockSyntax tryParentBlock
            && tryParentBlock.Span.Contains(later.Span)
            && tryStmt.Span.End <= later.SpanStart)
        {
            return true;
        }

        return false;
    }

    private static bool AreMutuallyExclusive(SyntaxNode first, SyntaxNode second)
    {
        var firstAncestors = new HashSet<SyntaxNode>(first.Ancestors());
        for (SyntaxNode? current = second; current is not null; current = current.Parent)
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
        }

        return false;
    }

    private static void RecordReassignment(Dictionary<ISymbol, List<int>> map, ISymbol symbol, int pos)
    {
        if (!map.TryGetValue(symbol, out List<int>? list))
        {
            list = [];
            map[symbol] = list;
        }

        list.Add(pos);
    }

    private static void RecordDispose(Dictionary<ILocalSymbol, List<DisposeSite>> map, ILocalSymbol local, int endPos, SyntaxNode node)
    {
        if (!map.TryGetValue(local, out List<DisposeSite>? list))
        {
            list = [];
            map[local] = list;
        }

        list.Add(new DisposeSite(endPos, node));
    }

    private static bool HasPositionBetween(List<int>? positions, int startExclusive, int endExclusive)
    {
        if (positions is null)
        {
            return false;
        }

        foreach (int p in positions)
        {
            if (p > startExclusive && p < endExclusive)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConstantTrue(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: true };

    private static bool TryGetConstantDouble(IOperation op, out double value)
    {
        if (op.ConstantValue is { HasValue: true, Value: object raw } && TryConvertToDouble(raw, out value))
        {
            return true;
        }

        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped.ConstantValue is { HasValue: true, Value: object unwrappedRaw } && TryConvertToDouble(unwrappedRaw, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryConvertToDouble(object raw, out double value)
    {
        switch (raw)
        {
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    private static bool TryGetConstantInt64(IOperation op, out long value)
    {
        if (op.ConstantValue is { HasValue: true, Value: object raw } && TryConvertToInt64(raw, out value))
        {
            return true;
        }

        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped.ConstantValue is { HasValue: true, Value: object unwrappedRaw } && TryConvertToInt64(unwrappedRaw, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryConvertToInt64(object raw, out long value)
    {
        switch (raw)
        {
            case long l:
                value = l;
                return true;
            case int i:
                value = i;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    private static bool TryGetConstantInt32(IOperation op, out int value)
    {
        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        if (UnwrapConversion(op).ConstantValue is { HasValue: true, Value: int ui })
        {
            value = ui;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsUtf8EncodingExpression(IOperation? instance, INamedTypeSymbol encodingType) =>
        instance is IPropertyReferenceOperation propRef
        && string.Equals(propRef.Property.Name, "UTF8", StringComparison.Ordinal)
        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, encodingType);

    private static bool IsUtf8GetBytesCall(IOperation value, INamedTypeSymbol encodingType) =>
        UnwrapConversion(value) is IInvocationOperation inv
        && string.Equals(inv.TargetMethod.Name, "GetBytes", StringComparison.Ordinal)
        && DerivesFromOrEquals(inv.TargetMethod.ContainingType, encodingType)
        && IsUtf8EncodingExpression(inv.Instance, encodingType);

    private static bool IsXmlContentTypeConstant(IOperation value)
    {
        if (UnwrapConversion(value).ConstantValue is not { HasValue: true, Value: string ct })
        {
            return false;
        }

        return ct.EndsWith("/xml", StringComparison.OrdinalIgnoreCase)
            || ct.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsXmlPathConstant(IOperation value) =>
        UnwrapConversion(value).ConstantValue is { HasValue: true, Value: string path }
        && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool DerivesFromOrEquals(INamedTypeSymbol? candidate, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = candidate; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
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

    private enum EntryWriteKind
    {
        None = 0,
        WriteStoredFirstEntry,
        AddEntry,
        OpenEntryStream,
        OpenXmlWriter,
        AddPart,
        OpenPartStream,
        OpenPartXmlWriter,
    }

    private sealed class OpenEntryRecord(
        ILocalSymbol entryLocal,
        ISymbol writerSymbol,
        IInvocationOperation openInvocation,
        SyntaxNode activeScope)
    {
        public ILocalSymbol EntryLocal { get; } = entryLocal;
        public ISymbol WriterSymbol { get; } = writerSymbol;
        public IInvocationOperation OpenInvocation { get; } = openInvocation;
        public SyntaxNode ActiveScope { get; } = activeScope;
    }

    private sealed class PartWriterState(IVariableDeclaratorOperation declarator)
    {
        public IVariableDeclaratorOperation Declarator { get; } = declarator;
        public bool UsesAsync { get; set; }
        public bool HasCompleteAsync { get; set; }
        public bool Escaped { get; set; }
        public List<IInvocationOperation>? SyncCompleteInvocations { get; set; }
    }

    private readonly struct WriterEntryWrite(EntryWriteKind kind, IInvocationOperation invocation)
    {
        public EntryWriteKind Kind { get; } = kind;
        public IInvocationOperation Invocation { get; } = invocation;
    }

    private readonly struct DisposeSite(int endPosition, SyntaxNode node)
    {
        public int EndPosition { get; } = endPosition;
        public SyntaxNode Node { get; } = node;
    }

    private sealed class PackagingZipSymbols
    {
        private PackagingZipSymbols(
            INamedTypeSymbol? xmlZipPackageReader,
            INamedTypeSymbol? xmlZipPackageWriter,
            INamedTypeSymbol? opcPackageReader,
            INamedTypeSymbol? opcPackageWriter,
            INamedTypeSymbol? opcPackageOptions,
            INamedTypeSymbol? xmlZipPackageLimits,
            INamedTypeSymbol? xmlZipXmlPartWriter,
            INamedTypeSymbol? xmlZipXmlPartReader,
            INamedTypeSymbol? stxDomXmlDocument,
            INamedTypeSymbol? utf8XmlReaderOptions,
            INamedTypeSymbol? encodingType)
        {
            XmlZipPackageReader = xmlZipPackageReader;
            XmlZipPackageWriter = xmlZipPackageWriter;
            OpcPackageReader = opcPackageReader;
            OpcPackageWriter = opcPackageWriter;
            OpcPackageOptions = opcPackageOptions;
            XmlZipPackageLimits = xmlZipPackageLimits;
            XmlZipXmlPartWriter = xmlZipXmlPartWriter;
            XmlZipXmlPartReader = xmlZipXmlPartReader;
            StxDomXmlDocument = stxDomXmlDocument;
            Utf8XmlReaderOptions = utf8XmlReaderOptions;
            EncodingType = encodingType;
        }

        public INamedTypeSymbol? XmlZipPackageReader { get; }
        public INamedTypeSymbol? XmlZipPackageWriter { get; }
        public INamedTypeSymbol? OpcPackageReader { get; }
        public INamedTypeSymbol? OpcPackageWriter { get; }
        public INamedTypeSymbol? OpcPackageOptions { get; }
        public INamedTypeSymbol? XmlZipPackageLimits { get; }
        public INamedTypeSymbol? XmlZipXmlPartWriter { get; }
        public INamedTypeSymbol? XmlZipXmlPartReader { get; }
        public INamedTypeSymbol? StxDomXmlDocument { get; }
        public INamedTypeSymbol? Utf8XmlReaderOptions { get; }
        public INamedTypeSymbol? EncodingType { get; }

        public bool HasPackagingZip =>
            XmlZipPackageReader is not null
            || XmlZipPackageWriter is not null
            || OpcPackageReader is not null
            || OpcPackageWriter is not null
            || OpcPackageOptions is not null
            || XmlZipPackageLimits is not null
            || XmlZipXmlPartWriter is not null
            || XmlZipXmlPartReader is not null;

        public static PackagingZipSymbols Create(Compilation compilation)
        {
            INamedTypeSymbol? xmlZipPackageReader = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipPackageReader");
            INamedTypeSymbol? xmlZipPackageWriter = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipPackageWriter");
            INamedTypeSymbol? opcPackageReader = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.OpcPackageReader");
            INamedTypeSymbol? opcPackageWriter = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.OpcPackageWriter");
            INamedTypeSymbol? opcPackageOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.OpcPackageOptions");
            INamedTypeSymbol? xmlZipPackageLimits = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipPackageLimits");
            INamedTypeSymbol? xmlZipXmlPartWriter = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipXmlPartWriter");
            INamedTypeSymbol? xmlZipXmlPartReader = compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipXmlPartReader");
            INamedTypeSymbol? stxDomXmlDocument = compilation.GetTypeByMetadataName("System.Text.Xml.Dom.XmlDocument");
            INamedTypeSymbol? utf8XmlReaderOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Utf8XmlReaderOptions");
            INamedTypeSymbol? encodingType = compilation.GetTypeByMetadataName("System.Text.Encoding");

            return new PackagingZipSymbols(
                xmlZipPackageReader,
                xmlZipPackageWriter,
                opcPackageReader,
                opcPackageWriter,
                opcPackageOptions,
                xmlZipPackageLimits,
                xmlZipXmlPartWriter,
                xmlZipXmlPartReader,
                stxDomXmlDocument,
                utf8XmlReaderOptions,
                encodingType);
        }
    }

    private sealed class MigrationSymbols
    {
        private MigrationSymbols(
            INamedTypeSymbol? bclPackage,
            INamedTypeSymbol? bclZipArchive,
            INamedTypeSymbol? bclXmlReader,
            INamedTypeSymbol? bclXmlWriter,
            INamedTypeSymbol? bclXmlDocument,
            INamedTypeSymbol? bclXDocument,
            INamedTypeSymbol? bclXElement)
        {
            BclPackage = bclPackage;
            BclZipArchive = bclZipArchive;
            BclXmlReader = bclXmlReader;
            BclXmlWriter = bclXmlWriter;
            BclXmlDocument = bclXmlDocument;
            BclXDocument = bclXDocument;
            BclXElement = bclXElement;
        }

        public INamedTypeSymbol? BclPackage { get; }
        public INamedTypeSymbol? BclZipArchive { get; }
        public INamedTypeSymbol? BclXmlReader { get; }
        public INamedTypeSymbol? BclXmlWriter { get; }
        public INamedTypeSymbol? BclXmlDocument { get; }
        public INamedTypeSymbol? BclXDocument { get; }
        public INamedTypeSymbol? BclXElement { get; }

        public bool HasAnyXmlType =>
            BclXmlReader is not null
            || BclXmlWriter is not null
            || BclXmlDocument is not null
            || BclXDocument is not null
            || BclXElement is not null;

        public bool ShouldAnalyze =>
            BclPackage is not null || (BclZipArchive is not null && HasAnyXmlType);

        public bool IsXmlType(ITypeSymbol? type)
        {
            if (type is null)
            {
                return false;
            }

            return (BclXmlReader is not null && SymbolEqualityComparer.Default.Equals(type, BclXmlReader))
                || (BclXmlWriter is not null && SymbolEqualityComparer.Default.Equals(type, BclXmlWriter))
                || (BclXmlDocument is not null && SymbolEqualityComparer.Default.Equals(type, BclXmlDocument))
                || (BclXDocument is not null && SymbolEqualityComparer.Default.Equals(type, BclXDocument))
                || (BclXElement is not null && SymbolEqualityComparer.Default.Equals(type, BclXElement));
        }

        public static MigrationSymbols Create(Compilation compilation) => new(
            compilation.GetTypeByMetadataName("System.IO.Packaging.Package"),
            compilation.GetTypeByMetadataName("System.IO.Compression.ZipArchive"),
            compilation.GetTypeByMetadataName("System.Xml.XmlReader"),
            compilation.GetTypeByMetadataName("System.Xml.XmlWriter"),
            compilation.GetTypeByMetadataName("System.Xml.XmlDocument"),
            compilation.GetTypeByMetadataName("System.Xml.Linq.XDocument"),
            compilation.GetTypeByMetadataName("System.Xml.Linq.XElement"));
    }
}
