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
            INamedTypeSymbol? zipPartReaderType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Packaging.Zip.XmlZipXmlPartReader");
            if (symbols.StxUtf8XmlReader is null && zipPartReaderType is null)
            {
                return;
            }

            INamedTypeSymbol? readOnlySequenceType = startContext.Compilation.GetTypeByMetadataName("System.Buffers.ReadOnlySequence`1");
            INamedTypeSymbol? memoryExtensionsType = startContext.Compilation.GetTypeByMetadataName("System.MemoryExtensions");

            startContext.RegisterOperationBlockAction(ctx =>
            {
                foreach (IOperation block in ctx.OperationBlocks)
                {
                    AnalyzeBlock(ctx, block, symbols.StxUtf8XmlReader, zipPartReaderType, readOnlySequenceType, memoryExtensionsType);
                }
            });
        });
    }

    private static void AnalyzeBlock(
        OperationBlockAnalysisContext context,
        IOperation block,
        INamedTypeSymbol? utf8ReaderType,
        INamedTypeSymbol? zipPartReaderType,
        INamedTypeSymbol? readOnlySequenceType,
        INamedTypeSymbol? memoryExtensionsType)
    {
        HashSet<ISymbol>? sequenceBackedReaders = null;
        HashSet<ISymbol>? checkedValueSequence = null;
        HashSet<ISymbol>? checkedNameSequence = null;
        HashSet<ISymbol>? checkedValueIsEscaped = null;
        List<(IInvocationOperation Invocation, IPropertyReferenceOperation SpanProp, bool IsZipPartReader)>? sequenceEqualCalls = null;
        List<(IPropertyReferenceOperation PropRef, ISymbol ReaderSymbol, bool IsValueSpan, bool IsZipPartReader)>? spanAccesses = null;

        // Single pass: collect ReadOnlySequence-constructed Utf8XmlReader locals, guard property reads
        // (on locals or parameters), ValueSpan.SequenceEqual(...) calls, and candidate ValueSpan/NameSpan accesses.
        foreach (IOperation op in block.Descendants())
        {
            if (utf8ReaderType is not null
                && op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol.Type, utf8ReaderType)
                && decl.Initializer?.Value is IObjectCreationOperation creation
                && readOnlySequenceType is not null
                && creation.Arguments.Length > 0
                && creation.Arguments[0].Value.Type is INamedTypeSymbol argType
                && argType.IsGenericType
                && SymbolEqualityComparer.Default.Equals(argType.OriginalDefinition, readOnlySequenceType))
            {
                (sequenceBackedReaders ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default)).Add(decl.Symbol);
            }
            else if (op is IPropertyReferenceOperation propRef
                && propRef.Instance is not null
                && ExtractLocalOrParameter(propRef.Instance) is { } readerSym)
            {
                INamedTypeSymbol? propOwner = propRef.Property.ContainingType;
                bool isUtf8Reader = utf8ReaderType is not null && SymbolEqualityComparer.Default.Equals(propOwner, utf8ReaderType);
                bool isZipReader = zipPartReaderType is not null && SymbolEqualityComparer.Default.Equals(propOwner, zipPartReaderType);
                if (!isUtf8Reader && !isZipReader)
                {
                    continue;
                }

                switch (propRef.Property.Name)
                {
                    case "HasValueSequence" when isUtf8Reader:
                        (checkedValueSequence ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default)).Add(readerSym);
                        break;
                    case "HasNameSequence" when isUtf8Reader:
                        (checkedNameSequence ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default)).Add(readerSym);
                        break;
                    case "ValueIsEscaped":
                        (checkedValueIsEscaped ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default)).Add(readerSym);
                        break;
                    case "ValueSpan" when isUtf8Reader && sequenceBackedReaders is not null && sequenceBackedReaders.Contains(readerSym):
                        (spanAccesses ??= []).Add((propRef, readerSym, true, false));
                        break;
                    case "ValueSpan" when isZipReader:
                        (spanAccesses ??= []).Add((propRef, readerSym, true, true));
                        break;
                    case "NameSpan" when isUtf8Reader && sequenceBackedReaders is not null && sequenceBackedReaders.Contains(readerSym):
                        (spanAccesses ??= []).Add((propRef, readerSym, false, false));
                        break;
                }
            }
            else if (op is IInvocationOperation invocation
                && memoryExtensionsType is not null
                && string.Equals(invocation.TargetMethod.Name, "SequenceEqual", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, memoryExtensionsType)
                && invocation.Arguments.Length == 2
                && UnwrapConversion(invocation.Arguments[0].Value) is IPropertyReferenceOperation spanProp
                && string.Equals(spanProp.Property.Name, "ValueSpan", StringComparison.Ordinal))
            {
                INamedTypeSymbol? spanOwner = spanProp.Property.ContainingType;
                if (utf8ReaderType is not null && SymbolEqualityComparer.Default.Equals(spanOwner, utf8ReaderType))
                {
                    (sequenceEqualCalls ??= []).Add((invocation, spanProp, false));
                }
                else if (zipPartReaderType is not null && SymbolEqualityComparer.Default.Equals(spanOwner, zipPartReaderType))
                {
                    (sequenceEqualCalls ??= []).Add((invocation, spanProp, true));
                }
            }
        }

        if (sequenceEqualCalls is null && spanAccesses is null)
        {
            return;
        }

        HashSet<int>? reportedSpans = null;
        if (sequenceEqualCalls is not null)
        {
            foreach ((IInvocationOperation invocation, IPropertyReferenceOperation spanProp, bool isZipPartReader) in sequenceEqualCalls)
            {
                bool hasEscapeGuard = checkedValueIsEscaped is not null
                    && spanProp.Instance is not null
                    && ExtractLocalOrParameter(spanProp.Instance) is { } readerSym
                    && checkedValueIsEscaped.Contains(readerSym);
                if (!hasEscapeGuard)
                {
                    (reportedSpans ??= []).Add(spanProp.Syntax.SpanStart);
                    if (isZipPartReader)
                    {
                        // XmlZipXmlPartReader does not expose ValueTextEquals(...); do not attach the Utf8XmlReader code fix property.
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeReaderSpanRule,
                            invocation.Syntax.GetLocation(),
                            "Comparing XmlZipXmlPartReader.ValueSpan with SequenceEqual ignores XML entity escaping; check ValueIsEscaped or use GetString() instead"));
                    }
                    else
                    {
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
        }

        if (spanAccesses is not null)
        {
            foreach ((IPropertyReferenceOperation propRef, ISymbol readerSym, bool isValueSpan, bool isZipPartReader) in spanAccesses)
            {
                if (reportedSpans is not null && reportedSpans.Contains(propRef.Syntax.SpanStart))
                {
                    continue;
                }

                if (isZipPartReader)
                {
                    if (checkedValueIsEscaped is null || !checkedValueIsEscaped.Contains(readerSym))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeReaderSpanRule,
                            propRef.Syntax.GetLocation(),
                            "XmlZipXmlPartReader.ValueSpan contains raw unescaped XML bytes; check ValueIsEscaped or use GetString() instead"));
                    }
                }
                else if (isValueSpan)
                {
                    if (checkedValueSequence is null || !checkedValueSequence.Contains(readerSym))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeReaderSpanRule,
                            propRef.Syntax.GetLocation(),
                            "Utf8XmlReader.ValueSpan may truncate multi-segment ReadOnlySequence<byte> input; check HasValueSequence or use ValueTextEquals(...)"));
                    }
                }
                else if (checkedNameSequence is null || !checkedNameSequence.Contains(readerSym))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeReaderSpanRule,
                        propRef.Syntax.GetLocation(),
                        "Utf8XmlReader.NameSpan may truncate multi-segment ReadOnlySequence<byte> input; check HasNameSequence or use NameEquals/LocalNameEquals(...)"));
                }
            }
        }
    }

    private static ISymbol? ExtractLocalOrParameter(IOperation op) =>
        UnwrapConversion(op) switch
        {
            ILocalReferenceOperation localRef => localRef.Local,
            IParameterReferenceOperation paramRef => paramRef.Parameter,
            _ => null,
        };

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }
}
