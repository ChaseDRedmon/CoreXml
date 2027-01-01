using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.Media.TimedText;

/// <summary>
/// Streaming UTF-8 TTML document parser and model preserving <c>xml:space</c> semantics
/// and cascading <c>tts:*</c> styles across regions, containers, cues, and inline spans.
/// </summary>
public sealed class TtmlDocument
{
    /// <summary>Primary W3C TTML namespace URI.</summary>
    public const string TtmlNamespace = "http://www.w3.org/ns/ttml";

    /// <summary>Legacy W3C TTML (TTAF1) namespace URI.</summary>
    public const string LegacyTtmlNamespace = "http://www.w3.org/2006/10/ttaf1";

    /// <summary>TTML Parameter namespace URI (<c>ttp:</c>).</summary>
    public const string ParameterNamespace = "http://www.w3.org/ns/ttml#parameter";

    /// <summary>TTML Styling namespace URI (<c>tts:</c>).</summary>
    public const string StylingNamespace = "http://www.w3.org/ns/ttml#styling";

    /// <summary>TTML Metadata namespace URI (<c>ttm:</c>).</summary>
    public const string MetadataNamespace = "http://www.w3.org/ns/ttml#metadata";

    /// <summary>IMSC Parameter namespace URI (<c>ittp:</c>).</summary>
    public const string ImscParameterNamespace = "http://www.w3.org/ns/ttml/profile/imsc1#parameter";

    /// <summary>IMSC Styling namespace URI (<c>itts:</c>).</summary>
    public const string ImscStylingNamespace = "http://www.w3.org/ns/ttml/profile/imsc1#styling";

    /// <summary>EBU-TT Metadata namespace URI (<c>ebuttm:</c>).</summary>
    public const string EbuTtmNamespace = "urn:ebu:tt:metadata";

    /// <summary>EBU-TT Styling namespace URI (<c>ebutts:</c>).</summary>
    public const string EbuTtsNamespace = "urn:ebu:tt:style";

    /// <summary>SMPTE-TT 2010 namespace URI (<c>smpte:</c>). Reaffirmation year suffix unverified against licensed spec.</summary>
    public const string SmpteTt2010Namespace = "http://www.smpte-ra.org/schemas/2052-1/2010/smpte-tt";

    /// <summary>SMPTE-TT 2013 namespace URI (<c>smpte:</c>). Reaffirmation year suffix unverified against licensed spec.</summary>
    public const string SmpteTt2013Namespace = "http://www.smpte-ra.org/schemas/2052-1/2013/smpte-tt";

    private static readonly IReadOnlyDictionary<string, string> EmptyStyles = FrozenDictionary<string, string>.Empty;

    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        SkipComments = true,
        SkipProcessingInstructions = true,
        SkipWhitespace = false,
        MaxDepth = 128,
        MaxAttributes = 256,
    };

    /// <summary>Gets the root TTML namespace URI.</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the root <c>xml:lang</c> attribute, if present.</summary>
    public string? Language { get; }

    /// <summary>Gets the declared <c>ttp:profile</c> or <c>ittp:profile</c> URI, if present.</summary>
    public string? Profile { get; }

    /// <summary>Gets the declared <c>ttp:cellResolution</c>, if present.</summary>
    public string? CellResolution { get; }

    /// <summary>Gets the exact rational timing context derived from root <c>ttp:*</c> attributes.</summary>
    public TtmlTimecodeContext TimecodeContext { get; }

    /// <summary>Gets whether the root element specifies <c>xml:space="preserve"</c>.</summary>
    public bool PreserveSpaceDefault { get; }

    /// <summary>Gets the parsed <c>&lt;style&gt;</c> definitions keyed by <c>xml:id</c>.</summary>
    public IReadOnlyDictionary<string, TtmlStyle> Styles { get; }

    /// <summary>Gets the parsed <c>&lt;region&gt;</c> definitions keyed by <c>xml:id</c>.</summary>
    public IReadOnlyDictionary<string, TtmlRegion> Regions { get; }

    /// <summary>Gets the parsed timed text cues (<c>&lt;p&gt;</c> elements).</summary>
    public IReadOnlyList<TtmlCue> Cues { get; }

    /// <summary>Gets external font references detected during parsing (never fetched).</summary>
    public IReadOnlyList<string> ExternalFontReferences { get; }

    /// <summary>Gets whether the document contains any <c>&lt;smpte:image&gt;</c> or <c>smpte:backgroundImage</c> usage.</summary>
    public bool UsesSmpteImages { get; }

    /// <summary>Gets whether the document explicitly declared <c>ttp:timeBase</c>.</summary>
    internal bool HasExplicitTimebase { get; }

    /// <summary>Gets whether the document explicitly declared <c>ttp:dropMode</c>.</summary>
    internal bool HasExplicitDropMode { get; }

    /// <summary>Gets whether the document explicitly declared <c>ttp:tickRate</c>.</summary>
    internal bool HasExplicitTickRate { get; }

    /// <summary>Gets the maximum nesting depth of <c>&lt;div&gt;</c> elements.</summary>
    internal int MaxDivDepth { get; }

    /// <summary>Gets whether any cue had an explicit <c>begin</c> or <c>end</c> attribute missing.</summary>
    internal IReadOnlyList<string> MissingCueTimingLocations { get; }

    /// <summary>Gets cues that lacked an explicit <c>end</c> attribute (even if <c>dur</c> was supplied).</summary>
    internal IReadOnlyList<string> CuesMissingExplicitEnd { get; }

    /// <summary>Gets cues that specified a <c>dur</c> attribute.</summary>
    internal IReadOnlyList<string> CuesWithDur { get; }

    /// <summary>Gets unresolved style or region references discovered during parsing.</summary>
    internal IReadOnlyList<string> UnresolvedReferences { get; }

    /// <summary>Gets whether any cue contained non-whitespace text content.</summary>
    internal bool HasTextCueContent { get; }

    /// <summary>Gets whether any <c>&lt;font&gt;</c> element appeared in the document.</summary>
    internal bool HasFontElement { get; }

    /// <summary>Gets whether any IMSC 1.2 feature attribute appeared (e.g. <c>tts:ruby</c>, <c>tts:textCombine</c>).</summary>
    internal bool UsesImsc12Features { get; }

    /// <summary>Gets whether <c>smpte:backgroundImage</c> appeared on a region or element.</summary>
    internal bool HasBackgroundImage { get; }

    /// <summary>Gets whether any cue had an invalid time order (<c>end &lt;= begin</c>).</summary>
    internal IReadOnlyList<string> InvalidCueRanges { get; }

    private TtmlDocument(
        string namespaceUri,
        string? language,
        string? profile,
        string? cellResolution,
        TtmlTimecodeContext timecodeContext,
        bool preserveSpaceDefault,
        IReadOnlyDictionary<string, TtmlStyle> styles,
        IReadOnlyDictionary<string, TtmlRegion> regions,
        IReadOnlyList<TtmlCue> cues,
        IReadOnlyList<string> externalFontReferences,
        bool usesSmpteImages,
        bool hasExplicitTimebase,
        bool hasExplicitDropMode,
        bool hasExplicitTickRate,
        int maxDivDepth,
        IReadOnlyList<string> missingCueTimingLocations,
        IReadOnlyList<string> cuesMissingExplicitEnd,
        IReadOnlyList<string> cuesWithDur,
        IReadOnlyList<string> unresolvedReferences,
        bool hasTextCueContent,
        bool hasFontElement,
        bool usesImsc12Features,
        bool hasBackgroundImage,
        IReadOnlyList<string> invalidCueRanges)
    {
        NamespaceUri = namespaceUri;
        Language = language;
        Profile = profile;
        CellResolution = cellResolution;
        TimecodeContext = timecodeContext;
        PreserveSpaceDefault = preserveSpaceDefault;
        Styles = styles;
        Regions = regions;
        Cues = cues;
        ExternalFontReferences = externalFontReferences;
        UsesSmpteImages = usesSmpteImages;
        HasExplicitTimebase = hasExplicitTimebase;
        HasExplicitDropMode = hasExplicitDropMode;
        HasExplicitTickRate = hasExplicitTickRate;
        MaxDivDepth = maxDivDepth;
        MissingCueTimingLocations = missingCueTimingLocations;
        CuesMissingExplicitEnd = cuesMissingExplicitEnd;
        CuesWithDur = cuesWithDur;
        UnresolvedReferences = unresolvedReferences;
        HasTextCueContent = hasTextCueContent;
        HasFontElement = hasFontElement;
        UsesImsc12Features = usesImsc12Features;
        HasBackgroundImage = hasBackgroundImage;
        InvalidCueRanges = invalidCueRanges;
    }

    /// <summary>Parses a TTML document from UTF-8 XML bytes using streaming <see cref="Utf8XmlReader"/>.</summary>
    public static TtmlDocument Parse(ReadOnlySpan<byte> utf8Xml, TtmlOptions? options = null)
    {
        TtmlOptions opts = options ?? TtmlOptions.Default;
        ValidateOptions(opts);
        if (utf8Xml.Length > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"TTML document length {utf8Xml.Length} exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));

        return ParseInternal(utf8Xml, opts, out _, out _);
    }

    /// <summary>Parses a TTML document from a .NET string.</summary>
    public static TtmlDocument Parse(string xml, TtmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        TtmlOptions opts = options ?? TtmlOptions.Default;
        ValidateOptions(opts);
        if (xml.Length > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"TTML document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"TTML document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        if (exactBytes <= 4096)
        {
            StackBuffer4096<byte> stackStorage = default;
            try
            {
                Span<byte> stack = stackStorage.AsSpan(exactBytes);
                if (Utf8.FromUtf16(xml.AsSpan(), stack, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                    throw new TtmlFormatException("TTML_MALFORMED_XML", "Malformed TTML XML: Invalid UTF-16 surrogate in XML input.");
                return Parse(stack[..len], opts);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(stackStorage.AsSpan());
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(exactBytes);
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new TtmlFormatException("TTML_MALFORMED_XML", "Malformed TTML XML: Invalid UTF-16 surrogate in XML input.");
            return Parse(rented.AsSpan(0, len), opts);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Parses a TTML document from a bounded UTF-8 <see cref="Stream"/>.</summary>
    public static TtmlDocument Parse(Stream utf8Xml, TtmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        TtmlOptions opts = options ?? TtmlOptions.Default;
        ValidateOptions(opts);
        using var buffer = new XmlPooledBufferWriter(initialCapacity: 4096, zeroBuffersOnDispose: true, maxBytes: opts.MaxDocumentBytes);
        if (!buffer.TryReadFrom(utf8Xml))
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"TTML stream exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        return ParseInternal(buffer.WrittenSpan, opts, out _, out _);
    }

    /// <summary>Writes this TTML document as canonical UTF-8 XML using <see cref="Utf8XmlWriter"/>.</summary>
    public void WriteUtf8(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var writer = new Utf8XmlWriter(destination, maxDepth: 64, maxNameLength: 256, maxAttributes: 128, maxDocumentBytes: 64 * 1024 * 1024, namespaceMode: true, lexicalMode: true);
        writer.XmlDeclaration(includeEncoding: true, standalone: null);
        writer.StartElement("tt");
        writer.Attribute("xmlns", NamespaceUri);
        writer.Attribute("xmlns:tts", StylingNamespace);
        writer.Attribute("xmlns:ttp", ParameterNamespace);
        writer.Attribute("xmlns:ttm", MetadataNamespace);
        if (!string.IsNullOrEmpty(Language))
            writer.Attribute("xml:lang", Language);
        if (PreserveSpaceDefault)
            writer.Attribute("xml:space", "preserve");
        writer.Attribute("ttp:timeBase", TimecodeContext.Timebase switch
        {
            TtmlTimebase.Smpte => "smpte",
            TtmlTimebase.Clock => "clock",
            _ => "media",
        });
        if (!string.IsNullOrEmpty(Profile))
            writer.Attribute("ttp:profile", Profile);
        if (!string.IsNullOrEmpty(CellResolution))
            writer.Attribute("ttp:cellResolution", CellResolution);
        if (TimecodeContext.Timebase == TtmlTimebase.Smpte || TimecodeContext.FrameRate != 30)
            writer.Attribute("ttp:frameRate", TimecodeContext.FrameRate.ToString(CultureInfo.InvariantCulture));
        if (TimecodeContext.FrameRateMultiplierNumerator != 1 || TimecodeContext.FrameRateMultiplierDenominator != 1)
            writer.Attribute("ttp:frameRateMultiplier", string.Create(CultureInfo.InvariantCulture, $"{TimecodeContext.FrameRateMultiplierNumerator} {TimecodeContext.FrameRateMultiplierDenominator}"));
        if (TimecodeContext.TickRate != 1)
            writer.Attribute("ttp:tickRate", TimecodeContext.TickRate.ToString(CultureInfo.InvariantCulture));
        if (TimecodeContext.DropMode != TtmlDropMode.NonDrop)
        {
            writer.Attribute("ttp:dropMode", TimecodeContext.DropMode == TtmlDropMode.DropNtsc ? "dropNTSC" : "dropPAL");
        }

        if (Styles.Count > 0 || Regions.Count > 0)
        {
            writer.StartElement("head");
            if (Styles.Count > 0)
            {
                writer.StartElement("styling");
                foreach (TtmlStyle style in Styles.Values)
                {
                    writer.StartElement("style");
                    writer.Attribute("xml:id", style.Id);
                    if (style.ReferencedStyleIds.Count > 0)
                        writer.Attribute("style", string.Join(' ', style.ReferencedStyleIds));
                    foreach ((string k, string v) in style.Properties)
                        writer.Attribute($"tts:{k}", v);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            if (Regions.Count > 0)
            {
                writer.StartElement("layout");
                foreach (TtmlRegion region in Regions.Values)
                {
                    writer.StartElement("region");
                    writer.Attribute("xml:id", region.Id);
                    if (region.ReferencedStyleIds.Count > 0)
                        writer.Attribute("style", string.Join(' ', region.ReferencedStyleIds));
                    foreach ((string k, string v) in region.Properties)
                        writer.Attribute($"tts:{k}", v);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.StartElement("body");
        writer.StartElement("div");
        for (int i = 0; i < Cues.Count; i++)
        {
            TtmlCue cue = Cues[i];
            writer.StartElement("p");
            if (!string.IsNullOrEmpty(cue.Id))
                writer.Attribute("xml:id", cue.Id);
            if (!string.IsNullOrEmpty(cue.RegionId))
                writer.Attribute("region", cue.RegionId);
            if (!string.IsNullOrEmpty(cue.StyleId))
                writer.Attribute("style", cue.StyleId);
            if (cue.PreserveSpace != PreserveSpaceDefault)
                writer.Attribute("xml:space", cue.PreserveSpace ? "preserve" : "default");
            writer.Attribute("begin", cue.Begin.FormatOffsetSeconds());
            writer.Attribute("end", cue.End.FormatOffsetSeconds());
            if (cue.Spans.Count > 0)
            {
                for (int s = 0; s < cue.Spans.Count; s++)
                {
                    TtmlSpan span = cue.Spans[s];
                    if (span.ComputedStyles.Count > 0 || span.PreserveSpace != cue.PreserveSpace)
                    {
                        writer.StartElement("span");
                        if (span.PreserveSpace != cue.PreserveSpace)
                            writer.Attribute("xml:space", span.PreserveSpace ? "preserve" : "default");
                        foreach ((string k, string v) in span.ComputedStyles)
                            writer.Attribute($"tts:{k}", v);
                        writer.Text(span.Text);
                        writer.EndElement();
                    }
                    else
                    {
                        writer.Text(span.Text);
                    }
                }
            }
            else
            {
                writer.Text(cue.Text);
            }
            writer.EndElement();
        }
        writer.EndElement();
        writer.EndElement();
        writer.EndElement();
        writer.Complete();
    }

    internal static TtmlDocument ParseInternal(
        ReadOnlySpan<byte> utf8Xml,
        TtmlOptions options,
        out List<SmpteImage>? smpteImages,
        out int totalImageBytes,
        bool decodeSmpteImages = false)
    {
        smpteImages = decodeSmpteImages ? [] : null;
        totalImageBytes = 0;

        var readerOptions = s_readerOptions with
        {
            MaxDepth = Math.Max(1, options.MaxDepth),
            MaxAttributes = Math.Max(1, options.MaxAttributesPerElement),
        };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            while (reader.Read() && reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (reader.TokenType != XmlTokenType.StartElement)
                throw new TtmlFormatException("TTML_MISSING_ROOT", "TTML document does not contain a root <tt> element.");

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ReadOnlySpan<byte> rootLocal = reader.LocalNameSpan;
            if (!rootLocal.SequenceEqual("tt"u8))
                throw new TtmlFormatException("TTML_INVALID_ROOT", "Expected root element <tt>.");

            var attrBag = new AttributeBag(options.MaxAttributesPerElement);
            ns.PushScope();
            bool hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);

            string rootNs = LookupNamespaceString(ns, rootPrefix);
            if (!string.Equals(rootNs, TtmlNamespace, StringComparison.Ordinal) &&
                !string.Equals(rootNs, LegacyTtmlNamespace, StringComparison.Ordinal) &&
                rootNs.Length != 0)
            {
                throw new TtmlFormatException("TTML_INVALID_NAMESPACE", "Unexpected TTML root namespace.");
            }

            if (rootNs.Length == 0)
                rootNs = TtmlNamespace;

            string? lang = attrBag.XmlLang;
            string? profile = attrBag.Profile;
            string? cellResolution = attrBag.CellResolution;
            bool preserveDefault = string.Equals(attrBag.XmlSpace, "preserve", StringComparison.Ordinal);

            TtmlTimecodeContext ctx = BuildTimecodeContext(in attrBag, out bool hasExplicitTimebase, out bool hasExplicitDropMode, out bool hasExplicitTickRate);

            var rawStyles = new Dictionary<string, TtmlStyle>(StringComparer.Ordinal);
            var rawRegions = new Dictionary<string, TtmlRegion>(StringComparer.Ordinal);
            var resolvedStyles = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
            var resolvedRegions = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
            var cues = new List<TtmlCue>();
            var externalFonts = new List<string>();
            var missingCueTiming = new List<string>();
            var cuesMissingExplicitEnd = new List<string>();
            var cuesWithDur = new List<string>();
            var unresolvedRefs = new List<string>();
            var invalidRanges = new List<string>();
            var textBuffer = new StringBuilder(128);
            var spanBuffer = new StringBuilder(64);
            var state = new ParseState(
                ctx,
                options,
                rawStyles,
                rawRegions,
                resolvedStyles,
                resolvedRegions,
                cues,
                externalFonts,
                missingCueTiming,
                cuesMissingExplicitEnd,
                cuesWithDur,
                unresolvedRefs,
                invalidRanges,
                textBuffer,
                spanBuffer,
                smpteImages,
                decodeSmpteImages);

            TrackGlobalAttrFlags(in attrBag, ref state);

            // Walk root children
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
                ReadOnlySpan<byte> prefix = reader.PrefixSpan;
                ns.PushScope();
                hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                TrackGlobalAttrFlags(in attrBag, ref state);

                if (local.SequenceEqual("head"u8) && IsTtmlNs(ns, prefix))
                {
                    ParseHead(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
                }
                else if (local.SequenceEqual("body"u8) && IsTtmlNs(ns, prefix))
                {
                    ResolveStylesAndRegions(ref state);
                    IReadOnlyDictionary<string, string> bodyStyle = CombineStyles(EmptyStyles, attrBag.StyleIds, attrBag.TtsStyles, ref state);
                    bool bodySpace = ResolvePreserveSpace(attrBag.XmlSpace, preserveDefault);
                    TtmlTimecode bodyBegin = TryParseBegin(attrBag.Begin, TtmlTimecode.Zero, ctx);
                    ValidateOptionalTiming(attrBag.End, ctx);
                    ValidateOptionalTiming(attrBag.Dur, ctx);
                    ParseBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state, bodyStyle, bodySpace, bodyBegin);
                }
                else
                {
                    SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
                }

                ns.PopScope();
            }

            ns.PopScope();
            totalImageBytes = state.TotalImageBytes;

            return new TtmlDocument(
                rootNs,
                lang,
                profile,
                cellResolution,
                ctx,
                preserveDefault,
                rawStyles,
                rawRegions,
                cues,
                externalFonts,
                state.UsesSmpteImages,
                hasExplicitTimebase,
                hasExplicitDropMode,
                hasExplicitTickRate,
                state.MaxDivDepth,
                missingCueTiming,
                cuesMissingExplicitEnd,
                cuesWithDur,
                unresolvedRefs,
                state.HasTextCueContent,
                state.HasFontElement,
                state.UsesImsc12Features,
                state.HasBackgroundImage,
                invalidRanges);
        }
        catch (TtmlFormatException)
        {
            throw;
        }
        catch (OverflowException)
        {
            throw new TtmlFormatException("TTML_NUMERIC_OVERFLOW", "Numeric or timecode overflow while parsing TTML document.");
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new TtmlFormatException("TTML_MALFORMED_XML", "Malformed TTML XML.");
        }
    }

    private static void ParseHead(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state)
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
            ReadOnlySpan<byte> prefix = reader.PrefixSpan;
            bool isSmpteImage = local.SequenceEqual("image"u8) && IsSmpteNs(ns, prefix);

            ns.PushScope();
            hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
            TrackGlobalAttrFlags(in attrBag, ref state);

            if (isSmpteImage)
            {
                state.UsesSmpteImages = true;
                ParseSmpteImage(ref reader, ref hasCurrent, in attrBag, ref state);
            }
            else if (local.SequenceEqual("styling"u8) && IsTtmlNs(ns, prefix))
            {
                ParseStyling(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            }
            else if (local.SequenceEqual("layout"u8) && IsTtmlNs(ns, prefix))
            {
                ParseLayout(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            }
            else if (local.SequenceEqual("metadata"u8) && IsTtmlNs(ns, prefix))
            {
                ParseMetadata(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            }
            else if (local.SequenceEqual("resources"u8) && IsTtmlNs(ns, prefix))
            {
                ParseResources(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            }
            else if (local.SequenceEqual("font"u8))
            {
                state.HasFontElement = true;
                if (!string.IsNullOrEmpty(attrBag.Src))
                    state.ExternalFonts.Add(attrBag.Src);
                SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state, scanFonts: true);
            }
            else
            {
                SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state, scanFonts: true);
            }

            ns.PopScope();
        }
    }

    private static void ParseMetadata(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ReadOnlySpan<byte> prefix = reader.PrefixSpan;
                bool isSmpteImage = local.SequenceEqual("image"u8) && IsSmpteNs(ns, prefix);
                ns.PushScope();
                hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                TrackGlobalAttrFlags(in attrBag, ref state);
                if (isSmpteImage)
                {
                    state.UsesSmpteImages = true;
                    ParseSmpteImage(ref reader, ref hasCurrent, in attrBag, ref state);
                    ns.PopScope();
                    continue;
                }
                if (local.SequenceEqual("font"u8))
                {
                    state.HasFontElement = true;
                    if (!string.IsNullOrEmpty(attrBag.Src))
                        state.ExternalFonts.Add(attrBag.Src);
                }
                else if (local.SequenceEqual("source"u8) && !string.IsNullOrEmpty(attrBag.Src))
                {
                    state.ExternalFonts.Add(attrBag.Src);
                }
                depth++;
                continue;
            }
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                depth--;
                if (depth > 0)
                    ns.PopScope();
            }
            hasCurrent = reader.Read();
        }
    }

    private static void ParseResources(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                TrackGlobalAttrFlags(in attrBag, ref state);
                if (local.SequenceEqual("font"u8))
                {
                    state.HasFontElement = true;
                    if (!string.IsNullOrEmpty(attrBag.Src))
                        state.ExternalFonts.Add(attrBag.Src);
                }
                else if (local.SequenceEqual("source"u8) && !string.IsNullOrEmpty(attrBag.Src))
                {
                    state.ExternalFonts.Add(attrBag.Src);
                }
                depth++;
                continue;
            }
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                depth--;
                if (depth > 0)
                    ns.PopScope();
            }
            hasCurrent = reader.Read();
        }
    }

    private static void ParseSmpteImage(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        in AttributeBag attrBag,
        ref ParseState state)
    {
        string id = attrBag.XmlId ?? string.Empty;
        string imageType = attrBag.ImageType ?? "PNG";
        string encoding = attrBag.Encoding ?? "Base64";
        StringBuilder? b64 = state.DecodeSmpteImages ? state.SpanBuffer : null;
        b64?.Clear();

        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                depth++;
            }
            else if (reader.TokenType == XmlTokenType.EndElement)
            {
                depth--;
            }
            else if (b64 is not null && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
            {
                string chunk = reader.GetString();
                for (int i = 0; i < chunk.Length; i++)
                {
                    char c = chunk[i];
                    if (c is not (' ' or '\t' or '\r' or '\n'))
                        b64.Append(c);
                }
                // Early upper-bound check before decoding full payload.
                long maxChars = ((long)state.Options.MaxBase64Bytes + 2) / 3 * 4 + 4;
                if (b64.Length > maxChars)
                    throw new TtmlFormatException("SMPTE_IMAGE_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Encoded <smpte:image> exceeds MaxBase64Bytes ({state.Options.MaxBase64Bytes})."));
            }
            hasCurrent = reader.Read();
        }

        if (b64 is not null)
        {
            if (!string.Equals(encoding, "Base64", StringComparison.OrdinalIgnoreCase))
                throw new TtmlFormatException("SMPTE_UNSUPPORTED_ENCODING", "Unsupported <smpte:image> encoding. Expected 'Base64'.");

            string base64Str = b64.ToString();
            int maxDecoded = (base64Str.Length / 4 + 1) * 3;
            byte[] decoded;
            if (maxDecoded == 0)
            {
                decoded = [];
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(maxDecoded);
                try
                {
                    if (!Convert.TryFromBase64String(base64Str, rented, out int written))
                        throw new TtmlFormatException("SMPTE_INVALID_BASE64", "Invalid Base64 content in <smpte:image>.");

                    if (written > state.Options.MaxBase64Bytes)
                        throw new TtmlFormatException("SMPTE_IMAGE_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Decoded <smpte:image> ({written} bytes) exceeds MaxBase64Bytes ({state.Options.MaxBase64Bytes})."));

                    checked
                    {
                        state.TotalImageBytes += written;
                    }
                    if (state.TotalImageBytes > state.Options.MaxBase64Bytes)
                        throw new TtmlFormatException("SMPTE_TOTAL_IMAGES_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Aggregate decoded <smpte:image> bytes ({state.TotalImageBytes}) exceed MaxBase64Bytes ({state.Options.MaxBase64Bytes})."));

                    decoded = new byte[written];
                    rented.AsSpan(0, written).CopyTo(decoded);
                }
                finally
                {
                    ZeroingArrayPool.Return(rented);
                }
            }

            state.SmpteImages!.Add(new SmpteImage(id, imageType, encoding, decoded));
        }
    }

    private static void ParseStyling(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state)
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
            hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
            TrackGlobalAttrFlags(in attrBag, ref state);

            if (local.SequenceEqual("style"u8) && !string.IsNullOrEmpty(attrBag.XmlId))
            {
                if (state.RawStyles.Count >= state.Options.MaxStyles)
                    throw new TtmlFormatException("TTML_LIMIT_STYLES", string.Create(CultureInfo.InvariantCulture, $"Style count exceeds MaxStyles ({state.Options.MaxStyles})."));
                IReadOnlyList<string> refs = [];
                if (attrBag.StyleIds is { Length: > 0 })
                {
                    var refList = new List<string>();
                    AddSplitSpaceTokens(refList, attrBag.StyleIds.AsSpan());
                    if (refList.Count > 0)
                        refs = refList;
                }
                IReadOnlyDictionary<string, string> props = attrBag.TtsStyles is { Count: > 0 }
                    ? new Dictionary<string, string>(attrBag.TtsStyles, StringComparer.Ordinal)
                    : EmptyStyles;
                state.RawStyles[attrBag.XmlId] = new TtmlStyle(attrBag.XmlId, refs, props);
            }

            SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            ns.PopScope();
        }
    }

    private static void ParseLayout(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state)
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
            hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
            TrackGlobalAttrFlags(in attrBag, ref state);

            if (local.SequenceEqual("region"u8) && !string.IsNullOrEmpty(attrBag.XmlId))
            {
                if (state.RawRegions.Count >= state.Options.MaxRegions)
                    throw new TtmlFormatException("TTML_LIMIT_REGIONS", string.Create(CultureInfo.InvariantCulture, $"Region count exceeds MaxRegions ({state.Options.MaxRegions})."));

                string regionId = attrBag.XmlId;
                var refs = new List<string>();
                if (!string.IsNullOrEmpty(attrBag.StyleIds))
                    AddSplitSpaceTokens(refs, attrBag.StyleIds.AsSpan());
                Dictionary<string, string>? props = attrBag.TtsStyles is { Count: > 0 }
                    ? new Dictionary<string, string>(attrBag.TtsStyles, StringComparer.Ordinal)
                    : null;

                // Region may contain nested <style> children.
                int depth = 1;
                while (depth > 0 && hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        ReadOnlySpan<byte> childLocal = reader.LocalNameSpan;
                        ns.PushScope();
                        hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                        TrackGlobalAttrFlags(in attrBag, ref state);
                        if (childLocal.SequenceEqual("style"u8))
                        {
                            if (!string.IsNullOrEmpty(attrBag.StyleIds))
                                AddSplitSpaceTokens(refs, attrBag.StyleIds.AsSpan());
                            if (attrBag.TtsStyles is { Count: > 0 })
                            {
                                props ??= [with(StringComparer.Ordinal)];
                                foreach ((string k, string v) in attrBag.TtsStyles)
                                    props[k] = v;
                            }
                        }
                        depth++;
                        continue;
                    }
                    if (reader.TokenType == XmlTokenType.EndElement)
                    {
                        depth--;
                        if (depth > 0)
                            ns.PopScope();
                    }
                    hasCurrent = reader.Read();
                }

                state.RawRegions[regionId] = new TtmlRegion(regionId, refs, props ?? EmptyStyles);
                ns.PopScope();
                continue;
            }

            SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            ns.PopScope();
        }
    }

    private static void ParseBody(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state,
        IReadOnlyDictionary<string, string> inheritedStyle,
        bool inheritedSpace,
        TtmlTimecode inheritedBegin)
    {
        ParseContainer(ref reader, ref hasCurrent, ns, ref attrBag, ref state, inheritedStyle, inheritedSpace, inheritedBegin, inheritedRegion: null, divDepth: 0);
    }

    private static void ParseContainer(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state,
        IReadOnlyDictionary<string, string> inheritedStyle,
        bool inheritedSpace,
        TtmlTimecode inheritedBegin,
        string? inheritedRegion,
        int divDepth)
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
            hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
            TrackGlobalAttrFlags(in attrBag, ref state);

            if (local.SequenceEqual("div"u8))
            {
                int nextDivDepth = divDepth + 1;
                if (nextDivDepth > state.MaxDivDepth)
                    state.MaxDivDepth = nextDivDepth;
                string? divRegion = attrBag.RegionId ?? inheritedRegion;
                IReadOnlyDictionary<string, string> divStyle = inheritedStyle;
                if (divRegion is not null && !string.Equals(divRegion, inheritedRegion, StringComparison.Ordinal))
                    divStyle = MergeRegionStyle(divRegion, divStyle, ref state);
                divStyle = CombineStyles(divStyle, attrBag.StyleIds, attrBag.TtsStyles, ref state);
                bool divSpace = ResolvePreserveSpace(attrBag.XmlSpace, inheritedSpace);
                TtmlTimecode divBegin = TryParseBegin(attrBag.Begin, inheritedBegin, state.Context);
                ValidateOptionalTiming(attrBag.End, state.Context);
                ValidateOptionalTiming(attrBag.Dur, state.Context);
                ParseContainer(ref reader, ref hasCurrent, ns, ref attrBag, ref state, divStyle, divSpace, divBegin, divRegion, nextDivDepth);
            }
            else if (local.SequenceEqual("p"u8))
            {
                ParseCue(ref reader, ref hasCurrent, ns, ref attrBag, ref state, inheritedStyle, inheritedSpace, inheritedBegin, inheritedRegion);
            }
            else
            {
                SkipElementBody(ref reader, ref hasCurrent, ns, ref attrBag, ref state);
            }

            ns.PopScope();
        }
    }

    private static void ParseCue(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state,
        IReadOnlyDictionary<string, string> inheritedStyle,
        bool inheritedSpace,
        TtmlTimecode inheritedBegin,
        string? inheritedRegion)
    {
        if (state.Cues.Count >= state.Options.MaxCues)
            throw new TtmlFormatException("TTML_LIMIT_CUES", string.Create(CultureInfo.InvariantCulture, $"Cue count exceeds MaxCues ({state.Options.MaxCues})."));

        string? cueId = attrBag.XmlId;
        string? regionId = attrBag.RegionId ?? inheritedRegion;
        string? styleId = attrBag.StyleIds;
        bool cueSpace = ResolvePreserveSpace(attrBag.XmlSpace, inheritedSpace);

        IReadOnlyDictionary<string, string> cueStyle = inheritedStyle;
        if (regionId is not null)
        {
            if (state.ResolvedRegions.TryGetValue(regionId, out IReadOnlyDictionary<string, string>? regionStyle))
            {
                cueStyle = MergeDictionaries(regionStyle, cueStyle);
            }
            else
            {
                state.UnresolvedReferences.Add($"region:{regionId}");
            }
        }
        cueStyle = CombineStyles(cueStyle, attrBag.StyleIds, attrBag.TtsStyles, ref state);

        bool hasBegin = !string.IsNullOrEmpty(attrBag.Begin);
        bool hasEnd = !string.IsNullOrEmpty(attrBag.End);
        bool hasDur = !string.IsNullOrEmpty(attrBag.Dur);

        TtmlTimecode begin = hasBegin
            ? inheritedBegin + TtmlTimecode.Parse(attrBag.Begin.AsSpan(), state.Context)
            : inheritedBegin;
        TtmlTimecode? endFromAttr = hasEnd
            ? inheritedBegin + TtmlTimecode.Parse(attrBag.End.AsSpan(), state.Context)
            : null;
        TtmlTimecode? endFromDur = hasDur
            ? begin + TtmlTimecode.Parse(attrBag.Dur.AsSpan(), state.Context)
            : null;
        TtmlTimecode end = (endFromAttr, endFromDur) switch
        {
            ({ } e1, { } e2) => e1 <= e2 ? e1 : e2,
            ({ } e1, null) => e1,
            (null, { } e2) => e2,
            _ => begin,
        };

        string cueLoc = cueId ?? $"cue#{state.Cues.Count}";
        if (!hasBegin || (!hasEnd && !hasDur))
            state.MissingCueTimingLocations.Add(cueLoc);
        else if (end <= begin)
            state.InvalidCueRanges.Add(cueLoc);

        if (hasBegin && !hasEnd && hasDur)
            state.CuesMissingExplicitEnd.Add(cueLoc);
        if (hasDur)
            state.CuesWithDur.Add(cueLoc);

        StringBuilder fullText = state.TextBuffer;
        fullText.Clear();
        List<TtmlSpan>? spans = null;

        int depth = 1;
        // Stack tracks each span frame's exact open depth so nested unknown elements never leak styles.
        SpanFrame topFrame = new(cueStyle, cueSpace, IsSpan: false, OpenDepth: 1);
        Stack<SpanFrame>? spanStack = null;

        while (depth > 0 && hasCurrent)
        {
            XmlTokenType tok = reader.TokenType;
            if (tok == XmlTokenType.Text || tok == XmlTokenType.CData || tok == XmlTokenType.Whitespace)
            {
                string piece = GetDecodedText(ref reader);
                if (piece.Length > 0)
                {
                    if (!topFrame.PreserveSpace)
                        piece = NormalizeInlineWhitespace(piece);

                    if (piece.Length > 0)
                    {
                        fullText.Append(piece);
                        if (spans is not null)
                            spans.Add(new TtmlSpan(piece, topFrame.PreserveSpace, topFrame.Styles));
                        else if (topFrame.IsSpan)
                        {
                            spans = [new TtmlSpan(piece, topFrame.PreserveSpace, topFrame.Styles)];
                        }
                    }
                }
            }
            else if (tok == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> childLocal = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                TrackGlobalAttrFlags(in attrBag, ref state);

                if (childLocal.SequenceEqual("br"u8))
                {
                    fullText.Append('\n');
                    spans?.Add(new TtmlSpan("\n", topFrame.PreserveSpace, topFrame.Styles));
                }
                else if (childLocal.SequenceEqual("span"u8))
                {
                    ValidateOptionalTiming(attrBag.Begin, state.Context);
                    ValidateOptionalTiming(attrBag.End, state.Context);
                    ValidateOptionalTiming(attrBag.Dur, state.Context);
                    // Flush prior plain cue text as a span if this is the first span element.
                    if (spans is null && fullText.Length > 0)
                    {
                        spans = [new TtmlSpan(fullText.ToString(), cueSpace, cueStyle)];
                    }
                    spans ??= [];
                    spanStack ??= new Stack<SpanFrame>(4);
                    spanStack.Push(topFrame);
                    IReadOnlyDictionary<string, string> childStyle = CombineStyles(topFrame.Styles, attrBag.StyleIds, attrBag.TtsStyles, ref state);
                    bool childSpace = ResolvePreserveSpace(attrBag.XmlSpace, topFrame.PreserveSpace);
                    topFrame = new SpanFrame(childStyle, childSpace, IsSpan: true, OpenDepth: depth + 1);
                }

                depth++;
                continue;
            }
            else if (tok == XmlTokenType.EndElement)
            {
                depth--;
                if (depth > 0)
                {
                    ns.PopScope();
                    if (spanStack is not null && spanStack.Count > 0 && depth < topFrame.OpenDepth)
                        topFrame = spanStack.Pop();
                }
            }

            hasCurrent = reader.Read();
        }

        string text = cueSpace ? fullText.ToString() : NormalizeOuterWhitespace(fullText);
        if (!string.IsNullOrWhiteSpace(text))
            state.HasTextCueContent = true;

        IReadOnlyList<TtmlSpan> finalSpans = spans is not null ? spans : [];
        state.Cues.Add(new TtmlCue(cueId, regionId, styleId, begin, end, text, cueSpace, cueStyle, finalSpans));
    }

    private static string GetDecodedText(ref Utf8XmlReader reader)
    {
        if (reader.TokenType == XmlTokenType.Text && !reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> span = reader.ValueSpan;
            return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
        }
        return reader.GetString();
    }

    private static void ResolveStylesAndRegions(ref ParseState state)
    {
        if (state.StylesResolved)
            return;
        state.StylesResolved = true;

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in state.RawStyles.Keys)
        {
            visiting.Clear();
            state.ResolvedStyles[id] = ResolveStyleChain(id, 0, visiting, ref state);
        }

        foreach ((string id, TtmlRegion region) in state.RawRegions)
        {
            Dictionary<string, string>? merged = null;
            for (int i = 0; i < region.ReferencedStyleIds.Count; i++)
            {
                string refId = region.ReferencedStyleIds[i];
                if (state.ResolvedStyles.TryGetValue(refId, out IReadOnlyDictionary<string, string>? refStyle))
                {
                    if (refStyle.Count > 0)
                    {
                        merged ??= [with(StringComparer.Ordinal)];
                        foreach ((string k, string v) in refStyle)
                            merged[k] = v;
                    }
                }
                else
                {
                    state.UnresolvedReferences.Add($"style:{refId}");
                }
            }
            if (region.Properties.Count > 0)
            {
                merged ??= [with(StringComparer.Ordinal)];
                foreach ((string k, string v) in region.Properties)
                    merged[k] = v;
            }
            state.ResolvedRegions[id] = merged is not null ? merged : EmptyStyles;
        }
    }

    private static IReadOnlyDictionary<string, string> ResolveStyleChain(
        string styleId,
        int depth,
        HashSet<string> visiting,
        ref ParseState state)
    {
        if (state.ResolvedStyles.TryGetValue(styleId, out IReadOnlyDictionary<string, string>? cached))
            return cached;

        if (!state.RawStyles.TryGetValue(styleId, out TtmlStyle? style))
        {
            state.UnresolvedReferences.Add($"style:{styleId}");
            return EmptyStyles;
        }

        if (depth >= state.Options.MaxStyleChainDepth)
            throw new TtmlFormatException("TTML_STYLE_DEPTH", string.Create(CultureInfo.InvariantCulture, $"Style inheritance depth exceeds MaxStyleChainDepth ({state.Options.MaxStyleChainDepth})."));

        if (!visiting.Add(styleId))
            throw new TtmlFormatException("TTML_STYLE_CYCLE", "Cyclic TTML style reference detected.");

        try
        {
            Dictionary<string, string>? merged = null;
            for (int i = 0; i < style.ReferencedStyleIds.Count; i++)
            {
                IReadOnlyDictionary<string, string> parent = ResolveStyleChain(style.ReferencedStyleIds[i], depth + 1, visiting, ref state);
                if (parent.Count > 0)
                {
                    merged ??= [with(StringComparer.Ordinal)];
                    foreach ((string k, string v) in parent)
                        merged[k] = v;
                }
            }

            if (style.Properties.Count > 0)
            {
                merged ??= [with(StringComparer.Ordinal)];
                foreach ((string k, string v) in style.Properties)
                    merged[k] = v;
            }

            IReadOnlyDictionary<string, string> result = merged is not null ? merged : EmptyStyles;
            state.ResolvedStyles[styleId] = result;
            return result;
        }
        finally
        {
            visiting.Remove(styleId);
        }
    }

    private static IReadOnlyDictionary<string, string> MergeRegionStyle(
        string regionId,
        IReadOnlyDictionary<string, string> inherited,
        ref ParseState state)
    {
        if (state.ResolvedRegions.TryGetValue(regionId, out IReadOnlyDictionary<string, string>? regionStyle))
            return MergeDictionaries(regionStyle, inherited);
        state.UnresolvedReferences.Add($"region:{regionId}");
        return inherited;
    }

    private static IReadOnlyDictionary<string, string> CombineStyles(
        IReadOnlyDictionary<string, string> inherited,
        string? styleIds,
        Dictionary<string, string>? inlineStyles,
        ref ParseState state)
    {
        bool hasRefs = !string.IsNullOrEmpty(styleIds);
        bool hasInline = inlineStyles is { Count: > 0 };
        if (!hasRefs && !hasInline)
            return inherited;

        Dictionary<string, string>? merged = null;
        if (inherited.Count > 0)
            merged = new Dictionary<string, string>(inherited, StringComparer.Ordinal);

        if (hasRefs)
        {
            Dictionary<string, IReadOnlyDictionary<string, string>>.AlternateLookup<ReadOnlySpan<char>> lookup =
                state.ResolvedStyles.GetAlternateLookup<ReadOnlySpan<char>>();
            ReadOnlySpan<char> idSpan = styleIds!.AsSpan();
            foreach (Range r in idSpan.Split(' '))
            {
                ReadOnlySpan<char> id = idSpan[r];
                if (id.IsEmpty)
                    continue;
                if (lookup.TryGetValue(id, out IReadOnlyDictionary<string, string>? refStyle))
                {
                    if (refStyle.Count > 0)
                    {
                        merged ??= [with(StringComparer.Ordinal)];
                        foreach ((string k, string v) in refStyle)
                            merged[k] = v;
                    }
                }
                else
                {
                    state.UnresolvedReferences.Add($"style:{id}");
                }
            }
        }

        if (hasInline)
        {
            merged ??= [with(StringComparer.Ordinal)];
            foreach ((string k, string v) in inlineStyles!)
                merged[k] = v;
        }

        return merged is not null ? merged : EmptyStyles;
    }

    private static void AddSplitSpaceTokens(List<string> target, ReadOnlySpan<char> text)
    {
        foreach (Range r in text.Split(' '))
        {
            ReadOnlySpan<char> token = text[r];
            if (!token.IsEmpty)
                target.Add(token.ToString());
        }
    }

    private static IReadOnlyDictionary<string, string> MergeDictionaries(
        IReadOnlyDictionary<string, string> baseDict,
        IReadOnlyDictionary<string, string> overrides)
    {
        if (baseDict.Count == 0)
            return overrides;
        if (overrides.Count == 0)
            return baseDict;
        var merged = new Dictionary<string, string>(baseDict, StringComparer.Ordinal);
        foreach ((string k, string v) in overrides)
            merged[k] = v;
        return merged;
    }

    private static bool ResolvePreserveSpace(string? xmlSpace, bool inherited)
    {
        if (xmlSpace is null)
            return inherited;
        if (string.Equals(xmlSpace, "preserve", StringComparison.Ordinal))
            return true;
        if (string.Equals(xmlSpace, "default", StringComparison.Ordinal))
            return false;
        return inherited;
    }

    private static TtmlTimecode TryParseBegin(string? begin, TtmlTimecode inherited, TtmlTimecodeContext ctx) =>
        string.IsNullOrEmpty(begin) ? inherited : inherited + TtmlTimecode.Parse(begin.AsSpan(), ctx);

    private static void ValidateOptionalTiming(string? timing, TtmlTimecodeContext ctx)
    {
        if (!string.IsNullOrEmpty(timing))
            _ = TtmlTimecode.Parse(timing.AsSpan(), ctx);
    }

    private static string NormalizeInlineWhitespace(string input)
    {
        bool needsChange = false;
        bool prevSpace = false;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            bool ws = c is ' ' or '\t' or '\r' or '\n';
            if (c is '\t' or '\r' or '\n' || (ws && prevSpace))
            {
                needsChange = true;
                break;
            }
            prevSpace = ws;
        }

        if (!needsChange)
            return input;

        var sb = new StringBuilder(input.Length);
        prevSpace = false;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string NormalizeOuterWhitespace(StringBuilder sb)
    {
        int start = 0;
        while (start < sb.Length && sb[start] is ' ' or '\t' or '\r' or '\n')
            start++;
        int end = sb.Length;
        while (end > start && sb[end - 1] is ' ' or '\t' or '\r' or '\n')
            end--;
        if (start == 0 && end == sb.Length)
            return sb.ToString();
        return sb.ToString(start, end - start);
    }

    private static bool ReadAttributes(ref Utf8XmlReader reader, Utf8XmlNamespaceResolver ns, ref AttributeBag bag)
    {
        bag.Clear();
        int count = 0;
        bool hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
        {
            count++;
            if (count > bag.MaxAttributes)
                throw new TtmlFormatException("TTML_LIMIT_ATTRIBUTES", string.Create(CultureInfo.InvariantCulture, $"Element attribute count exceeds limit ({bag.MaxAttributes})."));

            ReadOnlySpan<byte> prefix = reader.PrefixSpan;
            ReadOnlySpan<byte> local = reader.LocalNameSpan;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declaredPrefix))
            {
                _ = ns.DeclareAttributeValue(declaredPrefix, ref reader);
            }
            else if (prefix.SequenceEqual("xml"u8))
            {
                if (local.SequenceEqual("id"u8))
                    bag.XmlId = reader.GetString();
                else if (local.SequenceEqual("lang"u8))
                    bag.XmlLang = reader.GetString();
                else if (local.SequenceEqual("space"u8))
                    bag.XmlSpace = reader.GetString();
            }
            else if (prefix.IsEmpty)
            {
                if (local.SequenceEqual("begin"u8))
                    bag.Begin = reader.GetString();
                else if (local.SequenceEqual("end"u8))
                    bag.End = reader.GetString();
                else if (local.SequenceEqual("dur"u8))
                    bag.Dur = reader.GetString();
                else if (local.SequenceEqual("region"u8))
                    bag.RegionId = reader.GetString();
                else if (local.SequenceEqual("style"u8))
                    bag.StyleIds = reader.GetString();
                else if (local.SequenceEqual("imagetype"u8))
                    bag.ImageType = reader.GetString();
                else if (local.SequenceEqual("encoding"u8))
                    bag.Encoding = reader.GetString();
                else if (local.SequenceEqual("src"u8))
                    bag.Src = reader.GetString();
            }
            else if (ns.TryLookupNamespace(prefix, isAttribute: true, out ReadOnlySpan<byte> nsUri))
            {
                if (nsUri.SequenceEqual("http://www.w3.org/ns/ttml#styling"u8))
                {
                    string name = Encoding.UTF8.GetString(local);
                    string val = reader.GetString();
                    bag.AddTtsStyle(name, val);
                }
                else if (nsUri.SequenceEqual("http://www.w3.org/ns/ttml#parameter"u8))
                {
                    if (local.SequenceEqual("frameRate"u8))
                        bag.FrameRate = reader.GetString();
                    else if (local.SequenceEqual("frameRateMultiplier"u8))
                        bag.FrameRateMultiplier = reader.GetString();
                    else if (local.SequenceEqual("subFrameRate"u8))
                        bag.SubFrameRate = reader.GetString();
                    else if (local.SequenceEqual("tickRate"u8))
                        bag.TickRate = reader.GetString();
                    else if (local.SequenceEqual("dropMode"u8))
                        bag.DropMode = reader.GetString();
                    else if (local.SequenceEqual("timeBase"u8))
                        bag.TimeBase = reader.GetString();
                    else if (local.SequenceEqual("profile"u8))
                        bag.Profile = reader.GetString();
                    else if (local.SequenceEqual("cellResolution"u8))
                        bag.CellResolution = reader.GetString();
                }
                else if (nsUri.SequenceEqual("http://www.smpte-ra.org/schemas/2052-1/2010/smpte-tt"u8) ||
                         nsUri.SequenceEqual("http://www.smpte-ra.org/schemas/2052-1/2013/smpte-tt"u8))
                {
                    if (local.SequenceEqual("backgroundImage"u8))
                        bag.HasSmpteBackgroundImage = true;
                }
                else if (nsUri.SequenceEqual("http://www.w3.org/ns/ttml/profile/imsc1#parameter"u8) ||
                         nsUri.SequenceEqual("http://www.w3.org/ns/ttml/profile/imsc1#styling"u8))
                {
                    if (local.SequenceEqual("activeArea"u8) || local.SequenceEqual("aspectRatio"u8))
                        bag.HasImsc12Feature = true;
                }
            }

            hasCurrent = reader.Read();
        }

        return hasCurrent;
    }

    private static void TrackGlobalAttrFlags(in AttributeBag attrBag, ref ParseState state)
    {
        if (attrBag.HasSmpteBackgroundImage)
        {
            state.UsesSmpteImages = true;
            state.HasBackgroundImage = true;
        }
        if (attrBag.HasImsc12Feature)
            state.UsesImsc12Features = true;

        if (attrBag.TtsStyles is { Count: > 0 })
        {
            if (attrBag.TtsStyles.TryGetValue("fontFamily", out string? fontFamily) && ContainsExternalUri(fontFamily))
                state.ExternalFonts.Add(fontFamily);
            if (attrBag.TtsStyles.ContainsKey("ruby") || attrBag.TtsStyles.ContainsKey("textCombine") ||
                attrBag.TtsStyles.ContainsKey("luminanceGain") || attrBag.TtsStyles.ContainsKey("shear"))
            {
                state.UsesImsc12Features = true;
            }
        }
    }

    internal static bool ContainsExternalUri(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        return value.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("file://", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("ftp://", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("url(", StringComparison.OrdinalIgnoreCase);
    }

    private static TtmlTimecodeContext BuildTimecodeContext(
        in AttributeBag bag,
        out bool hasExplicitTimebase,
        out bool hasExplicitDropMode,
        out bool hasExplicitTickRate)
    {
        hasExplicitTimebase = !string.IsNullOrEmpty(bag.TimeBase);
        hasExplicitDropMode = !string.IsNullOrEmpty(bag.DropMode);
        hasExplicitTickRate = !string.IsNullOrEmpty(bag.TickRate);

        int frameRate = 30;
        if (!string.IsNullOrEmpty(bag.FrameRate) && !int.TryParse(bag.FrameRate, NumberStyles.None, CultureInfo.InvariantCulture, out frameRate))
            throw new TtmlFormatException("TTML_INVALID_FRAME_RATE", "Invalid ttp:frameRate attribute value.");

        int mulNum = 1;
        int mulDen = 1;
        if (!string.IsNullOrEmpty(bag.FrameRateMultiplier))
        {
            ReadOnlySpan<char> mulSpan = bag.FrameRateMultiplier.AsSpan();
            int partCount = 0;
            bool valid = true;
            foreach (Range r in mulSpan.Split(' '))
            {
                ReadOnlySpan<char> part = mulSpan[r];
                if (part.IsEmpty)
                    continue;
                if (partCount == 0)
                {
                    valid = int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out mulNum);
                }
                else if (partCount == 1)
                {
                    valid = int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out mulDen);
                }
                else
                {
                    valid = false;
                }
                partCount++;
                if (!valid)
                    break;
            }
            if (!valid || partCount != 2)
            {
                throw new TtmlFormatException("TTML_INVALID_MULTIPLIER", "Invalid ttp:frameRateMultiplier attribute value.");
            }
        }

        int subFrameRate = 1;
        if (!string.IsNullOrEmpty(bag.SubFrameRate) && !int.TryParse(bag.SubFrameRate, NumberStyles.None, CultureInfo.InvariantCulture, out subFrameRate))
            throw new TtmlFormatException("TTML_INVALID_SUBFRAME_RATE", "Invalid ttp:subFrameRate attribute value.");

        long tickRate = 1;
        if (!string.IsNullOrEmpty(bag.TickRate) && !long.TryParse(bag.TickRate, NumberStyles.None, CultureInfo.InvariantCulture, out tickRate))
            throw new TtmlFormatException("TTML_INVALID_TICK_RATE", "Invalid ttp:tickRate attribute value.");

        TtmlDropMode dropMode = bag.DropMode switch
        {
            null or "" or "nonDrop" => TtmlDropMode.NonDrop,
            "dropNTSC" => TtmlDropMode.DropNtsc,
            "dropPAL" => TtmlDropMode.DropPal,
            _ => throw new TtmlFormatException("TTML_INVALID_DROP_MODE", "Invalid ttp:dropMode attribute value."),
        };

        TtmlTimebase timebase = bag.TimeBase switch
        {
            null or "" or "media" => TtmlTimebase.Media,
            "smpte" => TtmlTimebase.Smpte,
            "clock" => TtmlTimebase.Clock,
            _ => throw new TtmlFormatException("TTML_INVALID_TIMEBASE", "Invalid ttp:timeBase attribute value."),
        };

        var ctx = new TtmlTimecodeContext
        {
            FrameRate = frameRate,
            FrameRateMultiplierNumerator = mulNum,
            FrameRateMultiplierDenominator = mulDen,
            SubFrameRate = subFrameRate,
            TickRate = tickRate,
            DropMode = dropMode,
            Timebase = timebase,
        };
        ctx.Validate();
        return ctx;
    }

    private static void SkipElementBody(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        ref AttributeBag attrBag,
        ref ParseState state,
        bool scanFonts = false)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = ReadAttributes(ref reader, ns, ref attrBag);
                TrackGlobalAttrFlags(in attrBag, ref state);
                if (scanFonts)
                {
                    if (local.SequenceEqual("font"u8))
                    {
                        state.HasFontElement = true;
                        if (!string.IsNullOrEmpty(attrBag.Src))
                            state.ExternalFonts.Add(attrBag.Src);
                    }
                    else if (local.SequenceEqual("source"u8) && !string.IsNullOrEmpty(attrBag.Src))
                    {
                        state.ExternalFonts.Add(attrBag.Src);
                    }
                }
                depth++;
                continue;
            }
            if (reader.TokenType == XmlTokenType.EndElement)
            {
                depth--;
                if (depth > 0)
                    ns.PopScope();
            }
            hasCurrent = reader.Read();
        }
    }

    private static bool IsTtmlNs(Utf8XmlNamespaceResolver ns, ReadOnlySpan<byte> prefix)
    {
        if (!ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri))
            return prefix.IsEmpty;
        return uri.IsEmpty ||
               uri.SequenceEqual("http://www.w3.org/ns/ttml"u8) ||
               uri.SequenceEqual("http://www.w3.org/2006/10/ttaf1"u8);
    }

    private static bool IsSmpteNs(Utf8XmlNamespaceResolver ns, ReadOnlySpan<byte> prefix)
    {
        if (!ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri))
            return false;
        return uri.SequenceEqual("http://www.smpte-ra.org/schemas/2052-1/2010/smpte-tt"u8) ||
               uri.SequenceEqual("http://www.smpte-ra.org/schemas/2052-1/2013/smpte-tt"u8);
    }

    private static string LookupNamespaceString(Utf8XmlNamespaceResolver ns, ReadOnlySpan<byte> prefix) =>
        ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && !uri.IsEmpty
            ? Encoding.UTF8.GetString(uri)
            : string.Empty;

    private static void ValidateOptions(TtmlOptions options)
    {
        if (options.MaxDocumentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxDocumentBytes must be positive.");
        if (options.MaxDepth is <= 0 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxDepth must be between 1 and 1024.");
        if (options.MaxStyleChainDepth is <= 0 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxStyleChainDepth must be between 1 and 1024.");
        if (options.MaxCues <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCues must be positive.");
        if (options.MaxBase64Bytes < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxBase64Bytes cannot be negative.");
    }

    private readonly record struct SpanFrame(IReadOnlyDictionary<string, string> Styles, bool PreserveSpace, bool IsSpan, int OpenDepth);

    private struct AttributeBag(int maxAttributes)
    {
        public readonly int MaxAttributes = maxAttributes;
        public string? XmlId;
        public string? XmlLang;
        public string? XmlSpace;
        public string? Begin;
        public string? End;
        public string? Dur;
        public string? RegionId;
        public string? StyleIds;
        public string? ImageType;
        public string? Encoding;
        public string? Src;
        public string? FrameRate;
        public string? FrameRateMultiplier;
        public string? SubFrameRate;
        public string? TickRate;
        public string? DropMode;
        public string? TimeBase;
        public string? Profile;
        public string? CellResolution;
        public bool HasSmpteBackgroundImage;
        public bool HasImsc12Feature;
        public Dictionary<string, string>? TtsStyles;

        public void Clear()
        {
            XmlId = null;
            XmlLang = null;
            XmlSpace = null;
            Begin = null;
            End = null;
            Dur = null;
            RegionId = null;
            StyleIds = null;
            ImageType = null;
            Encoding = null;
            Src = null;
            FrameRate = null;
            FrameRateMultiplier = null;
            SubFrameRate = null;
            TickRate = null;
            DropMode = null;
            TimeBase = null;
            Profile = null;
            CellResolution = null;
            HasSmpteBackgroundImage = false;
            HasImsc12Feature = false;
            TtsStyles?.Clear();
        }

        public void AddTtsStyle(string name, string value)
        {
            TtsStyles ??= [with(StringComparer.Ordinal)];
            TtsStyles[name] = value;
        }
    }

    private struct ParseState(
        TtmlTimecodeContext context,
        TtmlOptions options,
        Dictionary<string, TtmlStyle> rawStyles,
        Dictionary<string, TtmlRegion> rawRegions,
        Dictionary<string, IReadOnlyDictionary<string, string>> resolvedStyles,
        Dictionary<string, IReadOnlyDictionary<string, string>> resolvedRegions,
        List<TtmlCue> cues,
        List<string> externalFonts,
        List<string> missingCueTiming,
        List<string> cuesMissingExplicitEnd,
        List<string> cuesWithDur,
        List<string> unresolvedRefs,
        List<string> invalidRanges,
        StringBuilder textBuffer,
        StringBuilder spanBuffer,
        List<SmpteImage>? smpteImages,
        bool decodeSmpteImages)
    {
        public readonly TtmlTimecodeContext Context = context;
        public readonly TtmlOptions Options = options;
        public readonly Dictionary<string, TtmlStyle> RawStyles = rawStyles;
        public readonly Dictionary<string, TtmlRegion> RawRegions = rawRegions;
        public readonly Dictionary<string, IReadOnlyDictionary<string, string>> ResolvedStyles = resolvedStyles;
        public readonly Dictionary<string, IReadOnlyDictionary<string, string>> ResolvedRegions = resolvedRegions;
        public readonly List<TtmlCue> Cues = cues;
        public readonly List<string> ExternalFonts = externalFonts;
        public readonly List<string> MissingCueTimingLocations = missingCueTiming;
        public readonly List<string> CuesMissingExplicitEnd = cuesMissingExplicitEnd;
        public readonly List<string> CuesWithDur = cuesWithDur;
        public readonly List<string> UnresolvedReferences = unresolvedRefs;
        public readonly List<string> InvalidCueRanges = invalidRanges;
        public readonly StringBuilder TextBuffer = textBuffer;
        public readonly StringBuilder SpanBuffer = spanBuffer;
        public readonly List<SmpteImage>? SmpteImages = smpteImages;
        public readonly bool DecodeSmpteImages = decodeSmpteImages;
        public bool StylesResolved;
        public bool UsesSmpteImages;
        public bool HasTextCueContent;
        public bool HasFontElement;
        public bool UsesImsc12Features;
        public bool HasBackgroundImage;
        public int MaxDivDepth;
        public int TotalImageBytes;
    }
}
