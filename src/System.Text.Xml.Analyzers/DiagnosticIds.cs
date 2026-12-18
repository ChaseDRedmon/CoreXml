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

    public static string HelpLink(string diagnosticId) => $"{HelpLinkPrefix}{diagnosticId}.md";
}
