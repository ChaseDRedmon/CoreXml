using System.Collections.ObjectModel;
using CoreXml.Catalogs;
using System.Text;

namespace CoreXml.DtdInfoset;

/// <summary>
/// Fail-closed, catalog-jailed <see cref="IXmlExternalResourceResolver"/> delegating OASIS XML Catalogs 1.1
/// parsing, lookup, cycle/depth enforcement, and filesystem symlink containment to
/// <see cref="CatalogExternalResourceResolver"/> and <see cref="CoreXml.Catalogs"/>.
/// </summary>
/// <remarks>
/// Filesystem resolution verifies every path segment and symlink target against the canonicalized jail root
/// via <see cref="CatalogRestrictedResolver"/>. Pure-BCL path checks cannot replace OS-level
/// <c>openat2</c>/<c>O_NOFOLLOW</c> confinement against concurrent filesystem mutation by an untrusted local process.
/// Network URI schemes, UNC paths, <c>..</c> traversal, NUL characters, oversized resources, and unmapped
/// identifiers are rejected with zero fallback to the ambient filesystem or <c>System.Xml.XmlUrlResolver</c>.
/// </remarks>
public sealed class CatalogJailedDtdResolver : IXmlExternalResourceResolver
{
    private const string VirtualJailUriPrefix = "urn:stx:catalog-jail:";

    private readonly CatalogExternalResourceResolver _resolver;
    private readonly bool _hasExplicitMappings;

    private CatalogJailedDtdResolver(
        CatalogExternalResourceResolver resolver,
        bool hasExplicitMappings)
    {
        _resolver = resolver;
        _hasExplicitMappings = hasExplicitMappings;
    }

    /// <summary>Gets the underlying <see cref="CatalogExternalResourceResolver"/>.</summary>
    public CatalogExternalResourceResolver Resolver => _resolver;

    /// <summary>Creates a resolver wrapping an existing <see cref="CatalogExternalResourceResolver"/>.</summary>
    public static CatalogJailedDtdResolver FromCatalog(CatalogExternalResourceResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return new CatalogJailedDtdResolver(resolver, hasExplicitMappings: true);
    }

    /// <summary>
    /// Creates a filesystem-restricted resolver backed by a compiled <see cref="XmlCatalog"/> jailed inside
    /// <paramref name="jailRootDirectory"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="redactFilePaths"/> defaults to <see langword="true"/> so host paths are omitted from
    /// diagnostics even when <paramref name="options"/> is supplied; pass <see langword="false"/> to allow host
    /// paths in diagnostics unless <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>.
    /// </remarks>
    public static CatalogJailedDtdResolver FromCatalog(
        XmlCatalog catalog,
        string jailRootDirectory,
        XmlCatalogOptions? options = null,
        bool redactFilePaths = true)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrEmpty(jailRootDirectory);
        XmlCatalogOptions effective = CreateEffectiveOptions(options, redactFilePaths);
        return new CatalogJailedDtdResolver(
            new CatalogExternalResourceResolver(catalog, jailRootDirectory, effective),
            hasExplicitMappings: true);
    }

    /// <summary>
    /// Creates a virtual-container resolver backed by a compiled <see cref="XmlCatalog"/> and caller-supplied
    /// <paramref name="resourceProvider"/> (zero filesystem or network access).
    /// </summary>
    public static CatalogJailedDtdResolver FromCatalog(
        XmlCatalog catalog,
        Func<string, ReadOnlyMemory<byte>?> resourceProvider,
        XmlCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(resourceProvider);
        XmlCatalogOptions effective = CreateEffectiveOptions(options, redactFilePaths: options?.PrivacySafeDiagnostics ?? true);
        return new CatalogJailedDtdResolver(
            new CatalogExternalResourceResolver(catalog, resourceProvider, effective),
            hasExplicitMappings: true);
    }

    /// <summary>
    /// Creates a resolver backed by an OASIS XML Catalog 1.1 file jailed inside <paramref name="jailRootDirectory"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="redactFilePaths"/> defaults to <see langword="true"/> so host paths are omitted from
    /// diagnostics even when <paramref name="options"/> is supplied; pass <see langword="false"/> to allow host
    /// paths in diagnostics unless <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>.
    /// </remarks>
    public static CatalogJailedDtdResolver FromCatalogFile(
        string jailRootDirectory,
        string catalogRelativePath = "catalog.xml",
        XmlCatalogOptions? options = null,
        bool redactFilePaths = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(jailRootDirectory);
        ArgumentException.ThrowIfNullOrEmpty(catalogRelativePath);

        XmlCatalogOptions effective = CreateEffectiveOptions(options, redactFilePaths);
        XmlCatalog catalog = XmlCatalog.LoadFromDirectory(jailRootDirectory, catalogRelativePath, effective);
        return new CatalogJailedDtdResolver(
            new CatalogExternalResourceResolver(catalog, jailRootDirectory, effective),
            hasExplicitMappings: true);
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
        XmlCatalogOptions? options = null,
        bool redactFilePaths = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(jailRootDirectory);

        XmlCatalogOptions effective = CreateEffectiveOptions(options, redactFilePaths);
        if (systemMappings is null && publicMappings is null)
        {
            return new CatalogJailedDtdResolver(
                new CatalogExternalResourceResolver(XmlCatalog.Empty, jailRootDirectory, effective),
                hasExplicitMappings: false);
        }

        byte[] catalogUtf8 = SynthesizeCatalogUtf8(systemMappings, publicMappings, effective);
        XmlCatalog catalog = XmlCatalog.Parse(catalogUtf8, effective);
        return new CatalogJailedDtdResolver(
            new CatalogExternalResourceResolver(catalog, jailRootDirectory, effective),
            hasExplicitMappings: true);
    }

    /// <summary>
    /// Creates an in-memory resolver backed by an OASIS XML Catalog 1.1 document and a dictionary of
    /// jail-relative UTF-8 resources (zero filesystem or network access).
    /// </summary>
    public static CatalogJailedDtdResolver FromInMemoryCatalog(
        ReadOnlySpan<byte> catalogUtf8Xml,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> resources,
        XmlCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(resources);

        XmlCatalogOptions effective = CreateEffectiveOptions(options, redactFilePaths: options?.PrivacySafeDiagnostics ?? true);
        var normalizedResources = new Dictionary<string, ReadOnlyMemory<byte>>(resources.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, ReadOnlyMemory<byte>> pair in resources)
        {
            string normalizedKey = NormalizeRelativePath(pair.Key, "in-memory catalog resource key");
            if (!normalizedResources.TryAdd(normalizedKey, pair.Value))
            {
                throw new ArgumentException($"Duplicate normalized catalog resource key '{normalizedKey}'.", nameof(resources));
            }
        }

        var readOnlyResources = new ReadOnlyDictionary<string, ReadOnlyMemory<byte>>(normalizedResources);
        ReadOnlyMemory<byte>? LookupResource(string key)
        {
            if (readOnlyResources.TryGetValue(key, out ReadOnlyMemory<byte> value))
            {
                return value;
            }

            return null;
        }

        XmlCatalog catalog = XmlCatalog.Parse(catalogUtf8Xml, effective, baseUri: null, LookupResource);
        return new CatalogJailedDtdResolver(
            new CatalogExternalResourceResolver(catalog, LookupResource, effective),
            hasExplicitMappings: true);
    }

    /// <inheritdoc />
    public XmlExternalResource? Resolve(XmlExternalResourceRequest request) =>
        ResolveCore(request, trailingEntities: null, neRefPeName: null);

    /// <inheritdoc />
    public ValueTask<XmlExternalResource?> ResolveAsync(
        XmlExternalResourceRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<XmlExternalResource?>(Resolve(request));
    }

    internal XmlExternalResource? ResolveWithTrailingEntities(
        XmlExternalResourceRequest request,
        DtdNamedEntityTable trailingEntities,
        string neRefPeName) =>
        ResolveCore(request, trailingEntities, neRefPeName);

    internal static CatalogResolutionStatus ResolveCatalogBytes(
        CatalogExternalResourceResolver catalogResolver,
        XmlExternalResourceRequest request,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        string systemId = ResolveCandidateSystemId(request.BaseUri, request.SystemId);
        CatalogRestrictedResolver restricted = catalogResolver.Resolver;

        CatalogResolutionStatus status = restricted.ResolveExternalBytes(request.PublicId, systemId, out bytes, out resolvedUri);
        if (status != CatalogResolutionStatus.NotMapped)
        {
            return status;
        }

        if (!string.Equals(systemId, request.SystemId, StringComparison.Ordinal))
        {
            status = restricted.ResolveExternalBytes(request.PublicId, request.SystemId, out bytes, out resolvedUri);
            if (status != CatalogResolutionStatus.NotMapped)
            {
                return status;
            }
        }

        bytes = default;
        resolvedUri = null;
        return CatalogResolutionStatus.NotMapped;
    }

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
            throw new XmlCatalogException(
                "External XML identifier contains a disallowed NUL character.",
                XmlCatalogFailureKind.InvalidUri);
        }

        if (_hasExplicitMappings)
        {
            CatalogResolutionStatus status = ResolveCatalogBytes(_resolver, request, out ReadOnlyMemory<byte> bytes, out string? resolvedUri);
            if (status == CatalogResolutionStatus.Resolved)
            {
                return WrapResource(bytes, resolvedUri!, trailingEntities, neRefPeName);
            }

            if (status == CatalogResolutionStatus.MappedNotFound)
            {
                return null;
            }

            RejectDangerousUnmappedSystemId(systemId, _resolver.Resolver.Options.PrivacySafeDiagnostics);
            return null;
        }

        // Direct directory mode (no explicit mappings): accept only safe relative paths inside jail.
        string candidate = CombineDirectRelativePath(request.BaseUri, systemId);
        string normalized = NormalizeRelativePath(candidate, "external DTD system identifier");
        try
        {
            ReadOnlyMemory<byte> bytes = _resolver.Resolver.ResolveResource(normalized);
            return WrapResource(bytes, normalized, trailingEntities, neRefPeName);
        }
        catch (XmlCatalogException ex) when (ex.FailureKind == XmlCatalogFailureKind.ResourceNotFound)
        {
            return null;
        }
    }

    private static XmlExternalResource WrapResource(
        ReadOnlyMemory<byte> bytes,
        string resolvedUri,
        DtdNamedEntityTable? trailingEntities,
        string? neRefPeName)
    {
        if (trailingEntities is { Count: > 0 })
        {
            return XmlExternalResource.FromStream(
                NamedEntityAugmentingResolver.CreateAppendedStream(bytes, trailingEntities, neRefPeName ?? string.Empty),
                resolvedUri,
                leaveOpen: false);
        }

        return XmlExternalResource.FromBytes(bytes, resolvedUri);
    }

    private static XmlCatalogOptions CreateEffectiveOptions(XmlCatalogOptions? options, bool redactFilePaths) =>
        new()
        {
            MaxCatalogBytes = options?.MaxCatalogBytes ?? 4L * 1024 * 1024,
            MaxEntries = options?.MaxEntries ?? 100_000,
            MaxDelegationDepth = options?.MaxDelegationDepth ?? 16,
            MaxNextCatalogDepth = options?.MaxNextCatalogDepth ?? 16,
            DefaultPrefer = options?.DefaultPrefer ?? XmlCatalogPrefer.Public,
            PrivacySafeDiagnostics = redactFilePaths || (options?.PrivacySafeDiagnostics ?? false),
        };

    private static byte[] SynthesizeCatalogUtf8(
        IEnumerable<KeyValuePair<string, string>>? systemMappings,
        IEnumerable<KeyValuePair<string, string>>? publicMappings,
        XmlCatalogOptions options)
    {
        int maxBytes = (int)Math.Min(options.MaxCatalogBytes, Array.MaxLength);
        using var bufferWriter = new XmlPooledBufferWriter(
            initialCapacity: Math.Min(4096, Math.Max(maxBytes, 1)),
            zeroBuffersOnDispose: true,
            maxBytes: maxBytes);

        try
        {
            var writerOptions = new XmlWriterOptions
            {
                NamespaceMode = true,
                MaxDepth = 8,
                MaxAttributes = 16,
                MaxNameLength = 64,
                MaxDocumentBytes = maxBytes,
            };

            using var writer = new Utf8XmlWriter(bufferWriter, writerOptions);
            writer.StartElement("catalog");
            writer.Attribute("xmlns", XmlCatalog.CatalogNamespace);
            writer.Attribute("prefer", options.DefaultPrefer == XmlCatalogPrefer.System ? "system" : "public");

            if (systemMappings is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> pair in systemMappings)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('\0', StringComparison.Ordinal))
                    {
                        throw new ArgumentException("System mapping key cannot be null, empty, or contain NUL characters.", nameof(systemMappings));
                    }

                    if (!XmlName.IsValidXmlChars(pair.Key.AsSpan(), XmlVersion.Xml10))
                    {
                        throw new XmlCatalogException(
                            "System mapping key contains invalid XML characters.",
                            XmlCatalogFailureKind.SyntaxError);
                    }

                    string target = NormalizeRelativePath(pair.Value, "system mapping target");
                    if (!seen.Add(pair.Key))
                    {
                        throw new ArgumentException($"Duplicate system mapping key '{pair.Key}'.", nameof(systemMappings));
                    }

                    writer.StartElement("system");
                    writer.Attribute("systemId", pair.Key);
                    writer.Attribute("uri", target);
                    writer.EndElement();
                }
            }

            if (publicMappings is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> pair in publicMappings)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('\0', StringComparison.Ordinal))
                    {
                        throw new ArgumentException("Public mapping key cannot be null, empty, or contain NUL characters.", nameof(publicMappings));
                    }

                    if (!XmlName.IsValidXmlChars(pair.Key.AsSpan(), XmlVersion.Xml10))
                    {
                        throw new XmlCatalogException(
                            "Public mapping key contains invalid XML characters.",
                            XmlCatalogFailureKind.SyntaxError);
                    }

                    string target = NormalizeRelativePath(pair.Value, "public mapping target");
                    string normalizedKey = NormalizePublicId(pair.Key);
                    if (!seen.Add(normalizedKey))
                    {
                        throw new ArgumentException($"Duplicate normalized public mapping key '{normalizedKey}'.", nameof(publicMappings));
                    }

                    writer.StartElement("public");
                    writer.Attribute("publicId", normalizedKey);
                    writer.Attribute("uri", target);
                    writer.EndElement();
                }
            }

            writer.EndElement();
            writer.Complete();
            return bufferWriter.ToArray();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new XmlCatalogException(
                "Synthesized XML catalog exceeds MaxCatalogBytes.",
                XmlCatalogFailureKind.LimitExceeded,
                innerException: options.PrivacySafeDiagnostics ? null : ex);
        }
        catch (XmlProcessingException ex)
        {
            throw new XmlCatalogException(
                options.PrivacySafeDiagnostics
                    ? "Synthesized XML catalog contains invalid XML characters."
                    : $"Synthesized XML catalog contains invalid XML characters: {ex.Message}",
                XmlCatalogFailureKind.SyntaxError,
                innerException: options.PrivacySafeDiagnostics ? null : ex);
        }
    }

    private static string ResolveCandidateSystemId(string baseUri, string systemId)
    {
        if (string.IsNullOrEmpty(systemId) || string.IsNullOrEmpty(baseUri))
        {
            return systemId;
        }

        string trimmed = systemId.TrimStart();
        if (trimmed.Length == 0 ||
            HasUriScheme(trimmed) ||
            IsUncPath(trimmed) ||
            IsRootedPath(trimmed) ||
            ContainsParentTraversal(trimmed))
        {
            return systemId;
        }

        int lastSlash = baseUri.AsSpan().LastIndexOfAny('/', '\\');
        if (lastSlash < 0)
        {
            return systemId;
        }

        return string.Concat(baseUri.AsSpan(0, lastSlash + 1), systemId);
    }

    private static string CombineDirectRelativePath(string baseUri, string relativeSystemId)
    {
        string trimmed = relativeSystemId.TrimStart();
        if (trimmed.Length == 0 ||
            HasUriScheme(trimmed) ||
            IsUncPath(trimmed) ||
            IsRootedPath(trimmed) ||
            ContainsParentTraversal(trimmed))
        {
            return relativeSystemId;
        }

        string effectiveBase = baseUri.StartsWith(VirtualJailUriPrefix, StringComparison.Ordinal)
            ? baseUri[VirtualJailUriPrefix.Length..]
            : baseUri;

        int lastSlash = effectiveBase.AsSpan().LastIndexOfAny('/', '\\');
        if (lastSlash >= 0)
        {
            return string.Concat(effectiveBase.AsSpan(0, lastSlash + 1), relativeSystemId);
        }

        return relativeSystemId;
    }

    private static void RejectDangerousUnmappedSystemId(string systemId, bool redactFilePaths)
    {
        string trimmed = systemId.TrimStart();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (HasWindowsDrivePrefix(trimmed) || IsRootedPath(trimmed) || ContainsParentTraversal(trimmed))
        {
            throw new XmlCatalogException(
                "Absolute path or path traversal ('..') in external DTD identifier is prohibited.",
                XmlCatalogFailureKind.PathTraversal);
        }

        if (TryGetUriScheme(trimmed, out string? scheme))
        {
            throw new XmlCatalogException(
                redactFilePaths
                    ? "External DTD URI scheme is prohibited."
                    : $"External DTD URI scheme '{scheme}' in '{trimmed}' is prohibited.",
                XmlCatalogFailureKind.NetworkSchemeProhibited);
        }

        if (IsUncPath(trimmed))
        {
            throw new XmlCatalogException(
                "UNC external DTD path is prohibited.",
                XmlCatalogFailureKind.UncPathProhibited);
        }
    }

    private static string NormalizeRelativePath(string rawPath, string description)
    {
        if (string.IsNullOrEmpty(rawPath))
        {
            throw new XmlCatalogException($"Empty {description} is not permitted.", XmlCatalogFailureKind.InvalidUri);
        }

        if (rawPath.Contains('\0', StringComparison.Ordinal))
        {
            throw new XmlCatalogException($"NUL character in {description} is not permitted.", XmlCatalogFailureKind.InvalidUri);
        }

        string trimmed = rawPath.TrimStart();
        if (HasWindowsDrivePrefix(trimmed) || IsRootedPath(trimmed))
        {
            throw new XmlCatalogException($"Absolute path in {description} is prohibited.", XmlCatalogFailureKind.PathTraversal);
        }

        if (IsUncPath(trimmed))
        {
            throw new XmlCatalogException($"UNC path in {description} is prohibited.", XmlCatalogFailureKind.UncPathProhibited);
        }

        if (HasUriScheme(trimmed))
        {
            throw new XmlCatalogException($"URI scheme in {description} is prohibited.", XmlCatalogFailureKind.NetworkSchemeProhibited);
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
                throw new XmlCatalogException($"Path traversal ('..') in {description} is prohibited.", XmlCatalogFailureKind.PathTraversal);
            }

            parts.Add(segment);
        }

        if (parts.Count == 0)
        {
            throw new XmlCatalogException($"Empty normalized {description} is not permitted.", XmlCatalogFailureKind.InvalidUri);
        }

        return string.Join('/', parts);
    }

    private static bool HasWindowsDrivePrefix(string value) =>
        value.Length >= 2 &&
        char.IsAsciiLetter(value[0]) &&
        value[1] == ':' &&
        (value.Length == 2 || value[2] is '\\' or '/');

    private static bool HasUriScheme(string value) => TryGetUriScheme(value, out _);

    private static bool TryGetUriScheme(string value, out string scheme)
    {
        if (value.Length < 2 || !char.IsAsciiLetter(value[0]))
        {
            scheme = string.Empty;
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c == ':')
            {
                scheme = value[..i];
                return true;
            }

            if (c is '/' or '\\')
            {
                scheme = string.Empty;
                return false;
            }

            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            {
                scheme = string.Empty;
                return false;
            }
        }

        scheme = string.Empty;
        return false;
    }

    private static bool IsUncPath(string value) =>
        value.StartsWith("\\\\", StringComparison.Ordinal) ||
        value.StartsWith("//", StringComparison.Ordinal);

    private static bool IsRootedPath(string value) =>
        value.Length > 0 && !IsUncPath(value) && (value[0] is '/' or '\\' || Path.IsPathRooted(value));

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
}
