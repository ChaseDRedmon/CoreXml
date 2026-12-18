using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreUtf8ReaderAnalyzer : DiagnosticAnalyzer
{
    public const string PatternKindProperty = "PatternKind";
    public const string PatternValueSpanSequenceEqual = "ValueSpanSequenceEqual";

    private static readonly DiagnosticDescriptor s_unsafeReaderSpanRule = new(
        DiagnosticIds.UnsafeUtf8ReaderSpanAccess,
        "Unsafe Utf8XmlReader span access on segmented or escaped input",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeUtf8ReaderSpanAccess));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [s_unsafeReaderSpanRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            if (symbols.StxUtf8XmlReader is null)
            {
                return;
            }

            INamedTypeSymbol? readOnlySequenceType = startContext.Compilation.GetTypeByMetadataName("System.Buffers.ReadOnlySequence`1");
            INamedTypeSymbol? memoryExtensionsType = startContext.Compilation.GetTypeByMetadataName("System.MemoryExtensions");

            startContext.RegisterOperationBlockAction(ctx =>
            {
                foreach (IOperation block in ctx.OperationBlocks)
                {
                    AnalyzeBlock(ctx, block, symbols.StxUtf8XmlReader, readOnlySequenceType, memoryExtensionsType);
                }
            });
        });
    }

    private static void AnalyzeBlock(
        OperationBlockAnalysisContext context,
        IOperation block,
        INamedTypeSymbol utf8ReaderType,
        INamedTypeSymbol? readOnlySequenceType,
        INamedTypeSymbol? memoryExtensionsType)
    {
        HashSet<ILocalSymbol>? sequenceBackedReaders = null;
        HashSet<ILocalSymbol>? checkedValueSequence = null;
        HashSet<ILocalSymbol>? checkedNameSequence = null;
        HashSet<ILocalSymbol>? checkedValueIsEscaped = null;
        List<(IInvocationOperation Invocation, IPropertyReferenceOperation SpanProp)>? sequenceEqualCalls = null;
        List<(IPropertyReferenceOperation PropRef, ILocalSymbol ReaderLocal, bool IsValueSpan)>? spanAccesses = null;

        // Single pass: collect ReadOnlySequence-constructed Utf8XmlReader locals, guard property reads,
        // ValueSpan.SequenceEqual(...) calls, and candidate ValueSpan/NameSpan accesses.
        foreach (IOperation op in block.Descendants())
        {
            if (op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol.Type, utf8ReaderType)
                && decl.Initializer?.Value is IObjectCreationOperation creation
                && readOnlySequenceType is not null
                && creation.Arguments.Length > 0
                && creation.Arguments[0].Value.Type is INamedTypeSymbol argType
                && argType.IsGenericType
                && SymbolEqualityComparer.Default.Equals(argType.OriginalDefinition, readOnlySequenceType))
            {
                (sequenceBackedReaders ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(decl.Symbol);
            }
            else if (op is IPropertyReferenceOperation propRef
                && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, utf8ReaderType)
                && propRef.Instance is ILocalReferenceOperation localRef)
            {
                switch (propRef.Property.Name)
                {
                    case "HasValueSequence":
                        (checkedValueSequence ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(localRef.Local);
                        break;
                    case "HasNameSequence":
                        (checkedNameSequence ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(localRef.Local);
                        break;
                    case "ValueIsEscaped":
                        (checkedValueIsEscaped ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(localRef.Local);
                        break;
                    case "ValueSpan" when sequenceBackedReaders is not null && sequenceBackedReaders.Contains(localRef.Local):
                        (spanAccesses ??= []).Add((propRef, localRef.Local, true));
                        break;
                    case "NameSpan" when sequenceBackedReaders is not null && sequenceBackedReaders.Contains(localRef.Local):
                        (spanAccesses ??= []).Add((propRef, localRef.Local, false));
                        break;
                }
            }
            else if (op is IInvocationOperation invocation
                && memoryExtensionsType is not null
                && string.Equals(invocation.TargetMethod.Name, "SequenceEqual", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, memoryExtensionsType)
                && invocation.Arguments.Length == 2
                && UnwrapConversion(invocation.Arguments[0].Value) is IPropertyReferenceOperation spanProp
                && SymbolEqualityComparer.Default.Equals(spanProp.Property.ContainingType, utf8ReaderType)
                && string.Equals(spanProp.Property.Name, "ValueSpan", StringComparison.Ordinal))
            {
                (sequenceEqualCalls ??= []).Add((invocation, spanProp));
            }
        }

        if (sequenceEqualCalls is null && spanAccesses is null)
        {
            return;
        }

        HashSet<int>? reportedSpans = null;
        if (sequenceEqualCalls is not null)
        {
            foreach ((IInvocationOperation invocation, IPropertyReferenceOperation spanProp) in sequenceEqualCalls)
            {
                bool hasEscapeGuard = checkedValueIsEscaped is not null
                    && spanProp.Instance is ILocalReferenceOperation localRef
                    && checkedValueIsEscaped.Contains(localRef.Local);
                if (!hasEscapeGuard)
                {
                    (reportedSpans ??= []).Add(spanProp.Syntax.SpanStart);
                    ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                        .Add(PatternKindProperty, PatternValueSpanSequenceEqual);
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeReaderSpanRule,
                        invocation.Syntax.GetLocation(),
                        props,
                        "Comparing Utf8XmlReader.ValueSpan with SequenceEqual ignores XML entity escaping and multi-segment sequences; use ValueTextEquals(...) instead"));
                }
            }
        }

        if (spanAccesses is not null)
        {
            foreach ((IPropertyReferenceOperation propRef, ILocalSymbol readerLocal, bool isValueSpan) in spanAccesses)
            {
                if (reportedSpans is not null && reportedSpans.Contains(propRef.Syntax.SpanStart))
                {
                    continue;
                }

                if (isValueSpan)
                {
                    if (checkedValueSequence is null || !checkedValueSequence.Contains(readerLocal))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeReaderSpanRule,
                            propRef.Syntax.GetLocation(),
                            "Utf8XmlReader.ValueSpan may truncate multi-segment ReadOnlySequence<byte> input; check HasValueSequence or use ValueTextEquals(...)"));
                    }
                }
                else if (checkedNameSequence is null || !checkedNameSequence.Contains(readerLocal))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeReaderSpanRule,
                        propRef.Syntax.GetLocation(),
                        "Utf8XmlReader.NameSpan may truncate multi-segment ReadOnlySequence<byte> input; check HasNameSequence or use NameEquals/LocalNameEquals(...)"));
                }
            }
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
}
