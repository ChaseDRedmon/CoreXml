using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.QueryAndValidation;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XPath2AndRelaxNgAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string TargetMethodProperty = "TargetMethod";
    public const string HasNamespacesArgProperty = "HasNamespacesArg";
    public const string FixKindHoistCompiled = "HoistCompiled";
    public const string FixKindHoistXPath2Extension = "HoistXPath2Extension";
    public const string FixKindTypedEvaluate = "TypedEvaluate";
    public const string FixKindUseIsValid = "UseIsValid";
    public const string FixKindPassUtf8Bytes = "PassUtf8Bytes";
    public const string FixKindValidateAsync = "ValidateAsync";

    private static readonly DiagnosticDescriptor s_uncachedXPath2Rule = new(
        DiagnosticIds.UncachedXPath2Compilation,
        "Cache compiled XmlXPath2Expression instead of recompiling or calling extension helpers inside loops",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedXPath2Compilation));

    private static readonly DiagnosticDescriptor s_preferTypedXPath2Rule = new(
        DiagnosticIds.PreferTypedXPath2Evaluation,
        "Prefer typed EvaluateBoolean/Decimal/Double/String/Nodes over Evaluate(...).EffectiveBooleanValue() or AsNodes()",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferTypedXPath2Evaluation));

    private static readonly DiagnosticDescriptor s_unsafeXPath2OrRelaxNgRule = new(
        DiagnosticIds.UnsafeXPath2OrRelaxNgConfiguration,
        "Review unsafe RegexMatchTimeout or unjailed XPath 2.0 / RELAX NG resolver I/O",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeXPath2OrRelaxNgConfiguration));

    private static readonly DiagnosticDescriptor s_invalidRelaxNgOrNvdlResultRule = new(
        DiagnosticIds.InvalidRelaxNgOrNvdlResultCheck,
        "Check RelaxNgValidationResult.IsValid or NvdlValidationResult.IsValid and inspect Truncated",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidRelaxNgOrNvdlResultCheck));

    private static readonly DiagnosticDescriptor s_uncachedRelaxNgOrNvdlOrSyncRule = new(
        DiagnosticIds.UncachedRelaxNgOrNvdlOrSyncValidation,
        "Cache compiled RelaxNgSchema/NvdlSchema and prefer UTF-8 spans or ValidateAsync in async methods",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedRelaxNgOrNvdlOrSyncValidation));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_uncachedXPath2Rule,
        s_preferTypedXPath2Rule,
        s_unsafeXPath2OrRelaxNgRule,
        s_invalidRelaxNgOrNvdlResultRule,
        s_uncachedRelaxNgOrNvdlOrSyncRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            Compilation compilation = startContext.Compilation;

            INamedTypeSymbol? xpath2Expr = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.XmlXPath2Expression");
            INamedTypeSymbol? xpath2DocExt = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.XmlDocumentXPath2Extensions");
            INamedTypeSymbol? xdmSequence = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.XdmSequence");
            INamedTypeSymbol? xdmItem = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.XdmItem");
            INamedTypeSymbol? xpath2Options = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.XmlXPath2Options");
            INamedTypeSymbol? xpath2DocResolver = compilation.GetTypeByMetadataName("System.Text.Xml.XPath2.IXmlXPath2DocumentResolver");

            INamedTypeSymbol? relaxNgSchema = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.RelaxNgSchema");
            INamedTypeSymbol? relaxNgCompOpts = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.RelaxNgCompilationOptions");
            INamedTypeSymbol? relaxNgValOpts = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.RelaxNgValidationOptions");
            INamedTypeSymbol? relaxNgValResult = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.RelaxNgValidationResult");
            INamedTypeSymbol? relaxNgResolver = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.IRelaxNgResourceResolver");
            INamedTypeSymbol? nvdlSchema = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.Nvdl.NvdlSchema");
            INamedTypeSymbol? nvdlDispatcher = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.Nvdl.NvdlDispatcher");
            INamedTypeSymbol? nvdlCompOpts = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.Nvdl.NvdlCompilationOptions");
            INamedTypeSymbol? nvdlValOpts = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.Nvdl.NvdlValidationOptions");
            INamedTypeSymbol? nvdlValResult = compilation.GetTypeByMetadataName("System.Text.Xml.RelaxNg.Nvdl.NvdlValidationResult");

            bool hasXPath2 = xpath2Expr is not null
                || xpath2DocExt is not null
                || xdmSequence is not null
                || xdmItem is not null
                || xpath2Options is not null
                || xpath2DocResolver is not null;
            bool hasRelaxNg = relaxNgSchema is not null
                || relaxNgCompOpts is not null
                || relaxNgValOpts is not null
                || relaxNgValResult is not null
                || relaxNgResolver is not null
                || nvdlSchema is not null
                || nvdlDispatcher is not null
                || nvdlCompOpts is not null
                || nvdlValOpts is not null
                || nvdlValResult is not null;

            if (!hasXPath2 && !hasRelaxNg)
            {
                return;
            }

            INamedTypeSymbol? domElementView = compilation.GetTypeByMetadataName("System.Text.Xml.Dom.XmlElementView");
            INamedTypeSymbol? timeoutType = compilation.GetTypeByMetadataName("System.Threading.Timeout");
            INamedTypeSymbol? regexType = compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex");
            INamedTypeSymbol? timeSpanType = compilation.GetTypeByMetadataName("System.TimeSpan");
            INamedTypeSymbol? encodingType = compilation.GetTypeByMetadataName("System.Text.Encoding");
            INamedTypeSymbol? streamType = compilation.GetTypeByMetadataName("System.IO.Stream");
            INamedTypeSymbol? readOnlyMemoryType = compilation.GetTypeByMetadataName("System.ReadOnlyMemory`1");
            INamedTypeSymbol? fileType = compilation.GetTypeByMetadataName("System.IO.File");
            INamedTypeSymbol? httpClientType = compilation.GetTypeByMetadataName("System.Net.Http.HttpClient");

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    xpath2Expr,
                    xpath2DocExt,
                    xdmSequence,
                    xdmItem,
                    domElementView,
                    relaxNgSchema,
                    nvdlSchema,
                    nvdlDispatcher,
                    encodingType,
                    streamType,
                    readOnlyMemoryType),
                OperationKind.Invocation);

            if (xpath2Options is not null || relaxNgCompOpts is not null || relaxNgValOpts is not null || nvdlCompOpts is not null || nvdlValOpts is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeSimpleAssignment(
                        ctx,
                        xpath2Options,
                        relaxNgCompOpts,
                        relaxNgValOpts,
                        nvdlCompOpts,
                        nvdlValOpts,
                        timeoutType,
                        regexType,
                        timeSpanType),
                    OperationKind.SimpleAssignment);
            }

            if (xdmItem is not null && xdmSequence is not null && xpath2Expr is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzePropertyReference(ctx, xdmItem, xdmSequence, xpath2Expr, domElementView),
                    OperationKind.PropertyReference);
            }

            if (relaxNgValResult is not null || nvdlValResult is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeBinaryOperator(ctx, relaxNgValResult, nvdlValResult),
                    OperationKind.BinaryOperator);

                startContext.RegisterOperationAction(
                    ctx => AnalyzeExpressionStatement(ctx, relaxNgSchema, nvdlSchema, nvdlDispatcher, relaxNgValResult, nvdlValResult),
                    OperationKind.ExpressionStatement);
            }

            if (xpath2DocResolver is not null || relaxNgResolver is not null || relaxNgValResult is not null || nvdlValResult is not null)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeBlockPatterns(
                        ctx,
                        xpath2DocResolver,
                        relaxNgResolver,
                        fileType,
                        httpClientType,
                        relaxNgSchema,
                        nvdlSchema,
                        nvdlDispatcher,
                        relaxNgValResult,
                        nvdlValResult));
            }
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? xpath2Expr,
        INamedTypeSymbol? xpath2DocExt,
        INamedTypeSymbol? xdmSequence,
        INamedTypeSymbol? xdmItem,
        INamedTypeSymbol? domElementView,
        INamedTypeSymbol? relaxNgSchema,
        INamedTypeSymbol? nvdlSchema,
        INamedTypeSymbol? nvdlDispatcher,
        INamedTypeSymbol? encodingType,
        INamedTypeSymbol? streamType,
        INamedTypeSymbol? readOnlyMemoryType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX7020: XmlXPath2Expression.Compile(...)
        if (xpath2Expr is not null
            && SymbolEqualityComparer.Default.Equals(containing, xpath2Expr)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1)
        {
            bool isConstant = invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string };
            if ((isConstant && IsUncachedHotCall(invocation.Syntax))
                || (!isConstant && IsInsideLoop(invocation.Syntax)))
            {
                ImmutableDictionary<string, string?> props = isConstant && CanHoistArguments(invocation, context.CancellationToken)
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                    : ImmutableDictionary<string, string?>.Empty;
                string message = isConstant
                    ? "Cache compiled constant 'XmlXPath2Expression' in a static readonly field instead of recompiling per call"
                    : "Avoid compiling 'XmlXPath2Expression' inside a loop; cache compiled expressions outside the loop";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedXPath2Rule,
                    invocation.Syntax.GetLocation(),
                    props,
                    message));
            }

            return;
        }

        // STX7020: EvaluateXPath2 / SelectNodesXPath2 / SelectSingleNodeXPath2 inside loops
        if (xpath2DocExt is not null
            && SymbolEqualityComparer.Default.Equals(containing, xpath2DocExt)
            && method.Name is "EvaluateXPath2" or "SelectNodesXPath2" or "SelectSingleNodeXPath2"
            && invocation.Arguments.Length >= 2)
        {
            if (IsInsideLoop(invocation.Syntax))
            {
                ImmutableDictionary<string, string?> props = TryBuildHoistXPath2ExtensionProperties(
                    invocation,
                    domElementView,
                    context.CancellationToken);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedXPath2Rule,
                    invocation.Syntax.GetLocation(),
                    props,
                    $"Avoid calling '{method.Name}' inside a loop; hoist 'XmlXPath2Expression.Compile(...)' to a static readonly field and reuse it"));
            }

            return;
        }

        // STX7021: expr.Evaluate(...).EffectiveBooleanValue() / .AsNodes()
        if (xdmSequence is not null
            && SymbolEqualityComparer.Default.Equals(containing, xdmSequence)
            && method.Name is "EffectiveBooleanValue" or "AsNodes"
            && invocation.Instance is IInvocationOperation seqSource)
        {
            if (xpath2Expr is not null
                && SymbolEqualityComparer.Default.Equals(seqSource.TargetMethod.ContainingType, xpath2Expr)
                && string.Equals(seqSource.TargetMethod.Name, "Evaluate", StringComparison.Ordinal)
                && seqSource.Arguments.Length >= 1
                && (domElementView is null
                    || !SymbolEqualityComparer.Default.Equals(seqSource.Arguments[0].Parameter?.Type, domElementView)))
            {
                string typedMethod = string.Equals(method.Name, "EffectiveBooleanValue", StringComparison.Ordinal)
                    ? "EvaluateBoolean"
                    : "EvaluateNodes";
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindTypedEvaluate)
                    .Add(TargetMethodProperty, typedMethod);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferTypedXPath2Rule,
                    invocation.Syntax.GetLocation(),
                    props,
                    $"Use '{typedMethod}(...)' directly instead of 'Evaluate(...).{method.Name}()'"));
                return;
            }

            if (xpath2DocExt is not null
                && string.Equals(method.Name, "AsNodes", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(seqSource.TargetMethod.ContainingType, xpath2DocExt)
                && string.Equals(seqSource.TargetMethod.Name, "EvaluateXPath2", StringComparison.Ordinal))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindTypedEvaluate)
                    .Add(TargetMethodProperty, "SelectNodesXPath2");
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferTypedXPath2Rule,
                    invocation.Syntax.GetLocation(),
                    props,
                    "Use 'SelectNodesXPath2(...)' directly instead of 'EvaluateXPath2(...).AsNodes()'"));
                return;
            }
        }

        // STX7021: expr.Evaluate(...)[0].AsDecimal() / .AsDouble() (info-only; edge-case semantics differ for empty/multi-item sequences)
        if (xdmItem is not null
            && xdmSequence is not null
            && xpath2Expr is not null
            && SymbolEqualityComparer.Default.Equals(containing, xdmItem)
            && method.Name is "AsDecimal" or "AsDouble"
            && IsEvaluateZeroIndexer(invocation.Instance, xdmSequence, xpath2Expr, domElementView))
        {
            string typedMethod = string.Equals(method.Name, "AsDecimal", StringComparison.Ordinal)
                ? "EvaluateDecimal"
                : "EvaluateDouble";
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferTypedXPath2Rule,
                invocation.Syntax.GetLocation(),
                $"Consider '{typedMethod}(...)' instead of 'Evaluate(...)[0].{method.Name}()' when expecting a single numeric item"));
            return;
        }

        // STX7024: RelaxNgSchema.Compile / CompileXml / CompileCompact & NvdlSchema.Compile
        bool isRelaxNgCompile = relaxNgSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, relaxNgSchema)
            && method.Name is "Compile" or "CompileXml" or "CompileCompact";
        bool isNvdlCompile = nvdlSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, nvdlSchema)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal);

        if ((isRelaxNgCompile || isNvdlCompile) && invocation.Arguments.Length >= 1)
        {
            bool isConstant = IsConstantSchemaInput(invocation.Arguments[0].Value);
            if ((isConstant && IsUncachedHotCall(invocation.Syntax))
                || (!isConstant && IsInsideLoop(invocation.Syntax)))
            {
                string typeName = containing!.Name;
                ImmutableDictionary<string, string?> props = isConstant && CanHoistArguments(invocation, context.CancellationToken)
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                    : ImmutableDictionary<string, string?>.Empty;
                string message = isConstant
                    ? $"Cache compiled constant '{typeName}' in a static readonly field instead of recompiling per call"
                    : $"Avoid compiling '{typeName}' inside a loop; cache compiled schemas outside the loop";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedRelaxNgOrNvdlOrSyncRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    message));
            }

            return;
        }

        // STX7024: RelaxNgSchema.Validate / NvdlSchema.Validate / NvdlDispatcher.Validate
        bool isRelaxNgValidate = relaxNgSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, relaxNgSchema)
            && string.Equals(method.Name, "Validate", StringComparison.Ordinal);
        bool isNvdlSchemaValidate = nvdlSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, nvdlSchema)
            && string.Equals(method.Name, "Validate", StringComparison.Ordinal);
        bool isNvdlDispatchValidate = nvdlDispatcher is not null
            && SymbolEqualityComparer.Default.Equals(containing, nvdlDispatcher)
            && string.Equals(method.Name, "Validate", StringComparison.Ordinal);

        if (isRelaxNgValidate || isNvdlSchemaValidate || isNvdlDispatchValidate)
        {
            IArgumentOperation? inputArg = FindValidateInputArgument(invocation, isNvdlDispatchValidate);
            if (inputArg is null)
            {
                return;
            }

            ITypeSymbol? paramType = inputArg.Parameter?.Type;
            string ownerName = containing!.Name;

            // Validate(string) or Validate(Encoding.UTF8.GetString(bytes))
            if (paramType is { SpecialType: SpecialType.System_String })
            {
                if (encodingType is not null
                    && UnwrapConversion(inputArg.Value) is IInvocationOperation getStrCall
                    && string.Equals(getStrCall.TargetMethod.Name, "GetString", StringComparison.Ordinal)
                    && getStrCall.Arguments.Length == 1
                    && getStrCall.Instance is IPropertyReferenceOperation encProp
                    && string.Equals(encProp.Property.Name, "UTF8", StringComparison.Ordinal)
                    && SymbolEqualityComparer.Default.Equals(encProp.Property.ContainingType, encodingType))
                {
                    bool canFixUtf8 = inputArg.Syntax is ArgumentSyntax { NameColon: null }
                        && (!isNvdlDispatchValidate
                            || !IsReadOnlyMemory(getStrCall.Arguments[0].Value.Type, readOnlyMemoryType));
                    ImmutableDictionary<string, string?> props = canFixUtf8
                        ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindPassUtf8Bytes)
                        : ImmutableDictionary<string, string?>.Empty;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_uncachedRelaxNgOrNvdlOrSyncRule,
                        getStrCall.Syntax.GetLocation(),
                        props,
                        $"Pass UTF-8 bytes directly to '{ownerName}.Validate' instead of decoding via 'Encoding.UTF8.GetString'"));
                }
                else
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_uncachedRelaxNgOrNvdlOrSyncRule,
                        invocation.Syntax.GetLocation(),
                        $"Prefer a UTF-8 span/memory/stream overload on '{ownerName}.Validate' instead of 'Validate(string)' to avoid UTF-8 encoding allocations"));
                }

                return;
            }

            // Sync Validate(Stream) inside async callable
            if (streamType is not null
                && DerivesFromOrEquals(paramType as INamedTypeSymbol, streamType)
                && IsInsideAsyncCallable(invocation.Syntax))
            {
                bool canFixAsync = invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax };
                ImmutableDictionary<string, string?> props = canFixAsync
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindValidateAsync)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedRelaxNgOrNvdlOrSyncRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    $"Use asynchronous 'await {ownerName}.ValidateAsync(stream, ...)' instead of synchronous 'Validate(stream)' inside an async method"));
            }
        }
    }

    private static void AnalyzePropertyReference(
        OperationAnalysisContext context,
        INamedTypeSymbol xdmItem,
        INamedTypeSymbol xdmSequence,
        INamedTypeSymbol xpath2Expr,
        INamedTypeSymbol? domElementView)
    {
        var propRef = (IPropertyReferenceOperation)context.Operation;
        if (string.Equals(propRef.Property.Name, "StringValue", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, xdmItem)
            && IsEvaluateZeroIndexer(propRef.Instance, xdmSequence, xpath2Expr, domElementView))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferTypedXPath2Rule,
                propRef.Syntax.GetLocation(),
                "Consider 'EvaluateString(...)' instead of 'Evaluate(...)[0].StringValue' when expecting at most one item"));
        }
    }

    private static void AnalyzeSimpleAssignment(
        OperationAnalysisContext context,
        INamedTypeSymbol? xpath2Options,
        INamedTypeSymbol? relaxNgCompOpts,
        INamedTypeSymbol? relaxNgValOpts,
        INamedTypeSymbol? nvdlCompOpts,
        INamedTypeSymbol? nvdlValOpts,
        INamedTypeSymbol? timeoutType,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType)
    {
        var assign = (ISimpleAssignmentOperation)context.Operation;
        if (assign.Target is not IPropertyReferenceOperation propRef)
        {
            return;
        }

        INamedTypeSymbol? owner = propRef.Property.ContainingType;
        string propName = propRef.Property.Name;

        // STX7022: RegexMatchTimeout on XmlXPath2Options or RelaxNgCompilationOptions
        if (string.Equals(propName, "RegexMatchTimeout", StringComparison.Ordinal)
            && ((xpath2Options is not null && SymbolEqualityComparer.Default.Equals(owner, xpath2Options))
                || (relaxNgCompOpts is not null && SymbolEqualityComparer.Default.Equals(owner, relaxNgCompOpts))))
        {
            string? timeoutIssue = ClassifyUnsafeMatchTimeout(assign.Value, owner!.Name, timeoutType, regexType, timeSpanType);
            if (timeoutIssue is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeXPath2OrRelaxNgRule,
                    assign.Value.Syntax.GetLocation(),
                    timeoutIssue));
            }

            return;
        }

        // STX7023: Non-positive Max* options on RELAX NG / NVDL options (MaxIncludeDepth allows 0)
        bool isRelaxNgComp = relaxNgCompOpts is not null && SymbolEqualityComparer.Default.Equals(owner, relaxNgCompOpts);
        bool isRelaxNgVal = relaxNgValOpts is not null && SymbolEqualityComparer.Default.Equals(owner, relaxNgValOpts);
        bool isNvdlComp = nvdlCompOpts is not null && SymbolEqualityComparer.Default.Equals(owner, nvdlCompOpts);
        bool isNvdlVal = nvdlValOpts is not null && SymbolEqualityComparer.Default.Equals(owner, nvdlValOpts);

        if ((isRelaxNgComp || isRelaxNgVal || isNvdlComp || isNvdlVal)
            && propName.StartsWith("Max", StringComparison.Ordinal)
            && TryGetConstantLong(assign.Value, out long val))
        {
            bool allowsZero = isRelaxNgComp && string.Equals(propName, "MaxIncludeDepth", StringComparison.Ordinal);
            if ((allowsZero && val < 0) || (!allowsZero && val <= 0))
            {
                string requirement = allowsZero ? "cannot be negative" : "must be greater than 0";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidRelaxNgOrNvdlResultRule,
                    assign.Syntax.GetLocation(),
                    $"{owner!.Name}.{propName} {requirement}"));
            }
        }
    }

    private static void AnalyzeBinaryOperator(
        OperationAnalysisContext context,
        INamedTypeSymbol? relaxNgValResult,
        INamedTypeSymbol? nvdlValResult)
    {
        var bin = (IBinaryOperation)context.Operation;
        if (bin.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.LessThan))
        {
            return;
        }

        IPropertyReferenceOperation? countProp = null;
        bool isNegated;
        if (bin.OperatorKind == BinaryOperatorKind.Equals)
        {
            isNegated = false;
            countProp = MatchZeroCountComparison(bin.LeftOperand, bin.RightOperand)
                ?? MatchZeroCountComparison(bin.RightOperand, bin.LeftOperand);
        }
        else if (bin.OperatorKind == BinaryOperatorKind.NotEquals)
        {
            isNegated = true;
            countProp = MatchZeroCountComparison(bin.LeftOperand, bin.RightOperand)
                ?? MatchZeroCountComparison(bin.RightOperand, bin.LeftOperand);
        }
        else if (bin.OperatorKind == BinaryOperatorKind.GreaterThan)
        {
            isNegated = true;
            countProp = MatchZeroCountComparison(bin.LeftOperand, bin.RightOperand);
        }
        else
        {
            isNegated = true;
            countProp = MatchZeroCountComparison(bin.RightOperand, bin.LeftOperand);
        }

        if (countProp?.Instance is not IPropertyReferenceOperation collProp
            || !string.Equals(collProp.Property.Name, "Diagnostics", StringComparison.Ordinal))
        {
            return;
        }

        INamedTypeSymbol? resultType = collProp.Property.ContainingType;
        if (!((relaxNgValResult is not null && SymbolEqualityComparer.Default.Equals(resultType, relaxNgValResult))
            || (nvdlValResult is not null && SymbolEqualityComparer.Default.Equals(resultType, nvdlValResult))))
        {
            return;
        }

        bool canFix = bin.Syntax is BinaryExpressionSyntax binSyntax
            && ((binSyntax.Left is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax })
                || (binSyntax.Right is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax }));
        ImmutableDictionary<string, string?> props = canFix
            ? ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindUseIsValid)
                .Add(TargetMethodProperty, isNegated ? "Negated" : "Positive")
            : ImmutableDictionary<string, string?>.Empty;
        context.ReportDiagnostic(Diagnostic.Create(
            s_invalidRelaxNgOrNvdlResultRule,
            bin.Syntax.GetLocation(),
            props,
            $"Check 'IsValid' (which also reflects 'Truncated') instead of '{resultType!.Name}.Diagnostics.Count' (warnings do not fail validation and truncation may occur before errors)"));
    }

    private static void AnalyzeExpressionStatement(
        OperationAnalysisContext context,
        INamedTypeSymbol? relaxNgSchema,
        INamedTypeSymbol? nvdlSchema,
        INamedTypeSymbol? nvdlDispatcher,
        INamedTypeSymbol? relaxNgValResult,
        INamedTypeSymbol? nvdlValResult)
    {
        var stmt = (IExpressionStatementOperation)context.Operation;
        IOperation expr = UnwrapAwaitAndConversion(stmt.Operation);
        if (expr is not IInvocationOperation inv)
        {
            return;
        }

        if (IsRelaxNgOrNvdlValidateCall(inv, relaxNgSchema, nvdlSchema, nvdlDispatcher)
            && IsValidationResultType(inv.Type, relaxNgValResult, nvdlValResult, out string? resultTypeName))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidRelaxNgOrNvdlResultRule,
                stmt.Syntax.GetLocation(),
                $"Check 'IsValid' (and inspect 'Truncated' when reading diagnostics) on the '{resultTypeName}' returned by '{inv.TargetMethod.Name}'"));
        }
    }

    private static void AnalyzeBlockPatterns(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? xpath2DocResolver,
        INamedTypeSymbol? relaxNgResolver,
        INamedTypeSymbol? fileType,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? relaxNgSchema,
        INamedTypeSymbol? nvdlSchema,
        INamedTypeSymbol? nvdlDispatcher,
        INamedTypeSymbol? relaxNgValResult,
        INamedTypeSymbol? nvdlValResult)
    {
        // STX7022: Unjailed File.* / HttpClient I/O inside custom IXmlXPath2DocumentResolver or IRelaxNgResourceResolver
        if (context.OwningSymbol is IMethodSymbol owningMethod
            && (xpath2DocResolver is not null || relaxNgResolver is not null)
            && (fileType is not null || httpClientType is not null))
        {
            bool isXPath2ResolverMethod = xpath2DocResolver is not null
                && IsInterfaceMethodImplementation(owningMethod, xpath2DocResolver, "ResolveDocument");
            bool isRelaxNgResolverMethod = relaxNgResolver is not null
                && IsInterfaceMethodImplementation(owningMethod, relaxNgResolver, "ResolveResource");

            if (isXPath2ResolverMethod || isRelaxNgResolverMethod)
            {
                string safeAlternative = isXPath2ResolverMethod
                    ? "DictionaryXmlXPath2DocumentResolver"
                    : "CatalogRelaxNgResourceResolver or DictionaryRelaxNgResourceResolver";
                foreach (IOperation block in context.OperationBlocks)
                {
                    foreach (IOperation op in block.DescendantsAndSelf())
                    {
                        if (op is IInvocationOperation ioCall)
                        {
                            string? ioOwner = MatchUnsafeIoOwner(ioCall, fileType, httpClientType);
                            if (ioOwner is not null)
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    s_unsafeXPath2OrRelaxNgRule,
                                    ioCall.Syntax.GetLocation(),
                                    $"Direct '{ioOwner}.{ioCall.TargetMethod.Name}' inside '{owningMethod.ContainingType.Name}.{owningMethod.Name}' risks SSRF or path traversal; prefer {safeAlternative}"));
                            }
                        }
                    }
                }
            }
        }

        // STX7023: Track local RelaxNgValidationResult / NvdlValidationResult from Validate/ValidateAsync where Diagnostics is inspected without IsValid or Truncated
        if (relaxNgValResult is not null || nvdlValResult is not null)
        {
            foreach (IOperation block in context.OperationBlocks)
            {
                var tracked = new Dictionary<ILocalSymbol, (Location FirstDiagAccess, bool HasValidOrTruncated, bool EscapesOrReturned, bool HasNonCountDiagAccess, bool HasCountDiagAccess)>(SymbolEqualityComparer.Default);

                foreach (IOperation op in block.DescendantsAndSelf())
                {
                    if (op is IVariableDeclaratorOperation decl
                        && IsValidationResultType(decl.Symbol.Type, relaxNgValResult, nvdlValResult, out _)
                        && decl.Initializer?.Value is { } initVal
                        && UnwrapAwaitAndConversion(initVal) is IInvocationOperation initCall
                        && IsRelaxNgOrNvdlValidateCall(initCall, relaxNgSchema, nvdlSchema, nvdlDispatcher))
                    {
                        tracked[decl.Symbol] = (Location.None, false, false, false, false);
                    }
                }

                if (tracked.Count == 0)
                {
                    continue;
                }

                foreach (IOperation op in block.DescendantsAndSelf())
                {
                    if (op is ILocalReferenceOperation localRef && tracked.TryGetValue(localRef.Local, out var state))
                    {
                        if (localRef.Parent is IPropertyReferenceOperation propRef
                            && SymbolEqualityComparer.Default.Equals(propRef.Instance?.Type, localRef.Local.Type))
                        {
                            if (propRef.Property.Name is "IsValid" or "Truncated")
                            {
                                state.HasValidOrTruncated = true;
                            }
                            else if (string.Equals(propRef.Property.Name, "Diagnostics", StringComparison.Ordinal))
                            {
                                if (IsDiagnosticsCountZeroComparison(propRef))
                                {
                                    state.HasCountDiagAccess = true;
                                }
                                else
                                {
                                    state.HasNonCountDiagAccess = true;
                                    if (state.FirstDiagAccess == Location.None)
                                    {
                                        state.FirstDiagAccess = propRef.Syntax.GetLocation();
                                    }
                                }
                            }
                        }
                        else if (localRef.Parent is IReturnOperation
                            or IArgumentOperation
                            or ISimpleAssignmentOperation
                            or IConversionOperation { Parent: IReturnOperation or IArgumentOperation or ISimpleAssignmentOperation })
                        {
                            state.EscapesOrReturned = true;
                        }

                        tracked[localRef.Local] = state;
                    }
                }

                foreach (KeyValuePair<ILocalSymbol, (Location FirstDiagAccess, bool HasValidOrTruncated, bool EscapesOrReturned, bool HasNonCountDiagAccess, bool HasCountDiagAccess)> kvp in tracked)
                {
                    if (!kvp.Value.HasValidOrTruncated
                        && !kvp.Value.EscapesOrReturned
                        && !kvp.Value.HasCountDiagAccess
                        && kvp.Value.HasNonCountDiagAccess
                        && kvp.Value.FirstDiagAccess != Location.None)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidRelaxNgOrNvdlResultRule,
                            kvp.Value.FirstDiagAccess,
                            $"Inspect 'IsValid' and 'Truncated' on '{kvp.Key.Name}' when reading '{kvp.Key.Name}.Diagnostics' so truncation or cancellation is not silently missed"));
                    }
                }
            }
        }
    }

    private static ImmutableDictionary<string, string?> TryBuildHoistXPath2ExtensionProperties(
        IInvocationOperation invocation,
        INamedTypeSymbol? domElementView,
        CancellationToken cancellationToken)
    {
        if (invocation.Syntax is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma }
            || invocation.Arguments.Length == 0
            || invocation.Arguments[0].Syntax.Span.End > ma.OperatorToken.SpanStart)
        {
            return ImmutableDictionary<string, string?>.Empty;
        }

        string targetMethod;
        if (string.Equals(invocation.TargetMethod.Name, "EvaluateXPath2", StringComparison.Ordinal))
        {
            targetMethod = "Evaluate";
        }
        else if (string.Equals(invocation.TargetMethod.Name, "SelectNodesXPath2", StringComparison.Ordinal))
        {
            bool isElementView = domElementView is not null
                && SymbolEqualityComparer.Default.Equals(invocation.Arguments[0].Parameter?.Type, domElementView);
            targetMethod = isElementView ? "EvaluateAsNodes" : "EvaluateNodes";
        }
        else
        {
            return ImmutableDictionary<string, string?>.Empty;
        }

        bool hasNamespacesArg = false;
        for (int i = 1; i < invocation.Arguments.Length; i++)
        {
            IArgumentOperation arg = invocation.Arguments[i];
            if (arg.ArgumentKind == ArgumentKind.DefaultValue)
            {
                continue;
            }

            if (arg.Syntax is not ArgumentSyntax { NameColon: null })
            {
                return ImmutableDictionary<string, string?>.Empty;
            }

            string? paramName = arg.Parameter?.Name;
            if (string.Equals(paramName, "expression", StringComparison.Ordinal))
            {
                if (arg.Value.ConstantValue is not { HasValue: true, Value: string }
                    || !CanHoistContainer(invocation.Syntax)
                    || !CanHoistArgument(arg.Value, cancellationToken))
                {
                    return ImmutableDictionary<string, string?>.Empty;
                }
            }
            else if (string.Equals(paramName, "namespaces", StringComparison.Ordinal))
            {
                if (arg.Value.ConstantValue is not { HasValue: true, Value: null })
                {
                    if (!CanHoistContainer(invocation.Syntax) || !CanHoistArgument(arg.Value, cancellationToken))
                    {
                        return ImmutableDictionary<string, string?>.Empty;
                    }

                    hasNamespacesArg = true;
                }
            }
            else if (string.Equals(paramName, "context", StringComparison.Ordinal))
            {
                if (arg.Value.ConstantValue is not { HasValue: true, Value: null })
                {
                    return ImmutableDictionary<string, string?>.Empty;
                }
            }
            else
            {
                return ImmutableDictionary<string, string?>.Empty;
            }
        }

        if (!CanHoistContainer(invocation.Syntax))
        {
            return ImmutableDictionary<string, string?>.Empty;
        }

        return ImmutableDictionary<string, string?>.Empty
            .Add(FixKindProperty, FixKindHoistXPath2Extension)
            .Add(TargetMethodProperty, targetMethod)
            .Add(HasNamespacesArgProperty, hasNamespacesArg ? "true" : "false");
    }

    private static bool IsEvaluateZeroIndexer(
        IOperation? instance,
        INamedTypeSymbol xdmSequence,
        INamedTypeSymbol xpath2Expr,
        INamedTypeSymbol? domElementView)
    {
        if (instance is not IPropertyReferenceOperation { Property.IsIndexer: true, Arguments.Length: 1 } indexer
            || !SymbolEqualityComparer.Default.Equals(indexer.Property.ContainingType, xdmSequence)
            || indexer.Arguments[0].Value.ConstantValue is not { HasValue: true, Value: 0 })
        {
            return false;
        }

        return indexer.Instance is IInvocationOperation evalCall
            && SymbolEqualityComparer.Default.Equals(evalCall.TargetMethod.ContainingType, xpath2Expr)
            && string.Equals(evalCall.TargetMethod.Name, "Evaluate", StringComparison.Ordinal)
            && evalCall.Arguments.Length >= 1
            && (domElementView is null
                || !SymbolEqualityComparer.Default.Equals(evalCall.Arguments[0].Parameter?.Type, domElementView));
    }

    private static IArgumentOperation? FindValidateInputArgument(IInvocationOperation invocation, bool isNvdlDispatcher)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is null)
            {
                continue;
            }

            string paramName = arg.Parameter.Name;
            if (paramName is "xml" or "utf8Xml" or "reader")
            {
                return arg;
            }
        }

        int fallbackIndex = isNvdlDispatcher ? 1 : 0;
        return invocation.Arguments.Length > fallbackIndex ? invocation.Arguments[fallbackIndex] : null;
    }

    private static bool IsReadOnlyMemory(ITypeSymbol? type, INamedTypeSymbol? readOnlyMemoryType)
    {
        if (type is not INamedTypeSymbol named || readOnlyMemoryType is null)
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, readOnlyMemoryType);
    }

    private static IPropertyReferenceOperation? MatchZeroCountComparison(IOperation countCandidate, IOperation zeroCandidate)
    {
        if (zeroCandidate.ConstantValue is { HasValue: true, Value: 0 }
            && UnwrapConversion(countCandidate) is IPropertyReferenceOperation countProp
            && string.Equals(countProp.Property.Name, "Count", StringComparison.Ordinal))
        {
            return countProp;
        }

        return null;
    }

    private static bool IsDiagnosticsCountZeroComparison(IPropertyReferenceOperation diagPropRef)
    {
        if (diagPropRef.Parent is not IPropertyReferenceOperation countProp
            || !string.Equals(countProp.Property.Name, "Count", StringComparison.Ordinal))
        {
            return false;
        }

        IOperation candidate = countProp;
        while (candidate.Parent is IConversionOperation conv)
        {
            candidate = conv;
        }

        if (candidate.Parent is not IBinaryOperation bin)
        {
            return false;
        }

        return bin.OperatorKind switch
        {
            BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals =>
                (ReferenceEquals(bin.LeftOperand, candidate) && bin.RightOperand.ConstantValue is { HasValue: true, Value: 0 })
                || (ReferenceEquals(bin.RightOperand, candidate) && bin.LeftOperand.ConstantValue is { HasValue: true, Value: 0 }),
            BinaryOperatorKind.GreaterThan =>
                ReferenceEquals(bin.LeftOperand, candidate) && bin.RightOperand.ConstantValue is { HasValue: true, Value: 0 },
            BinaryOperatorKind.LessThan =>
                ReferenceEquals(bin.RightOperand, candidate) && bin.LeftOperand.ConstantValue is { HasValue: true, Value: 0 },
            _ => false,
        };
    }

    private static bool IsRelaxNgOrNvdlValidateCall(
        IInvocationOperation invocation,
        INamedTypeSymbol? relaxNgSchema,
        INamedTypeSymbol? nvdlSchema,
        INamedTypeSymbol? nvdlDispatcher)
    {
        if (invocation.TargetMethod.Name is not ("Validate" or "ValidateAsync"))
        {
            return false;
        }

        INamedTypeSymbol? containing = invocation.TargetMethod.ContainingType;
        return (relaxNgSchema is not null && SymbolEqualityComparer.Default.Equals(containing, relaxNgSchema))
            || (nvdlSchema is not null && SymbolEqualityComparer.Default.Equals(containing, nvdlSchema))
            || (nvdlDispatcher is not null && SymbolEqualityComparer.Default.Equals(containing, nvdlDispatcher));
    }

    private static bool IsValidationResultType(
        ITypeSymbol? type,
        INamedTypeSymbol? relaxNgValResult,
        INamedTypeSymbol? nvdlValResult,
        out string? typeName)
    {
        if (type is not null)
        {
            ITypeSymbol unwrapped = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (relaxNgValResult is not null && SymbolEqualityComparer.Default.Equals(unwrapped, relaxNgValResult))
            {
                typeName = relaxNgValResult.Name;
                return true;
            }

            if (nvdlValResult is not null && SymbolEqualityComparer.Default.Equals(unwrapped, nvdlValResult))
            {
                typeName = nvdlValResult.Name;
                return true;
            }
        }

        typeName = null;
        return false;
    }

    private static bool IsInterfaceMethodImplementation(IMethodSymbol method, INamedTypeSymbol iface, string methodName)
    {
        if (!method.ContainingType.AllInterfaces.Contains(iface, SymbolEqualityComparer.Default))
        {
            return false;
        }

        if (string.Equals(method.Name, methodName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (IMethodSymbol explicitImpl in method.ExplicitInterfaceImplementations)
        {
            if (SymbolEqualityComparer.Default.Equals(explicitImpl.ContainingType, iface)
                && string.Equals(explicitImpl.Name, methodName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? MatchUnsafeIoOwner(
        IInvocationOperation ioCall,
        INamedTypeSymbol? fileType,
        INamedTypeSymbol? httpClientType)
    {
        if (fileType is not null && SymbolEqualityComparer.Default.Equals(ioCall.TargetMethod.ContainingType, fileType))
        {
            return "System.IO.File";
        }

        if (httpClientType is not null)
        {
            if (DerivesFromOrEquals(ioCall.TargetMethod.ContainingType, httpClientType)
                || (ioCall.Instance?.Type is INamedTypeSymbol receiver && DerivesFromOrEquals(receiver, httpClientType)))
            {
                return "System.Net.Http.HttpClient";
            }
        }

        return null;
    }

    private static string? ClassifyUnsafeMatchTimeout(
        IOperation op,
        string optionsTypeName,
        INamedTypeSymbol? timeoutType,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType)
    {
        op = UnwrapConversion(op);
        if (op is IFieldReferenceOperation fieldRef)
        {
            if (timeoutType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, timeoutType)
                && string.Equals(fieldRef.Field.Name, "InfiniteTimeSpan", StringComparison.Ordinal))
            {
                return $"Avoid 'Timeout.InfiniteTimeSpan' for {optionsTypeName}.RegexMatchTimeout; use a bounded positive timeout";
            }

            if (regexType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, regexType)
                && string.Equals(fieldRef.Field.Name, "InfiniteMatchTimeout", StringComparison.Ordinal))
            {
                return $"Avoid 'Regex.InfiniteMatchTimeout' for {optionsTypeName}.RegexMatchTimeout; use a bounded positive timeout";
            }

            if (timeSpanType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, timeSpanType)
                && string.Equals(fieldRef.Field.Name, "Zero", StringComparison.Ordinal))
            {
                return $"{optionsTypeName}.RegexMatchTimeout must be greater than TimeSpan.Zero";
            }

            if (timeSpanType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, timeSpanType)
                && string.Equals(fieldRef.Field.Name, "MinValue", StringComparison.Ordinal))
            {
                return $"{optionsTypeName}.RegexMatchTimeout must be greater than TimeSpan.Zero";
            }
        }

        if (TryGetConstantTimeSpanTicks(op, timeSpanType, out long ticks) && ticks <= 0)
        {
            return $"{optionsTypeName}.RegexMatchTimeout must be greater than TimeSpan.Zero";
        }

        return null;
    }

    private static bool TryGetConstantTimeSpanTicks(IOperation op, INamedTypeSymbol? timeSpanType, out long ticks)
    {
        ticks = 0;
        if (timeSpanType is null)
        {
            return false;
        }

        op = UnwrapConversion(op);
        if (op is IDefaultValueOperation && SymbolEqualityComparer.Default.Equals(op.Type, timeSpanType))
        {
            ticks = 0;
            return true;
        }

        if (op is IUnaryOperation { OperatorKind: UnaryOperatorKind.Minus } neg
            && TryGetConstantTimeSpanTicks(neg.Operand, timeSpanType, out long innerTicks))
        {
            ticks = innerTicks == long.MinValue ? long.MinValue : -innerTicks;
            return true;
        }

        if (op is IInvocationOperation inv
            && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, timeSpanType)
            && inv.Arguments.Length == 1)
        {
            object? raw = inv.Arguments[0].Value.ConstantValue is { HasValue: true } cv ? cv.Value : null;
            double amount;
            if (raw is double d) amount = d;
            else if (raw is float f) amount = f;
            else if (raw is long l) amount = l;
            else if (raw is int i) amount = i;
            else return false;

            if (double.IsNaN(amount))
            {
                return false;
            }

            if (inv.TargetMethod.Name is "FromTicks" or "FromMilliseconds" or "FromSeconds" or "FromMinutes" or "FromHours" or "FromDays")
            {
                ticks = amount < 0 ? -1 : (amount == 0 ? 0 : 1);
                return true;
            }
        }

        if (op is IObjectCreationOperation ctor
            && SymbolEqualityComparer.Default.Equals(ctor.Type, timeSpanType))
        {
            if (ctor.Arguments.Length == 0)
            {
                ticks = 0;
                return true;
            }

            if (ctor.Arguments.Length == 1 && TryGetConstantLong(ctor.Arguments[0].Value, out ticks))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUncachedHotCall(SyntaxNode syntax)
    {
        for (SyntaxNode? cur = syntax.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is FieldDeclarationSyntax
                || (cur is ConstructorDeclarationSyntax ctor && ctor.Modifiers.Any(SyntaxKind.StaticKeyword)))
            {
                return false;
            }

            if (cur is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (cur is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideLoop(SyntaxNode node)
    {
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (cur is BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsInsideAsyncCallable(SyntaxNode syntax)
    {
        for (SyntaxNode? cur = syntax; cur is not null; cur = cur.Parent)
        {
            switch (cur)
            {
                case LockStatementSyntax:
                    return false;
                case MethodDeclarationSyntax m:
                    return m.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case LocalFunctionStatementSyntax lf:
                    return lf.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case AnonymousFunctionExpressionSyntax af:
                    return af.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword);
            }
        }

        return false;
    }

    private static bool CanHoistContainer(SyntaxNode syntax) =>
        syntax.FirstAncestorOrSelf<TypeDeclarationSyntax>() is (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax)
        && syntax.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not null;

    private static bool CanHoistArguments(IInvocationOperation invocation, CancellationToken cancellationToken)
    {
        if (!CanHoistContainer(invocation.Syntax))
        {
            return false;
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue)
            {
                continue;
            }

            if (!CanHoistArgument(arg.Value, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool CanHoistArgument(IOperation op, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        foreach (IOperation child in op.DescendantsAndSelf())
        {
            if (child is ILocalReferenceOperation
                or IParameterReferenceOperation
                or IInstanceReferenceOperation
                or IAwaitOperation
                or IAnonymousFunctionOperation
                or IInvocationOperation
                or IMethodReferenceOperation
                || child.Syntax is StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax)
            {
                return false;
            }

            if (ContainsMethodTypeParameter(child.Type))
            {
                return false;
            }

            if (child is ITypeOfOperation typeOfOp && ContainsMethodTypeParameter(typeOfOp.TypeOperand))
            {
                return false;
            }

            if (child is IFieldReferenceOperation fRef)
            {
                if (!fRef.Field.IsConst || ContainsMethodTypeParameter(fRef.Field.ContainingType))
                {
                    return false;
                }
            }

            if (child is IPropertyReferenceOperation pRef)
            {
                bool isKnownImmutableSingleton = pRef.Property.IsStatic
                    && ((string.Equals(pRef.Property.Name, "Empty", StringComparison.Ordinal)
                            && string.Equals(pRef.Property.ContainingType?.ToDisplayString(), "System.Text.Xml.XPath.XmlNamespaceContext", StringComparison.Ordinal))
                        || (string.Equals(pRef.Property.Name, "Default", StringComparison.Ordinal)
                            && string.Equals(pRef.Property.ContainingType?.ToDisplayString(), "System.Text.Xml.XPath2.XmlXPath2Options", StringComparison.Ordinal)));
                if (!isKnownImmutableSingleton || ContainsMethodTypeParameter(pRef.Property.ContainingType))
                {
                    return false;
                }
            }

            if (child is IObjectCreationOperation ctor)
            {
                string? typeName = ctor.Type?.ToDisplayString();
                if (typeName is not (
                    "System.Text.Xml.XPath.XmlNamespaceContext"
                    or "System.Text.Xml.XPath2.XmlXPath2Options"
                    or "System.Text.Xml.RelaxNg.RelaxNgCompilationOptions"
                    or "System.Text.Xml.RelaxNg.Nvdl.NvdlCompilationOptions"))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ContainsMethodTypeParameter(ITypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        if (type is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method })
        {
            return true;
        }

        if (type is IArrayTypeSymbol arr)
        {
            return ContainsMethodTypeParameter(arr.ElementType);
        }

        if (type is INamedTypeSymbol named)
        {
            if (ContainsMethodTypeParameter(named.ContainingType))
            {
                return true;
            }

            foreach (ITypeSymbol arg in named.TypeArguments)
            {
                if (ContainsMethodTypeParameter(arg))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsConstantSchemaInput(IOperation op)
    {
        op = UnwrapConversion(op);
        return op.ConstantValue is { HasValue: true, Value: string }
            || op is IUtf8StringOperation;
    }

    private static bool TryGetConstantLong(IOperation op, out long value)
    {
        if (op.ConstantValue is { HasValue: true, Value: long l })
        {
            value = l;
            return true;
        }

        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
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
