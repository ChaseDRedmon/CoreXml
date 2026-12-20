using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace System.Text.Xml.TaxFiling;

[StructLayout(LayoutKind.Auto)]
internal struct StreamingAttributeSlot
{
    public int NsStart;
    public int NsLength;
    public int LocalStart;
    public int LocalLength;
    public int ValueStart;
    public int ValueLength;
}

internal interface IStreamingTaxHandler
{
    void OnStartElement(
        ReadOnlySpan<byte> namespaceUri,
        ReadOnlySpan<byte> localName,
        int depth,
        long byteOffset,
        ReadOnlySpan<byte> attrArena,
        ReadOnlySpan<StreamingAttributeSlot> attributes,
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
        byte[] buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        var scanner = new ScannerState(options, diagnostics, handler);
        int offset = 0;
        int count = 0;
        int prevConsumed = -1;
        bool eof = false;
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

        try
        {
            while (true)
            {
                options.CancellationToken.ThrowIfCancellationRequested();

                if (!eof && (count < buffer.Length / 2 || (prevConsumed == 0 && count < buffer.Length)))
                {
                    if (offset > 0)
                    {
                        Buffer.BlockCopy(buffer, offset, buffer, 0, count);
                        offset = 0;
                    }

                    int read = stream.Read(buffer, count, buffer.Length - count);
                    if (read == 0)
                    {
                        eof = true;
                    }
                    else
                    {
                        count += read;
                    }
                }
                else if (!eof && count == buffer.Length && prevConsumed == 0)
                {
                    int nextSize = Math.Min(buffer.Length * 2, MaxTokenBufferBytes);
                    if (nextSize <= buffer.Length)
                    {
                        diagnostics.Add("TAX-TOKEN-LIMIT", TaxDiagnosticSeverity.Error, totalConsumed, scanner.Depth, "/", "Single XML token exceeds maximum streaming buffer capacity.");
                        return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
                    }

                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    Buffer.BlockCopy(buffer, offset, grown, 0, count);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                    offset = 0;

                    int read = stream.Read(buffer, count, buffer.Length - count);
                    if (read == 0)
                    {
                        eof = true;
                    }
                    else
                    {
                        count += read;
                    }
                }

                if (totalConsumed + count > options.MaxDocumentBytes)
                {
                    diagnostics.Add("TAX-SIZE-LIMIT", TaxDiagnosticSeverity.Error, totalConsumed, scanner.Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Stream exceeds MaxDocumentBytes ({options.MaxDocumentBytes})."));
                    return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
                }

                int consumed = ProcessChunk(buffer.AsSpan(offset, count), eof, ref state, readerOptions.Version, totalConsumed, ref scanner, out bool fatal);
                prevConsumed = consumed;
                offset += consumed;
                count -= consumed;
                totalConsumed += consumed;

                if (fatal)
                    return (totalConsumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);

                if (eof && count == 0)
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
        finally
        {
            scanner.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static (long BytesProcessed, long ElementsProcessed, int MaxDepthObserved) RunSpan(
        ReadOnlySpan<byte> utf8Xml,
        TaxFilingValidationOptions options,
        TaxDiagnosticCollector diagnostics,
        IStreamingTaxHandler handler)
    {
        if (utf8Xml.Length > options.MaxDocumentBytes)
        {
            diagnostics.Add("TAX-SIZE-LIMIT", TaxDiagnosticSeverity.Error, 0, 0, "/", string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxDocumentBytes ({options.MaxDocumentBytes})."));
            return (0, 0, 0);
        }

        var scanner = new ScannerState(options, diagnostics, handler);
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
        try
        {
            int consumed = ProcessChunk(utf8Xml, isFinalBlock: true, ref state, readerOptions.Version, baseOffset: 0, ref scanner, out bool fatal);
            if (!fatal)
            {
                scanner.FlushFinal(consumed);
                handler.OnComplete(consumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
            }

            return (consumed, scanner.ElementsProcessed, scanner.MaxDepthObserved);
        }
        finally
        {
            scanner.Dispose();
        }
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> chunk,
        bool isFinalBlock,
        ref Utf8XmlReaderState state,
        XmlVersion xmlVersion,
        long baseOffset,
        ref ScannerState scanner,
        out bool fatal)
    {
        fatal = false;
        var reader = new Utf8XmlReader(chunk, isFinalBlock, state);
        try
        {
            while (reader.Read())
            {
                long offset = baseOffset + reader.TokenStartIndex;
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        scanner.HandleStartElement(reader.PrefixSpan, reader.LocalNameSpan, reader.IsEmptyElement, offset);
                        break;
                    case XmlTokenType.Attribute:
                        scanner.HandleAttribute(reader.PrefixSpan, reader.LocalNameSpan, reader.ValueSpan, reader.ValueIsEscaped, xmlVersion, offset);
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            string msg = ex.Message;
            string code = msg.Contains("DTD", StringComparison.OrdinalIgnoreCase) ||
                          msg.Contains("DOCTYPE", StringComparison.OrdinalIgnoreCase)
                ? "TAX-DTD-PROHIBITED"
                : "XML-SYNTAX";
            scanner.Diagnostics.Add(code, TaxDiagnosticSeverity.Error, baseOffset + reader.BytesConsumed, scanner.Depth, "/", msg);
            fatal = true;
            state = reader.CurrentState;
            return (int)reader.BytesConsumed;
        }
    }

    internal static bool TryParseExactDecimalUtf8(ReadOnlySpan<byte> utf8, out decimal value)
    {
        utf8 = TrimAsciiWhitespace(utf8);
        if (utf8.IsEmpty)
        {
            value = 0m;
            return false;
        }

        // Reject scientific notation, grouping commas, or trailing garbage.
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            bool ok = (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'.' || (i == 0 && (b == (byte)'-' || b == (byte)'+'));
            if (!ok)
            {
                value = 0m;
                return false;
            }
        }

        if (!Utf8Parser.TryParse(utf8, out value, out int consumed, 'G') || consumed != utf8.Length)
            return false;

        // Guard against silent System.Decimal rounding on >28 significant digits below decimal.MaxValue.
        return utf8.Length <= 28 || HasExactDecimalPrecisionUtf8(utf8);
    }

    private static bool HasExactDecimalPrecisionUtf8(ReadOnlySpan<byte> utf8)
    {
        int start = utf8[0] is (byte)'+' or (byte)'-' ? 1 : 0;
        int dot = utf8.IndexOf((byte)'.');
        int firstNonZero = -1;
        int lastNonZero = -1;
        int lastNonZeroFracPos = 0;
        int digits = 0;
        for (int i = start; i < utf8.Length; i++)
        {
            if (i == dot) continue;
            if (utf8[i] != (byte)'0')
            {
                if (firstNonZero < 0) firstNonZero = digits;
                lastNonZero = digits;
                if (dot >= 0 && i > dot)
                    lastNonZeroFracPos = i - dot;
            }
            digits++;
        }

        if (firstNonZero < 0) return true;
        return lastNonZeroFracPos <= 28 && (lastNonZero - firstNonZero + 1) <= 28;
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
        if (utf8.Length != 10 || utf8[4] != (byte)'-' || utf8[7] != (byte)'-')
            return false;

        Span<char> chars = stackalloc char[10];
        for (int i = 0; i < 10; i++)
        {
            byte b = utf8[i];
            if (b >= 0x80) return false;
            chars[i] = (char)b;
        }

        return DateOnly.TryParseExact(chars, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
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

    internal static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> utf8)
    {
        int start = 0;
        while (start < utf8.Length && IsXmlWhitespace(utf8[start]))
            start++;

        int end = utf8.Length;
        while (end > start && IsXmlWhitespace(utf8[end - 1]))
            end--;

        return utf8.Slice(start, end - start);
    }

    private static bool IsXmlWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    [StructLayout(LayoutKind.Auto)]
    private struct RawAttrSlot
    {
        public int PrefixStart;
        public int PrefixLength;
        public int LocalStart;
        public int LocalLength;
        public int ValueStart;
        public int ValueLength;
    }

    private sealed class ScannerState : IDisposable
    {
        private readonly TaxFilingValidationOptions _options;
        internal readonly TaxDiagnosticCollector Diagnostics;
        private readonly IStreamingTaxHandler _handler;
        private readonly Utf8XmlNamespaceResolver _ns;

        private byte[] _arena;
        private int _arenaLen;
        private RawAttrSlot[] _rawAttrs;
        private int _rawAttrCount;
        private StreamingAttributeSlot[] _resolvedAttrs;

        private int _pendingPrefixStart;
        private int _pendingPrefixLen;
        private int _pendingLocalStart;
        private int _pendingLocalLen;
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
            _ns = new Utf8XmlNamespaceResolver(maxBindings: Math.Max(64, options.MaxDepth * 16));
            _arena = ArrayPool<byte>.Shared.Rent(4096);
            _rawAttrs = new RawAttrSlot[Math.Min(16, options.MaxAttributes)];
            _resolvedAttrs = new StreamingAttributeSlot[Math.Min(16, options.MaxAttributes)];
            _textBuf = ArrayPool<byte>.Shared.Rent(Math.Min(4096, options.MaxTextBytes));
            _skipUntilDepth = -1;
        }

        internal void HandleStartElement(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> localName, bool isEmptyElement, long offset)
        {
            FlushStartTagIfOpen();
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
            _arenaLen = 0;
            _rawAttrCount = 0;
            _pendingPrefixStart = AppendBytes(prefix, out _pendingPrefixLen);
            _pendingLocalStart = AppendBytes(localName, out _pendingLocalLen);
            _pendingEmpty = isEmptyElement;
            _pendingOffset = offset;
            _inStartTag = true;
        }

        internal void HandleAttribute(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> localName, ReadOnlySpan<byte> rawValue, bool isEscaped, XmlVersion xmlVersion, long offset)
        {
            if (!_inStartTag)
                return;

            int valStart;
            int valLen;
            if (!isEscaped)
            {
                valStart = AppendBytes(rawValue, out valLen);
            }
            else
            {
                valStart = AppendUnescaped(rawValue, XmlTokenType.Attribute, xmlVersion, out valLen);
            }

            ReadOnlySpan<byte> decodedVal = _arena.AsSpan(valStart, valLen);
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, localName, out _))
            {
                if (!_ns.TryDeclare(prefix, localName, decodedVal))
                {
                    Diagnostics.Add("XML-NS-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", "Invalid or excessive namespace declaration.");
                    Fatal = true;
                }

                return;
            }

            // Skip storing attributes when already inside an ignored extension subtree.
            if (_skipUntilDepth >= 0)
                return;

            if (_rawAttrCount >= _options.MaxAttributes)
            {
                Diagnostics.Add("TAX-ATTR-LIMIT", TaxDiagnosticSeverity.Error, offset, Depth, "/", string.Create(CultureInfo.InvariantCulture, $"Element attribute count exceeds MaxAttributes ({_options.MaxAttributes})."));
                Fatal = true;
                return;
            }

            if (_rawAttrCount == _rawAttrs.Length)
            {
                Array.Resize(ref _rawAttrs, Math.Min(_rawAttrs.Length * 2, _options.MaxAttributes));
                Array.Resize(ref _resolvedAttrs, _rawAttrs.Length);
            }

            int pStart = AppendBytes(prefix, out int pLen);
            int lStart = AppendBytes(localName, out int lLen);
            _rawAttrs[_rawAttrCount++] = new RawAttrSlot
            {
                PrefixStart = pStart,
                PrefixLength = pLen,
                LocalStart = lStart,
                LocalLength = lLen,
                ValueStart = valStart,
                ValueLength = valLen,
            };
        }

        internal void HandleText(ReadOnlySpan<byte> rawValue, bool isEscaped, XmlTokenType tokenType, XmlVersion xmlVersion, long offset)
        {
            FlushStartTagIfOpen();
            if (_skipUntilDepth >= 0 || _textOverflowed)
                return;

            if (_textLen == 0)
                _textOffset = offset;

            if (!isEscaped)
            {
                AppendText(rawValue);
            }
            else
            {
                int savedArena = _arenaLen;
                int start = AppendUnescaped(rawValue, tokenType, xmlVersion, out int unescLen);
                AppendText(_arena.AsSpan(start, unescLen));
                _arenaLen = savedArena;
            }
        }

        internal void HandleEndElement(long offset)
        {
            FlushStartTagIfOpen();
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

            ReadOnlySpan<byte> elemPrefix = _arena.AsSpan(_pendingPrefixStart, _pendingPrefixLen);
            ReadOnlySpan<byte> elemLocal = _arena.AsSpan(_pendingLocalStart, _pendingLocalLen);
            if (!_ns.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> elemNs))
            {
                Diagnostics.Add("XML-NS-UNBOUND", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Unbound namespace prefix on element.");
                Fatal = true;
                return;
            }

            int attrCount = _rawAttrCount;
            if (attrCount > 0)
            {
                _ns.BeginAttributeCheck();
                for (int i = 0; i < attrCount; i++)
                {
                    RawAttrSlot raw = _rawAttrs[i];
                    ReadOnlySpan<byte> aPrefix = _arena.AsSpan(raw.PrefixStart, raw.PrefixLength);
                    ReadOnlySpan<byte> aLocal = _arena.AsSpan(raw.LocalStart, raw.LocalLength);
                    if (!_ns.TryLookupNamespace(aPrefix, isAttribute: true, out ReadOnlySpan<byte> aNs))
                    {
                        Diagnostics.Add("XML-NS-UNBOUND", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Unbound namespace prefix on attribute.");
                        Fatal = true;
                        return;
                    }

                    if (!_ns.TryAddExpandedAttribute(aNs, aLocal))
                    {
                        Diagnostics.Add("XML-DUP-ATTR", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Duplicate expanded attribute name.");
                        Fatal = true;
                        return;
                    }

                    int nsStart = AppendBytes(aNs, out int nsLen);
                    _resolvedAttrs[i] = new StreamingAttributeSlot
                    {
                        NsStart = nsStart,
                        NsLength = nsLen,
                        LocalStart = raw.LocalStart,
                        LocalLength = raw.LocalLength,
                        ValueStart = raw.ValueStart,
                        ValueLength = raw.ValueLength,
                    };
                }
            }

            _handler.OnStartElement(
                elemNs,
                elemLocal,
                Depth,
                _pendingOffset,
                _arena,
                _resolvedAttrs.AsSpan(0, attrCount),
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

        private int AppendBytes(ReadOnlySpan<byte> bytes, out int length)
        {
            length = bytes.Length;
            if (length == 0)
                return 0;

            EnsureArenaCapacity(_arenaLen + length);
            int start = _arenaLen;
            bytes.CopyTo(_arena.AsSpan(start));
            _arenaLen += length;
            return start;
        }

        private int AppendUnescaped(ReadOnlySpan<byte> raw, XmlTokenType tokenType, XmlVersion xmlVersion, out int length)
        {
            EnsureArenaCapacity(_arenaLen + Math.Max(64, raw.Length));
            while (true)
            {
                Span<byte> dest = _arena.AsSpan(_arenaLen);
                if (Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, xmlVersion, dest, out length))
                {
                    int start = _arenaLen;
                    _arenaLen += length;
                    return start;
                }

                if (raw.Length > _options.MaxTextBytes)
                {
                    Diagnostics.Add("TAX-TEXT-LIMIT", TaxDiagnosticSeverity.Error, _pendingOffset, Depth, "/", "Escaped token exceeds MaxTextBytes.");
                    Fatal = true;
                    length = 0;
                    return 0;
                }

                EnsureArenaCapacity(checked(_arena.Length * 2));
            }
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

            if (_textLen + utf8.Length > _textBuf.Length)
            {
                int next = Math.Min(Math.Max(_textBuf.Length * 2, _textLen + utf8.Length), _options.MaxTextBytes);
                byte[] grown = ArrayPool<byte>.Shared.Rent(next);
                Buffer.BlockCopy(_textBuf, 0, grown, 0, _textLen);
                ArrayPool<byte>.Shared.Return(_textBuf);
                _textBuf = grown;
            }

            utf8.CopyTo(_textBuf.AsSpan(_textLen));
            _textLen += utf8.Length;
        }

        private void EnsureArenaCapacity(int needed)
        {
            if (needed <= _arena.Length)
                return;

            int next = Math.Max(_arena.Length * 2, needed);
            byte[] grown = ArrayPool<byte>.Shared.Rent(next);
            Buffer.BlockCopy(_arena, 0, grown, 0, _arenaLen);
            ArrayPool<byte>.Shared.Return(_arena);
            _arena = grown;
        }

        public void Dispose()
        {
            _ns.Dispose();
            byte[] arena = _arena;
            _arena = [];
            if (arena.Length > 0) ArrayPool<byte>.Shared.Return(arena);
            byte[] text = _textBuf;
            _textBuf = [];
            if (text.Length > 0) ArrayPool<byte>.Shared.Return(text);
        }
    }
}
