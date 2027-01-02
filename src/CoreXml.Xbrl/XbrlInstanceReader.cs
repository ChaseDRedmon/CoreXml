using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.Xbrl;

/// <summary>
/// High-throughput, streaming UTF-8 XBRL 2.1 instance reader preserving exact lexical decimal values
/// (zero binary <see cref="float"/>/<see cref="double"/> rounding), contexts, units, dimensions, and footnotes.
/// Refuses DTD/XXE payloads and performs zero network I/O.
/// </summary>
public static class XbrlInstanceReader
{
    private readonly record struct RawAttr(string NamespaceUri, string Local, string Value);

    /// <summary>Parses a UTF-8 encoded XBRL 2.1 instance from a <see cref="ReadOnlySpan{T}"/>.</summary>
    public static XbrlInstance Parse(ReadOnlySpan<byte> utf8Xml, XbrlLimits? limits = null)
    {
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (utf8Xml.Length > effectiveLimits.MaxDocumentBytes)
        {
            throw new XbrlException(
                XbrlFailureKind.LimitExceeded,
                "CXML_XBRL_DOC_TOO_LARGE",
                string.Create(CultureInfo.InvariantCulture, $"Instance ({utf8Xml.Length} bytes) exceeds MaxDocumentBytes ({effectiveLimits.MaxDocumentBytes})."));
        }

        XbrlGuards.ThrowIfDtd(utf8Xml, "xbrl-instance");

        var schemaRefs = new List<string>();
        var linkbaseRefs = new List<string>();
        var contexts = new Dictionary<string, XbrlContext>(StringComparer.Ordinal);
        var units = new Dictionary<string, XbrlUnit>(StringComparer.Ordinal);
        var facts = new List<XbrlFact>();
        var footnotes = new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal);
        var globalNamespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        var footnoteWinners = new Dictionary<(string FactId, string FootnoteId), (int Priority, int Order, bool Prohibited)>();
        var attrScratch = new List<RawAttr>(8);
        var sbScratch = new StringBuilder(64);
        int footnoteArcOrder = 0;
        long footnoteLinkEvaluations = 0;

        var readerOptions = new Utf8XmlReaderOptions { MaxDepth = effectiveLimits.MaxDepth };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
        using var nsScope = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag();

        try
        {
            bool hasToken = reader.Read();
            bool sawRoot = false;

            while (hasToken)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!sawRoot)
                    {
                        sawRoot = true;
                        int rootDepth = reader.CurrentDepth;
                        hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string rootLocal, out string rootNs);
                        if (!string.Equals(rootLocal, "xbrl", StringComparison.Ordinal) ||
                            !string.Equals(rootNs, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                        {
                            throw new XbrlException(
                                XbrlFailureKind.InvalidInstance,
                                "CXML_XBRL_BAD_ROOT",
                                "Expected xbrli:xbrl root element.");
                        }

                        // Iterate immediate children of xbrli:xbrl until its EndElement (CurrentDepth == rootDepth - 1).
                        int rootExitDepth = rootDepth - 1;
                        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == rootExitDepth))
                        {
                            if (reader.TokenType == XmlTokenType.StartElement)
                            {
                                int childDepth = reader.CurrentDepth;
                                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);

                                if (string.Equals(ns, XbrlNamespaces.Link, StringComparison.Ordinal))
                                {
                                    switch (local)
                                    {
                                        case "schemaRef":
                                            string? sHref = FindAttr(attrScratch, XbrlNamespaces.XLink, "href", nsScope);
                                            if (!string.IsNullOrWhiteSpace(sHref))
                                                schemaRefs.Add(sHref);
                                            hasToken = SkipBodyToEnd(ref reader, hasToken, childDepth - 1, nsScope);
                                            break;
                                        case "linkbaseRef":
                                            string? lHref = FindAttr(attrScratch, XbrlNamespaces.XLink, "href", nsScope);
                                            if (!string.IsNullOrWhiteSpace(lHref))
                                                linkbaseRefs.Add(lHref);
                                            hasToken = SkipBodyToEnd(ref reader, hasToken, childDepth - 1, nsScope);
                                            break;
                                        case "footnoteLink":
                                            hasToken = ReadFootnoteLinkBody(ref reader, hasToken, childDepth - 1, nsScope, startTag, globalNamespaces, attrScratch, sbScratch, footnotes, footnoteWinners, effectiveLimits, ref footnoteArcOrder, ref footnoteLinkEvaluations);
                                            break;
                                        default:
                                            hasToken = SkipBodyToEnd(ref reader, hasToken, childDepth - 1, nsScope);
                                            break;
                                    }
                                }
                                else if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                                {
                                    switch (local)
                                    {
                                        case "context":
                                            if (contexts.Count >= effectiveLimits.MaxContexts)
                                                throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_CONTEXTS", string.Create(CultureInfo.InvariantCulture, $"Instance exceeded MaxContexts ({effectiveLimits.MaxContexts})."));
                                            hasToken = ReadContextBody(ref reader, hasToken, childDepth - 1, nsScope, startTag, globalNamespaces, attrScratch, sbScratch, out XbrlContext ctx);
                                            if (!contexts.TryAdd(ctx.Id, ctx))
                                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_CONTEXT", "Duplicate xbrli:context id.");
                                            break;
                                        case "unit":
                                            if (units.Count >= effectiveLimits.MaxUnits)
                                                throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_UNITS", string.Create(CultureInfo.InvariantCulture, $"Instance exceeded MaxUnits ({effectiveLimits.MaxUnits})."));
                                            hasToken = ReadUnitBody(ref reader, hasToken, childDepth - 1, nsScope, startTag, globalNamespaces, attrScratch, sbScratch, out XbrlUnit unit);
                                            if (!units.TryAdd(unit.Id, unit))
                                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_UNIT", "Duplicate xbrli:unit id.");
                                            break;
                                        default:
                                            hasToken = SkipBodyToEnd(ref reader, hasToken, childDepth - 1, nsScope);
                                            break;
                                    }
                                }
                                else
                                {
                                    if (facts.Count >= effectiveLimits.MaxFacts)
                                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_FACTS", string.Create(CultureInfo.InvariantCulture, $"Instance exceeded MaxFacts ({effectiveLimits.MaxFacts})."));

                                    hasToken = ReadFactBody(ref reader, hasToken, childDepth - 1, nsScope, startTag, local, ns, attrScratch, sbScratch, globalNamespaces, effectiveLimits, facts, parentTupleId: null);
                                }
                            }
                            else
                            {
                                hasToken = reader.Read();
                            }
                        }

                        // Exit root element scope cleanly.
                        nsScope.PopScope();
                        hasToken = hasToken && reader.Read();
                        continue;
                    }
                }

                hasToken = reader.Read();
            }

            if (!sawRoot)
                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_EMPTY", "XBRL instance document is empty.");
        }
        catch (XbrlException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.DtdProhibited, "CXML_XBRL_DTD_PROHIBITED", "DTD/DOCTYPE declarations are prohibited.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or XmlProcessingException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.InvalidXml, "CXML_XBRL_INVALID_XML", "Failed to parse XBRL instance.");
        }

        // Validate fact references and duplicate fact IDs, and attach resolved footnote links.
        var seenFactIds = new HashSet<string>(StringComparer.Ordinal);
        var factFootnotes = ResolveFootnoteLinks(footnoteWinners);
        for (int i = 0; i < facts.Count; i++)
        {
            XbrlFact f = facts[i];
            if (f.Id is not null && !seenFactIds.Add(f.Id))
                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_FACT_ID", "Duplicate fact id.");
            if (f.ContextRef is not null && !contexts.ContainsKey(f.ContextRef))
                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNKNOWN_CONTEXT", "Fact references an unknown context.");
            if (f.UnitRef is not null && !units.ContainsKey(f.UnitRef))
                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNKNOWN_UNIT", "Fact references an unknown unit.");

            if (f.Id is not null && factFootnotes.TryGetValue(f.Id, out List<string>? fnIds))
                facts[i] = f with { FootnoteRefs = fnIds };
        }

        return new XbrlInstance(schemaRefs, linkbaseRefs, contexts, units, facts, footnotes, globalNamespaces);
    }

    /// <summary>Parses an XBRL 2.1 instance from a UTF-16 string.</summary>
    public static XbrlInstance Parse(string xml, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (xml.Length > effectiveLimits.MaxDocumentBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_DOC_TOO_LARGE", "XBRL instance exceeds MaxDocumentBytes.");

        byte[] utf8 = [];
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.InvalidXml, "CXML_XBRL_INVALID_XML", "Invalid UTF-16 sequence in XBRL instance.");
        }

        return Parse(utf8, effectiveLimits);
    }

    /// <summary>Parses an XBRL 2.1 instance from a stream without closing or disposing it.</summary>
    public static XbrlInstance Parse(Stream utf8Stream, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        using var pooled = new XmlPooledBufferWriter(initialCapacity: 16384, zeroBuffersOnDispose: true, maxBytes: effectiveLimits.MaxDocumentBytes);
        if (!pooled.TryReadFrom(utf8Stream))
        {
            throw new XbrlException(
                XbrlFailureKind.LimitExceeded,
                "CXML_XBRL_DOC_TOO_LARGE",
                string.Create(CultureInfo.InvariantCulture, $"Stream exceeded MaxDocumentBytes ({effectiveLimits.MaxDocumentBytes})."));
        }
        return Parse(pooled.WrittenSpan, effectiveLimits);
    }

    private static bool ReadStartTag(
        ref Utf8XmlReader reader,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrs,
        out string localName,
        out string namespaceUri)
    {
        nsScope.PushScope();
        attrs.Clear();

        startTag.SetElement(in reader);

        bool hasToken = reader.Read();
        while (hasToken && reader.TokenType == XmlTokenType.Attribute)
        {
            ReadOnlySpan<byte> attrPrefix = reader.PrefixSpan;
            ReadOnlySpan<byte> attrLocal = reader.LocalNameSpan;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(attrPrefix, attrLocal, out ReadOnlySpan<byte> declaredPrefix))
            {
                ReadOnlySpan<byte> declaredUri = nsScope.DeclareAttributeValue(declaredPrefix, ref reader);
                string pStr = declaredPrefix.IsEmpty ? string.Empty : Encoding.UTF8.GetString(declaredPrefix);
                string uStr = declaredUri.IsEmpty ? string.Empty : Encoding.UTF8.GetString(declaredUri);
                globalNamespaces.TryAdd(pStr, uStr);
            }
            else
            {
                startTag.AddAttribute(in reader, skipNamespaceDeclarations: true);
            }

            hasToken = reader.Read();
        }

        if (!startTag.TryResolveNamespaces(nsScope, out _, checkDuplicateExpandedAttributes: true))
        {
            throw new XbrlException(XbrlFailureKind.InvalidXml, "CXML_XBRL_UNBOUND_PREFIX", "Unbound namespace prefix.");
        }

        ReadOnlySpan<byte> elemLocal = startTag.ElementLocalNameUtf8;
        localName = elemLocal.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemLocal);
        ReadOnlySpan<byte> elemNs = startTag.ElementNamespaceUriUtf8;
        namespaceUri = elemNs.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNs);

        int count = startTag.AttributeCount;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> ans = startTag.GetAttributeNamespaceUriUtf8(i);
            ReadOnlySpan<byte> al = startTag.GetAttributeLocalNameUtf8(i);
            ReadOnlySpan<byte> av = startTag.GetAttributeValueUtf8(i);
            attrs.Add(new RawAttr(
                ans.IsEmpty ? string.Empty : Encoding.UTF8.GetString(ans),
                al.IsEmpty ? string.Empty : Encoding.UTF8.GetString(al),
                av.IsEmpty ? string.Empty : Encoding.UTF8.GetString(av)));
        }

        return hasToken;
    }

    private static string ResolvePrefix(string prefix, bool isAttribute, Utf8XmlNamespaceResolver nsScope)
    {
        if (prefix.Length == 0)
        {
            if (isAttribute) return string.Empty;
            if (nsScope.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defUri))
                return defUri.IsEmpty ? string.Empty : Encoding.UTF8.GetString(defUri);
            return string.Empty;
        }

        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return XbrlNamespaces.Xml;

        int maxBytes = Encoding.UTF8.GetMaxByteCount(prefix.Length);
        StackBuffer128<byte> bufStorage = default;
        Span<byte> buf = maxBytes <= 128 ? bufStorage.AsSpan(maxBytes) : new byte[maxBytes];
        if (Utf8.FromUtf16(prefix.AsSpan(), buf, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
            nsScope.TryLookupNamespace(buf[..written], isAttribute, out ReadOnlySpan<byte> uriBytes))
            return uriBytes.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriBytes);

        throw new XbrlException(XbrlFailureKind.InvalidXml, "CXML_XBRL_UNBOUND_PREFIX", "Unbound namespace prefix.");
    }

    private static string? FindAttr(List<RawAttr> attrs, string expectedNs, string expectedLocal, Utf8XmlNamespaceResolver _)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr attr = attrs[i];
            if (string.Equals(attr.Local, expectedLocal, StringComparison.Ordinal) &&
                string.Equals(attr.NamespaceUri, expectedNs, StringComparison.Ordinal))
            {
                return attr.Value;
            }
        }
        return null;
    }

    private static bool SkipBodyToEnd(ref Utf8XmlReader reader, bool hasToken, int exitDepth, Utf8XmlNamespaceResolver nsScope)
    {
        int extraDepth = 0;
        while (hasToken)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                if (extraDepth == 0 && reader.CurrentDepth == exitDepth)
                {
                    nsScope.PopScope();
                    return reader.Read();
                }
                if (extraDepth > 0) extraDepth--;
            }
            else if (reader.TokenType == XmlTokenType.StartElement)
            {
                extraDepth++;
            }
            hasToken = reader.Read();
        }
        throw new XbrlException(XbrlFailureKind.InvalidXml, "CXML_XBRL_UNEXPECTED_EOF", "Unexpected end of XML while skipping element body.");
    }

    private static bool ReadTextAndSkipChildren(ref Utf8XmlReader reader, bool hasToken, int exitDepth, Utf8XmlNamespaceResolver nsScope, StringBuilder sb, out string text)
    {
        sb.Clear();
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
            {
                sb.Append(reader.GetString());
                hasToken = reader.Read();
            }
            else if (reader.TokenType == XmlTokenType.StartElement)
            {
                int innerExit = reader.CurrentDepth - 1;
                nsScope.PushScope();
                hasToken = reader.Read();
                hasToken = SkipBodyToEnd(ref reader, hasToken, innerExit, nsScope);
            }
            else
            {
                hasToken = reader.Read();
            }
        }
        text = sb.ToString();
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadContextBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        out XbrlContext context)
    {
        string? id = FindAttr(attrScratch, string.Empty, "id", nsScope);
        if (string.IsNullOrWhiteSpace(id))
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_CTX_NO_ID", "xbrli:context requires non-empty id attribute.");

        bool sawEntity = false;
        string? scheme = null;
        string? identifier = null;
        var segmentDims = new List<XbrlDimensionMember>();
        var scenarioDims = new List<XbrlDimensionMember>();
        XbrlPeriod? period = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "entity", StringComparison.Ordinal))
                    {
                        if (sawEntity)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_ENTITY", "Duplicate xbrli:entity in context.");
                        sawEntity = true;
                        hasToken = ReadEntityBody(ref reader, hasToken, childExit, nsScope, startTag, globalNamespaces, attrScratch, sb, segmentDims, out scheme, out identifier);
                    }
                    else if (string.Equals(local, "period", StringComparison.Ordinal))
                    {
                        if (period is not null)
                            throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_PERIOD", "Duplicate xbrli:period in context.");
                        hasToken = ReadPeriodBody(ref reader, hasToken, childExit, nsScope, startTag, globalNamespaces, attrScratch, sb, out period);
                    }
                    else if (string.Equals(local, "scenario", StringComparison.Ordinal))
                    {
                        hasToken = ReadDimensionsBody(ref reader, hasToken, childExit, nsScope, startTag, globalNamespaces, attrScratch, sb, scenarioDims);
                    }
                    else
                    {
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                    }
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        if (scheme is null || identifier is null)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_CTX_NO_ENTITY", "Context requires xbrli:entity/xbrli:identifier.");
        if (period is null)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_CTX_NO_PERIOD", "Context requires xbrli:period.");

        context = new XbrlContext(id, new XbrlEntity(scheme, identifier, segmentDims), period, scenarioDims);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadEntityBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        List<XbrlDimensionMember> segmentDims,
        out string? scheme,
        out string? identifier)
    {
        scheme = null;
        identifier = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(local, "identifier", StringComparison.Ordinal))
                {
                    if (scheme is not null)
                        throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_IDENTIFIER", "Duplicate xbrli:identifier in context entity.");
                    scheme = FindAttr(attrScratch, string.Empty, "scheme", nsScope)
                        ?? throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_NO_SCHEME", "xbrli:identifier requires scheme attribute.");
                    hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string idText);
                    identifier = idText.Trim();
                }
                else if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(local, "segment", StringComparison.Ordinal))
                {
                    hasToken = ReadDimensionsBody(ref reader, hasToken, childExit, nsScope, startTag, globalNamespaces, attrScratch, sb, segmentDims);
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadPeriodBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        out XbrlPeriod period)
    {
        string? instant = null;
        string? start = null;
        string? end = null;
        bool forever = false;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                {
                    switch (local)
                    {
                        case "instant":
                            if (instant is not null)
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_INSTANT", "Duplicate xbrli:instant in context period.");
                            hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string instText);
                            instant = instText.Trim();
                            break;
                        case "startDate":
                            if (start is not null)
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_STARTDATE", "Duplicate xbrli:startDate in context period.");
                            hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string sText);
                            start = sText.Trim();
                            break;
                        case "endDate":
                            if (end is not null)
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_ENDDATE", "Duplicate xbrli:endDate in context period.");
                            hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string eText);
                            end = eText.Trim();
                            break;
                        case "forever":
                            if (forever)
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_FOREVER", "Duplicate xbrli:forever in context period.");
                            forever = true;
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                            break;
                        default:
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                            break;
                    }
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        int periodForms = (forever ? 1 : 0) + (instant is not null ? 1 : 0) + ((start is not null || end is not null) ? 1 : 0);
        if (periodForms > 1)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_MIXED_PERIOD", "xbrli:period cannot combine forever, instant, and startDate/endDate.");

        if (forever)
        {
            period = new XbrlPeriod(XbrlPeriodKind.Forever);
        }
        else if (instant is not null)
        {
            period = new XbrlPeriod(XbrlPeriodKind.Instant, Instant: instant);
            XbrlGuards.ValidatePeriod(period, XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PERIOD");
        }
        else if (start is not null && end is not null)
        {
            period = new XbrlPeriod(XbrlPeriodKind.Duration, StartDate: start, EndDate: end);
            XbrlGuards.ValidatePeriod(period, XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PERIOD");
        }
        else
        {
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PERIOD", "xbrli:period must contain instant, startDate+endDate, or forever.");
        }

        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadDimensionsBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        List<XbrlDimensionMember> dims)
    {
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Xbrldi, StringComparison.Ordinal))
                {
                    string? dimQName = FindAttr(attrScratch, string.Empty, "dimension", nsScope);
                    if (string.IsNullOrWhiteSpace(dimQName))
                        throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_DIM_NO_ATTR", "xbrldi dimension member requires dimension attribute.");
                    XmlExpandedName dimName = ResolveQNameFromScope(dimQName, nsScope);

                    if (string.Equals(local, "explicitMember", StringComparison.Ordinal))
                    {
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string memText);
                        XmlExpandedName memName = ResolveQNameFromScope(memText.Trim(), nsScope);
                        dims.Add(new XbrlDimensionMember(dimName, IsTyped: false, ExplicitMember: memName));
                    }
                    else if (string.Equals(local, "typedMember", StringComparison.Ordinal))
                    {
                        string? typedLocal = null;
                        string? typedNs = null;
                        string? typedVal = null;
                        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == childExit))
                        {
                            if (reader.TokenType == XmlTokenType.StartElement)
                            {
                                int innerExit = reader.CurrentDepth - 1;
                                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string tLocal, out string tNs);
                                typedLocal = tLocal;
                                typedNs = tNs;
                                hasToken = ReadTextAndSkipChildren(ref reader, hasToken, innerExit, nsScope, sb, out string tVal);
                                typedVal = tVal.Trim();
                            }
                            else
                            {
                                hasToken = reader.Read();
                            }
                        }
                        dims.Add(new XbrlDimensionMember(dimName, IsTyped: true, TypedMemberElementName: typedLocal, TypedMemberValue: typedVal, TypedMemberNamespaceUri: typedNs));
                        nsScope.PopScope();
                        hasToken = hasToken && reader.Read();
                    }
                    else
                    {
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                    }
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadUnitBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        out XbrlUnit unit)
    {
        string? id = FindAttr(attrScratch, string.Empty, "id", nsScope);
        if (string.IsNullOrWhiteSpace(id))
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNIT_NO_ID", "xbrli:unit requires non-empty id attribute.");

        var num = new List<XmlExpandedName>();
        var den = new List<XmlExpandedName>();

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Xbrli, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "measure", StringComparison.Ordinal))
                    {
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string mText);
                        num.Add(ResolveQNameFromScope(mText.Trim(), nsScope));
                    }
                    else if (string.Equals(local, "divide", StringComparison.Ordinal))
                    {
                        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == childExit))
                        {
                            if (reader.TokenType == XmlTokenType.StartElement)
                            {
                                int partExit = reader.CurrentDepth - 1;
                                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string pLocal, out string pNs);
                                bool isNum = string.Equals(pNs, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(pLocal, "unitNumerator", StringComparison.Ordinal);
                                bool isDen = string.Equals(pNs, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(pLocal, "unitDenominator", StringComparison.Ordinal);
                                if (isNum || isDen)
                                {
                                    List<XmlExpandedName> target = isNum ? num : den;
                                    while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == partExit))
                                    {
                                        if (reader.TokenType == XmlTokenType.StartElement)
                                        {
                                            int mExit = reader.CurrentDepth - 1;
                                            hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string ml, out string mns);
                                            if (string.Equals(mns, XbrlNamespaces.Xbrli, StringComparison.Ordinal) && string.Equals(ml, "measure", StringComparison.Ordinal))
                                            {
                                                hasToken = ReadTextAndSkipChildren(ref reader, hasToken, mExit, nsScope, sb, out string mt);
                                                target.Add(ResolveQNameFromScope(mt.Trim(), nsScope));
                                            }
                                            else
                                            {
                                                hasToken = SkipBodyToEnd(ref reader, hasToken, mExit, nsScope);
                                            }
                                        }
                                        else
                                        {
                                            hasToken = reader.Read();
                                        }
                                    }
                                    nsScope.PopScope();
                                    hasToken = hasToken && reader.Read();
                                }
                                else
                                {
                                    hasToken = SkipBodyToEnd(ref reader, hasToken, partExit, nsScope);
                                }
                            }
                            else
                            {
                                hasToken = reader.Read();
                            }
                        }
                        nsScope.PopScope();
                        hasToken = hasToken && reader.Read();
                    }
                    else
                    {
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                    }
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        if (num.Count == 0)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_UNIT_EMPTY", "Unit must specify at least one measure.");

        unit = new XbrlUnit(id, num, den);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadFactBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        string local,
        string ns,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        Dictionary<string, string> globalNamespaces,
        XbrlLimits limits,
        List<XbrlFact> facts,
        string? parentTupleId)
    {
        string? id = FindAttr(attrScratch, string.Empty, "id", nsScope);
        string? contextRef = FindAttr(attrScratch, string.Empty, "contextRef", nsScope);
        string? unitRef = FindAttr(attrScratch, string.Empty, "unitRef", nsScope);
        string? decimals = FindAttr(attrScratch, string.Empty, "decimals", nsScope);
        string? precision = FindAttr(attrScratch, string.Empty, "precision", nsScope);
        string? lang = FindAttr(attrScratch, XbrlNamespaces.Xml, "lang", nsScope);
        string? nilAttr = FindAttr(attrScratch, XbrlNamespaces.Xsi, "nil", nsScope);
        bool isNil = string.Equals(nilAttr, "true", StringComparison.Ordinal) || string.Equals(nilAttr, "1", StringComparison.Ordinal);

        if (decimals is not null && precision is not null)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_DEC_AND_PREC", "Fact cannot specify both decimals and precision.");

        if (contextRef is null)
        {
            // Tuple fact: record container and recursively parse child facts.
            string tupleKey = id ?? string.Create(CultureInfo.InvariantCulture, $"tuple_{facts.Count}");
            facts.Add(new XbrlFact(id, new XmlExpandedName(local, ns), XbrlFactKind.Tuple, null, null, null, null, string.Empty, null, isNil, lang, false, [], parentTupleId));

            while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (facts.Count >= limits.MaxFacts)
                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_FACTS", string.Create(CultureInfo.InvariantCulture, $"Instance exceeded MaxFacts ({limits.MaxFacts})."));
                    int childExit = reader.CurrentDepth - 1;
                    hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string cLocal, out string cNs);
                    hasToken = ReadFactBody(ref reader, hasToken, childExit, nsScope, startTag, cLocal, cNs, attrScratch, sb, globalNamespaces, limits, facts, tupleKey);
                }
                else
                {
                    hasToken = reader.Read();
                }
            }

            nsScope.PopScope();
            return hasToken && reader.Read();
        }

        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, exitDepth, nsScope, sb, out string rawText);
        bool isNumeric = unitRef is not null || decimals is not null || precision is not null;
        if (isNumeric && !isNil && unitRef is null)
            throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_NO_UNIT", "Numeric fact requires unitRef.");

        if (decimals is not null && !string.Equals(decimals, "INF", StringComparison.Ordinal) &&
            !int.TryParse(decimals, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_XBRL_BAD_DECIMALS", "Fact has invalid decimals attribute.");
        }
        if (precision is not null && !string.Equals(precision, "INF", StringComparison.Ordinal) &&
            (!int.TryParse(precision, NumberStyles.None, CultureInfo.InvariantCulture, out int precInt) || precInt < 0))
        {
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_XBRL_BAD_PRECISION", "Fact has invalid precision attribute.");
        }

        decimal? decVal = null;
        if (isNumeric && !isNil)
        {
            string trimmed = rawText.Trim();
            if (!XbrlGuards.IsValidLexicalDecimal(trimmed))
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "CXML_XBRL_BAD_DECIMAL", "Numeric fact has invalid lexical decimal value.");

            // Store exact System.Decimal when representable without precision loss; NEVER fall back to double/float.
            if (XmlScalar.TryParseExactDecimal(trimmed.AsSpan(), allowExponent: true, out decimal parsed))
                decVal = parsed;
            rawText = trimmed;
        }

        facts.Add(new XbrlFact(
            id,
            new XmlExpandedName(local, ns),
            isNumeric ? XbrlFactKind.Numeric : XbrlFactKind.NonNumeric,
            contextRef,
            unitRef,
            decimals,
            precision,
            isNil ? string.Empty : rawText,
            decVal,
            isNil,
            lang,
            IsEscaped: false,
            [],
            parentTupleId));

        return hasToken;
    }

    private static bool ReadFootnoteLinkBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        Utf8XmlStartTag startTag,
        Dictionary<string, string> globalNamespaces,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        Dictionary<string, XbrlFootnote> footnotes,
        Dictionary<(string FactId, string FootnoteId), (int Priority, int Order, bool Prohibited)> footnoteWinners,
        XbrlLimits limits,
        ref int arcOrder,
        ref long footnoteLinkEvaluations)
    {
        var locators = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var fnLabels = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var arcs = new List<(string From, string To, int Priority, int Order, bool Prohibited)>();

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, startTag, globalNamespaces, attrScratch, out string local, out string ns);
                if (string.Equals(ns, XbrlNamespaces.Link, StringComparison.Ordinal))
                {
                    switch (local)
                    {
                        case "loc":
                            string? lHref = FindAttr(attrScratch, XbrlNamespaces.XLink, "href", nsScope);
                            string? lLabel = FindAttr(attrScratch, XbrlNamespaces.XLink, "label", nsScope);
                            if (!string.IsNullOrEmpty(lHref) && !string.IsNullOrEmpty(lLabel))
                            {
                                int hash = lHref.IndexOf('#', StringComparison.Ordinal);
                                string factId = hash >= 0 ? lHref[(hash + 1)..] : lHref;
                                if (!locators.TryGetValue(lLabel, out List<string>? list))
                                {
                                    list = [];
                                    locators[lLabel] = list;
                                }
                                list.Add(factId);
                            }
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                            break;
                        case "footnote":
                            string? fnId = FindAttr(attrScratch, string.Empty, "id", nsScope) ?? FindAttr(attrScratch, XbrlNamespaces.Xml, "id", nsScope);
                            string? fnLabel = FindAttr(attrScratch, XbrlNamespaces.XLink, "label", nsScope);
                            string? fnLang = FindAttr(attrScratch, XbrlNamespaces.Xml, "lang", nsScope);
                            string? fnRole = FindAttr(attrScratch, XbrlNamespaces.XLink, "role", nsScope);
                            hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string fnText);
                            string keyId = fnId ?? fnLabel ?? string.Create(CultureInfo.InvariantCulture, $"fn_{footnotes.Count}");
                            if (!footnotes.TryAdd(keyId, new XbrlFootnote(keyId, fnLang, fnRole, fnText)))
                                throw new XbrlException(XbrlFailureKind.DuplicateDefinition, "CXML_XBRL_DUP_FOOTNOTE", "Duplicate footnote id.");
                            if (!string.IsNullOrEmpty(fnLabel))
                            {
                                if (!fnLabels.TryGetValue(fnLabel, out List<string>? list))
                                {
                                    list = [];
                                    fnLabels[fnLabel] = list;
                                }
                                list.Add(keyId);
                            }
                            break;
                        case "footnoteArc":
                            string? from = FindAttr(attrScratch, XbrlNamespaces.XLink, "from", nsScope);
                            string? to = FindAttr(attrScratch, XbrlNamespaces.XLink, "to", nsScope);
                            string? prioStr = FindAttr(attrScratch, string.Empty, "priority", nsScope);
                            string? useStr = FindAttr(attrScratch, string.Empty, "use", nsScope);
                            int prio = 0;
                            if (!string.IsNullOrEmpty(prioStr) && !int.TryParse(prioStr, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out prio))
                                throw new XbrlException(XbrlFailureKind.InvalidInstance, "CXML_XBRL_BAD_PRIORITY", "Invalid footnoteArc priority.");
                            bool prohibited = string.Equals(useStr, "prohibited", StringComparison.Ordinal);
                            if (!string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to))
                                arcs.Add((from, to, prio, arcOrder++, prohibited));
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                            break;
                        default:
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                            break;
                    }
                }
                else
                {
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        for (int i = 0; i < arcs.Count; i++)
        {
            var (From, To, Priority, Order, Prohibited) = arcs[i];
            if (!locators.TryGetValue(From, out List<string>? factIds) || !fnLabels.TryGetValue(To, out List<string>? fnIds))
                continue;

            long pairCount = (long)factIds.Count * fnIds.Count;
            if (pairCount > limits.MaxFootnoteLinks - footnoteLinkEvaluations)
            {
                throw new XbrlException(
                    XbrlFailureKind.LimitExceeded,
                    "CXML_XBRL_MAX_FOOTNOTE_LINKS",
                    string.Create(CultureInfo.InvariantCulture, $"Instance exceeded MaxFootnoteLinks ({limits.MaxFootnoteLinks})."));
            }

            footnoteLinkEvaluations += pairCount;
            for (int fi = 0; fi < factIds.Count; fi++)
            {
                for (int ni = 0; ni < fnIds.Count; ni++)
                {
                    var key = (factIds[fi], fnIds[ni]);
                    if (!footnoteWinners.TryGetValue(key, out var existing) ||
                        Priority > existing.Priority ||
                        (Priority == existing.Priority && Order >= existing.Order))
                    {
                        footnoteWinners[key] = (Priority, Order, Prohibited);
                    }
                }
            }
        }

        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static XmlExpandedName ResolveQNameFromScope(string qname, Utf8XmlNamespaceResolver nsScope)
    {
        int colon = qname.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return new XmlExpandedName(qname, ResolvePrefix(string.Empty, isAttribute: false, nsScope));
        if (colon == 0 || colon == qname.Length - 1 || qname.AsSpan(colon + 1).IndexOf(':') >= 0)
            throw new XbrlException(XbrlFailureKind.InvalidXml, "CXML_XBRL_INVALID_QNAME", "Invalid XML QName.");
        string prefix = qname[..colon];
        string local = qname[(colon + 1)..];
        return new XmlExpandedName(local, ResolvePrefix(prefix, isAttribute: true, nsScope));
    }

    private static Dictionary<string, List<string>> ResolveFootnoteLinks(
        Dictionary<(string FactId, string FootnoteId), (int Priority, int Order, bool Prohibited)> footnoteWinners)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var kv in footnoteWinners)
        {
            if (kv.Value.Prohibited) continue;
            if (!result.TryGetValue(kv.Key.FactId, out List<string>? list))
            {
                list = [];
                result[kv.Key.FactId] = list;
            }
            list.Add(kv.Key.FootnoteId);
        }
        return result;
    }
}

/// <summary>
/// Serializes an <see cref="XbrlInstance"/> losslessly back to UTF-8 xBRL-XML using <see cref="Utf8XmlWriter"/>.
/// </summary>
public static class XbrlInstanceWriter
{
    /// <summary>Writes <paramref name="instance"/> as UTF-8 xBRL-XML into <paramref name="output"/>.</summary>
    public static void WriteXml(XbrlInstance instance, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(output);

        var prefixToUri = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["xbrli"] = XbrlNamespaces.Xbrli,
            ["link"] = XbrlNamespaces.Link,
            ["xlink"] = XbrlNamespaces.XLink,
            ["xbrldi"] = XbrlNamespaces.Xbrldi,
            ["xsi"] = XbrlNamespaces.Xsi,
        };
        var uriToPrefix = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [XbrlNamespaces.Xbrli] = "xbrli",
            [XbrlNamespaces.Link] = "link",
            [XbrlNamespaces.XLink] = "xlink",
            [XbrlNamespaces.Xbrldi] = "xbrldi",
            [XbrlNamespaces.Xsi] = "xsi",
        };

        foreach (KeyValuePair<string, string> kv in instance.Namespaces)
        {
            if (kv.Key.Length > 0 && kv.Value.Length > 0 && !string.Equals(kv.Key, "xml", StringComparison.Ordinal))
            {
                prefixToUri.TryAdd(kv.Key, kv.Value);
                uriToPrefix.TryAdd(kv.Value, kv.Key);
            }
        }

        int synthCounter = 0;
        string EnsurePrefix(string nsUri)
        {
            if (nsUri.Length == 0) return string.Empty;
            ref string? existing = ref CollectionsMarshal.GetValueRefOrAddDefault(uriToPrefix, nsUri, out bool exists);
            if (exists) return existing!;
            string p;
            do
            {
                synthCounter++;
                p = string.Create(CultureInfo.InvariantCulture, $"ns{synthCounter}");
            }
            while (!prefixToUri.TryAdd(p, nsUri));
            existing = p;
            return p;
        }

        foreach (XbrlUnit unit in instance.Units.Values)
        {
            foreach (XmlExpandedName m in unit.NumeratorMeasures) EnsurePrefix(m.Namespace);
            foreach (XmlExpandedName m in unit.DenominatorMeasures) EnsurePrefix(m.Namespace);
        }
        foreach (XbrlContext ctx in instance.Contexts.Values)
        {
            foreach (XbrlDimensionMember d in ctx.AllDimensions)
            {
                EnsurePrefix(d.Dimension.Namespace);
                if (d.ExplicitMember is { } em) EnsurePrefix(em.Namespace);
                if (d.TypedMemberNamespaceUri is { Length: > 0 } tn) EnsurePrefix(tn);
            }
        }
        foreach (XbrlFact fact in instance.Facts)
            EnsurePrefix(fact.Name.Namespace);

        string FormatQName(XmlExpandedName q)
        {
            if (q.Namespace.Length == 0) return q.Name;
            string p = EnsurePrefix(q.Namespace);
            return string.Concat(p, ":", q.Name);
        }

        using var writer = new Utf8XmlWriter(output, new XmlWriterOptions
        {
            NamespaceMode = true,
            LexicalMode = true,
            MaxDepth = 128,
            MaxAttributes = 512,
            MaxNamespaceDeclarations = 512,
            MaxDocumentBytes = 256L * 1024 * 1024,
        });

        writer.XmlDeclaration(includeEncoding: true, standalone: null);
        writer.StartElement("xbrli:xbrl");
        foreach (KeyValuePair<string, string> kv in prefixToUri)
            writer.Attribute("xmlns:" + kv.Key, kv.Value);

        foreach (string sRef in instance.SchemaRefs)
        {
            writer.StartElement("link:schemaRef");
            writer.Attribute("xlink:type", "simple");
            writer.Attribute("xlink:href", sRef);
            writer.EndElement();
        }
        foreach (string lRef in instance.LinkbaseRefs)
        {
            writer.StartElement("link:linkbaseRef");
            writer.Attribute("xlink:type", "simple");
            writer.Attribute("xlink:href", lRef);
            writer.EndElement();
        }

        foreach (XbrlContext ctx in instance.Contexts.Values)
        {
            writer.StartElement("xbrli:context");
            writer.Attribute("id", ctx.Id);
            writer.StartElement("xbrli:entity");
            writer.StartElement("xbrli:identifier");
            writer.Attribute("scheme", ctx.Entity.Scheme);
            writer.Text(ctx.Entity.Identifier);
            writer.EndElement();
            if (ctx.Entity.SegmentDimensions.Count > 0)
            {
                writer.StartElement("xbrli:segment");
                WriteDimensions(writer, ctx.Entity.SegmentDimensions, FormatQName, EnsurePrefix);
                writer.EndElement();
            }
            writer.EndElement();
            writer.StartElement("xbrli:period");
            switch (ctx.Period.Kind)
            {
                case XbrlPeriodKind.Instant:
                    writer.StartElement("xbrli:instant");
                    writer.Text(ctx.Period.Instant ?? string.Empty);
                    writer.EndElement();
                    break;
                case XbrlPeriodKind.Duration:
                    writer.StartElement("xbrli:startDate");
                    writer.Text(ctx.Period.StartDate ?? string.Empty);
                    writer.EndElement();
                    writer.StartElement("xbrli:endDate");
                    writer.Text(ctx.Period.EndDate ?? string.Empty);
                    writer.EndElement();
                    break;
                case XbrlPeriodKind.Forever:
                    writer.StartElement("xbrli:forever");
                    writer.EndElement();
                    break;
            }
            writer.EndElement();
            if (ctx.ScenarioDimensions.Count > 0)
            {
                writer.StartElement("xbrli:scenario");
                WriteDimensions(writer, ctx.ScenarioDimensions, FormatQName, EnsurePrefix);
                writer.EndElement();
            }
            writer.EndElement();
        }

        foreach (XbrlUnit unit in instance.Units.Values)
        {
            writer.StartElement("xbrli:unit");
            writer.Attribute("id", unit.Id);
            if (!unit.IsDivide)
            {
                foreach (XmlExpandedName m in unit.NumeratorMeasures)
                {
                    writer.StartElement("xbrli:measure");
                    writer.Text(FormatQName(m));
                    writer.EndElement();
                }
            }
            else
            {
                writer.StartElement("xbrli:divide");
                writer.StartElement("xbrli:unitNumerator");
                foreach (XmlExpandedName m in unit.NumeratorMeasures)
                {
                    writer.StartElement("xbrli:measure");
                    writer.Text(FormatQName(m));
                    writer.EndElement();
                }
                writer.EndElement();
                writer.StartElement("xbrli:unitDenominator");
                foreach (XmlExpandedName m in unit.DenominatorMeasures)
                {
                    writer.StartElement("xbrli:measure");
                    writer.Text(FormatQName(m));
                    writer.EndElement();
                }
                writer.EndElement();
                writer.EndElement();
            }
            writer.EndElement();
        }

        bool hasFootnoteLinks = false;
        foreach (XbrlFact fact in instance.Facts)
        {
            if (fact.ParentTupleId is not null || fact.Kind == XbrlFactKind.Tuple)
                continue;

            if (fact.FootnoteRefs.Count > 0)
                hasFootnoteLinks = true;

            writer.StartElement(FormatQName(fact.Name));
            if (fact.Id is not null) writer.Attribute("id", fact.Id);
            if (fact.ContextRef is not null) writer.Attribute("contextRef", fact.ContextRef);
            if (fact.UnitRef is not null) writer.Attribute("unitRef", fact.UnitRef);
            if (fact.Decimals is not null) writer.Attribute("decimals", fact.Decimals);
            if (fact.Precision is not null) writer.Attribute("precision", fact.Precision);
            if (fact.Language is not null) writer.Attribute("xml:lang", fact.Language);
            if (fact.IsNil)
            {
                writer.Attribute("xsi:nil", "true");
            }
            else
            {
                writer.Text(fact.RawValue);
            }
            writer.EndElement();
        }

        if (hasFootnoteLinks && instance.Footnotes.Count > 0)
        {
            writer.StartElement("link:footnoteLink");
            writer.Attribute("xlink:type", "extended");
            writer.Attribute("xlink:role", "http://www.xbrl.org/2003/role/link");

            var emittedLocators = new HashSet<string>(StringComparer.Ordinal);
            foreach (XbrlFact fact in instance.Facts)
            {
                if (fact.Id is not null && fact.FootnoteRefs.Count > 0 && emittedLocators.Add(fact.Id))
                {
                    writer.StartElement("link:loc");
                    writer.Attribute("xlink:type", "locator");
                    writer.Attribute("xlink:href", "#" + fact.Id);
                    writer.Attribute("xlink:label", "loc_" + fact.Id);
                    writer.EndElement();
                }
            }

            foreach (XbrlFootnote fn in instance.Footnotes.Values)
            {
                writer.StartElement("link:footnote");
                writer.Attribute("xlink:type", "resource");
                writer.Attribute("xlink:label", "fn_" + fn.Id);
                writer.Attribute("id", fn.Id);
                if (fn.Language is not null) writer.Attribute("xml:lang", fn.Language);
                if (fn.Role is not null) writer.Attribute("xlink:role", fn.Role);
                writer.Text(fn.Text);
                writer.EndElement();
            }

            foreach (XbrlFact fact in instance.Facts)
            {
                if (fact.Id is null) continue;
                foreach (string fnId in fact.FootnoteRefs)
                {
                    if (!instance.Footnotes.ContainsKey(fnId)) continue;
                    writer.StartElement("link:footnoteArc");
                    writer.Attribute("xlink:type", "arc");
                    writer.Attribute("xlink:arcrole", XbrlNamespaces.ArcRoleFactFootnote);
                    writer.Attribute("xlink:from", "loc_" + fact.Id);
                    writer.Attribute("xlink:to", "fn_" + fnId);
                    writer.EndElement();
                }
            }

            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes <paramref name="instance"/> to a UTF-8 xBRL-XML byte array.</summary>
    public static byte[] ToUtf8Bytes(XbrlInstance instance)
    {
        using var buffer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        WriteXml(instance, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteDimensions(
        Utf8XmlWriter writer,
        IReadOnlyList<XbrlDimensionMember> dims,
        Func<XmlExpandedName, string> formatQName,
        Func<string, string> ensurePrefix)
    {
        foreach (XbrlDimensionMember d in dims)
        {
            if (!d.IsTyped && d.ExplicitMember is { } em)
            {
                writer.StartElement("xbrldi:explicitMember");
                writer.Attribute("dimension", formatQName(d.Dimension));
                writer.Text(formatQName(em));
                writer.EndElement();
            }
            else if (d.IsTyped)
            {
                writer.StartElement("xbrldi:typedMember");
                writer.Attribute("dimension", formatQName(d.Dimension));
                string elemLocal = d.TypedMemberElementName ?? "value";
                string elemName = string.IsNullOrEmpty(d.TypedMemberNamespaceUri)
                    ? elemLocal
                    : string.Concat(ensurePrefix(d.TypedMemberNamespaceUri), ":", elemLocal);
                writer.StartElement(elemName);
                writer.Text(d.TypedMemberValue ?? string.Empty);
                writer.EndElement();
                writer.EndElement();
            }
        }
    }
}
