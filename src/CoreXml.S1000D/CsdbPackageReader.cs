using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.DtdInfoset;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using CoreXml.Svg.Sanitizer;

namespace CoreXml.S1000D;

/// <summary>Security limits and feature flags for <see cref="CsdbPackageReader"/>.</summary>
public sealed class CsdbPackageOptions
{
    /// <summary>Gets or sets the ZIP container limits used in ZIP CSDB mode.</summary>
    public XmlZipPackageLimits ZipLimits { get; set; } = new()
    {
        MaxEntries = 10_000,
        MaxEntryBytes = 32L * 1024 * 1024,
        MaxTotalBytes = 256L * 1024 * 1024,
        MaxCompressionRatio = 100.0,
        AllowNestedArchives = false,
    };

    /// <summary>Gets or sets the OASIS XML Catalog quotas used for offline CSDB resolution.</summary>
    public XmlCatalogOptions CatalogOptions { get; set; } = new()
    {
        PrivacySafeDiagnostics = true,
    };

    /// <summary>Gets or sets the maximum size in bytes permitted for a single data module. Defaults to 16 MiB.</summary>
    public long MaxDataModuleBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum size in bytes permitted for a single ICN asset. Defaults to 16 MiB.</summary>
    public long MaxIcnBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum allowed relative path length inside the CSDB. Defaults to <c>512</c>.</summary>
    public int MaxPathLength { get; set; } = 512;

    /// <summary>Gets or sets the maximum number of XLink references extracted from a single document. Defaults to <c>4,096</c>.</summary>
    public int MaxLinkReferences { get; set; } = 4_096;

    /// <summary>Gets or sets the SVG sanitization policy applied to SVG ICN graphics.</summary>
    public SvgSanitizerOptions SvgOptions { get; set; } = new()
    {
        AllowExternalLinks = false,
        AllowStyleElement = false,
        AllowDataImageRasterUris = false,
    };

    /// <summary>
    /// Gets or sets a value indicating whether opt-in catalog-jailed <see cref="DtdInfosetReader"/> parsing
    /// is enabled for legacy S1000D unparsed entity (<c>NDATA</c>) ICN declarations. Defaults to <see langword="false"/>.
    /// </summary>
    public bool EnableDtdInfosetForUnparsedEntities { get; set; }

    /// <summary>Gets or sets the maximum characters expanded from entities when DTD infoset mode is explicitly enabled. Defaults to <c>16,384</c>.</summary>
    public long MaxCharactersFromEntities { get; set; } = 16_384;

    /// <summary>Gets or sets the maximum DTD output bytes when DTD infoset mode is explicitly enabled. Defaults to 8 MiB.</summary>
    public int MaxDtdOutputBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets the optional explicit OASIS XML Catalog entry path inside the CSDB (default <c>catalog.xml</c>).</summary>
    public string CatalogRelativePath { get; set; } = "catalog.xml";

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML snippets, local paths, and external URLs. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal void Validate()
    {
        if (MaxDataModuleBytes <= 0)
            throw new InvalidOperationException("MaxDataModuleBytes must be positive.");
        if (MaxIcnBytes <= 0)
            throw new InvalidOperationException("MaxIcnBytes must be positive.");
        if (MaxPathLength <= 0)
            throw new InvalidOperationException("MaxPathLength must be positive.");
        if (MaxLinkReferences <= 0)
            throw new InvalidOperationException("MaxLinkReferences must be positive.");
        if (MaxCharactersFromEntities <= 0)
            throw new InvalidOperationException("MaxCharactersFromEntities must be positive.");
        if (MaxDtdOutputBytes <= 0)
            throw new InvalidOperationException("MaxDtdOutputBytes must be positive.");
        ZipLimits.Validate();
    }
}

/// <summary>Represents a validated in-CSDB <c>xlink:href</c> ICN reference.</summary>
public sealed record CsdbIcnReference(string RawHref, string NormalizedEntryPath, IcnCode? ParsedIcn);

/// <summary>Result of loading and sanitizing an SVG ICN graphic from a CSDB.</summary>
public sealed record SanitizedIcnResult(byte[] SanitizedUtf8Bytes, SvgSanitizationReport Report);

/// <summary>Metadata describing an unparsed entity (<c>NDATA</c>) ICN extracted via opt-in catalog-jailed <see cref="DtdInfosetReader"/>.</summary>
public sealed record CsdbDtdEntityInfo(string EntityName, string SystemId, string? PublicId, string NotationName, IcnCode? ParsedIcn);

/// <summary>Result of parsing a data module with opt-in catalog-jailed <see cref="DtdInfosetReader"/>.</summary>
public sealed class CsdbDtdDocumentResult : IDisposable
{
    private readonly DtdInfosetDocument _inner;

    internal CsdbDtdDocumentResult(DtdInfosetDocument inner, IReadOnlyList<CsdbDtdEntityInfo> unparsedIcns)
    {
        _inner = inner;
        UnparsedEntities = unparsedIcns;
    }

    /// <summary>Gets the parsed <see cref="XmlDocument"/>.</summary>
    public XmlDocument Document => _inner.Document;

    /// <summary>Gets the unparsed entity (<c>NDATA</c>) declarations extracted from the DTD infoset.</summary>
    public IReadOnlyList<CsdbDtdEntityInfo> UnparsedEntities { get; }

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();
}

/// <summary>
/// Air-gapped reader for S1000D Common Source Databases (CSDB) stored either in a hardened ZIP archive
/// or a lexically/symlink-contained directory, with OASIS XML Catalog resolution, SSRF-blocked
/// <c>xlink:href</c> ICN resolution, SVG sanitization, and opt-in catalog-jailed DTD unparsed entity support.
/// </summary>
public sealed class CsdbPackageReader : IDisposable
{
    private readonly CsdbPackageOptions _options;
    private readonly XmlZipPackageReader? _zip;
    private readonly string? _canonicalRootWithSep;
    private readonly XmlCatalog _catalog;
    private readonly CatalogRestrictedResolver _catalogResolver;
    private readonly Dictionary<string, string> _dmcIndex;
    private readonly List<string> _entryPaths;
    private bool _disposed;

    private CsdbPackageReader(
        CsdbPackageOptions options,
        XmlZipPackageReader? zip,
        string? canonicalRootWithSep,
        XmlCatalog catalog,
        CatalogRestrictedResolver catalogResolver,
        List<string> entryPaths)
    {
        _options = options;
        _zip = zip;
        _canonicalRootWithSep = canonicalRootWithSep;
        _catalog = catalog;
        _catalogResolver = catalogResolver;
        _entryPaths = entryPaths;
        _dmcIndex = BuildDmcIndex(entryPaths, options.PrivacySafeDiagnostics);
    }

    /// <summary>Gets a value indicating whether this reader is backed by a ZIP archive.</summary>
    public bool IsZipBacked => _zip is not null;

    /// <summary>Gets the normalized relative entry paths present in this CSDB.</summary>
    public IReadOnlyList<string> EntryPaths => _entryPaths;

    /// <summary>Gets the air-gapped OASIS XML Catalog associated with this CSDB.</summary>
    public XmlCatalog Catalog => _catalog;

    /// <summary>Opens an air-gapped CSDB stored in a ZIP archive stream via <see cref="XmlZipPackageReader"/>.</summary>
    public static CsdbPackageReader OpenZip(Stream stream, CsdbPackageOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        CsdbPackageOptions opts = options ?? new CsdbPackageOptions();
        opts.Validate();
        XmlCatalogOptions catalogOpts = ClonePrivacySafeCatalogOptions(opts.CatalogOptions);

        XmlZipPackageReader zip;
        try
        {
            zip = XmlZipPackageReader.Open(stream, opts.ZipLimits, leaveOpen);
        }
        catch (Exception ex) when (ex is XmlZipPackageException or IOException or InvalidDataException or InvalidOperationException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidPackage,
                "S1000D_CSDB_ZIP_OPEN_FAILED",
                "Failed to open ZIP CSDB package safely.",
                ex,
                opts.PrivacySafeDiagnostics);
        }

        try
        {
            var entries = new List<string>(zip.Entries.Count);
            for (int i = 0; i < zip.Entries.Count; i++)
                entries.Add(zip.Entries[i].NormalizedPath);

            XmlCatalog catalog = LoadVirtualCatalog(zip, opts, catalogOpts);
            var resolver = new CatalogRestrictedResolver(
                catalog,
                key => TryReadZipEntryForCatalog(zip, key, opts, catalogOpts),
                catalogOpts);

            return new CsdbPackageReader(opts, zip, null, catalog, resolver, entries);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>Opens an air-gapped CSDB stored in a contained local directory.</summary>
    public static CsdbPackageReader OpenDirectory(string rootDirectory, CsdbPackageOptions? options = null)
    {
        CsdbPackageOptions opts = options ?? new CsdbPackageOptions();
        opts.Validate();
        XmlCatalogOptions catalogOpts = ClonePrivacySafeCatalogOptions(opts.CatalogOptions);

        string canonicalRoot = CsdbPathGuard.CanonicalizeRootDirectory(rootDirectory, opts.PrivacySafeDiagnostics);
        var entries = new List<string>();
        EnumerateContainedFiles(canonicalRoot, canonicalRoot.TrimEnd(Path.DirectorySeparatorChar), entries, opts, depth: 0);

        XmlCatalog catalog = LoadDirectoryCatalog(canonicalRoot, opts, catalogOpts);
        var resolver = new CatalogRestrictedResolver(catalog, canonicalRoot, catalogOpts);
        return new CsdbPackageReader(opts, null, canonicalRoot, catalog, resolver, entries);
    }

    private static XmlCatalogOptions ClonePrivacySafeCatalogOptions(XmlCatalogOptions source) =>
        new()
        {
            MaxCatalogBytes = source.MaxCatalogBytes,
            MaxEntries = source.MaxEntries,
            MaxDelegationDepth = source.MaxDelegationDepth,
            MaxNextCatalogDepth = source.MaxNextCatalogDepth,
            DefaultPrefer = source.DefaultPrefer,
            PrivacySafeDiagnostics = true,
        };

    /// <summary>Loads the raw UTF-8 bytes of a data module referenced by <paramref name="dmc"/> strictly within this CSDB.</summary>
    public ReadOnlyMemory<byte>? TryReadDataModuleBytes(DmcCode dmc)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(dmc);

        string baseCode = dmc.ToCanonicalBaseCode();
        if (!_dmcIndex.TryGetValue(baseCode, out string? entryPath))
            return null;

        return ReadEntryBytesBounded(entryPath, _options.MaxDataModuleBytes);
    }

    /// <summary>Reads a bounded CSDB asset strictly inside this package by relative entry path.</summary>
    public byte[] ReadAssetBytes(string relativePath, long maxBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        return ReadEntryBytesBounded(relativePath, maxBytes);
    }

    /// <summary>Validates a data module against its layered <c>brexDmRef</c> chain resolved strictly from this CSDB.</summary>
    public BrexValidationResult ValidateBrex(DmcCode dataModuleCode, BrexValidationOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(dataModuleCode);

        ReadOnlyMemory<byte>? dmBytes = TryReadDataModuleBytes(dataModuleCode) ?? throw S1000DDiagnostics.Create(
                S1000DFailureKind.AssetNotFound,
                "S1000D_CSDB_DM_NOT_FOUND",
                "Requested data module was not found in the CSDB.",
                _options.PrivacySafeDiagnostics);
        return BrexValidator.Validate(dmBytes.Value.Span, TryReadDataModuleBytes, options);
    }

    /// <summary>
    /// Extracts and validates <c>xlink:href</c> ICN references using <see cref="XLinkGraph"/> with external links disabled,
    /// blocking any SSRF scheme, absolute path, UNC prefix, or CSDB traversal.
    /// </summary>
    public IReadOnlyList<CsdbIcnReference> ResolveIcnReferences(XmlDocument document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(document);

        var linkOptions = new XmlLinkOptions
        {
            AllowExternalLinks = false,
            LinkResolver = DenyAllLinkResolver.Instance,
            MaxArcs = _options.MaxLinkReferences,
        };

        XLinkGraph graph;
        try
        {
            graph = XLinkGraph.Parse(document, linkOptions);
        }
        catch (Exception ex) when (ex is XmlLinkingException or InvalidOperationException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.ExternalReferenceProhibited,
                "S1000D_CSDB_XLINK_REJECTED",
                "Document contains a disallowed or invalid XLink reference.",
                ex,
                _options.PrivacySafeDiagnostics);
        }

        var results = new List<CsdbIcnReference>();
        var seenHrefs = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < graph.SimpleLinks.Count; i++)
        {
            string? href = graph.SimpleLinks[i].Href;
            if (string.IsNullOrEmpty(href) || href[0] == '#' || !seenHrefs.Add(href))
                continue;

            AddValidatedIcnRef(href, results);
        }

        // Also inspect raw xlink:href attributes on elements (such as S1000D <graphic>) that omit xlink:type="simple".
        const string XLinkNs = "http://www.w3.org/1999/xlink";
        foreach (XmlElementView el in EnumerateAllElements(document.RootElement))
        {
            string? href = el.GetAttribute("href", XLinkNs);
            if (string.IsNullOrEmpty(href) || href[0] == '#' || !seenHrefs.Add(href))
                continue;

            AddValidatedIcnRef(href, results);
        }

        return results;
    }

    private void AddValidatedIcnRef(string href, List<CsdbIcnReference> results)
    {
        if (results.Count >= _options.MaxLinkReferences)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_CSDB_MAX_LINKS",
                "Document exceeded maximum allowed ICN link references.",
                _options.PrivacySafeDiagnostics);
        }

        string normalized = ResolveSafeIcnHref(href);
        string fileName = Path.GetFileName(normalized);
        IcnCode? parsedIcn = IcnParser.TryParse(fileName, out IcnCode? parsed) ? parsed : null;
        results.Add(new CsdbIcnReference(href, normalized, parsedIcn));
    }

    private static IEnumerable<XmlElementView> EnumerateAllElements(XmlElementView root)
    {
        var stack = new Stack<XmlElementView>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            XmlElementView current = stack.Pop();
            yield return current;
            foreach (XmlElementView child in current.Elements())
                stack.Push(child);
        }
    }

    /// <summary>Loads an SVG ICN asset strictly inside this CSDB and sanitizes it via <see cref="SvgSanitizer"/>.</summary>
    public SanitizedIcnResult ReadAndSanitizeSvgIcn(string icnHrefOrRelativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = ResolveSafeIcnHref(icnHrefOrRelativePath);
        byte[] raw = ReadEntryBytesBounded(normalized, _options.MaxIcnBytes);

        var sanitizer = new SvgSanitizer(_options.SvgOptions);
        try
        {
            byte[] clean = sanitizer.Sanitize(raw, out SvgSanitizationReport report);
            return new SanitizedIcnResult(clean, report);
        }
        catch (Exception ex) when (ex is SvgSanitizationException or XmlProcessingException or InvalidOperationException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidGraphic,
                "S1000D_CSDB_SVG_REJECTED",
                "SVG ICN graphic failed security sanitization.",
                ex,
                _options.PrivacySafeDiagnostics);
        }
    }

    /// <summary>
    /// Parses a data module using the opt-in catalog-jailed <see cref="DtdInfosetReader"/> to extract unparsed
    /// entity (<c>NDATA</c>) ICN references. Requires <see cref="CsdbPackageOptions.EnableDtdInfosetForUnparsedEntities"/>.
    /// </summary>
    public CsdbDtdDocumentResult ReadWithDtdInfoset(string relativeEntryPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.EnableDtdInfosetForUnparsedEntities)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.DtdProhibited,
                "S1000D_DTD_DISABLED",
                "DTD infoset parsing for unparsed entities is disabled by default.",
                _options.PrivacySafeDiagnostics);
        }

        byte[] raw = ReadEntryBytesBounded(relativeEntryPath, _options.MaxDataModuleBytes);
        var jailed = CatalogJailedDtdResolver.FromCatalog(new CatalogExternalResourceResolver(_catalogResolver));
        var dtdOptions = new DtdInfosetOptions
        {
            AllowInternalSubset = true,
            ExternalDtdResolver = jailed,
            MaxCharactersFromEntities = _options.MaxCharactersFromEntities,
            MaxOutputBytes = _options.MaxDtdOutputBytes,
            MaxDepth = 64,
        };

        DtdInfosetDocument doc;
        try
        {
            doc = DtdInfosetReader.Parse(raw, dtdOptions);
        }
        catch (Exception ex) when (ex is XmlProcessingException or XmlCatalogException or XmlZipPackageException or IOException or InvalidOperationException or FormatException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.DtdProhibited,
                "S1000D_DTD_PARSE_REJECTED",
                "DTD-enabled data module failed catalog-jailed parsing or exceeded entity quotas.",
                ex,
                _options.PrivacySafeDiagnostics);
        }

        var unparsed = new List<CsdbDtdEntityInfo>(doc.UnparsedEntities.Count);
        foreach (KeyValuePair<string, XmlDtdUnparsedEntity> pair in doc.UnparsedEntities)
        {
            XmlDtdUnparsedEntity ent = pair.Value;
            string sysId = ent.SystemId ?? string.Empty;
            if (sysId.Length > 0 && (CsdbPathGuard.ContainsControlChars(sysId.AsSpan()) || CsdbPathGuard.HasUriScheme(sysId.AsSpan()) || sysId[0] is '/' or '\\' || sysId.Contains("..", StringComparison.Ordinal)))
            {
                doc.Dispose();
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.ExternalReferenceProhibited,
                    "S1000D_DTD_UNPARSED_EXTERNAL",
                    "Unparsed entity declaration references a prohibited external location.",
                    _options.PrivacySafeDiagnostics);
            }

            string? fileName = sysId.Length > 0 ? Path.GetFileName(sysId) : null;
            IcnCode? icn = fileName is not null && IcnParser.TryParse(fileName, out IcnCode? parsed) ? parsed : null;
            unparsed.Add(new CsdbDtdEntityInfo(pair.Key, sysId, ent.PublicId, ent.NotationName, icn));
        }

        return new CsdbDtdDocumentResult(doc, unparsed);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _zip?.Dispose();
    }

    private string ResolveSafeIcnHref(string rawHref)
    {
        if (string.IsNullOrEmpty(rawHref) || rawHref.Length > _options.MaxPathLength)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_INVALID_ICN_REF",
                "ICN reference is empty or exceeds maximum length.",
                _options.PrivacySafeDiagnostics);
        }

        if (rawHref.StartsWith("URN:S1000D:", StringComparison.OrdinalIgnoreCase))
        {
            string urnBody = rawHref["URN:S1000D:".Length..];
            if (!IcnParser.TryParse(urnBody, out IcnCode? urnIcn) || urnIcn is null)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidIdentifier,
                    "S1000D_CSDB_INVALID_ICN_URN",
                    "S1000D URN does not contain a valid ICN identifier.",
                    _options.PrivacySafeDiagnostics);
            }

            string targetPrefix = urnIcn.ToCanonicalBaseCode();
            for (int i = 0; i < _entryPaths.Count; i++)
            {
                string fileName = Path.GetFileName(_entryPaths[i]);
                if (fileName.StartsWith(targetPrefix, StringComparison.Ordinal) &&
                    (fileName.Length == targetPrefix.Length || fileName[targetPrefix.Length] == '.'))
                {
                    return _entryPaths[i];
                }
            }

            throw S1000DDiagnostics.Create(
                S1000DFailureKind.AssetNotFound,
                "S1000D_CSDB_ICN_NOT_FOUND",
                "Referenced ICN asset was not found inside the CSDB.",
                _options.PrivacySafeDiagnostics);
        }

        if (CsdbPathGuard.HasUriScheme(rawHref.AsSpan()))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.ExternalReferenceProhibited,
                "S1000D_CSDB_SSRF_BLOCKED",
                "External URI scheme in ICN reference is prohibited in air-gapped CSDB mode.",
                _options.PrivacySafeDiagnostics);
        }

        return CsdbPathGuard.ValidateAndNormalizeRelativePath(rawHref, _options.MaxPathLength, _options.PrivacySafeDiagnostics);
    }

    private byte[] ReadEntryBytesBounded(string rawRelativePath, long maxBytes)
    {
        string normalized = CsdbPathGuard.ValidateAndNormalizeRelativePath(rawRelativePath, _options.MaxPathLength, _options.PrivacySafeDiagnostics);
        if (_zip is not null)
        {
            if (!_zip.TryGetEntry(normalized, out XmlZipEntryInfo? info) || info is null)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.AssetNotFound,
                    "S1000D_CSDB_ENTRY_NOT_FOUND",
                    "Requested CSDB entry was not found.",
                    _options.PrivacySafeDiagnostics);
            }

            if (info.UncompressedLength > maxBytes)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.LimitExceeded,
                    "S1000D_CSDB_ENTRY_TOO_LARGE",
                    "Requested CSDB entry exceeds configured byte limit.",
                    _options.PrivacySafeDiagnostics);
            }

            try
            {
                using Stream stream = _zip.OpenEntryStream(normalized);
                return ReadStreamBounded(stream, maxBytes, _options.PrivacySafeDiagnostics);
            }
            catch (S1000DException)
            {
                throw;
            }
            catch (Exception ex) when (ex is XmlZipPackageException or IOException or InvalidDataException or InvalidOperationException)
            {
                throw S1000DDiagnostics.WrapUnexpected(
                    S1000DFailureKind.InvalidPackage,
                    "S1000D_CSDB_ZIP_READ_FAILED",
                    "Failed to read ZIP CSDB entry safely.",
                    ex,
                    _options.PrivacySafeDiagnostics);
            }
        }

        string fullPath = CsdbPathGuard.ResolveContainedDirectoryFile(_canonicalRootWithSep!, normalized, _options.MaxPathLength, _options.PrivacySafeDiagnostics);
        if (!File.Exists(fullPath))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.AssetNotFound,
                "S1000D_CSDB_FILE_NOT_FOUND",
                "Requested CSDB file was not found.",
                _options.PrivacySafeDiagnostics);
        }

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > maxBytes)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.LimitExceeded,
                    "S1000D_CSDB_FILE_TOO_LARGE",
                    "Requested CSDB file exceeds configured byte limit.",
                    _options.PrivacySafeDiagnostics);
            }

            return ReadStreamBounded(fs, maxBytes, _options.PrivacySafeDiagnostics);
        }
        catch (S1000DException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.AssetNotFound,
                "S1000D_CSDB_FILE_READ_FAILED",
                "Failed to read CSDB file safely.",
                ex,
                _options.PrivacySafeDiagnostics);
        }
    }

    private static byte[] ReadStreamBounded(Stream stream, long maxBytes, bool privacySafe)
    {
        int pooledMax = (int)Math.Min(maxBytes, Array.MaxLength);
        using var pooled = new XmlPooledBufferWriter(initialCapacity: Math.Min(16384, pooledMax), zeroBuffersOnDispose: true, maxBytes: pooledMax);
        if (!pooled.TryReadFrom(stream))
        {
            string message = maxBytes > Array.MaxLength
                ? "CSDB asset stream exceeded maximum contiguous buffer length."
                : "CSDB asset stream exceeded configured byte limit.";
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_CSDB_STREAM_TOO_LARGE",
                message,
                privacySafe);
        }

        return pooled.ToArray();
    }

    private static Dictionary<string, string> BuildDmcIndex(List<string> entryPaths, bool privacySafe)
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < entryPaths.Count; i++)
        {
            string entry = entryPaths[i];
            string fileName = Path.GetFileName(entry);
            if (!DmcParser.TryParse(fileName, out DmcCode? dmc) || dmc is null)
                continue;

            string key = dmc.ToCanonicalBaseCode();
            if (!index.TryAdd(key, entry))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_CSDB_DUPLICATE_DMC",
                    "CSDB contains multiple entries resolving to the same DMC.",
                    privacySafe);
            }
        }

        return index;
    }

    private static XmlCatalog LoadVirtualCatalog(XmlZipPackageReader zip, CsdbPackageOptions opts, XmlCatalogOptions catalogOpts)
    {
        string normalizedCat = CsdbPathGuard.ValidateAndNormalizeRelativePath(opts.CatalogRelativePath, opts.MaxPathLength, opts.PrivacySafeDiagnostics);
        if (!zip.EntryExists(normalizedCat))
            return XmlCatalog.Empty;

        try
        {
            using Stream stream = zip.OpenEntryStream(normalizedCat);
            byte[] bytes = ReadStreamBounded(stream, catalogOpts.MaxCatalogBytes, opts.PrivacySafeDiagnostics);
            return XmlCatalog.Parse(bytes, catalogOpts, baseUri: null, key => TryReadZipEntryForCatalog(zip, key, opts, catalogOpts));
        }
        catch (Exception ex) when (ex is XmlCatalogException or XmlZipPackageException or IOException or InvalidDataException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidPackage,
                "S1000D_CSDB_CATALOG_INVALID",
                "Failed to parse OASIS XML Catalog inside ZIP CSDB.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }

    private static ReadOnlyMemory<byte>? TryReadZipEntryForCatalog(XmlZipPackageReader zip, string key, CsdbPackageOptions opts, XmlCatalogOptions catalogOpts)
    {
        string normalized = CsdbPathGuard.ValidateAndNormalizeRelativePath(key, opts.MaxPathLength, opts.PrivacySafeDiagnostics);
        if (!zip.EntryExists(normalized))
            return null;

        try
        {
            using Stream stream = zip.OpenEntryStream(normalized);
            return ReadStreamBounded(stream, catalogOpts.MaxCatalogBytes, opts.PrivacySafeDiagnostics);
        }
        catch (S1000DException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlZipPackageException or IOException or InvalidDataException or InvalidOperationException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidPackage,
                "S1000D_CSDB_CATALOG_INVALID",
                "Failed to read OASIS XML Catalog entry inside ZIP CSDB.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }

    private static XmlCatalog LoadDirectoryCatalog(string canonicalRootWithSep, CsdbPackageOptions opts, XmlCatalogOptions catalogOpts)
    {
        string normalizedCat = CsdbPathGuard.ValidateAndNormalizeRelativePath(opts.CatalogRelativePath, opts.MaxPathLength, opts.PrivacySafeDiagnostics);
        string fullCat = CsdbPathGuard.ResolveContainedDirectoryFile(canonicalRootWithSep, normalizedCat, opts.MaxPathLength, opts.PrivacySafeDiagnostics);
        if (!File.Exists(fullCat))
            return XmlCatalog.Empty;

        try
        {
            return XmlCatalog.LoadFromDirectory(canonicalRootWithSep.TrimEnd(Path.DirectorySeparatorChar), normalizedCat, catalogOpts);
        }
        catch (Exception ex) when (ex is XmlCatalogException or IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidPackage,
                "S1000D_CSDB_CATALOG_INVALID",
                "Failed to load OASIS XML Catalog from CSDB directory.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }

    private const int MaxDirectoryDepth = 32;

    private static void EnumerateContainedFiles(string canonicalRootWithSep, string currentDir, List<string> entries, CsdbPackageOptions opts, int depth)
    {
        if (depth > MaxDirectoryDepth)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_CSDB_MAX_DIR_DEPTH",
                "CSDB directory exceeded maximum allowed nesting depth.",
                opts.PrivacySafeDiagnostics);
        }

        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(currentDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ENUM_FAILED",
                "Failed to enumerate contained CSDB directory.",
                ex,
                opts.PrivacySafeDiagnostics);
        }

        try
        {
            foreach (string entry in children)
            {
                bool isDir = Directory.Exists(entry);
                FileSystemInfo info = isDir ? new DirectoryInfo(entry) : new FileInfo(entry);
                if (info.LinkTarget is not null)
                    continue; // Never follow symlinks inside contained CSDB enumeration.

                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(entry);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }

                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                    continue; // Never follow junctions or reparse points.

                if (isDir)
                {
                    EnumerateContainedFiles(canonicalRootWithSep, entry, entries, opts, depth + 1);
                    continue;
                }

                if (entries.Count >= opts.ZipLimits.MaxEntries)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.LimitExceeded,
                        "S1000D_CSDB_MAX_ENTRIES",
                        "CSDB directory exceeded maximum allowed entry count.",
                        opts.PrivacySafeDiagnostics);
                }

                string rel = Path.GetRelativePath(canonicalRootWithSep, entry).Replace('\\', '/');
                entries.Add(rel);
            }
        }
        catch (S1000DException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ENUM_FAILED",
                "Failed to enumerate contained CSDB directory.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }
}
