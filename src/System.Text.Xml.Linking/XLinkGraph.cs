using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Linking;

/// <summary>
/// Represents a parsed, bounded W3C XLink 1.0/1.1 graph extracted from a <see cref="XmlDocument"/>.
/// </summary>
public sealed class XLinkGraph
{
    /// <summary>The normative W3C XLink 1.0/1.1 namespace URI (<c>http://www.w3.org/1999/xlink</c>).</summary>
    public const string NamespaceUri = "http://www.w3.org/1999/xlink";

    private static ReadOnlySpan<byte> XLinkNamespaceUtf8 => "http://www.w3.org/1999/xlink"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

    private readonly Dictionary<string, List<XLinkArc>> _outgoingByFrom;
    private readonly List<XLinkArc> _wildcardFromArcs;
    private readonly List<XLinkArc> _allArcs;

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
        Dictionary<string, List<XLinkArc>> outgoingByFrom,
        List<XLinkArc> wildcardFromArcs,
        int scannedNodeCount)
    {
        SimpleLinks = simpleLinks;
        ExtendedLinks = extendedLinks;
        _allArcs = allArcs;
        _outgoingByFrom = outgoingByFrom;
        _wildcardFromArcs = wildcardFromArcs;
        ScannedNodeCount = scannedNodeCount;
    }

    /// <summary>Parses a UTF-8 XML document (with DTD processing disabled) and extracts its XLink graph.</summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML payload.</param>
    /// <param name="options">Optional bounded linking options.</param>
    /// <returns>The parsed <see cref="XLinkGraph"/>.</returns>
    public static XLinkGraph Parse(ReadOnlySpan<byte> utf8Xml, XmlLinkOptions? options = null)
    {
        XmlLinkOptions effective = options ?? XmlLinkOptions.Default;
        XmlDocument document;
        try
        {
            document = XmlDocument.Parse(
                utf8Xml,
                new XmlDocumentOptions
                {
                    BaseUri = effective.BaseUri ?? string.Empty,
                    MaxDocumentBytes = effective.MaxDocumentBytes,
                });
        }
        catch (XmlProcessingException ex)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidDocument,
                "STX_LINK_INVALID_DOCUMENT",
                ex.Message,
                innerException: ex);
        }

        using (document)
        {
            return ParseCore(document, effective, baseUriOverride: null);
        }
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
        var outgoingByFrom = new Dictionary<string, List<XLinkArc>>(StringComparer.Ordinal);
        var wildcardFromArcs = new List<XLinkArc>();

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
                XLinkExtendedLink extended = ReadExtendedLink(
                    element,
                    baseUriOverride,
                    maxArcs,
                    allArcs,
                    outgoingByFrom,
                    wildcardFromArcs);
                extendedLinks.Add(extended);
            }
        }

        return new XLinkGraph(
            simpleLinks,
            extendedLinks,
            allArcs,
            outgoingByFrom,
            wildcardFromArcs,
            scannedNodes);
    }

    /// <summary>Gets all outgoing arcs whose <c>xlink:from</c> label matches <paramref name="label"/> (plus unlabelled wildcard arcs).</summary>
    public IReadOnlyList<XLinkArc> GetOutgoingArcs(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        bool hasExact = _outgoingByFrom.TryGetValue(label, out List<XLinkArc>? exact);
        if (!hasExact && _wildcardFromArcs.Count == 0)
            return [];
        if (hasExact && _wildcardFromArcs.Count == 0)
            return exact!;
        if (!hasExact)
            return _wildcardFromArcs;

        var combined = new List<XLinkArc>(exact!.Count + _wildcardFromArcs.Count);
        combined.AddRange(exact);
        combined.AddRange(_wildcardFromArcs);
        combined.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return combined;
    }

    /// <summary>
    /// Resolves arc override precedence and prohibition semantics across all arcs in this graph.
    /// Higher priority wins (ties break in favor of later document order); if the winning arc is prohibited, it is suppressed.
    /// </summary>
    /// <param name="arcrole">Optional arcrole filter.</param>
    /// <param name="prioritySelector">Optional priority selector hook (higher wins; defaults to <see cref="XLinkArc.Priority"/> or 0).</param>
    /// <param name="isProhibited">Optional prohibition hook (defaults to <c>use == "prohibited"</c>).</param>
    /// <returns>The effective non-prohibited arcs ordered by document order.</returns>
    public IReadOnlyList<XLinkArc> ResolveArcOverrides(
        string? arcrole = null,
        Func<XLinkArc, int>? prioritySelector = null,
        Func<XLinkArc, bool>? isProhibited = null) =>
        ResolveArcOverridesCore(_allArcs, arcrole, prioritySelector, isProhibited);

    internal static List<XLinkArc> ResolveArcOverridesCore(
        IReadOnlyList<XLinkArc> arcs,
        string? arcrole,
        Func<XLinkArc, int>? prioritySelector,
        Func<XLinkArc, bool>? isProhibited)
    {
        if (arcs.Count == 0)
            return [];

        var winners = new Dictionary<(string From, string To, string ArcRole), (XLinkArc Arc, int Priority)>();
        for (int i = 0; i < arcs.Count; i++)
        {
            XLinkArc arc = arcs[i];
            if (arcrole is not null && !string.Equals(arc.ArcRole, arcrole, StringComparison.Ordinal))
                continue;

            var key = (arc.From ?? string.Empty, arc.To ?? string.Empty, arc.ArcRole ?? string.Empty);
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
        List<XLinkArc>? overrideWildcard = null;
        if (applyArcOverrides)
        {
            List<XLinkArc> resolved = ResolveArcOverridesCore(
                _allArcs,
                arcrole,
                effective.ArcPrioritySelector,
                effective.IsArcProhibited);
            overrideIndex = new Dictionary<string, List<XLinkArc>>(StringComparer.Ordinal);
            overrideWildcard = [];
            for (int i = 0; i < resolved.Count; i++)
            {
                XLinkArc arc = resolved[i];
                if (string.IsNullOrEmpty(arc.From))
                {
                    overrideWildcard.Add(arc);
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
        }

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

            IReadOnlyList<XLinkArc> outgoing = GetOutgoingForTraversal(current, arcrole, overrideIndex, overrideWildcard);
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

    private IReadOnlyList<XLinkArc> GetOutgoingForTraversal(
        string label,
        string? arcrole,
        Dictionary<string, List<XLinkArc>>? overrideIndex,
        List<XLinkArc>? overrideWildcard)
    {
        if (overrideIndex is not null && overrideWildcard is not null)
        {
            bool hasExact = overrideIndex.TryGetValue(label, out List<XLinkArc>? exact);
            if (!hasExact && overrideWildcard.Count == 0)
                return [];
            if (hasExact && overrideWildcard.Count == 0)
                return exact!;
            if (!hasExact)
                return overrideWildcard;
            var merged = new List<XLinkArc>(exact!.Count + overrideWildcard.Count);
            merged.AddRange(exact);
            merged.AddRange(overrideWildcard);
            merged.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            return merged;
        }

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
        List<XLinkArc> allArcs,
        Dictionary<string, List<XLinkArc>> outgoingByFrom,
        List<XLinkArc> wildcardFromArcs)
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
                if (string.IsNullOrEmpty(arc.From))
                {
                    wildcardFromArcs.Add(arc);
                }
                else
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
            else if (attr.NamespaceUri.Length == 0)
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
