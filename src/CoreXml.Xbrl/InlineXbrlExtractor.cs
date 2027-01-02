using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;

namespace CoreXml.Xbrl;

/// <summary>
/// Extracts Inline XBRL 1.0/1.1 (<c>ix:nonFraction</c>, <c>ix:nonNumeric</c>, <c>ix:continuation</c>,
/// <c>ix:header</c>, <c>ix:resources</c>, <c>ix:footnote</c>) into an exact-decimal <see cref="XbrlInstance"/>.
/// Enforces cycle- and depth-guarded <c>continuedAt</c> chains, <c>escape="true"</c> handling, exact decimal
/// <c>sign</c>/<c>scale</c>, <c>ixt</c> format transforms, and mandatory <c>xml:lang</c> on <c>ix:nonNumeric</c>.
/// </summary>
public static class InlineXbrlExtractor
{
    /// <summary>Extracts an <see cref="XbrlInstance"/> from a UTF-8 encoded XHTML/iXBRL document.</summary>
    public static XbrlInstance Extract(ReadOnlySpan<byte> utf8Xhtml, XbrlLimits? limits = null, bool requireLanguageOnNonNumeric = true)
    {
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        using XmlDocument doc = XbrlGuards.ParseDocumentStrict(utf8Xhtml, effectiveLimits, "ixbrl-document");
        return Extract(doc, effectiveLimits, requireLanguageOnNonNumeric);
    }

    /// <summary>Extracts an <see cref="XbrlInstance"/> from a UTF-16 XHTML/iXBRL string.</summary>
    public static XbrlInstance Extract(string xhtml, XbrlLimits? limits = null, bool requireLanguageOnNonNumeric = true)
    {
        ArgumentNullException.ThrowIfNull(xhtml);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (xhtml.Length > effectiveLimits.MaxDocumentBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_DOC_TOO_LARGE", "Inline XBRL document exceeds MaxDocumentBytes.");

        byte[] utf8 = [];
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xhtml);
        }
        catch (EncoderFallbackException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.InvalidXml, "CXML_XBRL_INVALID_XML", "Invalid UTF-16 sequence in Inline XBRL document.");
        }

        return Extract(utf8, effectiveLimits, requireLanguageOnNonNumeric);
    }

    /// <summary>Extracts an <see cref="XbrlInstance"/> from a parsed <see cref="XmlDocument"/>.</summary>
    public static XbrlInstance Extract(XmlDocument document, XbrlLimits? limits = null, bool requireLanguageOnNonNumeric = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();

        var schemaRefs = new List<string>();
        var linkbaseRefs = new List<string>();
        var contexts = new Dictionary<string, XbrlContext>(StringComparer.Ordinal);
        var units = new Dictionary<string, XbrlUnit>(StringComparer.Ordinal);
        var footnotes = new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal);
        var continuations = new Dictionary<string, XmlElementView>(StringComparer.Ordinal);
        var relationships = new List<(string FromId, string ToId)>();
        var seenRelationships = new HashSet<(string FromId, string ToId)>();
        long relationshipEvaluations = 0;
        var globalNamespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        var facts = new List<XbrlFact>();
        var seenFactIds = new HashSet<string>(StringComparer.Ordinal);

        // First pass: index ix:continuation, ix:footnote, ix:relationship, ix:references, ix:resources, and namespace declarations.
        foreach (XmlElementView elem in document.RootElement.EnumerateDescendants(includeSelf: true))
        {
            foreach (XmlNamespaceView nsView in elem.EnumerateNamespaces())
            {
                if (nsView.Prefix.Length > 0 && nsView.NamespaceUri.Length > 0)
                    globalNamespaces.TryAdd(nsView.Prefix, nsView.NamespaceUri);
            }

            if (IsIxNamespace(elem.NamespaceUri))
            {
                switch (elem.LocalName)
                {
                    case "continuation":
                        string? cId = elem.GetAttribute("id");
                        if (string.IsNullOrWhiteSpace(cId))
                            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_CONT_NO_ID", "ix:continuation requires non-empty id attribute.");
                        if (!continuations.TryAdd(cId, elem))
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_IXBRL_DUP_CONT_ID", "Duplicate ix:continuation id.");
                        break;
                    case "footnote":
                        string? fnId = elem.GetAttribute("id");
                        if (string.IsNullOrWhiteSpace(fnId))
                            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_FN_NO_ID", "ix:footnote requires non-empty id attribute.");
                        string? fnLang = ResolveInheritedXmlLang(elem);
                        string fnText = ExtractTextWithoutExcluded(elem, escapeMarkup: false, effectiveLimits);
                        if (!footnotes.TryAdd(fnId, new XbrlFootnote(fnId, fnLang, elem.GetAttribute("footnoteRole"), fnText)))
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_IXBRL_DUP_FN_ID", "Duplicate ix:footnote id.");
                        break;
                    case "relationship":
                        string? fromRefs = elem.GetAttribute("fromRefs");
                        string? toRefs = elem.GetAttribute("toRefs");
                        if (!string.IsNullOrWhiteSpace(fromRefs) && !string.IsNullOrWhiteSpace(toRefs))
                        {
                            string[] fArr = fromRefs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                            string[] tArr = toRefs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                            IReadOnlyList<string> uniqueFrom = DeduplicateTokensPreserveOrder(fArr);
                            IReadOnlyList<string> uniqueTo = DeduplicateTokensPreserveOrder(tArr);

                            long pairCount = (long)uniqueFrom.Count * uniqueTo.Count;
                            if (pairCount > effectiveLimits.MaxRelationshipPairs - relationshipEvaluations)
                            {
                                throw new XbrlException(
                                    XbrlFailureKind.LimitExceeded,
                                    "CXML_IXBRL_MAX_RELATIONSHIP_PAIRS",
                                    string.Create(CultureInfo.InvariantCulture, $"Inline XBRL document exceeded MaxRelationshipPairs ({effectiveLimits.MaxRelationshipPairs})."));
                            }

                            relationshipEvaluations += pairCount;
                            for (int fi = 0; fi < uniqueFrom.Count; fi++)
                            {
                                string f = uniqueFrom[fi];
                                for (int ti = 0; ti < uniqueTo.Count; ti++)
                                {
                                    string t = uniqueTo[ti];
                                    if (seenRelationships.Add((f, t)))
                                        relationships.Add((f, t));
                                }
                            }
                        }
                        break;
                }
            }
            else if (string.Equals(elem.NamespaceUri, XbrlNamespaces.Link, StringComparison.Ordinal))
            {
                if (string.Equals(elem.LocalName, "schemaRef", StringComparison.Ordinal))
                {
                    string? href = elem.GetAttribute("href", XbrlNamespaces.XLink);
                    if (!string.IsNullOrWhiteSpace(href)) schemaRefs.Add(href);
                }
                else if (string.Equals(elem.LocalName, "linkbaseRef", StringComparison.Ordinal))
                {
                    string? href = elem.GetAttribute("href", XbrlNamespaces.XLink);
                    if (!string.IsNullOrWhiteSpace(href)) linkbaseRefs.Add(href);
                }
            }
            else if (string.Equals(elem.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
            {
                if (string.Equals(elem.LocalName, "context", StringComparison.Ordinal))
                {
                    if (contexts.Count >= effectiveLimits.MaxContexts)
                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_CONTEXTS", "Exceeded MaxContexts in iXBRL document.");
                    XbrlContext ctx = ParseContextFromDom(elem);
                    if (!contexts.TryAdd(ctx.Id, ctx))
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_CONTEXT", "Duplicate xbrli:context id.");
                }
                else if (string.Equals(elem.LocalName, "unit", StringComparison.Ordinal))
                {
                    if (units.Count >= effectiveLimits.MaxUnits)
                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_UNITS", "Exceeded MaxUnits in iXBRL document.");
                    XbrlUnit unit = ParseUnitFromDom(elem);
                    if (!units.TryAdd(unit.Id, unit))
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_UNIT", "Duplicate xbrli:unit id.");
                }
            }
        }

        // Second pass: extract ix:nonFraction and ix:nonNumeric facts.
        foreach (XmlElementView elem in document.RootElement.EnumerateDescendants(includeSelf: true))
        {
            if (!IsIxNamespace(elem.NamespaceUri))
                continue;

            bool isNonFraction = string.Equals(elem.LocalName, "nonFraction", StringComparison.Ordinal);
            bool isNonNumeric = string.Equals(elem.LocalName, "nonNumeric", StringComparison.Ordinal);
            if (!isNonFraction && !isNonNumeric)
                continue;

            if (facts.Count >= effectiveLimits.MaxFacts)
                throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_FACTS", "Exceeded MaxFacts in iXBRL document.");

            string? id = elem.GetAttribute("id");
            if (id is not null && !seenFactIds.Add(id))
                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_IXBRL_DUP_FACT_ID", "Duplicate iXBRL fact id.");

            string? qnameStr = elem.GetAttribute("name");
            if (string.IsNullOrWhiteSpace(qnameStr))
                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_NO_NAME", "Inline XBRL fact requires name attribute.");
            XmlExpandedName factName = ResolveQNameOnElement(qnameStr, elem);

            string? contextRef = elem.GetAttribute("contextRef");
            if (string.IsNullOrWhiteSpace(contextRef) || !contexts.ContainsKey(contextRef))
                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_BAD_CONTEXT", "Inline XBRL fact references a missing context.");

            string? nilAttr = elem.GetAttribute("nil", XbrlNamespaces.Xsi);
            bool isNil = string.Equals(nilAttr, "true", StringComparison.Ordinal) || string.Equals(nilAttr, "1", StringComparison.Ordinal);
            bool isEscaped = isNonNumeric && IsTrueAttr(elem.GetAttribute("escape"));
            string? formatAttr = elem.GetAttribute("format");
            XmlExpandedName? formatName = !string.IsNullOrWhiteSpace(formatAttr) ? ResolveQNameOnElement(formatAttr, elem) : null;

            string? lang = ResolveInheritedXmlLang(elem);
            if (isNonNumeric && requireLanguageOnNonNumeric && string.IsNullOrWhiteSpace(lang))
            {
                throw new XbrlException(
                    XbrlFailureKind.MissingLanguage,
                    "CXML_IXBRL_MISSING_LANG",
                    "ix:nonNumeric requires an in-scope xml:lang attribute.");
            }

            string rawText = isNil
                ? string.Empty
                : CollectContentWithContinuations(elem, continuations, isEscaped, effectiveLimits);

            if (isNonFraction)
            {
                string? unitRef = elem.GetAttribute("unitRef");
                if (string.IsNullOrWhiteSpace(unitRef) || !units.ContainsKey(unitRef))
                    throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_BAD_UNIT", "ix:nonFraction references a missing unit.");

                string? decimals = elem.GetAttribute("decimals");
                string? precision = elem.GetAttribute("precision");
                if (decimals is not null && precision is not null)
                    throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_IXBRL_DEC_AND_PREC", "ix:nonFraction cannot have both decimals and precision.");
                if (decimals is not null && !string.Equals(decimals, "INF", StringComparison.Ordinal) &&
                    !int.TryParse(decimals, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                {
                    throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_DECIMALS", "Invalid ix:nonFraction decimals attribute.");
                }

                string? signAttr = elem.GetAttribute("sign");
                string? scaleAttr = elem.GetAttribute("scale");
                decimal? decVal = null;

                if (!isNil)
                {
                    string transformed = formatName is { } fmt ? ApplyNumericFormat(rawText, fmt) : rawText.Trim();
                    if (!XbrlGuards.IsValidLexicalDecimal(transformed))
                        throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_NUM", "Invalid numeric value on ix:nonFraction.");

                    if (string.Equals(signAttr, "-", StringComparison.Ordinal))
                    {
                        if (transformed.Length > 0 && transformed[0] == '-')
                            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_DOUBLE_NEG", "ix:nonFraction cannot specify sign=\"-\" with an already-negative value.");
                    }
                    else if (signAttr is not null)
                    {
                        throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_SIGN", "Invalid ix:nonFraction sign attribute.");
                    }

                    if (scaleAttr is not null)
                    {
                        if (!int.TryParse(scaleAttr, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int scale))
                            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_SCALE", "Invalid ix:nonFraction scale attribute.");
                        transformed = XbrlGuards.ScaleExactDecimal(transformed, scale);
                    }

                    if (string.Equals(signAttr, "-", StringComparison.Ordinal) && !string.Equals(transformed, "0", StringComparison.Ordinal))
                        transformed = "-" + transformed;

                    if (XmlScalar.TryParseExactDecimal(transformed.AsSpan().Trim(), allowExponent: true, out decimal parsed))
                        decVal = parsed;
                    rawText = transformed;
                }

                facts.Add(new XbrlFact(id, factName, XbrlFactKind.Numeric, contextRef, unitRef, decimals, precision, rawText, decVal, isNil, lang, false, []));
            }
            else
            {
                if (!isNil && formatName is { } fmt)
                    rawText = ApplyNonNumericFormat(rawText, fmt);
                facts.Add(new XbrlFact(id, factName, XbrlFactKind.NonNumeric, contextRef, null, null, null, rawText, null, isNil, lang, isEscaped, []));
            }
        }

        // Attach footnote relationships.
        if (relationships.Count > 0)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach ((string fromId, string toId) in relationships)
            {
                if (!footnotes.ContainsKey(toId)) continue;
                if (!map.TryGetValue(fromId, out List<string>? list))
                {
                    list = [];
                    map[fromId] = list;
                }
                list.Add(toId);
            }

            for (int i = 0; i < facts.Count; i++)
            {
                XbrlFact f = facts[i];
                if (f.Id is not null && map.TryGetValue(f.Id, out List<string>? fnIds))
                    facts[i] = f with { FootnoteRefs = fnIds };
            }
        }

        return new XbrlInstance(schemaRefs, linkbaseRefs, contexts, units, facts, footnotes, globalNamespaces);
    }

    private static IReadOnlyList<string> DeduplicateTokensPreserveOrder(string[] tokens)
    {
        if (tokens.Length <= 1)
            return tokens;

        var seen = new HashSet<string>(tokens.Length, StringComparer.Ordinal);
        var unique = new List<string>(tokens.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (seen.Add(token))
                unique.Add(token);
        }

        return unique;
    }

    private static bool IsIxNamespace(string ns) =>
        string.Equals(ns, XbrlNamespaces.Ix11, StringComparison.Ordinal) ||
        string.Equals(ns, XbrlNamespaces.Ix10, StringComparison.Ordinal);

    private static bool IsTrueAttr(string? value) =>
        string.Equals(value, "true", StringComparison.Ordinal) || string.Equals(value, "1", StringComparison.Ordinal);

    private static string? ResolveInheritedXmlLang(XmlElementView element)
    {
        XmlElementView? current = element;
        while (current is { } el)
        {
            string? lang = el.GetAttribute("lang", XbrlNamespaces.Xml);
            if (!string.IsNullOrEmpty(lang))
                return lang;
            current = el.Parent;
        }
        return null;
    }

    private static string CollectContentWithContinuations(
        XmlElementView start,
        Dictionary<string, XmlElementView> continuations,
        bool escapeMarkup,
        XbrlLimits limits)
    {
        int maxDepth = limits.MaxContinuationDepth;
        var sb = new StringBuilder();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? selfId = start.GetAttribute("id");
        if (!string.IsNullOrEmpty(selfId))
            visited.Add(selfId);

        XmlElementView current = start;
        int depth = 0;
        while (true)
        {
            sb.Append(ExtractTextWithoutExcluded(current, escapeMarkup, limits));

            string? nextId = current.GetAttribute("continuedAt");
            if (string.IsNullOrEmpty(nextId))
                break;

            if (!visited.Add(nextId))
            {
                throw new XbrlException(
                    XbrlFailureKind.ContinuationCycle,
                    "CXML_IXBRL_CONT_CYCLE",
                    "Cycle detected in iXBRL continuedAt chain.");
            }

            depth++;
            if (depth > maxDepth)
            {
                throw new XbrlException(
                    XbrlFailureKind.ContinuationDepthExceeded,
                    "CXML_IXBRL_CONT_DEPTH",
                    string.Create(CultureInfo.InvariantCulture, $"iXBRL continuedAt chain exceeded MaxContinuationDepth ({maxDepth})."));
            }

            if (!continuations.TryGetValue(nextId, out XmlElementView nextElem))
            {
                throw new XbrlException(
                    XbrlFailureKind.InvalidInstance,
                    "CXML_IXBRL_CONT_MISSING",
                    "iXBRL continuedAt references an unknown continuation id.");
            }

            current = nextElem;
        }

        return sb.ToString();
    }

    private static string ExtractTextWithoutExcluded(XmlElementView element, bool escapeMarkup, XbrlLimits limits)
    {
        if (escapeMarkup)
        {
            // Collect serialized inner markup fragment (omitting any ix:exclude subtrees).
            using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true, maxBytes: limits.MaxDocumentBytes);
            var writerOptions = new XmlWriterOptions
            {
                FragmentMode = true,
                NamespaceMode = true,
                LexicalMode = true,
                MaxDepth = limits.MaxDepth,
                MaxDocumentBytes = limits.MaxDocumentBytes,
            };

            using var writer = new Utf8XmlWriter(buffer, writerOptions);
            var activeNamespaces = new Dictionary<string, string>(StringComparer.Ordinal);

            try
            {
                foreach (XmlNamespaceView nsView in element.EnumerateNamespaces())
                {
                    if (string.Equals(nsView.Prefix, "xml", StringComparison.Ordinal))
                        continue;
                    activeNamespaces[nsView.Prefix] = nsView.NamespaceUri;
                    writer.AddInheritedNamespace(nsView.Prefix, nsView.NamespaceUri);
                }

                AppendInnerMarkupExcluding(element, writer, activeNamespaces);
                writer.Complete();
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
            {
                XbrlGuards.ThrowScrubbed(
                    XbrlFailureKind.LimitExceeded,
                    "CXML_XBRL_DOC_TOO_LARGE",
                    string.Create(CultureInfo.InvariantCulture, $"Escaped iXBRL content exceeds MaxDocumentBytes ({limits.MaxDocumentBytes})."));
            }
            catch (Exception ex) when (ex is XmlProcessingException or ArgumentException or InvalidOperationException)
            {
                XbrlGuards.ThrowScrubbed(
                    XbrlFailureKind.InvalidXml,
                    "CXML_XBRL_INVALID_XML",
                    "Failed to serialize escaped Inline XBRL content.");
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        var sb = new StringBuilder();
        AppendTextExcluding(element, sb);
        return sb.ToString();
    }

    private static void AppendTextExcluding(XmlElementView element, StringBuilder sb)
    {
        foreach (XmlNodeView node in element.EnumerateNodes())
        {
            if (node.Kind is XmlDomNodeKind.Text or XmlDomNodeKind.CData or XmlDomNodeKind.Whitespace)
            {
                sb.Append(node.Value);
            }
            else if (node.Kind == XmlDomNodeKind.Element)
            {
                XmlElementView child = node.AsElement();
                if (IsIxNamespace(child.NamespaceUri) && string.Equals(child.LocalName, "exclude", StringComparison.Ordinal))
                    continue;
                AppendTextExcluding(child, sb);
            }
        }
    }

    private static void AppendInnerMarkupExcluding(XmlElementView element, Utf8XmlWriter writer, Dictionary<string, string> activeNamespaces)
    {
        foreach (XmlNodeView node in element.EnumerateNodes())
        {
            if (node.Kind is XmlDomNodeKind.Text or XmlDomNodeKind.Whitespace or XmlDomNodeKind.CData)
            {
                writer.Text(node.Value);
            }
            else if (node.Kind == XmlDomNodeKind.Element)
            {
                XmlElementView child = node.AsElement();
                if (IsIxNamespace(child.NamespaceUri) && string.Equals(child.LocalName, "exclude", StringComparison.Ordinal))
                    continue;

                // Recurse into non-exclude child elements so nested <ix:exclude> subtrees are stripped under escape="true".
                string elemName = child.Prefix.Length > 0 ? string.Concat(child.Prefix, ":", child.LocalName) : child.LocalName;
                writer.StartElement(elemName);

                List<(string Prefix, string? PreviousUri)>? pushed = null;
                bool sawDefault = false;
                foreach (XmlNamespaceView nsView in child.EnumerateNamespaces())
                {
                    if (string.Equals(nsView.Prefix, "xml", StringComparison.Ordinal))
                        continue;
                    if (nsView.Prefix.Length == 0)
                        sawDefault = true;

                    if (!activeNamespaces.TryGetValue(nsView.Prefix, out string? existingUri)
                        || !string.Equals(existingUri, nsView.NamespaceUri, StringComparison.Ordinal))
                    {
                        string declName = nsView.Prefix.Length == 0 ? "xmlns" : string.Concat("xmlns:", nsView.Prefix);
                        writer.Attribute(declName, nsView.NamespaceUri);
                        (pushed ??= []).Add((nsView.Prefix, existingUri));
                        activeNamespaces[nsView.Prefix] = nsView.NamespaceUri;
                    }
                }

                if (!sawDefault && activeNamespaces.TryGetValue(string.Empty, out string? prevDefault) && prevDefault.Length > 0)
                {
                    writer.Attribute("xmlns", string.Empty);
                    (pushed ??= []).Add((string.Empty, prevDefault));
                    activeNamespaces[string.Empty] = string.Empty;
                }

                foreach (XmlAttributeView attr in child.EnumerateAttributes())
                {
                    string attrName = attr.Prefix.Length > 0 ? string.Concat(attr.Prefix, ":", attr.LocalName) : attr.LocalName;
                    writer.Attribute(attrName, attr.Value);
                }

                int openTagLen = child.StartTagEndOffset - child.RawUtf8StartOffset;
                ReadOnlySpan<byte> rawSpan = child.RawUtf8Span;
                bool isSelfClosing = openTagLen >= 2 && openTagLen <= rawSpan.Length && rawSpan[openTagLen - 2] == (byte)'/';
                if (isSelfClosing)
                {
                    writer.EndElement();
                }
                else
                {
                    AppendInnerMarkupExcluding(child, writer, activeNamespaces);
                    writer.FullEndElement();
                }

                if (pushed is not null)
                {
                    for (int i = pushed.Count - 1; i >= 0; i--)
                    {
                        (string prefix, string? previousUri) = pushed[i];
                        if (previousUri is null)
                            activeNamespaces.Remove(prefix);
                        else
                            activeNamespaces[prefix] = previousUri;
                    }
                }
            }
        }
    }

    private static bool IsKnownIxtNamespace(string ns) =>
        string.Equals(ns, XbrlNamespaces.Ixt3, StringComparison.Ordinal) ||
        string.Equals(ns, XbrlNamespaces.Ixt4, StringComparison.Ordinal) ||
        string.Equals(ns, XbrlNamespaces.Ixt5, StringComparison.Ordinal);

    private static string ApplyNumericFormat(string raw, XmlExpandedName format)
    {
        if (!IsKnownIxtNamespace(format.Namespace))
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_UNKNOWN_FORMAT_NS", "Unsupported ixt format namespace.");

        return format.Name switch
        {
            "numdotdecimal" or "num-dot-decimal" => TransformNumeric(raw, ',', ' ', '\u00A0'),
            "numcommadecimal" or "num-comma-decimal" => TransformNumeric(raw, '.', ' ', '\u00A0', ',', '.'),
            "numdash" or "fixedzero" or "fixed-zero" => "0",
            "numdotcomma" => TransformNumeric(raw, '.', replaceFrom: ',', replaceTo: '.'),
            "numcommadot" => TransformNumeric(raw, ','),
            "numspacedot" => TransformNumeric(raw, ' ', '\u00A0'),
            "numspacecomma" => TransformNumeric(raw, ' ', '\u00A0', replaceFrom: ',', replaceTo: '.'),
            _ => throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_UNKNOWN_FORMAT", "Unsupported numeric ixt format."),
        };
    }

    private static string TransformNumeric(string raw, char strip1, char strip2 = '\0', char strip3 = '\0', char replaceFrom = '\0', char replaceTo = '\0')
    {
        ReadOnlySpan<char> trimmed = raw.AsSpan().Trim();
        bool needsChange = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == strip1 ||
                (strip2 != '\0' && c == strip2) ||
                (strip3 != '\0' && c == strip3) ||
                (replaceFrom != '\0' && c == replaceFrom))
            {
                needsChange = true;
                break;
            }
        }

        if (!needsChange)
            return trimmed.Length == raw.Length ? raw : new string(trimmed);

        char[]? rented = trimmed.Length > 128 ? ArrayPool<char>.Shared.Rent(trimmed.Length) : null;
        try
        {
            StackBuffer128<char> destStorage = default;
            Span<char> dest = rented is not null ? rented.AsSpan(0, trimmed.Length) : destStorage.AsSpan();
            int written = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == strip1 ||
                    (strip2 != '\0' && c == strip2) ||
                    (strip3 != '\0' && c == strip3))
                {
                    continue;
                }
                dest[written++] = (replaceFrom != '\0' && c == replaceFrom) ? replaceTo : c;
            }
            return new string(dest[..written]);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static string ApplyNonNumericFormat(string raw, XmlExpandedName format)
    {
        if (!IsKnownIxtNamespace(format.Namespace))
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_UNKNOWN_FORMAT_NS", "Unsupported ixt format namespace.");

        string text = raw.Trim();
        switch (format.Name)
        {
            case "booleantrue" or "fixedtrue" or "fixed-true":
                return "true";
            case "booleanfalse" or "fixedfalse" or "fixed-false":
                return "false";
            case "nocontent":
                return string.Empty;
            case "datedaymonthyear" or "date-day-month-year":
                if (DateOnly.TryParseExact(text, ["dd/MM/yyyy", "dd.MM.yyyy", "dd-MM-yyyy", "d/M/yyyy", "d.M.yyyy", "d-M-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly dmy))
                    return dmy.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_DATE", "Invalid date value for ixt date format.");
            case "datemonthdayyear" or "date-month-day-year":
                if (DateOnly.TryParseExact(text, ["MM/dd/yyyy", "MM-dd-yyyy", "MM.dd.yyyy", "M/d/yyyy", "M-d-yyyy", "M.d.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly mdy))
                    return mdy.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_DATE", "Invalid date value for ixt date format.");
            case "dateyearmonthday" or "date-year-month-day":
                if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "yyyy-M-d", "yyyy/M/d", "yyyy.M.d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly ymd))
                    return ymd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_BAD_DATE", "Invalid date value for ixt date format.");
            default:
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_IXBRL_UNKNOWN_FORMAT", "Unsupported non-numeric ixt format.");
        }
    }

    private static XmlExpandedName ResolveQNameOnElement(string qname, XmlElementView element)
    {
        var nsMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XmlNamespaceView nsView in element.EnumerateNamespaces())
            nsMap[nsView.Prefix] = nsView.NamespaceUri;
        return XbrlGuards.ResolveQName(qname.Trim(), nsMap, useDefaultNamespace: false);
    }

    private static XbrlContext ParseContextFromDom(XmlElementView ctxElem)
    {
        string? id = ctxElem.GetAttribute("id");
        if (string.IsNullOrWhiteSpace(id))
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_CTX_NO_ID", "xbrli:context requires non-empty id.");

        bool sawEntity = false;
        string? scheme = null;
        string? identifier = null;
        var segDims = new List<XbrlDimensionMember>();
        var scenDims = new List<XbrlDimensionMember>();
        XbrlPeriod? period = null;

        foreach (XmlElementView child in ctxElem.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                continue;
            switch (child.LocalName)
            {
                case "entity":
                    if (sawEntity)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_ENTITY", "Duplicate xbrli:entity in context.");
                    sawEntity = true;
                    foreach (XmlElementView ec in child.EnumerateElements())
                    {
                        if (string.Equals(ec.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(ec.LocalName, "identifier", StringComparison.Ordinal))
                        {
                            if (scheme is not null)
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_IDENTIFIER", "Duplicate xbrli:identifier in context.");
                            scheme = ec.GetAttribute("scheme")
                                ?? throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_NO_SCHEME", "xbrli:identifier in context requires scheme attribute.");
                            identifier = ec.GetInnerText().Trim();
                        }
                        else if (string.Equals(ec.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(ec.LocalName, "segment", StringComparison.Ordinal))
                        {
                            ParseDomDimensions(ec, segDims);
                        }
                    }
                    break;
                case "period":
                    if (period is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_PERIOD", "Duplicate xbrli:period in context.");
                    string? inst = null, start = null, end = null;
                    bool forever = false;
                    foreach (XmlElementView pc in child.EnumerateElements())
                    {
                        if (!string.Equals(pc.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal)) continue;
                        if (string.Equals(pc.LocalName, "instant", StringComparison.Ordinal))
                        {
                            if (inst is not null) throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_INSTANT", "Duplicate xbrli:instant in context.");
                            inst = pc.GetInnerText().Trim();
                        }
                        else if (string.Equals(pc.LocalName, "startDate", StringComparison.Ordinal))
                        {
                            if (start is not null) throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_STARTDATE", "Duplicate xbrli:startDate in context.");
                            start = pc.GetInnerText().Trim();
                        }
                        else if (string.Equals(pc.LocalName, "endDate", StringComparison.Ordinal))
                        {
                            if (end is not null) throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_ENDDATE", "Duplicate xbrli:endDate in context.");
                            end = pc.GetInnerText().Trim();
                        }
                        else if (string.Equals(pc.LocalName, "forever", StringComparison.Ordinal))
                        {
                            if (forever) throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_FOREVER", "Duplicate xbrli:forever in context.");
                            forever = true;
                        }
                    }
                    int periodForms = (forever ? 1 : 0) + (inst is not null ? 1 : 0) + ((start is not null || end is not null) ? 1 : 0);
                    if (periodForms > 1)
                        throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_MIXED_PERIOD", "Context mixes mutually exclusive period forms.");
                    period = forever ? new XbrlPeriod(XbrlPeriodKind.Forever)
                        : inst is not null ? new XbrlPeriod(XbrlPeriodKind.Instant, Instant: inst)
                        : (start is not null && end is not null) ? new XbrlPeriod(XbrlPeriodKind.Duration, StartDate: start, EndDate: end)
                        : throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PERIOD", "Context has invalid period.");
                    XbrlGuards.ValidatePeriod(period, XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PERIOD", id);
                    break;
                case "scenario":
                    ParseDomDimensions(child, scenDims);
                    break;
            }
        }

        if (scheme is null || identifier is null || period is null)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_CTX", "Context is missing entity or period.");
        return new XbrlContext(id, new XbrlEntity(scheme, identifier, segDims), period, scenDims);
    }

    private static void ParseDomDimensions(XmlElementView container, List<XbrlDimensionMember> dims)
    {
        foreach (XmlElementView child in container.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, XbrlNamespaces.Xbrldi, StringComparison.Ordinal))
                continue;
            string? dimAttr = child.GetAttribute("dimension");
            if (string.IsNullOrWhiteSpace(dimAttr)) continue;
            XmlExpandedName dimName = ResolveQNameOnElement(dimAttr, child);
            if (string.Equals(child.LocalName, "explicitMember", StringComparison.Ordinal))
            {
                XmlExpandedName memName = ResolveQNameOnElement(child.GetInnerText().Trim(), child);
                dims.Add(new XbrlDimensionMember(dimName, IsTyped: false, ExplicitMember: memName));
            }
            else if (string.Equals(child.LocalName, "typedMember", StringComparison.Ordinal))
            {
                foreach (XmlElementView tc in child.EnumerateElements())
                {
                    dims.Add(new XbrlDimensionMember(dimName, IsTyped: true, TypedMemberElementName: tc.LocalName, TypedMemberValue: tc.GetInnerText().Trim(), TypedMemberNamespaceUri: tc.NamespaceUri));
                    break;
                }
            }
        }
    }

    private static XbrlUnit ParseUnitFromDom(XmlElementView unitElem)
    {
        string? id = unitElem.GetAttribute("id");
        if (string.IsNullOrWhiteSpace(id))
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNIT_NO_ID", "xbrli:unit requires non-empty id.");

        var num = new List<XmlExpandedName>();
        var den = new List<XmlExpandedName>();
        foreach (XmlElementView child in unitElem.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal)) continue;
            if (string.Equals(child.LocalName, "measure", StringComparison.Ordinal))
                num.Add(ResolveQNameOnElement(child.GetInnerText().Trim(), child));
            else if (string.Equals(child.LocalName, "divide", StringComparison.Ordinal))
            {
                foreach (XmlElementView part in child.EnumerateElements())
                {
                    if (!string.Equals(part.NamespaceUri, XbrlNamespaces.Xbrli, StringComparison.Ordinal)) continue;
                    List<XmlExpandedName>? target = string.Equals(part.LocalName, "unitNumerator", StringComparison.Ordinal) ? num : string.Equals(part.LocalName, "unitDenominator", StringComparison.Ordinal) ? den : null;
                    if (target is null) continue;
                    foreach (XmlElementView m in part.EnumerateElements("measure", XbrlNamespaces.Xbrli))
                        target.Add(ResolveQNameOnElement(m.GetInnerText().Trim(), m));
                }
            }
        }
        if (num.Count == 0)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNIT_EMPTY", "Unit must specify at least one measure.");
        return new XbrlUnit(id, num, den);
    }
}
