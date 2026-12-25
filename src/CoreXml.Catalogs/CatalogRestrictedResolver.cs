using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace CoreXml.Catalogs;

/// <summary>
/// Fail-closed resource resolver backed by an <see cref="XmlCatalog"/> and either an explicit
/// allowlisted root directory (with per-segment symlink/reparse-point target verification) or
/// a caller-supplied virtual-container delegate with zero filesystem access.
/// </summary>
public sealed class CatalogRestrictedResolver
{
    private readonly XmlCatalogOptions _options;
    private readonly string? _canonicalRootWithSep;
    private readonly Func<string, ReadOnlyMemory<byte>?>? _virtualProvider;
    private readonly ConcurrentDictionary<string, XmlCatalog>? _lazyCatalogCache;
    private readonly XmlCatalog.ExternalCatalogLoader? _lazyCatalogLoader;
    private readonly Lock? _lazyLoadGate;
    private int _lazyTotalEntryCount;

    /// <summary>
    /// Initializes a filesystem-restricted <see cref="CatalogRestrictedResolver"/> strictly confined
    /// to <paramref name="rootDirectory"/>.
    /// </summary>
    /// <param name="catalog">The compiled OASIS XML catalog.</param>
    /// <param name="rootDirectory">The explicit allowlisted root directory for all resolved resources.</param>
    /// <param name="options">Optional security quotas and diagnostic settings.</param>
    public CatalogRestrictedResolver(
        XmlCatalog catalog,
        string rootDirectory,
        XmlCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);

        Catalog = catalog;
        _options = options?.Clone() ?? new XmlCatalogOptions();
        _canonicalRootWithSep = XmlCatalogPathGuard.CanonicalizeRootDirectory(rootDirectory, _options);
        if (catalog.HasUnlinkedReferences)
        {
            _lazyCatalogCache = new ConcurrentDictionary<string, XmlCatalog>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            _lazyLoadGate = new Lock();
            _lazyTotalEntryCount = catalog.EntryCount;
            _lazyCatalogLoader = LoadUnlinkedCatalog;
        }
    }

    /// <summary>
    /// Initializes a virtual-container <see cref="CatalogRestrictedResolver"/> backed solely by
    /// <paramref name="resourceProvider"/> with zero filesystem access.
    /// </summary>
    /// <param name="catalog">The compiled OASIS XML catalog.</param>
    /// <param name="resourceProvider">Delegate returning UTF-8 resource bytes for a normalized virtual key, or <see langword="null"/> if not found.</param>
    /// <param name="options">Optional security quotas and diagnostic settings.</param>
    public CatalogRestrictedResolver(
        XmlCatalog catalog,
        Func<string, ReadOnlyMemory<byte>?> resourceProvider,
        XmlCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(resourceProvider);

        Catalog = catalog;
        _options = options?.Clone() ?? new XmlCatalogOptions();
        _virtualProvider = resourceProvider;
        if (catalog.HasUnlinkedReferences)
        {
            _lazyCatalogCache = new ConcurrentDictionary<string, XmlCatalog>(StringComparer.Ordinal);
            _lazyLoadGate = new Lock();
            _lazyTotalEntryCount = catalog.EntryCount;
            _lazyCatalogLoader = LoadUnlinkedCatalog;
        }
    }

    /// <summary>
    /// Gets the compiled <see cref="XmlCatalog"/> used by this resolver.
    /// </summary>
    public XmlCatalog Catalog { get; }

    /// <summary>
    /// Gets the effective <see cref="XmlCatalogOptions"/> copy used by this resolver.
    /// </summary>
    public XmlCatalogOptions Options => _options.Clone();

    /// <summary>
    /// Gets a value indicating whether this resolver operates in virtual-container mode (zero filesystem access).
    /// </summary>
    public bool IsVirtual => _virtualProvider is not null;

    /// <summary>
    /// Resolves and reads a target URI directly through the security containment boundary without consulting
    /// catalog mappings. Throws <see cref="XmlCatalogException"/> if the target violates policy or is not found.
    /// </summary>
    public ReadOnlyMemory<byte> ResolveResource(string targetUri)
    {
        ArgumentNullException.ThrowIfNull(targetUri);

        if (_virtualProvider is not null)
        {
            string virtualKey = XmlCatalogPathGuard.NormalizeVirtualPath(targetUri, _options);
            ReadOnlyMemory<byte>? virtualBytes = _virtualProvider(virtualKey);
            if (virtualBytes is null)
            {
                throw XmlCatalogPathGuard.CreateException(
                    _options,
                    XmlCatalogFailureKind.ResourceNotFound,
                    "Requested virtual catalog resource was not found.",
                    $"Virtual catalog resource not found: '{virtualKey}'.");
            }

            if (virtualBytes.Value.Length > _options.MaxCatalogBytes)
            {
                throw XmlCatalogPathGuard.CreateException(
                    _options,
                    XmlCatalogFailureKind.LimitExceeded,
                    $"Resource size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).",
                    $"Virtual resource '{virtualKey}' exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).");
            }

            return virtualBytes.Value;
        }

        string verifiedPath = XmlCatalogPathGuard.ResolveAndVerifyFilePath(_canonicalRootWithSep!, targetUri, _options);
        return XmlCatalogPathGuard.ReadBoundedFile(verifiedPath, _options.MaxCatalogBytes, _options);
    }

    /// <summary>
    /// Resolves a URI reference via the catalog (including unlinked <c>delegate*</c> and <c>nextCatalog</c>
    /// documents) and loads its bytes through the security containment boundary in a single pass.
    /// Throws <see cref="XmlCatalogException"/> on security policy, cycle, depth, or quota violations.
    /// </summary>
    /// <param name="uri">The URI reference to resolve.</param>
    /// <param name="bytes">The loaded resource bytes when <see cref="CatalogResolutionStatus.Resolved"/> is returned; otherwise <see langword="default"/>.</param>
    /// <param name="resolvedUri">The resolved URI (or virtual key; local host paths are suppressed when <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>) when resolved; otherwise <see langword="null"/>.</param>
    /// <returns>
    /// <see cref="CatalogResolutionStatus.NotMapped"/> if no catalog entry matched <paramref name="uri"/>,
    /// <see cref="CatalogResolutionStatus.MappedNotFound"/> if a catalog entry matched but the target resource does not exist,
    /// or <see cref="CatalogResolutionStatus.Resolved"/> if the resource bytes were loaded.
    /// </returns>
    public CatalogResolutionStatus ResolveUriBytes(
        string uri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri) =>
        ResolveUriBytesCore(uri, forceLogicalUri: false, out bytes, out resolvedUri);

    internal CatalogResolutionStatus ResolveUriBytesLogical(
        string uri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri) =>
        ResolveUriBytesCore(uri, forceLogicalUri: true, out bytes, out resolvedUri);

    private CatalogResolutionStatus ResolveUriBytesCore(
        string uri,
        bool forceLogicalUri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        if (!Catalog.TryResolveUriWithLoader(uri, _lazyCatalogLoader, out string? mappedUri))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        return TryLoadMapped(mappedUri, forceLogicalUri, out bytes, out resolvedUri);
    }

    /// <summary>
    /// Resolves a system identifier via the catalog (including unlinked <c>delegate*</c> and <c>nextCatalog</c>
    /// documents) and loads its bytes through the security containment boundary in a single pass.
    /// Throws <see cref="XmlCatalogException"/> on security policy, cycle, depth, or quota violations.
    /// </summary>
    /// <param name="systemId">The system identifier to resolve.</param>
    /// <param name="bytes">The loaded resource bytes when <see cref="CatalogResolutionStatus.Resolved"/> is returned; otherwise <see langword="default"/>.</param>
    /// <param name="resolvedUri">The resolved URI (or virtual key; local host paths are suppressed when <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>) when resolved; otherwise <see langword="null"/>.</param>
    /// <returns>
    /// <see cref="CatalogResolutionStatus.NotMapped"/> if no catalog entry matched <paramref name="systemId"/>,
    /// <see cref="CatalogResolutionStatus.MappedNotFound"/> if a catalog entry matched but the target resource does not exist,
    /// or <see cref="CatalogResolutionStatus.Resolved"/> if the resource bytes were loaded.
    /// </returns>
    public CatalogResolutionStatus ResolveSystemBytes(
        string systemId,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(systemId))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        if (!Catalog.TryResolveSystemWithLoader(systemId, _lazyCatalogLoader, out string? mappedUri))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        return TryLoadMapped(mappedUri, forceLogicalUri: false, out bytes, out resolvedUri);
    }

    /// <summary>
    /// Resolves a URI reference via the catalog first (including unlinked <c>delegate*</c> and <c>nextCatalog</c>
    /// documents), falling back to a system identifier lookup only when the URI lookup returns
    /// <see cref="CatalogResolutionStatus.NotMapped"/>, and loads its bytes through the security containment
    /// boundary in a single pass. Throws <see cref="XmlCatalogException"/> on security policy, cycle, depth,
    /// or quota violations.
    /// </summary>
    /// <param name="uri">The URI reference or system identifier to resolve.</param>
    /// <param name="bytes">The loaded resource bytes when <see cref="CatalogResolutionStatus.Resolved"/> is returned; otherwise <see langword="default"/>.</param>
    /// <param name="resolvedUri">The resolved URI (or virtual key; local host paths are suppressed when <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>) when resolved; otherwise <see langword="null"/>.</param>
    /// <returns>
    /// <see cref="CatalogResolutionStatus.NotMapped"/> if neither URI nor system catalog entries matched <paramref name="uri"/>,
    /// <see cref="CatalogResolutionStatus.MappedNotFound"/> if a matching URI entry (or, when URI was unmapped, a matching system entry)
    /// resolved to a missing resource, or <see cref="CatalogResolutionStatus.Resolved"/> if the resource bytes were loaded.
    /// </returns>
    public CatalogResolutionStatus ResolveUriOrSystemBytes(
        string uri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        CatalogResolutionStatus uriStatus = ResolveUriBytes(uri, out bytes, out resolvedUri);
        if (uriStatus != CatalogResolutionStatus.NotMapped)
            return uriStatus;

        return ResolveSystemBytes(uri, out bytes, out resolvedUri);
    }

    /// <summary>
    /// Attempts to resolve a URI reference via the catalog and load its bytes through the security containment boundary.
    /// Returns <see langword="false"/> if the catalog has no mapping for <paramref name="uri"/> or the mapped resource does not exist;
    /// throws <see cref="XmlCatalogException"/> on security policy, cycle, depth, or quota violations.
    /// </summary>
    public bool TryResolveUriBytes(
        string uri,
        out ReadOnlyMemory<byte> bytes,
        [NotNullWhen(true)] out string? resolvedUri) =>
        ResolveUriBytes(uri, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved && resolvedUri is not null;

    /// <summary>
    /// Attempts to resolve a system identifier via the catalog and load its bytes through the security containment boundary.
    /// </summary>
    public bool TryResolveSystemBytes(
        string systemId,
        out ReadOnlyMemory<byte> bytes,
        [NotNullWhen(true)] out string? resolvedUri) =>
        ResolveSystemBytes(systemId, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved && resolvedUri is not null;

    /// <summary>
    /// Attempts to resolve a public identifier via the catalog and load its bytes through the security containment boundary.
    /// </summary>
    public bool TryResolvePublicBytes(
        string publicId,
        out ReadOnlyMemory<byte> bytes,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId))
        {
            bytes = default;
            resolvedUri = null;
            return false;
        }

        if (!Catalog.TryResolvePublicWithLoader(publicId, _lazyCatalogLoader, out string? mappedUri))
        {
            bytes = default;
            resolvedUri = null;
            return false;
        }

        return TryLoadMapped(mappedUri, forceLogicalUri: false, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved && resolvedUri is not null;
    }

    /// <summary>
    /// Resolves an external identifier (public ID and/or system ID) via the catalog (including unlinked
    /// <c>delegate*</c> and <c>nextCatalog</c> documents) respecting OASIS <c>prefer</c> semantics and loads its
    /// bytes through the security containment boundary in a single pass.
    /// Throws <see cref="XmlCatalogException"/> on security policy, cycle, depth, or quota violations.
    /// </summary>
    /// <param name="publicId">The optional public identifier to resolve.</param>
    /// <param name="systemId">The optional system identifier to resolve.</param>
    /// <param name="bytes">The loaded resource bytes when <see cref="CatalogResolutionStatus.Resolved"/> is returned; otherwise <see langword="default"/>.</param>
    /// <param name="resolvedUri">The resolved URI (or virtual key; local host paths are suppressed when <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is <see langword="true"/>) when resolved; otherwise <see langword="null"/>.</param>
    /// <returns>
    /// <see cref="CatalogResolutionStatus.NotMapped"/> if no catalog entry matched the external identifier,
    /// <see cref="CatalogResolutionStatus.MappedNotFound"/> if a catalog entry matched but the target resource does not exist,
    /// or <see cref="CatalogResolutionStatus.Resolved"/> if the resource bytes were loaded.
    /// </returns>
    public CatalogResolutionStatus ResolveExternalBytes(
        string? publicId,
        string? systemId,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri) =>
        ResolveExternalBytesCore(publicId, systemId, forceLogicalUri: false, out bytes, out resolvedUri);

    internal CatalogResolutionStatus ResolveExternalBytesLogical(
        string? publicId,
        string? systemId,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri) =>
        ResolveExternalBytesCore(publicId, systemId, forceLogicalUri: true, out bytes, out resolvedUri);

    private CatalogResolutionStatus ResolveExternalBytesCore(
        string? publicId,
        string? systemId,
        bool forceLogicalUri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId) && string.IsNullOrEmpty(systemId))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        if (!Catalog.TryResolveExternalWithLoader(publicId, systemId, _lazyCatalogLoader, out string? mappedUri))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.NotMapped;
        }

        return TryLoadMapped(mappedUri, forceLogicalUri, out bytes, out resolvedUri);
    }

    /// <summary>
    /// Attempts to resolve an external identifier (public ID and/or system ID) via the catalog respecting OASIS
    /// <c>prefer</c> semantics and loads its bytes through the security containment boundary.
    /// </summary>
    public bool TryResolveExternalBytes(
        string? publicId,
        string? systemId,
        out ReadOnlyMemory<byte> bytes,
        [NotNullWhen(true)] out string? resolvedUri) =>
        ResolveExternalBytes(publicId, systemId, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved && resolvedUri is not null;

    private CatalogResolutionStatus TryLoadMapped(
        string mappedUri,
        bool forceLogicalUri,
        out ReadOnlyMemory<byte> bytes,
        out string? resolvedUri)
    {
        if (_virtualProvider is not null)
        {
            string virtualKey = XmlCatalogPathGuard.NormalizeVirtualPath(mappedUri, _options);
            ReadOnlyMemory<byte>? virtualBytes = _virtualProvider(virtualKey);
            if (virtualBytes is null)
            {
                bytes = default;
                resolvedUri = null;
                return CatalogResolutionStatus.MappedNotFound;
            }

            if (virtualBytes.Value.Length > _options.MaxCatalogBytes)
            {
                throw XmlCatalogPathGuard.CreateException(
                    _options,
                    XmlCatalogFailureKind.LimitExceeded,
                    $"Resource size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).",
                    $"Virtual resource '{virtualKey}' exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).");
            }

            bytes = virtualBytes.Value;
            resolvedUri = virtualKey;
            return CatalogResolutionStatus.Resolved;
        }

        string verifiedPath = XmlCatalogPathGuard.ResolveAndVerifyFilePath(_canonicalRootWithSep!, mappedUri, _options);
        if (!File.Exists(verifiedPath))
        {
            bytes = default;
            resolvedUri = null;
            return CatalogResolutionStatus.MappedNotFound;
        }

        bytes = XmlCatalogPathGuard.ReadBoundedFile(verifiedPath, _options.MaxCatalogBytes, _options);
        if (forceLogicalUri || _options.PrivacySafeDiagnostics)
        {
            resolvedUri = FormatLogicalUri(verifiedPath);
        }
        else
        {
            resolvedUri = verifiedPath;
        }

        return CatalogResolutionStatus.Resolved;
    }

    private string FormatLogicalUri(string verifiedPath)
    {
        string relative = verifiedPath[_canonicalRootWithSep!.Length..];
        return Path.DirectorySeparatorChar == '/' ? relative : relative.Replace('\\', '/');
    }

    private XmlCatalog? LoadUnlinkedCatalog(
        string catalogUri,
        string? parentCatalogUri,
        bool isDelegation,
        int delegationDepth,
        int nextCatalogDepth)
    {
        lock (_lazyLoadGate!)
        {
            if (isDelegation)
            {
                if (delegationDepth > _options.MaxDelegationDepth)
                {
                    throw XmlCatalogPathGuard.CreateException(
                        _options,
                        XmlCatalogFailureKind.MaxDelegationDepthExceeded,
                        $"Catalog delegation depth exceeds MaxDelegationDepth ({XmlCatalogIdentifier.FormatInt(_options.MaxDelegationDepth)}).",
                        $"Catalog delegation from '{parentCatalogUri}' to '{catalogUri}' exceeds MaxDelegationDepth ({XmlCatalogIdentifier.FormatInt(_options.MaxDelegationDepth)}).",
                        parentCatalogUri);
                }
            }
            else if (nextCatalogDepth > _options.MaxNextCatalogDepth)
            {
                throw XmlCatalogPathGuard.CreateException(
                    _options,
                    XmlCatalogFailureKind.MaxNextCatalogDepthExceeded,
                    $"Catalog nextCatalog depth exceeds MaxNextCatalogDepth ({XmlCatalogIdentifier.FormatInt(_options.MaxNextCatalogDepth)}).",
                    $"Catalog nextCatalog from '{parentCatalogUri}' to '{catalogUri}' exceeds MaxNextCatalogDepth ({XmlCatalogIdentifier.FormatInt(_options.MaxNextCatalogDepth)}).",
                    parentCatalogUri);
            }

            if (_virtualProvider is not null)
            {
                string virtualKey = XmlCatalogPathGuard.NormalizeVirtualPath(catalogUri, _options);
                if (!string.IsNullOrEmpty(parentCatalogUri) && string.Equals(virtualKey, parentCatalogUri, StringComparison.Ordinal))
                {
                    throw XmlCatalogPathGuard.CreateException(
                        _options,
                        XmlCatalogFailureKind.CyclicReference,
                        "Cyclic catalog reference detected.",
                        $"Cyclic catalog reference detected involving '{virtualKey}'.",
                        parentCatalogUri);
                }

                if (_lazyCatalogCache!.TryGetValue(virtualKey, out XmlCatalog? cached))
                    return cached;

                ReadOnlyMemory<byte>? bytes = _virtualProvider(virtualKey);
                if (bytes is null)
                    return null;

                if (bytes.Value.Length > _options.MaxCatalogBytes)
                {
                    throw XmlCatalogPathGuard.CreateException(
                        _options,
                        XmlCatalogFailureKind.LimitExceeded,
                        $"Referenced catalog exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).",
                        $"Referenced catalog '{virtualKey}' exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(_options.MaxCatalogBytes)}).",
                        virtualKey);
                }

                var vState = new XmlCatalogParser.CompileState(_options, _virtualProvider, rootDirectory: null, canonicalRootWithSep: null)
                {
                    TotalEntryCount = _lazyTotalEntryCount,
                };
                if (!string.IsNullOrEmpty(parentCatalogUri))
                    vState.ActiveUris.Add(parentCatalogUri);
                if (!string.IsNullOrEmpty(Catalog.BaseUri))
                    vState.ActiveUris.Add(Catalog.BaseUri);
                vState.ActiveUris.Add(virtualKey);

                XmlCatalog parsed = XmlCatalogParser.ParseDocument(bytes.Value.Span, virtualKey, vState, delegationDepth, nextCatalogDepth);
                _lazyTotalEntryCount = vState.TotalEntryCount;
                _lazyCatalogCache[virtualKey] = parsed;
                return parsed;
            }

            string verifiedPath = XmlCatalogPathGuard.ResolveAndVerifyFilePath(_canonicalRootWithSep!, catalogUri, _options);
            StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.IsNullOrEmpty(parentCatalogUri) && string.Equals(verifiedPath, parentCatalogUri, cmp))
            {
                throw XmlCatalogPathGuard.CreateException(
                    _options,
                    XmlCatalogFailureKind.CyclicReference,
                    "Cyclic catalog reference detected.",
                    $"Cyclic catalog reference detected involving '{verifiedPath}'.",
                    parentCatalogUri);
            }

            if (_lazyCatalogCache!.TryGetValue(verifiedPath, out XmlCatalog? cachedFs))
                return cachedFs;

            if (!File.Exists(verifiedPath))
                return null;

            byte[] data = XmlCatalogPathGuard.ReadBoundedFile(verifiedPath, _options.MaxCatalogBytes, _options);
            var state = new XmlCatalogParser.CompileState(_options, externalCatalogLoader: null, rootDirectory: _canonicalRootWithSep, canonicalRootWithSep: _canonicalRootWithSep)
            {
                TotalEntryCount = _lazyTotalEntryCount,
            };
            if (!string.IsNullOrEmpty(parentCatalogUri))
                state.ActiveUris.Add(parentCatalogUri);
            if (!string.IsNullOrEmpty(Catalog.BaseUri))
                state.ActiveUris.Add(Catalog.BaseUri);
            state.ActiveUris.Add(verifiedPath);

            XmlCatalog compiled = XmlCatalogParser.ParseDocument(data, verifiedPath, state, delegationDepth, nextCatalogDepth);
            _lazyTotalEntryCount = state.TotalEntryCount;
            _lazyCatalogCache[verifiedPath] = compiled;
            return compiled;
        }
    }
}
