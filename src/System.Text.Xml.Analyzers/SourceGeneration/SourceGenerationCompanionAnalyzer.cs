using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.SourceGeneration;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SourceGenerationCompanionAnalyzer : DiagnosticAnalyzer
{
    public const string ContextMetadataNameProperty = "ContextMetadataName";
    public const string TargetFullTypeNameProperty = "TargetFullTypeName";
    public const string TargetShortTypeNameProperty = "TargetShortTypeName";

    private static readonly DiagnosticDescriptor s_unregisteredContextTypeRule = new(
        DiagnosticIds.UnregisteredContextType,
        "Type passed to XmlSerializerContext is not registered via [XmlSerializable]",
        "Type '{0}' is not registered on '{1}' via [XmlSerializable(typeof({0}))]; serialization will throw NotSupportedException at runtime",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnregisteredContextType));

    private static readonly DiagnosticDescriptor s_metadataModeRule = new(
        DiagnosticIds.MetadataModeDisablesFastHandlers,
        "XmlSourceGenerationMode.Metadata disables generated fast serialization handlers",
        "Setting GenerationMode = XmlSourceGenerationMode.Metadata on '{0}' disables direct generated fast read/write handlers; use XmlSourceGenerationMode.Default",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MetadataModeDisablesFastHandlers));

    private static readonly DiagnosticDescriptor s_optionsWithoutSerializableRule = new(
        DiagnosticIds.OptionsWithoutSerializableTypes,
        "XmlSourceGenerationOptions applied without any [XmlSerializable] registrations",
        "Context '{0}' specifies [XmlSourceGenerationOptions] without any [XmlSerializable(typeof(...))] attributes",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.OptionsWithoutSerializableTypes));

    private static readonly DiagnosticDescriptor s_preserveRefsRequiresDataContractRule = new(
        DiagnosticIds.PreserveObjectReferencesRequiresDataContract,
        "PreserveObjectReferences requires UseDataContractAttributes = true",
        "PreserveObjectReferences = true on '{0}' has no effect unless UseDataContractAttributes = true is also enabled",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreserveObjectReferencesRequiresDataContract));

    private static readonly DiagnosticDescriptor s_missingSourceGeneratorRule = new(
        DiagnosticIds.MissingSourceGeneratorReference,
        "XmlSerializerContext has no generated Default property; reference System.Text.Xml.SourceGeneration",
        "Context '{0}' declares [XmlSerializable] attributes but has no generated 'Default' property; ensure 'System.Text.Xml.SourceGeneration' is referenced",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MissingSourceGeneratorReference));

    private static readonly DiagnosticDescriptor s_shadowedCultureInfoRule = new(
        DiagnosticIds.ShadowedCultureInfoDisablesFastWriters,
        "Defining System.Globalization.CultureInfo disables generated fast-write handlers",
        "Defining type 'System.Globalization.CultureInfo' in this assembly disables System.Text.Xml.SourceGeneration fast-write handlers",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ShadowedCultureInfoDisablesFastWriters));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_unregisteredContextTypeRule,
        s_metadataModeRule,
        s_optionsWithoutSerializableRule,
        s_preserveRefsRequiresDataContractRule,
        s_missingSourceGeneratorRule,
        s_shadowedCultureInfoRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            if (!symbols.HasCore || symbols.StxXmlSerializerContext is null)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = XmlSerializerContextIndex.Build(startContext.Compilation, symbols);

            startContext.RegisterSymbolAction(
                ctx => AnalyzeNamedType(ctx, symbols),
                SymbolKind.NamedType);

            startContext.RegisterOperationAction(
                ctx => AnalyzeSerializerInvocation(ctx, symbols, contextIndex),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, WellKnownSymbols symbols)
    {
        var typeSymbol = (INamedTypeSymbol)context.Symbol;

        // STX2055: Assembly defines its own top-level non-generic System.Globalization.CultureInfo
        if (typeSymbol.ContainingType is null
            && typeSymbol.Arity == 0
            && string.Equals(typeSymbol.Name, "CultureInfo", StringComparison.Ordinal)
            && string.Equals(typeSymbol.ContainingNamespace?.ToDisplayString(), "System.Globalization", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(typeSymbol.ContainingAssembly, context.Compilation.Assembly))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_shadowedCultureInfoRule,
                typeSymbol.Locations.FirstOrDefault() ?? Location.None));
            return;
        }

        if (typeSymbol.IsAbstract || !XmlSerializerContextIndex.DerivesFrom(typeSymbol, symbols.StxXmlSerializerContext!))
        {
            return;
        }

        int serializableCount = 0;
        AttributeData? optionsAttr = null;

        foreach (AttributeData attr in typeSymbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSerializableAttribute))
            {
                serializableCount++;
                CheckMetadataGenerationMode(context, typeSymbol, attr);
            }
            else if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSourceGenerationOptionsAttribute))
            {
                optionsAttr = attr;
                CheckMetadataGenerationMode(context, typeSymbol, attr);
                CheckPreserveObjectReferences(context, typeSymbol, attr);
            }
        }

        // STX2052: [XmlSourceGenerationOptions] without any [XmlSerializable]
        if (optionsAttr is not null && serializableCount == 0)
        {
            Location loc = optionsAttr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                ?? typeSymbol.Locations.FirstOrDefault()
                ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(
                s_optionsWithoutSerializableRule,
                loc,
                typeSymbol.Name));
        }

        // STX2054: Only fire when the context satisfies generator preconditions (public, concrete, partial,
        // non-nested, non-generic, directly deriving from XmlSerializerContext, parameterless ctor)
        // so contexts that already fail STXG001 do not falsely trigger STX2054.
        if (serializableCount > 0
            && IsEligibleForSourceGeneration(typeSymbol, symbols.StxXmlSerializerContext!, context.CancellationToken)
            && !XmlSerializerContextIndex.HasPublicDefaultProperty(typeSymbol))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_missingSourceGeneratorRule,
                typeSymbol.Locations.FirstOrDefault() ?? Location.None,
                typeSymbol.Name));
        }
    }

    private static bool IsEligibleForSourceGeneration(
        INamedTypeSymbol typeSymbol,
        INamedTypeSymbol xmlSerializerContextType,
        CancellationToken cancellationToken)
    {
        if (typeSymbol.DeclaredAccessibility != Accessibility.Public
            || typeSymbol.ContainingType is not null
            || typeSymbol.IsGenericType
            || typeSymbol.IsAbstract
            || !SymbolEqualityComparer.Default.Equals(typeSymbol.BaseType, xmlSerializerContextType))
        {
            return false;
        }

        bool hasParameterlessCtor = typeSymbol.InstanceConstructors.Any(
            static c => c.Parameters.Length == 0 && c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal);
        if (!hasParameterlessCtor)
        {
            return false;
        }

        if (typeSymbol.DeclaringSyntaxReferences.Length == 0)
        {
            return false;
        }

        foreach (SyntaxReference syntaxRef in typeSymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax(cancellationToken) is not ClassDeclarationSyntax classDecl
                || !classDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return false;
            }
        }

        return true;
    }

    private static void CheckMetadataGenerationMode(SymbolAnalysisContext context, INamedTypeSymbol contextType, AttributeData attr)
    {
        foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "GenerationMode", StringComparison.Ordinal)
                && named.Value.Value is int modeVal
                && modeVal == 1) // XmlSourceGenerationMode.Metadata == 1
            {
                Location loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                    ?? contextType.Locations.FirstOrDefault()
                    ?? Location.None;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_metadataModeRule,
                    loc,
                    contextType.Name));
            }
        }
    }

    private static void CheckPreserveObjectReferences(SymbolAnalysisContext context, INamedTypeSymbol contextType, AttributeData attr)
    {
        bool preserveRefs = false;
        bool useDataContract = false;

        foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "PreserveObjectReferences", StringComparison.Ordinal)
                && named.Value.Value is bool pr)
            {
                preserveRefs = pr;
            }
            else if (string.Equals(named.Key, "UseDataContractAttributes", StringComparison.Ordinal)
                && named.Value.Value is bool udc)
            {
                useDataContract = udc;
            }
        }

        if (preserveRefs && !useDataContract)
        {
            Location loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                ?? contextType.Locations.FirstOrDefault()
                ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(
                s_preserveRefsRequiresDataContractRule,
                loc,
                contextType.Name));
        }
    }

    private static void AnalyzeSerializerInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.StxXmlSerializer)
            || !IsSerializerDataMethod(invocation.TargetMethod.Name))
        {
            return;
        }

        INamedTypeSymbol? contextType = null;
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is not null
                && SymbolEqualityComparer.Default.Equals(arg.Parameter.Type, symbols.StxXmlSerializerContext))
            {
                IOperation unwrapped = UnwrapConversion(arg.Value);
                if (unwrapped.Type is INamedTypeSymbol concreteCtx
                    && !SymbolEqualityComparer.Default.Equals(concreteCtx, symbols.StxXmlSerializerContext))
                {
                    contextType = concreteCtx;
                }
            }
        }

        if (contextType is null || !contextIndex.IsKnownGeneratedContext(contextType))
        {
            return;
        }

        ITypeSymbol? targetType = null;
        if (invocation.TargetMethod.TypeArguments.Length == 1)
        {
            targetType = invocation.TargetMethod.TypeArguments[0];
        }
        else
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (UnwrapConversion(arg.Value) is ITypeOfOperation typeOfOp)
                {
                    targetType = typeOfOp.TypeOperand;
                    break;
                }
            }
        }

        if (targetType is null
            || targetType is ITypeParameterSymbol
            || targetType.TypeKind == TypeKind.Error
            || contextIndex.IsTypeRegisteredOrBuiltIn(contextType, targetType))
        {
            return;
        }

        ITypeSymbol unwrappedTarget = XmlSerializerContextIndex.UnwrapNullable(targetType);
        // Only offer auto-fix when the unwrapped target is a concrete named type (not an array/collection)
        bool canAutoRegister = unwrappedTarget is INamedTypeSymbol namedTarget
            && !XmlSerializerContextIndex.IsCollectionType(namedTarget);

        ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        if (canAutoRegister)
        {
            props[ContextMetadataNameProperty] = contextType.ToDisplayString();
            props[TargetFullTypeNameProperty] = unwrappedTarget.ToDisplayString();
            props[TargetShortTypeNameProperty] = unwrappedTarget.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        }

        context.ReportDiagnostic(Diagnostic.Create(
            s_unregisteredContextTypeRule,
            invocation.Syntax.GetLocation(),
            props.ToImmutable(),
            unwrappedTarget.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            contextType.Name));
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

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }
}
