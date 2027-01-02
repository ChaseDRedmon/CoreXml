using CoreXml.Cryptography;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using CoreXml.Svg.Sanitizer;

namespace CoreXml.Epub;

/// <summary>Resource and security limits enforced by <see cref="EpubPackage"/> and <see cref="EpubValidator"/>.</summary>
public sealed class EpubPackageLimits
{
    /// <summary>Gets the default conservative EPUB security limits.</summary>
    public static EpubPackageLimits Default { get; } = new();

    /// <summary>Gets or sets the underlying ZIP container security limits.</summary>
    public XmlZipPackageLimits ZipLimits { get; set; } = new();

    /// <summary>Gets or sets the maximum UTF-8 bytes allowed for any single parsed XML document inside the EPUB. Defaults to 16 MiB.</summary>
    public int MaxXmlBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of OPF manifest items permitted. Defaults to <c>10,000</c>.</summary>
    public int MaxManifestItems { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum number of OPF spine items permitted. Defaults to <c>10,000</c>.</summary>
    public int MaxSpineItems { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum fallback chain traversal depth. Defaults to <c>16</c>.</summary>
    public int MaxFallbackDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of OPF metadata entries permitted. Defaults to <c>2,048</c>.</summary>
    public int MaxMetadataEntries { get; set; } = 2_048;

    /// <summary>Gets or sets the maximum UTF-8 byte length of an embedded or standalone SVG checked by <see cref="SvgSanitizer"/>. Defaults to 4 MiB.</summary>
    public int MaxSvgBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of XMLDSig signatures permitted in <c>META-INF/signatures.xml</c>. Defaults to <c>32</c>.</summary>
    public int MaxSignatures { get; set; } = 32;

    /// <summary>Gets or sets the maximum number of <c>EncryptedData</c> entries permitted in <c>META-INF/encryption.xml</c>. Defaults to <c>256</c>.</summary>
    public int MaxEncryptedDataEntries { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of navigation links inspected inside the XHTML5 Navigation Document. Defaults to <c>10,000</c>.</summary>
    public int MaxNavItems { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum number of SMIL elements inspected per Media Overlay document. Defaults to <c>50,000</c>.</summary>
    public int MaxSmilNodes { get; set; } = 50_000;

    /// <summary>Gets or sets whether diagnostics and exceptions suppress untrusted wire values, entry paths, and raw inner exceptions. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    /// <summary>Validates all configured limits are positive.</summary>
    public void Validate()
    {
        if (ZipLimits is null)
            throw new InvalidOperationException("ZipLimits cannot be null.");
        ZipLimits.Validate();
        if (MaxXmlBytes <= 0)
            throw new InvalidOperationException("MaxXmlBytes must be positive.");
        if (MaxManifestItems <= 0)
            throw new InvalidOperationException("MaxManifestItems must be positive.");
        if (MaxSpineItems <= 0)
            throw new InvalidOperationException("MaxSpineItems must be positive.");
        if (MaxFallbackDepth <= 0)
            throw new InvalidOperationException("MaxFallbackDepth must be positive.");
        if (MaxMetadataEntries <= 0)
            throw new InvalidOperationException("MaxMetadataEntries must be positive.");
        if (MaxSvgBytes <= 0)
            throw new InvalidOperationException("MaxSvgBytes must be positive.");
        if (MaxSignatures <= 0)
            throw new InvalidOperationException("MaxSignatures must be positive.");
        if (MaxEncryptedDataEntries <= 0)
            throw new InvalidOperationException("MaxEncryptedDataEntries must be positive.");
        if (MaxNavItems <= 0)
            throw new InvalidOperationException("MaxNavItems must be positive.");
        if (MaxSmilNodes <= 0)
            throw new InvalidOperationException("MaxSmilNodes must be positive.");
    }

    internal EpubPackageLimits CloneValidated()
    {
        Validate();
        return new EpubPackageLimits
        {
            ZipLimits = new XmlZipPackageLimits
            {
                MaxEntries = ZipLimits.MaxEntries,
                MaxEntryBytes = ZipLimits.MaxEntryBytes,
                MaxTotalBytes = ZipLimits.MaxTotalBytes,
                MaxCompressionRatio = ZipLimits.MaxCompressionRatio,
                MaxPathLength = ZipLimits.MaxPathLength,
                AllowDirectoryEntries = ZipLimits.AllowDirectoryEntries,
                AllowNestedArchives = ZipLimits.AllowNestedArchives,
            },
            MaxXmlBytes = MaxXmlBytes,
            MaxManifestItems = MaxManifestItems,
            MaxSpineItems = MaxSpineItems,
            MaxFallbackDepth = MaxFallbackDepth,
            MaxMetadataEntries = MaxMetadataEntries,
            MaxSvgBytes = MaxSvgBytes,
            MaxSignatures = MaxSignatures,
            MaxEncryptedDataEntries = MaxEncryptedDataEntries,
            MaxNavItems = MaxNavItems,
            MaxSmilNodes = MaxSmilNodes,
            PrivacySafeDiagnostics = PrivacySafeDiagnostics,
        };
    }
}

/// <summary>Represents an OPF 3.x metadata entry (<c>dc:*</c> or <c>meta</c>).</summary>
public sealed record EpubMetadataProperty(
    string Name,
    string Value,
    string? Property = null,
    string? Refines = null,
    string? Id = null,
    string? Language = null);

/// <summary>Represents an OPF 3.x manifest <c>item</c> entry.</summary>
public sealed record EpubManifestItem(
    string Id,
    string Href,
    string ResolvedPath,
    string MediaType,
    string? Properties = null,
    string? FallbackId = null,
    string? MediaOverlayId = null)
{
    /// <summary>Returns <see langword="true"/> if the whitespace-delimited <see cref="Properties"/> list contains <paramref name="propertyToken"/>.</summary>
    public bool HasProperty(string propertyToken)
    {
        if (string.IsNullOrWhiteSpace(Properties) || string.IsNullOrEmpty(propertyToken))
            return false;

        foreach (string token in Properties.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(token, propertyToken, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}

/// <summary>Represents an OPF 3.x spine <c>itemref</c> entry.</summary>
public sealed record EpubSpineItem(string IdRef, bool Linear = true, string? Properties = null);

/// <summary>Parsed structural snapshot of an EPUB 3.x OPF package document.</summary>
public sealed class EpubPackageDocument
{
    internal EpubPackageDocument(
        string path,
        string version,
        string? uniqueIdentifierId,
        string? uniqueIdentifierValue,
        IReadOnlyList<EpubMetadataProperty> metadata,
        IReadOnlyList<EpubManifestItem> manifest,
        IReadOnlyList<EpubSpineItem> spine,
        string? language,
        string? title,
        IReadOnlyList<EpubDiagnostic> parseDiagnostics)
    {
        Path = path;
        Version = version;
        UniqueIdentifierId = uniqueIdentifierId;
        UniqueIdentifierValue = uniqueIdentifierValue;
        Metadata = metadata;
        Manifest = manifest;
        Spine = spine;
        Language = language;
        Title = title;
        ParseDiagnostics = parseDiagnostics;
    }

    /// <summary>Gets the container-relative normalized path of the OPF document.</summary>
    public string Path { get; }

    /// <summary>Gets the OPF package <c>version</c> attribute.</summary>
    public string Version { get; }

    /// <summary>Gets the value of the <c>unique-identifier</c> attribute on <c>package</c>.</summary>
    public string? UniqueIdentifierId { get; }

    /// <summary>Gets the resolved text content of the matching <c>dc:identifier</c> element, if uniquely found.</summary>
    public string? UniqueIdentifierValue { get; }

    /// <summary>Gets all parsed metadata properties in document order.</summary>
    public IReadOnlyList<EpubMetadataProperty> Metadata { get; }

    /// <summary>Gets all parsed manifest items in document order.</summary>
    public IReadOnlyList<EpubManifestItem> Manifest { get; }

    /// <summary>Gets all parsed spine item references in reading order.</summary>
    public IReadOnlyList<EpubSpineItem> Spine { get; }

    /// <summary>Gets the primary <c>dc:language</c> value, if present.</summary>
    public string? Language { get; }

    /// <summary>Gets the primary <c>dc:title</c> value, if present.</summary>
    public string? Title { get; }

    internal IReadOnlyList<EpubDiagnostic> ParseDiagnostics { get; }
}

/// <summary>EPUB Accessibility 1.1 and EU European Accessibility Act (EAA) readiness report.</summary>
public sealed class EpubAccessibilityReport
{
    /// <summary>Initializes a new <see cref="EpubAccessibilityReport"/>.</summary>
    public EpubAccessibilityReport(
        bool isConformant,
        bool hasLanguage,
        IReadOnlyList<string> languages,
        bool hasTitle,
        string? title,
        bool hasNavigationDocument,
        bool hasNavTitle,
        IReadOnlyList<string> accessModes,
        IReadOnlyList<string> accessibilityFeatures,
        IReadOnlyList<string> accessibilityHazards,
        string? accessibilitySummary,
        IReadOnlyList<string> accessModesSufficient,
        IReadOnlyList<string> conformsTo,
        IReadOnlyList<string> certifiedBy,
        IReadOnlyList<string> certifierCredentials,
        IReadOnlyList<string> missingRequirements,
        IReadOnlyList<string> warnings)
    {
        IsConformant = isConformant;
        HasLanguage = hasLanguage;
        Languages = languages;
        HasTitle = hasTitle;
        Title = title;
        HasNavigationDocument = hasNavigationDocument;
        HasNavTitle = hasNavTitle;
        AccessModes = accessModes;
        AccessibilityFeatures = accessibilityFeatures;
        AccessibilityHazards = accessibilityHazards;
        AccessibilitySummary = accessibilitySummary;
        AccessModesSufficient = accessModesSufficient;
        ConformsTo = conformsTo;
        CertifiedBy = certifiedBy;
        CertifierCredentials = certifierCredentials;
        MissingRequirements = missingRequirements;
        Warnings = warnings;
    }

    /// <summary>Gets a value indicating whether all baseline EPUB Accessibility 1.1 / EU EAA metadata checks passed.</summary>
    public bool IsConformant { get; }

    /// <summary>Gets a value indicating whether at least one non-empty <c>dc:language</c> entry exists.</summary>
    public bool HasLanguage { get; }

    /// <summary>Gets all <c>dc:language</c> values.</summary>
    public IReadOnlyList<string> Languages { get; }

    /// <summary>Gets a value indicating whether a non-empty <c>dc:title</c> exists.</summary>
    public bool HasTitle { get; }

    /// <summary>Gets the primary <c>dc:title</c>, if present.</summary>
    public string? Title { get; }

    /// <summary>Gets a value indicating whether a valid XHTML5 Navigation Document (<c>epub:type="toc"</c>) is present.</summary>
    public bool HasNavigationDocument { get; }

    /// <summary>Gets a value indicating whether the Navigation Document has a non-empty <c>title</c> element.</summary>
    public bool HasNavTitle { get; }

    /// <summary>Gets declared <c>schema:accessMode</c> values.</summary>
    public IReadOnlyList<string> AccessModes { get; }

    /// <summary>Gets declared <c>schema:accessibilityFeature</c> values.</summary>
    public IReadOnlyList<string> AccessibilityFeatures { get; }

    /// <summary>Gets declared <c>schema:accessibilityHazard</c> values.</summary>
    public IReadOnlyList<string> AccessibilityHazards { get; }

    /// <summary>Gets the declared <c>schema:accessibilitySummary</c>, if present.</summary>
    public string? AccessibilitySummary { get; }

    /// <summary>Gets declared <c>schema:accessModeSufficient</c> values.</summary>
    public IReadOnlyList<string> AccessModesSufficient { get; }

    /// <summary>Gets declared <c>dcterms:conformsTo</c> conformance claim URIs.</summary>
    public IReadOnlyList<string> ConformsTo { get; }

    /// <summary>Gets declared <c>a11y:certifiedBy</c> certifier names.</summary>
    public IReadOnlyList<string> CertifiedBy { get; }

    /// <summary>Gets declared <c>a11y:certifierCredential</c> values.</summary>
    public IReadOnlyList<string> CertifierCredentials { get; }

    /// <summary>Gets missing required EPUB Accessibility 1.1 / EU EAA metadata requirements.</summary>
    public IReadOnlyList<string> MissingRequirements { get; }

    /// <summary>Gets non-blocking accessibility warnings or recommendations.</summary>
    public IReadOnlyList<string> Warnings { get; }
}

/// <summary>Options controlling <see cref="EpubValidator.Validate"/> behavior.</summary>
public sealed class EpubValidationOptions
{
    /// <summary>Gets or sets the trust policy required to verify <c>META-INF/signatures.xml</c>. If <see langword="null"/> and signatures exist, validation fails closed.</summary>
    public IXmlSignerTrustPolicy? SignerTrustPolicy { get; set; }

    /// <summary>
    /// Gets or sets the modern XMLDSig profile allowed for <c>META-INF/signatures.xml</c>.
    /// Defaults to a modern detached multi-reference profile permitting RSA-SHA256/384/512,
    /// RSA-PSS-SHA256, and ECDSA-SHA256/384/512 with SHA-256/384/512 digests only.
    /// </summary>
    public XmlSignatureProfile? SignatureProfile { get; set; }

    /// <summary>
    /// Gets or sets an optional SSRF-hardened URI policy for external links in SMIL Media Overlays or Nav documents.
    /// When <see langword="null"/>, all external URIs are denied fail-closed.
    /// </summary>
    public AllowlistedLinkResolverPolicy? LinkPolicy { get; set; }

    /// <summary>Gets or sets a value indicating whether standalone and embedded SVG content is sanitized using <see cref="SvgSanitizer"/>. Defaults to <see langword="true"/>.</summary>
    public bool SanitizeEmbeddedSvg { get; set; } = true;

    /// <summary>Gets or sets optional custom <see cref="SvgSanitizerOptions"/>.</summary>
    public SvgSanitizerOptions? SvgSanitizerOptions { get; set; }

    /// <summary>Gets or sets a value indicating whether XHTML5 and SVG content documents are parsed and inspected. Defaults to <see langword="true"/>.</summary>
    public bool ValidateContentDocuments { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether missing EPUB Accessibility 1.1 / EU EAA metadata emits validation errors. Defaults to <see langword="false"/>.</summary>
    public bool RequireAccessibilityMetadata { get; set; }

    /// <summary>Gets or sets a value indicating whether <c>a11y:certifiedBy</c> is required when <see cref="RequireAccessibilityMetadata"/> is <see langword="true"/>. Defaults to <see langword="false"/>.</summary>
    public bool RequireAccessibilityCertification { get; set; }

    /// <summary>Gets or sets whether validation diagnostics suppress untrusted wire values and raw inner exception messages. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;
}

/// <summary>Result returned by <see cref="EpubValidator.Validate"/>.</summary>
public sealed class EpubValidationResult
{
    /// <summary>Initializes a new <see cref="EpubValidationResult"/>.</summary>
    public EpubValidationResult(
        IReadOnlyList<EpubDiagnostic> diagnostics,
        EpubAccessibilityReport accessibilityReport,
        IReadOnlyDictionary<string, SvgSanitizationReport> sanitizedSvgs,
        int verifiedSignatureCount,
        bool requiresDownstreamHtmlSanitizationAndCsp)
    {
        Diagnostics = diagnostics;
        AccessibilityReport = accessibilityReport;
        SanitizedSvgs = sanitizedSvgs;
        VerifiedSignatureCount = verifiedSignatureCount;
        RequiresDownstreamHtmlSanitizationAndCsp = requiresDownstreamHtmlSanitizationAndCsp;
        bool hasError = false;
        for (int i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == EpubSeverity.Error)
            {
                hasError = true;
                break;
            }
        }

        IsValid = !hasError;
    }

    /// <summary>Gets a value indicating whether validation succeeded with zero <see cref="EpubSeverity.Error"/> diagnostics.</summary>
    public bool IsValid { get; }

    /// <summary>Gets all diagnostics emitted during validation.</summary>
    public IReadOnlyList<EpubDiagnostic> Diagnostics { get; }

    /// <summary>Gets the EPUB Accessibility 1.1 / EU EAA report.</summary>
    public EpubAccessibilityReport AccessibilityReport { get; }

    /// <summary>Gets sanitization reports keyed by entry path (or <c>entry#svgN</c> for inline SVGs).</summary>
    public IReadOnlyDictionary<string, SvgSanitizationReport> SanitizedSvgs { get; }

    /// <summary>Gets the count of cryptographically verified modern XMLDSig signatures from <c>META-INF/signatures.xml</c>.</summary>
    public int VerifiedSignatureCount { get; }

    /// <summary>
    /// Gets a value indicating whether the package contains XHTML5, MathML, or SVG content requiring
    /// downstream HTML/SVG sanitization and Content Security Policy (CSP) enforcement when rendered.
    /// </summary>
    public bool RequiresDownstreamHtmlSanitizationAndCsp { get; }
}
