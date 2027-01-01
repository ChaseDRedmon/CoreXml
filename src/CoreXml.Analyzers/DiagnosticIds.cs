namespace CoreXml.Analyzers;

internal static class DiagnosticIds
{
    private const string HelpLinkPrefix = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/";

    // Existing source generator diagnostics (code fixes provided by CoreXml.CodeFixes)
    public const string InvalidSerializerContext = "CXMLG001";
    public const string UnsupportedModel = "CXMLG002";
    public const string InvalidGeneratedMetadataMember = "CXMLG003";
    public const string InvalidGenerationMode = "CXMLG004";
    public const string InvalidGeneratedRuntimeSetting = "CXMLG005";
    public const string AmbiguousUnionContract = "CXMLG006";
    public const string InvalidClosedHierarchyPolymorphism = "CXMLG007";
    public const string RedundantClosedHierarchyInference = "CXMLG008";
    public const string InvalidOpenGenericDerivedType = "CXMLG009";
    public const string InvalidEnumWireName = "CXMLG010";
    public const string AmbiguousOrInvalidChoiceContract = "CXMLG011";
    public const string Tier1FastPathBailout = "CXMLG012";

    // Core correctness, options, lifetime & security (P26.2)
    public const string InvalidXmlOptions = "CXML1001";
    public const string MutatingFrozenOptions = "CXML1002";
    public const string IncompatibleAsyncDeserializeOptions = "CXML1003";
    public const string UnsafeDtdOrExternalResourceOptIn = "CXML1004";
    public const string LegacySerializationAttributeIgnored = "CXML1005";
    public const string InvalidSerializationAttributeOrName = "CXML1006";
    public const string UndisposedXmlResource = "CXML1007";
    public const string EscapingDomView = "CXML1008";
    public const string MissingWriterCompletion = "CXML1009";
    public const string UnsafeUtf8ReaderSpanAccess = "CXML1010";
    public const string MultipleAsyncEnumerableEnumeration = "CXML1011";
    public const string NonAotXmlSerializableConverterFactory = "CXML1012";
    public const string ExcessiveCoreResourceQuota = "CXML1013";
    public const string DisabledBufferZeroingOptOut = "CXML1014";
    public const string CallerOwnedBufferNotZeroed = "CXML1015";

    // Core performance, fast paths & AOT (P26.3)
    public const string UncachedXmlSerializerOptions = "CXML2001";
    public const string PreferSerializerContextOverload = "CXML2002";
    public const string PassSerializerContextDirectly = "CXML2003";
    public const string UseSerializeToUtf8Bytes = "CXML2004";
    public const string AvoidUtf8StringDecodeBeforeParse = "CXML2005";
    public const string UseAllocationFreeUtf8Equals = "CXML2006";
    public const string AvoidUtf16TagInWriterLoop = "CXML2007";
    public const string ReuseUtf8WriterInLoop = "CXML2008";
    public const string PreferPooledDomForReadOnlyTree = "CXML2009";
    public const string PreferHttpPipesOverBodyStreams = "CXML2010";

    // Source generator companion analyzers (P26.4)
    public const string UnregisteredContextType = "CXML2050";
    public const string MetadataModeDisablesFastHandlers = "CXML2051";
    public const string OptionsWithoutSerializableTypes = "CXML2052";
    public const string PreserveObjectReferencesRequiresDataContract = "CXML2053";
    public const string MissingSourceGeneratorReference = "CXML2054";
    public const string ShadowedCultureInfoDisablesFastWriters = "CXML2055";

    // Core BCL migration (P26.5 & P26.6)
    public const string MigrateBclXmlSerializer = "CXML3001";
    public const string MigrateLegacySerializationAttribute = "CXML3002";
    public const string MigrateXmlAttributeOverrides = "CXML3003";
    public const string MigrateDataContractSerializer = "CXML3004";
    public const string MigrateIXmlSerializable = "CXML3005";
    public const string MigrateXmlSerializerNamespaces = "CXML3006";
    public const string MigrateXmlLinq = "CXML3010";
    public const string MigrateBclXmlDocument = "CXML3011";
    public const string MigrateBclXmlReader = "CXML3012";
    public const string MigrateBclXmlWriter = "CXML3013";
    public const string MigrateXmlSerializerAssembly = "CXML3014";

    // CoreXml.Http (P26.7)
    public const string UseHttpStreamingXmlWrite = "CXML4001";
    public const string UseHttpStreamingXmlRead = "CXML4002";
    public const string PreferHttpXmlAsyncEnumerable = "CXML4003";
    public const string PreferHttpSerializerContext = "CXML4004";
    public const string UnregisteredHttpContextType = "CXML4005";
    public const string UndisposedHttpXmlResource = "CXML4006";
    public const string ForwardHttpCancellationToken = "CXML4007";
    public const string MigrateManualHttpBclXml = "CXML4008";

    // CoreXml.AspNetCore (P26.8)
    public const string PassContextDirectlyToAspNetCore = "CXML4020";
    public const string DuplicateBclAndStxFormatters = "CXML4021";
    public const string MutatedOptionsAfterAspNetCoreRegistration = "CXML4022";
    public const string IncompatibleAspNetCoreAsyncOptions = "CXML4023";
    public const string UnnecessaryAllowSynchronousIO = "CXML4024";
    public const string InvalidProblemDetailsExtensionKey = "CXML4025";
    public const string AspNetCoreSerializerContextAot = "CXML4026";
    public const string MigrateAspNetCoreBclXmlFormatters = "CXML4027";

    // CoreXml.Json & CoreXml.Json.AspNetCore (P26.9)
    public const string UncachedXmlJsonTranscoder = "CXML4040";
    public const string InvalidXmlJsonTranscodeOptions = "CXML4041";
    public const string PreferXmlJsonFromContext = "CXML4042";
    public const string UnsupportedXmlJsonMetadataModel = "CXML4043";
    public const string AvoidXmlJsonRoundTripThroughPoco = "CXML4044";
    public const string MigrateNewtonsoftXmlJsonConversion = "CXML4045";

    // CoreXml.Compression (P26.10)
    public const string UnboundedZstdDecompression = "CXML4060";
    public const string UndisposedZstdResource = "CXML4061";
    public const string MissingZstdWriterCompletion = "CXML4062";
    public const string PreferZstdSerializerContext = "CXML4063";
    public const string IgnoredTryWriteHttpResult = "CXML4064";
    public const string InvalidZstdHttpDictionaryNegotiation = "CXML4065";
    public const string ZstdDirectoryBuilderOnRequestPath = "CXML4066";

    // CoreXml.CoreWCF (P26.11)
    public const string UnsupportedCoreWcfFormat = "CXML5001";
    public const string InvalidCoreWcfContextType = "CXML5002";
    public const string UnsupportedCoreWcfOperationOrMessageContract = "CXML5003";
    public const string InvalidUseSystemTextXmlUsage = "CXML5004";
    public const string CoreWcfWsdlAttributeDrift = "CXML5005";
    public const string PreferCoreWcfContextAndFaultFormatting = "CXML5006";
    public const string MigrateStockCoreWcfToStx = "CXML5007";

    // CoreXml.CoreWCF.Security (P26.11)
    public const string SecurityMiddlewareRegisteredAfterServiceModel = "CXML5010";
    public const string UndisposedSoapSecurityResource = "CXML5011";
    public const string InvalidSoapSecurityOptions = "CXML5012";
    public const string MissingSharedReplayCache = "CXML5013";
    public const string WeakenedSoapSecurityTrustScope = "CXML5014";
    public const string ReparsingWsTrustAssertionWithDom = "CXML5015";
    public const string MigrateStockCoreWcfSecurity = "CXML5016";

    // CoreXml.Cryptography (P26.12)
    public const string UndisposedXmlCryptoResource = "CXML6001";
    public const string ReadUntrustedXmlAfterVerifyOrDecrypt = "CXML6002";
    public const string WeakenedXmlCryptoTrustOrSelector = "CXML6003";
    public const string InvalidXmlCryptoConfiguration = "CXML6004";
    public const string PreferXmlCryptoSerializerContext = "CXML6005";
    public const string UseStreamingCanonicalComputeDigest = "CXML6006";
    public const string PreferAsyncOrFusedXmlCrypto = "CXML6007";
    public const string MigrateLegacyXmlC14nAndUris = "CXML6008";
    public const string MigrateLegacySignedAndEncryptedXml = "CXML6009";
    public const string CryptoPlaintextUnzeroedBuffer = "CXML6010";

    // CoreXml.XPath (P26.13)
    public const string InvalidXPathNamespaceOrOptions = "CXML7001";
    public const string InvalidXPathExpressionOrPrefix = "CXML7002";
    public const string EscapingXPathDocumentOrNode = "CXML7003";
    public const string UncachedXPathCompilationOrDocument = "CXML7004";
    public const string PreferTypedXPathEvaluation = "CXML7005";
    public const string MigrateLegacyBclXPath = "CXML7006";

    // CoreXml.Schema (P26.13)
    public const string InvalidSchemaValidationCheckOrOptions = "CXML7007";
    public const string UnsafeSchemaValidationOrResolver = "CXML7008";
    public const string UncachedSchemaCompilationOrOptions = "CXML7009";
    public const string PreferUtf8OrAsyncSchemaValidation = "CXML7010";
    public const string MigrateLegacyBclXmlSchema = "CXML7011";

    // CoreXml.Schematron (P26.13)
    public const string InvalidSchematronReportCheckOrOptions = "CXML7013";
    public const string UnsafeSchematronResolverOrMissingToken = "CXML7014";
    public const string UncachedSchematronCompilationOrDocument = "CXML7015";
    public const string MigrateXsltSchematronToNative = "CXML7016";

    // CoreXml.XPath2 & CoreXml.RelaxNg
    public const string UncachedXPath2Compilation = "CXML7020";
    public const string PreferTypedXPath2Evaluation = "CXML7021";
    public const string UnsafeXPath2OrRelaxNgConfiguration = "CXML7022";
    public const string InvalidRelaxNgOrNvdlResultCheck = "CXML7023";
    public const string UncachedRelaxNgOrNvdlOrSyncValidation = "CXML7024";

    // CoreXml.Packaging.Zip
    public const string UnsafeZipOrOpcOptIn = "CXML8001";
    public const string InvalidZipEntryOrderingOrOverlap = "CXML8002";
    public const string MissingZipWriterCompletion = "CXML8003";
    public const string PreferStreamingZipPartXml = "CXML8004";
    public const string MigrateBclPackagingOrZip = "CXML8005";

    // CoreXml.Svg.Sanitizer
    public const string WeakenedSvgSanitizerOptions = "CXML8010";
    public const string UncachedOrDecodedSvgSanitizer = "CXML8011";

    // CoreXml.Trivia & CoreXml.Localization
    public const string RawXmlInjectionRisk = "CXML8020";
    public const string DiscardedXmlSpanPatcherEdits = "CXML8021";
    public const string TriviaUtf8FastPath = "CXML8022";

    // CoreXml.Catalogs, CoreXml.Linking & CoreXml.DtdInfoset
    public const string UnsafeCatalogLinkingDtdOptIn = "CXML8030";
    public const string CatalogResolutionBypass = "CXML8031";
    public const string CatalogLinkingDtdPerformance = "CXML8032";

    // Trust, verification ordering & regulated messaging (XAdES, ASiC, SAML 2.0, AS4, ISO 20022)
    public const string SyntheticTimestampTokenOutsideTests = "CXML8100";
    public const string IncompleteXadesOrAsicConfigurationOrOrder = "CXML8101";
    public const string WeakenedSaml2Verification = "CXML8102";
    public const string WeakenedAs4Security = "CXML8103";
    public const string Iso20022VerificationOrComplianceBypass = "CXML8104";
    public const string MigrateManualSaml2OrXadesSignedXml = "CXML8105";

    // Industry vertical companion packages
    public const string CheckVerticalValidationOrDeliveryResult = "CXML8200";
    public const string UnsafeVerticalSecurityOrComplianceOptIn = "CXML8201";
    public const string UnvalidatedBuildPathContainment = "CXML8202";
    public const string UncachedVerticalCompilationOrUtf8FastPath = "CXML8203";

    // Cryptographic lifecycle & deprecation governance
    public const string DeprecatedXmlSecurityProfile = "CXML9001";
    public const string ClassicalKeyBelowStrictFloor = "CXML9002";
    public const string DeprecatedXmlCryptoAlgorithm = "CXML9003";
    public const string LegacyCompatCryptoDependency = "CXML9004";
    public const string PreferPssOrEcdsaOverRsaPkcs1 = "CXML9005";
    public const string UnauthenticatedLegacyCbcEncryption = "CXML9006";
    public const string DeprecatedLegacyCryptoApi = "CXML9007";
    public const string PostQuantumPresetAvailable = "CXML9008";
    public const string UnquarantinedEvictedAlgorithmUri = "CXML9009";

    public static string HelpLink(string diagnosticId) => $"{HelpLinkPrefix}{diagnosticId}.md";
}
