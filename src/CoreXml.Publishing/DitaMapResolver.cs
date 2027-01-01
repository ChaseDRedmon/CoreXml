using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.DtdInfoset;
using System.Text;

namespace CoreXml.Publishing;

/// <summary>Matches OASIS DITA <c>@class</c> specialization token strings cleanly without substring false positives.</summary>
public static class DitaElementClassifier
{
    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="classAttribute"/> contains the exact space-delimited
    /// DITA specialization token (for example, <c>"topic/p"</c> or <c>"map/topicref"</c>).
    /// </summary>
    public static bool HasClass(string? classAttribute, string token)
    {
        if (string.IsNullOrWhiteSpace(classAttribute) || string.IsNullOrWhiteSpace(token))
            return false;

        ReadOnlySpan<char> remaining = classAttribute.AsSpan().Trim();
        // DITA @class starts with "- " (structural) or "+ " (domain).
        if (remaining.Length >= 2 && (remaining[0] == '-' || remaining[0] == '+') && char.IsWhiteSpace(remaining[1]))
            remaining = remaining[1..].TrimStart();

        ReadOnlySpan<char> target = token.AsSpan().Trim();
        while (!remaining.IsEmpty)
        {
            int ws = remaining.IndexOfAny([' ', '\t', '\r', '\n']);
            ReadOnlySpan<char> current = ws >= 0 ? remaining[..ws] : remaining;
            if (current.SequenceEqual(target))
                return true;

            if (ws < 0)
                break;
            remaining = remaining[(ws + 1)..].TrimStart();
        }

        return false;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="element"/>'s <c>@class</c> attribute matches <paramref name="token"/>.</summary>
    public static bool HasClass(XmlElementView element, string token) =>
        HasClass(element.GetAttribute("class"), token);

    /// <summary>Returns all space-delimited specialization tokens from a DITA <c>@class</c> value.</summary>
    public static IReadOnlyList<string> GetClassTokens(string? classAttribute)
    {
        if (string.IsNullOrWhiteSpace(classAttribute))
            return [];

        string trimmed = classAttribute.Trim();
        if (trimmed.Length >= 2 && (trimmed[0] == '-' || trimmed[0] == '+') && char.IsWhiteSpace(trimmed[1]))
            trimmed = trimmed[1..].TrimStart();

        return trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }
}

/// <summary>DITAVAL filtering action for matching conditional attributes.</summary>
public enum DitavalAction
{
    /// <summary>Include matching elements.</summary>
    Include = 0,

    /// <summary>Exclude matching elements.</summary>
    Exclude = 1,

    /// <summary>Include matching elements and pass attribute through for downstream rendering.</summary>
    Passthrough = 2,

    /// <summary>Include matching elements and apply flagging metadata.</summary>
    Flag = 3,
}

/// <summary>A single DITAVAL <c>&lt;prop&gt;</c> conditional processing rule.</summary>
public sealed record DitavalRule(string? AttributeName, string? Value, DitavalAction Action);

/// <summary>
/// OASIS DITAVAL conditional processing filter (DTD prohibited).
/// Rejects duplicate conflicting rules targeting the same <c>(att, val)</c> pair.
/// </summary>
public sealed class DitavalFilter
{
    private static readonly string[] s_defaultConditionalAttributes =
    [
        "audience", "platform", "product", "props", "otherprops", "rev", "deliveryTarget",
    ];

    private readonly Dictionary<string, Dictionary<string, DitavalAction>> _specificRules;
    private readonly Dictionary<string, DitavalAction> _defaultByAttribute;
    private readonly DitavalAction _globalDefault;
    private readonly HashSet<string> _trackedAttributes;

    private DitavalFilter(
        Dictionary<string, Dictionary<string, DitavalAction>> specificRules,
        Dictionary<string, DitavalAction> defaultByAttribute,
        DitavalAction globalDefault,
        HashSet<string> trackedAttributes)
    {
        _specificRules = specificRules;
        _defaultByAttribute = defaultByAttribute;
        _globalDefault = globalDefault;
        _trackedAttributes = trackedAttributes;
    }

    /// <summary>Gets an empty filter that includes all elements.</summary>
    public static DitavalFilter IncludeAll { get; } = new(
        [with(StringComparer.Ordinal)],
        [with(StringComparer.Ordinal)],
        DitavalAction.Include,
        new HashSet<string>(s_defaultConditionalAttributes, StringComparer.Ordinal));

    /// <summary>Parses a DITAVAL XML document with DTD processing strictly prohibited.</summary>
    public static DitavalFilter Parse(ReadOnlySpan<byte> utf8Xml, int maxBytes = 1024 * 1024)
    {
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = 32,
        };

        XmlDocument doc;
        try
        {
            doc = XmlDocument.Parse(utf8Xml, readerOptions, maxBytes);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new PublishingException(PublishingFailureKind.DtdProhibited, $"Invalid DITAVAL XML: {ex.Message}", innerException: ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new PublishingException(PublishingFailureKind.InvalidXml, $"Invalid DITAVAL XML: {ex.Message}", innerException: ex);
        }

        using (doc)
        {
            XmlElementView root = doc.RootElement;
            if (!root.LocalNameEquals("val"u8))
                throw new PublishingException(PublishingFailureKind.InvalidXml, $"Expected DITAVAL root <val>, found '{root.LocalName}'.");

            var specific = new Dictionary<string, Dictionary<string, DitavalAction>>(StringComparer.Ordinal);
            var defaultByAtt = new Dictionary<string, DitavalAction>(StringComparer.Ordinal);
            var tracked = new HashSet<string>(s_defaultConditionalAttributes, StringComparer.Ordinal);
            DitavalAction? globalDefault = null;

            foreach (XmlElementView el in root.EnumerateElements())
            {
                if (!el.LocalNameEquals("prop"u8))
                    continue;

                string? att = el.GetAttribute("att");
                string? val = el.GetAttribute("val");
                string? actionText = el.GetAttribute("action");

                DitavalAction action = actionText switch
                {
                    "include" => DitavalAction.Include,
                    "exclude" => DitavalAction.Exclude,
                    "passthrough" => DitavalAction.Passthrough,
                    "flag" => DitavalAction.Flag,
                    _ => throw new PublishingException(PublishingFailureKind.InvalidXml, $"Invalid DITAVAL action '{actionText ?? "<missing>"}'."),
                };

                if (string.IsNullOrEmpty(att))
                {
                    if (!string.IsNullOrEmpty(val))
                        throw new PublishingException(PublishingFailureKind.InvalidXml, "DITAVAL <prop> with 'val' must also specify 'att'.");
                    if (globalDefault is not null)
                        throw new PublishingException(PublishingFailureKind.DuplicateDefinition, "Duplicate global default DITAVAL <prop> rule.");
                    globalDefault = action;
                    continue;
                }

                tracked.Add(att);
                if (string.IsNullOrEmpty(val))
                {
                    if (!defaultByAtt.TryAdd(att, action))
                        throw new PublishingException(PublishingFailureKind.DuplicateDefinition, $"Duplicate default DITAVAL <prop> rule for attribute '{att}'.");
                }
                else
                {
                    ref Dictionary<string, DitavalAction>? byVal = ref CollectionsMarshal.GetValueRefOrAddDefault(specific, att, out _);
                    byVal ??= [with(StringComparer.Ordinal)];
                    if (!byVal.TryAdd(val, action))
                        throw new PublishingException(PublishingFailureKind.DuplicateDefinition, $"Duplicate DITAVAL <prop> rule for '{att}={val}'.");
                }
            }

            return new DitavalFilter(specific, defaultByAtt, globalDefault ?? DitavalAction.Include, tracked);
        }
    }

    /// <summary>Parses a DITAVAL XML string with DTD processing strictly prohibited.</summary>
    public static DitavalFilter Parse(string xml, int maxBytes = 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(xml);
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new PublishingException(PublishingFailureKind.InvalidXml, $"Invalid DITAVAL XML: {ex.Message}", innerException: ex);
        }

        return Parse(utf8, maxBytes);
    }

    /// <summary>
    /// Evaluates whether <paramref name="element"/> is included according to OASIS DITAVAL semantics:
    /// an element is excluded if any conditional attribute present on it has all of its tokens evaluate to <see cref="DitavalAction.Exclude"/>.
    /// </summary>
    public bool ShouldInclude(XmlElementView element)
    {
        foreach (string att in _trackedAttributes)
        {
            string? value = element.GetAttribute(att);
            if (string.IsNullOrWhiteSpace(value))
                continue;

            ReadOnlySpan<char> span = value.AsSpan();
            bool anyIncluded = false;
            int pos = 0;
            while (pos < span.Length)
            {
                while (pos < span.Length && char.IsWhiteSpace(span[pos]))
                    pos++;
                if (pos >= span.Length)
                    break;
                int start = pos;
                while (pos < span.Length && !char.IsWhiteSpace(span[pos]))
                    pos++;

                DitavalAction action = EvaluateToken(att, span[start..pos]);
                if (action != DitavalAction.Exclude)
                {
                    anyIncluded = true;
                    break;
                }
            }

            if (!anyIncluded)
                return false;
        }

        return true;
    }

    private DitavalAction EvaluateToken(string att, ReadOnlySpan<char> val)
    {
        if (_specificRules.TryGetValue(att, out Dictionary<string, DitavalAction>? byVal) &&
            byVal.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(val, out DitavalAction specific))
        {
            return specific;
        }
        if (_defaultByAttribute.TryGetValue(att, out DitavalAction attDefault))
            return attDefault;
        return _globalDefault;
    }
}

/// <summary>Options controlling <see cref="DitaMapResolver"/> parsing, DTD Infoset opt-in, keyscopes, and bomb caps.</summary>
public sealed class DitaMapOptions
{
    /// <summary>Gets or sets the maximum map/submap nesting and conref recursion depth. Defaults to <c>32</c>.</summary>
    public int MaxDepth { get; set; } = 32;

    /// <summary>Gets or sets the maximum XML element nesting depth enforced when parsing DITA map and topic documents. Defaults to <c>64</c>.</summary>
    public int MaxXmlDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of topic entries resolved from a map. Defaults to <c>10,000</c>.</summary>
    public int MaxTopics { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum aggregate <c>conref</c>/<c>conkeyref</c> expansions allowed. Defaults to <c>10,000</c>.</summary>
    public int MaxConrefExpansions { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum keyscope nesting depth. Defaults to <c>16</c>.</summary>
    public int MaxKeyscopeDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum total key definitions retained. Defaults to <c>20,000</c>.</summary>
    public int MaxKeys { get; set; } = 20_000;

    /// <summary>Gets or sets the maximum UTF-8 bytes per resolved DITA map or topic document. Defaults to 8 MiB.</summary>
    public int MaxDocumentBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets the maximum characters produced by DTD entity expansion when <see cref="DtdResolver"/> is supplied. Defaults to 1 MiB chars.</summary>
    public long MaxCharactersFromEntities { get; set; } = 1_048_576;

    /// <summary>Gets or sets the optional catalog-jailed DTD resolver for opt-in DITA <c>@class</c>/<c>@domains</c> attribute defaulting. Zero network fetches occur.</summary>
    public CatalogJailedDtdResolver? DtdResolver { get; set; }

    /// <summary>Gets or sets whether internal DTD subsets are allowed when <see cref="DtdResolver"/> is configured. Defaults to <see langword="false"/>.</summary>
    public bool AllowInternalSubset { get; set; }

    /// <summary>Gets or sets an optional allowlisted named character entity table for <see cref="DtdInfosetReader"/>.</summary>
    public DtdNamedEntityTable? NamedEntityTable { get; set; }

    /// <summary>Gets or sets an optional DITAVAL conditional filter.</summary>
    public DitavalFilter? DitavalFilter { get; set; }

    /// <summary>Gets or sets whether the resolver runs in pre-release DITA 2.0 compatibility mode (default <see langword="false"/> for DITA 1.3).</summary>
    public bool IsPreReleaseDita20 { get; set; }

    /// <summary>Gets or sets whether exceptions and diagnostics suppress untrusted wire values, URIs, and raw inner exceptions. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal DitaMapOptions ValidateAndClone()
    {
        if (MaxDepth is <= 0 or > 1024) throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxXmlDepth is <= 0 or > 1024) throw new InvalidOperationException("MaxXmlDepth must be between 1 and 1024.");
        if (MaxTopics <= 0) throw new InvalidOperationException("MaxTopics must be positive.");
        if (MaxConrefExpansions <= 0) throw new InvalidOperationException("MaxConrefExpansions must be positive.");
        if (MaxKeyscopeDepth is <= 0 or > 1024) throw new InvalidOperationException("MaxKeyscopeDepth must be between 1 and 1024.");
        if (MaxKeys <= 0) throw new InvalidOperationException("MaxKeys must be positive.");
        if (MaxDocumentBytes <= 0) throw new InvalidOperationException("MaxDocumentBytes must be positive.");
        if (MaxCharactersFromEntities <= 0) throw new InvalidOperationException("MaxCharactersFromEntities must be positive.");

        return new DitaMapOptions
        {
            MaxDepth = MaxDepth,
            MaxXmlDepth = MaxXmlDepth,
            MaxTopics = MaxTopics,
            MaxConrefExpansions = MaxConrefExpansions,
            MaxKeyscopeDepth = MaxKeyscopeDepth,
            MaxKeys = MaxKeys,
            MaxDocumentBytes = MaxDocumentBytes,
            MaxCharactersFromEntities = MaxCharactersFromEntities,
            DtdResolver = DtdResolver,
            AllowInternalSubset = AllowInternalSubset,
            NamedEntityTable = NamedEntityTable,
            DitavalFilter = DitavalFilter,
            IsPreReleaseDita20 = IsPreReleaseDita20,
            PrivacySafeDiagnostics = PrivacySafeDiagnostics,
        };
    }
}

/// <summary>Resolved DITA key definition bound within a keyscope.</summary>
public sealed record DitaKeyDefinition(string KeyName, string? Href, string? KeywordText, string? ResolvedUri, string ScopePath);

/// <summary>Resolved topic reference emitted by <see cref="DitaMapResolver"/>.</summary>
public sealed record DitaResolvedTopic(
    string Href,
    string? ResolvedUri,
    string? Title,
    string ClassAttribute,
    int Depth,
    string KeyscopePath,
    bool ExcludedByDitaval,
    string ResolvedText,
    int ConrefExpansions);

/// <summary>Result of resolving a DITA 1.3 or pre-release 2.0 map.</summary>
public sealed class DitaResolvedMap
{
    /// <summary>Initializes a new <see cref="DitaResolvedMap"/>.</summary>
    public DitaResolvedMap(
        string? title,
        string rootClass,
        bool isDita20PreRelease,
        IReadOnlyList<DitaResolvedTopic> topics,
        IReadOnlyDictionary<string, DitaKeyDefinition> keys,
        int totalConrefExpansions,
        IReadOnlyList<PublishingDiagnostic> diagnostics)
    {
        Title = title;
        RootClass = rootClass;
        IsDita20PreRelease = isDita20PreRelease;
        Topics = topics;
        Keys = keys;
        TotalConrefExpansions = totalConrefExpansions;
        Diagnostics = diagnostics;
    }

    /// <summary>Gets the map title, if present.</summary>
    public string? Title { get; }

    /// <summary>Gets the root element's <c>@class</c> attribute (defaulted via catalog DTD when configured).</summary>
    public string RootClass { get; }

    /// <summary>Gets a value indicating whether pre-release DITA 2.0 compatibility mode was enabled.</summary>
    public bool IsDita20PreRelease { get; }

    /// <summary>Gets all resolved topic entries in document order (filtered items flagged or omitted).</summary>
    public IReadOnlyList<DitaResolvedTopic> Topics { get; }

    /// <summary>Gets the root-visible key table (including upward-propagated scope-qualified keys such as <c>scopeA.key</c>).</summary>
    public IReadOnlyDictionary<string, DitaKeyDefinition> Keys { get; }

    /// <summary>Gets the total count of <c>conref</c>/<c>conkeyref</c> expansions performed.</summary>
    public int TotalConrefExpansions { get; }

    /// <summary>Gets non-fatal diagnostics collected during resolution.</summary>
    public IReadOnlyList<PublishingDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Offline DITA 1.3 / pre-release 2.0 map resolver with opt-in <see cref="DtdInfosetReader"/> +
/// <see cref="CatalogJailedDtdResolver"/> <c>@class</c> dispatch, <c>keyscope</c> precedence,
/// <see cref="DitavalFilter"/> conditional processing, and cycle/depth/expansion-bounded
/// <c>conref</c> and <c>conkeyref</c> expansion.
/// </summary>
public sealed class DitaMapResolver
{
    private readonly Func<string, ReadOnlyMemory<byte>?> _resourceProvider;
    private readonly DitaMapOptions _options;

    /// <summary>Initializes a resolver backed by a fail-closed <see cref="CatalogRestrictedResolver"/> (zero ambient filesystem or network access).</summary>
    public DitaMapResolver(CatalogRestrictedResolver catalogResolver, DitaMapOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalogResolver);
        _options = (options ?? new DitaMapOptions()).ValidateAndClone();
        _resourceProvider = uri =>
            catalogResolver.ResolveUriOrSystemBytes(uri, out ReadOnlyMemory<byte> bytes, out _) == CatalogResolutionStatus.Resolved
                ? (ReadOnlyMemory<byte>?)bytes
                : null;
    }

    /// <summary>Initializes a resolver backed by an explicit in-memory resource dictionary provider (zero filesystem or network access).</summary>
    public DitaMapResolver(Func<string, ReadOnlyMemory<byte>?> resourceProvider, DitaMapOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(resourceProvider);
        _options = (options ?? new DitaMapOptions()).ValidateAndClone();
        _resourceProvider = resourceProvider;
    }

    /// <summary>Resolves a DITA map at <paramref name="mapUri"/> through the configured offline provider.</summary>
    public DitaResolvedMap Resolve(string mapUri)
    {
        ArgumentException.ThrowIfNullOrEmpty(mapUri);

        if (!PublishingPathGuard.TryResolveVirtualReference(null, mapUri, 1024, out string? normMapUri, out _, out string? reason, out PublishingFailureKind fk))
        {
            throw new PublishingException(
                fk,
                _options.PrivacySafeDiagnostics ? "Invalid DITA map URI." : $"Invalid DITA map URI '{mapUri}': {reason}",
                _options.PrivacySafeDiagnostics ? null : mapUri);
        }

        var ctx = new ResolutionContext(_resourceProvider, _options);
        byte[] mapBytes = ctx.LoadDocumentBytes(normMapUri);
        (XmlDocument doc, DtdInfosetDocument? dtdDoc) = ctx.ParseDocument(mapBytes, normMapUri);
        using (dtdDoc)
        using (doc)
        {
            XmlElementView root = doc.RootElement;
            string rootClass = root.GetAttribute("class") ?? string.Empty;
            if (!DitaElementClassifier.HasClass(rootClass, "map/map") && !root.LocalNameEquals("map"u8))
            {
                throw new PublishingException(
                    PublishingFailureKind.InvalidXml,
                    _options.PrivacySafeDiagnostics ? "Expected DITA map root (class 'map/map' or <map>)." : $"Expected DITA map root (class 'map/map' or <map>), found '{root.LocalName}'.",
                    _options.PrivacySafeDiagnostics ? null : normMapUri);
            }

            string? mapTitle = root.GetAttribute("title");
            if (string.IsNullOrWhiteSpace(mapTitle))
            {
                foreach (XmlElementView child in root.EnumerateElements())
                {
                    if (IsTitleElement(child))
                    {
                        mapTitle = child.GetInnerText().Trim();
                        break;
                    }
                }
            }

            string? rootKeyscope = root.GetAttribute("keyscope");
            var rootScope = new KeyScope(parent: null, scopeName: FirstScopeToken(rootKeyscope));

            // Pass 1: collect key definitions with OASIS DITA parent-wins precedence and upward qualified propagation.
            ctx.CollectKeysRecursive(root, normMapUri, rootScope, scopeDepth: 0, mapDepth: 0, activeMaps: [with(StringComparer.Ordinal), normMapUri]);

            // Pass 2: traverse topicrefs, apply DITAVAL filtering, load topics, and expand conref/conkeyref.
            var topics = new List<DitaResolvedTopic>();
            ctx.TraverseMapRecursive(root, normMapUri, rootScope, mapDepth: 0, activeMaps: [with(StringComparer.Ordinal), normMapUri], topics);

            return new DitaResolvedMap(
                mapTitle,
                rootClass,
                _options.IsPreReleaseDita20,
                topics,
                rootScope.FlattenEffectiveKeys(),
                ctx.ConrefExpansions,
                ctx.Diagnostics);
        }
    }

    private static bool IsTopicRefElement(XmlElementView el) =>
        DitaElementClassifier.HasClass(el, "map/topicref")
        || el.LocalNameEquals("topicref"u8)
        || el.LocalNameEquals("keydef"u8)
        || el.LocalNameEquals("topicgroup"u8)
        || el.LocalNameEquals("mapref"u8)
        || el.LocalNameEquals("chapter"u8);

    private static bool IsKeyDefElement(XmlElementView el) =>
        el.GetAttribute("keys") is { Length: > 0 } && (DitaElementClassifier.HasClass(el, "map/topicref") || el.LocalNameEquals("keydef"u8) || el.LocalNameEquals("topicref"u8));

    private static bool IsTitleElement(XmlElementView el) =>
        DitaElementClassifier.HasClass(el, "topic/title") || el.LocalNameEquals("title"u8);

    private static string? FirstScopeToken(string? keyscopeAttr)
    {
        if (string.IsNullOrWhiteSpace(keyscopeAttr))
            return null;
        string[] parts = keyscopeAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : null;
    }

    private sealed class KeyScope
    {
        private readonly Dictionary<string, DitaKeyDefinition> _localKeys = [with(StringComparer.Ordinal)];
        private Dictionary<(string DocUri, int ElementOrder), KeyScope>? _children;

        public KeyScope(KeyScope? parent, string? scopeName)
        {
            Parent = parent;
            ScopeName = scopeName;
            ScopePath = string.IsNullOrEmpty(scopeName)
                ? (parent?.ScopePath ?? string.Empty)
                : (string.IsNullOrEmpty(parent?.ScopePath) ? scopeName : $"{parent.ScopePath}.{scopeName}");
        }

        public KeyScope? Parent { get; }
        public string? ScopeName { get; }
        public string ScopePath { get; }

        public KeyScope GetOrCreateChild(string docUri, int elementOrder, string? scopeName)
        {
            _children ??= [];
            var key = (docUri, elementOrder);
            if (_children.TryGetValue(key, out KeyScope? existing))
                return existing;

            var child = new KeyScope(this, scopeName);
            _children[key] = child;
            return child;
        }

        public void RegisterKey(string keyName, DitaKeyDefinition def, ref int totalKeys, int maxKeys)
        {
            // OASIS DITA 1.3 precedence: earlier / parent definitions win over later / child definitions.
            if (totalKeys < maxKeys)
            {
                ref DitaKeyDefinition? slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_localKeys, keyName, out bool exists);
                if (!exists)
                {
                    slot = def;
                    totalKeys++;
                }
            }
            else if (!_localKeys.ContainsKey(keyName))
            {
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Key definition count exceeded MaxKeys ({maxKeys})."));
            }

            // Upward propagation of scope-qualified keys (e.g. scopeA.k1) to parent scopes.
            if (Parent is not null && !string.IsNullOrEmpty(ScopeName))
            {
                string qualified = $"{ScopeName}.{keyName}";
                Parent.RegisterKey(qualified, def with { KeyName = qualified }, ref totalKeys, maxKeys);
            }
        }

        public bool TryResolve(string keyName, out DitaKeyDefinition? def)
        {
            // Walk up to root first so parent scope definitions win per OASIS DITA 1.3 §2.3.4.2.
            bool hasFound = false;
            DitaKeyDefinition? found = null;
            for (KeyScope? cur = this; cur is not null; cur = cur.Parent)
            {
                if (cur._localKeys.TryGetValue(keyName, out DitaKeyDefinition? candidate))
                {
                    found = candidate;
                    hasFound = true;
                }
            }

            if (hasFound)
            {
                def = found;
                return true;
            }

            def = null;
            return false;
        }

        public Dictionary<string, DitaKeyDefinition> FlattenEffectiveKeys()
        {
            var result = new Dictionary<string, DitaKeyDefinition>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, DitaKeyDefinition> kvp in _localKeys)
                result[kvp.Key] = kvp.Value;
            return result;
        }
    }

    private sealed class ResolutionContext
    {
        private readonly Func<string, ReadOnlyMemory<byte>?> _provider;
        private readonly DitaMapOptions _options;
        private readonly Dictionary<string, byte[]> _docByteCache = [with(StringComparer.Ordinal)];
        private int _totalKeys;

        public ResolutionContext(Func<string, ReadOnlyMemory<byte>?> provider, DitaMapOptions options)
        {
            _provider = provider;
            _options = options;
        }

        public int ConrefExpansions { get; private set; }
        public List<PublishingDiagnostic> Diagnostics { get; } = [];

        public byte[] LoadDocumentBytes(string normalizedUri)
        {
            if (_docByteCache.TryGetValue(normalizedUri, out byte[]? cached))
                return cached;

            ReadOnlyMemory<byte>? raw;
            try
            {
                raw = _provider(normalizedUri);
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
                throw CreateDitaException(fk, "DITA catalog resolution rejected resource.", normalizedUri, ex);
            }

            if (raw is null)
            {
                throw new PublishingException(
                    PublishingFailureKind.UnresolvedReference,
                    _options.PrivacySafeDiagnostics ? "Offline DITA resource was not found." : $"Offline DITA resource '{normalizedUri}' was not found.",
                    _options.PrivacySafeDiagnostics ? null : normalizedUri);
            }

            if (raw.Value.Length > _options.MaxDocumentBytes)
            {
                throw new PublishingException(
                    PublishingFailureKind.LimitExceeded,
                    _options.PrivacySafeDiagnostics
                        ? string.Create(CultureInfo.InvariantCulture, $"DITA resource exceeds MaxDocumentBytes ({_options.MaxDocumentBytes}).")
                        : string.Create(CultureInfo.InvariantCulture, $"DITA resource '{normalizedUri}' exceeds MaxDocumentBytes ({_options.MaxDocumentBytes})."),
                    _options.PrivacySafeDiagnostics ? null : normalizedUri);
            }

            byte[] bytes = raw.Value.ToArray();
            _docByteCache[normalizedUri] = bytes;
            return bytes;
        }

        private PublishingException CreateDitaException(PublishingFailureKind kind, string safeMessage, string uri, Exception ex) =>
            new(kind, _options.PrivacySafeDiagnostics ? safeMessage : $"{safeMessage} ('{uri}'): {ex.Message}", _options.PrivacySafeDiagnostics ? null : uri, _options.PrivacySafeDiagnostics ? null : ex);

        public (XmlDocument Document, DtdInfosetDocument? DtdDocument) ParseDocument(byte[] utf8Bytes, string uri)
        {
            if (_options.DtdResolver is not null)
            {
                var dtdOpts = new DtdInfosetOptions
                {
                    ExternalDtdResolver = _options.DtdResolver,
                    AllowInternalSubset = _options.AllowInternalSubset,
                    IncludeDefaultAttributes = true,
                    NamedEntityTable = _options.NamedEntityTable,
                    MaxDepth = _options.MaxXmlDepth,
                    MaxCharactersInDocument = _options.MaxDocumentBytes,
                    MaxCharactersFromEntities = _options.MaxCharactersFromEntities,
                    MaxOutputBytes = (int)Math.Min((long)_options.MaxDocumentBytes * 2, int.MaxValue),
                    BaseUri = uri,
                };

                try
                {
                    DtdInfosetDocument infoset = DtdInfosetReader.Parse(utf8Bytes, dtdOpts);
                    return (infoset.Document, infoset);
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
                    throw CreateDitaException(fk, "Rejected DITA DTD catalog resource.", uri, ex);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
                {
                    throw CreateDitaException(PublishingFailureKind.DtdProhibited, "Prohibited DTD construct in DITA document.", uri, ex);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded)
                {
                    throw CreateDitaException(PublishingFailureKind.InvalidXml, "DITA document exceeded MaxXmlDepth.", uri, ex);
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException)
                {
                    throw CreateDitaException(PublishingFailureKind.InvalidXml, "Failed to parse DITA document with DTD Infoset.", uri, ex);
                }
                catch (InvalidOperationException ex)
                {
                    throw CreateDitaException(PublishingFailureKind.LimitExceeded, "Rejected DITA document.", uri, ex);
                }
            }

            var xmlOpts = new Utf8XmlReaderOptions
            {
                MaxDepth = _options.MaxXmlDepth,
            };

            try
            {
                return (XmlDocument.Parse(utf8Bytes, xmlOpts, _options.MaxDocumentBytes), null);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw CreateDitaException(PublishingFailureKind.DtdProhibited, "DTD declarations are prohibited in DITA document.", uri, ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded)
            {
                throw CreateDitaException(PublishingFailureKind.InvalidXml, "DITA document exceeded MaxXmlDepth.", uri, ex);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw CreateDitaException(PublishingFailureKind.InvalidXml, "Failed to parse DITA document.", uri, ex);
            }
        }

        public void CollectKeysRecursive(
            XmlElementView parent,
            string currentDocUri,
            KeyScope activeScope,
            int scopeDepth,
            int mapDepth,
            HashSet<string> activeMaps)
        {
            if (mapDepth > _options.MaxDepth)
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA map depth exceeded MaxDepth ({_options.MaxDepth})."), _options.PrivacySafeDiagnostics ? null : currentDocUri);

            foreach (XmlElementView el in parent.EnumerateElements())
            {
                if (_options.DitavalFilter is not null && !_options.DitavalFilter.ShouldInclude(el))
                    continue;

                string? ksAttr = el.GetAttribute("keyscope");
                KeyScope childScope = activeScope;
                int nextScopeDepth = scopeDepth;
                if (!string.IsNullOrWhiteSpace(ksAttr))
                {
                    nextScopeDepth++;
                    if (nextScopeDepth > _options.MaxKeyscopeDepth)
                        throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA keyscope nesting exceeded MaxKeyscopeDepth ({_options.MaxKeyscopeDepth})."), _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    childScope = activeScope.GetOrCreateChild(currentDocUri, el.DocumentOrder, FirstScopeToken(ksAttr));
                }

                if (IsKeyDefElement(el))
                {
                    string keysAttr = el.GetAttribute("keys")!;
                    string? href = el.GetAttribute("href");
                    string? resolvedHref = null;
                    if (!string.IsNullOrEmpty(href))
                    {
                        string? linkScope = el.GetAttribute("scope");
                        if (string.Equals(linkScope, "external", StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedHref = href;
                        }
                        else if (PublishingPathGuard.TryResolveVirtualReference(currentDocUri, href, 1024, out string? norm, out string? frag, out string? err, out PublishingFailureKind fk))
                        {
                            resolvedHref = string.IsNullOrEmpty(frag) ? norm : $"{norm}#{frag}";
                        }
                        else
                        {
                            throw new PublishingException(
                                fk,
                                _options.PrivacySafeDiagnostics ? "Invalid DITA keydef href." : $"Invalid keydef href '{href}': {err}",
                                _options.PrivacySafeDiagnostics ? null : currentDocUri);
                        }
                    }

                    string? keywordText = ExtractKeywordText(el);
                    ReadOnlySpan<char> keysSpan = keysAttr.AsSpan();
                    int keyPos = 0;
                    while (keyPos < keysSpan.Length)
                    {
                        while (keyPos < keysSpan.Length && char.IsWhiteSpace(keysSpan[keyPos]))
                            keyPos++;
                        if (keyPos >= keysSpan.Length)
                            break;
                        int keyStart = keyPos;
                        while (keyPos < keysSpan.Length && !char.IsWhiteSpace(keysSpan[keyPos]))
                            keyPos++;

                        string keyName = keysSpan[keyStart..keyPos].ToString();
                        childScope.RegisterKey(
                            keyName,
                            new DitaKeyDefinition(keyName, href, keywordText, resolvedHref, childScope.ScopePath),
                            ref _totalKeys,
                            _options.MaxKeys);
                    }
                }

                // Follow submap references for key collection.
                string? format = el.GetAttribute("format");
                string? refHref = el.GetAttribute("href");
                if (IsTopicRefElement(el) && string.Equals(format, "ditamap", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(refHref))
                {
                    if (!PublishingPathGuard.TryResolveVirtualReference(currentDocUri, refHref, 1024, out string? subMapUri, out _, out string? err, out PublishingFailureKind fk))
                        throw new PublishingException(
                            fk,
                            _options.PrivacySafeDiagnostics ? "Invalid DITA submap href." : $"Invalid submap href '{refHref}': {err}",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    if (!activeMaps.Add(subMapUri))
                        throw new PublishingException(
                            PublishingFailureKind.CycleDetected,
                            _options.PrivacySafeDiagnostics ? "Cyclic DITA submap reference detected." : $"Cyclic submap reference detected involving '{subMapUri}'.",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    try
                    {
                        byte[] subBytes = LoadDocumentBytes(subMapUri);
                        (XmlDocument subDoc, DtdInfosetDocument? subDtd) = ParseDocument(subBytes, subMapUri);
                        using (subDtd)
                        using (subDoc)
                        {
                            CollectKeysRecursive(subDoc.RootElement, subMapUri, childScope, nextScopeDepth, mapDepth + 1, activeMaps);
                        }
                    }
                    finally
                    {
                        activeMaps.Remove(subMapUri);
                    }
                }

                CollectKeysRecursive(el, currentDocUri, childScope, nextScopeDepth, mapDepth, activeMaps);
            }
        }

        public void TraverseMapRecursive(
            XmlElementView parent,
            string currentDocUri,
            KeyScope activeScope,
            int mapDepth,
            HashSet<string> activeMaps,
            List<DitaResolvedTopic> topics)
        {
            if (mapDepth > _options.MaxDepth)
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA map depth exceeded MaxDepth ({_options.MaxDepth})."), _options.PrivacySafeDiagnostics ? null : currentDocUri);

            foreach (XmlElementView el in parent.EnumerateElements())
            {
                if (!IsTopicRefElement(el) && !el.LocalNameEquals("topichead"u8))
                    continue;

                string? ksAttr = el.GetAttribute("keyscope");
                KeyScope childScope = !string.IsNullOrWhiteSpace(ksAttr)
                    ? activeScope.GetOrCreateChild(currentDocUri, el.DocumentOrder, FirstScopeToken(ksAttr))
                    : activeScope;

                bool excluded = _options.DitavalFilter is not null && !_options.DitavalFilter.ShouldInclude(el);
                if (excluded)
                {
                    topics.Add(new DitaResolvedTopic(
                        el.GetAttribute("href") ?? el.GetAttribute("keyref") ?? string.Empty,
                        ResolvedUri: null,
                        Title: el.GetAttribute("navtitle"),
                        el.GetAttribute("class") ?? string.Empty,
                        mapDepth,
                        childScope.ScopePath,
                        ExcludedByDitaval: true,
                        ResolvedText: string.Empty,
                        ConrefExpansions: 0));
                    continue;
                }

                string? format = el.GetAttribute("format");
                string? processingRole = el.GetAttribute("processing-role");
                string? href = el.GetAttribute("href");
                string? keyref = el.GetAttribute("keyref");

                bool hrefIsNormalized = false;
                if (string.IsNullOrEmpty(href) && !string.IsNullOrEmpty(keyref))
                {
                    if (childScope.TryResolve(keyref, out DitaKeyDefinition? kdef) && kdef is not null)
                    {
                        href = kdef.ResolvedUri;
                        hrefIsNormalized = true;
                    }
                    else
                    {
                        Diagnostics.Add(new PublishingDiagnostic(
                            PublishingDiagnosticSeverity.Warning,
                            "DITA_UNRESOLVED_KEYREF",
                            _options.PrivacySafeDiagnostics ? "Unresolved DITA keyref." : $"Unresolved keyref '{keyref}'.",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri));
                    }
                }

                // Pure keydef resource-only entries don't emit rendered topics.
                if (string.Equals(processingRole, "resource-only", StringComparison.OrdinalIgnoreCase) || el.LocalNameEquals("keydef"u8))
                    continue;

                if (!string.IsNullOrEmpty(href) && string.Equals(format, "ditamap", StringComparison.OrdinalIgnoreCase))
                {
                    string? refBase = hrefIsNormalized ? null : currentDocUri;
                    if (!PublishingPathGuard.TryResolveVirtualReference(refBase, href, 1024, out string? subMapUri, out _, out string? err, out PublishingFailureKind fk))
                        throw new PublishingException(
                            fk,
                            _options.PrivacySafeDiagnostics ? "Invalid DITA submap href." : $"Invalid submap href '{href}': {err}",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    if (!activeMaps.Add(subMapUri))
                        throw new PublishingException(
                            PublishingFailureKind.CycleDetected,
                            _options.PrivacySafeDiagnostics ? "Cyclic DITA submap reference detected." : $"Cyclic submap reference detected involving '{subMapUri}'.",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    try
                    {
                        byte[] subBytes = LoadDocumentBytes(subMapUri);
                        (XmlDocument subDoc, DtdInfosetDocument? subDtd) = ParseDocument(subBytes, subMapUri);
                        using (subDtd)
                        using (subDoc)
                        {
                            TraverseMapRecursive(subDoc.RootElement, subMapUri, childScope, mapDepth + 1, activeMaps, topics);
                        }
                    }
                    finally
                    {
                        activeMaps.Remove(subMapUri);
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(href))
                {
                    if (topics.Count >= _options.MaxTopics)
                        throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Resolved topic count exceeded MaxTopics ({_options.MaxTopics})."), _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    string? refBase = hrefIsNormalized ? null : currentDocUri;
                    if (!PublishingPathGuard.TryResolveVirtualReference(refBase, href, 1024, out string? topicUri, out _, out string? err, out PublishingFailureKind fk))
                        throw new PublishingException(
                            fk,
                            _options.PrivacySafeDiagnostics ? "Invalid DITA topic href." : $"Invalid topic href '{href}': {err}",
                            _options.PrivacySafeDiagnostics ? null : currentDocUri);

                    int beforeExpansions = ConrefExpansions;
                    (string? title, string resolvedText, bool topicExcluded) = ResolveTopicDocument(topicUri, childScope);
                    topics.Add(new DitaResolvedTopic(
                        href,
                        topicUri,
                        title,
                        el.GetAttribute("class") ?? string.Empty,
                        mapDepth,
                        childScope.ScopePath,
                        topicExcluded,
                        resolvedText,
                        ConrefExpansions - beforeExpansions));
                }

                TraverseMapRecursive(el, currentDocUri, childScope, mapDepth + 1, activeMaps, topics);
            }
        }

        private (string? Title, string Text, bool Excluded) ResolveTopicDocument(string topicUri, KeyScope activeScope)
        {
            byte[] bytes = LoadDocumentBytes(topicUri);
            (XmlDocument doc, DtdInfosetDocument? dtdDoc) = ParseDocument(bytes, topicUri);
            using (dtdDoc)
            using (doc)
            {
                XmlElementView root = doc.RootElement;
                if (_options.DitavalFilter is not null && !_options.DitavalFilter.ShouldInclude(root))
                    return (null, string.Empty, true);

                string? title = null;
                var text = new StringBuilder(128);
                var activeRefs = new HashSet<string>(StringComparer.Ordinal);
                ExtractAndExpandContent(root, topicUri, activeScope, depth: 0, activeRefs, ref title, text);
                return (title, text.ToString().Trim(), false);
            }
        }

        private void ExtractAndExpandContent(
            XmlElementView element,
            string currentUri,
            KeyScope activeScope,
            int depth,
            HashSet<string> activeRefs,
            ref string? title,
            StringBuilder output)
        {
            if (depth > _options.MaxDepth)
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA conref/content depth exceeded MaxDepth ({_options.MaxDepth})."), _options.PrivacySafeDiagnostics ? null : currentUri);

            if (_options.DitavalFilter is not null && !_options.DitavalFilter.ShouldInclude(element))
                return;

            // Resolve conkeyref or conref first.
            string? conkeyref = element.GetAttribute("conkeyref");
            string? conref = element.GetAttribute("conref");
            if (!string.IsNullOrWhiteSpace(conkeyref) || !string.IsNullOrWhiteSpace(conref))
            {
                string? targetRef = conref;
                bool targetIsNormalized = false;
                if (!string.IsNullOrWhiteSpace(conkeyref))
                {
                    int slash = conkeyref.IndexOf('/', StringComparison.Ordinal);
                    string keyName = slash >= 0 ? conkeyref[..slash] : conkeyref;
                    string? elementId = slash >= 0 ? conkeyref[(slash + 1)..] : null;
                    if (!activeScope.TryResolve(keyName, out DitaKeyDefinition? kdef) || kdef?.ResolvedUri is null)
                    {
                        throw new PublishingException(
                            PublishingFailureKind.UnresolvedReference,
                            _options.PrivacySafeDiagnostics ? "Unresolved DITA conkeyref key." : $"Unresolved DITA conkeyref key '{keyName}'.",
                            _options.PrivacySafeDiagnostics ? null : currentUri);
                    }

                    int hash = kdef.ResolvedUri.IndexOf('#', StringComparison.Ordinal);
                    string baseTarget = hash >= 0 ? kdef.ResolvedUri[..hash] : kdef.ResolvedUri;
                    string existingTopicId = hash >= 0 ? kdef.ResolvedUri[(hash + 1)..] : string.Empty;
                    targetRef = elementId is null
                        ? kdef.ResolvedUri
                        : (string.IsNullOrEmpty(existingTopicId)
                            ? $"{baseTarget}#{elementId}"
                            : $"{baseTarget}#{existingTopicId}/{elementId}");
                    targetIsNormalized = true;
                }

                ExpandConref(targetRef!, currentUri, activeScope, depth + 1, activeRefs, ref title, output, targetIsNormalized);
                return;
            }

            // Keyref substitution on inline elements (e.g., <keyword keyref="prod"/>).
            string? inlineKeyref = element.GetAttribute("keyref");
            if (!string.IsNullOrWhiteSpace(inlineKeyref) && !IsTopicRefElement(element))
            {
                if (activeScope.TryResolve(inlineKeyref, out DitaKeyDefinition? kdef) && kdef?.KeywordText is not null)
                {
                    if (output.Length > 0 && output[^1] != ' ')
                        output.Append(' ');
                    output.Append(kdef.KeywordText);
                    return;
                }
            }

            if (IsTitleElement(element) && title is null)
            {
                title = element.GetInnerText().Trim();
            }

            bool hasChildElements = false;
            foreach (XmlElementView child in element.EnumerateElements())
            {
                hasChildElements = true;
                ExtractAndExpandContent(child, currentUri, activeScope, depth + 1, activeRefs, ref title, output);
            }

            if (!hasChildElements)
            {
                string inner = element.GetInnerText().Trim();
                if (inner.Length > 0)
                {
                    if (output.Length > 0 && output[^1] != ' ')
                        output.Append(' ');
                    output.Append(inner);
                }
            }
        }

        private void ExpandConref(
            string targetRef,
            string currentUri,
            KeyScope activeScope,
            int depth,
            HashSet<string> activeRefs,
            ref string? title,
            StringBuilder output,
            bool targetIsNormalized = false)
        {
            if (depth > _options.MaxDepth)
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA conref recursion depth exceeded MaxDepth ({_options.MaxDepth})."), _options.PrivacySafeDiagnostics ? null : currentUri);

            ConrefExpansions++;
            if (ConrefExpansions > _options.MaxConrefExpansions)
                throw new PublishingException(PublishingFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"DITA conref expansion count exceeded MaxConrefExpansions ({_options.MaxConrefExpansions})."), _options.PrivacySafeDiagnostics ? null : currentUri);

            string? refBase = targetIsNormalized ? null : currentUri;
            if (!PublishingPathGuard.TryResolveVirtualReference(refBase, targetRef, 1024, out string? targetUri, out string? fragment, out string? err, out PublishingFailureKind fk))
                throw new PublishingException(
                    fk,
                    _options.PrivacySafeDiagnostics ? "Invalid DITA conref target." : $"Invalid DITA conref target '{targetRef}': {err}",
                    _options.PrivacySafeDiagnostics ? null : currentUri);

            string canonicalRefKey = $"{targetUri}#{fragment ?? string.Empty}";
            if (!activeRefs.Add(canonicalRefKey))
                throw new PublishingException(
                    PublishingFailureKind.CycleDetected,
                    _options.PrivacySafeDiagnostics ? "Cyclic DITA conref/conkeyref detected." : $"Cyclic DITA conref/conkeyref detected involving '{canonicalRefKey}'.",
                    _options.PrivacySafeDiagnostics ? null : currentUri);

            try
            {
                byte[] bytes = LoadDocumentBytes(targetUri);
                (XmlDocument targetDoc, DtdInfosetDocument? targetDtd) = ParseDocument(bytes, targetUri);
                using (targetDtd)
                using (targetDoc)
                {
                    XmlElementView? resolved = FindConrefTarget(targetDoc.RootElement, fragment) ?? throw new PublishingException(
                        PublishingFailureKind.UnresolvedReference,
                        _options.PrivacySafeDiagnostics ? "DITA conref target was not found." : $"DITA conref target '{canonicalRefKey}' was not found.",
                        _options.PrivacySafeDiagnostics ? null : currentUri);
                    ExtractAndExpandContent(resolved.Value, targetUri, activeScope, depth, activeRefs, ref title, output);
                }
            }
            finally
            {
                activeRefs.Remove(canonicalRefKey);
            }
        }

        private static XmlElementView? FindConrefTarget(XmlElementView root, string? fragment)
        {
            if (string.IsNullOrEmpty(fragment))
                return root;

            string[] idParts = fragment.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (idParts.Length == 0)
                return root;

            if (idParts.Length == 1)
                return FindById(root, idParts[0]);

            // DITA fragment format: #topicId/elementId
            XmlElementView? topic = FindById(root, idParts[0]);
            if (topic is null)
                return null;

            return FindById(topic.Value, idParts[1]);
        }

        private static XmlElementView? FindById(XmlElementView start, string id)
        {
            foreach (XmlElementView el in start.EnumerateDescendants(includeSelf: true))
            {
                if (string.Equals(el.GetAttribute("id"), id, StringComparison.Ordinal))
                    return el;
            }

            return null;
        }

        private static string? ExtractKeywordText(XmlElementView keydef)
        {
            foreach (XmlElementView desc in keydef.EnumerateDescendants())
            {
                if (desc.LocalNameEquals("keyword"u8) || DitaElementClassifier.HasClass(desc, "topic/keyword"))
                {
                    string text = desc.GetInnerText().Trim();
                    if (text.Length > 0)
                        return text;
                }
            }

            return null;
        }
    }
}
