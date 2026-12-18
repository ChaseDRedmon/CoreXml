using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.AspNetCore;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AspNetCoreXmlAnalyzer : DiagnosticAnalyzer
{
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";
    public const string TargetTypeFullNameProperty = "TargetTypeFullName";
    public const string TargetTypeShortNameProperty = "TargetTypeShortName";
    public const string FixKindProperty = "FixKind";
    public const string FixKindPassContext = "PassContext";
    public const string FixKindAddXmlSerializable = "AddXmlSerializable";
    public const string FixKindMigrateAddFormatters = "MigrateAddFormatters";

    private static readonly ImmutableHashSet<string> s_reservedProblemKeys = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "type",
        "title",
        "status",
        "detail",
        "instance");

    private static readonly DiagnosticDescriptor s_passContextDirectlyRule = new(
        DiagnosticIds.PassContextDirectlyToAspNetCore,
        "Pass XmlSerializerContext directly instead of wrapping in SystemTextXmlOptions",
        "Pass '{0}' directly instead of wrapping it in 'new SystemTextXmlOptions({0})' to avoid the reflection-based overload in AOT/trimmed builds",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PassContextDirectlyToAspNetCore));

    private static readonly DiagnosticDescriptor s_duplicateFormattersRule = new(
        DiagnosticIds.DuplicateBclAndStxFormatters,
        "Do not register both BCL XML formatters and System.Text.Xml formatters",
        "'{0}' is registered alongside 'AddSystemTextXmlFormatters'; remove the legacy BCL XML formatter registration to avoid ambiguous content negotiation",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DuplicateBclAndStxFormatters));

    private static readonly DiagnosticDescriptor s_mutatedOptionsAfterRegRule = new(
        DiagnosticIds.MutatedOptionsAfterAspNetCoreRegistration,
        "Do not mutate XmlSerializerOptions after passing to System.Text.Xml.AspNetCore",
        "Mutating '{0}' after passing it to System.Text.Xml.AspNetCore is ignored or throws because SupportedEncodings and options are captured at registration",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MutatedOptionsAfterAspNetCoreRegistration));

    private static readonly DiagnosticDescriptor s_incompatibleAsyncOptionsRule = new(
        DiagnosticIds.IncompatibleAspNetCoreAsyncOptions,
        "Incompatible XmlSerializerOptions passed to System.Text.Xml.AspNetCore formatter",
        "Passing XmlSerializerOptions with {0} to System.Text.Xml.AspNetCore breaks asynchronous input formatting",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.IncompatibleAspNetCoreAsyncOptions));

    private static readonly DiagnosticDescriptor s_unnecessarySyncIORule = new(
        DiagnosticIds.UnnecessaryAllowSynchronousIO,
        "Avoid enabling AllowSynchronousIO when using System.Text.Xml.AspNetCore",
        "System.Text.Xml.AspNetCore streams XML asynchronously over Kestrel pipes; enabling AllowSynchronousIO is unnecessary for XML formatting",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnnecessaryAllowSynchronousIO));

    private static readonly DiagnosticDescriptor s_invalidProblemKeyRule = new(
        DiagnosticIds.InvalidProblemDetailsExtensionKey,
        "Invalid or reserved XML key written to ProblemDetails.Extensions",
        "ProblemDetails.Extensions key '{0}' is {1} and will fail when formatted as RFC 9457 XML",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidProblemDetailsExtensionKey));

    private static readonly DiagnosticDescriptor s_aspNetCoreContextRule = new(
        DiagnosticIds.AspNetCoreSerializerContextAot,
        "Use XmlSerializerContext and register [FromBody] models in System.Text.Xml.AspNetCore",
        "{0}",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.AspNetCoreSerializerContextAot),
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor s_migrateBclFormattersRule = new(
        DiagnosticIds.MigrateAspNetCoreBclXmlFormatters,
        "Migrate Microsoft.AspNetCore.Mvc.Formatters.Xml to System.Text.Xml.AspNetCore",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateAspNetCoreBclXmlFormatters));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_passContextDirectlyRule,
        s_duplicateFormattersRule,
        s_mutatedOptionsAfterRegRule,
        s_incompatibleAsyncOptionsRule,
        s_unnecessarySyncIORule,
        s_invalidProblemKeyRule,
        s_aspNetCoreContextRule,
        s_migrateBclFormattersRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? stxInputFormatter = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.AspNetCore.SystemTextXmlInputFormatter");
            INamedTypeSymbol? stxOutputFormatter = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.AspNetCore.SystemTextXmlOutputFormatter");
            INamedTypeSymbol? bclMvcXmlExtensions = startContext.Compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.MvcXmlMvcBuilderExtensions")
                ?? startContext.Compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.XmlSerializerMvcBuilderExtensions");
            INamedTypeSymbol? bclMvcCoreXmlExtensions = startContext.Compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.MvcXmlMvcCoreBuilderExtensions")
                ?? startContext.Compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.XmlDataContractSerializerMvcBuilderExtensions");
            INamedTypeSymbol? bclInputFormatter = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.Formatters.XmlSerializerInputFormatter");
            INamedTypeSymbol? bclOutputFormatter = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.Formatters.XmlSerializerOutputFormatter");
            INamedTypeSymbol? problemDetailsType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ProblemDetails");
            INamedTypeSymbol? httpValidationProblemType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpValidationProblemDetails");
            INamedTypeSymbol? kestrelOptionsType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions");
            INamedTypeSymbol? iisOptionsType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Builder.IISServerOptions");
            INamedTypeSymbol? fromBodyAttr = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.FromBodyAttribute");

            bool hasStxAspNetCore = symbols.StxAspNetCoreMvcBuilderExtensions is not null
                || symbols.StxAspNetCoreOptions is not null
                || stxInputFormatter is not null
                || stxOutputFormatter is not null;

            bool hasBclAspNetCoreXml = bclMvcXmlExtensions is not null
                || bclMvcCoreXmlExtensions is not null
                || bclInputFormatter is not null
                || bclOutputFormatter is not null;

            if (!hasStxAspNetCore && !hasBclAspNetCoreXml)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = hasStxAspNetCore
                ? XmlSerializerContextIndex.Build(startContext.Compilation, symbols)
                : XmlSerializerContextIndex.Empty;
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            var registeredContexts = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var fromBodyParams = new ConcurrentBag<(IParameterSymbol Param, Location Location)>();

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    symbols,
                    contextIndex,
                    isAotOrTrimmed,
                    hasStxAspNetCore,
                    bclMvcXmlExtensions,
                    bclMvcCoreXmlExtensions,
                    problemDetailsType,
                    httpValidationProblemType,
                    registeredContexts),
                OperationKind.Invocation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(
                    ctx,
                    symbols,
                    hasStxAspNetCore,
                    stxInputFormatter,
                    stxOutputFormatter,
                    bclInputFormatter,
                    bclOutputFormatter),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeSimpleAssignment(
                    ctx,
                    hasStxAspNetCore,
                    kestrelOptionsType,
                    iisOptionsType,
                    problemDetailsType,
                    httpValidationProblemType),
                OperationKind.SimpleAssignment);

            if (hasStxAspNetCore)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeBlockPatterns(ctx, symbols, bclMvcXmlExtensions, bclMvcCoreXmlExtensions));

                if (fromBodyAttr is not null)
                {
                    startContext.RegisterSymbolAction(ctx =>
                    {
                        var method = (IMethodSymbol)ctx.Symbol;
                        foreach (IParameterSymbol param in method.Parameters)
                        {
                            foreach (AttributeData attr in param.GetAttributes())
                            {
                                if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, fromBodyAttr))
                                {
                                    Location loc = param.Locations.FirstOrDefault() ?? Location.None;
                                    fromBodyParams.Add((param, loc));
                                    break;
                                }
                            }
                        }
                    }, SymbolKind.Method);

                    startContext.RegisterCompilationEndAction(endContext =>
                    {
                        if (registeredContexts.Count != 1)
                        {
                            return;
                        }

                        INamedTypeSymbol ctxType = registeredContexts.Keys.First();
                        if (!contextIndex.IsKnownGeneratedContext(ctxType))
                        {
                            return;
                        }

                        foreach ((IParameterSymbol param, Location loc) in fromBodyParams)
                        {
                            if (param.Type.TypeKind == TypeKind.TypeParameter
                                || contextIndex.IsTypeRegisteredOrBuiltIn(ctxType, param.Type))
                            {
                                continue;
                            }

                            ITypeSymbol unwrapped = XmlSerializerContextIndex.UnwrapNullable(param.Type);
                            ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                            props[FixKindProperty] = FixKindAddXmlSerializable;
                            props[ContextTypeFullNameProperty] = ctxType.ToDisplayString();
                            props[TargetTypeFullNameProperty] = unwrapped.ToDisplayString();
                            props[TargetTypeShortNameProperty] = unwrapped.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

                            endContext.ReportDiagnostic(Diagnostic.Create(
                                s_aspNetCoreContextRule,
                                loc,
                                DiagnosticSeverity.Warning,
                                additionalLocations: null,
                                properties: props.ToImmutable(),
                                $"[FromBody] model '{unwrapped.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not registered via [XmlSerializable] on '{ctxType.Name}' and will return HTTP 415/406 at runtime"));
                        }
                    });
                }
            }

            if (bclInputFormatter is not null || bclOutputFormatter is not null)
            {
                startContext.RegisterSymbolAction(ctx =>
                {
                    var named = (INamedTypeSymbol)ctx.Symbol;
                    if (named.TypeKind != TypeKind.Class || !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, ctx.Compilation.Assembly))
                    {
                        return;
                    }

                    if ((bclInputFormatter is not null && XmlSerializerContextIndex.DerivesFrom(named, bclInputFormatter))
                        || (bclOutputFormatter is not null && XmlSerializerContextIndex.DerivesFrom(named, bclOutputFormatter)))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            s_migrateBclFormattersRule,
                            named.Locations.FirstOrDefault() ?? Location.None,
                            $"'{named.Name}' subclasses a legacy BCL XML formatter; SystemTextXmlInputFormatter and SystemTextXmlOutputFormatter are sealed, so migrate customizations to XmlSerializerOptions or custom XmlConverter implementations"));
                    }
                }, SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        bool hasStxAspNetCore,
        INamedTypeSymbol? bclMvcXmlExtensions,
        INamedTypeSymbol? bclMvcDcExtensions,
        INamedTypeSymbol? problemDetailsType,
        INamedTypeSymbol? httpValidationProblemType,
        ConcurrentDictionary<INamedTypeSymbol, byte> registeredContexts)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX4020, STX4023, STX4026 on AddSystemTextXmlFormatters
        if (hasStxAspNetCore
            && symbols.StxAspNetCoreMvcBuilderExtensions is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxAspNetCoreMvcBuilderExtensions)
            && string.Equals(method.Name, "AddSystemTextXmlFormatters", StringComparison.Ordinal))
        {
            bool passedContextDirectly = false;
            bool passedExplicitOptions = false;

            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (symbols.StxXmlSerializerContext is not null
                    && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxXmlSerializerContext))
                {
                    passedContextDirectly = true;
                    if (UnwrapConversion(arg.Value).Type is INamedTypeSymbol ctxSym)
                    {
                        registeredContexts.TryAdd(ctxSym, 0);
                    }
                }
                else if (symbols.StxAspNetCoreOptions is not null
                    && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxAspNetCoreOptions)
                    && arg.ArgumentKind != ArgumentKind.DefaultValue
                    && arg.Value.ConstantValue is not { HasValue: true, Value: null })
                {
                    passedExplicitOptions = true;
                    CheckWrappedContextOptions(context, arg.Value, symbols, registeredContexts);
                    CheckIncompatibleOptionsArg(context, arg.Value, invocation.Syntax.GetLocation(), symbols);
                }
            }

            // STX4026: Reflection AddSystemTextXmlFormatters() when a single public XmlSerializerContext with Default exists
            if (!passedContextDirectly && !passedExplicitOptions)
            {
                INamedTypeSymbol? singleCtx = contextIndex.FindSinglePublicDefaultContext();
                if (singleCtx is not null)
                {
                    ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                    if (IsExtensionMethodSyntax(invocation))
                    {
                        props[FixKindProperty] = FixKindPassContext;
                        props[ContextTypeFullNameProperty] = singleCtx.ToDisplayString();
                        props[ContextTypeShortNameProperty] = singleCtx.Name;
                    }

                    DiagnosticSeverity severity = isAotOrTrimmed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_aspNetCoreContextRule,
                        invocation.Syntax.GetLocation(),
                        severity,
                        additionalLocations: null,
                        properties: props.ToImmutable(),
                        $"Pass '{singleCtx.Name}.Default' to AddSystemTextXmlFormatters to use source-generated XML formatting and enable NativeAOT"));
                }
            }

            return;
        }

        // STX4027: Migration from AddXmlSerializerFormatters / AddXmlDataContractSerializerFormatters
        bool isBclXmlExt = (method.Name is "AddXmlSerializerFormatters" or "AddXmlDataContractSerializerFormatters")
            && ((bclMvcXmlExtensions is not null && SymbolEqualityComparer.Default.Equals(containing, bclMvcXmlExtensions))
                || (bclMvcDcExtensions is not null && SymbolEqualityComparer.Default.Equals(containing, bclMvcDcExtensions)));

        if (isBclXmlExt)
        {
            // Skip STX4027 if chained directly with AddSystemTextXmlFormatters (STX4021 handles duplicate registration)
            if (hasStxAspNetCore && IsChainedWithAddSystemTextXmlFormatters(invocation, symbols))
            {
                return;
            }

            bool isDataContract = string.Equals(method.Name, "AddXmlDataContractSerializerFormatters", StringComparison.Ordinal);
            bool canAutoFix = hasStxAspNetCore && !isDataContract && IsExtensionMethodSyntax(invocation);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindMigrateAddFormatters)
                : ImmutableDictionary<string, string?>.Empty;

            string msg = isDataContract
                ? "Consider migrating 'AddXmlDataContractSerializerFormatters()' to 'AddSystemTextXmlFormatters(new SystemTextXmlOptions(DataContractXmlTypeInfoResolver.CreateOptions()))' or source-generated DataContract mode"
                : "Consider migrating 'AddXmlSerializerFormatters()' to 'AddSystemTextXmlFormatters()'";
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclFormattersRule,
                invocation.Syntax.GetLocation(),
                props,
                msg));
            return;
        }

        // STX4025: ProblemDetails.Extensions.Add("key", value)
        if (hasStxAspNetCore
            && problemDetailsType is not null
            && string.Equals(method.Name, "Add", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && invocation.Instance is IPropertyReferenceOperation extProp
            && string.Equals(extProp.Property.Name, "Extensions", StringComparison.Ordinal)
            && IsProblemDetailsOrDerived(extProp.Property.ContainingType, problemDetailsType)
            && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string key })
        {
            bool isHttpValidation = httpValidationProblemType is not null
                && DerivesFromOrEquals(extProp.Instance?.Type as INamedTypeSymbol, httpValidationProblemType);
            CheckProblemExtensionKey(context, key, isHttpValidation, invocation.Arguments[0].Syntax.GetLocation());
        }
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        bool hasStxAspNetCore,
        INamedTypeSymbol? stxInputFormatter,
        INamedTypeSymbol? stxOutputFormatter,
        INamedTypeSymbol? bclInputFormatter,
        INamedTypeSymbol? bclOutputFormatter)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // STX4020 & STX4023 on new SystemTextXmlInputFormatter(new SystemTextXmlOptions(ctx)) / OutputFormatter
        if (hasStxAspNetCore
            && ((stxInputFormatter is not null && SymbolEqualityComparer.Default.Equals(createdType, stxInputFormatter))
                || (stxOutputFormatter is not null && SymbolEqualityComparer.Default.Equals(createdType, stxOutputFormatter))))
        {
            if (creation.Arguments.Length == 1
                && symbols.StxAspNetCoreOptions is not null
                && SymbolEqualityComparer.Default.Equals(creation.Arguments[0].Parameter?.Type, symbols.StxAspNetCoreOptions))
            {
                CheckWrappedContextOptions(context, creation.Arguments[0].Value, symbols, registeredContexts: null);
                CheckIncompatibleOptionsArg(context, creation.Arguments[0].Value, creation.Syntax.GetLocation(), symbols);
            }

            return;
        }

        // STX4023 on new SystemTextXmlOptions(new XmlSerializerOptions { AllowDtd = true / Converters = ... })
        if (hasStxAspNetCore
            && symbols.StxAspNetCoreOptions is not null
            && SymbolEqualityComparer.Default.Equals(createdType, symbols.StxAspNetCoreOptions)
            && creation.Arguments.Length == 1
            && symbols.StxXmlSerializerOptions is not null
            && SymbolEqualityComparer.Default.Equals(creation.Arguments[0].Parameter?.Type, symbols.StxXmlSerializerOptions))
        {
            // Avoid double-reporting if directly nested inside AddSystemTextXmlFormatters / formatter ctor
            if (creation.Parent is not IArgumentOperation)
            {
                CheckIncompatibleSerializerOptions(context, creation.Arguments[0].Value, creation.Syntax.GetLocation(), symbols);
            }

            return;
        }

        // STX4027: new XmlSerializerInputFormatter / new XmlSerializerOutputFormatter
        if ((bclInputFormatter is not null && SymbolEqualityComparer.Default.Equals(createdType, bclInputFormatter))
            || (bclOutputFormatter is not null && SymbolEqualityComparer.Default.Equals(createdType, bclOutputFormatter)))
        {
            string target = bclInputFormatter is not null && SymbolEqualityComparer.Default.Equals(createdType, bclInputFormatter)
                ? "SystemTextXmlInputFormatter"
                : "SystemTextXmlOutputFormatter";
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclFormattersRule,
                creation.Syntax.GetLocation(),
                $"Consider migrating '{createdType.Name}' to '{target}' (or 'AddSystemTextXmlFormatters()')"));
        }
    }

    private static void AnalyzeSimpleAssignment(
        OperationAnalysisContext context,
        bool hasStxAspNetCore,
        INamedTypeSymbol? kestrelOptionsType,
        INamedTypeSymbol? iisOptionsType,
        INamedTypeSymbol? problemDetailsType,
        INamedTypeSymbol? httpValidationProblemType)
    {
        if (!hasStxAspNetCore)
        {
            return;
        }

        var assignment = (ISimpleAssignmentOperation)context.Operation;

        // STX4024: AllowSynchronousIO = true on KestrelServerOptions / IISServerOptions
        if (assignment.Target is IPropertyReferenceOperation propRef
            && string.Equals(propRef.Property.Name, "AllowSynchronousIO", StringComparison.Ordinal)
            && assignment.Value.ConstantValue is { HasValue: true, Value: true })
        {
            INamedTypeSymbol? owner = propRef.Property.ContainingType;
            if ((kestrelOptionsType is not null && SymbolEqualityComparer.Default.Equals(owner, kestrelOptionsType))
                || (iisOptionsType is not null && SymbolEqualityComparer.Default.Equals(owner, iisOptionsType)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unnecessarySyncIORule,
                    assignment.Syntax.GetLocation()));
                return;
            }
        }

        // STX4025: problem.Extensions["key"] = value;
        if (problemDetailsType is not null
            && assignment.Target is IPropertyReferenceOperation { Property.IsIndexer: true, Arguments.Length: 1 } indexer
            && indexer.Instance is IPropertyReferenceOperation extProp
            && string.Equals(extProp.Property.Name, "Extensions", StringComparison.Ordinal)
            && IsProblemDetailsOrDerived(extProp.Property.ContainingType, problemDetailsType)
            && indexer.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string key })
        {
            bool isHttpValidation = httpValidationProblemType is not null
                && DerivesFromOrEquals(extProp.Instance?.Type as INamedTypeSymbol, httpValidationProblemType);
            CheckProblemExtensionKey(context, key, isHttpValidation, indexer.Arguments[0].Syntax.GetLocation());
        }
    }

    private static void AnalyzeBlockPatterns(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? bclMvcXmlExtensions,
        INamedTypeSymbol? bclMvcDcExtensions)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            // STX4021: Duplicate AddXmlSerializerFormatters / AddXmlDataContractSerializerFormatters + AddSystemTextXmlFormatters
            List<IInvocationOperation>? stxRegCalls = null;
            List<IInvocationOperation>? bclRegCalls = null;

            // STX4022: Local XmlSerializerOptions registered via new SystemTextXmlOptions(opts) or AddSystemTextXmlFormatters
            Dictionary<ILocalSymbol, List<(int End, SyntaxNode? ScopeContainer, SyntaxNode? Callable)>>? registeredOpts = null;
            Dictionary<ILocalSymbol, List<int>>? reassignedOpts = null;

            foreach (IOperation op in block.Descendants())
            {
                if (op is IInvocationOperation inv)
                {
                    INamedTypeSymbol? containing = inv.TargetMethod.ContainingType;
                    if (symbols.StxAspNetCoreMvcBuilderExtensions is not null
                        && SymbolEqualityComparer.Default.Equals(containing, symbols.StxAspNetCoreMvcBuilderExtensions)
                        && string.Equals(inv.TargetMethod.Name, "AddSystemTextXmlFormatters", StringComparison.Ordinal))
                    {
                        (stxRegCalls ??= []).Add(inv);
                    }
                    else if (inv.TargetMethod.Name is "AddXmlSerializerFormatters" or "AddXmlDataContractSerializerFormatters"
                        && ((bclMvcXmlExtensions is not null && SymbolEqualityComparer.Default.Equals(containing, bclMvcXmlExtensions))
                            || (bclMvcDcExtensions is not null && SymbolEqualityComparer.Default.Equals(containing, bclMvcDcExtensions))))
                    {
                        (bclRegCalls ??= []).Add(inv);
                    }
                }
                else if (op is IObjectCreationOperation creation
                    && symbols.StxAspNetCoreOptions is not null
                    && SymbolEqualityComparer.Default.Equals(creation.Type, symbols.StxAspNetCoreOptions)
                    && creation.Arguments.Length == 1
                    && UnwrapConversion(creation.Arguments[0].Value) is ILocalReferenceOperation optLocal
                    && symbols.StxXmlSerializerOptions is not null
                    && SymbolEqualityComparer.Default.Equals(optLocal.Type, symbols.StxXmlSerializerOptions))
                {
                    StatementSyntax? stmt = creation.Syntax.FirstAncestorOrSelf<StatementSyntax>();
                    SyntaxNode? scopeContainer = stmt?.Parent is GlobalStatementSyntax gs ? gs.Parent : stmt?.Parent as BlockSyntax;
                    SyntaxNode? callable = FindEnclosingCallable(creation.Syntax);
                    registeredOpts ??= new Dictionary<ILocalSymbol, List<(int End, SyntaxNode? ScopeContainer, SyntaxNode? Callable)>>(SymbolEqualityComparer.Default);
                    if (!registeredOpts.TryGetValue(optLocal.Local, out List<(int End, SyntaxNode? ScopeContainer, SyntaxNode? Callable)>? list))
                    {
                        list = [];
                        registeredOpts[optLocal.Local] = list;
                    }

                    list.Add((creation.Syntax.Span.End, scopeContainer, callable));
                }
                else if (op is ISimpleAssignmentOperation assign && registeredOpts is not null)
                {
                    if (assign.Target is ILocalReferenceOperation targetLocal
                        && symbols.StxXmlSerializerOptions is not null
                        && SymbolEqualityComparer.Default.Equals(targetLocal.Type, symbols.StxXmlSerializerOptions)
                        && registeredOpts.ContainsKey(targetLocal.Local))
                    {
                        reassignedOpts ??= new Dictionary<ILocalSymbol, List<int>>(SymbolEqualityComparer.Default);
                        if (!reassignedOpts.TryGetValue(targetLocal.Local, out List<int>? list))
                        {
                            list = [];
                            reassignedOpts[targetLocal.Local] = list;
                        }

                        list.Add(assign.Syntax.SpanStart);
                    }
                    else if (assign.Parent is not IObjectOrCollectionInitializerOperation
                        && assign.Target is IPropertyReferenceOperation propRef
                        && symbols.StxXmlSerializerOptions is not null
                        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, symbols.StxXmlSerializerOptions)
                        && propRef.Instance is ILocalReferenceOperation localRef
                        && registeredOpts.TryGetValue(localRef.Local, out List<(int End, SyntaxNode? ScopeContainer, SyntaxNode? Callable)>? regPoints))
                    {
                        int mutPos = assign.Syntax.SpanStart;
                        SyntaxNode? mutCallable = FindEnclosingCallable(assign.Syntax);
                        foreach ((int regEnd, SyntaxNode? scopeContainer, SyntaxNode? regCallable) in regPoints)
                        {
                            if (mutPos <= regEnd
                                || !ReferenceEquals(mutCallable, regCallable)
                                || scopeContainer is null
                                || !scopeContainer.Span.Contains(assign.Syntax.Span))
                            {
                                continue;
                            }

                            if (reassignedOpts is not null
                                && reassignedOpts.TryGetValue(localRef.Local, out List<int>? reassignPositions)
                                && reassignPositions.Exists(p => p > regEnd && p < mutPos))
                            {
                                continue;
                            }

                            context.ReportDiagnostic(Diagnostic.Create(
                                s_mutatedOptionsAfterRegRule,
                                assign.Syntax.GetLocation(),
                                localRef.Local.Name));
                            break;
                        }
                    }
                }
            }

            if (stxRegCalls is not null && bclRegCalls is not null)
            {
                foreach (IInvocationOperation bclCall in bclRegCalls)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_duplicateFormattersRule,
                        bclCall.Syntax.GetLocation(),
                        bclCall.TargetMethod.Name));
                }
            }
        }
    }

    private static void CheckWrappedContextOptions(
        OperationAnalysisContext context,
        IOperation optionsArgValue,
        WellKnownSymbols symbols,
        ConcurrentDictionary<INamedTypeSymbol, byte>? registeredContexts)
    {
        if (UnwrapConversion(optionsArgValue) is not IObjectCreationOperation optCreation
            || symbols.StxAspNetCoreOptions is null
            || !SymbolEqualityComparer.Default.Equals(optCreation.Type, symbols.StxAspNetCoreOptions)
            || optCreation.Arguments.Length != 1
            || symbols.StxXmlSerializerContext is null
            || !SymbolEqualityComparer.Default.Equals(optCreation.Arguments[0].Parameter?.Type, symbols.StxXmlSerializerContext))
        {
            return;
        }

        if (registeredContexts is not null && UnwrapConversion(optCreation.Arguments[0].Value).Type is INamedTypeSymbol ctxSym)
        {
            registeredContexts.TryAdd(ctxSym, 0);
        }

        context.ReportDiagnostic(Diagnostic.Create(
            s_passContextDirectlyRule,
            optCreation.Syntax.GetLocation(),
            optCreation.Arguments[0].Value.Syntax.ToString()));
    }

    private static void CheckIncompatibleOptionsArg(
        OperationAnalysisContext context,
        IOperation optionsArgValue,
        Location reportLocation,
        WellKnownSymbols symbols)
    {
        if (UnwrapConversion(optionsArgValue) is IObjectCreationOperation optCreation
            && symbols.StxAspNetCoreOptions is not null
            && SymbolEqualityComparer.Default.Equals(optCreation.Type, symbols.StxAspNetCoreOptions)
            && optCreation.Arguments.Length == 1
            && symbols.StxXmlSerializerOptions is not null
            && SymbolEqualityComparer.Default.Equals(optCreation.Arguments[0].Parameter?.Type, symbols.StxXmlSerializerOptions))
        {
            CheckIncompatibleSerializerOptions(context, optCreation.Arguments[0].Value, reportLocation, symbols);
        }
    }

    private static void CheckIncompatibleSerializerOptions(
        OperationAnalysisContext context,
        IOperation serializerOptsExpr,
        Location reportLocation,
        WellKnownSymbols symbols)
    {
        IOperation unwrapped = UnwrapConversion(serializerOptsExpr);
        if (unwrapped is IObjectCreationOperation serCreation)
        {
            CheckSerializerOptionsCreation(context, serCreation, reportLocation);
            return;
        }

        if (unwrapped is not ILocalReferenceOperation localRef)
        {
            return;
        }

        IOperation root = serializerOptsExpr;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op.Syntax.SpanStart >= serializerOptsExpr.Syntax.SpanStart)
            {
                continue;
            }

            if (op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol, localRef.Local)
                && decl.Initializer?.Value is IObjectCreationOperation initCreation
                && CheckSerializerOptionsCreation(context, initCreation, reportLocation))
            {
                return;
            }

            if (op is ISimpleAssignmentOperation assign
                && assign.Target is IPropertyReferenceOperation propRef
                && propRef.Instance is ILocalReferenceOperation targetLocal
                && SymbolEqualityComparer.Default.Equals(targetLocal.Local, localRef.Local)
                && string.Equals(propRef.Property.Name, "AllowDtd", StringComparison.Ordinal)
                && assign.Value.ConstantValue is { HasValue: true, Value: true })
            {
                context.ReportDiagnostic(Diagnostic.Create(s_incompatibleAsyncOptionsRule, reportLocation, "AllowDtd = true"));
                return;
            }

            if (op is IInvocationOperation addCall
                && string.Equals(addCall.TargetMethod.Name, "Add", StringComparison.Ordinal)
                && addCall.Instance is IPropertyReferenceOperation convProp
                && string.Equals(convProp.Property.Name, "Converters", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(convProp.Property.ContainingType, symbols.StxXmlSerializerOptions)
                && convProp.Instance is ILocalReferenceOperation convLocal
                && SymbolEqualityComparer.Default.Equals(convLocal.Local, localRef.Local))
            {
                context.ReportDiagnostic(Diagnostic.Create(s_incompatibleAsyncOptionsRule, reportLocation, "custom Converters"));
                return;
            }
        }
    }

    private static bool CheckSerializerOptionsCreation(
        OperationAnalysisContext context,
        IObjectCreationOperation creation,
        Location reportLocation)
    {
        if (creation.Initializer is null)
        {
            return false;
        }

        foreach (IOperation init in creation.Initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation assign
                && assign.Target is IPropertyReferenceOperation propRef
                && string.Equals(propRef.Property.Name, "AllowDtd", StringComparison.Ordinal)
                && assign.Value.ConstantValue is { HasValue: true, Value: true })
            {
                context.ReportDiagnostic(Diagnostic.Create(s_incompatibleAsyncOptionsRule, reportLocation, "AllowDtd = true"));
                return true;
            }

            if (init is IMemberInitializerOperation memberInit
                && memberInit.InitializedMember is IPropertyReferenceOperation collProp
                && string.Equals(collProp.Property.Name, "Converters", StringComparison.Ordinal)
                && memberInit.Initializer.Initializers.Length > 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(s_incompatibleAsyncOptionsRule, reportLocation, "custom Converters"));
                return true;
            }
        }

        return false;
    }

    private static void CheckProblemExtensionKey(
        OperationAnalysisContext context,
        string key,
        bool isHttpValidationProblemDetails,
        Location location)
    {
        if (s_reservedProblemKeys.Contains(key)
            || (isHttpValidationProblemDetails && string.Equals(key, "errors", StringComparison.Ordinal)))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidProblemKeyRule,
                location,
                key,
                "a reserved RFC 9457 ProblemDetails member name"));
            return;
        }

        if (!XmlNameValidator.IsValidNCName(key))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidProblemKeyRule,
                location,
                key,
                "not a valid XML NCName"));
        }
    }

    private static bool IsChainedWithAddSystemTextXmlFormatters(IInvocationOperation bclCall, WellKnownSymbols symbols)
    {
        if (symbols.StxAspNetCoreMvcBuilderExtensions is null)
        {
            return false;
        }

        IOperation root = bclCall;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is IInvocationOperation inv
                && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxAspNetCoreMvcBuilderExtensions)
                && string.Equals(inv.TargetMethod.Name, "AddSystemTextXmlFormatters", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProblemDetailsOrDerived(INamedTypeSymbol? type, INamedTypeSymbol problemDetailsType) =>
        DerivesFromOrEquals(type, problemDetailsType);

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

    private static bool IsExtensionMethodSyntax(IInvocationOperation invocation) =>
        invocation.Arguments.Length > 0 && invocation.Arguments[0].Syntax is not ArgumentSyntax;

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static SyntaxNode? FindEnclosingCallable(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax
                or BaseMethodDeclarationSyntax
                or AccessorDeclarationSyntax)
            {
                return current;
            }
        }

        return null;
    }
}
