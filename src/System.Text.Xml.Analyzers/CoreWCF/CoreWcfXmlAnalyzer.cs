using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.CoreWCF;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreWcfXmlAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";
    public const string FixKindRemovePreserveRefs = "RemovePreserveRefs";
    public const string FixKindPassContextType = "PassContextType";
    public const string FixKindEnableFormatFaults = "EnableFormatFaults";
    public const string FixKindMigrateMtom = "MigrateMtom";

    private static readonly DiagnosticDescriptor s_unsupportedFormatRule = new(
        DiagnosticIds.UnsupportedCoreWcfFormat,
        "UseSystemTextXml is not supported with RPC, SOAP-encoded, or MessageVersion.None contracts",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsupportedCoreWcfFormat));

    private static readonly DiagnosticDescriptor s_invalidContextTypeRule = new(
        DiagnosticIds.InvalidCoreWcfContextType,
        "Invalid SerializerContextType passed to UseSystemTextXml",
        "'{0}' is not a valid SerializerContextType for [UseSystemTextXml]; provide a concrete XmlSerializerContext with a public static Default property or parameterless constructor",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidCoreWcfContextType));

    private static readonly DiagnosticDescriptor s_unsupportedOpShapeRule = new(
        DiagnosticIds.UnsupportedCoreWcfOperationOrMessageContract,
        "Unsupported operation signature or MessageContract shape for UseSystemTextXml",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsupportedCoreWcfOperationOrMessageContract));

    private static readonly DiagnosticDescriptor s_invalidUseStxUsageRule = new(
        DiagnosticIds.InvalidUseSystemTextXmlUsage,
        "Invalid PreserveObjectReferences or missing OperationContract with UseSystemTextXml",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidUseSystemTextXmlUsage));

    private static readonly DiagnosticDescriptor s_wsdlAttributeDriftRule = new(
        DiagnosticIds.CoreWcfWsdlAttributeDrift,
        "Potential WSDL-to-wire attribute drift on XmlSerializerFormat DTO",
        "Type '{0}' is used with [UseSystemTextXml] and [XmlSerializerFormat] and mixes System.Text.Xml.Serialization and System.Xml.Serialization attributes; keep both synchronized for WSDL export",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CoreWcfWsdlAttributeDrift));

    private static readonly DiagnosticDescriptor s_preferContextAndFaultsRule = new(
        DiagnosticIds.PreferCoreWcfContextAndFaultFormatting,
        "Pass XmlSerializerContext type or enable FormatFaults on UseSystemTextXml",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferCoreWcfContextAndFaultFormatting));

    private static readonly DiagnosticDescriptor s_migrateStockCoreWcfRule = new(
        DiagnosticIds.MigrateStockCoreWcfToStx,
        "Migrate stock CoreWCF XML, MTOM, fault, or WS-Addressing usage to System.Text.Xml.CoreWCF",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateStockCoreWcfToStx));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_unsupportedFormatRule,
        s_invalidContextTypeRule,
        s_unsupportedOpShapeRule,
        s_invalidUseStxUsageRule,
        s_wsdlAttributeDriftRule,
        s_preferContextAndFaultsRule,
        s_migrateStockCoreWcfRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? opContractAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.OperationContractAttribute");
            INamedTypeSymbol? xmlFormatAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.XmlSerializerFormatAttribute");
            INamedTypeSymbol? dcFormatAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.DataContractFormatAttribute");
            INamedTypeSymbol? faultContractAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.FaultContractAttribute");
            INamedTypeSymbol? msgContractAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.MessageContractAttribute");
            INamedTypeSymbol? msgBodyAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.MessageBodyMemberAttribute");
            INamedTypeSymbol? msgHeaderAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.MessageHeaderAttribute");
            INamedTypeSymbol? msgHeaderArrayAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.MessageHeaderArrayAttribute");
            INamedTypeSymbol? coreWcfMessage = startContext.Compilation.GetTypeByMetadataName("CoreWCF.Channels.Message");
            INamedTypeSymbol? coreWcfMtomElement = startContext.Compilation.GetTypeByMetadataName("CoreWCF.Channels.MtomMessageEncodingBindingElement");
            INamedTypeSymbol? coreWcfMessageHeaders = startContext.Compilation.GetTypeByMetadataName("CoreWCF.Channels.MessageHeaders");
            INamedTypeSymbol? streamType = startContext.Compilation.GetTypeByMetadataName("System.IO.Stream");

            bool hasStxCoreWcf = symbols.StxUseSystemTextXmlAttribute is not null;
            bool hasCoreWcf = opContractAttr is not null || coreWcfMtomElement is not null || coreWcfMessageHeaders is not null;
            if (!hasStxCoreWcf && !hasCoreWcf)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = hasStxCoreWcf
                ? XmlSerializerContextIndex.Build(startContext.Compilation, symbols)
                : XmlSerializerContextIndex.Empty;
            var reportedDriftDtos = new System.Collections.Concurrent.ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);

            startContext.RegisterSymbolAction(
                ctx => AnalyzeMethod(
                    ctx,
                    symbols,
                    contextIndex,
                    reportedDriftDtos,
                    opContractAttr,
                    xmlFormatAttr,
                    dcFormatAttr,
                    faultContractAttr,
                    msgContractAttr,
                    msgBodyAttr,
                    msgHeaderAttr,
                    msgHeaderArrayAttr,
                    coreWcfMessage,
                    streamType),
                SymbolKind.Method);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, hasStxCoreWcf, coreWcfMtomElement),
                OperationKind.ObjectCreation);

            if (coreWcfMessageHeaders is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeInvocation(ctx, coreWcfMessageHeaders),
                    OperationKind.Invocation);
            }
        });
    }

    private static void AnalyzeMethod(
        SymbolAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        System.Collections.Concurrent.ConcurrentDictionary<INamedTypeSymbol, byte> reportedDriftDtos,
        INamedTypeSymbol? opContractAttr,
        INamedTypeSymbol? xmlFormatAttr,
        INamedTypeSymbol? dcFormatAttr,
        INamedTypeSymbol? faultContractAttr,
        INamedTypeSymbol? msgContractAttr,
        INamedTypeSymbol? msgBodyAttr,
        INamedTypeSymbol? msgHeaderAttr,
        INamedTypeSymbol? msgHeaderArrayAttr,
        INamedTypeSymbol? coreWcfMessage,
        INamedTypeSymbol? streamType)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.MethodKind != MethodKind.Ordinary
            || !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, context.Compilation.Assembly))
        {
            return;
        }

        AttributeData? useStxAttr = symbols.StxUseSystemTextXmlAttribute is not null
            ? FindAttribute(method, symbols.StxUseSystemTextXmlAttribute)
            : null;
        bool hasOpContract = opContractAttr is not null && FindAttribute(method, opContractAttr) is not null;

        if (useStxAttr is null)
        {
            // STX5007: Stock CoreWCF [OperationContract] without [UseSystemTextXml]
            if (hasOpContract && symbols.StxUseSystemTextXmlAttribute is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateStockCoreWcfRule,
                    method.Locations.FirstOrDefault() ?? Location.None,
                    $"Consider applying [UseSystemTextXml] to document/literal CoreWCF operation '{method.Name}'"));
            }

            return;
        }

        Location attrLoc = useStxAttr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
            ?? method.Locations.FirstOrDefault()
            ?? Location.None;

        // STX5004(a): [UseSystemTextXml] applied without [OperationContract]
        if (opContractAttr is not null && !hasOpContract)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidUseStxUsageRule,
                attrLoc,
                $"[UseSystemTextXml] on '{method.Name}' requires [OperationContract]"));
        }

        // Check [XmlSerializerFormat] / [DataContractFormat] on method or containing contract type
        AttributeData? xmlFmt = xmlFormatAttr is not null
            ? FindAttribute(method, xmlFormatAttr) ?? FindAttribute(method.ContainingType, xmlFormatAttr)
            : null;
        AttributeData? dcFmt = dcFormatAttr is not null
            ? FindAttribute(method, dcFormatAttr) ?? FindAttribute(method.ContainingType, dcFormatAttr)
            : null;

        // STX5001: Unsupported RPC or SOAP-encoded format
        if (xmlFmt is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> named in xmlFmt.NamedArguments)
            {
                if (string.Equals(named.Key, "Use", StringComparison.Ordinal) && named.Value.Value is int useVal && useVal != 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedFormatRule,
                        attrLoc,
                        $"[UseSystemTextXml] on '{method.Name}' does not support [XmlSerializerFormat(Use = Encoded)]"));
                }
                else if (string.Equals(named.Key, "Style", StringComparison.Ordinal) && named.Value.Value is int styleVal && styleVal != 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedFormatRule,
                        attrLoc,
                        $"[UseSystemTextXml] on '{method.Name}' does not support [XmlSerializerFormat(Style = Rpc)]"));
                }
            }
        }

        if (dcFmt is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> named in dcFmt.NamedArguments)
            {
                if (string.Equals(named.Key, "Style", StringComparison.Ordinal) && named.Value.Value is int styleVal && styleVal != 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedFormatRule,
                        attrLoc,
                        $"[UseSystemTextXml] on '{method.Name}' does not support [DataContractFormat(Style = Rpc)]"));
                }
            }
        }

        // STX5004(b): PreserveObjectReferences = true with [XmlSerializerFormat]
        bool hasPreserveRefs = false;
        bool hasExplicitFormatFaults = false;
        ITypeSymbol? contextTypeArg = null;

        if (useStxAttr.ConstructorArguments.Length == 1 && useStxAttr.ConstructorArguments[0].Value is ITypeSymbol ctorType)
        {
            contextTypeArg = ctorType;
        }

        foreach (KeyValuePair<string, TypedConstant> named in useStxAttr.NamedArguments)
        {
            if (string.Equals(named.Key, "SerializerContextType", StringComparison.Ordinal) && named.Value.Value is ITypeSymbol propType)
            {
                contextTypeArg = propType;
            }
            else if (string.Equals(named.Key, "PreserveObjectReferences", StringComparison.Ordinal) && named.Value.Value is true)
            {
                hasPreserveRefs = true;
            }
            else if (string.Equals(named.Key, "FormatFaults", StringComparison.Ordinal))
            {
                hasExplicitFormatFaults = true;
            }
        }

        if (hasPreserveRefs && xmlFmt is not null)
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindRemovePreserveRefs);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidUseStxUsageRule,
                attrLoc,
                props,
                "PreserveObjectReferences = true is ignored when [XmlSerializerFormat] is active (DataContract mode only)"));
        }

        // STX5002: Validate SerializerContextType
        if (contextTypeArg is not null)
        {
            bool validCtx = contextTypeArg is INamedTypeSymbol ctxNamed
                && !ctxNamed.IsAbstract
                && !ctxNamed.IsUnboundGenericType
                && !ctxNamed.IsGenericType
                && symbols.StxXmlSerializerContext is not null
                && XmlSerializerContextIndex.DerivesFrom(ctxNamed, symbols.StxXmlSerializerContext)
                && (XmlSerializerContextIndex.HasPublicDefaultProperty(ctxNamed) || HasPublicParameterlessCtor(ctxNamed));

            if (!validCtx)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidContextTypeRule,
                    attrLoc,
                    contextTypeArg.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
        }

        // STX5003: Unsupported operation signatures & MessageContract shapes
        ValidateOperationShape(context, method, attrLoc, msgContractAttr, msgBodyAttr, msgHeaderAttr, msgHeaderArrayAttr, coreWcfMessage, streamType);

        // STX5005: WSDL-to-wire attribute drift on [XmlSerializerFormat] DTOs
        if (xmlFmt is not null)
        {
            CheckWsdlAttributeDrift(context, method, reportedDriftDtos);
        }

        // STX5006: Parameterless [UseSystemTextXml] when XmlSerializerContext covers DTOs, or [FaultContract] without FormatFaults = true
        if (contextTypeArg is null)
        {
            INamedTypeSymbol? candidateCtx = FindCoveringContextForOperation(method, contextIndex);
            if (candidateCtx is not null)
            {
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props[FixKindProperty] = FixKindPassContextType;
                props[ContextTypeFullNameProperty] = candidateCtx.ToDisplayString();
                props[ContextTypeShortNameProperty] = candidateCtx.Name;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferContextAndFaultsRule,
                    attrLoc,
                    props.ToImmutable(),
                    $"Pass 'typeof({candidateCtx.Name})' to [UseSystemTextXml] on '{method.Name}' for source-generated SOAP serialization"));
            }
        }

        if (!hasExplicitFormatFaults && faultContractAttr is not null && FindAttribute(method, faultContractAttr) is not null)
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindEnableFormatFaults);
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferContextAndFaultsRule,
                attrLoc,
                props,
                $"Operation '{method.Name}' declares [FaultContract]; set 'FormatFaults = true' on [UseSystemTextXml] to serialize typed SOAP faults with System.Text.Xml"));
        }
    }

    private static void ValidateOperationShape(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        Location attrLoc,
        INamedTypeSymbol? msgContractAttr,
        INamedTypeSymbol? msgBodyAttr,
        INamedTypeSymbol? msgHeaderAttr,
        INamedTypeSymbol? msgHeaderArrayAttr,
        INamedTypeSymbol? coreWcfMessage,
        INamedTypeSymbol? streamType)
    {
        var partTypes = new List<ITypeSymbol>();
        foreach (IParameterSymbol p in method.Parameters)
        {
            partTypes.Add(p.Type);
        }

        ITypeSymbol unwrappedReturn = UnwrapTaskType(method.ReturnType);
        if (unwrappedReturn.SpecialType != SpecialType.System_Void)
        {
            partTypes.Add(unwrappedReturn);
        }

        bool hasStreamParam = false;
        int nonStreamParams = 0;

        foreach (IParameterSymbol p in method.Parameters)
        {
            if (coreWcfMessage is not null && DerivesFromOrEquals(p.Type as INamedTypeSymbol, coreWcfMessage))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedOpShapeRule,
                    attrLoc,
                    $"[UseSystemTextXml] on '{method.Name}' does not support untyped CoreWCF Message parameters"));
                return;
            }

            if (streamType is not null && DerivesFromOrEquals(p.Type as INamedTypeSymbol, streamType))
            {
                hasStreamParam = true;
                if (!SymbolEqualityComparer.Default.Equals(p.Type, streamType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedOpShapeRule,
                        attrLoc,
                        $"[UseSystemTextXml] on '{method.Name}' does not support derived Stream parameter '{p.Type.Name}'; use System.IO.Stream"));
                    return;
                }
            }
            else
            {
                nonStreamParams++;
            }
        }

        if (hasStreamParam && nonStreamParams > 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsupportedOpShapeRule,
                attrLoc,
                $"[UseSystemTextXml] on '{method.Name}' cannot mix Stream with additional parameters"));
            return;
        }

        if (coreWcfMessage is not null && DerivesFromOrEquals(unwrappedReturn as INamedTypeSymbol, coreWcfMessage))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsupportedOpShapeRule,
                attrLoc,
                $"[UseSystemTextXml] on '{method.Name}' does not support untyped CoreWCF Message return values"));
            return;
        }

        // Validate [MessageContract] DTO shapes
        if (msgContractAttr is null)
        {
            return;
        }

        foreach (ITypeSymbol partType in partTypes)
        {
            if (partType is not INamedTypeSymbol named)
            {
                continue;
            }

            AttributeData? mcAttr = FindAttribute(named, msgContractAttr);
            if (mcAttr is null)
            {
                continue;
            }

            bool isWrapped = true;
            foreach (KeyValuePair<string, TypedConstant> na in mcAttr.NamedArguments)
            {
                if (string.Equals(na.Key, "IsWrapped", StringComparison.Ordinal) && na.Value.Value is bool b)
                {
                    isWrapped = b;
                }
            }

            int bodyCount = 0;
            foreach (ISymbol member in named.GetMembers())
            {
                if (member is not (IPropertySymbol or IFieldSymbol) || member.IsStatic)
                {
                    continue;
                }

                ITypeSymbol memberType = member is IPropertySymbol prop ? prop.Type : ((IFieldSymbol)member).Type;
                if (msgBodyAttr is not null && FindAttribute(member, msgBodyAttr) is not null)
                {
                    bodyCount++;
                }

                if (msgHeaderArrayAttr is not null && FindAttribute(member, msgHeaderArrayAttr) is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsupportedOpShapeRule,
                        attrLoc,
                        $"[MessageHeaderArray] member '{named.Name}.{member.Name}' is not supported by [UseSystemTextXml]"));
                }

                if (msgHeaderAttr is not null && FindAttribute(member, msgHeaderAttr) is { } hdrAttr)
                {
                    if ((streamType is not null && DerivesFromOrEquals(memberType as INamedTypeSymbol, streamType))
                        || (coreWcfMessage is not null && DerivesFromOrEquals(memberType as INamedTypeSymbol, coreWcfMessage))
                        || (memberType is INamedTypeSymbol hdrNamed && string.Equals(hdrNamed.OriginalDefinition.ToDisplayString(), "CoreWCF.MessageHeader<T>", StringComparison.Ordinal)))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsupportedOpShapeRule,
                            attrLoc,
                            $"[MessageHeader] member '{named.Name}.{member.Name}' has unsupported type '{memberType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' for [UseSystemTextXml]"));
                    }

                    foreach (KeyValuePair<string, TypedConstant> ha in hdrAttr.NamedArguments)
                    {
                        if (string.Equals(ha.Key, "Actor", StringComparison.Ordinal) && ha.Value.Value is string actor)
                        {
                            if (string.Equals(actor, "http://www.w3.org/2003/05/soap-envelope/role/none", StringComparison.Ordinal)
                                || (!string.IsNullOrEmpty(actor) && !Uri.IsWellFormedUriString(actor, UriKind.Absolute)))
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    s_unsupportedOpShapeRule,
                                    attrLoc,
                                    $"[MessageHeader] member '{named.Name}.{member.Name}' specifies an unsupported SOAP Actor/Role URI '{actor}'"));
                            }
                        }
                        else if (string.Equals(ha.Key, "Namespace", StringComparison.Ordinal)
                            && ha.Value.Value is string ns
                            && (string.Equals(ns, "http://www.w3.org/2005/08/addressing", StringComparison.Ordinal)
                                || string.Equals(ns, "http://schemas.xmlsoap.org/ws/2004/08/addressing", StringComparison.Ordinal)))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_unsupportedOpShapeRule,
                                attrLoc,
                                $"[MessageHeader] member '{named.Name}.{member.Name}' cannot target the WS-Addressing namespace; use WsAddressingCoreWcfExtensions instead"));
                        }
                    }
                }
            }

            if (!isWrapped && bodyCount > 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsupportedOpShapeRule,
                    attrLoc,
                    $"[MessageContract(IsWrapped = false)] type '{named.Name}' declares {bodyCount.ToString(System.Globalization.CultureInfo.InvariantCulture)} body members; bare contracts support at most 1 body member"));
            }
        }
    }

    private static void CheckWsdlAttributeDrift(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        System.Collections.Concurrent.ConcurrentDictionary<INamedTypeSymbol, byte> reportedDriftDtos)
    {
        foreach (IParameterSymbol p in method.Parameters)
        {
            CheckDtoDrift(context, p.Type, reportedDriftDtos);
        }

        CheckDtoDrift(context, UnwrapTaskType(method.ReturnType), reportedDriftDtos);
    }

    private static void CheckDtoDrift(
        SymbolAnalysisContext context,
        ITypeSymbol type,
        System.Collections.Concurrent.ConcurrentDictionary<INamedTypeSymbol, byte> reportedDriftDtos)
    {
        if (type is not INamedTypeSymbol named
            || named.SpecialType != SpecialType.None
            || !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, context.Compilation.Assembly)
            || !reportedDriftDtos.TryAdd(named, 0))
        {
            return;
        }

        bool hasStxAttr = HasNamespaceAttribute(named, "System.Text.Xml.Serialization");
        bool hasBclAttr = HasNamespaceAttribute(named, "System.Xml.Serialization");

        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IPropertySymbol or IFieldSymbol)
            {
                bool memberStx = HasNamespaceAttribute(member, "System.Text.Xml.Serialization");
                bool memberBcl = HasNamespaceAttribute(member, "System.Xml.Serialization");
                if (memberStx != memberBcl)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_wsdlAttributeDriftRule,
                        member.Locations.FirstOrDefault() ?? named.Locations.FirstOrDefault() ?? Location.None,
                        named.Name));
                    return;
                }

                hasStxAttr |= memberStx;
                hasBclAttr |= memberBcl;
            }
        }

        if (hasStxAttr != hasBclAttr)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_wsdlAttributeDriftRule,
                named.Locations.FirstOrDefault() ?? Location.None,
                named.Name));
        }
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        bool hasStxCoreWcf,
        INamedTypeSymbol? coreWcfMtomElement)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (coreWcfMtomElement is not null
            && SymbolEqualityComparer.Default.Equals(creation.Type, coreWcfMtomElement))
        {
            bool compatibleTarget = creation.Initializer is null
                && (creation.Arguments.Length == 0 || creation.Arguments.Length == 2)
                && IsMtomTargetTypeCompatible(creation, coreWcfMtomElement);
            ImmutableDictionary<string, string?> props = hasStxCoreWcf && compatibleTarget
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindMigrateMtom)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateStockCoreWcfRule,
                creation.Syntax.GetLocation(),
                props,
                "Consider migrating 'MtomMessageEncodingBindingElement' to 'StxMtomMessageEncodingBindingElement'"));
        }
    }

    private static bool IsMtomTargetTypeCompatible(IObjectCreationOperation creation, INamedTypeSymbol mtomType)
    {
        IOperation? parent = creation.Parent;
        if (parent is IConversionOperation conv && !SymbolEqualityComparer.Default.Equals(conv.Type, mtomType))
        {
            return true;
        }

        if (parent is IReturnOperation ret && !SymbolEqualityComparer.Default.Equals(ret.ReturnedValue?.Type, mtomType))
        {
            return true;
        }

        if (parent is IArgumentOperation arg && !SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, mtomType))
        {
            return true;
        }

        if (parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation decl }
            && creation.Syntax.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.EqualsValueClauseSyntax
            {
                Parent: Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax
                {
                    Parent: Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclarationSyntax { Type.IsVar: true }
                }
            })
        {
            IOperation root = creation;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            foreach (IOperation op in root.Descendants())
            {
                if (op is ILocalReferenceOperation lr && SymbolEqualityComparer.Default.Equals(lr.Local, decl.Symbol))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol coreWcfMessageHeaders)
    {
        var inv = (IInvocationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, coreWcfMessageHeaders)
            && string.Equals(inv.TargetMethod.Name, "FindHeader", StringComparison.Ordinal)
            && inv.Arguments.Length >= 2
            && inv.Arguments[1].Value.ConstantValue is { HasValue: true, Value: string ns }
            && string.Equals(ns, "http://www.w3.org/2005/08/addressing", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateStockCoreWcfRule,
                inv.Syntax.GetLocation(),
                "Consider using 'headers.ReadWsAddressingHeaders()' instead of manual 'MessageHeaders.FindHeader' lookups"));
        }
    }

    private static INamedTypeSymbol? FindCoveringContextForOperation(IMethodSymbol method, XmlSerializerContextIndex contextIndex)
    {
        INamedTypeSymbol? matched = null;
        foreach (IParameterSymbol p in method.Parameters)
        {
            ITypeSymbol unwrapped = XmlSerializerContextIndex.UnwrapNullable(p.Type);
            if (XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(unwrapped))
            {
                continue;
            }

            INamedTypeSymbol? ctx = contextIndex.FindUniqueContextForType(unwrapped);
            if (ctx is null)
            {
                return null;
            }

            if (matched is not null && !SymbolEqualityComparer.Default.Equals(matched, ctx))
            {
                return null;
            }

            matched = ctx;
        }

        ITypeSymbol ret = XmlSerializerContextIndex.UnwrapNullable(UnwrapTaskType(method.ReturnType));
        if (!IsVoidLikeReturn(ret) && !XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(ret))
        {
            INamedTypeSymbol? ctx = contextIndex.FindUniqueContextForType(ret);
            if (ctx is null)
            {
                return null;
            }

            if (matched is not null && !SymbolEqualityComparer.Default.Equals(matched, ctx))
            {
                return null;
            }

            matched = ctx;
        }

        return matched;
    }

    private static bool IsVoidLikeReturn(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Void)
        {
            return true;
        }

        string name = type.ToDisplayString();
        return name is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask";
    }

    private static ITypeSymbol UnwrapTaskType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named)
        {
            string orig = named.OriginalDefinition.ToDisplayString();
            if (orig is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")
            {
                return named.TypeArguments[0];
            }
        }

        return type;
    }

    private static bool HasPublicParameterlessCtor(INamedTypeSymbol type)
    {
        foreach (IMethodSymbol ctor in type.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasNamespaceAttribute(ISymbol symbol, string nsName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ContainingNamespace?.ToDisplayString(), nsName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static AttributeData? FindAttribute(ISymbol symbol, INamedTypeSymbol attrType)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attrType))
            {
                return attr;
            }
        }

        return null;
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
