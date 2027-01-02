using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CoreXml.Analyzers.Cryptography;

/// <summary>
/// Analyzes XML cryptography lifecycle governance rules (<c>CXML9001</c>–<c>CXML9009</c>):
/// deprecated Stage-2 presets, classical key floors below RSA-3072 / P-384, deprecated classical algorithms,
/// legacy-compatibility dependencies, RSASSA-PKCS1-v1_5 upgrade guidance, unauthenticated legacy AES-CBC guards,
/// deprecated Legacy APIs, opt-in post-quantum preset hints, and evicted algorithm URI quarantine enforcement.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlCryptoLifecycleAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string ReplacementNameProperty = "ReplacementName";
    public const string LegacyMirrorProperty = "LegacyMirror";
    public const string ProfilePropertyNameProperty = "ProfilePropertyName";
    public const string RequiredNamespaceProperty = "RequiredNamespace";
    public const string FixKindReplaceMember = "ReplaceMember";
    public const string FixKindRaiseRsaLiteral = "RaiseRsaLiteral";
    public const string FixKindAddProfileInitializer = "AddProfileInitializer";

    private const string LifecycleAttributeMetadataName = "CoreXml.Cryptography.XmlAlgorithmLifecycleAttribute";
    private const string LegacyNamespacePrefix = "CoreXml.Cryptography.Legacy";

    private static readonly ImmutableArray<string> s_evictedAlgorithmUris =
    [
        "http://www.w3.org/2000/09/xmldsig#rsa-sha1",
        "http://www.w3.org/2000/09/xmldsig#sha1",
        "http://www.w3.org/2001/04/xmlenc#aes256-cbc",
        "http://www.w3.org/2001/04/xmlenc#aes128-cbc",
        "http://www.w3.org/2001/04/xmlenc#rsa-1_5",
        "http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p",
    ];

    private static readonly DiagnosticDescriptor s_deprecatedProfileRule = new(
        DiagnosticIds.DeprecatedXmlSecurityProfile,
        "Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement",
        "Profile preset '{0}' is deprecated (Stage 2 LegacyCompat); migrate to '{1}'{2}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DeprecatedXmlSecurityProfile));

    private static readonly DiagnosticDescriptor s_keyBelowStrictFloorRule = new(
        DiagnosticIds.ClassicalKeyBelowStrictFloor,
        "Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384)",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ClassicalKeyBelowStrictFloor));

    private static readonly DiagnosticDescriptor s_deprecatedAlgorithmRule = new(
        DiagnosticIds.DeprecatedXmlCryptoAlgorithm,
        "Deprecated or weak classical XML cryptographic algorithm enum usage",
        "Algorithm '{0}' is deprecated for strict classical profiles; migrate to '{1}'",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DeprecatedXmlCryptoAlgorithm));

    private static readonly DiagnosticDescriptor s_legacyCompatDependencyRule = new(
        DiagnosticIds.LegacyCompatCryptoDependency,
        "Dependency on CoreXml.Cryptography.Legacy or LegacyCompat security tier API",
        "'{0}' uses legacy-compatibility cryptography (Stage 3/LegacyCompat); ensure explicit partner-interoperability governance",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.LegacyCompatCryptoDependency));

    private static readonly DiagnosticDescriptor s_preferPssOverPkcs1Rule = new(
        DiagnosticIds.PreferPssOrEcdsaOverRsaPkcs1,
        "Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms",
        "Signature algorithm '{0}' uses RSASSA-PKCS1-v1_5; prefer '{1}' (RSASSA-PSS) or ECDSA P-384+",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferPssOrEcdsaOverRsaPkcs1));

    private static readonly DiagnosticDescriptor s_unauthenticatedLegacyCbcRule = new(
        DiagnosticIds.UnauthenticatedLegacyCbcEncryption,
        "Unauthenticated legacy AES-CBC encryption used without outer-signature guard",
        "'{0}' uses unauthenticated legacy AES-CBC (ISO 10126, no MAC); call 'XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated' in the enclosing scope or migrate to AES-256-GCM",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnauthenticatedLegacyCbcEncryption));

    private static readonly DiagnosticDescriptor s_deprecatedLegacyApiRule = new(
        DiagnosticIds.DeprecatedLegacyCryptoApi,
        "Deprecated legacy cryptography API scheduled for removal from Legacy",
        "Legacy API '{0}' is deprecated and scheduled for removal; migrate to '{1}'{2}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DeprecatedLegacyCryptoApi));

    private static readonly DiagnosticDescriptor s_postQuantumPresetAvailableRule = new(
        DiagnosticIds.PostQuantumPresetAvailable,
        "Post-quantum or transition preset available for active classical preset",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: false,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PostQuantumPresetAvailable));

    private static readonly DiagnosticDescriptor s_unquarantinedEvictedUriRule = new(
        DiagnosticIds.UnquarantinedEvictedAlgorithmUri,
        "Evicted legacy algorithm URI passed outside CoreXml.Cryptography.Legacy",
        "Evicted legacy algorithm URI '{0}' must not be passed outside CoreXml.Cryptography.Legacy; migrate to a modern algorithm or isolate in Legacy",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnquarantinedEvictedAlgorithmUri));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_deprecatedProfileRule,
        s_keyBelowStrictFloorRule,
        s_deprecatedAlgorithmRule,
        s_legacyCompatDependencyRule,
        s_preferPssOverPkcs1Rule,
        s_unauthenticatedLegacyCbcRule,
        s_deprecatedLegacyApiRule,
        s_postQuantumPresetAvailableRule,
        s_unquarantinedEvictedUriRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            Compilation compilation = startContext.Compilation;
            INamedTypeSymbol? lifecycleAttrType = compilation.GetTypeByMetadataName(LifecycleAttributeMetadataName);
            INamedTypeSymbol? sigProfileType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlSignatureProfile");
            INamedTypeSymbol? encProfileType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlEncryptionProfile");
            INamedTypeSymbol? keyPolicyType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlKeyConstraintPolicy");
            INamedTypeSymbol? xmlEcCurveType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlEcCurve");
            INamedTypeSymbol? sigAlgType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlSignatureAlgorithm");
            INamedTypeSymbol? contentEncAlgType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlContentEncryptionAlgorithm");
            INamedTypeSymbol? keyMgmtAlgType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlKeyManagementAlgorithm");
            INamedTypeSymbol? tierType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlAlgorithmSecurityTier");
            INamedTypeSymbol? legacyProfilesType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.Legacy.XmlLegacyProfiles");
            INamedTypeSymbol? legacyCbcProviderType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.Legacy.XmlLegacyCbcEncryptionProvider");
            INamedTypeSymbol? legacyUrisType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.Legacy.XmlLegacyAlgorithmUris");
            INamedTypeSymbol? legacyPolicyType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.Legacy.XmlLegacyEncryptionPolicy");
            INamedTypeSymbol? xadesSigningOptsType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesSigningOptions");
            INamedTypeSymbol? xadesVerifyOptsType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesVerificationOptions");
            INamedTypeSymbol? xadesTimestampCodecType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XAdES.XadesTimestampCodec");
            INamedTypeSymbol? asicSigningOptsType = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicSigningOptions");
            INamedTypeSymbol? asicVerifyOptsType = compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicVerificationOptions");
            INamedTypeSymbol? as4SecurityProfileType = compilation.GetTypeByMetadataName("CoreXml.As4.As4SecurityProfile");
            INamedTypeSymbol? iso20022SigProfileType = compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022SignatureProfile");
            INamedTypeSymbol? smpteTrustPolicyType = compilation.GetTypeByMetadataName("CoreXml.Media.Imf.SmpteSt4302TrustPolicy");
            INamedTypeSymbol? xuaValidationOptsType = compilation.GetTypeByMetadataName("CoreXml.CoreWCF.Security.XuaSamlValidationOptions");
            INamedTypeSymbol? saml2VerifyOptsType = compilation.GetTypeByMetadataName("CoreXml.Saml2.Saml2VerificationOptions");
            INamedTypeSymbol? wsSecValidationOptsType = compilation.GetTypeByMetadataName("CoreXml.CoreWCF.Security.WsSecuritySoapValidationOptions");
            INamedTypeSymbol? soapAttachmentValidationOptsType = compilation.GetTypeByMetadataName("CoreXml.CoreWCF.Security.SoapAttachmentValidationOptions");

            // Symbol-gated startup: zero syntax actions registered when the compilation does not reference XML cryptography types.
            if (lifecycleAttrType is null &&
                sigProfileType is null &&
                encProfileType is null &&
                keyPolicyType is null &&
                xmlEcCurveType is null &&
                sigAlgType is null &&
                contentEncAlgType is null &&
                keyMgmtAlgType is null &&
                tierType is null &&
                legacyProfilesType is null &&
                legacyCbcProviderType is null &&
                legacyUrisType is null &&
                legacyPolicyType is null &&
                xadesSigningOptsType is null &&
                xadesVerifyOptsType is null &&
                xadesTimestampCodecType is null &&
                asicSigningOptsType is null &&
                asicVerifyOptsType is null &&
                as4SecurityProfileType is null &&
                iso20022SigProfileType is null &&
                smpteTrustPolicyType is null &&
                xuaValidationOptsType is null &&
                saml2VerifyOptsType is null &&
                wsSecValidationOptsType is null &&
                soapAttachmentValidationOptsType is null)
            {
                return;
            }

            INamedTypeSymbol? rsaType = compilation.GetTypeByMetadataName("System.Security.Cryptography.RSA");
            INamedTypeSymbol? ecNamedCurvesType = compilation.GetTypeByMetadataName("System.Security.Cryptography.ECCurve+NamedCurves");
            INamedTypeSymbol? providerSetType = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlCryptoProviderSet");

            var symbols = new CryptoSymbols(
                lifecycleAttrType,
                rsaType,
                ecNamedCurvesType,
                xmlEcCurveType,
                sigAlgType,
                contentEncAlgType,
                keyMgmtAlgType,
                tierType,
                sigProfileType,
                encProfileType,
                keyPolicyType,
                providerSetType,
                legacyProfilesType,
                legacyCbcProviderType,
                legacyUrisType,
                legacyPolicyType,
                xadesSigningOptsType,
                xadesVerifyOptsType,
                xadesTimestampCodecType,
                asicSigningOptsType,
                asicVerifyOptsType,
                as4SecurityProfileType,
                iso20022SigProfileType,
                smpteTrustPolicyType,
                xuaValidationOptsType,
                saml2VerifyOptsType,
                wsSecValidationOptsType,
                soapAttachmentValidationOptsType);

            var pqPresetCache = new ConcurrentDictionary<INamedTypeSymbol, string?>(SymbolEqualityComparer.Default);

            startContext.RegisterSyntaxNodeAction(
                static ctx => AnalyzeUsingDirective(ctx),
                SyntaxKind.UsingDirective);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeMemberAccess(ctx, symbols, pqPresetCache),
                SyntaxKind.SimpleMemberAccessExpression);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeInvocation(ctx, symbols, pqPresetCache),
                SyntaxKind.InvocationExpression);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeObjectCreation(ctx, symbols),
                SyntaxKind.ObjectCreationExpression,
                SyntaxKind.ImplicitObjectCreationExpression);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeObjectInitializerAssignment(ctx, symbols),
                SyntaxKind.SimpleAssignmentExpression);

            if (lifecycleAttrType is not null)
            {
                startContext.RegisterSyntaxNodeAction(
                    ctx => AnalyzeTypeReference(ctx, symbols),
                    SyntaxKind.IdentifierName,
                    SyntaxKind.GenericName);
            }
        });
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (directive.Name is null)
            return;

        string name = directive.Name.ToString();
        if (IsLegacyNamespaceName(name))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_legacyCompatDependencyRule,
                directive.Name.GetLocation(),
                name));
        }
    }

    private static void AnalyzeMemberAccess(
        SyntaxNodeAnalysisContext context,
        CryptoSymbols symbols,
        ConcurrentDictionary<INamedTypeSymbol, string?> pqPresetCache)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        bool isInvocationTarget = memberAccess.Parent is InvocationExpressionSyntax parentInvocation &&
            ReferenceEquals(parentInvocation.Expression, memberAccess);

        ISymbol? symbol = context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol;
        if (symbol is null)
            return;

        // Avoid double-reporting Foo.Bar() on both member access and invocation.
        if (isInvocationTarget && symbol is IMethodSymbol)
            return;

        bool isPropertyOrNonEnumFieldOrMethod =
            symbol is IPropertySymbol ||
            symbol is IMethodSymbol ||
            (symbol is IFieldSymbol fs && fs.ContainingType.TypeKind != TypeKind.Enum);

        if (isPropertyOrNonEnumFieldOrMethod)
        {
            if (TryGetLifecycle(symbol, symbols.LifecycleAttrType, out LifecycleInfo lifecycle))
            {
                if (lifecycle.Stage == 2)
                {
                    ReportDeprecatedLifecycle(context, symbol, memberAccess.Name.GetLocation(), lifecycle, symbols.LifecycleAttrType);
                    return;
                }

                if (lifecycle.Stage == 3 && !IsNodeInsideLegacyNamespace(memberAccess, context.SemanticModel, context.CancellationToken))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_legacyCompatDependencyRule,
                        memberAccess.Name.GetLocation(),
                        FormatSymbolDisplay(symbol)));
                }
                else if (lifecycle.Stage == 1 &&
                         symbol.IsStatic &&
                         (symbol is IPropertySymbol || symbol is IMethodSymbol))
                {
                    TryReportPostQuantumHint(context, symbol, memberAccess.Name.GetLocation(), symbols, pqPresetCache);
                }
            }
            else if (IsContainingTypeEvicted(symbol, symbols.LifecycleAttrType) &&
                     !IsNodeInsideLegacyNamespace(memberAccess, context.SemanticModel, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_legacyCompatDependencyRule,
                    memberAccess.Name.GetLocation(),
                    FormatSymbolDisplay(symbol)));
            }
            else if (symbol.ContainingType is not null &&
                     symbol.IsStatic &&
                     (symbol is IPropertySymbol || symbol is IMethodSymbol))
            {
                TryReportPostQuantumHint(context, symbol, memberAccess.Name.GetLocation(), symbols, pqPresetCache);
            }
        }

        // CXML9002: P-256 curve references
        if (symbols.XmlEcCurveType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.XmlEcCurveType))
        {
            if (string.Equals(symbol.Name, "NistP256", StringComparison.Ordinal))
            {
                ReportReplaceMember(
                    context,
                    s_keyBelowStrictFloorRule,
                    memberAccess.Name.GetLocation(),
                    "NistP384",
                    "Elliptic curve 'XmlEcCurve.NistP256' is below the strict classical P-384 floor; migrate to 'XmlEcCurve.NistP384'");
            }
            return;
        }

        if (symbols.EcNamedCurvesType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.EcNamedCurvesType) &&
            string.Equals(symbol.Name, "nistP256", StringComparison.Ordinal) &&
            FileReferencesXmlCrypto(memberAccess.SyntaxTree, context.CancellationToken))
        {
            ReportReplaceMember(
                context,
                s_keyBelowStrictFloorRule,
                memberAccess.Name.GetLocation(),
                "nistP384",
                "Elliptic curve 'ECCurve.NamedCurves.nistP256' is below the strict classical P-384 floor; migrate to 'nistP384'");
            return;
        }

        // CXML9003 / CXML9005 / CXML9007 on enum fields (excluding XmlEcCurve handled above)
        if (symbol is IFieldSymbol enumField && enumField.ContainingType.TypeKind == TypeKind.Enum)
        {
            if (TryAnalyzeEnumField(context, enumField, memberAccess.Name.GetLocation(), symbols))
                return;
        }

        // CXML9004: LegacyCompat security tier reference (skip inside [XmlAlgorithmLifecycle] attribute declarations themselves)
        if (symbols.TierType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.TierType) &&
            string.Equals(symbol.Name, "LegacyCompat", StringComparison.Ordinal))
        {
            if (!IsInsideLifecycleAttribute(memberAccess, context.SemanticModel, symbols.LifecycleAttrType, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_legacyCompatDependencyRule,
                    memberAccess.Name.GetLocation(),
                    "XmlAlgorithmSecurityTier.LegacyCompat"));
            }
            return;
        }

        // CXML9006: Unauthenticated legacy AES-CBC member access without outer-signature guard
        bool isLegacyCbcMember =
            (symbols.LegacyProfilesType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.LegacyProfilesType) &&
             symbol.Name is "LegacyAes256CbcRsa15Encryption" or "CarequalityAes256CbcRsa15Encryption") ||
            (symbols.LegacyCbcProviderType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.LegacyCbcProviderType) &&
             symbol.Name is "Default" or "Aes256Only") ||
            (symbols.LegacyUrisType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, symbols.LegacyUrisType) &&
             symbol.Name is "Aes256Cbc" or "Aes128Cbc");
        if (isLegacyCbcMember &&
            !IsGuardedByOuterSignatureCheck(memberAccess, context.SemanticModel, symbols.LegacyPolicyType, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                memberAccess.Name.GetLocation(),
                $"{symbol.ContainingType!.Name}.{symbol.Name}"));
        }
    }

    private static bool TryAnalyzeEnumField(
        SyntaxNodeAnalysisContext context,
        IFieldSymbol enumField,
        Location location,
        CryptoSymbols symbols)
    {
        if (TryGetLifecycle(enumField, symbols.LifecycleAttrType, out LifecycleInfo lifecycle))
        {
            if (lifecycle.Stage == 2)
            {
                if (IsInLegacyNamespace(enumField) || IsContainingTypeEvicted(enumField, symbols.LifecycleAttrType))
                {
                    ReportDeprecatedLegacyApi(context, enumField, location, lifecycle);
                }
                else
                {
                    string display = $"{enumField.ContainingType.Name}.{enumField.Name}";
                    string replacementDisplay = lifecycle.Replacement is not null
                        ? $"{enumField.ContainingType.Name}.{lifecycle.Replacement}"
                        : "a stronger algorithm";
                    if (IsModernClassicalAlgorithm(enumField, symbols))
                    {
                        string msg = $"Algorithm '{display}' is NIST SP 800-52r2 interoperable; consider migrating to '{replacementDisplay}' for strict-classical or post-quantum governance";
                        if (lifecycle.Replacement is not null)
                        {
                            ReportReplaceMember(
                                context,
                                s_postQuantumPresetAvailableRule,
                                location,
                                lifecycle.Replacement,
                                msg);
                        }
                        else
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_postQuantumPresetAvailableRule,
                                location,
                                msg));
                        }
                    }
                    else if (lifecycle.Replacement is not null)
                    {
                        ReportReplaceMember(
                            context,
                            s_deprecatedAlgorithmRule,
                            location,
                            lifecycle.Replacement,
                            display,
                            replacementDisplay);
                    }
                    else
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_deprecatedAlgorithmRule,
                            location,
                            display,
                            replacementDisplay));
                    }
                }

                return true;
            }

            if (lifecycle.Stage == 1 &&
                lifecycle.Replacement is not null &&
                symbols.SigAlgType is not null &&
                SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.SigAlgType))
            {
                ReportReplaceMember(
                    context,
                    s_preferPssOverPkcs1Rule,
                    location,
                    lifecycle.Replacement,
                    $"XmlSignatureAlgorithm.{enumField.Name}",
                    $"XmlSignatureAlgorithm.{lifecycle.Replacement}");
                return true;
            }

            return false;
        }

        // Fallback metadata rules when [XmlAlgorithmLifecycle] is absent (older metadata).
        if (symbols.SigAlgType is not null && SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.SigAlgType))
        {
            if (string.Equals(enumField.Name, "EcdsaSha256", StringComparison.Ordinal))
            {
                ReportReplaceMember(
                    context,
                    s_postQuantumPresetAvailableRule,
                    location,
                    "EcdsaSha384",
                    "Algorithm 'XmlSignatureAlgorithm.EcdsaSha256' is NIST SP 800-52r2 interoperable; consider migrating to 'XmlSignatureAlgorithm.EcdsaSha384' for strict-classical or post-quantum governance");
                return true;
            }

            string? pssReplacement = enumField.Name switch
            {
                "RsaSha256" => "RsaPssSha384",
                "RsaSha384" => "RsaPssSha384",
                "RsaSha512" => "RsaPssSha512",
                _ => null,
            };
            if (pssReplacement is not null)
            {
                ReportReplaceMember(
                    context,
                    s_preferPssOverPkcs1Rule,
                    location,
                    pssReplacement,
                    $"XmlSignatureAlgorithm.{enumField.Name}",
                    $"XmlSignatureAlgorithm.{pssReplacement}");
                return true;
            }
        }

        if (symbols.ContentEncAlgType is not null &&
            SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.ContentEncAlgType) &&
            string.Equals(enumField.Name, "Aes128Gcm", StringComparison.Ordinal))
        {
            ReportReplaceMember(
                context,
                s_postQuantumPresetAvailableRule,
                location,
                "Aes256Gcm",
                "Algorithm 'XmlContentEncryptionAlgorithm.Aes128Gcm' is NIST SP 800-52r2 interoperable; consider migrating to 'XmlContentEncryptionAlgorithm.Aes256Gcm' for strict-classical or post-quantum governance");
            return true;
        }

        if (symbols.KeyMgmtAlgType is not null &&
            SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.KeyMgmtAlgType) &&
            enumField.Name is "EcdhEsHkdfSha256Aes128KeyWrap" or "EcdhEsHkdfSha256Aes256KeyWrap")
        {
            ReportReplaceMember(
                context,
                s_deprecatedAlgorithmRule,
                location,
                "EcdhEsHkdfSha384Aes256KeyWrap",
                $"XmlKeyManagementAlgorithm.{enumField.Name}",
                "XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap");
            return true;
        }

        return false;
    }

    private static void AnalyzeInvocation(
        SyntaxNodeAnalysisContext context,
        CryptoSymbols symbols,
        ConcurrentDictionary<INamedTypeSymbol, string?> pqPresetCache)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol invokedMethod)
            return;

        Location diagLoc = invocation.Expression is MemberAccessExpressionSyntax ma
            ? ma.Name.GetLocation()
            : invocation.Expression.GetLocation();

        // CXML9001 / CXML9007 / CXML9004 / CXML9008 on invoked methods
        if (TryGetLifecycle(invokedMethod, symbols.LifecycleAttrType, out LifecycleInfo lifecycle))
        {
            if (lifecycle.Stage == 2)
            {
                ReportDeprecatedLifecycle(context, invokedMethod, diagLoc, lifecycle, symbols.LifecycleAttrType);
            }
            else if (lifecycle.Stage == 3)
            {
                if (!IsNodeInsideLegacyNamespace(invocation, context.SemanticModel, context.CancellationToken))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_legacyCompatDependencyRule,
                        diagLoc,
                        FormatSymbolDisplay(invokedMethod)));
                }
            }
            else if (lifecycle.Stage == 1 && invokedMethod.IsStatic)
            {
                TryReportPostQuantumHint(context, invokedMethod, diagLoc, symbols, pqPresetCache);
            }
        }
        else if (IsContainingTypeEvicted(invokedMethod, symbols.LifecycleAttrType) &&
                 !IsNodeInsideLegacyNamespace(invocation, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_legacyCompatDependencyRule,
                diagLoc,
                FormatSymbolDisplay(invokedMethod)));
        }
        else if (invokedMethod.IsStatic)
        {
            TryReportPostQuantumHint(context, invokedMethod, diagLoc, symbols, pqPresetCache);
        }

        // CXML9009: Evicted legacy algorithm URIs passed to provider-attachment methods outside Legacy
        if (IsProviderAttachmentMethod(invokedMethod, symbols) &&
            !IsNodeInsideLegacyNamespace(invocation, context.SemanticModel, context.CancellationToken))
        {
            InspectArgumentsForEvictedUris(context, invocation.ArgumentList);
        }

        // CXML9006: XmlLegacyProfiles.{WithLegacyAesCbcRsa15, CreateLegacyEncryptionProviderSet}
        if (symbols.LegacyProfilesType is not null &&
            SymbolEqualityComparer.Default.Equals(invokedMethod.ContainingType, symbols.LegacyProfilesType) &&
            invokedMethod.Name is "WithLegacyAesCbcRsa15" or "CreateLegacyEncryptionProviderSet" &&
            !IsGuardedByOuterSignatureCheck(invocation, context.SemanticModel, symbols.LegacyPolicyType, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                diagLoc,
                $"XmlLegacyProfiles.{invokedMethod.Name}"));
            return;
        }

        // CXML9002: Factory methods taking minimumRsaKeySizeBits
        if (IsRsaKeyFloorInvocationTarget(invokedMethod, symbols))
        {
            AnalyzeMinimumRsaKeySizeArguments(context, invocation.ArgumentList, invokedMethod);
            return;
        }

        // CXML9002: RSA.Create(< 3072) inside files referencing XML crypto namespaces
        if (symbols.RsaType is null || !FileReferencesXmlCrypto(invocation.SyntaxTree, context.CancellationToken))
            return;

        if (!SymbolEqualityComparer.Default.Equals(invokedMethod.ContainingType, symbols.RsaType) ||
            !string.Equals(invokedMethod.Name, "Create", StringComparison.Ordinal) ||
            invocation.ArgumentList.Arguments.Count != 1)
        {
            return;
        }

        ExpressionSyntax argExpr = invocation.ArgumentList.Arguments[0].Expression;
        Optional<object?> constant = context.SemanticModel.GetConstantValue(argExpr, context.CancellationToken);
        if (constant is { HasValue: true, Value: int keyBits } && keyBits < 3072)
        {
            var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            props.Add(FixKindProperty, FixKindRaiseRsaLiteral);
            props.Add(ReplacementNameProperty, "3072");

            context.ReportDiagnostic(Diagnostic.Create(
                s_keyBelowStrictFloorRule,
                argExpr.GetLocation(),
                props.ToImmutable(),
                $"RSA key size {keyBits.ToString(CultureInfo.InvariantCulture)} bits is below the strict classical 3072-bit floor; raise to 3072 bits or higher"));
        }
    }

    private static void AnalyzeObjectCreation(SyntaxNodeAnalysisContext context, CryptoSymbols symbols)
    {
        var creation = (BaseObjectCreationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(creation, context.CancellationToken).Symbol is not IMethodSymbol ctor)
            return;

        INamedTypeSymbol? type = ctor.ContainingType;
        Location typeLoc = creation is ObjectCreationExpressionSyntax explicitCreation
            ? explicitCreation.Type.GetLocation()
            : creation.GetLocation();

        bool isImplicitCreation = creation is ImplicitObjectCreationExpressionSyntax;
        bool skipImplicitDeprecated = isImplicitCreation &&
            HasEnclosingExplicitTypeSyntax((ImplicitObjectCreationExpressionSyntax)creation);
        bool emitDeprecatedCodeFix = !isImplicitCreation &&
            creation is ObjectCreationExpressionSyntax explicitOc &&
            explicitOc.Type is IdentifierNameSyntax;

        // CXML9001 / CXML9007 / CXML9004 on constructed type or constructor
        if (TryGetLifecycle(ctor, symbols.LifecycleAttrType, out LifecycleInfo ctorLifecycle))
        {
            if (ctorLifecycle.Stage == 2)
            {
                bool skipForDeprecatedType = skipImplicitDeprecated &&
                    type is not null &&
                    TryGetLifecycle(type, symbols.LifecycleAttrType, out LifecycleInfo typeLc) &&
                    typeLc.Stage == 2;
                if (!skipForDeprecatedType)
                {
                    ReportDeprecatedLifecycle(context, ctor, typeLoc, ctorLifecycle, symbols.LifecycleAttrType, emitCodeFix: emitDeprecatedCodeFix);
                }
            }
            else if (ctorLifecycle.Stage == 3 && !IsNodeInsideLegacyNamespace(creation, context.SemanticModel, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_legacyCompatDependencyRule,
                    typeLoc,
                    FormatSymbolDisplay(type)));
            }
        }
        else if (type is not null && TryGetLifecycle(type, symbols.LifecycleAttrType, out LifecycleInfo typeLifecycle))
        {
            if (typeLifecycle.Stage == 2)
            {
                if (!skipImplicitDeprecated)
                {
                    ReportDeprecatedLifecycle(context, type, typeLoc, typeLifecycle, symbols.LifecycleAttrType, emitCodeFix: emitDeprecatedCodeFix);
                }
            }
            else if (typeLifecycle.Stage == 3 && !IsNodeInsideLegacyNamespace(creation, context.SemanticModel, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_legacyCompatDependencyRule,
                    typeLoc,
                    FormatSymbolDisplay(type)));
            }
        }

        // CXML9009: Evicted legacy algorithm URIs passed to profile/provider-set constructors outside Legacy
        if (creation.ArgumentList is not null &&
            (SymbolEqualityComparer.Default.Equals(type, symbols.SigProfileType) ||
             SymbolEqualityComparer.Default.Equals(type, symbols.EncProfileType) ||
             SymbolEqualityComparer.Default.Equals(type, symbols.ProviderSetType)) &&
            !IsNodeInsideLegacyNamespace(creation, context.SemanticModel, context.CancellationToken))
        {
            InspectArgumentsForEvictedUris(context, creation.ArgumentList);
        }

        // CXML9002: minimumRsaKeySizeBits < 3072 on profile/options constructors
        if (creation.ArgumentList is not null && IsRsaKeyFloorType(type, symbols))
        {
            AnalyzeMinimumRsaKeySizeArguments(context, creation.ArgumentList, ctor);
        }

        // CXML9006: new XmlLegacyCbcEncryptionProvider(...) without outer-signature guard
        if (symbols.LegacyCbcProviderType is not null &&
            SymbolEqualityComparer.Default.Equals(type, symbols.LegacyCbcProviderType) &&
            !IsGuardedByOuterSignatureCheck(creation, context.SemanticModel, symbols.LegacyPolicyType, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                creation.GetLocation(),
                "new XmlLegacyCbcEncryptionProvider(...)"));
        }

        // CXML9001: Flag omitted (or explicit null) Stage-2 profile defaults on security validation options
        CheckImplicitStage2ProfileDefault(context, creation, type, typeLoc, symbols);
    }

    private static void CheckImplicitStage2ProfileDefault(
        SyntaxNodeAnalysisContext context,
        BaseObjectCreationExpressionSyntax creation,
        INamedTypeSymbol? type,
        Location typeLoc,
        CryptoSymbols symbols)
    {
        if (type is null)
            return;

        string propertyName;
        string implicitDefault;
        string replacementExpr;
        string requiredNamespace;
        bool nullFallsBackToDefault;
        bool isModernClassicalAdvisory = false;

        if (symbols.XuaValidationOptsType is not null && SymbolEqualityComparer.Default.Equals(type, symbols.XuaValidationOptsType))
        {
            propertyName = "SignatureProfile";
            implicitDefault = "XmlSignatureProfile.Saml2EnvelopedRsaSha256V1";
            replacementExpr = "XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1";
            requiredNamespace = "CoreXml.Cryptography";
            nullFallsBackToDefault = true;
        }
        else if (symbols.Saml2VerifyOptsType is not null && SymbolEqualityComparer.Default.Equals(type, symbols.Saml2VerifyOptsType))
        {
            propertyName = "SignatureProfile";
            implicitDefault = "Saml2SignatureProfiles.ModernV1";
            replacementExpr = "Saml2SignatureProfiles.StrictClassicalV1";
            requiredNamespace = "CoreXml.Saml2";
            nullFallsBackToDefault = false;
            isModernClassicalAdvisory = true;
        }
        else if (symbols.WsSecValidationOptsType is not null && SymbolEqualityComparer.Default.Equals(type, symbols.WsSecValidationOptsType))
        {
            propertyName = "Profile";
            implicitDefault = "WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1";
            replacementExpr = "WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1";
            requiredNamespace = "CoreXml.CoreWCF.Security";
            nullFallsBackToDefault = false;
        }
        else if (symbols.SoapAttachmentValidationOptsType is not null && SymbolEqualityComparer.Default.Equals(type, symbols.SoapAttachmentValidationOptsType))
        {
            propertyName = "Profile";
            implicitDefault = "SoapAttachmentSecurityProfile.MtomXopBinarySignedV1";
            replacementExpr = "SoapAttachmentSecurityProfile.MtomXopBinarySignedStrictClassicalV1";
            requiredNamespace = "CoreXml.CoreWCF.Security";
            nullFallsBackToDefault = false;
        }
        else
        {
            return;
        }

        AssignmentExpressionSyntax? profileAssignment = null;
        if (creation.Initializer is not null && creation.Initializer.IsKind(SyntaxKind.ObjectInitializerExpression))
        {
            foreach (ExpressionSyntax expr in creation.Initializer.Expressions)
            {
                if (expr is AssignmentExpressionSyntax { Left: IdentifierNameSyntax leftId } assign &&
                    string.Equals(leftId.Identifier.ValueText, propertyName, StringComparison.Ordinal))
                {
                    profileAssignment = assign;
                    break;
                }
            }
        }

        Location? reportLocation = null;
        if (profileAssignment is null)
        {
            reportLocation = typeLoc;
        }
        else if (nullFallsBackToDefault)
        {
            Optional<object?> val = context.SemanticModel.GetConstantValue(profileAssignment.Right, context.CancellationToken);
            if (val is { HasValue: true, Value: null })
                reportLocation = profileAssignment.GetLocation();
        }

        if (reportLocation is null)
            return;

        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props.Add(FixKindProperty, FixKindAddProfileInitializer);
        props.Add(ProfilePropertyNameProperty, propertyName);
        props.Add(ReplacementNameProperty, replacementExpr);
        props.Add(RequiredNamespaceProperty, requiredNamespace);

        if (isModernClassicalAdvisory)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_postQuantumPresetAvailableRule,
                reportLocation,
                props.ToImmutable(),
                $"{type.Name} defaults to modern classical preset '{implicitDefault}'; consider setting '{propertyName} = {replacementExpr}' for strict-classical or post-quantum governance"));
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            s_deprecatedProfileRule,
            reportLocation,
            props.ToImmutable(),
            $"{type.Name} (implicit {implicitDefault})",
            $"{propertyName} = {replacementExpr}",
            " (target eviction: 2.0)"));
    }

    private static void AnalyzeObjectInitializerAssignment(SyntaxNodeAnalysisContext context, CryptoSymbols symbols)
    {
        var assignment = (AssignmentExpressionSyntax)context.Node;
        if (assignment.Parent is not InitializerExpressionSyntax initializer ||
            !initializer.IsKind(SyntaxKind.ObjectInitializerExpression) ||
            initializer.Parent is not BaseObjectCreationExpressionSyntax creation)
        {
            return;
        }

        if (assignment.Left is not IdentifierNameSyntax leftId)
            return;

        if (symbols.LifecycleAttrType is not null &&
            context.SemanticModel.GetSymbolInfo(leftId, context.CancellationToken).Symbol is ISymbol memberSymbol &&
            (memberSymbol is IPropertySymbol || (memberSymbol is IFieldSymbol fieldSym && fieldSym.ContainingType.TypeKind != TypeKind.Enum)))
        {
            bool hasMemberLifecycle = TryGetLifecycle(memberSymbol, symbols.LifecycleAttrType, out LifecycleInfo memberLifecycle);
            if (hasMemberLifecycle && memberLifecycle.Stage == 2)
            {
                ReportDeprecatedLifecycle(context, memberSymbol, leftId.GetLocation(), memberLifecycle, symbols.LifecycleAttrType);
            }
            else if (((hasMemberLifecycle && memberLifecycle.Stage == 3) ||
                      IsContainingTypeEvicted(memberSymbol, symbols.LifecycleAttrType)) &&
                     !IsNodeInsideLegacyNamespace(assignment, context.SemanticModel, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_legacyCompatDependencyRule,
                    leftId.GetLocation(),
                    FormatSymbolDisplay(memberSymbol)));
            }
        }

        if (!string.Equals(leftId.Identifier.ValueText, "MinimumRsaKeySizeBits", StringComparison.Ordinal))
        {
            return;
        }

        if (context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type is not INamedTypeSymbol targetType ||
            !IsRsaKeyFloorType(targetType, symbols))
        {
            return;
        }

        Optional<object?> constant = context.SemanticModel.GetConstantValue(assignment.Right, context.CancellationToken);
        if (constant is { HasValue: true, Value: int bits } && bits < 3072)
        {
            var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            props.Add(FixKindProperty, FixKindRaiseRsaLiteral);
            props.Add(ReplacementNameProperty, "3072");
            context.ReportDiagnostic(Diagnostic.Create(
                s_keyBelowStrictFloorRule,
                assignment.Right.GetLocation(),
                props.ToImmutable(),
                $"MinimumRsaKeySizeBits ({bits.ToString(CultureInfo.InvariantCulture)}) is below the strict classical 3072-bit floor; raise to 3072"));
        }
    }

    private static void AnalyzeTypeReference(SyntaxNodeAnalysisContext context, CryptoSymbols symbols)
    {
        var nameNode = (SimpleNameSyntax)context.Node;
        if (!IsStandaloneTypeReference(nameNode))
            return;

        if (context.SemanticModel.GetSymbolInfo(nameNode, context.CancellationToken).Symbol is not INamedTypeSymbol namedType)
            return;

        if (!TryGetLifecycle(namedType, symbols.LifecycleAttrType, out LifecycleInfo lifecycle) || lifecycle.Stage != 2)
            return;

        ReportDeprecatedLifecycle(context, namedType, nameNode.GetLocation(), lifecycle, symbols.LifecycleAttrType);
    }

    private static bool IsStandaloneTypeReference(SimpleNameSyntax node)
    {
        SyntaxNode effective = node;
        if (node.Parent is QualifiedNameSyntax qualified)
        {
            if (!ReferenceEquals(qualified.Right, node))
                return false;
            effective = qualified;
        }
        else if (node.Parent is AliasQualifiedNameSyntax aliasQualified)
        {
            if (!ReferenceEquals(aliasQualified.Name, node))
                return false;
            effective = aliasQualified;
        }

        SyntaxNode? parent = effective.Parent;
        if (parent is null)
            return false;

        if (parent is ObjectCreationExpressionSyntax oc && ReferenceEquals(oc.Type, effective))
            return false;

        return parent switch
        {
            TypeOfExpressionSyntax => true,
            SizeOfExpressionSyntax => true,
            DefaultExpressionSyntax => true,
            CastExpressionSyntax cast when ReferenceEquals(cast.Type, effective) => true,
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AsExpression) || bin.IsKind(SyntaxKind.IsExpression) => ReferenceEquals(bin.Right, effective),
            DeclarationPatternSyntax pattern when ReferenceEquals(pattern.Type, effective) => true,
            TypePatternSyntax => true,
            VariableDeclarationSyntax varDecl when ReferenceEquals(varDecl.Type, effective) => true,
            ParameterSyntax param when ReferenceEquals(param.Type, effective) => true,
            PropertyDeclarationSyntax prop when ReferenceEquals(prop.Type, effective) => true,
            EventDeclarationSyntax evt when ReferenceEquals(evt.Type, effective) => true,
            MethodDeclarationSyntax method when ReferenceEquals(method.ReturnType, effective) => true,
            LocalFunctionStatementSyntax localFn when ReferenceEquals(localFn.ReturnType, effective) => true,
            DelegateDeclarationSyntax del when ReferenceEquals(del.ReturnType, effective) => true,
            BaseTypeSyntax => true,
            TypeArgumentListSyntax => true,
            ArrayTypeSyntax arr when ReferenceEquals(arr.ElementType, effective) => true,
            NullableTypeSyntax nullable when ReferenceEquals(nullable.ElementType, effective) => true,
            TupleElementSyntax tuple when ReferenceEquals(tuple.Type, effective) => true,
            RefTypeSyntax => true,
            TypeConstraintSyntax => true,
            ConversionOperatorDeclarationSyntax conv when ReferenceEquals(conv.Type, effective) => true,
            OperatorDeclarationSyntax op when ReferenceEquals(op.ReturnType, effective) => true,
            _ => false,
        };
    }

    private static void AnalyzeMinimumRsaKeySizeArguments(
        SyntaxNodeAnalysisContext context,
        ArgumentListSyntax argList,
        IMethodSymbol method)
    {
        for (int i = 0; i < argList.Arguments.Count; i++)
        {
            ArgumentSyntax arg = argList.Arguments[i];
            string? paramName = arg.NameColon?.Name.Identifier.ValueText;
            if (paramName is null && i < method.Parameters.Length)
                paramName = method.Parameters[i].Name;
            if (!string.Equals(paramName, "minimumRsaKeySizeBits", StringComparison.Ordinal))
                continue;

            Optional<object?> constant = context.SemanticModel.GetConstantValue(arg.Expression, context.CancellationToken);
            if (constant is { HasValue: true, Value: int bits } && bits < 3072)
            {
                var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props.Add(FixKindProperty, FixKindRaiseRsaLiteral);
                props.Add(ReplacementNameProperty, "3072");
                context.ReportDiagnostic(Diagnostic.Create(
                    s_keyBelowStrictFloorRule,
                    arg.Expression.GetLocation(),
                    props.ToImmutable(),
                    $"minimumRsaKeySizeBits ({bits.ToString(CultureInfo.InvariantCulture)}) is below the strict classical 3072-bit floor; raise to 3072"));
            }
        }
    }

    private static void InspectArgumentsForEvictedUris(SyntaxNodeAnalysisContext context, ArgumentListSyntax argList)
    {
        foreach (ArgumentSyntax arg in argList.Arguments)
        {
            InspectExpressionForEvictedUris(context, arg.Expression);
        }
    }

    private static void InspectExpressionForEvictedUris(SyntaxNodeAnalysisContext context, ExpressionSyntax expression)
    {
        switch (expression)
        {
            case CollectionExpressionSyntax collection:
                foreach (CollectionElementSyntax element in collection.Elements)
                {
                    if (element is ExpressionElementSyntax exprElement)
                        InspectExpressionForEvictedUris(context, exprElement.Expression);
                    else if (element is SpreadElementSyntax spreadElement)
                        InspectExpressionForEvictedUris(context, spreadElement.Expression);
                }
                return;

            case BaseObjectCreationExpressionSyntax objCreation when objCreation.Initializer is not null:
                foreach (ExpressionSyntax item in objCreation.Initializer.Expressions)
                    InspectExpressionForEvictedUris(context, item);
                return;

            case ArrayCreationExpressionSyntax arrayCreation when arrayCreation.Initializer is not null:
                foreach (ExpressionSyntax item in arrayCreation.Initializer.Expressions)
                    InspectExpressionForEvictedUris(context, item);
                return;

            case ImplicitArrayCreationExpressionSyntax implicitArray:
                foreach (ExpressionSyntax item in implicitArray.Initializer.Expressions)
                    InspectExpressionForEvictedUris(context, item);
                return;

            case InitializerExpressionSyntax initializer:
                foreach (ExpressionSyntax item in initializer.Expressions)
                    InspectExpressionForEvictedUris(context, item);
                return;

            case CastExpressionSyntax cast:
                InspectExpressionForEvictedUris(context, cast.Expression);
                return;

            case ParenthesizedExpressionSyntax parenthesized:
                InspectExpressionForEvictedUris(context, parenthesized.Expression);
                return;
        }

        Optional<object?> constant = context.SemanticModel.GetConstantValue(expression, context.CancellationToken);
        if (constant is { HasValue: true, Value: string uri } && IsEvictedAlgorithmUri(uri))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unquarantinedEvictedUriRule,
                expression.GetLocation(),
                uri));
        }
    }

    private static bool IsEvictedAlgorithmUri(string uri)
    {
        if (string.IsNullOrEmpty(uri))
            return false;

        foreach (string evicted in s_evictedAlgorithmUris)
        {
            if (string.Equals(uri, evicted, StringComparison.OrdinalIgnoreCase) ||
                uri.EndsWith(evicted, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProviderAttachmentMethod(IMethodSymbol method, CryptoSymbols symbols)
    {
        INamedTypeSymbol? containingType = method.ContainingType;
        if (containingType is null)
            return false;

        if (string.Equals(method.Name, "WithCryptoProviders", StringComparison.Ordinal))
        {
            return SymbolEqualityComparer.Default.Equals(containingType, symbols.SigProfileType) ||
                   SymbolEqualityComparer.Default.Equals(containingType, symbols.EncProfileType);
        }

        if (method.Name is "WithSignatureProvider" or "WithDigestProvider" or "WithKeyManagementProvider" or "WithContentEncryptionProvider")
        {
            return SymbolEqualityComparer.Default.Equals(containingType, symbols.ProviderSetType);
        }

        return false;
    }

    private static bool IsRsaKeyFloorType(INamedTypeSymbol? type, CryptoSymbols symbols)
    {
        if (type is null)
            return false;

        return SymbolEqualityComparer.Default.Equals(type, symbols.SigProfileType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.EncProfileType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.KeyPolicyType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.XadesSigningOptsType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.XadesVerifyOptsType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.AsicSigningOptsType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.AsicVerifyOptsType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.As4SecurityProfileType) ||
               SymbolEqualityComparer.Default.Equals(type, symbols.SmpteTrustPolicyType);
    }

    private static bool IsRsaKeyFloorInvocationTarget(IMethodSymbol method, CryptoSymbols symbols)
    {
        INamedTypeSymbol? type = method.ContainingType;
        if (type is null)
            return false;

        return (SymbolEqualityComparer.Default.Equals(type, symbols.XadesTimestampCodecType) &&
                string.Equals(method.Name, "ParseAndValidateTimestampToken", StringComparison.Ordinal)) ||
               (SymbolEqualityComparer.Default.Equals(type, symbols.Iso20022SigProfileType) &&
                string.Equals(method.Name, "Create", StringComparison.Ordinal)) ||
               (SymbolEqualityComparer.Default.Equals(type, symbols.SmpteTrustPolicyType) &&
                string.Equals(method.Name, "CreateStrictClassical", StringComparison.Ordinal));
    }

    private static void TryReportPostQuantumHint(
        SyntaxNodeAnalysisContext context,
        ISymbol symbol,
        Location location,
        CryptoSymbols symbols,
        ConcurrentDictionary<INamedTypeSymbol, string?> pqPresetCache)
    {
        if (!symbol.IsStatic || symbol.ContainingType is not INamedTypeSymbol containingType)
            return;

        if (IsInLegacyNamespace(symbol) || IsPostQuantumOrTransitionName(symbol.Name))
            return;

        if (symbol is IMethodSymbol factory &&
            SymbolEqualityComparer.Default.Equals(containingType, symbols.Iso20022SigProfileType) &&
            string.Equals(factory.Name, "Create", StringComparison.Ordinal))
        {
            return;
        }

        // Restrict hints to preset-returning static properties/methods (e.g., returning T, XmlSignatureProfile, or XmlEncryptionProfile).
        ITypeSymbol? memberType = symbol switch
        {
            IPropertySymbol prop => prop.Type,
            IMethodSymbol method when method.MethodKind == MethodKind.Ordinary => method.ReturnType,
            _ => null,
        };
        if (memberType is null ||
            (!SymbolEqualityComparer.Default.Equals(memberType, containingType) &&
             !SymbolEqualityComparer.Default.Equals(memberType, symbols.SigProfileType) &&
             !SymbolEqualityComparer.Default.Equals(memberType, symbols.EncProfileType)))
        {
            return;
        }

        string? pqPreset = pqPresetCache.GetOrAdd(containingType, static type => FindPreferredPostQuantumPreset(type));
        if (pqPreset is null)
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            s_postQuantumPresetAvailableRule,
            location,
            $"Active classical preset '{symbol.Name}' has a post-quantum or transition preset available on '{containingType.Name}' (for example, '{pqPreset}')"));
    }

    private static string? FindPreferredPostQuantumPreset(INamedTypeSymbol type)
    {
        string? transitionMatch = null;
        string? pqMatch = null;
        string? cnsaMatch = null;
        string? createCnsaMatch = null;

        foreach (ISymbol member in type.GetMembers())
        {
            if (!member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (member is not IPropertySymbol && !(member is IMethodSymbol m && m.MethodKind == MethodKind.Ordinary))
                continue;

            string name = member.Name;
            if (name.StartsWith("TransitionPostQuantumStrictClassical", StringComparison.Ordinal))
            {
                if (transitionMatch is null || string.CompareOrdinal(name, transitionMatch) < 0)
                    transitionMatch = name;
            }
            else if (name.StartsWith("PostQuantum", StringComparison.Ordinal))
            {
                if (pqMatch is null || string.CompareOrdinal(name, pqMatch) < 0)
                    pqMatch = name;
            }
            else if (name.StartsWith("Cnsa20", StringComparison.Ordinal))
            {
                if (cnsaMatch is null || string.CompareOrdinal(name, cnsaMatch) < 0)
                    cnsaMatch = name;
            }
            else if (name.StartsWith("CreateCnsa20", StringComparison.Ordinal))
            {
                if (createCnsaMatch is null || string.CompareOrdinal(name, createCnsaMatch) < 0)
                    createCnsaMatch = name;
            }
        }

        return transitionMatch ?? pqMatch ?? cnsaMatch ?? createCnsaMatch;
    }

    private static bool IsPostQuantumOrTransitionName(string name) =>
        name.IndexOf("PostQuantum", StringComparison.Ordinal) >= 0 ||
        name.IndexOf("Cnsa20", StringComparison.Ordinal) >= 0;

    private static bool HasEnclosingExplicitTypeSyntax(ImplicitObjectCreationExpressionSyntax creation)
    {
        return creation.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax varDecl } } => !varDecl.Type.IsVar,
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax } or EqualsValueClauseSyntax { Parent: ParameterSyntax } or ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax } or ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax } or ArrowExpressionClauseSyntax { Parent: LocalFunctionStatementSyntax } => true,
            _ => false,
        };
    }

    private static void ReportDeprecatedLifecycle(
        SyntaxNodeAnalysisContext context,
        ISymbol symbol,
        Location location,
        LifecycleInfo lifecycle,
        INamedTypeSymbol? lifecycleAttrType,
        bool emitCodeFix = true)
    {
        if (IsInLegacyNamespace(symbol) || IsContainingTypeEvicted(symbol, lifecycleAttrType))
        {
            ReportDeprecatedLegacyApi(context, symbol, location, lifecycle, emitCodeFix);
            return;
        }

        if (IsModernClassicalPreset(symbol))
        {
            var advisoryProps = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            if (emitCodeFix && lifecycle.Replacement is not null)
            {
                advisoryProps.Add(FixKindProperty, FixKindReplaceMember);
                advisoryProps.Add(ReplacementNameProperty, lifecycle.Replacement);
            }

            string target = lifecycle.Replacement ?? "a strict classical preset";
            context.ReportDiagnostic(Diagnostic.Create(
                s_postQuantumPresetAvailableRule,
                location,
                advisoryProps.ToImmutable(),
                $"Modern classical preset '{symbol.Name}' is NIST SP 800-52r2 interoperable; consider migrating to '{target}' (or a post-quantum preset) for strict-classical or post-quantum governance"));
            return;
        }

        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        if (emitCodeFix && lifecycle.Replacement is not null)
        {
            props.Add(FixKindProperty, FixKindReplaceMember);
            props.Add(ReplacementNameProperty, lifecycle.Replacement);
        }

        if (emitCodeFix && lifecycle.LegacyMirror is not null)
        {
            props.Add(LegacyMirrorProperty, lifecycle.LegacyMirror);
        }

        string evictionSuffix = lifecycle.TargetEvictionVersion is not null
            ? $" (target eviction: {lifecycle.TargetEvictionVersion})"
            : string.Empty;

        context.ReportDiagnostic(Diagnostic.Create(
            s_deprecatedProfileRule,
            location,
            props.ToImmutable(),
            symbol.Name,
            lifecycle.Replacement ?? "a strict classical preset",
            evictionSuffix));
    }

    private static void ReportDeprecatedLegacyApi(
        SyntaxNodeAnalysisContext context,
        ISymbol symbol,
        Location location,
        LifecycleInfo lifecycle,
        bool emitCodeFix = true)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        if (emitCodeFix && lifecycle.Replacement is not null)
        {
            props.Add(FixKindProperty, FixKindReplaceMember);
            props.Add(ReplacementNameProperty, lifecycle.Replacement);
        }

        string evictionSuffix = lifecycle.TargetEvictionVersion is not null
            ? $" (target eviction: {lifecycle.TargetEvictionVersion})"
            : string.Empty;

        context.ReportDiagnostic(Diagnostic.Create(
            s_deprecatedLegacyApiRule,
            location,
            props.ToImmutable(),
            FormatSymbolDisplay(symbol),
            lifecycle.Replacement ?? "a supported replacement",
            evictionSuffix));
    }

    private static bool TryGetLifecycle(ISymbol symbol, INamedTypeSymbol? lifecycleAttrType, out LifecycleInfo info)
    {
        info = default;
        if (lifecycleAttrType is null)
            return false;

        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, lifecycleAttrType))
                continue;

            // XmlCryptoLifecycleStage: Preview = 0, Active = 1, Deprecated = 2, Evicted = 3
            if (attr.ConstructorArguments.Length < 1 || attr.ConstructorArguments[0].Value is not int stage)
                continue;

            string? replacement = null;
            string? legacyMirror = null;
            string? targetEvictionVersion = null;
            foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
            {
                if (named.Value.Value is not string value || string.IsNullOrWhiteSpace(value))
                    continue;

                if (string.Equals(named.Key, "Replacement", StringComparison.Ordinal))
                    replacement = value;
                else if (string.Equals(named.Key, "LegacyMirror", StringComparison.Ordinal))
                    legacyMirror = value;
                else if (string.Equals(named.Key, "TargetEvictionVersion", StringComparison.Ordinal))
                    targetEvictionVersion = value;
            }

            info = new LifecycleInfo(stage, replacement, legacyMirror, targetEvictionVersion);
            return true;
        }

        return false;
    }

    private static bool IsModernClassicalPreset(ISymbol symbol)
    {
        if (symbol.ContainingType is not INamedTypeSymbol containingType)
        {
            return false;
        }

        string? ns = containingType.ContainingNamespace is { IsGlobalNamespace: false } cns
            ? cns.ToDisplayString()
            : null;
        return (string.Equals(ns, "CoreXml.Saml2", StringComparison.Ordinal)
                && string.Equals(containingType.Name, "Saml2SignatureProfiles", StringComparison.Ordinal)
                && string.Equals(symbol.Name, "ModernV1", StringComparison.Ordinal))
            || (string.Equals(ns, "CoreXml.Cryptography", StringComparison.Ordinal)
                && string.Equals(containingType.Name, "XmlSignatureProfile", StringComparison.Ordinal)
                && symbol.Name is "ModernV1" or "MultiReferenceModernExcC14nV1");
    }

    private static bool IsModernClassicalAlgorithm(IFieldSymbol enumField, CryptoSymbols symbols) =>
        (symbols.SigAlgType is not null
            && SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.SigAlgType)
            && string.Equals(enumField.Name, "EcdsaSha256", StringComparison.Ordinal))
        || (symbols.ContentEncAlgType is not null
            && SymbolEqualityComparer.Default.Equals(enumField.ContainingType, symbols.ContentEncAlgType)
            && string.Equals(enumField.Name, "Aes128Gcm", StringComparison.Ordinal));

    private static bool IsContainingTypeEvicted(ISymbol symbol, INamedTypeSymbol? lifecycleAttrType) =>
        symbol.ContainingType is not null &&
        TryGetLifecycle(symbol.ContainingType, lifecycleAttrType, out LifecycleInfo containerLifecycle) &&
        containerLifecycle.Stage == 3;

    private static bool IsInLegacyNamespace(ISymbol symbol)
    {
        INamespaceSymbol? ns = symbol.ContainingNamespace;
        return ns is not null && !ns.IsGlobalNamespace && IsLegacyNamespaceName(ns.ToDisplayString());
    }

    private static bool IsInsideLifecycleAttribute(
        SyntaxNode node,
        SemanticModel semanticModel,
        INamedTypeSymbol? lifecycleAttrType,
        CancellationToken cancellationToken)
    {
        if (lifecycleAttrType is null)
            return false;

        AttributeSyntax? attrSyntax = node.Ancestors().OfType<AttributeSyntax>().FirstOrDefault();
        if (attrSyntax is null)
            return false;

        ISymbol? attrSymbol = semanticModel.GetSymbolInfo(attrSyntax, cancellationToken).Symbol;
        return attrSymbol?.ContainingType is not null &&
               SymbolEqualityComparer.Default.Equals(attrSymbol.ContainingType, lifecycleAttrType);
    }

    private static bool IsNodeInsideLegacyNamespace(SyntaxNode node, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        ISymbol? enclosing = semanticModel.GetEnclosingSymbol(node.SpanStart, cancellationToken);
        INamespaceSymbol? ns = enclosing as INamespaceSymbol ?? enclosing?.ContainingNamespace;
        return ns is not null && !ns.IsGlobalNamespace && IsLegacyNamespaceName(ns.ToDisplayString());
    }

    private static bool IsLegacyNamespaceName(string name) =>
        string.Equals(name, LegacyNamespacePrefix, StringComparison.Ordinal) ||
        name.StartsWith(LegacyNamespacePrefix + ".", StringComparison.Ordinal);

    private static string FormatSymbolDisplay(ISymbol symbol) =>
        symbol is INamedTypeSymbol || symbol.ContainingType is null
            ? symbol.Name
            : $"{symbol.ContainingType.Name}.{symbol.Name}";

    private static bool IsGuardedByOuterSignatureCheck(
        SyntaxNode node,
        SemanticModel semanticModel,
        INamedTypeSymbol? legacyPolicyType,
        CancellationToken cancellationToken)
    {
        if (legacyPolicyType is null)
            return false;

        SyntaxNode? scope = null;
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
            {
                scope = ancestor;
                break;
            }
        }

        if (scope is not null)
            return ScopeHasValidOuterSignatureGuard(scope, semanticModel, legacyPolicyType, cancellationToken);

        // Support top-level statements when the reference lives directly in a GlobalStatementSyntax.
        if (node.Ancestors().Any(static a => a is GlobalStatementSyntax) &&
            node.SyntaxTree.GetRoot(cancellationToken) is CompilationUnitSyntax root)
        {
            foreach (MemberDeclarationSyntax member in root.Members)
            {
                if (member is GlobalStatementSyntax globalStmt &&
                    ScopeHasValidOuterSignatureGuard(globalStmt, semanticModel, legacyPolicyType, cancellationToken))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ScopeHasValidOuterSignatureGuard(
        SyntaxNode scope,
        SemanticModel semanticModel,
        INamedTypeSymbol legacyPolicyType,
        CancellationToken cancellationToken)
    {
        foreach (SyntaxNode candidate in scope.DescendantNodes(descendIntoChildren: n =>
            ReferenceEquals(n, scope) || n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)))
        {
            if (candidate is not InvocationExpressionSyntax inv)
                continue;
            if (semanticModel.GetSymbolInfo(inv, cancellationToken).Symbol is not IMethodSymbol method ||
                !SymbolEqualityComparer.Default.Equals(method.ContainingType, legacyPolicyType) ||
                !string.Equals(method.Name, "EnsureOuterSignatureIfUnauthenticated", StringComparison.Ordinal))
            {
                continue;
            }

            bool explicitlyDisabled = false;
            for (int i = 0; i < inv.ArgumentList.Arguments.Count; i++)
            {
                ArgumentSyntax arg = inv.ArgumentList.Arguments[i];
                string? paramName = arg.NameColon?.Name.Identifier.ValueText;
                if ((paramName is not null && string.Equals(paramName, "requireOuterSignature", StringComparison.Ordinal)) ||
                    (paramName is null && i == 2))
                {
                    Optional<object?> constant = semanticModel.GetConstantValue(arg.Expression, cancellationToken);
                    if (constant is { HasValue: true, Value: false })
                    {
                        explicitlyDisabled = true;
                        break;
                    }
                }
            }

            if (!explicitlyDisabled)
                return true;
        }

        return false;
    }

    private static void ReportReplaceMember(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        string replacementMemberName,
        object arg0)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props.Add(FixKindProperty, FixKindReplaceMember);
        props.Add(ReplacementNameProperty, replacementMemberName);
        context.ReportDiagnostic(Diagnostic.Create(descriptor, location, props.ToImmutable(), arg0));
    }

    private static void ReportReplaceMember(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        string replacementMemberName,
        object arg0,
        object arg1)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props.Add(FixKindProperty, FixKindReplaceMember);
        props.Add(ReplacementNameProperty, replacementMemberName);
        context.ReportDiagnostic(Diagnostic.Create(descriptor, location, props.ToImmutable(), arg0, arg1));
    }

    private static void ReportReplaceMember(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        string replacementMemberName,
        params object[] messageArgs)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props.Add(FixKindProperty, FixKindReplaceMember);
        props.Add(ReplacementNameProperty, replacementMemberName);
        context.ReportDiagnostic(Diagnostic.Create(descriptor, location, props.ToImmutable(), messageArgs));
    }

    private static bool FileReferencesXmlCrypto(SyntaxTree tree, CancellationToken cancellationToken)
    {
        if (tree.GetRoot(cancellationToken) is not CompilationUnitSyntax root)
            return false;

        foreach (UsingDirectiveSyntax u in root.Usings)
        {
            string? name = u.Name?.ToString();
            if (name is null)
                continue;
            if (name.StartsWith("CoreXml.Cryptography", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.Saml2", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.As4", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.CoreWCF.Security", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.Media.Imf", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.Iso20022", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.Packaging.Asic", StringComparison.Ordinal) ||
                name.StartsWith("CoreXml.Epub", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private readonly struct LifecycleInfo
    {
        public LifecycleInfo(int stage, string? replacement, string? legacyMirror, string? targetEvictionVersion)
        {
            Stage = stage;
            Replacement = replacement;
            LegacyMirror = legacyMirror;
            TargetEvictionVersion = targetEvictionVersion;
        }

        public int Stage { get; }
        public string? Replacement { get; }
        public string? LegacyMirror { get; }
        public string? TargetEvictionVersion { get; }
    }

    private sealed class CryptoSymbols
    {
        public CryptoSymbols(
            INamedTypeSymbol? lifecycleAttrType,
            INamedTypeSymbol? rsaType,
            INamedTypeSymbol? ecNamedCurvesType,
            INamedTypeSymbol? xmlEcCurveType,
            INamedTypeSymbol? sigAlgType,
            INamedTypeSymbol? contentEncAlgType,
            INamedTypeSymbol? keyMgmtAlgType,
            INamedTypeSymbol? tierType,
            INamedTypeSymbol? sigProfileType,
            INamedTypeSymbol? encProfileType,
            INamedTypeSymbol? keyPolicyType,
            INamedTypeSymbol? providerSetType,
            INamedTypeSymbol? legacyProfilesType,
            INamedTypeSymbol? legacyCbcProviderType,
            INamedTypeSymbol? legacyUrisType,
            INamedTypeSymbol? legacyPolicyType,
            INamedTypeSymbol? xadesSigningOptsType,
            INamedTypeSymbol? xadesVerifyOptsType,
            INamedTypeSymbol? xadesTimestampCodecType,
            INamedTypeSymbol? asicSigningOptsType,
            INamedTypeSymbol? asicVerifyOptsType,
            INamedTypeSymbol? as4SecurityProfileType,
            INamedTypeSymbol? iso20022SigProfileType,
            INamedTypeSymbol? smpteTrustPolicyType,
            INamedTypeSymbol? xuaValidationOptsType,
            INamedTypeSymbol? saml2VerifyOptsType,
            INamedTypeSymbol? wsSecValidationOptsType,
            INamedTypeSymbol? soapAttachmentValidationOptsType)
        {
            LifecycleAttrType = lifecycleAttrType;
            RsaType = rsaType;
            EcNamedCurvesType = ecNamedCurvesType;
            XmlEcCurveType = xmlEcCurveType;
            SigAlgType = sigAlgType;
            ContentEncAlgType = contentEncAlgType;
            KeyMgmtAlgType = keyMgmtAlgType;
            TierType = tierType;
            SigProfileType = sigProfileType;
            EncProfileType = encProfileType;
            KeyPolicyType = keyPolicyType;
            ProviderSetType = providerSetType;
            LegacyProfilesType = legacyProfilesType;
            LegacyCbcProviderType = legacyCbcProviderType;
            LegacyUrisType = legacyUrisType;
            LegacyPolicyType = legacyPolicyType;
            XadesSigningOptsType = xadesSigningOptsType;
            XadesVerifyOptsType = xadesVerifyOptsType;
            XadesTimestampCodecType = xadesTimestampCodecType;
            AsicSigningOptsType = asicSigningOptsType;
            AsicVerifyOptsType = asicVerifyOptsType;
            As4SecurityProfileType = as4SecurityProfileType;
            Iso20022SigProfileType = iso20022SigProfileType;
            SmpteTrustPolicyType = smpteTrustPolicyType;
            XuaValidationOptsType = xuaValidationOptsType;
            Saml2VerifyOptsType = saml2VerifyOptsType;
            WsSecValidationOptsType = wsSecValidationOptsType;
            SoapAttachmentValidationOptsType = soapAttachmentValidationOptsType;
        }

        public INamedTypeSymbol? LifecycleAttrType { get; }
        public INamedTypeSymbol? RsaType { get; }
        public INamedTypeSymbol? EcNamedCurvesType { get; }
        public INamedTypeSymbol? XmlEcCurveType { get; }
        public INamedTypeSymbol? SigAlgType { get; }
        public INamedTypeSymbol? ContentEncAlgType { get; }
        public INamedTypeSymbol? KeyMgmtAlgType { get; }
        public INamedTypeSymbol? TierType { get; }
        public INamedTypeSymbol? SigProfileType { get; }
        public INamedTypeSymbol? EncProfileType { get; }
        public INamedTypeSymbol? KeyPolicyType { get; }
        public INamedTypeSymbol? ProviderSetType { get; }
        public INamedTypeSymbol? LegacyProfilesType { get; }
        public INamedTypeSymbol? LegacyCbcProviderType { get; }
        public INamedTypeSymbol? LegacyUrisType { get; }
        public INamedTypeSymbol? LegacyPolicyType { get; }
        public INamedTypeSymbol? XadesSigningOptsType { get; }
        public INamedTypeSymbol? XadesVerifyOptsType { get; }
        public INamedTypeSymbol? XadesTimestampCodecType { get; }
        public INamedTypeSymbol? AsicSigningOptsType { get; }
        public INamedTypeSymbol? AsicVerifyOptsType { get; }
        public INamedTypeSymbol? As4SecurityProfileType { get; }
        public INamedTypeSymbol? Iso20022SigProfileType { get; }
        public INamedTypeSymbol? SmpteTrustPolicyType { get; }
        public INamedTypeSymbol? XuaValidationOptsType { get; }
        public INamedTypeSymbol? Saml2VerifyOptsType { get; }
        public INamedTypeSymbol? WsSecValidationOptsType { get; }
        public INamedTypeSymbol? SoapAttachmentValidationOptsType { get; }
    }
}
