using System.Collections.Immutable;
using CoreXml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.Cryptography;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlCryptographyAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string ReplacementExpressionProperty = "ReplacementExpression";
    public const string DigestAlgorithmProperty = "DigestAlgorithm";
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";
    public const string FixKindReplaceIdRule = "ReplaceIdRule";
    public const string FixKindComputeDigest = "ComputeDigest";
    public const string FixKindAsyncStreamingSig = "AsyncStreamingSig";
    public const string FixKindAlgorithmUri = "AlgorithmUri";

    private static readonly string[] s_disposableCryptoTypeNames =
    [
        "CoreXml.Cryptography.VerifiedXmlSelection",
        "CoreXml.Cryptography.VerifiedBinarySelection",
        "CoreXml.Cryptography.VerifiedXmlSignatureBundle",
        "CoreXml.Cryptography.DecryptedXmlResult",
        "CoreXml.Cryptography.DetachedEncryptedBinaryResult",
        "CoreXml.Cryptography.DetachedDecryptedBinaryResult",
        "CoreXml.Cryptography.XmlSecurityAdmissionGate",
        "CoreXml.Cryptography.XmlSecurityAdmissionLease",
        "CoreXml.Packaging.Asic.AsicContainerReader",
        "CoreXml.Iso20022.Iso20022VerifiedEnvelope",
        "CoreXml.As4.As4ProtectedMessage",
        "CoreXml.As4.As4ValidatedMessage",
        "CoreXml.As4.As4VerifiedAttachment",
        "CoreXml.Saml2.Saml2TrustedEntity",
        "CoreXml.Media.Imf.ImfVerifiedDocument`1",
    ];

    private static readonly ImmutableDictionary<string, string> s_signedXmlUriMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XmlDsigRSASHA256Url"] = "XmlSecurityAlgorithmUris.RsaSha256",
            ["XmlDsigRSASHA384Url"] = "XmlSecurityAlgorithmUris.RsaSha384",
            ["XmlDsigRSASHA512Url"] = "XmlSecurityAlgorithmUris.RsaSha512",
            ["XmlDsigSHA256Url"] = "XmlSecurityAlgorithmUris.Sha256",
            ["XmlDsigSHA384Url"] = "XmlSecurityAlgorithmUris.Sha384",
            ["XmlDsigSHA512Url"] = "XmlSecurityAlgorithmUris.Sha512",
            ["XmlDsigExcC14NTransformUrl"] = "XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments",
            ["XmlDsigExcC14NWithCommentsTransformUrl"] = "XmlSecurityAlgorithmUris.ExclusiveC14n10WithComments",
            ["XmlDsigC14NTransformUrl"] = "XmlSecurityAlgorithmUris.InclusiveC14n10WithoutComments",
            ["XmlDsigC14NWithCommentsTransformUrl"] = "XmlSecurityAlgorithmUris.InclusiveC14n10WithComments",
            ["XmlDsigEnvelopedSignatureTransformUrl"] = "XmlSecurityAlgorithmUris.EnvelopedSignature",
            ["XmlDsigBase64TransformUrl"] = "XmlSecurityAlgorithmUris.Base64Transform",
            ["XmlDsigNamespaceUrl"] = "XmlSecurityAlgorithmUris.XmlDsigNamespace",
        }.ToImmutableDictionary(StringComparer.Ordinal);

    private static readonly ImmutableDictionary<string, string> s_encryptedXmlUriMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XmlEncNamespaceUrl"] = "XmlSecurityAlgorithmUris.XmlEncNamespace",
            ["XmlEncSHA256Url"] = "XmlSecurityAlgorithmUris.Sha256",
            ["XmlEncSHA512Url"] = "XmlSecurityAlgorithmUris.Sha512",
            ["XmlEncAES128KeyWrapUrl"] = "XmlSecurityAlgorithmUris.Aes128KeyWrap",
            ["XmlEncAES256KeyWrapUrl"] = "XmlSecurityAlgorithmUris.Aes256KeyWrap",
        }.ToImmutableDictionary(StringComparer.Ordinal);

    private static readonly DiagnosticDescriptor s_undisposedCryptoResourceRule = new(
        DiagnosticIds.UndisposedXmlCryptoResource,
        "Dispose CoreXml.Cryptography verified/decrypted result or admission resource",
        "Dispose '{0}' with 'using' so sensitive buffers are zeroed and pooled resources or admission slots are released",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UndisposedXmlCryptoResource));

    private static readonly DiagnosticDescriptor s_untrustedXmlAfterVerifyRule = new(
        DiagnosticIds.ReadUntrustedXmlAfterVerifyOrDecrypt,
        "Consume VerifiedXmlSelection or DecryptedXmlResult instead of original untrusted XML bytes",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ReadUntrustedXmlAfterVerifyOrDecrypt));

    private static readonly DiagnosticDescriptor s_weakenedTrustOrSelectorRule = new(
        DiagnosticIds.WeakenedXmlCryptoTrustOrSelector,
        "Review weakened XML cryptography trust policy, key fallback, or broad WholeDocument selector",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.WeakenedXmlCryptoTrustOrSelector));

    private static readonly DiagnosticDescriptor s_invalidCryptoConfigRule = new(
        DiagnosticIds.InvalidXmlCryptoConfiguration,
        "Invalid CoreXml.Cryptography profile, selector, ID rule, limits, or key ownership",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidXmlCryptoConfiguration));

    private static readonly DiagnosticDescriptor s_preferCryptoContextRule = new(
        DiagnosticIds.PreferXmlCryptoSerializerContext,
        "Prefer XmlSerializerContext overload on CoreXml.Cryptography serialization APIs",
        "Use the XmlSerializerContext overload with '{0}.Default' for '{1}' to avoid reflection and enable NativeAOT",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferXmlCryptoSerializerContext));

    private static readonly DiagnosticDescriptor s_useComputeDigestRule = new(
        DiagnosticIds.UseStreamingCanonicalComputeDigest,
        "Use streaming ComputeDigest instead of CanonicalizeToUtf8Bytes or ApplyToUtf8Bytes plus HashData",
        "Use streaming '{0}.ComputeDigest(..., XmlDigestAlgorithm.{1})' instead of materializing canonical UTF-8 bytes before hashing",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UseStreamingCanonicalComputeDigest));

    private static readonly DiagnosticDescriptor s_preferAsyncOrFusedCryptoRule = new(
        DiagnosticIds.PreferAsyncOrFusedXmlCrypto,
        "Prefer async streaming, fused serialize+sign/encrypt, or precompiled XPath filters",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferAsyncOrFusedXmlCrypto));

    private static readonly DiagnosticDescriptor s_migrateC14nAndUrisRule = new(
        DiagnosticIds.MigrateLegacyXmlC14nAndUris,
        "Migrate XmlDsigExcC14NTransform or legacy algorithm URIs to CoreXml.Cryptography",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateLegacyXmlC14nAndUris));

    private static readonly DiagnosticDescriptor s_migrateSignedAndEncryptedXmlRule = new(
        DiagnosticIds.MigrateLegacySignedAndEncryptedXml,
        "Migrate SignedXml, EncryptedXml, or XmlDsigXPathTransform to CoreXml.Cryptography",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateLegacySignedAndEncryptedXml));

    private static readonly DiagnosticDescriptor s_cryptoPlaintextUnzeroedBufferRule = new(
        DiagnosticIds.CryptoPlaintextUnzeroedBuffer,
        "Cryptographic or security plaintext materialized into unzeroed caller-owned buffer",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CryptoPlaintextUnzeroedBuffer));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_undisposedCryptoResourceRule,
        s_untrustedXmlAfterVerifyRule,
        s_weakenedTrustOrSelectorRule,
        s_invalidCryptoConfigRule,
        s_preferCryptoContextRule,
        s_useComputeDigestRule,
        s_preferAsyncOrFusedCryptoRule,
        s_migrateC14nAndUrisRule,
        s_migrateSignedAndEncryptedXmlRule,
        s_cryptoPlaintextUnzeroedBufferRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? streamingSig = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlStreamingSignature");
            INamedTypeSymbol? xpathFilter2 = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlDsigXPathFilter2Transform");
            INamedTypeSymbol? xpathFilter = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlDsigXPathFilter");
            INamedTypeSymbol? pinnedTrust = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.PinnedCertificateTrustPolicy");
            INamedTypeSymbol? staticResolver = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.StaticRsaDecryptionKeyResolver");
            INamedTypeSymbol? targetSelector = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlTargetSelector");
            INamedTypeSymbol? sigProfile = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlSignatureProfile");
            INamedTypeSymbol? encProfile = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlEncryptionProfile");
            INamedTypeSymbol? idRule = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlIdAttributeRule");
            INamedTypeSymbol? secLimits = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlSecurityLimits");
            INamedTypeSymbol? resolvedKey = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlResolvedDecryptionKey");
            INamedTypeSymbol? verifiedSelection = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.VerifiedXmlSelection");
            INamedTypeSymbol? decryptedResult = startContext.Compilation.GetTypeByMetadataName("CoreXml.Cryptography.DecryptedXmlResult");
            INamedTypeSymbol? iso20022Verifier = startContext.Compilation.GetTypeByMetadataName("CoreXml.Iso20022.Iso20022Verifier");
            INamedTypeSymbol? asicContainerReader = startContext.Compilation.GetTypeByMetadataName("CoreXml.Packaging.Asic.AsicContainerReader");
            INamedTypeSymbol? xmlZipPackageReader = startContext.Compilation.GetTypeByMetadataName("CoreXml.Packaging.Zip.XmlZipPackageReader");
            INamedTypeSymbol? opcPackageReader = startContext.Compilation.GetTypeByMetadataName("CoreXml.Packaging.Zip.OpcPackageReader");
            INamedTypeSymbol? zipArchive = startContext.Compilation.GetTypeByMetadataName("System.IO.Compression.ZipArchive");
            INamedTypeSymbol? bclExcC14n = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.XmlDsigExcC14NTransform");
            INamedTypeSymbol? bclC14n = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.XmlDsigC14NTransform");
            INamedTypeSymbol? bclXPathTransform = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.XmlDsigXPathTransform");
            INamedTypeSymbol? streamType = startContext.Compilation.GetTypeByMetadataName("System.IO.Stream");

            bool hasStxCrypto = symbols.StxUtf8Canonicalizer is not null
                || symbols.StxXmlEnvelopedSignature is not null
                || symbols.StxXmlEncryption is not null;
            bool hasSecurityCompanion = HasNamespace(startContext.Compilation, "CoreXml", "Cryptography")
                || HasNamespace(startContext.Compilation, "CoreXml", "Saml2")
                || HasNamespace(startContext.Compilation, "CoreXml", "As4")
                || HasNamespace(startContext.Compilation, "CoreXml", "CoreWCF", "Security");
            bool hasBclCrypto = symbols.BclSignedXml is not null
                || symbols.BclEncryptedXml is not null
                || bclExcC14n is not null
                || bclC14n is not null
                || bclXPathTransform is not null;

            if (!hasStxCrypto && !hasBclCrypto && !hasSecurityCompanion)
            {
                return;
            }

            if (hasStxCrypto || hasSecurityCompanion)
            {
                INamedTypeSymbol? memoryStreamType = startContext.Compilation.GetTypeByMetadataName("System.IO.MemoryStream");
                INamedTypeSymbol? arrayBufferWriterOpen = startContext.Compilation.GetTypeByMetadataName("System.Buffers.ArrayBufferWriter`1");
                INamedTypeSymbol? cryptoOpsType = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.CryptographicOperations");

                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeCryptoPlaintextBuffers(
                        ctx,
                        verifiedSelection,
                        decryptedResult,
                        memoryStreamType,
                        arrayBufferWriterOpen,
                        cryptoOpsType));
            }

            if (!hasStxCrypto && !hasBclCrypto)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = hasStxCrypto
                ? XmlSerializerContextIndex.Build(startContext.Compilation, symbols)
                : XmlSerializerContextIndex.Empty;
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(
                    ctx,
                    hasStxCrypto,
                    pinnedTrust,
                    sigProfile,
                    encProfile,
                    idRule,
                    secLimits,
                    resolvedKey,
                    xpathFilter,
                    symbols.BclSignedXml,
                    symbols.BclEncryptedXml,
                    bclExcC14n,
                    bclC14n,
                    bclXPathTransform),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    symbols,
                    contextIndex,
                    isAotOrTrimmed,
                    hasStxCrypto,
                    streamingSig,
                    xpathFilter2,
                    staticResolver,
                    verifiedSelection,
                    decryptedResult,
                    streamType),
                OperationKind.Invocation);

            if (targetSelector is not null)
            {
                startContext.RegisterOperationAction(ctx =>
                {
                    var propRef = (IPropertyReferenceOperation)ctx.Operation;
                    if (SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, targetSelector)
                        && string.Equals(propRef.Property.Name, "WholeDocument", StringComparison.Ordinal))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            s_weakenedTrustOrSelectorRule,
                            propRef.Syntax.GetLocation(),
                            "Prefer 'XmlTargetSelector.ForWholeDocument(expectedRootName)' over 'XmlTargetSelector.WholeDocument' to bind the expected root element name"));
                    }
                }, OperationKind.PropertyReference);
            }

            if (symbols.BclSignedXml is not null || symbols.BclEncryptedXml is not null)
            {
                startContext.RegisterOperationAction(ctx =>
                {
                    var fieldRef = (IFieldReferenceOperation)ctx.Operation;
                    string? replacement = null;
                    string? ownerName = null;
                    if (symbols.BclSignedXml is not null
                        && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, symbols.BclSignedXml)
                        && s_signedXmlUriMap.TryGetValue(fieldRef.Field.Name, out replacement))
                    {
                        ownerName = "SignedXml";
                    }
                    else if (symbols.BclEncryptedXml is not null
                        && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, symbols.BclEncryptedXml)
                        && s_encryptedXmlUriMap.TryGetValue(fieldRef.Field.Name, out replacement))
                    {
                        ownerName = "EncryptedXml";
                    }

                    if (replacement is not null && ownerName is not null)
                    {
                        ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                        if (hasStxCrypto)
                        {
                            props[FixKindProperty] = FixKindAlgorithmUri;
                            props[ReplacementExpressionProperty] = replacement;
                        }

                        ctx.ReportDiagnostic(Diagnostic.Create(
                            s_migrateC14nAndUrisRule,
                            fieldRef.Syntax.GetLocation(),
                            props.ToImmutable(),
                            $"Consider migrating '{ownerName}.{fieldRef.Field.Name}' to '{replacement}'"));
                    }
                }, OperationKind.FieldReference);
            }

            if (hasStxCrypto)
            {
                var disposableCryptoTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                foreach (string metadataName in s_disposableCryptoTypeNames)
                {
                    if (startContext.Compilation.GetTypeByMetadataName(metadataName) is { } typeSym)
                    {
                        disposableCryptoTypes.Add(typeSym);
                    }
                }

                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeBlockSecurityAndLifetimes(
                        ctx,
                        symbols,
                        disposableCryptoTypes,
                        streamingSig,
                        iso20022Verifier,
                        asicContainerReader,
                        xmlZipPackageReader,
                        opcPackageReader,
                        zipArchive));
            }
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        bool hasStxCrypto,
        INamedTypeSymbol? pinnedTrust,
        INamedTypeSymbol? sigProfile,
        INamedTypeSymbol? encProfile,
        INamedTypeSymbol? idRule,
        INamedTypeSymbol? secLimits,
        INamedTypeSymbol? resolvedKey,
        INamedTypeSymbol? xpathFilter,
        INamedTypeSymbol? bclSignedXml,
        INamedTypeSymbol? bclEncryptedXml,
        INamedTypeSymbol? bclExcC14n,
        INamedTypeSymbol? bclC14n,
        INamedTypeSymbol? bclXPathTransform)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // CXML6009: SignedXml / EncryptedXml / XmlDsigXPathTransform migration
        if (bclSignedXml is not null && SymbolEqualityComparer.Default.Equals(createdType, bclSignedXml))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateSignedAndEncryptedXmlRule,
                creation.Syntax.GetLocation(),
                "Consider migrating mutable-DOM 'SignedXml' (SHA-1/XSW risk) to streaming 'XmlEnvelopedSignature' or 'XmlStreamingSignature'"));
            return;
        }

        if (bclEncryptedXml is not null && SymbolEqualityComparer.Default.Equals(createdType, bclEncryptedXml))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateSignedAndEncryptedXmlRule,
                creation.Syntax.GetLocation(),
                "Consider migrating 'EncryptedXml' (AES-CBC/DOM risk) to 'XmlEncryption' (AES-256-GCM + RSA-OAEP-SHA256)"));
            return;
        }

        if (bclXPathTransform is not null && SymbolEqualityComparer.Default.Equals(createdType, bclXPathTransform))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateSignedAndEncryptedXmlRule,
                creation.Syntax.GetLocation(),
                "Consider migrating 'XmlDsigXPathTransform' to streaming 'XmlDsigXPathFilter2Transform'"));
            return;
        }

        // CXML6008: XmlDsigExcC14NTransform / XmlDsigC14NTransform migration
        if ((bclExcC14n is not null && SymbolEqualityComparer.Default.Equals(createdType, bclExcC14n))
            || (bclC14n is not null && SymbolEqualityComparer.Default.Equals(createdType, bclC14n)))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateC14nAndUrisRule,
                creation.Syntax.GetLocation(),
                $"Consider migrating '{createdType.Name}' to streaming zero-DOM 'Utf8Canonicalizer.Canonicalize' / 'ComputeDigest'"));
            return;
        }

        if (!hasStxCrypto)
        {
            return;
        }

        // CXML6003: PinnedCertificateTrustPolicy(..., enforceValidityWindow: false)
        if (pinnedTrust is not null && SymbolEqualityComparer.Default.Equals(createdType, pinnedTrust))
        {
            foreach (IArgumentOperation arg in creation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "enforceValidityWindow", StringComparison.Ordinal)
                    && arg.Value.ConstantValue is { HasValue: true, Value: false })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedTrustOrSelectorRule,
                        arg.Syntax.GetLocation(),
                        "Disabling 'enforceValidityWindow' on PinnedCertificateTrustPolicy accepts expired or not-yet-valid certificates"));
                }
            }

            return;
        }

        // CXML6004: minimumRsaKeySizeBits < 2048 on XmlSignatureProfile / XmlEncryptionProfile
        if ((sigProfile is not null && SymbolEqualityComparer.Default.Equals(createdType, sigProfile))
            || (encProfile is not null && SymbolEqualityComparer.Default.Equals(createdType, encProfile)))
        {
            foreach (IArgumentOperation arg in creation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "minimumRsaKeySizeBits", StringComparison.Ordinal)
                    && arg.Value.ConstantValue is { HasValue: true, Value: int bits }
                    && bits < 2048)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidCryptoConfigRule,
                        arg.Syntax.GetLocation(),
                        $"minimumRsaKeySizeBits ({bits.ToString(System.Globalization.CultureInfo.InvariantCulture)}) must be at least 2048 bits"));
                }
            }

            return;
        }

        // CXML6004: new XmlIdAttributeRule("wsu:Id") containing ':'
        if (idRule is not null && SymbolEqualityComparer.Default.Equals(createdType, idRule) && creation.Arguments.Length >= 1)
        {
            if (creation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string localName }
                && localName.IndexOf(':') >= 0)
            {
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                if (string.Equals(localName, "wsu:Id", StringComparison.Ordinal))
                {
                    props[FixKindProperty] = FixKindReplaceIdRule;
                    props[ReplacementExpressionProperty] = "XmlIdAttributeRule.WsuId";
                }
                else if (string.Equals(localName, "xml:id", StringComparison.Ordinal))
                {
                    props[FixKindProperty] = FixKindReplaceIdRule;
                    props[ReplacementExpressionProperty] = "XmlIdAttributeRule.XmlId";
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidCryptoConfigRule,
                    creation.Syntax.GetLocation(),
                    props.ToImmutable(),
                    $"XmlIdAttributeRule localName '{localName}' must not contain a prefix ':'; pass local name and namespace URI separately or use a built-in rule (e.g., XmlIdAttributeRule.WsuId)"));
            }

            return;
        }

        // CXML6004: Non-positive XmlSecurityLimits properties
        if (secLimits is not null && SymbolEqualityComparer.Default.Equals(createdType, secLimits) && creation.Initializer is not null)
        {
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
                {
                    if ((assign.Value.ConstantValue is { HasValue: true, Value: int i } && i <= 0)
                        || (assign.Value.ConstantValue is { HasValue: true, Value: long l } && l <= 0))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidCryptoConfigRule,
                            assign.Syntax.GetLocation(),
                            $"XmlSecurityLimits.{propRef.Property.Name} must be greater than 0"));
                    }
                }
            }

            return;
        }

        // CXML6004: new XmlResolvedDecryptionKey(..., ownsKey: true) on a field/property/parameter RSA
        if (resolvedKey is not null && SymbolEqualityComparer.Default.Equals(createdType, resolvedKey) && creation.Arguments.Length >= 3)
        {
            if (creation.Arguments[2].Value.ConstantValue is { HasValue: true, Value: true })
            {
                IOperation rsaVal = UnwrapConversion(creation.Arguments[1].Value);
                if (rsaVal is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidCryptoConfigRule,
                        creation.Arguments[2].Syntax.GetLocation(),
                        "Setting ownsKey: true on a shared field, property, or parameter RSA instance will dispose the shared key after a single decryption"));
                }
            }

            return;
        }

        // CXML6007: new XmlDsigXPathFilter(op, string) inside a loop
        if (xpathFilter is not null
            && SymbolEqualityComparer.Default.Equals(createdType, xpathFilter)
            && creation.Arguments.Length >= 2
            && creation.Arguments[1].Parameter?.Type.SpecialType == SpecialType.System_String
            && IsInsideLoop(creation.Syntax))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferAsyncOrFusedCryptoRule,
                creation.Syntax.GetLocation(),
                "Precompile constant XPath expressions with 'XmlXPathExpression.Compile' outside loops instead of passing string XPath to 'new XmlDsigXPathFilter'"));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        bool hasStxCrypto,
        INamedTypeSymbol? streamingSig,
        INamedTypeSymbol? xpathFilter2,
        INamedTypeSymbol? staticResolver,
        INamedTypeSymbol? verifiedSelection,
        INamedTypeSymbol? decryptedResult,
        INamedTypeSymbol? streamType)
    {
        if (!hasStxCrypto)
        {
            return;
        }

        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // CXML6003: StaticRsaDecryptionKeyResolver.FromKeyRing(..., allowFallbackToFirstKey: true)
        if (staticResolver is not null
            && SymbolEqualityComparer.Default.Equals(containing, staticResolver)
            && string.Equals(method.Name, "FromKeyRing", StringComparison.Ordinal))
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "allowFallbackToFirstKey", StringComparison.Ordinal)
                    && arg.Value.ConstantValue is { HasValue: true, Value: true })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedTrustOrSelectorRule,
                        arg.Syntax.GetLocation(),
                        "Enabling 'allowFallbackToFirstKey: true' weakens decryption key binding and risks attempting decryption with an unintended key"));
                }
            }

            return;
        }

        // CXML6006: SHA256/SHA384/SHA512.HashData(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(...) / XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(...))
        if (string.Equals(method.Name, "HashData", StringComparison.Ordinal)
            && containing is not null
            && TryMapHashAlgorithm(containing.ToDisplayString(), out string? digestAlg)
            && invocation.Arguments.Length == 1
            && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation innerCall)
        {
            bool isCanon = symbols.StxUtf8Canonicalizer is not null
                && SymbolEqualityComparer.Default.Equals(innerCall.TargetMethod.ContainingType, symbols.StxUtf8Canonicalizer)
                && string.Equals(innerCall.TargetMethod.Name, "CanonicalizeToUtf8Bytes", StringComparison.Ordinal);
            bool isFilter2 = xpathFilter2 is not null
                && SymbolEqualityComparer.Default.Equals(innerCall.TargetMethod.ContainingType, xpathFilter2)
                && string.Equals(innerCall.TargetMethod.Name, "ApplyToUtf8Bytes", StringComparison.Ordinal);

            if (isCanon || isFilter2)
            {
                string ownerName = isCanon ? "Utf8Canonicalizer" : "XmlDsigXPathFilter2Transform";
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                if (AreExplicitArgumentsPositional(innerCall))
                {
                    props[FixKindProperty] = FixKindComputeDigest;
                    props[DigestAlgorithmProperty] = digestAlg;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_useComputeDigestRule,
                    invocation.Syntax.GetLocation(),
                    props.ToImmutable(),
                    ownerName,
                    digestAlg));
                return;
            }
        }

        // CXML6004: EncryptDetachedBinary / DecryptDetachedBinary with default/null options (missing DetachedAes256GcmRsaOaepSha256V1)
        if (symbols.StxXmlEncryption is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEncryption)
            && method.Name is "EncryptDetachedBinary" or "DecryptDetachedBinary")
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "options", StringComparison.Ordinal))
                {
                    bool missingDetachedProfile = arg.ArgumentKind == ArgumentKind.DefaultValue
                        || arg.Value.ConstantValue is { HasValue: true, Value: null }
                        || (UnwrapConversion(arg.Value) is IPropertyReferenceOperation pRef && string.Equals(pRef.Property.Name, "Default", StringComparison.Ordinal));
                    if (missingDetachedProfile)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidCryptoConfigRule,
                            invocation.Syntax.GetLocation(),
                            $"'{method.Name}' requires options configured with 'Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1'"));
                    }

                    break;
                }
            }
        }

        // CXML6007: Sync XmlEnvelopedSignature.Sign/Verify(Stream, ...) inside async method -> XmlStreamingSignature.*Async
        if (symbols.StxXmlEnvelopedSignature is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEnvelopedSignature)
            && method.Name is "Sign" or "Verify"
            && streamType is not null
            && invocation.Arguments.Length >= 1
            && DerivesFromOrEquals(invocation.Arguments[0].Parameter?.Type as INamedTypeSymbol, streamType)
            && IsInsideAsyncCallable(invocation.Syntax))
        {
            string asyncTarget = string.Equals(method.Name, "Sign", StringComparison.Ordinal)
                ? "XmlStreamingSignature.SignEnvelopedAsync"
                : "XmlStreamingSignature.VerifyEnvelopedAsync";
            ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            props[FixKindProperty] = FixKindAsyncStreamingSig;
            props[ReplacementExpressionProperty] = asyncTarget;
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferAsyncOrFusedCryptoRule,
                invocation.Syntax.GetLocation(),
                props.ToImmutable(),
                $"Use asynchronous 'await {asyncTarget}(...)' instead of synchronous 'XmlEnvelopedSignature.{method.Name}(Stream, ...)' inside an async method"));
        }

        // CXML6007: SerializeToUtf8Bytes immediately passed to XmlEnvelopedSignature.Sign or XmlEncryption.Encrypt
        if (((symbols.StxXmlEnvelopedSignature is not null
                && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEnvelopedSignature)
                && string.Equals(method.Name, "Sign", StringComparison.Ordinal))
            || (symbols.StxXmlEncryption is not null
                && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEncryption)
                && string.Equals(method.Name, "Encrypt", StringComparison.Ordinal)))
            && invocation.Arguments.Length >= 1
            && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation serBytesCall
            && symbols.StxXmlSerializer is not null
            && SymbolEqualityComparer.Default.Equals(serBytesCall.TargetMethod.ContainingType, symbols.StxXmlSerializer)
            && string.Equals(serBytesCall.TargetMethod.Name, "SerializeToUtf8Bytes", StringComparison.Ordinal))
        {
            string fusedName = string.Equals(method.Name, "Sign", StringComparison.Ordinal)
                ? "XmlEnvelopedSignature.SerializeAndSign"
                : "XmlEncryption.SerializeAndEncrypt";
            context.ReportDiagnostic(Diagnostic.Create(
                s_preferAsyncOrFusedCryptoRule,
                invocation.Syntax.GetLocation(),
                $"Consider using fused '{fusedName}' instead of 'SerializeToUtf8Bytes' followed by '{method.Name}'"));
        }

        // CXML6005: Reflection serialization overload when XmlSerializerContext is available
        bool isCryptoSerMethod =
            (verifiedSelection is not null && SymbolEqualityComparer.Default.Equals(containing, verifiedSelection) && string.Equals(method.Name, "Deserialize", StringComparison.Ordinal))
            || (decryptedResult is not null && SymbolEqualityComparer.Default.Equals(containing, decryptedResult) && string.Equals(method.Name, "DeserializeDecrypted", StringComparison.Ordinal))
            || (symbols.StxXmlEnvelopedSignature is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEnvelopedSignature) && string.Equals(method.Name, "SerializeAndSign", StringComparison.Ordinal))
            || (streamingSig is not null && SymbolEqualityComparer.Default.Equals(containing, streamingSig) && method.Name is "SerializeAndSignEnvelopedAsync" or "SerializeAndSignEnvelopingXml")
            || (symbols.StxXmlEncryption is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEncryption) && string.Equals(method.Name, "SerializeAndEncrypt", StringComparison.Ordinal));

        if (isCryptoSerMethod && method.TypeArguments.Length == 1)
        {
            bool usesContext = false;
            bool hasCustomOptions = false;
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                ITypeSymbol? paramType = arg.Parameter?.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if ((symbols.StxXmlSerializerContext is not null && SymbolEqualityComparer.Default.Equals(paramType, symbols.StxXmlSerializerContext))
                    || (paramType is INamedTypeSymbol namedParam
                        && string.Equals(namedParam.OriginalDefinition.ToDisplayString(), "CoreXml.Serialization.Metadata.XmlTypeInfo<T>", StringComparison.Ordinal)))
                {
                    usesContext = true;
                }
                else if (symbols.StxXmlSerializerOptions is not null
                    && SymbolEqualityComparer.Default.Equals(paramType, symbols.StxXmlSerializerOptions)
                    && arg.ArgumentKind != ArgumentKind.DefaultValue
                    && arg.Value.ConstantValue is not { HasValue: true, Value: null })
                {
                    hasCustomOptions = true;
                }
            }

            if (!usesContext && method.TypeArguments[0].TypeKind != TypeKind.TypeParameter)
            {
                ITypeSymbol targetType = method.TypeArguments[0];
                INamedTypeSymbol? matchingContext = contextIndex.FindUniqueContextForType(XmlSerializerContextIndex.UnwrapNullable(targetType));
                if (matchingContext is not null)
                {
                    ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                    if (!hasCustomOptions && !HasOutOfOrderNamedArguments(invocation))
                    {
                        props[ContextTypeFullNameProperty] = matchingContext.ToDisplayString();
                        props[ContextTypeShortNameProperty] = matchingContext.Name;
                    }

                    DiagnosticSeverity severity = isAotOrTrimmed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_preferCryptoContextRule,
                        invocation.Syntax.GetLocation(),
                        severity,
                        additionalLocations: null,
                        properties: props.ToImmutable(),
                        matchingContext.Name,
                        targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            }
        }
    }

    private static void AnalyzeBlockSecurityAndLifetimes(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        HashSet<INamedTypeSymbol> disposableCryptoTypes,
        INamedTypeSymbol? streamingSig,
        INamedTypeSymbol? iso20022Verifier,
        INamedTypeSymbol? asicContainerReader,
        INamedTypeSymbol? xmlZipPackageReader,
        INamedTypeSymbol? opcPackageReader,
        INamedTypeSymbol? zipArchive)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            // CXML6002: Track untrusted XML locals/params passed to Verify/Decrypt and later parsed/deserialized,
            // plus ASiC streams reopened directly as raw ZIP archives instead of OpenVerifiedEntryStream/ReadVerifiedEntryBytes.
            var verifiedInputs = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
            Dictionary<ISymbol, int>? asicInputs = null;

            foreach (IOperation op in block.DescendantsAndSelf())
            {
                if (op is IVariableDeclarationGroupOperation varGroup
                    && varGroup.Syntax is LocalDeclarationStatementSyntax localDecl
                    && localDecl.UsingKeyword.IsKind(SyntaxKind.None)
                    && varGroup.Parent is not (IUsingDeclarationOperation or IUsingOperation))
                {
                    foreach (IVariableDeclarationOperation decl in varGroup.Declarations)
                    {
                        foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
                        {
                            if (declarator.Initializer?.Value is null
                                || declarator.Symbol.Type is not INamedTypeSymbol namedType)
                            {
                                continue;
                            }

                            INamedTypeSymbol lookupType = namedType.IsGenericType ? namedType.OriginalDefinition : namedType;
                            if (disposableCryptoTypes.Contains(lookupType)
                                && !IsLocalDisposedOrEscapes(declarator.Symbol, block))
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    s_undisposedCryptoResourceRule,
                                    localDecl.GetLocation(),
                                    declarator.Symbol.Type.Name));
                            }
                        }
                    }
                }
                else if (op is IInvocationOperation inv && inv.Arguments.Length >= 1)
                {
                    if (asicContainerReader is not null
                        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, asicContainerReader)
                        && inv.TargetMethod.Name is "Open" or "Verify")
                    {
                        ISymbol? streamSym = ExtractReferencedSymbol(inv.Arguments[0].Value);
                        if (streamSym is not null)
                        {
                            asicInputs ??= [with(SymbolEqualityComparer.Default)];
                            if (!asicInputs.ContainsKey(streamSym))
                            {
                                asicInputs[streamSym] = inv.Syntax.Span.End;
                            }
                        }
                    }
                    else if (IsVerifyOrDecryptCall(inv, symbols, streamingSig, iso20022Verifier))
                    {
                        ISymbol? inputSym = ExtractReferencedSymbol(inv.Arguments[0].Value);
                        if (inputSym is not null && !verifiedInputs.ContainsKey(inputSym))
                        {
                            verifiedInputs[inputSym] = inv.Syntax.Span.End;
                        }
                    }
                }
            }

            if (verifiedInputs.Count == 0 && asicInputs is null)
            {
                continue;
            }

            foreach (IOperation op in block.Descendants())
            {
                ImmutableArray<IArgumentOperation> args;
                bool isRawZipOpen = false;
                if (op is IInvocationOperation parseCall)
                {
                    if (IsXmlParseOrDeserializeCall(parseCall, symbols))
                    {
                        args = parseCall.Arguments;
                    }
                    else if (asicInputs is not null && IsRawZipOpenCall(parseCall, xmlZipPackageReader, opcPackageReader))
                    {
                        args = parseCall.Arguments;
                        isRawZipOpen = true;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (op is IObjectCreationOperation ctor)
                {
                    if (symbols.StxUtf8XmlReader is not null
                        && SymbolEqualityComparer.Default.Equals(ctor.Type, symbols.StxUtf8XmlReader))
                    {
                        args = ctor.Arguments;
                    }
                    else if (asicInputs is not null
                        && zipArchive is not null
                        && SymbolEqualityComparer.Default.Equals(ctor.Type, zipArchive))
                    {
                        args = ctor.Arguments;
                        isRawZipOpen = true;
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    continue;
                }

                Dictionary<ISymbol, int>? lookup = isRawZipOpen ? asicInputs : verifiedInputs;
                if (lookup is null || lookup.Count == 0)
                {
                    continue;
                }

                foreach (IArgumentOperation arg in args)
                {
                    ISymbol? sym = ExtractReferencedSymbol(arg.Value);
                    if (sym is not null
                        && lookup.TryGetValue(sym, out int verifyEnd)
                        && op.Syntax.SpanStart > verifyEnd)
                    {
                        string message = isRawZipOpen
                            ? $"Do not read raw ZIP stream '{sym.Name}' directly after AsicContainerReader.Open/Verify; consume entries via OpenVerifiedEntryStream(...) or ReadVerifiedEntryBytes(...) to prevent TOCTOU bypass"
                            : $"Do not parse or deserialize original untrusted XML '{sym.Name}' after Verify/Decrypt; consume the verified or decrypted result to prevent XML Signature Wrapping (XSW)";
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_untrustedXmlAfterVerifyRule,
                            op.Syntax.GetLocation(),
                            message));
                        break;
                    }
                }
            }
        }
    }

    private static bool IsRawZipOpenCall(
        IInvocationOperation inv,
        INamedTypeSymbol? xmlZipPackageReader,
        INamedTypeSymbol? opcPackageReader)
    {
        INamedTypeSymbol? containing = inv.TargetMethod.ContainingType;
        return string.Equals(inv.TargetMethod.Name, "Open", StringComparison.Ordinal)
            && ((xmlZipPackageReader is not null && SymbolEqualityComparer.Default.Equals(containing, xmlZipPackageReader))
                || (opcPackageReader is not null && SymbolEqualityComparer.Default.Equals(containing, opcPackageReader)));
    }

    private static bool IsVerifyOrDecryptCall(
        IInvocationOperation inv,
        WellKnownSymbols symbols,
        INamedTypeSymbol? streamingSig,
        INamedTypeSymbol? iso20022Verifier)
    {
        INamedTypeSymbol? containing = inv.TargetMethod.ContainingType;
        string name = inv.TargetMethod.Name;
        if (symbols.StxXmlEnvelopedSignature is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEnvelopedSignature)
            && string.Equals(name, "Verify", StringComparison.Ordinal))
        {
            return true;
        }

        if (streamingSig is not null
            && SymbolEqualityComparer.Default.Equals(containing, streamingSig)
            && name.StartsWith("Verify", StringComparison.Ordinal))
        {
            return true;
        }

        if (symbols.StxXmlEncryption is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlEncryption)
            && name is "Decrypt" or "DecryptAsync")
        {
            return true;
        }

        if (iso20022Verifier is not null
            && SymbolEqualityComparer.Default.Equals(containing, iso20022Verifier)
            && string.Equals(name, "VerifyEnvelopeAsync", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool IsXmlParseOrDeserializeCall(IInvocationOperation inv, WellKnownSymbols symbols)
    {
        INamedTypeSymbol? containing = inv.TargetMethod.ContainingType;
        string name = inv.TargetMethod.Name;
        if (symbols.StxXmlSerializer is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlSerializer)
            && name is "Deserialize" or "DeserializeAsync" or "DeserializeAsyncEnumerable")
        {
            return true;
        }

        if (symbols.StxDomXmlDocument is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxDomXmlDocument)
            && name is "Parse" or "ParseAsync")
        {
            return true;
        }

        if ((symbols.StxXmlDocumentNode is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlDocumentNode))
            || (symbols.StxXmlElementNode is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlElementNode)))
        {
            return string.Equals(name, "Parse", StringComparison.Ordinal);
        }

        if (symbols.StxXmlJsonTranscoder is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlJsonTranscoder)
            && name is "XmlToJson" or "XmlToJsonAsync")
        {
            return true;
        }

        if (symbols.BclXmlDocument is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXmlDocument)
            && name is "Load" or "LoadXml")
        {
            return true;
        }

        if ((symbols.BclXDocument is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXDocument))
            || (symbols.BclXElement is not null && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXElement)))
        {
            return name is "Parse" or "Load" or "LoadAsync";
        }

        if (symbols.BclXmlReader is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXmlReader)
            && string.Equals(name, "Create", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static ISymbol? ExtractReferencedSymbol(IOperation op)
    {
        for (int depth = 0; depth < 8; depth++)
        {
            op = UnwrapConversion(op);
            switch (op)
            {
                case ILocalReferenceOperation localRef:
                    return localRef.Local;
                case IParameterReferenceOperation paramRef:
                    return paramRef.Parameter;
                case IPropertyReferenceOperation { Property.Name: "Span" or "Memory", Instance: not null } propRef:
                    op = propRef.Instance;
                    continue;
                case IInvocationOperation inv when inv.TargetMethod.Name is "AsSpan" or "AsMemory" or "ToArray":
                    if (inv.Instance is not null)
                    {
                        op = inv.Instance;
                        continue;
                    }
                    if (inv.Arguments.Length > 0)
                    {
                        op = inv.Arguments[0].Value;
                        continue;
                    }
                    return null;
                case IInvocationOperation inv when inv.TargetMethod.Name is "GetString" or "GetBytes"
                    && IsSystemTextEncoding(inv.TargetMethod.ContainingType)
                    && inv.Arguments.Length > 0:
                    op = inv.Arguments[0].Value;
                    continue;
                case IObjectCreationOperation ctor when ctor.Arguments.Length > 0
                    && IsSimpleWrapperType(ctor.Type as INamedTypeSymbol):
                    op = ctor.Arguments[0].Value;
                    continue;
                default:
                    return null;
            }
        }

        return null;
    }

    private static bool IsSystemTextEncoding(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (string.Equals(cur.Name, "Encoding", StringComparison.Ordinal)
                && string.Equals(cur.ContainingNamespace?.ToDisplayString(), "System.Text", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSimpleWrapperType(INamedTypeSymbol? type) =>
        type is not null
        && (type.ToDisplayString() is "System.IO.MemoryStream" or "System.IO.StringReader"
            || (type is { Arity: 1, Name: "ReadOnlySequence" }
                && string.Equals(type.ContainingNamespace?.ToDisplayString(), "System.Buffers", StringComparison.Ordinal)));

    private static bool TryMapHashAlgorithm(string containingTypeFullName, out string? digestAlgorithm)
    {
        digestAlgorithm = containingTypeFullName switch
        {
            "System.Security.Cryptography.SHA256" => "Sha256",
            "System.Security.Cryptography.SHA384" => "Sha384",
            "System.Security.Cryptography.SHA512" => "Sha512",
            _ => null,
        };
        return digestAlgorithm is not null;
    }

    private static bool IsInsideLoop(SyntaxNode node)
    {
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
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

    private static bool AreExplicitArgumentsPositional(IInvocationOperation invocation)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.Explicit && arg.Syntax is ArgumentSyntax { NameColon: not null })
            {
                return false;
            }
        }

        return true;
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

    private static bool IsLocalDisposedOrEscapes(ILocalSymbol local, IOperation rootBlock)
    {
        foreach (IOperation op in rootBlock.Descendants())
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

            if (parent is IReturnOperation or IArgumentOperation or IUsingOperation or IUsingDeclarationOperation)
            {
                return true;
            }

            if (parent is ISimpleAssignmentOperation assign
                && ((assign.Target is not IDiscardOperation && ReferenceEquals(UnwrapConversion(assign.Value), localRef))
                    || ReferenceEquals(UnwrapConversion(assign.Target), localRef)))
            {
                return true;
            }

            if (parent is IConditionalAccessOperation condAccess
                && condAccess.WhenNotNull is IInvocationOperation condInv
                && condInv.TargetMethod.Name is "Dispose" or "DisposeAsync")
            {
                return true;
            }

            if (parent is IInvocationOperation inv
                && inv.Instance is not null
                && ReferenceEquals(UnwrapConversion(inv.Instance), localRef)
                && inv.TargetMethod.Name is "Dispose" or "DisposeAsync")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOutOfOrderNamedArguments(IInvocationOperation invocation)
    {
        if (invocation.Syntax is not InvocationExpressionSyntax invSyntax)
        {
            return false;
        }

        int lastOrdinal = -1;
        foreach (ArgumentSyntax argSyntax in invSyntax.ArgumentList.Arguments)
        {
            foreach (IArgumentOperation argOp in invocation.Arguments)
            {
                if (ReferenceEquals(argOp.Syntax, argSyntax) && argOp.Parameter is not null)
                {
                    if (argOp.Parameter.Ordinal < lastOrdinal)
                    {
                        return true;
                    }

                    lastOrdinal = argOp.Parameter.Ordinal;
                    break;
                }
            }
        }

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

    private static bool HasNamespace(Compilation compilation, string part0, string part1)
    {
        INamespaceSymbol? current = TryGetChildNamespace(compilation.GlobalNamespace, part0);
        return current is not null && TryGetChildNamespace(current, part1) is not null;
    }

    private static bool HasNamespace(Compilation compilation, string part0, string part1, string part2)
    {
        INamespaceSymbol? current = TryGetChildNamespace(compilation.GlobalNamespace, part0);
        if (current is null)
            return false;
        current = TryGetChildNamespace(current, part1);
        return current is not null && TryGetChildNamespace(current, part2) is not null;
    }

    private static INamespaceSymbol? TryGetChildNamespace(INamespaceSymbol parent, string name)
    {
        foreach (INamespaceSymbol child in parent.GetNamespaceMembers())
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    private static void AnalyzeCryptoPlaintextBuffers(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? verifiedSelection,
        INamedTypeSymbol? decryptedResult,
        INamedTypeSymbol? memoryStreamType,
        INamedTypeSymbol? arrayBufferWriterOpen,
        INamedTypeSymbol? cryptoOpsType)
    {
        var zeroedInFinallyPositions = new Dictionary<ILocalSymbol, int>(SymbolEqualityComparer.Default);
        var finallyTryGetBufferAliases = new Dictionary<ILocalSymbol, ILocalSymbol>(SymbolEqualityComparer.Default);
        foreach (IOperation block in context.OperationBlocks)
        {
            CollectZeroedInFinallyLocals(
                block,
                insideFinally: false,
                currentFunction: context.OwningSymbol,
                cryptoOpsType,
                memoryStreamType,
                zeroedInFinallyPositions,
                finallyTryGetBufferAliases);
        }

        foreach (KeyValuePair<ILocalSymbol, ILocalSymbol> alias in finallyTryGetBufferAliases)
        {
            if (zeroedInFinallyPositions.TryGetValue(alias.Key, out int wipeEnd))
            {
                RecordMaxWipePosition(zeroedInFinallyPositions, alias.Value, wipeEnd);
            }
        }

        foreach (IOperation block in context.OperationBlocks)
        {
            ReportCryptoPlaintextBufferDiagnostics(
                block,
                context,
                verifiedSelection,
                decryptedResult,
                memoryStreamType,
                arrayBufferWriterOpen,
                zeroedInFinallyPositions);
        }
    }

    private static void CollectZeroedInFinallyLocals(
        IOperation op,
        bool insideFinally,
        ISymbol currentFunction,
        INamedTypeSymbol? cryptoOpsType,
        INamedTypeSymbol? memoryStreamType,
        Dictionary<ILocalSymbol, int> zeroedInFinallyPositions,
        Dictionary<ILocalSymbol, ILocalSymbol> finallyTryGetBufferAliases)
    {
        // Reset insideFinally when entering a lambda or local function and switch currentFunction to that nested
        // function's symbol: outer locals captured by a callback cannot be credited as wiped by the callback, while
        // locals declared inside the lambda/local function can be credited when wiped in its own finally block.
        if (op is IAnonymousFunctionOperation anonFunc)
        {
            CollectZeroedInFinallyLocals(
                anonFunc.Body,
                insideFinally: false,
                currentFunction: anonFunc.Symbol,
                cryptoOpsType,
                memoryStreamType,
                zeroedInFinallyPositions,
                finallyTryGetBufferAliases);
            return;
        }

        if (op is ILocalFunctionOperation localFunc)
        {
            if (localFunc.Body is not null)
            {
                CollectZeroedInFinallyLocals(
                    localFunc.Body,
                    insideFinally: false,
                    currentFunction: localFunc.Symbol,
                    cryptoOpsType,
                    memoryStreamType,
                    zeroedInFinallyPositions,
                    finallyTryGetBufferAliases);
            }

            return;
        }

        if (op is ITryOperation tryOp)
        {
            CollectZeroedInFinallyLocals(tryOp.Body, insideFinally, currentFunction, cryptoOpsType, memoryStreamType, zeroedInFinallyPositions, finallyTryGetBufferAliases);
            foreach (ICatchClauseOperation catchClause in tryOp.Catches)
            {
                CollectZeroedInFinallyLocals(catchClause, insideFinally, currentFunction, cryptoOpsType, memoryStreamType, zeroedInFinallyPositions, finallyTryGetBufferAliases);
            }

            if (tryOp.Finally is not null)
            {
                CollectZeroedInFinallyLocals(tryOp.Finally, insideFinally: true, currentFunction, cryptoOpsType, memoryStreamType, zeroedInFinallyPositions, finallyTryGetBufferAliases);
            }

            return;
        }

        if (insideFinally && op is IInvocationOperation inv)
        {
            if (cryptoOpsType is not null
                && inv.TargetMethod.IsStatic
                && string.Equals(inv.TargetMethod.Name, "ZeroMemory", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, cryptoOpsType)
                && inv.Arguments.Length == 1
                && TryExtractZeroMemoryTargetLocal(inv.Arguments[0].Value, out ILocalSymbol? wipedLocal)
                && SymbolEqualityComparer.Default.Equals(wipedLocal!.ContainingSymbol, currentFunction))
            {
                RecordMaxWipePosition(zeroedInFinallyPositions, wipedLocal!, inv.Syntax.Span.End);
            }
            else if (memoryStreamType is not null
                && !inv.TargetMethod.IsStatic
                && string.Equals(inv.TargetMethod.Name, "TryGetBuffer", StringComparison.Ordinal)
                && inv.TargetMethod.ContainingType is INamedTypeSymbol owner
                && DerivesFromOrEquals(owner, memoryStreamType)
                && inv.Instance is not null
                && UnwrapConversion(inv.Instance) is ILocalReferenceOperation msRef
                && inv.Arguments.Length == 1
                && TryExtractOutLocal(inv.Arguments[0].Value, out ILocalSymbol? segLocal)
                && SymbolEqualityComparer.Default.Equals(msRef.Local.ContainingSymbol, currentFunction)
                && SymbolEqualityComparer.Default.Equals(segLocal!.ContainingSymbol, currentFunction))
            {
                finallyTryGetBufferAliases[segLocal!] = msRef.Local;
            }
        }

        foreach (IOperation child in op.ChildOperations)
        {
            CollectZeroedInFinallyLocals(child, insideFinally, currentFunction, cryptoOpsType, memoryStreamType, zeroedInFinallyPositions, finallyTryGetBufferAliases);
        }
    }

    private static void RecordMaxWipePosition(Dictionary<ILocalSymbol, int> map, ILocalSymbol local, int position)
    {
        if (!map.TryGetValue(local, out int existing) || position > existing)
        {
            map[local] = position;
        }
    }

    private static bool TryExtractZeroMemoryTargetLocal(IOperation op, out ILocalSymbol? local)
    {
        IOperation current = UnwrapConversion(op);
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

    private static bool TryExtractOutLocal(IOperation op, out ILocalSymbol? local)
    {
        IOperation unwrapped = UnwrapConversion(op);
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

    private static void ReportCryptoPlaintextBufferDiagnostics(
        IOperation op,
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? verifiedSelection,
        INamedTypeSymbol? decryptedResult,
        INamedTypeSymbol? memoryStreamType,
        INamedTypeSymbol? arrayBufferWriterOpen,
        Dictionary<ILocalSymbol, int> zeroedInFinallyPositions)
    {
        switch (op)
        {
            case IInvocationOperation invocation:
                CheckCryptoPlaintextInvocation(
                    invocation,
                    context,
                    verifiedSelection,
                    decryptedResult,
                    memoryStreamType,
                    arrayBufferWriterOpen,
                    zeroedInFinallyPositions);
                break;

            case IObjectCreationOperation creation:
                if (creation.Type is INamedTypeSymbol createdType && IsHighSensitivitySecurityNamespace(createdType.ContainingNamespace))
                {
                    CheckSecurityBufferArguments(
                        creation.Arguments,
                        createdType.Name,
                        context,
                        memoryStreamType,
                        arrayBufferWriterOpen,
                        zeroedInFinallyPositions);
                }
                break;
        }

        foreach (IOperation child in op.ChildOperations)
        {
            ReportCryptoPlaintextBufferDiagnostics(
                child,
                context,
                verifiedSelection,
                decryptedResult,
                memoryStreamType,
                arrayBufferWriterOpen,
                zeroedInFinallyPositions);
        }
    }

    private static void CheckCryptoPlaintextInvocation(
        IInvocationOperation invocation,
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? verifiedSelection,
        INamedTypeSymbol? decryptedResult,
        INamedTypeSymbol? memoryStreamType,
        INamedTypeSymbol? arrayBufferWriterOpen,
        Dictionary<ILocalSymbol, int> zeroedInFinallyPositions)
    {
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? owner = method.ContainingType;
        if (owner is null)
        {
            return;
        }

        // Case 1: Plaintext materialization methods on DecryptedXmlResult and VerifiedXmlSelection
        bool isDecryptedMaterialization = decryptedResult is not null
            && SymbolEqualityComparer.Default.Equals(owner, decryptedResult)
            && method.Name is "ToDecryptedUtf8Bytes" or "ToReconstructedDocumentUtf8Bytes";

        bool isVerifiedMaterialization = verifiedSelection is not null
            && SymbolEqualityComparer.Default.Equals(owner, verifiedSelection)
            && string.Equals(method.Name, "ToUtf8Bytes", StringComparison.Ordinal);

        if (isDecryptedMaterialization || isVerifiedMaterialization)
        {
            if (!IsAssignedToLocalZeroedAfter(invocation, zeroedInFinallyPositions))
            {
                string preferredApi = isDecryptedMaterialization
                    ? "'DeserializeDecrypted<T>()' / 'OpenDecryptedDocument()'"
                    : "'Deserialize<T>()'";
                context.ReportDiagnostic(Diagnostic.Create(
                    s_cryptoPlaintextUnzeroedBufferRule,
                    invocation.Syntax.GetLocation(),
                    $"'{owner.Name}.{method.Name}()' copies sensitive cryptographic plaintext into an unzeroed byte[]; prefer {preferredApi} or scoped span/stream APIs, or wipe the returned array with 'CryptographicOperations.ZeroMemory' in a 'finally' block"));
            }

            return;
        }

        // Case 2: Passing MemoryStream or ArrayBufferWriter<byte> to CoreXml.Cryptography / Saml2 / CoreWCF.Security / As4 APIs
        if (IsHighSensitivitySecurityNamespace(owner.ContainingNamespace))
        {
            CheckSecurityBufferArguments(
                invocation.Arguments,
                $"{owner.Name}.{method.Name}",
                context,
                memoryStreamType,
                arrayBufferWriterOpen,
                zeroedInFinallyPositions);
        }
    }

    private static void CheckSecurityBufferArguments(
        ImmutableArray<IArgumentOperation> arguments,
        string apiName,
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? memoryStreamType,
        INamedTypeSymbol? arrayBufferWriterOpen,
        Dictionary<ILocalSymbol, int> zeroedInFinallyPositions)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            IOperation unwrapped = UnwrapConversion(arg.Value);
            if (unwrapped is ILocalReferenceOperation localRef
                && zeroedInFinallyPositions.TryGetValue(localRef.Local, out int wipeEnd)
                && wipeEnd > arg.Syntax.Span.End)
            {
                continue;
            }

            if (unwrapped.Type is not INamedTypeSymbol argType)
            {
                continue;
            }

            string? bufferTypeName = null;
            if (memoryStreamType is not null && DerivesFromOrEquals(argType, memoryStreamType))
            {
                bufferTypeName = argType.Name;
            }
            else if (arrayBufferWriterOpen is not null
                && SymbolEqualityComparer.Default.Equals(argType.OriginalDefinition, arrayBufferWriterOpen)
                && argType.TypeArguments.Length == 1
                && argType.TypeArguments[0].SpecialType == SpecialType.System_Byte)
            {
                bufferTypeName = "ArrayBufferWriter<byte>";
            }

            if (bufferTypeName is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_cryptoPlaintextUnzeroedBufferRule,
                    arg.Syntax.GetLocation(),
                    $"Passing caller-owned '{bufferTypeName}' to '{apiName}' leaves security or cryptographic payloads unzeroed in caller memory; use 'XmlPooledBufferWriter' or wipe the buffer with 'CryptographicOperations.ZeroMemory' in a 'finally' block"));
            }
        }
    }

    private static bool IsHighSensitivitySecurityNamespace(INamespaceSymbol? ns)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        string fullName = ns.ToDisplayString();
        return string.Equals(fullName, "CoreXml.Cryptography", StringComparison.Ordinal)
            || fullName.StartsWith("CoreXml.Cryptography.", StringComparison.Ordinal)
            || string.Equals(fullName, "CoreXml.Saml2", StringComparison.Ordinal)
            || fullName.StartsWith("CoreXml.Saml2.", StringComparison.Ordinal)
            || string.Equals(fullName, "CoreXml.CoreWCF.Security", StringComparison.Ordinal)
            || fullName.StartsWith("CoreXml.CoreWCF.Security.", StringComparison.Ordinal)
            || string.Equals(fullName, "CoreXml.As4", StringComparison.Ordinal)
            || fullName.StartsWith("CoreXml.As4.", StringComparison.Ordinal);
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
            && UnwrapConversion(assignment.Target) is ILocalReferenceOperation targetRef)
        {
            assignedLocal = targetRef.Local;
        }

        return assignedLocal is not null
            && zeroedPositions.TryGetValue(assignedLocal, out int wipeEnd)
            && wipeEnd > producerOp.Syntax.Span.End;
    }
}
