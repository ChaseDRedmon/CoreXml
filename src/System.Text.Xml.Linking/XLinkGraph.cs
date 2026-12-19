using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Linking;

/// <summary>
/// Represents a parsed, bounded W3C XLink 1.0/1.1 graph extracted from a <see cref="XmlDocument"/> or UTF-8 XML payload.
/// </summary>
public sealed class XLinkGraph
{
    /// <summary>The normative W3C XLink 1.0/1.1 namespace URI (<c>http://www.w3.org/1999/xlink</c>).</summary>
    public const string NamespaceUri = "http://www.w3.org/1999/xlink";

    private static ReadOnlySpan<byte> XLinkNamespaceUtf8 => "http://www.w3.org/1999/xlink"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;
    private static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;

    private readonly Dictionary<string, List<XLinkArc>> _outgoingByFrom;
    private readonly List<XLinkArc> _allArcs;
    private readonly int[] _arcOwners;
    private readonly HashSet<string>?[] _extendedLinkLabels;

    /// <summary>Gets all <c>xlink:type="simple"</c> links discovered in document order.</summary>
    public IReadOnlyList<XLinkSimpleLink> SimpleLinks { get; }

    /// <summary>Gets all <c>xlink:type="extended"</c> links discovered in document order.</summary>
    public IReadOnlyList<XLinkExtendedLink> ExtendedLinks { get; }

    /// <summary>Gets the total number of element nodes scanned when constructing this graph.</summary>
    public int ScannedNodeCount { get; }

    /// <summary>Gets the total number of arcs indexed in this graph.</summary>
    public int ArcCount => _allArcs.Count;

    private XLinkGraph(
        List<XLinkSimpleLink> simpleLinks,
        List<XLinkExtendedLink> extendedLinks,
        List<XLinkArc> allArcs,
        int[] arcOwners,
        Dictionary<string, List<XLinkArc>> outgoingByFrom,
        HashSet<string>?[] extendedLinkLabels,
        int scannedNodeCount)
    {
        SimpleLinks = simpleLinks;
        ExtendedLinks = extendedLinks;
        _allArcs = allArcs;
        _arcOwners = arcOwners;
        _outgoingByFrom = outgoingByFrom;
        _extendedLinkLabels = extendedLinkLabels;
        ScannedNodeCount = scannedNodeCount;
    }

    /// <summary>Parses a UTF-8 XML document (with DTD processing disabled) in a single streaming pass and extracts its XLink graph.</summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML payload.</param>
    /// <param name="options">Optional bounded linking options.</param>
    /// <returns>The parsed <see cref="XLinkGraph"/>.</returns>
    public static XLinkGraph Parse(ReadOnlySpan<byte> utf8Xml, XmlLinkOptions? options = null)
    {
        XmlLinkOptions effective = options ?? XmlLinkOptions.Default;
        if (utf8Xml.Length > effective.MaxDocumentBytes)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidDocument,
                "STX_LINK_INVALID_DOCUMENT",
                string.Create(CultureInfo.InvariantCulture, $"Document size {utf8Xml.Length} bytes exceeds the maximum allowed size of {effective.MaxDocumentBytes} bytes."));
        }

        return ParseStreaming(utf8Xml, effective);
    }

    /// <summary>Extracts an XLink graph from an existing <see cref="XmlDocument"/>.</summary>
    /// <param name="document">The source XML document.</param>
    /// <param name="options">Optional bounded linking options.</param>
    /// <returns>The parsed <see cref="XLinkGraph"/>.</returns>
    public static XLinkGraph Parse(XmlDocument document, XmlLinkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlLinkOptions effective = options ?? XmlLinkOptions.Default;
        return ParseCore(document, effective, effective.BaseUri);
    }

    private static XLinkGraph ParseCore(XmlDocument document, XmlLinkOptions effective, string? baseUriOverride)
    {
        var simpleLinks = new List<XLinkSimpleLink>();
        var extendedLinks = new List<XLinkExtendedLink>();
        var allArcs = new List<XLinkArc>();
        var arcOwners = new List<int>();
        var outgoingByFrom = new Dictionary<string, List<XLinkArc>>(StringComparer.Ordinal);

        int maxNodes = effective.MaxGraphNodes;
        int maxArcs = effective.MaxArcs;
        int rowCount = document.RowCount;
        int scannedNodes = 0;

        for (int i = 0; i < rowCount; i++)
        {
            if (!document.TryGetElementAt(i, out XmlElementView element))
                continue;

            scannedNodes++;
            if (scannedNodes > maxNodes)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.LimitExceeded,
                    "STX_LINK_MAX_NODES",
                    string.Create(CultureInfo.InvariantCulture, $"Document exceeded the maximum graph node limit of {maxNodes}."));
            }

            if (!element.HasAttributes)
                continue;

            string? linkType = GetXLinkType(element);
            if (linkType is null)
                continue;

            if (string.Equals(linkType, "simple", StringComparison.Ordinal))
            {
                simpleLinks.Add(ReadSimpleLink(element, baseUriOverride));
            }
            else if (string.Equals(linkType, "extended", StringComparison.Ordinal))
            {
                int extIndex = extendedLinks.Count;
                XLinkExtendedLink extended = ReadExtendedLink(
                    element,
                    baseUriOverride,
                    maxArcs,
                    extIndex,
                    allArcs,
                    arcOwners,
                    outgoingByFrom);
                extendedLinks.Add(extended);
            }
        }

        return FinalizeGraph(simpleLinks, extendedLinks, allArcs, arcOwners, outgoingByFrom, scannedNodes);
    }

    private static XLinkGraph FinalizeGraph(
        List<XLinkSimpleLink> simpleLinks,
        List<XLinkExtendedLink> extendedLinks,
        List<XLinkArc> allArcs,
        List<int> arcOwners,
        Dictionary<string, List<XLinkArc>> outgoingByFrom,
        int scannedNodes)
    {
        HashSet<string>?[] extendedLinkLabels = extendedLinks.Count == 0
            ? []
            : new HashSet<string>?[extendedLinks.Count];
        HashSet<string>? dirtyLabels = null;

        for (int extIdx = 0; extIdx < extendedLinks.Count; extIdx++)
        {
            XLinkExtendedLink ext = extendedLinks[extIdx];
            IReadOnlyList<XLinkArc> extArcs = ext.Arcs;
            if (extArcs.Count == 0)
                continue;

            List<XLinkArc>? wildcards = null;
            for (int a = 0; a < extArcs.Count; a++)
            {
                XLinkArc arc = extArcs[a];
                if (string.IsNullOrEmpty(arc.From))
                {
                    wildcards ??= [];
                    wildcards.Add(arc);
                }
            }

            if (wildcards is null)
                continue;

            HashSet<string>? localLabels = CollectLocalLabels(ext);
            if (localLabels is null)
                continue;

            extendedLinkLabels[extIdx] = localLabels;
            foreach (string label in localLabels)
            {
                if (!outgoingByFrom.TryGetValue(label, out List<XLinkArc>? list))
                {
                    list = new List<XLinkArc>(wildcards.Count);
                    outgoingByFrom[label] = list;
                }

                list.AddRange(wildcards);
                if (list.Count > 1)
                {
                    dirtyLabels ??= new HashSet<string>(StringComparer.Ordinal);
                    dirtyLabels.Add(label);
                }
            }
        }

        if (dirtyLabels is not null)
        {
            foreach (string label in dirtyLabels)
                outgoingByFrom[label].Sort(static (a, b) => a.Order.CompareTo(b.Order));
        }

        int[] ownersArray = arcOwners.Count == 0 ? [] : arcOwners.ToArray();
        return new XLinkGraph(
            simpleLinks,
            extendedLinks,
            allArcs,
            ownersArray,
            outgoingByFrom,
            extendedLinkLabels,
            scannedNodes);
    }

    private static HashSet<string>? CollectLocalLabels(XLinkExtendedLink ext)
    {
        HashSet<string>? labels = null;
        IReadOnlyList<XLinkLocator> locators = ext.Locators;
        for (int i = 0; i < locators.Count; i++)
        {
            string? label = locators[i].Label;
            if (!string.IsNullOrEmpty(label))
            {
                labels ??= new HashSet<string>(StringComparer.Ordinal);
                labels.Add(label);
            }
        }

        IReadOnlyList<XLinkResource> resources = ext.Resources;
        for (int i = 0; i < resources.Count; i++)
        {
            string? label = resources[i].Label;
            if (!string.IsNullOrEmpty(label))
            {
                labels ??= new HashSet<string>(StringComparer.Ordinal);
                labels.Add(label);
            }
        }

        return labels;
    }

    /// <summary>Gets all outgoing arcs whose <c>xlink:from</c> label matches <paramref name="label"/> (including wildcard-<c>from</c> arcs scoped to extended links defining <paramref name="label"/>), ordered by document order.</summary>
    public IReadOnlyList<XLinkArc> GetOutgoingArcs(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        return _outgoingByFrom.TryGetValue(label, out List<XLinkArc>? arcs) ? arcs : [];
    }

    /// <summary>
    /// Resolves arc override precedence and prohibition semantics across all arcs in this graph.
    /// Higher priority wins (ties break in favor of later document order); if the winning arc is prohibited, it is suppressed.
    /// Wildcard-<c>from</c> arcs are scoped per owning extended link so distinct extended links do not override each other's wildcard arcs.
    /// </summary>
    /// <param name="arcrole">Optional arcrole filter.</param>
    /// <param name="prioritySelector">Optional priority selector hook (higher wins; defaults to <see cref="XLinkArc.Priority"/> or 0).</param>
    /// <param name="isProhibited">Optional prohibition hook (defaults to <c>use == "prohibited"</c>).</param>
    /// <returns>The effective non-prohibited arcs ordered by document order.</returns>
    public IReadOnlyList<XLinkArc> ResolveArcOverrides(
        string? arcrole = null,
        Func<XLinkArc, int>? prioritySelector = null,
        Func<XLinkArc, bool>? isProhibited = null) =>
        ResolveArcOverridesCore(_allArcs, _arcOwners, arcrole, prioritySelector, isProhibited);

    internal static List<XLinkArc> ResolveArcOverridesCore(
        IReadOnlyList<XLinkArc> arcs,
        string? arcrole,
        Func<XLinkArc, int>? prioritySelector,
        Func<XLinkArc, bool>? isProhibited) =>
        ResolveArcOverridesCore(arcs, arcOwners: null, arcrole, prioritySelector, isProhibited);

    private static List<XLinkArc> ResolveArcOverridesCore(
        IReadOnlyList<XLinkArc> arcs,
        int[]? arcOwners,
        string? arcrole,
        Func<XLinkArc, int>? prioritySelector,
        Func<XLinkArc, bool>? isProhibited)
    {
        if (arcs.Count == 0)
            return [];

        var winners = new Dictionary<(int Owner, string From, string To, string ArcRole), (XLinkArc Arc, int Priority)>();
        for (int i = 0; i < arcs.Count; i++)
        {
            XLinkArc arc = arcs[i];
            if (arcrole is not null && !string.Equals(arc.ArcRole, arcrole, StringComparison.Ordinal))
                continue;

            bool isWildcard = string.IsNullOrEmpty(arc.From);
            int owner = isWildcard && arcOwners is not null ? arcOwners[i] : -1;
            var key = (owner, arc.From ?? string.Empty, arc.To ?? string.Empty, arc.ArcRole ?? string.Empty);
            int priority = prioritySelector is not null ? prioritySelector(arc) : (arc.Priority ?? 0);

            if (!winners.TryGetValue(key, out (XLinkArc Arc, int Priority) existing) ||
                priority > existing.Priority ||
                (priority == existing.Priority && arc.Order >= existing.Arc.Order))
            {
                winners[key] = (arc, priority);
            }
        }

        if (winners.Count == 0)
            return [];

        var result = new List<XLinkArc>(winners.Count);
        foreach ((XLinkArc arc, _) in winners.Values)
        {
            bool prohibited = isProhibited is not null
                ? isProhibited(arc)
                : string.Equals(arc.Use, "prohibited", StringComparison.Ordinal);
            if (!prohibited)
                result.Add(arc);
        }

        result.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return result;
    }

    /// <summary>
    /// Performs a bounded, iterative depth-first traversal starting from <paramref name="startLabel"/>
    /// with active-path cycle detection and diamond-DAG edge expansion limits.
    /// </summary>
    /// <param name="startLabel">The starting resource/locator label.</param>
    /// <param name="options">Optional bounded linking options (defaults to <see cref="XmlLinkOptions.Default"/>).</param>
    /// <param name="arcrole">Optional arcrole filter applied to outgoing arcs.</param>
    /// <param name="applyArcOverrides">When <see langword="true"/>, applies arc override/prohibition resolution before traversing.</param>
    /// <returns>The traversal result summary.</returns>
    public XLinkTraversalResult Traverse(
        string startLabel,
        XmlLinkOptions? options = null,
        string? arcrole = null,
        bool applyArcOverrides = false)
    {
        ArgumentNullException.ThrowIfNull(startLabel);
        XmlLinkOptions effective = options ?? XmlLinkOptions.Default;

        Dictionary<string, List<XLinkArc>>? overrideIndex = null;
        if (applyArcOverrides)
            overrideIndex = BuildOverrideOutgoingIndex(arcrole, effective.ArcPrioritySelector, effective.IsArcProhibited);

        int maxDepth = effective.MaxLinkDepth;
        int maxExpanded = effective.MaxExpandedLinks;

        var steps = new List<XLinkTraversalStep>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { startLabel };
        var activePath = new HashSet<string>(StringComparer.Ordinal) { startLabel };
        var stack = new Stack<(string Label, int Depth, bool IsExit)>();
        stack.Push((startLabel, 0, false));

        int expanded = 0;
        int maxDepthReached = 0;

        while (stack.Count > 0)
        {
            (string current, int depth, bool isExit) = stack.Pop();
            if (isExit)
            {
                activePath.Remove(current);
                continue;
            }

            if (depth > 0)
                activePath.Add(current);

            stack.Push((current, depth, true));

            IReadOnlyList<XLinkArc> outgoing = GetOutgoingForTraversal(current, arcrole, overrideIndex);
            for (int i = outgoing.Count - 1; i >= 0; i--)
            {
                XLinkArc arc = outgoing[i];
                if (string.IsNullOrEmpty(arc.To))
                    continue;

                expanded++;
                if (expanded > maxExpanded)
                {
                    throw XmlLinkingException.Create(
                        XmlLinkingFailureKind.LimitExceeded,
                        "STX_LINK_MAX_EXPANDED",
                        string.Create(CultureInfo.InvariantCulture, $"Link traversal exceeded the maximum expanded link limit of {maxExpanded}."),
                        arc.To);
                }

                int nextDepth = depth + 1;
                if (nextDepth > maxDepth)
                {
                    throw XmlLinkingException.Create(
                        XmlLinkingFailureKind.LimitExceeded,
                        "STX_LINK_MAX_DEPTH",
                        string.Create(CultureInfo.InvariantCulture, $"Link traversal exceeded the maximum link depth of {maxDepth}."),
                        arc.To);
                }

                if (activePath.Contains(arc.To))
                {
                    throw XmlLinkingException.Create(
                        XmlLinkingFailureKind.CycleDetected,
                        "STX_LINK_CYCLE_DETECTED",
                        $"Cycle detected while traversing from '{current}' to '{arc.To}'.",
                        arc.To);
                }

                steps.Add(new XLinkTraversalStep(current, arc.To, arc, nextDepth));
                visited.Add(arc.To);
                if (nextDepth > maxDepthReached)
                    maxDepthReached = nextDepth;

                stack.Push((arc.To, nextDepth, false));
            }
        }

        return new XLinkTraversalResult(steps, expanded, maxDepthReached, visited);
    }

    private Dictionary<string, List<XLinkArc>> BuildOverrideOutgoingIndex(
        string? arcrole,
        Func<XLinkArc, int>? prioritySelector,
        Func<XLinkArc, bool>? isProhibited)
    {
        List<XLinkArc> resolved = ResolveArcOverridesCore(_allArcs, _arcOwners, arcrole, prioritySelector, isProhibited);
        var overrideIndex = new Dictionary<string, List<XLinkArc>>(StringComparer.Ordinal);
        HashSet<string>? dirtyLabels = null;

        for (int i = 0; i < resolved.Count; i++)
        {
            XLinkArc arc = resolved[i];
            if (string.IsNullOrEmpty(arc.From))
            {
                int owner = _arcOwners[arc.Order];
                if ((uint)owner < (uint)_extendedLinkLabels.Length &&
                    _extendedLinkLabels[owner] is HashSet<string> localLabels)
                {
                    foreach (string label in localLabels)
                    {
                        if (!overrideIndex.TryGetValue(label, out List<XLinkArc>? list))
                        {
                            list = [];
                            overrideIndex[label] = list;
                        }

                        list.Add(arc);
                        if (list.Count > 1)
                        {
                            dirtyLabels ??= new HashSet<string>(StringComparer.Ordinal);
                            dirtyLabels.Add(label);
                        }
                    }
                }
            }
            else
            {
                if (!overrideIndex.TryGetValue(arc.From, out List<XLinkArc>? list))
                {
                    list = [];
                    overrideIndex[arc.From] = list;
                }
                list.Add(arc);
            }
        }

        if (dirtyLabels is not null)
        {
            foreach (string label in dirtyLabels)
                overrideIndex[label].Sort(static (a, b) => a.Order.CompareTo(b.Order));
        }

        return overrideIndex;
    }

    private IReadOnlyList<XLinkArc> GetOutgoingForTraversal(
        string label,
        string? arcrole,
        Dictionary<string, List<XLinkArc>>? overrideIndex)
    {
        if (overrideIndex is not null)
            return overrideIndex.TryGetValue(label, out List<XLinkArc>? resolved) ? resolved : [];

        IReadOnlyList<XLinkArc> raw = GetOutgoingArcs(label);
        if (arcrole is null || raw.Count == 0)
            return raw;

        List<XLinkArc>? filtered = null;
        for (int i = 0; i < raw.Count; i++)
        {
            if (string.Equals(raw[i].ArcRole, arcrole, StringComparison.Ordinal))
            {
                filtered ??= [];
                filtered.Add(raw[i]);
            }
        }
        return filtered ?? (IReadOnlyList<XLinkArc>)[];
    }

    // -------------------------------------------------------------------------
    // Direct single-pass streaming UTF-8 parser
    // -------------------------------------------------------------------------

    private enum FrameKind : byte
    {
        None = 0,
        Simple = 1,
        Extended = 2,
        Locator = 3,
        Resource = 4,
        Arc = 5,
        Title = 6,
    }

    [StructLayout(LayoutKind.Auto)]
    private struct ElementFrame
    {
        public FrameKind Kind;
        public int OwnerIndex;
        public int ChildIndex;
        public int ParentExtIndex;
        public int Order;
        public int TextCaptureIndex;
        public string? TitleLanguage;
        public List<XLinkTitle>? Titles;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct StagedAttr
    {
        public int PrefixOffset;
        public int PrefixLength;
        public int LocalOffset;
        public int LocalLength;
        public int ValueOffset;
        public int ValueLength; // -1 when value was intentionally not copied (validation-only prefixed attribute)
    }

    private enum XLinkElementKind : byte
    {
        None = 0,
        Simple = 1,
        Extended = 2,
        Locator = 3,
        Resource = 4,
        Arc = 5,
        Title = 6,
    }

    private static XLinkGraph ParseStreaming(ReadOnlySpan<byte> utf8Xml, XmlLinkOptions effective)
    {
        var simpleLinks = new List<XLinkSimpleLink>();
        var extendedLinks = new List<XLinkExtendedLink>();
        var allArcs = new List<XLinkArc>();
        var arcOwners = new List<int>();
        var outgoingByFrom = new Dictionary<string, List<XLinkArc>>(StringComparer.Ordinal);
        List<XmlPooledBufferWriter>? textCaptures = null;

        int maxNodes = effective.MaxGraphNodes;
        int maxArcs = effective.MaxArcs;
        int scannedNodes = 0;
        int elementOrder = 0;

        byte[] attrBytes = ArrayPool<byte>.Shared.Rent(1024);
        int attrBytesUsed = 0;
        StagedAttr[] stagedAttrs = ArrayPool<StagedAttr>.Shared.Rent(16);
        int stagedCount = 0;
        ElementFrame[] frames = ArrayPool<ElementFrame>.Shared.Rent(16);
        int frameDepth = 0;

        byte[]? rentedElemPrefix = null;
        byte[]? rentedUriScratch = null;
        byte[]? rentedTextScratch = null;
        Span<byte> elemPrefixStack = stackalloc byte[64];
        Span<byte> uriStack = stackalloc byte[512];
        Span<byte> textStack = stackalloc byte[256];

        using var nsResolver = new Utf8XmlNamespaceResolver();
        using var baseScope = new XmlBaseScope(effective.BaseUri ?? string.Empty, maxDepth: 64);

        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true);
            bool hasToken = reader.Read();
            while (hasToken)
            {
                XmlTokenType token = reader.TokenType;
                if (token == XmlTokenType.StartElement)
                {
                    scannedNodes++;
                    if (scannedNodes > maxNodes)
                    {
                        throw XmlLinkingException.Create(
                            XmlLinkingFailureKind.LimitExceeded,
                            "STX_LINK_MAX_NODES",
                            string.Create(CultureInfo.InvariantCulture, $"Document exceeded the maximum graph node limit of {maxNodes}."));
                    }

                    int elemOrder = elementOrder++;
                    int elemPrefixLen = 0;
                    ReadOnlySpan<byte> startPrefix = reader.PrefixSpan;
                    if (!startPrefix.IsEmpty)
                    {
                        elemPrefixLen = startPrefix.Length;
                        Span<byte> prefixDest = elemPrefixLen <= elemPrefixStack.Length
                            ? elemPrefixStack
                            : EnsurePoolBuffer(ref rentedElemPrefix, elemPrefixLen);
                        startPrefix.CopyTo(prefixDest);
                    }

                    FrameKind parentKind = frameDepth > 0 ? frames[frameDepth - 1].Kind : FrameKind.None;
                    bool inExtended = parentKind == FrameKind.Extended;
                    bool canHaveTitle = parentKind is FrameKind.Simple or FrameKind.Extended or FrameKind.Locator or FrameKind.Resource or FrameKind.Arc;

                    nsResolver.PushScope();
                    attrBytesUsed = 0;
                    stagedCount = 0;
                    bool hasXmlBase = false;
                    int xmlBaseOffset = 0;
                    int xmlBaseLength = 0;
                    bool hasXmlLang = false;
                    int xmlLangOffset = 0;
                    int xmlLangLength = 0;

                    while ((hasToken = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> attrPrefix = reader.PrefixSpan;
                        ReadOnlySpan<byte> attrLocal = reader.LocalNameSpan;

                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(attrPrefix, attrLocal, out ReadOnlySpan<byte> declaredPrefix))
                        {
                            _ = nsResolver.DeclareAttributeValue(declaredPrefix, ref reader);
                            continue;
                        }

                        if (attrPrefix.IsEmpty)
                        {
                            if (inExtended && IsArcExtensionAttribute(attrLocal))
                            {
                                StageAttribute(
                                    ref attrBytes,
                                    ref attrBytesUsed,
                                    ref stagedAttrs,
                                    ref stagedCount,
                                    ReadOnlySpan<byte>.Empty,
                                    attrLocal,
                                    ref reader,
                                    copyValue: true);
                            }
                            continue;
                        }

                        if (attrPrefix.SequenceEqual(XmlPrefixUtf8))
                        {
                            if (attrLocal.SequenceEqual("base"u8))
                            {
                                (xmlBaseOffset, xmlBaseLength) = CopyAttributeValue(ref attrBytes, ref attrBytesUsed, ref reader);
                                hasXmlBase = true;
                            }
                            else if (canHaveTitle && attrLocal.SequenceEqual("lang"u8))
                            {
                                (xmlLangOffset, xmlLangLength) = CopyAttributeValue(ref attrBytes, ref attrBytesUsed, ref reader);
                                hasXmlLang = true;
                            }
                            continue;
                        }

                        bool relevant = IsRelevantXLinkLocalName(attrLocal);
                        StageAttribute(
                            ref attrBytes,
                            ref attrBytesUsed,
                            ref stagedAttrs,
                            ref stagedCount,
                            attrPrefix,
                            relevant ? attrLocal : ReadOnlySpan<byte>.Empty,
                            ref reader,
                            copyValue: relevant);
                    }

                    // Validate element prefix after all xmlns:* declarations on this start tag.
                    if (elemPrefixLen > 0)
                    {
                        ReadOnlySpan<byte> ep = (elemPrefixLen <= elemPrefixStack.Length ? elemPrefixStack : rentedElemPrefix.AsSpan())[..elemPrefixLen];
                        _ = nsResolver.LookupNamespace(ep, isAttribute: false);
                    }

                    // Push xml:base scope before resolving any href attribute on this element.
                    if (hasXmlBase)
                        baseScope.PushScope(attrBytes.AsSpan(xmlBaseOffset, xmlBaseLength));
                    else
                        baseScope.PushScope();

                    // Resolve staged attributes and detect xlink:type.
                    XLinkElementKind xlinkKind = XLinkElementKind.None;
                    int typeIndex = -1;
                    bool hasAnyXLinkAttr = false;

                    // Track which staged attrs are in the XLink namespace without allocating.
                    uint xlinkMask = 0;
                    bool[]? xlinkMaskOverflow = stagedCount > 32 ? new bool[stagedCount] : null;

                    for (int i = 0; i < stagedCount; i++)
                    {
                        ref readonly StagedAttr attr = ref stagedAttrs[i];
                        if (attr.PrefixLength == 0)
                            continue;

                        ReadOnlySpan<byte> pfx = attrBytes.AsSpan(attr.PrefixOffset, attr.PrefixLength);
                        ReadOnlySpan<byte> nsUri = nsResolver.LookupNamespace(pfx, isAttribute: true);
                        if (attr.ValueLength < 0 || !nsUri.SequenceEqual(XLinkNamespaceUtf8))
                            continue;

                        hasAnyXLinkAttr = true;
                        if (xlinkMaskOverflow is not null)
                            xlinkMaskOverflow[i] = true;
                        else
                            xlinkMask |= 1u << i;

                        ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
                        if (loc.SequenceEqual("type"u8))
                        {
                            typeIndex = i;
                            xlinkKind = ParseXLinkType(attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength));
                        }
                    }

                    if (frameDepth >= frames.Length)
                        GrowFrames(ref frames, frameDepth + 1);

                    ref ElementFrame frame = ref frames[frameDepth];
                    frame = default;
                    frame.Order = elemOrder;
                    frame.ParentExtIndex = -1;
                    frame.TextCaptureIndex = -1;

                    if (typeIndex >= 0 && hasAnyXLinkAttr)
                    {
                        switch (xlinkKind)
                        {
                            case XLinkElementKind.Simple:
                            {
                                XLinkSimpleLink link = BuildSimpleLink(
                                    attrBytes,
                                    stagedAttrs,
                                    stagedCount,
                                    xlinkMask,
                                    xlinkMaskOverflow,
                                    baseScope,
                                    ref rentedUriScratch,
                                    uriStack,
                                    elemOrder);
                                frame.Kind = FrameKind.Simple;
                                frame.OwnerIndex = simpleLinks.Count;
                                simpleLinks.Add(link);
                                break;
                            }
                            case XLinkElementKind.Extended:
                            {
                                XLinkExtendedLink ext = BuildExtendedLink(
                                    attrBytes,
                                    stagedAttrs,
                                    stagedCount,
                                    xlinkMask,
                                    xlinkMaskOverflow,
                                    elemOrder);
                                frame.Kind = FrameKind.Extended;
                                frame.OwnerIndex = extendedLinks.Count;
                                extendedLinks.Add(ext);
                                break;
                            }
                            case XLinkElementKind.Locator when inExtended:
                            {
                                int parentExtIdx = frames[frameDepth - 1].OwnerIndex;
                                XLinkExtendedLink parentExt = extendedLinks[parentExtIdx];
                                var locators = (List<XLinkLocator>)parentExt.Locators;
                                XLinkLocator locator = BuildLocator(
                                    attrBytes,
                                    stagedAttrs,
                                    stagedCount,
                                    xlinkMask,
                                    xlinkMaskOverflow,
                                    baseScope,
                                    ref rentedUriScratch,
                                    uriStack,
                                    elemOrder);
                                frame.Kind = FrameKind.Locator;
                                frame.ParentExtIndex = parentExtIdx;
                                frame.ChildIndex = locators.Count;
                                locators.Add(locator);
                                break;
                            }
                            case XLinkElementKind.Resource when inExtended:
                            {
                                int parentExtIdx = frames[frameDepth - 1].OwnerIndex;
                                XLinkExtendedLink parentExt = extendedLinks[parentExtIdx];
                                var resources = (List<XLinkResource>)parentExt.Resources;
                                XLinkResource resource = BuildResource(
                                    attrBytes,
                                    stagedAttrs,
                                    stagedCount,
                                    xlinkMask,
                                    xlinkMaskOverflow,
                                    elemOrder);
                                frame.Kind = FrameKind.Resource;
                                frame.ParentExtIndex = parentExtIdx;
                                frame.ChildIndex = resources.Count;
                                textCaptures ??= [];
                                frame.TextCaptureIndex = textCaptures.Count;
                                textCaptures.Add(new XmlPooledBufferWriter(64));
                                resources.Add(resource);
                                break;
                            }
                            case XLinkElementKind.Arc when inExtended:
                            {
                                int nextOrder = allArcs.Count;
                                if (nextOrder >= maxArcs)
                                {
                                    throw XmlLinkingException.Create(
                                        XmlLinkingFailureKind.LimitExceeded,
                                        "STX_LINK_MAX_ARCS",
                                        string.Create(CultureInfo.InvariantCulture, $"Document exceeded the maximum arc limit of {maxArcs}."));
                                }

                                int parentExtIdx = frames[frameDepth - 1].OwnerIndex;
                                XLinkExtendedLink parentExt = extendedLinks[parentExtIdx];
                                var extArcs = (List<XLinkArc>)parentExt.Arcs;
                                XLinkArc arc = BuildArc(
                                    attrBytes,
                                    stagedAttrs,
                                    stagedCount,
                                    xlinkMask,
                                    xlinkMaskOverflow,
                                    nextOrder,
                                    elemOrder);
                                frame.Kind = FrameKind.Arc;
                                frame.OwnerIndex = nextOrder;
                                frame.ParentExtIndex = parentExtIdx;
                                frame.ChildIndex = extArcs.Count;
                                extArcs.Add(arc);
                                allArcs.Add(arc);
                                arcOwners.Add(parentExtIdx);
                                if (!string.IsNullOrEmpty(arc.From))
                                {
                                    if (!outgoingByFrom.TryGetValue(arc.From, out List<XLinkArc>? list))
                                    {
                                        list = [];
                                        outgoingByFrom[arc.From] = list;
                                    }
                                    list.Add(arc);
                                }
                                break;
                            }
                            case XLinkElementKind.Title when canHaveTitle:
                            {
                                frame.Kind = FrameKind.Title;
                                frame.TitleLanguage = hasXmlLang ? Encoding.UTF8.GetString(attrBytes.AsSpan(xmlLangOffset, xmlLangLength)) : null;
                                textCaptures ??= [];
                                frame.TextCaptureIndex = textCaptures.Count;
                                textCaptures.Add(new XmlPooledBufferWriter(64));
                                break;
                            }
                        }
                    }

                    frameDepth++;
                    continue;
                }

                if (token == XmlTokenType.EndElement)
                {
                    frameDepth--;
                    ref ElementFrame frame = ref frames[frameDepth];
                    switch (frame.Kind)
                    {
                        case FrameKind.Simple when frame.Titles is not null:
                        {
                            simpleLinks[frame.OwnerIndex] = simpleLinks[frame.OwnerIndex] with { Titles = frame.Titles };
                            break;
                        }
                        case FrameKind.Extended when frame.Titles is not null:
                        {
                            ((List<XLinkTitle>)extendedLinks[frame.OwnerIndex].Titles).AddRange(frame.Titles);
                            break;
                        }
                        case FrameKind.Locator when frame.Titles is not null:
                        {
                            var locators = (List<XLinkLocator>)extendedLinks[frame.ParentExtIndex].Locators;
                            locators[frame.ChildIndex] = locators[frame.ChildIndex] with { Titles = frame.Titles };
                            break;
                        }
                        case FrameKind.Resource:
                        {
                            string text = PopTextCapture(textCaptures!, frame.TextCaptureIndex);
                            var resources = (List<XLinkResource>)extendedLinks[frame.ParentExtIndex].Resources;
                            XLinkResource res = resources[frame.ChildIndex];
                            resources[frame.ChildIndex] = frame.Titles is not null
                                ? res with { TextContent = text, Titles = frame.Titles }
                                : res with { TextContent = text };
                            break;
                        }
                        case FrameKind.Arc when frame.Titles is not null:
                        {
                            XLinkArc updated = allArcs[frame.OwnerIndex] with { Titles = frame.Titles };
                            allArcs[frame.OwnerIndex] = updated;
                            var extArcs = (List<XLinkArc>)extendedLinks[frame.ParentExtIndex].Arcs;
                            extArcs[frame.ChildIndex] = updated;
                            if (!string.IsNullOrEmpty(updated.From) &&
                                outgoingByFrom.TryGetValue(updated.From, out List<XLinkArc>? list))
                            {
                                for (int li = list.Count - 1; li >= 0; li--)
                                {
                                    if (list[li].Order == updated.Order)
                                    {
                                        list[li] = updated;
                                        break;
                                    }
                                }
                            }
                            break;
                        }
                        case FrameKind.Title:
                        {
                            string text = PopTextCapture(textCaptures!, frame.TextCaptureIndex);
                            var title = new XLinkTitle(text, frame.TitleLanguage, frame.Order);
                            ref ElementFrame parent = ref frames[frameDepth - 1];
                            parent.Titles ??= [];
                            parent.Titles.Add(title);
                            break;
                        }
                    }

                    frame = default;
                    baseScope.PopScope();
                    nsResolver.PopScope();
                }
                else if (textCaptures is { Count: > 0 } &&
                         token is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    AppendTextToCaptures(textCaptures, ref reader, ref rentedTextScratch, textStack);
                }

                hasToken = reader.Read();
            }
        }
        catch (XmlProcessingException ex)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidDocument,
                "STX_LINK_INVALID_DOCUMENT",
                ex.Message,
                innerException: ex);
        }
        catch (FormatException ex)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidDocument,
                "STX_LINK_INVALID_DOCUMENT",
                ex.Message,
                innerException: ex);
        }
        finally
        {
            if (textCaptures is not null)
            {
                for (int i = 0; i < textCaptures.Count; i++)
                    textCaptures[i].Dispose();
            }
            ArrayPool<byte>.Shared.Return(attrBytes);
            ArrayPool<StagedAttr>.Shared.Return(stagedAttrs);
            ArrayPool<ElementFrame>.Shared.Return(frames, clearArray: true);
            if (rentedElemPrefix is not null) ArrayPool<byte>.Shared.Return(rentedElemPrefix);
            if (rentedUriScratch is not null) ArrayPool<byte>.Shared.Return(rentedUriScratch);
            if (rentedTextScratch is not null) ArrayPool<byte>.Shared.Return(rentedTextScratch);
        }

        return FinalizeGraph(simpleLinks, extendedLinks, allArcs, arcOwners, outgoingByFrom, scannedNodes);
    }

    private static string PopTextCapture(List<XmlPooledBufferWriter> captures, int expectedIndex)
    {
        XmlPooledBufferWriter writer = captures[expectedIndex];
        captures.RemoveAt(expectedIndex);
        try
        {
            ReadOnlySpan<byte> span = writer.WrittenSpan;
            return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static void AppendTextToCaptures(
        List<XmlPooledBufferWriter> captures,
        ref Utf8XmlReader reader,
        ref byte[]? rentedScratch,
        scoped Span<byte> stackScratch)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> span = reader.ValueSpan;
            if (span.IsEmpty)
                return;
            for (int i = 0; i < captures.Count; i++)
            {
                XmlPooledBufferWriter w = captures[i];
                Span<byte> dest = w.GetSpan(span.Length);
                span.CopyTo(dest);
                w.Advance(span.Length);
            }
            return;
        }

        int est = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        if (est == 0)
            return;

        Span<byte> scratch = est <= stackScratch.Length
            ? stackScratch
            : EnsurePoolBuffer(ref rentedScratch, est);
        int written;
        while (!reader.TryCopyValueTo(scratch, out written))
        {
            est = checked(est * 2);
            scratch = EnsurePoolBuffer(ref rentedScratch, est);
        }

        if (written == 0)
            return;

        ReadOnlySpan<byte> unescaped = scratch[..written];
        for (int i = 0; i < captures.Count; i++)
        {
            XmlPooledBufferWriter w = captures[i];
            Span<byte> dest = w.GetSpan(written);
            unescaped.CopyTo(dest);
            w.Advance(written);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsXLinkAttr(int index, uint mask, bool[]? overflow) =>
        overflow is not null ? overflow[index] : (mask & (1u << index)) != 0;

    private static XLinkSimpleLink BuildSimpleLink(
        byte[] attrBytes,
        StagedAttr[] stagedAttrs,
        int stagedCount,
        uint xlinkMask,
        bool[]? xlinkMaskOverflow,
        XmlBaseScope baseScope,
        ref byte[]? rentedUriScratch,
        Span<byte> uriStack,
        int elemOrder)
    {
        string? href = null;
        string? resolvedUri = null;
        string? role = null;
        string? arcrole = null;
        string? title = null;
        XLinkShow show = XLinkShow.None;
        XLinkActuate actuate = XLinkActuate.None;

        for (int i = 0; i < stagedCount; i++)
        {
            if (!IsXLinkAttr(i, xlinkMask, xlinkMaskOverflow))
                continue;

            ref readonly StagedAttr attr = ref stagedAttrs[i];
            ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
            ReadOnlySpan<byte> val = attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength);

            if (loc.SequenceEqual("href"u8))
                ResolveHrefUtf8(val, baseScope, ref rentedUriScratch, uriStack, out href, out resolvedUri);
            else if (loc.SequenceEqual("role"u8))
                role = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("arcrole"u8))
                arcrole = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("title"u8))
                title = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("show"u8))
                show = ParseShowUtf8(val);
            else if (loc.SequenceEqual("actuate"u8))
                actuate = ParseActuateUtf8(val);
        }

        return new XLinkSimpleLink(href, resolvedUri, role, arcrole, title, show, actuate, elemOrder, []);
    }

    private static XLinkExtendedLink BuildExtendedLink(
        byte[] attrBytes,
        StagedAttr[] stagedAttrs,
        int stagedCount,
        uint xlinkMask,
        bool[]? xlinkMaskOverflow,
        int elemOrder)
    {
        string? role = null;
        string? title = null;

        for (int i = 0; i < stagedCount; i++)
        {
            if (!IsXLinkAttr(i, xlinkMask, xlinkMaskOverflow))
                continue;

            ref readonly StagedAttr attr = ref stagedAttrs[i];
            ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
            ReadOnlySpan<byte> val = attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength);

            if (loc.SequenceEqual("role"u8))
                role = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("title"u8))
                title = Encoding.UTF8.GetString(val);
        }

        return new XLinkExtendedLink(
            role,
            title,
            new List<XLinkLocator>(),
            new List<XLinkResource>(),
            new List<XLinkArc>(),
            new List<XLinkTitle>(),
            elemOrder);
    }

    private static XLinkLocator BuildLocator(
        byte[] attrBytes,
        StagedAttr[] stagedAttrs,
        int stagedCount,
        uint xlinkMask,
        bool[]? xlinkMaskOverflow,
        XmlBaseScope baseScope,
        ref byte[]? rentedUriScratch,
        Span<byte> uriStack,
        int elemOrder)
    {
        string? href = null;
        string? resolvedUri = null;
        string? label = null;
        string? role = null;
        string? title = null;

        for (int i = 0; i < stagedCount; i++)
        {
            if (!IsXLinkAttr(i, xlinkMask, xlinkMaskOverflow))
                continue;

            ref readonly StagedAttr attr = ref stagedAttrs[i];
            ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
            ReadOnlySpan<byte> val = attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength);

            if (loc.SequenceEqual("href"u8))
                ResolveHrefUtf8(val, baseScope, ref rentedUriScratch, uriStack, out href, out resolvedUri);
            else if (loc.SequenceEqual("label"u8))
                label = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("role"u8))
                role = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("title"u8))
                title = Encoding.UTF8.GetString(val);
        }

        return new XLinkLocator(href, resolvedUri, label, role, title, elemOrder, []);
    }

    private static XLinkResource BuildResource(
        byte[] attrBytes,
        StagedAttr[] stagedAttrs,
        int stagedCount,
        uint xlinkMask,
        bool[]? xlinkMaskOverflow,
        int elemOrder)
    {
        string? label = null;
        string? role = null;
        string? title = null;

        for (int i = 0; i < stagedCount; i++)
        {
            if (!IsXLinkAttr(i, xlinkMask, xlinkMaskOverflow))
                continue;

            ref readonly StagedAttr attr = ref stagedAttrs[i];
            ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
            ReadOnlySpan<byte> val = attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength);

            if (loc.SequenceEqual("label"u8))
                label = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("role"u8))
                role = Encoding.UTF8.GetString(val);
            else if (loc.SequenceEqual("title"u8))
                title = Encoding.UTF8.GetString(val);
        }

        return new XLinkResource(label, role, title, string.Empty, elemOrder, []);
    }

    private static XLinkArc BuildArc(
        byte[] attrBytes,
        StagedAttr[] stagedAttrs,
        int stagedCount,
        uint xlinkMask,
        bool[]? xlinkMaskOverflow,
        int order,
        int elemOrder)
    {
        string? from = null;
        string? to = null;
        string? arcrole = null;
        string? title = null;
        XLinkShow show = XLinkShow.None;
        XLinkActuate actuate = XLinkActuate.None;
        int? priority = null;
        string? use = null;

        for (int i = 0; i < stagedCount; i++)
        {
            ref readonly StagedAttr attr = ref stagedAttrs[i];
            ReadOnlySpan<byte> loc = attrBytes.AsSpan(attr.LocalOffset, attr.LocalLength);
            ReadOnlySpan<byte> val = attrBytes.AsSpan(attr.ValueOffset, attr.ValueLength);

            if (IsXLinkAttr(i, xlinkMask, xlinkMaskOverflow))
            {
                if (loc.SequenceEqual("from"u8))
                    from = Encoding.UTF8.GetString(val);
                else if (loc.SequenceEqual("to"u8))
                    to = Encoding.UTF8.GetString(val);
                else if (loc.SequenceEqual("arcrole"u8))
                    arcrole = Encoding.UTF8.GetString(val);
                else if (loc.SequenceEqual("title"u8))
                    title = Encoding.UTF8.GetString(val);
                else if (loc.SequenceEqual("show"u8))
                    show = ParseShowUtf8(val);
                else if (loc.SequenceEqual("actuate"u8))
                    actuate = ParseActuateUtf8(val);
            }
            else if (attr.PrefixLength == 0)
            {
                if (loc.SequenceEqual("priority"u8) &&
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPriority))
                {
                    priority = parsedPriority;
                }
                else if (loc.SequenceEqual("use"u8))
                {
                    use = val.SequenceEqual("optional"u8)
                        ? "optional"
                        : val.SequenceEqual("prohibited"u8)
                            ? "prohibited"
                            : Encoding.UTF8.GetString(val);
                }
            }
        }

        return new XLinkArc(from, to, arcrole, title, show, actuate, order, elemOrder, priority, use, []);
    }

    private static void ResolveHrefUtf8(
        ReadOnlySpan<byte> hrefUtf8,
        XmlBaseScope baseScope,
        ref byte[]? rentedUriScratch,
        Span<byte> uriStack,
        out string href,
        out string resolvedUri)
    {
        if (hrefUtf8.IsEmpty)
        {
            href = string.Empty;
            resolvedUri = string.Empty;
            return;
        }

        href = Encoding.UTF8.GetString(hrefUtf8);
        if (hrefUtf8[0] == (byte)'#')
        {
            resolvedUri = href;
            return;
        }

        ReadOnlySpan<byte> baseUtf8 = baseScope.CurrentBaseUriUtf8;
        int maxLen = XmlBaseUri.GetMaxResolvedByteCount(baseUtf8.Length, hrefUtf8.Length);
        Span<byte> dest = maxLen <= uriStack.Length
            ? uriStack
            : EnsurePoolBuffer(ref rentedUriScratch, maxLen);

        if (baseScope.TryResolveUri(hrefUtf8, dest, out int written))
        {
            ReadOnlySpan<byte> resolvedSpan = dest[..written];
            resolvedUri = resolvedSpan.SequenceEqual(hrefUtf8) ? href : Encoding.UTF8.GetString(resolvedSpan);
            return;
        }

        resolvedUri = baseScope.ResolveUri(href);
    }

    private static void StageAttribute(
        ref byte[] attrBytes,
        ref int attrBytesUsed,
        ref StagedAttr[] stagedAttrs,
        ref int stagedCount,
        scoped ReadOnlySpan<byte> prefix,
        scoped ReadOnlySpan<byte> local,
        ref Utf8XmlReader reader,
        bool copyValue)
    {
        int prefixOffset = 0;
        int prefixLen = prefix.Length;
        if (prefixLen > 0)
        {
            prefixOffset = attrBytesUsed;
            EnsureByteCapacity(ref attrBytes, attrBytesUsed, attrBytesUsed + prefixLen);
            prefix.CopyTo(attrBytes.AsSpan(prefixOffset));
            attrBytesUsed += prefixLen;
        }

        int localOffset = 0;
        int localLen = local.Length;
        if (localLen > 0)
        {
            localOffset = attrBytesUsed;
            EnsureByteCapacity(ref attrBytes, attrBytesUsed, attrBytesUsed + localLen);
            local.CopyTo(attrBytes.AsSpan(localOffset));
            attrBytesUsed += localLen;
        }

        int valOffset = 0;
        int valLen = -1;
        if (copyValue)
            (valOffset, valLen) = CopyAttributeValue(ref attrBytes, ref attrBytesUsed, ref reader);

        if (stagedCount >= stagedAttrs.Length)
            GrowStagedAttrs(ref stagedAttrs, stagedCount + 1);

        stagedAttrs[stagedCount++] = new StagedAttr
        {
            PrefixOffset = prefixOffset,
            PrefixLength = prefixLen,
            LocalOffset = localOffset,
            LocalLength = localLen,
            ValueOffset = valOffset,
            ValueLength = valLen,
        };
    }

    private static (int Offset, int Length) CopyAttributeValue(
        ref byte[] attrBytes,
        ref int attrBytesUsed,
        ref Utf8XmlReader reader)
    {
        int offset = attrBytesUsed;
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> val = reader.ValueSpan;
            if (val.IsEmpty)
                return (offset, 0);
            EnsureByteCapacity(ref attrBytes, attrBytesUsed, attrBytesUsed + val.Length);
            val.CopyTo(attrBytes.AsSpan(offset));
            attrBytesUsed += val.Length;
            return (offset, val.Length);
        }

        int est = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        if (est == 0)
            return (offset, 0);

        EnsureByteCapacity(ref attrBytes, attrBytesUsed, checked(attrBytesUsed + est));
        int written;
        while (!reader.TryCopyValueTo(attrBytes.AsSpan(offset), out written))
        {
            est = checked(est * 2);
            EnsureByteCapacity(ref attrBytes, attrBytesUsed, checked(attrBytesUsed + est));
        }

        attrBytesUsed += written;
        return (offset, written);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsRelevantXLinkLocalName(ReadOnlySpan<byte> local) =>
        local.Length switch
        {
            2 => local.SequenceEqual("to"u8),
            4 => local.SequenceEqual("type"u8) || local.SequenceEqual("href"u8) || local.SequenceEqual("role"u8) ||
                 local.SequenceEqual("from"u8) || local.SequenceEqual("show"u8),
            5 => local.SequenceEqual("title"u8) || local.SequenceEqual("label"u8),
            7 => local.SequenceEqual("arcrole"u8) || local.SequenceEqual("actuate"u8),
            _ => false,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsArcExtensionAttribute(ReadOnlySpan<byte> local) =>
        local.Length switch
        {
            3 => local.SequenceEqual("use"u8),
            8 => local.SequenceEqual("priority"u8),
            _ => false,
        };

    private static XLinkElementKind ParseXLinkType(ReadOnlySpan<byte> value) =>
        value.Length switch
        {
            3 when value.SequenceEqual("arc"u8) => XLinkElementKind.Arc,
            5 when value.SequenceEqual("title"u8) => XLinkElementKind.Title,
            6 when value.SequenceEqual("simple"u8) => XLinkElementKind.Simple,
            7 when value.SequenceEqual("locator"u8) => XLinkElementKind.Locator,
            8 when value.SequenceEqual("extended"u8) => XLinkElementKind.Extended,
            8 when value.SequenceEqual("resource"u8) => XLinkElementKind.Resource,
            _ => XLinkElementKind.None,
        };

    private static XLinkShow ParseShowUtf8(ReadOnlySpan<byte> value) =>
        value.Length switch
        {
            3 when value.SequenceEqual("new"u8) => XLinkShow.New,
            5 when value.SequenceEqual("embed"u8) => XLinkShow.Embed,
            5 when value.SequenceEqual("other"u8) => XLinkShow.Other,
            7 when value.SequenceEqual("replace"u8) => XLinkShow.Replace,
            _ => XLinkShow.None,
        };

    private static XLinkActuate ParseActuateUtf8(ReadOnlySpan<byte> value) =>
        value.Length switch
        {
            5 when value.SequenceEqual("other"u8) => XLinkActuate.Other,
            6 when value.SequenceEqual("onLoad"u8) => XLinkActuate.OnLoad,
            9 when value.SequenceEqual("onRequest"u8) => XLinkActuate.OnRequest,
            _ => XLinkActuate.None,
        };

    private static void EnsureByteCapacity(ref byte[] buffer, int used, int required)
    {
        if (required <= buffer.Length)
            return;
        int next = Math.Max(buffer.Length * 2, required);
        byte[] grown = ArrayPool<byte>.Shared.Rent(next);
        if (used > 0)
            buffer.AsSpan(0, used).CopyTo(grown);
        ArrayPool<byte>.Shared.Return(buffer);
        buffer = grown;
    }

    private static Span<byte> EnsurePoolBuffer(ref byte[]? buffer, int required)
    {
        if (buffer is not null && buffer.Length >= required)
            return buffer;
        int next = buffer is null ? required : Math.Max(buffer.Length * 2, required);
        byte[] grown = ArrayPool<byte>.Shared.Rent(next);
        if (buffer is not null)
            ArrayPool<byte>.Shared.Return(buffer);
        buffer = grown;
        return grown;
    }

    private static void GrowStagedAttrs(ref StagedAttr[] array, int required)
    {
        int next = Math.Max(array.Length * 2, required);
        StagedAttr[] grown = ArrayPool<StagedAttr>.Shared.Rent(next);
        array.AsSpan().CopyTo(grown);
        ArrayPool<StagedAttr>.Shared.Return(array);
        array = grown;
    }

    private static void GrowFrames(ref ElementFrame[] array, int required)
    {
        int next = Math.Max(array.Length * 2, required);
        ElementFrame[] grown = ArrayPool<ElementFrame>.Shared.Rent(next);
        array.AsSpan().CopyTo(grown);
        ArrayPool<ElementFrame>.Shared.Return(array, clearArray: true);
        array = grown;
    }

    // -------------------------------------------------------------------------
    // DOM-backed parser (Parse(XmlDocument))
    // -------------------------------------------------------------------------

    private static string? GetXLinkType(XmlElementView element)
    {
        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (attr.NamespaceUriEquals(XLinkNamespaceUtf8) && attr.LocalNameEquals("type"u8))
                return attr.Value;
        }
        return null;
    }

    private static XLinkSimpleLink ReadSimpleLink(XmlElementView element, string? baseUriOverride)
    {
        string? href = null;
        string? role = null;
        string? arcrole = null;
        string? title = null;
        XLinkShow show = XLinkShow.None;
        XLinkActuate actuate = XLinkActuate.None;

        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (!attr.NamespaceUriEquals(XLinkNamespaceUtf8))
                continue;

            if (attr.LocalNameEquals("href"u8))
                href = attr.Value;
            else if (attr.LocalNameEquals("role"u8))
                role = attr.Value;
            else if (attr.LocalNameEquals("arcrole"u8))
                arcrole = attr.Value;
            else if (attr.LocalNameEquals("title"u8))
                title = attr.Value;
            else if (attr.LocalNameEquals("show"u8))
                show = ParseShow(attr.Value);
            else if (attr.LocalNameEquals("actuate"u8))
                actuate = ParseActuate(attr.Value);
        }

        List<XLinkTitle>? titles = ReadChildTitles(element);
        string? resolvedUri = ResolveHref(element, href, baseUriOverride);
        return new XLinkSimpleLink(
            href,
            resolvedUri,
            role,
            arcrole,
            title,
            show,
            actuate,
            element.DocumentOrder,
            titles ?? (IReadOnlyList<XLinkTitle>)[]);
    }

    private static XLinkExtendedLink ReadExtendedLink(
        XmlElementView element,
        string? baseUriOverride,
        int maxArcs,
        int extIndex,
        List<XLinkArc> allArcs,
        List<int> arcOwners,
        Dictionary<string, List<XLinkArc>> outgoingByFrom)
    {
        string? role = null;
        string? title = null;
        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (!attr.NamespaceUriEquals(XLinkNamespaceUtf8))
                continue;
            if (attr.LocalNameEquals("role"u8))
                role = attr.Value;
            else if (attr.LocalNameEquals("title"u8))
                title = attr.Value;
        }

        var locators = new List<XLinkLocator>();
        var resources = new List<XLinkResource>();
        var arcs = new List<XLinkArc>();
        var titles = new List<XLinkTitle>();

        foreach (XmlElementView child in element.EnumerateElements())
        {
            if (!child.HasAttributes)
                continue;
            string? childType = GetXLinkType(child);
            if (childType is null)
                continue;

            if (string.Equals(childType, "locator", StringComparison.Ordinal))
            {
                locators.Add(ReadLocator(child, baseUriOverride));
            }
            else if (string.Equals(childType, "resource", StringComparison.Ordinal))
            {
                resources.Add(ReadResource(child));
            }
            else if (string.Equals(childType, "arc", StringComparison.Ordinal))
            {
                int nextOrder = allArcs.Count;
                if (nextOrder >= maxArcs)
                {
                    throw XmlLinkingException.Create(
                        XmlLinkingFailureKind.LimitExceeded,
                        "STX_LINK_MAX_ARCS",
                        string.Create(CultureInfo.InvariantCulture, $"Document exceeded the maximum arc limit of {maxArcs}."));
                }

                XLinkArc arc = ReadArc(child, nextOrder);
                arcs.Add(arc);
                allArcs.Add(arc);
                arcOwners.Add(extIndex);
                if (!string.IsNullOrEmpty(arc.From))
                {
                    if (!outgoingByFrom.TryGetValue(arc.From, out List<XLinkArc>? list))
                    {
                        list = [];
                        outgoingByFrom[arc.From] = list;
                    }
                    list.Add(arc);
                }
            }
            else if (string.Equals(childType, "title", StringComparison.Ordinal))
            {
                titles.Add(ReadTitle(child));
            }
        }

        return new XLinkExtendedLink(
            role,
            title,
            locators,
            resources,
            arcs,
            titles,
            element.DocumentOrder);
    }

    private static XLinkLocator ReadLocator(XmlElementView element, string? baseUriOverride)
    {
        string? href = null;
        string? label = null;
        string? role = null;
        string? title = null;

        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (!attr.NamespaceUriEquals(XLinkNamespaceUtf8))
                continue;
            if (attr.LocalNameEquals("href"u8))
                href = attr.Value;
            else if (attr.LocalNameEquals("label"u8))
                label = attr.Value;
            else if (attr.LocalNameEquals("role"u8))
                role = attr.Value;
            else if (attr.LocalNameEquals("title"u8))
                title = attr.Value;
        }

        List<XLinkTitle>? titles = ReadChildTitles(element);
        return new XLinkLocator(
            href,
            ResolveHref(element, href, baseUriOverride),
            label,
            role,
            title,
            element.DocumentOrder,
            titles ?? (IReadOnlyList<XLinkTitle>)[]);
    }

    private static XLinkResource ReadResource(XmlElementView element)
    {
        string? label = null;
        string? role = null;
        string? title = null;

        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (!attr.NamespaceUriEquals(XLinkNamespaceUtf8))
                continue;
            if (attr.LocalNameEquals("label"u8))
                label = attr.Value;
            else if (attr.LocalNameEquals("role"u8))
                role = attr.Value;
            else if (attr.LocalNameEquals("title"u8))
                title = attr.Value;
        }

        List<XLinkTitle>? titles = ReadChildTitles(element);
        return new XLinkResource(
            label,
            role,
            title,
            element.GetInnerText(),
            element.DocumentOrder,
            titles ?? (IReadOnlyList<XLinkTitle>)[]);
    }

    private static XLinkArc ReadArc(XmlElementView element, int order)
    {
        string? from = null;
        string? to = null;
        string? arcrole = null;
        string? title = null;
        XLinkShow show = XLinkShow.None;
        XLinkActuate actuate = XLinkActuate.None;
        int? priority = null;
        string? use = null;

        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (attr.NamespaceUriEquals(XLinkNamespaceUtf8))
            {
                if (attr.LocalNameEquals("from"u8))
                    from = attr.Value;
                else if (attr.LocalNameEquals("to"u8))
                    to = attr.Value;
                else if (attr.LocalNameEquals("arcrole"u8))
                    arcrole = attr.Value;
                else if (attr.LocalNameEquals("title"u8))
                    title = attr.Value;
                else if (attr.LocalNameEquals("show"u8))
                    show = ParseShow(attr.Value);
                else if (attr.LocalNameEquals("actuate"u8))
                    actuate = ParseActuate(attr.Value);
            }
            else if (attr.NamespaceUriEquals(""u8))
            {
                if (attr.LocalNameEquals("priority"u8) &&
                    int.TryParse(attr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPriority))
                {
                    priority = parsedPriority;
                }
                else if (attr.LocalNameEquals("use"u8))
                {
                    use = attr.Value;
                }
            }
        }

        List<XLinkTitle>? titles = ReadChildTitles(element);
        return new XLinkArc(
            from,
            to,
            arcrole,
            title,
            show,
            actuate,
            order,
            element.DocumentOrder,
            priority,
            use,
            titles ?? (IReadOnlyList<XLinkTitle>)[]);
    }

    private static List<XLinkTitle>? ReadChildTitles(XmlElementView element)
    {
        List<XLinkTitle>? titles = null;
        foreach (XmlElementView child in element.EnumerateElements())
        {
            if (!child.HasAttributes)
                continue;
            if (string.Equals(GetXLinkType(child), "title", StringComparison.Ordinal))
            {
                titles ??= [];
                titles.Add(ReadTitle(child));
            }
        }
        return titles;
    }

    private static XLinkTitle ReadTitle(XmlElementView element)
    {
        string? language = null;
        foreach (XmlAttributeView attr in element.EnumerateAttributes())
        {
            if (attr.NamespaceUriEquals(XmlNamespaceUtf8) && attr.LocalNameEquals("lang"u8))
            {
                language = attr.Value;
                break;
            }
        }
        return new XLinkTitle(element.GetInnerText(), language, element.DocumentOrder);
    }

    private static string? ResolveHref(XmlElementView element, string? href, string? baseUriOverride)
    {
        if (href is null)
            return null;
        if (href.Length == 0 || href[0] == '#')
            return href;
        string resolved = element.ResolveUri(href);
        if (!string.IsNullOrEmpty(baseUriOverride))
            return XmlBaseUri.Resolve(baseUriOverride, resolved);
        return resolved;
    }

    private static XLinkShow ParseShow(string value) =>
        value switch
        {
            "new" => XLinkShow.New,
            "replace" => XLinkShow.Replace,
            "embed" => XLinkShow.Embed,
            "other" => XLinkShow.Other,
            _ => XLinkShow.None,
        };

    private static XLinkActuate ParseActuate(string value) =>
        value switch
        {
            "onLoad" => XLinkActuate.OnLoad,
            "onRequest" => XLinkActuate.OnRequest,
            "other" => XLinkActuate.Other,
            _ => XLinkActuate.None,
        };
}
