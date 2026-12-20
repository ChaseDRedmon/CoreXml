namespace System.Text.Xml.Xbrl;

/// <summary>Identifies the period shape of an XBRL context.</summary>
public enum XbrlPeriodKind
{
    /// <summary>Point-in-time instant period.</summary>
    Instant = 0,

    /// <summary>Bounded start/end duration period.</summary>
    Duration = 1,

    /// <summary>Unbounded forever period.</summary>
    Forever = 2,
}

/// <summary>Represents the period element of an XBRL context.</summary>
public sealed record XbrlPeriod(
    XbrlPeriodKind Kind,
    string? Instant = null,
    string? StartDate = null,
    string? EndDate = null)
{
    /// <summary>Formats this period as an OIM period string.</summary>
    public string ToOimString() => Kind switch
    {
        XbrlPeriodKind.Instant => Instant ?? string.Empty,
        XbrlPeriodKind.Duration => string.Concat(StartDate ?? string.Empty, "/", EndDate ?? string.Empty),
        XbrlPeriodKind.Forever => "forever",
        _ => string.Empty,
    };
}

/// <summary>Represents an explicit or typed dimension member inside an XBRL context segment or scenario.</summary>
public sealed record XbrlDimensionMember(
    XmlExpandedName Dimension,
    bool IsTyped,
    XmlExpandedName? ExplicitMember = null,
    string? TypedMemberElementName = null,
    string? TypedMemberValue = null,
    string? TypedMemberNamespaceUri = null);

/// <summary>Represents the entity element of an XBRL context.</summary>
public sealed record XbrlEntity(
    string Scheme,
    string Identifier,
    IReadOnlyList<XbrlDimensionMember> SegmentDimensions);

/// <summary>Represents an XBRL 2.1 context with exact entity, period, and dimension metadata.</summary>
public sealed record XbrlContext(
    string Id,
    XbrlEntity Entity,
    XbrlPeriod Period,
    IReadOnlyList<XbrlDimensionMember> ScenarioDimensions)
{
    /// <summary>Enumerates all explicit and typed dimension members across segment and scenario.</summary>
    public IEnumerable<XbrlDimensionMember> AllDimensions =>
        Entity.SegmentDimensions.Count == 0
            ? ScenarioDimensions
            : ScenarioDimensions.Count == 0
                ? Entity.SegmentDimensions
                : Entity.SegmentDimensions.Concat(ScenarioDimensions);
}

/// <summary>Represents an XBRL 2.1 unit (simple measure list or numerator/denominator divide).</summary>
public sealed record XbrlUnit(
    string Id,
    IReadOnlyList<XmlExpandedName> NumeratorMeasures,
    IReadOnlyList<XmlExpandedName> DenominatorMeasures)
{
    /// <summary>Gets a value indicating whether this unit is a divide unit with denominator measures.</summary>
    public bool IsDivide => DenominatorMeasures.Count > 0;
}

/// <summary>Classifies an XBRL fact.</summary>
public enum XbrlFactKind
{
    /// <summary>Numeric item fact (monetary, decimal, integer, shares, etc.) with exact lexical preservation.</summary>
    Numeric = 0,

    /// <summary>Non-numeric item fact (string, date, boolean, HTML/escaped text, etc.).</summary>
    NonNumeric = 1,

    /// <summary>Tuple grouping fact.</summary>
    Tuple = 2,
}

/// <summary>
/// Represents an XBRL fact with exact lexical value preservation. Monetary and decimal facts are never
/// converted through binary <see cref="float"/> or <see cref="double"/>.
/// </summary>
public sealed record XbrlFact(
    string? Id,
    XmlExpandedName Name,
    XbrlFactKind Kind,
    string? ContextRef,
    string? UnitRef,
    string? Decimals,
    string? Precision,
    string RawValue,
    decimal? DecimalValue,
    bool IsNil,
    string? Language,
    bool IsEscaped,
    IReadOnlyList<string> FootnoteRefs,
    string? ParentTupleId = null);

/// <summary>Represents an XBRL footnote resource linked to one or more facts.</summary>
public sealed record XbrlFootnote(
    string Id,
    string? Language,
    string? Role,
    string Text);

/// <summary>Represents a parsed XBRL 2.1 or Inline XBRL 1.1 instance report.</summary>
public sealed class XbrlInstance
{
    /// <summary>Gets the declared taxonomy schema references (<c>link:schemaRef</c>).</summary>
    public IReadOnlyList<string> SchemaRefs { get; }

    /// <summary>Gets the declared linkbase references (<c>link:linkbaseRef</c>).</summary>
    public IReadOnlyList<string> LinkbaseRefs { get; }

    /// <summary>Gets the contexts indexed by context ID.</summary>
    public IReadOnlyDictionary<string, XbrlContext> Contexts { get; }

    /// <summary>Gets the units indexed by unit ID.</summary>
    public IReadOnlyDictionary<string, XbrlUnit> Units { get; }

    /// <summary>Gets the extracted facts in document order.</summary>
    public IReadOnlyList<XbrlFact> Facts { get; }

    /// <summary>Gets the footnotes indexed by footnote ID.</summary>
    public IReadOnlyDictionary<string, XbrlFootnote> Footnotes { get; }

    /// <summary>Gets the namespace prefix-to-URI map observed on the instance.</summary>
    public IReadOnlyDictionary<string, string> Namespaces { get; }

    /// <summary>Initializes a new <see cref="XbrlInstance"/>.</summary>
    public XbrlInstance(
        IReadOnlyList<string> schemaRefs,
        IReadOnlyList<string> linkbaseRefs,
        IReadOnlyDictionary<string, XbrlContext> contexts,
        IReadOnlyDictionary<string, XbrlUnit> units,
        IReadOnlyList<XbrlFact> facts,
        IReadOnlyDictionary<string, XbrlFootnote> footnotes,
        IReadOnlyDictionary<string, string> namespaces)
    {
        SchemaRefs = schemaRefs ?? throw new ArgumentNullException(nameof(schemaRefs));
        LinkbaseRefs = linkbaseRefs ?? throw new ArgumentNullException(nameof(linkbaseRefs));
        Contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        Units = units ?? throw new ArgumentNullException(nameof(units));
        Facts = facts ?? throw new ArgumentNullException(nameof(facts));
        Footnotes = footnotes ?? throw new ArgumentNullException(nameof(footnotes));
        Namespaces = namespaces ?? throw new ArgumentNullException(nameof(namespaces));
    }
}
