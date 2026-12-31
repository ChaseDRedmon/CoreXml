using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreSecurityQuotaAnalyzer : DiagnosticAnalyzer
{
    private const long MaxRecommendedDepth = 256;
    private const long MaxRecommendedNameLength = 64 * 1024;
    private const long MaxRecommendedAttributes = 4_096;
    private const long MaxRecommendedNamespaceDeclarations = 1_024;
    private const long MaxRecommendedEntityChars = 64L * 1024 * 1024;
    private const long MaxRecommendedDocumentBytes = 256L * 1024 * 1024;
    private const long MaxRecommendedExternalResources = 256;
    private const long MaxRecommendedExternalBytes = 64L * 1024 * 1024;
    private const long MaxRecommendedIncludedDocuments = 512;
    private const long MaxRecommendedMimeParts = 4_096;
    private const long MaxRecommendedMimeHeaderBytes = 1024 * 1024;
    private const long MaxRecommendedMimeHeadersPerPart = 1_024;
    private const long MaxRecommendedMimePreambleBytes = 4 * 1024 * 1024;
    private const long MaxRecommendedInMemoryPartBytes = 64 * 1024 * 1024;
    private const long MaxRecommendedStartTagBytes = 16 * 1024 * 1024;
    private const long MaxRecommendedNamespaceBindings = 65_536;

    private static readonly DiagnosticDescriptor s_excessiveQuotaRule = new(
        DiagnosticIds.ExcessiveCoreResourceQuota,
        "Review unbounded or excessive CoreXml resource quota",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ExcessiveCoreResourceQuota));

    private static readonly DiagnosticDescriptor s_disabledBufferZeroingRule = new(
        DiagnosticIds.DisabledBufferZeroingOptOut,
        "Review disabled pooled buffer zeroing opt-out",
        "Disabling pooled buffer zeroing on '{0}' returns uncleared buffers to ArrayPool<byte>.Shared; keep buffer zeroing enabled when handling sensitive, PHI, PII, or authentication payloads",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DisabledBufferZeroingOptOut));

    private static readonly DiagnosticDescriptor s_callerOwnedBufferNotZeroedRule = new(
        DiagnosticIds.CallerOwnedBufferNotZeroed,
        "Caller-owned buffer, stream, or pipe is not automatically zeroed by CoreXml",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CallerOwnedBufferNotZeroed));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_excessiveQuotaRule,
        s_disabledBufferZeroingRule,
        s_callerOwnedBufferNotZeroedRule,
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

            var active = new SecurityQuotaSymbols(startContext.Compilation, symbols);

            startContext.RegisterOperationAction(
                ctx => AnalyzePropertyAssignment(ctx, active),
                OperationKind.SimpleAssignment);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, active),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(ctx, active),
                OperationKind.Invocation);

            startContext.RegisterOperationBlockAction(
                ctx => AnalyzeCallerOwnedBuffers(ctx, active));

            if (symbols.StxXmlSerializerContext is not null && symbols.StxXmlSourceGenerationOptionsAttribute is not null)
            {
                startContext.RegisterSymbolAction(
                    ctx => AnalyzeSourceGenOptionsQuotas(ctx, symbols),
                    SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzePropertyAssignment(OperationAnalysisContext context, SecurityQuotaSymbols symbols)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation propRef)
        {
            return;
        }

        INamedTypeSymbol? containingType = propRef.Property.ContainingType;
        if (containingType is null)
        {
            return;
        }

        string propName = propRef.Property.Name;

        // CXML1014: XmlMultipartReaderOptions.ZeroBuffersOnDispose = false
        if (symbols.XmlMultipartReaderOptions is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlMultipartReaderOptions)
            && string.Equals(propName, "ZeroBuffersOnDispose", StringComparison.Ordinal)
            && IsConstantFalse(assignment.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_disabledBufferZeroingRule,
                assignment.Syntax.GetLocation(),
                containingType.Name));
            return;
        }

        // CXML1013: Excessive or unbounded property quota assignments (initializers, 'with', standalone)
        if (!symbols.PropertyQuotaRules.TryGetValue(containingType, out Dictionary<string, QuotaRule>? typeRules)
            || !typeRules.TryGetValue(propName, out QuotaRule rule))
        {
            return;
        }

        if (TryGetConstantInt64(assignment.Value, out long value))
        {
            EvaluateQuota(context, assignment.Syntax.GetLocation(), $"{containingType.Name}.{propName}", value, rule);
        }
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context, SecurityQuotaSymbols symbols)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is not INamedTypeSymbol createdType)
        {
            return;
        }

        bool checksZeroing = symbols.ZeroingCtorTypes.Contains(createdType);
        bool hasQuotaRules = symbols.CtorQuotaRules.TryGetValue(createdType, out Dictionary<string, QuotaRule>? ctorRules);
        if (!checksZeroing && !hasQuotaRules)
        {
            return;
        }

        foreach (IArgumentOperation arg in creation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is null)
            {
                continue;
            }

            string paramName = arg.Parameter.Name;

            if (checksZeroing
                && string.Equals(paramName, "zeroBuffersOnDispose", StringComparison.Ordinal)
                && IsConstantFalse(arg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_disabledBufferZeroingRule,
                    arg.Syntax.GetLocation(),
                    createdType.Name));
            }
            else if (hasQuotaRules
                && ctorRules.TryGetValue(paramName, out QuotaRule rule)
                && TryGetConstantInt64(arg.Value, out long value))
            {
                EvaluateQuota(context, arg.Syntax.GetLocation(), $"{createdType.Name}({paramName})", value, rule);
            }
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, SecurityQuotaSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        INamedTypeSymbol? containingType = invocation.TargetMethod.ContainingType;
        if (containingType is null)
        {
            return;
        }

        if (!symbols.MethodQuotaRules.TryGetValue(containingType, out Dictionary<string, Dictionary<string, QuotaRule>>? methods)
            || !methods.TryGetValue(invocation.TargetMethod.Name, out Dictionary<string, QuotaRule>? paramRules))
        {
            return;
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is null)
            {
                continue;
            }

            string paramName = arg.Parameter.Name;
            if (paramRules.TryGetValue(paramName, out QuotaRule rule)
                && TryGetConstantInt64(arg.Value, out long value))
            {
                EvaluateQuota(
                    context,
                    arg.Syntax.GetLocation(),
                    $"{containingType.Name}.{invocation.TargetMethod.Name}({paramName})",
                    value,
                    rule);
            }
        }
    }

    private static void AnalyzeSourceGenOptionsQuotas(SymbolAnalysisContext context, WellKnownSymbols symbols)
    {
        var typeSymbol = (INamedTypeSymbol)context.Symbol;
        if (typeSymbol.IsAbstract || !DerivesFrom(typeSymbol, symbols.StxXmlSerializerContext!))
        {
            return;
        }

        foreach (AttributeData attr in typeSymbol.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSourceGenerationOptionsAttribute))
            {
                continue;
            }

            SyntaxNode? attrSyntax = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken);

            foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
            {
                QuotaRule? maybeRule = named.Key switch
                {
                    "MaxDepth" => s_serializerMaxDepthRule,
                    "MaxCharactersFromEntities" => s_entityCharsRule,
                    "MaxCharactersInDocument" => s_documentCharsRule,
                    _ => null,
                };

                if (maybeRule is not { } rule)
                {
                    continue;
                }

                if (!TryConvertTypedConstantToInt64(named.Value, out long value))
                {
                    continue;
                }

                Location loc = FindAttributeNamedArgumentLocation(attrSyntax, named.Key)
                    ?? attrSyntax?.GetLocation()
                    ?? typeSymbol.Locations.FirstOrDefault()
                    ?? Location.None;

                EvaluateQuota(
                    context,
                    loc,
                    $"XmlSourceGenerationOptionsAttribute.{named.Key}",
                    value,
                    rule);
            }
        }
    }

    private static void EvaluateQuota(
        OperationAnalysisContext context,
        Location location,
        string targetName,
        long value,
        QuotaRule rule)
    {
        if (TryFormatQuotaMessage(targetName, value, rule, out string message))
        {
            context.ReportDiagnostic(Diagnostic.Create(s_excessiveQuotaRule, location, message));
        }
    }

    private static void EvaluateQuota(
        SymbolAnalysisContext context,
        Location location,
        string targetName,
        long value,
        QuotaRule rule)
    {
        if (TryFormatQuotaMessage(targetName, value, rule, out string message))
        {
            context.ReportDiagnostic(Diagnostic.Create(s_excessiveQuotaRule, location, message));
        }
    }

    private static bool TryFormatQuotaMessage(string targetName, long value, QuotaRule rule, out string message)
    {
        // Skip values outside a tighter runtime ceiling already diagnosed by CXML1001 or CXMLG005.
        if (rule.RuntimeHardMax is { } hardMax && value > hardMax)
        {
            message = string.Empty;
            return false;
        }

        bool isUnboundedSentinel = rule.Is32Bit
            ? value == int.MaxValue
            : value == long.MaxValue;

        if (rule.UnboundedOnly)
        {
            if (!isUnboundedSentinel)
            {
                message = string.Empty;
                return false;
            }

            string sentinelName = rule.Is32Bit ? "int.MaxValue" : "long.MaxValue";
            message = $"Setting '{targetName}' to {sentinelName} effectively removes resource bounds ({rule.Risk}); specify a finite upper limit";
            return true;
        }

        if (value <= rule.Threshold)
        {
            message = string.Empty;
            return false;
        }

        if (isUnboundedSentinel)
        {
            string sentinelName = rule.Is32Bit ? "int.MaxValue" : "long.MaxValue";
            message = $"Setting '{targetName}' to {sentinelName} effectively removes resource bounds ({rule.Risk}); keep it bounded (<= {rule.ThresholdDisplay}) for untrusted input";
            return true;
        }

        string formattedValue = value.ToString("N0", CultureInfo.InvariantCulture);
        message = $"Setting '{targetName}' to {formattedValue} exceeds recommended ceiling {rule.ThresholdDisplay} ({rule.Risk}); confirm trust boundaries or lower the limit";
        return true;
    }

    private static Location? FindAttributeNamedArgumentLocation(SyntaxNode? attrSyntax, string argumentName)
    {
        if (attrSyntax is AttributeSyntax { ArgumentList: { } argList })
        {
            foreach (AttributeArgumentSyntax arg in argList.Arguments)
            {
                if (arg.NameEquals is { Name.Identifier.ValueText: { } name }
                    && string.Equals(name, argumentName, StringComparison.Ordinal))
                {
                    return arg.GetLocation();
                }
            }
        }

        return null;
    }

    private static bool TryGetConstantInt64(IOperation op, out long value)
    {
        if (TryConvertObjectToInt64(op.ConstantValue, out value))
        {
            return true;
        }

        IOperation current = op;
        while (current is IConversionOperation { OperatorMethod: null, Conversion.IsImplicit: true } conv)
        {
            current = conv.Operand;
            if (TryConvertObjectToInt64(current.ConstantValue, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryConvertObjectToInt64(Optional<object?> constant, out long value)
    {
        if (constant.HasValue)
        {
            switch (constant.Value)
            {
                case long l:
                    value = l;
                    return true;
                case int i:
                    value = i;
                    return true;
                case uint u:
                    value = u;
                    return true;
                case short s:
                    value = s;
                    return true;
                case ushort us:
                    value = us;
                    return true;
                case byte b:
                    value = b;
                    return true;
                case sbyte sb:
                    value = sb;
                    return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryConvertTypedConstantToInt64(TypedConstant constant, out long value)
    {
        if (constant.Kind == TypedConstantKind.Primitive)
        {
            switch (constant.Value)
            {
                case long l:
                    value = l;
                    return true;
                case int i:
                    value = i;
                    return true;
                case uint u:
                    value = u;
                    return true;
                case short s:
                    value = s;
                    return true;
                case ushort us:
                    value = us;
                    return true;
                case byte b:
                    value = b;
                    return true;
                case sbyte sb:
                    value = sb;
                    return true;
            }
        }

        value = 0;
        return false;
    }

    internal static bool IsConstantFalse(IOperation op)
    {
        if (op.ConstantValue is { HasValue: true, Value: bool topBool })
        {
            return !topBool;
        }

        IOperation current = op;
        while (current is IConversionOperation { OperatorMethod: null, Conversion.IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        if (current.ConstantValue is { HasValue: true, Value: bool b })
        {
            return !b;
        }

        if (current is IDefaultValueOperation
            && current.Type?.SpecialType == SpecialType.System_Boolean)
        {
            return true;
        }

        if (current is IObjectCreationOperation { Arguments.Length: 0, Initializer: null }
            && current.Type?.SpecialType == SpecialType.System_Boolean)
        {
            return true;
        }

        return false;
    }

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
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

    private readonly struct QuotaRule
    {
        public QuotaRule(long threshold, string thresholdDisplay, string risk, bool is32Bit, bool unboundedOnly = false, long? runtimeHardMax = null)
        {
            Threshold = threshold;
            ThresholdDisplay = thresholdDisplay;
            Risk = risk;
            Is32Bit = is32Bit;
            UnboundedOnly = unboundedOnly;
            RuntimeHardMax = runtimeHardMax;
        }

        public long Threshold { get; }
        public string ThresholdDisplay { get; }
        public string Risk { get; }
        public bool Is32Bit { get; }
        public bool UnboundedOnly { get; }
        public long? RuntimeHardMax { get; }
    }

    private static readonly QuotaRule s_serializerMaxDepthRule = new(
        MaxRecommendedDepth, "256", "deep-nesting stack/CPU exhaustion risk", is32Bit: true, runtimeHardMax: 1024);

    private static readonly QuotaRule s_unboundedDepthRule = new(
        MaxRecommendedDepth, "256", "deep-nesting stack/CPU exhaustion risk", is32Bit: true);

    private static readonly QuotaRule s_nameLengthRule = new(
        MaxRecommendedNameLength, "64 KiB", "oversized XML name memory exhaustion risk", is32Bit: true);

    private static readonly QuotaRule s_attributesRule = new(
        MaxRecommendedAttributes, "4,096", "wide-element attribute flooding risk", is32Bit: true);

    private static readonly QuotaRule s_namespaceDeclsRule = new(
        MaxRecommendedNamespaceDeclarations, "1,024", "namespace-declaration flooding risk", is32Bit: true);

    private static readonly QuotaRule s_entityCharsRule = new(
        MaxRecommendedEntityChars, "67,108,864 characters (64M)", "entity-expansion / Billion Laughs DoS risk", is32Bit: false);

    private static readonly QuotaRule s_documentCharsRule = new(
        MaxRecommendedDocumentBytes, "268,435,456 characters (256M)", "oversized-document memory exhaustion risk", is32Bit: false);

    private static readonly QuotaRule s_documentBytesRule = new(
        MaxRecommendedDocumentBytes, "256 MiB", "oversized-document memory exhaustion risk", is32Bit: false);

    private static readonly QuotaRule s_documentBytes32Rule = new(
        MaxRecommendedDocumentBytes, "256 MiB", "oversized-document memory exhaustion risk", is32Bit: true);

    private static readonly QuotaRule s_unboundedLongBytesRule = new(
        long.MaxValue, "finite byte cap", "unbounded payload memory/storage exhaustion risk", is32Bit: false, unboundedOnly: true);

    private static readonly QuotaRule s_externalResourcesRule = new(
        MaxRecommendedExternalResources, "256", "excessive external DTD fetch DoS risk", is32Bit: true);

    private static readonly QuotaRule s_externalBytesRule = new(
        MaxRecommendedExternalBytes, "64 MiB", "oversized external resource fetch risk", is32Bit: false);

    private static readonly QuotaRule s_includedDocsRule = new(
        MaxRecommendedIncludedDocuments, "512", "excessive XInclude expansion risk", is32Bit: true);

    private static readonly QuotaRule s_mimePartsRule = new(
        MaxRecommendedMimeParts, "4,096", "excessive MIME part fan-out DoS risk", is32Bit: true);

    private static readonly QuotaRule s_mimeHeaderBytesRule = new(
        MaxRecommendedMimeHeaderBytes, "1 MiB", "oversized MIME header memory exhaustion risk", is32Bit: true);

    private static readonly QuotaRule s_mimeHeadersPerPartRule = new(
        MaxRecommendedMimeHeadersPerPart, "1,024", "MIME header flooding risk", is32Bit: true);

    private static readonly QuotaRule s_mimePreambleBytesRule = new(
        MaxRecommendedMimePreambleBytes, "4 MiB", "oversized MIME preamble scan risk", is32Bit: true);

    private static readonly QuotaRule s_inMemoryPartBytesRule = new(
        MaxRecommendedInMemoryPartBytes, "64 MiB", "excessive in-memory MIME buffering without spill-to-disk", is32Bit: true);

    private static readonly QuotaRule s_startTagBytesRule = new(
        MaxRecommendedStartTagBytes, "16 MiB", "oversized start-tag buffer exhaustion risk", is32Bit: true);

    private static readonly QuotaRule s_namespaceBindingsRule = new(
        MaxRecommendedNamespaceBindings, "65,536", "excessive namespace binding table growth risk", is32Bit: true);

    private sealed class SecurityQuotaSymbols
    {
        public SecurityQuotaSymbols(Compilation compilation, WellKnownSymbols core)
        {
            XmlMultipartReaderOptions = compilation.GetTypeByMetadataName("CoreXml.Mtom.XmlMultipartReaderOptions");

            var propertyRules = new Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>>(SymbolEqualityComparer.Default);
            var ctorRules = new Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>>(SymbolEqualityComparer.Default);
            var methodRules = new Dictionary<INamedTypeSymbol, Dictionary<string, Dictionary<string, QuotaRule>>>(SymbolEqualityComparer.Default);
            var zeroingCtorTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            if (core.StxXmlSerializerOptions is not null)
            {
                propertyRules[core.StxXmlSerializerOptions] = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
                {
                    ["MaxDepth"] = s_serializerMaxDepthRule,
                    ["MaxCharactersFromEntities"] = s_entityCharsRule,
                    ["MaxCharactersInDocument"] = s_documentCharsRule,
                };
            }

            AddPropertyRules(compilation, propertyRules, "CoreXml.Utf8XmlReaderOptions", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxDepth"] = s_unboundedDepthRule,
                ["MaxNameLength"] = s_nameLengthRule,
                ["MaxAttributes"] = s_attributesRule,
                ["MaxNamespaceDeclarations"] = s_namespaceDeclsRule,
            });

            AddPropertyRules(compilation, propertyRules, "CoreXml.XmlWriterOptions", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxDepth"] = s_unboundedDepthRule,
                ["MaxNameLength"] = s_nameLengthRule,
                ["MaxAttributes"] = s_attributesRule,
                ["MaxNamespaceDeclarations"] = s_namespaceDeclsRule,
                ["MaxDocumentBytes"] = s_unboundedLongBytesRule,
            });

            AddPropertyRules(compilation, propertyRules, "CoreXml.Dom.XmlDocumentOptions", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxDocumentBytes"] = s_documentBytes32Rule,
            });

            AddPropertyRules(compilation, propertyRules, "CoreXml.XmlExternalDtdLimits", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxExternalResources"] = s_externalResourcesRule,
                ["MaxExternalBytesPerResource"] = s_externalBytesRule,
                ["MaxTotalExternalBytes"] = s_externalBytesRule,
                ["MaxConditionalSectionDepth"] = s_unboundedDepthRule,
            });

            AddPropertyRules(compilation, propertyRules, "CoreXml.XInclude.XmlIncludeOptions", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxElementDepth"] = s_unboundedDepthRule,
                ["MaxIncludedDocuments"] = s_includedDocsRule,
                ["MaxResourceBytes"] = s_externalBytesRule,
                ["MaxTotalInputBytes"] = s_documentBytesRule,
                ["MaxOutputBytes"] = s_documentBytesRule,
            });

            AddPropertyRules(compilation, propertyRules, "CoreXml.Mtom.XmlXopLimits", new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["MaxParts"] = s_mimePartsRule,
                ["MaxHeaderBytes"] = s_mimeHeaderBytesRule,
                ["MaxRootXmlBytes"] = s_documentBytes32Rule,
                ["MaxInMemoryPartBytes"] = s_inMemoryPartBytesRule,
                ["MaxPartBytes"] = s_unboundedLongBytesRule,
                ["MaxTotalAttachmentBytes"] = s_unboundedLongBytesRule,
                ["MaxTotalResolvedBytes"] = s_unboundedLongBytesRule,
            });

            if (XmlMultipartReaderOptions is not null)
            {
                propertyRules[XmlMultipartReaderOptions] = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
                {
                    ["MaxParts"] = s_mimePartsRule,
                    ["MaxHeaderBytes"] = s_mimeHeaderBytesRule,
                    ["MaxHeadersPerPart"] = s_mimeHeadersPerPartRule,
                    ["MaxPreambleBytes"] = s_mimePreambleBytesRule,
                    ["MaxPartBodyBytes"] = s_unboundedLongBytesRule,
                };
            }

            // Constructors taking zeroBuffersOnDispose and/or byte/depth quotas
            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.Utf8XmlStreamBuffer", zeroing: true, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxBufferBytes"] = s_documentBytes32Rule,
            });

            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.XmlPooledBufferWriter", zeroing: true, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxBytes"] = s_documentBytes32Rule,
            });

            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.XmlStreamBufferWriter", zeroing: true, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxBytes"] = s_unboundedLongBytesRule,
            });

            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.Utf8XmlStartTag", zeroing: true, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxBytes"] = s_startTagBytesRule,
            });

            INamedTypeSymbol? base64Decoder = AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.Utf8XmlBase64Decoder", zeroing: true, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxDecodedBytes"] = s_unboundedLongBytesRule,
            });

            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.Utf8XmlNamespaceResolver", zeroing: false, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxBindings"] = s_namespaceBindingsRule,
            });

            AddCtorType(compilation, zeroingCtorTypes, ctorRules, "CoreXml.XmlBaseScope", zeroing: false, new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxDepth"] = s_unboundedDepthRule,
            });

            var writerCtorRules = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
            {
                ["maxDepth"] = s_unboundedDepthRule,
                ["maxNameLength"] = s_nameLengthRule,
                ["maxAttributes"] = s_attributesRule,
                ["maxDocumentBytes"] = s_unboundedLongBytesRule,
            };
            if (core.StxUtf8XmlWriter is not null)
            {
                ctorRules[core.StxUtf8XmlWriter] = writerCtorRules;
            }

            if (core.StxUtf8XmlStreamWriter is not null)
            {
                ctorRules[core.StxUtf8XmlStreamWriter] = writerCtorRules;
            }

            // Method invocations with explicit quota arguments
            if (core.StxDomXmlDocument is not null)
            {
                var docParseRules = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
                {
                    ["maxDocumentBytes"] = s_documentBytes32Rule,
                };
                methodRules[core.StxDomXmlDocument] = new Dictionary<string, Dictionary<string, QuotaRule>>(StringComparer.Ordinal)
                {
                    ["Parse"] = docParseRules,
                    ["ParseAsync"] = docParseRules,
                };
            }

            if (core.StxXmlElementView is not null)
            {
                methodRules[core.StxXmlElementView] = new Dictionary<string, Dictionary<string, QuotaRule>>(StringComparer.Ordinal)
                {
                    ["ToElementNode"] = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
                    {
                        ["maxDepth"] = s_unboundedDepthRule,
                        ["maxCharacters"] = s_documentCharsRule,
                    },
                };
            }

            if (base64Decoder is not null)
            {
                methodRules[base64Decoder] = new Dictionary<string, Dictionary<string, QuotaRule>>(StringComparer.Ordinal)
                {
                    ["Reset"] = new Dictionary<string, QuotaRule>(StringComparer.Ordinal)
                    {
                        ["maxDecodedBytes"] = s_unboundedLongBytesRule,
                    },
                };
            }

            PropertyQuotaRules = propertyRules;
            CtorQuotaRules = ctorRules;
            MethodQuotaRules = methodRules;
            ZeroingCtorTypes = zeroingCtorTypes;

            // CXML1015 symbols
            Core = core;
            MemoryStream = compilation.GetTypeByMetadataName("System.IO.MemoryStream");
            ArrayBufferWriterOpen = compilation.GetTypeByMetadataName("System.Buffers.ArrayBufferWriter`1");
            Pipe = compilation.GetTypeByMetadataName("System.IO.Pipelines.Pipe");
            PipeOptions = compilation.GetTypeByMetadataName("System.IO.Pipelines.PipeOptions");
            PipeReader = compilation.GetTypeByMetadataName("System.IO.Pipelines.PipeReader");
            PipeWriter = compilation.GetTypeByMetadataName("System.IO.Pipelines.PipeWriter");
            StreamPipeReaderOptions = compilation.GetTypeByMetadataName("System.IO.Pipelines.StreamPipeReaderOptions");
            StreamPipeWriterOptions = compilation.GetTypeByMetadataName("System.IO.Pipelines.StreamPipeWriterOptions");
            MemoryPoolOpen = compilation.GetTypeByMetadataName("System.Buffers.MemoryPool`1");
            CryptographicOperations = compilation.GetTypeByMetadataName("System.Security.Cryptography.CryptographicOperations");
            MemoryMarshal = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal");
            XmlPooledBufferWriter = compilation.GetTypeByMetadataName("CoreXml.XmlPooledBufferWriter");
        }

        public WellKnownSymbols Core { get; }
        public INamedTypeSymbol? XmlMultipartReaderOptions { get; }
        public INamedTypeSymbol? MemoryStream { get; }
        public INamedTypeSymbol? ArrayBufferWriterOpen { get; }
        public INamedTypeSymbol? Pipe { get; }
        public INamedTypeSymbol? PipeOptions { get; }
        public INamedTypeSymbol? PipeReader { get; }
        public INamedTypeSymbol? PipeWriter { get; }
        public INamedTypeSymbol? StreamPipeReaderOptions { get; }
        public INamedTypeSymbol? StreamPipeWriterOptions { get; }
        public INamedTypeSymbol? MemoryPoolOpen { get; }
        public INamedTypeSymbol? CryptographicOperations { get; }
        public INamedTypeSymbol? MemoryMarshal { get; }
        public INamedTypeSymbol? XmlPooledBufferWriter { get; }
        public Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>> PropertyQuotaRules { get; }
        public Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>> CtorQuotaRules { get; }
        public Dictionary<INamedTypeSymbol, Dictionary<string, Dictionary<string, QuotaRule>>> MethodQuotaRules { get; }
        public HashSet<INamedTypeSymbol> ZeroingCtorTypes { get; }

        private static void AddPropertyRules(
            Compilation compilation,
            Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>> map,
            string metadataName,
            Dictionary<string, QuotaRule> rules)
        {
            if (compilation.GetTypeByMetadataName(metadataName) is { } type)
            {
                map[type] = rules;
            }
        }

        private static INamedTypeSymbol? AddCtorType(
            Compilation compilation,
            HashSet<INamedTypeSymbol> zeroingTypes,
            Dictionary<INamedTypeSymbol, Dictionary<string, QuotaRule>> ctorRules,
            string metadataName,
            bool zeroing,
            Dictionary<string, QuotaRule>? quotaRules)
        {
            INamedTypeSymbol? type = compilation.GetTypeByMetadataName(metadataName);
            if (type is null)
            {
                return null;
            }

            if (zeroing)
            {
                zeroingTypes.Add(type);
            }

            if (quotaRules is not null)
            {
                ctorRules[type] = quotaRules;
            }

            return type;
        }
    }

    private static void AnalyzeCallerOwnedBuffers(OperationBlockAnalysisContext context, SecurityQuotaSymbols symbols)
    {
        var zeroedPositions = new Dictionary<ILocalSymbol, int>(SymbolEqualityComparer.Default);
        var bufferAliases = new Dictionary<ILocalSymbol, ILocalSymbol>(SymbolEqualityComparer.Default);
        var unzeroedPipeOptionsLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var unzeroedPipeLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);

        // Pass 1: collect locals explicitly zeroed via CryptographicOperations.ZeroMemory (with their max end offset),
        // buffer alias extractions (MemoryStream.TryGetBuffer / MemoryMarshal.TryGetArray), and default-pool Pipe locals.
        foreach (IOperation block in context.OperationBlocks)
        {
            CollectCallerBufferState(block, context.OwningSymbol, symbols, zeroedPositions, bufferAliases, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
        }

        PropagateBufferAliasZeroing(zeroedPositions, bufferAliases);

        // Pass 2: report CXML1015 on CoreXml writer/serializer/pipe/materialization sites.
        foreach (IOperation block in context.OperationBlocks)
        {
            ReportCallerOwnedBufferDiagnostics(block, context, symbols, zeroedPositions, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
        }
    }

    private static void CollectCallerBufferState(
        IOperation operation,
        ISymbol currentFunction,
        SecurityQuotaSymbols symbols,
        Dictionary<ILocalSymbol, int> zeroedPositions,
        Dictionary<ILocalSymbol, ILocalSymbol> bufferAliases,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals,
        HashSet<ILocalSymbol> unzeroedPipeLocals)
    {
        if (operation is IAnonymousFunctionOperation anonFunc)
        {
            CollectCallerBufferState(anonFunc.Body, anonFunc.Symbol, symbols, zeroedPositions, bufferAliases, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
            return;
        }

        if (operation is ILocalFunctionOperation localFunc)
        {
            if (localFunc.Body is not null)
            {
                CollectCallerBufferState(localFunc.Body, localFunc.Symbol, symbols, zeroedPositions, bufferAliases, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
            }

            return;
        }

        switch (operation)
        {
            case IInvocationOperation invocation:
                if (IsZeroMemoryCall(invocation, symbols.CryptographicOperations)
                    && invocation.Arguments.Length == 1
                    && TryExtractZeroMemoryTargetLocal(invocation.Arguments[0].Value, out ILocalSymbol? wipedLocal)
                    && SymbolEqualityComparer.Default.Equals(wipedLocal!.ContainingSymbol, currentFunction))
                {
                    RecordMaxPosition(zeroedPositions, wipedLocal!, invocation.Syntax.Span.End);
                }
                else if (IsTryGetBufferCall(invocation, symbols.MemoryStream)
                    && invocation.Instance is not null
                    && TryGetDirectLocal(invocation.Instance, out ILocalSymbol? msLocal)
                    && invocation.Arguments.Length == 1
                    && TryGetOutLocal(invocation.Arguments[0].Value, out ILocalSymbol? segLocal)
                    && SymbolEqualityComparer.Default.Equals(msLocal!.ContainingSymbol, currentFunction)
                    && SymbolEqualityComparer.Default.Equals(segLocal!.ContainingSymbol, currentFunction))
                {
                    bufferAliases[segLocal!] = msLocal!;
                }
                else if (IsMemoryMarshalTryGetArrayCall(invocation, symbols.MemoryMarshal)
                    && invocation.Arguments.Length == 2
                    && TryGetDirectLocal(invocation.Arguments[0].Value, out ILocalSymbol? memLocal)
                    && TryGetOutLocal(invocation.Arguments[1].Value, out ILocalSymbol? arraySegLocal)
                    && SymbolEqualityComparer.Default.Equals(memLocal!.ContainingSymbol, currentFunction)
                    && SymbolEqualityComparer.Default.Equals(arraySegLocal!.ContainingSymbol, currentFunction))
                {
                    bufferAliases[arraySegLocal!] = memLocal!;
                }
                break;

            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer?.Value is { } initVal)
                {
                    TrackPipeLocalInitializer(declarator.Symbol, initVal, symbols, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
                }
                break;

            case ISimpleAssignmentOperation assignment:
                if (TryGetDirectLocal(assignment.Target, out ILocalSymbol? targetLocal))
                {
                    TrackPipeLocalInitializer(targetLocal!, assignment.Value, symbols, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
                }
                break;
        }

        foreach (IOperation child in operation.ChildOperations)
        {
            CollectCallerBufferState(child, currentFunction, symbols, zeroedPositions, bufferAliases, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
        }
    }

    private static void PropagateBufferAliasZeroing(
        Dictionary<ILocalSymbol, int> zeroedPositions,
        Dictionary<ILocalSymbol, ILocalSymbol> bufferAliases)
    {
        if (bufferAliases.Count == 0 || zeroedPositions.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<ILocalSymbol, ILocalSymbol> pair in bufferAliases)
        {
            if (zeroedPositions.TryGetValue(pair.Key, out int wipeEnd))
            {
                RecordMaxPosition(zeroedPositions, pair.Value, wipeEnd);
            }
        }
    }

    private static void RecordMaxPosition(Dictionary<ILocalSymbol, int> map, ILocalSymbol local, int position)
    {
        if (!map.TryGetValue(local, out int existing) || position > existing)
        {
            map[local] = position;
        }
    }

    private static void TrackPipeLocalInitializer(
        ILocalSymbol local,
        IOperation value,
        SecurityQuotaSymbols symbols,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals,
        HashSet<ILocalSymbol> unzeroedPipeLocals)
    {
        IOperation unwrapped = UnwrapAllConversions(value);
        if (IsUnzeroedPipeOptionsCreation(unwrapped, symbols))
        {
            unzeroedPipeOptionsLocals.Add(local);
        }
        else if (IsUnzeroedPipeExpression(unwrapped, symbols, unzeroedPipeOptionsLocals, unzeroedPipeLocals))
        {
            unzeroedPipeLocals.Add(local);
        }
    }

    private static void ReportCallerOwnedBufferDiagnostics(
        IOperation operation,
        OperationBlockAnalysisContext context,
        SecurityQuotaSymbols symbols,
        Dictionary<ILocalSymbol, int> zeroedPositions,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals,
        HashSet<ILocalSymbol> unzeroedPipeLocals)
    {
        switch (operation)
        {
            case IInvocationOperation invocation:
                CheckCallerBufferInvocation(invocation, context, symbols, zeroedPositions, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
                break;

            case IObjectCreationOperation creation:
                CheckCallerBufferObjectCreation(creation, context, symbols, zeroedPositions);
                break;

            case IPropertyReferenceOperation propRef:
                if (symbols.XmlPooledBufferWriter is not null
                    && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, symbols.XmlPooledBufferWriter)
                    && string.Equals(propRef.Property.Name, "WrittenMemory", StringComparison.Ordinal)
                    && !IsAssignedToLocalZeroedAfter(propRef, zeroedPositions))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_callerOwnedBufferNotZeroedRule,
                        propRef.Syntax.GetLocation(),
                        "'XmlPooledBufferWriter.WrittenMemory' materializes an unzeroed byte[] copy that CoreXml will not wipe; prefer 'LeaseWrittenMemory()' or 'WriteToAsync(...)', or zero the returned buffer with 'CryptographicOperations.ZeroMemory'"));
                }
                break;
        }

        foreach (IOperation child in operation.ChildOperations)
        {
            ReportCallerOwnedBufferDiagnostics(child, context, symbols, zeroedPositions, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
        }
    }

    private static void CheckCallerBufferInvocation(
        IInvocationOperation invocation,
        OperationBlockAnalysisContext context,
        SecurityQuotaSymbols symbols,
        Dictionary<ILocalSymbol, int> zeroedPositions,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals,
        HashSet<ILocalSymbol> unzeroedPipeLocals)
    {
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containingType = method.ContainingType;
        if (containingType is null)
        {
            return;
        }

        // Case C: XmlPooledBufferWriter.ToArray()
        if (symbols.XmlPooledBufferWriter is not null
            && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlPooledBufferWriter)
            && string.Equals(method.Name, "ToArray", StringComparison.Ordinal))
        {
            if (!IsAssignedToLocalZeroedAfter(invocation, zeroedPositions))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_callerOwnedBufferNotZeroedRule,
                    invocation.Syntax.GetLocation(),
                    "'XmlPooledBufferWriter.ToArray()' materializes an unzeroed byte[] copy that CoreXml will not wipe; prefer 'LeaseWrittenMemory()' or 'WriteToAsync(...)', or zero the returned array with 'CryptographicOperations.ZeroMemory'"));
            }

            return;
        }

        bool isCoreWriterOrSerializer =
            (symbols.Core.StxXmlSerializer is not null
             && SymbolEqualityComparer.Default.Equals(containingType, symbols.Core.StxXmlSerializer)
             && method.Name is "Serialize" or "SerializeAsync" or "SerializeAsyncEnumerable")
            || (symbols.XmlPooledBufferWriter is not null
                && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlPooledBufferWriter)
                && string.Equals(method.Name, "WriteToAsync", StringComparison.Ordinal));

        bool isCorePipeConsumer =
            (symbols.Core.StxXmlSerializer is not null
             && SymbolEqualityComparer.Default.Equals(containingType, symbols.Core.StxXmlSerializer)
             && (method.Name.StartsWith("Serialize", StringComparison.Ordinal)
                 || method.Name.StartsWith("Deserialize", StringComparison.Ordinal)))
            || (symbols.XmlPooledBufferWriter is not null
                && SymbolEqualityComparer.Default.Equals(containingType, symbols.XmlPooledBufferWriter)
                && string.Equals(method.Name, "TryReadFromAsync", StringComparison.Ordinal))
            || (symbols.Core.StxDomXmlDocument is not null
                && SymbolEqualityComparer.Default.Equals(containingType, symbols.Core.StxDomXmlDocument)
                && string.Equals(method.Name, "ParseAsync", StringComparison.Ordinal));

        if (!isCoreWriterOrSerializer && !isCorePipeConsumer)
        {
            return;
        }

        string apiName = $"{containingType.Name}.{method.Name}";
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (isCoreWriterOrSerializer && TryGetUnzeroedMemoryBufferName(arg.Value, arg.Syntax.Span.End, symbols, zeroedPositions, out string? bufferTypeName))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_callerOwnedBufferNotZeroedRule,
                    arg.Syntax.GetLocation(),
                    $"CoreXml does not zero caller-owned '{bufferTypeName}' passed to '{apiName}'; prefer 'XmlPooledBufferWriter' (which zeroes on disposal) or wipe the buffer with 'CryptographicOperations.ZeroMemory' when handling sensitive payloads"));
            }
            else if (isCorePipeConsumer && IsUnzeroedPipeExpression(UnwrapAllConversions(arg.Value), symbols, unzeroedPipeOptionsLocals, unzeroedPipeLocals))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_callerOwnedBufferNotZeroedRule,
                    arg.Syntax.GetLocation(),
                    $"Default 'Pipe' / 'PipeReader' / 'PipeWriter' passed to '{apiName}' uses 'MemoryPool<byte>.Shared' without zeroing; pass 'XmlZeroingMemoryPool.Shared' via 'PipeOptions', 'StreamPipeReaderOptions', or 'StreamPipeWriterOptions' when handling sensitive payloads"));
            }
        }
    }

    private static void CheckCallerBufferObjectCreation(
        IObjectCreationOperation creation,
        OperationBlockAnalysisContext context,
        SecurityQuotaSymbols symbols,
        Dictionary<ILocalSymbol, int> zeroedPositions)
    {
        if (creation.Type is not INamedTypeSymbol createdType)
        {
            return;
        }

        bool isCoreWriterCtor =
            (symbols.Core.StxUtf8XmlWriter is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.Core.StxUtf8XmlWriter))
            || (symbols.Core.StxUtf8XmlStreamWriter is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.Core.StxUtf8XmlStreamWriter));

        if (!isCoreWriterCtor)
        {
            return;
        }

        foreach (IArgumentOperation arg in creation.Arguments)
        {
            if (TryGetUnzeroedMemoryBufferName(arg.Value, arg.Syntax.Span.End, symbols, zeroedPositions, out string? bufferTypeName))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_callerOwnedBufferNotZeroedRule,
                    arg.Syntax.GetLocation(),
                    $"CoreXml does not zero caller-owned '{bufferTypeName}' passed to '{createdType.Name}'; prefer 'XmlPooledBufferWriter' (which zeroes on disposal) or wipe the buffer with 'CryptographicOperations.ZeroMemory' when handling sensitive payloads"));
            }
        }
    }

    private static bool TryGetUnzeroedMemoryBufferName(
        IOperation argumentValue,
        int siteEndPosition,
        SecurityQuotaSymbols symbols,
        Dictionary<ILocalSymbol, int> zeroedPositions,
        out string? typeName)
    {
        IOperation unwrapped = UnwrapAllConversions(argumentValue);
        if (TryGetDirectLocal(unwrapped, out ILocalSymbol? local)
            && zeroedPositions.TryGetValue(local!, out int wipeEnd)
            && wipeEnd > siteEndPosition)
        {
            typeName = null;
            return false;
        }

        if (unwrapped.Type is not INamedTypeSymbol argType)
        {
            typeName = null;
            return false;
        }

        if (symbols.MemoryStream is not null && DerivesFrom(argType, symbols.MemoryStream))
        {
            typeName = argType.Name;
            return true;
        }

        if (symbols.ArrayBufferWriterOpen is not null
            && SymbolEqualityComparer.Default.Equals(argType.OriginalDefinition, symbols.ArrayBufferWriterOpen)
            && argType.TypeArguments.Length == 1
            && argType.TypeArguments[0].SpecialType == SpecialType.System_Byte)
        {
            typeName = "ArrayBufferWriter<byte>";
            return true;
        }

        typeName = null;
        return false;
    }

    private static bool IsUnzeroedPipeOptionsCreation(IOperation operation, SecurityQuotaSymbols symbols)
    {
        if (operation is not IObjectCreationOperation creation || creation.Type is not INamedTypeSymbol createdType)
        {
            return false;
        }

        bool isOptionsType =
            (symbols.PipeOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.PipeOptions))
            || (symbols.StreamPipeReaderOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.StreamPipeReaderOptions))
            || (symbols.StreamPipeWriterOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.StreamPipeWriterOptions));

        if (!isOptionsType)
        {
            return false;
        }

        IArgumentOperation? poolArg = FindArgumentByName(creation.Arguments, "pool");
        return IsDefaultOrSharedMemoryPool(poolArg, symbols.MemoryPoolOpen);
    }

    private static bool IsUnzeroedPipeExpression(
        IOperation operation,
        SecurityQuotaSymbols symbols,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals,
        HashSet<ILocalSymbol> unzeroedPipeLocals)
    {
        if (operation is ILocalReferenceOperation localRef)
        {
            return unzeroedPipeLocals.Contains(localRef.Local);
        }

        if (operation is IPropertyReferenceOperation propRef
            && propRef.Instance is not null
            && symbols.Pipe is not null
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, symbols.Pipe)
            && propRef.Property.Name is "Reader" or "Writer")
        {
            return IsUnzeroedPipeExpression(UnwrapAllConversions(propRef.Instance), symbols, unzeroedPipeOptionsLocals, unzeroedPipeLocals);
        }

        if (operation is IObjectCreationOperation pipeCtor
            && symbols.Pipe is not null
            && SymbolEqualityComparer.Default.Equals(pipeCtor.Type, symbols.Pipe))
        {
            if (pipeCtor.Arguments.IsEmpty)
            {
                return true;
            }

            IOperation optVal = UnwrapAllConversions(pipeCtor.Arguments[0].Value);
            return IsPipeOptionsUnzeroed(optVal, symbols, unzeroedPipeOptionsLocals);
        }

        if (operation is IInvocationOperation inv
            && inv.TargetMethod.IsStatic
            && string.Equals(inv.TargetMethod.Name, "Create", StringComparison.Ordinal)
            && ((symbols.PipeReader is not null && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.PipeReader))
                || (symbols.PipeWriter is not null && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.PipeWriter))))
        {
            // Only flag Stream overloads that actually accept StreamPipeReaderOptions / StreamPipeWriterOptions.
            // Overloads like PipeReader.Create(ReadOnlySequence<byte>) do not rent from MemoryPool<byte>.Shared.
            IArgumentOperation? optionsArg = FindArgumentByName(inv.Arguments, "readerOptions")
                ?? FindArgumentByName(inv.Arguments, "writerOptions");
            if (optionsArg is null)
            {
                return false;
            }

            if (optionsArg.ArgumentKind == ArgumentKind.DefaultValue)
            {
                return true;
            }

            IOperation optVal = UnwrapAllConversions(optionsArg.Value);
            return IsPipeOptionsUnzeroed(optVal, symbols, unzeroedPipeOptionsLocals);
        }

        return false;
    }

    private static bool IsPipeOptionsUnzeroed(
        IOperation optVal,
        SecurityQuotaSymbols symbols,
        HashSet<ILocalSymbol> unzeroedPipeOptionsLocals)
    {
        if (optVal.ConstantValue is { HasValue: true, Value: null })
        {
            return true;
        }

        if (optVal is IPropertyReferenceOperation propRef
            && symbols.PipeOptions is not null
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, symbols.PipeOptions)
            && string.Equals(propRef.Property.Name, "Default", StringComparison.Ordinal))
        {
            return true;
        }

        if (optVal is ILocalReferenceOperation localRef)
        {
            return unzeroedPipeOptionsLocals.Contains(localRef.Local);
        }

        return IsUnzeroedPipeOptionsCreation(optVal, symbols);
    }

    private static bool IsDefaultOrSharedMemoryPool(IArgumentOperation? poolArg, INamedTypeSymbol? memoryPoolOpen)
    {
        if (poolArg is null || poolArg.ArgumentKind == ArgumentKind.DefaultValue)
        {
            return true;
        }

        IOperation val = UnwrapAllConversions(poolArg.Value);
        if (val.ConstantValue is { HasValue: true, Value: null } || val is IDefaultValueOperation)
        {
            return true;
        }

        if (val is IPropertyReferenceOperation propRef
            && memoryPoolOpen is not null
            && propRef.Property.ContainingType is INamedTypeSymbol propOwner
            && SymbolEqualityComparer.Default.Equals(propOwner.OriginalDefinition, memoryPoolOpen)
            && string.Equals(propRef.Property.Name, "Shared", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static IArgumentOperation? FindArgumentByName(ImmutableArray<IArgumentOperation> arguments, string parameterName)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            if (arg.Parameter is not null && string.Equals(arg.Parameter.Name, parameterName, StringComparison.Ordinal))
            {
                return arg;
            }
        }

        return null;
    }

    private static bool IsZeroMemoryCall(IInvocationOperation invocation, INamedTypeSymbol? cryptoOpsType) =>
        cryptoOpsType is not null
        && invocation.TargetMethod.IsStatic
        && string.Equals(invocation.TargetMethod.Name, "ZeroMemory", StringComparison.Ordinal)
        && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, cryptoOpsType);

    private static bool IsTryGetBufferCall(IInvocationOperation invocation, INamedTypeSymbol? memoryStreamType) =>
        memoryStreamType is not null
        && !invocation.TargetMethod.IsStatic
        && string.Equals(invocation.TargetMethod.Name, "TryGetBuffer", StringComparison.Ordinal)
        && invocation.TargetMethod.ContainingType is INamedTypeSymbol owner
        && DerivesFrom(owner, memoryStreamType);

    private static bool IsMemoryMarshalTryGetArrayCall(IInvocationOperation invocation, INamedTypeSymbol? memoryMarshalType) =>
        memoryMarshalType is not null
        && invocation.TargetMethod.IsStatic
        && string.Equals(invocation.TargetMethod.Name, "TryGetArray", StringComparison.Ordinal)
        && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, memoryMarshalType);

    private static bool TryExtractZeroMemoryTargetLocal(IOperation op, out ILocalSymbol? local)
    {
        IOperation current = UnwrapAllConversions(op);
        switch (current)
        {
            case ILocalReferenceOperation localRef:
                local = localRef.Local;
                return true;

            case IPropertyReferenceOperation propRef when propRef.Instance is not null
                && propRef.Property.Name is "Array" or "Span" or "Memory":
                return TryExtractZeroMemoryTargetLocal(propRef.Instance, out local);

            case IInvocationOperation inv:
                if (inv.Instance is not null
                    && inv.TargetMethod.Name is "AsSpan" or "Slice" or "GetBuffer")
                {
                    return TryExtractZeroMemoryTargetLocal(inv.Instance, out local);
                }

                if (inv.TargetMethod.IsStatic
                    && inv.Arguments.Length >= 1
                    && inv.TargetMethod.Name is "AsSpan" or "AsBytes")
                {
                    return TryExtractZeroMemoryTargetLocal(inv.Arguments[0].Value, out local);
                }
                break;

            case IObjectCreationOperation ctor when ctor.Arguments.Length >= 1
                && ctor.Type is INamedTypeSymbol { Name: "Span" or "ArraySegment" }:
                return TryExtractZeroMemoryTargetLocal(ctor.Arguments[0].Value, out local);
        }

        local = null;
        return false;
    }

    private static bool TryGetOutLocal(IOperation op, out ILocalSymbol? local)
    {
        IOperation unwrapped = UnwrapAllConversions(op);
        if (unwrapped is IDeclarationExpressionOperation declExpr)
        {
            unwrapped = declExpr.Expression;
        }

        if (unwrapped is ILocalReferenceOperation localRef)
        {
            local = localRef.Local;
            return true;
        }

        local = null;
        return false;
    }

    private static bool TryGetDirectLocal(IOperation op, out ILocalSymbol? local)
    {
        IOperation unwrapped = UnwrapAllConversions(op);
        if (unwrapped is ILocalReferenceOperation localRef)
        {
            local = localRef.Local;
            return true;
        }

        local = null;
        return false;
    }

    private static bool IsAssignedToLocalZeroedAfter(IOperation producerOp, Dictionary<ILocalSymbol, int> zeroedPositions)
    {
        IOperation? parent = producerOp.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        ILocalSymbol? assignedLocal = null;
        if (parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            assignedLocal = declarator.Symbol;
        }
        else if (parent is ISimpleAssignmentOperation assignment
            && TryGetDirectLocal(assignment.Target, out ILocalSymbol? targetLocal))
        {
            assignedLocal = targetLocal;
        }

        return assignedLocal is not null
            && zeroedPositions.TryGetValue(assignedLocal, out int wipeEnd)
            && wipeEnd > producerOp.Syntax.Span.End;
    }

    private static IOperation UnwrapAllConversions(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }
}
