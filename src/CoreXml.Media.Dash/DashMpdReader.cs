using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Media.Dash;

/// <summary>Streaming UTF-8 MPEG-DASH MPD reader built on <see cref="Utf8XmlReader"/>.</summary>
public static class DashMpdReader
{
    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        SkipComments = true,
        SkipProcessingInstructions = true,
        SkipWhitespace = true,
        MaxDepth = 128,
        MaxAttributes = 256,
    };

    /// <summary>Parses a DASH MPD from UTF-8 XML bytes.</summary>
    public static DashMpd Read(ReadOnlySpan<byte> utf8Xml, DashLimits? limits = null)
    {
        DashLimits opts = limits ?? DashLimits.Default;
        ValidateLimits(opts);
        if (utf8Xml.Length > opts.MaxDocumentBytes)
            throw new DashException("DASH_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"MPD size {utf8Xml.Length} exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));

        var readerOptions = s_readerOptions with
        {
            MaxDepth = Math.Max(1, opts.MaxDepth),
            MaxAttributes = Math.Max(1, opts.MaxAttributesPerElement),
        };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            while (reader.Read() && reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (reader.TokenType != XmlTokenType.StartElement || !reader.LocalNameSpan.SequenceEqual("MPD"u8))
                throw new DashException("DASH_INVALID_ROOT", "Expected root <MPD> element.");

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ns.PushScope();
            var attrs = new List<RawAttr>(16);
            bool hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            string mpdNs = LookupNs(ns, rootPrefix);
            var mpd = new DashMpd { NamespaceUri = mpdNs.Length == 0 ? DashMpd.MpdNamespace : mpdNs };
            ApplyMpdAttrs(mpd, attrs);

            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                    break;
                if (reader.TokenType != XmlTokenType.StartElement)
                {
                    hasCurrent = reader.Read();
                    continue;
                }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

                if (local.SequenceEqual("BaseURL"u8))
                {
                    mpd.BaseUrls.Add(ReadElementText(ref reader, ref hasCurrent));
                }
                else if (local.SequenceEqual("Period"u8))
                {
                    if (mpd.Periods.Count >= opts.MaxPeriods)
                        throw new DashException("DASH_LIMIT_PERIODS", string.Create(CultureInfo.InvariantCulture, $"Period count exceeds MaxPeriods ({opts.MaxPeriods})."));
                    mpd.Periods.Add(ReadPeriod(ref reader, ref hasCurrent, ns, attrs, opts));
                }
                else
                {
                    SkipBody(ref reader, ref hasCurrent);
                }

                ns.PopScope();
            }

            ns.PopScope();
            return mpd;
        }
        catch (DashException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new DashException("DASH_MALFORMED_XML", "Malformed DASH MPD XML document.");
        }
    }

    /// <summary>Parses a DASH MPD from a .NET string.</summary>
    public static DashMpd Read(string xml, DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        DashLimits opts = limits ?? DashLimits.Default;
        ValidateLimits(opts);
        if (xml.Length > opts.MaxDocumentBytes)
            throw new DashException("DASH_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"MPD document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new DashException("DASH_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"MPD document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, exactBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new DashException("DASH_MALFORMED_XML", "Malformed DASH MPD XML: Invalid UTF-16 surrogate in XML input.");
            return Read(rented.AsSpan(0, len), opts);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Parses a DASH MPD from a bounded UTF-8 <see cref="Stream"/>.</summary>
    public static DashMpd Read(Stream utf8Xml, DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        DashLimits opts = limits ?? DashLimits.Default;
        ValidateLimits(opts);
        using var buffer = new XmlPooledBufferWriter(initialCapacity: 4096, zeroBuffersOnDispose: true, maxBytes: opts.MaxDocumentBytes);
        if (!buffer.TryReadFrom(utf8Xml))
            throw new DashException("DASH_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"MPD stream exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        return Read(buffer.WrittenSpan, opts);
    }

    private static DashPeriod ReadPeriod(ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, DashLimits opts)
    {
        var period = new DashPeriod();
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr a = attrs[i];
            if (a.IsXLink)
            {
                if (string.Equals(a.LocalName, "href", StringComparison.Ordinal)) period.XLinkHref = a.Value;
                else if (string.Equals(a.LocalName, "actuate", StringComparison.Ordinal)) period.XLinkActuate = a.Value;
                else period.ExtraAttributes[$"xlink:{a.LocalName}"] = a.Value;
                continue;
            }
            switch (a.LocalName)
            {
                case "id": period.Id = a.Value; break;
                case "start": period.Start = DashDuration.Parse(a.Value); break;
                case "duration": period.Duration = ParseNonNegativeDuration(a.Value, "duration"); break;
                default: period.ExtraAttributes[a.QualifiedName] = a.Value; break;
            }
        }

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                hasCurrent = reader.Read();
                return period;
            }
            if (reader.TokenType != XmlTokenType.StartElement)
            {
                hasCurrent = reader.Read();
                continue;
            }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("BaseURL"u8))
            {
                period.BaseUrls.Add(ReadElementText(ref reader, ref hasCurrent));
            }
            else if (local.SequenceEqual("AdaptationSet"u8))
            {
                if (period.AdaptationSets.Count >= opts.MaxAdaptationSetsPerPeriod)
                    throw new DashException("DASH_LIMIT_ADAPTATION_SETS", string.Create(CultureInfo.InvariantCulture, $"AdaptationSet count exceeds MaxAdaptationSetsPerPeriod ({opts.MaxAdaptationSetsPerPeriod})."));
                period.AdaptationSets.Add(ReadAdaptationSet(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else
            {
                SkipBody(ref reader, ref hasCurrent);
            }

            ns.PopScope();
        }
        return period;
    }

    private static DashAdaptationSet ReadAdaptationSet(ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, DashLimits opts)
    {
        var set = new DashAdaptationSet();
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr a = attrs[i];
            switch (a.LocalName)
            {
                case "id": set.Id = a.Value; break;
                case "mimeType": set.MimeType = a.Value; break;
                case "contentType": set.ContentType = a.Value; break;
                case "lang": set.Lang = a.Value; break;
                case "codecs": set.Codecs = a.Value; break;
                case "segmentAlignment": set.SegmentAlignment = ParseOptionalBool(a.Value); break;
                default: set.ExtraAttributes[a.QualifiedName] = a.Value; break;
            }
        }

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                hasCurrent = reader.Read();
                return set;
            }
            if (reader.TokenType != XmlTokenType.StartElement)
            {
                hasCurrent = reader.Read();
                continue;
            }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("SegmentTemplate"u8))
            {
                set.SegmentTemplate = ReadSegmentTemplate(ref reader, ref hasCurrent, ns, attrs, opts);
            }
            else if (local.SequenceEqual("Representation"u8))
            {
                if (set.Representations.Count >= opts.MaxRepresentationsPerSet)
                    throw new DashException("DASH_LIMIT_REPRESENTATIONS", string.Create(CultureInfo.InvariantCulture, $"Representation count exceeds MaxRepresentationsPerSet ({opts.MaxRepresentationsPerSet})."));
                set.Representations.Add(ReadRepresentation(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else
            {
                SkipBody(ref reader, ref hasCurrent);
            }

            ns.PopScope();
        }
        return set;
    }

    private static DashRepresentation ReadRepresentation(ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, DashLimits opts)
    {
        var rep = new DashRepresentation();
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr a = attrs[i];
            switch (a.LocalName)
            {
                case "id": rep.Id = a.Value; break;
                case "bandwidth": rep.Bandwidth = ParseLong(a.Value, "bandwidth"); break;
                case "width": rep.Width = (int)ParseLong(a.Value, "width"); break;
                case "height": rep.Height = (int)ParseLong(a.Value, "height"); break;
                case "frameRate": rep.FrameRate = a.Value; break;
                case "codecs": rep.Codecs = a.Value; break;
                case "mimeType": rep.MimeType = a.Value; break;
                default: rep.ExtraAttributes[a.QualifiedName] = a.Value; break;
            }
        }

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                hasCurrent = reader.Read();
                return rep;
            }
            if (reader.TokenType != XmlTokenType.StartElement)
            {
                hasCurrent = reader.Read();
                continue;
            }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("BaseURL"u8))
                rep.BaseUrls.Add(ReadElementText(ref reader, ref hasCurrent));
            else if (local.SequenceEqual("SegmentTemplate"u8))
                rep.SegmentTemplate = ReadSegmentTemplate(ref reader, ref hasCurrent, ns, attrs, opts);
            else
                SkipBody(ref reader, ref hasCurrent);

            ns.PopScope();
        }
        return rep;
    }

    private static DashSegmentTemplate ReadSegmentTemplate(ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, DashLimits opts)
    {
        var st = new DashSegmentTemplate();
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr a = attrs[i];
            switch (a.LocalName)
            {
                case "timescale": st.Timescale = ParseLong(a.Value, "timescale"); break;
                case "duration": st.Duration = ParseLong(a.Value, "duration"); break;
                case "presentationTimeOffset": st.PresentationTimeOffset = ParseLong(a.Value, "presentationTimeOffset"); break;
                case "startNumber": st.StartNumber = ParseLong(a.Value, "startNumber"); break;
                case "media": st.Media = a.Value; break;
                case "initialization": st.Initialization = a.Value; break;
                case "availabilityTimeOffset":
                    if (!XmlScalar.TryParseExactDecimal(a.Value.AsSpan().Trim(), allowExponent: true, out decimal ato) || ato < 0)
                        throw new DashException("DASH_INVALID_ATTR", "Invalid availabilityTimeOffset attribute value.");
                    st.AvailabilityTimeOffset = ato;
                    break;
                case "availabilityTimeComplete": st.AvailabilityTimeComplete = ParseOptionalBool(a.Value); break;
                default: st.ExtraAttributes[a.QualifiedName] = a.Value; break;
            }
        }

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                hasCurrent = reader.Read();
                return st;
            }
            if (reader.TokenType != XmlTokenType.StartElement)
            {
                hasCurrent = reader.Read();
                continue;
            }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("SegmentTimeline"u8))
                ReadSegmentTimeline(ref reader, ref hasCurrent, ns, attrs, st.SegmentTimeline, opts);
            else
                SkipBody(ref reader, ref hasCurrent);

            ns.PopScope();
        }
        return st;
    }

    private static void ReadSegmentTimeline(ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, IList<DashSegmentTimelineEntry> timeline, DashLimits opts)
    {
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                hasCurrent = reader.Read();
                return;
            }
            if (reader.TokenType != XmlTokenType.StartElement)
            {
                hasCurrent = reader.Read();
                continue;
            }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("S"u8))
            {
                if (timeline.Count >= opts.MaxSegmentTimelineEntries)
                    throw new DashException("DASH_LIMIT_TIMELINE_ENTRIES", string.Create(CultureInfo.InvariantCulture, $"SegmentTimeline entry count exceeds MaxSegmentTimelineEntries ({opts.MaxSegmentTimelineEntries})."));

                long? t = null;
                long? d = null;
                long r = 0;
                long? k = null;
                for (int i = 0; i < attrs.Count; i++)
                {
                    RawAttr a = attrs[i];
                    switch (a.LocalName)
                    {
                        case "t": t = ParseLong(a.Value, "t"); break;
                        case "d": d = ParseLong(a.Value, "d"); break;
                        case "r": r = ParseLong(a.Value, "r"); break;
                        case "k": k = ParseLong(a.Value, "k"); break;
                    }
                }
                if (d is null)
                    throw new DashException("DASH_MISSING_DURATION", "SegmentTimeline <S> element requires @d.");
                timeline.Add(new DashSegmentTimelineEntry(t, d.Value, r, k));
            }

            SkipBody(ref reader, ref hasCurrent);
            ns.PopScope();
        }
    }

    private static void ApplyMpdAttrs(DashMpd mpd, List<RawAttr> attrs)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            RawAttr a = attrs[i];
            switch (a.LocalName)
            {
                case "type": mpd.Type = a.Value; break;
                case "profiles": mpd.Profiles = a.Value; break;
                case "mediaPresentationDuration": mpd.MediaPresentationDuration = ParseNonNegativeDuration(a.Value, "mediaPresentationDuration"); break;
                case "minimumUpdatePeriod": mpd.MinimumUpdatePeriod = ParseNonNegativeDuration(a.Value, "minimumUpdatePeriod"); break;
                case "minBufferTime": mpd.MinBufferTime = ParseNonNegativeDuration(a.Value, "minBufferTime"); break;
                case "timeShiftBufferDepth": mpd.TimeShiftBufferDepth = ParseNonNegativeDuration(a.Value, "timeShiftBufferDepth"); break;
                case "suggestedPresentationDelay": mpd.SuggestedPresentationDelay = ParseNonNegativeDuration(a.Value, "suggestedPresentationDelay"); break;
                case "availabilityStartTime": mpd.AvailabilityStartTime = ParseDateTimeOffset(a.Value, "availabilityStartTime"); break;
                case "publishTime": mpd.PublishTime = ParseDateTimeOffset(a.Value, "publishTime"); break;
                default: mpd.ExtraAttributes[a.QualifiedName] = a.Value; break;
            }
        }
    }

    private static bool ReadAttrs(ref Utf8XmlReader reader, Utf8XmlNamespaceResolver ns, List<RawAttr> attrs, int maxAttrs)
    {
        attrs.Clear();
        int count = 0;
        bool hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
        {
            count++;
            if (count > maxAttrs)
                throw new DashException("DASH_LIMIT_ATTRIBUTES", string.Create(CultureInfo.InvariantCulture, $"Element attribute count exceeds limit ({maxAttrs})."));

            ReadOnlySpan<byte> prefix = reader.PrefixSpan;
            ReadOnlySpan<byte> local = reader.LocalNameSpan;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declaredPrefix))
            {
                _ = ns.DeclareAttributeValue(declaredPrefix, ref reader);
            }
            else
            {
                bool isXLink = false;
                if (!prefix.IsEmpty && ns.TryLookupNamespace(prefix, isAttribute: true, out ReadOnlySpan<byte> nsUri))
                    isXLink = nsUri.SequenceEqual("http://www.w3.org/1999/xlink"u8);

                string localStr = DecodeKnownAttrName(local);
                string qualStr = prefix.IsEmpty ? localStr : $"{Encoding.UTF8.GetString(prefix)}:{localStr}";
                attrs.Add(new RawAttr(localStr, qualStr, reader.GetString(), isXLink));
            }

            hasCurrent = reader.Read();
        }
        return hasCurrent;
    }

    private static string DecodeKnownAttrName(ReadOnlySpan<byte> local) => local.Length switch
    {
        1 when local[0] == (byte)'t' => "t",
        1 when local[0] == (byte)'d' => "d",
        1 when local[0] == (byte)'r' => "r",
        1 when local[0] == (byte)'k' => "k",
        2 when local.SequenceEqual("id"u8) => "id",
        4 when local.SequenceEqual("type"u8) => "type",
        4 when local.SequenceEqual("lang"u8) => "lang",
        4 when local.SequenceEqual("href"u8) => "href",
        5 when local.SequenceEqual("start"u8) => "start",
        5 when local.SequenceEqual("width"u8) => "width",
        5 when local.SequenceEqual("media"u8) => "media",
        6 when local.SequenceEqual("codecs"u8) => "codecs",
        6 when local.SequenceEqual("height"u8) => "height",
        7 when local.SequenceEqual("actuate"u8) => "actuate",
        8 when local.SequenceEqual("profiles"u8) => "profiles",
        8 when local.SequenceEqual("duration"u8) => "duration",
        8 when local.SequenceEqual("mimeType"u8) => "mimeType",
        9 when local.SequenceEqual("bandwidth"u8) => "bandwidth",
        9 when local.SequenceEqual("frameRate"u8) => "frameRate",
        9 when local.SequenceEqual("timescale"u8) => "timescale",
        11 when local.SequenceEqual("contentType"u8) => "contentType",
        11 when local.SequenceEqual("publishTime"u8) => "publishTime",
        11 when local.SequenceEqual("startNumber"u8) => "startNumber",
        13 when local.SequenceEqual("minBufferTime"u8) => "minBufferTime",
        14 when local.SequenceEqual("initialization"u8) => "initialization",
        _ => Encoding.UTF8.GetString(local),
    };

    private static string ReadElementText(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        var sb = new StringBuilder();
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (reader.TokenType == XmlTokenType.EndElement)
                depth--;
            else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                sb.Append(reader.GetString());
            hasCurrent = reader.Read();
        }
        return sb.ToString();
    }

    private static void SkipBody(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (reader.TokenType == XmlTokenType.EndElement)
                depth--;
            hasCurrent = reader.Read();
        }
    }

    private static long ParseLong(string value, string attrName)
    {
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long result))
            throw new DashException("DASH_INVALID_ATTR", $"Invalid integer value for attribute '{attrName}'.");
        return result;
    }

    private static bool? ParseOptionalBool(string value)
    {
        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "1", StringComparison.Ordinal)) return true;
        if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "0", StringComparison.Ordinal)) return false;
        throw new DashException("DASH_INVALID_ATTR", "Invalid boolean attribute value.");
    }

    internal static DashDuration ParseNonNegativeDuration(string value, string attrName)
    {
        DashDuration duration = DashDuration.Parse(value);
        if (duration.IsNegative)
            throw new DashException("DASH_INVALID_DURATION", $"Duration attribute '{attrName}' cannot be negative.");
        return duration;
    }

    internal static bool TryParseTimestampUtc(ReadOnlySpan<char> raw, out DateTimeOffset value)
    {
        if (!XmlScalar.TryParseXsdDateTime(raw, out DateTimeOffset dto))
        {
            value = default;
            return false;
        }

        value = dto.ToUniversalTime();
        return true;
    }

    private static DateTimeOffset ParseDateTimeOffset(string value, string attrName)
    {
        if (!TryParseTimestampUtc(value.AsSpan(), out DateTimeOffset dto))
            throw new DashException("DASH_INVALID_ATTR", $"Invalid ISO 8601 timestamp for attribute '{attrName}'.");
        return dto;
    }

    private static string LookupNs(Utf8XmlNamespaceResolver ns, ReadOnlySpan<byte> prefix) =>
        ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && !uri.IsEmpty
            ? Encoding.UTF8.GetString(uri)
            : string.Empty;

    internal static void ValidateLimits(DashLimits limits)
    {
        if (limits.MaxDocumentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxDocumentBytes must be positive.");
        if (limits.MaxRepeatCountPerEntry < 0)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxRepeatCountPerEntry cannot be negative.");
        if (limits.MaxExpandedSegments <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxExpandedSegments must be positive.");
    }

    private readonly record struct RawAttr(string LocalName, string QualifiedName, string Value, bool IsXLink);
}
