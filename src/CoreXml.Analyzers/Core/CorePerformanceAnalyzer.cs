using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CorePerformanceAnalyzer : DiagnosticAnalyzer
{
    public const string ContextFullNameProperty = "ContextFullName";
    public const string ContextShortNameProperty = "ContextShortName";
    public const string OptionsArgIndexProperty = "OptionsArgIndex";
    public const string ReplacementMethodProperty = "ReplacementMethod";
    public const string NegateProperty = "Negate";
    public const string PipeMemberProperty = "PipeMember";

    private static readonly ImmutableHashSet<string> s_nodeMutationMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Add",
        "AddFirst",
        "AddAfterSelf",
        "AddBeforeSelf",
        "AppendChild",
        "Detach",
        "InsertChild",
        "Remove",
        "RemoveAll",
        "RemoveAttribute",
        "RemoveAttributes",
        "RemoveChild",
        "RemoveChildAt",
        "RemoveNodes",
        "ReplaceAll",
        "ReplaceAttributes",
        "ReplaceChild",
        "ReplaceNodes",
        "ReplaceWith",
        "SetAttribute",
        "SetAttributeValue",
        "SetElementValue",
        "SetNamespaceDeclaration",
        "SetValue");

    private static readonly DiagnosticDescriptor s_uncachedOptionsRule = new(
        DiagnosticIds.UncachedXmlSerializerOptions,
        "Cache and reuse XmlSerializerOptions instances",
        "Avoid creating a new XmlSerializerOptions instance per call; cache and reuse a static readonly instance to preserve contract caches",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedXmlSerializerOptions));

    private static readonly DiagnosticDescriptor s_preferContextRule = new(
        DiagnosticIds.PreferSerializerContextOverload,
        "Prefer XmlSerializerContext overload over reflection serialization",
        "Prefer passing '{0}' to 'XmlSerializer.{1}' for faster source-generated, AOT-safe execution",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferSerializerContextOverload));

    private static readonly DiagnosticDescriptor s_passContextDirectlyRule = new(
        DiagnosticIds.PassSerializerContextDirectly,
        "Pass XmlSerializerContext directly instead of wrapping in XmlSerializerOptions.TypeInfoResolver",
        "Pass '{0}' directly to 'XmlSerializer.{1}' instead of wrapping it in XmlSerializerOptions.TypeInfoResolver to preserve AOT safety and generated fast handlers",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PassSerializerContextDirectly));

    private static readonly DiagnosticDescriptor s_useSerializeToUtf8BytesRule = new(
        DiagnosticIds.UseSerializeToUtf8Bytes,
        "Use XmlSerializer.SerializeToUtf8Bytes instead of Encoding.UTF8.GetBytes",
        "Use 'XmlSerializer.SerializeToUtf8Bytes' directly instead of UTF-16 'Serialize' followed by 'Encoding.UTF8.GetBytes'",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UseSerializeToUtf8Bytes));

    private static readonly DiagnosticDescriptor s_avoidUtf8DecodeBeforeParseRule = new(
        DiagnosticIds.AvoidUtf8StringDecodeBeforeParse,
        "Parse or deserialize UTF-8 bytes directly instead of decoding to string first",
        "Pass UTF-8 bytes directly to '{0}' instead of allocating an intermediate string via 'Encoding.UTF8.GetString'",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.AvoidUtf8StringDecodeBeforeParse));

    private static readonly DiagnosticDescriptor s_useUtf8EqualsRule = new(
        DiagnosticIds.UseAllocationFreeUtf8Equals,
        "Use allocation-free UTF-8 equality helpers instead of string properties",
        "Use '{0}' with a UTF-8 literal instead of allocating a string for equality comparison",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UseAllocationFreeUtf8Equals));

    private static readonly DiagnosticDescriptor s_avoidUtf16TagInLoopRule = new(
        DiagnosticIds.AvoidUtf16TagInWriterLoop,
        "Avoid repeated UTF-16 string tag encoding in Utf8XmlWriter loops",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.AvoidUtf16TagInWriterLoop));

    private static readonly DiagnosticDescriptor s_reuseUtf8WriterInLoopRule = new(
        DiagnosticIds.ReuseUtf8WriterInLoop,
        "Reuse Utf8XmlWriter or Utf8XmlStreamWriter across loop iterations via Reset",
        "Avoid allocating '{0}' inside a loop; hoist the writer and call 'Reset' per iteration",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ReuseUtf8WriterInLoop));

    private static readonly DiagnosticDescriptor s_preferPooledDomRule = new(
        DiagnosticIds.PreferPooledDomForReadOnlyTree,
        "Consider pooled read-only Dom.XmlDocument.Parse when tree is never mutated",
        "'{0}' is never mutated; consider pooled zero-copy 'CoreXml.Dom.XmlDocument.Parse' for lower allocation",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferPooledDomForReadOnlyTree));

    private static readonly DiagnosticDescriptor s_preferHttpPipesRule = new(
        DiagnosticIds.PreferHttpPipesOverBodyStreams,
        "Prefer HttpRequest.BodyReader or HttpResponse.BodyWriter pipes over Body streams",
        "Pass '{0}' instead of 'Body' to 'XmlSerializer.{1}' for direct Kestrel pipeline streaming",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferHttpPipesOverBodyStreams));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_uncachedOptionsRule,
        s_preferContextRule,
        s_passContextDirectlyRule,
        s_useSerializeToUtf8BytesRule,
        s_avoidUtf8DecodeBeforeParseRule,
        s_useUtf8EqualsRule,
        s_avoidUtf16TagInLoopRule,
        s_reuseUtf8WriterInLoopRule,
        s_preferPooledDomRule,
        s_preferHttpPipesRule,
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

            XmlSerializerContextIndex contextIndex = XmlSerializerContextIndex.Build(startContext.Compilation, symbols);
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);
            INamedTypeSymbol? encodingType = startContext.Compilation.GetTypeByMetadataName("System.Text.Encoding");
            INamedTypeSymbol? httpRequestType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpRequest");
            INamedTypeSymbol? httpResponseType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpResponse");
            INamedTypeSymbol? xmlTypeInfoType = startContext.Compilation.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlTypeInfo");
            INamedTypeSymbol? xmlRootOverrideType = startContext.Compilation.GetTypeByMetadataName("CoreXml.XmlRootOverride");
            INamedTypeSymbol? asyncSeqModeType = startContext.Compilation.GetTypeByMetadataName("CoreXml.XmlAsyncSequenceMode");
            INamedTypeSymbol? cancellationTokenType = startContext.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
            INamedTypeSymbol? xmlNodeBase = symbols.StxXmlDocumentNode is not null || symbols.StxXmlElementNode is not null
                ? startContext.Compilation.GetTypeByMetadataName("CoreXml.Nodes.XmlNode")
                : null;
            INamedTypeSymbol? zipPartWriterType = startContext.Compilation.GetTypeByMetadataName("CoreXml.Packaging.Zip.XmlZipXmlPartWriter");
            INamedTypeSymbol? xmlScalarElementType = startContext.Compilation.GetTypeByMetadataName("CoreXml.XmlScalarElement");

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, symbols, xmlTypeInfoType, asyncSeqModeType, xmlScalarElementType),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    symbols,
                    contextIndex,
                    isAotOrTrimmed,
                    encodingType,
                    httpRequestType,
                    httpResponseType,
                    xmlTypeInfoType,
                    xmlRootOverrideType,
                    asyncSeqModeType,
                    cancellationTokenType,
                    zipPartWriterType),
                OperationKind.Invocation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeBinaryEquality(ctx, symbols),
                OperationKind.Binary);

            startContext.RegisterOperationBlockAction(
                ctx => AnalyzeReadOnlyMutableDom(ctx, symbols, xmlNodeBase));
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlTypeInfoType,
        INamedTypeSymbol? asyncSeqModeType,
        INamedTypeSymbol? xmlScalarElementType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // CXML2001: Per-call new XmlSerializerOptions { ... }
        if (SymbolEqualityComparer.Default.Equals(createdType, symbols.StxXmlSerializerOptions))
        {
            if (!IsOneTimeStaticOrLazyInitializer(creation.Syntax, context.ContainingSymbol, creation.SemanticModel, context.CancellationToken)
                && !IsInlineTypeInfoResolverWrapperHandledByStx2003(creation, symbols, xmlTypeInfoType, asyncSeqModeType))
            {
                context.ReportDiagnostic(Diagnostic.Create(s_uncachedOptionsRule, creation.Syntax.GetLocation()));
            }

            return;
        }

        // CXML2008: Allocating Utf8XmlWriter or Utf8XmlStreamWriter inside a loop
        if ((SymbolEqualityComparer.Default.Equals(createdType, symbols.StxUtf8XmlWriter)
                || SymbolEqualityComparer.Default.Equals(createdType, symbols.StxUtf8XmlStreamWriter))
            && IsInsideLoop(creation.Syntax))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_reuseUtf8WriterInLoopRule,
                creation.Syntax.GetLocation(),
                createdType.Name));
            return;
        }

        // CXML2007: Allocating uncached XmlScalarElement inside a loop
        if (xmlScalarElementType is not null
            && SymbolEqualityComparer.Default.Equals(createdType, xmlScalarElementType)
            && IsInsideLoop(creation.Syntax))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_avoidUtf16TagInLoopRule,
                creation.Syntax.GetLocation(),
                "Avoid allocating 'XmlScalarElement' inside a loop; hoist and reuse a cached 'XmlScalarElement' instance"));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        INamedTypeSymbol? encodingType,
        INamedTypeSymbol? httpRequestType,
        INamedTypeSymbol? httpResponseType,
        INamedTypeSymbol? xmlTypeInfoType,
        INamedTypeSymbol? xmlRootOverrideType,
        INamedTypeSymbol? asyncSeqModeType,
        INamedTypeSymbol? cancellationTokenType,
        INamedTypeSymbol? zipPartWriterType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;

        // CXML2004: Encoding.UTF8.GetBytes(XmlSerializer.Serialize(...)) — skip when XmlRootOverride is passed (no SerializeToUtf8Bytes overload)
        if (encodingType is not null
            && string.Equals(method.Name, "GetBytes", StringComparison.Ordinal)
            && DerivesFromOrEquals(method.ContainingType, encodingType)
            && IsUtf8EncodingExpression(invocation.Instance, encodingType)
            && invocation.Arguments.Length == 1
            && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation innerSerialize
            && SymbolEqualityComparer.Default.Equals(innerSerialize.TargetMethod.ContainingType, symbols.StxXmlSerializer)
            && string.Equals(innerSerialize.TargetMethod.Name, "Serialize", StringComparison.Ordinal)
            && innerSerialize.TargetMethod.ReturnType.SpecialType == SpecialType.System_String
            && !HasParameterOfType(innerSerialize.TargetMethod, xmlRootOverrideType))
        {
            context.ReportDiagnostic(Diagnostic.Create(s_useSerializeToUtf8BytesRule, invocation.Syntax.GetLocation()));
            return;
        }

        // CXML2005: XmlSerializer.Deserialize(Encoding.UTF8.GetString(bytes), ...) or Dom.XmlDocument.Parse(Encoding.UTF8.GetString(bytes), ...)
        // Keep XmlSerializer.Deserialize with XmlRootOverride out of CXML2005 until its dedicated fixer updates argument lists safely.
        if (encodingType is not null
            && ((SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.StxXmlSerializer)
                    && string.Equals(method.Name, "Deserialize", StringComparison.Ordinal)
                    && !HasParameterOfType(method, xmlRootOverrideType))
                || (SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.StxDomXmlDocument)
                    && string.Equals(method.Name, "Parse", StringComparison.Ordinal)))
            && invocation.Arguments.Length >= 1
            && IsUtf8GetStringSingleArgCall(UnwrapConversion(invocation.Arguments[0].Value), encodingType))
        {
            string displayTarget = SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.StxXmlSerializer)
                ? "XmlSerializer.Deserialize"
                : "XmlDocument.Parse";
            context.ReportDiagnostic(Diagnostic.Create(
                s_avoidUtf8DecodeBeforeParseRule,
                invocation.Syntax.GetLocation(),
                displayTarget));
        }

        // CXML2006: string.Equals(elem.LocalName, "foo", StringComparison.Ordinal)
        if (method.ContainingType.SpecialType == SpecialType.System_String
            && string.Equals(method.Name, "Equals", StringComparison.Ordinal))
        {
            AnalyzeStringEqualsInvocation(context, invocation, symbols);
        }

        // CXML2007: Utf8XmlWriter / XmlZipXmlPartWriter.StartElement("const") / Attribute("const", ...) inside a loop
        if ((SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.StxUtf8XmlWriter)
                || (zipPartWriterType is not null && SymbolEqualityComparer.Default.Equals(method.ContainingType, zipPartWriterType)))
            && (string.Equals(method.Name, "StartElement", StringComparison.Ordinal)
                || string.Equals(method.Name, "Attribute", StringComparison.Ordinal))
            && invocation.Arguments.Length >= 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
            && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string tagLiteral }
            && IsInsideLoop(invocation.Syntax))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(ReplacementMethodProperty, string.Equals(method.Name, "StartElement", StringComparison.Ordinal) ? "StartElementUtf8" : string.Empty);
            context.ReportDiagnostic(Diagnostic.Create(
                s_avoidUtf16TagInLoopRule,
                invocation.Syntax.GetLocation(),
                props,
                $"Avoid repeated UTF-16 string tag '{tagLiteral}' inside a loop; use 'StartElementUtf8' or a cached 'XmlEncodedText'"));
        }

        if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.StxXmlSerializer))
        {
            return;
        }

        // CXML2010: HttpRequest.Body -> BodyReader, HttpResponse.Body -> BodyWriter
        if ((httpRequestType is not null || httpResponseType is not null)
            && (string.Equals(method.Name, "DeserializeAsync", StringComparison.Ordinal)
                || string.Equals(method.Name, "SerializeAsync", StringComparison.Ordinal)
                || string.Equals(method.Name, "SerializeAsyncEnumerable", StringComparison.Ordinal)
                || string.Equals(method.Name, "DeserializeAsyncEnumerable", StringComparison.Ordinal)))
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (UnwrapConversion(arg.Value) is IPropertyReferenceOperation bodyProp
                    && string.Equals(bodyProp.Property.Name, "Body", StringComparison.Ordinal))
                {
                    if (httpRequestType is not null
                        && DerivesFromOrEquals(bodyProp.Property.ContainingType, httpRequestType)
                        && method.Name.StartsWith("DeserializeAsync", StringComparison.Ordinal))
                    {
                        ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                            .Add(PipeMemberProperty, "BodyReader");
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_preferHttpPipesRule,
                            bodyProp.Syntax.GetLocation(),
                            props,
                            "BodyReader",
                            method.Name));
                    }
                    else if (httpResponseType is not null
                        && DerivesFromOrEquals(bodyProp.Property.ContainingType, httpResponseType)
                        && method.Name.StartsWith("SerializeAsync", StringComparison.Ordinal))
                    {
                        ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                            .Add(PipeMemberProperty, "BodyWriter");
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_preferHttpPipesRule,
                            bodyProp.Syntax.GetLocation(),
                            props,
                            "BodyWriter",
                            method.Name));
                    }
                }
            }
        }

        // CXML2003 & CXML2002: Serializer context checks
        bool takesContextOrTypeInfo = false;
        IArgumentOperation? optionsArg = null;
        bool hasAsyncSeqMode = HasParameterOfType(method, asyncSeqModeType);
        bool hasExplicitCancellationToken = false;

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is null)
            {
                continue;
            }

            if (symbols.StxXmlSerializerContext is not null
                && DerivesFromOrEquals(arg.Parameter.Type as INamedTypeSymbol, symbols.StxXmlSerializerContext))
            {
                takesContextOrTypeInfo = true;
            }
            else if (xmlTypeInfoType is not null
                && DerivesFromOrEquals(arg.Parameter.Type as INamedTypeSymbol, xmlTypeInfoType))
            {
                takesContextOrTypeInfo = true;
            }
            else if (SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, symbols.StxXmlSerializerOptions))
            {
                optionsArg = arg;
            }
            else if (cancellationTokenType is not null
                && SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, cancellationTokenType)
                && !arg.IsImplicit)
            {
                hasExplicitCancellationToken = true;
            }
        }

        if (takesContextOrTypeInfo)
        {
            return;
        }

        // CXML2003: Passing new XmlSerializerOptions { TypeInfoResolver = MyContext.Default }
        // Skip *AsyncEnumerable overloads (different parameter positions / optional mode before CancellationToken) so in-place substitution always compiles.
        if (optionsArg is not null
            && !hasAsyncSeqMode
            && !IsAsyncEnumerableMethod(method.Name)
            && TryExtractSingleTypeInfoResolverContext(UnwrapConversion(optionsArg.Value), symbols, out IOperation? ctxExpr))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_passContextDirectlyRule,
                optionsArg.Value.Syntax.GetLocation(),
                ctxExpr!.Syntax.ToString(),
                method.Name));
            return;
        }

        // CXML2002: Reflection overload when matching XmlSerializerContext exists or in AOT/trimmed project
        if (IsSerializerDataMethod(method.Name))
        {
            ITypeSymbol? targetType = ExtractSerializedType(invocation);
            INamedTypeSymbol? matchedContext = targetType is not null ? contextIndex.FindUniqueContextForType(targetType) : null;

            if (matchedContext is not null)
            {
                bool hasNamedArgs = invocation.Syntax is InvocationExpressionSyntax invSyn
                    && invSyn.ArgumentList.Arguments.Any(static a => a.NameColon is not null);
                bool canAutoFix = !hasAsyncSeqMode
                    && !hasExplicitCancellationToken
                    && !hasNamedArgs
                    && (optionsArg is null || optionsArg.IsImplicit || IsConstantNull(optionsArg.Value));

                ImmutableDictionary<string, string?>.Builder propsBuilder = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                if (canAutoFix)
                {
                    propsBuilder[ContextFullNameProperty] = matchedContext.ToDisplayString();
                    propsBuilder[ContextShortNameProperty] = matchedContext.Name;
                    if (optionsArg is not null && !optionsArg.IsImplicit && optionsArg.Parameter is not null)
                    {
                        propsBuilder[OptionsArgIndexProperty] = optionsArg.Parameter.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferContextRule,
                    invocation.Syntax.GetLocation(),
                    propsBuilder.ToImmutable(),
                    matchedContext.Name + ".Default",
                    method.Name));
            }
            else if (isAotOrTrimmed)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferContextRule,
                    invocation.Syntax.GetLocation(),
                    "an XmlSerializerContext",
                    method.Name));
            }
        }
    }

    private static void AnalyzeBinaryEquality(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var binary = (IBinaryOperation)context.Operation;
        if (binary.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
        {
            return;
        }

        if (binary.LeftOperand.Type?.SpecialType != SpecialType.System_String
            || binary.RightOperand.Type?.SpecialType != SpecialType.System_String)
        {
            return;
        }

        bool isNegated = binary.OperatorKind == BinaryOperatorKind.NotEquals;
        TryReportAllocationFreeUtf8Equals(context, binary.Syntax.GetLocation(), binary.LeftOperand, binary.RightOperand, isNegated, symbols);
    }

    private static void AnalyzeStringEqualsInvocation(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        WellKnownSymbols symbols)
    {
        IOperation? left = null;
        IOperation? right = null;
        if (invocation.Instance is null && invocation.Arguments.Length is 2 or 3)
        {
            if (invocation.Arguments.Length == 3 && !IsOrdinalStringComparison(invocation.Arguments[2].Value))
            {
                return;
            }

            left = invocation.Arguments[0].Value;
            right = invocation.Arguments[1].Value;
        }
        else if (invocation.Instance is not null && invocation.Arguments.Length is 1 or 2)
        {
            if (invocation.Arguments.Length == 2 && !IsOrdinalStringComparison(invocation.Arguments[1].Value))
            {
                return;
            }

            left = invocation.Instance;
            right = invocation.Arguments[0].Value;
        }

        if (left is not null && right is not null)
        {
            TryReportAllocationFreeUtf8Equals(context, invocation.Syntax.GetLocation(), left, right, isNegated: false, symbols);
        }
    }

    private static void TryReportAllocationFreeUtf8Equals(
        OperationAnalysisContext context,
        Location location,
        IOperation left,
        IOperation right,
        bool isNegated,
        WellKnownSymbols symbols)
    {
        IOperation unwrappedLeft = UnwrapConversion(left);
        IOperation unwrappedRight = UnwrapConversion(right);

        string? helperMethod = null;
        if (unwrappedRight.ConstantValue is { HasValue: true, Value: string }
            && TryGetUtf8EqualsMethod(unwrappedLeft, symbols, out helperMethod))
        {
            // left is the view/reader access, right is string constant
        }
        else if (unwrappedLeft.ConstantValue is { HasValue: true, Value: string }
            && TryGetUtf8EqualsMethod(unwrappedRight, symbols, out helperMethod))
        {
            // right is the view/reader access, left is string constant
        }

        if (helperMethod is not null)
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(ReplacementMethodProperty, helperMethod)
                .Add(NegateProperty, isNegated ? "true" : "false");
            context.ReportDiagnostic(Diagnostic.Create(
                s_useUtf8EqualsRule,
                location,
                props,
                helperMethod));
        }
    }

    private static bool TryGetUtf8EqualsMethod(IOperation op, WellKnownSymbols symbols, out string? helperMethod)
    {
        if (op is IPropertyReferenceOperation propRef)
        {
            INamedTypeSymbol? containing = propRef.Property.ContainingType;
            if (SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlElementView))
            {
                helperMethod = propRef.Property.Name switch
                {
                    "LocalName" => "LocalNameEquals",
                    "NamespaceUri" => "NamespaceUriEquals",
                    _ => null,
                };
                return helperMethod is not null;
            }

            if (SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlAttributeView))
            {
                helperMethod = propRef.Property.Name switch
                {
                    "LocalName" => "LocalNameEquals",
                    "NamespaceUri" => "NamespaceUriEquals",
                    "Value" => "ValueEquals",
                    _ => null,
                };
                return helperMethod is not null;
            }
        }
        else if (op is IInvocationOperation inv
            && inv.Arguments.Length == 0
            && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxUtf8XmlReader))
        {
            helperMethod = inv.TargetMethod.Name switch
            {
                "GetLocalName" => "LocalNameEquals",
                "GetName" => "NameEquals",
                "GetString" => "ValueTextEquals",
                _ => null,
            };
            return helperMethod is not null;
        }

        helperMethod = null;
        return false;
    }

    private static void AnalyzeReadOnlyMutableDom(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlNodeBase)
    {
        if (symbols.StxXmlDocumentNode is null && symbols.StxXmlElementNode is null)
        {
            return;
        }

        foreach (IOperation block in context.OperationBlocks)
        {
            Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)>? parsedNodeLocals = null;
            Dictionary<ILocalSymbol, ILocalSymbol>? aliasToRoot = null;
            HashSet<ILocalSymbol>? mutatedOrEscaped = null;

            // Single pass: local declarations always precede references in C#, so we collect
            // parsed DOM locals, aliases, and track mutations/escapes together.
            foreach (IOperation op in block.Descendants())
            {
                switch (op)
                {
                    case IVariableDeclaratorOperation decl when decl.Initializer is not null:
                        if (decl.Symbol.Type is INamedTypeSymbol localType
                            && (SymbolEqualityComparer.Default.Equals(localType, symbols.StxXmlDocumentNode)
                                || SymbolEqualityComparer.Default.Equals(localType, symbols.StxXmlElementNode))
                            && UnwrapConversion(decl.Initializer.Value) is IInvocationOperation parseCall
                            && string.Equals(parseCall.TargetMethod.Name, "Parse", StringComparison.Ordinal)
                            && SymbolEqualityComparer.Default.Equals(parseCall.TargetMethod.ContainingType, localType))
                        {
                            parsedNodeLocals ??= [with(SymbolEqualityComparer.Default)];
                            parsedNodeLocals[decl.Symbol] = (decl, localType);
                        }
                        else if (parsedNodeLocals is not null
                            && IsMutableNodeType(decl.Symbol.Type, symbols, xmlNodeBase)
                            && TryFindRootLocal(decl.Initializer.Value, aliasToRoot, out ILocalSymbol? rootLocal)
                            && parsedNodeLocals.ContainsKey(rootLocal!))
                        {
                            aliasToRoot ??= [with(SymbolEqualityComparer.Default)];
                            aliasToRoot[decl.Symbol] = rootLocal!;
                        }
                        break;

                    case IInvocationOperation inv when parsedNodeLocals is not null:
                        if (s_nodeMutationMethods.Contains(inv.TargetMethod.Name)
                            && TryFindRootLocal(inv.Instance, aliasToRoot, out ILocalSymbol? mutLocal)
                            && parsedNodeLocals.ContainsKey(mutLocal!))
                        {
                            (mutatedOrEscaped ??= [with(SymbolEqualityComparer.Default)]).Add(mutLocal!);
                        }

                        foreach (IArgumentOperation arg in inv.Arguments)
                        {
                            if (IsMutableNodeType(UnwrapConversion(arg.Value).Type, symbols, xmlNodeBase))
                            {
                                CollectEscapedRootLocals(arg.Value, parsedNodeLocals, aliasToRoot, ref mutatedOrEscaped);
                            }
                        }
                        break;

                    case ISimpleAssignmentOperation assign when parsedNodeLocals is not null:
                        if (assign.Target is IPropertyReferenceOperation targetProp
                            && TryFindRootLocal(targetProp.Instance, aliasToRoot, out ILocalSymbol? propLocal)
                            && parsedNodeLocals.ContainsKey(propLocal!))
                        {
                            (mutatedOrEscaped ??= [with(SymbolEqualityComparer.Default)]).Add(propLocal!);
                        }

                        if (assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation
                            && IsMutableNodeType(UnwrapConversion(assign.Value).Type, symbols, xmlNodeBase))
                        {
                            CollectEscapedRootLocals(assign.Value, parsedNodeLocals, aliasToRoot, ref mutatedOrEscaped);
                        }
                        break;

                    case IReturnOperation ret when parsedNodeLocals is not null && ret.ReturnedValue is not null:
                        if (IsMutableNodeType(UnwrapConversion(ret.ReturnedValue).Type, symbols, xmlNodeBase))
                        {
                            CollectEscapedRootLocals(ret.ReturnedValue, parsedNodeLocals, aliasToRoot, ref mutatedOrEscaped);
                        }
                        break;
                }
            }

            if (parsedNodeLocals is null)
            {
                continue;
            }

            foreach (KeyValuePair<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)> entry in parsedNodeLocals)
            {
                if (mutatedOrEscaped is null || !mutatedOrEscaped.Contains(entry.Key))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_preferPooledDomRule,
                        entry.Value.Decl.Syntax.GetLocation(),
                        entry.Key.Name));
                }
            }
        }
    }

    private static bool IsMutableNodeType(ITypeSymbol? type, WellKnownSymbols symbols, INamedTypeSymbol? xmlNodeBase)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(named, symbols.StxXmlDocumentNode)
            || SymbolEqualityComparer.Default.Equals(named, symbols.StxXmlElementNode)
            || (xmlNodeBase is not null && DerivesFromOrEquals(named, xmlNodeBase));
    }

    private static void CollectEscapedRootLocals(
        IOperation expr,
        Dictionary<ILocalSymbol, (IVariableDeclaratorOperation Decl, INamedTypeSymbol Type)> parsedNodeLocals,
        Dictionary<ILocalSymbol, ILocalSymbol>? aliasToRoot,
        ref HashSet<ILocalSymbol>? mutatedOrEscaped)
    {
        foreach (IOperation descendant in expr.DescendantsAndSelf())
        {
            if (descendant is ILocalReferenceOperation localRef)
            {
                ILocalSymbol root = aliasToRoot is not null && aliasToRoot.TryGetValue(localRef.Local, out ILocalSymbol? resolved)
                    ? resolved
                    : localRef.Local;
                if (parsedNodeLocals.ContainsKey(root))
                {
                    (mutatedOrEscaped ??= [with(SymbolEqualityComparer.Default)]).Add(root);
                }
            }
        }
    }

    private static bool TryFindRootLocal(
        IOperation? op,
        Dictionary<ILocalSymbol, ILocalSymbol>? aliasToRoot,
        out ILocalSymbol? local)
    {
        while (op is not null)
        {
            op = UnwrapConversion(op);
            switch (op)
            {
                case ILocalReferenceOperation localRef:
                    local = aliasToRoot is not null && aliasToRoot.TryGetValue(localRef.Local, out ILocalSymbol? root) ? root : localRef.Local;
                    return true;
                case IPropertyReferenceOperation propRef:
                    op = propRef.Instance;
                    break;
                case IInvocationOperation inv:
                    op = inv.Instance;
                    break;
                case IConditionalAccessOperation cond:
                    op = cond.Operation;
                    break;
                default:
                    local = null;
                    return false;
            }
        }

        local = null;
        return false;
    }

    private static bool IsInlineTypeInfoResolverWrapperHandledByStx2003(
        IObjectCreationOperation creation,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlTypeInfoType,
        INamedTypeSymbol? asyncSeqModeType)
    {
        if (!TryExtractSingleTypeInfoResolverContext(creation, symbols, out _))
        {
            return false;
        }

        IOperation? parent = creation.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        if (parent is not IArgumentOperation { Parent: IInvocationOperation inv }
            || !SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxXmlSerializer))
        {
            return false;
        }

        // Align strictly with CXML2003: do not suppress CXML2001 when CXML2003 skips the overload
        return !HasParameterOfType(inv.TargetMethod, xmlTypeInfoType)
            && !HasParameterOfType(inv.TargetMethod, asyncSeqModeType)
            && !IsAsyncEnumerableMethod(inv.TargetMethod.Name);
    }

    private static bool IsAsyncEnumerableMethod(string name) =>
        string.Equals(name, "SerializeAsyncEnumerable", StringComparison.Ordinal)
        || string.Equals(name, "DeserializeAsyncEnumerable", StringComparison.Ordinal);

    private static bool HasParameterOfType(IMethodSymbol method, INamedTypeSymbol? targetType)
    {
        if (targetType is null)
        {
            return false;
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (DerivesFromOrEquals(param.Type as INamedTypeSymbol, targetType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractSingleTypeInfoResolverContext(IOperation op, WellKnownSymbols symbols, out IOperation? contextExpr)
    {
        if (op is IObjectCreationOperation creation
            && SymbolEqualityComparer.Default.Equals(creation.Type, symbols.StxXmlSerializerOptions)
            && creation.Arguments.Length == 0
            && creation.Initializer is { Initializers.Length: 1 }
            && creation.Initializer.Initializers[0] is ISimpleAssignmentOperation assign
            && assign.Target is IPropertyReferenceOperation propRef
            && string.Equals(propRef.Property.Name, "TypeInfoResolver", StringComparison.Ordinal)
            && symbols.StxXmlSerializerContext is not null)
        {
            IOperation rhs = UnwrapConversion(assign.Value);
            if (rhs.Type is INamedTypeSymbol rhsType && DerivesFromOrEquals(rhsType, symbols.StxXmlSerializerContext))
            {
                contextExpr = rhs;
                return true;
            }
        }

        contextExpr = null;
        return false;
    }

    private static bool IsSerializerDataMethod(string name) =>
        string.Equals(name, "Serialize", StringComparison.Ordinal)
        || string.Equals(name, "SerializeToUtf8Bytes", StringComparison.Ordinal)
        || string.Equals(name, "SerializeToNode", StringComparison.Ordinal)
        || string.Equals(name, "Deserialize", StringComparison.Ordinal)
        || string.Equals(name, "SerializeAsync", StringComparison.Ordinal)
        || string.Equals(name, "DeserializeAsync", StringComparison.Ordinal)
        || string.Equals(name, "SerializeAsyncEnumerable", StringComparison.Ordinal)
        || string.Equals(name, "DeserializeAsyncEnumerable", StringComparison.Ordinal);

    private static ITypeSymbol? ExtractSerializedType(IInvocationOperation invocation)
    {
        if (invocation.TargetMethod.TypeArguments.Length == 1)
        {
            return invocation.TargetMethod.TypeArguments[0];
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (UnwrapConversion(arg.Value) is ITypeOfOperation typeOfOp)
            {
                return typeOfOp.TypeOperand;
            }
        }

        return null;
    }

    private static bool IsUtf8EncodingExpression(IOperation? op, INamedTypeSymbol encodingType) =>
        op is IPropertyReferenceOperation propRef
        && string.Equals(propRef.Property.Name, "UTF8", StringComparison.Ordinal)
        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, encodingType);

    private static bool IsUtf8GetStringSingleArgCall(IOperation op, INamedTypeSymbol encodingType)
    {
        if (op is not IInvocationOperation inv
            || !string.Equals(inv.TargetMethod.Name, "GetString", StringComparison.Ordinal)
            || inv.Arguments.Length != 1
            || !DerivesFromOrEquals(inv.TargetMethod.ContainingType, encodingType)
            || !IsUtf8EncodingExpression(inv.Instance, encodingType))
        {
            return false;
        }

        ITypeSymbol? argType = UnwrapConversion(inv.Arguments[0].Value).Type;
        return argType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            || (argType is INamedTypeSymbol { Name: "ReadOnlySpan" or "Span", TypeArguments.Length: 1 } spanType
                && spanType.TypeArguments[0].SpecialType == SpecialType.System_Byte);
    }

    private static bool IsOrdinalStringComparison(IOperation op) =>
        UnwrapConversion(op) is IFieldReferenceOperation fieldRef
        && fieldRef.Field.ContainingType.TypeKind == TypeKind.Enum
        && string.Equals(fieldRef.Field.ContainingType.Name, "StringComparison", StringComparison.Ordinal)
        && string.Equals(fieldRef.Field.Name, "Ordinal", StringComparison.Ordinal);

    internal static bool IsOneTimeStaticOrLazyInitializer(
        SyntaxNode node,
        ISymbol? containingSymbol,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken)
    {
        return IsNodeInOneTimeStaticOrLazyInitializer(node, containingSymbol, semanticModel, visited: null, cancellationToken);
    }

    private static bool IsNodeInOneTimeStaticOrLazyInitializer(
        SyntaxNode node,
        ISymbol? containingSymbol,
        SemanticModel? semanticModel,
        HashSet<IMethodSymbol>? visited,
        CancellationToken cancellationToken)
    {
        if (IsDirectOneTimeStaticOrLazyContext(node, semanticModel, cancellationToken, out bool reachedMethodBoundary))
        {
            return true;
        }

        if (reachedMethodBoundary
            && containingSymbol is IMethodSymbol
            {
                MethodKind: MethodKind.Ordinary,
                IsStatic: true,
                DeclaredAccessibility: Accessibility.Private,
                ContainingType: not null,
            } helperMethod)
        {
            return AreAllReferencesInOneTimeStaticOrLazyInitializers(helperMethod, semanticModel, visited, cancellationToken);
        }

        return false;
    }

    private static bool IsDirectOneTimeStaticOrLazyContext(
        SyntaxNode node,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken,
        out bool reachedMethodBoundary)
    {
        reachedMethodBoundary = false;
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return false;
            }

            if (cur is MethodDeclarationSyntax or ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax })
            {
                reachedMethodBoundary = true;
                return false;
            }

            if (cur is AccessorDeclarationSyntax or ArrowExpressionClauseSyntax or LocalFunctionStatementSyntax)
            {
                return false;
            }

            if (cur is AnonymousFunctionExpressionSyntax anonFn)
            {
                if (semanticModel is null)
                {
                    return false;
                }

                if (TryMatchLazyFactoryArgument(anonFn, semanticModel, cancellationToken, out bool isEnsureInitializedOnStaticField, out SyntaxNode? lazyCreationSyntax))
                {
                    if (isEnsureInitializedOnStaticField)
                    {
                        return true;
                    }

                    if (lazyCreationSyntax is not null)
                    {
                        cur = lazyCreationSyntax;
                        continue;
                    }
                }

                return false;
            }

            if (cur is ConstructorDeclarationSyntax ctor)
            {
                return ctor.Modifiers.Any(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword);
            }

            if (cur is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: FieldDeclarationSyntax fieldDecl } } })
            {
                return fieldDecl.Modifiers.Any(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword);
            }

            if (cur is EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax propDecl })
            {
                return propDecl.Modifiers.Any(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword);
            }
        }

        return false;
    }

    private static bool AreAllReferencesInOneTimeStaticOrLazyInitializers(
        IMethodSymbol method,
        SemanticModel? preferredModel,
        HashSet<IMethodSymbol>? visited,
        CancellationToken cancellationToken)
    {
        if (preferredModel is null)
        {
            return false;
        }

        IMethodSymbol methodDef = method.OriginalDefinition;
        visited ??= [with(SymbolEqualityComparer.Default)];
        if (!visited.Add(methodDef))
        {
            return false;
        }

        int referenceCount = 0;
        foreach (SyntaxReference syntaxRef in method.ContainingType.DeclaringSyntaxReferences)
        {
            SyntaxNode typeSyntax = syntaxRef.GetSyntax(cancellationToken);
            if (!ReferenceEquals(preferredModel.SyntaxTree, typeSyntax.SyntaxTree))
            {
                return false;
            }

            SemanticModel model = preferredModel;

            foreach (SimpleNameSyntax id in typeSyntax.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (!string.Equals(id.Identifier.ValueText, method.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                SymbolInfo symInfo = model.GetSymbolInfo(id, cancellationToken);
                if (symInfo.Symbol is not IMethodSymbol referencedMethod)
                {
                    if (symInfo.CandidateReason == CandidateReason.MemberGroup && symInfo.CandidateSymbols.Contains(methodDef, SymbolEqualityComparer.Default))
                    {
                        return false;
                    }

                    continue;
                }

                if (!SymbolEqualityComparer.Default.Equals(referencedMethod.OriginalDefinition, methodDef))
                {
                    continue;
                }

                if (id.Ancestors().Any(static a => a is InvocationExpressionSyntax inv
                    && inv.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }))
                {
                    continue;
                }

                referenceCount++;
                SyntaxNode useNode = id.Parent is MemberAccessExpressionSyntax ma && ReferenceEquals(ma.Name, id)
                    ? ma
                    : id;

                if (useNode.Parent is InvocationExpressionSyntax invocation && ReferenceEquals(invocation.Expression, useNode))
                {
                    ISymbol? enclosing = model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken);
                    if (!IsNodeInOneTimeStaticOrLazyInitializer(invocation, enclosing, model, visited, cancellationToken))
                    {
                        return false;
                    }
                }
                else if (TryMatchLazyFactoryArgument(useNode, model, cancellationToken, out bool isEnsureInitializedOnStaticField, out SyntaxNode? lazyCreationSyntax))
                {
                    if (!isEnsureInitializedOnStaticField)
                    {
                        if (lazyCreationSyntax is null)
                        {
                            return false;
                        }

                        ISymbol? enclosing = model.GetEnclosingSymbol(lazyCreationSyntax.SpanStart, cancellationToken);
                        if (!IsNodeInOneTimeStaticOrLazyInitializer(lazyCreationSyntax, enclosing, model, visited, cancellationToken))
                        {
                            return false;
                        }
                    }
                }
                else
                {
                    return false;
                }
            }
        }

        return referenceCount > 0;
    }

    private static bool TryMatchLazyFactoryArgument(
        SyntaxNode exprNode,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out bool isEnsureInitializedOnStaticField,
        out SyntaxNode? lazyCreationSyntax)
    {
        isEnsureInitializedOnStaticField = false;
        lazyCreationSyntax = null;

        SyntaxNode current = exprNode;
        while (current.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
        {
            current = current.Parent;
        }

        if (current.Parent is not ArgumentSyntax argSyntax)
        {
            return false;
        }

        IOperation? argOp = semanticModel.GetOperation(argSyntax, cancellationToken);
        if (argOp is not IArgumentOperation argument)
        {
            return false;
        }

        if (argument.Parameter is not { Type: INamedTypeSymbol { Arity: 1, Name: "Func" } paramType }
            || !IsExactNamespace(paramType.ContainingNamespace, "System"))
        {
            return false;
        }

        if (argument.Parent is IObjectCreationOperation { Type: INamedTypeSymbol { Arity: 1, Name: "Lazy" } lazyType } creation
            && IsExactNamespace(lazyType.ContainingNamespace, "System"))
        {
            lazyCreationSyntax = creation.Syntax;
            return true;
        }

        if (argument.Parent is IInvocationOperation
            {
                TargetMethod:
                {
                    Name: "EnsureInitialized",
                    ContainingType: { Name: "LazyInitializer" } initType,
                },
                Arguments.Length: >= 2,
            } invocation
            && IsExactNamespace(initType.ContainingNamespace, "System.Threading"))
        {
            foreach (IArgumentOperation candidate in invocation.Arguments)
            {
                if (candidate.Parameter?.Ordinal == 0
                    || string.Equals(candidate.Parameter?.Name, "target", StringComparison.Ordinal))
                {
                    if (UnwrapConversion(candidate.Value) is IFieldReferenceOperation { Field.IsStatic: true })
                    {
                        isEnsureInitializedOnStaticField = true;
                        return true;
                    }

                    break;
                }
            }
        }

        return false;
    }

    private static bool IsExactNamespace(INamespaceSymbol? ns, string fullName)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        if (string.Equals(fullName, "System", StringComparison.Ordinal))
        {
            return string.Equals(ns.Name, "System", StringComparison.Ordinal)
                && ns.ContainingNamespace.IsGlobalNamespace;
        }

        if (string.Equals(fullName, "System.Threading", StringComparison.Ordinal))
        {
            return string.Equals(ns.Name, "Threading", StringComparison.Ordinal)
                && string.Equals(ns.ContainingNamespace.Name, "System", StringComparison.Ordinal)
                && ns.ContainingNamespace.ContainingNamespace.IsGlobalNamespace;
        }

        return string.Equals(ns.ToDisplayString(), fullName, StringComparison.Ordinal);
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

    private static bool IsConstantNull(IOperation op) =>
        op.ConstantValue is { HasValue: true, Value: null };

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
