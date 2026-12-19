using System.Buffers;
using System.Collections.Frozen;
using System.Text.Unicode;

namespace System.Text.Xml.Svg.Sanitizer;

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
    private readonly FrozenSet<string> _allowedElements;
    private readonly FrozenSet<string> _allowedAttributes;
    private readonly FrozenSet<string> _allowedCssProperties;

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

        _allowedElements = options.AllowedElements is null
            ? SvgDefaultAllowlists.Elements
            : options.AllowedElements.ToFrozenSet(StringComparer.Ordinal);
        _allowedAttributes = options.AllowedAttributes is null
            ? SvgDefaultAllowlists.Attributes
            : options.AllowedAttributes.ToFrozenSet(StringComparer.Ordinal);
        _allowedCssProperties = options.AllowedCssProperties is null
            ? SvgDefaultAllowlists.CssProperties
            : options.AllowedCssProperties.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Sanitizes a UTF-8 SVG document and returns the re-serialized UTF-8 bytes.
    /// </summary>
    /// <param name="utf8Svg">The untrusted UTF-8 SVG payload.</param>
    /// <param name="report">Receives the sanitization findings, counts, and <c>&lt;use&gt;</c> expansion metrics.</param>
    /// <returns>The sanitized, canonically re-serialized UTF-8 SVG bytes.</returns>
    public byte[] Sanitize(ReadOnlySpan<byte> utf8Svg, out SvgSanitizationReport report)
    {
        var output = new ArrayBufferWriter<byte>(Math.Min(Math.Max(utf8Svg.Length, 256), 1024 * 1024));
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
        var staging = new ArrayBufferWriter<byte>(Math.Min(Math.Max(utf8Svg.Length, 256), 1024 * 1024));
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

        byte[]? rented = null;
        Span<byte> inputBuf = maxBytes <= 1024
            ? stackalloc byte[maxBytes]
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

            var staging = new ArrayBufferWriter<byte>(Math.Min(Math.Max(byteCount, 256), 1024 * 1024));
            SanitizeCore(inputBuf[..byteCount], staging, out report);
            return s_strictUtf8.GetString(staging.WrittenSpan);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void SanitizeCore(ReadOnlySpan<byte> utf8Svg, ArrayBufferWriter<byte> output, out SvgSanitizationReport report)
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
            // Allow room for normalized xmlns and xmlns:xlink declarations added by the sanitizer.
            MaxAttributes = _maxAttributes > int.MaxValue - 2 ? int.MaxValue - 2 : _maxAttributes + 2,
            MaxDocumentBytes = Math.Max((long)_maxInputBytes * 2L, 65536L),
        };

        var findings = _maxFindings > 0 ? new List<SvgSanitizationFinding>() : null;
        int strippedElements = 0;
        int strippedAttributes = 0;
        int strippedComments = 0;
        int strippedPis = 0;
        int blockedUris = 0;
        int strippedCss = 0;

        void RecordFinding(SvgSanitizationFindingKind kind, string name, string reason)
        {
            if (findings is not null && findings.Count < _maxFindings)
                findings.Add(new SvgSanitizationFinding(kind, name, reason));
        }

        var useGraph = new SvgUseGraphValidator();
        using var nsResolver = new Utf8XmlNamespaceResolver(maxBindings: Math.Max(_maxAttributes * 2, 128), XmlVersion.Xml10);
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
                        RecordFinding(SvgSanitizationFindingKind.XmlDeclarationStripped, "xml", "Normalized to UTF-8 without XML declaration.");
                        break;

                    case XmlTokenType.Comment:
                        if (skipDepth > 0)
                            break;
                        if (_stripComments)
                        {
                            strippedComments++;
                            RecordFinding(SvgSanitizationFindingKind.CommentStripped, "#comment", "XML comments are stripped.");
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
                            RecordFinding(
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
                        string localName = s_strictUtf8.GetString(startTag.ElementLocalNameUtf8);

                        if (!rootSeen)
                        {
                            bool validRootNs = elemNsUtf8.IsEmpty || elemNsUtf8.SequenceEqual(SvgDefaultAllowlists.SvgNamespaceUtf8);
                            if (!string.Equals(localName, "svg", StringComparison.Ordinal) || !validRootNs)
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
                                RecordFinding(SvgSanitizationFindingKind.ElementStripped, localName, "Element is outside the SVG namespace.");
                                skipDepth = 1;
                                break;
                            }

                            if (string.Equals(localName, "style", StringComparison.Ordinal) && !_allowStyleElement)
                            {
                                strippedElements++;
                                RecordFinding(SvgSanitizationFindingKind.StyleElementStripped, localName, "<style> elements are disabled.");
                                skipDepth = 1;
                                break;
                            }

                            if (!_allowedElements.Contains(localName))
                            {
                                strippedElements++;
                                string reason = SvgDefaultAllowlists.ExplicitlyForbiddenElements.Contains(localName)
                                    ? "Element is forbidden for security reasons."
                                    : "Element is not in the SVG allowlist.";
                                RecordFinding(SvgSanitizationFindingKind.ElementStripped, localName, reason);
                                skipDepth = 1;
                                break;
                            }
                        }

                        if (inStyleElement)
                        {
                            // Nested elements inside <style> are never valid SVG CSS; drop subtree cleanly.
                            strippedElements++;
                            RecordFinding(SvgSanitizationFindingKind.ElementStripped, localName, "Child elements inside <style> are stripped.");
                            skipDepth = 1;
                            break;
                        }

                        bool isStyleElem = string.Equals(localName, "style", StringComparison.Ordinal);
                        if (isStyleElem)
                        {
                            // Validate optional type attribute before committing the <style> element.
                            bool styleTypeAllowed = true;
                            for (int i = 0; i < startTag.AttributeCount; i++)
                            {
                                if (startTag.GetAttributeNamespaceUriUtf8(i).IsEmpty &&
                                    startTag.GetAttributeLocalNameUtf8(i).SequenceEqual("type"u8))
                                {
                                    string styleType = s_strictUtf8.GetString(startTag.GetAttributeValueUtf8(i)).Trim();
                                    if (styleType.Length > 0 && !string.Equals(styleType, "text/css", StringComparison.OrdinalIgnoreCase))
                                    {
                                        styleTypeAllowed = false;
                                        break;
                                    }
                                }
                            }

                            if (!styleTypeAllowed)
                            {
                                strippedElements++;
                                RecordFinding(SvgSanitizationFindingKind.StyleElementStripped, "style", "<style> element type must be text/css.");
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
                            for (int i = 0; i < startTag.AttributeCount; i++)
                            {
                                ProcessAttribute(
                                    startTag,
                                    i,
                                    localName,
                                    isStyleElem: true,
                                    ref styleId,
                                    ref strippedAttributes,
                                    ref blockedUris,
                                    ref strippedCss,
                                    RecordFinding,
                                    emitAttr: (n, v) => pendingStyleAttrs.Add((n, v)),
                                    ensureXLinkDeclared: static () => { });

                                // Preserve type="text/css" if explicitly provided.
                                if (startTag.GetAttributeNamespaceUriUtf8(i).IsEmpty &&
                                    startTag.GetAttributeLocalNameUtf8(i).SequenceEqual("type"u8))
                                {
                                    string t = s_strictUtf8.GetString(startTag.GetAttributeValueUtf8(i)).Trim();
                                    if (t.Length > 0)
                                        pendingStyleAttrs.Add(("type", "text/css"));
                                }
                            }

                            useGraph.RegisterIdAndPushScope(styleId, isDefsElement: false);
                            writerDepth++;
                            break;
                        }

                        // Regular allowlisted SVG element: emit through Utf8XmlWriter.
                        bool isRoot = writerDepth == 0;
                        bool isDefs = string.Equals(localName, "defs", StringComparison.Ordinal);
                        bool isUse = string.Equals(localName, "use", StringComparison.Ordinal);

                        writer.StartElement(localName);
                        writerDepth++;

                        if (isRoot)
                        {
                            writer.Attribute("xmlns", SvgDefaultAllowlists.SvgNamespaceUri);
                        }

                        string? elementId = null;
                        bool declaredXLinkHere = false;

                        void EnsureXLinkDeclared()
                        {
                            if (xlinkDeclaredDepth < 0)
                            {
                                writer.Attribute("xmlns:xlink", SvgDefaultAllowlists.XLinkNamespaceUri);
                                xlinkDeclaredDepth = writerDepth;
                                declaredXLinkHere = true;
                            }
                        }

                        List<string>? useTargets = isUse ? new List<string>(2) : null;

                        for (int i = 0; i < startTag.AttributeCount; i++)
                        {
                            string? fragId = ProcessAttribute(
                                startTag,
                                i,
                                localName,
                                isStyleElem: false,
                                ref elementId,
                                ref strippedAttributes,
                                ref blockedUris,
                                ref strippedCss,
                                RecordFinding,
                                emitAttr: (n, v) => writer.Attribute(n, v),
                                ensureXLinkDeclared: EnsureXLinkDeclared);

                            if (isUse && fragId is not null)
                                useTargets!.Add(fragId);
                        }

                        _ = declaredXLinkHere;
                        useGraph.RegisterIdAndPushScope(elementId, isDefsElement: isDefs);

                        if (useTargets is not null)
                        {
                            for (int i = 0; i < useTargets.Count; i++)
                                useGraph.RegisterUseReference(useTargets[i]);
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
                                rawCss,
                                _allowedCssProperties,
                                RecordFinding,
                                ref strippedCss);

                            if (sanitizedCss.Length > 0)
                            {
                                writer.StartElement("style");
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
            throw new SvgSanitizationException(SvgSanitizationFailureKind.MalformedXml, ex.Message, ex);
        }

        useGraph.Validate(
            _maxUseDepth,
            _maxExpandedUseInstances,
            out int expandedUseInstances,
            out int maxObservedUseDepth);

        report = new SvgSanitizationReport(
            findings is null ? Array.Empty<SvgSanitizationFinding>() : findings,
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
        string elementLocalName,
        bool isStyleElem,
        ref string? elementId,
        ref int strippedAttributes,
        ref int blockedUris,
        ref int strippedCss,
        Action<SvgSanitizationFindingKind, string, string> recordFinding,
        Action<string, string> emitAttr,
        Action ensureXLinkDeclared)
    {

        ReadOnlySpan<byte> attrNsUtf8 = startTag.GetAttributeNamespaceUriUtf8(index);
        ReadOnlySpan<byte> attrLocalUtf8 = startTag.GetAttributeLocalNameUtf8(index);
        string attrLocal = s_strictUtf8.GetString(attrLocalUtf8);

        // Unconditionally block all on* event handler attributes regardless of namespace or custom allowlists.
        if (attrLocal.StartsWith("on", StringComparison.OrdinalIgnoreCase))
        {
            strippedAttributes++;
            recordFinding(SvgSanitizationFindingKind.AttributeStripped, attrLocal, "Event handler attributes are forbidden.");
            return null;
        }

        bool isXLink = attrNsUtf8.SequenceEqual(SvgDefaultAllowlists.XLinkNamespaceUtf8);
        bool isXml = attrNsUtf8.SequenceEqual(SvgDefaultAllowlists.XmlNamespaceUtf8);

        if (!attrNsUtf8.IsEmpty && !isXLink && !isXml)
        {
            strippedAttributes++;
            recordFinding(SvgSanitizationFindingKind.AttributeStripped, attrLocal, "Attribute is in a disallowed namespace.");
            return null;
        }

        if (isXLink)
        {
            if (isStyleElem)
            {
                strippedAttributes++;
                recordFinding(SvgSanitizationFindingKind.AttributeStripped, "xlink:" + attrLocal, "xlink attributes are not allowed on <style> elements.");
                return null;
            }

            if (!SvgDefaultAllowlists.XLinkAttributes.Contains(attrLocal))
            {
                strippedAttributes++;
                recordFinding(SvgSanitizationFindingKind.AttributeStripped, "xlink:" + attrLocal, "Attribute is not in the allowed xlink attribute list.");
                return null;
            }

            string xlinkVal = s_strictUtf8.GetString(startTag.GetAttributeValueUtf8(index));
            if (attrLocal is "href" or "role" or "arcrole")
            {
                if (!SvgUriAndCssSanitizer.TrySanitizeUri(
                        xlinkVal,
                        elementLocalName,
                        _allowDataImageRasterUris,
                        _allowExternalLinks,
                        out string sanitizedUri,
                        out string? fragmentId,
                        out string reason))
                {
                    blockedUris++;
                    recordFinding(SvgSanitizationFindingKind.UriBlocked, "xlink:" + attrLocal, reason);
                    return null;
                }

                ensureXLinkDeclared();
                emitAttr("xlink:" + attrLocal, sanitizedUri);
                return string.Equals(attrLocal, "href", StringComparison.Ordinal) ? fragmentId : null;
            }

            ensureXLinkDeclared();
            emitAttr("xlink:" + attrLocal, xlinkVal);
            return null;
        }

        if (isXml)
        {
            if (!SvgDefaultAllowlists.XmlAttributes.Contains(attrLocal))
            {
                strippedAttributes++;
                recordFinding(SvgSanitizationFindingKind.AttributeStripped, "xml:" + attrLocal, "Attribute is not in the allowed xml attribute list.");
                return null;
            }

            string xmlVal = s_strictUtf8.GetString(startTag.GetAttributeValueUtf8(index));
            emitAttr("xml:" + attrLocal, xmlVal);
            return null;
        }

        // Unprefixed attribute.
        // Skip <style type="..."> here (validated & emitted separately by caller).
        if (isStyleElem && string.Equals(attrLocal, "type", StringComparison.Ordinal))
            return null;

        if (!_allowedAttributes.Contains(attrLocal))
        {
            strippedAttributes++;
            recordFinding(SvgSanitizationFindingKind.AttributeStripped, attrLocal, "Attribute is not in the SVG allowlist.");
            return null;
        }

        string value = s_strictUtf8.GetString(startTag.GetAttributeValueUtf8(index));

        if (string.Equals(attrLocal, "id", StringComparison.Ordinal))
        {
            if (value.Length > 0)
            {
                elementId = value;
                emitAttr("id", value);
            }
            return null;
        }

        if (string.Equals(attrLocal, "href", StringComparison.Ordinal))
        {
            if (!SvgUriAndCssSanitizer.TrySanitizeUri(
                    value,
                    elementLocalName,
                    _allowDataImageRasterUris,
                    _allowExternalLinks,
                    out string sanitizedUri,
                    out string? fragmentId,
                    out string reason))
            {
                blockedUris++;
                recordFinding(SvgSanitizationFindingKind.UriBlocked, "href", reason);
                return null;
            }

            emitAttr("href", sanitizedUri);
            return fragmentId;
        }

        if (string.Equals(attrLocal, "style", StringComparison.Ordinal))
        {
            string sanitizedStyle = SvgUriAndCssSanitizer.SanitizeCssDeclarations(
                value,
                _allowedCssProperties,
                recordFinding,
                ref strippedCss);

            if (sanitizedStyle.Length > 0)
                emitAttr("style", sanitizedStyle);
            return null;
        }

        if (SvgDefaultAllowlists.UrlBearingAttributes.Contains(attrLocal))
        {
            if (!SvgUriAndCssSanitizer.TryValidateUrlBearingAttributeValue(value, out string reason))
            {
                blockedUris++;
                recordFinding(SvgSanitizationFindingKind.UriBlocked, attrLocal, reason);
                return null;
            }
        }

        emitAttr(attrLocal, value);
        return null;
    }

    private static void ValidateEncodingAndBom(ReadOnlySpan<byte> utf8Svg)
    {
        if (utf8Svg.Length >= 4)
        {
            uint magic4 = ((uint)utf8Svg[0] << 24) | ((uint)utf8Svg[1] << 16) | ((uint)utf8Svg[2] << 8) | utf8Svg[3];
            if (magic4 is 0x0000FEFFu or 0xFFFE0000u or 0x0000003Cu or 0x3C000000u or 0x3C003F00u or 0x003C003Fu or 0x4C6FA794u)
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.InvalidEncoding,
                    "Unsupported XML byte signature or encoding.");
            }
        }

        if (utf8Svg.Length >= 2)
        {
            if ((utf8Svg[0] == 0xFF && utf8Svg[1] == 0xFE) ||
                (utf8Svg[0] == 0xFE && utf8Svg[1] == 0xFF))
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.InvalidEncoding,
                    "UTF-16 BOM is not supported.");
            }
        }

        if (!Utf8.IsValid(utf8Svg))
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.InvalidEncoding,
                "Input SVG contains invalid UTF-8 byte sequences.");
        }
    }
}
