using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.CatalogsAndLinking;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CatalogsLinkingDtdAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string FixKindHoistCatalog = "HoistCatalog";
    public const string FixKindUnwrapXmlDocumentParse = "UnwrapXmlDocumentParse";
    public const string FixKindPassUtf8Bytes = "PassUtf8Bytes";
    public const string AppendSpanProperty = "AppendSpan";

    private static readonly ImmutableHashSet<string> s_unsafeAllowFlags = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "allowLoopback",
        "allowPrivateNetworks",
        "allowLinkLocal",
        "allowMulticast",
        "allowUnspecified");

    private static readonly ImmutableHashSet<string> s_unjailedFileMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "ReadAllBytes",
        "ReadAllBytesAsync",
        "ReadAllText",
        "ReadAllTextAsync",
        "ReadAllLines",
        "ReadAllLinesAsync",
        "Open",
        "OpenRead",
        "OpenText",
        "ReadLines",
        "ReadLinesAsync");

    private static readonly ImmutableHashSet<string> s_unjailedHttpMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "GetByteArrayAsync",
        "GetStreamAsync",
        "GetStringAsync",
        "GetAsync",
        "Send",
        "SendAsync");

    private static readonly ImmutableHashSet<string> s_httpMethodAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "HttpGetAttribute",
        "HttpPostAttribute",
        "HttpPutAttribute",
        "HttpDeleteAttribute",
        "HttpPatchAttribute",
        "HttpHeadAttribute",
        "HttpOptionsAttribute");

    private static readonly ImmutableHashSet<string> s_minimalApiMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "MapGet",
        "MapPost",
        "MapPut",
        "MapDelete",
        "MapPatch",
        "Map",
        "Use",
        "Run");

    private static readonly DiagnosticDescriptor s_unsafeOptInRule = new(
        DiagnosticIds.UnsafeCatalogLinkingDtdOptIn,
        "Review unsafe SSRF, DTD, or path-disclosure opt-in",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeCatalogLinkingDtdOptIn));

    private static readonly DiagnosticDescriptor s_resolutionBypassRule = new(
        DiagnosticIds.CatalogResolutionBypass,
        "Fail-closed XML catalog resolution bypass",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CatalogResolutionBypass));

    private static readonly DiagnosticDescriptor s_performanceRule = new(
        DiagnosticIds.CatalogLinkingDtdPerformance,
        "Cache XmlCatalog, parse XLinkGraph from UTF-8 bytes, and avoid UTF-8 string decoding",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CatalogLinkingDtdPerformance));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_unsafeOptInRule,
        s_resolutionBypassRule,
        s_performanceRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            Compilation compilation = startContext.Compilation;
            var symbols = new WellKnownSymbols(compilation);

            INamedTypeSymbol? xmlCatalog = compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.XmlCatalog");
            INamedTypeSymbol? xmlCatalogOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.XmlCatalogOptions");
            INamedTypeSymbol? catalogRestrictedResolver = compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.CatalogRestrictedResolver");
            INamedTypeSymbol? catalogResolutionStatus = compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.CatalogResolutionStatus");

            INamedTypeSymbol? allowlistedPolicy = compilation.GetTypeByMetadataName("System.Text.Xml.Linking.AllowlistedLinkResolverPolicy");
            INamedTypeSymbol? denyAllResolver = compilation.GetTypeByMetadataName("System.Text.Xml.Linking.DenyAllLinkResolver");
            INamedTypeSymbol? xmlLinkOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Linking.XmlLinkOptions");
            INamedTypeSymbol? xlinkGraph = compilation.GetTypeByMetadataName("System.Text.Xml.Linking.XLinkGraph");

            INamedTypeSymbol? dtdInfosetOptions = compilation.GetTypeByMetadataName("System.Text.Xml.DtdInfoset.DtdInfosetOptions");
            INamedTypeSymbol? dtdInfosetReader = compilation.GetTypeByMetadataName("System.Text.Xml.DtdInfoset.DtdInfosetReader");
            INamedTypeSymbol? catalogJailedDtdResolver = compilation.GetTypeByMetadataName("System.Text.Xml.DtdInfoset.CatalogJailedDtdResolver");

            bool hasCatalogs = xmlCatalog is not null || xmlCatalogOptions is not null || catalogRestrictedResolver is not null;
            bool hasLinking = allowlistedPolicy is not null || xmlLinkOptions is not null || xlinkGraph is not null;
            bool hasDtdInfoset = dtdInfosetOptions is not null || dtdInfosetReader is not null || catalogJailedDtdResolver is not null;

            if (!hasCatalogs && !hasLinking && !hasDtdInfoset)
            {
                return;
            }

            INamedTypeSymbol? encodingType = compilation.GetTypeByMetadataName("System.Text.Encoding");
            INamedTypeSymbol? fileType = compilation.GetTypeByMetadataName("System.IO.File");
            INamedTypeSymbol? httpClientType = compilation.GetTypeByMetadataName("System.Net.Http.HttpClient");
            INamedTypeSymbol? httpContextType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext");
            INamedTypeSymbol? httpRequestType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpRequest");
            INamedTypeSymbol? httpResponseType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpResponse");
            INamedTypeSymbol? controllerBaseType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
            INamedTypeSymbol? readOnlySpanByte = GetSpanOfByte(compilation, "System.ReadOnlySpan`1");
            INamedTypeSymbol? spanByte = GetSpanOfByte(compilation, "System.Span`1");
            INamedTypeSymbol? readOnlyMemoryByte = GetSpanOfByte(compilation, "System.ReadOnlyMemory`1");
            INamedTypeSymbol? memoryByte = GetSpanOfByte(compilation, "System.Memory`1");

            if (allowlistedPolicy is not null || xmlLinkOptions is not null || dtdInfosetOptions is not null || xmlCatalogOptions is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeObjectCreation(
                        ctx,
                        allowlistedPolicy,
                        denyAllResolver,
                        xmlLinkOptions,
                        dtdInfosetOptions,
                        xmlCatalogOptions,
                        catalogJailedDtdResolver),
                    OperationKind.ObjectCreation);
            }

            if (xmlLinkOptions is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeWithOperation(ctx, allowlistedPolicy, denyAllResolver, xmlLinkOptions),
                    OperationKind.With);
            }

            if (xmlCatalogOptions is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeSimpleAssignment(ctx, xmlCatalogOptions),
                    OperationKind.SimpleAssignment);
            }

            if (catalogJailedDtdResolver is not null || xmlCatalog is not null || xlinkGraph is not null || dtdInfosetReader is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeInvocation(
                        ctx,
                        symbols,
                        xmlCatalog,
                        catalogJailedDtdResolver,
                        xlinkGraph,
                        dtdInfosetReader,
                        encodingType,
                        fileType,
                        httpClientType,
                        httpContextType,
                        httpRequestType,
                        httpResponseType,
                        controllerBaseType,
                        readOnlySpanByte,
                        spanByte,
                        readOnlyMemoryByte,
                        memoryByte),
                    OperationKind.Invocation);
            }

            if (catalogRestrictedResolver is not null && catalogResolutionStatus is not null && (fileType is not null || httpClientType is not null))
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeMappedNotFoundBypass(ctx, catalogRestrictedResolver, catalogResolutionStatus, fileType, httpClientType));
            }
        });
    }

    private static INamedTypeSymbol? GetSpanOfByte(Compilation compilation, string metadataName)
    {
        INamedTypeSymbol? openType = compilation.GetTypeByMetadataName(metadataName);
        if (openType is null)
        {
            return null;
        }

        INamedTypeSymbol byteType = compilation.GetSpecialType(SpecialType.System_Byte);
        return openType.Construct(byteType);
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? allowlistedPolicy,
        INamedTypeSymbol? denyAllResolver,
        INamedTypeSymbol? xmlLinkOptions,
        INamedTypeSymbol? dtdInfosetOptions,
        INamedTypeSymbol? xmlCatalogOptions,
        INamedTypeSymbol? catalogJailedDtdResolver)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        if (allowlistedPolicy is not null && SymbolEqualityComparer.Default.Equals(createdType, allowlistedPolicy))
        {
            AnalyzeAllowlistedPolicyCreation(context, creation);
            return;
        }

        if (xmlLinkOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, xmlLinkOptions) && creation.Initializer is not null)
        {
            AnalyzeXmlLinkOptionsInitializer(context, creation.Initializer, allowlistedPolicy, denyAllResolver);
            return;
        }

        if (dtdInfosetOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, dtdInfosetOptions) && creation.Initializer is not null)
        {
            AnalyzeDtdInfosetOptionsInitializer(context, creation.Initializer, catalogJailedDtdResolver);
            return;
        }

        if (xmlCatalogOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, xmlCatalogOptions) && creation.Initializer is not null)
        {
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                    && string.Equals(propRef.Property.Name, "PrivacySafeDiagnostics", StringComparison.Ordinal)
                    && IsConstantFalse(assign.Value))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeOptInRule,
                        assign.Syntax.GetLocation(),
                        "Setting XmlCatalogOptions.PrivacySafeDiagnostics to false can expose internal filesystem paths in exceptions and resolved URIs"));
                }
            }
        }
    }

    private static void AnalyzeWithOperation(
        OperationAnalysisContext context,
        INamedTypeSymbol? allowlistedPolicy,
        INamedTypeSymbol? denyAllResolver,
        INamedTypeSymbol xmlLinkOptions)
    {
        var withOp = (IWithOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(withOp.Type, xmlLinkOptions))
        {
            return;
        }

        AnalyzeXmlLinkOptionsInitializer(context, withOp.Initializer, allowlistedPolicy, denyAllResolver);
    }

    private static void AnalyzeSimpleAssignment(OperationAnalysisContext context, INamedTypeSymbol xmlCatalogOptions)
    {
        var assign = (ISimpleAssignmentOperation)context.Operation;
        if (assign.Parent is IObjectOrCollectionInitializerOperation)
        {
            return;
        }

        if (assign.Target is IPropertyReferenceOperation propRef
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, xmlCatalogOptions)
            && string.Equals(propRef.Property.Name, "PrivacySafeDiagnostics", StringComparison.Ordinal)
            && IsConstantFalse(assign.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                assign.Syntax.GetLocation(),
                "Setting XmlCatalogOptions.PrivacySafeDiagnostics to false can expose internal filesystem paths in exceptions and resolved URIs"));
        }
    }

    private static void AnalyzeAllowlistedPolicyCreation(OperationAnalysisContext context, IObjectCreationOperation creation)
    {
        IArgumentOperation? allowedHostsArg = null;
        IArgumentOperation? allowedNetworksArg = null;

        foreach (IArgumentOperation arg in creation.Arguments)
        {
            string? paramName = arg.Parameter?.Name;
            if (paramName is null)
            {
                continue;
            }

            if (string.Equals(paramName, "allowedHosts", StringComparison.Ordinal))
            {
                allowedHostsArg = arg;
                continue;
            }

            if (string.Equals(paramName, "allowedNetworks", StringComparison.Ordinal))
            {
                allowedNetworksArg = arg;
                continue;
            }

            if (arg.ArgumentKind == ArgumentKind.DefaultValue)
            {
                continue;
            }

            if (s_unsafeAllowFlags.Contains(paramName) && IsConstantTrue(arg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    arg.Syntax.GetLocation(),
                    $"Enabling '{paramName}: true' on AllowlistedLinkResolverPolicy weakens SSRF network isolation"));
                continue;
            }

            if (string.Equals(paramName, "allowedSchemes", StringComparison.Ordinal))
            {
                CollectionInspection schemes = InspectStringCollection(arg.Value);
                if (schemes.HasHttpScheme)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeOptInRule,
                        arg.Syntax.GetLocation(),
                        "Allowing the unencrypted 'http' scheme on AllowlistedLinkResolverPolicy weakens transport security and increases SSRF exposure"));
                }
            }
        }

        CollectionInspection hostsInspection = allowedHostsArg is null || allowedHostsArg.ArgumentKind == ArgumentKind.DefaultValue
            ? CollectionInspection.Empty
            : InspectStringCollection(allowedHostsArg.Value);

        if (hostsInspection.HasWildcardHost)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                allowedHostsArg!.Syntax.GetLocation(),
                "Passing an unrestricted wildcard host in AllowlistedLinkResolverPolicy.allowedHosts bypasses hostname allowlisting"));
            return;
        }

        bool hasNonEmptyNetworks = allowedNetworksArg is not null
            && allowedNetworksArg.ArgumentKind != ArgumentKind.DefaultValue
            && !IsKnownEmptyOrNullCollection(allowedNetworksArg.Value);

        if (hostsInspection.Emptiness == CollectionEmptiness.KnownEmpty && !hasNonEmptyNetworks)
        {
            Location location = allowedHostsArg is not null && allowedHostsArg.ArgumentKind != ArgumentKind.DefaultValue
                ? allowedHostsArg.Syntax.GetLocation()
                : creation.Syntax.GetLocation();
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                location,
                "AllowlistedLinkResolverPolicy has empty or omitted 'allowedHosts' (and no 'allowedNetworks'); specify an explicit host or CIDR allowlist"));
        }
    }

    private static void AnalyzeXmlLinkOptionsInitializer(
        OperationAnalysisContext context,
        IObjectOrCollectionInitializerOperation initializer,
        INamedTypeSymbol? allowlistedPolicy,
        INamedTypeSymbol? denyAllResolver)
    {
        bool allowExternalTrue = false;
        ISimpleAssignmentOperation? linkResolverAssign = null;

        foreach (IOperation init in initializer.Initializers)
        {
            if (init is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
            {
                continue;
            }

            if (string.Equals(propRef.Property.Name, "RejectDuplicateIds", StringComparison.Ordinal) && IsConstantFalse(assign.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assign.Syntax.GetLocation(),
                    "Setting XmlLinkOptions.RejectDuplicateIds to false disables duplicate-ID fail-closed protection"));
            }
            else if (string.Equals(propRef.Property.Name, "AllowExternalLinks", StringComparison.Ordinal) && IsConstantTrue(assign.Value))
            {
                allowExternalTrue = true;
            }
            else if (string.Equals(propRef.Property.Name, "LinkResolver", StringComparison.Ordinal))
            {
                linkResolverAssign = assign;
            }
        }

        if (allowExternalTrue && linkResolverAssign is not null)
        {
            IOperation resolverValue = UnwrapConversionAndLocal(linkResolverAssign.Value);
            if (!IsConstantNull(resolverValue))
            {
                ITypeSymbol? resolvedType = resolverValue.Type;
                bool isAllowlisted = allowlistedPolicy is not null && SymbolEqualityComparer.Default.Equals(resolvedType, allowlistedPolicy);
                bool isDenyAll = denyAllResolver is not null && SymbolEqualityComparer.Default.Equals(resolvedType, denyAllResolver);
                if (!isAllowlisted && !isDenyAll)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeOptInRule,
                        linkResolverAssign.Syntax.GetLocation(),
                        "XmlLinkOptions enables AllowExternalLinks with a LinkResolver not proven to be AllowlistedLinkResolverPolicy; enforce SSRF allowlisting"));
                }
            }
        }
    }

    private static void AnalyzeDtdInfosetOptionsInitializer(
        OperationAnalysisContext context,
        IObjectOrCollectionInitializerOperation initializer,
        INamedTypeSymbol? catalogJailedDtdResolver)
    {
        foreach (IOperation init in initializer.Initializers)
        {
            if (init is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
            {
                continue;
            }

            if (string.Equals(propRef.Property.Name, "AllowInternalSubset", StringComparison.Ordinal) && IsConstantTrue(assign.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assign.Syntax.GetLocation(),
                    "Enabling DtdInfosetOptions.AllowInternalSubset allows inline DTD subsets and expands entity/DTD attack surface"));
            }
            else if (string.Equals(propRef.Property.Name, "AllowLatin1AndWindows1252", StringComparison.Ordinal) && IsConstantTrue(assign.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    assign.Syntax.GetLocation(),
                    "Enabling DtdInfosetOptions.AllowLatin1AndWindows1252 permits legacy single-byte encodings; keep false unless required for trusted input"));
            }
            else if (string.Equals(propRef.Property.Name, "ExternalDtdResolver", StringComparison.Ordinal))
            {
                IOperation resolverValue = UnwrapConversionAndLocal(assign.Value);
                if (!IsConstantNull(resolverValue))
                {
                    bool isCatalogJailed = catalogJailedDtdResolver is not null
                        && SymbolEqualityComparer.Default.Equals(resolverValue.Type, catalogJailedDtdResolver);
                    if (!isCatalogJailed)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeOptInRule,
                            assign.Syntax.GetLocation(),
                            "DtdInfosetOptions.ExternalDtdResolver should be backed by CatalogJailedDtdResolver to prevent path traversal and network access"));
                    }
                }
            }
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlCatalog,
        INamedTypeSymbol? catalogJailedDtdResolver,
        INamedTypeSymbol? xlinkGraph,
        INamedTypeSymbol? dtdInfosetReader,
        INamedTypeSymbol? encodingType,
        INamedTypeSymbol? fileType,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? httpContextType,
        INamedTypeSymbol? httpRequestType,
        INamedTypeSymbol? httpResponseType,
        INamedTypeSymbol? controllerBaseType,
        INamedTypeSymbol? readOnlySpanByte,
        INamedTypeSymbol? spanByte,
        INamedTypeSymbol? readOnlyMemoryByte,
        INamedTypeSymbol? memoryByte)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX8030: CatalogJailedDtdResolver.FromCatalog* / FromDirectory(..., redactFilePaths: false)
        if (catalogJailedDtdResolver is not null
            && SymbolEqualityComparer.Default.Equals(containing, catalogJailedDtdResolver)
            && method.Name is "FromCatalog" or "FromCatalogFile" or "FromDirectory")
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (arg.ArgumentKind != ArgumentKind.DefaultValue
                    && string.Equals(arg.Parameter?.Name, "redactFilePaths", StringComparison.Ordinal)
                    && IsConstantFalse(arg.Value))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeOptInRule,
                        arg.Syntax.GetLocation(),
                        $"Passing 'redactFilePaths: false' to CatalogJailedDtdResolver.{method.Name} can disclose host filesystem paths in diagnostics"));
                }
            }

            return;
        }

        // STX8031 & STX8032: XmlCatalog.LoadFromDirectory / Parse
        if (xmlCatalog is not null
            && SymbolEqualityComparer.Default.Equals(containing, xmlCatalog)
            && method.Name is "LoadFromDirectory" or "Parse")
        {
            if (string.Equals(method.Name, "Parse", StringComparison.Ordinal))
            {
                CheckExternalCatalogLoader(context, invocation, fileType, httpClientType);
                CheckUtf8StringDecodeBeforeParse(context, invocation, "XmlCatalog.Parse", encodingType, readOnlySpanByte, spanByte);
            }

            if (IsInsideLoopOrRequestHandler(invocation.Syntax, context.ContainingSymbol, invocation.SemanticModel, httpContextType, httpRequestType, httpResponseType, controllerBaseType, context.CancellationToken))
            {
                ImmutableDictionary<string, string?> props = string.Equals(method.Name, "Parse", StringComparison.Ordinal)
                    && CanHoistExpression(invocation, context.CancellationToken)
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCatalog)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_performanceRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    $"Cache 'XmlCatalog.{method.Name}(...)' instead of reloading or reparsing inside a loop or request handler"));
            }

            return;
        }

        // STX8032: XLinkGraph.Parse(XmlDocument)
        if (xlinkGraph is not null
            && SymbolEqualityComparer.Default.Equals(containing, xlinkGraph)
            && string.Equals(method.Name, "Parse", StringComparison.Ordinal)
            && symbols.StxDomXmlDocument is not null
            && invocation.Arguments.Length >= 1
            && SymbolEqualityComparer.Default.Equals(invocation.Arguments[0].Parameter?.Type, symbols.StxDomXmlDocument))
        {
            IArgumentOperation docArg = invocation.Arguments[0];
            IOperation docValue = UnwrapConversion(docArg.Value);

            // If the argument is a local variable also used for other DOM work in this block, skip.
            if (docValue is ILocalReferenceOperation localRef && IsLocalUsedBeyondXLinkAndDispose(localRef.Local, invocation))
            {
                return;
            }

            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty;
            if (docArg.Syntax is ArgumentSyntax { NameColon: null }
                && docValue is IInvocationOperation docParseCall
                && SymbolEqualityComparer.Default.Equals(docParseCall.TargetMethod.ContainingType, symbols.StxDomXmlDocument)
                && string.Equals(docParseCall.TargetMethod.Name, "Parse", StringComparison.Ordinal)
                && docParseCall.Arguments.Length >= 1
                && AreRemainingArgumentsDefault(docParseCall, startIndex: 1)
                && docParseCall.Arguments[0].Syntax is ArgumentSyntax)
            {
                ITypeSymbol? innerInputType = docParseCall.Arguments[0].Parameter?.Type;
                if (IsDirectSpanByteInput(innerInputType, readOnlySpanByte))
                {
                    props = props.Add(FixKindProperty, FixKindUnwrapXmlDocumentParse);
                }
                else if (IsMemoryByteInput(innerInputType, readOnlyMemoryByte, memoryByte))
                {
                    props = props
                        .Add(FixKindProperty, FixKindUnwrapXmlDocumentParse)
                        .Add(AppendSpanProperty, "true");
                }
            }

            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                invocation.Syntax.GetLocation(),
                props,
                "Prefer 'XLinkGraph.Parse(ReadOnlySpan<byte>)' over 'XLinkGraph.Parse(XmlDocument)' to avoid intermediate DOM allocation"));
            return;
        }

        // STX8032: DtdInfosetReader.Parse(Encoding.UTF8.GetString(bytes), ...)
        if (dtdInfosetReader is not null
            && SymbolEqualityComparer.Default.Equals(containing, dtdInfosetReader)
            && string.Equals(method.Name, "Parse", StringComparison.Ordinal))
        {
            CheckUtf8StringDecodeBeforeParse(context, invocation, "DtdInfosetReader.Parse", encodingType, readOnlySpanByte, spanByte);
        }
    }

    private static void CheckExternalCatalogLoader(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        INamedTypeSymbol? fileType,
        INamedTypeSymbol? httpClientType)
    {
        if (fileType is null && httpClientType is null)
        {
            return;
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue
                || !string.Equals(arg.Parameter?.Name, "externalCatalogLoader", StringComparison.Ordinal))
            {
                continue;
            }

            IOperation loader = UnwrapConversionAndLocal(arg.Value);
            if (loader is IDelegateCreationOperation del)
            {
                loader = UnwrapConversion(del.Target);
            }

            if (loader is IMethodReferenceOperation methodRef)
            {
                INamedTypeSymbol? owner = methodRef.Method.ContainingType;
                if ((fileType is not null && SymbolEqualityComparer.Default.Equals(owner, fileType) && s_unjailedFileMethods.Contains(methodRef.Method.Name))
                    || (httpClientType is not null && SymbolEqualityComparer.Default.Equals(owner, httpClientType) && s_unjailedHttpMethods.Contains(methodRef.Method.Name)))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_resolutionBypassRule,
                        arg.Syntax.GetLocation(),
                        $"Passing '{owner!.Name}.{methodRef.Method.Name}' as XmlCatalog.Parse externalCatalogLoader bypasses root-directory confinement; use XmlCatalog.LoadFromDirectory instead"));
                }
            }
            else if (loader is IAnonymousFunctionOperation anon)
            {
                foreach (IOperation op in anon.Body.DescendantsAndSelf())
                {
                    if (op is IInvocationOperation inv && IsUnjailedIoCall(inv, fileType, httpClientType))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_resolutionBypassRule,
                            inv.Syntax.GetLocation(),
                            $"Calling '{inv.TargetMethod.ContainingType.Name}.{inv.TargetMethod.Name}' inside XmlCatalog.Parse externalCatalogLoader bypasses root-directory confinement; use XmlCatalog.LoadFromDirectory instead"));
                        break;
                    }
                }
            }
        }
    }

    private static void CheckUtf8StringDecodeBeforeParse(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        string apiName,
        INamedTypeSymbol? encodingType,
        INamedTypeSymbol? readOnlySpanByte,
        INamedTypeSymbol? spanByte)
    {
        if (encodingType is null || invocation.Arguments.Length < 1)
        {
            return;
        }

        IArgumentOperation firstArg = invocation.Arguments[0];
        if (UnwrapConversion(firstArg.Value) is not IInvocationOperation getStrCall
            || !string.Equals(getStrCall.TargetMethod.Name, "GetString", StringComparison.Ordinal)
            || getStrCall.Arguments.Length != 1
            || getStrCall.Instance is not IPropertyReferenceOperation encProp
            || !string.Equals(encProp.Property.Name, "UTF8", StringComparison.Ordinal)
            || !SymbolEqualityComparer.Default.Equals(encProp.Property.ContainingType, encodingType))
        {
            return;
        }

        ITypeSymbol? bytesType = UnwrapConversion(getStrCall.Arguments[0].Value).Type;
        bool canAutoFix = IsByteArrayOrSpan(bytesType, readOnlySpanByte, spanByte)
            && firstArg.Syntax is ArgumentSyntax argSyn
            && (argSyn.NameColon is null || string.Equals(argSyn.NameColon.Name.Identifier.ValueText, "xml", StringComparison.Ordinal));

        ImmutableDictionary<string, string?> props = canAutoFix
            ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindPassUtf8Bytes)
            : ImmutableDictionary<string, string?>.Empty;

        context.ReportDiagnostic(Diagnostic.Create(
            s_performanceRule,
            getStrCall.Syntax.GetLocation(),
            props,
            $"Pass UTF-8 bytes directly to '{apiName}' instead of decoding to a string via 'Encoding.UTF8.GetString'"));
    }

    private static void AnalyzeMappedNotFoundBypass(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol catalogRestrictedResolver,
        INamedTypeSymbol catalogResolutionStatus,
        INamedTypeSymbol? fileType,
        INamedTypeSymbol? httpClientType)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            var resolveCalls = new List<(IInvocationOperation Call, ILocalSymbol? StatusLocal)>();
            var ioCalls = new List<IInvocationOperation>();

            foreach (IOperation op in block.DescendantsAndSelf())
            {
                if (op is IInvocationOperation inv)
                {
                    if (SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, catalogRestrictedResolver)
                        && inv.TargetMethod.Name.StartsWith("Resolve", StringComparison.Ordinal)
                        && inv.TargetMethod.Name.EndsWith("Bytes", StringComparison.Ordinal))
                    {
                        resolveCalls.Add((inv, FindAssignedStatusLocal(inv)));
                    }
                    else if (IsUnjailedIoCall(inv, fileType, httpClientType))
                    {
                        ioCalls.Add(inv);
                    }
                }
            }

            if (resolveCalls.Count == 0 || ioCalls.Count == 0)
            {
                continue;
            }

            foreach (IInvocationOperation ioCall in ioCalls)
            {
                foreach ((IInvocationOperation resolveCall, ILocalSymbol? statusLocal) in resolveCalls)
                {
                    if (ioCall.Syntax.SpanStart <= resolveCall.Syntax.SpanStart)
                    {
                        continue;
                    }

                    if (!IsReachableFromResolveCall(resolveCall, ioCall))
                    {
                        continue;
                    }

                    if (IsGuardedAgainstMappedNotFound(ioCall, resolveCall, statusLocal, catalogResolutionStatus))
                    {
                        continue;
                    }

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_resolutionBypassRule,
                        ioCall.Syntax.GetLocation(),
                        $"Fallback call to '{ioCall.TargetMethod.ContainingType.Name}.{ioCall.TargetMethod.Name}' may run on CatalogResolutionStatus.MappedNotFound from 'CatalogRestrictedResolver.{resolveCall.TargetMethod.Name}'; fail closed when mapped resources are missing"));
                    break;
                }
            }
        }
    }

    private static ILocalSymbol? FindAssignedStatusLocal(IInvocationOperation resolveCall)
    {
        if (resolveCall.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation decl })
        {
            return decl.Symbol;
        }

        if (resolveCall.Parent is ISimpleAssignmentOperation { Target: ILocalReferenceOperation localRef } assign
            && ReferenceEquals(UnwrapConversion(assign.Value), resolveCall))
        {
            return localRef.Local;
        }

        return null;
    }

    private static bool IsReachableFromResolveCall(IInvocationOperation resolveCall, IInvocationOperation ioCall)
    {
        // Case 1: Inline call inside a conditional or switch expression/statement that contains ioCall.
        for (IOperation? cur = resolveCall.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IConditionalOperation or ISwitchOperation or ISwitchExpressionOperation)
            {
                if (ioCall.Syntax.SpanStart >= cur.Syntax.SpanStart && ioCall.Syntax.Span.End <= cur.Syntax.Span.End)
                {
                    return true;
                }

                break;
            }

            if (cur is IBlockOperation)
            {
                break;
            }
        }

        // Case 2: resolveCall is in an enclosing block of ioCall (e.g., same method block or outer block).
        BlockSyntax? resolveBlock = resolveCall.Syntax.FirstAncestorOrSelf<BlockSyntax>();
        if (resolveBlock is null)
        {
            return true;
        }

        for (SyntaxNode? cur = ioCall.Syntax; cur is not null; cur = cur.Parent)
        {
            if (ReferenceEquals(cur, resolveBlock))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsGuardedAgainstMappedNotFound(
        IInvocationOperation ioCall,
        IInvocationOperation resolveCall,
        ILocalSymbol? statusLocal,
        INamedTypeSymbol statusEnum)
    {
        // Check enclosing control-flow branches around ioCall.
        for (IOperation? child = ioCall, parent = ioCall.Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            if (parent is IConditionalOperation cond)
            {
                bool inTrue = ReferenceEquals(child, cond.WhenTrue);
                bool inFalse = ReferenceEquals(child, cond.WhenFalse);

                if (inTrue && IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "NotMapped", isNegated: false))
                {
                    return true;
                }

                if (inFalse && IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "MappedNotFound", isNegated: false))
                {
                    return true;
                }

                if (inFalse && IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "NotMapped", isNegated: true))
                {
                    return true;
                }
            }
            else if (parent is ISwitchCaseOperation switchCase)
            {
                bool hasNotMapped = false;
                bool hasMappedNotFound = false;
                bool hasOther = false;
                foreach (ICaseClauseOperation clause in switchCase.Clauses)
                {
                    if (MatchesStatusClause(clause, statusEnum, "NotMapped"))
                    {
                        hasNotMapped = true;
                    }
                    else if (MatchesStatusClause(clause, statusEnum, "MappedNotFound"))
                    {
                        hasMappedNotFound = true;
                    }
                    else
                    {
                        hasOther = true;
                    }
                }

                if (hasNotMapped && !hasMappedNotFound && !hasOther
                    && parent.Parent is ISwitchOperation notMappedSw
                    && MatchesStatusSubject(notMappedSw.Value, resolveCall, statusLocal))
                {
                    return true;
                }

                if (!hasMappedNotFound && parent.Parent is ISwitchOperation sw
                    && MatchesStatusSubject(sw.Value, resolveCall, statusLocal)
                    && SwitchHandlesMappedNotFoundSeparately(sw, switchCase, statusEnum))
                {
                    return true;
                }
            }
            else if (parent is ISwitchExpressionArmOperation arm)
            {
                bool isNotMapped = MatchesStatusPattern(arm.Pattern, statusEnum, "NotMapped");
                bool isMappedNotFound = MatchesStatusPattern(arm.Pattern, statusEnum, "MappedNotFound");

                if (isNotMapped && !isMappedNotFound
                    && parent.Parent is ISwitchExpressionOperation notMappedSwExpr
                    && MatchesStatusSubject(notMappedSwExpr.Value, resolveCall, statusLocal))
                {
                    return true;
                }

                if (!isMappedNotFound && parent.Parent is ISwitchExpressionOperation swExpr
                    && MatchesStatusSubject(swExpr.Value, resolveCall, statusLocal)
                    && SwitchExpressionHandlesMappedNotFoundSeparately(swExpr, arm, statusEnum))
                {
                    return true;
                }
            }
            else if (parent is IBlockOperation block)
            {
                // Check earlier sibling statements in this block for early-exit MappedNotFound or negated NotMapped guards.
                foreach (IOperation stmt in block.Operations)
                {
                    if (ReferenceEquals(stmt, child) || stmt.Syntax.SpanStart >= ioCall.Syntax.SpanStart)
                    {
                        break;
                    }

                    if (stmt is IConditionalOperation earlierCond
                        && EarlierConditionalExcludesMappedNotFound(earlierCond, resolveCall, statusLocal, statusEnum))
                    {
                        return true;
                    }

                    if (stmt is ISwitchOperation earlierSwitch
                        && MatchesStatusSubject(earlierSwitch.Value, resolveCall, statusLocal)
                        && SwitchHasExitingMappedNotFoundCase(earlierSwitch, statusEnum))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool EarlierConditionalExcludesMappedNotFound(
        IConditionalOperation cond,
        IInvocationOperation resolveCall,
        ILocalSymbol? statusLocal,
        INamedTypeSymbol statusEnum)
    {
        if (IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "MappedNotFound", isNegated: false)
            && AlwaysExits(cond.WhenTrue))
        {
            return true;
        }

        if (IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "NotMapped", isNegated: true)
            && AlwaysExits(cond.WhenTrue))
        {
            return true;
        }

        if (cond.WhenFalse is not null
            && IsPureStatusCheck(cond.Condition, resolveCall, statusLocal, statusEnum, "MappedNotFound", isNegated: true)
            && AlwaysExits(cond.WhenFalse))
        {
            return true;
        }

        if (AlwaysExits(cond.WhenTrue) && cond.WhenFalse is IConditionalOperation elseIf)
        {
            return EarlierConditionalExcludesMappedNotFound(elseIf, resolveCall, statusLocal, statusEnum);
        }

        return false;
    }

    private static bool SwitchHandlesMappedNotFoundSeparately(ISwitchOperation sw, ISwitchCaseOperation currentCase, INamedTypeSymbol statusEnum)
    {
        foreach (ISwitchCaseOperation sc in sw.Cases)
        {
            if (ReferenceEquals(sc, currentCase))
            {
                continue;
            }

            if (sc.Clauses.Any(c => c is not IPatternCaseClauseOperation { Guard: not null } && MatchesStatusClause(c, statusEnum, "MappedNotFound")))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SwitchHasExitingMappedNotFoundCase(ISwitchOperation sw, INamedTypeSymbol statusEnum)
    {
        foreach (ISwitchCaseOperation sc in sw.Cases)
        {
            bool matches = false;
            bool hasOther = false;
            foreach (ICaseClauseOperation clause in sc.Clauses)
            {
                if (clause is not IPatternCaseClauseOperation { Guard: not null }
                    && MatchesStatusClause(clause, statusEnum, "MappedNotFound"))
                {
                    matches = true;
                }
                else
                {
                    hasOther = true;
                }
            }

            if (matches && !hasOther && sc.Body.Length > 0 && AlwaysExitsSequence(sc.Body, allowBreak: false))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SwitchExpressionHandlesMappedNotFoundSeparately(ISwitchExpressionOperation swExpr, ISwitchExpressionArmOperation currentArm, INamedTypeSymbol statusEnum)
    {
        foreach (ISwitchExpressionArmOperation arm in swExpr.Arms)
        {
            if (ReferenceEquals(arm, currentArm) || arm.Guard is not null)
            {
                continue;
            }

            if (MatchesStatusPattern(arm.Pattern, statusEnum, "MappedNotFound"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPureStatusCheck(
        IOperation condition,
        IInvocationOperation resolveCall,
        ILocalSymbol? statusLocal,
        INamedTypeSymbol statusEnum,
        string memberName,
        bool isNegated)
    {
        condition = UnwrapConversion(condition);

        if (condition is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } unary)
        {
            return IsPureStatusCheck(unary.Operand, resolveCall, statusLocal, statusEnum, memberName, !isNegated);
        }

        if (condition is IBinaryOperation bin
            && bin.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
        {
            bool expectedNegated = bin.OperatorKind == BinaryOperatorKind.NotEquals;
            if (expectedNegated != isNegated)
            {
                return false;
            }

            return (MatchesStatusSubject(bin.LeftOperand, resolveCall, statusLocal) && IsStatusEnumMember(bin.RightOperand, statusEnum, memberName))
                || (MatchesStatusSubject(bin.RightOperand, resolveCall, statusLocal) && IsStatusEnumMember(bin.LeftOperand, statusEnum, memberName));
        }

        if (condition is IIsPatternOperation isPat && MatchesStatusSubject(isPat.Value, resolveCall, statusLocal))
        {
            if (!isNegated && MatchesStatusPattern(isPat.Pattern, statusEnum, memberName))
            {
                return true;
            }

            if (isNegated && isPat.Pattern is INegatedPatternOperation negated && MatchesStatusPattern(negated.Pattern, statusEnum, memberName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesStatusSubject(IOperation op, IInvocationOperation resolveCall, ILocalSymbol? statusLocal)
    {
        op = UnwrapConversion(op);
        if (ReferenceEquals(op, resolveCall))
        {
            return true;
        }

        if (statusLocal is not null && op is ILocalReferenceOperation lr && SymbolEqualityComparer.Default.Equals(lr.Local, statusLocal))
        {
            return true;
        }

        return false;
    }

    private static bool MatchesStatusClause(ICaseClauseOperation clause, INamedTypeSymbol statusEnum, string memberName) =>
        clause switch
        {
            ISingleValueCaseClauseOperation single => IsStatusEnumMember(single.Value, statusEnum, memberName),
            IPatternCaseClauseOperation patClause => MatchesStatusPattern(patClause.Pattern, statusEnum, memberName),
            _ => false,
        };

    private static bool MatchesStatusPattern(IPatternOperation pattern, INamedTypeSymbol statusEnum, string memberName) =>
        pattern is IConstantPatternOperation constPat && IsStatusEnumMember(constPat.Value, statusEnum, memberName);

    private static bool IsStatusEnumMember(IOperation op, INamedTypeSymbol statusEnum, string memberName)
    {
        op = UnwrapConversion(op);
        if (op is IFieldReferenceOperation fieldRef
            && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, statusEnum)
            && string.Equals(fieldRef.Field.Name, memberName, StringComparison.Ordinal))
        {
            return true;
        }

        int expectedValue = memberName switch
        {
            "NotMapped" => 0,
            "MappedNotFound" => 1,
            "Resolved" => 2,
            _ => -1,
        };

        return expectedValue >= 0
            && SymbolEqualityComparer.Default.Equals(op.Type, statusEnum)
            && op.ConstantValue is { HasValue: true, Value: int intVal }
            && intVal == expectedValue;
    }

    private static bool AlwaysExits(IOperation? op, bool allowBreak = true)
    {
        if (op is null)
        {
            return false;
        }

        return op switch
        {
            IReturnOperation => true,
            IThrowOperation => true,
            IBranchOperation { BranchKind: BranchKind.Continue } => true,
            IBranchOperation { BranchKind: BranchKind.Break } => allowBreak,
            IBlockOperation block => AlwaysExitsSequence(block.Operations, allowBreak),
            _ => false,
        };
    }

    private static bool AlwaysExitsSequence(ImmutableArray<IOperation> statements, bool allowBreak = true)
    {
        for (int i = statements.Length - 1; i >= 0; i--)
        {
            if (AlwaysExits(statements[i], allowBreak))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnjailedIoCall(IInvocationOperation inv, INamedTypeSymbol? fileType, INamedTypeSymbol? httpClientType)
    {
        INamedTypeSymbol? owner = inv.TargetMethod.ContainingType;
        if (fileType is not null && SymbolEqualityComparer.Default.Equals(owner, fileType) && s_unjailedFileMethods.Contains(inv.TargetMethod.Name))
        {
            return true;
        }

        if (httpClientType is not null && SymbolEqualityComparer.Default.Equals(owner, httpClientType) && s_unjailedHttpMethods.Contains(inv.TargetMethod.Name))
        {
            return true;
        }

        return false;
    }

    private static bool IsInsideLoopOrRequestHandler(
        SyntaxNode syntax,
        ISymbol containingSymbol,
        SemanticModel? semanticModel,
        INamedTypeSymbol? httpContextType,
        INamedTypeSymbol? httpRequestType,
        INamedTypeSymbol? httpResponseType,
        INamedTypeSymbol? controllerBaseType,
        CancellationToken cancellationToken)
    {
        for (SyntaxNode? cur = syntax.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is FieldDeclarationSyntax
                || (cur is ConstructorDeclarationSyntax ctor && ctor.Modifiers.Any(SyntaxKind.StaticKeyword)))
            {
                return false;
            }

            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (semanticModel is not null
                && cur is AnonymousFunctionExpressionSyntax anonSyntax
                && semanticModel.GetSymbolInfo(anonSyntax, cancellationToken).Symbol is IMethodSymbol anonSym
                && HasAspNetRequestParameter(anonSym, httpContextType, httpRequestType, httpResponseType))
            {
                return true;
            }

            if (semanticModel is not null
                && cur is LocalFunctionStatementSyntax localFnSyntax
                && semanticModel.GetDeclaredSymbol(localFnSyntax, cancellationToken) is IMethodSymbol localSym
                && HasAspNetRequestParameter(localSym, httpContextType, httpRequestType, httpResponseType))
            {
                return true;
            }

            if (semanticModel is not null && cur is InvocationExpressionSyntax inv)
            {
                string? invokedName = inv.Expression switch
                {
                    MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
                    IdentifierNameSyntax id => id.Identifier.ValueText,
                    _ => null,
                };
                if (invokedName is not null
                    && s_minimalApiMethods.Contains(invokedName)
                    && semanticModel.GetSymbolInfo(inv, cancellationToken).Symbol is IMethodSymbol invokedMethod)
                {
                    string ns = invokedMethod.ContainingType?.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                    if (ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        if (containingSymbol is IMethodSymbol method)
        {
            if (controllerBaseType is not null && DerivesFrom(method.ContainingType, controllerBaseType))
            {
                return true;
            }

            foreach (AttributeData attr in method.GetAttributes())
            {
                if (attr.AttributeClass is not null && s_httpMethodAttributes.Contains(attr.AttributeClass.Name))
                {
                    return true;
                }
            }

            if (HasAspNetRequestParameter(method, httpContextType, httpRequestType, httpResponseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAspNetRequestParameter(
        IMethodSymbol method,
        INamedTypeSymbol? httpContextType,
        INamedTypeSymbol? httpRequestType,
        INamedTypeSymbol? httpResponseType)
    {
        foreach (IParameterSymbol param in method.Parameters)
        {
            if ((httpContextType is not null && SymbolEqualityComparer.Default.Equals(param.Type, httpContextType))
                || (httpRequestType is not null && SymbolEqualityComparer.Default.Equals(param.Type, httpRequestType))
                || (httpResponseType is not null && SymbolEqualityComparer.Default.Equals(param.Type, httpResponseType)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLocalUsedBeyondXLinkAndDispose(ILocalSymbol local, IInvocationOperation xlinkCall)
    {
        IOperation root = xlinkCall;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is ILocalReferenceOperation lr && SymbolEqualityComparer.Default.Equals(lr.Local, local))
            {
                if (lr.Parent is IArgumentOperation arg && ReferenceEquals(arg.Parent, xlinkCall))
                {
                    continue;
                }

                if (lr.Parent is IInvocationOperation inv && string.Equals(inv.TargetMethod.Name, "Dispose", StringComparison.Ordinal))
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }

    private static bool AreRemainingArgumentsDefault(IInvocationOperation invocation, int startIndex)
    {
        for (int i = startIndex; i < invocation.Arguments.Length; i++)
        {
            if (invocation.Arguments[i].ArgumentKind != ArgumentKind.DefaultValue && !invocation.Arguments[i].IsImplicit)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDirectSpanByteInput(ITypeSymbol? paramType, INamedTypeSymbol? readOnlySpanByte) =>
        readOnlySpanByte is not null && SymbolEqualityComparer.Default.Equals(paramType, readOnlySpanByte);

    private static bool IsMemoryByteInput(ITypeSymbol? paramType, INamedTypeSymbol? readOnlyMemoryByte, INamedTypeSymbol? memoryByte) =>
        (readOnlyMemoryByte is not null && SymbolEqualityComparer.Default.Equals(paramType, readOnlyMemoryByte))
        || (memoryByte is not null && SymbolEqualityComparer.Default.Equals(paramType, memoryByte));

    private static bool IsByteArrayOrSpan(ITypeSymbol? type, INamedTypeSymbol? readOnlySpanByte, INamedTypeSymbol? spanByte)
    {
        if (type is null)
        {
            return false;
        }

        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
        {
            return true;
        }

        return (readOnlySpanByte is not null && SymbolEqualityComparer.Default.Equals(type, readOnlySpanByte))
            || (spanByte is not null && SymbolEqualityComparer.Default.Equals(type, spanByte));
    }

    private static CollectionInspection InspectStringCollection(IOperation op)
    {
        op = UnwrapConversionAndLocal(op);
        if (IsConstantNull(op))
        {
            return CollectionInspection.Empty;
        }

        if (op is ICollectionExpressionOperation colExpr)
        {
            if (colExpr.Elements.Length == 0)
            {
                return CollectionInspection.Empty;
            }

            bool hasHttp = false;
            bool hasWildcard = false;
            foreach (IOperation el in colExpr.Elements)
            {
                CheckStringElement(el, ref hasHttp, ref hasWildcard);
            }

            return new CollectionInspection(CollectionEmptiness.KnownNonEmpty, hasHttp, hasWildcard);
        }

        if (op is IArrayCreationOperation arr)
        {
            if (arr.Initializer is not null)
            {
                if (arr.Initializer.ElementValues.Length == 0)
                {
                    return CollectionInspection.Empty;
                }

                bool hasHttp = false;
                bool hasWildcard = false;
                foreach (IOperation el in arr.Initializer.ElementValues)
                {
                    CheckStringElement(el, ref hasHttp, ref hasWildcard);
                }

                return new CollectionInspection(CollectionEmptiness.KnownNonEmpty, hasHttp, hasWildcard);
            }

            if (arr.DimensionSizes.Length == 1 && arr.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 })
            {
                return CollectionInspection.Empty;
            }

            return CollectionInspection.Unknown;
        }

        if (op is IObjectCreationOperation obj)
        {
            if (obj.Initializer is not null)
            {
                if (obj.Initializer.Initializers.Length == 0)
                {
                    return CollectionInspection.Empty;
                }

                bool hasHttp = false;
                bool hasWildcard = false;
                foreach (IOperation init in obj.Initializer.Initializers)
                {
                    if (init is IInvocationOperation addInv && addInv.Arguments.Length == 1)
                    {
                        CheckStringElement(addInv.Arguments[0].Value, ref hasHttp, ref hasWildcard);
                    }
                    else
                    {
                        CheckStringElement(init, ref hasHttp, ref hasWildcard);
                    }
                }

                return new CollectionInspection(CollectionEmptiness.KnownNonEmpty, hasHttp, hasWildcard);
            }

            if (obj.Arguments.Length == 0)
            {
                return CollectionInspection.Empty;
            }

            return CollectionInspection.Unknown;
        }

        if (op is IInvocationOperation inv)
        {
            if (string.Equals(inv.TargetMethod.Name, "Empty", StringComparison.Ordinal)
                && inv.Arguments.Length == 0
                && inv.TargetMethod.ContainingType?.ToDisplayString() is "System.Array" or "System.Linq.Enumerable")
            {
                return CollectionInspection.Empty;
            }

            if (string.Equals(inv.TargetMethod.Name, "Create", StringComparison.Ordinal)
                && string.Equals(inv.TargetMethod.ContainingType?.ToDisplayString(), "System.Collections.Immutable.ImmutableArray", StringComparison.Ordinal))
            {
                if (inv.Arguments.Length == 0)
                {
                    return CollectionInspection.Empty;
                }

                bool hasHttp = false;
                bool hasWildcard = false;
                foreach (IArgumentOperation arg in inv.Arguments)
                {
                    CheckStringElement(arg.Value, ref hasHttp, ref hasWildcard);
                }

                return new CollectionInspection(CollectionEmptiness.KnownNonEmpty, hasHttp, hasWildcard);
            }
        }

        return CollectionInspection.Unknown;
    }

    private static bool IsKnownEmptyOrNullCollection(IOperation op)
    {
        op = UnwrapConversionAndLocal(op);
        if (IsConstantNull(op))
        {
            return true;
        }

        if (op is ICollectionExpressionOperation colExpr)
        {
            return colExpr.Elements.Length == 0;
        }

        if (op is IArrayCreationOperation arr)
        {
            if (arr.Initializer is not null)
            {
                return arr.Initializer.ElementValues.Length == 0;
            }

            return arr.DimensionSizes.Length == 1 && arr.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 };
        }

        if (op is IObjectCreationOperation obj)
        {
            if (obj.Initializer is not null)
            {
                return obj.Initializer.Initializers.Length == 0;
            }

            return obj.Arguments.Length == 0;
        }

        if (op is IInvocationOperation inv
            && string.Equals(inv.TargetMethod.Name, "Empty", StringComparison.Ordinal)
            && inv.Arguments.Length == 0
            && inv.TargetMethod.ContainingType?.ToDisplayString() is "System.Array" or "System.Linq.Enumerable")
        {
            return true;
        }

        return false;
    }

    private static void CheckStringElement(IOperation element, ref bool hasHttp, ref bool hasWildcard)
    {
        element = UnwrapConversion(element);
        if (element.ConstantValue is { HasValue: true, Value: string raw })
        {
            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "http", StringComparison.OrdinalIgnoreCase))
            {
                hasHttp = true;
            }

            if (string.Equals(trimmed, "*", StringComparison.Ordinal) || string.Equals(trimmed, "*.*", StringComparison.Ordinal))
            {
                hasWildcard = true;
            }
        }
    }

    private static bool CanHoistExpression(IOperation op, CancellationToken cancellationToken)
    {
        if (op.Syntax.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not (ClassDeclarationSyntax or StructDeclarationSyntax))
        {
            return false;
        }

        if (op.Syntax.FirstAncestorOrSelf<MethodDeclarationSyntax>() is null)
        {
            return false;
        }

        INamedTypeSymbol? enclosingType = op.SemanticModel?.GetEnclosingSymbol(op.Syntax.SpanStart, cancellationToken)?.ContainingType;
        bool isMultiPartPartial = enclosingType is not null && enclosingType.DeclaringSyntaxReferences.Length > 1;

        foreach (IOperation child in op.DescendantsAndSelf())
        {
            if (child is ILocalReferenceOperation
                or IParameterReferenceOperation
                or IInstanceReferenceOperation
                or IAwaitOperation
                or IAnonymousFunctionOperation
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

            if (child is IInvocationOperation childInv)
            {
                if (childInv.TargetMethod.MethodKind == MethodKind.LocalFunction
                    || ContainsMethodTypeParameter(childInv.TargetMethod.ContainingType))
                {
                    return false;
                }

                foreach (ITypeSymbol ta in childInv.TargetMethod.TypeArguments)
                {
                    if (ContainsMethodTypeParameter(ta))
                    {
                        return false;
                    }
                }
            }

            if (child is IFieldReferenceOperation fRef)
            {
                if (ContainsMethodTypeParameter(fRef.Field.ContainingType))
                {
                    return false;
                }

                if (!fRef.Field.IsConst)
                {
                    if (!fRef.Field.IsStatic || !fRef.Field.IsReadOnly)
                    {
                        return false;
                    }

                    if (SymbolEqualityComparer.Default.Equals(fRef.Field.ContainingType, enclosingType)
                        && (isMultiPartPartial || !HasInlineFieldInitializer(fRef.Field, cancellationToken)))
                    {
                        return false;
                    }
                }
            }

            if (child is IPropertyReferenceOperation pRef)
            {
                if (ContainsMethodTypeParameter(pRef.Property.ContainingType)
                    || !pRef.Property.IsStatic
                    || SymbolEqualityComparer.Default.Equals(pRef.Property.ContainingType, enclosingType))
                {
                    return false;
                }
            }

            if (child is IMethodReferenceOperation mRef
                && (mRef.Method.MethodKind == MethodKind.LocalFunction
                    || ContainsMethodTypeParameter(mRef.Method.ContainingType)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasInlineFieldInitializer(IFieldSymbol field, CancellationToken cancellationToken)
    {
        foreach (SyntaxReference syntaxRef in field.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax(cancellationToken) is VariableDeclaratorSyntax { Initializer: not null })
            {
                return true;
            }
        }

        return false;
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

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static IOperation UnwrapConversionAndLocal(IOperation op)
    {
        var seen = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        while (true)
        {
            op = UnwrapConversion(op);
            if (op is ILocalReferenceOperation localRef && seen.Add(localRef.Local))
            {
                IOperation? init = FindSingleLocalInitializer(localRef);
                if (init is not null)
                {
                    op = init;
                    continue;
                }
            }

            return op;
        }
    }

    private static IOperation? FindSingleLocalInitializer(ILocalReferenceOperation localRef)
    {
        IOperation root = localRef;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        IOperation? init = null;
        foreach (IOperation op in root.Descendants())
        {
            if (op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol, localRef.Local)
                && decl.Initializer is not null)
            {
                init = decl.Initializer.Value;
            }
            else if (op is ISimpleAssignmentOperation { Target: ILocalReferenceOperation target }
                && SymbolEqualityComparer.Default.Equals(target.Local, localRef.Local))
            {
                // Local is reassigned; do not assume its initial value holds.
                return null;
            }
        }

        return init;
    }

    private static bool IsConstantTrue(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: true };

    private static bool IsConstantFalse(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: false };

    private static bool IsConstantNull(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: null };

    private enum CollectionEmptiness
    {
        Unknown,
        KnownEmpty,
        KnownNonEmpty,
    }

    private readonly struct CollectionInspection(CollectionEmptiness emptiness, bool hasHttpScheme, bool hasWildcardHost)
    {
        public static readonly CollectionInspection Empty = new(CollectionEmptiness.KnownEmpty, hasHttpScheme: false, hasWildcardHost: false);
        public static readonly CollectionInspection Unknown = new(CollectionEmptiness.Unknown, hasHttpScheme: false, hasWildcardHost: false);

        public CollectionEmptiness Emptiness { get; } = emptiness;
        public bool HasHttpScheme { get; } = hasHttpScheme;
        public bool HasWildcardHost { get; } = hasWildcardHost;
    }
}
