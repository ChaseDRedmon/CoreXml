using System.Globalization;
using System.Text;

namespace System.Text.Xml.Media.Dash;

/// <summary>DASH MPD Patch operation kind.</summary>
public enum DashPatchOperationKind
{
    /// <summary>Add a node or attribute (<c>&lt;add&gt;</c>).</summary>
    Add = 0,

    /// <summary>Replace a node or attribute value (<c>&lt;replace&gt;</c>).</summary>
    Replace = 1,

    /// <summary>Remove a node or attribute (<c>&lt;remove&gt;</c>).</summary>
    Remove = 2,
}

/// <summary>Single DASH MPD Patch operation (<c>add</c>, <c>replace</c>, or <c>remove</c>).</summary>
public sealed record DashPatchOperation(
    DashPatchOperationKind Kind,
    string Selector,
    string? Position = null,
    string? Type = null,
    string? Value = null,
    DashSegmentTimelineEntry? SegmentEntry = null);

/// <summary>Parsed DASH MPD Patch document (<c>&lt;Patch&gt;</c>).</summary>
public sealed class DashPatchDocument
{
    /// <summary>Gets the target MPD identifier, if declared.</summary>
    public string? MpdId { get; }

    /// <summary>Gets the expected original <c>publishTime</c>, if declared.</summary>
    public DateTimeOffset? OriginalPublishTime { get; }

    /// <summary>Gets the ordered patch operations.</summary>
    public IReadOnlyList<DashPatchOperation> Operations { get; }

    /// <summary>Initializes a new <see cref="DashPatchDocument"/>.</summary>
    public DashPatchDocument(string? mpdId, DateTimeOffset? originalPublishTime, IReadOnlyList<DashPatchOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        MpdId = mpdId;
        OriginalPublishTime = originalPublishTime;
        Operations = operations;
    }
}

/// <summary>
/// Bounded DASH MPD Patch (<c>urn:mpeg:dash:schema:mpd-patch:2020</c>) parser and applier
/// supporting low-latency live manifest updates (<c>@publishTime</c>, <c>@minimumUpdatePeriod</c>,
/// <c>SegmentTimeline/S</c>, and Period/AdaptationSet/Representation attribute mutations).
/// </summary>
public static class DashMpdPatcher
{
    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        SkipComments = true,
        SkipProcessingInstructions = true,
        SkipWhitespace = true,
        MaxDepth = 64,
        MaxAttributes = 64,
    };

    /// <summary>Parses a DASH MPD Patch document from UTF-8 XML bytes.</summary>
    public static DashPatchDocument ParsePatch(ReadOnlySpan<byte> patchUtf8, DashLimits? limits = null)
    {
        DashLimits opts = limits ?? DashLimits.Default;
        if (patchUtf8.Length > opts.MaxDocumentBytes)
            throw new DashException("DASH_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Patch size {patchUtf8.Length} exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));

        var reader = new Utf8XmlReader(patchUtf8, isFinalBlock: true, new Utf8XmlReaderState(s_readerOptions));
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            while (reader.Read() && reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (reader.TokenType != XmlTokenType.StartElement || !reader.LocalNameSpan.SequenceEqual("Patch"u8))
                throw new DashException("DASH_INVALID_PATCH_ROOT", "Expected root <Patch> element.");

            string? mpdId = null;
            DateTimeOffset? originalPublishTime = null;
            ns.PushScope();
            bool hasCurrent = reader.Read();
            while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> prefix = reader.PrefixSpan;
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> dp))
                    _ = ns.DeclareAttributeValue(dp, ref reader);
                else if (local.SequenceEqual("mpdId"u8))
                    mpdId = reader.GetString();
                else if (local.SequenceEqual("originalPublishTime"u8))
                {
                    string v = reader.GetString();
                    if (!DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
                        throw new DashException("DASH_INVALID_PATCH_ATTR", $"Invalid originalPublishTime '{v}'.");
                    originalPublishTime = dto;
                }
                hasCurrent = reader.Read();
            }

            var ops = new List<DashPatchOperation>();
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
                DashPatchOperationKind? kind = local.Length switch
                {
                    3 when local.SequenceEqual("add"u8) => DashPatchOperationKind.Add,
                    6 when local.SequenceEqual("remove"u8) => DashPatchOperationKind.Remove,
                    7 when local.SequenceEqual("replace"u8) => DashPatchOperationKind.Replace,
                    _ => null,
                };

                if (kind is null)
                    throw new DashException("DASH_INVALID_PATCH_OP", $"Unsupported patch element <{Encoding.UTF8.GetString(local)}>.");

                if (ops.Count >= opts.MaxPatchOperations)
                    throw new DashException("DASH_LIMIT_PATCH_OPS", string.Create(CultureInfo.InvariantCulture, $"Patch operation count exceeds MaxPatchOperations ({opts.MaxPatchOperations})."));

                string? sel = null;
                string? pos = null;
                string? type = null;
                hasCurrent = reader.Read();
                while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> al = reader.LocalNameSpan;
                    if (al.SequenceEqual("sel"u8)) sel = reader.GetString();
                    else if (al.SequenceEqual("pos"u8)) pos = reader.GetString();
                    else if (al.SequenceEqual("type"u8)) type = reader.GetString();
                    hasCurrent = reader.Read();
                }

                if (string.IsNullOrWhiteSpace(sel))
                    throw new DashException("DASH_INVALID_PATCH_OP", "Patch operation requires non-empty @sel attribute.");

                string? textValue = null;
                List<DashSegmentTimelineEntry>? segEntries = null;
                var sb = new StringBuilder();
                int depth = 1;
                while (depth > 0 && hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        if (reader.LocalNameSpan.SequenceEqual("S"u8))
                        {
                            long? t = null, d = null, k = null;
                            long r = 0;
                            hasCurrent = reader.Read();
                            while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
                            {
                                ReadOnlySpan<byte> sl = reader.LocalNameSpan;
                                if (sl.SequenceEqual("t"u8)) t = ParseLong(reader.GetString());
                                else if (sl.SequenceEqual("d"u8)) d = ParseLong(reader.GetString());
                                else if (sl.SequenceEqual("r"u8)) r = ParseLong(reader.GetString());
                                else if (sl.SequenceEqual("k"u8)) k = ParseLong(reader.GetString());
                                hasCurrent = reader.Read();
                            }
                            if (d is null)
                                throw new DashException("DASH_MISSING_DURATION", "Patch <S> entry requires @d.");
                            segEntries ??= [];
                            segEntries.Add(new DashSegmentTimelineEntry(t, d.Value, r, k));
                            depth++;
                            continue;
                        }
                        depth++;
                    }
                    else if (reader.TokenType == XmlTokenType.EndElement)
                    {
                        depth--;
                    }
                    else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                    {
                        sb.Append(reader.GetString());
                    }
                    hasCurrent = reader.Read();
                }

                if (sb.Length > 0)
                    textValue = sb.ToString();

                if (segEntries is { Count: > 0 })
                {
                    // Reverse for prepend/after so insertion order matches document order.
                    bool reverseOrder = string.Equals(pos, "prepend", StringComparison.Ordinal) || string.Equals(pos, "after", StringComparison.Ordinal);
                    for (int sIdx = 0; sIdx < segEntries.Count; sIdx++)
                    {
                        if (ops.Count >= opts.MaxPatchOperations)
                            throw new DashException("DASH_LIMIT_PATCH_OPS", string.Create(CultureInfo.InvariantCulture, $"Patch operation count exceeds MaxPatchOperations ({opts.MaxPatchOperations})."));
                        int srcIdx = reverseOrder ? segEntries.Count - 1 - sIdx : sIdx;
                        ops.Add(new DashPatchOperation(kind.Value, sel, pos, type, textValue, segEntries[srcIdx]));
                    }
                }
                else
                {
                    ops.Add(new DashPatchOperation(kind.Value, sel, pos, type, textValue, null));
                }
            }

            ns.PopScope();
            return new DashPatchDocument(mpdId, originalPublishTime, ops);
        }
        catch (XmlProcessingException ex)
        {
            throw new DashException("DASH_MALFORMED_XML", $"Malformed DASH MPD Patch XML: {ex.Message}", ex);
        }
    }

    /// <summary>Applies a parsed <see cref="DashPatchDocument"/> to <paramref name="mpd"/> and returns a patched copy.</summary>
    public static DashMpd ApplyPatch(DashMpd mpd, DashPatchDocument patch, DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(mpd);
        ArgumentNullException.ThrowIfNull(patch);
        DashLimits opts = limits ?? DashLimits.Default;

        if (patch.Operations.Count > opts.MaxPatchOperations)
            throw new DashException("DASH_LIMIT_PATCH_OPS", string.Create(CultureInfo.InvariantCulture, $"Patch operation count ({patch.Operations.Count}) exceeds MaxPatchOperations ({opts.MaxPatchOperations})."));

        if (patch.OriginalPublishTime is { } expected && (mpd.PublishTime is not { } actual || expected.ToUniversalTime() != actual.ToUniversalTime()))
            throw new DashException("DASH_PATCH_PUBLISH_TIME_MISMATCH", string.Create(CultureInfo.InvariantCulture, $"Patch originalPublishTime '{expected:O}' does not match MPD publishTime '{mpd.PublishTime:O}'."));

        DashMpd target = CloneMpd(mpd);
        for (int i = 0; i < patch.Operations.Count; i++)
            ApplyOperation(target, patch.Operations[i]);
        return target;
    }

    /// <summary>Parses an MPD and Patch from UTF-8 XML bytes, applies the patch, and returns the serialized updated MPD UTF-8 bytes.</summary>
    public static byte[] ApplyPatch(ReadOnlySpan<byte> mpdUtf8, ReadOnlySpan<byte> patchUtf8, DashLimits? limits = null)
    {
        DashMpd mpd = DashMpdReader.Read(mpdUtf8, limits);
        DashPatchDocument patch = ParsePatch(patchUtf8, limits);
        DashMpd patched = ApplyPatch(mpd, patch, limits);
        return DashMpdWriter.WriteToUtf8Bytes(patched, limits);
    }

    private static void ApplyOperation(DashMpd mpd, DashPatchOperation op)
    {
        string sel = op.Selector.Trim();
        if (!sel.StartsWith("/MPD", StringComparison.Ordinal) || (sel.Length > 4 && sel[4] != '/'))
            throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported patch selector '{sel}'.");

        string rest = sel[4..];
        if (rest.StartsWith("/@", StringComparison.Ordinal))
        {
            ApplyMpdAttribute(mpd, rest[2..], op);
            return;
        }

        if (rest.Length > 1 && rest[0] == '/')
        {
            string afterPeriod = ParseStep(rest[1..], out string periodName, out string? periodId, out int? periodIdx);
            if (!string.Equals(periodName, "Period", StringComparison.Ordinal))
                throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported patch selector '{sel}'.");

            DashPeriod? period = FindPeriod(mpd.Periods, periodId, periodIdx);
            if (period is null)
                throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", $"Patch target Period not found for '{sel}'.");

            if (afterPeriod.StartsWith("/@", StringComparison.Ordinal))
            {
                ApplyPeriodAttribute(period, afterPeriod[2..], op);
                return;
            }

            if (afterPeriod.Length == 0 && op.Kind == DashPatchOperationKind.Remove)
            {
                mpd.Periods.Remove(period);
                return;
            }

            if (afterPeriod.Length > 1 && afterPeriod[0] == '/')
            {
                string afterSet = ParseStep(afterPeriod[1..], out string setName, out string? setId, out int? setIdx);
                if (!string.Equals(setName, "AdaptationSet", StringComparison.Ordinal))
                    throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported patch selector '{sel}'.");

                DashAdaptationSet? set = FindAdaptationSet(period.AdaptationSets, setId, setIdx);
                if (set is null)
                    throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", $"Patch target AdaptationSet not found for '{sel}'.");

                if (afterSet.StartsWith("/SegmentTemplate/SegmentTimeline", StringComparison.Ordinal) &&
                    (afterSet.Length == "/SegmentTemplate/SegmentTimeline".Length || afterSet["/SegmentTemplate/SegmentTimeline".Length] == '/'))
                {
                    DashSegmentTemplate st = set.SegmentTemplate ?? throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", "AdaptationSet has no SegmentTemplate.");
                    ApplyTimelineOp(st.SegmentTimeline, afterSet["/SegmentTemplate/SegmentTimeline".Length..], op);
                    return;
                }

                if (afterSet.Length > 1 && afterSet[0] == '/')
                {
                    string afterRep = ParseStep(afterSet[1..], out string repName, out string? repId, out int? repIdx);
                    if (!string.Equals(repName, "Representation", StringComparison.Ordinal))
                        throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported patch selector '{sel}'.");

                    DashRepresentation? rep = FindRepresentation(set.Representations, repId, repIdx);
                    if (rep is null)
                        throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", $"Patch target Representation not found for '{sel}'.");

                    if (afterRep.StartsWith("/@", StringComparison.Ordinal))
                    {
                        ApplyRepresentationAttribute(rep, afterRep[2..], op);
                        return;
                    }

                    if (afterRep.StartsWith("/SegmentTemplate/SegmentTimeline", StringComparison.Ordinal) &&
                        (afterRep.Length == "/SegmentTemplate/SegmentTimeline".Length || afterRep["/SegmentTemplate/SegmentTimeline".Length] == '/'))
                    {
                        DashSegmentTemplate st = rep.SegmentTemplate ?? throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", "Representation has no SegmentTemplate.");
                        ApplyTimelineOp(st.SegmentTimeline, afterRep["/SegmentTemplate/SegmentTimeline".Length..], op);
                        return;
                    }
                }
            }
        }

        throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported patch selector '{sel}'.");
    }

    private static void ApplyTimelineOp(IList<DashSegmentTimelineEntry> timeline, string tail, DashPatchOperation op)
    {
        if (tail.Length == 0 && op.Kind == DashPatchOperationKind.Add && op.SegmentEntry is not null)
        {
            if (string.Equals(op.Position, "prepend", StringComparison.Ordinal))
                timeline.Insert(0, op.SegmentEntry);
            else
                timeline.Add(op.SegmentEntry);
            return;
        }

        if (tail.StartsWith("/S[", StringComparison.Ordinal) && tail[^1] == ']')
        {
            string idxText = tail[3..^1];
            if (!int.TryParse(idxText, NumberStyles.None, CultureInfo.InvariantCulture, out int oneBased) || oneBased < 1 || oneBased > timeline.Count)
                throw new DashException("DASH_PATCH_TARGET_NOT_FOUND", $"SegmentTimeline index '{idxText}' out of range.");

            int idx = oneBased - 1;
            switch (op.Kind)
            {
                case DashPatchOperationKind.Remove:
                    timeline.RemoveAt(idx);
                    return;
                case DashPatchOperationKind.Replace when op.SegmentEntry is not null:
                    timeline[idx] = op.SegmentEntry;
                    return;
                case DashPatchOperationKind.Add when op.SegmentEntry is not null:
                    int insertIdx = string.Equals(op.Position, "before", StringComparison.Ordinal) ? idx : idx + 1;
                    timeline.Insert(insertIdx, op.SegmentEntry);
                    return;
            }
        }

        throw new DashException("DASH_PATCH_SELECTOR_UNSUPPORTED", $"Unsupported SegmentTimeline patch tail '{tail}'.");
    }

    private static void ApplyMpdAttribute(DashMpd mpd, string attr, DashPatchOperation op)
    {
        if (op.Kind == DashPatchOperationKind.Remove)
        {
            switch (attr)
            {
                case "publishTime": mpd.PublishTime = null; break;
                case "minimumUpdatePeriod": mpd.MinimumUpdatePeriod = null; break;
                case "mediaPresentationDuration": mpd.MediaPresentationDuration = null; break;
                default: mpd.ExtraAttributes.Remove(attr); break;
            }
            return;
        }

        string val = op.Value ?? throw new DashException("DASH_PATCH_MISSING_VALUE", $"Patch operation for @{attr} requires a value.");
        switch (attr)
        {
            case "publishTime":
                if (!DateTimeOffset.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
                    throw new DashException("DASH_INVALID_PATCH_ATTR", $"Invalid publishTime '{val}'.");
                mpd.PublishTime = dto;
                break;
            case "minimumUpdatePeriod":
                mpd.MinimumUpdatePeriod = DashDuration.Parse(val);
                break;
            case "mediaPresentationDuration":
                mpd.MediaPresentationDuration = DashDuration.Parse(val);
                break;
            case "type":
                mpd.Type = val;
                break;
            default:
                mpd.ExtraAttributes[attr] = val;
                break;
        }
    }

    private static void ApplyPeriodAttribute(DashPeriod period, string attr, DashPatchOperation op)
    {
        if (op.Kind == DashPatchOperationKind.Remove)
        {
            if (string.Equals(attr, "duration", StringComparison.Ordinal)) period.Duration = null;
            else if (string.Equals(attr, "start", StringComparison.Ordinal)) period.Start = null;
            else period.ExtraAttributes.Remove(attr);
            return;
        }
        string val = op.Value ?? throw new DashException("DASH_PATCH_MISSING_VALUE", $"Patch operation for @{attr} requires a value.");
        if (string.Equals(attr, "duration", StringComparison.Ordinal)) period.Duration = DashDuration.Parse(val);
        else if (string.Equals(attr, "start", StringComparison.Ordinal)) period.Start = DashDuration.Parse(val);
        else period.ExtraAttributes[attr] = val;
    }

    private static void ApplyRepresentationAttribute(DashRepresentation rep, string attr, DashPatchOperation op)
    {
        if (op.Kind == DashPatchOperationKind.Remove)
        {
            if (string.Equals(attr, "bandwidth", StringComparison.Ordinal)) rep.Bandwidth = null;
            else rep.ExtraAttributes.Remove(attr);
            return;
        }
        string val = op.Value ?? throw new DashException("DASH_PATCH_MISSING_VALUE", $"Patch operation for @{attr} requires a value.");
        if (string.Equals(attr, "bandwidth", StringComparison.Ordinal)) rep.Bandwidth = ParseLong(val);
        else rep.ExtraAttributes[attr] = val;
    }

    private static string ParseStep(string stepAndRest, out string elementName, out string? id, out int? oneBasedIndex)
    {
        id = null;
        oneBasedIndex = null;
        int nextSlash = stepAndRest.IndexOf('/', StringComparison.Ordinal);
        string step = nextSlash >= 0 ? stepAndRest[..nextSlash] : stepAndRest;
        string rest = nextSlash >= 0 ? stepAndRest[nextSlash..] : string.Empty;

        int bracket = step.IndexOf('[', StringComparison.Ordinal);
        elementName = bracket >= 0 ? step[..bracket] : step;
        if (bracket >= 0 && step.Length > bracket + 1 && step[^1] == ']')
        {
            string pred = step[(bracket + 1)..^1];
            if (pred.Length >= 6 && pred.StartsWith("@id='", StringComparison.Ordinal) && pred[^1] == '\'')
                id = pred[5..^1];
            else if (pred.Length >= 6 && pred.StartsWith("@id=\"", StringComparison.Ordinal) && pred[^1] == '"')
                id = pred[5..^1];
            else if (int.TryParse(pred, NumberStyles.None, CultureInfo.InvariantCulture, out int idx))
                oneBasedIndex = idx;
        }
        return rest;
    }

    private static DashPeriod? FindPeriod(IList<DashPeriod> list, string? id, int? oneBased)
    {
        if (id is not null)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Id, id, StringComparison.Ordinal)) return list[i];
            return null;
        }
        if (oneBased is { } idx && idx >= 1 && idx <= list.Count) return list[idx - 1];
        return list.Count > 0 ? list[0] : null;
    }

    private static DashAdaptationSet? FindAdaptationSet(IList<DashAdaptationSet> list, string? id, int? oneBased)
    {
        if (id is not null)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Id, id, StringComparison.Ordinal)) return list[i];
            return null;
        }
        if (oneBased is { } idx && idx >= 1 && idx <= list.Count) return list[idx - 1];
        return list.Count > 0 ? list[0] : null;
    }

    private static DashRepresentation? FindRepresentation(IList<DashRepresentation> list, string? id, int? oneBased)
    {
        if (id is not null)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Id, id, StringComparison.Ordinal)) return list[i];
            return null;
        }
        if (oneBased is { } idx && idx >= 1 && idx <= list.Count) return list[idx - 1];
        return list.Count > 0 ? list[0] : null;
    }

    private static List<TOut> CloneList<TIn, TOut>(IList<TIn> src, Func<TIn, TOut> map)
    {
        var result = new List<TOut>(src.Count);
        for (int i = 0; i < src.Count; i++)
            result.Add(map(src[i]));
        return result;
    }

    private static DashMpd CloneMpd(DashMpd src) => new()
    {
        NamespaceUri = src.NamespaceUri,
        Type = src.Type,
        Profiles = src.Profiles,
        MediaPresentationDuration = src.MediaPresentationDuration,
        MinimumUpdatePeriod = src.MinimumUpdatePeriod,
        MinBufferTime = src.MinBufferTime,
        TimeShiftBufferDepth = src.TimeShiftBufferDepth,
        SuggestedPresentationDelay = src.SuggestedPresentationDelay,
        AvailabilityStartTime = src.AvailabilityStartTime,
        PublishTime = src.PublishTime,
        BaseUrls = [.. src.BaseUrls],
        ExtraAttributes = new Dictionary<string, string>(src.ExtraAttributes, StringComparer.Ordinal),
        Periods = CloneList(src.Periods, ClonePeriod),
    };

    private static DashPeriod ClonePeriod(DashPeriod p) => new()
    {
        Id = p.Id,
        Start = p.Start,
        Duration = p.Duration,
        XLinkHref = p.XLinkHref,
        XLinkActuate = p.XLinkActuate,
        BaseUrls = [.. p.BaseUrls],
        ExtraAttributes = new Dictionary<string, string>(p.ExtraAttributes, StringComparer.Ordinal),
        AdaptationSets = CloneList(p.AdaptationSets, CloneAdaptationSet),
    };

    private static DashAdaptationSet CloneAdaptationSet(DashAdaptationSet a) => new()
    {
        Id = a.Id,
        MimeType = a.MimeType,
        ContentType = a.ContentType,
        Lang = a.Lang,
        Codecs = a.Codecs,
        SegmentAlignment = a.SegmentAlignment,
        SegmentTemplate = a.SegmentTemplate is not null ? CloneTemplate(a.SegmentTemplate) : null,
        ExtraAttributes = new Dictionary<string, string>(a.ExtraAttributes, StringComparer.Ordinal),
        Representations = CloneList(a.Representations, CloneRepresentation),
    };

    private static DashRepresentation CloneRepresentation(DashRepresentation r) => new()
    {
        Id = r.Id,
        Bandwidth = r.Bandwidth,
        Width = r.Width,
        Height = r.Height,
        FrameRate = r.FrameRate,
        Codecs = r.Codecs,
        MimeType = r.MimeType,
        BaseUrls = [.. r.BaseUrls],
        SegmentTemplate = r.SegmentTemplate is not null ? CloneTemplate(r.SegmentTemplate) : null,
        ExtraAttributes = new Dictionary<string, string>(r.ExtraAttributes, StringComparer.Ordinal),
    };

    private static DashSegmentTemplate CloneTemplate(DashSegmentTemplate st) => new()
    {
        Timescale = st.Timescale,
        Duration = st.Duration,
        PresentationTimeOffset = st.PresentationTimeOffset,
        StartNumber = st.StartNumber,
        Media = st.Media,
        Initialization = st.Initialization,
        AvailabilityTimeOffset = st.AvailabilityTimeOffset,
        AvailabilityTimeComplete = st.AvailabilityTimeComplete,
        SegmentTimeline = [.. st.SegmentTimeline],
        ExtraAttributes = new Dictionary<string, string>(st.ExtraAttributes, StringComparer.Ordinal),
    };

    private static long ParseLong(string value)
    {
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long res))
            throw new DashException("DASH_INVALID_PATCH_ATTR", $"Invalid integer '{value}' in patch <S>.");
        return res;
    }
}
