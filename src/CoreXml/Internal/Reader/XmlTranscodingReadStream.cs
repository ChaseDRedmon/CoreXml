using System.Buffers;
using System.Globalization;
using System.Text;

namespace CoreXml.Internal.Reader;

// A single asynchronous consumer borrows the input. Decoding and XML parsing
// have separate state, so a transport charset never rewrites XML markup.
internal sealed class XmlTranscodingReadStream : Stream
{
    private const int Block = 4096;
    private static readonly UTF8Encoding s_utf8 = new(false, true);
    internal static readonly UnicodeEncoding Utf16Le = new(false, false, true);
    internal static readonly UnicodeEncoding Utf16Be = new(true, false, true);

    [ThreadStatic]
    private static XmlTranscodingReadStream? t_spare;

    private Stream _source;
    private bool _explicitEndian;
    private Encoding _encoding;
    private Decoder? _decoder;
    private byte[]? _input;
    private char[]? _chars;
    private byte[]? _encoded;
    private ReadOnlyMemory<byte> _output;
    private long _offset;
    private int _start;
    private int _end;
    private bool _initialized;
    private bool _eof;
    private bool _complete;
    private bool _disposed;

    internal XmlTranscodingReadStream(Stream source, Encoding encoding, bool transport = false, bool explicitEndian = false)
    {
        _source = source;
        _encoding = StrictDecoder(encoding);
        IsTransport = transport;
        _explicitEndian = explicitEndian;
    }

    // Internal readers dispose a lease exactly once, after the last awaited
    // read. Directly constructed streams keep their normal disposal lifetime.
    private bool PoolOnDispose { get; init; }

    internal static XmlTranscodingReadStream Borrow(Stream source, Encoding encoding,
        bool transport = false, bool explicitEndian = false)
    {
        if (t_spare is not { } stream)
            return new XmlTranscodingReadStream(source, encoding, transport, explicitEndian) { PoolOnDispose = true };

        t_spare = null;
        stream._encoding = StrictDecoder(encoding);
        stream._source = source;
        stream.IsTransport = transport;
        stream._explicitEndian = explicitEndian;
        stream._disposed = false;
        return stream;
    }

    private static Encoding StrictDecoder(Encoding encoding)
    {
        switch (encoding.CodePage)
        {
            case 65001: return s_utf8;
            case 1200: return Utf16Le;
            case 1201: return Utf16Be;
            case 12000: return XmlEncoding.StrictUtf32LeNoBom;
            case 12001: return XmlEncoding.StrictUtf32BeNoBom;
            case 1252: return Windows1252;
            case 28591: return Encoding.Latin1; // Every byte is defined.
            case 20127: return CodePage.StrictAscii;
            default:
                if (encoding.DecoderFallback is DecoderExceptionFallback) return encoding;
                var clone = (Encoding)encoding.Clone();
                clone.DecoderFallback = DecoderFallback.ExceptionFallback;
                return clone;
        }
    }

    internal bool IsTransport { get; private set; }

    internal static Encoding Windows1252 => CodePage.Strict;

    private static class CodePage
    {
        internal static readonly Encoding StrictAscii =
            Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        internal static readonly Encoding Strict =
            CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            ?? throw new InvalidOperationException("The Windows-1252 decoder is unavailable.");
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return 0;

        _input ??= ArrayPool<byte>.Shared.Rent(Block);
        if (!_initialized)
        {
            if (IsTransport)
            {
                _end = await _source.ReadAtLeastAsync(_input.AsMemory(0, Block), 4,
                    throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                _start = ResolveTransportBom(_input.AsSpan(0, _end));
                _eof = _end < 4;
            }
            _initialized = true;
        }

        while (_output.IsEmpty && !_complete)
        {
            if (_start == _end && !_eof)
            {
                _start = 0;
                _end = await _source.ReadAsync(_input.AsMemory(0, Block), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                _eof = _end == 0;
            }
            Decode();
        }

        int count = Math.Min(buffer.Length, _output.Length);
        _output.Span[..count].CopyTo(buffer.Span);
        _output = _output[count..];
        return count;
    }

    private void Decode()
    {
        var source = _input.AsMemory(_start, _end - _start);
        // These encodings are stateless and agree on all 128 ASCII values.
        // Do not bypass the decoder when a multi-byte scalar can be pending.
        if (_encoding.CodePage is 28591 or 1252 or 20127 && Ascii.IsValid(source.Span))
        {
            _output = source;
            _offset += source.Length;
            _start = _end;
            _complete = _eof;
            return;
        }

        _decoder ??= _encoding.GetDecoder();
        _chars ??= ArrayPool<char>.Shared.Rent(Block);
        int consumed, written;
        bool done;
        try
        {
            _decoder.Convert(source.Span, _chars.AsSpan(0, Block), _eof, out consumed, out written, out done);
        }
        catch (DecoderFallbackException error) when (error.BytesUnknown is { } bytes &&
            _offset + error.Index is >= 0 and <= int.MaxValue)
        {
            // Index can be negative for a code unit carried from a prior block.
            int index = (int)(_offset + error.Index);
            throw new DecoderFallbackException(
                string.Create(CultureInfo.InvariantCulture, $"Invalid byte sequence in XML content at index {index}."), bytes, index);
        }
        if (consumed == 0 && written == 0 && !done)
            throw new InvalidDataException("The XML decoder made no progress.");
        _start += consumed;
        _offset += consumed;
        _complete = _eof && done;
        if (written == 0) return;
        _encoded ??= ArrayPool<byte>.Shared.Rent(s_utf8.GetMaxByteCount(Block));
        int count = s_utf8.GetBytes(_chars.AsSpan(0, written), _encoded);
        _output = _encoded.AsMemory(0, count);
    }

    private int ResolveTransportBom(ReadOnlySpan<byte> bytes)
    {
        if (Utf8XmlPrimitives.UnsupportedByteSignature(bytes)) throw new XmlProcessingException("Unsupported XML byte signature/order.");
        if (bytes.StartsWith("\uFEFF"u8))
        {
            if (_explicitEndian)
            {
                string label = _encoding.CodePage == 1200 ? "utf-16le" : "utf-16be";
                throw new XmlProcessingException($"UTF-8 BOM conflicts with Content-Type charset '{label}'.");
            }
            _encoding = s_utf8;
            return 3;
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            if (_explicitEndian && _encoding.CodePage == 1200)
                throw new XmlProcessingException("UTF-16BE BOM conflicts with Content-Type charset 'utf-16le'.");
            _encoding = Utf16Be;
            return 2;
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            if (_explicitEndian && _encoding.CodePage == 1201)
                throw new XmlProcessingException("UTF-16LE BOM conflicts with Content-Type charset 'utf-16be'.");
            _encoding = Utf16Le;
            return 2;
        }
        return 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
        {
            base.Dispose(disposing);
            return;
        }

        _disposed = true;
        _output = default;
        if (_input is not null) ArrayPool<byte>.Shared.Return(_input, clearArray: true);
        if (_chars is not null) ArrayPool<char>.Shared.Return(_chars, clearArray: true);
        if (_encoded is not null) ArrayPool<byte>.Shared.Return(_encoded, clearArray: true);
        _input = _encoded = null;
        _chars = null;
        _source = Stream.Null;
        _encoding = s_utf8;
        _decoder = null;
        _offset = _start = _end = 0;
        _initialized = _eof = _complete = false;
        base.Dispose(disposing);
        if (PoolOnDispose) t_spare ??= this;
    }
}
