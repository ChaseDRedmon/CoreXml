using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;
using CoreXml.Schema;

namespace CoreXml.Fpml;

/// <summary>
/// High-throughput, streaming UTF-8 reader for FpML 5.13/5.14 message envelopes preserving exact
/// <see cref="decimal"/> notionals and rates (zero binary <see cref="float"/>/<see cref="double"/> rounding).
/// Refuses DTD/XXE payloads, duplicate IDs, and duplicate policy/header elements.
/// </summary>
public static class FpmlEnvelopeReader
{
    private readonly record struct RawAttr(string Prefix, string Local, string Value);

    /// <summary>Parses a UTF-8 encoded FpML 5.13/5.14 message envelope.</summary>
    public static FpmlMessage Parse(ReadOnlySpan<byte> utf8Xml, FpmlLimits? limits = null, XmlCompiledSchema? compiledSchema = null)
    {
        FpmlLimits effectiveLimits = limits is null ? FpmlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (utf8Xml.Length > effectiveLimits.MaxDocumentBytes)
        {
            throw new FpmlException(
                FpmlFailureKind.LimitExceeded,
                "CXML_FPML_DOC_TOO_LARGE",
                string.Create(CultureInfo.InvariantCulture, $"FpML document ({utf8Xml.Length} bytes) exceeds MaxDocumentBytes ({effectiveLimits.MaxDocumentBytes})."));
        }

        FpmlGuards.ThrowIfDtd(utf8Xml);

        if (compiledSchema is not null)
        {
            var xsdOptions = new XmlSchemaValidationOptions
            {
                MaxDocumentBytes = effectiveLimits.MaxDocumentBytes,
                MaxDepth = Math.Min(effectiveLimits.MaxDepth, 1024),
                ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = effectiveLimits.MaxDepth },
            };

            XmlSchemaValidationResult xsdResult = null!;
            try
            {
                xsdResult = compiledSchema.Validate(utf8Xml, xsdOptions);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                FpmlGuards.ThrowScrubbed(FpmlFailureKind.DtdProhibited, "CXML_FPML_DTD_PROHIBITED", "DTD/DOCTYPE declarations are prohibited.");
            }
            catch (Exception ex) when (ex is XmlSchemaException or XmlProcessingException or FormatException or InvalidOperationException)
            {
                FpmlGuards.ThrowScrubbed(FpmlFailureKind.ValidationFailed, "CXML_FPML_XSD_INVALID", "FpML document failed offline XSD validation.");
            }

            if (!xsdResult.IsValid)
            {
                throw new FpmlException(
                    FpmlFailureKind.ValidationFailed,
                    "CXML_FPML_XSD_INVALID",
                    "FpML document failed offline XSD validation.");
            }
        }

        FpmlHeader? header = null;
        var parties = new List<FpmlParty>();
        var trades = new List<FpmlTrade>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var attrScratch = new List<RawAttr>(8);
        var sb = new StringBuilder(64);
        string? messageType = null;
        string? rootNs = null;
        string? rawVersion = null;

        var readerOptions = new Utf8XmlReaderOptions { MaxDepth = effectiveLimits.MaxDepth };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
        using var nsScope = new Utf8XmlNamespaceResolver();

        try
        {
            bool hasToken = reader.Read();
            while (hasToken)
            {
                if (reader.TokenType == XmlTokenType.StartElement && messageType is null)
                {
                    int rootExit = reader.CurrentDepth - 1;
                    hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out messageType, out rootNs);
                    if (!FpmlGuards.IsFpmlNamespace(rootNs))
                    {
                        throw new FpmlException(
                            FpmlFailureKind.InvalidEnvelope,
                            "CXML_FPML_BAD_NAMESPACE",
                            "Expected FpML 5.x namespace URI.");
                    }

                    rawVersion = FindAttr(attrScratch, "fpmlVersion");
                    TrackId(FindAttr(attrScratch, "id"), seenIds);

                    while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == rootExit))
                    {
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            int childExit = reader.CurrentDepth - 1;
                            hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out string ns);
                            TrackId(FindAttr(attrScratch, "id"), seenIds);

                            if (!FpmlGuards.IsFpmlNamespace(ns))
                            {
                                hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                                continue;
                            }

                            switch (local)
                            {
                                case "header":
                                    if (header is not null)
                                        throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_HEADER", "Duplicate FpML header element.");
                                    hasToken = ReadHeaderBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out header);
                                    break;
                                case "party":
                                    if (parties.Count >= effectiveLimits.MaxParties)
                                        throw new FpmlException(FpmlFailureKind.LimitExceeded, "CXML_FPML_MAX_PARTIES", string.Create(CultureInfo.InvariantCulture, $"Exceeded MaxParties ({effectiveLimits.MaxParties})."));
                                    hasToken = ReadPartyBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out FpmlParty party);
                                    parties.Add(party);
                                    break;
                                case "trade":
                                    if (trades.Count >= effectiveLimits.MaxTrades)
                                        throw new FpmlException(FpmlFailureKind.LimitExceeded, "CXML_FPML_MAX_TRADES", string.Create(CultureInfo.InvariantCulture, $"Exceeded MaxTrades ({effectiveLimits.MaxTrades})."));
                                    hasToken = ReadTradeBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out FpmlTrade trade);
                                    trades.Add(trade);
                                    break;
                                default:
                                    // Always skip unknown sibling elements cleanly so later party/trade elements are never truncated.
                                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                                    break;
                            }
                        }
                        else
                        {
                            hasToken = reader.Read();
                        }
                    }

                    nsScope.PopScope();
                    hasToken = hasToken && reader.Read();
                    continue;
                }

                hasToken = reader.Read();
            }

            if (messageType is null || rootNs is null)
                throw new FpmlException(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_EMPTY", "FpML document is empty.");
        }
        catch (FpmlException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            FpmlGuards.ThrowScrubbed(FpmlFailureKind.DtdProhibited, "CXML_FPML_DTD_PROHIBITED", "DTD/DOCTYPE declarations are prohibited.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or XmlProcessingException)
        {
            FpmlGuards.ThrowScrubbed(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_INVALID_XML", "Failed to parse FpML document.");
        }

        return new FpmlMessage(
            messageType,
            rootNs,
            FpmlGuards.ParseVersion(rawVersion),
            rawVersion,
            header,
            parties,
            trades);
    }

    /// <summary>Parses an FpML 5.13/5.14 message envelope from a UTF-16 string.</summary>
    public static FpmlMessage Parse(string xml, FpmlLimits? limits = null, XmlCompiledSchema? compiledSchema = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        FpmlLimits effectiveLimits = limits is null ? FpmlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (xml.Length > effectiveLimits.MaxDocumentBytes)
            throw new FpmlException(FpmlFailureKind.LimitExceeded, "CXML_FPML_DOC_TOO_LARGE", "FpML document exceeds MaxDocumentBytes.");

        byte[] utf8 = [];
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            FpmlGuards.ThrowScrubbed(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_INVALID_XML", "Invalid UTF-16 sequence in FpML document.");
        }

        return Parse(utf8, effectiveLimits, compiledSchema);
    }

    /// <summary>Parses an FpML 5.13/5.14 message envelope from a stream without closing or disposing it.</summary>
    public static FpmlMessage Parse(Stream utf8Stream, FpmlLimits? limits = null, XmlCompiledSchema? compiledSchema = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        FpmlLimits effectiveLimits = limits is null ? FpmlLimits.Default.CloneValidated() : limits.CloneValidated();
        using var pooled = new XmlPooledBufferWriter(initialCapacity: 16384, zeroBuffersOnDispose: true, maxBytes: effectiveLimits.MaxDocumentBytes);
        if (!pooled.TryReadFrom(utf8Stream))
            throw new FpmlException(FpmlFailureKind.LimitExceeded, "CXML_FPML_DOC_TOO_LARGE", "Stream exceeded MaxDocumentBytes.");
        return Parse(pooled.WrittenSpan, effectiveLimits, compiledSchema);
    }

    private static bool ReadHeaderBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        out FpmlHeader header)
    {
        string? messageId = null;
        string? messageIdScheme = null;
        string? sentBy = null;
        string? sendTo = null;
        string? creationTimestamp = null;
        string? correlationId = null;
        string? conversationId = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                switch (local)
                {
                    case "messageId":
                        if (messageId is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_MSG_ID", "Duplicate header/messageId element.");
                        messageIdScheme = FindAttr(attrScratch, "messageIdScheme");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string mid);
                        messageId = mid.Trim();
                        break;
                    case "sentBy":
                        if (sentBy is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_SENT_BY", "Duplicate header/sentBy element.");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string sbText);
                        sentBy = sbText.Trim();
                        break;
                    case "sendTo":
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string stText);
                        sendTo = stText.Trim();
                        break;
                    case "creationTimestamp":
                        if (creationTimestamp is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_TS", "Duplicate header/creationTimestamp element.");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string tsText);
                        creationTimestamp = tsText.Trim();
                        break;
                    case "correlationId":
                        if (correlationId is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_CORR_ID", "Duplicate header/correlationId element.");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string corrText);
                        correlationId = corrText.Trim();
                        break;
                    case "conversationId":
                        if (conversationId is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_CONV_ID", "Duplicate header/conversationId element.");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string convText);
                        conversationId = convText.Trim();
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        header = new FpmlHeader(messageId, messageIdScheme, sentBy, sendTo, creationTimestamp, correlationId, conversationId);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadPartyBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        out FpmlParty party)
    {
        string id = FindAttr(attrScratch, "id") ?? string.Empty;
        string? partyId = null;
        string? partyIdScheme = null;
        string? partyName = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                switch (local)
                {
                    case "partyId":
                        if (partyId is null)
                        {
                            partyIdScheme = FindAttr(attrScratch, "partyIdScheme");
                            hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string pid);
                            partyId = pid.Trim();
                        }
                        else
                        {
                            hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        }
                        break;
                    case "partyName":
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string pname);
                        partyName = pname.Trim();
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        party = new FpmlParty(id, partyId, partyIdScheme, partyName);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadTradeBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        out FpmlTrade trade)
    {
        string? id = FindAttr(attrScratch, "id");
        string? tradeDate = null;
        var ptis = new List<FpmlPartyTradeIdentifier>();
        string? productType = null;
        FpmlNotional? notional = null;
        string? effectiveDate = null;
        string? terminationDate = null;
        var streams = new List<FpmlSwapLeg>();

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                switch (local)
                {
                    case "tradeHeader":
                        hasToken = ReadTradeHeaderBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, ptis, out tradeDate);
                        break;
                    case "swap":
                    case "fxSingleLeg":
                    case "creditDefaultSwap":
                    case "equityOption":
                        productType = local;
                        hasToken = ReadProductBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, streams, ref notional, ref effectiveDate, ref terminationDate);
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        if (notional is null && streams.Count > 0)
            notional = streams[0].Notional;
        if (effectiveDate is null && streams.Count > 0)
            effectiveDate = streams[0].EffectiveDate;
        if (terminationDate is null && streams.Count > 0)
            terminationDate = streams[0].TerminationDate;

        trade = new FpmlTrade(id, tradeDate, ptis, productType, notional, effectiveDate, terminationDate, streams);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadTradeHeaderBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        List<FpmlPartyTradeIdentifier> ptis,
        out string? tradeDate)
    {
        tradeDate = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                if (string.Equals(local, "tradeDate", StringComparison.Ordinal))
                {
                    hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string td);
                    tradeDate = td.Trim();
                }
                else if (string.Equals(local, "partyTradeIdentifier", StringComparison.Ordinal))
                {
                    string? partyHref = null;
                    string? tid = null;
                    string? tidScheme = null;
                    while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == childExit))
                    {
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            int innerExit = reader.CurrentDepth - 1;
                            hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string il, out _);
                            TrackId(FindAttr(attrScratch, "id"), seenIds);
                            if (string.Equals(il, "partyReference", StringComparison.Ordinal))
                            {
                                partyHref = FindAttr(attrScratch, "href");
                                hasToken = SkipBodyToEnd(ref reader, hasToken, innerExit, nsScope);
                            }
                            else if (string.Equals(il, "tradeId", StringComparison.Ordinal))
                            {
                                tidScheme = FindAttr(attrScratch, "tradeIdScheme");
                                hasToken = ReadTextAndSkipChildren(ref reader, hasToken, innerExit, nsScope, sb, out string tVal);
                                tid = tVal.Trim();
                            }
                            else
                            {
                                hasToken = SkipBodyToEnd(ref reader, hasToken, innerExit, nsScope);
                            }
                        }
                        else
                        {
                            hasToken = reader.Read();
                        }
                    }
                    ptis.Add(new FpmlPartyTradeIdentifier(partyHref, tid, tidScheme));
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
                hasToken = reader.Read();
            }
        }

        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadProductBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        List<FpmlSwapLeg> streams,
        ref FpmlNotional? notional,
        ref string? effectiveDate,
        ref string? terminationDate)
    {
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                string? elemId = FindAttr(attrScratch, "id");
                TrackId(elemId, seenIds);

                switch (local)
                {
                    case "swapStream":
                        hasToken = ReadSwapStreamBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, elemId, out FpmlSwapLeg stream);
                        streams.Add(stream);
                        break;
                    case "notional":
                        hasToken = ReadNotionalBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out FpmlNotional parsedNotional);
                        notional ??= parsedNotional;
                        break;
                    case "effectiveDate":
                        hasToken = ReadUnadjustedDateBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out string eff);
                        effectiveDate ??= eff;
                        break;
                    case "terminationDate":
                        hasToken = ReadUnadjustedDateBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out string term);
                        terminationDate ??= term;
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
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

    private static bool ReadSwapStreamBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        string? streamId,
        out FpmlSwapLeg stream)
    {
        string? payerHref = null;
        string? receiverHref = null;
        FpmlNotional? notional = null;
        string? rawRate = null;
        decimal? rate = null;
        string? floatingIndex = null;
        string? effDate = null;
        string? termDate = null;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                switch (local)
                {
                    case "payerPartyReference":
                        payerHref = FindAttr(attrScratch, "href");
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                    case "receiverPartyReference":
                        receiverHref = FindAttr(attrScratch, "href");
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                    case "calculationPeriodDates":
                        hasToken = ReadCalculationDatesBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, ref effDate, ref termDate);
                        break;
                    case "calculationPeriodAmount":
                        hasToken = ReadCalculationAmountBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, ref notional, ref rawRate, ref rate, ref floatingIndex);
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
                }
            }
            else
            {
                hasToken = reader.Read();
            }
        }

        stream = new FpmlSwapLeg(streamId, payerHref, receiverHref, notional, rawRate, rate, floatingIndex, effDate, termDate);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadCalculationDatesBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        ref string? effDate,
        ref string? termDate)
    {
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                if (string.Equals(local, "effectiveDate", StringComparison.Ordinal))
                    hasToken = ReadUnadjustedDateBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out effDate);
                else if (string.Equals(local, "terminationDate", StringComparison.Ordinal))
                    hasToken = ReadUnadjustedDateBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out termDate);
                else
                    hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
            }
            else
            {
                hasToken = reader.Read();
            }
        }
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static bool ReadUnadjustedDateBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        out string date)
    {
        date = string.Empty;
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);
                if (string.Equals(local, "unadjustedDate", StringComparison.Ordinal))
                {
                    hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string d);
                    date = d.Trim();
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

    private static bool ReadCalculationAmountBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        ref FpmlNotional? notional,
        ref string? rawRate,
        ref decimal? rate,
        ref string? floatingIndex)
    {
        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                switch (local)
                {
                    case "calculation":
                    case "notionalSchedule":
                    case "fixedRateSchedule":
                    case "floatingRateCalculation":
                        hasToken = ReadCalculationAmountBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, ref notional, ref rawRate, ref rate, ref floatingIndex);
                        break;
                    case "notionalStepSchedule":
                        hasToken = ReadNotionalBody(ref reader, hasToken, childExit, nsScope, attrScratch, sb, seenIds, out FpmlNotional n);
                        notional = n;
                        break;
                    case "initialValue":
                        if (rawRate is not null)
                            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_RATE", "Duplicate initialValue inside rate schedule.");
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string rv);
                        string trimmedRate = rv.Trim();
                        if (!FpmlGuards.IsValidLexicalDecimal(trimmedRate))
                            throw new FpmlException(FpmlFailureKind.InvalidDecimal, "CXML_FPML_BAD_RATE", "Invalid decimal rate value.");
                        rawRate = trimmedRate;
                        if (XmlScalar.TryParseExactDecimal(trimmedRate, allowExponent: true, out decimal parsedRate))
                            rate = parsedRate;
                        break;
                    case "floatingRateIndex":
                        hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string fi);
                        floatingIndex = fi.Trim();
                        break;
                    default:
                        hasToken = SkipBodyToEnd(ref reader, hasToken, childExit, nsScope);
                        break;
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

    private static bool ReadNotionalBody(
        ref Utf8XmlReader reader,
        bool hasToken,
        int exitDepth,
        Utf8XmlNamespaceResolver nsScope,
        List<RawAttr> attrScratch,
        StringBuilder sb,
        HashSet<string> seenIds,
        out FpmlNotional notional)
    {
        string? currency = null;
        string rawAmount = string.Empty;
        decimal? amount = null;
        bool sawAmount = false;

        while (hasToken && !(reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == exitDepth))
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int childExit = reader.CurrentDepth - 1;
                hasToken = ReadStartTag(ref reader, nsScope, attrScratch, out string local, out _);
                TrackId(FindAttr(attrScratch, "id"), seenIds);

                if (string.Equals(local, "currency", StringComparison.Ordinal))
                {
                    if (currency is not null)
                        throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_CURRENCY", "Duplicate currency element inside notional.");
                    hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string c);
                    currency = c.Trim();
                }
                else if (local is "initialValue" or "amount")
                {
                    if (sawAmount)
                        throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_AMOUNT", "Duplicate amount/initialValue element inside notional.");
                    sawAmount = true;
                    hasToken = ReadTextAndSkipChildren(ref reader, hasToken, childExit, nsScope, sb, out string a);
                    string trimmed = a.Trim();
                    if (!FpmlGuards.IsValidLexicalDecimal(trimmed))
                        throw new FpmlException(FpmlFailureKind.InvalidDecimal, "CXML_FPML_BAD_DECIMAL", "Invalid decimal amount value.");
                    rawAmount = trimmed;
                    if (XmlScalar.TryParseExactDecimal(trimmed, allowExponent: true, out decimal dec))
                        amount = dec;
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

        notional = new FpmlNotional(currency, rawAmount, amount);
        nsScope.PopScope();
        return hasToken && reader.Read();
    }

    private static void TrackId(string? id, HashSet<string> seenIds)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (!seenIds.Add(id))
            throw new FpmlException(FpmlFailureKind.DuplicateId, "CXML_FPML_DUP_ID", "Duplicate id attribute.");
    }

    private static bool ReadStartTag(ref Utf8XmlReader reader, Utf8XmlNamespaceResolver nsScope, List<RawAttr> attrs, out string localName, out string namespaceUri)
    {
        nsScope.PushScope();
        attrs.Clear();
        ReadOnlySpan<byte> elemPrefix = reader.PrefixSpan;
        string pElem = elemPrefix.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemPrefix);
        localName = reader.GetLocalName();

        bool hasToken = reader.Read();
        while (hasToken && reader.TokenType == XmlTokenType.Attribute)
        {
            ReadOnlySpan<byte> ap = reader.PrefixSpan;
            ReadOnlySpan<byte> al = reader.LocalNameSpan;
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declPrefix))
            {
                _ = nsScope.DeclareAttributeValue(declPrefix, ref reader);
            }
            else
            {
                attrs.Add(new RawAttr(ap.IsEmpty ? string.Empty : Encoding.UTF8.GetString(ap), reader.GetLocalName(), reader.GetString()));
            }
            hasToken = reader.Read();
        }

        namespaceUri = ResolvePrefix(pElem, isAttribute: false, nsScope);
        return hasToken;
    }

    private static string ResolvePrefix(string prefix, bool isAttribute, Utf8XmlNamespaceResolver nsScope)
    {
        if (prefix.Length == 0)
        {
            if (isAttribute) return string.Empty;
            return nsScope.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defUri) && !defUri.IsEmpty
                ? Encoding.UTF8.GetString(defUri)
                : string.Empty;
        }
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return FpmlNamespaces.Xml;

        int maxBytes = Encoding.UTF8.GetMaxByteCount(prefix.Length);
        StackBuffer128<byte> bufStorage = default;
        Span<byte> buf = maxBytes <= 128 ? bufStorage.AsSpan(maxBytes) : new byte[maxBytes];
        if (Utf8.FromUtf16(prefix.AsSpan(), buf, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
            nsScope.TryLookupNamespace(buf[..written], isAttribute, out ReadOnlySpan<byte> uriBytes))
            return uriBytes.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriBytes);
        throw new FpmlException(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_UNBOUND_PREFIX", "Unbound namespace prefix.");
    }

    private static string? FindAttr(List<RawAttr> attrs, string localName)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.Length == 0 && string.Equals(attrs[i].Local, localName, StringComparison.Ordinal))
                return attrs[i].Value;
        }
        return null;
    }

    private static bool SkipBodyToEnd(ref Utf8XmlReader reader, bool hasToken, int exitDepth, Utf8XmlNamespaceResolver nsScope)
    {
        int extra = 0;
        while (hasToken)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                if (extra == 0 && reader.CurrentDepth == exitDepth)
                {
                    nsScope.PopScope();
                    return reader.Read();
                }
                if (extra > 0) extra--;
            }
            else if (reader.TokenType == XmlTokenType.StartElement)
            {
                extra++;
            }
            hasToken = reader.Read();
        }
        throw new FpmlException(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_EOF", "Unexpected end of FpML XML while skipping element body.");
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
}
