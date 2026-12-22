using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Verticals;

/// <summary>
/// Metadata-driven analyzer covering industry vertical companion packages
/// (<c>STX8200</c>–<c>STX8203</c>). Each vertical descriptor entry is gated via
/// <see cref="Compilation.GetTypeByMetadataName(string)"/> in
/// <see cref="AnalysisContext.RegisterCompilationStartAction"/> so unreferenced verticals
/// incur zero analysis overhead.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IndustryVerticalsAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string MemberNameProperty = "MemberName";
    public const string ReplacementMethodProperty = "ReplacementMethod";
    public const string ReplacementParamNameProperty = "ReplacementParamName";
    public const string CountOnLeftProperty = "CountOnLeft";
    public const string IsNegatedProperty = "IsNegated";

    public const string FixKindReplaceCountWithPassMember = "ReplaceCountWithPassMember";
    public const string FixKindUnwrapUtf8GetString = "UnwrapUtf8GetString";
    public const string FixKindReplaceWriteToStringGetBytes = "ReplaceWriteToStringGetBytes";
    public const string FixKindHoistCompiled = "HoistCompiled";

    private static readonly DiagnosticDescriptor s_checkResultRule = new(
        DiagnosticIds.CheckVerticalValidationOrDeliveryResult,
        "Check vertical validation, delivery, and path-containment results",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.CheckVerticalValidationOrDeliveryResult));

    private static readonly DiagnosticDescriptor s_unsafeOptInRule = new(
        DiagnosticIds.UnsafeVerticalSecurityOrComplianceOptIn,
        "Review weakened vertical security, DTD, network, privacy, or compliance opt-ins",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeVerticalSecurityOrComplianceOptIn));

    private static readonly DiagnosticDescriptor s_buildPathContainmentRule = new(
        DiagnosticIds.UnvalidatedBuildPathContainment,
        "Validate build-file paths with BuildPathContainmentPolicy",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnvalidatedBuildPathContainment));

    private static readonly DiagnosticDescriptor s_performanceRule = new(
        DiagnosticIds.UncachedVerticalCompilationOrUtf8FastPath,
        "Cache compiled vertical assets and prefer UTF-8 fast paths",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedVerticalCompilationOrUtf8FastPath));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_checkResultRule,
        s_unsafeOptInRule,
        s_buildPathContainmentRule,
        s_performanceRule,
    ];

    // ------------------------------------------------------------------
    // STX8200 metadata tables (verified against live PublicAPI.Unshipped.txt)
    // ------------------------------------------------------------------

    private static readonly ResultDescriptor[] s_resultDescriptors =
    [
        new("System.Text.Xml.EInvoicing.EInvoicingValidationResult", "IsValid", "Truncated", "Findings"),
        new("System.Text.Xml.TaxFiling.TaxFilingValidationResult", "IsValid", "Truncated", "Diagnostics"),
        new("System.Text.Xml.Fpml.FpmlRuleValidationResult", "IsValid", null, "Violations"),
        new("System.Text.Xml.Xbrl.XdtValidationResult", "IsValid", null, "Findings"),
        new("System.Text.Xml.Xbrl.XbrlFormulaResult", "Passed", null, null),
        new("System.Text.Xml.CodeLists.CvaValidationResult", "IsValid", "Truncated", "Violations"),
        new("System.Text.Xml.Niem.NiemValidationResult", "IsValid", null, "Diagnostics"),
        new("System.Text.Xml.LegalDocML.AkomaNtosoDocument", "IsValid", null, "Diagnostics"),
        new("System.Text.Xml.Epub.EpubValidationResult", "IsValid", null, "Diagnostics", "RequiresDownstreamHtmlSanitizationAndCsp"),
        new("System.Text.Xml.Publishing.DocBookProcessResult", "IsValid", null, "Diagnostics"),
        new("System.Text.Xml.Publishing.PublishingProfileValidationResult", "IsValid", null, "Diagnostics"),
        new("System.Text.Xml.S1000D.BrexValidationResult", "IsValid", "Truncated", "Diagnostics"),
        new("System.Text.Xml.Geospatial.Metadata.Iso19115ValidationResult", "IsValid", null, "Issues"),
        new("System.Text.Xml.Geospatial.Metadata.Iso19115GeographicBoundingBox", "IsValid", null, null, TrackPropertyInitializer: true),
        new("System.Text.Xml.Media.TimedText.TtmlValidationResult", "IsValid", null, "Issues"),
        new("System.Text.Xml.Media.Imf.ImfAssetVerificationResult", "IsValid", null, null),
        new("System.Text.Xml.Media.Imf.ImfPackageVerificationReport", "AllValid", null, null),
        new("System.Text.Xml.BuildTools.BuildPathValidationResult", "IsAllowed", null, null),
    ];

    private static readonly MethodDescriptor[] s_mustUseReturnDescriptors =
    [
        new("System.Text.Xml.ReliableMessaging.WsRmSequenceManager", "RecordInboundMessage", "Inspect the returned 'WsRmDeliveryResult' from 'WsRmSequenceManager.RecordInboundMessage' to handle duplicates, gaps, and out-of-order deliveries"),
        new("System.Text.Xml.Media.Imf.ImfIntegrityVerifier", "VerifyLegacySha1BitRotNonCryptographic", "Inspect the boolean return value from 'ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic'"),
    ];

    // ------------------------------------------------------------------
    // STX8201 metadata tables (verified against live PublicAPI.Unshipped.txt)
    // ------------------------------------------------------------------

    private static readonly BoolPropertyOptInDescriptor[] s_boolOptInDescriptors =
    [
        // Wsdl
        new("System.Text.Xml.Wsdl.WsdlParseOptions", "AllowRpcEncoded", true, "Enabling 'WsdlParseOptions.AllowRpcEncoded' opts into legacy RPC/encoded SOAP contracts; keep it false unless explicitly required"),
        // ReliableMessaging
        new("System.Text.Xml.ReliableMessaging.WsRmAckRequested", "MustUnderstand", false, "Setting 'WsRmAckRequested.MustUnderstand' to false weakens WS-ReliableMessaging header enforcement"),
        // Epub
        new("System.Text.Xml.Epub.EpubValidationOptions", "SanitizeEmbeddedSvg", false, "Disabling 'EpubValidationOptions.SanitizeEmbeddedSvg' leaves embedded SVG content unsanitized"),
        new("System.Text.Xml.Epub.EpubValidationOptions", "ValidateContentDocuments", false, "Disabling 'EpubValidationOptions.ValidateContentDocuments' skips XHTML content-document validation"),
        // Localization
        new("System.Text.Xml.Localization.ResxReaderOptions", "AllowFileRefs", true, "Enabling 'ResxReaderOptions.AllowFileRefs' permits external ResX file-reference resolution; ensure a containment RepositoryRoot is configured"),
        new("System.Text.Xml.Localization.ResxReaderOptions", "AllowPrimitives", true, "Enabling 'ResxReaderOptions.AllowPrimitives' expands accepted ResX deserialization types; keep it false unless required"),
        new("System.Text.Xml.Localization.ResxReaderOptions", "CheckFilesystemSymlinks", false, "Disabling 'ResxReaderOptions.CheckFilesystemSymlinks' weakens symlink-escape protection for ResX file references"),
        // Publishing
        new("System.Text.Xml.Publishing.DitaMapOptions", "AllowInternalSubset", true, "Enabling 'DitaMapOptions.AllowInternalSubset' expands DTD parsing surface; keep it false for untrusted DITA content"),
        new("System.Text.Xml.Publishing.DocBookProcessOptions", "ValidateAssemblyReferences", false, "Disabling 'DocBookProcessOptions.ValidateAssemblyReferences' skips DocBook assembly reference integrity checks"),
        // S1000D
        new("System.Text.Xml.S1000D.CsdbPackageOptions", "EnableDtdInfosetForUnparsedEntities", true, "Enabling 'CsdbPackageOptions.EnableDtdInfosetForUnparsedEntities' opts into DTD infoset parsing; keep it false unless legacy unparsed entities are required"),
        new("System.Text.Xml.S1000D.CsdbPackageOptions", "PrivacySafeDiagnostics", false, "Disabling 'CsdbPackageOptions.PrivacySafeDiagnostics' may expose local paths or document values in diagnostics"),
        new("System.Text.Xml.S1000D.ApplicabilityEvaluationOptions", "PrivacySafeDiagnostics", false, "Disabling 'ApplicabilityEvaluationOptions.PrivacySafeDiagnostics' may expose raw applicability values in diagnostics"),
        new("System.Text.Xml.S1000D.BrexValidationOptions", "PrivacySafeDiagnostics", false, "Disabling 'BrexValidationOptions.PrivacySafeDiagnostics' may expose raw XML values in diagnostics"),
        // Media.Imf
        new("System.Text.Xml.Media.Imf.ImfOptions", "AllowLegacySha1BitRotCheck", true, "Enabling 'ImfOptions.AllowLegacySha1BitRotCheck' allows non-cryptographic SHA-1 bit-rot checks; prefer SHA-256 or stronger for integrity verification"),
        // EInvoicing
        new("System.Text.Xml.EInvoicing.EInvoicingValidationOptions", "ValidateSchematron", false, "Disabling 'EInvoicingValidationOptions.ValidateSchematron' skips EN 16931 / profile Schematron compliance checks"),
        // Geospatial.Metadata
        new("System.Text.Xml.Geospatial.Metadata.Iso19115ValidationOptions", "RunInspireSchematron", false, "Disabling 'Iso19115ValidationOptions.RunInspireSchematron' skips INSPIRE Schematron compliance checks"),
        new("System.Text.Xml.Geospatial.Metadata.Iso19115ValidationOptions", "RequireReferenceSystem", false, "Disabling 'Iso19115ValidationOptions.RequireReferenceSystem' skips ISO 19115 reference-system presence validation"),
        // Geospatial.Gpx
        new("System.Text.Xml.Geospatial.Gpx.GpxOptions", "RequireGpx11Namespace", false, "Disabling 'GpxOptions.RequireGpx11Namespace' relaxes GPX 1.1 namespace enforcement"),
        new("System.Text.Xml.Geospatial.Gpx.GpxOptions", "RequireVersion11", false, "Disabling 'GpxOptions.RequireVersion11' relaxes GPX 1.1 version enforcement"),
        // Geospatial.Kml
        new("System.Text.Xml.Geospatial.Kml.KmlOptions", "RequireKmlNamespace", false, "Disabling 'KmlOptions.RequireKmlNamespace' relaxes KML namespace enforcement"),
        new("System.Text.Xml.Geospatial.Kml.KmzPackageOptions", "AllowFallbackRootKml", true, "Enabling 'KmzPackageOptions.AllowFallbackRootKml' weakens strict doc.kml entry selection in KMZ packages"),
        // Geospatial.Gml
        new("System.Text.Xml.Geospatial.Gml.GmlCoordinateOptions", "AllowNonFinite", true, "Enabling 'GmlCoordinateOptions.AllowNonFinite' accepts NaN/Infinity coordinates in GML input"),
        new("System.Text.Xml.Geospatial.Gml.GmlCoordinateOptions", "RequireGmlNamespace", false, "Disabling 'GmlCoordinateOptions.RequireGmlNamespace' relaxes GML namespace enforcement"),
        new("System.Text.Xml.Geospatial.Gml.GmlReferenceOptions", "RejectDuplicateIds", false, "Disabling 'GmlReferenceOptions.RejectDuplicateIds' allows ambiguous duplicate gml:id values"),
        // LegalDocML
        new("System.Text.Xml.LegalDocML.AkomaNtosoOptions", "RequireNamespace", false, "Disabling 'AkomaNtosoOptions.RequireNamespace' relaxes Akoma Ntoso namespace enforcement"),
        new("System.Text.Xml.LegalDocML.AkomaNtosoOptions", "ValidateFrbrUris", false, "Disabling 'AkomaNtosoOptions.ValidateFrbrUris' skips FRBR URI validation on Akoma Ntoso documents"),
        // Manufacturing
        new("System.Text.Xml.Manufacturing.StepXmlReaderOptions", "PrivacySafeDiagnostics", false, "Disabling 'StepXmlReaderOptions.PrivacySafeDiagnostics' may leak sensitive CAD paths or entity values in diagnostics"),
        new("System.Text.Xml.Manufacturing.Ipc2581ReaderOptions", "PrivacySafeDiagnostics", false, "Disabling 'Ipc2581ReaderOptions.PrivacySafeDiagnostics' may leak sensitive manufacturing values in diagnostics"),
        new("System.Text.Xml.Manufacturing.QifDocumentOptions", "PrivacySafeDiagnostics", false, "Disabling 'QifDocumentOptions.PrivacySafeDiagnostics' may leak sensitive metrology values in diagnostics"),
        // CodeLists
        new("System.Text.Xml.CodeLists.CodeListOptions", "PrivacySafeDiagnostics", false, "Disabling 'CodeListOptions.PrivacySafeDiagnostics' may expose code-list values or paths in diagnostics"),
        // BuildTools
        new("System.Text.Xml.BuildTools.MavenInterpolationOptions", "FailOnUnresolved", false, "Disabling 'MavenInterpolationOptions.FailOnUnresolved' silently retains unresolved Maven property expressions"),
        // Catalogs (when referenced alongside verticals)
        new("System.Text.Xml.Catalogs.XmlCatalogOptions", "AllowDtd", true, "Enabling 'XmlCatalogOptions.AllowDtd' expands DTD parsing surface on XML catalogs"),
        new("System.Text.Xml.Catalogs.XmlCatalogOptions", "PrivacySafeDiagnostics", false, "Disabling 'XmlCatalogOptions.PrivacySafeDiagnostics' may expose local filesystem paths in catalog diagnostics"),
    ];

    private static readonly BoolParamOptInDescriptor[] s_boolParamDescriptors =
    [
        new("System.Text.Xml.ReliableMessaging.WsRmSequenceHeader", ".ctor", "mustUnderstand", false, "Passing 'mustUnderstand: false' to 'WsRmSequenceHeader' weakens SOAP header enforcement"),
        new("System.Text.Xml.ReliableMessaging.WsRmAckRequested", ".ctor", "MustUnderstand", false, "Passing 'MustUnderstand: false' to 'WsRmAckRequested' weakens SOAP header enforcement"),
        new("System.Text.Xml.Localization.ResxSafeReader", "ParseAndValidateFileRef", "checkFilesystemSymlinks", false, "Passing 'checkFilesystemSymlinks: false' weakens symlink-escape protection on ResX file references"),
        new("System.Text.Xml.Localization.ResxSafeWriter", "Write", "checkFilesystemSymlinks", false, "Passing 'checkFilesystemSymlinks: false' weakens symlink-escape protection when writing ResX entries"),
        new("System.Text.Xml.Localization.ResxSafeWriter", "WriteToUtf8Bytes", "checkFilesystemSymlinks", false, "Passing 'checkFilesystemSymlinks: false' weakens symlink-escape protection when writing ResX entries"),
        new("System.Text.Xml.BuildTools.BuildPathContainmentPolicy", ".ctor", "checkFilesystemSymlinks", false, "Passing 'checkFilesystemSymlinks: false' weakens symlink-escape protection in 'BuildPathContainmentPolicy'"),
        new("System.Text.Xml.Media.Imf.SmpteSt4302TrustPolicy", ".ctor", "enforceValidityWindow", false, "Passing 'enforceValidityWindow: false' disables certificate validity-window checks in 'SmpteSt4302TrustPolicy'"),
        new("System.Text.Xml.Media.Imf.SmpteSt4302TrustPolicy", ".ctor", "requireDigitalSignatureKeyUsage", false, "Passing 'requireDigitalSignatureKeyUsage: false' disables digitalSignature KeyUsage checks in 'SmpteSt4302TrustPolicy'"),
        new("System.Text.Xml.Media.Imf.SmpteSt4302TrustPolicy", "CreateStrictClassical", "enforceValidityWindow", false, "Passing 'enforceValidityWindow: false' disables certificate validity-window checks in 'SmpteSt4302TrustPolicy.CreateStrictClassical'"),
        new("System.Text.Xml.Media.Imf.SmpteSt4302TrustPolicy", "CreateStrictClassical", "requireDigitalSignatureKeyUsage", false, "Passing 'requireDigitalSignatureKeyUsage: false' disables digitalSignature KeyUsage checks in 'SmpteSt4302TrustPolicy.CreateStrictClassical'"),
        new("System.Text.Xml.Xbrl.InlineXbrlExtractor", "Extract", "requireLanguageOnNonNumeric", false, "Passing 'requireLanguageOnNonNumeric: false' disables Inline XBRL non-numeric language validation"),
        new("System.Text.Xml.S1000D.ActTable", "Parse", "privacySafeDiagnostics", false, "Passing 'privacySafeDiagnostics: false' may expose raw XML values in S1000D diagnostics"),
        new("System.Text.Xml.S1000D.BrexDocument", "Parse", "privacySafeDiagnostics", false, "Passing 'privacySafeDiagnostics: false' may expose raw XML values in S1000D diagnostics"),
        new("System.Text.Xml.S1000D.CctTable", "Parse", "privacySafeDiagnostics", false, "Passing 'privacySafeDiagnostics: false' may expose raw XML values in S1000D diagnostics"),
        new("System.Text.Xml.S1000D.PctTable", "Parse", "privacySafeDiagnostics", false, "Passing 'privacySafeDiagnostics: false' may expose raw XML values in S1000D diagnostics"),
    ];

    private static readonly LimitOptionDescriptor[] s_limitOptionDescriptors =
    [
        new("System.Text.Xml.Wsdl.WsdlParseOptions", ["MaxDepth", "MaxDocumentBytes", "MaxDocuments", "MaxImportDepth", "MaxOperations", "MaxTotalBytes"]),
        new("System.Text.Xml.ReliableMessaging.WsRmLimits", ["MaxAcknowledgementRanges", "MaxActiveSequences", "MaxHeaderBytes", "MaxIdentifierLength", "MaxMessageNumber", "MaxNacks", "MaxWindowSize", "MaxXmlAttributes", "MaxXmlDepth"]),
        new("System.Text.Xml.Xbrl.XbrlLimits", ["MaxCompressionRatio", "MaxContexts", "MaxContinuationDepth", "MaxCsvBytes", "MaxCsvRows", "MaxDepth", "MaxDocumentBytes", "MaxDtsDocuments", "MaxEntries", "MaxEntryBytes", "MaxFacts", "MaxTotalBytes", "MaxUnits"]),
        new("System.Text.Xml.Fpml.FpmlLimits", ["MaxDepth", "MaxDocumentBytes", "MaxExpandedReferences", "MaxParties", "MaxReferenceDepth", "MaxReferences", "MaxTrades"]),
        new("System.Text.Xml.EInvoicing.EInvoicingValidationOptions", ["MaxDepth", "MaxFindings", "MaxInputBytes", "MaxLines", "MaxTaxSubtotals", "MaxXPathSteps"]),
        new("System.Text.Xml.TaxFiling.TaxFilingValidationOptions", ["MaxAttributes", "MaxDepth", "MaxDiagnostics", "MaxDocumentBytes", "MaxNameLength", "MaxTextBytes", "MaxZipCompressionRatio", "MaxZipEntries", "MaxZipEntryBytes", "MaxZipTotalBytes"]),
        new("System.Text.Xml.LegalDocML.AkomaNtosoOptions", ["MaxAmendments", "MaxDepth", "MaxInputBytes", "MaxProvisions"]),
        new("System.Text.Xml.Niem.NiemIepdOptions", ["MaxCatalogBytes", "MaxCompressionRatio", "MaxDepth", "MaxEntries", "MaxSchemaBytes", "MaxTotalBytes"]),
        new("System.Text.Xml.CodeLists.CodeListOptions", ["MaxBytes", "MaxColumns", "MaxDepth", "MaxRows", "MaxStringLength", "MaxValuesPerRow"]),
        new("System.Text.Xml.CodeLists.CvaOptions", ["MaxBytes", "MaxContexts", "MaxDepth", "MaxIncludeDepth", "MaxValueLists"]),
        new("System.Text.Xml.CodeLists.CvaValidationOptions", ["MaxDiagnostics"]),
        new("System.Text.Xml.Epub.EpubPackageLimits", ["MaxEncryptedDataEntries", "MaxFallbackDepth", "MaxManifestItems", "MaxMetadataEntries", "MaxNavItems", "MaxSignatures", "MaxSmilNodes", "MaxSpineItems", "MaxSvgBytes", "MaxXmlBytes"]),
        new("System.Text.Xml.Publishing.DitaMapOptions", ["MaxCharactersFromEntities", "MaxConrefExpansions", "MaxDepth", "MaxDocumentBytes", "MaxKeys", "MaxKeyscopeDepth", "MaxTopics", "MaxXmlDepth"]),
        new("System.Text.Xml.Publishing.DocBookProcessOptions", ["MaxIncludeDepth", "MaxIncludedDocuments", "MaxOutputBytes"]),
        new("System.Text.Xml.Publishing.OnixFeedReaderOptions", ["MaxBufferedTokenBytes", "MaxDepth", "MaxFieldLength", "MaxItemsPerProduct", "MaxProducts"]),
        new("System.Text.Xml.S1000D.ApplicabilityEvaluationOptions", ["MaxDepth", "MaxNodes", "MaxValueAlternates"]),
        new("System.Text.Xml.S1000D.BrexValidationOptions", ["MaxBrexDepth", "MaxFindings", "MaxTotalRules", "MaxXPathSteps"]),
        new("System.Text.Xml.S1000D.CsdbPackageOptions", ["MaxCharactersFromEntities", "MaxDataModuleBytes", "MaxDtdOutputBytes", "MaxIcnBytes", "MaxLinkReferences", "MaxPathLength"]),
        new("System.Text.Xml.Manufacturing.StepXmlReaderOptions", ["MaxBufferBytes", "MaxDepth", "MaxEntities", "MaxHeaderFieldLength", "MaxReferencesPerEntity", "MaxSpillBytes"]),
        new("System.Text.Xml.Manufacturing.Ipc2581ReaderOptions", ["MaxBufferBytes", "MaxDepth"]),
        new("System.Text.Xml.Manufacturing.QifDocumentOptions", ["MaxBufferBytes", "MaxCharacteristics", "MaxDepth"]),
        new("System.Text.Xml.Geospatial.Gpx.GpxOptions", ["MaxAttributes", "MaxDepth", "MaxDocumentBytes", "MaxExtensionBytes", "MaxPoints"]),
        new("System.Text.Xml.Geospatial.Kml.KmlOptions", ["MaxAttributes", "MaxCoordinates", "MaxDepth", "MaxDocumentBytes", "MaxFeatures"]),
        new("System.Text.Xml.Geospatial.Gml.GmlCoordinateOptions", ["MaxAttributes", "MaxCoordinateCount", "MaxDepth", "MaxTokenBytes"]),
        new("System.Text.Xml.Geospatial.Gml.GmlReferenceOptions", ["MaxDepth", "MaxExpandedReferences", "MaxGraphNodes"]),
        new("System.Text.Xml.Media.TimedText.TtmlOptions", ["MaxAttributesPerElement", "MaxBase64Bytes", "MaxCues", "MaxDepth", "MaxDocumentBytes", "MaxRegions", "MaxStyleChainDepth", "MaxStyles"]),
        new("System.Text.Xml.Media.Dash.DashLimits", ["MaxAdaptationSetsPerPeriod", "MaxAttributesPerElement", "MaxDepth", "MaxDocumentBytes", "MaxExpandedSegments", "MaxPatchOperations", "MaxPeriods", "MaxRepeatCountPerEntry", "MaxRepresentationsPerSet", "MaxSegmentTimelineEntries", "MaxXLinkDepth", "MaxXLinkExpansions"]),
        new("System.Text.Xml.Media.Imf.ImfOptions", ["MaxAssets", "MaxDepth", "MaxXmlBytes"]),
        new("System.Text.Xml.Media.Broadcast.BroadcastOptions", ["MaxAttributesPerElement", "MaxDepth", "MaxDocumentBytes", "MaxItems"]),
        new("System.Text.Xml.BuildTools.MavenInterpolationOptions", ["MaxDepth", "MaxExpansions", "MaxOutputLength"]),
        new("System.Text.Xml.Catalogs.XmlCatalogOptions", ["MaxCatalogBytes", "MaxDelegationDepth", "MaxEntries", "MaxNextCatalogDepth"]),
    ];

    private static readonly ExternalLinkPolicyCtorDescriptor[] s_linkPolicyCtors =
    [
        new("System.Text.Xml.Geospatial.Kml.KmlLinkPolicy", "resolver", "allowExternalNetworkLinks", "KmlLinkPolicy allows external network links without an 'AllowlistedLinkResolverPolicy'; prefer 'KmlLinkPolicy.DenyAll' or pass an 'AllowlistedLinkResolverPolicy'"),
        new("System.Text.Xml.Media.Dash.DashXLinkPolicy", "innerResolver", "allowExternalLinks", "DashXLinkPolicy allows external XLink resolution without an 'AllowlistedLinkResolverPolicy'; prefer 'DashXLinkPolicy.DenyAll' or pass an 'AllowlistedLinkResolverPolicy'"),
    ];

    // ------------------------------------------------------------------
    // STX8202 metadata tables (BuildTools path containment)
    // ------------------------------------------------------------------

    private static readonly BuildContainmentParamDescriptor[] s_buildContainmentParams =
    [
        new("System.Text.Xml.BuildTools.MsBuildProjectEditor", "SetImportProject", "containment"),
        new("System.Text.Xml.BuildTools.MsBuildProjectEditor", "ParseFile", "containment"),
        new("System.Text.Xml.BuildTools.NuspecDocument", "AddFile", "containment"),
        new("System.Text.Xml.BuildTools.MavenPomEditor", "AddModule", "containment"),
        new("System.Text.Xml.BuildTools.SlnxDocument", "AddProject", "containment"),
        new("System.Text.Xml.BuildTools.SlnxDocument", "ReplaceProjectPath", "containment"),
    ];

    private static readonly BuildDocumentValidationDescriptor[] s_buildDocValidators =
    [
        new("System.Text.Xml.BuildTools.MsBuildProjectEditor", ["GetImports", "GetProjectReferences", "GetItems"], [], ["ValidateImports", "ValidateProjectReferences"], "ValidateImports' or 'ValidateProjectReferences"),
        new("System.Text.Xml.BuildTools.SlnxDocument", [], ["Folders", "Projects"], ["ValidateProjectPaths", "ValidateFilePaths"], "ValidateProjectPaths' or 'ValidateFilePaths"),
        new("System.Text.Xml.BuildTools.NuspecDocument", [], ["Files"], ["ValidateFiles"], "ValidateFiles"),
        new("System.Text.Xml.BuildTools.MavenPomEditor", [], ["Modules", "Parent"], ["ValidatePaths"], "ValidatePaths"),
    ];

    // ------------------------------------------------------------------
    // STX8203 metadata tables (loop compilation & UTF-8 fast paths)
    // ------------------------------------------------------------------

    private static readonly LoopCompileMethodDescriptor[] s_loopCompileMethods =
    [
        new("System.Text.Xml.CodeLists.CvaCompiler", "Compile", "Cache compiled 'CvaCompiledDocument' outside loops instead of calling 'CvaCompiler.Compile' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.CodeLists.GenericodeReader", "Read", "Cache parsed 'CodeListTable' outside loops instead of calling 'GenericodeReader.Read' per iteration", allowStaticHoist: true),
        new("System.Text.Xml.Fpml.FpmlRulePack", "CreateCore513Pack", "Cache 'FpmlRulePack.CreateCore513Pack()' outside loops", allowStaticHoist: true),
        new("System.Text.Xml.Fpml.FpmlRulePack", "CreateCore514Pack", "Cache 'FpmlRulePack.CreateCore514Pack()' outside loops", allowStaticHoist: true),
        new("System.Text.Xml.Niem.NiemIepdReader", "ReadFromDirectory", "Cache 'NiemIepdPackage' outside loops instead of calling 'NiemIepdReader.ReadFromDirectory' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Niem.NiemIepdReader", "ReadFromZip", "Cache 'NiemIepdPackage' outside loops instead of calling 'NiemIepdReader.ReadFromZip' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Niem.NiemIepdPackage", "CompileSchema", "Cache compiled 'XmlCompiledSchema' outside loops instead of calling 'NiemIepdPackage.CompileSchema' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Xbrl.XbrlDtsLoader", "LoadFromCatalog", "Cache loaded 'XbrlDts' outside loops instead of calling 'XbrlDtsLoader.LoadFromCatalog' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Xbrl.XbrlDtsLoader", "LoadFromPackage", "Cache loaded 'XbrlDts' outside loops instead of calling 'XbrlDtsLoader.LoadFromPackage' per iteration", allowStaticHoist: false),
        // Note: System.Text.Xml.Iso20022 is an additional package outside the 23 listed verticals, included here because its schema compiler is explicitly targeted.
        new("System.Text.Xml.Iso20022.Iso20022CatalogSchemaCompiler", "CompileFromCatalog", "Cache compiled 'XmlCompiledSchema' outside loops instead of calling 'Iso20022CatalogSchemaCompiler.CompileFromCatalog' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Iso20022.Iso20022CatalogSchemaCompiler", "CompileFromCatalogDirectory", "Cache compiled 'XmlCompiledSchema' outside loops instead of calling 'Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory' per iteration", allowStaticHoist: false),
        new("System.Text.Xml.Iso20022.Iso20022CatalogSchemaCompiler", "CompileFromVirtualCatalog", "Cache compiled 'XmlCompiledSchema' outside loops instead of calling 'Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog' per iteration", allowStaticHoist: false),
    ];

    private static readonly Utf8SpanOverloadDescriptor[] s_utf8SpanOverloads =
    [
        new("System.Text.Xml.Wsdl.Wsdl11Document", "Parse"),
        new("System.Text.Xml.Wsdl.Wsdl20Document", "Parse"),
        new("System.Text.Xml.ReliableMessaging.WsRmHeaderCodec", "Parse"),
        new("System.Text.Xml.Xbrl.InlineXbrlExtractor", "Extract"),
        new("System.Text.Xml.Xbrl.OimConverter", "FromJson"),
        new("System.Text.Xml.Xbrl.XbrlInstanceReader", "Parse"),
        new("System.Text.Xml.Fpml.FpmlEnvelopeReader", "Parse"),
        new("System.Text.Xml.EInvoicing.En16931Validator", "Validate"),
        new("System.Text.Xml.EInvoicing.FacturXXmlProfile", "Validate"),
        new("System.Text.Xml.EInvoicing.FatturaPa122Validator", "Validate"),
        new("System.Text.Xml.EInvoicing.PeppolBis3Profile", "Validate"),
        new("System.Text.Xml.EInvoicing.XRechnungProfile", "Validate"),
        new("System.Text.Xml.TaxFiling.CbcV2Validator", "Validate"),
        new("System.Text.Xml.TaxFiling.CrsV3Validator", "Validate"),
        new("System.Text.Xml.TaxFiling.Fatca201Validator", "Validate"),
        new("System.Text.Xml.TaxFiling.IrsMefValidator", "ValidateManifest"),
        new("System.Text.Xml.TaxFiling.Saft20Validator", "Validate"),
        new("System.Text.Xml.LegalDocML.AkomaNtosoDocument", "Parse"),
        new("System.Text.Xml.Niem.NiemConformanceTargetValidator", "ValidateSchema"),
        new("System.Text.Xml.CodeLists.CvaCompiler", "Compile"),
        new("System.Text.Xml.CodeLists.CvaValidator", "Validate"),
        new("System.Text.Xml.CodeLists.GenericodeReader", "Read"),
        new("System.Text.Xml.Publishing.DitavalFilter", "Parse"),
        new("System.Text.Xml.Geospatial.Gpx.GpxReader", "Read"),
        new("System.Text.Xml.Geospatial.Kml.KmlReader", "Read"),
        new("System.Text.Xml.Geospatial.Metadata.Iso19115MetadataReader", "Read"),
        new("System.Text.Xml.Geospatial.Metadata.Iso19115MetadataValidator", "Validate"),
        new("System.Text.Xml.Media.TimedText.TtmlDocument", "Parse"),
        new("System.Text.Xml.Media.TimedText.SmpteTtReader", "Read"),
        new("System.Text.Xml.Media.Dash.DashMpdReader", "Read"),
        new("System.Text.Xml.Media.Broadcast.BxfCodec", "Read"),
        new("System.Text.Xml.Media.Broadcast.EbuCoreCodec", "Read"),
        new("System.Text.Xml.Media.Broadcast.Scte224Codec", "Read"),
        new("System.Text.Xml.BuildTools.MavenPomEditor", "Parse"),
        new("System.Text.Xml.BuildTools.MsBuildProjectEditor", "Parse"),
        new("System.Text.Xml.BuildTools.NuspecDocument", "Parse"),
        new("System.Text.Xml.BuildTools.SlnxDocument", "Parse"),
        new("System.Text.Xml.Localization.AndroidResourceXmlEditor", "Parse"),
        new("System.Text.Xml.Localization.ResxSafeReader", "Read"),
        new("System.Text.Xml.Localization.Xliff12Document", "Parse"),
        new("System.Text.Xml.Localization.Xliff2Document", "Parse"),
    ];

    private static readonly Utf8WriteReplacementDescriptor[] s_utf8WriteReplacements =
    [
        new("System.Text.Xml.Media.Broadcast.BxfCodec", "WriteToString", "WriteToUtf8Bytes", "Write"),
        new("System.Text.Xml.Media.Broadcast.EbuCoreCodec", "WriteToString", "WriteToUtf8Bytes", "Write"),
        new("System.Text.Xml.Media.Broadcast.Scte224Codec", "WriteToString", "WriteToUtf8Bytes", "Write"),
        new("System.Text.Xml.Media.Dash.DashMpdWriter", "WriteToString", "WriteToUtf8Bytes", "Write"),
        new("System.Text.Xml.Xbrl.OimConverter", "ToJsonString", "ToJsonUtf8Bytes", "ToJson"),
        new("System.Text.Xml.BuildTools.MsBuildProjectEditor", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.BuildTools.SlnxDocument", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.BuildTools.NuspecDocument", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.BuildTools.MavenPomEditor", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.Localization.AndroidResourceXmlEditor", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.Localization.Xliff12Document", "ToXmlString", "ToUtf8Bytes", "Save"),
        new("System.Text.Xml.Localization.Xliff2Document", "ToXmlString", "ToUtf8Bytes", "Save"),
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            ActiveVerticalSymbols active = ActiveVerticalSymbols.Create(startContext.Compilation);
            if (!active.HasAny)
            {
                return;
            }

            if (active.HasAssignmentChecks)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeSimpleAssignment(ctx, active),
                    OperationKind.SimpleAssignment);
            }

            if (active.HasObjectCreationChecks)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeObjectCreation(ctx, active),
                    OperationKind.ObjectCreation);
            }

            if (active.HasInvocationChecks)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeInvocation(ctx, active),
                    OperationKind.Invocation);
            }

            if (active.HasBinaryCountChecks)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeBinaryComparison(ctx, active),
                    OperationKind.BinaryOperator);
            }

            if (active.HasBlockChecks)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeOperationBlock(ctx, active));
            }
        });
    }

    // ------------------------------------------------------------------
    // Operation visitors
    // ------------------------------------------------------------------

    private static void AnalyzeSimpleAssignment(OperationAnalysisContext context, ActiveVerticalSymbols active)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation propRef)
        {
            return;
        }

        INamedTypeSymbol? containingType = propRef.Property.ContainingType;
        if (containingType is null)
        {
            return;
        }

        string propName = propRef.Property.Name;

        // STX8201: Boolean security/compliance opt-ins
        if (active.BoolOptIns.TryGetValue(containingType, out Dictionary<string, BoolPropertyOptInDescriptor>? propMap)
            && propMap.TryGetValue(propName, out BoolPropertyOptInDescriptor? optIn)
            && TryGetConstantBool(assignment.Value, out bool assignedBool)
            && assignedBool == optIn.BadValue)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                assignment.Syntax.GetLocation(),
                optIn.Message));
            return;
        }

        // STX8201: Explicit EpubValidationOptions.SignerTrustPolicy = null
        if (active.EpubValidationOptions is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.EpubValidationOptions)
            && string.Equals(propName, "SignerTrustPolicy", StringComparison.Ordinal)
            && IsConstantNull(assignment.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                assignment.Syntax.GetLocation(),
                "Setting 'EpubValidationOptions.SignerTrustPolicy' to null disables signer trust enforcement for signed EPUB packages"));
            return;
        }

        // STX8201: WsdlParseOptions.Resolver assigned a CatalogRestrictedResolver using I/O-performing delegate
        if (active.WsdlParseOptions is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.WsdlParseOptions)
            && string.Equals(propName, "Resolver", StringComparison.Ordinal)
            && IsUnjailedCatalogRestrictedResolver(assignment.Value, active))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                assignment.Syntax.GetLocation(),
                "'WsdlParseOptions.Resolver' uses a delegate performing direct filesystem or network I/O; use a directory-jailed or in-memory 'CatalogRestrictedResolver'"));
            return;
        }

        // STX8201: Unbounded ZIP / spill / traversal / parser limits
        if (active.LimitOptions.TryGetValue(containingType, out HashSet<string>? limitProps)
            && limitProps.Contains(propName)
            && IsUnboundedLimitValue(assignment.Value, out string reason))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                assignment.Syntax.GetLocation(),
                $"'{containingType.Name}.{propName}' must be a bounded positive limit ({reason})"));
            return;
        }

        // STX8203: Iso19115ValidationOptions.RootSchemaXml assigned inside a loop
        if (active.Iso19115ValidationOptions is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.Iso19115ValidationOptions)
            && string.Equals(propName, "RootSchemaXml", StringComparison.Ordinal)
            && !IsConstantNull(assignment.Value)
            && IsInsideLoop(assignment))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                assignment.Syntax.GetLocation(),
                "Setting 'Iso19115ValidationOptions.RootSchemaXml' inside a loop recompiles the schema per iteration; precompile and reuse 'CompiledSchema' outside the loop"));
        }
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context, ActiveVerticalSymbols active)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is not INamedTypeSymbol createdType || creation.Constructor is null)
        {
            return;
        }

        // STX8201: Constructor boolean parameter opt-ins
        if (active.BoolParamOptIns.TryGetValue(createdType, out List<BoolParamOptInDescriptor>? paramRules))
        {
            CheckBoolParamOptIns(context, creation.Arguments, ".ctor", paramRules);
        }

        // STX8201: KmlLinkPolicy / DashXLinkPolicy allowing external links without AllowlistedLinkResolverPolicy
        if (active.LinkPolicyCtors.TryGetValue(createdType, out ExternalLinkPolicyCtorDescriptor? linkPolicy))
        {
            IArgumentOperation? resolverArg = FindArgument(creation.Arguments, linkPolicy.ResolverParamName);
            IArgumentOperation? allowArg = FindArgument(creation.Arguments, linkPolicy.AllowParamName);
            if (allowArg is not null
                && TryGetConstantBool(allowArg.Value, out bool allowExternal)
                && allowExternal
                && resolverArg is not null
                && !IsConstantNull(resolverArg.Value)
                && !IsAllowlistedLinkResolver(resolverArg.Value, active.AllowlistedLinkResolverPolicy))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    creation.Syntax.GetLocation(),
                    linkPolicy.Message));
            }
        }

        // STX8201: Publishing raw Func DitaMapResolver overload instead of CatalogRestrictedResolver
        if (active.DitaMapResolver is not null
            && SymbolEqualityComparer.Default.Equals(createdType, active.DitaMapResolver)
            && creation.Constructor.Parameters.Length >= 1
            && creation.Constructor.Parameters[0].Type is INamedTypeSymbol firstParamType
            && string.Equals(firstParamType.Name, "Func", StringComparison.Ordinal)
            && string.Equals(firstParamType.ContainingNamespace?.ToDisplayString(), "System", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                creation.Syntax.GetLocation(),
                "Constructing 'DitaMapResolver' with a raw 'Func<string, ReadOnlyMemory<byte>?>' bypasses catalog path confinement; prefer the 'CatalogRestrictedResolver' constructor overload"));
        }

        // STX8201: EpubValidationOptions sets SignatureProfile without SignerTrustPolicy
        if (active.EpubValidationOptions is not null
            && SymbolEqualityComparer.Default.Equals(createdType, active.EpubValidationOptions)
            && creation.Initializer is not null)
        {
            bool hasSignatureProfile = false;
            bool hasSignerTrustPolicy = false;
            foreach (IOperation initOp in creation.Initializer.Initializers)
            {
                if (initOp is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation prop } assign)
                {
                    if (string.Equals(prop.Property.Name, "SignatureProfile", StringComparison.Ordinal) && !IsConstantNull(assign.Value))
                    {
                        hasSignatureProfile = true;
                    }
                    else if (string.Equals(prop.Property.Name, "SignerTrustPolicy", StringComparison.Ordinal))
                    {
                        hasSignerTrustPolicy = true;
                    }
                }
            }

            if (hasSignatureProfile && !hasSignerTrustPolicy)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    creation.Syntax.GetLocation(),
                    "Setting 'EpubValidationOptions.SignatureProfile' without 'SignerTrustPolicy' leaves signed EPUB verification without an explicit signer trust policy"));
            }
        }

        // STX8201: CatalogRestrictedResolver virtual Func overload performing direct filesystem/network I/O
        // (skip when assigned directly to WsdlParseOptions.Resolver, which AnalyzeSimpleAssignment already reports)
        if (active.CatalogRestrictedResolver is not null
            && SymbolEqualityComparer.Default.Equals(createdType, active.CatalogRestrictedResolver)
            && !IsDirectWsdlResolverAssignmentValue(creation, active.WsdlParseOptions)
            && IsUnjailedCatalogRestrictedResolver(creation, active))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                creation.Syntax.GetLocation(),
                "'CatalogRestrictedResolver' delegate performs direct filesystem or network I/O; use a directory-jailed or in-memory catalog resource provider"));
        }

        // STX8201: Per-loop WsRmSequenceManager instantiation loses sequence state
        if (active.WsRmSequenceManager is not null
            && SymbolEqualityComparer.Default.Equals(createdType, active.WsRmSequenceManager)
            && IsInsideLoop(creation))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                creation.Syntax.GetLocation(),
                "Creating 'new WsRmSequenceManager(...)' inside a loop discards replay and ordering state across messages; share a long-lived sequence manager per endpoint/session"));
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, ActiveVerticalSymbols active)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containingType = method.ContainingType;
        if (containingType is null)
        {
            return;
        }

        string methodName = method.Name;

        // STX8200 / STX8201: Ignored return values (result types, async Task<T>/ValueTask<T>, RecordInboundMessage, VerifyLegacySha1BitRotNonCryptographic)
        if (IsResultDiscarded(invocation))
        {
            if (active.MustUseReturnMethods.TryGetValue(containingType, out Dictionary<string, string>? mustUseMap)
                && mustUseMap.TryGetValue(methodName, out string? mustUseMessage))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_checkResultRule,
                    invocation.Syntax.GetLocation(),
                    mustUseMessage));
            }
            else if (UnwrapAwaitableReturnType(method.ReturnType) is INamedTypeSymbol retType
                && active.ResultTypes.TryGetValue(retType, out ResultDescriptor? resDesc))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_checkResultRule,
                    invocation.Syntax.GetLocation(),
                    $"Inspect '{resDesc.PassMember}' on the returned '{retType.Name}' instead of discarding it"));
                if (resDesc.SecurityMember is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeOptInRule,
                        invocation.Syntax.GetLocation(),
                        $"Check '{retType.Name}.{resDesc.SecurityMember}' and apply downstream HTML sanitization and CSP before rendering EPUB content"));
                }
            }
        }

        // STX8201: Method boolean parameter opt-ins
        if (active.BoolParamOptIns.TryGetValue(containingType, out List<BoolParamOptInDescriptor>? paramRules))
        {
            CheckBoolParamOptIns(context, invocation.Arguments, methodName, paramRules);
        }

        // STX8201: ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic always requires security review
        if (active.ImfIntegrityVerifier is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.ImfIntegrityVerifier)
            && string.Equals(methodName, "VerifyLegacySha1BitRotNonCryptographic", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                invocation.Syntax.GetLocation(),
                "'ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic' uses weak SHA-1 and provides no cryptographic tamper resistance; prefer 'ComputeAssetDigest' with SHA-256+"));
        }

        // STX8201: DashDuration.ToTimeSpanTruncated()
        if (active.DashDuration is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.DashDuration)
            && string.Equals(methodName, "ToTimeSpanTruncated", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                invocation.Syntax.GetLocation(),
                "'DashDuration.ToTimeSpanTruncated()' truncates sub-100ns precision and may drift DASH timing; prefer exact 'TryToExactNanoseconds' or 'ToIso8601String'"));
        }

        // STX8201: S1000D CsdbPackageReader.ReadAssetBytes on SVG ICN instead of ReadAndSanitizeSvgIcn
        if (active.CsdbPackageReader is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.CsdbPackageReader)
            && string.Equals(methodName, "ReadAssetBytes", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && IsSvgIcnPathExpression(invocation.Arguments[0].Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                invocation.Syntax.GetLocation(),
                "Reading SVG ICN assets via 'CsdbPackageReader.ReadAssetBytes' bypasses SVG sanitization; use 'ReadAndSanitizeSvgIcn' instead"));
        }

        // STX8201: StepXmlIndex.TraverseReferences unbounded maxDepth / maxVisits
        if (active.StepXmlIndex is not null
            && SymbolEqualityComparer.Default.Equals(containingType, active.StepXmlIndex)
            && string.Equals(methodName, "TraverseReferences", StringComparison.Ordinal))
        {
            CheckTraversalLimitArg(context, invocation.Arguments, "maxDepth");
            CheckTraversalLimitArg(context, invocation.Arguments, "maxVisits");
        }

        // STX8202: BuildTools mutating/file-open APIs missing BuildPathContainmentPolicy
        if (active.BuildContainmentParams.TryGetValue(containingType, out Dictionary<string, string>? methodParamMap)
            && methodParamMap.TryGetValue(methodName, out string? containmentParamName))
        {
            IArgumentOperation? containmentArg = FindArgument(invocation.Arguments, containmentParamName);
            if (containmentArg is null
                || containmentArg.ArgumentKind == ArgumentKind.DefaultValue
                || IsConstantNull(containmentArg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_buildPathContainmentRule,
                    invocation.Syntax.GetLocation(),
                    $"Pass a non-null 'BuildPathContainmentPolicy' to '{containingType.Name}.{methodName}' to prevent path traversal"));
            }
        }

        // STX8203: Uncached compilation / loading inside loops
        if (active.LoopCompileMethods.TryGetValue(containingType, out Dictionary<string, LoopCompileMethodDescriptor>? loopMap)
            && loopMap.TryGetValue(methodName, out LoopCompileMethodDescriptor? loopDesc)
            && IsInsideLoop(invocation))
        {
            ImmutableDictionary<string, string?> props = CanHoistToStaticField(invocation, loopDesc)
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindHoistCompiled)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                invocation.Syntax.GetLocation(),
                props,
                loopDesc.Message));
        }

        // STX8203: Wsdl11Document/Wsdl20Document.Parse* inside loop with CompileSchemas = true
        if (active.WsdlDocumentTypes.Contains(containingType)
            && (string.Equals(methodName, "Parse", StringComparison.Ordinal) || string.Equals(methodName, "ParseFromCatalog", StringComparison.Ordinal))
            && IsInsideLoop(invocation)
            && HasCompileSchemasEnabled(invocation, active.WsdlParseOptions))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                invocation.Syntax.GetLocation(),
                $"Avoid calling '{containingType.Name}.{methodName}' with 'CompileSchemas = true' inside a loop; parse and cache the compiled schema once outside the loop"));
        }

        // STX8203: Decoding UTF-8 bytes to string before calling a vertical method with a ReadOnlySpan<byte> overload
        if (active.EncodingType is not null
            && active.Utf8SpanOverloads.TryGetValue(containingType, out HashSet<string>? utf8Methods)
            && utf8Methods.Contains(methodName)
            && invocation.Arguments.Length >= 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
            && TryMatchUtf8GetString(invocation.Arguments[0].Value, active.EncodingType, out IInvocationOperation? getStringCall, out IOperation? rawArgOp)
            && HasMatchingUtf8SpanOverload(containingType, method, active.ReadOnlySpanOfByte, out string? matchedParam0Name))
        {
            bool isNonNullByteInput = rawArgOp is not null
                && IsByteArrayOrByteSpan(rawArgOp.Type, active.SpanOfByte, active.ReadOnlySpanOfByte)
                && !IsPotentiallyNullByteInput(rawArgOp, getStringCall!, context.Operation.SemanticModel, context.CancellationToken);
            ImmutableDictionary<string, string?> props = isNonNullByteInput && matchedParam0Name is not null
                ? ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindUnwrapUtf8GetString)
                    .Add(ReplacementParamNameProperty, matchedParam0Name)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                getStringCall!.Syntax.GetLocation(),
                props,
                $"Pass UTF-8 bytes directly to '{containingType.Name}.{methodName}' instead of decoding via 'Encoding.UTF8.GetString'"));
        }

        // STX8203: Encoding.UTF8.GetBytes(Codec.WriteToString(...)) / ToJsonString / ToXmlString
        if (active.EncodingType is not null
            && string.Equals(methodName, "GetBytes", StringComparison.Ordinal)
            && DerivesFromOrEquals(containingType, active.EncodingType)
            && IsUtf8EncodingExpression(invocation.Instance, active.EncodingType)
            && invocation.Arguments.Length == 1
            && UnwrapConversion(invocation.Arguments[0].Value) is IInvocationOperation innerCall
            && innerCall.TargetMethod.ContainingType is INamedTypeSymbol innerType
            && active.Utf8WriteReplacements.TryGetValue(innerType, out Dictionary<string, Utf8WriteReplacementDescriptor>? writeMap)
            && writeMap.TryGetValue(innerCall.TargetMethod.Name, out Utf8WriteReplacementDescriptor? writeDesc))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindReplaceWriteToStringGetBytes)
                .Add(ReplacementMethodProperty, writeDesc.Utf8BytesMethod);
            context.ReportDiagnostic(Diagnostic.Create(
                s_performanceRule,
                invocation.Syntax.GetLocation(),
                props,
                $"Use '{innerType.Name}.{writeDesc.Utf8BytesMethod}' (or '{writeDesc.BufferWriterMethod}' with 'IBufferWriter<byte>') instead of 'Encoding.UTF8.GetBytes({innerType.Name}.{writeDesc.StringMethod}(...))'"));
        }
    }

    // STX8200: result.<Collection>.Count == 0 / != 0 / > 0 / <= 0 instead of result.<PassMember>
    private static void AnalyzeBinaryComparison(OperationAnalysisContext context, ActiveVerticalSymbols active)
    {
        var bin = (IBinaryOperation)context.Operation;
        if (!TryMatchSupportedZeroCountComparison(
            bin,
            active,
            out bool countOnLeft,
            out bool meansValid,
            out IPropertyReferenceOperation? countRef,
            out ResultDescriptor? desc))
        {
            return;
        }

        var collRef = (IPropertyReferenceOperation)countRef!.Instance!;
        ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
            .Add(FixKindProperty, FixKindReplaceCountWithPassMember)
            .Add(MemberNameProperty, desc!.PassMember)
            .Add(CountOnLeftProperty, countOnLeft ? "true" : "false")
            .Add(IsNegatedProperty, meansValid ? "false" : "true");
        string suggested = meansValid ? desc.PassMember : $"!{desc.PassMember}";
        context.ReportDiagnostic(Diagnostic.Create(
            s_checkResultRule,
            bin.Syntax.GetLocation(),
            props,
            $"Check '{suggested}' on '{collRef.Property.ContainingType.Name}' instead of comparing '{collRef.Property.Name}.Count' to 0"));
    }

    private static bool TryMatchSupportedZeroCountComparison(
        IBinaryOperation bin,
        ActiveVerticalSymbols active,
        out bool countOnLeft,
        out bool meansValid,
        out IPropertyReferenceOperation? countRef,
        out ResultDescriptor? desc)
    {
        countOnLeft = false;
        meansValid = false;
        countRef = null;
        desc = null;

        if (bin.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThanOrEqual))
        {
            return false;
        }

        IOperation? other;
        if (IsCollectionCountProperty(bin.LeftOperand, active, out countRef, out desc))
        {
            other = bin.RightOperand;
            countOnLeft = true;
        }
        else if (IsCollectionCountProperty(bin.RightOperand, active, out countRef, out desc))
        {
            other = bin.LeftOperand;
            countOnLeft = false;
        }
        else
        {
            return false;
        }

        if (!TryGetConstantInt32(other, out int value) || value != 0
            || desc is null
            || countRef?.Instance is not IPropertyReferenceOperation { Instance: not null })
        {
            return false;
        }

        bool? result = bin.OperatorKind switch
        {
            BinaryOperatorKind.Equals => true,
            BinaryOperatorKind.NotEquals => false,
            BinaryOperatorKind.GreaterThan => countOnLeft ? false : null,
            BinaryOperatorKind.LessThan => !countOnLeft ? false : null,
            BinaryOperatorKind.LessThanOrEqual => countOnLeft ? true : null,
            BinaryOperatorKind.GreaterThanOrEqual => !countOnLeft ? true : null,
            _ => null,
        };

        if (!result.HasValue)
        {
            return false;
        }

        meansValid = result.Value;
        return true;
    }

    // Block-level checks: STX8200 unchecked locals / Truncated, STX8201 Epub RequiresDownstreamHtmlSanitizationAndCsp & per-request WsRmSequenceManager, STX8202 unvalidated BuildTools reads
    private static void AnalyzeOperationBlock(OperationBlockAnalysisContext context, ActiveVerticalSymbols active)
    {
        bool isRequestHandler = IsRequestOrMessageHandler(context.OwningSymbol);

        foreach (IOperation block in context.OperationBlocks)
        {
            Dictionary<ILocalSymbol, ResultLocalState>? resultLocals = null;
            Dictionary<ILocalSymbol, BuildDocState>? buildLocals = null;
            Dictionary<ILocalSymbol, WsRmManagerState>? wsRmLocals = null;

            foreach (IOperation op in block.Descendants())
            {
                switch (op)
                {
                    case IVariableDeclaratorOperation decl when decl.Initializer is not null:
                    {
                        IOperation init = UnwrapAwaitAndConversion(decl.Initializer.Value);
                        ITypeSymbol? localType = decl.Symbol.Type;

                        if (localType is INamedTypeSymbol namedLocal)
                        {
                            // STX8200 / STX8201: Validation result locals
                            if (active.ResultTypes.TryGetValue(namedLocal, out ResultDescriptor? resDesc)
                                && (init is IInvocationOperation
                                    || (resDesc.TrackPropertyInitializer && init is IPropertyReferenceOperation)))
                            {
                                resultLocals ??= new Dictionary<ILocalSymbol, ResultLocalState>(SymbolEqualityComparer.Default);
                                resultLocals[decl.Symbol] = new ResultLocalState(decl.Syntax.GetLocation(), namedLocal, resDesc);
                            }

                            // STX8202: BuildTools parsed document locals
                            if (active.BuildDocValidators.TryGetValue(namedLocal, out BuildDocumentValidationDescriptor? buildDesc)
                                && init is IInvocationOperation { TargetMethod.Name: "Parse" or "ParseFile" })
                            {
                                buildLocals ??= new Dictionary<ILocalSymbol, BuildDocState>(SymbolEqualityComparer.Default);
                                buildLocals[decl.Symbol] = new BuildDocState(buildDesc);
                            }

                            // STX8201: Per-request new WsRmSequenceManager locals
                            if (active.WsRmSequenceManager is not null
                                && SymbolEqualityComparer.Default.Equals(namedLocal, active.WsRmSequenceManager)
                                && init is IObjectCreationOperation)
                            {
                                wsRmLocals ??= new Dictionary<ILocalSymbol, WsRmManagerState>(SymbolEqualityComparer.Default);
                                wsRmLocals[decl.Symbol] = new WsRmManagerState(decl.Syntax.GetLocation(), IsInsideLoop(init));
                            }
                        }
                        break;
                    }

                    case IForEachLoopOperation forEach when forEach.LoopControlVariable is IVariableDeclaratorOperation loopVar
                        && loopVar.Symbol.Type is INamedTypeSymbol elemType
                        && active.ResultTypes.TryGetValue(elemType, out ResultDescriptor? elemDesc):
                    {
                        resultLocals ??= new Dictionary<ILocalSymbol, ResultLocalState>(SymbolEqualityComparer.Default);
                        resultLocals[loopVar.Symbol] = new ResultLocalState(loopVar.Syntax.GetLocation(), elemType, elemDesc);
                        break;
                    }

                    case IPropertyReferenceOperation propRef when propRef.Instance is not null:
                    {
                        if (UnwrapConversion(propRef.Instance) is ILocalReferenceOperation localRef)
                        {
                            if (resultLocals is not null && resultLocals.TryGetValue(localRef.Local, out ResultLocalState? state))
                            {
                                string pName = propRef.Property.Name;
                                if (string.Equals(pName, state.Descriptor.PassMember, StringComparison.Ordinal))
                                {
                                    state.CheckedPass = true;
                                }
                                else if (state.Descriptor.TruncatedMember is not null
                                    && string.Equals(pName, state.Descriptor.TruncatedMember, StringComparison.Ordinal))
                                {
                                    state.CheckedTruncated = true;
                                }
                                else if (state.Descriptor.CollectionMember is not null
                                    && string.Equals(pName, state.Descriptor.CollectionMember, StringComparison.Ordinal))
                                {
                                    // Comparing collection.Count to 0 with a supported operator is already reported by AnalyzeBinaryComparison
                                    if (propRef.Parent is IPropertyReferenceOperation { Property.Name: "Count", Parent: IBinaryOperation countBin }
                                        && TryMatchSupportedZeroCountComparison(countBin, active, out _, out _, out _, out _))
                                    {
                                        state.CheckedViaCountComparison = true;
                                    }
                                }
                                else if (state.Descriptor.SecurityMember is not null
                                    && string.Equals(pName, state.Descriptor.SecurityMember, StringComparison.Ordinal))
                                {
                                    state.CheckedSecurityMember = true;
                                }
                            }

                            if (buildLocals is not null && buildLocals.TryGetValue(localRef.Local, out BuildDocState? bState))
                            {
                                if (bState.Descriptor.PathReadProperties.Contains(propRef.Property.Name))
                                {
                                    bState.FirstPathReadLocation ??= propRef.Syntax.GetLocation();
                                }
                            }
                        }
                        break;
                    }

                    case IPropertySubpatternOperation subpattern:
                    {
                        // Handle modern C# pattern matching: `if (result is { IsValid: true, Truncated: false })`
                        if (subpattern.Member is IPropertyReferenceOperation subPropRef
                            && subpattern.Parent is IRecursivePatternOperation recPattern
                            && FindIsPatternValue(recPattern) is ILocalReferenceOperation patLocal
                            && resultLocals is not null
                            && resultLocals.TryGetValue(patLocal.Local, out ResultLocalState? patState))
                        {
                            string pName = subPropRef.Property.Name;
                            if (string.Equals(pName, patState.Descriptor.PassMember, StringComparison.Ordinal))
                            {
                                patState.CheckedPass = true;
                            }
                            else if (patState.Descriptor.TruncatedMember is not null
                                && string.Equals(pName, patState.Descriptor.TruncatedMember, StringComparison.Ordinal))
                            {
                                patState.CheckedTruncated = true;
                            }
                            else if (patState.Descriptor.SecurityMember is not null
                                && string.Equals(pName, patState.Descriptor.SecurityMember, StringComparison.Ordinal))
                            {
                                patState.CheckedSecurityMember = true;
                            }
                        }
                        break;
                    }

                    case IInvocationOperation inv:
                    {
                        if (inv.Instance is not null && UnwrapConversion(inv.Instance) is ILocalReferenceOperation invLocal)
                        {
                            if (buildLocals is not null && buildLocals.TryGetValue(invLocal.Local, out BuildDocState? bState))
                            {
                                string mName = inv.TargetMethod.Name;
                                if (bState.Descriptor.ValidatorMethods.Contains(mName))
                                {
                                    bState.Validated = true;
                                }
                                else if (bState.Descriptor.PathReadMethods.Contains(mName))
                                {
                                    bState.FirstPathReadLocation ??= inv.Syntax.GetLocation();
                                }
                            }

                            if (wsRmLocals is not null
                                && wsRmLocals.TryGetValue(invLocal.Local, out WsRmManagerState? wsState)
                                && string.Equals(inv.TargetMethod.Name, "RecordInboundMessage", StringComparison.Ordinal))
                            {
                                wsState.RecordedInbound = true;
                            }
                        }

                        // Mark escaped when passed as argument to another method
                        foreach (IArgumentOperation arg in inv.Arguments)
                        {
                            if (UnwrapConversion(arg.Value) is ILocalReferenceOperation argLocal)
                            {
                                MarkEscaped(argLocal.Local, resultLocals, buildLocals, wsRmLocals);
                            }
                        }
                        break;
                    }

                    case IReturnOperation { ReturnedValue: not null } ret:
                    {
                        if (UnwrapConversion(ret.ReturnedValue) is ILocalReferenceOperation retLocal)
                        {
                            MarkEscaped(retLocal.Local, resultLocals, buildLocals, wsRmLocals);
                        }
                        break;
                    }

                    case ISimpleAssignmentOperation assign:
                    {
                        if (assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or IParameterReferenceOperation or IArrayElementReferenceOperation
                            && UnwrapConversion(assign.Value) is ILocalReferenceOperation assignedLocal)
                        {
                            MarkEscaped(assignedLocal.Local, resultLocals, buildLocals, wsRmLocals);
                        }
                        break;
                    }
                }
            }

            // Emit STX8200 / STX8201 for validation result locals
            if (resultLocals is not null)
            {
                foreach (ResultLocalState state in resultLocals.Values)
                {
                    if (state.Escaped)
                    {
                        continue;
                    }

                    if (!state.CheckedPass && !state.CheckedViaCountComparison)
                    {
                        string msg = state.Descriptor.TruncatedMember is not null
                            ? $"Check '{state.Descriptor.PassMember}' and '{state.Descriptor.TruncatedMember}' on '{state.Type.Name}'"
                            : $"Check '{state.Descriptor.PassMember}' on '{state.Type.Name}'";
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_checkResultRule,
                            state.Location,
                            msg));
                    }
                    else if (state.Descriptor.TruncatedMember is not null && !state.CheckedTruncated)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_checkResultRule,
                            state.Location,
                            $"Also inspect '{state.Descriptor.TruncatedMember}' on '{state.Type.Name}' so truncated validation output is not treated as complete"));
                    }

                    if (state.Descriptor.SecurityMember is not null && !state.CheckedSecurityMember)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeOptInRule,
                            state.Location,
                            $"Check '{state.Type.Name}.{state.Descriptor.SecurityMember}' and apply downstream HTML sanitization and CSP before rendering EPUB content"));
                    }
                }
            }

            // Emit STX8201 for per-request WsRmSequenceManager locals (skip if already reported as inside loop)
            if (wsRmLocals is not null)
            {
                foreach (WsRmManagerState state in wsRmLocals.Values)
                {
                    if (state.Escaped || state.AlreadyReportedInLoop)
                    {
                        continue;
                    }

                    if (isRequestHandler || state.RecordedInbound)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_unsafeOptInRule,
                            state.Location,
                            "Per-request 'new WsRmSequenceManager(...)' discards sequence ordering and duplicate-detection state across messages; share a long-lived manager instance"));
                    }
                }
            }

            // Emit STX8202 for BuildTools untrusted path reads without validation
            if (buildLocals is not null)
            {
                foreach (KeyValuePair<ILocalSymbol, BuildDocState> entry in buildLocals)
                {
                    BuildDocState state = entry.Value;
                    if (state.Escaped || state.Validated || state.FirstPathReadLocation is null)
                    {
                        continue;
                    }

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_buildPathContainmentRule,
                        state.FirstPathReadLocation,
                        $"Validate paths on '{entry.Key.Type.Name}' by calling '{state.Descriptor.SuggestedValidatorText}' with a 'BuildPathContainmentPolicy' before consuming untrusted paths"));
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static IOperation? FindIsPatternValue(IRecursivePatternOperation recPattern)
    {
        for (IOperation? current = recPattern.Parent; current is not null; current = current.Parent)
        {
            if (current is IIsPatternOperation isPattern)
            {
                return UnwrapConversion(isPattern.Value);
            }

            if (current is not IPatternOperation)
            {
                return null;
            }
        }

        return null;
    }

    private static void MarkEscaped(
        ILocalSymbol local,
        Dictionary<ILocalSymbol, ResultLocalState>? resultLocals,
        Dictionary<ILocalSymbol, BuildDocState>? buildLocals,
        Dictionary<ILocalSymbol, WsRmManagerState>? wsRmLocals)
    {
        if (resultLocals is not null && resultLocals.TryGetValue(local, out ResultLocalState? r))
        {
            r.Escaped = true;
        }

        if (buildLocals is not null && buildLocals.TryGetValue(local, out BuildDocState? b))
        {
            b.Escaped = true;
        }

        if (wsRmLocals is not null && wsRmLocals.TryGetValue(local, out WsRmManagerState? w))
        {
            w.Escaped = true;
        }
    }

    private static void CheckBoolParamOptIns(
        OperationAnalysisContext context,
        ImmutableArray<IArgumentOperation> arguments,
        string memberName,
        List<BoolParamOptInDescriptor> rules)
    {
        foreach (BoolParamOptInDescriptor rule in rules)
        {
            if (!string.Equals(rule.MemberName, memberName, StringComparison.Ordinal))
            {
                continue;
            }

            IArgumentOperation? arg = FindArgument(arguments, rule.ParameterName);
            if (arg is not null
                && arg.ArgumentKind != ArgumentKind.DefaultValue
                && TryGetConstantBool(arg.Value, out bool val)
                && val == rule.BadValue)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unsafeOptInRule,
                    arg.Syntax.GetLocation(),
                    rule.Message));
            }
        }
    }

    private static void CheckTraversalLimitArg(
        OperationAnalysisContext context,
        ImmutableArray<IArgumentOperation> arguments,
        string paramName)
    {
        IArgumentOperation? arg = FindArgument(arguments, paramName);
        if (arg is not null
            && arg.ArgumentKind != ArgumentKind.DefaultValue
            && IsUnboundedLimitValue(arg.Value, out string reason))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeOptInRule,
                arg.Syntax.GetLocation(),
                $"'StepXmlIndex.TraverseReferences' parameter '{paramName}' must be a bounded positive limit ({reason})"));
        }
    }

    private static IArgumentOperation? FindArgument(ImmutableArray<IArgumentOperation> arguments, string parameterName)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            if (arg.Parameter is not null && string.Equals(arg.Parameter.Name, parameterName, StringComparison.Ordinal))
            {
                return arg;
            }
        }

        return null;
    }

    private static bool IsDirectWsdlResolverAssignmentValue(IOperation creation, INamedTypeSymbol? wsdlParseOptions)
    {
        if (wsdlParseOptions is null)
        {
            return false;
        }

        IOperation current = creation;
        while (current.Parent is IConversionOperation conv)
        {
            current = conv;
        }

        return current.Parent is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef }
            && string.Equals(propRef.Property.Name, "Resolver", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, wsdlParseOptions);
    }

    private static bool IsAllowlistedLinkResolver(IOperation expr, INamedTypeSymbol? allowlistedType)
    {
        if (allowlistedType is null)
        {
            return false;
        }

        IOperation unwrapped = UnwrapConversion(expr);
        return DerivesFromOrEquals(unwrapped.Type as INamedTypeSymbol, allowlistedType);
    }

    private static bool IsUnjailedCatalogRestrictedResolver(IOperation expr, ActiveVerticalSymbols active)
    {
        if (active.CatalogRestrictedResolver is null)
        {
            return false;
        }

        if (UnwrapConversion(expr) is not IObjectCreationOperation creation
            || !SymbolEqualityComparer.Default.Equals(creation.Type, active.CatalogRestrictedResolver)
            || creation.Arguments.Length < 2)
        {
            return false;
        }

        IArgumentOperation? providerArg = FindArgument(creation.Arguments, "resourceProvider");
        if (providerArg is null)
        {
            return false;
        }

        IOperation provider = UnwrapConversion(providerArg.Value);
        if (provider is IDelegateCreationOperation del)
        {
            provider = del.Target;
        }

        if (provider is IAnonymousFunctionOperation anon)
        {
            foreach (IOperation desc in anon.Body.Descendants())
            {
                if (desc is IInvocationOperation inv && IsUnsafeIoMember(inv.TargetMethod.ContainingType))
                {
                    return true;
                }

                if (desc is IObjectCreationOperation oc && IsUnsafeIoMember(oc.Type as INamedTypeSymbol))
                {
                    return true;
                }
            }
        }
        else if (provider is IMethodReferenceOperation methodRef && IsUnsafeIoMember(methodRef.Method.ContainingType))
        {
            return true;
        }

        return false;
    }

    private static bool IsUnsafeIoMember(INamedTypeSymbol? containingType)
    {
        if (containingType is null)
        {
            return false;
        }

        string ns = containingType.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        string name = containingType.Name;
        return (string.Equals(ns, "System.IO", StringComparison.Ordinal) && name is "File" or "Directory" or "FileStream")
            || (string.Equals(ns, "System.Net.Http", StringComparison.Ordinal) && name is "HttpClient" or "HttpMessageInvoker")
            || (string.Equals(ns, "System.Net", StringComparison.Ordinal) && name is "WebClient" or "WebRequest" or "HttpWebRequest");
    }

    private static bool IsSvgIcnPathExpression(IOperation expr)
    {
        IOperation unwrapped = UnwrapConversion(expr);
        if (unwrapped.ConstantValue is { HasValue: true, Value: string path })
        {
            return path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase)
                || (path.IndexOf("icn", StringComparison.OrdinalIgnoreCase) >= 0
                    && path.IndexOf("svg", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        return false;
    }

    private static bool HasCompileSchemasEnabled(IInvocationOperation invocation, INamedTypeSymbol? wsdlParseOptions)
    {
        if (wsdlParseOptions is null)
        {
            return false;
        }

        IArgumentOperation? optsArg = FindArgument(invocation.Arguments, "options");
        if (optsArg is null || optsArg.ArgumentKind == ArgumentKind.DefaultValue)
        {
            return false;
        }

        IOperation optsExpr = UnwrapConversion(optsArg.Value);
        if (optsExpr is IObjectCreationOperation { Initializer: not null } creation)
        {
            foreach (IOperation initOp in creation.Initializer.Initializers)
            {
                if (initOp is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation prop } assign
                    && string.Equals(prop.Property.Name, "CompileSchemas", StringComparison.Ordinal)
                    && TryGetConstantBool(assign.Value, out bool val)
                    && val)
                {
                    return true;
                }
            }
        }
        else if (optsExpr is ILocalReferenceOperation localRef)
        {
            // Look in the enclosing block for `opts.CompileSchemas = true` or initializer setting it true
            IOperation root = invocation;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            foreach (IOperation desc in root.Descendants())
            {
                if (desc is IVariableDeclaratorOperation decl
                    && SymbolEqualityComparer.Default.Equals(decl.Symbol, localRef.Local)
                    && decl.Initializer is not null
                    && UnwrapConversion(decl.Initializer.Value) is IObjectCreationOperation { Initializer: not null } localCreation)
                {
                    foreach (IOperation initOp in localCreation.Initializer.Initializers)
                    {
                        if (initOp is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation prop } assign
                            && string.Equals(prop.Property.Name, "CompileSchemas", StringComparison.Ordinal)
                            && TryGetConstantBool(assign.Value, out bool val)
                            && val)
                        {
                            return true;
                        }
                    }
                }
                else if (desc is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign
                    && string.Equals(propRef.Property.Name, "CompileSchemas", StringComparison.Ordinal)
                    && propRef.Instance is not null
                    && UnwrapConversion(propRef.Instance) is ILocalReferenceOperation instRef
                    && SymbolEqualityComparer.Default.Equals(instRef.Local, localRef.Local)
                    && TryGetConstantBool(assign.Value, out bool val)
                    && val)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryMatchUtf8GetString(
        IOperation argExpr,
        INamedTypeSymbol encodingType,
        out IInvocationOperation? getStringCall,
        out IOperation? rawArgOp)
    {
        if (UnwrapConversion(argExpr) is IInvocationOperation inv
            && string.Equals(inv.TargetMethod.Name, "GetString", StringComparison.Ordinal)
            && DerivesFromOrEquals(inv.TargetMethod.ContainingType, encodingType)
            && IsUtf8EncodingExpression(inv.Instance, encodingType)
            && inv.Arguments.Length == 1)
        {
            getStringCall = inv;
            rawArgOp = UnwrapConversion(inv.Arguments[0].Value);
            return true;
        }

        getStringCall = null;
        rawArgOp = null;
        return false;
    }

    private static bool HasMatchingUtf8SpanOverload(
        INamedTypeSymbol containingType,
        IMethodSymbol stringMethod,
        INamedTypeSymbol? readOnlySpanOfByte,
        out string? matchedParam0Name)
    {
        matchedParam0Name = null;
        if (readOnlySpanOfByte is null)
        {
            return false;
        }

        foreach (ISymbol member in containingType.GetMembers(stringMethod.Name))
        {
            if (member is IMethodSymbol candidate
                && candidate.IsStatic == stringMethod.IsStatic
                && candidate.DeclaredAccessibility == stringMethod.DeclaredAccessibility
                && candidate.Parameters.Length == stringMethod.Parameters.Length
                && SymbolEqualityComparer.Default.Equals(candidate.ReturnType, stringMethod.ReturnType)
                && SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, readOnlySpanOfByte))
            {
                bool restMatch = true;
                for (int i = 1; i < candidate.Parameters.Length; i++)
                {
                    if (!SymbolEqualityComparer.Default.Equals(candidate.Parameters[i].Type, stringMethod.Parameters[i].Type)
                        || !string.Equals(candidate.Parameters[i].Name, stringMethod.Parameters[i].Name, StringComparison.Ordinal))
                    {
                        restMatch = false;
                        break;
                    }
                }

                if (restMatch)
                {
                    matchedParam0Name = candidate.Parameters[0].Name;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsPotentiallyNullByteInput(
        IOperation rawArgOp,
        IInvocationOperation getStringCall,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken)
    {
        if (IsConstantNull(rawArgOp))
        {
            return true;
        }

        if (getStringCall.Arguments.Length > 0
            && getStringCall.Arguments[0].Syntax is ArgumentSyntax argSyntax
            && IsSuppressNullableWarningSyntax(argSyntax.Expression))
        {
            return true;
        }

        if (IsSuppressNullableWarningSyntax(rawArgOp.Syntax))
        {
            return true;
        }

        if (rawArgOp.Type?.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return true;
        }

        ITypeSymbol? symbolType = rawArgOp switch
        {
            IParameterReferenceOperation p => p.Parameter.Type,
            ILocalReferenceOperation l => l.Local.Type,
            IFieldReferenceOperation f => f.Field.Type,
            IPropertyReferenceOperation prop => prop.Property.Type,
            IInvocationOperation inv => inv.TargetMethod.ReturnType,
            _ => null,
        };
        if (symbolType?.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return true;
        }

        SemanticModel? model = semanticModel ?? rawArgOp.SemanticModel;
        if (model is not null)
        {
            Microsoft.CodeAnalysis.TypeInfo typeInfo = model.GetTypeInfo(rawArgOp.Syntax, cancellationToken);
            if (typeInfo.Nullability.FlowState == NullableFlowState.MaybeNull
                || typeInfo.Nullability.Annotation == NullableAnnotation.Annotated)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSuppressNullableWarningSyntax(SyntaxNode syntax)
    {
        while (syntax is ParenthesizedExpressionSyntax paren)
        {
            syntax = paren.Expression;
        }

        return syntax is PostfixUnaryExpressionSyntax
        {
            RawKind: (int)SyntaxKind.SuppressNullableWarningExpression,
        };
    }

    private static bool IsByteArrayOrByteSpan(
        ITypeSymbol? type,
        INamedTypeSymbol? spanOfByte,
        INamedTypeSymbol? readOnlySpanOfByte)
    {
        if (type is null)
        {
            return false;
        }

        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
        {
            return true;
        }

        return (spanOfByte is not null && SymbolEqualityComparer.Default.Equals(type, spanOfByte))
            || (readOnlySpanOfByte is not null && SymbolEqualityComparer.Default.Equals(type, readOnlySpanOfByte));
    }

    private static bool CanHoistToStaticField(IInvocationOperation invocation, LoopCompileMethodDescriptor desc)
    {
        if (!desc.AllowStaticHoist || !invocation.TargetMethod.IsStatic)
        {
            return false;
        }

        if (invocation.Syntax.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax))
        {
            return false;
        }

        if (invocation.Syntax.Ancestors().Any(static a =>
                a is MethodDeclarationSyntax { TypeParameterList: not null }
                or LocalFunctionStatementSyntax { TypeParameterList: not null }))
        {
            return false;
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue)
            {
                continue;
            }

            IOperation unwrapped = UnwrapConversion(arg.Value);
            if (unwrapped.ConstantValue is not { HasValue: true, Value: not null })
            {
                return false;
            }

            if (unwrapped is ILocalReferenceOperation or IParameterReferenceOperation)
            {
                return false;
            }

            if (unwrapped is not ILiteralOperation
                and not IFieldReferenceOperation { Field: { IsConst: true, IsStatic: true, DeclaredAccessibility: Accessibility.Public or Accessibility.Internal } })
            {
                return false;
            }
        }

        return true;
    }

    private static ITypeSymbol UnwrapAwaitableReturnType(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol named
            && named.IsGenericType
            && named.TypeArguments.Length == 1
            && (string.Equals(named.Name, "Task", StringComparison.Ordinal)
                || string.Equals(named.Name, "ValueTask", StringComparison.Ordinal))
            && string.Equals(named.ContainingNamespace?.ToDisplayString(), "System.Threading.Tasks", StringComparison.Ordinal))
        {
            return named.TypeArguments[0];
        }

        return returnType;
    }

    private static bool IsResultDiscarded(IInvocationOperation invocation)
    {
        IOperation current = invocation;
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

            return parent is IExpressionStatementOperation
                || parent is ISimpleAssignmentOperation { Target: IDiscardOperation };
        }

        return false;
    }

    private static bool IsCollectionCountProperty(
        IOperation op,
        ActiveVerticalSymbols active,
        out IPropertyReferenceOperation? countRef,
        out ResultDescriptor? descriptor)
    {
        if (UnwrapConversion(op) is IPropertyReferenceOperation propRef
            && string.Equals(propRef.Property.Name, "Count", StringComparison.Ordinal)
            && propRef.Instance is IPropertyReferenceOperation collRef
            && collRef.Instance is not null
            && collRef.Property.ContainingType is INamedTypeSymbol ownerType
            && active.ResultTypes.TryGetValue(ownerType, out ResultDescriptor? desc)
            && desc.CollectionMember is not null
            && string.Equals(collRef.Property.Name, desc.CollectionMember, StringComparison.Ordinal))
        {
            countRef = propRef;
            descriptor = desc;
            return true;
        }

        countRef = null;
        descriptor = null;
        return false;
    }

    private static bool IsInsideLoop(IOperation op)
    {
        for (IOperation? current = op.Parent; current is not null; current = current.Parent)
        {
            if (current is ILoopOperation)
            {
                return true;
            }

            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsRequestOrMessageHandler(ISymbol? owningSymbol)
    {
        if (owningSymbol is not IMethodSymbol method)
        {
            return false;
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            string? paramType = param.Type.ToDisplayString();
            if (paramType is "Microsoft.AspNetCore.Http.HttpContext" or "Microsoft.AspNetCore.Http.HttpRequest")
            {
                return true;
            }
        }

        foreach (AttributeData attr in method.GetAttributes())
        {
            string? name = attr.AttributeClass?.Name;
            if (name is "HttpGetAttribute" or "HttpPostAttribute" or "HttpPutAttribute" or "HttpDeleteAttribute" or "HttpPatchAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnboundedLimitValue(IOperation value, out string reason)
    {
        Optional<object?> constant = UnwrapConversion(value).ConstantValue;
        if (!constant.HasValue)
        {
            reason = string.Empty;
            return false;
        }

        switch (constant.Value)
        {
            case int i when i <= 0 || i == int.MaxValue:
                reason = "cannot be <= 0 or int.MaxValue";
                return true;
            case long l when l <= 0 || l == long.MaxValue:
                reason = "cannot be <= 0 or long.MaxValue";
                return true;
            case ulong ul when ul == 0 || ul == ulong.MaxValue:
                reason = "cannot be 0 or ulong.MaxValue";
                return true;
            case double d when double.IsNaN(d) || double.IsInfinity(d) || d <= 0.0:
                reason = "must be finite and positive";
                return true;
            default:
                reason = string.Empty;
                return false;
        }
    }

    private static bool TryGetConstantBool(IOperation op, out bool value)
    {
        if (UnwrapConversion(op).ConstantValue is { HasValue: true, Value: bool b })
        {
            value = b;
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryGetConstantInt32(IOperation op, out int value)
    {
        if (UnwrapConversion(op).ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsConstantNull(IOperation op)
    {
        IOperation unwrapped = UnwrapConversion(op);
        return unwrapped.ConstantValue is { HasValue: true, Value: null }
            || unwrapped.Kind == OperationKind.DefaultValue && unwrapped.Type?.IsReferenceType == true;
    }

    private static bool IsUtf8EncodingExpression(IOperation? instance, INamedTypeSymbol encodingType) =>
        instance is IPropertyReferenceOperation propRef
        && string.Equals(propRef.Property.Name, "UTF8", StringComparison.Ordinal)
        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, encodingType);

    private static bool DerivesFromOrEquals(INamedTypeSymbol? candidate, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = candidate; current is not null; current = current.BaseType)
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

    private static IOperation UnwrapAwaitAndConversion(IOperation op)
    {
        while (true)
        {
            if (op is IConversionOperation conv)
            {
                op = conv.Operand;
            }
            else if (op is IAwaitOperation awaitOp)
            {
                op = awaitOp.Operation;
            }
            else if (op is IInvocationOperation call
                && call.Instance is not null
                && call.TargetMethod.Name is "ConfigureAwait" or "AsTask")
            {
                op = call.Instance;
            }
            else
            {
                return op;
            }
        }
    }

    // ------------------------------------------------------------------
    // Metadata descriptor records & compilation-scoped symbol index
    // ------------------------------------------------------------------

    private sealed class ResultDescriptor(
        string typeMetadataName,
        string passMember,
        string? truncatedMember,
        string? collectionMember,
        string? securityMember = null,
        bool TrackPropertyInitializer = false)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string PassMember { get; } = passMember;
        public string? TruncatedMember { get; } = truncatedMember;
        public string? CollectionMember { get; } = collectionMember;
        public string? SecurityMember { get; } = securityMember;
        public bool TrackPropertyInitializer { get; } = TrackPropertyInitializer;
    }

    private sealed class MethodDescriptor(string typeMetadataName, string methodName, string message)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string MethodName { get; } = methodName;
        public string Message { get; } = message;
    }

    private sealed class BoolPropertyOptInDescriptor(string typeMetadataName, string propertyName, bool badValue, string message)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string PropertyName { get; } = propertyName;
        public bool BadValue { get; } = badValue;
        public string Message { get; } = message;
    }

    private sealed class BoolParamOptInDescriptor(string typeMetadataName, string memberName, string parameterName, bool badValue, string message)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string MemberName { get; } = memberName;
        public string ParameterName { get; } = parameterName;
        public bool BadValue { get; } = badValue;
        public string Message { get; } = message;
    }

    private sealed class LimitOptionDescriptor(string typeMetadataName, string[] limitProperties)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string[] LimitProperties { get; } = limitProperties;
    }

    private sealed class ExternalLinkPolicyCtorDescriptor(string typeMetadataName, string resolverParamName, string allowParamName, string message)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string ResolverParamName { get; } = resolverParamName;
        public string AllowParamName { get; } = allowParamName;
        public string Message { get; } = message;
    }

    private sealed class BuildContainmentParamDescriptor(string typeMetadataName, string methodName, string parameterName)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string MethodName { get; } = methodName;
        public string ParameterName { get; } = parameterName;
    }

    private sealed class BuildDocumentValidationDescriptor(
        string typeMetadataName,
        string[] pathReadMethods,
        string[] pathReadProperties,
        string[] validatorMethods,
        string suggestedValidatorText)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public HashSet<string> PathReadMethods { get; } = new(pathReadMethods, StringComparer.Ordinal);
        public HashSet<string> PathReadProperties { get; } = new(pathReadProperties, StringComparer.Ordinal);
        public HashSet<string> ValidatorMethods { get; } = new(validatorMethods, StringComparer.Ordinal);
        public string SuggestedValidatorText { get; } = suggestedValidatorText;
    }

    private sealed class LoopCompileMethodDescriptor(string typeMetadataName, string methodName, string message, bool allowStaticHoist = false)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string MethodName { get; } = methodName;
        public string Message { get; } = message;
        public bool AllowStaticHoist { get; } = allowStaticHoist;
    }

    private sealed class Utf8SpanOverloadDescriptor(string typeMetadataName, string methodName)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string MethodName { get; } = methodName;
    }

    private sealed class Utf8WriteReplacementDescriptor(string typeMetadataName, string stringMethod, string utf8BytesMethod, string bufferWriterMethod)
    {
        public string TypeMetadataName { get; } = typeMetadataName;
        public string StringMethod { get; } = stringMethod;
        public string Utf8BytesMethod { get; } = utf8BytesMethod;
        public string BufferWriterMethod { get; } = bufferWriterMethod;
    }

    private sealed class ResultLocalState(Location location, INamedTypeSymbol type, ResultDescriptor descriptor)
    {
        public Location Location { get; } = location;
        public INamedTypeSymbol Type { get; } = type;
        public ResultDescriptor Descriptor { get; } = descriptor;
        public bool CheckedPass { get; set; }
        public bool CheckedTruncated { get; set; }
        public bool CheckedViaCountComparison { get; set; }
        public bool CheckedSecurityMember { get; set; }
        public bool Escaped { get; set; }
    }

    private sealed class BuildDocState(BuildDocumentValidationDescriptor descriptor)
    {
        public BuildDocumentValidationDescriptor Descriptor { get; } = descriptor;
        public Location? FirstPathReadLocation { get; set; }
        public bool Validated { get; set; }
        public bool Escaped { get; set; }
    }

    private sealed class WsRmManagerState(Location location, bool alreadyReportedInLoop)
    {
        public Location Location { get; } = location;
        public bool AlreadyReportedInLoop { get; } = alreadyReportedInLoop;
        public bool RecordedInbound { get; set; }
        public bool Escaped { get; set; }
    }

    private sealed class ActiveVerticalSymbols
    {
        public Dictionary<INamedTypeSymbol, ResultDescriptor> ResultTypes { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, Dictionary<string, string>> MustUseReturnMethods { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, Dictionary<string, BoolPropertyOptInDescriptor>> BoolOptIns { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, List<BoolParamOptInDescriptor>> BoolParamOptIns { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, HashSet<string>> LimitOptions { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, ExternalLinkPolicyCtorDescriptor> LinkPolicyCtors { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, Dictionary<string, string>> BuildContainmentParams { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, BuildDocumentValidationDescriptor> BuildDocValidators { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, Dictionary<string, LoopCompileMethodDescriptor>> LoopCompileMethods { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, HashSet<string>> Utf8SpanOverloads { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<INamedTypeSymbol, Dictionary<string, Utf8WriteReplacementDescriptor>> Utf8WriteReplacements { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<INamedTypeSymbol> WsdlDocumentTypes { get; } = new(SymbolEqualityComparer.Default);

        public INamedTypeSymbol? WsdlParseOptions { get; private set; }
        public INamedTypeSymbol? CatalogRestrictedResolver { get; private set; }
        public INamedTypeSymbol? WsRmSequenceManager { get; private set; }
        public INamedTypeSymbol? EpubValidationOptions { get; private set; }
        public INamedTypeSymbol? DitaMapResolver { get; private set; }
        public INamedTypeSymbol? CsdbPackageReader { get; private set; }
        public INamedTypeSymbol? StepXmlIndex { get; private set; }
        public INamedTypeSymbol? ImfIntegrityVerifier { get; private set; }
        public INamedTypeSymbol? DashDuration { get; private set; }
        public INamedTypeSymbol? Iso19115ValidationOptions { get; private set; }
        public INamedTypeSymbol? AllowlistedLinkResolverPolicy { get; private set; }
        public INamedTypeSymbol? EncodingType { get; private set; }
        public INamedTypeSymbol? SpanOfByte { get; private set; }
        public INamedTypeSymbol? ReadOnlySpanOfByte { get; private set; }

        public bool HasAssignmentChecks =>
            BoolOptIns.Count > 0 || LimitOptions.Count > 0 || EpubValidationOptions is not null || WsdlParseOptions is not null || Iso19115ValidationOptions is not null;

        public bool HasObjectCreationChecks =>
            BoolParamOptIns.Count > 0 || LinkPolicyCtors.Count > 0 || DitaMapResolver is not null || EpubValidationOptions is not null || CatalogRestrictedResolver is not null || WsRmSequenceManager is not null;

        public bool HasInvocationChecks =>
            ResultTypes.Count > 0
            || MustUseReturnMethods.Count > 0
            || BoolParamOptIns.Count > 0
            || ImfIntegrityVerifier is not null
            || DashDuration is not null
            || CsdbPackageReader is not null
            || StepXmlIndex is not null
            || BuildContainmentParams.Count > 0
            || LoopCompileMethods.Count > 0
            || WsdlDocumentTypes.Count > 0
            || Utf8SpanOverloads.Count > 0
            || Utf8WriteReplacements.Count > 0;

        public bool HasBinaryCountChecks => ResultTypes.Count > 0;

        public bool HasBlockChecks =>
            ResultTypes.Count > 0 || BuildDocValidators.Count > 0 || WsRmSequenceManager is not null;

        public bool HasAny =>
            HasAssignmentChecks || HasObjectCreationChecks || HasInvocationChecks || HasBinaryCountChecks || HasBlockChecks;

        public static ActiveVerticalSymbols Create(Compilation compilation)
        {
            var active = new ActiveVerticalSymbols();
            bool hasAnyVertical = false;

            foreach (ResultDescriptor desc in s_resultDescriptors)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    active.ResultTypes[sym] = desc;
                    hasAnyVertical = true;
                }
            }

            foreach (MethodDescriptor desc in s_mustUseReturnDescriptors)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddDict(active.MustUseReturnMethods, sym)[desc.MethodName] = desc.Message;
                    hasAnyVertical = true;
                }
            }

            foreach (BoolPropertyOptInDescriptor desc in s_boolOptInDescriptors)
            {
                // Gate XmlCatalogOptions only if at least one vertical is referenced
                if (string.Equals(desc.TypeMetadataName, "System.Text.Xml.Catalogs.XmlCatalogOptions", StringComparison.Ordinal))
                {
                    continue;
                }

                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddDict(active.BoolOptIns, sym)[desc.PropertyName] = desc;
                    hasAnyVertical = true;
                }
            }

            foreach (BoolParamOptInDescriptor desc in s_boolParamDescriptors)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    if (!active.BoolParamOptIns.TryGetValue(sym, out List<BoolParamOptInDescriptor>? list))
                    {
                        list = [];
                        active.BoolParamOptIns[sym] = list;
                    }

                    list.Add(desc);
                    hasAnyVertical = true;
                }
            }

            foreach (LimitOptionDescriptor desc in s_limitOptionDescriptors)
            {
                if (string.Equals(desc.TypeMetadataName, "System.Text.Xml.Catalogs.XmlCatalogOptions", StringComparison.Ordinal))
                {
                    continue;
                }

                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    HashSet<string> set = GetOrAddSet(active.LimitOptions, sym);
                    foreach (string prop in desc.LimitProperties)
                    {
                        set.Add(prop);
                    }

                    hasAnyVertical = true;
                }
            }

            foreach (ExternalLinkPolicyCtorDescriptor desc in s_linkPolicyCtors)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    active.LinkPolicyCtors[sym] = desc;
                    hasAnyVertical = true;
                }
            }

            foreach (BuildContainmentParamDescriptor desc in s_buildContainmentParams)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddDict(active.BuildContainmentParams, sym)[desc.MethodName] = desc.ParameterName;
                    hasAnyVertical = true;
                }
            }

            foreach (BuildDocumentValidationDescriptor desc in s_buildDocValidators)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    active.BuildDocValidators[sym] = desc;
                    hasAnyVertical = true;
                }
            }

            foreach (LoopCompileMethodDescriptor desc in s_loopCompileMethods)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddDict(active.LoopCompileMethods, sym)[desc.MethodName] = desc;
                    hasAnyVertical = true;
                }
            }

            foreach (Utf8SpanOverloadDescriptor desc in s_utf8SpanOverloads)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddSet(active.Utf8SpanOverloads, sym).Add(desc.MethodName);
                    hasAnyVertical = true;
                }
            }

            foreach (Utf8WriteReplacementDescriptor desc in s_utf8WriteReplacements)
            {
                if (compilation.GetTypeByMetadataName(desc.TypeMetadataName) is INamedTypeSymbol sym)
                {
                    GetOrAddDict(active.Utf8WriteReplacements, sym)[desc.StringMethod] = desc;
                    hasAnyVertical = true;
                }
            }

            active.WsdlParseOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Wsdl.WsdlParseOptions");
            if (compilation.GetTypeByMetadataName("System.Text.Xml.Wsdl.Wsdl11Document") is INamedTypeSymbol wsdl11)
            {
                active.WsdlDocumentTypes.Add(wsdl11);
                hasAnyVertical = true;
            }

            if (compilation.GetTypeByMetadataName("System.Text.Xml.Wsdl.Wsdl20Document") is INamedTypeSymbol wsdl20)
            {
                active.WsdlDocumentTypes.Add(wsdl20);
                hasAnyVertical = true;
            }

            active.WsRmSequenceManager = compilation.GetTypeByMetadataName("System.Text.Xml.ReliableMessaging.WsRmSequenceManager");
            active.EpubValidationOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Epub.EpubValidationOptions");
            active.DitaMapResolver = compilation.GetTypeByMetadataName("System.Text.Xml.Publishing.DitaMapResolver");
            active.CsdbPackageReader = compilation.GetTypeByMetadataName("System.Text.Xml.S1000D.CsdbPackageReader");
            active.StepXmlIndex = compilation.GetTypeByMetadataName("System.Text.Xml.Manufacturing.StepXmlIndex");
            active.ImfIntegrityVerifier = compilation.GetTypeByMetadataName("System.Text.Xml.Media.Imf.ImfIntegrityVerifier");
            active.DashDuration = compilation.GetTypeByMetadataName("System.Text.Xml.Media.Dash.DashDuration");
            active.Iso19115ValidationOptions = compilation.GetTypeByMetadataName("System.Text.Xml.Geospatial.Metadata.Iso19115ValidationOptions");

            if (active.WsdlParseOptions is not null
                || active.WsRmSequenceManager is not null
                || active.EpubValidationOptions is not null
                || active.DitaMapResolver is not null
                || active.CsdbPackageReader is not null
                || active.StepXmlIndex is not null
                || active.ImfIntegrityVerifier is not null
                || active.DashDuration is not null
                || active.Iso19115ValidationOptions is not null)
            {
                hasAnyVertical = true;
            }

            if (!hasAnyVertical)
            {
                return active;
            }

            // Now resolve shared helper types & XmlCatalogOptions only when at least one vertical is referenced
            active.CatalogRestrictedResolver = active.WsdlParseOptions is not null
                ? compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.CatalogRestrictedResolver")
                : null;
            active.AllowlistedLinkResolverPolicy = active.LinkPolicyCtors.Count > 0
                ? compilation.GetTypeByMetadataName("System.Text.Xml.Linking.AllowlistedLinkResolverPolicy")
                : null;

            if (active.WsdlParseOptions is not null || active.DitaMapResolver is not null || active.CsdbPackageReader is not null || active.Iso19115ValidationOptions is not null)
            {
                if (compilation.GetTypeByMetadataName("System.Text.Xml.Catalogs.XmlCatalogOptions") is INamedTypeSymbol catOpts)
                {
                    foreach (BoolPropertyOptInDescriptor desc in s_boolOptInDescriptors)
                    {
                        if (string.Equals(desc.TypeMetadataName, "System.Text.Xml.Catalogs.XmlCatalogOptions", StringComparison.Ordinal))
                        {
                            GetOrAddDict(active.BoolOptIns, catOpts)[desc.PropertyName] = desc;
                        }
                    }

                    foreach (LimitOptionDescriptor desc in s_limitOptionDescriptors)
                    {
                        if (string.Equals(desc.TypeMetadataName, "System.Text.Xml.Catalogs.XmlCatalogOptions", StringComparison.Ordinal))
                        {
                            HashSet<string> set = GetOrAddSet(active.LimitOptions, catOpts);
                            foreach (string prop in desc.LimitProperties)
                            {
                                set.Add(prop);
                            }
                        }
                    }
                }
            }

            if (active.Utf8SpanOverloads.Count > 0 || active.Utf8WriteReplacements.Count > 0)
            {
                active.EncodingType = compilation.GetTypeByMetadataName("System.Text.Encoding");
                INamedTypeSymbol? byteType = compilation.GetSpecialType(SpecialType.System_Byte);
                if (compilation.GetTypeByMetadataName("System.Span`1") is INamedTypeSymbol spanDef)
                {
                    active.SpanOfByte = spanDef.Construct(byteType);
                }

                if (compilation.GetTypeByMetadataName("System.ReadOnlySpan`1") is INamedTypeSymbol roSpanDef)
                {
                    active.ReadOnlySpanOfByte = roSpanDef.Construct(byteType);
                }
            }

            return active;
        }

        private static Dictionary<string, TValue> GetOrAddDict<TValue>(
            Dictionary<INamedTypeSymbol, Dictionary<string, TValue>> outer,
            INamedTypeSymbol key)
        {
            if (!outer.TryGetValue(key, out Dictionary<string, TValue>? inner))
            {
                inner = new Dictionary<string, TValue>(StringComparer.Ordinal);
                outer[key] = inner;
            }

            return inner;
        }

        private static HashSet<string> GetOrAddSet(
            Dictionary<INamedTypeSymbol, HashSet<string>> outer,
            INamedTypeSymbol key)
        {
            if (!outer.TryGetValue(key, out HashSet<string>? inner))
            {
                inner = new HashSet<string>(StringComparer.Ordinal);
                outer[key] = inner;
            }

            return inner;
        }
    }
}
