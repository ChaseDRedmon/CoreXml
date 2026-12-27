using System.Collections.Frozen;
using System.Globalization;
using CoreXml.Dom;
using System.Text;

namespace CoreXml.LegalDocML;

/// <summary>Kind of temporal amendment applied to an Akoma Ntoso provision.</summary>
public enum TemporalAmendmentKind
{
    /// <summary>Text inserted into a provision (<c>ins</c>).</summary>
    Insertion = 0,

    /// <summary>Text deleted from a provision (<c>del</c>).</summary>
    Deletion = 1,

    /// <summary>Text substituted with replacement text.</summary>
    Substitution = 2,

    /// <summary>Provision repealed as of an effective date.</summary>
    Repeal = 3,

    /// <summary>Provision renumbered as of an effective date.</summary>
    Renumbering = 4,
}

/// <summary>Diagnostic emitted while parsing or validating an Akoma Ntoso document.</summary>
/// <param name="Code">Machine-readable code.</param>
/// <param name="Location">Logical element path.</param>
/// <param name="Message">Diagnostic message.</param>
public sealed record AkomaNtosoDiagnostic(string Code, string Location, string Message);

/// <summary>Options controlling Akoma Ntoso parsing and redlining bounds.</summary>
public sealed class AkomaNtosoOptions
{
    /// <summary>Gets or sets the maximum UTF-8 input size in bytes.</summary>
    public int MaxInputBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML element nesting depth.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum provisions extracted into the model.</summary>
    public int MaxProvisions { get; set; } = 50_000;

    /// <summary>Gets or sets the maximum temporal amendments extracted.</summary>
    public int MaxAmendments { get; set; } = 50_000;

    /// <summary>Gets or sets a value indicating whether the Akoma Ntoso 3.0 namespace is strictly required.</summary>
    public bool RequireNamespace { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether <c>FRBRuri/@value</c> attributes must parse as valid FRBR URIs.</summary>
    public bool ValidateFrbrUris { get; set; } = true;

    internal void Validate()
    {
        if (MaxInputBytes <= 0) throw new InvalidOperationException("MaxInputBytes must be positive.");
        if (MaxDepth <= 0) throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxProvisions <= 0) throw new InvalidOperationException("MaxProvisions must be positive.");
        if (MaxAmendments <= 0) throw new InvalidOperationException("MaxAmendments must be positive.");
    }
}

/// <summary>A single inline text or element segment preserving mixed-content document order.</summary>
public sealed class AkomaNtosoInlineSpan
{
    /// <summary>Initializes a new <see cref="AkomaNtosoInlineSpan"/>.</summary>
    public AkomaNtosoInlineSpan(
        string text,
        bool isElement = false,
        string? elementName = null,
        string? elementId = null,
        string? period = null,
        string? href = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
        IsElement = isElement;
        ElementName = elementName;
        ElementId = elementId;
        Period = period;
        Href = href;
    }

    /// <summary>Gets the inline text content.</summary>
    public string Text { get; }

    /// <summary>Gets a value indicating whether this span represents an inline XML element (for example <c>ins</c>, <c>del</c>, or <see langword="ref"/>).</summary>
    public bool IsElement { get; }

    /// <summary>Gets the inline element local name, if <see cref="IsElement"/> is <see langword="true"/>.</summary>
    public string? ElementName { get; }

    /// <summary>Gets the inline <c>eId</c> attribute, if present.</summary>
    public string? ElementId { get; }

    /// <summary>Gets the temporal <c>period</c> attribute reference, if present.</summary>
    public string? Period { get; }

    /// <summary>Gets the <c>href</c> FRBR reference attribute, if present.</summary>
    public string? Href { get; }
}

/// <summary>A temporal amendment attached to an Akoma Ntoso provision.</summary>
public sealed class AkomaNtosoTemporalAmendment
{
    /// <summary>Initializes a new <see cref="AkomaNtosoTemporalAmendment"/>.</summary>
    public AkomaNtosoTemporalAmendment(
        string id,
        TemporalAmendmentKind kind,
        string? targetEid,
        DateOnly? effectiveDate,
        string? text,
        FrbrUri? sourceUri = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
        Kind = kind;
        TargetEid = targetEid;
        EffectiveDate = effectiveDate;
        Text = text;
        SourceUri = sourceUri;
    }

    /// <summary>Gets the amendment identifier (<c>eId</c> or <c>refersTo</c>).</summary>
    public string Id { get; }

    /// <summary>Gets the amendment kind.</summary>
    public TemporalAmendmentKind Kind { get; }

    /// <summary>Gets the target provision <c>eId</c>, if known.</summary>
    public string? TargetEid { get; }

    /// <summary>Gets the effective date of the amendment, if resolved from <c>meta/lifecycle</c> or <c>temporalData</c>.</summary>
    public DateOnly? EffectiveDate { get; }

    /// <summary>Gets the inserted or deleted text content.</summary>
    public string? Text { get; }

    /// <summary>Gets the optional source FRBR URI referenced by the amendment.</summary>
    public FrbrUri? SourceUri { get; }
}

/// <summary>A structural legal provision (for example <c>chapter</c>, <c>section</c>, <c>article</c>, <c>paragraph</c>) with mixed content and temporal amendments.</summary>
public sealed class AkomaNtosoProvision
{
    /// <summary>Initializes a new <see cref="AkomaNtosoProvision"/>.</summary>
    public AkomaNtosoProvision(
        string elementName,
        string? eId,
        string? num,
        string? heading,
        IReadOnlyList<AkomaNtosoInlineSpan> mixedContent,
        IReadOnlyList<AkomaNtosoProvision> children,
        IReadOnlyList<AkomaNtosoTemporalAmendment> amendments)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        ArgumentNullException.ThrowIfNull(mixedContent);
        ArgumentNullException.ThrowIfNull(children);
        ArgumentNullException.ThrowIfNull(amendments);
        ElementName = elementName;
        EId = eId;
        Num = num;
        Heading = heading;
        MixedContent = mixedContent;
        Children = children;
        Amendments = amendments;
    }

    /// <summary>Gets the provision element local name.</summary>
    public string ElementName { get; }

    /// <summary>Gets the Akoma Ntoso <c>eId</c> identifier, if present.</summary>
    public string? EId { get; }

    /// <summary>Gets the provision number text (<c>num</c>), if present.</summary>
    public string? Num { get; }

    /// <summary>Gets the provision heading text (<c>heading</c>), if present.</summary>
    public string? Heading { get; }

    /// <summary>Gets the ordered inline mixed-content spans.</summary>
    public IReadOnlyList<AkomaNtosoInlineSpan> MixedContent { get; }

    /// <summary>Gets child provisions.</summary>
    public IReadOnlyList<AkomaNtosoProvision> Children { get; }

    /// <summary>Gets temporal amendments contained inside this provision.</summary>
    public IReadOnlyList<AkomaNtosoTemporalAmendment> Amendments { get; }

    /// <summary>Projects the effective inline text of this provision as of <paramref name="asOfDate"/>.</summary>
    public string RenderAsOf(DateOnly asOfDate, IReadOnlyDictionary<string, DateOnly>? periodDates = null)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < MixedContent.Count; i++)
        {
            AkomaNtosoInlineSpan span = MixedContent[i];
            if (!span.IsElement)
            {
                sb.Append(span.Text);
                continue;
            }

            DateOnly? effDate = ResolvePeriodDate(span.Period, periodDates);
            bool active = effDate is null || effDate.Value <= asOfDate;

            if (string.Equals(span.ElementName, "ins", StringComparison.Ordinal))
            {
                if (active)
                    sb.Append(span.Text);
            }
            else if (string.Equals(span.ElementName, "del", StringComparison.Ordinal))
            {
                if (!active)
                    sb.Append(span.Text);
            }
            else
            {
                sb.Append(span.Text);
            }
        }

        return sb.ToString();
    }

    private static DateOnly? ResolvePeriodDate(string? periodRef, IReadOnlyDictionary<string, DateOnly>? periodDates)
    {
        if (string.IsNullOrEmpty(periodRef))
            return null;

        string key = periodRef[0] == '#' ? periodRef[1..] : periodRef;
        if (periodDates is not null && periodDates.TryGetValue(key, out DateOnly mapped))
            return mapped;

        return XmlScalar.TryParseDateOnly(key.AsSpan(), out DateOnly direct)
            ? direct
            : null;
    }
}

/// <summary>Parsed Akoma Ntoso 1.0 (<c>akomantoso30</c>) document model with zero ambient FRBR URI fetching.</summary>
public sealed class AkomaNtosoDocument
{
    private static readonly FrozenSet<string> s_provisionNames = new[]
    {
        "title", "chapter", "section", "subsection", "article", "paragraph", "subparagraph", "clause", "item", "point",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Gets a value indicating whether parsing completed with zero error diagnostics.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the document type element name inside <c>akomaNtoso</c> (for example <c>act</c> or <c>bill</c>).</summary>
    public string? DocumentType { get; }

    /// <summary>Gets the parsed FRBR Work URI, if present and valid.</summary>
    public FrbrUri? WorkUri { get; }

    /// <summary>Gets the parsed FRBR Expression URI, if present and valid.</summary>
    public FrbrUri? ExpressionUri { get; }

    /// <summary>Gets the parsed FRBR Manifestation URI, if present and valid.</summary>
    public FrbrUri? ManifestationUri { get; }

    /// <summary>Gets resolved temporal interval start dates keyed by <c>temporalInterval/@eId</c> or <c>eventRef/@eId</c>.</summary>
    public IReadOnlyDictionary<string, DateOnly> PeriodDates { get; }

    /// <summary>Gets top-level provisions extracted from <c>body</c> or <c>mainBody</c>.</summary>
    public IReadOnlyList<AkomaNtosoProvision> Provisions { get; }

    /// <summary>Gets all temporal amendments discovered across the document.</summary>
    public IReadOnlyList<AkomaNtosoTemporalAmendment> Amendments { get; }

    /// <summary>Gets parse/validation diagnostics.</summary>
    public IReadOnlyList<AkomaNtosoDiagnostic> Diagnostics { get; }

    private AkomaNtosoDocument(
        string? documentType,
        FrbrUri? workUri,
        FrbrUri? expressionUri,
        FrbrUri? manifestationUri,
        IReadOnlyDictionary<string, DateOnly> periodDates,
        IReadOnlyList<AkomaNtosoProvision> provisions,
        IReadOnlyList<AkomaNtosoTemporalAmendment> amendments,
        IReadOnlyList<AkomaNtosoDiagnostic> diagnostics)
    {
        DocumentType = documentType;
        WorkUri = workUri;
        ExpressionUri = expressionUri;
        ManifestationUri = manifestationUri;
        PeriodDates = periodDates;
        Provisions = provisions;
        Amendments = amendments;
        Diagnostics = diagnostics;
        IsValid = diagnostics.Count == 0;
    }

    /// <summary>Parses a UTF-8 Akoma Ntoso 1.0 document without fetching external FRBR URIs.</summary>
    public static AkomaNtosoDocument Parse(ReadOnlySpan<byte> utf8Xml, AkomaNtosoOptions? options = null)
    {
        AkomaNtosoOptions effective = options ?? new AkomaNtosoOptions();
        effective.Validate();
        var diagnostics = new List<AkomaNtosoDiagnostic>();
        var periodDates = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        var provisions = new List<AkomaNtosoProvision>();
        var amendments = new List<AkomaNtosoTemporalAmendment>();

        if (utf8Xml.Length > effective.MaxInputBytes)
        {
            diagnostics.Add(new AkomaNtosoDiagnostic("AKN-SIZE-LIMIT", "/", string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxInputBytes ({effective.MaxInputBytes}).")));
            return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
        }

        XmlDocument doc;
        try
        {
            doc = XmlDocument.Parse(utf8Xml, new Utf8XmlReaderOptions
            {
                MaxDepth = effective.MaxDepth,
                SkipComments = true,
                SkipProcessingInstructions = true,
            });
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DTD-PROHIBITED", "/", ex.Message));
            return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            diagnostics.Add(new AkomaNtosoDiagnostic("AKN-SYNTAX", "/", ex.Message));
            return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
        }

        using (doc)
        {
            XmlElementView root = doc.RootElement;
            if (!string.Equals(root.LocalName, AkomaNtosoConstants.RootElementName, StringComparison.Ordinal))
            {
                diagnostics.Add(new AkomaNtosoDiagnostic("AKN-ROOT", $"/{root.LocalName}", "Root element must be 'akomaNtoso'."));
                return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
            }

            if (effective.RequireNamespace && !string.Equals(root.NamespaceUri, AkomaNtosoConstants.NamespaceUri, StringComparison.Ordinal))
            {
                diagnostics.Add(new AkomaNtosoDiagnostic("AKN-NAMESPACE", "/akomaNtoso", $"Expected namespace '{AkomaNtosoConstants.NamespaceUri}'."));
                return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
            }

            string? ns = root.NamespaceUri;
            XmlElementView? docElement = null;
            foreach (XmlElementView child in root.EnumerateElements())
            {
                docElement = child;
                break;
            }

            if (docElement is not { } mainDoc)
            {
                diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DOC", "/akomaNtoso", "akomaNtoso must contain a document element (e.g., act, bill, judgment)."));
                return new AkomaNtosoDocument(null, null, null, null, periodDates, provisions, amendments, diagnostics);
            }

            FrbrUri? workUri = null;
            FrbrUri? exprUri = null;
            FrbrUri? manifUri = null;

            if (mainDoc.TryGetElement("meta", out XmlElementView meta, ns))
            {
                if (meta.TryGetElement("identification", out XmlElementView ident, ns))
                {
                    workUri = ParseFrbrBlock(ident, "FRBRWork", ns, effective, diagnostics);
                    exprUri = ParseFrbrBlock(ident, "FRBRExpression", ns, effective, diagnostics);
                    manifUri = ParseFrbrBlock(ident, "FRBRManifestation", ns, effective, diagnostics);
                }

                if (meta.TryGetElement("lifecycle", out XmlElementView lifecycle, ns))
                {
                    foreach (XmlElementView ev in lifecycle.EnumerateElements("eventRef", ns))
                    {
                        string? eid = ev.GetAttribute("eId");
                        string? dateText = ev.GetAttribute("date");
                        if (dateText is null || !XmlScalar.TryParseDateOnly(dateText.AsSpan(), out DateOnly d))
                        {
                            diagnostics.Add(new AkomaNtosoDiagnostic(
                                "AKN-INVALID-DATE",
                                $"/meta/lifecycle/eventRef[@eId='{eid ?? string.Empty}']",
                                dateText is null
                                    ? "eventRef is missing required 'date' attribute."
                                    : $"Invalid eventRef date '{dateText}'."));
                            continue;
                        }

                        if (!string.IsNullOrEmpty(eid) && !periodDates.TryAdd(eid, d))
                            diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DUP-EVENT", $"/meta/lifecycle/eventRef[@eId='{eid}']", $"Duplicate eventRef eId '{eid}'."));
                    }
                }

                if (meta.TryGetElement("temporalData", out XmlElementView tempData, ns))
                {
                    foreach (XmlElementView tg in tempData.EnumerateElements("temporalGroup", ns))
                    {
                        string? tgId = tg.GetAttribute("eId");
                        foreach (XmlElementView ti in tg.EnumerateElements("timeInterval", ns))
                        {
                            string? startRef = ti.GetAttribute("start");
                            if (!string.IsNullOrEmpty(tgId) && !string.IsNullOrEmpty(startRef))
                            {
                                string refKey = startRef[0] == '#' ? startRef[1..] : startRef;
                                if (periodDates.TryGetValue(refKey, out DateOnly resolved) && !periodDates.TryAdd(tgId, resolved))
                                    diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DUP-TEMPORAL", $"/meta/temporalData/temporalGroup[@eId='{tgId}']", $"Duplicate temporalGroup eId '{tgId}'."));
                            }
                        }
                    }
                }
            }

            if (mainDoc.TryGetElement("body", out XmlElementView body, ns) ||
                mainDoc.TryGetElement("mainBody", out body, ns))
            {
                int provCount = 0;
                foreach (XmlElementView child in body.EnumerateElements())
                {
                    if (s_provisionNames.Contains(child.LocalName))
                    {
                        provisions.Add(ParseProvision(child, ns, effective, periodDates, amendments, diagnostics, ref provCount));
                    }
                }
            }

            return new AkomaNtosoDocument(mainDoc.LocalName, workUri, exprUri, manifUri, periodDates, provisions, amendments, diagnostics);
        }
    }

    /// <summary>Parses an Akoma Ntoso 1.0 XML string without fetching external FRBR URIs.</summary>
    public static AkomaNtosoDocument Parse(string xml, AkomaNtosoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        AkomaNtosoOptions effective = options ?? new AkomaNtosoOptions();
        effective.Validate();
        if (xml.Length > effective.MaxInputBytes)
        {
            return new AkomaNtosoDocument(
                null, null, null, null,
                new Dictionary<string, DateOnly>(StringComparer.Ordinal),
                [], [],
                [new AkomaNtosoDiagnostic("AKN-SIZE-LIMIT", "/", string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxInputBytes ({effective.MaxInputBytes})."))]);
        }

        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            return new AkomaNtosoDocument(
                null, null, null, null,
                new Dictionary<string, DateOnly>(StringComparer.Ordinal),
                [], [],
                [new AkomaNtosoDiagnostic("AKN-SYNTAX", "/", ex.Message)]);
        }

        return Parse(utf8, effective);
    }

    /// <summary>Evaluates effective provision text for every identified provision as of <paramref name="asOfDate"/>.</summary>
    public IReadOnlyDictionary<string, string> EvaluateAsOf(DateOnly asOfDate)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < Provisions.Count; i++)
            CollectAsOf(Provisions[i], asOfDate, PeriodDates, result);
        return result;
    }

    private static void CollectAsOf(
        AkomaNtosoProvision provision,
        DateOnly asOfDate,
        IReadOnlyDictionary<string, DateOnly> periodDates,
        Dictionary<string, string> output)
    {
        if (!string.IsNullOrEmpty(provision.EId) && provision.MixedContent.Count > 0)
            output[provision.EId] = provision.RenderAsOf(asOfDate, periodDates);

        for (int i = 0; i < provision.Children.Count; i++)
            CollectAsOf(provision.Children[i], asOfDate, periodDates, output);
    }

    private static FrbrUri? ParseFrbrBlock(
        XmlElementView ident,
        string blockName,
        string ns,
        AkomaNtosoOptions options,
        List<AkomaNtosoDiagnostic> diagnostics)
    {
        int count = 0;
        FrbrUri? parsed = null;
        foreach (XmlElementView block in ident.EnumerateElements(blockName, ns))
        {
            count++;
            if (count > 1)
            {
                diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DUP-FRBR", $"/meta/identification/{blockName}", $"Duplicate '{blockName}' element is not allowed."));
                continue;
            }

            int uriCount = 0;
            foreach (XmlElementView uriEl in block.EnumerateElements("FRBRuri", ns))
            {
                uriCount++;
                if (uriCount > 1)
                {
                    diagnostics.Add(new AkomaNtosoDiagnostic("AKN-DUP-FRBR-URI", $"/meta/identification/{blockName}/FRBRuri", $"Duplicate FRBRuri in '{blockName}' is not allowed."));
                    continue;
                }

                string? value = uriEl.GetAttribute("value");
                if (options.ValidateFrbrUris)
                {
                    if (!FrbrUri.TryParse(value, out parsed))
                    {
                        diagnostics.Add(new AkomaNtosoDiagnostic("AKN-FRBR-INVALID", $"/meta/identification/{blockName}/FRBRuri", $"Invalid FRBR URI '{value}'."));
                    }
                }
                else
                {
                    if (FrbrUri.TryParse(value, out FrbrUri? maybeUri))
                        parsed = maybeUri;
                }
            }
        }

        return parsed;
    }

    private static AkomaNtosoProvision ParseProvision(
        XmlElementView element,
        string ns,
        AkomaNtosoOptions options,
        IReadOnlyDictionary<string, DateOnly> periodDates,
        List<AkomaNtosoTemporalAmendment> docAmendments,
        List<AkomaNtosoDiagnostic> diagnostics,
        ref int provisionCount)
    {
        provisionCount++;
        if (provisionCount > options.MaxProvisions)
        {
            diagnostics.Add(new AkomaNtosoDiagnostic("AKN-PROVISION-LIMIT", $"/{element.LocalName}", string.Create(CultureInfo.InvariantCulture, $"Provision count exceeds MaxProvisions ({options.MaxProvisions}).")));
            return new AkomaNtosoProvision(element.LocalName, element.GetAttribute("eId"), null, null, [], [], []);
        }

        string? eId = element.GetAttribute("eId");
        string? num = element.TryGetElement("num", out XmlElementView numEl, ns) ? numEl.GetInnerText().Trim() : null;
        string? heading = element.TryGetElement("heading", out XmlElementView hdEl, ns) ? hdEl.GetInnerText().Trim() : null;

        var mixed = new List<AkomaNtosoInlineSpan>();
        var children = new List<AkomaNtosoProvision>();
        var localAmendments = new List<AkomaNtosoTemporalAmendment>();

        foreach (XmlElementView child in element.EnumerateElements())
        {
            if (s_provisionNames.Contains(child.LocalName))
            {
                children.Add(ParseProvision(child, ns, options, periodDates, docAmendments, diagnostics, ref provisionCount));
            }
            else if (string.Equals(child.LocalName, "content", StringComparison.Ordinal))
            {
                foreach (XmlElementView p in child.EnumerateElements("p", ns))
                {
                    ExtractMixedContent(p, eId, periodDates, options, mixed, localAmendments, docAmendments, diagnostics);
                }
            }
        }

        return new AkomaNtosoProvision(element.LocalName, eId, num, heading, mixed, children, localAmendments);
    }

    private static void ExtractMixedContent(
        XmlElementView p,
        string? parentEid,
        IReadOnlyDictionary<string, DateOnly> periodDates,
        AkomaNtosoOptions options,
        List<AkomaNtosoInlineSpan> mixed,
        List<AkomaNtosoTemporalAmendment> localAmendments,
        List<AkomaNtosoTemporalAmendment> docAmendments,
        List<AkomaNtosoDiagnostic> diagnostics)
    {
        foreach (XmlNodeView node in p.EnumerateNodes())
        {
            if (node.Kind is XmlDomNodeKind.Text or XmlDomNodeKind.CData or XmlDomNodeKind.Whitespace)
            {
                mixed.Add(new AkomaNtosoInlineSpan(node.Value));
            }
            else if (node.Kind == XmlDomNodeKind.Element)
            {
                XmlElementView inline = node.AsElement();
                string? inlineEid = inline.GetAttribute("eId");
                string? period = inline.GetAttribute("period");
                string? href = inline.GetAttribute("href");
                string text = inline.GetInnerText();

                mixed.Add(new AkomaNtosoInlineSpan(text, isElement: true, inline.LocalName, inlineEid, period, href));

                if (inline.LocalName is "ins" or "del")
                {
                    if (docAmendments.Count >= options.MaxAmendments)
                    {
                        diagnostics.Add(new AkomaNtosoDiagnostic("AKN-AMENDMENT-LIMIT", $"/{inline.LocalName}", string.Create(CultureInfo.InvariantCulture, $"Amendment count exceeds MaxAmendments ({options.MaxAmendments}).")));
                        continue;
                    }

                    DateOnly? effDate = null;
                    if (!string.IsNullOrEmpty(period))
                    {
                        string key = period[0] == '#' ? period[1..] : period;
                        if (periodDates.TryGetValue(key, out DateOnly d))
                        {
                            effDate = d;
                        }
                        else if (IsIsoDateShape(key.AsSpan()))
                        {
                            if (XmlScalar.TryParseDateOnly(key.AsSpan(), out DateOnly directDate))
                                effDate = directDate;
                            else
                                diagnostics.Add(new AkomaNtosoDiagnostic("AKN-INVALID-DATE", $"/{inline.LocalName}[@eId='{inlineEid ?? string.Empty}']", $"Invalid period date '{period}'."));
                        }
                    }

                    FrbrUri? srcUri = null;
                    if (!string.IsNullOrEmpty(href) && FrbrUri.TryParse(href, out FrbrUri? parsedHref))
                        srcUri = parsedHref;

                    TemporalAmendmentKind kind = string.Equals(inline.LocalName, "ins", StringComparison.Ordinal)
                        ? TemporalAmendmentKind.Insertion
                        : TemporalAmendmentKind.Deletion;

                    var amendment = new AkomaNtosoTemporalAmendment(
                        inlineEid ?? string.Create(CultureInfo.InvariantCulture, $"{parentEid ?? "p"}_chg_{docAmendments.Count + 1}"),
                        kind,
                        parentEid,
                        effDate,
                        text,
                        srcUri);

                    localAmendments.Add(amendment);
                    docAmendments.Add(amendment);
                }
            }
        }
    }

    private static bool IsIsoDateShape(ReadOnlySpan<char> value) =>
        value.Length == 10 &&
        char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1]) &&
        char.IsAsciiDigit(value[2]) && char.IsAsciiDigit(value[3]) &&
        value[4] == '-' &&
        char.IsAsciiDigit(value[5]) && char.IsAsciiDigit(value[6]) &&
        value[7] == '-' &&
        char.IsAsciiDigit(value[8]) && char.IsAsciiDigit(value[9]);
}
