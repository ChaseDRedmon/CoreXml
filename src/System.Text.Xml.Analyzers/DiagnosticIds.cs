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

    public static string HelpLink(string diagnosticId) => $"{HelpLinkPrefix}{diagnosticId}.md";
}
