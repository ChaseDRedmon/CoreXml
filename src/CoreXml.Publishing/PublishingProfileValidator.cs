using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.DtdInfoset;
using CoreXml.Schematron;
using CoreXml.XPath2;

namespace CoreXml.Publishing;

/// <summary>Scholarly publishing XML profile identifier.</summary>
public enum PublishingProfileKind
{
    /// <summary>NISO JATS 1.4 journal article profile (synthetic clean-room baseline rules).</summary>
    Jats14 = 0,

    /// <summary>NISO BITS 2.2 book interchange profile (synthetic clean-room baseline rules).</summary>
    Bits22 = 1,

    /// <summary>
    /// Crossref 5.5.0 deposit schema profile (synthetic clean-room baseline rules).
    /// Note: Crossref 5.5.0 release date remains to be verified externally.
    /// </summary>
    Crossref550 = 2,

    /// <summary>DataCite 4.6 metadata kernel profile (synthetic clean-room baseline rules).</summary>
    DataCite46 = 3,
}

/// <summary>Result returned by <see cref="PublishingProfileValidator"/>.</summary>
public sealed class PublishingProfileValidationResult
{
    /// <summary>Initializes a new <see cref="PublishingProfileValidationResult"/>.</summary>
    public PublishingProfileValidationResult(
        PublishingProfileKind profile,
        SchematronReport schematronReport,
        IReadOnlyList<PublishingDiagnostic> diagnostics)
    {
        Profile = profile;
        SchematronReport = schematronReport;
        Diagnostics = diagnostics;

        bool hasError = false;
        for (int i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == PublishingDiagnosticSeverity.Error)
            {
                hasError = true;
                break;
            }
        }

        IsValid = !hasError && schematronReport.IsValid;
    }

    /// <summary>Gets the validated profile kind.</summary>
    public PublishingProfileKind Profile { get; }

    /// <summary>Gets a value indicating whether all profile checks passed with zero errors.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the underlying ISO Schematron (XPath 2.0) validation report.</summary>
    public SchematronReport SchematronReport { get; }

    /// <summary>Gets all profile diagnostics.</summary>
    public IReadOnlyList<PublishingDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Offline scholarly publishing profile validation helpers for JATS 1.4, BITS 2.2, Crossref 5.5.0,
/// and DataCite 4.6 built on <see cref="CoreXml.Catalogs"/>, <see cref="CoreXml.XPath2"/>,
/// <see cref="CoreXml.Schematron"/>, and opt-in <see cref="DtdInfosetReader"/> (for JATS MathML/entities).
/// </summary>
/// <remarks>
/// Built-in profiles are clean-room synthetic Schematron (<c>queryBinding="xpath2"</c>) baselines; no
/// copyrighted NLM/Crossref/DataCite archives are vendored. Note: Crossref 5.5.0 release date and
/// PMC Style Checker version remain to be verified externally.
/// </remarks>
public static class PublishingProfileValidator
{
    private const string Jats14Schematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <pattern id="jats-1-4-core">
            <rule context="article">
              <assert id="jats-dtd-version" test="not(@dtd-version) or @dtd-version eq '1.4'">JATS dtd-version must be '1.4' when specified.</assert>
              <assert id="jats-front" test="exists(front/article-meta)">JATS article requires front/article-meta.</assert>
              <assert id="jats-title" test="normalize-space(string(front/article-meta/title-group/article-title)) ne ''">JATS article requires non-empty article-title.</assert>
              <assert id="jats-body" test="exists(body)">JATS article requires a body element.</assert>
              <assert id="jats-doi-format" test="every $d in front/article-meta/article-id[@pub-id-type eq 'doi'] satisfies matches(normalize-space(string($d)), '^10\.[0-9]{4,9}/.+$')">JATS DOI article-id must match ^10.\d{4,9}/.+.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string Bits22Schematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <pattern id="bits-2-2-core">
            <rule context="book">
              <assert id="bits-dtd-version" test="not(@dtd-version) or @dtd-version eq '2.2'">BITS dtd-version must be '2.2' when specified.</assert>
              <assert id="bits-meta" test="exists(book-meta)">BITS book requires book-meta.</assert>
              <assert id="bits-title" test="normalize-space(string(book-meta/book-title-group/book-title)) ne ''">BITS book requires non-empty book-title.</assert>
              <assert id="bits-body" test="exists(book-body)">BITS book requires book-body.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string Crossref550Schematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="cr" uri="http://www.crossref.org/schema/5.5.0"/>
          <pattern id="crossref-5-5-0-core">
            <rule context="cr:doi_batch">
              <assert id="cr-version" test="@version eq '5.5.0'">Crossref doi_batch @version must be '5.5.0'.</assert>
              <assert id="cr-batch-id" test="normalize-space(string(cr:head/cr:doi_batch_id)) ne ''">Crossref head/doi_batch_id is required.</assert>
              <assert id="cr-timestamp" test="matches(normalize-space(string(cr:head/cr:timestamp)), '^[0-9]{8,20}$')">Crossref head/timestamp must be numeric (8-20 digits).</assert>
              <assert id="cr-depositor-name" test="normalize-space(string(cr:head/cr:depositor/cr:depositor_name)) ne ''">Crossref depositor_name is required.</assert>
              <assert id="cr-depositor-email" test="matches(normalize-space(string(cr:head/cr:depositor/cr:email_address)), '^[^@\s]+@[^@\s]+\.[^@\s]+$')">Crossref depositor email_address must be syntactically valid.</assert>
              <assert id="cr-body" test="exists(cr:body)">Crossref doi_batch requires a body element.</assert>
              <assert id="cr-doi-format" test="every $d in cr:body//cr:doi satisfies matches(normalize-space(string($d)), '^10\.[0-9]{4,9}/.+$')">Crossref DOI elements must match ^10.\d{4,9}/.+.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string DataCite46Schematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="dc" uri="http://datacite.org/schema/kernel-4"/>
          <pattern id="datacite-4-6-core">
            <rule context="dc:resource">
              <assert id="dc-doi" test="exists(dc:identifier[@identifierType eq 'DOI']) and matches(normalize-space(string(dc:identifier[@identifierType eq 'DOI'][1])), '^10\.[0-9]{4,9}/.+$')">DataCite resource requires a valid DOI identifier.</assert>
              <assert id="dc-creator" test="exists(dc:creators/dc:creator[normalize-space(string(dc:creatorName)) ne ''])">DataCite resource requires at least one creatorName.</assert>
              <assert id="dc-title" test="exists(dc:titles/dc:title[normalize-space(string(.)) ne ''])">DataCite resource requires at least one non-empty title.</assert>
              <assert id="dc-publisher" test="normalize-space(string(dc:publisher)) ne ''">DataCite resource requires a non-empty publisher.</assert>
              <assert id="dc-pubyear" test="normalize-space(string(dc:publicationYear)) castable as xs:integer and matches(normalize-space(string(dc:publicationYear)), '^[0-9]{4}$') and xs:integer(normalize-space(string(dc:publicationYear))) ge 1000 and xs:integer(normalize-space(string(dc:publicationYear))) le 9999">DataCite publicationYear must be a valid 4-digit year.</assert>
              <assert id="dc-restype" test="normalize-space(string(dc:resourceType/@resourceTypeGeneral)) ne ''">DataCite resourceType/@resourceTypeGeneral is required.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly Lazy<SchematronSchema> s_jats = new(static () => CompileXPath2(Jats14Schematron), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<SchematronSchema> s_bits = new(static () => CompileXPath2(Bits22Schematron), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<SchematronSchema> s_crossref = new(static () => CompileXPath2(Crossref550Schematron), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<SchematronSchema> s_datacite = new(static () => CompileXPath2(DataCite46Schematron), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Validates UTF-8 XML against the specified scholarly publishing profile with DTD processing prohibited.
    /// </summary>
    public static PublishingProfileValidationResult Validate(
        ReadOnlySpan<byte> utf8Xml,
        PublishingProfileKind profile,
        SchematronSchema? overrideSchematron = null,
        int maxDocumentBytes = 16 * 1024 * 1024)
    {
        var xmlOpts = new Utf8XmlReaderOptions
        {
            MaxDepth = 128,
        };

        XmlDocument doc;
        try
        {
            doc = XmlDocument.Parse(utf8Xml, xmlOpts, maxDocumentBytes);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw CreateProfileException(PublishingFailureKind.DtdProhibited, $"DTD/DOCTYPE declarations are prohibited for profile '{profile}'.");
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw CreateProfileException(PublishingFailureKind.LimitExceeded, $"Document exceeds MaxDocumentBytes for profile '{profile}'.");
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
        {
            throw CreateProfileException(PublishingFailureKind.InvalidXml, $"Invalid XML for profile '{profile}'.");
        }

        using (doc)
        {
            return ValidateDocument(doc, profile, overrideSchematron);
        }
    }

    /// <summary>
    /// Validates a JATS 1.4 document using opt-in <see cref="DtdInfosetReader"/> with a catalog-jailed
    /// DTD resolver and <see cref="DtdNamedEntityTable.MathMlAndJats"/>. Zero network fetches occur.
    /// </summary>
    public static PublishingProfileValidationResult ValidateJatsWithCatalogDtd(
        ReadOnlySpan<byte> utf8Xml,
        CatalogJailedDtdResolver dtdResolver,
        SchematronSchema? overrideSchematron = null,
        int maxDocumentBytes = 16 * 1024 * 1024,
        long maxCharactersFromEntities = 1_048_576)
    {
        ArgumentNullException.ThrowIfNull(dtdResolver);
        var opts = new DtdInfosetOptions
        {
            ExternalDtdResolver = dtdResolver,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            AllowInternalSubset = false,
            MaxCharactersInDocument = maxDocumentBytes,
            MaxCharactersFromEntities = maxCharactersFromEntities,
            MaxOutputBytes = (int)Math.Min((long)maxDocumentBytes * 2, int.MaxValue),
            MaxDepth = 128,
        };

        DtdInfosetDocument infoset;
        try
        {
            infoset = DtdInfosetReader.Parse(utf8Xml, opts);
        }
        catch (XmlCatalogException ex)
        {
            PublishingFailureKind fk = ex.FailureKind switch
            {
                XmlCatalogFailureKind.NetworkSchemeProhibited => PublishingFailureKind.NetworkSchemeProhibited,
                XmlCatalogFailureKind.PathTraversal or XmlCatalogFailureKind.SymlinkEscape or XmlCatalogFailureKind.UncPathProhibited => PublishingFailureKind.PathTraversal,
                XmlCatalogFailureKind.DtdProhibited => PublishingFailureKind.DtdProhibited,
                _ => PublishingFailureKind.UnresolvedReference,
            };
            throw CreateProfileException(fk, "Rejected JATS DTD catalog resource.");
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw CreateProfileException(PublishingFailureKind.DtdProhibited, "Prohibited DTD construct in JATS document.");
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxAttributesExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw CreateProfileException(PublishingFailureKind.LimitExceeded, "JATS document exceeded configured XML or DTD resource limits.");
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
        {
            throw CreateProfileException(PublishingFailureKind.InvalidXml, "Failed to parse JATS document with DTD Infoset.");
        }

        using (infoset)
        {
            return ValidateDocument(infoset.Document, PublishingProfileKind.Jats14, overrideSchematron);
        }
    }

    private static PublishingException CreateProfileException(PublishingFailureKind kind, string message) =>
        new(kind, message);

    /// <summary>Validates an already-parsed <see cref="XmlDocument"/> against the selected profile (reuses the parsed document with zero re-parse).</summary>
    public static PublishingProfileValidationResult ValidateDocument(
        XmlDocument document,
        PublishingProfileKind profile,
        SchematronSchema? overrideSchematron = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var diagnostics = new List<PublishingDiagnostic>();

        // Verify expected root element name/namespace before running Schematron assertions.
        XmlElementView root = document.RootElement;
        switch (profile)
        {
            case PublishingProfileKind.Jats14:
                if (!root.LocalNameEquals("article"u8))
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_JATS_INVALID_ROOT", "Expected <article> root for JATS 1.4."));
                CheckDuplicateIds(root, diagnostics);
                break;
            case PublishingProfileKind.Bits22:
                if (!root.LocalNameEquals("book"u8))
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_BITS_INVALID_ROOT", "Expected <book> root for BITS 2.2."));
                CheckDuplicateIds(root, diagnostics);
                break;
            case PublishingProfileKind.Crossref550:
                if (!root.LocalNameEquals("doi_batch"u8) || !root.NamespaceUriEquals("http://www.crossref.org/schema/5.5.0"))
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_CROSSREF_INVALID_ROOT", "Expected <doi_batch xmlns='http://www.crossref.org/schema/5.5.0'> root for Crossref 5.5.0."));
                CheckDuplicateDois(root, "http://www.crossref.org/schema/5.5.0", "doi", diagnostics);
                break;
            case PublishingProfileKind.DataCite46:
                if (!root.LocalNameEquals("resource"u8) || !root.NamespaceUriEquals("http://datacite.org/schema/kernel-4"))
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_DATACITE_INVALID_ROOT", "Expected <resource xmlns='http://datacite.org/schema/kernel-4'> root for DataCite 4.6."));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown publishing profile.");
        }

        SchematronSchema schema = overrideSchematron ?? profile switch
        {
            PublishingProfileKind.Jats14 => s_jats.Value,
            PublishingProfileKind.Bits22 => s_bits.Value,
            PublishingProfileKind.Crossref550 => s_crossref.Value,
            PublishingProfileKind.DataCite46 => s_datacite.Value,
            _ => throw new ArgumentOutOfRangeException(nameof(profile)),
        };

        SchematronReport report = schema.Validate(document);
        for (int i = 0; i < report.Findings.Count; i++)
        {
            SchematronFinding f = report.Findings[i];
            if (f.Kind == SchematronFindingKind.FailedAssert)
            {
                diagnostics.Add(new PublishingDiagnostic(
                    f.Severity == SchematronSeverity.Error ? PublishingDiagnosticSeverity.Error : PublishingDiagnosticSeverity.Warning,
                    f.AssertionId ?? "PUB_SCHEMATRON_FAIL",
                    f.Message,
                    f.Location));
            }
        }

        return new PublishingProfileValidationResult(profile, report, diagnostics);
    }

    private static void CheckDuplicateIds(XmlElementView root, List<PublishingDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (XmlElementView el in root.EnumerateDescendants(includeSelf: true))
        {
            string? id = el.GetAttribute("id");
            if (!string.IsNullOrEmpty(id) && !seen.Add(id))
            {
                diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_DUPLICATE_ID", $"Duplicate id attribute '{id}'.", id));
            }
        }
    }

    private static void CheckDuplicateDois(XmlElementView root, string nsUri, string localName, List<PublishingDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElementView el in root.EnumerateDescendants(includeSelf: false))
        {
            if (el.NamespaceUriEquals(nsUri) && el.LocalNameEquals(localName))
            {
                string doi = el.GetInnerText().Trim();
                if (doi.Length > 0 && !seen.Add(doi))
                {
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "PUB_CROSSREF_DUPLICATE_DOI", $"Duplicate DOI '{doi}' in Crossref batch.", doi));
                }
            }
        }
    }

    private static SchematronSchema CompileXPath2(string xml) =>
        SchematronSchema.Compile(xml, new SchematronCompilationOptions().UseXPath2());
}
