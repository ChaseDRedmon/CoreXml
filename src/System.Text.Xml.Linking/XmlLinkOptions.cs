namespace System.Text.Xml.Linking;

/// <summary>Bounded resource quotas and policy options governing XML linking, ID indexing, fragment resolution, and graph traversal.</summary>
public sealed record XmlLinkOptions
{
    private readonly int _maxLinkDepth = 16;
    private readonly int _maxExpandedLinks = 1_024;
    private readonly int _maxGraphNodes = 65_536;
    private readonly int _maxArcs = 65_536;
    private readonly int _maxXPointerDepth = 64;
    private readonly int _maxDocumentBytes = 16 * 1024 * 1024;

    /// <summary>Gets the default bounded XML linking options (deny-by-default external links, duplicate IDs rejected).</summary>
    public static XmlLinkOptions Default { get; } = new();

    /// <summary>Gets or initializes the maximum link traversal depth (default 16).</summary>
    public int MaxLinkDepth
    {
        get => _maxLinkDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxLinkDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum number of expanded links/edges permitted during traversal (default 1,024).</summary>
    public int MaxExpandedLinks
    {
        get => _maxExpandedLinks;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxExpandedLinks = value;
        }
    }

    /// <summary>Gets or initializes the maximum number of element nodes permitted while indexing or building a link graph (default 65,536).</summary>
    public int MaxGraphNodes
    {
        get => _maxGraphNodes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxGraphNodes = value;
        }
    }

    /// <summary>Gets or initializes the maximum number of XLink arcs permitted in a graph (default 65,536).</summary>
    public int MaxArcs
    {
        get => _maxArcs;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxArcs = value;
        }
    }

    /// <summary>Gets or initializes the maximum segment depth permitted in an XPointer <c>element()</c> child sequence (default 64).</summary>
    public int MaxXPointerDepth
    {
        get => _maxXPointerDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxXPointerDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum UTF-8 document byte length accepted by <see cref="XLinkGraph.Parse(System.ReadOnlySpan{byte}, XmlLinkOptions?)"/> (default 16 MiB).</summary>
    public int MaxDocumentBytes
    {
        get => _maxDocumentBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDocumentBytes = value;
        }
    }

    /// <summary>Gets or initializes whether duplicate identifier values fail closed with <see cref="XmlLinkingFailureKind.DuplicateId"/> (default <see langword="true"/>).</summary>
    public bool RejectDuplicateIds { get; init; } = true;

    /// <summary>Gets or initializes additional attribute expanded names treated as element identifiers alongside <c>xml:id</c> (for example, <c>gml:id</c> or unqualified <c>id</c>).</summary>
    public IReadOnlyList<XmlExpandedName> CustomIdAttributes { get; init; } = [];

    /// <summary>Gets or initializes whether external (non-fragment) links may be passed to <see cref="LinkResolver"/> (default <see langword="false"/>).</summary>
    public bool AllowExternalLinks { get; init; }

    /// <summary>Gets or initializes the external link resolver used when <see cref="AllowExternalLinks"/> is <see langword="true"/>. Defaults to <see cref="DenyAllLinkResolver.Instance"/>.</summary>
    public IXmlLinkResolver? LinkResolver { get; init; }

    /// <summary>Gets or initializes an optional base URI override for resolving relative <c>xlink:href</c> values.</summary>
    public string? BaseUri { get; init; }

    /// <summary>Gets or initializes an optional priority selector hook used by arc override resolution (higher value wins).</summary>
    public Func<XLinkArc, int>? ArcPrioritySelector { get; init; }

    /// <summary>Gets or initializes an optional prohibition predicate hook used by arc override resolution (for example, XBRL <c>use="prohibited"</c> semantics).</summary>
    public Func<XLinkArc, bool>? IsArcProhibited { get; init; }
}
