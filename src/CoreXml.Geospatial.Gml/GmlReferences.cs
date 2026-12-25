using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.Linking;

namespace CoreXml.Geospatial.Gml;

/// <summary>Bounded options for <see cref="GmlIdIndex"/> and <see cref="GmlReferenceResolver"/>.</summary>
public sealed class GmlReferenceOptions
{
    /// <summary>Gets the default options (offline-only catalog resolution, strict duplicate ID and cycle rejection).</summary>
    public static GmlReferenceOptions Default { get; } = new();

    /// <summary>Gets or sets the maximum number of indexed nodes/IDs. Defaults to 100,000.</summary>
    public int MaxGraphNodes { get; set; } = 100_000;

    private int _maxDepth = 64;

    /// <summary>Gets or sets the maximum traversal recursion depth (1..1024). Defaults to 64.</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxDepth = value;
        }
    }

    /// <summary>Gets or sets the maximum expanded references during traversal (diamond-DAG amplification guard). Defaults to 10,000.</summary>
    public int MaxExpandedReferences { get; set; } = 10_000;

    /// <summary>Gets or sets whether duplicate <c>gml:id</c> values are rejected. Defaults to <see langword="true"/>.</summary>
    public bool RejectDuplicateIds { get; set; } = true;

    /// <summary>Gets or sets an optional offline OASIS catalog resolver for resolving external resources without network access.</summary>
    public CatalogRestrictedResolver? CatalogResolver { get; set; }
}

/// <summary>Indexes <c>gml:id</c> (GML 3.1/3.2/3.3) and <c>xml:id</c> attributes over an <see cref="XmlDocument"/> via <see cref="XmlFragmentResolver"/>.</summary>
public sealed class GmlIdIndex
{
    private readonly XmlFragmentResolver _fragmentResolver;

    private GmlIdIndex(XmlFragmentResolver fragmentResolver)
    {
        _fragmentResolver = fragmentResolver;
    }

    /// <summary>Gets the count of unique indexed identifiers.</summary>
    public int Count => _fragmentResolver.IndexedIdCount;

    /// <summary>Builds a bounded <see cref="GmlIdIndex"/> over <paramref name="document"/>.</summary>
    public static GmlIdIndex Build(XmlDocument document, GmlReferenceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        GmlReferenceOptions effective = options ?? GmlReferenceOptions.Default;

        var linkOptions = new XmlLinkOptions
        {
            MaxGraphNodes = effective.MaxGraphNodes,
            RejectDuplicateIds = effective.RejectDuplicateIds,
            CustomIdAttributes =
            [
                XmlExpandedName.Get("id", GmlConstants.Gml32NamespaceUri),
                XmlExpandedName.Get("id", GmlConstants.Gml31NamespaceUri),
                XmlExpandedName.Get("id", GmlConstants.Gml33NamespaceUri),
            ],
        };

        try
        {
            return new GmlIdIndex(XmlFragmentResolver.BuildIdIndex(document, linkOptions));
        }
        catch (XmlLinkingException ex) when (ex.FailureKind == XmlLinkingFailureKind.DuplicateId)
        {
            throw new GmlException(GmlFailureKind.DuplicateId, ex.Message, ex.TargetUri, ex);
        }
        catch (XmlLinkingException ex) when (ex.FailureKind == XmlLinkingFailureKind.LimitExceeded)
        {
            throw new GmlException(GmlFailureKind.LimitExceeded, ex.Message, ex.TargetUri, ex);
        }
        catch (XmlLinkingException ex)
        {
            throw new GmlException(GmlFailureKind.ReferenceResolutionFailed, ex.Message, ex.TargetUri, ex);
        }
    }

    /// <summary>Attempts to resolve a raw identifier or <c>#gml:id</c> shorthand fragment.</summary>
    public bool TryResolve(string fragmentOrId, out XmlElementView element)
    {
        ArgumentNullException.ThrowIfNull(fragmentOrId);
        try
        {
            return _fragmentResolver.TryResolve(fragmentOrId, out element);
        }
        catch (XmlLinkingException ex)
        {
            throw new GmlException(GmlFailureKind.ReferenceResolutionFailed, ex.Message, fragmentOrId, ex);
        }
    }

    /// <summary>Resolves a raw identifier or <c>#gml:id</c> shorthand fragment, throwing <see cref="GmlException"/> if missing.</summary>
    public XmlElementView Resolve(string fragmentOrId)
    {
        if (TryResolve(fragmentOrId, out XmlElementView element))
            return element;
        throw new GmlException(GmlFailureKind.ReferenceResolutionFailed, $"GML target '{fragmentOrId}' was not found.", fragmentOrId);
    }
}

/// <summary>Summary returned by bounded <see cref="GmlReferenceResolver.Traverse"/>.</summary>
public sealed record GmlTraversalResult(
    IReadOnlyList<XmlElementView> VisitedElements,
    int ExpandedReferences,
    int SharedDagHits,
    int MaxDepthReached);

/// <summary>
/// Bounded resolver for same-document <c>#gml:id</c> and <c>xlink:href</c> references with true cycle detection,
/// memoized diamond-DAG guards, and offline-only OASIS catalog resource lookups (zero ambient network fetches).
/// </summary>
public sealed class GmlReferenceResolver
{
    private readonly GmlIdIndex _idIndex;
    private readonly GmlReferenceOptions _options;
    private readonly int _maxDepth;

    /// <summary>Initializes a new <see cref="GmlReferenceResolver"/> over <paramref name="document"/>.</summary>
    public GmlReferenceResolver(XmlDocument document, GmlReferenceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        _options = options ?? GmlReferenceOptions.Default;
        _maxDepth = _options.MaxDepth;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_maxDepth, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_maxDepth, 1024, nameof(options));
        _idIndex = GmlIdIndex.Build(document, _options);
    }

    /// <summary>Gets the underlying <see cref="GmlIdIndex"/>.</summary>
    public GmlIdIndex IdIndex => _idIndex;

    /// <summary>
    /// Attempts to resolve an offline external resource URI strictly via the configured OASIS catalog resolver.
    /// Returns <see langword="false"/> when no catalog is configured or the URI is unmapped (never hits the network).
    /// </summary>
    public bool TryResolveOfflineResource(string uri, out ReadOnlyMemory<byte> bytes, out string? resolvedUri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (_options.CatalogResolver is null)
        {
            bytes = default;
            resolvedUri = null;
            return false;
        }
        return _options.CatalogResolver.ResolveUriOrSystemBytes(uri, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved
            && resolvedUri is not null;
    }

    /// <summary>
    /// Traverses same-document <c>xlink:href="#..."</c> links starting at <paramref name="root"/>.
    /// Rejects true reference cycles with <see cref="GmlFailureKind.CycleDetected"/>, memoizes already-completed
    /// nodes to prevent exponential diamond-DAG blowup, and rejects external URIs (use <see cref="TryResolveOfflineResource"/> for offline catalog lookups).
    /// </summary>
    public GmlTraversalResult Traverse(XmlElementView root)
    {
        var active = new HashSet<int>();
        var completed = new HashSet<int>();
        var visitedOrder = new List<XmlElementView>();
        int expanded = 0;
        int sharedHits = 0;
        int maxDepth = 0;

        Visit(root, 0, active, completed, visitedOrder, ref expanded, ref sharedHits, ref maxDepth);
        return new GmlTraversalResult(visitedOrder, expanded, sharedHits, maxDepth);
    }

    private void Visit(
        XmlElementView current,
        int depth,
        HashSet<int> active,
        HashSet<int> completed,
        List<XmlElementView> visitedOrder,
        ref int expanded,
        ref int sharedHits,
        ref int maxDepth)
    {
        if (depth > _maxDepth)
            throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"GML xlink traversal exceeded MaxDepth ({_maxDepth})."), current.LocalName);
        if (depth > maxDepth)
            maxDepth = depth;

        int order = current.DocumentOrder;
        if (!active.Add(order))
            throw new GmlException(GmlFailureKind.CycleDetected, $"Cycle detected while traversing xlink:href at element <{current.LocalName}>.", current.LocalName);

        try
        {
            visitedOrder.Add(current);

            if (current.TryGetAttribute("href", out string? href, GmlConstants.XLinkNamespaceUri) && !string.IsNullOrWhiteSpace(href))
            {
                FollowHref(href.Trim(), depth + 1, active, completed, visitedOrder, ref expanded, ref sharedHits, ref maxDepth);
            }

            foreach (XmlElementView child in current.EnumerateElements())
            {
                if (completed.Contains(child.DocumentOrder))
                    continue;
                if (child.TryGetAttribute("href", out string? childHref, GmlConstants.XLinkNamespaceUri) && !string.IsNullOrWhiteSpace(childHref))
                {
                    FollowHref(childHref.Trim(), depth + 1, active, completed, visitedOrder, ref expanded, ref sharedHits, ref maxDepth);
                }
                else
                {
                    Visit(child, depth + 1, active, completed, visitedOrder, ref expanded, ref sharedHits, ref maxDepth);
                }
            }
        }
        finally
        {
            active.Remove(order);
            completed.Add(order);
        }
    }

    private void FollowHref(
        string href,
        int nextDepth,
        HashSet<int> active,
        HashSet<int> completed,
        List<XmlElementView> visitedOrder,
        ref int expanded,
        ref int sharedHits,
        ref int maxDepth)
    {
        if (++expanded > _options.MaxExpandedReferences)
            throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"GML xlink expansion exceeded MaxExpandedReferences ({_options.MaxExpandedReferences})."), href);

        if (href[0] != '#')
            throw new GmlException(GmlFailureKind.ReferenceResolutionFailed, $"External xlink:href '{href}' cannot be fetched during ambient traversal.", href);

        XmlElementView target = _idIndex.Resolve(href);
        if (active.Contains(target.DocumentOrder))
            throw new GmlException(GmlFailureKind.CycleDetected, $"Cycle detected following xlink:href '{href}'.", href);

        if (completed.Contains(target.DocumentOrder))
        {
            sharedHits++;
            return;
        }

        Visit(target, nextDepth, active, completed, visitedOrder, ref expanded, ref sharedHits, ref maxDepth);
    }
}
