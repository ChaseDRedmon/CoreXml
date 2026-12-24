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

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_excessiveQuotaRule,
        s_disabledBufferZeroingRule,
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
                && ctorRules!.TryGetValue(paramName, out QuotaRule rule)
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
        }

        public INamedTypeSymbol? XmlMultipartReaderOptions { get; }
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
}
