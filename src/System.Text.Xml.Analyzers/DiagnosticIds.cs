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

    public static string HelpLink(string diagnosticId) => $"{HelpLinkPrefix}{diagnosticId}.md";
}
