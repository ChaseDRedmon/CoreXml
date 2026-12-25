using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Catalogs;

/// <summary>
/// Immutable, thread-safe, NativeAOT-compatible compiled representation of an OASIS XML Catalogs 1.1 document
/// (<c>urn:oasis:names:tc:entity:xmlns:xml:catalog</c>).
/// </summary>
public sealed class XmlCatalog
{
    /// <summary>
    /// The OASIS XML Catalogs 1.1 XML namespace URI.
    /// </summary>
    public const string CatalogNamespace = "urn:oasis:names:tc:entity:xmlns:xml:catalog";

    private readonly FrozenDictionary<string, string> _publicAll;
    private readonly FrozenDictionary<string, string> _publicPreferPublic;
    private readonly FrozenDictionary<string, string> _system;
    private readonly FrozenDictionary<string, string> _uri;
    private readonly RewriteEntry[] _rewriteSystem;
    private readonly XmlCatalogRadixTrie _rewriteSystemTrie;
    private readonly RewriteEntry[] _rewriteUri;
    private readonly XmlCatalogRadixTrie _rewriteUriTrie;
    private readonly SuffixEntry[] _systemSuffix;
    private readonly XmlCatalogRadixTrie _systemSuffixTrie;
    private readonly SuffixEntry[] _uriSuffix;
    private readonly XmlCatalogRadixTrie _uriSuffixTrie;
    private readonly DelegateEntry[] _delegatePublicAll;
    private readonly XmlCatalogRadixTrie _delegatePublicAllTrie;
    private readonly DelegateEntry[] _delegatePublicPreferPublic;
    private readonly XmlCatalogRadixTrie _delegatePublicPreferPublicTrie;
    private readonly DelegateEntry[] _delegateSystem;
    private readonly XmlCatalogRadixTrie _delegateSystemTrie;
    private readonly DelegateEntry[] _delegateUri;
    private readonly XmlCatalogRadixTrie _delegateUriTrie;
    private readonly NextCatalogEntry[] _nextCatalogs;
    private readonly int _maxDelegationDepth;
    private readonly int _maxNextCatalogDepth;

    [ThreadStatic]
    private static List<XmlCatalog>? t_activeChain;

    /// <summary>
    /// Gets an empty immutable <see cref="XmlCatalog"/> with no entries.
    /// </summary>
    public static XmlCatalog Empty { get; } = new(
        baseUri: string.Empty,
        defaultPrefer: XmlCatalogPrefer.Public,
        entryCount: 0,
        maxDelegationDepth: 16,
        maxNextCatalogDepth: 16,
        publicAll: FrozenDictionary<string, string>.Empty,
        publicPreferPublic: FrozenDictionary<string, string>.Empty,
        system: FrozenDictionary<string, string>.Empty,
        uri: FrozenDictionary<string, string>.Empty,
        rewriteSystem: [],
        rewriteSystemTrie: XmlCatalogRadixTrie.Empty,
        rewriteUri: [],
        rewriteUriTrie: XmlCatalogRadixTrie.Empty,
        systemSuffix: [],
        systemSuffixTrie: XmlCatalogRadixTrie.Empty,
        uriSuffix: [],
        uriSuffixTrie: XmlCatalogRadixTrie.Empty,
        delegatePublicAll: [],
        delegatePublicAllTrie: XmlCatalogRadixTrie.Empty,
        delegatePublicPreferPublic: [],
        delegatePublicPreferPublicTrie: XmlCatalogRadixTrie.Empty,
        delegateSystem: [],
        delegateSystemTrie: XmlCatalogRadixTrie.Empty,
        delegateUri: [],
        delegateUriTrie: XmlCatalogRadixTrie.Empty,
        nextCatalogs: []);

    internal XmlCatalog(
        string baseUri,
        XmlCatalogPrefer defaultPrefer,
        int entryCount,
        int maxDelegationDepth,
        int maxNextCatalogDepth,
        FrozenDictionary<string, string> publicAll,
        FrozenDictionary<string, string> publicPreferPublic,
        FrozenDictionary<string, string> system,
        FrozenDictionary<string, string> uri,
        RewriteEntry[] rewriteSystem,
        XmlCatalogRadixTrie rewriteSystemTrie,
        RewriteEntry[] rewriteUri,
        XmlCatalogRadixTrie rewriteUriTrie,
        SuffixEntry[] systemSuffix,
        XmlCatalogRadixTrie systemSuffixTrie,
        SuffixEntry[] uriSuffix,
        XmlCatalogRadixTrie uriSuffixTrie,
        DelegateEntry[] delegatePublicAll,
        XmlCatalogRadixTrie delegatePublicAllTrie,
        DelegateEntry[] delegatePublicPreferPublic,
        XmlCatalogRadixTrie delegatePublicPreferPublicTrie,
        DelegateEntry[] delegateSystem,
        XmlCatalogRadixTrie delegateSystemTrie,
        DelegateEntry[] delegateUri,
        XmlCatalogRadixTrie delegateUriTrie,
        NextCatalogEntry[] nextCatalogs)
    {
        BaseUri = baseUri;
        DefaultPrefer = defaultPrefer;
        EntryCount = entryCount;
        _maxDelegationDepth = maxDelegationDepth;
        _maxNextCatalogDepth = maxNextCatalogDepth;
        _publicAll = publicAll;
        _publicPreferPublic = publicPreferPublic;
        _system = system;
        _uri = uri;
        _rewriteSystem = rewriteSystem;
        _rewriteSystemTrie = rewriteSystemTrie;
        _rewriteUri = rewriteUri;
        _rewriteUriTrie = rewriteUriTrie;
        _systemSuffix = systemSuffix;
        _systemSuffixTrie = systemSuffixTrie;
        _uriSuffix = uriSuffix;
        _uriSuffixTrie = uriSuffixTrie;
        _delegatePublicAll = delegatePublicAll;
        _delegatePublicAllTrie = delegatePublicAllTrie;
        _delegatePublicPreferPublic = delegatePublicPreferPublic;
        _delegatePublicPreferPublicTrie = delegatePublicPreferPublicTrie;
        _delegateSystem = delegateSystem;
        _delegateSystemTrie = delegateSystemTrie;
        _delegateUri = delegateUri;
        _delegateUriTrie = delegateUriTrie;
        _nextCatalogs = nextCatalogs;
    }

    /// <summary>
    /// Gets the base URI associated with this catalog document (or <see cref="string.Empty"/> if none was supplied).
    /// </summary>
    public string BaseUri { get; }

    /// <summary>
    /// Gets the effective default <see cref="XmlCatalogPrefer"/> mode configured for this catalog.
    /// </summary>
    public XmlCatalogPrefer DefaultPrefer { get; }

    /// <summary>
    /// Gets the number of compiled entries declared directly in this catalog document.
    /// </summary>
    public int EntryCount { get; }

    internal bool HasUnlinkedReferences { get; init; }

    /// <summary>
    /// Parses and compiles an OASIS XML Catalogs 1.1 document from UTF-8 bytes.
    /// </summary>
    public static XmlCatalog Parse(
        ReadOnlySpan<byte> utf8Xml,
        XmlCatalogOptions? options = null,
        string? baseUri = null) =>
        Parse(utf8Xml, options, baseUri, externalCatalogLoader: null);

    /// <summary>
    /// Parses and compiles an OASIS XML Catalogs 1.1 document from UTF-8 bytes, optionally loading referenced
    /// <c>delegate*</c> and <c>nextCatalog</c> documents through <paramref name="externalCatalogLoader"/>.
    /// </summary>
    public static XmlCatalog Parse(
        ReadOnlySpan<byte> utf8Xml,
        XmlCatalogOptions? options,
        string? baseUri,
        Func<string, ReadOnlyMemory<byte>?>? externalCatalogLoader)
    {
        XmlCatalogOptions effective = options?.Clone() ?? new XmlCatalogOptions();
        if (utf8Xml.Length > effective.MaxCatalogBytes)
        {
            throw XmlCatalogPathGuard.CreateException(
                effective,
                XmlCatalogFailureKind.LimitExceeded,
                $"Catalog document size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(effective.MaxCatalogBytes)}).",
                $"Catalog document size ({XmlCatalogIdentifier.FormatInt(utf8Xml.Length)}) exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(effective.MaxCatalogBytes)}).",
                baseUri);
        }

        string effectiveBase = baseUri ?? string.Empty;
        var state = new XmlCatalogParser.CompileState(effective, externalCatalogLoader, rootDirectory: null, canonicalRootWithSep: null);
        if (!string.IsNullOrEmpty(effectiveBase))
            state.ActiveUris.Add(effectiveBase);

        return XmlCatalogParser.ParseDocument(utf8Xml, effectiveBase, state, delegationDepth: 0, nextCatalogDepth: 0);
    }

    /// <summary>
    /// Parses and compiles an OASIS XML Catalogs 1.1 document from a UTF-16 XML string.
    /// </summary>
    public static XmlCatalog Parse(
        string xml,
        XmlCatalogOptions? options = null,
        string? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XmlCatalogOptions effective = options?.Clone() ?? new XmlCatalogOptions();
        Encoding strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
        int maxByteCount = strictUtf8.GetMaxByteCount(xml.Length);
        byte[] utf8;
        try
        {
            if (maxByteCount > effective.MaxCatalogBytes && strictUtf8.GetByteCount(xml) > effective.MaxCatalogBytes)
            {
                throw XmlCatalogPathGuard.CreateException(
                    effective,
                    XmlCatalogFailureKind.LimitExceeded,
                    $"Catalog document size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(effective.MaxCatalogBytes)}).",
                    $"Catalog document size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(effective.MaxCatalogBytes)}).",
                    baseUri);
            }

            utf8 = strictUtf8.GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            throw XmlCatalogPathGuard.CreateException(
                effective,
                XmlCatalogFailureKind.SyntaxError,
                "Malformed XML catalog document.",
                $"Malformed XML catalog '{baseUri}': {ex.Message}",
                baseUri,
                ex);
        }

        return Parse(utf8, effective, baseUri, externalCatalogLoader: null);
    }

    /// <summary>
    /// Parses and compiles an OASIS XML Catalogs 1.1 document from a UTF-8 stream without exceeding
    /// <see cref="XmlCatalogOptions.MaxCatalogBytes"/>.
    /// </summary>
    public static XmlCatalog Parse(
        Stream utf8Xml,
        XmlCatalogOptions? options = null,
        string? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        XmlCatalogOptions effective = options?.Clone() ?? new XmlCatalogOptions();
        byte[] bytes = XmlCatalogPathGuard.ReadBoundedStream(utf8Xml, effective.MaxCatalogBytes, effective, baseUri, isCatalogStream: true);
        return Parse(bytes, effective, baseUri, externalCatalogLoader: null);
    }

    /// <summary>
    /// Loads and compiles an OASIS XML Catalogs 1.1 document (and all referenced <c>delegate*</c> and
    /// <c>nextCatalog</c> files) strictly contained within <paramref name="rootDirectory"/>.
    /// </summary>
    public static XmlCatalog LoadFromDirectory(
        string rootDirectory,
        string catalogRelativePath = "catalog.xml",
        XmlCatalogOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        ArgumentException.ThrowIfNullOrEmpty(catalogRelativePath);

        XmlCatalogOptions effective = options?.Clone() ?? new XmlCatalogOptions();
        string canonicalRootWithSep = XmlCatalogPathGuard.CanonicalizeRootDirectory(rootDirectory, effective);
        string verifiedPath = XmlCatalogPathGuard.ResolveAndVerifyFilePath(canonicalRootWithSep, catalogRelativePath, effective);
        byte[] bytes = XmlCatalogPathGuard.ReadBoundedFile(verifiedPath, effective.MaxCatalogBytes, effective);

        var state = new XmlCatalogParser.CompileState(effective, externalCatalogLoader: null, rootDirectory: rootDirectory, canonicalRootWithSep: canonicalRootWithSep);
        state.ActiveUris.Add(verifiedPath);
        return XmlCatalogParser.ParseDocument(bytes, verifiedPath, state, delegationDepth: 0, nextCatalogDepth: 0);
    }

    /// <summary>
    /// Resolves a public identifier against this catalog (per OASIS XML Catalogs 1.1 §7.1.2 with no system identifier).
    /// </summary>
    public bool TryResolvePublic(string publicId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolvePublicCore(publicId.AsSpan(), publicId, requirePreferPublic: false, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves a public identifier span against this catalog without allocating on exact, suffix, or linked delegate hits.
    /// </summary>
    public bool TryResolvePublic(ReadOnlySpan<char> publicId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (publicId.IsEmpty)
        {
            resolvedUri = null;
            return false;
        }

        return TryResolvePublicCore(publicId, originalString: null, requirePreferPublic: false, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves a system identifier against this catalog (per OASIS XML Catalogs 1.1 §7.1.2).
    /// </summary>
    public bool TryResolveSystem(string systemId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(systemId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveSystemCore(systemId.AsSpan(), systemId, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves a system identifier span against this catalog without allocating on exact, suffix, or linked delegate hits.
    /// </summary>
    public bool TryResolveSystem(ReadOnlySpan<char> systemId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (systemId.IsEmpty)
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveSystemCore(systemId, originalString: null, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves a URI reference against this catalog (per OASIS XML Catalogs 1.1 §7.2.2).
    /// </summary>
    public bool TryResolveUri(string uri, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveUriCore(uri.AsSpan(), uri, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves a URI reference span against this catalog without allocating on exact, suffix, or linked delegate hits.
    /// </summary>
    public bool TryResolveUri(ReadOnlySpan<char> uri, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (uri.IsEmpty)
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveUriCore(uri, originalString: null, externalLoader: null, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    /// <summary>
    /// Resolves an external identifier (public ID and/or system ID) following OASIS XML Catalogs 1.1 §7.1.2
    /// precedence and <c>prefer</c> semantics.
    /// </summary>
    public bool TryResolveExternal(string? publicId, string? systemId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId) && string.IsNullOrEmpty(systemId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveExternalCore(
            publicId.AsSpan(),
            publicId,
            systemId.AsSpan(),
            systemId,
            externalLoader: null,
            delegationDepth: 0,
            nextCatalogDepth: 0,
            out resolvedUri);
    }

    /// <summary>
    /// Resolves an external identifier span pair (public ID and/or system ID) following OASIS XML Catalogs 1.1 §7.1.2
    /// precedence and <c>prefer</c> semantics.
    /// </summary>
    public bool TryResolveExternal(ReadOnlySpan<char> publicId, ReadOnlySpan<char> systemId, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (publicId.IsEmpty && systemId.IsEmpty)
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveExternalCore(
            publicId,
            publicIdString: null,
            systemId,
            systemIdString: null,
            externalLoader: null,
            delegationDepth: 0,
            nextCatalogDepth: 0,
            out resolvedUri);
    }

    internal delegate XmlCatalog? ExternalCatalogLoader(
        string catalogUri,
        string? parentCatalogUri,
        bool isDelegation,
        int delegationDepth,
        int nextCatalogDepth);

    internal bool TryResolvePublicWithLoader(string publicId, ExternalCatalogLoader? externalLoader, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolvePublicCore(publicId.AsSpan(), publicId, requirePreferPublic: false, externalLoader, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    internal bool TryResolveSystemWithLoader(string systemId, ExternalCatalogLoader? externalLoader, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(systemId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveSystemCore(systemId.AsSpan(), systemId, externalLoader, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    internal bool TryResolveUriWithLoader(string uri, ExternalCatalogLoader? externalLoader, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveUriCore(uri.AsSpan(), uri, externalLoader, delegationDepth: 0, nextCatalogDepth: 0, out resolvedUri);
    }

    internal bool TryResolveExternalWithLoader(
        string? publicId,
        string? systemId,
        ExternalCatalogLoader? externalLoader,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        if (string.IsNullOrEmpty(publicId) && string.IsNullOrEmpty(systemId))
        {
            resolvedUri = null;
            return false;
        }

        return TryResolveExternalCore(
            publicId.AsSpan(),
            publicId,
            systemId.AsSpan(),
            systemId,
            externalLoader,
            delegationDepth: 0,
            nextCatalogDepth: 0,
            out resolvedUri);
    }

    private bool TryResolvePublicCore(
        ReadOnlySpan<char> publicId,
        string? originalString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        // Normalize / unwrap on stack when possible so warm lookups allocate 0 B.
        if (XmlCatalogIdentifier.IsUrnPublicId(publicId))
            return TryResolveUnwrappedPublicCore(publicId, originalString, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);

        if (XmlCatalogIdentifier.NeedsPublicIdNormalization(publicId))
            return TryResolveNormalizedPublicSlow(publicId, originalString, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);

        return TryResolveNormalizedPublic(publicId, originalString, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryResolveUnwrappedPublicCore(
        ReadOnlySpan<char> publicId,
        string? originalString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        int cap = Math.Max(publicId.Length * 2, 16);
        if (cap <= 256)
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan();
            if (XmlCatalogIdentifier.TryUnwrapUrnPublicId(publicId, buf, out int written))
                return TryResolveNormalizedPublic(buf[..written], normalizedString: null, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);
        }

        string unwrapped = XmlCatalogIdentifier.UnwrapUrnPublicId(originalString ?? publicId.ToString());
        return TryResolveNormalizedPublic(unwrapped.AsSpan(), unwrapped, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryResolveNormalizedPublicSlow(
        ReadOnlySpan<char> publicId,
        string? originalString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        if (publicId.Length <= 256)
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan();
            if (XmlCatalogIdentifier.TryNormalizePublicId(publicId, buf, out int written))
                return TryResolveNormalizedPublic(buf[..written], normalizedString: null, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);
        }

        string normalized = XmlCatalogIdentifier.NormalizePublicId(originalString ?? publicId.ToString());
        return TryResolveNormalizedPublic(normalized.AsSpan(), normalized, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);
    }

    private bool TryResolveNormalizedPublic(
        ReadOnlySpan<char> normalizedPublicId,
        string? normalizedString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        FrozenDictionary<string, string> dict = requirePreferPublic ? _publicPreferPublic : _publicAll;
        if (dict.Count > 0)
        {
            if (normalizedString is not null)
            {
                if (dict.TryGetValue(normalizedString, out resolvedUri))
                    return true;
            }
            else if (dict.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(normalizedPublicId, out resolvedUri))
            {
                return true;
            }
        }

        XmlCatalogRadixTrie delegateTrie = requirePreferPublic ? _delegatePublicPreferPublicTrie : _delegatePublicAllTrie;
        if (!delegateTrie.IsEmpty)
        {
            DelegateEntry[] delegates = requirePreferPublic ? _delegatePublicPreferPublic : _delegatePublicAll;
            if (TryResolveDelegatedPublic(delegateTrie, delegates, normalizedPublicId, normalizedString, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out bool anyDelegateMatched))
                return true;

            // Per OASIS §7.1.2, if any delegatePublic matched, nextCatalog entries in this catalog are NOT consulted.
            if (anyDelegateMatched)
            {
                resolvedUri = null;
                return false;
            }
        }

        if (_nextCatalogs.Length > 0)
        {
            if (nextCatalogDepth >= _maxNextCatalogDepth)
            {
                if (externalLoader is not null)
                    throw new XmlCatalogException($"Maximum nextCatalog depth ({XmlCatalogIdentifier.FormatInt(_maxNextCatalogDepth)}) exceeded.", XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
                resolvedUri = null;
                return false;
            }

            List<XmlCatalog> chain = PushActive(this);
            try
            {
                for (int i = 0; i < _nextCatalogs.Length; i++)
                {
                    XmlCatalog? next = ResolveChildCatalog(_nextCatalogs[i].CompiledCatalog, _nextCatalogs[i].CatalogUri, BaseUri, isDelegation: false, delegationDepth, nextCatalogDepth + 1, externalLoader);
                    if (next is null)
                        continue;

                    if (ContainsActive(chain, next))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic nextCatalog reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (next.TryResolveNormalizedPublic(normalizedPublicId, normalizedString, requirePreferPublic, externalLoader, delegationDepth, nextCatalogDepth + 1, out resolvedUri))
                        return true;
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveSystemCore(
        ReadOnlySpan<char> systemId,
        string? originalString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        if (XmlCatalogIdentifier.IsUrnPublicId(systemId))
            return TryResolvePublicCore(systemId, originalString, requirePreferPublic: false, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);

        if (TryResolveSystemLocal(systemId, originalString, externalLoader, delegationDepth, out resolvedUri, out bool delegated))
            return true;

        if (delegated)
        {
            resolvedUri = null;
            return false;
        }

        if (_nextCatalogs.Length > 0)
        {
            if (nextCatalogDepth >= _maxNextCatalogDepth)
            {
                if (externalLoader is not null)
                    throw new XmlCatalogException($"Maximum nextCatalog depth ({XmlCatalogIdentifier.FormatInt(_maxNextCatalogDepth)}) exceeded.", XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
                resolvedUri = null;
                return false;
            }

            List<XmlCatalog> chain = PushActive(this);
            try
            {
                for (int i = 0; i < _nextCatalogs.Length; i++)
                {
                    XmlCatalog? next = ResolveChildCatalog(_nextCatalogs[i].CompiledCatalog, _nextCatalogs[i].CatalogUri, BaseUri, isDelegation: false, delegationDepth, nextCatalogDepth + 1, externalLoader);
                    if (next is null)
                        continue;

                    if (ContainsActive(chain, next))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic nextCatalog reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (next.TryResolveSystemCore(systemId, originalString, externalLoader, delegationDepth, nextCatalogDepth + 1, out resolvedUri))
                        return true;
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveSystemLocal(
        ReadOnlySpan<char> systemId,
        string? originalString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool delegated)
    {
        delegated = false;

        // 1. Exact system match
        if (_system.Count > 0)
        {
            if (originalString is not null)
            {
                if (_system.TryGetValue(originalString, out resolvedUri))
                    return true;
            }
            else if (_system.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(systemId, out resolvedUri))
            {
                return true;
            }
        }

        // 2. Longest-prefix rewriteSystem
        if (!_rewriteSystemTrie.IsEmpty && TryMatchRewrite(_rewriteSystemTrie, _rewriteSystem, systemId, out resolvedUri))
            return true;

        // 3. Longest-suffix systemSuffix
        if (!_systemSuffixTrie.IsEmpty && TryMatchSuffix(_systemSuffixTrie, _systemSuffix, systemId, out resolvedUri))
            return true;

        // 4. Longest-prefix delegateSystem (suppresses public & nextCatalog in this catalog if any match)
        if (!_delegateSystemTrie.IsEmpty)
        {
            if (TryResolveDelegatedSystem(_delegateSystemTrie, _delegateSystem, systemId, originalString, externalLoader, delegationDepth, out resolvedUri, out delegated))
                return true;
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveUriCore(
        ReadOnlySpan<char> uri,
        string? originalString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        if (XmlCatalogIdentifier.IsUrnPublicId(uri))
            return TryResolvePublicCore(uri, originalString, requirePreferPublic: false, externalLoader, delegationDepth, nextCatalogDepth, out resolvedUri);

        // 1. Exact uri match
        if (_uri.Count > 0)
        {
            if (originalString is not null)
            {
                if (_uri.TryGetValue(originalString, out resolvedUri))
                    return true;
            }
            else if (_uri.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(uri, out resolvedUri))
            {
                return true;
            }
        }

        // 2. Longest-prefix rewriteURI
        if (!_rewriteUriTrie.IsEmpty && TryMatchRewrite(_rewriteUriTrie, _rewriteUri, uri, out resolvedUri))
            return true;

        // 3. Longest-suffix uriSuffix
        if (!_uriSuffixTrie.IsEmpty && TryMatchSuffix(_uriSuffixTrie, _uriSuffix, uri, out resolvedUri))
            return true;

        // 4. Longest-prefix delegateURI
        if (!_delegateUriTrie.IsEmpty)
        {
            if (TryResolveDelegatedUri(_delegateUriTrie, _delegateUri, uri, originalString, externalLoader, delegationDepth, out resolvedUri, out bool delegated))
                return true;
            if (delegated)
            {
                resolvedUri = null;
                return false;
            }
        }

        // 5. nextCatalog
        if (_nextCatalogs.Length > 0)
        {
            if (nextCatalogDepth >= _maxNextCatalogDepth)
            {
                if (externalLoader is not null)
                    throw new XmlCatalogException($"Maximum nextCatalog depth ({XmlCatalogIdentifier.FormatInt(_maxNextCatalogDepth)}) exceeded.", XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
                resolvedUri = null;
                return false;
            }

            List<XmlCatalog> chain = PushActive(this);
            try
            {
                for (int i = 0; i < _nextCatalogs.Length; i++)
                {
                    XmlCatalog? next = ResolveChildCatalog(_nextCatalogs[i].CompiledCatalog, _nextCatalogs[i].CatalogUri, BaseUri, isDelegation: false, delegationDepth, nextCatalogDepth + 1, externalLoader);
                    if (next is null)
                        continue;

                    if (ContainsActive(chain, next))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic nextCatalog reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (next.TryResolveUriCore(uri, originalString, externalLoader, delegationDepth, nextCatalogDepth + 1, out resolvedUri))
                        return true;
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveExternalCore(
        ReadOnlySpan<char> publicId,
        string? publicIdString,
        ReadOnlySpan<char> systemId,
        string? systemIdString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        int nextCatalogDepth,
        [NotNullWhen(true)] out string? resolvedUri)
    {
        // OASIS XML Catalogs 1.1 §7.1.2 step 1: handle urn:publicid: systemId.
        if (!systemId.IsEmpty && XmlCatalogIdentifier.IsUrnPublicId(systemId))
        {
            if (publicId.IsEmpty)
            {
                publicId = systemId;
                publicIdString = systemIdString;
            }

            systemId = default;
            systemIdString = null;
        }

        bool hasSystem = !systemId.IsEmpty;
        bool hasPublic = !publicId.IsEmpty;

        // Step 2: if systemId is provided, consult system entries first.
        if (hasSystem)
        {
            if (TryResolveSystemLocal(systemId, systemIdString, externalLoader, delegationDepth, out resolvedUri, out bool systemDelegated))
                return true;

            if (systemDelegated)
            {
                resolvedUri = null;
                return false;
            }
        }

        // Step 3: if publicId is provided, consult public entries.
        // Per OASIS §4.1.1 / §7.1.2, when systemId was provided, ONLY entries with prefer="public" may match.
        if (hasPublic)
        {
            if (TryResolvePublicLocalOnly(publicId, publicIdString, requirePreferPublic: hasSystem, externalLoader, delegationDepth, out resolvedUri, out bool publicDelegated))
                return true;

            if (publicDelegated)
            {
                resolvedUri = null;
                return false;
            }
        }

        // Step 4: nextCatalog chain in document order.
        if (_nextCatalogs.Length > 0)
        {
            if (nextCatalogDepth >= _maxNextCatalogDepth)
            {
                if (externalLoader is not null)
                    throw new XmlCatalogException($"Maximum nextCatalog depth ({XmlCatalogIdentifier.FormatInt(_maxNextCatalogDepth)}) exceeded.", XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
                resolvedUri = null;
                return false;
            }

            List<XmlCatalog> chain = PushActive(this);
            try
            {
                for (int i = 0; i < _nextCatalogs.Length; i++)
                {
                    XmlCatalog? next = ResolveChildCatalog(_nextCatalogs[i].CompiledCatalog, _nextCatalogs[i].CatalogUri, BaseUri, isDelegation: false, delegationDepth, nextCatalogDepth + 1, externalLoader);
                    if (next is null)
                        continue;

                    if (ContainsActive(chain, next))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic nextCatalog reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (next.TryResolveExternalCore(publicId, publicIdString, systemId, systemIdString, externalLoader, delegationDepth, nextCatalogDepth + 1, out resolvedUri))
                        return true;
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolvePublicLocalOnly(
        ReadOnlySpan<char> publicId,
        string? publicIdString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool delegated)
    {
        if (XmlCatalogIdentifier.IsUrnPublicId(publicId))
            return TryResolveUnwrappedPublicLocalOnly(publicId, publicIdString, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);

        if (XmlCatalogIdentifier.NeedsPublicIdNormalization(publicId))
            return TryResolveNormalizedPublicLocalOnlySlow(publicId, publicIdString, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);

        return TryResolveNormalizedPublicLocalOnly(publicId, publicIdString, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryResolveUnwrappedPublicLocalOnly(
        ReadOnlySpan<char> publicId,
        string? publicIdString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool delegated)
    {
        int cap = Math.Max(publicId.Length * 2, 16);
        if (cap <= 256)
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan();
            if (XmlCatalogIdentifier.TryUnwrapUrnPublicId(publicId, buf, out int written))
                return TryResolveNormalizedPublicLocalOnly(buf[..written], normalizedString: null, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
        }

        string unwrapped = XmlCatalogIdentifier.UnwrapUrnPublicId(publicIdString ?? publicId.ToString());
        return TryResolveNormalizedPublicLocalOnly(unwrapped.AsSpan(), unwrapped, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryResolveNormalizedPublicLocalOnlySlow(
        ReadOnlySpan<char> publicId,
        string? publicIdString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool delegated)
    {
        if (publicId.Length <= 256)
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan();
            if (XmlCatalogIdentifier.TryNormalizePublicId(publicId, buf, out int written))
                return TryResolveNormalizedPublicLocalOnly(buf[..written], normalizedString: null, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
        }

        string normalized = XmlCatalogIdentifier.NormalizePublicId(publicIdString ?? publicId.ToString());
        return TryResolveNormalizedPublicLocalOnly(normalized.AsSpan(), normalized, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
    }

    private bool TryResolveNormalizedPublicLocalOnly(
        ReadOnlySpan<char> normalizedPublicId,
        string? normalizedString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool delegated)
    {
        delegated = false;
        FrozenDictionary<string, string> dict = requirePreferPublic ? _publicPreferPublic : _publicAll;
        if (dict.Count > 0)
        {
            if (normalizedString is not null)
            {
                if (dict.TryGetValue(normalizedString, out resolvedUri))
                    return true;
            }
            else if (dict.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(normalizedPublicId, out resolvedUri))
            {
                return true;
            }
        }

        XmlCatalogRadixTrie delegateTrie = requirePreferPublic ? _delegatePublicPreferPublicTrie : _delegatePublicAllTrie;
        if (!delegateTrie.IsEmpty)
        {
            DelegateEntry[] delegates = requirePreferPublic ? _delegatePublicPreferPublic : _delegatePublicAll;
            return TryResolveDelegatedPublic(delegateTrie, delegates, normalizedPublicId, normalizedString, requirePreferPublic, externalLoader, delegationDepth, out resolvedUri, out delegated);
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveDelegatedPublic(
        XmlCatalogRadixTrie delegateTrie,
        DelegateEntry[] delegates,
        ReadOnlySpan<char> normalizedPublicId,
        string? normalizedString,
        bool requirePreferPublic,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool matchedAny)
    {
        int term = delegateTrie.FindLastTerminal(normalizedPublicId);
        if (term < 0)
        {
            matchedAny = false;
            resolvedUri = null;
            return false;
        }

        matchedAny = true;
        List<XmlCatalog> chain = PushActive(this);
        try
        {
            while (term >= 0)
            {
                delegateTrie.GetTerminal(term, out int start, out int count, out int prev);
                int end = start + count;
                for (int i = start; i < end; i++)
                {
                    ref readonly DelegateEntry entry = ref delegates[i];
                    if (delegationDepth >= _maxDelegationDepth)
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException($"Maximum delegation depth ({XmlCatalogIdentifier.FormatInt(_maxDelegationDepth)}) exceeded.", XmlCatalogFailureKind.MaxDelegationDepthExceeded);
                        resolvedUri = null;
                        return false;
                    }

                    XmlCatalog? child = ResolveChildCatalog(entry.CompiledCatalog, entry.CatalogUri, BaseUri, isDelegation: true, delegationDepth + 1, nextCatalogDepth: 0, externalLoader);
                    if (child is null)
                        continue;

                    if (ContainsActive(chain, child))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic delegatePublic reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (child.TryResolveNormalizedPublic(normalizedPublicId, normalizedString, requirePreferPublic, externalLoader, delegationDepth + 1, nextCatalogDepth: 0, out resolvedUri))
                        return true;
                }

                term = prev;
            }
        }
        finally
        {
            chain.RemoveAt(chain.Count - 1);
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveDelegatedSystem(
        XmlCatalogRadixTrie delegateTrie,
        DelegateEntry[] delegates,
        ReadOnlySpan<char> systemId,
        string? systemIdString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool matchedAny)
    {
        int term = delegateTrie.FindLastTerminal(systemId);
        if (term < 0)
        {
            matchedAny = false;
            resolvedUri = null;
            return false;
        }

        matchedAny = true;
        List<XmlCatalog> chain = PushActive(this);
        try
        {
            while (term >= 0)
            {
                delegateTrie.GetTerminal(term, out int start, out int count, out int prev);
                int end = start + count;
                for (int i = start; i < end; i++)
                {
                    ref readonly DelegateEntry entry = ref delegates[i];
                    if (delegationDepth >= _maxDelegationDepth)
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException($"Maximum delegation depth ({XmlCatalogIdentifier.FormatInt(_maxDelegationDepth)}) exceeded.", XmlCatalogFailureKind.MaxDelegationDepthExceeded);
                        resolvedUri = null;
                        return false;
                    }

                    XmlCatalog? child = ResolveChildCatalog(entry.CompiledCatalog, entry.CatalogUri, BaseUri, isDelegation: true, delegationDepth + 1, nextCatalogDepth: 0, externalLoader);
                    if (child is null)
                        continue;

                    if (ContainsActive(chain, child))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic delegateSystem reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (child.TryResolveSystemCore(systemId, systemIdString, externalLoader, delegationDepth + 1, nextCatalogDepth: 0, out resolvedUri))
                        return true;
                }

                term = prev;
            }
        }
        finally
        {
            chain.RemoveAt(chain.Count - 1);
        }

        resolvedUri = null;
        return false;
    }

    private bool TryResolveDelegatedUri(
        XmlCatalogRadixTrie delegateTrie,
        DelegateEntry[] delegates,
        ReadOnlySpan<char> uri,
        string? uriString,
        ExternalCatalogLoader? externalLoader,
        int delegationDepth,
        [NotNullWhen(true)] out string? resolvedUri,
        out bool matchedAny)
    {
        int term = delegateTrie.FindLastTerminal(uri);
        if (term < 0)
        {
            matchedAny = false;
            resolvedUri = null;
            return false;
        }

        matchedAny = true;
        List<XmlCatalog> chain = PushActive(this);
        try
        {
            while (term >= 0)
            {
                delegateTrie.GetTerminal(term, out int start, out int count, out int prev);
                int end = start + count;
                for (int i = start; i < end; i++)
                {
                    ref readonly DelegateEntry entry = ref delegates[i];
                    if (delegationDepth >= _maxDelegationDepth)
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException($"Maximum delegation depth ({XmlCatalogIdentifier.FormatInt(_maxDelegationDepth)}) exceeded.", XmlCatalogFailureKind.MaxDelegationDepthExceeded);
                        resolvedUri = null;
                        return false;
                    }

                    XmlCatalog? child = ResolveChildCatalog(entry.CompiledCatalog, entry.CatalogUri, BaseUri, isDelegation: true, delegationDepth + 1, nextCatalogDepth: 0, externalLoader);
                    if (child is null)
                        continue;

                    if (ContainsActive(chain, child))
                    {
                        if (externalLoader is not null)
                            throw new XmlCatalogException("Cyclic delegateURI reference detected.", XmlCatalogFailureKind.CyclicReference);
                        continue;
                    }

                    if (child.TryResolveUriCore(uri, uriString, externalLoader, delegationDepth + 1, nextCatalogDepth: 0, out resolvedUri))
                        return true;
                }

                term = prev;
            }
        }
        finally
        {
            chain.RemoveAt(chain.Count - 1);
        }

        resolvedUri = null;
        return false;
    }

    private static bool TryMatchRewrite(XmlCatalogRadixTrie trie, RewriteEntry[] entries, ReadOnlySpan<char> value, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (trie.TryMatchLongest(value, out int index))
        {
            ref readonly RewriteEntry entry = ref entries[index];
            ReadOnlySpan<char> remainder = value[entry.Prefix.Length..];
            resolvedUri = remainder.IsEmpty
                ? entry.RewritePrefix
                : string.Concat(entry.RewritePrefix.AsSpan(), remainder);
            return true;
        }

        resolvedUri = null;
        return false;
    }

    private static bool TryMatchSuffix(XmlCatalogRadixTrie trie, SuffixEntry[] entries, ReadOnlySpan<char> value, [NotNullWhen(true)] out string? resolvedUri)
    {
        if (trie.TryMatchLongestReversed(value, out int index))
        {
            resolvedUri = entries[index].Uri;
            return true;
        }

        resolvedUri = null;
        return false;
    }

    private static XmlCatalog? ResolveChildCatalog(
        XmlCatalog? precompiled,
        string catalogUri,
        string? parentCatalogUri,
        bool isDelegation,
        int delegationDepth,
        int nextCatalogDepth,
        ExternalCatalogLoader? externalLoader) =>
        precompiled ?? externalLoader?.Invoke(catalogUri, parentCatalogUri, isDelegation, delegationDepth, nextCatalogDepth);

    private static List<XmlCatalog> PushActive(XmlCatalog catalog)
    {
        List<XmlCatalog> chain = t_activeChain ??= new List<XmlCatalog>(8);
        chain.Add(catalog);
        return chain;
    }

    private static bool ContainsActive(List<XmlCatalog> chain, XmlCatalog target)
    {
        for (int i = 0; i < chain.Count; i++)
        {
            if (ReferenceEquals(chain[i], target))
                return true;
        }

        return false;
    }

    internal readonly record struct RewriteEntry(string Prefix, string RewritePrefix);

    internal readonly record struct SuffixEntry(string Suffix, string Uri);

    internal readonly record struct DelegateEntry(string Prefix, string CatalogUri, XmlCatalog? CompiledCatalog);

    internal readonly record struct NextCatalogEntry(string CatalogUri, XmlCatalog? CompiledCatalog);
}
