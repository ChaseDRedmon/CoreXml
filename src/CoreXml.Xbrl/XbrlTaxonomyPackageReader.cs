using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.Packaging.Zip;

namespace CoreXml.Xbrl;

/// <summary>Describes an entry point declared in <c>META-INF/taxonomyPackage.xml</c>.</summary>
public sealed record XbrlTaxonomyEntryPoint(
    string Name,
    string? Description,
    string? Version,
    IReadOnlyList<string> Documents,
    IReadOnlyList<string> Languages);

/// <summary>Parsed metadata from a Taxonomy Package 1.0 <c>META-INF/taxonomyPackage.xml</c> descriptor.</summary>
public sealed record XbrlTaxonomyPackageMetadata(
    string Identifier,
    string Name,
    string? Description,
    string? Version,
    string? Publisher,
    string? PublisherUrl,
    string? PublicationDate,
    IReadOnlyList<XbrlTaxonomyEntryPoint> EntryPoints);

/// <summary>
/// Hardened, offline-only reader for XBRL Taxonomy Package 1.0 ZIP archives backed by <see cref="XmlZipPackageReader"/>
/// and <see cref="XmlCatalog"/>. Performs zero network I/O.
/// </summary>
public sealed class XbrlTaxonomyPackageReader : IDisposable
{
    private const uint UnixFileTypeMask = 0xF000;
    private const uint UnixSymlinkType = 0xA000;

    private readonly XmlZipPackageReader _zip;
    private readonly XbrlLimits _limits;
    private readonly Dictionary<string, string> _canonicalEntries;
    private readonly Dictionary<string, string> _exactUriMap;
    private readonly Dictionary<string, string> _rewriteUriMap;
    private bool _disposed;

    /// <summary>Gets the unique top-level package root folder name (without trailing slash).</summary>
    public string PackageRoot { get; }

    /// <summary>Gets the parsed Taxonomy Package 1.0 metadata.</summary>
    public XbrlTaxonomyPackageMetadata Metadata { get; }

    /// <summary>Gets the parsed OASIS XML catalog from <c>META-INF/catalog.xml</c>, or <see cref="XmlCatalog.Empty"/> if absent.</summary>
    public XmlCatalog Catalog { get; }

    /// <summary>Gets all validated archive entries exposed by the underlying <see cref="XmlZipPackageReader"/>.</summary>
    public IReadOnlyList<XmlZipEntryInfo> Entries => _zip.Entries;

    private XbrlTaxonomyPackageReader(
        XmlZipPackageReader zip,
        XbrlLimits limits,
        string packageRoot,
        XbrlTaxonomyPackageMetadata metadata,
        XmlCatalog catalog,
        Dictionary<string, string> canonicalEntries,
        Dictionary<string, string> exactUriMap,
        Dictionary<string, string> rewriteUriMap)
    {
        _zip = zip;
        _limits = limits;
        PackageRoot = packageRoot;
        Metadata = metadata;
        Catalog = catalog;
        _canonicalEntries = canonicalEntries;
        _exactUriMap = exactUriMap;
        _rewriteUriMap = rewriteUriMap;
    }

    /// <summary>Opens a Taxonomy Package 1.0 ZIP archive from <paramref name="filePath"/> after symlink/reparse checks.</summary>
    public static XbrlTaxonomyPackageReader OpenFile(string filePath, XbrlLimits? limits = null)
    {
        XbrlGuards.EnsureNotSymlinkPath(filePath);
        FileStream fs;
        try
        {
            fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw XbrlGuards.CreateScrubbed(XbrlFailureKind.InvalidPackage, "CXML_XBRL_OPEN_FAILED", "Failed to open taxonomy package file.");
        }

        try
        {
            return Open(fs, limits, leaveOpen: false);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    /// <summary>Opens a Taxonomy Package 1.0 ZIP archive from <paramref name="stream"/>.</summary>
    public static XbrlTaxonomyPackageReader Open(Stream stream, XbrlLimits? limits = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();

        var zipLimits = new XmlZipPackageLimits
        {
            MaxEntries = effectiveLimits.MaxEntries,
            MaxEntryBytes = effectiveLimits.MaxEntryBytes,
            MaxTotalBytes = effectiveLimits.MaxTotalBytes,
            MaxCompressionRatio = effectiveLimits.MaxCompressionRatio,
            AllowDirectoryEntries = true,
            AllowNestedArchives = false,
        };

        XmlZipPackageReader zip;
        try
        {
            zip = XmlZipPackageReader.Open(stream, zipLimits, leaveOpen);
        }
        catch (XmlZipPackageException ex)
        {
            throw CreateMappedZipException(ex.FailureKind);
        }

        try
        {
            return InitializePackage(zip, effectiveLimits);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    private static XbrlTaxonomyPackageReader InitializePackage(XmlZipPackageReader zip, XbrlLimits limits)
    {
        var canonicalEntries = new Dictionary<string, string>(zip.Entries.Count, StringComparer.Ordinal);
        string? packageRoot = null;

        for (int i = 0; i < zip.Entries.Count; i++)
        {
            XmlZipEntryInfo entry = zip.Entries[i];
            string path = entry.NormalizedPath;

            // Defense-in-depth symlink and path validation beyond XmlZipPackageReader.
            uint unixMode = entry.ExternalAttributes >> 16;
            if ((unixMode & UnixFileTypeMask) == UnixSymlinkType)
            {
                throw new XbrlException(
                    XbrlFailureKind.PathViolation,
                    "CXML_XBRL_ZIP_SYMLINK",
                    "Symlink ZIP entry is prohibited.");
            }

            if (XbrlGuards.HasControlCharacters(path) || path.Contains('\\', StringComparison.Ordinal) || (path.Length > 0 && path[0] == '/'))
            {
                throw new XbrlException(
                    XbrlFailureKind.PathViolation,
                    "CXML_XBRL_ZIP_PATH",
                    "Invalid ZIP entry path.");
            }

            int slash = path.IndexOf('/', StringComparison.Ordinal);
            if (slash <= 0)
            {
                throw new XbrlException(
                    XbrlFailureKind.InvalidPackage,
                    "CXML_XBRL_NO_TOP_DIR",
                    "Taxonomy Package 1.0 requires a single top-level directory; root-level files are prohibited.");
            }

            string topDir = path[..slash];
            if (topDir is "." or "..")
            {
                throw new XbrlException(
                    XbrlFailureKind.PathViolation,
                    "CXML_XBRL_ZIP_TRAVERSAL",
                    "Invalid top-level directory in taxonomy package.");
            }

            if (packageRoot is null)
            {
                packageRoot = topDir;
            }
            else if (!string.Equals(packageRoot, topDir, StringComparison.Ordinal))
            {
                throw new XbrlException(
                    XbrlFailureKind.InvalidPackage,
                    "CXML_XBRL_MULTIPLE_ROOTS",
                    "Taxonomy Package 1.0 requires exactly one top-level directory.");
            }

            if (!canonicalEntries.TryAdd(path, path))
            {
                throw new XbrlException(
                    XbrlFailureKind.DuplicateDefinition,
                    "CXML_XBRL_DUP_ENTRY",
                    "Duplicate ZIP entry in taxonomy package.");
            }
        }

        if (packageRoot is null)
            throw new XbrlException(XbrlFailureKind.InvalidPackage, "CXML_XBRL_EMPTY_PKG", "Taxonomy package archive contains no entries.");

        string metadataEntryPath = packageRoot + "/META-INF/taxonomyPackage.xml";
        if (!canonicalEntries.ContainsKey(metadataEntryPath))
        {
            throw new XbrlException(
                XbrlFailureKind.InvalidPackage,
                "CXML_XBRL_MISSING_METADATA",
                "Taxonomy package is missing META-INF/taxonomyPackage.xml.");
        }

        byte[] metadataBytes = ReadEntryBytesInternal(zip, metadataEntryPath);
        XbrlTaxonomyPackageMetadata metadata = ParseMetadata(metadataBytes, limits, metadataEntryPath);

        string catalogEntryPath = packageRoot + "/META-INF/catalog.xml";
        XmlCatalog catalog = XmlCatalog.Empty;
        var exactUriMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var rewriteUriMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (canonicalEntries.ContainsKey(catalogEntryPath))
        {
            byte[] catalogBytes = ReadEntryBytesInternal(zip, catalogEntryPath);
            XbrlGuards.ThrowIfDtd(catalogBytes, catalogEntryPath);
            string baseUri = "urn:stx:xbrl:pkg/" + catalogEntryPath;
            try
            {
                catalog = XmlCatalog.Parse(
                    catalogBytes,
                    new XmlCatalogOptions
                    {
                        MaxCatalogBytes = Math.Min(limits.MaxEntryBytes, limits.MaxDocumentBytes),
                        PrivacySafeDiagnostics = true,
                    },
                    baseUri);
            }
            catch (XmlCatalogException)
            {
                XbrlGuards.ThrowScrubbed(XbrlFailureKind.InvalidPackage, "CXML_XBRL_INVALID_CATALOG", "Failed to parse taxonomy package catalog.");
            }

            ParseCatalogMappingsForVirtualRewrite(catalogBytes, limits, packageRoot, catalogEntryPath, exactUriMap, rewriteUriMap);
        }

        return new XbrlTaxonomyPackageReader(zip, limits, packageRoot, metadata, catalog, canonicalEntries, exactUriMap, rewriteUriMap);
    }

    private static XbrlTaxonomyPackageMetadata ParseMetadata(ReadOnlySpan<byte> utf8Bytes, XbrlLimits limits, string entryPath)
    {
        using XmlDocument doc = XbrlGuards.ParseDocumentStrict(utf8Bytes, limits, entryPath);
        XmlElementView root = doc.RootElement;
        if (!string.Equals(root.LocalName, "taxonomyPackage", StringComparison.Ordinal) ||
            !string.Equals(root.NamespaceUri, XbrlNamespaces.TaxonomyPackage, StringComparison.Ordinal))
        {
            throw new XbrlException(
                XbrlFailureKind.InvalidPackage,
                "CXML_XBRL_BAD_META_ROOT",
                "Expected tp:taxonomyPackage root in META-INF/taxonomyPackage.xml.");
        }

        string? identifier = null;
        string? name = null;
        string? description = null;
        string? version = null;
        string? publisher = null;
        string? publisherUrl = null;
        string? publicationDate = null;
        bool sawEntryPoints = false;
        var entryPoints = new List<XbrlTaxonomyEntryPoint>();

        foreach (XmlElementView child in root.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, XbrlNamespaces.TaxonomyPackage, StringComparison.Ordinal))
                continue;

            switch (child.LocalName)
            {
                case "identifier":
                    if (identifier is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_IDENTIFIER", "Duplicate tp:identifier element.");
                    identifier = child.GetInnerText().Trim();
                    break;
                case "name":
                    if (name is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_NAME", "Duplicate tp:name element.");
                    name = child.GetInnerText().Trim();
                    break;
                case "description":
                    if (description is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_DESC", "Duplicate tp:description element.");
                    description = child.GetInnerText().Trim();
                    break;
                case "version":
                    if (version is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_VERSION", "Duplicate tp:version element.");
                    version = child.GetInnerText().Trim();
                    break;
                case "publisher":
                    if (publisher is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_PUBLISHER", "Duplicate tp:publisher element.");
                    publisher = child.GetInnerText().Trim();
                    break;
                case "publisherURL":
                    if (publisherUrl is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_PUB_URL", "Duplicate tp:publisherURL element.");
                    publisherUrl = child.GetInnerText().Trim();
                    break;
                case "publicationDate":
                    if (publicationDate is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_PUB_DATE", "Duplicate tp:publicationDate element.");
                    publicationDate = child.GetInnerText().Trim();
                    break;
                case "entryPoints":
                    if (sawEntryPoints)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_ENTRYPOINTS", "Duplicate tp:entryPoints element.");
                    sawEntryPoints = true;
                    ParseEntryPoints(child, entryPoints);
                    break;
            }
        }

        if (string.IsNullOrEmpty(identifier))
            throw new XbrlException(XbrlFailureKind.InvalidPackage, "CXML_XBRL_MISSING_ID", "tp:taxonomyPackage requires tp:identifier.");
        if (string.IsNullOrEmpty(name))
            throw new XbrlException(XbrlFailureKind.InvalidPackage, "CXML_XBRL_MISSING_NAME", "tp:taxonomyPackage requires tp:name.");

        return new XbrlTaxonomyPackageMetadata(identifier, name, description, version, publisher, publisherUrl, publicationDate, entryPoints);
    }

    private static void ParseEntryPoints(XmlElementView entryPointsElem, List<XbrlTaxonomyEntryPoint> output)
    {
        foreach (XmlElementView ep in entryPointsElem.EnumerateElements("entryPoint", XbrlNamespaces.TaxonomyPackage))
        {
            string? epName = null;
            string? epDesc = null;
            string? epVersion = null;
            var docs = new List<string>();
            var langs = new List<string>();

            bool sawLanguages = false;

            foreach (XmlElementView child in ep.EnumerateElements())
            {
                if (!string.Equals(child.NamespaceUri, XbrlNamespaces.TaxonomyPackage, StringComparison.Ordinal))
                    continue;

                switch (child.LocalName)
                {
                    case "name":
                        if (epName is not null)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_EP_NAME", "Duplicate tp:name inside tp:entryPoint.");
                        epName = child.GetInnerText().Trim();
                        break;
                    case "description":
                        if (epDesc is not null)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_EP_DESC", "Duplicate tp:description inside tp:entryPoint.");
                        epDesc = child.GetInnerText().Trim();
                        break;
                    case "version":
                        if (epVersion is not null)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_EP_VER", "Duplicate tp:version inside tp:entryPoint.");
                        epVersion = child.GetInnerText().Trim();
                        break;
                    case "entryPointDocument":
                        string? href = child.GetAttribute("href");
                        if (string.IsNullOrWhiteSpace(href))
                            throw new XbrlException(XbrlFailureKind.InvalidPackage, "CXML_XBRL_EMPTY_EP_HREF", "tp:entryPointDocument requires non-empty href.");
                        if (XbrlGuards.HasControlCharacters(href))
                            throw new XbrlException(XbrlFailureKind.PathViolation, "CXML_XBRL_CTRL_CHAR", "Entry point href contains control characters.");
                        docs.Add(href.Trim());
                        break;
                    case "languages":
                        if (sawLanguages)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_EP_LANGS", "Duplicate tp:languages inside tp:entryPoint.");
                        sawLanguages = true;
                        foreach (XmlElementView lang in child.EnumerateElements("language", XbrlNamespaces.TaxonomyPackage))
                            langs.Add(lang.GetInnerText().Trim());
                        break;
                }
            }

            if (string.IsNullOrEmpty(epName))
                throw new XbrlException(XbrlFailureKind.InvalidPackage, "CXML_XBRL_MISSING_EP_NAME", "tp:entryPoint requires tp:name.");

            output.Add(new XbrlTaxonomyEntryPoint(epName, epDesc, epVersion, docs, langs));
        }
    }

    private static void ParseCatalogMappingsForVirtualRewrite(
        ReadOnlySpan<byte> catalogBytes,
        XbrlLimits limits,
        string packageRoot,
        string catalogEntryPath,
        Dictionary<string, string> exactUriMap,
        Dictionary<string, string> rewriteUriMap)
    {
        using XmlDocument doc = XbrlGuards.ParseDocumentStrict(catalogBytes, limits, catalogEntryPath);
        string metaInfDir = packageRoot + "/META-INF";
        string requiredPrefix = packageRoot + "/";
        ParseCatalogContainer(doc.RootElement, metaInfDir, requiredPrefix, exactUriMap, rewriteUriMap);
    }

    private static void ParseCatalogContainer(
        XmlElementView container,
        string currentBaseDir,
        string requiredPrefix,
        Dictionary<string, string> exactUriMap,
        Dictionary<string, string> rewriteUriMap)
    {
        string? containerBase = container.GetAttribute("base", XbrlNamespaces.Xml);
        string effectiveBaseDir = currentBaseDir;
        if (!string.IsNullOrWhiteSpace(containerBase))
        {
            if (XbrlGuards.IsRemoteOrUncUri(containerBase))
                throw new XbrlException(XbrlFailureKind.RemoteReferenceProhibited, "CXML_XBRL_CATALOG_BASE_REMOTE", "Catalog xml:base cannot reference a remote or absolute URI.");
            effectiveBaseDir = XbrlGuards.NormalizeRelativePackagePath(containerBase.TrimEnd('/'), currentBaseDir);
            XbrlGuards.EnsureContainedWithinPrefix(effectiveBaseDir + "/", requiredPrefix);
        }

        foreach (XmlElementView child in container.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, XbrlNamespaces.Catalog, StringComparison.Ordinal))
                continue;

            if (string.Equals(child.LocalName, "group", StringComparison.Ordinal))
            {
                ParseCatalogContainer(child, effectiveBaseDir, requiredPrefix, exactUriMap, rewriteUriMap);
            }
            else if (string.Equals(child.LocalName, "rewriteURI", StringComparison.Ordinal))
            {
                string? start = child.GetAttribute("uriStartString");
                string? prefix = child.GetAttribute("rewritePrefix");
                if (string.IsNullOrEmpty(start) || string.IsNullOrEmpty(prefix))
                    continue;
                if (XbrlGuards.IsRemoteOrUncUri(prefix))
                    throw new XbrlException(XbrlFailureKind.RemoteReferenceProhibited, "CXML_XBRL_CATALOG_REMOTE", "Catalog rewritePrefix cannot reference a remote or absolute URI.");
                if (!rewriteUriMap.TryAdd(start, ResolveCatalogTarget(prefix, effectiveBaseDir, requiredPrefix)))
                    throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_REWRITE", "Duplicate catalog rewriteURI mapping.");
            }
            else if (string.Equals(child.LocalName, "uri", StringComparison.Ordinal))
            {
                string? name = child.GetAttribute("name");
                string? uri = child.GetAttribute("uri");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(uri))
                    continue;
                if (XbrlGuards.IsRemoteOrUncUri(uri))
                    throw new XbrlException(XbrlFailureKind.RemoteReferenceProhibited, "CXML_XBRL_CATALOG_REMOTE", "Catalog uri target cannot reference a remote or absolute URI.");
                if (!exactUriMap.TryAdd(name, ResolveCatalogTarget(uri, effectiveBaseDir, requiredPrefix)))
                    throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_URI_MAP", "Duplicate catalog uri mapping.");
            }
        }
    }

    private static string ResolveCatalogTarget(string rawTarget, string metaInfDir, string requiredPrefix)
    {
        bool trailingSlash = rawTarget.Length > 0 && rawTarget[^1] == '/';
        string normalized = XbrlGuards.NormalizeRelativePackagePath(rawTarget, metaInfDir);
        XbrlGuards.EnsureContainedWithinPrefix(normalized, requiredPrefix);
        return trailingSlash && (normalized.Length == 0 || normalized[^1] != '/') ? normalized + "/" : normalized;
    }

    /// <summary>Creates an offline virtual-container <see cref="CatalogRestrictedResolver"/> backed strictly by this ZIP package.</summary>
    public CatalogRestrictedResolver CreateCatalogResolver(XmlCatalogOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new CatalogRestrictedResolver(Catalog, ResolveVirtualResource, options);
    }

    /// <summary>Attempts to resolve a logical URI or package-relative path strictly inside this ZIP archive and return its bytes.</summary>
    public bool TryResolveResource(string logicalOrRelativeUri, out string resolvedEntryPath, out byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        resolvedEntryPath = string.Empty;
        bytes = [];

        if (string.IsNullOrWhiteSpace(logicalOrRelativeUri) || XbrlGuards.HasControlCharacters(logicalOrRelativeUri))
            return false;

        // 1. Exact or longest-prefix catalog rewrite mapped inside package root.
        if (TryMapViaCatalog(logicalOrRelativeUri, out string mappedPath))
        {
            if (_canonicalEntries.ContainsKey(mappedPath))
            {
                resolvedEntryPath = mappedPath;
                bytes = ReadEntryBytesInternal(_zip, mappedPath);
                return true;
            }

            return false;
        }

        // 2. Reject any unmapped remote/UNC/drive URI fail-closed.
        if (XbrlGuards.IsRemoteOrUncUri(logicalOrRelativeUri))
            return false;

        // 3. Relative path strictly within package root.
        string candidate = XbrlGuards.NormalizeRelativePackagePath(logicalOrRelativeUri, baseDirectory: string.Empty);
        if (!candidate.StartsWith(PackageRoot + "/", StringComparison.Ordinal))
            candidate = XbrlGuards.NormalizeRelativePackagePath(logicalOrRelativeUri, PackageRoot);

        XbrlGuards.EnsureContainedWithinPrefix(candidate, PackageRoot);
        if (_canonicalEntries.ContainsKey(candidate))
        {
            resolvedEntryPath = candidate;
            bytes = ReadEntryBytesInternal(_zip, candidate);
            return true;
        }

        return false;
    }

    internal bool TryMapViaCatalog(string logicalUri, out string mappedPackagePath)
    {
        mappedPackagePath = string.Empty;

        // Exact <uri> mapping only — never prefix-matches unrelated URIs such as a.xsd.extra.
        if (_exactUriMap.TryGetValue(logicalUri, out string? exact))
        {
            mappedPackagePath = exact.TrimEnd('/');
            return mappedPackagePath.Length > 0;
        }

        // Longest <rewriteURI> prefix match.
        string? bestKey = null;
        string? bestPrefix = null;
        foreach (KeyValuePair<string, string> kv in _rewriteUriMap)
        {
            if (logicalUri.StartsWith(kv.Key, StringComparison.Ordinal))
            {
                if (bestKey is null || kv.Key.Length > bestKey.Length)
                {
                    bestKey = kv.Key;
                    bestPrefix = kv.Value;
                }
            }
        }

        if (bestKey is not null && bestPrefix is not null)
        {
            string suffix = logicalUri[bestKey.Length..];
            if (XbrlGuards.HasControlCharacters(suffix))
                throw new XbrlException(XbrlFailureKind.PathViolation, "CXML_XBRL_CTRL_CHAR", "Mapped URI suffix contains control characters.");

            if (suffix.Length == 0)
            {
                string candidateExact = bestPrefix.TrimEnd('/');
                if (_canonicalEntries.ContainsKey(candidateExact))
                {
                    mappedPackagePath = candidateExact;
                    return true;
                }
                return false;
            }

            // When uriStartString omits a trailing slash (e.g., "http://example.invalid/tax"),
            // strip exactly one leading slash from suffix (e.g., "/entry.xsd" -> "entry.xsd") while rejecting "//".
            if (suffix.Length > 0 && suffix[0] == '/' && (bestKey.Length == 0 || bestKey[^1] != '/'))
            {
                if (suffix.Length > 1 && suffix[1] == '/')
                    return false;
                suffix = suffix[1..];
                if (suffix.Length == 0)
                    return false;
            }

            string combined = XbrlGuards.NormalizeRelativePackagePath(suffix, bestPrefix.TrimEnd('/'));
            XbrlGuards.EnsureContainedWithinPrefix(combined, PackageRoot);
            mappedPackagePath = combined;
            return true;
        }

        return false;
    }

    private ReadOnlyMemory<byte>? ResolveVirtualResource(string virtualKey)
    {
        if (TryResolveVirtualKey(virtualKey, out byte[] bytes))
            return bytes;
        return null;
    }

    private bool TryResolveVirtualKey(string virtualKey, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(virtualKey) || XbrlGuards.HasControlCharacters(virtualKey))
            return false;

        string key = virtualKey.TrimStart('/');
        if (key.StartsWith("urn:stx:xbrl:pkg/", StringComparison.Ordinal))
            key = key["urn:stx:xbrl:pkg/".Length..];

        if (XbrlGuards.IsRemoteOrUncUri(key) || key.Contains('\\', StringComparison.Ordinal))
            return false;

        // Resolve relative catalog targets against META-INF when XmlCatalog returns raw relative paths.
        if (_canonicalEntries.ContainsKey(key))
        {
            bytes = ReadEntryBytesInternal(_zip, key);
            return true;
        }

        try
        {
            string metaRelative = XbrlGuards.NormalizeRelativePackagePath(key, PackageRoot + "/META-INF");
            if (metaRelative.StartsWith(PackageRoot + "/", StringComparison.Ordinal) && _canonicalEntries.ContainsKey(metaRelative))
            {
                bytes = ReadEntryBytesInternal(_zip, metaRelative);
                return true;
            }
        }
        catch (XbrlException)
        {
            return false;
        }

        return false;
    }

    /// <summary>Reads the raw bytes of a validated entry strictly inside <see cref="PackageRoot"/>.</summary>
    public byte[] ReadEntryBytes(string entryPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = XbrlGuards.NormalizeRelativePackagePath(entryPath, baseDirectory: string.Empty);
        if (!normalized.StartsWith(PackageRoot + "/", StringComparison.Ordinal))
            normalized = XbrlGuards.NormalizeRelativePackagePath(entryPath, PackageRoot);
        XbrlGuards.EnsureContainedWithinPrefix(normalized, PackageRoot);
        return ReadEntryBytesInternal(_zip, normalized);
    }

    /// <summary>Parses a validated XML entry inside the package into an <see cref="XmlDocument"/> with DTD/XXE refused.</summary>
    public XmlDocument ReadXmlDocument(string entryPath)
    {
        byte[] bytes = ReadEntryBytes(entryPath);
        return XbrlGuards.ParseDocumentStrict(bytes, _limits, entryPath);
    }

    private static byte[] ReadEntryBytesInternal(XmlZipPackageReader zip, string normalizedPath)
    {
        try
        {
            return zip.ReadEntryBytes(normalizedPath);
        }
        catch (XmlZipPackageException ex)
        {
            throw CreateMappedZipException(ex.FailureKind);
        }
    }

    private static XbrlException CreateMappedZipException(XmlZipPackageFailureKind failureKind)
    {
        XbrlFailureKind kind = failureKind switch
        {
            XmlZipPackageFailureKind.InvalidPath or XmlZipPackageFailureKind.SymlinkEntry => XbrlFailureKind.PathViolation,
            XmlZipPackageFailureKind.DuplicateEntry or XmlZipPackageFailureKind.CaseCollision => XbrlFailureKind.DuplicateDefinition,
            XmlZipPackageFailureKind.CompressionRatioExceeded or XmlZipPackageFailureKind.MaxEntriesExceeded or XmlZipPackageFailureKind.MaxEntryBytesExceeded or XmlZipPackageFailureKind.MaxTotalBytesExceeded => XbrlFailureKind.LimitExceeded,
            _ => XbrlFailureKind.InvalidPackage,
        };
        return XbrlGuards.CreateScrubbed(kind, $"CXML_XBRL_ZIP_{failureKind}", "Taxonomy package ZIP validation failed.");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _zip.Dispose();
        }
    }
}
