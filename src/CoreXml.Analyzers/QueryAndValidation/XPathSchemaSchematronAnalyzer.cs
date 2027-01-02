using System.Collections.Immutable;
using CoreXml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.QueryAndValidation;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XPathSchemaSchematronAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string TargetMethodProperty = "TargetMethod";
    public const string CancellationTokenParamProperty = "CancellationTokenParam";
    public const string FixKindNewNamespaceContext = "NewNamespaceContext";
    public const string FixKindHoistCompiled = "HoistCompiled";
    public const string FixKindTypedEvaluate = "TypedEvaluate";
    public const string FixKindSelectSingleNode = "SelectSingleNode";
    public const string FixKindMigrateXPathCompile = "MigrateXPathCompile";
    public const string FixKindMigrateXmlNsManager = "MigrateXmlNsManager";
    public const string FixKindUseIsValid = "UseIsValid";
    public const string FixKindPassNullOptions = "PassNullOptions";
    public const string FixKindPassUtf8Bytes = "PassUtf8Bytes";
    public const string FixKindValidateAsync = "ValidateAsync";
    public const string FixKindMigrateSchemaSet = "MigrateSchemaSet";
    public const string FixKindForwardSchematronCt = "ForwardSchematronCt";

    private static readonly ImmutableHashSet<string> s_scalarXPathFunctions = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "count",
        "string",
        "boolean",
        "number",
        "sum",
        "concat",
        "string-length",
        "normalize-space",
        "starts-with",
        "contains",
        "substring",
        "substring-before",
        "substring-after",
        "translate",
        "floor",
        "ceiling",
        "round",
        "not",
        "true",
        "false",
        "position",
        "last",
        "local-name",
        "namespace-uri",
        "name");

    private static readonly ImmutableHashSet<string> s_xpathAxes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "ancestor",
        "ancestor-or-self",
        "attribute",
        "child",
        "descendant",
        "descendant-or-self",
        "following",
        "following-sibling",
        "namespace",
        "parent",
        "preceding",
        "preceding-sibling",
        "self");

    private static readonly DiagnosticDescriptor s_invalidXPathNsOrOptsRule = new(
        DiagnosticIds.InvalidXPathNamespaceOrOptions,
        "Invalid XmlNamespaceContext mutation, reserved prefix, or XPath budget/options",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidXPathNamespaceOrOptions));

    private static readonly DiagnosticDescriptor s_invalidXPathExprOrPrefixRule = new(
        DiagnosticIds.InvalidXPathExpressionOrPrefix,
        "Invalid XPath 1.0 syntax, undeclared namespace prefix, or scalar AsNodeSet misuse",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidXPathExpressionOrPrefix));

    private static readonly DiagnosticDescriptor s_escapingXPathViewRule = new(
        DiagnosticIds.EscapingXPathDocumentOrNode,
        "Do not escape XmlXPathDocument or XmlXPathNode past using Dom.XmlDocument scope",
        "'{0}' borrows from using-scoped Dom.XmlDocument '{1}' and must not escape its disposal scope",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.EscapingXPathDocumentOrNode));

    private static readonly DiagnosticDescriptor s_uncachedXPathRule = new(
        DiagnosticIds.UncachedXPathCompilationOrDocument,
        "Cache compiled XmlXPathExpression or reuse XmlXPathDocument across queries",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedXPathCompilationOrDocument));

    private static readonly DiagnosticDescriptor s_preferTypedXPathRule = new(
        DiagnosticIds.PreferTypedXPathEvaluation,
        "Use typed EvaluateString/Boolean/Number/NodeSet or SelectSingleNode instead of intermediate wrappers",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferTypedXPathEvaluation));

    private static readonly DiagnosticDescriptor s_migrateBclXPathRule = new(
        DiagnosticIds.MigrateLegacyBclXPath,
        "Migrate System.Xml.XPath to CoreXml.XPath",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateLegacyBclXPath));

    private static readonly DiagnosticDescriptor s_invalidSchemaCheckOrOptsRule = new(
        DiagnosticIds.InvalidSchemaValidationCheckOrOptions,
        "Check XmlSchemaValidationResult.IsValid and use valid schema set/options",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidSchemaValidationCheckOrOptions));

    private static readonly DiagnosticDescriptor s_unsafeSchemaOrResolverRule = new(
        DiagnosticIds.UnsafeSchemaValidationOrResolver,
        "Review disabled XSD validation checks or unvalidated IXmlSchemaResolver I/O",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeSchemaValidationOrResolver));

    private static readonly DiagnosticDescriptor s_uncachedSchemaRule = new(
        DiagnosticIds.UncachedSchemaCompilationOrOptions,
        "Cache compiled XmlCompiledSchema and avoid per-call default XmlSchemaValidationOptions",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedSchemaCompilationOrOptions));

    private static readonly DiagnosticDescriptor s_preferUtf8OrAsyncSchemaRule = new(
        DiagnosticIds.PreferUtf8OrAsyncSchemaValidation,
        "Pass UTF-8 bytes directly or use ValidateAsync inside async methods",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferUtf8OrAsyncSchemaValidation));

    private static readonly DiagnosticDescriptor s_migrateBclSchemaRule = new(
        DiagnosticIds.MigrateLegacyBclXmlSchema,
        "Migrate System.Xml.Schema validation to CoreXml.Schema.XmlCompiledSchema",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateLegacyBclXmlSchema));

    private static readonly DiagnosticDescriptor s_invalidSchematronCheckOrOptsRule = new(
        DiagnosticIds.InvalidSchematronReportCheckOrOptions,
        "Check SchematronReport.IsValid, inspect Truncated, and use valid Schematron options",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidSchematronReportCheckOrOptions));

    private static readonly DiagnosticDescriptor s_unsafeSchematronResolverOrCtRule = new(
        DiagnosticIds.UnsafeSchematronResolverOrMissingToken,
        "Review unvalidated ISchematronIncludeResolver I/O or forward CancellationToken",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeSchematronResolverOrMissingToken));

    private static readonly DiagnosticDescriptor s_uncachedSchematronRule = new(
        DiagnosticIds.UncachedSchematronCompilationOrDocument,
        "Cache compiled SchematronSchema and reuse Dom.XmlDocument across validations",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedSchematronCompilationOrDocument));

    private static readonly DiagnosticDescriptor s_migrateXsltSchematronRule = new(
        DiagnosticIds.MigrateXsltSchematronToNative,
        "Migrate XslCompiledTransform-based Schematron to native CoreXml.Schematron",
        "Consider migrating 'XslCompiledTransform' XML rule validation to native AOT-safe 'CoreXml.Schematron.SchematronSchema'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateXsltSchematronToNative));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_invalidXPathNsOrOptsRule,
        s_invalidXPathExprOrPrefixRule,
        s_escapingXPathViewRule,
        s_uncachedXPathRule,
        s_preferTypedXPathRule,
        s_migrateBclXPathRule,
        s_invalidSchemaCheckOrOptsRule,
        s_unsafeSchemaOrResolverRule,
        s_uncachedSchemaRule,
        s_preferUtf8OrAsyncSchemaRule,
        s_migrateBclSchemaRule,
        s_invalidSchematronCheckOrOptsRule,
        s_unsafeSchematronResolverOrCtRule,
        s_uncachedSchematronRule,
        s_migrateXsltSchematronRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? xpathNsCtx = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlNamespaceContext");
            INamedTypeSymbol? xpathOptions = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathOptions");
            INamedTypeSymbol? xpathBudget = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathExecutionBudget");
            INamedTypeSymbol? xpathDoc = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathDocument");
            INamedTypeSymbol? xpathNode = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathNode");
            INamedTypeSymbol? xpathValue = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathValue");
            INamedTypeSymbol? xpathDocExt = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath.XmlDocumentXPathExtensions");
            INamedTypeSymbol? stxSchemaSet = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.XmlSchemaSet");
            INamedTypeSymbol? schemaCompOpts = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.XmlSchemaCompilationOptions");
            INamedTypeSymbol? schemaValOpts = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.XmlSchemaValidationOptions");
            INamedTypeSymbol? schemaValResult = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.XmlSchemaValidationResult");
            INamedTypeSymbol? schemaResolver = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.IXmlSchemaResolver");
            INamedTypeSymbol? xmlSchemaRegex = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schema.XmlSchemaRegex");
            INamedTypeSymbol? xdmItem = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath2.XdmItem");
            INamedTypeSymbol? xdmSequence = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath2.XdmSequence");
            INamedTypeSymbol? xpath2DocExt = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath2.XmlDocumentXPath2Extensions");
            INamedTypeSymbol? xpath2Expr = startContext.Compilation.GetTypeByMetadataName("CoreXml.XPath2.XmlXPath2Expression");
            INamedTypeSymbol? timeoutType = startContext.Compilation.GetTypeByMetadataName("System.Threading.Timeout");
            INamedTypeSymbol? regexType = startContext.Compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex");
            INamedTypeSymbol? timeSpanType = startContext.Compilation.GetTypeByMetadataName("System.TimeSpan");
            INamedTypeSymbol? schCompOpts = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schematron.SchematronCompilationOptions");
            INamedTypeSymbol? schValOpts = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schematron.SchematronValidationOptions");
            INamedTypeSymbol? schReport = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schematron.SchematronReport");
            INamedTypeSymbol? schResolver = startContext.Compilation.GetTypeByMetadataName("CoreXml.Schematron.ISchematronIncludeResolver");
            INamedTypeSymbol? bclNsManager = startContext.Compilation.GetTypeByMetadataName("System.Xml.XmlNamespaceManager");
            INamedTypeSymbol? bclXPathDoc = startContext.Compilation.GetTypeByMetadataName("System.Xml.XPath.XPathDocument");
            INamedTypeSymbol? bclXslTransform = startContext.Compilation.GetTypeByMetadataName("System.Xml.Xsl.XslCompiledTransform");
            INamedTypeSymbol? bclXmlReaderSettings = startContext.Compilation.GetTypeByMetadataName("System.Xml.XmlReaderSettings");
            INamedTypeSymbol? encodingType = startContext.Compilation.GetTypeByMetadataName("System.Text.Encoding");
            INamedTypeSymbol? streamType = startContext.Compilation.GetTypeByMetadataName("System.IO.Stream");
            INamedTypeSymbol? ctType = startContext.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");

            bool hasAnyStx = symbols.StxXmlXPathExpression is not null
                || symbols.StxXmlCompiledSchema is not null
                || symbols.StxSchematronSchema is not null
                || xmlSchemaRegex is not null
                || xdmItem is not null
                || xdmSequence is not null;
            bool hasAnyBcl = symbols.BclXPathExpression is not null
                || symbols.BclXmlSchemaSet is not null
                || bclNsManager is not null
                || bclXPathDoc is not null
                || bclXslTransform is not null;

            if (!hasAnyStx && !hasAnyBcl)
            {
                return;
            }

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(
                    ctx,
                    symbols,
                    xpathOptions,
                    xpathBudget,
                    schemaCompOpts,
                    schemaValOpts,
                    schCompOpts,
                    schValOpts,
                    bclNsManager,
                    bclXPathDoc,
                    bclXslTransform,
                    bclXmlReaderSettings,
                    ctType),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    symbols,
                    xpathNsCtx,
                    xpathValue,
                    xpathDocExt,
                    stxSchemaSet,
                    schemaValOpts,
                    xmlSchemaRegex,
                    timeoutType,
                    regexType,
                    timeSpanType,
                    encodingType,
                    streamType),
                OperationKind.Invocation);

            if (schemaValResult is not null || schReport is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeBinaryOperator(ctx, schemaValResult, schReport),
                    OperationKind.BinaryOperator);
            }

            if (hasAnyStx)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeBlockPatterns(ctx, symbols, xpathDoc, xpathNode, xpathDocExt, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr, schemaResolver, schResolver));
            }
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xpathOptions,
        INamedTypeSymbol? xpathBudget,
        INamedTypeSymbol? schemaCompOpts,
        INamedTypeSymbol? schemaValOpts,
        INamedTypeSymbol? schCompOpts,
        INamedTypeSymbol? schValOpts,
        INamedTypeSymbol? bclNsManager,
        INamedTypeSymbol? bclXPathDoc,
        INamedTypeSymbol? bclXslTransform,
        INamedTypeSymbol? bclXmlReaderSettings,
        INamedTypeSymbol? ctType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // CXML7001: XmlXPathExecutionBudget(maxSteps <= 0) & non-positive XmlXPathOptions
        if (xpathBudget is not null && SymbolEqualityComparer.Default.Equals(createdType, xpathBudget)
            && creation.Arguments.Length == 1
            && TryGetConstantLong(creation.Arguments[0].Value, out long maxSteps) && maxSteps <= 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidXPathNsOrOptsRule,
                creation.Arguments[0].Syntax.GetLocation(),
                "XmlXPathExecutionBudget maxSteps must be greater than 0"));
            return;
        }

        if (xpathOptions is not null && SymbolEqualityComparer.Default.Equals(createdType, xpathOptions) && creation.Initializer is not null)
        {
            ValidatePositiveNumericInitializers(context, creation.Initializer, s_invalidXPathNsOrOptsRule, "XmlXPathOptions");
            return;
        }

        // CXML7007 & CXML7008: XmlSchemaCompilationOptions & XmlSchemaValidationOptions
        if (schemaCompOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, schemaCompOpts) && creation.Initializer is not null)
        {
            ValidatePositiveNumericInitializers(context, creation.Initializer, s_invalidSchemaCheckOrOptsRule, "XmlSchemaCompilationOptions");
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                    && string.Equals(propRef.Property.Name, "EnforceUniqueParticleAttribution", StringComparison.Ordinal)
                    && assign.Value.ConstantValue is { HasValue: true, Value: false })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeSchemaOrResolverRule,
                        assign.Syntax.GetLocation(),
                        "Disabling EnforceUniqueParticleAttribution weakens deterministic XSD content-model validation"));
                }
            }

            return;
        }

        if (schemaValOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, schemaValOpts) && creation.Initializer is not null)
        {
            ValidatePositiveNumericInitializers(context, creation.Initializer, s_invalidSchemaCheckOrOptsRule, "XmlSchemaValidationOptions");
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                    && string.Equals(propRef.Property.Name, "ValidateIdConstraints", StringComparison.Ordinal)
                    && assign.Value.ConstantValue is { HasValue: true, Value: false })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeSchemaOrResolverRule,
                        assign.Syntax.GetLocation(),
                        "Disabling ValidateIdConstraints skips XML ID/IDREF/xs:key/xs:unique integrity checks"));
                }
            }

            return;
        }

        // CXML7013 & CXML7014: SchematronCompilationOptions & SchematronValidationOptions
        if (schCompOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, schCompOpts) && creation.Initializer is not null)
        {
            ValidatePositiveNumericInitializers(context, creation.Initializer, s_invalidSchematronCheckOrOptsRule, "SchematronCompilationOptions");
            return;
        }

        if (schValOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, schValOpts))
        {
            bool hasCtAssigned = false;
            if (creation.Initializer is not null)
            {
                ValidatePositiveNumericInitializers(context, creation.Initializer, s_invalidSchematronCheckOrOptsRule, "SchematronValidationOptions");
                foreach (IOperation init in creation.Initializer.Initializers)
                {
                    if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef }
                        && string.Equals(propRef.Property.Name, "CancellationToken", StringComparison.Ordinal))
                    {
                        hasCtAssigned = true;
                    }
                }
            }

            if (!hasCtAssigned && ctType is not null && !IsCancellationTokenAssignedOnLocal(creation))
            {
                IParameterSymbol? ctParam = FindEnclosingCancellationTokenParameter(context, creation.Syntax, ctType);
                if (ctParam is not null)
                {
                    ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                    props[FixKindProperty] = FixKindForwardSchematronCt;
                    props[CancellationTokenParamProperty] = ctParam.Name;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeSchematronResolverOrCtRule,
                        creation.Syntax.GetLocation(),
                        props.ToImmutable(),
                        $"Forward in-scope CancellationToken '{ctParam.Name}' to SchematronValidationOptions.CancellationToken"));
                }
            }

            return;
        }

        // CXML7006: System.Xml.XmlNamespaceManager / XPathDocument migration
        if (bclNsManager is not null && SymbolEqualityComparer.Default.Equals(createdType, bclNsManager))
        {
            ImmutableDictionary<string, string?> props = symbols.StxXmlXPathExpression is not null
                && IsSafeVarLocalForSimpleReplacement(creation)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindMigrateXmlNsManager)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXPathRule,
                creation.Syntax.GetLocation(),
                props,
                "Consider migrating 'System.Xml.XmlNamespaceManager' to 'CoreXml.XPath.XmlNamespaceContext'"));
            return;
        }

        if (bclXPathDoc is not null && SymbolEqualityComparer.Default.Equals(createdType, bclXPathDoc))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXPathRule,
                creation.Syntax.GetLocation(),
                "Consider migrating 'System.Xml.XPath.XPathDocument' to 'CoreXml.Dom.XmlDocument' + 'XmlXPathDocument.Create'"));
            return;
        }

        // CXML7011: System.Xml.Schema.XmlSchemaSet / XmlReaderSettings { ValidationType = Schema } migration
        if (symbols.BclXmlSchemaSet is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.BclXmlSchemaSet))
        {
            ImmutableDictionary<string, string?> props = symbols.StxXmlCompiledSchema is not null
                && creation.Arguments.Length == 0
                && creation.Initializer is null
                && IsSafeVarLocalForSimpleReplacement(creation)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindMigrateSchemaSet)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclSchemaRule,
                creation.Syntax.GetLocation(),
                props,
                "Consider migrating 'System.Xml.Schema.XmlSchemaSet' to 'CoreXml.Schema.XmlSchemaSet' / 'XmlCompiledSchema'"));
            return;
        }

        if (bclXmlReaderSettings is not null && SymbolEqualityComparer.Default.Equals(createdType, bclXmlReaderSettings) && creation.Initializer is not null)
        {
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                    && string.Equals(propRef.Property.Name, "ValidationType", StringComparison.Ordinal)
                    && assign.Value.ConstantValue is { HasValue: true, Value: int vt }
                    && vt == 4) // ValidationType.Schema == 4
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_migrateBclSchemaRule,
                        assign.Syntax.GetLocation(),
                        "Consider migrating 'XmlReaderSettings { ValidationType = ValidationType.Schema }' to streaming 'CoreXml.Schema.XmlCompiledSchema'"));
                }
            }

            return;
        }

        // CXML7016: XslCompiledTransform migration
        if (bclXslTransform is not null && SymbolEqualityComparer.Default.Equals(createdType, bclXslTransform))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXsltSchematronRule,
                creation.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xpathNsCtx,
        INamedTypeSymbol? xpathValue,
        INamedTypeSymbol? xpathDocExt,
        INamedTypeSymbol? stxSchemaSet,
        INamedTypeSymbol? schemaValOpts,
        INamedTypeSymbol? xmlSchemaRegex,
        INamedTypeSymbol? timeoutType,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType,
        INamedTypeSymbol? encodingType,
        INamedTypeSymbol? streamType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // CXML7001: XmlNamespaceContext.Empty.AddNamespace(...) or reserved xml/xmlns prefix
        if (xpathNsCtx is not null
            && SymbolEqualityComparer.Default.Equals(containing, xpathNsCtx)
            && string.Equals(method.Name, "AddNamespace", StringComparison.Ordinal))
        {
            if (invocation.Instance is IPropertyReferenceOperation propRef
                && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, xpathNsCtx)
                && string.Equals(propRef.Property.Name, "Empty", StringComparison.Ordinal))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindNewNamespaceContext);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidXPathNsOrOptsRule,
                    propRef.Syntax.GetLocation(),
                    props,
                    "Do not call AddNamespace on immutable 'XmlNamespaceContext.Empty'; construct 'new XmlNamespaceContext()' instead"));
            }

            if (invocation.Arguments.Length >= 1
                && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string prefix }
                && (string.Equals(prefix, "xml", StringComparison.Ordinal) || string.Equals(prefix, "xmlns", StringComparison.Ordinal)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidXPathNsOrOptsRule,
                    invocation.Arguments[0].Syntax.GetLocation(),
                    $"Reserved XML namespace prefix '{prefix}' cannot be bound in XmlNamespaceContext"));
            }

            return;
        }

        // CXML7002 & CXML7004: XmlXPathExpression.Compile(constantString, namespaces)
        if (symbols.StxXmlXPathExpression is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlXPathExpression)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1)
        {
            if (invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string xpathLiteral })
            {
                bool hasNsArg = invocation.Arguments.Length >= 2
                    && invocation.Arguments[1].ArgumentKind != ArgumentKind.DefaultValue
                    && invocation.Arguments[1].Value.ConstantValue is not { HasValue: true, Value: null };
                ValidateConstantXPathExpression(context, xpathLiteral, hasNsArg, invocation.Arguments[0].Syntax.GetLocation(), isAsNodeSet: false);

                if (!CorePerformanceAnalyzer.IsOneTimeStaticOrLazyInitializer(invocation.Syntax, context.ContainingSymbol, invocation.SemanticModel, context.CancellationToken)
                    && IsUncachedHotCall(invocation.Syntax))
                {
                    ImmutableDictionary<string, string?> props = CanHoistExpression(invocation, context.CancellationToken)
                        ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                        : ImmutableDictionary<string, string?>.Empty;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_uncachedXPathRule,
                        invocation.Syntax.GetLocation(),
                        props,
                        "Cache compiled constant 'XmlXPathExpression' in a static readonly field instead of recompiling per call"));
                }
            }

            return;
        }

        // CXML7002 on XmlDocumentXPathExtensions.SelectNodes / SelectSingleNode / EvaluateXPath
        if (xpathDocExt is not null
            && SymbolEqualityComparer.Default.Equals(containing, xpathDocExt)
            && method.Name is "SelectNodes" or "SelectSingleNode" or "EvaluateXPath"
            && invocation.Arguments.Length >= 2
            && invocation.Arguments[1].Value.ConstantValue is { HasValue: true, Value: string extXPath })
        {
            bool hasNsArg = invocation.Arguments.Length >= 3
                && invocation.Arguments[2].ArgumentKind != ArgumentKind.DefaultValue
                && invocation.Arguments[2].Value.ConstantValue is not { HasValue: true, Value: null };
            ValidateConstantXPathExpression(
                context,
                extXPath,
                hasNsArg,
                invocation.Arguments[1].Syntax.GetLocation(),
                isAsNodeSet: method.Name is "SelectNodes" or "SelectSingleNode");
        }

        // CXML7005 & CXML7002: expr.Evaluate(...).AsString()/AsBoolean()/AsNumber()/AsNodeSet()
        // Note: EvaluateString/Boolean/Number/NodeSet accept XmlDocument or XmlXPathNode (not XmlElementView)
        if (xpathValue is not null
            && SymbolEqualityComparer.Default.Equals(containing, xpathValue)
            && method.Name is "AsString" or "AsBoolean" or "AsNumber" or "AsNodeSet"
            && invocation.Instance is IInvocationOperation evalCall
            && symbols.StxXmlXPathExpression is not null
            && SymbolEqualityComparer.Default.Equals(evalCall.TargetMethod.ContainingType, symbols.StxXmlXPathExpression)
            && string.Equals(evalCall.TargetMethod.Name, "Evaluate", StringComparison.Ordinal)
            && evalCall.Arguments.Length >= 1
            && (symbols.StxXmlElementView is null
                || !SymbolEqualityComparer.Default.Equals(evalCall.Arguments[0].Parameter?.Type, symbols.StxXmlElementView)))
        {
            string typedMethod = method.Name switch
            {
                "AsString" => "EvaluateString",
                "AsBoolean" => "EvaluateBoolean",
                "AsNumber" => "EvaluateNumber",
                _ => "EvaluateNodeSet",
            };

            ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            props[FixKindProperty] = FixKindTypedEvaluate;
            props[TargetMethodProperty] = typedMethod;

            context.ReportDiagnostic(Diagnostic.Create(
                s_preferTypedXPathRule,
                invocation.Syntax.GetLocation(),
                props.ToImmutable(),
                $"Use '{typedMethod}(...)' directly instead of 'Evaluate(...).{method.Name}()'"));
            return;
        }

        // CXML7005: doc.SelectNodes(...).FirstOrDefault() -> doc.SelectSingleNode(...)
        if (string.Equals(method.Name, "FirstOrDefault", StringComparison.Ordinal)
            && invocation.Arguments.Length == 1
            && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation selectNodesCall
            && xpathDocExt is not null
            && SymbolEqualityComparer.Default.Equals(selectNodesCall.TargetMethod.ContainingType, xpathDocExt)
            && string.Equals(selectNodesCall.TargetMethod.Name, "SelectNodes", StringComparison.Ordinal))
        {
            // SelectSingleNode returns XmlXPathNode? whereas FirstOrDefault returns XmlXPathNode; only auto-fix when consumer expects nullable/discard
            bool canFixSingleNode = IsNullableOrDiscardedConsumer(invocation);
            ImmutableDictionary<string, string?> props = canFixSingleNode
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindSelectSingleNode)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferTypedXPathRule,
                invocation.Syntax.GetLocation(),
                props,
                "Use 'SelectSingleNode(...)' instead of 'SelectNodes(...).FirstOrDefault()'"));
            return;
        }

        // CXML7006: System.Xml.XPath.XPathExpression.Compile(...)
        if (symbols.BclXPathExpression is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXPathExpression)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal))
        {
            ImmutableDictionary<string, string?> props = symbols.StxXmlXPathExpression is not null
                && invocation.Arguments.Length == 1
                && IsSafeVarLocalForSimpleReplacement(invocation)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindMigrateXPathCompile)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXPathRule,
                invocation.Syntax.GetLocation(),
                props,
                "Consider migrating 'System.Xml.XPath.XPathExpression.Compile' to 'CoreXml.XPath.XmlXPathExpression.Compile'"));
            return;
        }

        // CXML7008 & CXML7009: XmlSchemaRegex.Compile(...)
        if (xmlSchemaRegex is not null
            && SymbolEqualityComparer.Default.Equals(containing, xmlSchemaRegex)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal))
        {
            bool hasInvalidTimeout = false;
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "matchTimeout", StringComparison.Ordinal)
                    && arg.ArgumentKind != ArgumentKind.DefaultValue)
                {
                    string? timeoutIssue = ClassifyUnsafeMatchTimeout(arg.Value, timeoutType, regexType, timeSpanType);
                    if (timeoutIssue is not null)
                    {
                        hasInvalidTimeout = true;
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeSchemaOrResolverRule,
                            arg.Syntax.GetLocation(),
                            timeoutIssue));
                    }
                    break;
                }
            }

            if (IsInsideLoop(invocation.Syntax))
            {
                bool canHoist = !hasInvalidTimeout
                    && invocation.Arguments.Length >= 1
                    && IsConstantSchemaInput(invocation.Arguments[0].Value)
                    && CanHoistExpression(invocation, context.CancellationToken);
                ImmutableDictionary<string, string?> props = canHoist
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedSchemaRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    "Cache compiled 'XmlSchemaRegex' in a static readonly field instead of recompiling inside a loop"));
            }

            return;
        }

        // CXML7009: XmlCompiledSchema.Compile(constant) inside loop/method
        if (symbols.StxXmlCompiledSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlCompiledSchema)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && IsConstantSchemaInput(invocation.Arguments[0].Value)
            && !CorePerformanceAnalyzer.IsOneTimeStaticOrLazyInitializer(invocation.Syntax, context.ContainingSymbol, invocation.SemanticModel, context.CancellationToken)
            && IsUncachedHotCall(invocation.Syntax))
        {
            ImmutableDictionary<string, string?> props = CanHoistExpression(invocation, context.CancellationToken)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedSchemaRule,
                invocation.Syntax.GetLocation(),
                props,
                "Cache compiled 'XmlCompiledSchema' in a static readonly field instead of recompiling per call"));
            return;
        }

        // CXML7007: new XmlSchemaSet().Compile() with no schemas added
        if (stxSchemaSet is not null
            && SymbolEqualityComparer.Default.Equals(containing, stxSchemaSet)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal)
            && invocation.Instance is IObjectCreationOperation)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidSchemaCheckOrOptsRule,
                invocation.Syntax.GetLocation(),
                "Compiling an empty XmlSchemaSet throws XmlSchemaException; call Add(...) before Compile()"));
            return;
        }

        // CXML7009 & CXML7010: XmlCompiledSchema.Validate(...)
        if (symbols.StxXmlCompiledSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlCompiledSchema)
            && string.Equals(method.Name, "Validate", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1)
        {
            // CXML7009: default `new XmlSchemaValidationOptions()` with empty initializer passed per call
            if (invocation.Arguments.Length >= 2
                && schemaValOpts is not null
                && UnwrapConversion(invocation.Arguments[1].Value) is IObjectCreationOperation { Arguments.Length: 0, Initializer: null } optsCtor
                && SymbolEqualityComparer.Default.Equals(optsCtor.Type, schemaValOpts))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindPassNullOptions);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_uncachedSchemaRule,
                    optsCtor.Syntax.GetLocation(),
                    props,
                    "Pass null instead of allocating a default 'new XmlSchemaValidationOptions()' per call"));
            }

            // CXML7010(a): schema.Validate(Encoding.UTF8.GetString(bytes))
            if (encodingType is not null
                && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation getStrCall
                && string.Equals(getStrCall.TargetMethod.Name, "GetString", StringComparison.Ordinal)
                && getStrCall.Arguments.Length == 1
                && getStrCall.Instance is IPropertyReferenceOperation encProp
                && string.Equals(encProp.Property.Name, "UTF8", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(encProp.Property.ContainingType, encodingType))
            {
                bool canFixUtf8 = invocation.Arguments[0].Syntax is ArgumentSyntax { NameColon: null };
                ImmutableDictionary<string, string?> props = canFixUtf8
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindPassUtf8Bytes)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferUtf8OrAsyncSchemaRule,
                    getStrCall.Syntax.GetLocation(),
                    props,
                    "Pass UTF-8 bytes directly to 'XmlCompiledSchema.Validate' instead of decoding via 'Encoding.UTF8.GetString'"));
            }

            // CXML7010(b): sync schema.Validate(stream) inside async method -> await schema.ValidateAsync(stream)
            if (streamType is not null
                && DerivesFromOrEquals(invocation.Arguments[0].Parameter?.Type as INamedTypeSymbol, streamType)
                && IsInsideAsyncCallable(invocation.Syntax))
            {
                bool canFixAsync = invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax };
                ImmutableDictionary<string, string?> props = canFixAsync
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindValidateAsync)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferUtf8OrAsyncSchemaRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    "Use asynchronous 'await schema.ValidateAsync(stream, ...)' instead of synchronous 'Validate(stream)' inside an async method"));
            }

            return;
        }

        // CXML7015: SchematronSchema.Compile(constant) inside loop/method
        if (symbols.StxSchematronSchema is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxSchematronSchema)
            && string.Equals(method.Name, "Compile", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && IsConstantSchemaInput(invocation.Arguments[0].Value)
            && !CorePerformanceAnalyzer.IsOneTimeStaticOrLazyInitializer(invocation.Syntax, context.ContainingSymbol, invocation.SemanticModel, context.CancellationToken)
            && IsUncachedHotCall(invocation.Syntax))
        {
            ImmutableDictionary<string, string?> props = CanHoistExpression(invocation, context.CancellationToken)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedSchematronRule,
                invocation.Syntax.GetLocation(),
                props,
                "Cache compiled 'SchematronSchema' in a static readonly field instead of recompiling per call"));
        }
    }

    private static void AnalyzeBinaryOperator(
        OperationAnalysisContext context,
        INamedTypeSymbol? schemaValResult,
        INamedTypeSymbol? schReport)
    {
        var bin = (IBinaryOperation)context.Operation;
        if (bin.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
        {
            return;
        }

        IPropertyReferenceOperation? countProp = null;
        if (bin.RightOperand.ConstantValue is { HasValue: true, Value: 0 }
            && UnwrapConversion(bin.LeftOperand) is IPropertyReferenceOperation leftCount
            && string.Equals(leftCount.Property.Name, "Count", StringComparison.Ordinal))
        {
            countProp = leftCount;
        }
        else if (bin.LeftOperand.ConstantValue is { HasValue: true, Value: 0 }
            && UnwrapConversion(bin.RightOperand) is IPropertyReferenceOperation rightCount
            && string.Equals(rightCount.Property.Name, "Count", StringComparison.Ordinal))
        {
            countProp = rightCount;
        }

        if (countProp?.Instance is not IPropertyReferenceOperation collProp)
        {
            return;
        }

        // CXML7007: result.Diagnostics.Count == 0 -> result.IsValid
        if (schemaValResult is not null
            && string.Equals(collProp.Property.Name, "Diagnostics", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(collProp.Property.ContainingType, schemaValResult))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindUseIsValid);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidSchemaCheckOrOptsRule,
                bin.Syntax.GetLocation(),
                props,
                "Check 'result.IsValid' instead of 'result.Diagnostics.Count == 0' (warnings do not invalidate a schema result)"));
            return;
        }

        // CXML7013: report.Findings.Count == 0 -> report.IsValid
        if (schReport is not null
            && string.Equals(collProp.Property.Name, "Findings", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(collProp.Property.ContainingType, schReport))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindUseIsValid);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidSchematronCheckOrOptsRule,
                bin.Syntax.GetLocation(),
                props,
                "Check 'report.IsValid' instead of 'report.Findings.Count == 0' (warnings, information, and successful reports do not fail validation)"));
        }
    }

    private static void AnalyzeBlockPatterns(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xpathDoc,
        INamedTypeSymbol? xpathNode,
        INamedTypeSymbol? xpathDocExt,
        INamedTypeSymbol? xdmItem,
        INamedTypeSymbol? xdmSequence,
        INamedTypeSymbol? xpath2DocExt,
        INamedTypeSymbol? xpath2Expr,
        INamedTypeSymbol? schemaResolver,
        INamedTypeSymbol? schResolver)
    {
        // CXML7008 & CXML7014: Detect unvalidated File/HttpClient I/O inside IXmlSchemaResolver / ISchematronIncludeResolver methods
        if (context.OwningSymbol is IMethodSymbol owningMethod)
        {
            bool isSchemaResolverMethod = schemaResolver is not null
                && string.Equals(owningMethod.Name, "ResolveSchema", StringComparison.Ordinal)
                && owningMethod.ContainingType.AllInterfaces.Contains(schemaResolver, SymbolEqualityComparer.Default);
            bool isSchResolverMethod = schResolver is not null
                && string.Equals(owningMethod.Name, "ResolveInclude", StringComparison.Ordinal)
                && owningMethod.ContainingType.AllInterfaces.Contains(schResolver, SymbolEqualityComparer.Default);

            if (isSchemaResolverMethod || isSchResolverMethod)
            {
                foreach (IOperation block in context.OperationBlocks)
                {
                    foreach (IOperation op in block.DescendantsAndSelf())
                    {
                        if (op is IInvocationOperation ioCall)
                        {
                            string? owner = ioCall.TargetMethod.ContainingType?.ToDisplayString();
                            if (owner is "System.IO.File" or "System.Net.Http.HttpClient")
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    isSchemaResolverMethod ? s_unsafeSchemaOrResolverRule : s_unsafeSchematronResolverOrCtRule,
                                    ioCall.Syntax.GetLocation(),
                                    $"Direct '{owner}.{ioCall.TargetMethod.Name}' inside '{owningMethod.ContainingType.Name}.{owningMethod.Name}' risks SSRF or path traversal; validate URIs against an allowlist or use a dictionary resolver"));
                            }
                        }
                    }
                }
            }
        }

        foreach (IOperation block in context.OperationBlocks)
        {
            // CXML7003: Track using-scoped Dom.XmlDocument locals and flag escaping XmlXPathDocument/XmlXPathNode/XdmItem/XdmSequence
            if (symbols.StxDomXmlDocument is not null
                && (xpathDoc is not null || xpathNode is not null || xdmItem is not null || xdmSequence is not null))
            {
                CheckEscapingXPathViews(context, block, symbols, xpathDoc, xpathNode, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr);
            }

            // CXML7004: Repeated doc.SelectNodes / SelectSingleNode / EvaluateXPath on same Dom.XmlDocument without XmlXPathDocument.Create
            if (symbols.StxDomXmlDocument is not null && xpathDocExt is not null)
            {
                var docQueryCounts = new Dictionary<ISymbol, List<IInvocationOperation>>(SymbolEqualityComparer.Default);
                foreach (IOperation op in block.DescendantsAndSelf())
                {
                    if (op is IInvocationOperation inv
                        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, xpathDocExt)
                        && inv.TargetMethod.Name is "SelectNodes" or "SelectSingleNode" or "EvaluateXPath"
                        && inv.Arguments.Length >= 1
                        && SymbolEqualityComparer.Default.Equals(inv.Arguments[0].Parameter?.Type, symbols.StxDomXmlDocument))
                    {
                        ISymbol? docSym = ExtractReferencedSymbol(inv.Arguments[0].Value);
                        if (docSym is not null)
                        {
                            if (!docQueryCounts.TryGetValue(docSym, out List<IInvocationOperation>? list))
                            {
                                list = [];
                                docQueryCounts[docSym] = list;
                            }

                            list.Add(inv);
                        }
                    }
                }

                foreach (KeyValuePair<ISymbol, List<IInvocationOperation>> kvp in docQueryCounts)
                {
                    if (kvp.Value.Count >= 2)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_uncachedXPathRule,
                            kvp.Value[1].Syntax.GetLocation(),
                            $"Repeated XPath queries against Dom.XmlDocument '{kvp.Key.Name}' rebuild the XPath adapter each time; wrap once with 'XmlXPathDocument.Create({kvp.Key.Name})'"));
                    }
                }
            }

            // CXML7015: Repeated SchematronSchema.Validate(string/bytes) on same input symbol in one block
            if (symbols.StxSchematronSchema is not null)
            {
                var schInputCalls = new Dictionary<ISymbol, List<IInvocationOperation>>(SymbolEqualityComparer.Default);
                foreach (IOperation op in block.DescendantsAndSelf())
                {
                    if (op is IInvocationOperation inv
                        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxSchematronSchema)
                        && string.Equals(inv.TargetMethod.Name, "Validate", StringComparison.Ordinal)
                        && inv.Arguments.Length >= 1
                        && !SymbolEqualityComparer.Default.Equals(inv.Arguments[0].Parameter?.Type, symbols.StxDomXmlDocument))
                    {
                        ISymbol? inputSym = ExtractReferencedSymbol(inv.Arguments[0].Value);
                        if (inputSym is not null)
                        {
                            if (!schInputCalls.TryGetValue(inputSym, out List<IInvocationOperation>? list))
                            {
                                list = [];
                                schInputCalls[inputSym] = list;
                            }

                            list.Add(inv);
                        }
                    }
                }

                foreach (KeyValuePair<ISymbol, List<IInvocationOperation>> kvp in schInputCalls)
                {
                    if (kvp.Value.Count >= 2)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_uncachedSchematronRule,
                            kvp.Value[1].Syntax.GetLocation(),
                            $"Repeated SchematronSchema.Validate calls on '{kvp.Key.Name}' re-parse the XML each time; parse once into 'Dom.XmlDocument' and pass it to Validate(doc)"));
                    }
                }
            }
        }
    }

    private static void CheckEscapingXPathViews(
        OperationBlockAnalysisContext context,
        IOperation block,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xpathDoc,
        INamedTypeSymbol? xpathNode,
        INamedTypeSymbol? xdmItem,
        INamedTypeSymbol? xdmSequence,
        INamedTypeSymbol? xpath2DocExt,
        INamedTypeSymbol? xpath2Expr)
    {
        INamedTypeSymbol domDocType = symbols.StxDomXmlDocument!;
        var usingDocs = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var borrowedXPathLocals = new Dictionary<ILocalSymbol, string>(SymbolEqualityComparer.Default);
        Dictionary<ILocalSymbol, string>? borrowedElementViewLocals = null;

        foreach (IOperation op in block.DescendantsAndSelf())
        {
            if (op is IUsingDeclarationOperation usingDecl)
            {
                foreach (IVariableDeclarationOperation decl in usingDecl.DeclarationGroup.Declarations)
                {
                    foreach (IVariableDeclaratorOperation d in decl.Declarators)
                    {
                        if (SymbolEqualityComparer.Default.Equals(d.Symbol.Type, domDocType))
                        {
                            usingDocs.Add(d.Symbol);
                        }
                    }
                }
            }
            else if (op is IUsingOperation { Resources: IVariableDeclarationGroupOperation resGroup })
            {
                foreach (IVariableDeclarationOperation decl in resGroup.Declarations)
                {
                    foreach (IVariableDeclaratorOperation d in decl.Declarators)
                    {
                        if (SymbolEqualityComparer.Default.Equals(d.Symbol.Type, domDocType))
                        {
                            usingDocs.Add(d.Symbol);
                        }
                    }
                }
            }
        }

        if (usingDocs.Count == 0)
        {
            return;
        }

        // Direct return of XmlXPathDocument.Create(usingDoc), usingDoc.SelectSingleNode(...), or node-bearing XdmItem/XdmSequence
        foreach (IOperation op in block.DescendantsAndSelf())
        {
            if (op is IVariableDeclaratorOperation decl && decl.Initializer?.Value is { } initVal)
            {
                if (IsXdmType(decl.Symbol.Type, xdmItem, xdmSequence))
                {
                    string? docName = TryFindBorrowedXdmSource(
                        initVal,
                        usingDocs,
                        borrowedXPathLocals,
                        borrowedElementViewLocals,
                        xdmItem,
                        xdmSequence,
                        xpath2DocExt,
                        xpath2Expr,
                        symbols.StxXmlElementView);
                    if (docName is not null)
                    {
                        borrowedXPathLocals[decl.Symbol] = docName;
                    }
                }
                else if (IsXPathBorrowedType(decl.Symbol.Type, xpathDoc, xpathNode)
                    && ReferencesAnyDoc(initVal, usingDocs, out string? docName))
                {
                    borrowedXPathLocals[decl.Symbol] = docName!;
                }
                else if (xpathNode is not null
                    && IsCollectionOfXPathNode(decl.Symbol.Type, xpathNode)
                    && ReferencesAnyDoc(initVal, usingDocs, out string? nodeSeqDocName))
                {
                    borrowedXPathLocals[decl.Symbol] = nodeSeqDocName!;
                }
                else if (symbols.StxXmlElementView is not null
                    && SymbolEqualityComparer.Default.Equals(decl.Symbol.Type, symbols.StxXmlElementView)
                    && ReferencesAnyDoc(initVal, usingDocs, out string? elemDocName))
                {
                    borrowedElementViewLocals ??= [with(SymbolEqualityComparer.Default)];
                    borrowedElementViewLocals[decl.Symbol] = elemDocName!;
                }
            }
            else if (op is IForEachLoopOperation feLoop
                && feLoop.LoopControlVariable is IVariableDeclaratorOperation loopVar
                && IsXdmType(loopVar.Symbol.Type, xdmItem, xdmSequence))
            {
                string? colDoc = TryFindBorrowedXdmSource(
                    feLoop.Collection,
                    usingDocs,
                    borrowedXPathLocals,
                    borrowedElementViewLocals,
                    xdmItem,
                    xdmSequence,
                    xpath2DocExt,
                    xpath2Expr,
                    symbols.StxXmlElementView);
                if (colDoc is not null)
                {
                    borrowedXPathLocals[loopVar.Symbol] = colDoc;
                }
            }
            else if (op is IReturnOperation { ReturnedValue: { } retVal })
            {
                if (IsXdmType(retVal.Type, xdmItem, xdmSequence))
                {
                    string? xdmDoc = TryFindBorrowedXdmSource(
                        retVal,
                        usingDocs,
                        borrowedXPathLocals,
                        borrowedElementViewLocals,
                        xdmItem,
                        xdmSequence,
                        xpath2DocExt,
                        xpath2Expr,
                        symbols.StxXmlElementView);
                    if (xdmDoc is not null)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_escapingXPathViewRule,
                            retVal.Syntax.GetLocation(),
                            FormatUnwrappedTypeName(retVal.Type!),
                            xdmDoc));
                    }
                }
                else if (IsXPathBorrowedType(retVal.Type, xpathDoc, xpathNode))
                {
                    if (UnwrapConversion(retVal) is ILocalReferenceOperation lRef
                        && borrowedXPathLocals.TryGetValue(lRef.Local, out string? borrowedFrom))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_escapingXPathViewRule,
                            retVal.Syntax.GetLocation(),
                            FormatUnwrappedTypeName(lRef.Local.Type),
                            borrowedFrom));
                    }
                    else if (ReferencesAnyDoc(retVal, usingDocs, out string? directDocName))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_escapingXPathViewRule,
                            retVal.Syntax.GetLocation(),
                            FormatUnwrappedTypeName(retVal.Type!),
                            directDocName!));
                    }
                }
            }
        }
    }

    private static bool IsCollectionOfXPathNode(ITypeSymbol? type, INamedTypeSymbol xpathNode)
    {
        if (type is IArrayTypeSymbol arr)
        {
            return SymbolEqualityComparer.Default.Equals(arr.ElementType, xpathNode);
        }

        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } named)
        {
            return SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], xpathNode);
        }

        return false;
    }

    private static bool IsXdmType(ITypeSymbol? type, INamedTypeSymbol? xdmItem, INamedTypeSymbol? xdmSequence)
    {
        if (type is null)
        {
            return false;
        }

        ITypeSymbol unwrapped = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable
            ? nullable.TypeArguments[0]
            : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        return (xdmItem is not null && SymbolEqualityComparer.Default.Equals(unwrapped, xdmItem))
            || (xdmSequence is not null && SymbolEqualityComparer.Default.Equals(unwrapped, xdmSequence));
    }

    private static string? TryFindBorrowedXdmSource(
        IOperation op,
        HashSet<ILocalSymbol> usingDocs,
        Dictionary<ILocalSymbol, string> borrowedXPathLocals,
        Dictionary<ILocalSymbol, string>? borrowedElementViewLocals,
        INamedTypeSymbol? xdmItem,
        INamedTypeSymbol? xdmSequence,
        INamedTypeSymbol? xpath2DocExt,
        INamedTypeSymbol? xpath2Expr,
        INamedTypeSymbol? xmlElementView)
    {
        op = UnwrapConversion(op);
        switch (op)
        {
            case ILocalReferenceOperation localRef:
                return borrowedXPathLocals.TryGetValue(localRef.Local, out string? docName) ? docName : null;

            case IInvocationOperation inv:
            {
                INamedTypeSymbol? owner = inv.TargetMethod.ContainingType;
                string name = inv.TargetMethod.Name;

                // Atomize() converts every node item into an owned xs:untypedAtomic string value.
                if (string.Equals(name, "Atomize", StringComparison.Ordinal)
                    && ((xdmItem is not null && SymbolEqualityComparer.Default.Equals(owner, xdmItem))
                        || (xdmSequence is not null && SymbolEqualityComparer.Default.Equals(owner, xdmSequence))))
                {
                    return null;
                }

                // XdmItem.FromNode borrows the node; all other XdmItem.From* factories copy owned atomic values.
                if (xdmItem is not null && SymbolEqualityComparer.Default.Equals(owner, xdmItem))
                {
                    if (string.Equals(name, "FromNode", StringComparison.Ordinal) && inv.Arguments.Length >= 1)
                    {
                        return TryFindNodeSourceDoc(inv.Arguments[0].Value, usingDocs, borrowedXPathLocals, borrowedElementViewLocals);
                    }

                    if (name.StartsWith("From", StringComparison.Ordinal))
                    {
                        return null;
                    }
                }

                if (xdmSequence is not null && SymbolEqualityComparer.Default.Equals(owner, xdmSequence))
                {
                    if (string.Equals(name, "FromNodes", StringComparison.Ordinal) && inv.Arguments.Length >= 1)
                    {
                        return TryFindNodeSourceDoc(inv.Arguments[0].Value, usingDocs, borrowedXPathLocals, borrowedElementViewLocals);
                    }

                    if (name is "Singleton" or "Create" && inv.Arguments.Length >= 1)
                    {
                        return TryFindBorrowedXdmSource(
                            inv.Arguments[0].Value,
                            usingDocs,
                            borrowedXPathLocals,
                            borrowedElementViewLocals,
                            xdmItem,
                            xdmSequence,
                            xpath2DocExt,
                            xpath2Expr,
                            xmlElementView);
                    }
                }

                if (xpath2DocExt is not null
                    && SymbolEqualityComparer.Default.Equals(owner, xpath2DocExt)
                    && string.Equals(name, "EvaluateXPath2", StringComparison.Ordinal)
                    && inv.Arguments.Length >= 2)
                {
                    if (inv.Arguments[1].Value.ConstantValue is { HasValue: true, Value: string literalExpr }
                        && IsTopLevelScalarFunction(literalExpr.Trim(), out _))
                    {
                        return null;
                    }

                    return TryFindNodeSourceDoc(inv.Arguments[0].Value, usingDocs, borrowedXPathLocals, borrowedElementViewLocals);
                }

                if (xpath2Expr is not null
                    && SymbolEqualityComparer.Default.Equals(owner, xpath2Expr)
                    && string.Equals(name, "Evaluate", StringComparison.Ordinal)
                    && inv.Arguments.Length >= 1)
                {
                    return TryFindNodeSourceDoc(inv.Arguments[0].Value, usingDocs, borrowedXPathLocals, borrowedElementViewLocals);
                }

                return null;
            }

            case IPropertyReferenceOperation propRef:
                // XdmSequence.Empty is an owned empty sequence.
                if (xdmSequence is not null
                    && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, xdmSequence)
                    && string.Equals(propRef.Property.Name, "Empty", StringComparison.Ordinal))
                {
                    return null;
                }

                if (propRef.Property.IsIndexer && propRef.Instance is not null)
                {
                    return TryFindBorrowedXdmSource(
                        propRef.Instance,
                        usingDocs,
                        borrowedXPathLocals,
                        borrowedElementViewLocals,
                        xdmItem,
                        xdmSequence,
                        xpath2DocExt,
                        xpath2Expr,
                        xmlElementView);
                }

                return null;

            case IArrayCreationOperation arrayCreation when arrayCreation.Initializer is not null:
                foreach (IOperation elem in arrayCreation.Initializer.ElementValues)
                {
                    string? found = TryFindBorrowedXdmSource(
                        elem, usingDocs, borrowedXPathLocals, borrowedElementViewLocals, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr, xmlElementView);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                return null;

            case ICollectionExpressionOperation collExpr:
                foreach (IOperation elem in collExpr.Elements)
                {
                    string? found = TryFindBorrowedXdmSource(
                        elem, usingDocs, borrowedXPathLocals, borrowedElementViewLocals, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr, xmlElementView);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                return null;

            case IConditionalOperation cond:
                return TryFindBorrowedXdmSource(cond.WhenTrue, usingDocs, borrowedXPathLocals, borrowedElementViewLocals, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr, xmlElementView)
                    ?? (cond.WhenFalse is not null
                        ? TryFindBorrowedXdmSource(cond.WhenFalse, usingDocs, borrowedXPathLocals, borrowedElementViewLocals, xdmItem, xdmSequence, xpath2DocExt, xpath2Expr, xmlElementView)
                        : null);

            default:
                return null;
        }
    }

    private static string? TryFindNodeSourceDoc(
        IOperation op,
        HashSet<ILocalSymbol> usingDocs,
        Dictionary<ILocalSymbol, string> borrowedXPathLocals,
        Dictionary<ILocalSymbol, string>? borrowedElementViewLocals)
    {
        foreach (IOperation child in op.DescendantsAndSelf())
        {
            if (child is ILocalReferenceOperation localRef)
            {
                if (usingDocs.Contains(localRef.Local))
                {
                    return localRef.Local.Name;
                }

                if (borrowedXPathLocals.TryGetValue(localRef.Local, out string? xDoc))
                {
                    return xDoc;
                }

                if (borrowedElementViewLocals is not null && borrowedElementViewLocals.TryGetValue(localRef.Local, out string? eDoc))
                {
                    return eDoc;
                }
            }
        }

        return null;
    }

    private static string? ClassifyUnsafeMatchTimeout(
        IOperation op,
        INamedTypeSymbol? timeoutType,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType)
    {
        op = UnwrapConversion(op);
        if (op.ConstantValue is { HasValue: true, Value: null })
        {
            return null;
        }

        if (op is IFieldReferenceOperation fieldRef)
        {
            if (timeoutType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, timeoutType)
                && string.Equals(fieldRef.Field.Name, "InfiniteTimeSpan", StringComparison.Ordinal))
            {
                return "Avoid 'Timeout.InfiniteTimeSpan' in XmlSchemaRegex.Compile; use a bounded positive matchTimeout or null for the 250 ms default";
            }

            if (regexType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, regexType)
                && string.Equals(fieldRef.Field.Name, "InfiniteMatchTimeout", StringComparison.Ordinal))
            {
                return "Avoid 'Regex.InfiniteMatchTimeout' in XmlSchemaRegex.Compile; use a bounded positive matchTimeout or null for the 250 ms default";
            }

            if (timeSpanType is not null
                && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, timeSpanType)
                && string.Equals(fieldRef.Field.Name, "Zero", StringComparison.Ordinal))
            {
                return "XmlSchemaRegex.Compile matchTimeout must be greater than TimeSpan.Zero";
            }
        }

        if (TryGetConstantTimeSpanTicks(op, timeSpanType, out long ticks) && ticks <= 0)
        {
            return "XmlSchemaRegex.Compile matchTimeout must be greater than TimeSpan.Zero";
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

    private static bool IsXPathBorrowedType(ITypeSymbol? type, INamedTypeSymbol? xpathDoc, INamedTypeSymbol? xpathNode)
    {
        if (type is null)
        {
            return false;
        }

        ITypeSymbol unwrapped = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable
            ? nullable.TypeArguments[0]
            : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        return (xpathDoc is not null && SymbolEqualityComparer.Default.Equals(unwrapped, xpathDoc))
            || (xpathNode is not null && SymbolEqualityComparer.Default.Equals(unwrapped, xpathNode));
    }

    private static bool ReferencesAnyDoc(IOperation op, HashSet<ILocalSymbol> usingDocs, out string? docName)
    {
        foreach (IOperation child in op.DescendantsAndSelf())
        {
            if (child is ILocalReferenceOperation localRef && usingDocs.Contains(localRef.Local))
            {
                docName = localRef.Local.Name;
                return true;
            }
        }

        docName = null;
        return false;
    }

    private static void ValidateConstantXPathExpression(
        OperationAnalysisContext context,
        string expr,
        bool hasNamespacesArgument,
        Location location,
        bool isAsNodeSet)
    {
        string trimmed = expr.Trim();
        if (trimmed.Length == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidXPathExprOrPrefixRule,
                location,
                "XPath expression cannot be empty or whitespace"));
            return;
        }

        // Check balanced quotes, parentheses, and brackets
        if (!HasBalancedXPathDelimiters(trimmed, out string? balanceError))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidXPathExprOrPrefixRule,
                location,
                balanceError));
            return;
        }

        // Check scalar top-level function passed to SelectNodes / SelectSingleNode
        if (isAsNodeSet && IsTopLevelScalarFunction(trimmed, out string? fnName))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidXPathExprOrPrefixRule,
                location,
                $"XPath expression '{fnName}(...)' returns a scalar value, not a node-set"));
            return;
        }

        // Check undeclared namespace prefix when no XmlNamespaceContext was provided
        if (!hasNamespacesArgument && TryFindPrefixReference(trimmed, out string? prefix))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidXPathExprOrPrefixRule,
                location,
                $"XPath expression uses namespace prefix '{prefix}:' without supplying an XmlNamespaceContext"));
        }
    }

    private static bool HasBalancedXPathDelimiters(string expr, out string? error)
    {
        int parens = 0;
        int brackets = 0;
        char inQuote = '\0';

        for (int i = 0; i < expr.Length; i++)
        {
            char c = expr[i];
            if (inQuote != '\0')
            {
                if (c == inQuote)
                {
                    inQuote = '\0';
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                inQuote = c;
            }
            else if (c == '(')
            {
                parens++;
            }
            else if (c == ')')
            {
                parens--;
                if (parens < 0)
                {
                    error = "Unmatched ')' in XPath expression";
                    return false;
                }
            }
            else if (c == '[')
            {
                brackets++;
            }
            else if (c == ']')
            {
                brackets--;
                if (brackets < 0)
                {
                    error = "Unmatched ']' in XPath expression";
                    return false;
                }
            }
        }

        if (inQuote != '\0')
        {
            error = "Unterminated string literal in XPath expression";
            return false;
        }

        if (parens != 0)
        {
            error = "Unclosed '(' in XPath expression";
            return false;
        }

        if (brackets != 0)
        {
            error = "Unclosed '[' in XPath expression";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsTopLevelScalarFunction(string expr, out string? functionName)
    {
        int openParen = expr.IndexOf('(');
        if (openParen > 0 && expr[expr.Length - 1] == ')')
        {
            string candidate = expr.Substring(0, openParen).Trim();
            if (s_scalarXPathFunctions.Contains(candidate))
            {
                // Verify the closing ')' at the end matches the opening '(' at openParen
                int depth = 0;
                char quote = '\0';
                for (int i = openParen; i < expr.Length; i++)
                {
                    char c = expr[i];
                    if (quote != '\0')
                    {
                        if (c == quote)
                        {
                            quote = '\0';
                        }

                        continue;
                    }

                    if (c is '\'' or '"')
                    {
                        quote = c;
                    }
                    else if (c == '(')
                    {
                        depth++;
                    }
                    else if (c == ')')
                    {
                        depth--;
                        if (depth == 0 && i < expr.Length - 1)
                        {
                            functionName = null;
                            return false;
                        }
                    }
                }

                functionName = candidate;
                return true;
            }
        }

        functionName = null;
        return false;
    }

    private static bool TryFindPrefixReference(string expr, out string? prefix)
    {
        char quote = '\0';
        for (int i = 0; i < expr.Length; i++)
        {
            char c = expr[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }

            if (c == ':')
            {
                // Skip axis specifier `::`
                if (i + 1 < expr.Length && expr[i + 1] == ':')
                {
                    i++;
                    continue;
                }

                if (i > 0 && expr[i - 1] == ':')
                {
                    continue;
                }

                int start = i - 1;
                while (start >= 0 && (char.IsLetterOrDigit(expr[start]) || expr[start] is '_' or '-' or '.'))
                {
                    start--;
                }

                start++;
                if (start < i)
                {
                    string candidate = expr.Substring(start, i - start);
                    if (!string.Equals(candidate, "xml", StringComparison.Ordinal) && !s_xpathAxes.Contains(candidate))
                    {
                        prefix = candidate;
                        return true;
                    }
                }
            }
        }

        prefix = null;
        return false;
    }

    private static void ValidatePositiveNumericInitializers(
        OperationAnalysisContext context,
        IObjectOrCollectionInitializerOperation initializer,
        DiagnosticDescriptor rule,
        string optionsTypeName)
    {
        foreach (IOperation init in initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                && propRef.Property.Name.StartsWith("Max", StringComparison.Ordinal))
            {
                if (TryGetConstantLong(assign.Value, out long val) && val <= 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        rule,
                        assign.Syntax.GetLocation(),
                        $"{optionsTypeName}.{propRef.Property.Name} must be greater than 0"));
                }
            }
        }
    }

    private static bool IsSafeVarLocalForSimpleReplacement(IOperation initOp)
    {
        if (initOp.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax { Type.IsVar: true }
                }
            })
        {
            return false;
        }

        if (initOp.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = initOp;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is ILocalReferenceOperation localRef && SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                if (localRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discardAssign
                    && ReferenceEquals(discardAssign.Value, localRef))
                {
                    continue;
                }

                return false;
            }
        }

        return true;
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

            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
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
                or IAnonymousFunctionOperation)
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
                if (ContainsMethodTypeParameter(fRef.Field.ContainingType)
                    || (isMultiPartPartial
                        && fRef.Field.IsStatic
                        && !fRef.Field.IsConst
                        && SymbolEqualityComparer.Default.Equals(fRef.Field.ContainingType, enclosingType)))
                {
                    return false;
                }
            }

            if (child is IPropertyReferenceOperation pRef)
            {
                if (ContainsMethodTypeParameter(pRef.Property.ContainingType)
                    || (isMultiPartPartial
                        && pRef.Property.IsStatic
                        && SymbolEqualityComparer.Default.Equals(pRef.Property.ContainingType, enclosingType)))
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

    private static bool IsNullableOrDiscardedConsumer(IInvocationOperation invocation)
    {
        if (invocation.Parent is IExpressionStatementOperation)
        {
            return true;
        }

        if (invocation.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation })
        {
            return true;
        }

        if (invocation.Parent is IConversionOperation conv
            && conv.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            return true;
        }

        return false;
    }

    private static bool IsCancellationTokenAssignedOnLocal(IObjectCreationOperation creation)
    {
        if (creation.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation decl })
        {
            return false;
        }

        IOperation root = creation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef }
                && string.Equals(propRef.Property.Name, "CancellationToken", StringComparison.Ordinal)
                && propRef.Instance is ILocalReferenceOperation lr
                && SymbolEqualityComparer.Default.Equals(lr.Local, decl.Symbol))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatUnwrappedTypeName(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable)
        {
            return nullable.TypeArguments[0].Name;
        }

        return type.Name;
    }

    private static IParameterSymbol? FindEnclosingCancellationTokenParameter(
        OperationAnalysisContext context,
        SyntaxNode syntax,
        INamedTypeSymbol cancellationTokenType)
    {
        var shadowedNames = new HashSet<string>(StringComparer.Ordinal);
        for (SyntaxNode? current = syntax.Parent; current is not null; current = current.Parent)
        {
            if (current is LocalFunctionStatementSyntax localFn)
            {
                if (context.Operation.SemanticModel?.GetDeclaredSymbol(localFn, context.CancellationToken) is IMethodSymbol localSym)
                {
                    foreach (IParameterSymbol p in localSym.Parameters)
                    {
                        if (SymbolEqualityComparer.Default.Equals(p.Type, cancellationTokenType) && !shadowedNames.Contains(p.Name))
                        {
                            return p;
                        }

                        shadowedNames.Add(p.Name);
                    }
                }

                if (localFn.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    return null;
                }
            }
            else if (current is AnonymousFunctionExpressionSyntax anonFn)
            {
                if (context.Operation.SemanticModel?.GetSymbolInfo(anonFn, context.CancellationToken).Symbol is IMethodSymbol anonSym)
                {
                    foreach (IParameterSymbol p in anonSym.Parameters)
                    {
                        if (SymbolEqualityComparer.Default.Equals(p.Type, cancellationTokenType) && !shadowedNames.Contains(p.Name))
                        {
                            return p;
                        }

                        shadowedNames.Add(p.Name);
                    }
                }

                if (anonFn.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    return null;
                }
            }
            else if (current is BaseMethodDeclarationSyntax)
            {
                if (context.ContainingSymbol is IMethodSymbol methodSym)
                {
                    foreach (IParameterSymbol p in methodSym.Parameters)
                    {
                        if (SymbolEqualityComparer.Default.Equals(p.Type, cancellationTokenType) && !shadowedNames.Contains(p.Name))
                        {
                            return p;
                        }
                    }
                }

                break;
            }
        }

        return null;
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

    private static ISymbol? ExtractReferencedSymbol(IOperation op)
    {
        op = UnwrapConversion(op);
        return op switch
        {
            ILocalReferenceOperation l => l.Local,
            IParameterReferenceOperation p => p.Parameter,
            _ => null,
        };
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
}
