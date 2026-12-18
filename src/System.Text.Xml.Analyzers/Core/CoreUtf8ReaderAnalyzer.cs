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

            startContext.RegisterOperationBlockAction(ctx =>
            {
                foreach (IOperation block in ctx.OperationBlocks)
                {
                    AnalyzeBlock(ctx, block, symbols.StxUtf8XmlReader, readOnlySequenceType);
                }
            });
        });
    }

    private static void AnalyzeBlock(
        OperationBlockAnalysisContext context,
        IOperation block,
        INamedTypeSymbol utf8ReaderType,
        INamedTypeSymbol? readOnlySequenceType)
    {
        var sequenceBackedReaders = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var checkedValueSequence = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var checkedNameSequence = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var checkedValueIsEscaped = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);

        // Pass 1: Identify ReadOnlySequence-constructed Utf8XmlReader locals and guard property reads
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
                sequenceBackedReaders.Add(decl.Symbol);
            }
            else if (op is IPropertyReferenceOperation propRef
                && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, utf8ReaderType)
                && propRef.Instance is ILocalReferenceOperation localRef)
            {
                if (string.Equals(propRef.Property.Name, "HasValueSequence", StringComparison.Ordinal))
                {
                    checkedValueSequence.Add(localRef.Local);
                }
                else if (string.Equals(propRef.Property.Name, "HasNameSequence", StringComparison.Ordinal))
                {
                    checkedNameSequence.Add(localRef.Local);
                }
                else if (string.Equals(propRef.Property.Name, "ValueIsEscaped", StringComparison.Ordinal))
                {
                    checkedValueIsEscaped.Add(localRef.Local);
                }
            }
        }

        // Pass 2: Check ValueSpan.SequenceEqual(...) (unescaped trap) and unguarded ValueSpan/NameSpan on ReadOnlySequence readers
        var reportedSpans = new HashSet<int>();
        foreach (IOperation op in block.Descendants())
        {
            // reader.ValueSpan.SequenceEqual(expected) -> suggest reader.ValueTextEquals(expected)
            if (op is IInvocationOperation invocation
                && string.Equals(invocation.TargetMethod.Name, "SequenceEqual", StringComparison.Ordinal)
                && string.Equals(invocation.TargetMethod.ContainingType?.ToDisplayString(), "System.MemoryExtensions", StringComparison.Ordinal)
                && invocation.Arguments.Length == 2)
            {
                IOperation firstArg = UnwrapConversion(invocation.Arguments[0].Value);
                if (firstArg is IPropertyReferenceOperation spanProp
                    && SymbolEqualityComparer.Default.Equals(spanProp.Property.ContainingType, utf8ReaderType)
                    && string.Equals(spanProp.Property.Name, "ValueSpan", StringComparison.Ordinal))
                {
                    bool hasEscapeGuard = spanProp.Instance is ILocalReferenceOperation localRef
                        && checkedValueIsEscaped.Contains(localRef.Local);
                    if (!hasEscapeGuard)
                    {
                        reportedSpans.Add(spanProp.Syntax.SpanStart);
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
            else if (op is IPropertyReferenceOperation propRef
                && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, utf8ReaderType)
                && propRef.Instance is ILocalReferenceOperation readerLocal
                && sequenceBackedReaders.Contains(readerLocal.Local)
                && !reportedSpans.Contains(propRef.Syntax.SpanStart))
            {
                if (string.Equals(propRef.Property.Name, "ValueSpan", StringComparison.Ordinal)
                    && !checkedValueSequence.Contains(readerLocal.Local))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeReaderSpanRule,
                        propRef.Syntax.GetLocation(),
                        "Utf8XmlReader.ValueSpan may truncate multi-segment ReadOnlySequence<byte> input; check HasValueSequence or use ValueTextEquals(...)"));
                }
                else if (string.Equals(propRef.Property.Name, "NameSpan", StringComparison.Ordinal)
                    && !checkedNameSequence.Contains(readerLocal.Local))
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
