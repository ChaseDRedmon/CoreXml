using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using CoreXml.Dom;
using CoreXml.Internal;

namespace CoreXml.XInclude;

/// <summary>
/// Opt-in W3C XInclude 1.0 / 1.1 processor (<c>http://www.w3.org/2001/XInclude</c>).
/// Strictly requires an explicit caller-supplied <see cref="IXmlIncludeResolver"/> for external resources
/// and enforces inclusion depth, resource count, byte budgets, and circular inclusion detection.
/// </summary>
public static class XmlIncludeProcessor
{
    /// <summary>The W3C XInclude 1.0 / 1.1 namespace URI.</summary>
    public const string XIncludeNamespace = "http://www.w3.org/2001/XInclude";

    /// <summary>The W3C XInclude 1.1 local-attributes namespace URI.</summary>
    public const string XIncludeLocalAttributesNamespace = "http://www.w3.org/2001/XInclude/local-attributes";

    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    /// <summary>Processes XInclude directives in <paramref name="utf8Xml"/> and writes the resolved UTF-8 XML to <paramref name="destination"/>.</summary>
    public static void Process(ReadOnlySpan<byte> utf8Xml, IBufferWriter<byte> destination, XmlIncludeOptions options)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        using XmlDocument rootDoc = ParseIncludedXmlDocument(utf8Xml, options.BaseUri, options, isRoot: true);
        var state = new ProcessorState(options, utf8Xml.Length);
        state.RunSync(rootDoc, destination);
    }

    /// <summary>Processes XInclude directives in <paramref name="utf8Xml"/> and returns the resolved UTF-8 XML bytes.</summary>
    public static byte[] ProcessToUtf8Bytes(ReadOnlySpan<byte> utf8Xml, XmlIncludeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int initialCap = (int)Math.Min(Math.Clamp(utf8Xml.Length, 256, 65536), options.MaxOutputBytes);
        using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
        Process(utf8Xml, buffer, options);
        return buffer.ToArray();
    }

    /// <summary>Processes XInclude directives in <paramref name="xml"/> and returns the resolved XML string.</summary>
    public static string Process(string xml, XmlIncludeOptions options)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        ThrowIfRootExceedsTotalInputBytes(xml.Length, options);
        if (xml.Length > 0 && xml[0] == '\uFEFF')
            throw new XmlProcessingException("Malformed XML in source document: Leading U+FEFF (BOM) is not permitted in a string XML input.");
        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, maxBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int inputLen, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new XmlProcessingException("Malformed XML in source document: Invalid UTF-16 surrogate in XML input.");
            int initialCap = (int)Math.Min(Math.Clamp(inputLen, 256, 65536), options.MaxOutputBytes);
            using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
            Process(rented.AsSpan(0, inputLen), buffer, options);
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Processes XInclude directives in <paramref name="utf8Xml"/> and parses the result into an <see cref="XmlDocument"/>.</summary>
    public static XmlDocument ProcessToDocument(
        ReadOnlySpan<byte> utf8Xml,
        XmlIncludeOptions options,
        XmlDocumentOptions? documentOptions = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        int initialCap = (int)Math.Min(Math.Clamp(utf8Xml.Length, 256, 65536), options.MaxOutputBytes);
        using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
        Process(utf8Xml, buffer, options);
        return XmlDocument.Parse(buffer.WrittenSpan, ResolveOutputDocumentOptions(options, documentOptions));
    }

    /// <summary>Asynchronously processes XInclude directives in <paramref name="utf8Xml"/> and returns the resolved UTF-8 XML bytes.</summary>
    public static async ValueTask<byte[]> ProcessToUtf8BytesAsync(
        ReadOnlyMemory<byte> utf8Xml,
        XmlIncludeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        int initialCap = (int)Math.Min(Math.Clamp(utf8Xml.Length, 256, 65536), options.MaxOutputBytes);
        using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
        using XmlDocument rootDoc = ParseIncludedXmlDocument(utf8Xml.Span, options.BaseUri, options, isRoot: true);
        var state = new ProcessorState(options, utf8Xml.Length);
        await state.RunAsync(rootDoc, buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    /// <summary>Asynchronously processes XInclude directives in <paramref name="xml"/> and returns the resolved XML string.</summary>
    public static async ValueTask<string> ProcessAsync(
        string xml,
        XmlIncludeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfRootExceedsTotalInputBytes(xml.Length, options);
        if (xml.Length > 0 && xml[0] == '\uFEFF')
            throw new XmlProcessingException("Malformed XML in source document: Leading U+FEFF (BOM) is not permitted in a string XML input.");

        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, maxBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int inputLen, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new XmlProcessingException("Malformed XML in source document: Invalid UTF-16 surrogate in XML input.");
            int initialCap = (int)Math.Min(Math.Clamp(inputLen, 256, 65536), options.MaxOutputBytes);
            using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
            using XmlDocument rootDoc = ParseIncludedXmlDocument(rented.AsSpan(0, inputLen), options.BaseUri, options, isRoot: true);
            var state = new ProcessorState(options, inputLen);
            await state.RunAsync(rootDoc, buffer, cancellationToken).ConfigureAwait(false);
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Asynchronously processes XInclude directives from <paramref name="utf8Xml"/> into <paramref name="destination"/> without closing either stream.</summary>
    public static async ValueTask ProcessAsync(
        Stream utf8Xml,
        Stream destination,
        XmlIncludeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        using var inputBuffer = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        await ReadStreamBoundedIntoAsync(utf8Xml, inputBuffer, options.MaxTotalInputBytes, cancellationToken).ConfigureAwait(false);
        int initialCap = (int)Math.Min(Math.Clamp(inputBuffer.WrittenSpan.Length, 256, 65536), options.MaxOutputBytes);
        using var outputBuffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
        using XmlDocument rootDoc = ParseIncludedXmlDocument(inputBuffer.WrittenSpan, options.BaseUri, options, isRoot: true);
        var state = new ProcessorState(options, inputBuffer.WrittenSpan.Length);
        await state.RunAsync(rootDoc, outputBuffer, cancellationToken).ConfigureAwait(false);
        await outputBuffer.WriteToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously processes XInclude directives in <paramref name="utf8Xml"/> and parses the result into an <see cref="XmlDocument"/>.</summary>
    public static async ValueTask<XmlDocument> ProcessToDocumentAsync(
        ReadOnlyMemory<byte> utf8Xml,
        XmlIncludeOptions options,
        XmlDocumentOptions? documentOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        int initialCap = (int)Math.Min(Math.Clamp(utf8Xml.Length, 256, 65536), options.MaxOutputBytes);
        using var buffer = new XmlPooledBufferWriter(Math.Max(1, initialCap));
        using XmlDocument rootDoc = ParseIncludedXmlDocument(utf8Xml.Span, options.BaseUri, options, isRoot: true);
        var state = new ProcessorState(options, utf8Xml.Length);
        await state.RunAsync(rootDoc, buffer, cancellationToken).ConfigureAwait(false);
        return XmlDocument.Parse(buffer.WrittenSpan, ResolveOutputDocumentOptions(options, documentOptions));
    }

    private static XmlDocumentOptions ResolveOutputDocumentOptions(XmlIncludeOptions options, XmlDocumentOptions? documentOptions)
    {
        if (documentOptions is not null)
            return documentOptions;

        int maxBytes = (int)Math.Min(int.MaxValue, options.MaxOutputBytes);
        return new XmlDocumentOptions
        {
            ReaderOptions = new Utf8XmlReaderOptions
            {
                Version = options.XmlVersion,
                Edition = options.XmlEdition,
                MaxDepth = options.MaxElementDepth,
            },
            MaxDocumentBytes = maxBytes,
            BaseUri = options.BaseUri,
        };
    }

    private static void ThrowIfRootExceedsTotalInputBytes(long byteLength, XmlIncludeOptions options)
    {
        if (byteLength > options.MaxTotalInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"XInclude total input size exceeds the limit of {options.MaxTotalInputBytes} bytes."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    private static XmlDocument ParseIncludedXmlDocument(ReadOnlySpan<byte> rawBytes, string baseUri, XmlIncludeOptions options, bool isRoot, bool alreadyUtf8 = false)
    {
        if (isRoot)
            ThrowIfRootExceedsTotalInputBytes(rawBytes.Length, options);

        ReadOnlySpan<byte> utf8Bytes = rawBytes;
        byte[]? transcoded = null;
        if (!alreadyUtf8 && !rawBytes.IsEmpty)
        {
            transcoded = TranscodeToUtf8IfNeeded(rawBytes, options);
            if (transcoded is not null)
                utf8Bytes = transcoded;
        }

        if (isRoot)
            ThrowIfRootExceedsTotalInputBytes(utf8Bytes.Length, options);

        int maxBytes = (int)Math.Min(int.MaxValue, isRoot ? options.MaxTotalInputBytes : options.MaxResourceBytes);
        var docOptions = new XmlDocumentOptions
        {
            ReaderOptions = new Utf8XmlReaderOptions
            {
                Version = options.XmlVersion,
                Edition = options.XmlEdition,
                MaxDepth = options.MaxElementDepth,
            },
            MaxDocumentBytes = maxBytes,
            BaseUri = baseUri,
            XmlIdMode = XmlIdProcessingMode.None,
        };

        try
        {
            return XmlDocument.Parse(utf8Bytes, docOptions);
        }
        catch (FormatException ex)
        {
            throw new XmlProcessingException($"Malformed XML in {(isRoot ? "source" : "included")} document: {ex.Message}", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is
            XmlProcessingFailureKind.MaxDepthExceeded or
            XmlProcessingFailureKind.MaxNameLengthExceeded or
            XmlProcessingFailureKind.MaxAttributesExceeded or
            XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
            XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new XmlProcessingException($"XML document limit exceeded in {(isRoot ? "source" : "included")} document: {ex.Message}", ex.FailureKind, ex);
        }
        catch (XmlProcessingException ex)
        {
            throw new XmlProcessingException($"Malformed XML in {(isRoot ? "source" : "included")} document: {ex.Message}", ex.FailureKind, ex);
        }
    }

    private static byte[]? TranscodeToUtf8IfNeeded(ReadOnlySpan<byte> rawBytes, XmlIncludeOptions options)
    {
        try
        {
            return XmlEncoding.TranscodeXmlBufferToUtf8(rawBytes, options.EncodingProvider, allowUtf32: true);
        }
        catch (NotSupportedException ex)
        {
            throw new XmlProcessingException($"{ex.Message} (in included document).", ex);
        }
        catch (FormatException ex)
        {
            throw new XmlProcessingException($"Invalid XML encoding declaration or BOM: {ex.Message}", ex);
        }
        catch (DecoderFallbackException ex)
        {
            throw new XmlProcessingException($"Invalid byte sequence in XML document: {ex.Message}", ex);
        }
    }

    private static string DecodeStrict(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        try
        {
            return encoding.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new XmlProcessingException($"Invalid byte sequence for encoding '{encoding.WebName}': {ex.Message}", ex);
        }
    }

    private static byte[] ReadStreamBounded(Stream stream, long maxBytes)
    {
        using var buffer = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        long total = 0;
        while (true)
        {
            long remaining = maxBytes - total;
            int toRead = remaining == 0 ? 1 : (int)Math.Min(4096, remaining);
            Span<byte> dest = buffer.GetSpan(toRead);
            int read = stream.Read(dest[..toRead]);
            if (read == 0)
                break;
            if (remaining == 0 || read > remaining)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {maxBytes} bytes."));
            buffer.Advance(read);
            total += read;
        }
        return buffer.ToArray();
    }

    private static async ValueTask<byte[]> ReadStreamBoundedAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        await ReadStreamBoundedIntoAsync(stream, buffer, maxBytes, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static async ValueTask ReadStreamBoundedIntoAsync(Stream stream, XmlPooledBufferWriter buffer, long maxBytes, CancellationToken cancellationToken)
    {
        long total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long remaining = maxBytes - total;
            int toRead = remaining == 0 ? 1 : (int)Math.Min(4096, remaining);
            Memory<byte> dest = buffer.GetMemory(toRead);
            int read = await stream.ReadAsync(dest[..toRead], cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            if (remaining == 0 || read > remaining)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {maxBytes} bytes."));
            buffer.Advance(read);
            total += read;
        }
    }

    private readonly record struct ActiveInclude(
        string Uri,
        string Fragment,
        bool IsSameDocument,
        int CallSiteOrder,
        int TargetStartOrder,
        int TargetEndOrder);

    private sealed class ProcessorState
    {
        private readonly XmlIncludeOptions _options;
        private readonly List<ActiveInclude> _activeIncludes = [];
        private readonly List<(string Prefix, string Uri, int Depth)> _outputNamespaces = [];
        private int _outputDepth;
        private int _includedDocuments;
        private long _totalInputBytes;

        internal ProcessorState(XmlIncludeOptions options, long initialInputBytes)
        {
            if (initialInputBytes > options.MaxTotalInputBytes)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"XInclude total input size exceeds the limit of {options.MaxTotalInputBytes} bytes."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
            _options = options;
            _totalInputBytes = initialInputBytes;
        }

        internal void RunSync(XmlDocument rootDoc, IBufferWriter<byte> destination)
        {
            using var writer = CreateOutputWriter(destination);
            if (_options.XmlVersion == XmlVersion.Xml11)
                writer.XmlDeclaration(includeEncoding: false, standalone: null);

            _activeIncludes.Add(new ActiveInclude(StripFragment(_options.BaseUri), string.Empty, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: 0, TargetEndOrder: int.MaxValue));
            try
            {
                string rootLang = string.Empty;
                foreach (XmlNodeView node in rootDoc.EnumerateDocumentNodes())
                {
                    if (node.Kind == XmlDomNodeKind.Element)
                        ProcessElementSync(node.AsElement(), writer, _options.BaseUri, rootLang, includeDepth: 0, fixup: default);
                    else
                        WriteNonElementNode(node, writer);
                }
                writer.Complete();
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
            {
                throw new XmlProcessingException($"XInclude output generation failed: {ex.Message}", ex);
            }
            finally
            {
                _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
            }
        }

        internal async ValueTask RunAsync(XmlDocument rootDoc, IBufferWriter<byte> destination, CancellationToken cancellationToken)
        {
            using var writer = CreateOutputWriter(destination);
            if (_options.XmlVersion == XmlVersion.Xml11)
                writer.XmlDeclaration(includeEncoding: false, standalone: null);

            _activeIncludes.Add(new ActiveInclude(StripFragment(_options.BaseUri), string.Empty, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: 0, TargetEndOrder: int.MaxValue));
            try
            {
                string rootLang = string.Empty;
                foreach (XmlNodeView node in rootDoc.EnumerateDocumentNodes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (node.Kind == XmlDomNodeKind.Element)
                        await ProcessElementAsync(node.AsElement(), writer, _options.BaseUri, rootLang, includeDepth: 0, fixup: default, cancellationToken).ConfigureAwait(false);
                    else
                        WriteNonElementNode(node, writer);
                }
                writer.Complete();
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
            {
                throw new XmlProcessingException($"XInclude output generation failed: {ex.Message}", ex);
            }
            finally
            {
                _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
            }
        }

        private Utf8XmlWriter CreateOutputWriter(IBufferWriter<byte> destination) =>
            new(destination, new XmlWriterOptions
            {
                XmlVersion = _options.XmlVersion,
                XmlEdition = _options.XmlEdition,
                MaxDepth = _options.MaxElementDepth,
                MaxNameLength = 4096,
                MaxAttributes = 256,
                MaxDocumentBytes = _options.MaxOutputBytes,
                NamespaceMode = true,
                LexicalMode = true,
            });

        private void ProcessElementSync(
            XmlElementView element,
            Utf8XmlWriter writer,
            string currentBaseUri,
            string currentLang,
            int includeDepth,
            in IncludeTopLevelFixup fixup)
        {
            if (IsXIncludeElement(element, "include"))
            {
                ProcessIncludeSync(element, writer, currentBaseUri, currentLang, includeDepth);
                return;
            }
            if (IsXIncludeElement(element, "fallback"))
                ThrowHelper.ThrowXmlProcessingException("An <xi:fallback> element may appear only as a direct child of <xi:include>.");

            string elementBase = fixup.IsIncludedRoot
                ? currentBaseUri
                : (element.TryGetAttribute("base", out string? rawBase, XmlNamespace)
                    ? StripFragment(XmlBaseUri.Resolve(currentBaseUri, rawBase))
                    : currentBaseUri);
            string elementLang = fixup.IsIncludedRoot
                ? currentLang
                : (element.TryGetAttribute("lang", out string? rawLang, XmlNamespace)
                    ? rawLang
                    : currentLang);

            int savedNsCount = BeginOutputElement(element, writer, fixup);
            try
            {
                foreach (XmlNodeView child in element.EnumerateNodes())
                {
                    if (child.Kind == XmlDomNodeKind.Element)
                        ProcessElementSync(child.AsElement(), writer, elementBase, elementLang, includeDepth, fixup: default);
                    else
                        WriteNonElementNode(child, writer);
                }
                writer.EndElement();
            }
            finally
            {
                EndOutputElement(savedNsCount);
            }
        }

        private async ValueTask ProcessElementAsync(
            XmlElementView element,
            Utf8XmlWriter writer,
            string currentBaseUri,
            string currentLang,
            int includeDepth,
            IncludeTopLevelFixup fixup,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsXIncludeElement(element, "include"))
            {
                await ProcessIncludeAsync(element, writer, currentBaseUri, currentLang, includeDepth, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (IsXIncludeElement(element, "fallback"))
                ThrowHelper.ThrowXmlProcessingException("An <xi:fallback> element may appear only as a direct child of <xi:include>.");

            string elementBase = fixup.IsIncludedRoot
                ? currentBaseUri
                : (element.TryGetAttribute("base", out string? rawBase, XmlNamespace)
                    ? StripFragment(XmlBaseUri.Resolve(currentBaseUri, rawBase))
                    : currentBaseUri);
            string elementLang = fixup.IsIncludedRoot
                ? currentLang
                : (element.TryGetAttribute("lang", out string? rawLang, XmlNamespace)
                    ? rawLang
                    : currentLang);

            int savedNsCount = BeginOutputElement(element, writer, fixup);
            try
            {
                foreach (XmlNodeView child in element.EnumerateNodes())
                {
                    if (child.Kind == XmlDomNodeKind.Element)
                        await ProcessElementAsync(child.AsElement(), writer, elementBase, elementLang, includeDepth, fixup: default, cancellationToken).ConfigureAwait(false);
                    else
                        WriteNonElementNode(child, writer);
                }
                writer.EndElement();
            }
            finally
            {
                EndOutputElement(savedNsCount);
            }
        }

        private void ProcessIncludeSync(
            XmlElementView includeElem,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth)
        {
            IncludeDirective directive = ParseIncludeDirective(includeElem, parentBaseUri, parentLang);

            if (includeDepth + 1 > _options.MaxIncludeDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude nesting depth exceeds the limit of {_options.MaxIncludeDepth}."));

            if (directive.IsSameDocument)
            {
                ProcessSameDocumentIncludeSync(includeElem, directive, writer, parentBaseUri, parentLang, includeDepth);
                return;
            }

            if (_options.Resolver is null)
                ThrowHelper.ThrowXmlProcessingException("XInclude external inclusion requires an explicit IXmlIncludeResolver (implicit I/O is prohibited).");

            if (++_includedDocuments > _options.MaxIncludedDocuments)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude included document count exceeds the limit of {_options.MaxIncludedDocuments}."));

            if (directive.ParseMode == XmlIncludeParseMode.Xml)
                CheckCircularExternalInclude(directive.ResolvedUri, directive.Fragment);

            XmlIncludeResource? resource = ResolveResourceSync(directive.Request);
            if (resource is null)
            {
                InvokeFallbackOrThrowSync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth);
                return;
            }

            using (resource)
            {
                string effectiveDocBase = !string.IsNullOrEmpty(resource.ResolvedUri)
                    ? StripFragment(resource.ResolvedUri)
                    : directive.ResolvedUri;

                if (directive.ParseMode == XmlIncludeParseMode.Text)
                {
                    string? text;
                    try
                    {
                        text = ReadAndDecodeTextResourceSync(resource, directive);
                    }
                    catch (IOException)
                    {
                        InvokeFallbackOrThrowSync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth);
                        return;
                    }
                    writer.Text(text);
                    return;
                }

                if (!string.Equals(effectiveDocBase, directive.ResolvedUri, StringComparison.Ordinal))
                    CheckCircularExternalInclude(effectiveDocBase, directive.Fragment);

                byte[] xmlBytes;
                try
                {
                    xmlBytes = ReadResourceBytesSync(resource, forXml: true);
                }
                catch (IOException)
                {
                    InvokeFallbackOrThrowSync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth);
                    return;
                }

                using XmlDocument includedDoc = ParseIncludedXmlDocument(xmlBytes, effectiveDocBase, _options, isRoot: false, alreadyUtf8: resource.HasText);

                if (directive.Fragment.Length == 0)
                {
                    _activeIncludes.Add(new ActiveInclude(effectiveDocBase, string.Empty, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: 0, TargetEndOrder: int.MaxValue));
                    try
                    {
                        string includedRootBase = includedDoc.RootElement.ResolveBaseUri();
                        IncludeTopLevelFixup fixup = BuildTopLevelFixup(includedDoc.RootElement, includedRootBase, parentBaseUri, parentLang, directive);
                        foreach (XmlNodeView docNode in includedDoc.EnumerateDocumentNodes())
                        {
                            if (docNode.Kind == XmlDomNodeKind.Element)
                                ProcessElementSync(docNode.AsElement(), writer, includedRootBase, ResolveXmlLang(docNode.AsElement()), includeDepth + 1, fixup);
                            else
                                WriteNonElementNode(docNode, writer);
                        }
                    }
                    finally
                    {
                        _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
                    }
                }
                else
                {
                    if (!TryResolveXPointer(includedDoc, directive.Fragment, _options.XmlEdition, out XmlElementView target))
                    {
                        InvokeFallbackOrThrowSync(directive.Fallback, directive.ResolvedUri + "#" + directive.Fragment, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth);
                        return;
                    }

                    CheckCircularExternalTarget(effectiveDocBase, target.DocumentOrder, target.SubtreeEndOrder);
                    _activeIncludes.Add(new ActiveInclude(effectiveDocBase, directive.Fragment, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: target.DocumentOrder, TargetEndOrder: target.SubtreeEndOrder));
                    try
                    {
                        string targetBase = target.ResolveBaseUri();
                        IncludeTopLevelFixup fixup = BuildTopLevelFixup(target, targetBase, parentBaseUri, parentLang, directive);
                        ProcessElementSync(target, writer, targetBase, ResolveXmlLang(target), includeDepth + 1, fixup);
                    }
                    finally
                    {
                        _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
                    }
                }
            }
        }

        private async ValueTask ProcessIncludeAsync(
            XmlElementView includeElem,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth,
            CancellationToken cancellationToken)
        {
            IncludeDirective directive = ParseIncludeDirective(includeElem, parentBaseUri, parentLang);

            if (includeDepth + 1 > _options.MaxIncludeDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude nesting depth exceeds the limit of {_options.MaxIncludeDepth}."));

            if (directive.IsSameDocument)
            {
                await ProcessSameDocumentIncludeAsync(includeElem, directive, writer, parentBaseUri, parentLang, includeDepth, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (_options.Resolver is null)
                ThrowHelper.ThrowXmlProcessingException("XInclude external inclusion requires an explicit IXmlIncludeResolver (implicit I/O is prohibited).");

            if (++_includedDocuments > _options.MaxIncludedDocuments)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude included document count exceeds the limit of {_options.MaxIncludedDocuments}."));

            if (directive.ParseMode == XmlIncludeParseMode.Xml)
                CheckCircularExternalInclude(directive.ResolvedUri, directive.Fragment);

            XmlIncludeResource? resource = await ResolveResourceAsync(directive.Request, cancellationToken).ConfigureAwait(false);
            if (resource is null)
            {
                await InvokeFallbackOrThrowAsync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth, cancellationToken).ConfigureAwait(false);
                return;
            }

            using (resource)
            {
                string effectiveDocBase = !string.IsNullOrEmpty(resource.ResolvedUri)
                    ? StripFragment(resource.ResolvedUri)
                    : directive.ResolvedUri;

                if (directive.ParseMode == XmlIncludeParseMode.Text)
                {
                    string text;
                    try
                    {
                        text = await ReadAndDecodeTextResourceAsync(resource, directive, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        await InvokeFallbackOrThrowAsync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    writer.Text(text);
                    return;
                }

                if (!string.Equals(effectiveDocBase, directive.ResolvedUri, StringComparison.Ordinal))
                    CheckCircularExternalInclude(effectiveDocBase, directive.Fragment);

                byte[] xmlBytes;
                try
                {
                    xmlBytes = await ReadResourceBytesAsync(resource, forXml: true, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    await InvokeFallbackOrThrowAsync(directive.Fallback, directive.ResolvedUri, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth, cancellationToken).ConfigureAwait(false);
                    return;
                }

                using XmlDocument includedDoc = ParseIncludedXmlDocument(xmlBytes, effectiveDocBase, _options, isRoot: false, alreadyUtf8: resource.HasText);

                if (directive.Fragment.Length == 0)
                {
                    _activeIncludes.Add(new ActiveInclude(effectiveDocBase, string.Empty, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: 0, TargetEndOrder: int.MaxValue));
                    try
                    {
                        string includedRootBase = includedDoc.RootElement.ResolveBaseUri();
                        IncludeTopLevelFixup fixup = BuildTopLevelFixup(includedDoc.RootElement, includedRootBase, parentBaseUri, parentLang, directive);
                        foreach (XmlNodeView docNode in includedDoc.EnumerateDocumentNodes())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (docNode.Kind == XmlDomNodeKind.Element)
                                await ProcessElementAsync(docNode.AsElement(), writer, includedRootBase, ResolveXmlLang(docNode.AsElement()), includeDepth + 1, fixup, cancellationToken).ConfigureAwait(false);
                            else
                                WriteNonElementNode(docNode, writer);
                        }
                    }
                    finally
                    {
                        _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
                    }
                }
                else
                {
                    if (!TryResolveXPointer(includedDoc, directive.Fragment, _options.XmlEdition, out XmlElementView target))
                    {
                        await InvokeFallbackOrThrowAsync(directive.Fallback, directive.ResolvedUri + "#" + directive.Fragment, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    CheckCircularExternalTarget(effectiveDocBase, target.DocumentOrder, target.SubtreeEndOrder);
                    _activeIncludes.Add(new ActiveInclude(effectiveDocBase, directive.Fragment, IsSameDocument: false, CallSiteOrder: -1, TargetStartOrder: target.DocumentOrder, TargetEndOrder: target.SubtreeEndOrder));
                    try
                    {
                        string targetBase = target.ResolveBaseUri();
                        IncludeTopLevelFixup fixup = BuildTopLevelFixup(target, targetBase, parentBaseUri, parentLang, directive);
                        await ProcessElementAsync(target, writer, targetBase, ResolveXmlLang(target), includeDepth + 1, fixup, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
                    }
                }
            }
        }

        private void ProcessSameDocumentIncludeSync(
            XmlElementView includeElem,
            IncludeDirective directive,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth)
        {
            if (++_includedDocuments > _options.MaxIncludedDocuments)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude included document count exceeds the limit of {_options.MaxIncludedDocuments}."));

            string currentDocUri = _activeIncludes[^1].Uri;
            CheckCircularSameDocumentFragment(directive.Fragment);

            if (!TryResolveXPointer(includeElem.OwnerDocument, directive.Fragment, _options.XmlEdition, out XmlElementView target))
            {
                InvokeFallbackOrThrowSync(directive.Fallback, "#" + directive.Fragment, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth);
                return;
            }

            CheckCircularSameDocumentTarget(includeElem.DocumentOrder, target.DocumentOrder, target.SubtreeEndOrder);

            _activeIncludes.Add(new ActiveInclude(currentDocUri, directive.Fragment, IsSameDocument: true, CallSiteOrder: includeElem.DocumentOrder, TargetStartOrder: target.DocumentOrder, TargetEndOrder: target.SubtreeEndOrder));
            try
            {
                string targetBase = target.ResolveBaseUri();
                IncludeTopLevelFixup fixup = BuildTopLevelFixup(target, targetBase, parentBaseUri, parentLang, directive);
                ProcessElementSync(target, writer, targetBase, ResolveXmlLang(target), includeDepth + 1, fixup);
            }
            finally
            {
                _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
            }
        }

        private async ValueTask ProcessSameDocumentIncludeAsync(
            XmlElementView includeElem,
            IncludeDirective directive,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth,
            CancellationToken cancellationToken)
        {
            if (++_includedDocuments > _options.MaxIncludedDocuments)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude included document count exceeds the limit of {_options.MaxIncludedDocuments}."));

            string currentDocUri = _activeIncludes[^1].Uri;
            CheckCircularSameDocumentFragment(directive.Fragment);

            if (!TryResolveXPointer(includeElem.OwnerDocument, directive.Fragment, _options.XmlEdition, out XmlElementView target))
            {
                await InvokeFallbackOrThrowAsync(directive.Fallback, "#" + directive.Fragment, writer, directive.EffectiveBaseUri, directive.EffectiveLang, includeDepth, cancellationToken).ConfigureAwait(false);
                return;
            }

            CheckCircularSameDocumentTarget(includeElem.DocumentOrder, target.DocumentOrder, target.SubtreeEndOrder);

            _activeIncludes.Add(new ActiveInclude(currentDocUri, directive.Fragment, IsSameDocument: true, CallSiteOrder: includeElem.DocumentOrder, TargetStartOrder: target.DocumentOrder, TargetEndOrder: target.SubtreeEndOrder));
            try
            {
                string targetBase = target.ResolveBaseUri();
                IncludeTopLevelFixup fixup = BuildTopLevelFixup(target, targetBase, parentBaseUri, parentLang, directive);
                await ProcessElementAsync(target, writer, targetBase, ResolveXmlLang(target), includeDepth + 1, fixup, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _activeIncludes.RemoveAt(_activeIncludes.Count - 1);
            }
        }

        private void InvokeFallbackOrThrowSync(
            XmlElementView? fallback,
            string targetDescription,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth)
        {
            if (!fallback.HasValue)
                ThrowHelper.ThrowXmlProcessingException($"XInclude resource error for '{targetDescription}' and no <xi:fallback> was provided.");

            if (includeDepth + 1 > _options.MaxIncludeDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude nesting depth exceeds the limit of {_options.MaxIncludeDepth}."));

            XmlElementView fb = fallback.Value;
            string fbBase = fb.TryGetAttribute("base", out string? rawBase, XmlNamespace)
                ? StripFragment(XmlBaseUri.Resolve(parentBaseUri, rawBase))
                : parentBaseUri;
            string fbLang = fb.TryGetAttribute("lang", out string? rawLang, XmlNamespace)
                ? rawLang
                : parentLang;

            foreach (XmlNodeView child in fb.EnumerateNodes())
            {
                if (child.Kind == XmlDomNodeKind.Element)
                    ProcessElementSync(child.AsElement(), writer, fbBase, fbLang, includeDepth + 1, fixup: default);
                else
                    WriteNonElementNode(child, writer);
            }
        }

        private async ValueTask InvokeFallbackOrThrowAsync(
            XmlElementView? fallback,
            string targetDescription,
            Utf8XmlWriter writer,
            string parentBaseUri,
            string parentLang,
            int includeDepth,
            CancellationToken cancellationToken)
        {
            if (!fallback.HasValue)
                ThrowHelper.ThrowXmlProcessingException($"XInclude resource error for '{targetDescription}' and no <xi:fallback> was provided.");

            if (includeDepth + 1 > _options.MaxIncludeDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude nesting depth exceeds the limit of {_options.MaxIncludeDepth}."));

            XmlElementView fb = fallback.Value;
            string fbBase = fb.TryGetAttribute("base", out string? rawBase, XmlNamespace)
                ? StripFragment(XmlBaseUri.Resolve(parentBaseUri, rawBase))
                : parentBaseUri;
            string fbLang = fb.TryGetAttribute("lang", out string? rawLang, XmlNamespace)
                ? rawLang
                : parentLang;

            foreach (XmlNodeView child in fb.EnumerateNodes())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (child.Kind == XmlDomNodeKind.Element)
                    await ProcessElementAsync(child.AsElement(), writer, fbBase, fbLang, includeDepth + 1, fixup: default, cancellationToken).ConfigureAwait(false);
                else
                    WriteNonElementNode(child, writer);
            }
        }

        private XmlIncludeResource? ResolveResourceSync(XmlIncludeRequest request)
        {
            try
            {
                return _options.Resolver!.Resolve(request);
            }
            catch (Exception ex) when (ex is IOException or KeyNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private async ValueTask<XmlIncludeResource?> ResolveResourceAsync(XmlIncludeRequest request, CancellationToken cancellationToken)
        {
            try
            {
                return await _options.Resolver!.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or KeyNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private byte[] ReadResourceBytesSync(XmlIncludeResource resource, bool forXml = false)
        {
            long remaining = _options.MaxTotalInputBytes - _totalInputBytes;
            long limit = Math.Min(_options.MaxResourceBytes, remaining);

            byte[] data;
            if (resource.HasText)
            {
                if (forXml && resource.Text!.Length > 0 && resource.Text![0] == '\uFEFF')
                    throw new XmlProcessingException("Malformed XML in included document: Leading U+FEFF (BOM) is not permitted in a string XML input.");
                string textContent = forXml ? XmlEncoding.RewriteXmlDeclarationEncoding(resource.Text!, "UTF-8", out _) : resource.Text!;
                Encoding strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
                int byteLen;
                try
                {
                    byteLen = strictUtf8.GetByteCount(textContent);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException($"Malformed XML in included document: Invalid UTF-16 surrogate: {ex.Message}", ex);
                }
                if (byteLen > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                try
                {
                    data = strictUtf8.GetBytes(textContent);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException($"Malformed XML in included document: Invalid UTF-16 surrogate: {ex.Message}", ex);
                }
            }
            else if (resource.Stream is not null)
            {
                data = ReadStreamBounded(resource.Stream, limit);
            }
            else
            {
                if (resource.Bytes.Length > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                data = resource.Bytes.ToArray();
            }

            _totalInputBytes += data.Length;
            return data;
        }

        private async ValueTask<byte[]> ReadResourceBytesAsync(XmlIncludeResource resource, bool forXml, CancellationToken cancellationToken)
        {
            long remaining = _options.MaxTotalInputBytes - _totalInputBytes;
            long limit = Math.Min(_options.MaxResourceBytes, remaining);

            byte[] data;
            if (resource.HasText)
            {
                if (forXml && resource.Text!.Length > 0 && resource.Text![0] == '\uFEFF')
                    throw new XmlProcessingException("Malformed XML in included document: Leading U+FEFF (BOM) is not permitted in a string XML input.");
                string textContent = forXml ? XmlEncoding.RewriteXmlDeclarationEncoding(resource.Text!, "UTF-8", out _) : resource.Text!;
                Encoding strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
                int byteLen;
                try
                {
                    byteLen = strictUtf8.GetByteCount(textContent);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException($"Malformed XML in included document: Invalid UTF-16 surrogate: {ex.Message}", ex);
                }
                if (byteLen > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                try
                {
                    data = strictUtf8.GetBytes(textContent);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException($"Malformed XML in included document: Invalid UTF-16 surrogate: {ex.Message}", ex);
                }
            }
            else if (resource.Stream is not null)
            {
                data = await ReadStreamBoundedAsync(resource.Stream, limit, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (resource.Bytes.Length > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                data = resource.Bytes.ToArray();
            }

            _totalInputBytes += data.Length;
            return data;
        }

        private string ReadAndDecodeTextResourceSync(XmlIncludeResource resource, IncludeDirective directive)
        {
            string text;
            if (resource.HasText)
            {
                long remaining = _options.MaxTotalInputBytes - _totalInputBytes;
                long limit = Math.Min(_options.MaxResourceBytes, remaining);
                int byteLen;
                try
                {
                    byteLen = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetByteCount(resource.Text!);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException("Included text contains an unpaired UTF-16 surrogate.", ex);
                }
                if (byteLen > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                _totalInputBytes += byteLen;
                text = resource.Text!;
            }
            else
            {
                byte[] bytes = ReadResourceBytesSync(resource, forXml: false);
                text = DecodeTextResourceBytes(bytes, directive.Encoding ?? resource.EncodingName);
            }

            if (directive.Fragment.Length > 0)
                text = ApplyRfc5147Fragment(text, directive.Fragment);

            ValidateTextCharacters(text);
            return text;
        }

        private async ValueTask<string> ReadAndDecodeTextResourceAsync(XmlIncludeResource resource, IncludeDirective directive, CancellationToken cancellationToken)
        {
            string text;
            if (resource.HasText)
            {
                long remaining = _options.MaxTotalInputBytes - _totalInputBytes;
                long limit = Math.Min(_options.MaxResourceBytes, remaining);
                int byteLen;
                try
                {
                    byteLen = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetByteCount(resource.Text!);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new XmlProcessingException("Included text contains an unpaired UTF-16 surrogate.", ex);
                }
                if (byteLen > limit)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XInclude resource size exceeds the limit of {limit} bytes."));
                _totalInputBytes += byteLen;
                text = resource.Text!;
            }
            else
            {
                byte[] bytes = await ReadResourceBytesAsync(resource, forXml: false, cancellationToken).ConfigureAwait(false);
                text = DecodeTextResourceBytes(bytes, directive.Encoding ?? resource.EncodingName);
            }

            if (directive.Fragment.Length > 0)
                text = ApplyRfc5147Fragment(text, directive.Fragment);

            ValidateTextCharacters(text);
            return text;
        }

        private string DecodeTextResourceBytes(ReadOnlySpan<byte> bytes, string? encodingHint)
        {
            if (bytes.IsEmpty)
                return string.Empty;

            // Check BOM first per XInclude §4.3.
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return DecodeStrict(bytes[3..], XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8));
            if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
                return DecodeStrict(bytes[4..], XmlEncoding.StrictUtf32BeNoBom);
            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
                return DecodeStrict(bytes[4..], XmlEncoding.StrictUtf32LeNoBom);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return DecodeStrict(bytes[2..], XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16BigEndian));
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return DecodeStrict(bytes[2..], XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16LittleEndian));

            if (!string.IsNullOrWhiteSpace(encodingHint))
            {
                Encoding? resolved = XmlEncoding.ResolveXmlEncoding(encodingHint, _options.EncodingProvider);
                if (resolved is null)
                    ThrowHelper.ThrowXmlProcessingException($"Unsupported XInclude text encoding '{encodingHint}'.");
                return DecodeStrict(bytes, resolved);
            }

            return DecodeStrict(bytes, XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8));
        }

        private void ValidateTextCharacters(string text)
        {
            bool xml11 = _options.XmlVersion == XmlVersion.Xml11;
            ReadOnlySpan<char> remaining = text.AsSpan();
            while (!remaining.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done)
                {
                    ThrowHelper.ThrowXmlProcessingException("Included text contains an unpaired UTF-16 surrogate.");
                    return;
                }

                int scalar = rune.Value;
                bool legal = xml11 ? Utf8XmlPrimitives.IsXml11Char(scalar) : Utf8XmlPrimitives.IsXmlChar(scalar);
                if (!legal)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Included text contains an illegal XML character U+{scalar:X4}."));
                remaining = remaining[consumed..];
            }
        }

        private void CheckCircularExternalInclude(string normalizedUri, string fragment)
        {
            if (normalizedUri.Length == 0)
                return;

            for (int i = 0; i < _activeIncludes.Count; i++)
            {
                ActiveInclude active = _activeIncludes[i];
                if (!string.Equals(active.Uri, normalizedUri, StringComparison.Ordinal))
                    continue;
                if (active.Fragment.Length == 0 || fragment.Length == 0 || string.Equals(active.Fragment, fragment, StringComparison.Ordinal))
                    ThrowHelper.ThrowXmlProcessingException($"Circular XInclude inclusion detected for '{normalizedUri}'.");
            }
        }

        private void CheckCircularExternalTarget(string normalizedUri, int targetStart, int targetEnd)
        {
            if (normalizedUri.Length == 0)
                return;

            for (int i = 0; i < _activeIncludes.Count; i++)
            {
                ActiveInclude active = _activeIncludes[i];
                if (!string.Equals(active.Uri, normalizedUri, StringComparison.Ordinal))
                    continue;
                if (targetStart < active.TargetEndOrder && active.TargetStartOrder < targetEnd)
                    ThrowHelper.ThrowXmlProcessingException($"Circular XInclude inclusion detected for '{normalizedUri}'.");
            }
        }

        private void CheckCircularSameDocumentFragment(string fragment)
        {
            for (int i = _activeIncludes.Count - 1; i >= 0; i--)
            {
                ActiveInclude active = _activeIncludes[i];
                if (active.Fragment.Length > 0 && string.Equals(active.Fragment, fragment, StringComparison.Ordinal))
                    ThrowHelper.ThrowXmlProcessingException("Circular XInclude same-document inclusion detected.");
                if (!active.IsSameDocument)
                    break;
            }
        }

        private void CheckCircularSameDocumentTarget(int callSiteOrder, int targetStart, int targetEnd)
        {
            if (targetStart <= callSiteOrder && callSiteOrder < targetEnd)
                ThrowHelper.ThrowXmlProcessingException("Circular XInclude same-document inclusion detected.");

            for (int i = _activeIncludes.Count - 1; i >= 0; i--)
            {
                ActiveInclude active = _activeIncludes[i];
                if (!active.IsSameDocument)
                {
                    if (active.Fragment.Length > 0 &&
                        targetStart <= active.TargetStartOrder && active.TargetStartOrder < targetEnd)
                    {
                        ThrowHelper.ThrowXmlProcessingException("Circular XInclude same-document inclusion detected.");
                    }
                    break;
                }

                if (targetStart == active.TargetStartOrder ||
                    (targetStart <= active.CallSiteOrder && active.CallSiteOrder < targetEnd))
                {
                    ThrowHelper.ThrowXmlProcessingException("Circular XInclude same-document inclusion detected.");
                }
            }
        }

        private static void ValidateHttpHeaderHint(string? value, string attributeName)
        {
            if (value is null)
                return;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch is < '\u0020' or > '\u007E')
                    ThrowHelper.ThrowXmlProcessingException($"XInclude '{attributeName}' attribute contains a prohibited character outside printable ASCII (#x20..#x7E).");
            }
        }

        private IncludeDirective ParseIncludeDirective(XmlElementView includeElem, string parentBaseUri, string parentLang)
        {
            string? href = includeElem.GetAttribute("href");
            string? parse = includeElem.GetAttribute("parse");
            string? xpointer = includeElem.GetAttribute("xpointer");
            string? fragid = includeElem.GetAttribute("fragid");
            string? encoding = includeElem.GetAttribute("encoding");
            string? accept = includeElem.GetAttribute("accept");
            string? acceptLanguage = includeElem.GetAttribute("accept-language");
            ValidateHttpHeaderHint(accept, "accept");
            ValidateHttpHeaderHint(acceptLanguage, "accept-language");
            XmlIncludeParseMode parseMode = ParseModeFromAttribute(parse);
            string? setXmlId = null;
            bool hasSetXmlId = _options.AllowAttributeCopying && parseMode == XmlIncludeParseMode.Xml &&
                includeElem.TryGetAttribute("set-xml-id", out setXmlId);

            string effectiveBase = includeElem.TryGetAttribute("base", out string? rawBase, XmlNamespace)
                ? StripFragment(XmlBaseUri.Resolve(parentBaseUri, rawBase))
                : parentBaseUri;
            string effectiveLang = includeElem.TryGetAttribute("lang", out string? rawLang, XmlNamespace)
                ? rawLang
                : parentLang;

            string effectiveFragment = !string.IsNullOrEmpty(fragid) ? fragid : (xpointer ?? string.Empty);

            if (href is not null && href.Contains('#', StringComparison.Ordinal))
                ThrowHelper.ThrowXmlProcessingException("XInclude 'href' attribute must not contain a '#' fragment identifier.");

            bool isSameDocument = string.IsNullOrEmpty(href);
            if (isSameDocument)
            {
                if (parseMode == XmlIncludeParseMode.Text)
                    ThrowHelper.ThrowXmlProcessingException("XInclude with parse='text' requires a non-empty 'href' attribute.");
                if (effectiveFragment.Length == 0)
                    ThrowHelper.ThrowXmlProcessingException("XInclude without 'href' requires an 'xpointer' or 'fragid' attribute.");
            }

            // Validate children of <xi:include>: at most one <xi:fallback>, no nested <xi:include> or unknown xi:* elements.
            XmlElementView? fallback = null;
            foreach (XmlElementView child in includeElem.EnumerateElements())
            {
                if (!string.Equals(child.NamespaceUri, XIncludeNamespace, StringComparison.Ordinal))
                    continue;
                if (string.Equals(child.LocalName, "fallback", StringComparison.Ordinal))
                {
                    if (fallback.HasValue)
                        ThrowHelper.ThrowXmlProcessingException("An <xi:include> element may contain at most one <xi:fallback> child.");
                    fallback = child;
                }
                else
                {
                    ThrowHelper.ThrowXmlProcessingException($"Unexpected XInclude element '<xi:{child.LocalName}>' inside <xi:include>.");
                }
            }

            // Collect XInclude 1.1 copied attributes (non-XInclude namespaced attributes + local-attributes namespace).
            List<CopiedAttribute>? copiedAttributes = null;
            if (_options.AllowAttributeCopying && parseMode == XmlIncludeParseMode.Xml)
            {
                foreach (XmlAttributeView attr in includeElem.EnumerateAttributes())
                {
                    string attrNs = attr.NamespaceUri;
                    if (attrNs.Length == 0 || string.Equals(attrNs, XIncludeNamespace, StringComparison.Ordinal))
                        continue;
                    if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal) &&
                        attr.LocalName is "base" or "lang" or "space" or "id")
                        continue;

                    if (string.Equals(attrNs, XIncludeLocalAttributesNamespace, StringComparison.Ordinal))
                    {
                        (copiedAttributes ??= []).Add(new CopiedAttribute(string.Empty, attr.LocalName, string.Empty, attr.Value));
                    }
                    else
                    {
                        (copiedAttributes ??= []).Add(new CopiedAttribute(attr.Prefix, attr.LocalName, attrNs, attr.Value));
                    }
                }
            }

            string resolvedUri = isSameDocument
                ? StripFragment(effectiveBase)
                : StripFragment(XmlBaseUri.Resolve(effectiveBase, href!));

            var request = new XmlIncludeRequest(
                href ?? string.Empty,
                effectiveBase,
                resolvedUri,
                parseMode,
                encoding,
                accept,
                acceptLanguage,
                effectiveFragment.Length > 0 ? effectiveFragment : null);

            return new IncludeDirective(
                isSameDocument,
                effectiveBase,
                effectiveLang,
                resolvedUri,
                parseMode,
                effectiveFragment,
                encoding,
                hasSetXmlId,
                setXmlId,
                fallback,
                copiedAttributes,
                request);
        }

        private IncludeTopLevelFixup BuildTopLevelFixup(
            XmlElementView includedElement,
            string includedBaseUri,
            string parentBaseUri,
            string parentLang,
            IncludeDirective directive)
        {
            string? fixupBase = null;
            if (_options.FixupBaseUris &&
                !string.Equals(includedBaseUri, parentBaseUri, StringComparison.Ordinal) &&
                includedBaseUri.Length > 0)
            {
                fixupBase = includedBaseUri;
            }

            string? fixupLang = null;
            if (_options.FixupLanguage)
            {
                string includedLang = ResolveXmlLang(includedElement);
                if (!string.Equals(includedLang, parentLang, StringComparison.Ordinal))
                    fixupLang = includedLang;
            }

            return new IncludeTopLevelFixup(
                isIncludedRoot: true,
                fixupBase,
                fixupLang,
                directive.HasSetXmlId,
                directive.SetXmlId,
                directive.CopiedAttributes);
        }

        private int BeginOutputElement(XmlElementView element, Utf8XmlWriter writer, in IncludeTopLevelFixup fixup)
        {
            int savedNsCount = _outputNamespaces.Count;
            _outputDepth++;

            string qname = element.Prefix.Length == 0 ? element.LocalName : element.Prefix + ":" + element.LocalName;
            writer.StartElement(qname);

            // Emit required namespace declarations (preserving in-scope bindings, default xmlns="" resets, and XML 1.1 unbindings).
            var emittedDecls = new HashSet<string>(StringComparer.Ordinal);
            bool hasInScopeDefault = false;
            HashSet<string>? inScopePrefixes = _options.XmlVersion == XmlVersion.Xml11 ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (var binding in element.EnumerateNamespaces())
            {
                if (string.Equals(binding.Prefix, "xml", StringComparison.Ordinal))
                    continue;

                if (binding.Prefix.Length == 0 && binding.NamespaceUri.Length > 0)
                    hasInScopeDefault = true;
                else if (inScopePrefixes is not null && binding.Prefix.Length > 0 && binding.NamespaceUri.Length > 0)
                    inScopePrefixes.Add(binding.Prefix);

                string? activeUri = LookupActiveOutputNamespace(binding.Prefix);
                bool needsEmit = activeUri is null
                    ? binding.NamespaceUri.Length > 0
                    : !string.Equals(activeUri, binding.NamespaceUri, StringComparison.Ordinal);

                if (needsEmit && emittedDecls.Add(binding.Prefix))
                {
                    if (binding.Prefix.Length == 0)
                        writer.Attribute("xmlns", binding.NamespaceUri);
                    else
                        writer.Attribute("xmlns:" + binding.Prefix, binding.NamespaceUri);
                    _outputNamespaces.Add((binding.Prefix, binding.NamespaceUri, _outputDepth));
                }
            }

            // If this element has no default namespace while output has an active non-empty default namespace, emit xmlns="".
            if (!hasInScopeDefault && !emittedDecls.Contains(string.Empty))
            {
                string? activeDefault = LookupActiveOutputNamespace(string.Empty);
                if (!string.IsNullOrEmpty(activeDefault))
                {
                    writer.Attribute("xmlns", string.Empty);
                    _outputNamespaces.Add((string.Empty, string.Empty, _outputDepth));
                    emittedDecls.Add(string.Empty);
                }
            }

            // Under Namespaces 1.1, undeclare any active output prefix no longer in scope on this element.
            if (inScopePrefixes is not null && savedNsCount > 0)
            {
                HashSet<string>? checkedActive = null;
                for (int i = savedNsCount - 1; i >= 0; i--)
                {
                    var (activePrefix, activeUri, _) = _outputNamespaces[i];
                    if (activePrefix.Length == 0) continue;
                    checkedActive ??= new HashSet<string>(StringComparer.Ordinal);
                    if (!checkedActive.Add(activePrefix)) continue;
                    if (activeUri.Length > 0 && !inScopePrefixes.Contains(activePrefix) && emittedDecls.Add(activePrefix))
                    {
                        writer.Attribute("xmlns:" + activePrefix, string.Empty);
                        _outputNamespaces.Add((activePrefix, string.Empty, _outputDepth));
                    }
                }
            }

            // Ensure namespaces required by copied XInclude 1.1 attributes are declared without hijacking active prefixes.
            List<CopiedAttribute>? resolvedCopied = null;
            if (fixup.CopiedAttributes is { Count: > 0 } copied)
            {
                resolvedCopied = new List<CopiedAttribute>(copied.Count);
                int synthCounter = 1;
                for (int i = 0; i < copied.Count; i++)
                {
                    CopiedAttribute ca = copied[i];
                    if (ca.NamespaceUri.Length == 0 || string.Equals(ca.NamespaceUri, XmlNamespace, StringComparison.Ordinal))
                    {
                        resolvedCopied.Add(ca);
                        continue;
                    }
                    string prefix = ca.Prefix;
                    string? active = prefix.Length > 0 ? LookupActiveOutputNamespace(prefix) : null;
                    if (prefix.Length > 0 && string.Equals(active, ca.NamespaceUri, StringComparison.Ordinal))
                    {
                        resolvedCopied.Add(ca);
                        continue;
                    }
                    if (prefix.Length == 0 || active is not null || !emittedDecls.Add(prefix))
                    {
                        do
                        {
                            prefix = "_xi" + (synthCounter++).ToString(CultureInfo.InvariantCulture);
                        }
                        while (emittedDecls.Contains(prefix) || LookupActiveOutputNamespace(prefix) is not null);
                        emittedDecls.Add(prefix);
                    }
                    writer.Attribute("xmlns:" + prefix, ca.NamespaceUri);
                    _outputNamespaces.Add((prefix, ca.NamespaceUri, _outputDepth));
                    resolvedCopied.Add(new CopiedAttribute(prefix, ca.LocalName, ca.NamespaceUri, ca.Value));
                }
            }

            // Emit attributes with fixup/override handling.
            bool skipXmlBase = fixup.FixupBaseUri is not null;
            bool skipXmlLang = fixup.FixupLang is not null;
            bool skipXmlId = fixup.HasSetXmlId;

            foreach (XmlAttributeView attr in element.EnumerateAttributes())
            {
                if (skipXmlBase && IsXmlAttribute(attr, "base")) continue;
                if (skipXmlLang && IsXmlAttribute(attr, "lang")) continue;
                if (skipXmlId && IsXmlAttribute(attr, "id")) continue;
                if (resolvedCopied is not null && HasCopiedOverride(resolvedCopied, attr.LocalName, attr.NamespaceUri))
                    continue;

                string attrQName = attr.Prefix.Length == 0 ? attr.LocalName : attr.Prefix + ":" + attr.LocalName;
                writer.Attribute(attrQName, attr.Value);
            }

            if (fixup.FixupBaseUri is not null)
                writer.Attribute("xml:base", fixup.FixupBaseUri);
            if (fixup.FixupLang is not null)
                writer.Attribute("xml:lang", fixup.FixupLang);
            if (fixup.HasSetXmlId && !string.IsNullOrEmpty(fixup.SetXmlId))
                writer.Attribute("xml:id", fixup.SetXmlId);

            if (resolvedCopied is { Count: > 0 } toCopy)
            {
                for (int i = 0; i < toCopy.Count; i++)
                {
                    CopiedAttribute ca = toCopy[i];
                    string attrQName = ca.Prefix.Length == 0 ? ca.LocalName : ca.Prefix + ":" + ca.LocalName;
                    writer.Attribute(attrQName, ca.Value);
                }
            }

            return savedNsCount;
        }

        private void EndOutputElement(int savedNsCount)
        {
            if (_outputNamespaces.Count > savedNsCount)
                _outputNamespaces.RemoveRange(savedNsCount, _outputNamespaces.Count - savedNsCount);
            _outputDepth--;
        }

        private string? LookupActiveOutputNamespace(string prefix)
        {
            for (int i = _outputNamespaces.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_outputNamespaces[i].Prefix, prefix, StringComparison.Ordinal))
                    return _outputNamespaces[i].Uri;
            }
            return null;
        }

        private static bool HasCopiedOverride(List<CopiedAttribute> copied, string localName, string namespaceUri)
        {
            for (int i = 0; i < copied.Count; i++)
            {
                if (string.Equals(copied[i].LocalName, localName, StringComparison.Ordinal) &&
                    string.Equals(copied[i].NamespaceUri, namespaceUri, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static void WriteNonElementNode(XmlNodeView node, Utf8XmlWriter writer)
        {
            switch (node.Kind)
            {
                case XmlDomNodeKind.Text:
                case XmlDomNodeKind.Whitespace:
                    writer.Text(node.Value);
                    break;
                case XmlDomNodeKind.CData:
                    writer.CData(node.Value);
                    break;
                case XmlDomNodeKind.Comment:
                    writer.Comment(node.Value);
                    break;
                case XmlDomNodeKind.ProcessingInstruction:
                    writer.ProcessingInstruction(node.Target, node.Value);
                    break;
            }
        }
    }

    private static XmlIncludeParseMode ParseModeFromAttribute(string? parse)
    {
        if (string.IsNullOrEmpty(parse) || string.Equals(parse, "xml", StringComparison.Ordinal))
            return XmlIncludeParseMode.Xml;
        if (string.Equals(parse, "text", StringComparison.Ordinal))
            return XmlIncludeParseMode.Text;

        // XInclude 1.1 §3.1 media-type forms (strip optional ';param=...' suffix).
        ReadOnlySpan<char> mediaType = parse.AsSpan();
        int semi = mediaType.IndexOf(';');
        if (semi >= 0)
            mediaType = mediaType[..semi];
        mediaType = mediaType.Trim();

        if (mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Contains('/') && mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)))
            return XmlIncludeParseMode.Xml;

        if (mediaType.Length > 5 && mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            return XmlIncludeParseMode.Text;

        ThrowHelper.ThrowXmlProcessingException($"Unsupported XInclude 'parse' value '{parse}'.");
        return XmlIncludeParseMode.Xml;
    }

    private static bool TryResolveXPointer(XmlDocument doc, string expression, Xml10Edition edition, out XmlElementView target)
    {
        ReadOnlySpan<char> expr = expression.AsSpan().Trim();
        if (expr.IsEmpty)
            ThrowHelper.ThrowXmlProcessingException("XInclude xpointer/fragid expression cannot be empty.");

        // 1. Shorthand NCName barename (W3C XPointer Framework §3.2)
        if (!expr.Contains('('))
        {
            if (!XmlId.IsValid(expr, edition))
                ThrowHelper.ThrowXmlProcessingException($"Invalid XPointer shorthand barename '{expression}'.");
            return doc.TryGetElementById(expr, out target);
        }

        // 2. element(...) scheme (W3C XPointer element() Scheme)
        if (expr.StartsWith("element(", StringComparison.Ordinal) && expr[^1] == ')')
        {
            ReadOnlySpan<char> inner = expr[8..^1];
            return TryResolveElementScheme(doc, inner, edition, out target);
        }

        // 3. Minimal xpointer(id('foo')) / xpointer(id("foo")) convenience support
        if (expr.StartsWith("xpointer(", StringComparison.Ordinal) && expr[^1] == ')')
        {
            ReadOnlySpan<char> inner = expr[9..^1].Trim();
            if (inner.StartsWith("id(", StringComparison.Ordinal) && inner[^1] == ')')
            {
                ReadOnlySpan<char> arg = inner[3..^1].Trim();
                if (arg.Length >= 2 && ((arg[0] == '\'' && arg[^1] == '\'') || (arg[0] == '"' && arg[^1] == '"')))
                {
                    ReadOnlySpan<char> id = arg[1..^1];
                    if (XmlId.IsValid(id, edition))
                        return doc.TryGetElementById(id, out target);
                }
            }
        }

        ThrowHelper.ThrowXmlProcessingException($"Unsupported or malformed XPointer expression '{expression}'.");
        target = default;
        return false;
    }

    private static bool TryResolveElementScheme(XmlDocument doc, ReadOnlySpan<char> inner, Xml10Edition edition, out XmlElementView target)
    {
        if (inner.IsEmpty || inner[^1] == '/')
            ThrowHelper.ThrowXmlProcessingException("Invalid XPointer element() expression.");

        XmlElementView current;
        ReadOnlySpan<char> steps;

        if (inner[0] == '/')
        {
            // Tumbler starting from document root: /1 is the document element.
            steps = inner[1..];
            int firstSlash = steps.IndexOf('/');
            ReadOnlySpan<char> rootStep = firstSlash < 0 ? steps : steps[..firstSlash];
            if (!int.TryParse(rootStep, NumberStyles.None, CultureInfo.InvariantCulture, out int rootIdx) || rootIdx < 1)
                ThrowHelper.ThrowXmlProcessingException($"Invalid XPointer element() step '{rootStep}'.");
            if (rootIdx != 1)
            {
                target = default;
                return false;
            }
            current = doc.RootElement;
            steps = firstSlash < 0 ? ReadOnlySpan<char>.Empty : steps[(firstSlash + 1)..];
        }
        else
        {
            int slash = inner.IndexOf('/');
            ReadOnlySpan<char> ncName = slash < 0 ? inner : inner[..slash];
            if (!XmlId.IsValid(ncName, edition))
                ThrowHelper.ThrowXmlProcessingException($"Invalid XPointer element() barename '{ncName}'.");
            if (!doc.TryGetElementById(ncName, out current))
            {
                target = default;
                return false;
            }
            steps = slash < 0 ? ReadOnlySpan<char>.Empty : inner[(slash + 1)..];
        }

        while (!steps.IsEmpty)
        {
            int slash = steps.IndexOf('/');
            ReadOnlySpan<char> part = slash < 0 ? steps : steps[..slash];
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int oneBased) || oneBased < 1)
                ThrowHelper.ThrowXmlProcessingException($"Invalid XPointer element() child index '{part}'.");

            int seen = 0;
            bool found = false;
            foreach (XmlElementView child in current.EnumerateElements())
            {
                if (++seen == oneBased)
                {
                    current = child;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                target = default;
                return false;
            }
            steps = slash < 0 ? ReadOnlySpan<char>.Empty : steps[(slash + 1)..];
        }

        target = current;
        return true;
    }

    private static string ApplyRfc5147Fragment(string text, string fragid)
    {
        // Strip optional advisory ';length=...' / ';md5=...' integrity suffix per RFC 5147 §4.
        ReadOnlySpan<char> spec = fragid.AsSpan();
        int semi = spec.IndexOf(';');
        if (semi >= 0)
            spec = spec[..semi];

        bool isLine;
        ReadOnlySpan<char> range;
        if (spec.StartsWith("line=", StringComparison.Ordinal))
        {
            isLine = true;
            range = spec[5..];
        }
        else if (spec.StartsWith("char=", StringComparison.Ordinal))
        {
            isLine = false;
            range = spec[5..];
        }
        else
        {
            ThrowHelper.ThrowXmlProcessingException($"Unsupported RFC 5147 text fragment identifier '{fragid}'.");
            return string.Empty;
        }

        int comma = range.IndexOf(',');
        if (comma < 0)
        {
            // Single position selects empty range per RFC 5147 §2.1.1; validate non-negative integer.
            if (!int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                ThrowHelper.ThrowXmlProcessingException($"Invalid RFC 5147 fragment position '{fragid}'.");
            return string.Empty;
        }

        ReadOnlySpan<char> startSpan = range[..comma];
        ReadOnlySpan<char> endSpan = range[(comma + 1)..];
        if (startSpan.IsEmpty && endSpan.IsEmpty)
            ThrowHelper.ThrowXmlProcessingException($"Invalid empty RFC 5147 fragment range '{fragid}'.");

        int start = 0;
        if (!startSpan.IsEmpty && !int.TryParse(startSpan, NumberStyles.None, CultureInfo.InvariantCulture, out start))
            ThrowHelper.ThrowXmlProcessingException($"Invalid RFC 5147 fragment start '{fragid}'.");

        int end = int.MaxValue;
        if (!endSpan.IsEmpty && !int.TryParse(endSpan, NumberStyles.None, CultureInfo.InvariantCulture, out end))
            ThrowHelper.ThrowXmlProcessingException($"Invalid RFC 5147 fragment end '{fragid}'.");

        if (end < start)
            ThrowHelper.ThrowXmlProcessingException($"Invalid RFC 5147 fragment range (end < start) in '{fragid}'.");

        if (start == end)
            return string.Empty;

        if (!isLine)
        {
            // Advance by Unicode scalar values (runes) per RFC 5147 §2.1.2.
            int utf16Start = text.Length;
            int utf16End = text.Length;
            int charIndex = 0;
            int pos = 0;
            ReadOnlySpan<char> span = text.AsSpan();
            while (pos < span.Length)
            {
                if (charIndex == start) utf16Start = pos;
                if (charIndex == end) { utf16End = pos; break; }
                OperationStatus status = Rune.DecodeFromUtf16(span[pos..], out _, out int charsConsumed);
                pos += status == OperationStatus.Done ? charsConsumed : 1;
                charIndex++;
            }
            if (utf16Start >= utf16End)
                return string.Empty;
            return text[utf16Start..utf16End];
        }

        // Line selection: 0-based line indices terminated by CRLF, LF, or CR.
        ReadOnlySpan<char> lineSpan = text.AsSpan();
        int currentLine = 0;
        int sliceStart = start == 0 ? 0 : -1;
        int sliceEnd = text.Length;
        int linePos = 0;
        while (linePos < lineSpan.Length)
        {
            int rel = lineSpan[linePos..].IndexOfAny('\r', '\n');
            if (rel < 0) break;
            int i = linePos + rel;
            if (lineSpan[i] == '\r' && i + 1 < lineSpan.Length && lineSpan[i + 1] == '\n')
                i++;
            currentLine++;
            if (currentLine == start && sliceStart < 0) sliceStart = i + 1;
            if (currentLine == end) { sliceEnd = i + 1; break; }
            linePos = i + 1;
        }

        if (sliceStart < 0 || sliceStart >= sliceEnd)
            return string.Empty;
        return text[sliceStart..sliceEnd];
    }

    private static string ResolveXmlLang(XmlElementView element)
    {
        XmlElementView? cur = element;
        while (cur.HasValue)
        {
            if (cur.Value.TryGetAttribute("lang", out string? lang, XmlNamespace))
                return lang;
            cur = cur.Value.Parent;
        }
        return string.Empty;
    }

    private static bool IsXIncludeElement(XmlElementView element, string localName) =>
        string.Equals(element.LocalName, localName, StringComparison.Ordinal) &&
        string.Equals(element.NamespaceUri, XIncludeNamespace, StringComparison.Ordinal);

    private static bool IsXmlAttribute(XmlAttributeView attr, string localName) =>
        string.Equals(attr.LocalName, localName, StringComparison.Ordinal) &&
        string.Equals(attr.NamespaceUri, XmlNamespace, StringComparison.Ordinal);

    private static string StripFragment(string uri)
    {
        int hash = uri.IndexOf('#', StringComparison.Ordinal);
        return hash >= 0 ? uri[..hash] : uri;
    }

    private readonly struct CopiedAttribute(string prefix, string localName, string namespaceUri, string value)
    {
        public readonly string Prefix = prefix;
        public readonly string LocalName = localName;
        public readonly string NamespaceUri = namespaceUri;
        public readonly string Value = value;
    }

    private readonly struct IncludeTopLevelFixup(
        bool isIncludedRoot,
        string? fixupBaseUri,
        string? fixupLang,
        bool hasSetXmlId,
        string? setXmlId,
        List<CopiedAttribute>? copiedAttributes)
    {
        public readonly bool IsIncludedRoot = isIncludedRoot;
        public readonly string? FixupBaseUri = fixupBaseUri;
        public readonly string? FixupLang = fixupLang;
        public readonly bool HasSetXmlId = hasSetXmlId;
        public readonly string? SetXmlId = setXmlId;
        public readonly List<CopiedAttribute>? CopiedAttributes = copiedAttributes;
    }

    private readonly struct IncludeDirective(
        bool isSameDocument,
        string effectiveBaseUri,
        string effectiveLang,
        string resolvedUri,
        XmlIncludeParseMode parseMode,
        string fragment,
        string? encoding,
        bool hasSetXmlId,
        string? setXmlId,
        XmlElementView? fallback,
        List<CopiedAttribute>? copiedAttributes,
        XmlIncludeRequest request)
    {
        public readonly bool IsSameDocument = isSameDocument;
        public readonly string EffectiveBaseUri = effectiveBaseUri;
        public readonly string EffectiveLang = effectiveLang;
        public readonly string ResolvedUri = resolvedUri;
        public readonly XmlIncludeParseMode ParseMode = parseMode;
        public readonly string Fragment = fragment;
        public readonly string? Encoding = encoding;
        public readonly bool HasSetXmlId = hasSetXmlId;
        public readonly string? SetXmlId = setXmlId;
        public readonly XmlElementView? Fallback = fallback;
        public readonly List<CopiedAttribute>? CopiedAttributes = copiedAttributes;
        public readonly XmlIncludeRequest Request = request;
    }
}
