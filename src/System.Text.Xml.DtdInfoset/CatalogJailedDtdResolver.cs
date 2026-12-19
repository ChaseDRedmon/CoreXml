using System.Collections.ObjectModel;
using System.Globalization;

namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Fail-closed, catalog-jailed <see cref="IXmlExternalResourceResolver"/> supporting an OASIS XML Catalogs 1.1
/// subset (<c>public</c>, <c>system</c>, <c>rewriteSystem</c>, <c>delegatePublic</c>, <c>delegateSystem</c>,
/// <c>nextCatalog</c>, and <c>group</c> with <c>prefer</c> / <c>xml:base</c>).
/// </summary>
/// <remarks>
/// Filesystem resolution verifies every path segment and symlink target against the canonicalized jail root
/// before opening a bounded read-only <see cref="FileStream"/>. Pure-BCL path checks cannot replace OS-level
/// <c>openat2</c>/<c>O_NOFOLLOW</c> confinement against concurrent filesystem mutation by an untrusted local process.
/// Network URI schemes, UNC paths, <c>..</c> traversal, NUL characters, oversized resources, and unmapped
/// identifiers are rejected with zero fallback to the ambient filesystem or <c>System.Xml.XmlUrlResolver</c>.
/// </remarks>
public sealed class CatalogJailedDtdResolver : IXmlExternalResourceResolver
{
    private const string OasisCatalogNamespace = "urn:oasis:names:tc:entity:xmlns:xml:catalog";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string VirtualJailUriPrefix = "urn:stx:catalog-jail:";
    private const int MaxSymlinkHops = 16;
    private const long DefaultMaxFileResourceBytes = 64L * 1024 * 1024;

    private readonly string? _canonicalJailRoot;
    private readonly bool _redactFilePaths;
    private readonly bool _hasExplicitMappings;
    private readonly CatalogNode? _rootCatalog;
    private readonly ReadOnlyDictionary<string, ReadOnlyMemory<byte>>? _inMemoryResources;
    private readonly Dictionary<string, string>? _directSystemMappings;
    private readonly Dictionary<string, string>? _directPublicMappings;
    private readonly long _maxFileResourceBytes;

    private CatalogJailedDtdResolver(
        string? canonicalJailRoot,
        bool redactFilePaths,
        bool hasExplicitMappings,
        CatalogNode? rootCatalog,
        ReadOnlyDictionary<string, ReadOnlyMemory<byte>>? inMemoryResources,
        Dictionary<string, string>? directSystemMappings,
        Dictionary<string, string>? directPublicMappings,
        long maxFileResourceBytes)
    {
        _canonicalJailRoot = canonicalJailRoot;
        _redactFilePaths = redactFilePaths;
        _hasExplicitMappings = hasExplicitMappings;
        _rootCatalog = rootCatalog;
        _inMemoryResources = inMemoryResources;
        _directSystemMappings = directSystemMappings;
        _directPublicMappings = directPublicMappings;
        _maxFileResourceBytes = maxFileResourceBytes;
    }

    /// <summary>
    /// Creates a resolver backed by an OASIS XML Catalog 1.1 file jailed inside <paramref name="jailRootDirectory"/>.
    /// </summary>
    public static CatalogJailedDtdResolver FromCatalogFile(
        string jailRootDirectory,
        string catalogRelativePath,
        DtdCatalogLimits? limits = null,
        bool redactFilePaths = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(jailRootDirectory);
        ArgumentException.ThrowIfNullOrEmpty(catalogRelativePath);
        limits ??= DtdCatalogLimits.Default;

        string canonicalJail = CanonicalizeJailRoot(jailRootDirectory, redactFilePaths);
        string normalizedCatalogRel = NormalizeRelativePath(catalogRelativePath, redactFilePaths, "catalog path");
        var loader = new CatalogLoader(limits, canonicalJail, inMemoryResources: null, redactFilePaths);
        CatalogNode root = loader.LoadCatalog(normalizedCatalogRel, depth: 0);

        return new CatalogJailedDtdResolver(
            canonicalJail,
            redactFilePaths,
            hasExplicitMappings: true,
            root,
            inMemoryResources: null,
            directSystemMappings: null,
            directPublicMappings: null,
            maxFileResourceBytes: DefaultMaxFileResourceBytes);
    }

    /// <summary>
    /// Creates a resolver jailed inside <paramref name="jailRootDirectory"/>.
    /// When <paramref name="systemMappings"/> or <paramref name="publicMappings"/> is supplied (even if empty),
    /// only mapped identifiers resolve and unmapped identifiers fail closed.
    /// When both are <see langword="null"/>, only safe relative file paths existing inside the jail resolve.
    /// </summary>
    public static CatalogJailedDtdResolver FromDirectory(
        string jailRootDirectory,
        IEnumerable<KeyValuePair<string, string>>? systemMappings = null,
        IEnumerable<KeyValuePair<string, string>>? publicMappings = null,
        bool redactFilePaths = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(jailRootDirectory);
        string canonicalJail = CanonicalizeJailRoot(jailRootDirectory, redactFilePaths);

        bool hasExplicit = systemMappings is not null || publicMappings is not null;
        Dictionary<string, string>? sysMap = null;
        Dictionary<string, string>? pubMap = null;

        if (systemMappings is not null)
        {
            sysMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in systemMappings)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('\0', StringComparison.Ordinal))
                {
                    throw new ArgumentException("System mapping key cannot be null, empty, or contain NUL characters.", nameof(systemMappings));
                }

                string normalizedTarget = NormalizeRelativePath(pair.Value, redactFilePaths, "system mapping target");
                if (!sysMap.TryAdd(pair.Key, normalizedTarget))
                {
                    throw new ArgumentException($"Duplicate system mapping key '{pair.Key}'.", nameof(systemMappings));
                }
            }
        }

        if (publicMappings is not null)
        {
            pubMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in publicMappings)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('\0', StringComparison.Ordinal))
                {
                    throw new ArgumentException("Public mapping key cannot be null, empty, or contain NUL characters.", nameof(publicMappings));
                }

                string normalizedTarget = NormalizeRelativePath(pair.Value, redactFilePaths, "public mapping target");
                string normalizedKey = NormalizePublicId(pair.Key);
                if (!pubMap.TryAdd(normalizedKey, normalizedTarget))
                {
                    throw new ArgumentException($"Duplicate normalized public mapping key '{normalizedKey}'.", nameof(publicMappings));
                }
            }
        }

        return new CatalogJailedDtdResolver(
            canonicalJail,
            redactFilePaths,
            hasExplicit,
            rootCatalog: null,
            inMemoryResources: null,
            sysMap,
            pubMap,
            maxFileResourceBytes: DefaultMaxFileResourceBytes);
    }

    /// <summary>
    /// Creates an in-memory resolver backed by an OASIS XML Catalog 1.1 document and a dictionary of
    /// jail-relative UTF-8 resources (zero filesystem or network access).
    /// </summary>
    public static CatalogJailedDtdResolver FromInMemoryCatalog(
        ReadOnlySpan<byte> catalogUtf8Xml,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> resources,
        DtdCatalogLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        limits ??= DtdCatalogLimits.Default;

        if (catalogUtf8Xml.Length > limits.MaxCatalogBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"XML catalog exceeds the configured limit of {limits.MaxCatalogBytes} bytes."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        var normalizedResources = new Dictionary<string, ReadOnlyMemory<byte>>(resources.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, ReadOnlyMemory<byte>> pair in resources)
        {
            string normalizedKey = NormalizeRelativePath(pair.Key, redactFilePaths: true, "in-memory catalog resource key");
            if (!normalizedResources.TryAdd(normalizedKey, pair.Value))
            {
                throw new ArgumentException($"Duplicate normalized catalog resource key '{normalizedKey}'.", nameof(resources));
            }
        }

        var roResources = new ReadOnlyDictionary<string, ReadOnlyMemory<byte>>(normalizedResources);
        var loader = new CatalogLoader(limits, canonicalJail: null, roResources, redactFilePaths: true);
        CatalogNode root = loader.LoadInMemoryRoot(catalogUtf8Xml);

        return new CatalogJailedDtdResolver(
            canonicalJailRoot: null,
            redactFilePaths: true,
            hasExplicitMappings: true,
            root,
            roResources,
            directSystemMappings: null,
            directPublicMappings: null,
            maxFileResourceBytes: DefaultMaxFileResourceBytes);
    }

    /// <inheritdoc />
    public XmlExternalResource? Resolve(XmlExternalResourceRequest request) =>
        ResolveCore(request, trailingEntities: null, neRefPeName: null);

    internal XmlExternalResource? ResolveWithTrailingEntities(
        XmlExternalResourceRequest request,
        DtdNamedEntityTable trailingEntities,
        string neRefPeName) =>
        ResolveCore(request, trailingEntities, neRefPeName);

    private XmlExternalResource? ResolveCore(
        XmlExternalResourceRequest request,
        DtdNamedEntityTable? trailingEntities,
        string? neRefPeName)
    {
        ArgumentNullException.ThrowIfNull(request);

        string systemId = request.SystemId;
        string? publicId = request.PublicId;

        if (systemId.Contains('\0', StringComparison.Ordinal) ||
            (publicId is not null && publicId.Contains('\0', StringComparison.Ordinal)))
        {
            throw new XmlProcessingException("External XML identifier contains a disallowed NUL character.");
        }

        string? normalizedPublicId = string.IsNullOrEmpty(publicId) ? null : NormalizePublicId(publicId);
        string? resolvedRelativeTarget;

        if (_rootCatalog is not null)
        {
            resolvedRelativeTarget = ResolveFromCatalog(_rootCatalog, systemId, normalizedPublicId);
            if (resolvedRelativeTarget is null)
            {
                RejectDangerousUnmappedSystemId(systemId);
                return null;
            }
        }
        else if (_hasExplicitMappings)
        {
            resolvedRelativeTarget = ResolveFromDirectMappings(systemId, normalizedPublicId);
            if (resolvedRelativeTarget is null)
            {
                RejectDangerousUnmappedSystemId(systemId);
                return null;
            }
        }
        else
        {
            // Directory mode without explicit mappings: accept only safe relative paths inside jail.
            string candidate = CombineWithVirtualBase(request.BaseUri, systemId);
            resolvedRelativeTarget = NormalizeRelativePath(candidate, _redactFilePaths, "external DTD system identifier");
        }

        string normalizedTarget = NormalizeRelativePath(resolvedRelativeTarget, _redactFilePaths, "catalog target path");
        string virtualUri = VirtualJailUriPrefix + normalizedTarget;

        if (_inMemoryResources is not null)
        {
            if (!_inMemoryResources.TryGetValue(normalizedTarget, out ReadOnlyMemory<byte> bytes))
            {
                return null;
            }

            if (trailingEntities is { Count: > 0 })
            {
                return XmlExternalResource.FromStream(
                    NamedEntityAugmentingResolver.CreateAppendedStream(bytes, trailingEntities, neRefPeName ?? string.Empty),
                    virtualUri,
                    leaveOpen: false);
            }

            return XmlExternalResource.FromBytes(bytes, virtualUri);
        }

        return OpenJailedFileResource(normalizedTarget, virtualUri, trailingEntities, neRefPeName);
    }

    private string? ResolveFromDirectMappings(string systemId, string? normalizedPublicId)
    {
        if (systemId.Length != 0 && _directSystemMappings is not null &&
            _directSystemMappings.TryGetValue(systemId, out string? sysTarget))
        {
            return sysTarget;
        }

        if (normalizedPublicId is not null && _directPublicMappings is not null &&
            _directPublicMappings.TryGetValue(normalizedPublicId, out string? pubTarget))
        {
            return pubTarget;
        }

        return null;
    }

    private static string? ResolveFromCatalog(CatalogNode root, string systemId, string? normalizedPublicId)
    {
        var activeStack = new HashSet<CatalogNode>(ReferenceEqualityComparer.Instance);
        var memoMisses = new HashSet<(CatalogNode Node, string SystemId, string? PublicId)>();
        return ResolveFromCatalogCore(root, systemId, normalizedPublicId, activeStack, memoMisses);
    }

    private static string? ResolveFromCatalogCore(
        CatalogNode catalog,
        string systemId,
        string? normalizedPublicId,
        HashSet<CatalogNode> activeStack,
        HashSet<(CatalogNode Node, string SystemId, string? PublicId)> memoMisses)
    {
        var memoKey = (catalog, systemId, normalizedPublicId);
        if (memoMisses.Contains(memoKey) || !activeStack.Add(catalog))
        {
            return null;
        }

        try
        {
            bool hasSystemId = systemId.Length != 0;
            bool delegatedMatched = false;

            // OASIS XML Catalogs 1.1 §7.1.2: system -> rewriteSystem -> delegateSystem
            if (hasSystemId)
            {
                if (catalog.SystemEntries.TryGetValue(systemId, out string? systemTarget))
                {
                    return systemTarget;
                }

                string? bestRewriteTarget = null;
                int bestRewriteLength = -1;
                foreach (RewriteEntry entry in catalog.RewriteSystemEntries)
                {
                    if (systemId.StartsWith(entry.StartString, StringComparison.Ordinal) &&
                        entry.StartString.Length > bestRewriteLength)
                    {
                        bestRewriteLength = entry.StartString.Length;
                        bestRewriteTarget = entry.RewritePrefix + systemId[entry.StartString.Length..];
                    }
                }

                if (bestRewriteTarget is not null)
                {
                    return bestRewriteTarget;
                }

                List<DelegateEntry>? matchingSysDelegates = GetMatchingDelegates(catalog.DelegateSystemEntries, systemId);
                if (matchingSysDelegates is not null)
                {
                    delegatedMatched = true;
                    foreach (DelegateEntry del in matchingSysDelegates)
                    {
                        string? delegated = ResolveFromCatalogCore(del.TargetCatalog, systemId, normalizedPublicId: null, activeStack, memoMisses);
                        if (delegated is not null)
                        {
                            return delegated;
                        }
                    }
                }
            }

            // OASIS XML Catalogs 1.1 §7.1.2: public -> delegatePublic (filtered by prefer when systemId is present)
            if (normalizedPublicId is not null)
            {
                if (catalog.PublicEntries.TryGetValue(normalizedPublicId, out PublicEntry pubEntry) &&
                    (!hasSystemId || pubEntry.Prefer == DtdCatalogPrefer.Public))
                {
                    return pubEntry.Target;
                }

                List<DelegateEntry>? matchingPubDelegates = GetMatchingDelegates(catalog.DelegatePublicEntries, normalizedPublicId, hasSystemId);
                if (matchingPubDelegates is not null)
                {
                    delegatedMatched = true;
                    foreach (DelegateEntry del in matchingPubDelegates)
                    {
                        string? delegated = ResolveFromCatalogCore(del.TargetCatalog, systemId: string.Empty, normalizedPublicId, activeStack, memoMisses);
                        if (delegated is not null)
                        {
                            return delegated;
                        }
                    }
                }
            }

            if (!delegatedMatched)
            {
                foreach (CatalogNode next in catalog.NextCatalogs)
                {
                    string? nextResult = ResolveFromCatalogCore(next, systemId, normalizedPublicId, activeStack, memoMisses);
                    if (nextResult is not null)
                    {
                        return nextResult;
                    }
                }
            }

            memoMisses.Add(memoKey);
            return null;
        }
        finally
        {
            activeStack.Remove(catalog);
        }
    }

    private static List<DelegateEntry>? GetMatchingDelegates(
        List<DelegateEntry> entries,
        string identifier,
        bool requirePreferPublic = false)
    {
        List<DelegateEntry>? matches = null;
        foreach (DelegateEntry entry in entries)
        {
            if (requirePreferPublic && entry.Prefer != DtdCatalogPrefer.Public)
            {
                continue;
            }

            if (identifier.StartsWith(entry.StartString, StringComparison.Ordinal))
            {
                (matches ??= []).Add(entry);
            }
        }

        if (matches is { Count: > 1 })
        {
            matches.Sort(static (a, b) => b.StartString.Length.CompareTo(a.StartString.Length));
        }

        return matches;
    }

    private XmlExternalResource? OpenJailedFileResource(
        string normalizedRelativePath,
        string virtualUri,
        DtdNamedEntityTable? trailingEntities,
        string? neRefPeName)
    {
        string? resolvedPath = ResolveSafeExistingFilePath(_canonicalJailRoot!, normalizedRelativePath, _redactFilePaths);
        if (resolvedPath is null)
        {
            return null;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(resolvedPath);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw CreatePathError("Refusing to open symlink or reparse point inside DTD jail.", resolvedPath, _redactFilePaths);
            }

            var fileInfo = new FileInfo(resolvedPath);
            if (fileInfo.Length > _maxFileResourceBytes)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"External DTD resource exceeds the maximum permitted file size of {_maxFileResourceBytes} bytes."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }

            var stream = new FileStream(
                resolvedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            Stream bounded = new BoundedReadStream(stream, _maxFileResourceBytes);
            if (trailingEntities is { Count: > 0 })
            {
                bounded = NamedEntityAugmentingResolver.CreateAppendedStream(bounded, trailingEntities, neRefPeName ?? string.Empty);
            }

            return XmlExternalResource.FromStream(bounded, virtualUri, leaveOpen: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw CreatePathError(
                "Unable to open external DTD resource inside jail root.",
                resolvedPath,
                _redactFilePaths);
        }
    }

    private static void RejectDangerousUnmappedSystemId(string systemId)
    {
        string trimmed = systemId.TrimStart();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (HasUriScheme(trimmed))
        {
            throw CreateSecurityError($"External DTD URI scheme in '{trimmed}' is prohibited.");
        }

        if (IsUncOrRootedPath(trimmed))
        {
            throw CreateSecurityError("Absolute or UNC external DTD path is prohibited.");
        }

        if (ContainsParentTraversal(trimmed))
        {
            throw CreateSecurityError("Path traversal ('..') in external DTD identifier is prohibited.");
        }
    }

    private static XmlProcessingException CreateSecurityError(string message) =>
        new(message, XmlProcessingFailureKind.Unspecified);

    private static XmlProcessingException CreatePathError(string redactedMessage, string? rawPath, bool redactFilePaths) =>
        new(redactFilePaths || string.IsNullOrEmpty(rawPath)
            ? redactedMessage
            : $"{redactedMessage} Path: '{rawPath}'.");

    private static string CanonicalizeJailRoot(string jailRootDirectory, bool redactFilePaths)
    {
        if (jailRootDirectory.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Jail root directory cannot contain NUL characters.", nameof(jailRootDirectory));
        }

        string fullPath = StripTrailingSeparators(Path.GetFullPath(jailRootDirectory));
        if (!Directory.Exists(fullPath))
        {
            throw CreatePathError("DTD jail root directory does not exist.", fullPath, redactFilePaths);
        }

        string resolvedRoot = ResolveExistingPathNoEscape(fullPath, jailLimit: null, redactFilePaths);
        return StripTrailingSeparators(resolvedRoot);
    }

    private static string? ResolveSafeExistingFilePath(string canonicalJail, string normalizedRelativePath, bool redactFilePaths)
    {
        string[] segments = normalizedRelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        string current = canonicalJail;
        int remainingHops = MaxSymlinkHops;
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment is "." or "..")
            {
                throw CreatePathError("Path traversal is not permitted inside DTD jail.", normalizedRelativePath, redactFilePaths);
            }

            string candidate = Path.Combine(current, segment);
            if (!IsPathInsideJail(canonicalJail, candidate))
            {
                throw CreatePathError("External DTD path escapes the configured jail root.", candidate, redactFilePaths);
            }

            current = FollowLinksWithinJail(candidate, canonicalJail, redactFilePaths, ref remainingHops, out bool exists);
            if (!exists)
            {
                return null;
            }
        }

        if (!IsPathInsideJail(canonicalJail, current))
        {
            throw CreatePathError("Resolved external DTD path escapes the configured jail root.", current, redactFilePaths);
        }

        return File.Exists(current) ? current : null;
    }

    private static string ResolveExistingPathNoEscape(string fullPath, string? jailLimit, bool redactFilePaths)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            throw CreatePathError("Path has no valid filesystem root.", fullPath, redactFilePaths);
        }

        string remainder = fullPath[root.Length..];
        string[] segments = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        int remainingHops = MaxSymlinkHops;
        for (int i = 0; i < segments.Length; i++)
        {
            string candidate = Path.Combine(current, segments[i]);
            current = FollowLinksWithinJail(candidate, jailLimit, redactFilePaths, ref remainingHops, out bool exists);
            if (!exists)
            {
                throw CreatePathError("Required DTD jail directory segment does not exist.", candidate, redactFilePaths);
            }
        }

        return current;
    }

    private static string FollowLinksWithinJail(
        string path,
        string? canonicalJail,
        bool redactFilePaths,
        ref int remainingHops,
        out bool exists)
    {
        string current = path;
        while (true)
        {
            if (canonicalJail is not null && !IsPathInsideJail(canonicalJail, current))
            {
                throw CreatePathError("Symlink or path escapes the configured DTD jail root.", current, redactFilePaths);
            }

            FileSystemInfo? info = GetFileSystemInfoIfExists(current);
            if (info is null)
            {
                exists = false;
                return current;
            }

            string? linkTarget = info.LinkTarget;
            if (linkTarget is null)
            {
                exists = true;
                return StripTrailingSeparators(Path.GetFullPath(current));
            }

            if (remainingHops <= 0)
            {
                throw CreatePathError("Symlink chain exceeded maximum allowed hops inside DTD jail.", current, redactFilePaths);
            }

            remainingHops--;

            string baseDir = Path.GetDirectoryName(current) ?? Path.GetPathRoot(current) ?? string.Empty;
            string nextFull = Path.IsPathFullyQualified(linkTarget)
                ? Path.GetFullPath(linkTarget)
                : Path.GetFullPath(Path.Combine(baseDir, linkTarget));

            if (canonicalJail is not null && !IsPathInsideJail(canonicalJail, nextFull))
            {
                throw CreatePathError("Symlink resolves outside the configured DTD jail root.", nextFull, redactFilePaths);
            }

            // Re-walk intermediate segments of the link target when confined to a jail so chained parent symlinks cannot escape.
            if (canonicalJail is not null)
            {
                string jailRelative = Path.GetRelativePath(canonicalJail, nextFull);
                if (string.Equals(jailRelative, ".", StringComparison.Ordinal) ||
                    string.Equals(jailRelative, "..", StringComparison.Ordinal) ||
                    jailRelative.StartsWith("../", StringComparison.Ordinal) ||
                    jailRelative.StartsWith("..\\", StringComparison.Ordinal))
                {
                    throw CreatePathError("Symlink resolves outside the configured DTD jail root.", nextFull, redactFilePaths);
                }

                string[] targetSegments = jailRelative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                string walked = canonicalJail;
                for (int s = 0; s < targetSegments.Length; s++)
                {
                    walked = Path.Combine(walked, targetSegments[s]);
                    if (!IsPathInsideJail(canonicalJail, walked))
                    {
                        throw CreatePathError("Symlink target segment escapes the configured DTD jail root.", walked, redactFilePaths);
                    }

                    if (s < targetSegments.Length - 1)
                    {
                        FileSystemInfo? parentInfo = GetFileSystemInfoIfExists(walked);
                        if (parentInfo?.LinkTarget is not null)
                        {
                            walked = FollowLinksWithinJail(walked, canonicalJail, redactFilePaths, ref remainingHops, out bool parentExists);
                            if (!parentExists)
                            {
                                exists = false;
                                return walked;
                            }
                        }
                    }
                }

                current = walked;
            }
            else
            {
                current = nextFull;
            }
        }
    }

    private static FileSystemInfo? GetFileSystemInfoIfExists(string path)
    {
        var fileInfo = new FileInfo(path);
        if (fileInfo.Exists || fileInfo.LinkTarget is not null)
        {
            return fileInfo;
        }

        var dirInfo = new DirectoryInfo(path);
        if (dirInfo.Exists || dirInfo.LinkTarget is not null)
        {
            return dirInfo;
        }

        return null;
    }

    private static bool IsPathInsideJail(string canonicalJail, string candidatePath)
    {
        string normalizedJail = StripTrailingSeparators(canonicalJail);
        string normalizedCandidate = StripTrailingSeparators(Path.GetFullPath(candidatePath));
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (EndsWithDirectorySeparator(normalizedJail))
        {
            return normalizedCandidate.StartsWith(normalizedJail, comparison);
        }

        if (normalizedCandidate.Length <= normalizedJail.Length ||
            !normalizedCandidate.StartsWith(normalizedJail, comparison))
        {
            return false;
        }

        char boundary = normalizedCandidate[normalizedJail.Length];
        return boundary == Path.DirectorySeparatorChar || boundary == Path.AltDirectorySeparatorChar;
    }

    private static string StripTrailingSeparators(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return path;
        }

        int end = path.Length;
        while (end > root.Length && (path[end - 1] == Path.DirectorySeparatorChar || path[end - 1] == Path.AltDirectorySeparatorChar))
        {
            end--;
        }

        return end == path.Length ? path : path[..end];
    }

    private static bool EndsWithDirectorySeparator(string path) =>
        path.Length > 0 && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar);

    private static string CombineWithVirtualBase(string baseUri, string relativeSystemId)
    {
        if (relativeSystemId.Contains('\0', StringComparison.Ordinal))
        {
            throw new XmlProcessingException("External XML identifier contains a disallowed NUL character.");
        }

        if (HasUriScheme(relativeSystemId) || IsUncOrRootedPath(relativeSystemId) || ContainsParentTraversal(relativeSystemId))
        {
            return relativeSystemId;
        }

        if (baseUri.StartsWith(VirtualJailUriPrefix, StringComparison.Ordinal))
        {
            string baseRel = baseUri[VirtualJailUriPrefix.Length..];
            int lastSlash = baseRel.AsSpan().LastIndexOf('/');
            if (lastSlash >= 0)
            {
                return string.Concat(baseRel.AsSpan(0, lastSlash + 1), relativeSystemId);
            }
        }

        return relativeSystemId;
    }

    private static string NormalizeRelativePath(string rawPath, bool redactFilePaths, string description)
    {
        if (string.IsNullOrEmpty(rawPath))
        {
            throw CreatePathError($"Empty {description} is not permitted.", rawPath, redactFilePaths);
        }

        if (rawPath.Contains('\0', StringComparison.Ordinal))
        {
            throw CreatePathError($"NUL character in {description} is not permitted.", rawPath, redactFilePaths);
        }

        if (HasUriScheme(rawPath))
        {
            throw CreatePathError($"URI scheme in {description} is prohibited.", rawPath, redactFilePaths);
        }

        if (IsUncOrRootedPath(rawPath))
        {
            throw CreatePathError($"Absolute or UNC path in {description} is prohibited.", rawPath, redactFilePaths);
        }

        string slashNormalized = rawPath.Replace('\\', '/');
        string[] rawSegments = slashNormalized.Split('/');
        var parts = new List<string>(rawSegments.Length);
        for (int i = 0; i < rawSegments.Length; i++)
        {
            string segment = rawSegments[i];
            if (segment.Length == 0 || string.Equals(segment, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                throw CreatePathError($"Path traversal ('..') in {description} is prohibited.", rawPath, redactFilePaths);
            }

            parts.Add(segment);
        }

        if (parts.Count == 0)
        {
            throw CreatePathError($"Empty normalized {description} is not permitted.", rawPath, redactFilePaths);
        }

        return string.Join('/', parts);
    }

    private static string NormalizeBaseDirectory(string? baseValue, string parentBase, bool redactFilePaths)
    {
        if (string.IsNullOrEmpty(baseValue))
        {
            return parentBase;
        }

        if (baseValue.Contains('\0', StringComparison.Ordinal))
        {
            throw CreatePathError("NUL character in catalog xml:base is not permitted.", baseValue, redactFilePaths);
        }

        if (HasUriScheme(baseValue) || IsUncOrRootedPath(baseValue))
        {
            throw CreatePathError("Absolute, UNC, or scheme-qualified xml:base is prohibited in catalog.", baseValue, redactFilePaths);
        }

        string combined = parentBase.Length == 0 ? baseValue : $"{parentBase}/{baseValue}";
        string normalized = NormalizeRelativePath(combined, redactFilePaths, "catalog xml:base");
        return normalized;
    }

    private static string CombineCatalogTarget(string baseDir, string target, bool redactFilePaths)
    {
        if (target.Contains('\0', StringComparison.Ordinal))
        {
            throw CreatePathError("NUL character in catalog target is not permitted.", target, redactFilePaths);
        }

        if (HasUriScheme(target) || IsUncOrRootedPath(target))
        {
            throw CreatePathError("Absolute, UNC, or scheme-qualified target is prohibited in catalog.", target, redactFilePaths);
        }

        string combined = baseDir.Length == 0 ? target : $"{baseDir}/{target}";
        return NormalizeRelativePath(combined, redactFilePaths, "catalog target");
    }

    private static string CombineRewritePrefix(string baseDir, string prefix, bool redactFilePaths)
    {
        if (prefix.Contains('\0', StringComparison.Ordinal))
        {
            throw CreatePathError("NUL character in catalog rewritePrefix is not permitted.", prefix, redactFilePaths);
        }

        if (HasUriScheme(prefix) || IsUncOrRootedPath(prefix) || ContainsParentTraversal(prefix))
        {
            throw CreatePathError("Disallowed catalog rewritePrefix.", prefix, redactFilePaths);
        }

        string slashPrefix = prefix.Replace('\\', '/');
        if (baseDir.Length == 0)
        {
            return slashPrefix;
        }

        return $"{baseDir}/{slashPrefix}";
    }

    private static string GetParentDirectory(string normalizedRelativePath)
    {
        int slash = normalizedRelativePath.AsSpan().LastIndexOf('/');
        return slash < 0 ? string.Empty : normalizedRelativePath[..slash];
    }

    private static bool HasUriScheme(string value)
    {
        // Match RFC 3986 scheme syntax: ALPHA *( ALPHA / DIGIT / "+" / "-" / "." ) ":"
        if (value.Length < 2 || !char.IsAsciiLetter(value[0]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c == ':')
            {
                return true;
            }

            if (c is '/' or '\\')
            {
                return false;
            }

            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsUncOrRootedPath(string value) =>
        value.Length > 0 && (value[0] is '/' or '\\' || Path.IsPathRooted(value));

    private static bool ContainsParentTraversal(string value)
    {
        string[] segments = value.Split(['/', '\\']);
        for (int i = 0; i < segments.Length; i++)
        {
            if (string.Equals(segments[i], "..", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizePublicId(string publicId)
    {
        var sb = new StringBuilder(publicId.Length);
        bool pendingSpace = false;
        foreach (char c in publicId)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (sb.Length > 0)
                {
                    pendingSpace = true;
                }
            }
            else
            {
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }

                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private readonly record struct PublicEntry(string Target, DtdCatalogPrefer Prefer);
    private readonly record struct RewriteEntry(string StartString, string RewritePrefix);
    private readonly record struct DelegateEntry(string StartString, CatalogNode TargetCatalog, DtdCatalogPrefer Prefer);

    private sealed class CatalogNode
    {
        public Dictionary<string, string> SystemEntries { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, PublicEntry> PublicEntries { get; } = new(StringComparer.Ordinal);
        public List<RewriteEntry> RewriteSystemEntries { get; } = [];
        public List<DelegateEntry> DelegateSystemEntries { get; } = [];
        public List<DelegateEntry> DelegatePublicEntries { get; } = [];
        public List<CatalogNode> NextCatalogs { get; } = [];
    }

    private sealed class CatalogLoader(
        DtdCatalogLimits limits,
        string? canonicalJail,
        ReadOnlyDictionary<string, ReadOnlyMemory<byte>>? inMemoryResources,
        bool redactFilePaths)
    {
        private const string RootInMemoryKey = "__stx_root_catalog__";

        private readonly Dictionary<string, CatalogNode> _loaded = new(StringComparer.Ordinal);
        private readonly HashSet<string> _activeStack = new(StringComparer.Ordinal);
        private int _totalEntries;
        private int _loadedDocuments;

        public CatalogNode LoadInMemoryRoot(ReadOnlySpan<byte> catalogUtf8Xml)
        {
            _loadedDocuments++;
            if (_loadedDocuments > limits.MaxCatalogDocuments)
            {
                throw new XmlProcessingException("XML catalog document limit exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            }

            _activeStack.Add(RootInMemoryKey);
            try
            {
                using var ms = new MemoryStream(catalogUtf8Xml.ToArray(), writable: false);
                CatalogNode node = ParseCatalogStream(ms, baseDir: string.Empty, depth: 0);
                _loaded[RootInMemoryKey] = node;
                return node;
            }
            finally
            {
                _activeStack.Remove(RootInMemoryKey);
            }
        }

        public CatalogNode LoadCatalog(string normalizedRelativePath, int depth)
        {
            if (depth > limits.MaxCatalogDepth)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"XML catalog nesting depth exceeds the limit of {limits.MaxCatalogDepth}."),
                    XmlProcessingFailureKind.MaxDepthExceeded);
            }

            if (_activeStack.Contains(normalizedRelativePath))
            {
                throw new XmlProcessingException($"Cyclic XML catalog reference detected for '{normalizedRelativePath}'.");
            }

            if (_loaded.TryGetValue(normalizedRelativePath, out CatalogNode? existing))
            {
                return existing;
            }

            _loadedDocuments++;
            if (_loadedDocuments > limits.MaxCatalogDocuments)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"XML catalog document count exceeds the limit of {limits.MaxCatalogDocuments}."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }

            _activeStack.Add(normalizedRelativePath);
            try
            {
                string baseDir = GetParentDirectory(normalizedRelativePath);
                CatalogNode node;
                if (inMemoryResources is not null)
                {
                    if (!inMemoryResources.TryGetValue(normalizedRelativePath, out ReadOnlyMemory<byte> bytes))
                    {
                        throw new XmlProcessingException($"Referenced XML catalog '{normalizedRelativePath}' was not found in the in-memory resource map.");
                    }

                    if (bytes.Length > limits.MaxCatalogBytes)
                    {
                        throw new XmlProcessingException(
                            string.Create(CultureInfo.InvariantCulture, $"XML catalog exceeds the configured limit of {limits.MaxCatalogBytes} bytes."),
                            XmlProcessingFailureKind.MaxSizeExceeded);
                    }

                    using var ms = new MemoryStream(bytes.ToArray(), writable: false);
                    node = ParseCatalogStream(ms, baseDir, depth);
                }
                else
                {
                    string? resolvedPath = ResolveSafeExistingFilePath(canonicalJail!, normalizedRelativePath, redactFilePaths);
                    if (resolvedPath is null)
                    {
                        throw CreatePathError($"XML catalog '{normalizedRelativePath}' was not found inside the jail root.", normalizedRelativePath, redactFilePaths);
                    }

                    try
                    {
                        FileAttributes attrs = File.GetAttributes(resolvedPath);
                        if (attrs.HasFlag(FileAttributes.ReparsePoint))
                        {
                            throw CreatePathError("Refusing to load symlink or reparse point as XML catalog.", resolvedPath, redactFilePaths);
                        }

                        var info = new FileInfo(resolvedPath);
                        if (info.Length > limits.MaxCatalogBytes)
                        {
                            throw new XmlProcessingException(
                                string.Create(CultureInfo.InvariantCulture, $"XML catalog exceeds the configured limit of {limits.MaxCatalogBytes} bytes."),
                                XmlProcessingFailureKind.MaxSizeExceeded);
                        }

                        using var fs = new FileStream(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        using var bounded = new BoundedReadStream(fs, limits.MaxCatalogBytes);
                        node = ParseCatalogStream(bounded, baseDir, depth);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw CreatePathError("Unable to open XML catalog inside jail root.", resolvedPath, redactFilePaths);
                    }
                }

                _loaded[normalizedRelativePath] = node;
                return node;
            }
            finally
            {
                _activeStack.Remove(normalizedRelativePath);
            }
        }

        private CatalogNode ParseCatalogStream(Stream stream, string baseDir, int depth)
        {
            var readerOptions = new XmlSerializerOptions
            {
                AllowDtd = false,
                ExternalDtdResolver = null,
                MaxCharactersInDocument = limits.MaxCatalogBytes,
                MaxDepth = Math.Max(32, limits.MaxCatalogDepth + 16),
            };

            var catalog = new CatalogNode();
            var scopeStack = new Stack<(DtdCatalogPrefer Prefer, string BaseDir, bool IsCatalogOrGroup)>();
            bool seenRoot = false;

            using CoreXmlReader reader = readerOptions.CreateReader(stream);
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.EndElement)
                {
                    if (scopeStack.Count > 0)
                    {
                        scopeStack.Pop();
                    }

                    continue;
                }

                if (reader.NodeType != CoreXmlNodeType.Element)
                {
                    continue;
                }

                if (!string.Equals(reader.NamespaceURI, OasisCatalogNamespace, StringComparison.Ordinal))
                {
                    throw new XmlProcessingException(
                        $"XML catalog contains element '{reader.LocalName}' outside namespace '{OasisCatalogNamespace}'.");
                }

                if (!seenRoot)
                {
                    if (!string.Equals(reader.LocalName, "catalog", StringComparison.Ordinal))
                    {
                        throw new XmlProcessingException("XML catalog root element must be 'catalog'.");
                    }

                    seenRoot = true;
                    DtdCatalogPrefer rootPrefer = ParsePrefer(reader.GetAttribute("prefer"), DtdCatalogPrefer.Public);
                    string rootBase = NormalizeBaseDirectory(reader.GetAttribute("base", XmlNamespace), baseDir, redactFilePaths);
                    if (!reader.IsEmptyElement)
                    {
                        scopeStack.Push((rootPrefer, rootBase, true));
                    }

                    continue;
                }

                if (scopeStack.Count == 0)
                {
                    throw new XmlProcessingException("Unexpected XML catalog element outside <catalog>.");
                }

                (DtdCatalogPrefer currentPrefer, string currentBase, bool isContainer) = scopeStack.Peek();
                if (!isContainer)
                {
                    throw new XmlProcessingException($"Unexpected child element '{reader.LocalName}' inside a non-container XML catalog entry.");
                }

                switch (reader.LocalName)
                {
                    case "group":
                        if (depth + scopeStack.Count > limits.MaxCatalogDepth)
                        {
                            throw new XmlProcessingException(
                                string.Create(CultureInfo.InvariantCulture, $"XML catalog nesting depth exceeds the limit of {limits.MaxCatalogDepth}."),
                                XmlProcessingFailureKind.MaxDepthExceeded);
                        }

                        DtdCatalogPrefer groupPrefer = ParsePrefer(reader.GetAttribute("prefer"), currentPrefer);
                        string groupBase = NormalizeBaseDirectory(reader.GetAttribute("base", XmlNamespace), currentBase, redactFilePaths);
                        if (!reader.IsEmptyElement)
                        {
                            scopeStack.Push((groupPrefer, groupBase, true));
                        }

                        break;

                    case "public":
                        CountEntry();
                        string pubId = RequireAttribute(reader, "publicId");
                        string pubUri = RequireAttribute(reader, "uri");
                        string pubTarget = CombineCatalogTarget(currentBase, pubUri, redactFilePaths);
                        catalog.PublicEntries.TryAdd(NormalizePublicId(pubId), new PublicEntry(pubTarget, currentPrefer));
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    case "system":
                        CountEntry();
                        string sysId = RequireAttribute(reader, "systemId");
                        string sysUri = RequireAttribute(reader, "uri");
                        string sysTarget = CombineCatalogTarget(currentBase, sysUri, redactFilePaths);
                        catalog.SystemEntries.TryAdd(sysId, sysTarget);
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    case "rewriteSystem":
                        CountEntry();
                        string sysStart = RequireAttribute(reader, "systemIdStartString");
                        string rewritePrefix = RequireAttribute(reader, "rewritePrefix");
                        string combinedPrefix = CombineRewritePrefix(currentBase, rewritePrefix, redactFilePaths);
                        catalog.RewriteSystemEntries.Add(new RewriteEntry(sysStart, combinedPrefix));
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    case "delegateSystem":
                        CountEntry();
                        string delSysStart = RequireAttribute(reader, "systemIdStartString");
                        string delSysCatalog = RequireAttribute(reader, "catalog");
                        string delSysRel = CombineCatalogTarget(currentBase, delSysCatalog, redactFilePaths);
                        CatalogNode delSysNode = LoadCatalog(delSysRel, depth + 1);
                        catalog.DelegateSystemEntries.Add(new DelegateEntry(delSysStart, delSysNode, currentPrefer));
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    case "delegatePublic":
                        CountEntry();
                        string delPubStart = NormalizePublicId(RequireAttribute(reader, "publicIdStartString"));
                        string delPubCatalog = RequireAttribute(reader, "catalog");
                        string delPubRel = CombineCatalogTarget(currentBase, delPubCatalog, redactFilePaths);
                        CatalogNode delPubNode = LoadCatalog(delPubRel, depth + 1);
                        catalog.DelegatePublicEntries.Add(new DelegateEntry(delPubStart, delPubNode, currentPrefer));
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    case "nextCatalog":
                        CountEntry();
                        string nextCatalog = RequireAttribute(reader, "catalog");
                        string nextRel = CombineCatalogTarget(currentBase, nextCatalog, redactFilePaths);
                        CatalogNode nextNode = LoadCatalog(nextRel, depth + 1);
                        catalog.NextCatalogs.Add(nextNode);
                        PushNonContainer(scopeStack, reader, currentPrefer, currentBase);
                        break;

                    default:
                        throw new XmlProcessingException($"Unsupported OASIS XML Catalog element '{reader.LocalName}'.");
                }
            }

            if (!seenRoot)
            {
                throw new XmlProcessingException("XML catalog document is empty.");
            }

            return catalog;
        }

        private static void PushNonContainer(
            Stack<(DtdCatalogPrefer Prefer, string BaseDir, bool IsCatalogOrGroup)> stack,
            CoreXmlReader reader,
            DtdCatalogPrefer prefer,
            string baseDir)
        {
            if (!reader.IsEmptyElement)
            {
                stack.Push((prefer, baseDir, false));
            }
        }

        private void CountEntry()
        {
            _totalEntries++;
            if (_totalEntries > limits.MaxCatalogEntries)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"XML catalog entry count exceeds the limit of {limits.MaxCatalogEntries}."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
        }

        private static string RequireAttribute(CoreXmlReader reader, string name)
        {
            string? value = reader.GetAttribute(name);
            if (value is null || value.Contains('\0', StringComparison.Ordinal))
            {
                throw new XmlProcessingException($"XML catalog element '{reader.LocalName}' requires a valid '{name}' attribute.");
            }

            return value;
        }

        private static DtdCatalogPrefer ParsePrefer(string? value, DtdCatalogPrefer inherited) =>
            value switch
            {
                null => inherited,
                "public" => DtdCatalogPrefer.Public,
                "system" => DtdCatalogPrefer.System,
                _ => throw new XmlProcessingException($"Invalid XML catalog prefer value '{value}'. Expected 'public' or 'system'."),
            };
    }

    private sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _totalRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            AccountRead(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            AccountRead(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            AccountRead(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            AccountRead(read);
            return read;
        }

        private void AccountRead(int read)
        {
            if (read <= 0)
            {
                return;
            }

            _totalRead += read;
            if (_totalRead > maxBytes)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"External DTD resource stream exceeded the maximum size of {maxBytes} bytes."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
