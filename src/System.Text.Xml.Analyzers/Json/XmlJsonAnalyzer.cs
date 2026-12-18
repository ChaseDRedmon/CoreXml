using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Json;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlJsonAnalyzer : DiagnosticAnalyzer
{
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";
    public const string TargetTypeFullNameProperty = "TargetTypeFullName";
    public const string TargetTypeShortNameProperty = "TargetTypeShortName";
    public const string CanHoistProperty = "CanHoist";

    private static readonly DiagnosticDescriptor s_uncachedTranscoderRule = new(
        DiagnosticIds.UncachedXmlJsonTranscoder,
        "Cache and reuse XmlJsonTranscoder and FhirDirectoryBridge instances",
        "'{0}' should be cached and reused (e.g., static readonly or singleton) instead of reconstructed per call or inside loops",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedXmlJsonTranscoder));

    private static readonly DiagnosticDescriptor s_invalidTranscodeOptionsRule = new(
        DiagnosticIds.InvalidXmlJsonTranscodeOptions,
        "Invalid XmlJsonTranscodeOptions configuration",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidXmlJsonTranscodeOptions));

    private static readonly DiagnosticDescriptor s_preferFromContextRule = new(
        DiagnosticIds.PreferXmlJsonFromContext,
        "Prefer XmlJsonTranscoder.FromContext over FromOptions when XmlSerializerContext is available",
        "Use 'XmlJsonTranscoder.FromContext<{0}>({1}.Default)' instead of reflection-based 'FromOptions<{0}>'",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferXmlJsonFromContext));

    private static readonly DiagnosticDescriptor s_unsupportedMetadataModelRule = new(
        DiagnosticIds.UnsupportedXmlJsonMetadataModel,
        "Unsupported or incomplete model configuration for XmlJsonTranscoder",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsupportedXmlJsonMetadataModel));

    private static readonly DiagnosticDescriptor s_avoidPocoRoundTripRule = new(
        DiagnosticIds.AvoidXmlJsonRoundTripThroughPoco,
        "Consider streaming XmlJsonTranscoder instead of deserializing and re-serializing POCO",
        "Consider streaming 'XmlJsonTranscoder' instead of deserializing '{0}' only to re-serialize it between XML and JSON",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.AvoidXmlJsonRoundTripThroughPoco));

    private static readonly DiagnosticDescriptor s_migrateNewtonsoftRule = new(
        DiagnosticIds.MigrateNewtonsoftXmlJsonConversion,
        "Migrate Newtonsoft.Json XML/JSON conversion to streaming System.Text.Xml.Json",
        "Consider migrating 'JsonConvert.{0}' to streaming UTF-8 'XmlJsonTranscoder' (configurable AttributePrefix/TextKey, zero DOM allocation)",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateNewtonsoftXmlJsonConversion));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_uncachedTranscoderRule,
        s_invalidTranscodeOptionsRule,
        s_preferFromContextRule,
        s_unsupportedMetadataModelRule,
        s_avoidPocoRoundTripRule,
        s_migrateNewtonsoftRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? transcodeOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Json.XmlJsonTranscodeOptions");
            INamedTypeSymbol? jsonSerializerType = startContext.Compilation.GetTypeByMetadataName("System.Text.Json.JsonSerializer");
            INamedTypeSymbol? newtonsoftJsonConvert = startContext.Compilation.GetTypeByMetadataName("Newtonsoft.Json.JsonConvert");

            bool hasXmlJson = symbols.StxXmlJsonTranscoder is not null || symbols.StxFhirDirectoryBridge is not null;
            if (!hasXmlJson && newtonsoftJsonConvert is null)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = hasXmlJson
                ? XmlSerializerContextIndex.Build(startContext.Compilation, symbols)
                : XmlSerializerContextIndex.Empty;
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(ctx, symbols, contextIndex, isAotOrTrimmed, hasXmlJson, transcodeOptionsType, newtonsoftJsonConvert),
                OperationKind.Invocation);

            if (hasXmlJson)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeObjectCreation(ctx, symbols, transcodeOptionsType),
                    OperationKind.ObjectCreation);

                if (symbols.StxXmlSerializer is not null && jsonSerializerType is not null)
                {
                    startContext.RegisterOperationBlockAction(
                        ctx => AnalyzePocoRoundTrips(ctx, symbols.StxXmlSerializer, jsonSerializerType));
                }
            }
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? transcodeOptionsType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // STX4041: Validate standalone XmlJsonTranscodeOptions literals
        if (transcodeOptionsType is not null && SymbolEqualityComparer.Default.Equals(createdType, transcodeOptionsType))
        {
            ValidateTranscodeOptionsBase(context, creation);
            return;
        }

        bool isTranscoderCtor = symbols.StxXmlJsonTranscoder is not null
            && SymbolEqualityComparer.Default.Equals(createdType, symbols.StxXmlJsonTranscoder);
        bool isFhirBridgeCtor = symbols.StxFhirDirectoryBridge is not null
            && SymbolEqualityComparer.Default.Equals(createdType, symbols.StxFhirDirectoryBridge);

        if (!isTranscoderCtor && !isFhirBridgeCtor)
        {
            return;
        }

        // STX4040: Uncached transcoder/bridge inside loops or methods
        if (IsUncachedHotConstruction(creation))
        {
            bool canHoist = CanHoistExpression(creation);
            ImmutableDictionary<string, string?> props = canHoist
                ? ImmutableDictionary<string, string?>.Empty.Add(CanHoistProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedTranscoderRule,
                creation.Syntax.GetLocation(),
                props,
                createdType.Name));
        }

        // STX4041: Mode-specific options constraints
        if (creation.Arguments.Length == 1
            && transcodeOptionsType is not null
            && UnwrapConversion(creation.Arguments[0].Value) is IObjectCreationOperation optsCreation
            && SymbolEqualityComparer.Default.Equals(optsCreation.Type, transcodeOptionsType))
        {
            ValidateModeSpecificOptions(context, optsCreation, isFhirMode: isFhirBridgeCtor, isConventionMode: isTranscoderCtor);
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        bool hasXmlJson,
        INamedTypeSymbol? transcodeOptionsType,
        INamedTypeSymbol? newtonsoftJsonConvert)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX4045: Newtonsoft.Json.JsonConvert.SerializeXmlNode / DeserializeXmlNode / SerializeXNode / DeserializeXNode
        if (newtonsoftJsonConvert is not null
            && SymbolEqualityComparer.Default.Equals(containing, newtonsoftJsonConvert)
            && method.Name is "SerializeXmlNode" or "DeserializeXmlNode" or "SerializeXNode" or "DeserializeXNode")
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateNewtonsoftRule,
                invocation.Syntax.GetLocation(),
                method.Name));
            return;
        }

        if (!hasXmlJson
            || symbols.StxXmlJsonTranscoder is null
            || !SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlJsonTranscoder))
        {
            return;
        }

        bool isFactory = method.Name is "FromContext" or "FromMetadata" or "FromOptions" or "ForFhirR4Directory";
        if (!isFactory)
        {
            return;
        }

        // STX4040: Uncached factory call inside loops or methods
        if (IsUncachedHotConstruction(invocation))
        {
            bool canHoist = CanHoistExpression(invocation);
            ImmutableDictionary<string, string?> props = canHoist
                ? ImmutableDictionary<string, string?>.Empty.Add(CanHoistProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedTranscoderRule,
                invocation.Syntax.GetLocation(),
                props,
                $"XmlJsonTranscoder.{method.Name}"));
        }

        // STX4041: FHIR mode constraints on ForFhirR4Directory(options)
        if (string.Equals(method.Name, "ForFhirR4Directory", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && transcodeOptionsType is not null
            && UnwrapConversion(invocation.Arguments[0].Value) is IObjectCreationOperation fhirOpts
            && SymbolEqualityComparer.Default.Equals(fhirOpts.Type, transcodeOptionsType))
        {
            ValidateModeSpecificOptions(context, fhirOpts, isFhirMode: true, isConventionMode: false);
            return;
        }

        // STX4042 & STX4043 on FromOptions<T>
        if (string.Equals(method.Name, "FromOptions", StringComparison.Ordinal)
            && method.TypeArguments.Length == 1)
        {
            ITypeSymbol targetType = method.TypeArguments[0];
            if (targetType.TypeKind == TypeKind.TypeParameter)
            {
                return;
            }

            CheckUnsupportedModelFeatures(context, targetType, invocation.Syntax.GetLocation());

            INamedTypeSymbol? matchingContext = contextIndex.FindUniqueContextForType(XmlSerializerContextIndex.UnwrapNullable(targetType));
            if (matchingContext is not null)
            {
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props[ContextTypeFullNameProperty] = matchingContext.ToDisplayString();
                props[ContextTypeShortNameProperty] = matchingContext.Name;

                DiagnosticSeverity severity = isAotOrTrimmed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferFromContextRule,
                    invocation.Syntax.GetLocation(),
                    severity,
                    additionalLocations: null,
                    properties: props.ToImmutable(),
                    targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    matchingContext.Name));
            }

            return;
        }

        // STX4043 on FromContext<T>(context, options)
        if (string.Equals(method.Name, "FromContext", StringComparison.Ordinal)
            && method.TypeArguments.Length == 1
            && invocation.Arguments.Length >= 1)
        {
            ITypeSymbol targetType = method.TypeArguments[0];
            if (targetType.TypeKind == TypeKind.TypeParameter)
            {
                return;
            }

            CheckUnsupportedModelFeatures(context, targetType, invocation.Syntax.GetLocation());

            if (UnwrapConversion(invocation.Arguments[0].Value).Type is INamedTypeSymbol ctxType
                && contextIndex.IsKnownGeneratedContext(ctxType)
                && !contextIndex.IsTypeRegisteredOrBuiltIn(ctxType, targetType))
            {
                ITypeSymbol unwrapped = XmlSerializerContextIndex.UnwrapNullable(targetType);
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props[ContextTypeFullNameProperty] = ctxType.ToDisplayString();
                props[TargetTypeFullNameProperty] = unwrapped.ToDisplayString();
                props[TargetTypeShortNameProperty] = unwrapped.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedMetadataModelRule,
                    invocation.Syntax.GetLocation(),
                    props.ToImmutable(),
                    $"Root type '{unwrapped.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not registered via [XmlSerializable] on '{ctxType.Name}'"));
            }

            return;
        }

        // STX4043 on FromMetadata(root, resolver: null) when root XmlTypeInfo<T> has nested complex properties
        if (string.Equals(method.Name, "FromMetadata", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 2)
        {
            IArgumentOperation resolverArg = invocation.Arguments[1];
            bool resolverIsNull = resolverArg.ArgumentKind == ArgumentKind.DefaultValue
                || resolverArg.Value.ConstantValue is { HasValue: true, Value: null };

            if (resolverIsNull
                && UnwrapImplicitConversion(invocation.Arguments[0].Value).Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } typeInfoSym
                && string.Equals(typeInfoSym.OriginalDefinition.ToDisplayString(), "System.Text.Xml.Serialization.Metadata.XmlTypeInfo<T>", StringComparison.Ordinal)
                && HasNestedComplexProperty(typeInfoSym.TypeArguments[0]))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedMetadataModelRule,
                    invocation.Syntax.GetLocation(),
                    $"XmlJsonTranscoder.FromMetadata on '{typeInfoSym.TypeArguments[0].Name}' omits a resolver, but the type has nested complex properties that require an IXmlTypeInfoResolver"));
            }
        }
    }

    private static void ValidateTranscodeOptionsBase(OperationAnalysisContext context, IObjectCreationOperation creation)
    {
        if (creation.Initializer is null)
        {
            return;
        }

        string attrPrefix = "@";
        Location? attrPrefixLoc = null;
        string textKey = "#text";
        Location? textKeyLoc = null;

        foreach (IOperation init in creation.Initializer.Initializers)
        {
            if (init is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
            {
                continue;
            }

            switch (propRef.Property.Name)
            {
                case "AttributePrefix":
                    if (assign.Value.ConstantValue is { HasValue: true, Value: string ap })
                    {
                        attrPrefix = ap;
                        attrPrefixLoc = assign.Syntax.GetLocation();
                        if (ap.Length == 0 || IsJsonNameStart(ap[0]))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_invalidTranscodeOptionsRule,
                                attrPrefixLoc,
                                "XmlJsonTranscodeOptions.AttributePrefix must be non-empty and cannot start with an XML name-start character"));
                        }
                    }
                    else if (assign.Value.ConstantValue is { HasValue: true, Value: null })
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.AttributePrefix cannot be null"));
                    }
                    break;

                case "TextKey":
                    if (assign.Value.ConstantValue is { HasValue: true, Value: string tk })
                    {
                        textKey = tk;
                        textKeyLoc = assign.Syntax.GetLocation();
                        if (tk.Length == 0 || IsJsonNameStart(tk[0]))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_invalidTranscodeOptionsRule,
                                textKeyLoc,
                                "XmlJsonTranscodeOptions.TextKey must be non-empty and cannot start with an XML name-start character"));
                        }
                    }
                    else if (assign.Value.ConstantValue is { HasValue: true, Value: null })
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.TextKey cannot be null"));
                    }
                    break;

                case "MaxDepth":
                    if (TryGetConstantInt(assign.Value, out int depth) && (depth <= 0 || depth > 4096))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.MaxDepth must be between 1 and 4096"));
                    }
                    break;

                case "MaxAttributes":
                    if (TryGetConstantInt(assign.Value, out int attrs) && (attrs < 0 || attrs > 65535))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.MaxAttributes must be between 0 and 65535"));
                    }
                    break;

                case "MaxTokenBytes":
                    if (TryGetConstantInt(assign.Value, out int tokBytes) && (tokBytes <= 0 || tokBytes > 128 * 1024 * 1024))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.MaxTokenBytes must be between 1 and 134217728"));
                    }
                    break;

                case "MaxBufferedBytes":
                    if (TryGetConstantInt(assign.Value, out int bufBytes) && (bufBytes <= 0 || bufBytes > 128 * 1024 * 1024))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.MaxBufferedBytes must be between 1 and 134217728"));
                    }
                    break;

                case "MaxDocumentBytes":
                    if (TryGetConstantLong(assign.Value, out long docBytes) && docBytes <= 0)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidTranscodeOptionsRule,
                            assign.Syntax.GetLocation(),
                            "XmlJsonTranscodeOptions.MaxDocumentBytes must be greater than 0"));
                    }
                    break;
            }
        }

        if (attrPrefix.Length > 0 && textKey.Length > 0 && textKey.StartsWith(attrPrefix, StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidTranscodeOptionsRule,
                textKeyLoc ?? attrPrefixLoc ?? creation.Syntax.GetLocation(),
                "XmlJsonTranscodeOptions.TextKey cannot start with AttributePrefix"));
        }
    }

    private static void ValidateModeSpecificOptions(
        OperationAnalysisContext context,
        IObjectCreationOperation optsCreation,
        bool isFhirMode,
        bool isConventionMode)
    {
        if (optsCreation.Initializer is null)
        {
            return;
        }

        foreach (IOperation init in optsCreation.Initializer.Initializers)
        {
            if (init is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
            {
                continue;
            }

            if (string.Equals(propRef.Property.Name, "PropertyNamingPolicy", StringComparison.Ordinal)
                && (isConventionMode || isFhirMode)
                && assign.Value.ConstantValue is not { HasValue: true, Value: null })
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidTranscodeOptionsRule,
                    assign.Syntax.GetLocation(),
                    "XmlJsonTranscodeOptions.PropertyNamingPolicy is not supported in convention or FHIR R4 directory mode"));
            }

            if (!isFhirMode)
            {
                continue;
            }

            if (string.Equals(propRef.Property.Name, "AttributePrefix", StringComparison.Ordinal)
                && assign.Value.ConstantValue is { HasValue: true, Value: string ap }
                && ap.Length > 0
                && !IsJsonNameStart(ap[0])
                && !string.Equals(ap, "@", StringComparison.Ordinal))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidTranscodeOptionsRule,
                    assign.Syntax.GetLocation(),
                    "FHIR R4 directory mode requires the default AttributePrefix \"@\""));
            }

            if (string.Equals(propRef.Property.Name, "TextKey", StringComparison.Ordinal)
                && assign.Value.ConstantValue is { HasValue: true, Value: string tk }
                && tk.Length > 0
                && !IsJsonNameStart(tk[0])
                && !string.Equals(tk, "#text", StringComparison.Ordinal))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidTranscodeOptionsRule,
                    assign.Syntax.GetLocation(),
                    "FHIR R4 directory mode requires the default TextKey \"#text\""));
            }

            if (string.Equals(propRef.Property.Name, "MaxDepth", StringComparison.Ordinal)
                && TryGetConstantInt(assign.Value, out int depth)
                && depth > 128 && depth <= 4096)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidTranscodeOptionsRule,
                    assign.Syntax.GetLocation(),
                    "FHIR R4 directory mode requires MaxDepth <= 128"));
            }
        }
    }

    private static void CheckUnsupportedModelFeatures(OperationAnalysisContext context, ITypeSymbol targetType, Location location)
    {
        if (targetType is not INamedTypeSymbol named)
        {
            return;
        }

        // Check type-level attributes: [XmlDerivedType], [XmlInclude], [XmlConverter]
        foreach (AttributeData attr in named.GetAttributes())
        {
            string? attrName = attr.AttributeClass?.ToDisplayString();
            if (attrName is "System.Text.Xml.Serialization.XmlDerivedTypeAttribute"
                or "System.Text.Xml.Serialization.XmlIncludeAttribute"
                or "System.Text.Xml.Serialization.XmlConverterAttribute")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedMetadataModelRule,
                    location,
                    $"Model '{named.Name}' uses [{attr.AttributeClass!.Name}], which is not supported by structural XmlJsonTranscoder"));
                return;
            }
        }

        // Check serialization callback interfaces
        foreach (INamedTypeSymbol iface in named.AllInterfaces)
        {
            string ifaceName = iface.ToDisplayString();
            if (ifaceName is "System.Text.Xml.Serialization.IXmlOnSerializing"
                or "System.Text.Xml.Serialization.IXmlOnSerialized"
                or "System.Text.Xml.Serialization.IXmlOnDeserializing"
                or "System.Text.Xml.Serialization.IXmlOnDeserialized")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedMetadataModelRule,
                    location,
                    $"Model '{named.Name}' implements '{iface.Name}', which is not invoked by structural XmlJsonTranscoder"));
                return;
            }
        }

        // Check member-level dictionaries, [XmlExtensionData], and [XmlConverter]
        foreach (ISymbol member in named.GetMembers())
        {
            if (member is not IPropertySymbol prop || prop.IsStatic)
            {
                continue;
            }

            foreach (AttributeData attr in prop.GetAttributes())
            {
                string? attrName = attr.AttributeClass?.ToDisplayString();
                if (attrName is "System.Text.Xml.Serialization.XmlExtensionDataAttribute"
                    or "System.Text.Xml.Serialization.XmlConverterAttribute")
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedMetadataModelRule,
                        location,
                        $"Property '{named.Name}.{prop.Name}' uses [{attr.AttributeClass!.Name}], which is not supported by structural XmlJsonTranscoder"));
                    return;
                }
            }

            if (IsDictionaryType(prop.Type))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedMetadataModelRule,
                    location,
                    $"Property '{named.Name}.{prop.Name}' is a dictionary type, which is not supported by structural XmlJsonTranscoder"));
                return;
            }
        }
    }

    private static void AnalyzePocoRoundTrips(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol stxXmlSerializer,
        INamedTypeSymbol jsonSerializerType)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            foreach (IOperation op in block.DescendantsAndSelf())
            {
                if (op is not IBlockOperation blockOp)
                {
                    continue;
                }

                ImmutableArray<IOperation> stmts = blockOp.Operations;
                for (int i = 0; i + 1 < stmts.Length; i++)
                {
                    if (stmts[i] is not IVariableDeclarationGroupOperation { Declarations.Length: 1 } declGroup
                        || declGroup.Declarations[0].Declarators.Length != 1)
                    {
                        continue;
                    }

                    IVariableDeclaratorOperation declarator = declGroup.Declarations[0].Declarators[0];
                    if (declarator.Initializer?.Value is null)
                    {
                        continue;
                    }

                    IOperation initUnwrapped = UnwrapAwaitAndConversion(declarator.Initializer.Value);
                    if (initUnwrapped is not IInvocationOperation deserCall)
                    {
                        continue;
                    }

                    bool isXmlDeser = SymbolEqualityComparer.Default.Equals(deserCall.TargetMethod.ContainingType, stxXmlSerializer)
                        && deserCall.TargetMethod.Name is "Deserialize" or "DeserializeAsync";
                    bool isJsonDeser = SymbolEqualityComparer.Default.Equals(deserCall.TargetMethod.ContainingType, jsonSerializerType)
                        && deserCall.TargetMethod.Name is "Deserialize" or "DeserializeAsync";

                    if (!isXmlDeser && !isJsonDeser)
                    {
                        continue;
                    }

                    ILocalSymbol local = declarator.Symbol;
                    ILocalReferenceOperation? singleRef = FindSingleLocalReference(local, block);
                    if (singleRef is null || !stmts[i + 1].Syntax.Span.Contains(singleRef.Syntax.Span))
                    {
                        continue;
                    }

                    IOperation? argOp = singleRef.Parent;
                    while (argOp is IConversionOperation)
                    {
                        argOp = argOp.Parent;
                    }

                    if (argOp is not IArgumentOperation { Parent: IInvocationOperation serCall })
                    {
                        continue;
                    }

                    bool isOppositeSer = isXmlDeser
                        ? SymbolEqualityComparer.Default.Equals(serCall.TargetMethod.ContainingType, jsonSerializerType)
                            && serCall.TargetMethod.Name is "Serialize" or "SerializeAsync" or "SerializeToUtf8Bytes"
                        : SymbolEqualityComparer.Default.Equals(serCall.TargetMethod.ContainingType, stxXmlSerializer)
                            && serCall.TargetMethod.Name is "Serialize" or "SerializeAsync" or "SerializeToUtf8Bytes";

                    if (isOppositeSer)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_avoidPocoRoundTripRule,
                            stmts[i].Syntax.GetLocation(),
                            local.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                    }
                }
            }
        }
    }

    private static bool IsUncachedHotConstruction(IOperation op)
    {
        // Static constructors, field initializers, and property initializers are already cached / one-time
        for (SyntaxNode? cur = op.Syntax.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is FieldDeclarationSyntax
                || (cur is ConstructorDeclarationSyntax ctor && ctor.Modifiers.Any(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword)))
            {
                return false;
            }

            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (cur is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
            {
                // Report inside methods/lambdas unless returning a newly configured singleton from a factory or DI AddSingleton lambda
                if (cur is AnonymousFunctionExpressionSyntax anon
                    && anon.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax inv } }
                    && GetInvokedMethodName(inv.Expression) is { } methodName
                    && methodName.IndexOf("AddSingleton", StringComparison.Ordinal) >= 0)
                {
                    return false;
                }

                return true;
            }
        }

        return false;
    }

    private static string? GetInvokedMethodName(ExpressionSyntax expr) => expr switch
    {
        MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
        SimpleNameSyntax simpleName => simpleName.Identifier.ValueText,
        MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool CanHoistExpression(IOperation op)
    {
        // Only offer static readonly hoist when inside a concrete class/struct method and expression references no locals/parameters/instance members
        if (op.Syntax.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not (ClassDeclarationSyntax or StructDeclarationSyntax))
        {
            return false;
        }

        if (op.Syntax.FirstAncestorOrSelf<MethodDeclarationSyntax>() is null)
        {
            return false;
        }

        foreach (IOperation child in op.DescendantsAndSelf())
        {
            if (child is ILocalReferenceOperation
                or IParameterReferenceOperation
                or IInstanceReferenceOperation
                or IAwaitOperation
                or IAnonymousFunctionOperation)
            {
                return false;
            }

            if (ContainsMethodTypeParameter(child.Type))
            {
                return false;
            }

            if (child is IInvocationOperation childInv)
            {
                foreach (ITypeSymbol ta in childInv.TargetMethod.TypeArguments)
                {
                    if (ContainsMethodTypeParameter(ta))
                    {
                        return false;
                    }
                }
            }

            if (child is ITypeOfOperation typeOfOp && ContainsMethodTypeParameter(typeOfOp.TypeOperand))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJsonNameStart(char c) =>
        c >= 128 || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == ':';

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

    private static bool HasNestedComplexProperty(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IPropertySymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public } prop)
            {
                bool ignored = false;
                foreach (AttributeData attr in prop.GetAttributes())
                {
                    if (string.Equals(attr.AttributeClass?.ToDisplayString(), "System.Text.Xml.Serialization.XmlIgnoreAttribute", StringComparison.Ordinal))
                    {
                        ignored = true;
                        break;
                    }
                }

                if (ignored)
                {
                    continue;
                }

                if (IsComplexSchemaType(prop.Type))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsComplexSchemaType(ITypeSymbol type)
    {
        ITypeSymbol unwrapped = XmlSerializerContextIndex.UnwrapNullable(type);
        if (XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(unwrapped))
        {
            return false;
        }

        if (unwrapped is IArrayTypeSymbol arr)
        {
            return IsComplexSchemaType(arr.ElementType);
        }

        if (unwrapped is INamedTypeSymbol { IsGenericType: true } generic && XmlSerializerContextIndex.IsCollectionType(generic))
        {
            foreach (ITypeSymbol arg in generic.TypeArguments)
            {
                if (IsComplexSchemaType(arg))
                {
                    return true;
                }
            }

            return false;
        }

        return true;
    }

    private static bool IsDictionaryType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        string orig = named.OriginalDefinition.ToDisplayString();
        if (orig is "System.Collections.IDictionary"
            or "System.Collections.Generic.IDictionary<TKey, TValue>"
            or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"
            or "System.Collections.Generic.Dictionary<TKey, TValue>")
        {
            return true;
        }

        foreach (INamedTypeSymbol iface in named.AllInterfaces)
        {
            string ifaceName = iface.OriginalDefinition.ToDisplayString();
            if (ifaceName is "System.Collections.IDictionary"
                or "System.Collections.Generic.IDictionary<TKey, TValue>")
            {
                return true;
            }
        }

        return false;
    }

    private static ILocalReferenceOperation? FindSingleLocalReference(ILocalSymbol local, IOperation root)
    {
        ILocalReferenceOperation? found = null;
        foreach (IOperation op in root.Descendants())
        {
            if (op is ILocalReferenceOperation localRef
                && SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                if (found is not null)
                {
                    return null;
                }

                found = localRef;
            }
        }

        return found;
    }

    private static bool TryGetConstantInt(IOperation op, out int value)
    {
        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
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

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static IOperation UnwrapImplicitConversion(IOperation op)
    {
        while (op is IConversionOperation { IsImplicit: true } conv)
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
