using System.Buffers;
using System.Globalization;
using System.Text;

namespace CoreXml.Media.Dash;

/// <summary>Zero-reflection UTF-8 MPEG-DASH MPD writer built on <see cref="Utf8XmlWriter"/>.</summary>
public static class DashMpdWriter
{
    /// <summary>Writes <paramref name="mpd"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void Write(DashMpd mpd, IBufferWriter<byte> destination, DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(mpd);
        ArgumentNullException.ThrowIfNull(destination);
        DashLimits opts = limits ?? DashLimits.Default;

        var writer = new Utf8XmlWriter(
            destination,
            maxDepth: Math.Max(16, opts.MaxDepth),
            maxNameLength: 256,
            maxAttributes: Math.Max(32, opts.MaxAttributesPerElement),
            maxDocumentBytes: Math.Max(opts.MaxDocumentBytes, 64 * 1024 * 1024),
            namespaceMode: true,
            lexicalMode: true);
        try
        {
            writer.XmlDeclaration(includeEncoding: true, standalone: null);
            writer.StartElement("MPD");
            writer.Attribute("xmlns", mpd.NamespaceUri);

            bool needsXLink = HasXLinkPrefix(mpd.ExtraAttributes);
            for (int i = 0; !needsXLink && i < mpd.Periods.Count; i++)
            {
                DashPeriod p = mpd.Periods[i];
                if (p.XLinkHref is not null || p.XLinkActuate is not null || HasXLinkPrefix(p.ExtraAttributes))
                {
                    needsXLink = true;
                    break;
                }
                for (int a = 0; !needsXLink && a < p.AdaptationSets.Count; a++)
                {
                    DashAdaptationSet s = p.AdaptationSets[a];
                    if (HasXLinkPrefix(s.ExtraAttributes) || (s.SegmentTemplate is { } scanAst && HasXLinkPrefix(scanAst.ExtraAttributes)))
                        needsXLink = true;
                    for (int r = 0; !needsXLink && r < s.Representations.Count; r++)
                    {
                        DashRepresentation rep = s.Representations[r];
                        if (HasXLinkPrefix(rep.ExtraAttributes) || (rep.SegmentTemplate is { } scanRst && HasXLinkPrefix(scanRst.ExtraAttributes)))
                            needsXLink = true;
                    }
                }
            }
            if (needsXLink)
                writer.Attribute("xmlns:xlink", "http://www.w3.org/1999/xlink");

            writer.Attribute("type", mpd.Type);
            if (mpd.Profiles is not null) writer.Attribute("profiles", mpd.Profiles);
            if (mpd.MediaPresentationDuration is { } mpdDur) writer.Attribute("mediaPresentationDuration", mpdDur.ToIso8601String());
            if (mpd.MinimumUpdatePeriod is { } mup) writer.Attribute("minimumUpdatePeriod", mup.ToIso8601String());
            if (mpd.MinBufferTime is { } mbt) writer.Attribute("minBufferTime", mbt.ToIso8601String());
            if (mpd.TimeShiftBufferDepth is { } tsbd) writer.Attribute("timeShiftBufferDepth", tsbd.ToIso8601String());
            if (mpd.SuggestedPresentationDelay is { } spd) writer.Attribute("suggestedPresentationDelay", spd.ToIso8601String());
            if (mpd.AvailabilityStartTime is { } ast) writer.Attribute("availabilityStartTime", ast.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
            if (mpd.PublishTime is { } pt) writer.Attribute("publishTime", pt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
            WriteExtraAttributes(ref writer, mpd.ExtraAttributes);

            for (int i = 0; i < mpd.BaseUrls.Count; i++)
            {
                writer.StartElement("BaseURL");
                writer.Text(mpd.BaseUrls[i]);
                writer.EndElement();
            }

            for (int p = 0; p < mpd.Periods.Count; p++)
                WritePeriod(ref writer, mpd.Periods[p]);

            writer.EndElement();
            writer.Complete();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>Serializes <paramref name="mpd"/> to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(DashMpd mpd, DashLimits? limits = null)
    {
        using var buffer = new XmlPooledBufferWriter(initialCapacity: 1024, zeroBuffersOnDispose: true);
        Write(mpd, buffer, limits);
        return buffer.ToArray();
    }

    /// <summary>Serializes <paramref name="mpd"/> to a UTF-16 .NET string.</summary>
    public static string WriteToString(DashMpd mpd, DashLimits? limits = null)
    {
        using var buffer = new XmlPooledBufferWriter(initialCapacity: 1024, zeroBuffersOnDispose: true);
        Write(mpd, buffer, limits);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WritePeriod(ref Utf8XmlWriter writer, DashPeriod period)
    {
        writer.StartElement("Period");
        if (period.Id is not null) writer.Attribute("id", period.Id);
        if (period.Start is { } start) writer.Attribute("start", start.ToIso8601String());
        if (period.Duration is { } dur) writer.Attribute("duration", dur.ToIso8601String());
        if (period.XLinkHref is not null) writer.Attribute("xlink:href", period.XLinkHref);
        if (period.XLinkActuate is not null) writer.Attribute("xlink:actuate", period.XLinkActuate);
        WriteExtraAttributes(ref writer, period.ExtraAttributes);

        for (int i = 0; i < period.BaseUrls.Count; i++)
        {
            writer.StartElement("BaseURL");
            writer.Text(period.BaseUrls[i]);
            writer.EndElement();
        }

        for (int a = 0; a < period.AdaptationSets.Count; a++)
            WriteAdaptationSet(ref writer, period.AdaptationSets[a]);

        writer.EndElement();
    }

    private static void WriteAdaptationSet(ref Utf8XmlWriter writer, DashAdaptationSet set)
    {
        writer.StartElement("AdaptationSet");
        if (set.Id is not null) writer.Attribute("id", set.Id);
        if (set.MimeType is not null) writer.Attribute("mimeType", set.MimeType);
        if (set.ContentType is not null) writer.Attribute("contentType", set.ContentType);
        if (set.Lang is not null) writer.Attribute("lang", set.Lang);
        if (set.Codecs is not null) writer.Attribute("codecs", set.Codecs);
        if (set.SegmentAlignment is { } sa) writer.Attribute("segmentAlignment", sa ? "true" : "false");
        WriteExtraAttributes(ref writer, set.ExtraAttributes);

        if (set.SegmentTemplate is not null)
            WriteSegmentTemplate(ref writer, set.SegmentTemplate);

        for (int r = 0; r < set.Representations.Count; r++)
            WriteRepresentation(ref writer, set.Representations[r]);

        writer.EndElement();
    }

    private static void WriteRepresentation(ref Utf8XmlWriter writer, DashRepresentation rep)
    {
        writer.StartElement("Representation");
        if (rep.Id is not null) writer.Attribute("id", rep.Id);
        if (rep.Bandwidth is { } bw) writer.Attribute("bandwidth", bw.ToString(CultureInfo.InvariantCulture));
        if (rep.Width is { } w) writer.Attribute("width", w.ToString(CultureInfo.InvariantCulture));
        if (rep.Height is { } h) writer.Attribute("height", h.ToString(CultureInfo.InvariantCulture));
        if (rep.FrameRate is not null) writer.Attribute("frameRate", rep.FrameRate);
        if (rep.Codecs is not null) writer.Attribute("codecs", rep.Codecs);
        if (rep.MimeType is not null) writer.Attribute("mimeType", rep.MimeType);
        WriteExtraAttributes(ref writer, rep.ExtraAttributes);

        for (int i = 0; i < rep.BaseUrls.Count; i++)
        {
            writer.StartElement("BaseURL");
            writer.Text(rep.BaseUrls[i]);
            writer.EndElement();
        }

        if (rep.SegmentTemplate is not null)
            WriteSegmentTemplate(ref writer, rep.SegmentTemplate);

        writer.EndElement();
    }

    private static void WriteSegmentTemplate(ref Utf8XmlWriter writer, DashSegmentTemplate st)
    {
        writer.StartElement("SegmentTemplate");
        writer.Attribute("timescale", st.Timescale.ToString(CultureInfo.InvariantCulture));
        if (st.Duration is { } dur) writer.Attribute("duration", dur.ToString(CultureInfo.InvariantCulture));
        if (st.PresentationTimeOffset != 0) writer.Attribute("presentationTimeOffset", st.PresentationTimeOffset.ToString(CultureInfo.InvariantCulture));
        writer.Attribute("startNumber", st.StartNumber.ToString(CultureInfo.InvariantCulture));
        if (st.Media is not null) writer.Attribute("media", st.Media);
        if (st.Initialization is not null) writer.Attribute("initialization", st.Initialization);
        if (st.AvailabilityTimeOffset is { } ato) writer.Attribute("availabilityTimeOffset", ato.ToString(CultureInfo.InvariantCulture));
        if (st.AvailabilityTimeComplete is { } atc) writer.Attribute("availabilityTimeComplete", atc ? "true" : "false");
        WriteExtraAttributes(ref writer, st.ExtraAttributes);

        if (st.SegmentTimeline.Count > 0)
        {
            writer.StartElement("SegmentTimeline");
            for (int i = 0; i < st.SegmentTimeline.Count; i++)
            {
                DashSegmentTimelineEntry s = st.SegmentTimeline[i];
                writer.StartElement("S");
                if (s.StartTime is { } t) writer.Attribute("t", t.ToString(CultureInfo.InvariantCulture));
                writer.Attribute("d", s.Duration.ToString(CultureInfo.InvariantCulture));
                if (s.RepeatCount != 0) writer.Attribute("r", s.RepeatCount.ToString(CultureInfo.InvariantCulture));
                if (s.K is { } k) writer.Attribute("k", k.ToString(CultureInfo.InvariantCulture));
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static void WriteExtraAttributes(ref Utf8XmlWriter writer, IDictionary<string, string> extras)
    {
        foreach ((string k, string v) in extras)
            writer.Attribute(k, v);
    }

    private static bool HasXLinkPrefix(IDictionary<string, string> extras)
    {
        foreach (string key in extras.Keys)
        {
            if (key.StartsWith("xlink:", StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
