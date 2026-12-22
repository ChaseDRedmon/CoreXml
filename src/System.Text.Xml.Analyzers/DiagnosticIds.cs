namespace System.Text.Xml.Analyzers;

internal static class DiagnosticIds
{
    private const string HelpLinkPrefix = "https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/analyzers/";

    // Existing source generator diagnostics (code fixes provided by System.Text.Xml.CodeFixes)
    public const string InvalidSerializerContext = "STXG001";
    public const string UnsupportedModel = "STXG002";
    public const string InvalidGeneratedMetadataMember = "STXG003";
    public const string InvalidGenerationMode = "STXG004";
    public const string InvalidGeneratedRuntimeSetting = "STXG005";
    public const string AmbiguousUnionContract = "STXG006";
    public const string InvalidClosedHierarchyPolymorphism = "STXG007";
    public const string RedundantClosedHierarchyInference = "STXG008";
    public const string InvalidOpenGenericDerivedType = "STXG009";
    public const string InvalidEnumWireName = "STXG010";
    public const string AmbiguousOrInvalidChoiceContract = "STXG011";

    // Core correctness, options, lifetime & security (P26.2)
    public const string InvalidXmlOptions = "STX1001";
    public const string MutatingFrozenOptions = "STX1002";
    public const string IncompatibleAsyncDeserializeOptions = "STX1003";
    public const string UnsafeDtdOrExternalResourceOptIn = "STX1004";
    public const string LegacySerializationAttributeIgnored = "STX1005";
    public const string InvalidSerializationAttributeOrName = "STX1006";
    public const string UndisposedXmlResource = "STX1007";
    public const string EscapingDomView = "STX1008";
    public const string MissingWriterCompletion = "STX1009";
    public const string UnsafeUtf8ReaderSpanAccess = "STX1010";
    public const string MultipleAsyncEnumerableEnumeration = "STX1011";
    public const string NonAotXmlSerializableConverterFactory = "STX1012";

    // Core performance, fast paths & AOT (P26.3)
    public const string UncachedXmlSerializerOptions = "STX2001";
    public const string PreferSerializerContextOverload = "STX2002";
    public const string PassSerializerContextDirectly = "STX2003";
    public const string UseSerializeToUtf8Bytes = "STX2004";
    public const string AvoidUtf8StringDecodeBeforeParse = "STX2005";
    public const string UseAllocationFreeUtf8Equals = "STX2006";
    public const string AvoidUtf16TagInWriterLoop = "STX2007";
    public const string ReuseUtf8WriterInLoop = "STX2008";
    public const string PreferPooledDomForReadOnlyTree = "STX2009";
    public const string PreferHttpPipesOverBodyStreams = "STX2010";

    // Source generator companion analyzers (P26.4)
    public const string UnregisteredContextType = "STX2050";
    public const string MetadataModeDisablesFastHandlers = "STX2051";
    public const string OptionsWithoutSerializableTypes = "STX2052";
    public const string PreserveObjectReferencesRequiresDataContract = "STX2053";
    public const string MissingSourceGeneratorReference = "STX2054";
    public const string ShadowedCultureInfoDisablesFastWriters = "STX2055";

    // Core BCL migration (P26.5 & P26.6)
    public const string MigrateBclXmlSerializer = "STX3001";
    public const string MigrateLegacySerializationAttribute = "STX3002";
    public const string MigrateXmlAttributeOverrides = "STX3003";
    public const string MigrateDataContractSerializer = "STX3004";
    public const string MigrateIXmlSerializable = "STX3005";
    public const string MigrateXmlSerializerNamespaces = "STX3006";
    public const string MigrateXmlLinq = "STX3010";
    public const string MigrateBclXmlDocument = "STX3011";
    public const string MigrateBclXmlReader = "STX3012";
    public const string MigrateBclXmlWriter = "STX3013";
    public const string MigrateXmlSerializerAssembly = "STX3014";

    // System.Net.Http.Xml (P26.7)
    public const string UseHttpStreamingXmlWrite = "STX4001";
    public const string UseHttpStreamingXmlRead = "STX4002";
    public const string PreferHttpXmlAsyncEnumerable = "STX4003";
    public const string PreferHttpSerializerContext = "STX4004";
    public const string UnregisteredHttpContextType = "STX4005";
    public const string UndisposedHttpXmlResource = "STX4006";
    public const string ForwardHttpCancellationToken = "STX4007";
    public const string MigrateManualHttpBclXml = "STX4008";

    // System.Text.Xml.AspNetCore (P26.8)
    public const string PassContextDirectlyToAspNetCore = "STX4020";
    public const string DuplicateBclAndStxFormatters = "STX4021";
    public const string MutatedOptionsAfterAspNetCoreRegistration = "STX4022";
    public const string IncompatibleAspNetCoreAsyncOptions = "STX4023";
    public const string UnnecessaryAllowSynchronousIO = "STX4024";
    public const string InvalidProblemDetailsExtensionKey = "STX4025";
    public const string AspNetCoreSerializerContextAot = "STX4026";
    public const string MigrateAspNetCoreBclXmlFormatters = "STX4027";

    // System.Text.Xml.Json & System.Text.Xml.Json.AspNetCore (P26.9)
    public const string UncachedXmlJsonTranscoder = "STX4040";
    public const string InvalidXmlJsonTranscodeOptions = "STX4041";
    public const string PreferXmlJsonFromContext = "STX4042";
    public const string UnsupportedXmlJsonMetadataModel = "STX4043";
    public const string AvoidXmlJsonRoundTripThroughPoco = "STX4044";
    public const string MigrateNewtonsoftXmlJsonConversion = "STX4045";

    // System.Text.Xml.Compression (P26.10)
    public const string UnboundedZstdDecompression = "STX4060";
    public const string UndisposedZstdResource = "STX4061";
    public const string MissingZstdWriterCompletion = "STX4062";
    public const string PreferZstdSerializerContext = "STX4063";
    public const string IgnoredTryWriteHttpResult = "STX4064";
    public const string InvalidZstdHttpDictionaryNegotiation = "STX4065";
    public const string ZstdDirectoryBuilderOnRequestPath = "STX4066";

    // System.Text.Xml.CoreWCF (P26.11)
    public const string UnsupportedCoreWcfFormat = "STX5001";
    public const string InvalidCoreWcfContextType = "STX5002";
    public const string UnsupportedCoreWcfOperationOrMessageContract = "STX5003";
    public const string InvalidUseSystemTextXmlUsage = "STX5004";
    public const string CoreWcfWsdlAttributeDrift = "STX5005";
    public const string PreferCoreWcfContextAndFaultFormatting = "STX5006";
    public const string MigrateStockCoreWcfToStx = "STX5007";

    // System.Text.Xml.CoreWCF.Security (P26.11)
    public const string SecurityMiddlewareRegisteredAfterServiceModel = "STX5010";
    public const string UndisposedSoapSecurityResource = "STX5011";
    public const string InvalidSoapSecurityOptions = "STX5012";
    public const string MissingSharedReplayCache = "STX5013";
    public const string WeakenedSoapSecurityTrustScope = "STX5014";
    public const string ReparsingWsTrustAssertionWithDom = "STX5015";
    public const string MigrateStockCoreWcfSecurity = "STX5016";

    // System.Text.Xml.Cryptography (P26.12)
    public const string UndisposedXmlCryptoResource = "STX6001";
    public const string ReadUntrustedXmlAfterVerifyOrDecrypt = "STX6002";
    public const string WeakenedXmlCryptoTrustOrSelector = "STX6003";
    public const string InvalidXmlCryptoConfiguration = "STX6004";
    public const string PreferXmlCryptoSerializerContext = "STX6005";
    public const string UseStreamingCanonicalComputeDigest = "STX6006";
    public const string PreferAsyncOrFusedXmlCrypto = "STX6007";
    public const string MigrateLegacyXmlC14nAndUris = "STX6008";
    public const string MigrateLegacySignedAndEncryptedXml = "STX6009";

    // System.Text.Xml.XPath (P26.13)
    public const string InvalidXPathNamespaceOrOptions = "STX7001";
    public const string InvalidXPathExpressionOrPrefix = "STX7002";
    public const string EscapingXPathDocumentOrNode = "STX7003";
    public const string UncachedXPathCompilationOrDocument = "STX7004";
    public const string PreferTypedXPathEvaluation = "STX7005";
    public const string MigrateLegacyBclXPath = "STX7006";

    // System.Text.Xml.Schema (P26.13)
    public const string InvalidSchemaValidationCheckOrOptions = "STX7007";
    public const string UnsafeSchemaValidationOrResolver = "STX7008";
    public const string UncachedSchemaCompilationOrOptions = "STX7009";
    public const string PreferUtf8OrAsyncSchemaValidation = "STX7010";
    public const string MigrateLegacyBclXmlSchema = "STX7011";

    // System.Text.Xml.Schematron (P26.13)
    public const string InvalidSchematronReportCheckOrOptions = "STX7013";
    public const string UnsafeSchematronResolverOrMissingToken = "STX7014";
    public const string UncachedSchematronCompilationOrDocument = "STX7015";
    public const string MigrateXsltSchematronToNative = "STX7016";

    // System.Text.Xml.XPath2 & System.Text.Xml.RelaxNg
    public const string UncachedXPath2Compilation = "STX7020";
    public const string PreferTypedXPath2Evaluation = "STX7021";
    public const string UnsafeXPath2OrRelaxNgConfiguration = "STX7022";
    public const string InvalidRelaxNgOrNvdlResultCheck = "STX7023";
    public const string UncachedRelaxNgOrNvdlOrSyncValidation = "STX7024";

    // System.Text.Xml.Packaging.Zip
    public const string UnsafeZipOrOpcOptIn = "STX8001";
    public const string InvalidZipEntryOrderingOrOverlap = "STX8002";
    public const string MissingZipWriterCompletion = "STX8003";
    public const string PreferStreamingZipPartXml = "STX8004";
    public const string MigrateBclPackagingOrZip = "STX8005";

    // System.Text.Xml.Svg.Sanitizer
    public const string WeakenedSvgSanitizerOptions = "STX8010";
    public const string UncachedOrDecodedSvgSanitizer = "STX8011";

    // System.Text.Xml.Trivia & System.Text.Xml.Localization
    public const string RawXmlInjectionRisk = "STX8020";
    public const string DiscardedXmlSpanPatcherEdits = "STX8021";
    public const string TriviaUtf8FastPath = "STX8022";

    // System.Text.Xml.Catalogs, System.Text.Xml.Linking & System.Text.Xml.DtdInfoset
    public const string UnsafeCatalogLinkingDtdOptIn = "STX8030";
    public const string CatalogResolutionBypass = "STX8031";
    public const string CatalogLinkingDtdPerformance = "STX8032";

    // Trust, verification ordering & regulated messaging (XAdES, ASiC, SAML 2.0, AS4, ISO 20022)
    public const string SyntheticTimestampTokenOutsideTests = "STX8100";
    public const string IncompleteXadesOrAsicConfigurationOrOrder = "STX8101";
    public const string WeakenedSaml2Verification = "STX8102";
    public const string WeakenedAs4Security = "STX8103";
    public const string Iso20022VerificationOrComplianceBypass = "STX8104";
    public const string MigrateManualSaml2OrXadesSignedXml = "STX8105";

    // Industry vertical companion packages
    public const string CheckVerticalValidationOrDeliveryResult = "STX8200";
    public const string UnsafeVerticalSecurityOrComplianceOptIn = "STX8201";
    public const string UnvalidatedBuildPathContainment = "STX8202";
    public const string UncachedVerticalCompilationOrUtf8FastPath = "STX8203";

    // Cryptographic lifecycle & deprecation governance
    public const string DeprecatedXmlSecurityProfile = "STX9001";
    public const string ClassicalKeyBelowStrictFloor = "STX9002";
    public const string DeprecatedXmlCryptoAlgorithm = "STX9003";
    public const string LegacyCompatCryptoDependency = "STX9004";
    public const string PreferPssOrEcdsaOverRsaPkcs1 = "STX9005";
    public const string UnauthenticatedLegacyCbcEncryption = "STX9006";
    public const string DeprecatedLegacyCryptoApi = "STX9007";
    public const string PostQuantumPresetAvailable = "STX9008";
    public const string UnquarantinedEvictedAlgorithmUri = "STX9009";

    public static string HelpLink(string diagnosticId) => $"{HelpLinkPrefix}{diagnosticId}.md";
}
