using System.Buffers;
using System.Buffers.Text;
using System.Globalization;

namespace CoreXml.TaxFiling;

internal interface IStreamingTaxHandler
{
    void OnStartElement(
        Utf8XmlStartTag startTag,
        int depth,
        long byteOffset,
        out bool skipSubtree);

    void OnText(ReadOnlySpan<byte> utf8Text, int depth, long byteOffset);

    void OnEndElement(int depth, long byteOffset);

    void OnComplete(long bytesProcessed, long elementsProcessed, int maxDepthObserved);
}

internal sealed class TaxDiagnosticCollector
{
    private readonly List<TaxFilingDiagnostic> _diagnostics = [];
    private readonly int _maxDiagnostics;
    private bool _truncated;

    internal TaxDiagnosticCollector(int maxDiagnostics)
    {
        _maxDiagnostics = maxDiagnostics;
    }

    internal bool Truncated => _truncated;
    internal IReadOnlyList<TaxFilingDiagnostic> Diagnostics => _diagnostics;

    internal void Add(string code, TaxDiagnosticSeverity severity, long byteOffset, int depth, string path, string message)
    {
        if (_diagnostics.Count >= _maxDiagnostics)
        {
            _truncated = true;
            return;
        }

        _diagnostics.Add(new TaxFilingDiagnostic(code, severity, byteOffset, depth, path, message));
    }

    internal bool HasErrors
    {
        get
        {
            for (int i = 0; i < _diagnostics.Count; i++)
            {
                if (_diagnostics[i].Severity == TaxDiagnosticSeverity.Error)
                    return true;
            }

            return false;
        }
    }
}

/// <summary>
/// Bounded, O(depth) sliding-buffer streaming XML engine over <see cref="Utf8XmlReader"/>.
/// Avoids DOM materialization and keeps per-element heap allocations at zero on the hot path.
/// </summary>
internal static class StreamingTaxScanner
{
    private const int MaxTokenBufferBytes = 16 * 1024 * 1024;

    internal static (long BytesProcessed, long ElementsProcessed, int MaxDepthObserved) RunStream(
        Stream stream,
        TaxFilingValidationOptions options,
        TaxDiagnosticCollector diagnostics,
        IStreamingTaxHandler handler)
    {
        using var streamBuffer = new Utf8XmlStreamBuffer(stream, options.BufferSize, MaxTokenBufferBytes, leaveOpen: true);
        using var scanner = new ScannerState(options, diagnostics, handler);
        int prevConsumed = -1;
        long totalConsumed = 0;
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxNameLength = options.MaxNameLength,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };
        var state = new Utf8XmlReaderState(readerOptions);

        while (true)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            if (!streamBuffer.IsEndOfStream &&
                (streamBuffer.Buffer.Length < streamBuffer.BufferCapacity / 2 || prevConsumed == 0))
            {
                if (!streamBuffer.TryFill() && streamBuffer.IsBufferLimitReached)
                {
                    diagnostics.Add("TAX-TOKEN-LIMIT", TaxDiagnosticSeverity.Error, totalConsumed, scanner.Depth, "/", "Single XML token exceeds maximum streaming buffer capacity.");
                    return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
                }
            }

            ReadOnlySpan<byte> chunk = streamBuffer.Buffer;
            if (totalConsumed + chunk.Length > options.MaxDocumentBytes)
            {
                diagnostics.Add("TAX-SIZE-LIMIT", TaxDiagnosticSeverity.Error, totalConsumed, scanner.Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Stream exceeds MaxDocumentBytes ({options.MaxDocumentBytes})."));
                return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
            }

            bool eof = streamBuffer.IsEndOfStream;
            int consumed = ProcessChunk(chunk, eof, ref state, readerOptions.Version, totalConsumed, scanner, options.CancellationToken, out bool fatal);
            prevConsumed = consumed;
            streamBuffer.Advance(consumed);
            totalConsumed += consumed;

            if (fatal)
                return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);

            if (eof && streamBuffer.Buffer.IsEmpty)
            {
                scanner.FlushFinal(totalConsumed);
                break;
            }

            if (eof && consumed == 0)
            {
                diagnostics.Add("XML-SYNTAX", TaxDiagnosticSeverity.Error, totalConsumed, scanner.Depth, "/", "Unexpected end of XML stream.");
                break;
            }
        }

        handler.OnComplete(totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
        return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
    }

    internal static (long BytesProcessed, long ElementsProcessed, int MaxDepthObserved) RunSpan(
        ReadOnlySpan<byte> utf8Xml,
        TaxFilingValidationOptions options,
        TaxDiagnosticCollector diagnostics,
        IStreamingTaxHandler handler)
    {
        options.CancellationToken.ThrowIfCancellationRequested();
        if (utf8Xml.Length > options.MaxDocumentBytes)
        {
            diagnostics.Add("TAX-SIZE-LIMIT", TaxDiagnosticSeverity.Error, 0, 0, "/", string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxDocumentBytes ({options.MaxDocumentBytes})."));
            return (0, 0, 0);
        }

        using var scanner = new ScannerState(options, diagnostics, handler);
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxNameLength = options.MaxNameLength,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };
        var state = new Utf8XmlReaderState(readerOptions);
        int consumed = ProcessChunk(utf8Xml, isFinalBlock: true, ref state, readerOptions.Version, baseOffset: 0, scanner, options.CancellationToken, out bool fatal);
        if (!fatal)
        {
            scanner.FlushFinal(consumed);
            handler.OnComplete(consumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
        }

        return (consumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> chunk,
        bool isFinalBlock,
        ref Utf8XmlReaderState state,
        XmlVersion xmlVersion,
        long baseOffset,
        ScannerState scanner,
        CancellationToken cancellationToken,
        out bool fatal)
    {
        fatal = false;
        var reader = new Utf8XmlReader(chunk, isFinalBlock, state);
        int tokenOps = 0;
        try
        {
            while (reader.Read())
            {
                if ((++tokenOps & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                long offset = baseOffset + reader.TokenStartIndex;
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        scanner.HandleStartElement(in reader, offset);
                        break;
                    case XmlTokenType.Attribute:
                        scanner.HandleAttribute(ref reader, offset);
                        break;
                    case XmlTokenType.EndElement:
                        scanner.HandleEndElement(offset);
                        break;
                    case XmlTokenType.Text:
                    case XmlTokenType.CData:
                        scanner.HandleText(reader.ValueSpan, reader.ValueIsEscaped, reader.TokenType, xmlVersion, offset);
                        break;
                    default:
                        break;
                }

                if (scanner.Fatal)
                {
                    fatal = true;
                    state = reader.CurrentState;
                    return (int)reader.BytesConsumed;
                }
            }

            state = reader.CurrentState;
            return (int)reader.BytesConsumed;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            scanner.Diagnostics.Add("TAX-DTD-PROHIBITED", TaxDiagnosticSeverity.Error, baseOffset + reader.BytesConsumed, scanner.Depth, "/", "DTD/DOCTYPE declarations are prohibited.");
            fatal = true;
            state = reader.CurrentState;
            return (int)reader.BytesConsumed;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            scanner.Diagnostics.Add("XML-SYNTAX", TaxDiagnosticSeverity.Error, baseOffset + reader.BytesConsumed, scanner.Depth, "/", "Malformed XML input.");
            fatal = true;
            state = reader.CurrentState;
            return (int)reader.BytesConsumed;
        }
    }

    internal static bool TryParseLongUtf8(ReadOnlySpan<byte> utf8, out long value)
    {
        utf8 = TrimAsciiWhitespace(utf8);
        if (utf8.IsEmpty)
        {
            value = 0;
            return false;
        }

        return Utf8Parser.TryParse(utf8, out value, out int consumed, 'D') && consumed == utf8.Length;
    }

    internal static bool IsIsoDateUtf8(ReadOnlySpan<byte> utf8)
    {
        utf8 = TrimAsciiWhitespace(utf8);
        return XmlScalar.TryParseDateOnly(utf8, out _);
    }

    internal static bool IsAsciiUpperLetters(ReadOnlySpan<byte> utf8, int exactLength)
    {
        utf8 = TrimAsciiWhitespace(utf8);
        if (utf8.Length != exactLength)
            return false;

        for (int i = 0; i < exactLength; i++)
        {
            byte b = utf8[i];
            if (b < (byte)'A' || b > (byte)'Z')
                return false;
        }

        return true;
    }

    internal static bool IsAsciiDigits(ReadOnlySpan<byte> utf8, int exactLength)
    {
        utf8 = TrimAsciiWhitespace(utf8);
        if (utf8.Length != exactLength)
            return false;

        for (int i = 0; i < exactLength; i++)
        {
            byte b = utf8[i];
            if (b < (byte)'0' || b > (byte)'9')
                return false;
        }

        return true;
    }

    internal static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> utf8) =>
        XmlWhitespace.Trim(utf8);

    private sealed class ScannerState : IDisposable
    {
        private readonly TaxFilingValidationOptions _options;
        internal readonly TaxDiagnosticCollector Diagnostics;
        private readonly IStreamingTaxHandler _handler;
        private readonly Utf8XmlNamespaceResolver _ns;
        private readonly Utf8XmlStartTag? _startTag;

        private bool _pendingEmpty;
        private long _pendingOffset;
        private bool _inStartTag;

        private byte[] _textBuf;
        private int _textLen;
        private long _textOffset;
        private bool _textOverflowed;

        private int _skipUntilDepth;

        internal int Depth;
        internal long ElementsProcessed;
        internal int MaxDepthObserved;
        internal bool Fatal;

        internal ScannerState(TaxFilingValidationOptions options, TaxDiagnosticCollector diagnostics, IStreamingTaxHandler handler)
        {
            _options = options;
            Diagnostics = diagnostics;
            _handler = handler;
            _textBuf = [];
            _skipUntilDepth = -1;
            int maxBindings = (int)Math.Min(int.MaxValue, Math.Max(64L, 16L * options.MaxDepth));
            _ns = new Utf8XmlNamespaceResolver(maxBindings: maxBindings);
            try
            {
                _startTag = new Utf8XmlStartTag(
                    initialByteCapacity: 4096,
                    initialAttributeCapacity: Math.Min(16, options.MaxAttributes),
                    zeroBuffersOnDispose: true);
                _textBuf = ArrayPool<byte>.Shared.Rent(Math.Min(4096, options.MaxTextBytes));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void HandleStartElement(ref readonly Utf8XmlReader reader, long offset)
        {
            FlushStartTagIfOpen();
            if (Fatal)
                return;
            FlushTextIfAny();

            Depth++;
            ElementsProcessed++;
            if (Depth > MaxDepthObserved)
                MaxDepthObserved = Depth;

            if (Depth > _options.MaxDepth)
            {
                Diagnostics.Add("TAX-DEPTH-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"XML nesting depth exceeds MaxDepth ({_options.MaxDepth})."));
                Fatal = true;
                return;
            }

            _ns.PushScope();
            _startTag!.SetElement(in reader);
            _pendingEmpty = reader.IsEmptyElement;
            _pendingOffset = offset;
            _inStartTag = true;
        }

        internal void HandleAttribute(ref Utf8XmlReader reader, long offset)
        {
            if (!_inStartTag)
                return;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
            {
                try
                {
                    _ = _ns.DeclareAttributeValue(declaredPrefix, ref reader);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                {
                    Diagnostics.Add("XML-NS-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", "Invalid or excessive namespace declaration.");
                    Fatal = true;
                }
                catch (FormatException)
                {
                    Diagnostics.Add("XML-NS-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", "Invalid or excessive namespace declaration.");
                    Fatal = true;
                }

                return;
            }

            // Skip storing attributes when already inside an ignored extension subtree.
            if (_skipUntilDepth >= 0)
                return;

            if (_startTag!.AttributeCount >= _options.MaxAttributes)
            {
                Diagnostics.Add("TAX-ATTR-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Element attribute count exceeds MaxAttributes ({_options.MaxAttributes})."));
                Fatal = true;
                return;
            }

            _startTag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        internal void HandleText(ReadOnlySpan<byte> rawValue, bool isEscaped, XmlTokenType tokenType, XmlVersion xmlVersion, long offset)
        {
            FlushStartTagIfOpen();
            if (Fatal || _skipUntilDepth >= 0 || _textOverflowed)
                return;

            if (_textLen == 0)
                _textOffset = offset;

            if (!isEscaped)
            {
                AppendText(rawValue);
                return;
            }

            if (rawValue.IsEmpty)
                return;

            int remaining = _options.MaxTextBytes - _textLen;
            if (remaining <= 0)
            {
                Diagnostics.Add("TAX-TEXT-LIMIT", TaxDiagnosticSeverity.Error, _textOffset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Leaf element text exceeds MaxTextBytes ({_options.MaxTextBytes})."));
                _textOverflowed = true;
                _textLen = 0;
                return;
            }

            if (rawValue.Length <= remaining)
            {
                EnsureTextCapacity(_textLen + rawValue.Length);
                if (!Utf8XmlReader.TryUnescapeUtf8(rawValue, tokenType, xmlVersion, _textBuf.AsSpan(_textLen, rawValue.Length), out int unescLen))
                {
                    Diagnostics.Add("TAX-TEXT-LIMIT", TaxDiagnosticSeverity.Error, _textOffset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Leaf element text exceeds MaxTextBytes ({_options.MaxTextBytes})."));
                    _textOverflowed = true;
                    _textLen = 0;
                    return;
                }

                _textLen += unescLen;
                return;
            }

            byte[] scratch = ArrayPool<byte>.Shared.Rent(remaining);
            try
            {
                if (!Utf8XmlReader.TryUnescapeUtf8(rawValue, tokenType, xmlVersion, scratch.AsSpan(0, remaining), out int unescLen))
                {
                    Diagnostics.Add("TAX-TEXT-LIMIT", TaxDiagnosticSeverity.Error, _textOffset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Leaf element text exceeds MaxTextBytes ({_options.MaxTextBytes})."));
                    _textOverflowed = true;
                    _textLen = 0;
                    return;
                }

                AppendText(scratch.AsSpan(0, unescLen));
            }
            finally
            {
                XmlZeroingArrayPool.Return(scratch);
            }
        }

        internal void HandleEndElement(long offset)
        {
            FlushStartTagIfOpen();
            if (Fatal)
                return;
            FlushTextIfAny();

            if (_skipUntilDepth >= 0)
            {
                if (Depth == _skipUntilDepth)
                    _skipUntilDepth = -1;
            }
            else
            {
                _handler.OnEndElement(Depth, offset);
            }

            _ns.PopScope();
            Depth--;
        }

        internal void FlushFinal(long offset)
        {
            FlushStartTagIfOpen();
            if (Fatal)
                return;
            FlushTextIfAny();
            if (Depth != 0)
            {
                Diagnostics.Add("XML-SYNTAX", TaxDiagnosticSeverity.Error, offset, Depth, "/", "Unclosed XML elements at end of stream.");
            }
        }

        private void FlushStartTagIfOpen()
        {
            if (!_inStartTag)
                return;

            _inStartTag = false;
            _textLen = 0;
            _textOverflowed = false;

            if (_skipUntilDepth >= 0)
            {
                if (_pendingEmpty)
                {
                    _ns.PopScope();
                    Depth--;
                }

                return;
            }

            bool resolved;
            try
            {
                resolved = _startTag!.TryResolveNamespaces(_ns, out _, checkDuplicateExpandedAttributes: true);
            }
            catch (FormatException)
            {
                Diagnostics.Add("XML-DUP-ATTR", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Duplicate expanded attribute name.");
                Fatal = true;
                return;
            }

            if (!resolved)
            {
                Diagnostics.Add("XML-NS-UNBOUND", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Unbound namespace prefix on element or attribute.");
                Fatal = true;
                return;
            }

            _handler.OnStartElement(
                _startTag,
                Depth,
                _pendingOffset,
                out bool skipSubtree);

            if (_pendingEmpty)
            {
                if (!skipSubtree)
                {
                    _handler.OnEndElement(Depth, _pendingOffset);
                }

                _ns.PopScope();
                Depth--;
            }
            else if (skipSubtree)
            {
                _skipUntilDepth = Depth;
            }
        }

        private void FlushTextIfAny()
        {
            if (_textLen > 0)
            {
                _handler.OnText(_textBuf.AsSpan(0, _textLen), Depth, _textOffset);
                _textLen = 0;
            }

            _textOverflowed = false;
        }

        private void AppendText(ReadOnlySpan<byte> utf8)
        {
            if (utf8.IsEmpty)
                return;

            if (_textLen + utf8.Length > _options.MaxTextBytes)
            {
                Diagnostics.Add("TAX-TEXT-LIMIT", TaxDiagnosticSeverity.Error, _textOffset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Leaf element text exceeds MaxTextBytes ({_options.MaxTextBytes})."));
                _textOverflowed = true;
                _textLen = 0;
                return;
            }

            EnsureTextCapacity(_textLen + utf8.Length);
            utf8.CopyTo(_textBuf.AsSpan(_textLen));
            _textLen += utf8.Length;
        }

        private void EnsureTextCapacity(int needed)
        {
            if (needed <= _textBuf.Length)
                return;

            int next = Math.Min(Math.Max(_textBuf.Length * 2, needed), _options.MaxTextBytes);
            byte[] grown = ArrayPool<byte>.Shared.Rent(next);
            byte[] old = _textBuf;
            Buffer.BlockCopy(old, 0, grown, 0, _textLen);
            _textBuf = grown;
            if (old.Length > 0)
                XmlZeroingArrayPool.Return(old);
        }

        public void Dispose()
        {
            byte[] text = _textBuf;
            _textBuf = [];
            try
            {
                try
                {
                    _ns.Dispose();
                }
                finally
                {
                    _startTag?.Dispose();
                }
            }
            finally
            {
                if (text.Length > 0)
                    XmlZeroingArrayPool.Return(text);
            }
        }
    }
}
