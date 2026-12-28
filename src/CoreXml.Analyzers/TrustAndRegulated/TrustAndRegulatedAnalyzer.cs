using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.TrustAndRegulated;

/// <summary>
/// Analyzes trust, verification-ordering, replay-cache, compliance, and migration patterns
/// for <c>CoreXml.Cryptography.XAdES</c>, <c>CoreXml.Packaging.Asic</c>,
/// <c>CoreXml.Saml2</c>, <c>CoreXml.As4</c>, and <c>CoreXml.Iso20022</c>
/// (<c>CXML8100</c>–<c>CXML8105</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TrustAndRegulatedAnalyzer : DiagnosticAnalyzer
{
    private const double MaxReasonableCompressionRatio = 1000.0;

    private static readonly string[] s_testAssemblyPrefixes =
    [
        "xunit.",
        "nunit.",
        "Microsoft.VisualStudio.TestPlatform.TestFramework.",
        "MSTest.",
    ];

    private static readonly string[] s_testAssemblyExactNames =
    [
        "xunit",
        "nunit.framework",
        "Microsoft.VisualStudio.TestPlatform.TestFramework",
        "Microsoft.VisualStudio.QualityTools.UnitTestFramework",
        "Microsoft.Testing.Platform",
        "MSTest.TestFramework",
        "TUnit",
        "TUnit.Core",
        "TUnit.Assertions",
    ];

    private static readonly string[] s_testAttributeMetadataNames =
    [
        "Xunit.FactAttribute",
        "Xunit.TheoryAttribute",
        "NUnit.Framework.TestAttribute",
        "Microsoft.VisualStudio.TestTools.UnitTesting.TestMethodAttribute",
        "TUnit.Core.TestAttribute",
    ];

    private static readonly string[] s_samlOrXadesMarkers =
    [
        "urn:oasis:names:tc:SAML:2.0",
        "Microsoft.IdentityModel.Tokens.Saml2",
        "CoreXml.Saml2",
        "CoreXml.Cryptography.XAdES",
        "http://uri.etsi.org/01903",
        "EntityDescriptor",
        "EntitiesDescriptor",
        "AuthnRequest",
        "SAMLResponse",
        "SAMLRequest",
        "QualifyingProperties",
        "SignedProperties",
    ];

    private static readonly ImmutableHashSet<string> s_isoEnvelopeRequiredBoolProperties = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "RequireMsgDefIdrMatch",
        "ValidateCharacterSet",
        "ValidateDecimals",
        "ValidateDateTimeTimezone",
        "ValidateCodeLists");

    private static readonly ImmutableHashSet<string> s_as4PModeRequiredBoolProperties = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "RequireSignature",
        "RequireTimestamp",
        "RequireEncryption");

    private static readonly ImmutableHashSet<string> s_lauVerifyMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "VerifyExactMac",
        "VerifyExactMacBase64",
        "VerifyCanonicalMac",
        "VerifyCanonicalMacBase64");

    private static readonly ImmutableHashSet<string> s_saml2AudienceOptionalMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "VerifyEntityDescriptor",
        "VerifyEntitiesDescriptor",
        "DecodeAndVerifyAuthnRequest",
        "DecodeAndVerifyLogoutRequest",
        "DecodeAndVerifyLogoutResponse",
        "VerifyAuthnRequest",
        "VerifyLogoutRequest",
        "VerifyLogoutResponse");

    private static readonly DiagnosticDescriptor s_syntheticTimestampRule = new(
        DiagnosticIds.SyntheticTimestampTokenOutsideTests,
        "Do not call XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects",
        "Do not call 'XadesTimestampCodec.CreateSyntheticTimestampToken' outside test projects because it mints self-signed synthetic TSA tokens (OID 1.3.6.1.4.1.55555.1.1)",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.SyntheticTimestampTokenOutsideTests));

    private static readonly DiagnosticDescriptor s_xadesOrAsicRule = new(
        DiagnosticIds.IncompleteXadesOrAsicConfigurationOrOrder,
        "Incomplete XAdES/ASiC configuration, verification order, or ignored IsValid",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.IncompleteXadesOrAsicConfigurationOrOrder));

    private static readonly DiagnosticDescriptor s_weakenedSaml2Rule = new(
        DiagnosticIds.WeakenedSaml2Verification,
        "Weakened SAML 2.0 verification or unverified metadata parsing",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.WeakenedSaml2Verification));

    private static readonly DiagnosticDescriptor s_weakenedAs4Rule = new(
        DiagnosticIds.WeakenedAs4Security,
        "Weakened AS4 / ebMS 3.0 replay cache, P-Mode, or GZip decompression limits",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.WeakenedAs4Security));

    private static readonly DiagnosticDescriptor s_iso20022BypassRule = new(
        DiagnosticIds.Iso20022VerificationOrComplianceBypass,
        "Ignored ISO 20022 LAU/validation result or disabled envelope compliance check",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.Iso20022VerificationOrComplianceBypass));

    private static readonly DiagnosticDescriptor s_migrateSaml2OrXadesRule = new(
        DiagnosticIds.MigrateManualSaml2OrXadesSignedXml,
        "Migrate manual SignedXml or Microsoft.IdentityModel.Tokens.Saml2 code to CoreXml.Saml2 or XAdES",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateManualSaml2OrXadesSignedXml));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_syntheticTimestampRule,
        s_xadesOrAsicRule,
        s_weakenedSaml2Rule,
        s_weakenedAs4Rule,
        s_iso20022BypassRule,
        s_migrateSaml2OrXadesRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            Compilation compilation = startContext.Compilation;

            // XAdES symbols
            INamedTypeSymbol? xadesTimestampCodec = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesTimestampCodec");
            INamedTypeSymbol? xadesSigningOpts = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesSigningOptions");
            INamedTypeSymbol? xadesVerifyOpts = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesVerificationOptions");
            INamedTypeSymbol? xadesVerifyResult = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesVerificationResult");
            INamedTypeSymbol? xadesVerifier = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesVerifier");

            // ASiC symbols
            INamedTypeSymbol? asicSigningOpts = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicSigningOptions");
            INamedTypeSymbol? asicVerifyOpts = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicVerificationOptions");
            INamedTypeSymbol? asicLimits = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicLimits");
            INamedTypeSymbol? asicContainerReader = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicContainerReader");

            // SAML 2.0 symbols
            INamedTypeSymbol? saml2VerifyOpts = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2VerificationOptions");
            INamedTypeSymbol? saml2RedirectBinding = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2HttpRedirectBinding");
            INamedTypeSymbol? saml2MetadataReader = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2MetadataReader");
            INamedTypeSymbol? saml2MetadataVerifier = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2MetadataVerifier");
            INamedTypeSymbol? saml2TrustedEntity = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2TrustedEntity");
            INamedTypeSymbol? saml2PostBinding = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2HttpPostBinding");
            INamedTypeSymbol? saml2ProtocolVerifier = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2ProtocolVerifier");
            INamedTypeSymbol? xmlReplayCache = compilation.GetTypeByMetadataName("CoreXml.Cryptography.BoundedXmlReplayCache");

            // AS4 symbols
            INamedTypeSymbol? as4ValidationOpts = compilation.GetTypeByMetadataName("CoreXml.As4.As4ValidationOptions");
            INamedTypeSymbol? as4ReplayCache = compilation.GetTypeByMetadataName("CoreXml.As4.BoundedAs4ReplayCache");
            INamedTypeSymbol? as4PMode = compilation.GetTypeByMetadataName("CoreXml.As4.As4PMode");
            INamedTypeSymbol? as4Limits = compilation.GetTypeByMetadataName("CoreXml.As4.As4Limits");
            INamedTypeSymbol? as4GzipCodec = compilation.GetTypeByMetadataName("CoreXml.As4.As4GzipCodec");

            // ISO 20022 symbols
            INamedTypeSymbol? isoLau = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022LauAuthenticator");
            INamedTypeSymbol? isoEnvelopeOpts = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022EnvelopeValidationOptions");
            INamedTypeSymbol? isoEnvelopeResult = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022EnvelopeValidationResult");
            INamedTypeSymbol? isoDecimalResult = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022DecimalValidationResult");
            INamedTypeSymbol? isoCharsetResult = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022CharsetValidationResult");

            // Migration symbols (CXML8105)
            INamedTypeSymbol? bclSignedXml = compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.SignedXml");
            INamedTypeSymbol? idmSaml2Handler = compilation.GetTypeByMetadataName("Microsoft.IdentityModel.Tokens.Saml2.Saml2SecurityTokenHandler");
            INamedTypeSymbol? idmSaml2Serializer = compilation.GetTypeByMetadataName("Microsoft.IdentityModel.Tokens.Saml2.Saml2Serializer");
            INamedTypeSymbol? idmSaml2Assertion = compilation.GetTypeByMetadataName("Microsoft.IdentityModel.Tokens.Saml2.Saml2Assertion");
            INamedTypeSymbol? idmSaml2Token = compilation.GetTypeByMetadataName("Microsoft.IdentityModel.Tokens.Saml2.Saml2SecurityToken");

            bool hasXades = xadesTimestampCodec is not null || xadesSigningOpts is not null || xadesVerifyOpts is not null || xadesVerifyResult is not null || xadesVerifier is not null;
            bool hasAsic = asicSigningOpts is not null || asicVerifyOpts is not null || asicLimits is not null || asicContainerReader is not null;
            bool hasSaml2 = saml2VerifyOpts is not null || saml2RedirectBinding is not null || saml2MetadataReader is not null || saml2MetadataVerifier is not null || saml2TrustedEntity is not null;
            bool hasAs4 = as4ValidationOpts is not null || as4PMode is not null || as4Limits is not null || as4GzipCodec is not null;
            bool hasIso = isoLau is not null || isoEnvelopeOpts is not null || isoEnvelopeResult is not null || isoDecimalResult is not null || isoCharsetResult is not null;
            bool hasIdmSaml2 = idmSaml2Handler is not null || idmSaml2Serializer is not null || idmSaml2Assertion is not null || idmSaml2Token is not null;
            bool hasMigration = hasIdmSaml2 || bclSignedXml is not null;

            if (!hasXades && !hasAsic && !hasSaml2 && !hasAs4 && !hasIso && !hasMigration)
            {
                return;
            }

            // CXML8100: zero overhead & zero false positives in test projects.
            bool checkSyntheticTsa = xadesTimestampCodec is not null
                && !IsTestProject(compilation, startContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions);

            // ObjectCreation covers options/limits/P-Mode checks and CXML8105 migration types.
            bool needObjectCreation =
                xadesSigningOpts is not null
                || xadesVerifyOpts is not null
                || asicSigningOpts is not null
                || asicVerifyOpts is not null
                || asicLimits is not null
                || saml2VerifyOpts is not null
                || as4ValidationOpts is not null
                || as4PMode is not null
                || as4Limits is not null
                || isoEnvelopeOpts is not null
                || hasMigration;

            if (needObjectCreation)
            {
                var treeMarkerCache = bclSignedXml is not null
                    ? new ConcurrentDictionary<SyntaxTree, bool>()
                    : null;

                startContext.RegisterOperationAction(
                    ctx => AnalyzeObjectCreation(
                        ctx,
                        xadesSigningOpts,
                        xadesVerifyOpts,
                        asicSigningOpts,
                        asicVerifyOpts,
                        asicLimits,
                        saml2VerifyOpts,
                        saml2MetadataVerifier,
                        saml2PostBinding,
                        saml2ProtocolVerifier,
                        xmlReplayCache,
                        as4ValidationOpts,
                        as4ReplayCache,
                        as4PMode,
                        as4Limits,
                        isoEnvelopeOpts,
                        bclSignedXml,
                        idmSaml2Handler,
                        idmSaml2Serializer,
                        idmSaml2Assertion,
                        idmSaml2Token,
                        treeMarkerCache),
                    OperationKind.ObjectCreation);
            }

            // Record `with` expressions for AsicLimits / As4Limits (using SyntaxNodeAction for Roslyn compatibility).
            if (asicLimits is not null || as4Limits is not null)
            {
                startContext.RegisterSyntaxNodeAction(
                    ctx => AnalyzeWithExpression(ctx, asicLimits, as4Limits),
                    SyntaxKind.WithExpression);
            }

            // Invocations: CXML8100, CXML8102, CXML8103.
            bool needInvocation =
                checkSyntheticTsa
                || saml2RedirectBinding is not null
                || saml2MetadataReader is not null
                || saml2TrustedEntity is not null
                || as4GzipCodec is not null;

            if (needInvocation)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeInvocation(
                        ctx,
                        checkSyntheticTsa ? xadesTimestampCodec : null,
                        saml2RedirectBinding,
                        saml2MetadataReader,
                        saml2MetadataVerifier,
                        saml2TrustedEntity,
                        as4GzipCodec),
                    OperationKind.Invocation);
            }

            // OperationBlock: ASiC Verify() ordering (CXML8101), ignored XadesVerificationResult.IsValid (CXML8101),
            // ignored ISO 20022 LAU bool and validation result IsValid (CXML8104).
            bool needBlock =
                asicContainerReader is not null
                || xadesVerifyResult is not null
                || isoLau is not null
                || isoEnvelopeResult is not null
                || isoDecimalResult is not null
                || isoCharsetResult is not null;

            if (needBlock)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeOperationBlocks(
                        ctx,
                        asicContainerReader,
                        xadesVerifyResult,
                        isoLau,
                        isoEnvelopeResult,
                        isoDecimalResult,
                        isoCharsetResult));
            }
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? xadesSigningOpts,
        INamedTypeSymbol? xadesVerifyOpts,
        INamedTypeSymbol? asicSigningOpts,
        INamedTypeSymbol? asicVerifyOpts,
        INamedTypeSymbol? asicLimits,
        INamedTypeSymbol? saml2VerifyOpts,
        INamedTypeSymbol? saml2MetadataVerifier,
        INamedTypeSymbol? saml2PostBinding,
        INamedTypeSymbol? saml2ProtocolVerifier,
        INamedTypeSymbol? xmlReplayCache,
        INamedTypeSymbol? as4ValidationOpts,
        INamedTypeSymbol? as4ReplayCache,
        INamedTypeSymbol? as4PMode,
        INamedTypeSymbol? as4Limits,
        INamedTypeSymbol? isoEnvelopeOpts,
        INamedTypeSymbol? bclSignedXml,
        INamedTypeSymbol? idmSaml2Handler,
        INamedTypeSymbol? idmSaml2Serializer,
        INamedTypeSymbol? idmSaml2Assertion,
        INamedTypeSymbol? idmSaml2Token,
        ConcurrentDictionary<SyntaxTree, bool>? treeMarkerCache)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is not INamedTypeSymbol createdType)
        {
            return;
        }

        // CXML8105: Microsoft.IdentityModel.Tokens.Saml2 types
        if (MatchesAny(createdType, idmSaml2Handler, idmSaml2Serializer, idmSaml2Assertion, idmSaml2Token))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateSaml2OrXadesRule,
                creation.Syntax.GetLocation(),
                $"Consider migrating '{createdType.Name}' to AOT-safe 'CoreXml.Saml2' WebSSO and metadata APIs"));
            return;
        }

        // CXML8105: manual SignedXml in SAML 2.0 WebSSO, metadata, or XAdES contexts
        if (bclSignedXml is not null
            && SymbolEqualityComparer.Default.Equals(createdType, bclSignedXml)
            && treeMarkerCache is not null
            && TreeContainsSamlOrXadesMarkers(creation.Syntax.SyntaxTree, treeMarkerCache, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateSaml2OrXadesRule,
                creation.Syntax.GetLocation(),
                "Consider migrating manual 'SignedXml' SAML 2.0 WebSSO, metadata, or XAdES code to 'CoreXml.Saml2' or 'CoreXml.Cryptography.XAdES'"));
            return;
        }

        Dictionary<string, ISimpleAssignmentOperation>? assignments = CollectPropertyAssignments(creation.Initializer);

        // CXML8101: XadesSigningOptions / AsicSigningOptions
        if (xadesSigningOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, xadesSigningOpts))
        {
            CheckXadesOrAsicSigningOptions(context, creation, assignments, levelPropertyName: "Level", "XadesSigningOptions");
            return;
        }

        if (asicSigningOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, asicSigningOpts))
        {
            CheckXadesOrAsicSigningOptions(context, creation, assignments, levelPropertyName: "XadesLevel", "AsicSigningOptions");
            return;
        }

        // CXML8101: XadesVerificationOptions / AsicVerificationOptions
        if (xadesVerifyOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, xadesVerifyOpts))
        {
            CheckXadesOrAsicVerificationOptions(context, creation, assignments, "XadesVerificationOptions");
            return;
        }

        if (asicVerifyOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, asicVerifyOpts))
        {
            CheckXadesOrAsicVerificationOptions(context, creation, assignments, "AsicVerificationOptions");
            return;
        }

        // CXML8101: AsicLimits.AllowNestedArchives = true
        if (asicLimits is not null && SymbolEqualityComparer.Default.Equals(createdType, asicLimits))
        {
            CheckAsicLimitsAssignments(context, assignments);
            return;
        }

        // CXML8102: Saml2VerificationOptions
        if (saml2VerifyOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, saml2VerifyOpts))
        {
            CheckSaml2VerificationOptions(context, creation, createdType, assignments, saml2MetadataVerifier, saml2PostBinding, saml2ProtocolVerifier, xmlReplayCache);
            return;
        }

        // CXML8103: As4ValidationOptions
        if (as4ValidationOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, as4ValidationOpts))
        {
            CheckAs4ValidationOptions(context, creation, assignments, as4ReplayCache);
            return;
        }

        // CXML8103: As4PMode
        if (as4PMode is not null && SymbolEqualityComparer.Default.Equals(createdType, as4PMode))
        {
            CheckAs4PMode(context, assignments);
            return;
        }

        // CXML8103: As4Limits
        if (as4Limits is not null && SymbolEqualityComparer.Default.Equals(createdType, as4Limits))
        {
            CheckAs4LimitsAssignments(context, assignments);
            return;
        }

        // CXML8104: Iso20022EnvelopeValidationOptions
        if (isoEnvelopeOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, isoEnvelopeOpts))
        {
            CheckIso20022EnvelopeOptions(context, assignments);
        }
    }

    private static void AnalyzeWithExpression(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol? asicLimits,
        INamedTypeSymbol? as4Limits)
    {
        var withSyntax = (WithExpressionSyntax)context.Node;
        if (context.SemanticModel.GetTypeInfo(withSyntax, context.CancellationToken).Type is not INamedTypeSymbol targetType)
        {
            return;
        }

        bool isAsicLimits = asicLimits is not null && SymbolEqualityComparer.Default.Equals(targetType, asicLimits);
        bool isAs4Limits = as4Limits is not null && SymbolEqualityComparer.Default.Equals(targetType, as4Limits);
        if (!isAsicLimits && !isAs4Limits)
        {
            return;
        }

        foreach (ExpressionSyntax expr in withSyntax.Initializer.Expressions)
        {
            if (expr is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax leftId } assign)
            {
                continue;
            }

            string propName = leftId.Identifier.ValueText;
            IOperation? valueOp = context.SemanticModel.GetOperation(assign.Right, context.CancellationToken);
            if (valueOp is null)
            {
                continue;
            }

            if (isAsicLimits
                && string.Equals(propName, "AllowNestedArchives", StringComparison.Ordinal)
                && IsConstantBool(valueOp, true))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_xadesOrAsicRule,
                    assign.GetLocation(),
                    "Setting 'AsicLimits.AllowNestedArchives = true' permits nested ZIP archives and expands decompression-bomb attack surface"));
            }
            else if (isAs4Limits
                && string.Equals(propName, "MaxUncompressedBytes", StringComparison.Ordinal)
                && IsUnboundedByteLimit(valueOp))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedAs4Rule,
                    assign.GetLocation(),
                    "'As4Limits.MaxUncompressedBytes' is unbounded or invalid; specify a finite conservative byte cap"));
            }
            else if (isAs4Limits
                && string.Equals(propName, "MaxCompressionRatio", StringComparison.Ordinal)
                && IsUnboundedCompressionRatio(valueOp))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedAs4Rule,
                    assign.GetLocation(),
                    "'As4Limits.MaxCompressionRatio' is unbounded or invalid; specify a finite ratio (for example, 100.0)"));
            }
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? xadesTimestampCodec,
        INamedTypeSymbol? saml2RedirectBinding,
        INamedTypeSymbol? saml2MetadataReader,
        INamedTypeSymbol? saml2MetadataVerifier,
        INamedTypeSymbol? saml2TrustedEntity,
        INamedTypeSymbol? as4GzipCodec)
    {
        var invocation = (IInvocationOperation)context.Operation;
        INamedTypeSymbol? containing = invocation.TargetMethod.ContainingType;
        string methodName = invocation.TargetMethod.Name;

        // CXML8100: XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects
        if (xadesTimestampCodec is not null
            && SymbolEqualityComparer.Default.Equals(containing, xadesTimestampCodec)
            && string.Equals(methodName, "CreateSyntheticTimestampToken", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_syntheticTimestampRule,
                invocation.Syntax.GetLocation()));
            return;
        }

        // CXML8102: Saml2HttpRedirectBinding.DecodeAndVerify(..., requireSignature: false)
        if (saml2RedirectBinding is not null
            && SymbolEqualityComparer.Default.Equals(containing, saml2RedirectBinding)
            && string.Equals(methodName, "DecodeAndVerify", StringComparison.Ordinal))
        {
            IArgumentOperation? reqSigArg = FindArgument(invocation, "requireSignature");
            if (reqSigArg is not null && IsConstantBool(reqSigArg.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedSaml2Rule,
                    reqSigArg.Syntax.GetLocation(),
                    "Calling 'Saml2HttpRedirectBinding.DecodeAndVerify' with 'requireSignature: false' accepts unsigned SAML 2.0 redirect messages"));
            }

            return;
        }

        // CXML8102: Saml2MetadataReader.ReadEntityDescriptor / ReadEntitiesDescriptor
        if (saml2MetadataReader is not null
            && SymbolEqualityComparer.Default.Equals(containing, saml2MetadataReader)
            && methodName is "ReadEntityDescriptor" or "ReadEntitiesDescriptor")
        {
            IArgumentOperation? validateArg = FindArgument(invocation, "validateValidity");
            bool validityDisabled = validateArg is null
                || validateArg.ArgumentKind == ArgumentKind.DefaultValue
                || IsConstantBool(validateArg.Value, false);

            if (validityDisabled)
            {
                string verifyTarget = string.Equals(methodName, "ReadEntitiesDescriptor", StringComparison.Ordinal)
                    ? "Saml2MetadataVerifier.VerifyEntitiesDescriptor"
                    : "Saml2MetadataVerifier.VerifyEntityDescriptor";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedSaml2Rule,
                    invocation.Syntax.GetLocation(),
                    $"'Saml2MetadataReader.{methodName}' skips 'validUntil' enforcement when 'validateValidity' is false (default) and does not verify XMLDSig; use '{verifyTarget}' for untrusted metadata or pass 'validateValidity: true'"));
            }
            else if (string.Equals(methodName, "ReadEntitiesDescriptor", StringComparison.Ordinal)
                && !BlockContainsMetadataVerification(invocation, saml2MetadataVerifier))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedSaml2Rule,
                    invocation.Syntax.GetLocation(),
                    "Parsing federation metadata with 'Saml2MetadataReader.ReadEntitiesDescriptor' without 'Saml2MetadataVerifier.VerifyEntitiesDescriptor' skips XMLDSig signature verification"));
            }

            return;
        }

        // CXML8102: Saml2TrustedEntity.CreateSigningTrustPolicy(..., enforceValidityWindow: false)
        if (saml2TrustedEntity is not null
            && SymbolEqualityComparer.Default.Equals(containing, saml2TrustedEntity)
            && string.Equals(methodName, "CreateSigningTrustPolicy", StringComparison.Ordinal))
        {
            IArgumentOperation? enforceArg = FindArgument(invocation, "enforceValidityWindow");
            if (enforceArg is not null && IsConstantBool(enforceArg.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedSaml2Rule,
                    enforceArg.Syntax.GetLocation(),
                    "Passing 'enforceValidityWindow: false' to 'Saml2TrustedEntity.CreateSigningTrustPolicy' accepts expired or not-yet-valid signing certificates"));
            }

            return;
        }

        // CXML8103: unbounded As4GzipCodec.Decompress* limits
        if (as4GzipCodec is not null
            && SymbolEqualityComparer.Default.Equals(containing, as4GzipCodec)
            && methodName is "Decompress" or "DecompressAsync")
        {
            IArgumentOperation? maxBytesArg = FindArgument(invocation, "maxUncompressedBytes");
            if (maxBytesArg is not null && IsUnboundedByteLimit(maxBytesArg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedAs4Rule,
                    maxBytesArg.Syntax.GetLocation(),
                    $"'As4GzipCodec.{methodName}' is called with an unbounded or invalid 'maxUncompressedBytes' limit; specify a finite conservative byte cap"));
            }

            IArgumentOperation? maxRatioArg = FindArgument(invocation, "maxCompressionRatio");
            if (maxRatioArg is not null && IsUnboundedCompressionRatio(maxRatioArg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedAs4Rule,
                    maxRatioArg.Syntax.GetLocation(),
                    $"'As4GzipCodec.{methodName}' is called with an unbounded or invalid 'maxCompressionRatio' limit; specify a finite ratio (for example, 100.0)"));
            }
        }
    }

    private static void AnalyzeOperationBlocks(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? asicContainerReader,
        INamedTypeSymbol? xadesVerifyResult,
        INamedTypeSymbol? isoLau,
        INamedTypeSymbol? isoEnvelopeResult,
        INamedTypeSymbol? isoDecimalResult,
        INamedTypeSymbol? isoCharsetResult)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            if (asicContainerReader is not null)
            {
                CheckAsicReaderVerificationOrder(context, block, asicContainerReader);
            }

            if (isoLau is not null)
            {
                CheckIgnoredLauReturnValues(context, block, isoLau);
            }

            if (xadesVerifyResult is not null)
            {
                CheckIgnoredIsValid(context, block, xadesVerifyResult, s_xadesOrAsicRule, allowValidEqualityCheck: false);
            }

            if (isoEnvelopeResult is not null)
            {
                CheckIgnoredIsValid(context, block, isoEnvelopeResult, s_iso20022BypassRule, allowValidEqualityCheck: false);
            }

            if (isoDecimalResult is not null)
            {
                CheckIgnoredIsValid(context, block, isoDecimalResult, s_iso20022BypassRule, allowValidEqualityCheck: false);
            }

            if (isoCharsetResult is not null)
            {
                CheckIgnoredIsValid(context, block, isoCharsetResult, s_iso20022BypassRule, allowValidEqualityCheck: true);
            }
        }
    }

    private static void CheckXadesOrAsicSigningOptions(
        OperationAnalysisContext context,
        IObjectCreationOperation creation,
        Dictionary<string, ISimpleAssignmentOperation>? assignments,
        string levelPropertyName,
        string typeName)
    {
        if (assignments is null || !assignments.TryGetValue(levelPropertyName, out ISimpleAssignmentOperation? levelAssign))
        {
            return;
        }

        if (!TryGetConstantInt(levelAssign.Value, out int level))
        {
            return;
        }

        // XadesLevel: BaselineB = 0, BaselineT = 1, BaselineLT = 2, BaselineLTA = 3
        if (level >= 1 && !HasNonNullProperty(assignments, "TimestampClient"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                creation.Syntax.GetLocation(),
                $"'{typeName}' sets '{levelPropertyName}' to BaselineT or higher without configuring 'TimestampClient'"));
        }

        if (level >= 2 && !HasNonNullProperty(assignments, "RevocationProvider"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                creation.Syntax.GetLocation(),
                $"'{typeName}' sets '{levelPropertyName}' to BaselineLT or higher without configuring 'RevocationProvider'"));
        }
    }

    private static void CheckXadesOrAsicVerificationOptions(
        OperationAnalysisContext context,
        IObjectCreationOperation creation,
        Dictionary<string, ISimpleAssignmentOperation>? assignments,
        string typeName)
    {
        if (assignments is null)
        {
            return;
        }

        if (assignments.TryGetValue("RequireRevocationSignatures", out ISimpleAssignmentOperation? reqRevAssign)
            && IsConstantBool(reqRevAssign.Value, false))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                reqRevAssign.Syntax.GetLocation(),
                $"Setting '{typeName}.RequireRevocationSignatures = false' skips issuer signature verification on embedded CRL and OCSP data"));
        }

        if (!assignments.TryGetValue("MinimumLevel", out ISimpleAssignmentOperation? minLevelAssign)
            || !TryGetConstantInt(minLevelAssign.Value, out int minLevel))
        {
            return;
        }

        if (minLevel >= 1
            && !HasNonNullProperty(assignments, "TimestampTrustPolicy")
            && !HasNonNullProperty(assignments, "TimestampTrustValidator"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                creation.Syntax.GetLocation(),
                $"'{typeName}' sets 'MinimumLevel' to BaselineT or higher without configuring 'TimestampTrustPolicy' or 'TimestampTrustValidator'"));
        }

        if (minLevel >= 2 && !HasNonNullProperty(assignments, "RevocationTrustPolicy"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                creation.Syntax.GetLocation(),
                $"'{typeName}' sets 'MinimumLevel' to BaselineLT or higher without configuring 'RevocationTrustPolicy'"));
        }
    }

    private static void CheckAsicLimitsAssignments(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation>? assignments)
    {
        if (assignments is not null
            && assignments.TryGetValue("AllowNestedArchives", out ISimpleAssignmentOperation? nestedAssign)
            && IsConstantBool(nestedAssign.Value, true))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_xadesOrAsicRule,
                nestedAssign.Syntax.GetLocation(),
                "Setting 'AsicLimits.AllowNestedArchives = true' permits nested ZIP archives and expands decompression-bomb attack surface"));
        }
    }

    private static void CheckAsicReaderVerificationOrder(
        OperationBlockAnalysisContext context,
        IOperation rootBlock,
        INamedTypeSymbol asicContainerReader)
    {
        var blocksToCheck = new Queue<IOperation>();
        blocksToCheck.Enqueue(rootBlock);

        while (blocksToCheck.Count > 0)
        {
            IOperation block = blocksToCheck.Dequeue();
            var openedPositions = new Dictionary<ILocalSymbol, List<int>>(SymbolEqualityComparer.Default);
            var verifyOrHelperPositions = new Dictionary<ILocalSymbol, List<int>>(SymbolEqualityComparer.Default);
            var entryReads = new List<(IInvocationOperation Call, ILocalSymbol? ReaderLocal)>();

            VisitExcludingNestedFunctions(block, blocksToCheck, op =>
            {
                if (op is IVariableDeclaratorOperation declarator
                    && declarator.Initializer?.Value is not null
                    && IsAsicOpenCall(UnwrapConversion(declarator.Initializer.Value), asicContainerReader))
                {
                    AddPosition(openedPositions, declarator.Symbol, declarator.Syntax.SpanStart);
                }
                else if (op is ISimpleAssignmentOperation assign
                    && assign.Target is ILocalReferenceOperation assignedLocal
                    && IsAsicOpenCall(UnwrapConversion(assign.Value), asicContainerReader))
                {
                    AddPosition(openedPositions, assignedLocal.Local, assign.Syntax.SpanStart);
                }
                else if (op is IInvocationOperation inv)
                {
                    if (SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, asicContainerReader)
                        && inv.Instance is not null)
                    {
                        IOperation instance = UnwrapConditionalAccessReceiver(inv, inv.Instance);
                        if (string.Equals(inv.TargetMethod.Name, "Verify", StringComparison.Ordinal)
                            && instance is ILocalReferenceOperation verifyLocal)
                        {
                            AddPosition(verifyOrHelperPositions, verifyLocal.Local, inv.Syntax.SpanStart);
                        }
                        else if (inv.TargetMethod.Name is "OpenVerifiedEntryStream" or "ReadVerifiedEntryBytes")
                        {
                            if (instance is ILocalReferenceOperation readLocal)
                            {
                                entryReads.Add((inv, readLocal.Local));
                            }
                            else if (IsAsicOpenCall(instance, asicContainerReader))
                            {
                                entryReads.Add((inv, null));
                            }
                        }
                    }
                    else
                    {
                        // Conservatively treat passing the reader to another method as potentially verifying it.
                        foreach (IArgumentOperation arg in inv.Arguments)
                        {
                            if (UnwrapConversion(arg.Value) is ILocalReferenceOperation argLocal
                                && SymbolEqualityComparer.Default.Equals(argLocal.Local.Type, asicContainerReader))
                            {
                                AddPosition(verifyOrHelperPositions, argLocal.Local, inv.Syntax.SpanStart);
                            }
                        }
                    }
                }
            });

            foreach ((IInvocationOperation readCall, ILocalSymbol? readerLocal) in entryReads)
            {
                if (readerLocal is null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_xadesOrAsicRule,
                        readCall.Syntax.GetLocation(),
                        $"Call 'AsicContainerReader.Verify' before '{readCall.TargetMethod.Name}' to verify container structure and signatures before reading payload entries"));
                    continue;
                }

                if (!openedPositions.TryGetValue(readerLocal, out List<int>? opens))
                {
                    continue;
                }

                int latestOpenPos = -1;
                foreach (int openPos in opens)
                {
                    if (openPos <= readCall.Syntax.SpanStart && openPos > latestOpenPos)
                    {
                        latestOpenPos = openPos;
                    }
                }

                if (latestOpenPos < 0)
                {
                    continue;
                }

                bool verifiedAfterOpen = false;
                if (verifyOrHelperPositions.TryGetValue(readerLocal, out List<int>? verifies))
                {
                    foreach (int verifyPos in verifies)
                    {
                        if (verifyPos >= latestOpenPos && verifyPos < readCall.Syntax.SpanStart)
                        {
                            verifiedAfterOpen = true;
                            break;
                        }
                    }
                }

                if (!verifiedAfterOpen)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_xadesOrAsicRule,
                        readCall.Syntax.GetLocation(),
                        $"Call '{readerLocal.Name}.Verify(...)' before '{readerLocal.Name}.{readCall.TargetMethod.Name}(...)' so payload entries are verified before consumption"));
                }
            }
        }
    }

    private static void VisitExcludingNestedFunctions(IOperation root, Queue<IOperation> nestedQueue, Action<IOperation> visit)
    {
        visit(root);
        foreach (IOperation child in root.ChildOperations)
        {
            if (child is IAnonymousFunctionOperation anon)
            {
                nestedQueue.Enqueue(anon.Body);
                continue;
            }

            if (child is ILocalFunctionOperation localFn)
            {
                if (localFn.Body is not null)
                {
                    nestedQueue.Enqueue(localFn.Body);
                }

                continue;
            }

            VisitExcludingNestedFunctions(child, nestedQueue, visit);
        }
    }

    private static IOperation UnwrapConditionalAccessReceiver(IInvocationOperation invocation, IOperation instance)
    {
        IOperation unwrapped = UnwrapConversion(instance);
        if (unwrapped is IConditionalAccessInstanceOperation)
        {
            for (IOperation? p = invocation.Parent; p is not null; p = p.Parent)
            {
                if (p is IConditionalAccessOperation condAccess)
                {
                    return UnwrapConversion(condAccess.Operation);
                }
            }
        }

        return unwrapped;
    }

    private static void AddPosition(Dictionary<ILocalSymbol, List<int>> map, ILocalSymbol local, int spanStart)
    {
        if (!map.TryGetValue(local, out List<int>? list))
        {
            list = [];
            map[local] = list;
        }

        list.Add(spanStart);
    }

    private static void CheckSaml2VerificationOptions(
        OperationAnalysisContext context,
        IObjectCreationOperation creation,
        INamedTypeSymbol saml2VerifyOptsType,
        Dictionary<string, ISimpleAssignmentOperation>? assignments,
        INamedTypeSymbol? saml2MetadataVerifier,
        INamedTypeSymbol? saml2PostBinding,
        INamedTypeSymbol? saml2ProtocolVerifier,
        INamedTypeSymbol? xmlReplayCache)
    {
        if (assignments is not null
            && assignments.TryGetValue("ValidateLifetime", out ISimpleAssignmentOperation? lifetimeAssign)
            && IsConstantBool(lifetimeAssign.Value, false))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedSaml2Rule,
                lifetimeAssign.Syntax.GetLocation(),
                "Setting 'Saml2VerificationOptions.ValidateLifetime = false' accepts expired or not-yet-valid SAML 2.0 assertions and metadata"));
        }

        // Audience, recipient, and replay checks do not apply to metadata or Authn/Logout request/response verification calls.
        if (IsPassedToAudienceOptionalSaml2Call(creation, saml2MetadataVerifier, saml2PostBinding, saml2ProtocolVerifier))
        {
            return;
        }

        bool hasAudience = HasNonNullProperty(assignments, "ExpectedAudience");
        bool hasRecipient = HasNonNullProperty(assignments, "ExpectedRecipient");

        if (!hasAudience || !hasRecipient)
        {
            string missing = (!hasAudience, !hasRecipient) switch
            {
                (true, true) => "'ExpectedAudience' and 'ExpectedRecipient'",
                (true, false) => "'ExpectedAudience'",
                _ => "'ExpectedRecipient'",
            };
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedSaml2Rule,
                creation.Syntax.GetLocation(),
                $"'Saml2VerificationOptions' omits {missing}, weakening bearer-assertion audience and recipient binding"));
        }

        if (!saml2VerifyOptsType.GetMembers("ReplayCache").IsEmpty)
        {
            if (assignments is not null && assignments.TryGetValue("ReplayCache", out ISimpleAssignmentOperation? replayAssign))
            {
                if (IsConstantNull(replayAssign.Value))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedSaml2Rule,
                        replayAssign.Syntax.GetLocation(),
                        "Setting 'Saml2VerificationOptions.ReplayCache = null' disables SAML 2.0 assertion replay protection"));
                }
                else if (xmlReplayCache is not null
                    && UnwrapConversion(replayAssign.Value) is IObjectCreationOperation cacheCtor
                    && SymbolEqualityComparer.Default.Equals(cacheCtor.Type, xmlReplayCache)
                    && IsInsideMethodOrLoop(creation.Syntax))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedSaml2Rule,
                        replayAssign.Syntax.GetLocation(),
                        "Share a single 'BoundedXmlReplayCache' instance (or a distributed 'IXmlAsyncReplayCache') across requests instead of allocating a new cache per 'Saml2VerificationOptions'"));
                }
            }
            else if (IsInsideMethodOrLoop(creation.Syntax))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedSaml2Rule,
                    creation.Syntax.GetLocation(),
                    "Configure a shared 'ReplayCache' (such as a shared 'BoundedXmlReplayCache' or distributed 'IXmlAsyncReplayCache') on 'Saml2VerificationOptions' to prevent SAML 2.0 assertion replay attacks"));
            }
        }
    }

    private static void CheckAs4ValidationOptions(
        OperationAnalysisContext context,
        IObjectCreationOperation creation,
        Dictionary<string, ISimpleAssignmentOperation>? assignments,
        INamedTypeSymbol? as4ReplayCache)
    {
        if (assignments is null
            || !assignments.TryGetValue("ReplayCache", out ISimpleAssignmentOperation? replayAssign)
            || IsConstantNull(replayAssign.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedAs4Rule,
                creation.Syntax.GetLocation(),
                "Configure a shared 'ReplayCache' (such as 'BoundedAs4ReplayCache') on 'As4ValidationOptions' to prevent AS4 message replay attacks"));
            return;
        }

        if (as4ReplayCache is not null
            && UnwrapConversion(replayAssign.Value) is IObjectCreationOperation cacheCtor
            && SymbolEqualityComparer.Default.Equals(cacheCtor.Type, as4ReplayCache)
            && IsInsideMethodOrLoop(creation.Syntax))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedAs4Rule,
                replayAssign.Syntax.GetLocation(),
                "Share a single 'BoundedAs4ReplayCache' instance across requests instead of allocating a new cache per 'As4ValidationOptions'"));
        }
    }

    private static void CheckAs4PMode(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation>? assignments)
    {
        if (assignments is null)
        {
            return;
        }

        foreach (string propertyName in s_as4PModeRequiredBoolProperties)
        {
            if (assignments.TryGetValue(propertyName, out ISimpleAssignmentOperation? assign)
                && IsConstantBool(assign.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedAs4Rule,
                    assign.Syntax.GetLocation(),
                    $"Setting 'As4PMode.{propertyName} = false' weakens AS4 / ebMS 3.0 message security guarantees"));
            }
        }
    }

    private static void CheckAs4LimitsAssignments(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation>? assignments)
    {
        if (assignments is null)
        {
            return;
        }

        if (assignments.TryGetValue("MaxUncompressedBytes", out ISimpleAssignmentOperation? bytesAssign)
            && IsUnboundedByteLimit(bytesAssign.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedAs4Rule,
                bytesAssign.Syntax.GetLocation(),
                "'As4Limits.MaxUncompressedBytes' is unbounded or invalid; specify a finite conservative byte cap"));
        }

        if (assignments.TryGetValue("MaxCompressionRatio", out ISimpleAssignmentOperation? ratioAssign)
            && IsUnboundedCompressionRatio(ratioAssign.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_weakenedAs4Rule,
                ratioAssign.Syntax.GetLocation(),
                "'As4Limits.MaxCompressionRatio' is unbounded or invalid; specify a finite ratio (for example, 100.0)"));
        }
    }

    private static void CheckIso20022EnvelopeOptions(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation>? assignments)
    {
        if (assignments is null)
        {
            return;
        }

        foreach (string propertyName in s_isoEnvelopeRequiredBoolProperties)
        {
            if (assignments.TryGetValue(propertyName, out ISimpleAssignmentOperation? assign)
                && IsConstantBool(assign.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_iso20022BypassRule,
                    assign.Syntax.GetLocation(),
                    $"Setting 'Iso20022EnvelopeValidationOptions.{propertyName} = false' bypasses ISO 20022 structural or compliance validation"));
            }
        }
    }

    private static void CheckIgnoredLauReturnValues(
        OperationBlockAnalysisContext context,
        IOperation block,
        INamedTypeSymbol isoLau)
    {
        foreach (IOperation op in block.DescendantsAndSelf())
        {
            if (op is not IInvocationOperation inv
                || !SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, isoLau)
                || !s_lauVerifyMethods.Contains(inv.TargetMethod.Name))
            {
                continue;
            }

            if (IsDirectDiscardOrStatement(inv))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_iso20022BypassRule,
                    inv.Syntax.GetLocation(),
                    $"'Iso20022LauAuthenticator.{inv.TargetMethod.Name}' returns 'bool' and does not throw on an invalid MAC; check the return value"));
                continue;
            }

            ILocalSymbol? assignedLocal = TryGetAssignedLocal(inv);
            if (assignedLocal is not null && !IsLocalReadAnywhere(assignedLocal, block))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_iso20022BypassRule,
                    inv.Syntax.GetLocation(),
                    $"Result '{assignedLocal.Name}' of 'Iso20022LauAuthenticator.{inv.TargetMethod.Name}' is never checked; reject messages when verification returns false"));
            }
        }
    }

    private static void CheckIgnoredIsValid(
        OperationBlockAnalysisContext context,
        IOperation block,
        INamedTypeSymbol resultType,
        DiagnosticDescriptor descriptor,
        bool allowValidEqualityCheck)
    {
        foreach (IOperation op in block.DescendantsAndSelf())
        {
            if (op is not IInvocationOperation inv)
            {
                continue;
            }

            ITypeSymbol? effectiveType = UnwrapAwaitableReturnType(inv.TargetMethod.ReturnType);
            if (!SymbolEqualityComparer.Default.Equals(effectiveType, resultType))
            {
                continue;
            }

            // Direct discard or expression statement (optionally awaited).
            if (IsDirectDiscardOrStatement(inv))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor,
                    inv.Syntax.GetLocation(),
                    $"Check '{resultType.Name}.IsValid' instead of discarding the verification result"));
                continue;
            }

            ILocalSymbol? assignedLocal = TryGetAssignedLocal(inv);
            if (assignedLocal is null)
            {
                continue;
            }

            if (!IsLocalValidityCheckedOrEscapes(assignedLocal, block, resultType, allowValidEqualityCheck))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor,
                    inv.Syntax.GetLocation(),
                    $"Check '{assignedLocal.Name}.IsValid' before trusting '{resultType.Name}'"));
            }
        }
    }

    private static bool IsLocalValidityCheckedOrEscapes(
        ILocalSymbol local,
        IOperation rootBlock,
        INamedTypeSymbol resultType,
        bool allowValidEqualityCheck)
    {
        foreach (IOperation op in rootBlock.DescendantsAndSelf())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            IOperation? parent = localRef.Parent;
            while (parent is IConversionOperation)
            {
                parent = parent.Parent;
            }

            // Escapes: returned, passed to a method, or assigned elsewhere.
            if (parent is IReturnOperation or IArgumentOperation or ITupleOperation or IArrayInitializerOperation)
            {
                return true;
            }

            if (parent is ISimpleAssignmentOperation assign
                && assign.Target is not IDiscardOperation
                && ReferenceEquals(UnwrapConversion(assign.Value), localRef))
            {
                return true;
            }

            // Direct property access: local.IsValid
            if (parent is IPropertyReferenceOperation propRef
                && string.Equals(propRef.Property.Name, "IsValid", StringComparison.Ordinal))
            {
                return true;
            }

            // Conditional access: local?.IsValid
            if (parent is IConditionalAccessOperation condAccess
                && condAccess.WhenNotNull is IPropertyReferenceOperation condProp
                && string.Equals(condProp.Property.Name, "IsValid", StringComparison.Ordinal))
            {
                return true;
            }

            // Pattern matching: local is { IsValid: true } / switch (local) { { IsValid: false }: ... }
            if (parent is IIsPatternOperation isPattern && PatternChecksIsValid(isPattern.Pattern))
            {
                return true;
            }

            if (parent is ISwitchExpressionArmOperation arm && PatternChecksIsValid(arm.Pattern))
            {
                return true;
            }

            if (parent is IPatternCaseClauseOperation caseClause && PatternChecksIsValid(caseClause.Pattern))
            {
                return true;
            }

            // Optional equality check against CharsetValidationResult.Valid
            if (allowValidEqualityCheck)
            {
                if (parent is IBinaryOperation bin
                    && bin.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals
                    && (IsStaticValidProperty(bin.LeftOperand, resultType) || IsStaticValidProperty(bin.RightOperand, resultType)))
                {
                    return true;
                }

                if (parent is IInvocationOperation eqCall
                    && string.Equals(eqCall.TargetMethod.Name, "Equals", StringComparison.Ordinal)
                    && eqCall.Arguments.Length == 1
                    && IsStaticValidProperty(eqCall.Arguments[0].Value, resultType))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool PatternChecksIsValid(IPatternOperation pattern)
    {
        foreach (IOperation child in pattern.DescendantsAndSelf())
        {
            if (child is IPropertySubpatternOperation propSub
                && propSub.Member is IPropertyReferenceOperation propRef
                && string.Equals(propRef.Property.Name, "IsValid", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStaticValidProperty(IOperation op, INamedTypeSymbol resultType) =>
        UnwrapConversion(op) is IPropertyReferenceOperation propRef
        && propRef.Property.IsStatic
        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, resultType)
        && string.Equals(propRef.Property.Name, "Valid", StringComparison.Ordinal);

    private static IOperation? UnwrapAwaitAndResultParents(IOperation op)
    {
        IOperation current = op;
        while (current.Parent is not null)
        {
            IOperation parent = current.Parent;
            if (parent is IConversionOperation or IAwaitOperation)
            {
                current = parent;
                continue;
            }

            if (parent is IInvocationOperation call
                && call.Instance is not null
                && ReferenceEquals(UnwrapConversion(call.Instance), current)
                && call.TargetMethod.Name is "ConfigureAwait" or "AsTask")
            {
                current = parent;
                continue;
            }

            return parent;
        }

        return null;
    }

    private static bool IsDirectDiscardOrStatement(IInvocationOperation inv)
    {
        IOperation? parent = UnwrapAwaitAndResultParents(inv);
        return parent is IExpressionStatementOperation
            || parent is ISimpleAssignmentOperation { Target: IDiscardOperation };
    }

    private static ILocalSymbol? TryGetAssignedLocal(IInvocationOperation inv)
    {
        IOperation? parent = UnwrapAwaitAndResultParents(inv);
        if (parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return declarator.Symbol;
        }

        if (parent is ISimpleAssignmentOperation { Target: ILocalReferenceOperation localRef })
        {
            return localRef.Local;
        }

        return null;
    }

    private static bool IsLocalReadAnywhere(ILocalSymbol local, IOperation rootBlock)
    {
        foreach (IOperation op in rootBlock.DescendantsAndSelf())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            if (localRef.Parent is ISimpleAssignmentOperation assign
                && ReferenceEquals(assign.Target, localRef))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static ITypeSymbol? UnwrapAwaitableReturnType(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol named
            && named.IsGenericType
            && named.TypeArguments.Length == 1
            && (string.Equals(named.Name, "Task", StringComparison.Ordinal)
                || string.Equals(named.Name, "ValueTask", StringComparison.Ordinal)))
        {
            return named.TypeArguments[0];
        }

        return returnType;
    }

    private static bool IsAsicOpenCall(IOperation op, INamedTypeSymbol asicContainerReader) =>
        op is IInvocationOperation inv
        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, asicContainerReader)
        && string.Equals(inv.TargetMethod.Name, "Open", StringComparison.Ordinal);

    private static bool BlockContainsMetadataVerification(IInvocationOperation invocation, INamedTypeSymbol? saml2MetadataVerifier)
    {
        if (saml2MetadataVerifier is null)
        {
            return false;
        }

        IOperation root = invocation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.DescendantsAndSelf())
        {
            if (op is IInvocationOperation other
                && SymbolEqualityComparer.Default.Equals(other.TargetMethod.ContainingType, saml2MetadataVerifier)
                && other.TargetMethod.Name is "VerifyEntitiesDescriptor" or "VerifyEntityDescriptor")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPassedToAudienceOptionalSaml2Call(
        IObjectCreationOperation creation,
        INamedTypeSymbol? saml2MetadataVerifier,
        INamedTypeSymbol? saml2PostBinding,
        INamedTypeSymbol? saml2ProtocolVerifier)
    {
        IOperation current = creation;
        while (current.Parent is IConversionOperation or ICoalesceOperation or IConditionalOperation)
        {
            current = current.Parent;
        }

        if (current.Parent is IArgumentOperation { Parent: IInvocationOperation parentCall })
        {
            return IsAudienceOptionalCall(parentCall, saml2MetadataVerifier, saml2PostBinding, saml2ProtocolVerifier);
        }

        if (current.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            ILocalSymbol local = declarator.Symbol;
            IOperation root = current;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            bool sawOptionalCall = false;
            foreach (IOperation op in root.DescendantsAndSelf())
            {
                if (op is not ILocalReferenceOperation localRef
                    || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
                {
                    continue;
                }

                if (localRef.Parent is ISimpleAssignmentOperation assign && ReferenceEquals(assign.Target, localRef))
                {
                    return false;
                }

                IOperation use = localRef;
                while (use.Parent is IConversionOperation or ICoalesceOperation or IConditionalOperation)
                {
                    use = use.Parent;
                }

                if (use.Parent is IArgumentOperation { Parent: IInvocationOperation useCall }
                    && IsAudienceOptionalCall(useCall, saml2MetadataVerifier, saml2PostBinding, saml2ProtocolVerifier))
                {
                    sawOptionalCall = true;
                    continue;
                }

                return false;
            }

            return sawOptionalCall;
        }

        return false;
    }

    private static bool IsAudienceOptionalCall(
        IInvocationOperation call,
        INamedTypeSymbol? saml2MetadataVerifier,
        INamedTypeSymbol? saml2PostBinding,
        INamedTypeSymbol? saml2ProtocolVerifier) =>
        MatchesAny(call.TargetMethod.ContainingType, saml2MetadataVerifier, saml2PostBinding, saml2ProtocolVerifier)
        && s_saml2AudienceOptionalMethods.Contains(call.TargetMethod.Name);

    private static bool IsUnboundedByteLimit(IOperation op)
    {
        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped is IFieldReferenceOperation fieldRef
            && string.Equals(fieldRef.Field.Name, "MaxValue", StringComparison.Ordinal)
            && fieldRef.Field.ContainingType.SpecialType is SpecialType.System_Int64 or SpecialType.System_Int32)
        {
            return true;
        }

        if (TryGetConstantLong(unwrapped, out long value))
        {
            return value <= 0 || value >= int.MaxValue;
        }

        return false;
    }

    private static bool IsUnboundedCompressionRatio(IOperation op)
    {
        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped is IFieldReferenceOperation fieldRef
            && fieldRef.Field.ContainingType.SpecialType is SpecialType.System_Double or SpecialType.System_Single
            && fieldRef.Field.Name is "PositiveInfinity" or "NegativeInfinity" or "NaN" or "MaxValue")
        {
            return true;
        }

        if (unwrapped.ConstantValue is { HasValue: true, Value: not null })
        {
            double ratio;
            try
            {
                ratio = Convert.ToDouble(unwrapped.ConstantValue.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return false;
            }
            catch (InvalidCastException)
            {
                return false;
            }

            return double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0.0 || ratio > MaxReasonableCompressionRatio;
        }

        return false;
    }

    private static bool IsTestProject(Compilation compilation, AnalyzerConfigOptions globalOptions)
    {
        if (IsTrue(globalOptions, "build_property.IsTestProject")
            || IsTrue(globalOptions, "build_property.IsTestingPlatformApplication"))
        {
            return true;
        }

        string? assemblyName = compilation.AssemblyName;
        if (!string.IsNullOrEmpty(assemblyName))
        {
            if (string.Equals(assemblyName, "Test", StringComparison.OrdinalIgnoreCase)
                || string.Equals(assemblyName, "Tests", StringComparison.OrdinalIgnoreCase)
                || assemblyName!.EndsWith("Tests", StringComparison.Ordinal)
                || assemblyName.EndsWith(".Test", StringComparison.OrdinalIgnoreCase)
                || assemblyName.EndsWith("_Test", StringComparison.OrdinalIgnoreCase)
                || assemblyName.EndsWith("-Test", StringComparison.OrdinalIgnoreCase)
                || assemblyName.EndsWith("_Tests", StringComparison.OrdinalIgnoreCase)
                || assemblyName.EndsWith("-Tests", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (string segment in assemblyName.Split('.'))
            {
                if (string.Equals(segment, "Test", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "Tests", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "UnitTests", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "IntegrationTests", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "FunctionalTests", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        foreach (AssemblyIdentity refAsm in compilation.ReferencedAssemblyNames)
        {
            string name = refAsm.Name;
            foreach (string exact in s_testAssemblyExactNames)
            {
                if (string.Equals(name, exact, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            foreach (string prefix in s_testAssemblyPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        foreach (string attrName in s_testAttributeMetadataNames)
        {
            if (compilation.GetTypeByMetadataName(attrName) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TreeContainsSamlOrXadesMarkers(
        SyntaxTree tree,
        ConcurrentDictionary<SyntaxTree, bool> cache,
        CancellationToken cancellationToken)
    {
        return cache.GetOrAdd(tree, t =>
        {
            string text = t.GetText(cancellationToken).ToString();
            foreach (string marker in s_samlOrXadesMarkers)
            {
                if (text.IndexOf(marker, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        });
    }

    private static bool IsInsideMethodOrLoop(SyntaxNode node)
    {
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is FieldDeclarationSyntax)
            {
                return false;
            }

            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or MethodDeclarationSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, ISimpleAssignmentOperation>? CollectPropertyAssignments(IObjectOrCollectionInitializerOperation? initializer)
    {
        if (initializer is null)
        {
            return null;
        }

        Dictionary<string, ISimpleAssignmentOperation>? map = null;
        foreach (IOperation init in initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
            {
                (map ??= [with(StringComparer.Ordinal)])[propRef.Property.Name] = assign;
            }
        }

        return map;
    }

    private static IArgumentOperation? FindArgument(IInvocationOperation invocation, string parameterName)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (string.Equals(arg.Parameter?.Name, parameterName, StringComparison.Ordinal))
            {
                return arg;
            }
        }

        return null;
    }

    private static bool HasNonNullProperty(Dictionary<string, ISimpleAssignmentOperation>? assignments, string propertyName) =>
        assignments is not null
        && assignments.TryGetValue(propertyName, out ISimpleAssignmentOperation? assign)
        && !IsConstantNull(assign.Value);

    private static bool MatchesAny(INamedTypeSymbol? candidate, params INamedTypeSymbol?[] targets)
    {
        if (candidate is null)
        {
            return false;
        }

        foreach (INamedTypeSymbol? target in targets)
        {
            if (target is not null && SymbolEqualityComparer.Default.Equals(candidate, target))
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

    private static bool IsConstantNull(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: null };

    private static bool IsConstantBool(IOperation op, bool expected) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: bool b } && b == expected;

    private static bool TryGetConstantInt(IOperation op, out int value)
    {
        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetConstantLong(IOperation op, out long value)
    {
        IOperation unwrapped = UnwrapConversion(op);
        if (unwrapped.ConstantValue is { HasValue: true, Value: long l })
        {
            value = l;
            return true;
        }

        if (unwrapped.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsTrue(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out string? value)
        && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
