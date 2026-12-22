using System.Collections.Immutable;
using CoreXml.Analyzers.Verticals;
using CoreXml.CodeFixes.Verticals;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace CoreXml.Analyzers.Tests.Verticals;

public sealed class IndustryVerticalsAnalyzerTests
{
    private const string AllVerticalStubs = """
        #nullable enable
        using System;
        using System.Buffers;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;

        namespace CoreXml.Catalogs
        {
            public sealed class XmlCatalog { }
            public sealed class XmlCatalogOptions
            {
                public bool AllowDtd { get; set; }
                public int MaxDelegationDepth { get; set; } = 8;
                public bool PrivacySafeDiagnostics { get; set; } = true;
            }
            public sealed class CatalogRestrictedResolver
            {
                public CatalogRestrictedResolver(XmlCatalog catalog, string rootDirectory, XmlCatalogOptions? options = null) { }
                public CatalogRestrictedResolver(XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, XmlCatalogOptions? options = null) { }
            }
            public sealed class CatalogSchemaResolver { }
        }

        namespace CoreXml.Linking
        {
            public interface IXmlLinkResolver { }
            public sealed class AllowlistedLinkResolverPolicy : IXmlLinkResolver { }
        }

        namespace CoreXml.Cryptography
        {
            public interface IXmlSignerTrustPolicy { }
            public sealed class XmlSignatureProfile { }
        }

        namespace CoreXml.Schema
        {
            public sealed class XmlCompiledSchema { }
            public sealed class XmlSchemaCompilationOptions { }
        }

        namespace CoreXml.Wsdl
        {
            public sealed class WsdlParseOptions
            {
                public bool AllowRpcEncoded { get; set; }
                public bool CompileSchemas { get; set; }
                public int MaxDepth { get; set; } = 64;
                public CoreXml.Catalogs.CatalogRestrictedResolver? Resolver { get; set; }
            }
            public sealed class Wsdl11Document
            {
                public static Wsdl11Document Parse(string wsdlXml, WsdlParseOptions? options = null, string? documentUri = null) => new();
                public static Wsdl11Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options = null, string? documentUri = null) => new();
            }
            public sealed class Wsdl20Document
            {
                public static Wsdl20Document Parse(string wsdlXml, WsdlParseOptions? options = null, string? documentUri = null) => new();
                public static Wsdl20Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options = null, string? documentUri = null) => new();
            }
        }

        namespace CoreXml.ReliableMessaging
        {
            public sealed class WsRmDeliveryResult { }
            public sealed class WsRmHeaderSet { }
            public sealed class WsRmLimits
            {
                public int MaxActiveSequences { get; set; } = 1024;
            }
            public sealed class WsRmSequenceHeader
            {
                public WsRmSequenceHeader(string identifier, ulong messageNumber, bool mustUnderstand = true) { }
            }
            public sealed class WsRmAckRequested
            {
                public bool MustUnderstand { get; init; } = true;
                public WsRmAckRequested(string Identifier, bool MustUnderstand = true) { }
            }
            public sealed class WsRmSequenceManager
            {
                public WsRmSequenceManager(WsRmLimits? limits = null) { }
                public WsRmDeliveryResult RecordInboundMessage(string identifier, ulong messageNumber) => new();
            }
            public static class WsRmHeaderCodec
            {
                public static WsRmHeaderSet Parse(string xml, WsRmLimits? limits = null) => new();
                public static WsRmHeaderSet Parse(ReadOnlySpan<byte> utf8Xml, WsRmLimits? limits = null) => new();
            }
        }

        namespace CoreXml.Xbrl
        {
            public sealed class XbrlInstance { }
            public sealed class XbrlDts { }
            public sealed class XbrlTaxonomyPackageReader { }
            public sealed class XbrlLimits
            {
                public double MaxCompressionRatio { get; set; } = 50.0;
                public int MaxFacts { get; set; } = 100000;
            }
            public sealed class XdtValidationResult
            {
                public bool IsValid { get; init; }
                public IReadOnlyList<string> Findings { get; init; } = Array.Empty<string>();
                public static XdtValidationResult Create() => new();
            }
            public sealed class XbrlFormulaResult
            {
                public bool Passed { get; init; }
                public string AssertionId { get; init; } = "";
            }
            public static class XbrlFormulaEvaluator
            {
                public static IReadOnlyList<XbrlFormulaResult> Evaluate() => Array.Empty<XbrlFormulaResult>();
            }
            public static class InlineXbrlExtractor
            {
                public static XbrlInstance Extract(string xhtml, XbrlLimits? limits = null, bool requireLanguageOnNonNumeric = true) => new();
                public static XbrlInstance Extract(ReadOnlySpan<byte> utf8Xhtml, XbrlLimits? limits = null, bool requireLanguageOnNonNumeric = true) => new();
            }
            public static class XbrlInstanceReader
            {
                public static XbrlInstance Parse(string xml, XbrlLimits? limits = null) => new();
                public static XbrlInstance Parse(ReadOnlySpan<byte> utf8Xml, XbrlLimits? limits = null) => new();
            }
            public static class XbrlDtsLoader
            {
                public static XbrlDts LoadFromCatalog(CoreXml.Catalogs.XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, IReadOnlyList<string> entryPointUris, XbrlLimits? limits = null, bool compileXsd = false) => new();
                public static XbrlDts LoadFromPackage(XbrlTaxonomyPackageReader package, string? entryPointUri = null, XbrlLimits? limits = null, bool compileXsd = false) => new();
            }
            public static class OimConverter
            {
                public static XbrlInstance FromJson(string json, XbrlLimits? limits = null) => new();
                public static XbrlInstance FromJson(ReadOnlySpan<byte> utf8Json, XbrlLimits? limits = null) => new();
                public static string ToJsonString(XbrlInstance instance) => "";
                public static byte[] ToJsonUtf8Bytes(XbrlInstance instance) => Array.Empty<byte>();
                public static void ToJson(XbrlInstance instance, IBufferWriter<byte> output) { }
            }
        }

        namespace CoreXml.Fpml
        {
            public sealed class FpmlMessage { }
            public sealed class FpmlLimits
            {
                public int MaxTrades { get; set; } = 1000;
            }
            public sealed class FpmlRuleValidationResult
            {
                public bool IsValid { get; init; }
                public IReadOnlyList<string> Violations { get; init; } = Array.Empty<string>();
                public static FpmlRuleValidationResult Create() => new();
            }
            public sealed class FpmlRulePack
            {
                public static FpmlRulePack CreateCore513Pack(string namespaceUri = "http://www.fpml.org/FpML-5/confirmation") => new();
                public static FpmlRulePack CreateCore514Pack(string namespaceUri = "http://www.fpml.org/FpML-5/confirmation") => new();
                public FpmlRuleValidationResult Validate(ReadOnlySpan<byte> utf8Xml, FpmlLimits? limits = null) => new();
            }
            public static class FpmlEnvelopeReader
            {
                public static FpmlMessage Parse(string xml, FpmlLimits? limits = null) => new();
                public static FpmlMessage Parse(ReadOnlySpan<byte> utf8Xml, FpmlLimits? limits = null) => new();
            }
        }

        namespace CoreXml.EInvoicing
        {
            public sealed class EInvoicingValidationOptions
            {
                public bool ValidateSchematron { get; set; } = true;
                public int MaxLines { get; set; } = 10000;
            }
            public sealed class EInvoicingValidationResult
            {
                public bool IsValid { get; }
                public bool Truncated { get; }
                public IReadOnlyList<string> Findings { get; } = Array.Empty<string>();
            }
            public static class En16931Validator
            {
                public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) => new();
                public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) => new();
            }
            public static class FacturXXmlProfile
            {
                public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) => new();
                public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) => new();
            }
            public static class FatturaPa122Validator
            {
                public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) => new();
                public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) => new();
            }
            public static class PeppolBis3Profile
            {
                public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) => new();
                public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) => new();
            }
            public static class XRechnungProfile
            {
                public static EInvoicingValidationResult Validate(string xml, bool require302 = false, EInvoicingValidationOptions? options = null) => new();
                public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, bool require302 = false, EInvoicingValidationOptions? options = null) => new();
            }
        }

        namespace CoreXml.TaxFiling
        {
            public sealed class TaxFilingValidationOptions
            {
                public double MaxZipCompressionRatio { get; set; } = 50.0;
            }
            public sealed class TaxFilingValidationResult
            {
                public bool IsValid { get; }
                public bool Truncated { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public static class CbcV2Validator
            {
                public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null) => new();
                public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null) => new();
            }
            public static class CrsV3Validator
            {
                public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null) => new();
                public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null) => new();
            }
            public static class Fatca201Validator
            {
                public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null) => new();
                public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null) => new();
            }
            public static class IrsMefValidator
            {
                public static TaxFilingValidationResult ValidateManifest(string xml, TaxFilingValidationOptions? options = null) => new();
                public static TaxFilingValidationResult ValidateManifest(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null) => new();
            }
            public static class Saft20Validator
            {
                public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null) => new();
                public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null) => new();
            }
        }

        namespace CoreXml.LegalDocML
        {
            public sealed class AkomaNtosoOptions
            {
                public bool RequireNamespace { get; set; } = true;
                public bool ValidateFrbrUris { get; set; } = true;
                public int MaxProvisions { get; set; } = 50000;
            }
            public sealed class AkomaNtosoDocument
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
                public static AkomaNtosoDocument Parse(string xml, AkomaNtosoOptions? options = null) => new();
                public static AkomaNtosoDocument Parse(ReadOnlySpan<byte> utf8Xml, AkomaNtosoOptions? options = null) => new();
            }
        }

        namespace CoreXml.Niem
        {
            public sealed class NiemIepdOptions
            {
                public int MaxEntries { get; set; } = 1024;
            }
            public sealed class NiemValidationResult
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public sealed class NiemIepdPackage
            {
                public CoreXml.Schema.XmlCompiledSchema CompileSchema(string entrySchemaPath, CoreXml.Schema.XmlSchemaCompilationOptions? options = null) => new();
                public NiemValidationResult ValidateAllSchemas() => new();
            }
            public static class NiemIepdReader
            {
                public static NiemIepdPackage ReadFromDirectory(string rootDirectory, NiemIepdOptions? options = null) => new();
                public static NiemIepdPackage ReadFromZip(Stream zipStream, NiemIepdOptions? options = null, bool leaveOpen = false) => new();
            }
            public static class NiemConformanceTargetValidator
            {
                public static NiemValidationResult ValidateSchema(string xsdXml) => new();
                public static NiemValidationResult ValidateSchema(ReadOnlySpan<byte> xsdUtf8) => new();
            }
        }

        namespace CoreXml.CodeLists
        {
            public sealed class CodeListOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public int MaxRows { get; set; } = 100000;
            }
            public sealed class CodeListTable { }
            public sealed class CvaCompiledDocument { }
            public sealed class CvaOptions
            {
                public int MaxContexts { get; set; } = 1000;
            }
            public sealed class CvaValidationOptions
            {
                public int MaxDiagnostics { get; set; } = 100;
            }
            public sealed class CvaValidationResult
            {
                public bool IsValid { get; }
                public bool Truncated { get; }
                public IReadOnlyList<string> Violations { get; } = Array.Empty<string>();
            }
            public static class GenericodeReader
            {
                public static CodeListTable Read(string xml, CodeListOptions? options = null) => new();
                public static CodeListTable Read(ReadOnlySpan<byte> utf8Xml, CodeListOptions? options = null) => new();
            }
            public static class CvaCompiler
            {
                public static CvaCompiledDocument Compile(string cvaXml, IReadOnlyDictionary<string, CodeListTable> codeLists, CvaOptions? options = null) => new();
                public static CvaCompiledDocument Compile(ReadOnlySpan<byte> utf8Cva, IReadOnlyDictionary<string, CodeListTable> codeLists, CvaOptions? options = null) => new();
            }
            public sealed class CvaValidator
            {
                public CvaValidator(CvaCompiledDocument compiled) { }
                public CvaValidationResult Validate(string xml, CvaValidationOptions? options = null) => new();
                public CvaValidationResult Validate(ReadOnlySpan<byte> utf8Xml, CvaValidationOptions? options = null) => new();
            }
        }

        namespace CoreXml.Epub
        {
            public sealed class EpubPackage { }
            public sealed class EpubPackageLimits
            {
                public int MaxSignatures { get; set; } = 64;
            }
            public sealed class EpubValidationOptions
            {
                public bool SanitizeEmbeddedSvg { get; set; } = true;
                public bool ValidateContentDocuments { get; set; } = true;
                public CoreXml.Cryptography.XmlSignatureProfile? SignatureProfile { get; set; }
                public CoreXml.Cryptography.IXmlSignerTrustPolicy? SignerTrustPolicy { get; set; }
            }
            public sealed class EpubValidationResult
            {
                public bool IsValid { get; }
                public bool RequiresDownstreamHtmlSanitizationAndCsp { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public static class EpubValidator
            {
                public static EpubValidationResult Validate(EpubPackage package, EpubValidationOptions? options = null) => new();
                public static System.Threading.Tasks.Task<EpubValidationResult> ValidateAsync(EpubPackage package, EpubValidationOptions? options = null) => System.Threading.Tasks.Task.FromResult(new EpubValidationResult());
            }
        }

        namespace CoreXml.Publishing
        {
            public sealed class DitaMapOptions
            {
                public bool AllowInternalSubset { get; set; }
                public int MaxTopics { get; set; } = 10000;
            }
            public sealed class DitaMapResolver
            {
                public DitaMapResolver(Func<string, ReadOnlyMemory<byte>?> resourceProvider, DitaMapOptions? options = null) { }
                public DitaMapResolver(CoreXml.Catalogs.CatalogRestrictedResolver catalogResolver, DitaMapOptions? options = null) { }
            }
            public sealed class DocBookProcessOptions
            {
                public bool ValidateAssemblyReferences { get; set; } = true;
                public long MaxOutputBytes { get; set; } = 1048576;
            }
            public sealed class DocBookProcessResult
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public static class DocBookAssemblyProcessor
            {
                public static DocBookProcessResult Process(ReadOnlySpan<byte> utf8Xml) => new();
            }
            public sealed class PublishingProfileValidationResult
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public static class PublishingProfileValidator
            {
                public static PublishingProfileValidationResult Validate(ReadOnlySpan<byte> utf8Xml) => new();
            }
            public sealed class OnixFeedReaderOptions
            {
                public long MaxProducts { get; set; } = 100000;
            }
            public sealed class DitavalFilter
            {
                public static DitavalFilter Parse(string xml, int maxBytes = 1048576) => new();
                public static DitavalFilter Parse(ReadOnlySpan<byte> utf8Xml, int maxBytes = 1048576) => new();
            }
        }

        namespace CoreXml.S1000D
        {
            public sealed class CsdbPackageOptions
            {
                public bool EnableDtdInfosetForUnparsedEntities { get; set; }
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public long MaxIcnBytes { get; set; } = 16777216;
            }
            public sealed class ApplicabilityEvaluationOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public int MaxNodes { get; set; } = 10000;
            }
            public sealed class BrexValidationOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public long MaxXPathSteps { get; set; } = 100000;
            }
            public sealed class BrexValidationResult
            {
                public bool IsValid { get; }
                public bool Truncated { get; }
                public IReadOnlyList<string> Diagnostics { get; } = Array.Empty<string>();
            }
            public sealed class CsdbPackageReader
            {
                public byte[] ReadAssetBytes(string relativePath, long maxBytes) => Array.Empty<byte>();
                public byte[] ReadAndSanitizeSvgIcn(string icnHrefOrRelativePath) => Array.Empty<byte>();
                public BrexValidationResult ValidateBrex() => new();
            }
            public sealed class ActTable
            {
                public static ActTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true) => new();
            }
            public sealed class BrexDocument
            {
                public static BrexDocument Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true) => new();
            }
            public sealed class CctTable
            {
                public static CctTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true) => new();
            }
            public sealed class PctTable
            {
                public static PctTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true) => new();
            }
        }

        namespace CoreXml.Manufacturing
        {
            public sealed class StepXmlReaderOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public long MaxSpillBytes { get; set; } = 1073741824;
            }
            public sealed class Ipc2581ReaderOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public int MaxDepth { get; set; } = 64;
            }
            public sealed class QifDocumentOptions
            {
                public bool PrivacySafeDiagnostics { get; set; } = true;
                public long MaxCharacteristics { get; set; } = 100000;
            }
            public sealed class StepXmlIndex
            {
                public int TraverseReferences(string rootId, int maxDepth = 64, int maxVisits = 100000) => 0;
            }
        }

        namespace CoreXml.Geospatial.Gpx
        {
            public sealed class GpxDocument { }
            public sealed class GpxOptions
            {
                public bool RequireGpx11Namespace { get; set; } = true;
                public bool RequireVersion11 { get; set; } = true;
                public long MaxPoints { get; set; } = 1000000;
            }
            public sealed class GpxReader
            {
                public static GpxDocument Read(string xml, GpxOptions? options = null) => new();
                public static GpxDocument Read(ReadOnlySpan<byte> utf8Xml, GpxOptions? options = null) => new();
            }
        }

        namespace CoreXml.Geospatial.Kml
        {
            public sealed class KmlDocument { }
            public sealed class KmlLinkPolicy
            {
                public KmlLinkPolicy(CoreXml.Linking.IXmlLinkResolver? resolver, bool allowExternalNetworkLinks = true, bool throwOnDenied = true) { }
            }
            public sealed class KmlOptions
            {
                public bool RequireKmlNamespace { get; set; } = true;
                public long MaxFeatures { get; set; } = 100000;
            }
            public sealed class KmzPackageOptions
            {
                public bool AllowFallbackRootKml { get; set; }
            }
            public sealed class KmlReader
            {
                public static KmlDocument Read(string xml, KmlOptions? options = null) => new();
                public static KmlDocument Read(ReadOnlySpan<byte> utf8Xml, KmlOptions? options = null) => new();
            }
        }

        namespace CoreXml.Geospatial.Gml
        {
            public sealed class GmlCoordinateOptions
            {
                public bool AllowNonFinite { get; set; }
                public bool RequireGmlNamespace { get; set; } = true;
                public long MaxCoordinateCount { get; set; } = 1000000;
            }
            public sealed class GmlReferenceOptions
            {
                public bool RejectDuplicateIds { get; set; } = true;
                public int MaxExpandedReferences { get; set; } = 10000;
            }
        }

        namespace CoreXml.Geospatial.Metadata
        {
            public sealed class Iso19115GeographicBoundingBox
            {
                public bool IsValid { get; }
            }
            public sealed class Iso19115MetadataRecord
            {
                public Iso19115GeographicBoundingBox? BoundingBox { get; }
            }
            public sealed class Iso19115ValidationOptions
            {
                public bool RunInspireSchematron { get; set; } = true;
                public bool RequireReferenceSystem { get; set; } = true;
                public string? RootSchemaXml { get; set; }
            }
            public sealed class Iso19115ValidationResult
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Issues { get; } = Array.Empty<string>();
            }
            public static class Iso19115MetadataReader
            {
                public static Iso19115MetadataRecord Read(string xml) => new();
                public static Iso19115MetadataRecord Read(ReadOnlySpan<byte> utf8Xml) => new();
            }
            public static class Iso19115MetadataValidator
            {
                public static Iso19115ValidationResult Validate(string xml, Iso19115ValidationOptions? options = null) => new();
                public static Iso19115ValidationResult Validate(ReadOnlySpan<byte> utf8Xml, Iso19115ValidationOptions? options = null) => new();
            }
        }

        namespace CoreXml.Media.TimedText
        {
            public sealed class TtmlOptions
            {
                public int MaxCues { get; set; } = 100000;
            }
            public sealed class TtmlValidationResult
            {
                public bool IsValid { get; }
                public IReadOnlyList<string> Issues { get; } = Array.Empty<string>();
            }
            public sealed class TtmlDocument
            {
                public static TtmlDocument Parse(string xml, TtmlOptions? options = null) => new();
                public static TtmlDocument Parse(ReadOnlySpan<byte> utf8Xml, TtmlOptions? options = null) => new();
            }
            public sealed class SmpteTtDocument { }
            public static class SmpteTtReader
            {
                public static SmpteTtDocument Read(string xml, TtmlOptions? options = null) => new();
                public static SmpteTtDocument Read(ReadOnlySpan<byte> utf8Xml, TtmlOptions? options = null) => new();
            }
            public static class EbuTtdValidator
            {
                public static TtmlValidationResult Validate(TtmlDocument document) => new();
            }
        }

        namespace CoreXml.Media.Dash
        {
            public sealed class DashMpd { }
            public sealed class DashLimits
            {
                public long MaxRepeatCountPerEntry { get; init; } = 10000;
            }
            public readonly struct DashDuration
            {
                public TimeSpan ToTimeSpanTruncated() => TimeSpan.Zero;
            }
            public sealed class DashXLinkPolicy
            {
                public DashXLinkPolicy(CoreXml.Linking.IXmlLinkResolver? innerResolver = null, bool allowExternalLinks = false, int maxDepth = 4, int maxExpansions = 16) { }
            }
            public static class DashMpdReader
            {
                public static DashMpd Read(string xml, DashLimits? limits = null) => new();
                public static DashMpd Read(ReadOnlySpan<byte> utf8Xml, DashLimits? limits = null) => new();
            }
            public static class DashMpdWriter
            {
                public static string WriteToString(DashMpd mpd, DashLimits? limits = null) => "";
                public static byte[] WriteToUtf8Bytes(DashMpd mpd, DashLimits? limits = null) => Array.Empty<byte>();
                public static void Write(DashMpd mpd, IBufferWriter<byte> destination, DashLimits? limits = null) { }
            }
        }

        namespace CoreXml.Media.Imf
        {
            public sealed class ImfOptions
            {
                public bool AllowLegacySha1BitRotCheck { get; init; }
                public int MaxAssets { get; init; } = 10000;
            }
            public sealed class ImfAssetVerificationResult
            {
                public bool IsValid { get; init; }
            }
            public sealed class ImfPackageVerificationReport
            {
                public bool AllValid { get; }
                public IReadOnlyList<ImfAssetVerificationResult> Results { get; } = Array.Empty<ImfAssetVerificationResult>();
            }
            public static class ImfIntegrityVerifier
            {
                public static bool VerifyLegacySha1BitRotNonCryptographic(Stream stream, string expectedBase64Sha1, bool acknowledgeNonCryptographicUse, ImfOptions? options = null, CancellationToken cancellationToken = default) => false;
                public static ImfAssetVerificationResult VerifyPackingListAsset() => new();
                public static ImfPackageVerificationReport VerifyPackingList() => new();
            }
            public sealed class SmpteSt4302TrustPolicy
            {
                public SmpteSt4302TrustPolicy(CoreXml.Cryptography.IXmlSignerTrustPolicy innerPolicy, int minimumRsaKeySizeBits = 2048) { }
                public SmpteSt4302TrustPolicy(IEnumerable<object> trustedCertificates, bool enforceValidityWindow = true, bool requireDigitalSignatureKeyUsage = true, int minimumRsaKeySizeBits = 2048) { }
                public static SmpteSt4302TrustPolicy CreateStrictClassical(IEnumerable<object> trustedCertificates, bool enforceValidityWindow = true, bool requireDigitalSignatureKeyUsage = true, int minimumRsaKeySizeBits = 3072) => new(trustedCertificates);
            }
        }

        namespace CoreXml.Media.Broadcast
        {
            public sealed class BroadcastOptions
            {
                public int MaxItems { get; init; } = 100000;
            }
            public sealed class BxfMessage { }
            public sealed class EbuCoreDocument { }
            public sealed class Scte224Media { }
            public static class BxfCodec
            {
                public static BxfMessage Read(string xml, BroadcastOptions? options = null) => new();
                public static BxfMessage Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null) => new();
                public static string WriteToString(BxfMessage message) => "";
                public static byte[] WriteToUtf8Bytes(BxfMessage message) => Array.Empty<byte>();
                public static void Write(BxfMessage message, IBufferWriter<byte> destination) { }
            }
            public static class EbuCoreCodec
            {
                public static EbuCoreDocument Read(string xml, BroadcastOptions? options = null) => new();
                public static EbuCoreDocument Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null) => new();
                public static string WriteToString(EbuCoreDocument document) => "";
                public static byte[] WriteToUtf8Bytes(EbuCoreDocument document) => Array.Empty<byte>();
                public static void Write(EbuCoreDocument document, IBufferWriter<byte> destination) { }
            }
            public static class Scte224Codec
            {
                public static Scte224Media Read(string xml, BroadcastOptions? options = null) => new();
                public static Scte224Media Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null) => new();
                public static string WriteToString(Scte224Media media) => "";
                public static byte[] WriteToUtf8Bytes(Scte224Media media) => Array.Empty<byte>();
                public static void Write(Scte224Media media, IBufferWriter<byte> destination) { }
            }
        }

        namespace CoreXml.BuildTools
        {
            public readonly struct BuildPathValidationResult
            {
                public bool IsAllowed { get; }
                public BuildPathValidationResult(bool isAllowed) { IsAllowed = isAllowed; }
            }
            public sealed class BuildPathContainmentPolicy
            {
                public BuildPathContainmentPolicy(string repositoryRoot, bool checkFilesystemSymlinks = true) { }
                public static BuildPathValidationResult ValidateLexical(string? path) => new(true);
            }
            public readonly struct MavenInterpolationOptions
            {
                public bool FailOnUnresolved { get; init; }
                public int MaxExpansions { get; init; }
            }
            public sealed class MsBuildProjectEditor
            {
                public static MsBuildProjectEditor Parse(string xml) => new();
                public static MsBuildProjectEditor Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public static MsBuildProjectEditor ParseFile(string path, BuildPathContainmentPolicy? containment = null) => new();
                public MsBuildProjectEditor SetImportProject(string existingProject, string newProject, BuildPathContainmentPolicy? containment = null, string? projectRelativeDirectory = null) => this;
                public IReadOnlyList<string> GetImports() => Array.Empty<string>();
                public IReadOnlyList<string> GetProjectReferences() => Array.Empty<string>();
                public IReadOnlyList<string> GetItems(string itemType) => Array.Empty<string>();
                public IReadOnlyList<BuildPathValidationResult> ValidateImports(BuildPathContainmentPolicy containment, string? projectRelativeDirectory = null) => Array.Empty<BuildPathValidationResult>();
                public IReadOnlyList<BuildPathValidationResult> ValidateProjectReferences(BuildPathContainmentPolicy containment, string? projectRelativeDirectory = null) => Array.Empty<BuildPathValidationResult>();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
            public sealed class SlnxDocument
            {
                public static SlnxDocument Parse(string xml) => new();
                public static SlnxDocument Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public IReadOnlyList<string> Folders { get; } = Array.Empty<string>();
                public IReadOnlyList<string> Projects { get; } = Array.Empty<string>();
                public SlnxDocument AddProject(string projectPath, string? folderName = null, string? typeId = null, BuildPathContainmentPolicy? containment = null) => this;
                public SlnxDocument ReplaceProjectPath(string oldPath, string newPath, BuildPathContainmentPolicy? containment = null) => this;
                public IReadOnlyList<BuildPathValidationResult> ValidateProjectPaths(BuildPathContainmentPolicy containment) => Array.Empty<BuildPathValidationResult>();
                public IReadOnlyList<BuildPathValidationResult> ValidateFilePaths(BuildPathContainmentPolicy containment) => Array.Empty<BuildPathValidationResult>();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
            public sealed class NuspecDocument
            {
                public static NuspecDocument Parse(string xml) => new();
                public static NuspecDocument Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public IReadOnlyList<string> Files { get; } = Array.Empty<string>();
                public NuspecDocument AddFile(string src, string target, string? exclude = null, BuildPathContainmentPolicy? containment = null, string? nuspecRelativeDirectory = null) => this;
                public IReadOnlyList<BuildPathValidationResult> ValidateFiles(BuildPathContainmentPolicy containment, string? nuspecRelativeDirectory = null) => Array.Empty<BuildPathValidationResult>();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
            public sealed class MavenPomEditor
            {
                public static MavenPomEditor Parse(string xml) => new();
                public static MavenPomEditor Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public IReadOnlyList<string> Modules { get; } = Array.Empty<string>();
                public object? Parent { get; }
                public MavenPomEditor AddModule(string modulePath, BuildPathContainmentPolicy? containment = null, string? pomRelativeDirectory = null) => this;
                public IReadOnlyList<BuildPathValidationResult> ValidatePaths(BuildPathContainmentPolicy containment, string? pomRelativeDirectory = null) => Array.Empty<BuildPathValidationResult>();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
        }

        namespace CoreXml.Localization
        {
            public sealed class ResxEntry { }
            public sealed class ResxFileRef { }
            public readonly struct ResxReaderOptions
            {
                public bool AllowFileRefs { get; init; }
                public bool AllowPrimitives { get; init; }
                public bool CheckFilesystemSymlinks { get; init; }
            }
            public static class ResxSafeReader
            {
                public static ResxFileRef ParseAndValidateFileRef(string? entryName, string rawValue, string? repositoryRoot = null, bool checkFilesystemSymlinks = true) => new();
                public static IReadOnlyList<ResxEntry> Read(string xml, ResxReaderOptions options = default) => Array.Empty<ResxEntry>();
                public static IReadOnlyList<ResxEntry> Read(ReadOnlySpan<byte> utf8Xml, ResxReaderOptions options = default) => Array.Empty<ResxEntry>();
            }
            public static class ResxSafeWriter
            {
                public static byte[] WriteToUtf8Bytes(IEnumerable<ResxEntry> entries, string? repositoryRoot = null, bool checkFilesystemSymlinks = true) => Array.Empty<byte>();
            }
            public sealed class AndroidResourceXmlEditor
            {
                public static AndroidResourceXmlEditor Parse(string xml) => new();
                public static AndroidResourceXmlEditor Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
            public sealed class Xliff12Document
            {
                public static Xliff12Document Parse(string xml) => new();
                public static Xliff12Document Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
            public sealed class Xliff2Document
            {
                public static Xliff2Document Parse(string xml) => new();
                public static Xliff2Document Parse(ReadOnlySpan<byte> utf8Xml) => new();
                public string ToXmlString() => "";
                public byte[] ToUtf8Bytes() => Array.Empty<byte>();
                public void Save(IBufferWriter<byte> destination) { }
            }
        }

        namespace CoreXml.Iso20022
        {
            public static class Iso20022CatalogSchemaCompiler
            {
                public static CoreXml.Schema.XmlCompiledSchema CompileFromCatalog(CoreXml.Catalogs.XmlCatalog catalog, string rootDirectory, string rootSchemaUri) => new();
                public static CoreXml.Schema.XmlCompiledSchema CompileFromCatalogDirectory(string rootDirectory, string rootSchemaUri, string catalogRelativePath = "catalog.xml") => new();
                public static CoreXml.Schema.XmlCompiledSchema CompileFromVirtualCatalog(CoreXml.Catalogs.XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, string rootSchemaUri) => new();
            }
        }
        """;

    [Fact]
    public async Task NoVerticalReferences_ProducesZeroDiagnostics()
    {
        const string source = """
            using System.Text;
            class C
            {
                byte[] M(string s) => Encoding.UTF8.GetBytes(s);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [],
            includeSystemTextXml: true);
    }

    [Theory]
    [InlineData("var r = CoreXml.EInvoicing.En16931Validator.Validate(bytes);", "Check 'IsValid' and 'Truncated'")]
    [InlineData("var r = CoreXml.TaxFiling.CbcV2Validator.Validate(bytes);", "Check 'IsValid' and 'Truncated'")]
    [InlineData("var r = CoreXml.Fpml.FpmlRuleValidationResult.Create();", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Xbrl.XdtValidationResult.Create();", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.CodeLists.CvaCompiler.Compile(\"\", new System.Collections.Generic.Dictionary<string, CoreXml.CodeLists.CodeListTable>()); var vr = new CoreXml.CodeLists.CvaValidator(r).Validate(bytes);", "Check 'IsValid' and 'Truncated'")]
    [InlineData("var r = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.LegalDocML.AkomaNtosoDocument.Parse(bytes);", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Publishing.DocBookAssemblyProcessor.Process(bytes);", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Publishing.PublishingProfileValidator.Validate(bytes);", "Check 'IsValid'")]
    [InlineData("var r = new CoreXml.S1000D.CsdbPackageReader().ValidateBrex();", "Check 'IsValid' and 'Truncated'")]
    [InlineData("var r = CoreXml.Geospatial.Metadata.Iso19115MetadataValidator.Validate(bytes);", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Geospatial.Metadata.Iso19115MetadataReader.Read(bytes).BoundingBox;", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Media.TimedText.EbuTtdValidator.Validate(new CoreXml.Media.TimedText.TtmlDocument());", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Media.Imf.ImfIntegrityVerifier.VerifyPackingListAsset();", "Check 'IsValid'")]
    [InlineData("var r = CoreXml.Media.Imf.ImfIntegrityVerifier.VerifyPackingList();", "Check 'AllValid'")]
    [InlineData("var r = CoreXml.BuildTools.BuildPathContainmentPolicy.ValidateLexical(\"a\");", "Check 'IsAllowed'")]
    public async Task STX8200_UncheckedLocalResult_ReportsDiagnostic(string statement, string expectedMessage)
    {
        string source = AllVerticalStubs + $$"""
            class Test
            {
                void Run(byte[] bytes)
                {
                    {{statement}}
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [new ExpectedDiagnostic("CXML8200", MessageContains: expectedMessage)],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8200_CheckedWithIsValidAndTruncated_AndPatternMatching_IsClean()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                bool Run(byte[] bytes, CoreXml.Epub.EpubPackage epub, CoreXml.ReliableMessaging.WsRmSequenceManager rm)
                {
                    var inv = CoreXml.EInvoicing.En16931Validator.Validate(bytes);
                    if (!inv.IsValid || inv.Truncated) return false;

                    var tax = CoreXml.TaxFiling.CrsV3Validator.Validate(bytes);
                    if (tax is { IsValid: true, Truncated: false }) { }

                    var brex = new CoreXml.S1000D.CsdbPackageReader().ValidateBrex();
                    if (!brex.IsValid || brex.Truncated) return false;

                    var pub = CoreXml.Epub.EpubValidator.Validate(epub);
                    if (!pub.IsValid || pub.RequiresDownstreamHtmlSanitizationAndCsp) return false;

                    var delivery = rm.RecordInboundMessage("seq-1", 1);
                    _ = delivery;

                    foreach (var f in CoreXml.Xbrl.XbrlFormulaEvaluator.Evaluate())
                    {
                        if (!f.Passed) return false;
                    }

                    foreach (var path in CoreXml.BuildTools.MsBuildProjectEditor.Parse(bytes).ValidateImports(new CoreXml.BuildTools.BuildPathContainmentPolicy(".")))
                    {
                        if (!path.IsAllowed) return false;
                    }

                    return true;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8200_TruncatedMissing_AndDiscardedReturns_AndForeachFormula_ReportsDiagnostics()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Run(byte[] bytes, System.IO.Stream s, CoreXml.ReliableMessaging.WsRmSequenceManager rm)
                {
                    var inv = CoreXml.EInvoicing.En16931Validator.Validate(bytes);
                    if (!inv.IsValid) return;

                    rm.RecordInboundMessage("seq", 1);
                    _ = CoreXml.Media.Imf.ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic(s, "abc", true);

                    foreach (var f in CoreXml.Xbrl.XbrlFormulaEvaluator.Evaluate())
                    {
                        _ = f.AssertionId;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8200", MessageContains: "Truncated"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "WsRmDeliveryResult"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "VerifyLegacySha1BitRotNonCryptographic"),
                new ExpectedDiagnostic("CXML8201", MessageContains: "SHA-1"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'Passed'"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8200_CountZeroComparison_CodeFixAndFixAll_RewritesToIsValid()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                bool Check(byte[] bytes)
                {
                    var a = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var b = CoreXml.Geospatial.Metadata.Iso19115MetadataValidator.Validate(bytes);
                    return a.Diagnostics.Count == 0 && b.Issues.Count != 0;
                }
            }
            """;

        string expected = AllVerticalStubs + """
            class Test
            {
                bool Check(byte[] bytes)
                {
                    var a = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var b = CoreXml.Geospatial.Metadata.Iso19115MetadataValidator.Validate(bytes);
                    return a.IsValid && !b.IsValid;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'IsValid' on 'NiemValidationResult'"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check '!IsValid' on 'Iso19115ValidationResult'"),
            ],
            equivalenceKey: "VerticalUsePassMember_IsValid",
            includeSystemTextXml: false);
    }

    [Theory]
    // 1. Wsdl
    [InlineData("var o = new CoreXml.Wsdl.WsdlParseOptions { AllowRpcEncoded = true };", "AllowRpcEncoded")]
    [InlineData("var o = new CoreXml.Wsdl.WsdlParseOptions { MaxDepth = 0 };", "MaxDepth")]
    [InlineData("var o = new CoreXml.Wsdl.WsdlParseOptions { Resolver = new CoreXml.Catalogs.CatalogRestrictedResolver(new CoreXml.Catalogs.XmlCatalog(), u => System.IO.File.ReadAllBytes(u)) };", "direct filesystem or network I/O")]
    // 2. ReliableMessaging
    [InlineData("var h = new CoreXml.ReliableMessaging.WsRmSequenceHeader(\"s\", 1, mustUnderstand: false);", "mustUnderstand: false")]
    [InlineData("var a = new CoreXml.ReliableMessaging.WsRmAckRequested(\"s\", MustUnderstand: false);", "MustUnderstand: false")]
    [InlineData("var l = new CoreXml.ReliableMessaging.WsRmLimits { MaxActiveSequences = int.MaxValue };", "MaxActiveSequences")]
    // 3. Xbrl
    [InlineData("var x = CoreXml.Xbrl.InlineXbrlExtractor.Extract(bytes, requireLanguageOnNonNumeric: false);", "requireLanguageOnNonNumeric: false")]
    [InlineData("var xl = new CoreXml.Xbrl.XbrlLimits { MaxCompressionRatio = double.PositiveInfinity };", "MaxCompressionRatio")]
    // 4. Fpml
    [InlineData("var fl = new CoreXml.Fpml.FpmlLimits { MaxTrades = 0 };", "MaxTrades")]
    // 5. EInvoicing
    [InlineData("var eo = new CoreXml.EInvoicing.EInvoicingValidationOptions { ValidateSchematron = false };", "ValidateSchematron")]
    // 6. TaxFiling
    [InlineData("var to = new CoreXml.TaxFiling.TaxFilingValidationOptions { MaxZipCompressionRatio = double.NaN };", "MaxZipCompressionRatio")]
    // 7. LegalDocML
    [InlineData("var lo = new CoreXml.LegalDocML.AkomaNtosoOptions { ValidateFrbrUris = false };", "ValidateFrbrUris")]
    // 8. Niem
    [InlineData("var no = new CoreXml.Niem.NiemIepdOptions { MaxEntries = int.MaxValue };", "MaxEntries")]
    // 9. CodeLists
    [InlineData("var co = new CoreXml.CodeLists.CodeListOptions { PrivacySafeDiagnostics = false };", "PrivacySafeDiagnostics")]
    // 10. Epub
    [InlineData("var ep = new CoreXml.Epub.EpubValidationOptions { SanitizeEmbeddedSvg = false };", "SanitizeEmbeddedSvg")]
    [InlineData("var ep = new CoreXml.Epub.EpubValidationOptions { ValidateContentDocuments = false };", "ValidateContentDocuments")]
    [InlineData("var ep = new CoreXml.Epub.EpubValidationOptions { SignerTrustPolicy = null };", "SignerTrustPolicy")]
    [InlineData("var ep = new CoreXml.Epub.EpubValidationOptions { SignatureProfile = new CoreXml.Cryptography.XmlSignatureProfile() };", "SignatureProfile")]
    // 11. Publishing
    [InlineData("var do1 = new CoreXml.Publishing.DitaMapOptions { AllowInternalSubset = true };", "AllowInternalSubset")]
    [InlineData("var dr = new CoreXml.Publishing.DitaMapResolver(u => null);", "raw 'Func")]
    [InlineData("var db = new CoreXml.Publishing.DocBookProcessOptions { ValidateAssemblyReferences = false };", "ValidateAssemblyReferences")]
    // 12. S1000D
    [InlineData("var s1 = new CoreXml.S1000D.CsdbPackageOptions { EnableDtdInfosetForUnparsedEntities = true };", "EnableDtdInfosetForUnparsedEntities")]
    [InlineData("var s2 = new CoreXml.S1000D.CsdbPackageOptions { PrivacySafeDiagnostics = false };", "PrivacySafeDiagnostics")]
    [InlineData("var s3 = new CoreXml.S1000D.CsdbPackageReader().ReadAssetBytes(\"graphics/ICN-001.svg\", 1024);", "ReadAndSanitizeSvgIcn")]
    [InlineData("var s4 = CoreXml.S1000D.BrexDocument.Parse(bytes, privacySafeDiagnostics: false);", "privacySafeDiagnostics: false")]
    // 13. Manufacturing
    [InlineData("var m1 = new CoreXml.Manufacturing.StepXmlReaderOptions { PrivacySafeDiagnostics = false };", "PrivacySafeDiagnostics")]
    [InlineData("var m2 = new CoreXml.Manufacturing.StepXmlReaderOptions { MaxSpillBytes = long.MaxValue };", "MaxSpillBytes")]
    [InlineData("var m3 = new CoreXml.Manufacturing.StepXmlIndex().TraverseReferences(\"id\", maxDepth: int.MaxValue);", "maxDepth")]
    // 14. Geospatial.Gpx
    [InlineData("var g1 = new CoreXml.Geospatial.Gpx.GpxOptions { RequireGpx11Namespace = false };", "RequireGpx11Namespace")]
    [InlineData("var g2 = new CoreXml.Geospatial.Gpx.GpxOptions { RequireVersion11 = false };", "RequireVersion11")]
    // 15. Geospatial.Kml
    [InlineData("var k1 = new CoreXml.Geospatial.Kml.KmlOptions { RequireKmlNamespace = false };", "RequireKmlNamespace")]
    [InlineData("var k2 = new CoreXml.Geospatial.Kml.KmzPackageOptions { AllowFallbackRootKml = true };", "AllowFallbackRootKml")]
    [InlineData("var k3 = new CoreXml.Geospatial.Kml.KmlLinkPolicy(customResolver, allowExternalNetworkLinks: true);", "AllowlistedLinkResolverPolicy")]
    // 16. Geospatial.Gml
    [InlineData("var gm1 = new CoreXml.Geospatial.Gml.GmlCoordinateOptions { AllowNonFinite = true };", "AllowNonFinite")]
    [InlineData("var gm2 = new CoreXml.Geospatial.Gml.GmlCoordinateOptions { RequireGmlNamespace = false };", "RequireGmlNamespace")]
    [InlineData("var gm3 = new CoreXml.Geospatial.Gml.GmlReferenceOptions { RejectDuplicateIds = false };", "RejectDuplicateIds")]
    // 17. Geospatial.Metadata
    [InlineData("var md1 = new CoreXml.Geospatial.Metadata.Iso19115ValidationOptions { RunInspireSchematron = false };", "RunInspireSchematron")]
    [InlineData("var md2 = new CoreXml.Geospatial.Metadata.Iso19115ValidationOptions { RequireReferenceSystem = false };", "RequireReferenceSystem")]
    // 18. Media.TimedText
    [InlineData("var tt = new CoreXml.Media.TimedText.TtmlOptions { MaxCues = 0 };", "MaxCues")]
    // 19. Media.Dash
    [InlineData("var d1 = new CoreXml.Media.Dash.DashDuration().ToTimeSpanTruncated();", "ToTimeSpanTruncated")]
    [InlineData("var d2 = new CoreXml.Media.Dash.DashXLinkPolicy(customResolver, allowExternalLinks: true);", "AllowlistedLinkResolverPolicy")]
    // 20. Media.Imf
    [InlineData("var i1 = new CoreXml.Media.Imf.ImfOptions { AllowLegacySha1BitRotCheck = true };", "AllowLegacySha1BitRotCheck")]
    [InlineData("var i2 = new CoreXml.Media.Imf.SmpteSt4302TrustPolicy(certs, enforceValidityWindow: false);", "enforceValidityWindow: false")]
    [InlineData("var i3 = CoreXml.Media.Imf.SmpteSt4302TrustPolicy.CreateStrictClassical(certs, requireDigitalSignatureKeyUsage: false);", "requireDigitalSignatureKeyUsage: false")]
    // 21. Media.Broadcast
    [InlineData("var b1 = new CoreXml.Media.Broadcast.BroadcastOptions { MaxItems = -1 };", "MaxItems")]
    // 22. BuildTools
    [InlineData("var bt1 = new CoreXml.BuildTools.MavenInterpolationOptions { FailOnUnresolved = false };", "FailOnUnresolved")]
    [InlineData("var bt2 = new CoreXml.BuildTools.BuildPathContainmentPolicy(\".\", checkFilesystemSymlinks: false);", "checkFilesystemSymlinks: false")]
    // 23. Localization
    [InlineData("var lc1 = new CoreXml.Localization.ResxReaderOptions { AllowFileRefs = true };", "AllowFileRefs")]
    [InlineData("var lc2 = new CoreXml.Localization.ResxReaderOptions { AllowPrimitives = true };", "AllowPrimitives")]
    [InlineData("var lc3 = new CoreXml.Localization.ResxReaderOptions { CheckFilesystemSymlinks = false };", "CheckFilesystemSymlinks")]
    [InlineData("var lc4 = CoreXml.Localization.ResxSafeReader.ParseAndValidateFileRef(\"a\", \"b\", checkFilesystemSymlinks: false);", "checkFilesystemSymlinks: false")]
    public async Task STX8201_All23Verticals_SecurityOptIns_ReportDiagnostic(string statement, string expectedMessage)
    {
        string source = AllVerticalStubs + $$"""
            class Test
            {
                void Run(byte[] bytes, CoreXml.Linking.IXmlLinkResolver customResolver, object[] certs)
                {
                    {{statement}}
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [new ExpectedDiagnostic("CXML8201", MessageContains: expectedMessage)],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8201_PerRequestWsRm_EpubCsp_AndCompliantResolvers()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Bad(CoreXml.Epub.EpubPackage epub)
                {
                    var rm = new CoreXml.ReliableMessaging.WsRmSequenceManager();
                    var d = rm.RecordInboundMessage("seq-1", 1);
                    _ = d;

                    var res = CoreXml.Epub.EpubValidator.Validate(epub);
                    if (!res.IsValid) return;
                }

                void Good(System.Collections.Generic.Dictionary<string, System.ReadOnlyMemory<byte>> map, CoreXml.Linking.AllowlistedLinkResolverPolicy allowlisted)
                {
                    var wsdl = new CoreXml.Wsdl.WsdlParseOptions
                    {
                        Resolver = new CoreXml.Catalogs.CatalogRestrictedResolver(
                            new CoreXml.Catalogs.XmlCatalog(),
                            u => map.TryGetValue(u, out var data) ? data : null)
                    };
                    var dita = new CoreXml.Publishing.DitaMapResolver(wsdl.Resolver!);
                    var kml = new CoreXml.Geospatial.Kml.KmlLinkPolicy(allowlisted, allowExternalNetworkLinks: true);
                    var png = new CoreXml.S1000D.CsdbPackageReader().ReadAssetBytes("graphics/photo.png", 1024);
                    _ = (dita, kml, png);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8201", MessageContains: "Per-request 'new WsRmSequenceManager"),
                new ExpectedDiagnostic("CXML8201", MessageContains: "RequiresDownstreamHtmlSanitizationAndCsp"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8202_BuildToolsContainment_ReportsAndAllowsValidated()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Bad(byte[] bytes)
                {
                    var msbuild = CoreXml.BuildTools.MsBuildProjectEditor.Parse(bytes);
                    msbuild.SetImportProject("a.props", "b.props");
                    _ = msbuild.GetImports();

                    var nuspec = CoreXml.BuildTools.NuspecDocument.Parse(bytes);
                    nuspec.AddFile("a.dll", "lib/a.dll");
                    _ = nuspec.Files;

                    var pom = CoreXml.BuildTools.MavenPomEditor.Parse(bytes);
                    pom.AddModule("sub");
                    _ = pom.Modules;

                    var slnx = CoreXml.BuildTools.SlnxDocument.Parse(bytes);
                    _ = slnx.Projects;
                }

                void Good(byte[] bytes, CoreXml.BuildTools.BuildPathContainmentPolicy policy)
                {
                    var msbuild = CoreXml.BuildTools.MsBuildProjectEditor.Parse(bytes);
                    foreach (var v in msbuild.ValidateImports(policy)) { if (!v.IsAllowed) return; }
                    msbuild.SetImportProject("a.props", "b.props", policy);
                    _ = msbuild.GetImports();

                    var nuspec = CoreXml.BuildTools.NuspecDocument.Parse(bytes);
                    foreach (var v in nuspec.ValidateFiles(policy)) { if (!v.IsAllowed) return; }
                    nuspec.AddFile("a.dll", "lib/a.dll", containment: policy);
                    _ = nuspec.Files;

                    var pom = CoreXml.BuildTools.MavenPomEditor.Parse(bytes);
                    foreach (var v in pom.ValidatePaths(policy)) { if (!v.IsAllowed) return; }
                    pom.AddModule("sub", policy);
                    _ = pom.Modules;

                    var slnx = CoreXml.BuildTools.SlnxDocument.Parse(bytes);
                    foreach (var v in slnx.ValidateProjectPaths(policy)) { if (!v.IsAllowed) return; }
                    _ = slnx.Projects;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8202", MessageContains: "SetImportProject"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "ValidateImports"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "AddFile"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "ValidateFiles"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "AddModule"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "ValidatePaths"),
                new ExpectedDiagnostic("CXML8202", MessageContains: "ValidateProjectPaths"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8203_LoopCompilation_AndHoistCodeFix()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Run(byte[][] payloads, CoreXml.Catalogs.XmlCatalog cat, System.Collections.Generic.Dictionary<string, CoreXml.CodeLists.CodeListTable> lists)
                {
                    var wsdlOpts = new CoreXml.Wsdl.WsdlParseOptions { CompileSchemas = true };
                    var isoOpts = new CoreXml.Geospatial.Metadata.Iso19115ValidationOptions();
                    foreach (byte[] p in payloads)
                    {
                        var fpml = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                        var cva = CoreXml.CodeLists.CvaCompiler.Compile(p, lists);
                        var gc = CoreXml.CodeLists.GenericodeReader.Read(p);
                        var iepd = CoreXml.Niem.NiemIepdReader.ReadFromDirectory(".");
                        var niemSchema = iepd.CompileSchema("s.xsd");
                        var dts = CoreXml.Xbrl.XbrlDtsLoader.LoadFromCatalog(cat, _ => null, new[] { "a.xsd" });
                        var isoSchema = CoreXml.Iso20022.Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(".", "a.xsd");
                        var wsdl = CoreXml.Wsdl.Wsdl11Document.Parse(p, wsdlOpts);
                        isoOpts.RootSchemaXml = "<schema/>";
                        _ = (fpml, cva, gc, niemSchema, dts, isoSchema, wsdl);
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8203", MessageContains: "CreateCore514Pack"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "CvaCompiler.Compile"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "GenericodeReader.Read"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "ReadFromDirectory"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "CompileSchema"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "LoadFromCatalog"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "CompileFromCatalogDirectory"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "Wsdl11Document.Parse"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "RootSchemaXml"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8203_HoistFpmlRulePack_CodeFix()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Run(byte[][] payloads)
                {
                    foreach (byte[] p in payloads)
                    {
                        var pack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                        var res = pack.Validate(p);
                        if (!res.IsValid) return;
                    }
                }
            }
            """;

        string expected = AllVerticalStubs + """
            class Test
            {
                private static readonly CoreXml.Fpml.FpmlRulePack s_rulePack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                void Run(byte[][] payloads)
                {
                    foreach (byte[] p in payloads)
                    {
                        var pack = s_rulePack;
                        var res = pack.Validate(p);
                        if (!res.IsValid) return;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML8203", MessageContains: "CreateCore514Pack")],
            equivalenceKey: "VerticalHoistCompiledAsset",
            includeSystemTextXml: false);
    }

    [Theory]
    [InlineData("CoreXml.Wsdl.Wsdl11Document.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Wsdl.Wsdl11Document.Parse(bytes)")]
    [InlineData("CoreXml.ReliableMessaging.WsRmHeaderCodec.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.ReliableMessaging.WsRmHeaderCodec.Parse(bytes)")]
    [InlineData("CoreXml.Xbrl.XbrlInstanceReader.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Xbrl.XbrlInstanceReader.Parse(bytes)")]
    [InlineData("CoreXml.Fpml.FpmlEnvelopeReader.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Fpml.FpmlEnvelopeReader.Parse(bytes)")]
    [InlineData("CoreXml.TaxFiling.Fatca201Validator.Validate(System.Text.Encoding.UTF8.GetString(bytes)).IsValid", "CoreXml.TaxFiling.Fatca201Validator.Validate(bytes).IsValid")]
    [InlineData("CoreXml.CodeLists.GenericodeReader.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.CodeLists.GenericodeReader.Read(bytes)")]
    [InlineData("CoreXml.Publishing.DitavalFilter.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Publishing.DitavalFilter.Parse(bytes)")]
    [InlineData("CoreXml.Geospatial.Gpx.GpxReader.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Geospatial.Gpx.GpxReader.Read(bytes)")]
    [InlineData("CoreXml.Geospatial.Kml.KmlReader.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Geospatial.Kml.KmlReader.Read(bytes)")]
    [InlineData("CoreXml.Geospatial.Metadata.Iso19115MetadataReader.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Geospatial.Metadata.Iso19115MetadataReader.Read(bytes)")]
    [InlineData("CoreXml.Media.TimedText.TtmlDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Media.TimedText.TtmlDocument.Parse(bytes)")]
    [InlineData("CoreXml.Media.Dash.DashMpdReader.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Media.Dash.DashMpdReader.Read(bytes)")]
    [InlineData("CoreXml.Media.Broadcast.BxfCodec.Read(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Media.Broadcast.BxfCodec.Read(bytes)")]
    [InlineData("CoreXml.BuildTools.SlnxDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.BuildTools.SlnxDocument.Parse(bytes)")]
    [InlineData("CoreXml.Localization.Xliff2Document.Parse(System.Text.Encoding.UTF8.GetString(bytes))", "CoreXml.Localization.Xliff2Document.Parse(bytes)")]
    public async Task STX8203_UnwrapUtf8GetString_CodeFix(string expr, string fixedExpr)
    {
        string source = AllVerticalStubs + $$"""
            class Test
            {
                object Run(byte[] bytes) => {{expr}};
            }
            """;

        string expected = AllVerticalStubs + $$"""
            class Test
            {
                object Run(byte[] bytes) => {{fixedExpr}};
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML8203", MessageContains: "Encoding.UTF8.GetString")],
            equivalenceKey: "VerticalPassUtf8BytesDirectly",
            includeSystemTextXml: false);
    }

    [Theory]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(CoreXml.Media.Broadcast.BxfCodec.WriteToString(bxf))", "CoreXml.Media.Broadcast.BxfCodec.WriteToUtf8Bytes(bxf)", "WriteToUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(CoreXml.Media.Broadcast.EbuCoreCodec.WriteToString(ebu))", "CoreXml.Media.Broadcast.EbuCoreCodec.WriteToUtf8Bytes(ebu)", "WriteToUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(CoreXml.Media.Broadcast.Scte224Codec.WriteToString(scte))", "CoreXml.Media.Broadcast.Scte224Codec.WriteToUtf8Bytes(scte)", "WriteToUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(CoreXml.Media.Dash.DashMpdWriter.WriteToString(mpd))", "CoreXml.Media.Dash.DashMpdWriter.WriteToUtf8Bytes(mpd)", "WriteToUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(CoreXml.Xbrl.OimConverter.ToJsonString(xbrl))", "CoreXml.Xbrl.OimConverter.ToJsonUtf8Bytes(xbrl)", "ToJsonUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(msbuild.ToXmlString())", "msbuild.ToUtf8Bytes()", "ToUtf8Bytes")]
    [InlineData("System.Text.Encoding.UTF8.GetBytes(xliff.ToXmlString())", "xliff.ToUtf8Bytes()", "ToUtf8Bytes")]
    public async Task STX8203_WriteToStringGetBytes_CodeFix(string expr, string fixedExpr, string expectedMessage)
    {
        string source = AllVerticalStubs + $$"""
            class Test
            {
                byte[] Run(
                    CoreXml.Media.Broadcast.BxfMessage bxf,
                    CoreXml.Media.Broadcast.EbuCoreDocument ebu,
                    CoreXml.Media.Broadcast.Scte224Media scte,
                    CoreXml.Media.Dash.DashMpd mpd,
                    CoreXml.Xbrl.XbrlInstance xbrl,
                    CoreXml.BuildTools.MsBuildProjectEditor msbuild,
                    CoreXml.Localization.Xliff12Document xliff) => {{expr}};
            }
            """;

        string expected = AllVerticalStubs + $$"""
            class Test
            {
                byte[] Run(
                    CoreXml.Media.Broadcast.BxfMessage bxf,
                    CoreXml.Media.Broadcast.EbuCoreDocument ebu,
                    CoreXml.Media.Broadcast.Scte224Media scte,
                    CoreXml.Media.Dash.DashMpd mpd,
                    CoreXml.Xbrl.XbrlInstance xbrl,
                    CoreXml.BuildTools.MsBuildProjectEditor msbuild,
                    CoreXml.Localization.Xliff12Document xliff) => {{fixedExpr}};
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML8203", MessageContains: expectedMessage)],
            equivalenceKey: "VerticalUseWriteToUtf8Bytes",
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8200_CountZeroComparison_MemberAccessZeroAndParens_CodeFix()
    {
        string source = AllVerticalStubs + """
            static class Holder
            {
                public static class Zero
                {
                    public const int Count = 0;
                }
            }

            class Test
            {
                bool Check(byte[] bytes)
                {
                    var a = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var b = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var c = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    return Holder.Zero.Count == a.Diagnostics.Count
                        && Holder.Zero.Count < b.Diagnostics.Count
                        && (c.Diagnostics).Count == 0;
                }
            }
            """;

        string expected = AllVerticalStubs + """
            static class Holder
            {
                public static class Zero
                {
                    public const int Count = 0;
                }
            }

            class Test
            {
                bool Check(byte[] bytes)
                {
                    var a = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var b = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    var c = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    return a.IsValid
                        && !b.IsValid
                        && c.IsValid;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'IsValid' on 'NiemValidationResult'"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check '!IsValid' on 'NiemValidationResult'"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'IsValid' on 'NiemValidationResult'"),
            ],
            equivalenceKey: "VerticalUsePassMember_IsValid",
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8203_HoistTwoFpmlRulePacks_FixAll_NoFieldNameCollision()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Run(byte[][] payloads)
                {
                    foreach (byte[] p in payloads)
                    {
                        var pack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                        var res = pack.Validate(p);
                        if (!res.IsValid) return;
                    }

                    foreach (byte[] p in payloads)
                    {
                        var pack2 = CoreXml.Fpml.FpmlRulePack.CreateCore513Pack();
                        var res2 = pack2.Validate(p);
                        if (!res2.IsValid) return;
                    }
                }
            }
            """;

        string expected = AllVerticalStubs + """
            class Test
            {
                private static readonly CoreXml.Fpml.FpmlRulePack s_rulePack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                private static readonly CoreXml.Fpml.FpmlRulePack s_rulePack2 = CoreXml.Fpml.FpmlRulePack.CreateCore513Pack();
                void Run(byte[][] payloads)
                {
                    foreach (byte[] p in payloads)
                    {
                        var pack = s_rulePack;
                        var res = pack.Validate(p);
                        if (!res.IsValid) return;
                    }

                    foreach (byte[] p in payloads)
                    {
                        var pack2 = s_rulePack2;
                        var res2 = pack2.Validate(p);
                        if (!res2.IsValid) return;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML8203", MessageContains: "CreateCore514Pack"),
                new ExpectedDiagnostic("CXML8203", MessageContains: "CreateCore513Pack"),
            ],
            equivalenceKey: "VerticalHoistCompiledAsset",
            includeSystemTextXml: false);
    }

    [Theory]
    [InlineData("""
        class Test
        {
            void Run(byte[][] payloads)
            {
                foreach (byte[] _ in payloads)
                {
                    var pkg = CoreXml.Niem.NiemIepdReader.ReadFromDirectory(".");
                    System.GC.KeepAlive(pkg);
                }
            }
        }
        """, "ReadFromDirectory")]
    [InlineData("""
        class Test
        {
            void Run(byte[][] payloads)
            {
                foreach (byte[] _ in payloads)
                {
                    var s = CoreXml.Iso20022.Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(".", "a.xsd");
                    System.GC.KeepAlive(s);
                }
            }
        }
        """, "CompileFromCatalogDirectory")]
    [InlineData("""
        class Test
        {
            void Run(byte[][] payloads)
            {
                const string localNs = "http://www.fpml.org/FpML-5/confirmation";
                foreach (byte[] p in payloads)
                {
                    var pack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack(localNs);
                    var r = pack.Validate(p);
                    if (!r.IsValid) return;
                }
            }
        }
        """, "CreateCore514Pack")]
    [InlineData("""
        class Test
        {
            void Run(byte[][] payloads)
            {
                foreach (byte[] _ in payloads)
                {
                    var cva = CoreXml.CodeLists.CvaCompiler.Compile("<cva/>", null!);
                    System.GC.KeepAlive(cva);
                }
            }
        }
        """, "CvaCompiler.Compile")]
    [InlineData("""
        interface ITest
        {
            void Run(byte[][] payloads)
            {
                foreach (byte[] p in payloads)
                {
                    var pack = CoreXml.Fpml.FpmlRulePack.CreateCore514Pack();
                    var r = pack.Validate(p);
                    if (!r.IsValid) return;
                }
            }
        }
        """, "CreateCore514Pack")]
    public async Task STX8203_UnsafeHoistCandidates_OfferNoCodeAction(string body, string expectedMessage)
    {
        string source = AllVerticalStubs + "\n" + body;
        await VerifyNoCodeActionsAsync(
            source,
            [new ExpectedDiagnostic("CXML8203", MessageContains: expectedMessage)]);
    }

    [Fact]
    public async Task STX8200_STX8201_DiscardedAsyncEpubValidate_ReportsBothDiagnostics()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                async System.Threading.Tasks.Task Run(CoreXml.Epub.EpubPackage pkg)
                {
                    await CoreXml.Epub.EpubValidator.ValidateAsync(pkg);
                    await CoreXml.Epub.EpubValidator.ValidateAsync(pkg).ConfigureAwait(false);
                    _ = await CoreXml.Epub.EpubValidator.ValidateAsync(pkg).ConfigureAwait(false);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8200", MessageContains: "EpubValidationResult"),
                new ExpectedDiagnostic("CXML8201", MessageContains: "RequiresDownstreamHtmlSanitizationAndCsp"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "EpubValidationResult"),
                new ExpectedDiagnostic("CXML8201", MessageContains: "RequiresDownstreamHtmlSanitizationAndCsp"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "EpubValidationResult"),
                new ExpectedDiagnostic("CXML8201", MessageContains: "RequiresDownstreamHtmlSanitizationAndCsp"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8200_NonZeroCountComparison_IsNotSuppressed()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                void Run(byte[] bytes)
                {
                    var a = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    if (a.Diagnostics.Count == 1) { }

                    var b = CoreXml.Niem.NiemConformanceTargetValidator.ValidateSchema(bytes);
                    if (b.Diagnostics.Count > 5) { }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<IndustryVerticalsAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'IsValid' on 'NiemValidationResult'"),
                new ExpectedDiagnostic("CXML8200", MessageContains: "Check 'IsValid' on 'NiemValidationResult'"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8203_NamedArgUnwrap_RenamesParamToUtf8Xml()
    {
        string source = AllVerticalStubs + """
            class Test
            {
                bool Run(byte[] bytes) =>
                    CoreXml.EInvoicing.En16931Validator.Validate(xml: System.Text.Encoding.UTF8.GetString(bytes)).IsValid;
            }
            """;

        string expected = AllVerticalStubs + """
            class Test
            {
                bool Run(byte[] bytes) =>
                    CoreXml.EInvoicing.En16931Validator.Validate(utf8Xml: bytes).IsValid;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<IndustryVerticalsAnalyzer, IndustryVerticalsCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML8203", MessageContains: "Encoding.UTF8.GetString")],
            equivalenceKey: "VerticalPassUtf8BytesDirectly",
            includeSystemTextXml: false);
    }

    [Theory]
    [InlineData("CoreXml.EInvoicing.En16931Validator.Validate(System.Text.Encoding.UTF8.GetString(nullableBytes)).IsValid")]
    [InlineData("CoreXml.EInvoicing.En16931Validator.Validate(System.Text.Encoding.UTF8.GetString(nullableBytes!)).IsValid")]
    public async Task STX8203_NullableByteArray_AndNullForgiving_OfferNoCodeAction(string expr)
    {
        string source = AllVerticalStubs + $$"""
            class Test
            {
                bool Run(byte[]? nullableBytes) => {{expr}};
            }
            """;

        await VerifyNoCodeActionsAsync(
            source,
            [new ExpectedDiagnostic("CXML8203", MessageContains: "Encoding.UTF8.GetString")]);
    }

    private static async Task VerifyNoCodeActionsAsync(string source, ExpectedDiagnostic[] expectedDiagnostics)
    {
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "VerticalsNoFixProject",
            "VerticalsNoFixAssembly",
            LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable),
            parseOptions: Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithLanguageVersion(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview),
            metadataReferences: AnalyzerTestHarness.GetReferences(includeSystemTextXml: false));
        Document document = workspace.AddProject(projectInfo).AddDocument("Test0.cs", source);
        Compilation compilation = (await document.Project.GetCompilationAsync().ConfigureAwait(false))!;
        Assert.DoesNotContain(compilation.GetDiagnostics(), static d => d.Severity == DiagnosticSeverity.Error);

        var analyzer = new IndustryVerticalsAnalyzer();
        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);
        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        Assert.Equal(expectedDiagnostics.Length, diagnostics.Length);
        for (int i = 0; i < expectedDiagnostics.Length; i++)
        {
            Assert.Equal(expectedDiagnostics[i].Id, diagnostics[i].Id);
            if (expectedDiagnostics[i].MessageContains is { } fragment)
            {
                Assert.Contains(fragment, diagnostics[i].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
        }

        var provider = new IndustryVerticalsCodeFixProvider();
        var actions = new List<CodeAction>();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            var context = new CodeFixContext(
                document,
                diagnostic,
                (action, _) => actions.Add(action),
                CancellationToken.None);
            await provider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
        }

        Assert.Empty(actions);
    }
}
