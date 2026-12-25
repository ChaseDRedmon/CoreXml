using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.Svg.Sanitizer;

/// <summary>
/// Streaming, fail-closed, NativeAOT-compatible SVG sanitizer built on <see cref="Utf8XmlReader"/>
/// and <see cref="Utf8XmlWriter"/>.
/// </summary>
/// <remarks>
/// Instances are immutable and thread-safe after construction.
/// </remarks>
public sealed class SvgSanitizer
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly int _maxInputBytes;
    private readonly int _maxDepth;
    private readonly int _maxAttributes;
    private readonly int _maxUseDepth;
    private readonly int _maxExpandedUseInstances;
    private readonly int _maxFindings;
    private readonly bool _stripComments;
    private readonly bool _stripProcessingInstructions;
    private readonly bool _allowDataImageRasterUris;
    private readonly bool _allowExternalLinks;
    private readonly bool _allowStyleElement;
    private readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> _allowedElementsLookup;
    private readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> _allowedAttributesLookup;
    private readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> _allowedCssPropertiesLookup;

    /// <summary>
    /// Initializes a new <see cref="SvgSanitizer"/> with strict default options.
    /// </summary>
    public SvgSanitizer()
        : this(new SvgSanitizerOptions())
    {
    }

    /// <summary>
    /// Initializes a new <see cref="SvgSanitizer"/> by snapshotting the specified <paramref name="options"/>.
    /// </summary>
    /// <param name="options">The sanitization options to snapshot.</param>
    public SvgSanitizer(SvgSanitizerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _maxInputBytes = options.MaxInputBytes;
        _maxDepth = options.MaxDepth;
        _maxAttributes = options.MaxAttributes;
        _maxUseDepth = options.MaxUseDepth;
        _maxExpandedUseInstances = options.MaxExpandedUseInstances;
        _maxFindings = options.MaxFindings;
        _stripComments = options.StripComments;
        _stripProcessingInstructions = options.StripProcessingInstructions;
        _allowDataImageRasterUris = options.AllowDataImageRasterUris;
        _allowExternalLinks = options.AllowExternalLinks;
        _allowStyleElement = options.AllowStyleElement;

        _allowedElementsLookup = options.AllowedElements is null
            ? SvgDefaultAllowlists.ElementsLookup
            : options.AllowedElements.ToFrozenSet(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

        _allowedAttributesLookup = options.AllowedAttributes is null
            ? SvgDefaultAllowlists.AttributesLookup
            : options.AllowedAttributes.ToFrozenSet(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

        _allowedCssPropertiesLookup = options.AllowedCssProperties is null
            ? SvgDefaultAllowlists.CssPropertiesLookup
            : options.AllowedCssProperties.ToFrozenSet(StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
    }

    private int GetMaxOutputBytes()
    {
        long maxDocBytes = Math.Max((long)_maxInputBytes * 2L, 65536L);
        return maxDocBytes > int.MaxValue ? int.MaxValue : (int)maxDocBytes;
    }

    /// <summary>
    /// Sanitizes a UTF-8 SVG document and returns the re-serialized UTF-8 bytes.
    /// </summary>
    /// <param name="utf8Svg">The untrusted UTF-8 SVG payload.</param>
    /// <param name="report">Receives the sanitization findings, counts, and <c>&lt;use&gt;</c> expansion metrics.</param>
    /// <returns>The sanitized, canonically re-serialized UTF-8 SVG bytes.</returns>
    public byte[] Sanitize(ReadOnlySpan<byte> utf8Svg, out SvgSanitizationReport report)
    {
        int initialCapacity = Math.Min(Math.Max(utf8Svg.Length, 256), 1024 * 1024);
        using var output = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: GetMaxOutputBytes());
        SanitizeCore(utf8Svg, output, out report);
        return output.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Sanitizes a UTF-8 SVG document and writes the re-serialized UTF-8 bytes to <paramref name="destination"/>
    /// only after the entire document passes validation (fail-closed atomicity).
    /// </summary>
    /// <param name="utf8Svg">The untrusted UTF-8 SVG payload.</param>
    /// <param name="destination">The buffer writer receiving sanitized UTF-8 output on success.</param>
    /// <param name="report">Receives the sanitization findings, counts, and <c>&lt;use&gt;</c> expansion metrics.</param>
    public void Sanitize(ReadOnlySpan<byte> utf8Svg, IBufferWriter<byte> destination, out SvgSanitizationReport report)
    {
        ArgumentNullException.ThrowIfNull(destination);

        // Buffer internally so destination never receives partial output if DTD, quota,
        // malformed XML, non-SVG root, duplicate id, or <use> DAG validation fails later in the stream.
        int initialCapacity = Math.Min(Math.Max(utf8Svg.Length, 256), 1024 * 1024);
        using var staging = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: GetMaxOutputBytes());
        SanitizeCore(utf8Svg, staging, out report);

        ReadOnlySpan<byte> written = staging.WrittenSpan;
        if (!written.IsEmpty)
        {
            Span<byte> dest = destination.GetSpan(written.Length);
            written.CopyTo(dest);
            destination.Advance(written.Length);
        }
    }

    /// <summary>
    /// Sanitizes a UTF-16 SVG string and returns the re-serialized SVG string.
    /// </summary>
    /// <param name="svg">The untrusted SVG markup string.</param>
    /// <param name="report">Receives the sanitization findings, counts, and <c>&lt;use&gt;</c> expansion metrics.</param>
    /// <returns>The sanitized, canonically re-serialized SVG string.</returns>
    public string Sanitize(string svg, out SvgSanitizationReport report)
    {
        ArgumentNullException.ThrowIfNull(svg);

        int maxBytes;
        try
        {
            maxBytes = s_strictUtf8.GetMaxByteCount(svg.Length);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new SvgSanitizationException(SvgSanitizationFailureKind.QuotaExceeded, "Input SVG exceeds maximum size.", ex);
        }

        // Fast upper-bound rejection only when even minimum possible UTF-8 byte length exceeds quota.
        if (svg.Length > _maxInputBytes)
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.QuotaExceeded,
                "Input SVG exceeds configured MaxInputBytes.");
        }

        if (svg.Length > 0 && svg[0] == '\uFEFF')
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.MalformedXml,
                "Leading U+FEFF (BOM) is not permitted in a string SVG input.");
        }

        byte[]? rented = null;
        StackBuffer1024<byte> inputBufStorage = default;
        Span<byte> inputBuf = maxBytes <= 1024
            ? inputBufStorage.AsSpan(maxBytes)
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes)).AsSpan(0, maxBytes);

        try
        {
            int byteCount;
            try
            {
                byteCount = s_strictUtf8.GetBytes(svg.AsSpan(), inputBuf);
            }
            catch (EncoderFallbackException ex)
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.InvalidEncoding,
                    "Input SVG string contains invalid Unicode surrogate characters.",
                    ex);
            }

            if (byteCount > _maxInputBytes)
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.QuotaExceeded,
                    "Input SVG exceeds configured MaxInputBytes.");
            }

            int initialCapacity = Math.Min(Math.Max(byteCount, 256), 1024 * 1024);
            using var staging = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: GetMaxOutputBytes());
            SanitizeCore(inputBuf[..byteCount], staging, out report);
            return s_strictUtf8.GetString(staging.WrittenSpan);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private void SanitizeCore(ReadOnlySpan<byte> utf8Svg, XmlPooledBufferWriter output, out SvgSanitizationReport report)
    {
        if (utf8Svg.IsEmpty)
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.MalformedXml,
                "Input SVG is empty.");
        }

        if (utf8Svg.Length > _maxInputBytes)
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.QuotaExceeded,
                "Input SVG exceeds configured MaxInputBytes.");
        }

        ValidateEncodingAndBom(utf8Svg);

        var readerOptions = new Utf8XmlReaderOptions
        {
            Edition = Xml10Edition.Fifth,
            Version = XmlVersion.Xml10,
            MaxDepth = _maxDepth,
            MaxNameLength = 4096,
            MaxAttributes = _maxAttributes,
        };

        var writerOptions = new XmlWriterOptions
        {
            XmlEdition = Xml10Edition.Fifth,
            XmlVersion = XmlVersion.Xml10,
            NamespaceMode = true,
            LexicalMode = !_stripComments || !_stripProcessingInstructions,
            MaxDepth = _maxDepth,
            MaxNameLength = 4096,
            MaxAttributes = Math.Min(_maxAttributes, int.MaxValue - 1),
            // Dedicated sub-quota for normalized xmlns and xmlns:xlink declarations added by the sanitizer.
            MaxNamespaceDeclarations = 2,
            MaxDocumentBytes = Math.Max((long)_maxInputBytes * 2L, 65536L),
        };

        var findings = new SvgFindingRecorder(_maxFindings);
        int strippedElements = 0;
        int strippedAttributes = 0;
        int strippedComments = 0;
        int strippedPis = 0;
        int blockedUris = 0;
        int strippedCss = 0;

        var useGraph = new SvgUseGraphValidator();
        using var nsResolver = new Utf8XmlNamespaceResolver(
            maxBindings: (int)Math.Min(int.MaxValue, Math.Max((long)_maxAttributes * 2L, 128L)),
            XmlVersion.Xml10);
        using var startTag = new Utf8XmlStartTag(initialByteCapacity: 512, initialAttributeCapacity: 16, maxBytes: Math.Max(_maxInputBytes, 4096));
        using var writer = new Utf8XmlWriter(output, writerOptions);

        bool rootSeen = false;
        bool rootHadEmptyNamespace = false;
        int writerDepth = 0;
        int skipDepth = 0;
        int xlinkDeclaredDepth = -1;

        // Buffered state for an active <style> element (so empty/stripped stylesheets omit the tag cleanly).
        bool inStyleElement = false;
        int styleElementDepth = 0;
        List<(string Name, string Value)>? pendingStyleAttrs = null;
        StringBuilder? styleCssBuffer = null;

        StackBuffer64<char> elemNameBufStorage = default;
        Span<char> elemNameBuf = elemNameBufStorage.AsSpan();
        StackBuffer64<char> attrNameBufStorage = default;
        Span<char> attrNameBuf = attrNameBufStorage.AsSpan();
        StackBuffer256<char> attrValBufStorage = default;
        Span<char> attrValBuf = attrValBufStorage.AsSpan();

        try
        {
            var reader = new Utf8XmlReader(utf8Svg, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            bool hasCurrentToken = false;

            while (true)
            {
                if (!hasCurrentToken)
                {
                    if (!reader.Read())
                        break;
                }
                hasCurrentToken = false;

                switch (reader.TokenType)
                {
                    case XmlTokenType.XmlDeclaration:
                        if (IsXml11DeclarationData(reader.ValueSpan))
                        {
                            throw new SvgSanitizationException(
                                SvgSanitizationFailureKind.MalformedXml,
                                "XML 1.1 declarations are not supported; input must be XML 1.0.");
                        }
                        findings.Record(SvgSanitizationFindingKind.XmlDeclarationStripped, "xml", "Normalized to UTF-8 without XML declaration.");
                        break;

                    case XmlTokenType.Comment:
                        if (skipDepth > 0)
                            break;
                        if (_stripComments)
                        {
                            strippedComments++;
                            findings.Record(SvgSanitizationFindingKind.CommentStripped, "#comment", "XML comments are stripped.");
                        }
                        else
                        {
                            writer.Comment(reader.GetString());
                        }
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        if (skipDepth > 0)
                            break;
                        string piTarget = reader.GetName();
                        bool isStylesheetPi = string.Equals(piTarget, "xml-stylesheet", StringComparison.OrdinalIgnoreCase);
                        if (_stripProcessingInstructions || isStylesheetPi)
                        {
                            strippedPis++;
                            findings.Record(
                                SvgSanitizationFindingKind.ProcessingInstructionStripped,
                                piTarget,
                                isStylesheetPi ? "xml-stylesheet processing instruction is always stripped." : "Processing instructions are stripped.");
                        }
                        else
                        {
                            writer.ProcessingInstruction(piTarget, reader.GetString());
                        }
                        break;

                    case XmlTokenType.StartElement:
                    {
                        if (skipDepth > 0)
                        {
                            // Consume attributes of nested skipped element without resolving or emitting.
                            skipDepth++;
                            while (reader.Read())
                            {
                                if (reader.TokenType != XmlTokenType.Attribute)
                                {
                                    hasCurrentToken = true;
                                    break;
                                }
                            }
                            break;
                        }

                        bool staged = startTag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true);
                        hasCurrentToken = staged;

                        ReadOnlySpan<byte> elemNsUtf8 = startTag.ElementNamespaceUriUtf8;
                        ReadOnlySpan<byte> elemLocalUtf8 = startTag.ElementLocalNameUtf8;

                        if (!rootSeen)
                        {
                            bool validRootNs = elemNsUtf8.IsEmpty || elemNsUtf8.SequenceEqual(SvgDefaultAllowlists.SvgNamespaceUtf8);
                            if (!elemLocalUtf8.SequenceEqual("svg"u8) || !validRootNs)
                            {
                                throw new SvgSanitizationException(
                                    SvgSanitizationFailureKind.NonSvgRoot,
                                    "Document root element must be <svg> in the SVG namespace.");
                            }

                            rootSeen = true;
                            rootHadEmptyNamespace = elemNsUtf8.IsEmpty;
                        }
                        else
                        {
                            bool allowedNs = elemNsUtf8.SequenceEqual(SvgDefaultAllowlists.SvgNamespaceUtf8) ||
                                             (rootHadEmptyNamespace && elemNsUtf8.IsEmpty);

                            if (!allowedNs)
                            {
                                strippedElements++;
                                findings.Record(SvgSanitizationFindingKind.ElementStripped, s_strictUtf8.GetString(elemLocalUtf8), "Element is outside the SVG namespace.");
                                skipDepth = 1;
                                break;
                            }

                            if (elemLocalUtf8.SequenceEqual("style"u8) && !_allowStyleElement)
                            {
                                strippedElements++;
                                findings.Record(SvgSanitizationFindingKind.StyleElementStripped, "style", "<style> elements are disabled.");
                                skipDepth = 1;
                                break;
                            }

                            ReadOnlySpan<char> elemLocalChars = DecodeNameChars(elemLocalUtf8, elemNameBuf, out string? elemLocalStr);
                            if (!_allowedElementsLookup.Contains(elemLocalChars))
                            {
                                strippedElements++;
                                string elemName = elemLocalStr ?? s_strictUtf8.GetString(elemLocalUtf8);
                                string reason = SvgDefaultAllowlists.ExplicitlyForbiddenElementsLookup.Contains(elemLocalChars)
                                    ? "Element is forbidden for security reasons."
                                    : "Element is not in the SVG allowlist.";
                                findings.Record(SvgSanitizationFindingKind.ElementStripped, elemName, reason);
                                skipDepth = 1;
                                break;
                            }
                        }

                        if (inStyleElement)
                        {
                            // Nested elements inside <style> are never valid SVG CSS; drop subtree cleanly.
                            strippedElements++;
                            findings.Record(SvgSanitizationFindingKind.ElementStripped, s_strictUtf8.GetString(elemLocalUtf8), "Child elements inside <style> are stripped.");
                            skipDepth = 1;
                            break;
                        }

                        bool isStyleElem = elemLocalUtf8.SequenceEqual("style"u8);
                        if (isStyleElem)
                        {
                            // Validate optional type attribute before committing the <style> element.
                            bool styleTypeAllowed = true;
                            for (int i = 0; i < startTag.AttributeCount; i++)
                            {
                                if (startTag.GetAttributeNamespaceUriUtf8(i).IsEmpty &&
                                    startTag.GetAttributeLocalNameUtf8(i).SequenceEqual("type"u8))
                                {
                                    ReadOnlySpan<byte> styleTypeUtf8 = startTag.GetAttributeValueUtf8(i);
                                    ReadOnlySpan<char> styleTypeChars = DecodeValueChars(styleTypeUtf8, attrValBuf, out _).Trim();
                                    if (!styleTypeChars.IsEmpty && !styleTypeChars.Equals("text/css".AsSpan(), StringComparison.OrdinalIgnoreCase))
                                    {
                                        styleTypeAllowed = false;
                                        break;
                                    }
                                }
                            }

                            if (!styleTypeAllowed)
                            {
                                strippedElements++;
                                findings.Record(SvgSanitizationFindingKind.StyleElementStripped, "style", "<style> element type must be text/css.");
                                skipDepth = 1;
                                break;
                            }

                            inStyleElement = true;
                            styleElementDepth = writerDepth + 1;
                            pendingStyleAttrs ??= new List<(string Name, string Value)>(4);
                            pendingStyleAttrs.Clear();
                            styleCssBuffer ??= new StringBuilder(256);
                            styleCssBuffer.Clear();

                            string? styleId = null;
                            int styleAttrCount = startTag.AttributeCount;
                            for (int i = 0; i < styleAttrCount; i++)
                            {
                                ProcessAttribute(
                                    startTag,
                                    i,
                                    elemLocalUtf8,
                                    isStyleElem: true,
                                    isUseElem: false,
                                    writer: null,
                                    pendingStyleAttrs,
                                    ref xlinkDeclaredDepth,
                                    writerDepth,
                                    ref styleId,
                                    ref strippedAttributes,
                                    ref blockedUris,
                                    ref strippedCss,
                                    ref findings,
                                    attrNameBuf,
                                    attrValBuf);

                                // Preserve type="text/css" if explicitly provided.
                                if (startTag.GetAttributeNamespaceUriUtf8(i).IsEmpty &&
                                    startTag.GetAttributeLocalNameUtf8(i).SequenceEqual("type"u8))
                                {
                                    ReadOnlySpan<char> t = DecodeValueChars(startTag.GetAttributeValueUtf8(i), attrValBuf, out _).Trim();
                                    if (!t.IsEmpty)
                                        pendingStyleAttrs.Add(("type", "text/css"));
                                }
                            }

                            useGraph.RegisterIdAndPushScope(styleId, isDefsElement: false);
                            writerDepth++;
                            break;
                        }

                        // Regular allowlisted SVG element: emit through Utf8XmlWriter.
                        bool isRoot = writerDepth == 0;
                        bool isDefs = elemLocalUtf8.SequenceEqual("defs"u8);
                        bool isUse = elemLocalUtf8.SequenceEqual("use"u8);

                        writer.StartElementUtf8(elemLocalUtf8);
                        writerDepth++;

                        if (isRoot)
                        {
                            writer.AttributeUtf8("xmlns"u8, SvgDefaultAllowlists.SvgNamespaceUtf8);
                        }

                        string? elementId = null;
                        string? firstUseTarget = null;
                        List<string>? extraUseTargets = null;
                        int attrCount = startTag.AttributeCount;

                        for (int i = 0; i < attrCount; i++)
                        {
                            string? fragId = ProcessAttribute(
                                startTag,
                                i,
                                elemLocalUtf8,
                                isStyleElem: false,
                                isUseElem: isUse,
                                writer,
                                pendingStyleAttrs: null,
                                ref xlinkDeclaredDepth,
                                writerDepth,
                                ref elementId,
                                ref strippedAttributes,
                                ref blockedUris,
                                ref strippedCss,
                                ref findings,
                                attrNameBuf,
                                attrValBuf);

                            if (isUse && fragId is not null)
                            {
                                if (firstUseTarget is null)
                                    firstUseTarget = fragId;
                                else
                                    (extraUseTargets ??= new List<string>(2)).Add(fragId);
                            }
                        }

                        useGraph.RegisterIdAndPushScope(elementId, isDefsElement: isDefs);

                        if (firstUseTarget is not null)
                        {
                            useGraph.RegisterUseReference(firstUseTarget);
                            if (extraUseTargets is not null)
                            {
                                for (int i = 0; i < extraUseTargets.Count; i++)
                                    useGraph.RegisterUseReference(extraUseTargets[i]);
                            }
                        }
                        break;
                    }

                    case XmlTokenType.EndElement:
                    {
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            if (skipDepth == 0)
                                nsResolver.PopScope();
                            break;
                        }

                        if (inStyleElement && writerDepth == styleElementDepth)
                        {
                            string rawCss = styleCssBuffer is null ? string.Empty : styleCssBuffer.ToString();
                            string sanitizedCss = SvgUriAndCssSanitizer.SanitizeCssStylesheet(
                                rawCss.AsSpan(),
                                _allowedCssPropertiesLookup,
                                ref findings,
                                ref strippedCss);

                            if (sanitizedCss.Length > 0)
                            {
                                writer.StartElementUtf8("style"u8);
                                if (pendingStyleAttrs is not null)
                                {
                                    for (int i = 0; i < pendingStyleAttrs.Count; i++)
                                    {
                                        (string attrName, string attrVal) = pendingStyleAttrs[i];
                                        writer.Attribute(attrName, attrVal);
                                    }
                                }
                                writer.Text(sanitizedCss);
                                writer.EndElement();
                            }

                            inStyleElement = false;
                            styleElementDepth = 0;
                            useGraph.PopScope();
                            nsResolver.PopScope();
                            writerDepth--;
                            break;
                        }

                        if (xlinkDeclaredDepth == writerDepth)
                            xlinkDeclaredDepth = -1;

                        writer.EndElement();
                        useGraph.PopScope();
                        nsResolver.PopScope();
                        writerDepth--;
                        break;
                    }

                    case XmlTokenType.Text:
                    case XmlTokenType.CData:
                    {
                        if (skipDepth > 0 || !rootSeen)
                            break;

                        if (inStyleElement)
                        {
                            string cssChunk = reader.GetString();
                            if ((long)styleCssBuffer!.Length + cssChunk.Length > _maxInputBytes)
                            {
                                throw new SvgSanitizationException(
                                    SvgSanitizationFailureKind.QuotaExceeded,
                                    "Buffered <style> content exceeds MaxInputBytes.");
                            }
                            styleCssBuffer.Append(cssChunk);
                        }
                        else if (!reader.HasValueSequence && !reader.ValueIsEscaped && !reader.ValueSpan.Contains((byte)'\r'))
                        {
                            writer.TextUtf8(reader.ValueSpan);
                        }
                        else
                        {
                            writer.Text(reader.GetString());
                        }
                        break;
                    }

                    case XmlTokenType.Whitespace:
                    {
                        if (skipDepth > 0 || !rootSeen)
                            break;

                        if (inStyleElement)
                        {
                            string ws = reader.GetString();
                            if ((long)styleCssBuffer!.Length + ws.Length > _maxInputBytes)
                            {
                                throw new SvgSanitizationException(
                                    SvgSanitizationFailureKind.QuotaExceeded,
                                    "Buffered <style> content exceeds MaxInputBytes.");
                            }
                            styleCssBuffer.Append(ws);
                        }
                        else if (writerDepth > 0)
                        {
                            if (!reader.HasValueSequence && !reader.ValueIsEscaped && !reader.ValueSpan.Contains((byte)'\r'))
                                writer.TextUtf8(reader.ValueSpan);
                            else
                                writer.Text(reader.GetString());
                        }
                        break;
                    }
                }
            }

            if (!rootSeen)
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.MalformedXml,
                    "SVG document is missing a root element.");
            }

            writer.Complete();
        }
        catch (SvgSanitizationException)
        {
            throw;
        }
        catch (XmlProcessingException ex)
        {
            SvgSanitizationFailureKind kind = ex.FailureKind switch
            {
                XmlProcessingFailureKind.DtdProhibited => SvgSanitizationFailureKind.DtdProhibited,
                XmlProcessingFailureKind.MaxDepthExceeded or
                XmlProcessingFailureKind.MaxAttributesExceeded or
                XmlProcessingFailureKind.MaxNameLengthExceeded or
                XmlProcessingFailureKind.MaxSizeExceeded or
                XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => SvgSanitizationFailureKind.QuotaExceeded,
                _ => SvgSanitizationFailureKind.MalformedXml,
            };
            throw new SvgSanitizationException(kind, ex.Message, ex);
        }
        catch (DecoderFallbackException ex)
        {
            throw new SvgSanitizationException(SvgSanitizationFailureKind.InvalidEncoding, ex.Message, ex);
        }
        catch (NotSupportedException ex)
        {
            throw new SvgSanitizationException(SvgSanitizationFailureKind.InvalidEncoding, ex.Message, ex);
        }
        catch (FormatException ex)
        {
            if (!Utf8.IsValid(utf8Svg))
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.InvalidEncoding,
                    "Input SVG contains invalid UTF-8 byte sequences.",
                    ex);
            }
            throw new SvgSanitizationException(SvgSanitizationFailureKind.MalformedXml, ex.Message, ex);
        }

        useGraph.Validate(
            _maxUseDepth,
            _maxExpandedUseInstances,
            out int expandedUseInstances,
            out int maxObservedUseDepth);

        report = new SvgSanitizationReport(
            findings.Findings is null ? Array.Empty<SvgSanitizationFinding>() : findings.Findings,
            strippedElements,
            strippedAttributes,
            strippedComments,
            strippedPis,
            blockedUris,
            strippedCss,
            output.WrittenCount,
            expandedUseInstances,
            maxObservedUseDepth);
    }

    private string? ProcessAttribute(
        Utf8XmlStartTag startTag,
        int index,
        ReadOnlySpan<byte> elementLocalUtf8,
        bool isStyleElem,
        bool isUseElem,
        Utf8XmlWriter? writer,
        List<(string Name, string Value)>? pendingStyleAttrs,
        ref int xlinkDeclaredDepth,
        int writerDepth,
        ref string? elementId,
        ref int strippedAttributes,
        ref int blockedUris,
        ref int strippedCss,
        ref SvgFindingRecorder findings,
        Span<char> attrNameBuf,
        Span<char> attrValBuf)
    {
        ReadOnlySpan<byte> attrNsUtf8 = startTag.GetAttributeNamespaceUriUtf8(index);
        ReadOnlySpan<byte> attrLocalUtf8 = startTag.GetAttributeLocalNameUtf8(index);

        // Unconditionally block all on* event handler attributes regardless of namespace or custom allowlists.
        if (StartsWithOnIgnoreCase(attrLocalUtf8))
        {
            strippedAttributes++;
            findings.Record(SvgSanitizationFindingKind.AttributeStripped, s_strictUtf8.GetString(attrLocalUtf8), "Event handler attributes are forbidden.");
            return null;
        }

        bool isXLink = !attrNsUtf8.IsEmpty && attrNsUtf8.SequenceEqual(SvgDefaultAllowlists.XLinkNamespaceUtf8);
        bool isXml = !attrNsUtf8.IsEmpty && !isXLink && attrNsUtf8.SequenceEqual(SvgDefaultAllowlists.XmlNamespaceUtf8);

        if (!attrNsUtf8.IsEmpty && !isXLink && !isXml)
        {
            strippedAttributes++;
            findings.Record(SvgSanitizationFindingKind.AttributeStripped, s_strictUtf8.GetString(attrLocalUtf8), "Attribute is in a disallowed namespace.");
            return null;
        }

        ReadOnlySpan<char> attrLocalChars = DecodeNameChars(attrLocalUtf8, attrNameBuf, out string? attrLocalStr);

        if (isXLink)
        {
            if (isStyleElem)
            {
                strippedAttributes++;
                findings.Record(SvgSanitizationFindingKind.AttributeStripped, "xlink:" + (attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8)), "xlink attributes are not allowed on <style> elements.");
                return null;
            }

            if (!SvgDefaultAllowlists.XLinkAttributesLookup.Contains(attrLocalChars))
            {
                strippedAttributes++;
                findings.Record(SvgSanitizationFindingKind.AttributeStripped, "xlink:" + (attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8)), "Attribute is not in the allowed xlink attribute list.");
                return null;
            }

            ReadOnlySpan<byte> xlinkValUtf8 = startTag.GetAttributeValueUtf8(index);
            bool isHref = attrLocalUtf8.SequenceEqual("href"u8);
            bool isUriAttr = isHref || attrLocalUtf8.SequenceEqual("role"u8) || attrLocalUtf8.SequenceEqual("arcrole"u8);
            if (isUriAttr)
            {
                ReadOnlySpan<char> xlinkValChars = DecodeValueChars(xlinkValUtf8, attrValBuf, out _);
                bool needFrag = isUseElem && isHref;
                if (!SvgUriAndCssSanitizer.TrySanitizeUri(
                        xlinkValChars,
                        elementLocalUtf8,
                        _allowDataImageRasterUris,
                        _allowExternalLinks,
                        needFrag,
                        out bool unchanged,
                        out string? sanitizedUri,
                        out string? fragmentId,
                        out string reason))
                {
                    blockedUris++;
                    findings.Record(SvgSanitizationFindingKind.UriBlocked, "xlink:" + (attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8)), reason);
                    return null;
                }

                if (xlinkDeclaredDepth < 0)
                {
                    writer!.AttributeUtf8("xmlns:xlink"u8, SvgDefaultAllowlists.XLinkNamespaceUtf8);
                    xlinkDeclaredDepth = writerDepth;
                }

                ReadOnlySpan<byte> qNameUtf8 = GetXLinkQualifiedNameUtf8(attrLocalUtf8);
                if (unchanged)
                    writer!.AttributeUtf8(qNameUtf8, xlinkValUtf8);
                else
                    writer!.Attribute(GetXLinkQualifiedNameString(attrLocalUtf8), sanitizedUri!);
                return needFrag ? fragmentId : null;
            }

            if (xlinkDeclaredDepth < 0)
            {
                writer!.AttributeUtf8("xmlns:xlink"u8, SvgDefaultAllowlists.XLinkNamespaceUtf8);
                xlinkDeclaredDepth = writerDepth;
            }

            writer!.AttributeUtf8(GetXLinkQualifiedNameUtf8(attrLocalUtf8), xlinkValUtf8);
            return null;
        }

        if (isXml)
        {
            if (!SvgDefaultAllowlists.XmlAttributesLookup.Contains(attrLocalChars))
            {
                strippedAttributes++;
                findings.Record(SvgSanitizationFindingKind.AttributeStripped, "xml:" + (attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8)), "Attribute is not in the allowed xml attribute list.");
                return null;
            }

            ReadOnlySpan<byte> xmlValUtf8 = startTag.GetAttributeValueUtf8(index);
            if (isStyleElem)
            {
                pendingStyleAttrs!.Add((GetXmlQualifiedNameString(attrLocalUtf8), s_strictUtf8.GetString(xmlValUtf8)));
            }
            else
            {
                writer!.AttributeUtf8(GetXmlQualifiedNameUtf8(attrLocalUtf8), xmlValUtf8);
            }
            return null;
        }

        // Unprefixed attribute.
        // Skip <style type="..."> here (validated & emitted separately by caller).
        if (isStyleElem && attrLocalUtf8.SequenceEqual("type"u8))
            return null;

        if (!_allowedAttributesLookup.Contains(attrLocalChars))
        {
            strippedAttributes++;
            findings.Record(SvgSanitizationFindingKind.AttributeStripped, attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8), "Attribute is not in the SVG allowlist.");
            return null;
        }

        ReadOnlySpan<byte> valUtf8 = startTag.GetAttributeValueUtf8(index);

        if (attrLocalUtf8.SequenceEqual("id"u8))
        {
            if (!valUtf8.IsEmpty)
            {
                string idStr = s_strictUtf8.GetString(valUtf8);
                elementId = idStr;
                if (isStyleElem)
                    pendingStyleAttrs!.Add(("id", idStr));
                else
                    writer!.AttributeUtf8("id"u8, valUtf8);
            }
            return null;
        }

        if (attrLocalUtf8.SequenceEqual("href"u8))
        {
            ReadOnlySpan<char> valChars = DecodeValueChars(valUtf8, attrValBuf, out _);
            bool needFrag = isUseElem;
            if (!SvgUriAndCssSanitizer.TrySanitizeUri(
                    valChars,
                    elementLocalUtf8,
                    _allowDataImageRasterUris,
                    _allowExternalLinks,
                    needFrag,
                    out bool unchanged,
                    out string? sanitizedUri,
                    out string? fragmentId,
                    out string reason))
            {
                blockedUris++;
                findings.Record(SvgSanitizationFindingKind.UriBlocked, "href", reason);
                return null;
            }

            if (isStyleElem)
                pendingStyleAttrs!.Add(("href", unchanged ? s_strictUtf8.GetString(valUtf8) : sanitizedUri!));
            else if (unchanged)
                writer!.AttributeUtf8("href"u8, valUtf8);
            else
                writer!.Attribute("href", sanitizedUri!);
            return needFrag ? fragmentId : null;
        }

        if (attrLocalUtf8.SequenceEqual("style"u8))
        {
            ReadOnlySpan<char> styleChars = DecodeValueChars(valUtf8, attrValBuf, out string? styleStr);
            SvgUriAndCssSanitizer.SanitizeCssDeclarations(
                styleChars,
                _allowedCssPropertiesLookup,
                ref findings,
                ref strippedCss,
                out bool unchanged,
                out string? rewritten);

            if (unchanged)
            {
                if (isStyleElem)
                    pendingStyleAttrs!.Add(("style", styleStr ?? s_strictUtf8.GetString(valUtf8)));
                else
                    writer!.AttributeUtf8("style"u8, valUtf8);
            }
            else if (rewritten is not null)
            {
                if (isStyleElem)
                    pendingStyleAttrs!.Add(("style", rewritten));
                else
                    writer!.Attribute("style", rewritten);
            }
            return null;
        }

        if (SvgDefaultAllowlists.UrlBearingAttributesLookup.Contains(attrLocalChars) &&
            !SvgUriAndCssSanitizer.IsObviouslySafeUrlBearingAttributeUtf8(valUtf8))
        {
            ReadOnlySpan<char> valChars = DecodeValueChars(valUtf8, attrValBuf, out _);
            if (!SvgUriAndCssSanitizer.TryValidateUrlBearingAttributeValue(valChars, out string reason))
            {
                blockedUris++;
                findings.Record(SvgSanitizationFindingKind.UriBlocked, attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8), reason);
                return null;
            }
        }

        if (isStyleElem)
            pendingStyleAttrs!.Add((attrLocalStr ?? s_strictUtf8.GetString(attrLocalUtf8), s_strictUtf8.GetString(valUtf8)));
        else
            writer!.AttributeUtf8(attrLocalUtf8, valUtf8);
        return null;
    }

    private static bool StartsWithOnIgnoreCase(ReadOnlySpan<byte> utf8Name) =>
        utf8Name.Length >= 2 &&
        (utf8Name[0] | 0x20) == (byte)'o' &&
        (utf8Name[1] | 0x20) == (byte)'n';

    private static ReadOnlySpan<char> DecodeNameChars(ReadOnlySpan<byte> utf8, Span<char> scratch, out string? fallback)
    {
        if (utf8.Length <= scratch.Length && Ascii.ToUtf16(utf8, scratch, out int charsWritten) == OperationStatus.Done)
        {
            fallback = null;
            return scratch[..charsWritten];
        }

        fallback = s_strictUtf8.GetString(utf8);
        return fallback.AsSpan();
    }

    private static ReadOnlySpan<char> DecodeValueChars(ReadOnlySpan<byte> utf8, Span<char> scratch, out string? fallback)
    {
        if (utf8.Length <= scratch.Length && Ascii.ToUtf16(utf8, scratch, out int charsWritten) == OperationStatus.Done)
        {
            fallback = null;
            return scratch[..charsWritten];
        }

        fallback = s_strictUtf8.GetString(utf8);
        return fallback.AsSpan();
    }

    private static ReadOnlySpan<byte> GetXLinkQualifiedNameUtf8(ReadOnlySpan<byte> localUtf8)
    {
        if (localUtf8.SequenceEqual("href"u8)) return "xlink:href"u8;
        if (localUtf8.SequenceEqual("title"u8)) return "xlink:title"u8;
        if (localUtf8.SequenceEqual("role"u8)) return "xlink:role"u8;
        if (localUtf8.SequenceEqual("arcrole"u8)) return "xlink:arcrole"u8;
        if (localUtf8.SequenceEqual("show"u8)) return "xlink:show"u8;
        if (localUtf8.SequenceEqual("type"u8)) return "xlink:type"u8;
        if (localUtf8.SequenceEqual("actuate"u8)) return "xlink:actuate"u8;
        return default;
    }

    private static string GetXLinkQualifiedNameString(ReadOnlySpan<byte> localUtf8)
    {
        if (localUtf8.SequenceEqual("href"u8)) return "xlink:href";
        if (localUtf8.SequenceEqual("title"u8)) return "xlink:title";
        if (localUtf8.SequenceEqual("role"u8)) return "xlink:role";
        if (localUtf8.SequenceEqual("arcrole"u8)) return "xlink:arcrole";
        if (localUtf8.SequenceEqual("show"u8)) return "xlink:show";
        if (localUtf8.SequenceEqual("type"u8)) return "xlink:type";
        if (localUtf8.SequenceEqual("actuate"u8)) return "xlink:actuate";
        return "xlink:" + s_strictUtf8.GetString(localUtf8);
    }

    private static ReadOnlySpan<byte> GetXmlQualifiedNameUtf8(ReadOnlySpan<byte> localUtf8) =>
        localUtf8.SequenceEqual("lang"u8) ? "xml:lang"u8 : "xml:space"u8;

    private static string GetXmlQualifiedNameString(ReadOnlySpan<byte> localUtf8) =>
        localUtf8.SequenceEqual("lang"u8) ? "xml:lang" : "xml:space";

    private static bool IsXml11DeclarationData(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("version"u8))
            return false;
        int i = 7;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= data.Length || data[i] != (byte)'=')
            return false;
        i++;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i + 4 >= data.Length)
            return false;
        byte q = data[i];
        if (q is not ((byte)'"' or (byte)'\''))
            return false;
        return data[i + 1] == (byte)'1' && data[i + 2] == (byte)'.' && data[i + 3] == (byte)'1' && data[i + 4] == q;
    }

    private static void ValidateEncodingAndBom(ReadOnlySpan<byte> utf8Svg)
    {
        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(utf8Svg);
        if (detected is not (XmlDetectedEncoding.Utf8 or XmlDetectedEncoding.Utf8WithBom))
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.InvalidEncoding,
                "Unsupported XML byte signature or encoding.");
        }

        if (utf8Svg.Length >= 4 &&
            utf8Svg[0] == 0x4C && utf8Svg[1] == 0x6F && utf8Svg[2] == 0xA7 && utf8Svg[3] == 0x94)
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.InvalidEncoding,
                "Unsupported EBCDIC XML byte signature.");
        }
    }
}

internal struct SvgFindingRecorder
{
    public List<SvgSanitizationFinding>? Findings;
    public readonly int MaxFindings;

    public SvgFindingRecorder(int maxFindings)
    {
        Findings = null;
        MaxFindings = maxFindings;
    }

    public void Record(SvgSanitizationFindingKind kind, string name, string reason)
    {
        if (MaxFindings <= 0)
            return;

        Findings ??= new List<SvgSanitizationFinding>();
        if (Findings.Count < MaxFindings)
            Findings.Add(new SvgSanitizationFinding(kind, name, reason));
    }
}
