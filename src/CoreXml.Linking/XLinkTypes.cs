namespace CoreXml.Linking;

/// <summary>Represents the W3C XLink <c>xlink:show</c> behavior attribute values.</summary>
public enum XLinkShow
{
    /// <summary>No <c>xlink:show</c> attribute was specified, or the value was <c>none</c>.</summary>
    None = 0,

    /// <summary>Load the ending resource in a new window or context (<see langword="new"/>).</summary>
    New = 1,

    /// <summary>Load the ending resource replacing the starting resource (<c>replace</c>).</summary>
    Replace = 2,

    /// <summary>Load the ending resource embedded within the starting resource (<c>embed</c>).</summary>
    Embed = 3,

    /// <summary>Application-defined behavior (<c>other</c>).</summary>
    Other = 4,
}

/// <summary>Represents the W3C XLink <c>xlink:actuate</c> trigger attribute values.</summary>
public enum XLinkActuate
{
    /// <summary>No <c>xlink:actuate</c> attribute was specified, or the value was <c>none</c>.</summary>
    None = 0,

    /// <summary>Traverse the link automatically when the starting resource is loaded (<c>onLoad</c>).</summary>
    OnLoad = 1,

    /// <summary>Traverse the link only upon explicit user or application request (<c>onRequest</c>).</summary>
    OnRequest = 2,

    /// <summary>Application-defined actuation trigger (<c>other</c>).</summary>
    Other = 3,
}

/// <summary>Represents an <c>xlink:type="title"</c> child element.</summary>
public sealed record XLinkTitle(
    string Text,
    string? Language,
    int ElementDocumentOrder);

/// <summary>Represents a W3C XLink <c>xlink:type="simple"</c> element.</summary>
public sealed record XLinkSimpleLink(
    string? Href,
    string? ResolvedUri,
    string? Role,
    string? ArcRole,
    string? Title,
    XLinkShow Show,
    XLinkActuate Actuate,
    int ElementDocumentOrder,
    IReadOnlyList<XLinkTitle> Titles);

/// <summary>Represents a W3C XLink <c>xlink:type="locator"</c> remote participating resource.</summary>
public sealed record XLinkLocator(
    string? Href,
    string? ResolvedUri,
    string? Label,
    string? Role,
    string? Title,
    int ElementDocumentOrder,
    IReadOnlyList<XLinkTitle> Titles);

/// <summary>Represents a W3C XLink <c>xlink:type="resource"</c> local participating resource.</summary>
public sealed record XLinkResource(
    string? Label,
    string? Role,
    string? Title,
    string TextContent,
    int ElementDocumentOrder,
    IReadOnlyList<XLinkTitle> Titles);

/// <summary>Represents a W3C XLink <c>xlink:type="arc"</c> traversal rule within an extended link.</summary>
public sealed record XLinkArc(
    string? From,
    string? To,
    string? ArcRole,
    string? Title,
    XLinkShow Show,
    XLinkActuate Actuate,
    int Order,
    int ElementDocumentOrder,
    int? Priority,
    string? Use,
    IReadOnlyList<XLinkTitle> Titles);

/// <summary>Represents a W3C XLink <c>xlink:type="extended"</c> link container.</summary>
public sealed record XLinkExtendedLink(
    string? Role,
    string? Title,
    IReadOnlyList<XLinkLocator> Locators,
    IReadOnlyList<XLinkResource> Resources,
    IReadOnlyList<XLinkArc> Arcs,
    IReadOnlyList<XLinkTitle> Titles,
    int ElementDocumentOrder)
{
    /// <summary>
    /// Resolves arc override precedence and prohibition semantics (for example, XBRL <c>priority</c> and <c>use="prohibited"</c>) within this extended link.
    /// </summary>
    /// <param name="arcrole">Optional arcrole filter.</param>
    /// <param name="prioritySelector">Optional priority selector (higher wins; defaults to <see cref="XLinkArc.Priority"/> or 0).</param>
    /// <param name="isProhibited">Optional prohibition predicate (defaults to <c>use == "prohibited"</c>).</param>
    /// <returns>The effective non-prohibited arcs ordered by document order.</returns>
    public IReadOnlyList<XLinkArc> ResolveArcOverrides(
        string? arcrole = null,
        Func<XLinkArc, int>? prioritySelector = null,
        Func<XLinkArc, bool>? isProhibited = null) =>
        XLinkGraph.ResolveArcOverridesCore(Arcs, arcrole, prioritySelector, isProhibited);
}

/// <summary>Represents one traversed arc edge emitted by <see cref="XLinkGraph.Traverse"/>.</summary>
public sealed record XLinkTraversalStep(
    string FromLabel,
    string ToLabel,
    XLinkArc Arc,
    int Depth);

/// <summary>Summarizes a bounded XLink traversal.</summary>
public sealed record XLinkTraversalResult(
    IReadOnlyList<XLinkTraversalStep> Steps,
    int ExpandedLinks,
    int MaxDepthReached,
    IReadOnlySet<string> VisitedLabels);
