using CoreXml.Dom;
using CoreXml.Schema;
using CoreXml.Schematron;
using CoreXml.XPath;
using CoreXml.XPath2;
using System.Text;

namespace CoreXml.Geospatial.Metadata;

/// <summary>
/// Validates ISO 19115-3 (2023 and legacy, both <c>mdb/1.0</c> and <c>mdb/2.0</c>) and ISO 19139 (<c>gmd</c>)
/// metadata documents using structural checks, optional offline OASIS catalog XSD 1.0 schemas, and in-process
/// INSPIRE-aligned Schematron <c>xpath2</c> rules via <see cref="SchematronXPath2Extensions.UseXPath2"/>.
/// </summary>
public static class Iso19115MetadataValidator
{
    private const string InspireIso19139GmdSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="gmd" uri="http://www.isotc211.org/2005/gmd"/>
          <ns prefix="gco" uri="http://www.isotc211.org/2005/gco"/>
          <pattern id="inspire-core-gmd">
            <rule context="gmd:MD_Metadata">
              <assert id="ins-id" test="exists(gmd:fileIdentifier/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty fileIdentifier.</assert>
              <assert id="ins-date" test="exists(gmd:dateStamp/gco:Date[matches(normalize-space(.), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and normalize-space(.) castable as xs:date]) or exists(gmd:dateStamp/gco:DateTime[matches(normalize-space(.), '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})?$') and normalize-space(.) castable as xs:dateTime])">INSPIRE requires an ISO-8601 dateStamp.</assert>
              <assert id="ins-contact" test="exists(gmd:contact)">INSPIRE requires at least one metadata contact.</assert>
            </rule>
            <rule context="gmd:MD_DataIdentification">
              <assert id="ins-title" test="exists(gmd:citation/gmd:CI_Citation/gmd:title/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty resource title.</assert>
              <assert id="ins-abstract" test="exists(gmd:abstract/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty resource abstract.</assert>
            </rule>
            <rule context="gmd:EX_GeographicBoundingBox">
              <assert id="ins-bbox-lon" test="(gmd:westBoundLongitude/gco:Decimal castable as xs:decimal) and (gmd:eastBoundLongitude/gco:Decimal castable as xs:decimal) and xs:decimal(gmd:westBoundLongitude/gco:Decimal) ge -180 and xs:decimal(gmd:westBoundLongitude/gco:Decimal) le 180 and xs:decimal(gmd:eastBoundLongitude/gco:Decimal) ge -180 and xs:decimal(gmd:eastBoundLongitude/gco:Decimal) le 180">Bounding box longitudes must be valid decimals within [-180, 180].</assert>
              <assert id="ins-bbox-lat" test="(gmd:southBoundLatitude/gco:Decimal castable as xs:decimal) and (gmd:northBoundLatitude/gco:Decimal castable as xs:decimal) and xs:decimal(gmd:southBoundLatitude/gco:Decimal) ge -90 and xs:decimal(gmd:northBoundLatitude/gco:Decimal) le 90 and xs:decimal(gmd:southBoundLatitude/gco:Decimal) le xs:decimal(gmd:northBoundLatitude/gco:Decimal)">Bounding box latitudes must be valid decimals satisfying -90 &lt;= south &lt;= north &lt;= 90.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly Lazy<SchematronSchema> s_inspire2023Mdb10 = new(
        static () => CompileIso19115_3(
            "inspire-core-2023-mdb10",
            Iso19115Namespaces.Mdb2023,
            Iso19115Namespaces.Mri2023,
            Iso19115Namespaces.Cit2023,
            Iso19115Namespaces.Mcc2023,
            Iso19115Namespaces.Gco2023,
            Iso19115Namespaces.Gex2023));

    private static readonly Lazy<SchematronSchema> s_inspire2023Mdb20 = new(
        static () => CompileIso19115_3(
            "inspire-core-2023-mdb20",
            "https://schemas.isotc211.org/19115/-3/mdb/2.0",
            Iso19115Namespaces.Mri2023,
            Iso19115Namespaces.Cit2023,
            Iso19115Namespaces.Mcc2023,
            Iso19115Namespaces.Gco2023,
            Iso19115Namespaces.Gex2023));

    private static readonly Lazy<SchematronSchema> s_inspireLegacyMdb10 = new(
        static () => CompileIso19115_3(
            "inspire-core-legacy-mdb10",
            Iso19115Namespaces.MdbLegacy10,
            Iso19115Namespaces.MriLegacy,
            Iso19115Namespaces.CitLegacy,
            Iso19115Namespaces.MccLegacy,
            Iso19115Namespaces.GcoLegacy,
            Iso19115Namespaces.GexLegacy));

    private static readonly Lazy<SchematronSchema> s_inspireLegacyMdb20 = new(
        static () => CompileIso19115_3(
            "inspire-core-legacy-mdb20",
            Iso19115Namespaces.MdbLegacy20,
            Iso19115Namespaces.MriLegacy,
            Iso19115Namespaces.CitLegacy,
            Iso19115Namespaces.MccLegacy,
            Iso19115Namespaces.GcoLegacy,
            Iso19115Namespaces.GexLegacy));

    private static readonly Lazy<SchematronSchema> s_inspireGmd = new(
        static () => SchematronSchema.Compile(InspireIso19139GmdSchematron, new SchematronCompilationOptions().UseXPath2()));

    /// <summary>Validates an ISO 19115-3 / ISO 19139 UTF-8 metadata document.</summary>
    public static Iso19115ValidationResult Validate(ReadOnlySpan<byte> utf8Xml, Iso19115ValidationOptions? options = null)
    {
        Iso19115ValidationOptions effective = options ?? Iso19115ValidationOptions.Default;
        XmlDocument doc;
        try
        {
            doc = XmlDocument.Parse(utf8Xml);
        }
        catch (XmlProcessingException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
        catch (FormatException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }

        using (doc)
        {
            return ValidateCore(doc, utf8Xml, effective);
        }
    }

    /// <summary>Validates an ISO 19115-3 / ISO 19139 XML string.</summary>
    public static Iso19115ValidationResult Validate(string xml, Iso19115ValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "ISO 19115/19139 XML text contains invalid UTF-16 characters.");
        }

        return Validate(utf8, options);
    }

    /// <summary>Validates an already-parsed <see cref="XmlDocument"/>.</summary>
    public static Iso19115ValidationResult Validate(XmlDocument document, Iso19115ValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        Iso19115ValidationOptions effective = options ?? Iso19115ValidationOptions.Default;
        return ValidateCore(document, document.RootElement.RawUtf8Span, effective);
    }

    private static SchematronSchema CompileIso19115_3(
        string patternId,
        string mdbUri,
        string mriUri,
        string citUri,
        string mccUri,
        string gcoUri,
        string gexUri)
    {
        string xml = $$"""
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <ns prefix="mdb" uri="{{mdbUri}}"/>
              <ns prefix="mri" uri="{{mriUri}}"/>
              <ns prefix="cit" uri="{{citUri}}"/>
              <ns prefix="mcc" uri="{{mccUri}}"/>
              <ns prefix="gco" uri="{{gcoUri}}"/>
              <ns prefix="gex" uri="{{gexUri}}"/>
              <pattern id="{{patternId}}">
                <rule context="mdb:MD_Metadata">
                  <assert id="ins-id" test="exists(mdb:metadataIdentifier/mcc:MD_Identifier/mcc:code/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty metadataIdentifier code.</assert>
                  <assert id="ins-date" test="exists(mdb:dateInfo/cit:CI_Date/cit:date/gco:DateTime[matches(normalize-space(.), '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})?$') and normalize-space(.) castable as xs:dateTime]) or exists(mdb:dateInfo/cit:CI_Date/cit:date/gco:Date[matches(normalize-space(.), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and normalize-space(.) castable as xs:date])">INSPIRE requires an ISO-8601 metadata date.</assert>
                  <assert id="ins-contact" test="exists(mdb:contact)">INSPIRE requires at least one metadata contact.</assert>
                </rule>
                <rule context="mri:MD_DataIdentification">
                  <assert id="ins-title" test="exists(mri:citation/cit:CI_Citation/cit:title/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty resource title.</assert>
                  <assert id="ins-abstract" test="exists(mri:abstract/gco:CharacterString[string-length(normalize-space(.)) gt 0])">INSPIRE requires a non-empty resource abstract.</assert>
                </rule>
                <rule context="gex:EX_GeographicBoundingBox">
                  <assert id="ins-bbox-lon" test="(gex:westBoundLongitude/gco:Decimal castable as xs:decimal) and (gex:eastBoundLongitude/gco:Decimal castable as xs:decimal) and xs:decimal(gex:westBoundLongitude/gco:Decimal) ge -180 and xs:decimal(gex:westBoundLongitude/gco:Decimal) le 180 and xs:decimal(gex:eastBoundLongitude/gco:Decimal) ge -180 and xs:decimal(gex:eastBoundLongitude/gco:Decimal) le 180">Bounding box longitudes must be valid decimals within [-180, 180].</assert>
                  <assert id="ins-bbox-lat" test="(gex:southBoundLatitude/gco:Decimal castable as xs:decimal) and (gex:northBoundLatitude/gco:Decimal castable as xs:decimal) and xs:decimal(gex:southBoundLatitude/gco:Decimal) ge -90 and xs:decimal(gex:northBoundLatitude/gco:Decimal) le 90 and xs:decimal(gex:southBoundLatitude/gco:Decimal) le xs:decimal(gex:northBoundLatitude/gco:Decimal)">Bounding box latitudes must be valid decimals satisfying -90 &lt;= south &lt;= north &lt;= 90.</assert>
                </rule>
              </pattern>
            </schema>
            """;
        return SchematronSchema.Compile(xml, new SchematronCompilationOptions().UseXPath2());
    }

    private static Iso19115ValidationResult ValidateCore(XmlDocument document, ReadOnlySpan<byte> utf8Xml, Iso19115ValidationOptions options)
    {
        Iso19115MetadataRecord record = Iso19115MetadataReader.Read(document);
        var issues = new List<Iso19115ValidationIssue>();

        if (string.IsNullOrWhiteSpace(record.FileIdentifier))
            issues.Add(new Iso19115ValidationIssue("ISO19115_MISSING_IDENTIFIER", "Metadata identifier is required."));
        if (string.IsNullOrWhiteSpace(record.Title))
            issues.Add(new Iso19115ValidationIssue("ISO19115_MISSING_TITLE", "Resource title is required."));
        if (string.IsNullOrWhiteSpace(record.Abstract))
            issues.Add(new Iso19115ValidationIssue("ISO19115_MISSING_ABSTRACT", "Resource abstract is required."));
        if (string.IsNullOrWhiteSpace(record.ContactName))
            issues.Add(new Iso19115ValidationIssue("ISO19115_MISSING_CONTACT", "Metadata contact is required."));
        if (!string.IsNullOrWhiteSpace(record.DateStamp) && !IsValidIsoDateOrDateTime(record.DateStamp.AsSpan().Trim()))
            issues.Add(new Iso19115ValidationIssue("ISO19115_INVALID_DATE", "Metadata dateStamp is not a valid ISO-8601 date or dateTime."));
        if (record.BoundingBox is Iso19115GeographicBoundingBox bbox && !bbox.IsValid)
            issues.Add(new Iso19115ValidationIssue("ISO19115_INVALID_BBOX", $"Geographic bounding box {bbox} is out of valid WGS 84 bounds."));
        if (options.RequireReferenceSystem && string.IsNullOrWhiteSpace(record.ReferenceSystemCode))
            issues.Add(new Iso19115ValidationIssue("ISO19115_MISSING_CRS", "Reference system code is required."));

        XmlSchemaValidationResult? schemaResult = null;
        if (options.CompiledSchema is not null)
        {
            try
            {
                schemaResult = options.CompiledSchema.Validate(utf8Xml);
            }
            catch (Exception ex) when (ex is XmlSchemaException or XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new Iso19115Exception(Iso19115FailureKind.SchemaError, "ISO 19115 XML Schema validation failed.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.RootSchemaXml))
        {
            try
            {
                var set = new XmlSchemaSet();
                set.Add(options.RootSchemaTargetNamespace, options.RootSchemaXml);
                var compileOpts = new XmlSchemaCompilationOptions { Resolver = options.CatalogSchemaResolver };
                XmlCompiledSchema compiled = set.Compile(compileOpts);
                schemaResult = compiled.Validate(utf8Xml);
            }
            catch (Exception ex) when (ex is XmlSchemaException or XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new Iso19115Exception(Iso19115FailureKind.SchemaError, "ISO 19115 XML Schema compilation or validation failed.");
            }
        }

        SchematronReport? schReport = null;
        if (options.CustomSchematron is not null)
        {
            try
            {
                schReport = options.CustomSchematron.Validate(document);
            }
            catch (Exception ex) when (ex is SchematronException or XmlXPathException or XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new Iso19115Exception(Iso19115FailureKind.SchematronError, "ISO 19115 Schematron validation failed.");
            }
        }
        else if (options.RunInspireSchematron)
        {
            string rootNs = document.RootElement.NamespaceUri;
            bool isMdb20 = rootNs.EndsWith("/mdb/2.0", StringComparison.Ordinal);
            try
            {
                SchematronSchema builtIn = record.Profile switch
                {
                    Iso19115Profile.Iso19115Part3Edition2023 => isMdb20 ? s_inspire2023Mdb20.Value : s_inspire2023Mdb10.Value,
                    Iso19115Profile.Iso19115Part3Legacy => isMdb20 ? s_inspireLegacyMdb20.Value : s_inspireLegacyMdb10.Value,
                    Iso19115Profile.Iso19139Gmd => s_inspireGmd.Value,
                    _ => throw new Iso19115Exception(Iso19115FailureKind.UnsupportedProfile, "Unsupported metadata profile."),
                };
                schReport = builtIn.Validate(document);
            }
            catch (Iso19115Exception)
            {
                throw;
            }
            catch (Exception ex) when (ex is SchematronException or XmlXPathException or XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new Iso19115Exception(Iso19115FailureKind.SchematronError, "ISO 19115 INSPIRE Schematron validation failed.");
            }
        }

        return new Iso19115ValidationResult(record, issues, schemaResult, schReport);
    }

    private static bool IsValidIsoDateOrDateTime(ReadOnlySpan<char> value)
    {
        if (value.Length == 10)
            return XmlScalar.TryParseDateOnly(value, out _);

        return value.Length >= 19 &&
               value[4] == '-' && value[7] == '-' && value[10] == 'T' &&
               value[^1] != 'z' &&
               XmlScalar.TryParseDateTimeOffset(value, TimeSpan.Zero, out _);
    }
}
