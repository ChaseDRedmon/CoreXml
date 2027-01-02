// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Internal.Reader;

// Strict, non-owning byte bridge. Utf16ConformanceXmlReader remains the only declaration parser.
internal sealed class XmlStreamTextReader : TextReader
{
    private enum Kind { Utf8, Utf16Le, Utf16Be, Utf32Le, Utf32Be, Latin1, Ascii, Windows1252, Custom }

    [InlineArray(2)]
    private struct CharacterPair
    {
        private char _element;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the Stream lifetime; XmlStreamTextReader never disposes borrowed streams.")]
    private readonly Stream? _source;
    private ReadOnlyMemory<byte> _memory;
    private readonly bool _strictUtf8Utf16;
    private readonly bool _allowLatin1AndWindows1252;
    private readonly bool _allowAdditionalEncodings;
    private readonly EncodingProvider? _encodingProvider;
    private readonly bool _historicalExperimentalSemantics;
    private readonly int _byteBufferSize;
    private readonly bool _poolBytes;
    private byte[] _bytes;
    private CharacterPair _characters;
    private byte? _firstUtf16Byte;
    private Utf16ParserInput? _input;
    private Encoding? _encoding;
    private Decoder? _decoder;
    private DecoderFallbackException? _decodingError;
    private Kind _kind;
    private int _bytePosition, _byteLength, _characterPosition, _characterLength;
    private bool _initialized, _configured, _bom, _eof, _closed;
    private bool _isEbcdicSignature, _customDecoderFlushed;
    private bool _utf8ScalarBoundary;
    private volatile bool _failed;
    private readonly Lock _operationGate = new();
    private bool _reading;

    internal XmlStreamTextReader(Stream source, bool strictUtf8Utf16 = false, bool historicalExperimentalSemantics = false,
        bool allowLatin1AndWindows1252 = false, int byteBufferSize = 4096,
        bool allowAdditionalEncodings = false, EncodingProvider? encodingProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        if (byteBufferSize is < 4 or > 4096) throw new ArgumentOutOfRangeException(nameof(byteBufferSize));
        // Never pass a shared array to an arbitrary Stream, including a
        // MemoryStream subclass that overrides Read or ReadAsync.
        _byteBufferSize = byteBufferSize;
        _poolBytes = source is OwnedByteInput || source.GetType() == typeof(MemoryStream);
        _bytes = _poolBytes ? [] : new byte[byteBufferSize];
        _strictUtf8Utf16 = strictUtf8Utf16;
        _historicalExperimentalSemantics = historicalExperimentalSemantics;
        _allowLatin1AndWindows1252 = allowLatin1AndWindows1252 && source is not XmlUtf8TransportStream;
        _allowAdditionalEncodings = allowAdditionalEncodings && source is not XmlUtf8TransportStream;
        _encodingProvider = encodingProvider;
        if (source is XmlTranscodingReadStream)
        {
            // The transcoding stream outputs strict UTF-8. Interpret all output as
            // UTF-8 data, including any subsequent U+FEFF or NUL.
            SetEncoding(Kind.Utf8);
            _initialized = _configured = true;
        }
    }

    internal XmlStreamTextReader(ReadOnlyMemory<byte> source, bool strictUtf8Utf16 = false, bool historicalExperimentalSemantics = false,
        bool allowLatin1AndWindows1252 = false, bool allowAdditionalEncodings = false, EncodingProvider? encodingProvider = null)
    {
        _source = null;
        _memory = source;
        _byteBufferSize = 0;
        _poolBytes = false;
        _bytes = [];
        _bytePosition = 0;
        _byteLength = source.Length;
        _eof = true;
        _strictUtf8Utf16 = strictUtf8Utf16;
        _historicalExperimentalSemantics = historicalExperimentalSemantics;
        _allowLatin1AndWindows1252 = allowLatin1AndWindows1252;
        _allowAdditionalEncodings = allowAdditionalEncodings;
        _encodingProvider = encodingProvider;
    }

    private ReadOnlySpan<byte> RawBytes => _source is null ? _memory.Span : _bytes.AsSpan();
    internal string? EncodingName => _encoding?.WebName;
    internal void Attach(Utf16ParserInput input)
    {
        RejectPendingRead();
        if (_input is not null) throw new InvalidOperationException("Byte input is already attached.");
        _input = input;
    }

    public override int Read(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length || count > buffer.Length - index) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
        BeginRead(needsOwner: count != 0);
        try
        {
            if (_failed || count == 0) return 0;
            CheckReadState();
            int written;
            while (!TryReadBuffered(buffer.AsSpan(index, count), out written))
            {
                if (_source is null) break;
                var (offset, request) = GetRawReadRequest();
                int read = _source.Read(_bytes, offset, request);
                CommitRawRead(offset, request, read);
            }
            CheckReadState();
            if (written == 0) ReleaseBytes();
            return written;
        }
        catch { Fault(); throw; }
        finally { EndRead(); }
    }

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginRead(needsOwner: !buffer.IsEmpty);
        try
        {
            if (_failed || buffer.IsEmpty) return 0;
            CheckReadState();
            int written;
            while (!TryReadBuffered(buffer.Span, out written))
            {
                if (_source is null) break;
                var (offset, request) = GetRawReadRequest();
                // Await settlement even if cancellation is ignored. A late source exception wins.
                int read;
                try
                {
                    read = await _source.ReadAsync(_bytes.AsMemory(offset, request), cancellationToken).ConfigureAwait(false);
                }
                catch (DecoderFallbackException error) when (_source is XmlTranscodingReadStream { IsTransport: false })
                {
                    _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
                    throw;
                }
                cancellationToken.ThrowIfCancellationRequested();
                CommitRawRead(offset, request, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            CheckReadState();
            if (written == 0) ReleaseBytes();
            return written;
        }
        catch { Fault(); throw; }
        finally { EndRead(); }
    }

    // I/O-free buffered stage: false requests raw input with no output; true completes this Read,
    // possibly with zero characters at EOF. Only the drivers acquire more bytes.
    private bool TryReadBuffered(Span<char> buffer, out int written)
    {
        written = 0;
        if (!_initialized)
        {
            if (_byteLength < 4 && !_eof) return false;
            SelectSignature();
        }
        while (written < buffer.Length)
        {
            if (_characterPosition < _characterLength)
            {
                int copy = Math.Min(buffer.Length - written, _characterLength - _characterPosition);
                ReadOnlySpan<char> pending = _characters;
                pending.Slice(_characterPosition, copy).CopyTo(buffer[written..]);
                _characterPosition += copy;
                written += copy;
                if (!_configured) return true;
                continue;
            }
            // Publish and let Utf16ParserInput consume the valid prefix before locating the fault.
            // A known decoding failure must never trigger another raw read.
            if (_decodingError is not null)
            {
                if (written > 0) return true;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
            }
            if (_bytePosition == _byteLength && !_eof)
                return written > 0;
            if (!_configured)
            {
                // Publish at most one character until '>' commits the encoding.
                // The stream still supplies one byte at a time after the signature.
                if (_firstUtf16Byte is byte first)
                {
                    _firstUtf16Byte = null;
                    if (_bytePosition < _byteLength)
                    {
                        int second = RawBytes[_bytePosition];
                        int unit = _kind == Kind.Utf16Le ? first | (second << 8) : (first << 8) | second;
                        if (unit < 0x80)
                        {
                            buffer[written++] = (char)unit;
                            _bytePosition++;
                            return true;
                        }
                    }

                    // Non-ASCII or EOF. Replay the saved byte as its own non-final
                    // chunk to preserve surrogate checks and fallback error offsets.
                    _decoder = _encoding!.GetDecoder();
                    _decoder.Convert([first], _characters, flush: false, out _, out _, out _);
                }
                else if (_decoder is null)
                {
                    // No partial scalar is pending. Publish one ASCII character at
                    // most, even when the entire document arrived in this read.
                    if (_bytePosition == _byteLength) return true;
                    ReadOnlySpan<byte> raw = RawBytes;
                    if (_kind == Kind.Utf8 && raw[_bytePosition] < 0x80)
                    {
                        buffer[written++] = (char)raw[_bytePosition++];
                        return true;
                    }
                    if (_kind is Kind.Utf16Le or Kind.Utf16Be)
                    {
                        int available = _byteLength - _bytePosition;
                        if (available == 1 && !_eof)
                        {
                            _firstUtf16Byte = raw[_bytePosition++];
                            return false;
                        }
                        if (available >= 2)
                        {
                            char unit = ReadUtf16Unit(raw.Slice(_bytePosition, 2), _kind == Kind.Utf16Be);
                            if (unit < 0x80)
                            {
                                buffer[written++] = unit;
                                _bytePosition += 2;
                                return true;
                            }
                        }
                    }
                    _decoder = _encoding!.GetDecoder();
                }
                int offered = Math.Min(1, _byteLength - _bytePosition);
                bool flush = _eof && offered == _byteLength - _bytePosition;
                int bytesUsed, charsUsed;
                bool completed;
                try
                {
                    _decoder.Convert(RawBytes.Slice(_bytePosition, offered), _characters, flush,
                        out bytesUsed, out charsUsed, out completed);
                }
                catch (DecoderFallbackException error)
                {
                    _decodingError = error;
                    if (written > 0) return true;
                    _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
                    throw;
                }
                if (_kind == Kind.Utf8 && bytesUsed != 0) _utf8ScalarBoundary = charsUsed != 0;
                _bytePosition += bytesUsed;
                _characterPosition = 0;
                _characterLength = charsUsed;
                if (bytesUsed == 0 && charsUsed == 0)
                {
                    if (flush && completed) return true;
                    ThrowHelper.ThrowIOException("XML decoder made no progress.");
                }
                continue;
            }
            if (_bytePosition == _byteLength && !(_kind == Kind.Custom && _eof && !_customDecoderFlushed)) return true;
            if (!DecodeConfigured(buffer, ref written)) return written > 0;
        }
        return true;
    }

    private bool DecodeConfigured(Span<char> buffer, ref int written)
    {
        switch (_kind)
        {
            case Kind.Utf8:
                return DecodeUtf8(buffer, ref written);
            case Kind.Ascii:
                return DecodeAscii(buffer, ref written);
            case Kind.Latin1:
                return DecodeLatin1(buffer, ref written);
            case Kind.Windows1252:
                return DecodeWindows1252(buffer, ref written);
            case Kind.Utf16Le:
                return DecodeUtf16(buffer, ref written, bigEndian: false);
            case Kind.Utf16Be:
                return DecodeUtf16(buffer, ref written, bigEndian: true);
            case Kind.Utf32Le:
                return DecodeUtf32(buffer, ref written, bigEndian: false);
            case Kind.Utf32Be:
                return DecodeUtf32(buffer, ref written, bigEndian: true);
            case Kind.Custom:
                return DecodeCustom(buffer, ref written);
            default:
                ThrowHelper.ThrowInvalidOperationException("Unknown XML encoding kind.");
                return false;
        }
    }

    private bool DecodeCustom(Span<char> buffer, ref int written)
    {
        int available = _byteLength - _bytePosition;
        if (available == 0 && !_eof) return false;
        _decoder ??= _encoding!.GetDecoder();
        bool staged = buffer.Length - written == 1;
        Span<char> dest = staged ? _characters : buffer[written..];
        int bytesUsed, charsUsed;
        bool completed;
        try
        {
            _decoder.Convert(RawBytes.Slice(_bytePosition, available), dest, _eof, out bytesUsed, out charsUsed, out completed);
        }
        catch (DecoderFallbackException error)
        {
            _decodingError = error;
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
            throw;
        }

        _bytePosition += bytesUsed;
        if (_eof && completed && _bytePosition == _byteLength)
            _customDecoderFlushed = true;
        if (charsUsed > 0)
        {
            if (staged)
            {
                _characterPosition = 0;
                _characterLength = charsUsed;
            }
            else
            {
                written += charsUsed;
            }
            return true;
        }

        if (bytesUsed > 0)
        {
            // Consumed partial multi-byte sequence or state shift (e.g. ISO-2022-JP escape) — loop/refill if needed.
            if (_bytePosition == _byteLength) return _eof;
            return true;
        }

        if (_eof && completed)
        {
            _customDecoderFlushed = true;
            return true;
        }
        if (!_eof) return false;
        _decodingError = new DecoderFallbackException("Invalid or truncated XML byte sequence.");
        if (written > 0) return false;
        _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        return false;
    }

    private bool DecodeUtf8(Span<char> buffer, ref int written)
    {
        if (!_utf8ScalarBoundary)
        {
            int offered = Math.Min(1, _byteLength - _bytePosition);
            bool stagedFallback = buffer.Length - written == 1;
            Span<char> destFallback = stagedFallback ? _characters : buffer[written..];
            bool flush = _eof && offered == _byteLength - _bytePosition;
            try
            {
                _decoder!.Convert(RawBytes.Slice(_bytePosition, offered), destFallback, flush,
                    out int bytesUsed, out int charsUsed, out bool completed);
                if (bytesUsed != 0) _utf8ScalarBoundary = charsUsed != 0;
                _bytePosition += bytesUsed;
                if (stagedFallback)
                {
                    _characterPosition = 0;
                    _characterLength = charsUsed;
                }
                else written += charsUsed;
                if (bytesUsed == 0 && charsUsed == 0 && flush && completed) return false;
                return true;
            }
            catch (DecoderFallbackException error)
            {
                _decodingError = error;
                if (written > 0) return false;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
                throw;
            }
        }

        int available = Math.Min(_byteLength - _bytePosition, buffer.Length - written);
        if (available >= 16)
        {
            ReadOnlySpan<byte> bytes = RawBytes.Slice(_bytePosition, available);
            int ascii = bytes.IndexOfAnyExceptInRange((byte)0, (byte)0x7f);
            if (ascii < 0) ascii = available;
            if (ascii >= 16)
            {
                if (Ascii.ToUtf16(bytes[..ascii], buffer.Slice(written, ascii), out int converted) != OperationStatus.Done || converted != ascii)
                    ThrowHelper.ThrowInvalidOperationException("ASCII decoding did not complete.");
                _bytePosition += ascii;
                written += ascii;
                return true;
            }
        }

        ReadOnlySpan<byte> source = RawBytes[_bytePosition.._byteLength];
        bool staged = buffer.Length - written == 1;
        Span<char> destination = staged ? _characters : buffer[written..];
        var status = Utf8.ToUtf16(source, destination, out int bytesRead, out int charsWritten,
            replaceInvalidSequences: false, isFinalBlock: _eof);
        _bytePosition += bytesRead;
        if (charsWritten > 0)
        {
            if (staged)
            {
                _characterPosition = 0;
                _characterLength = charsWritten;
            }
            else
            {
                written += charsWritten;
            }
        }
        switch (status)
        {
            case OperationStatus.Done:
            case OperationStatus.DestinationTooSmall:
                return true;
            case OperationStatus.NeedMoreData:
                return staged && charsWritten > 0;
            case OperationStatus.InvalidData:
                _decodingError = CaptureDecoderFailure(RawBytes[_bytePosition.._byteLength], _eof);
                if (staged && charsWritten > 0)
                {
                    buffer[written++] = _characters[0];
                    _characterPosition = 1;
                    return false;
                }
                if (written > 0) return false;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
                ThrowHelper.ThrowInvalidOperationException();
                return false;
            default:
                ThrowHelper.ThrowInvalidOperationException("Unexpected UTF-8 decoder status.");
                return false;
        }
    }

    private bool DecodeAscii(Span<char> buffer, ref int written)
    {
        int count = Math.Min(_byteLength - _bytePosition, buffer.Length - written);
        var status = Ascii.ToUtf16(RawBytes.Slice(_bytePosition, count), buffer.Slice(written, count), out int charsWritten);
        _bytePosition += charsWritten;
        written += charsWritten;
        if (status == OperationStatus.InvalidData)
        {
            _decodingError = CaptureDecoderFailure(RawBytes.Slice(_bytePosition, 1), flush: true);
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        }
        return true;
    }

    private bool DecodeLatin1(Span<char> buffer, ref int written)
    {
        int count = Math.Min(_byteLength - _bytePosition, buffer.Length - written);
        XmlSingleByteDecoder.Decode(RawBytes.Slice(_bytePosition, count), buffer.Slice(written, count), windows1252: false);
        _bytePosition += count;
        written += count;
        return true;
    }

    private bool DecodeWindows1252(Span<char> buffer, ref int written)
    {
        int count = Math.Min(_byteLength - _bytePosition, buffer.Length - written);
        try
        {
            int chars = XmlSingleByteDecoder.Decode(RawBytes.Slice(_bytePosition, count), buffer.Slice(written, count), windows1252: true);
            _bytePosition += count;
            written += chars;
            return true;
        }
        catch (DecoderFallbackException)
        {
            var decoder = _encoding!.GetDecoder();
            for (int i = 0; i < count; i++)
            {
                try
                {
                    decoder.Convert(RawBytes.Slice(_bytePosition, 1), buffer.Slice(written, 1), true,
                        out int bytesUsed, out int charsUsed, out _);
                    _bytePosition += bytesUsed;
                    written += charsUsed;
                }
                catch (DecoderFallbackException error)
                {
                    _decodingError = error;
                    if (written > 0) return false;
                    _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
                    throw;
                }
            }
            return true;
        }
    }

    // Matching byte orders need only a copy. Swap complete code units otherwise
    // via BinaryPrimitives.ReverseEndianness (SIMD-accelerated and overlap-safe).
    internal static void CopyUtf16(ReadOnlySpan<byte> bytes, Span<char> dest, bool bigEndian)
    {
        ReadOnlySpan<ushort> input = MemoryMarshal.Cast<byte, ushort>(bytes);
        Span<ushort> output = MemoryMarshal.Cast<char, ushort>(dest);
        ArgumentOutOfRangeException.ThrowIfLessThan(output.Length, input.Length, nameof(dest));
        if (bigEndian != BitConverter.IsLittleEndian)
        {
            input.CopyTo(output);
            return;
        }
        BinaryPrimitives.ReverseEndianness(input, output);
    }

    private bool DecodeUtf16(Span<char> buffer, ref int written, bool bigEndian)
    {
        int availableBytes = _byteLength - _bytePosition;
        ReadOnlySpan<byte> raw = RawBytes;
        if (availableBytes < 2)
        {
            if (!_eof) return false;
            _decodingError = CaptureDecoderFailure(raw.Slice(_bytePosition, availableBytes), flush: true);
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        }
        if (buffer.Length - written == 1)
        {
            ReadOnlySpan<byte> src = raw.Slice(_bytePosition, availableBytes);
            char first = ReadUtf16Unit(src, bigEndian);
            if (!char.IsSurrogate(first))
            {
                _bytePosition += 2;
                _characters[0] = first;
                _characterPosition = 0;
                _characterLength = 1;
                return true;
            }
            if (char.IsHighSurrogate(first))
            {
                if (availableBytes < 4)
                {
                    if (!_eof) return false;
                    _decodingError = CaptureDecoderFailure(src, flush: true);
                    if (written > 0) return false;
                    _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
                }
                char second = ReadUtf16Unit(src[2..], bigEndian);
                if (char.IsLowSurrogate(second))
                {
                    _bytePosition += 4;
                    _characters[0] = first;
                    _characters[1] = second;
                    _characterPosition = 0;
                    _characterLength = 2;
                    return true;
                }
            }
            _decodingError = CaptureDecoderFailure(src[..2], flush: true);
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        }

        int unitsCount = Math.Min(availableBytes / 2, buffer.Length - written);
        ReadOnlySpan<byte> byteSlice = raw.Slice(_bytePosition, unitsCount * 2);
        Span<char> dest = buffer.Slice(written, unitsCount);
        CopyUtf16(byteSlice, dest, bigEndian);

        int firstSurrogate = dest.IndexOfAnyInRange('\uD800', '\uDFFF');
        if (firstSurrogate < 0)
        {
            _bytePosition += unitsCount * 2;
            written += unitsCount;
            return true;
        }
        _bytePosition += firstSurrogate * 2;
        written += firstSurrogate;
        while (_byteLength - _bytePosition >= 2 && buffer.Length - written >= 2)
        {
            ReadOnlySpan<byte> rem = raw[_bytePosition.._byteLength];
            char c = ReadUtf16Unit(rem, bigEndian);
            if (!char.IsSurrogate(c))
            {
                buffer[written++] = c;
                _bytePosition += 2;
                continue;
            }
            if (char.IsHighSurrogate(c))
            {
                if (rem.Length < 4)
                {
                    if (!_eof) return false;
                    _decodingError = CaptureDecoderFailure(rem, flush: true);
                    if (written > 0) return false;
                    _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
                }
                char low = ReadUtf16Unit(rem[2..], bigEndian);
                if (char.IsLowSurrogate(low))
                {
                    buffer[written++] = c;
                    buffer[written++] = low;
                    _bytePosition += 4;
                    continue;
                }
            }
            _decodingError = CaptureDecoderFailure(rem[..2], flush: true);
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        }
        return true;
    }

    private bool DecodeUtf32(Span<char> buffer, ref int written, bool bigEndian)
    {
        int availableBytes = _byteLength - _bytePosition;
        ReadOnlySpan<byte> raw = RawBytes;
        if (availableBytes < 4)
        {
            if (!_eof) return false;
            _decodingError = CaptureDecoderFailure(raw.Slice(_bytePosition, availableBytes), flush: true);
            if (written > 0) return false;
            _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
        }
        if (buffer.Length - written == 1)
        {
            ReadOnlySpan<byte> src = raw.Slice(_bytePosition, 4);
            uint cp = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(src) : BinaryPrimitives.ReadUInt32LittleEndian(src);
            if (!Rune.TryCreate(cp, out Rune rune))
            {
                _decodingError = CaptureDecoderFailure(src, flush: true);
                if (written > 0) return false;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
            }
            _bytePosition += 4;
            _characterPosition = 0;
            _characterLength = rune.EncodeToUtf16(_characters);
            return true;
        }
        while (_byteLength - _bytePosition >= 4 && buffer.Length - written >= 2)
        {
            ReadOnlySpan<byte> src = raw.Slice(_bytePosition, 4);
            uint cp = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(src) : BinaryPrimitives.ReadUInt32LittleEndian(src);
            if (!Rune.TryCreate(cp, out Rune rune))
            {
                _decodingError = CaptureDecoderFailure(src, flush: true);
                if (written > 0) return false;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
            }
            _bytePosition += 4;
            written += rune.EncodeToUtf16(buffer[written..]);
        }
        return true;
    }

    private static char ReadUtf16Unit(ReadOnlySpan<byte> bytes, bool bigEndian) =>
        (char)(bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes));

    private DecoderFallbackException CaptureDecoderFailure(ReadOnlySpan<byte> invalidTail, bool flush)
    {
        var decoder = _encoding!.GetDecoder();
        StackBuffer4<char> scratchStorage = default;
        Span<char> scratch = scratchStorage.AsSpan();
        try
        {
            decoder.Convert(invalidTail, scratch, flush, out _, out _, out _);
        }
        catch (DecoderFallbackException error)
        {
            return error;
        }
        return new DecoderFallbackException("Invalid or truncated XML byte sequence.");
    }

    internal void CompleteEncoding(string? name)
    {
        RejectPendingRead();
        if (_configured) return;
        // Classify names without selecting a decoder. A recognized physical conflict must
        // not be masked by the public profile's smaller declaration allowlist.
        bool allowAdditional = _allowAdditionalEncodings;
        bool unsupportedPublicDeclaration = _strictUtf8Utf16 && !allowAdditional && name is not null &&
            !name.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16be", StringComparison.OrdinalIgnoreCase) &&
            !(_allowLatin1AndWindows1252 && (name.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("latin1", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("windows-1252", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("cp1252", StringComparison.OrdinalIgnoreCase)));
        bool authoritativeSignature = _bom || _kind != Kind.Utf8;
        Kind requested = _kind;
        Encoding? customEncoding = null;
        // Historical direct-reader controls retain their original folding bound.
        // .NET v10.0.8 EncodingData.cs, lines 20–61 (pinned in PROVENANCE.md).
        // Longest private Core alias: x-unicode-1-1-utf-8 (19 ASCII characters).
        int maxEncodingNameLength = allowAdditional ? 64 : (_historicalExperimentalSemantics ? 15 : 19);
        // Bound normalization even when the declaration contains an untrusted long name.
        if (name is null)
        {
            if (_kind is Kind.Utf32Le or Kind.Utf32Be || _isEbcdicSignature || (!_bom && _kind != Kind.Utf8))
                Fail("This byte signature requires an explicit encoding declaration.");
            requested = _kind;
        }
        else
        {
            StackBuffer64<char> lowerStorage = default;
            Span<char> lowerBuf = lowerStorage.AsSpan();
            ReadOnlySpan<char> normalized = name.Length <= maxEncodingNameLength &&
                Ascii.ToLower(name, lowerBuf, out int written) == OperationStatus.Done
                ? lowerBuf[..written]
                : ReadOnlySpan<char>.Empty;

            switch (normalized)
            {
                case "utf-16":
                    if (!_bom || _kind is not (Kind.Utf16Le or Kind.Utf16Be))
                        Fail("Generic UTF-16 requires a matching byte-order mark.");
                    requested = _kind;
                    break;
                // Native CheckEncoding preserves detected UTF-16 order for UCS-2 names.
                // Unlike generic utf-16 above, these aliases also admit its no-BOM signature.
                case "ucs-2" when !_historicalExperimentalSemantics:
                case "iso-10646-ucs-2" when !_historicalExperimentalSemantics:
                    if (_kind is not (Kind.Utf16Le or Kind.Utf16Be) &&
                        (!unsupportedPublicDeclaration || authoritativeSignature))
                        Fail("UCS-2 declaration contradicts the byte signature.");
                    requested = _kind;
                    break;
                case "ucs-4" when !_historicalExperimentalSemantics:
                case "utf-32":
                case "iso-10646-ucs-4":
                    if (_kind is not (Kind.Utf32Le or Kind.Utf32Be) &&
                        (!unsupportedPublicDeclaration || authoritativeSignature))
                        Fail("UTF-32 declaration contradicts the byte signature.");
                    requested = _kind;
                    break;
                case "unicode-1-1-utf-8" when !_historicalExperimentalSemantics:
                case "unicode-2-0-utf-8" when !_historicalExperimentalSemantics:
                case "x-unicode-1-1-utf-8" when !_historicalExperimentalSemantics:
                case "x-unicode-2-0-utf-8" when !_historicalExperimentalSemantics:
                case "utf-8": requested = Kind.Utf8; break;
                case "unicode" when !_historicalExperimentalSemantics:
                case "utf-16le": requested = Kind.Utf16Le; break;
                case "unicodefffe" when !_historicalExperimentalSemantics:
                case "utf-16be": requested = Kind.Utf16Be; break;
                case "utf-32le": requested = Kind.Utf32Le; break;
                case "utf-32be": requested = Kind.Utf32Be; break;
                case "iso-ir-100" when !_historicalExperimentalSemantics:
                case "iso8859-1" when !_historicalExperimentalSemantics:
                case "iso-8859-1":
                case "iso_8859-1":
                case "latin1":
                case "l1":
                case "ibm819":
                case "cp819":
                case "csisolatin1": requested = Kind.Latin1; break;
                case "windows-1252":
                case "cp1252":
                    requested = Kind.Windows1252; break;
                case "ansi_x3.4-1968" when !_historicalExperimentalSemantics:
                case "ansi_x3.4-1986" when !_historicalExperimentalSemantics:
                case "cp367" when !_historicalExperimentalSemantics:
                case "csascii" when !_historicalExperimentalSemantics:
                case "ibm367" when !_historicalExperimentalSemantics:
                case "iso-ir-6" when !_historicalExperimentalSemantics:
                case "iso646-us" when !_historicalExperimentalSemantics:
                case "us" when !_historicalExperimentalSemantics:
                case "us-ascii":
                case "ascii": requested = Kind.Ascii; break;
                default:
                    if (allowAdditional)
                    {
                        Encoding? resolved = XmlEncoding.ResolveXmlEncoding(name, _encodingProvider);
                        if (resolved is not null)
                        {
                            if (_isEbcdicSignature)
                            {
                                if (!XmlEncoding.IsEbcdicCompatibleForXmlDecl(resolved))
                                    Fail("XML encoding declaration contradicts the byte-order mark or signature.");
                            }
                            else if (authoritativeSignature)
                            {
                                if (_encoding is null || resolved.CodePage != _encoding.CodePage)
                                    Fail("XML encoding declaration contradicts the byte-order mark or signature.");
                            }
                            else if (!XmlEncoding.IsAsciiCompatibleForXmlDecl(resolved))
                            {
                                Fail("XML encoding declaration contradicts the byte-order mark or signature.");
                            }
                            requested = Kind.Custom;
                            customEncoding = resolved;
                            break;
                        }
                    }
                    if (unsupportedPublicDeclaration) break;
                    _input!.Throw(ParserErrorCode.UnsupportedEncoding, "Unsupported XML encoding name: " +
                        (name.Length > 64 ? name[..64] + "..." : name));
                    return;
            }
        }
        if (customEncoding is not null)
        {
            if (_characterPosition != _characterLength) Fail("Encoding selection has pending decoded characters.");
            _kind = Kind.Custom;
            _encoding = customEncoding;
            _decoder = customEncoding.GetDecoder();
            _customDecoderFlushed = false;
            _utf8ScalarBoundary = false;
            _configured = true;
            return;
        }
        if (requested != _kind && authoritativeSignature)
            Fail("XML encoding declaration contradicts the byte-order mark or signature.");
        // Reject excluded declarations before decoder selection or any payload decoding.
        // Unknown names and names without an authoritative conflict keep this exact reason.
        if (unsupportedPublicDeclaration)
            _input!.Throw(ParserErrorCode.UnsupportedEncoding, Utf8XmlPrimitives.UnsupportedByteDeclaration(_allowLatin1AndWindows1252));
        if (requested == Kind.Windows1252 && !_allowLatin1AndWindows1252 && !allowAdditional)
            _input!.Throw(ParserErrorCode.UnsupportedEncoding, "Unsupported XML encoding name: " +
                (name is { Length: > 64 } ? name[..64] + "..." : name));
        if (requested != _kind)
        {
            if (requested is not (Kind.Latin1 or Kind.Ascii or Kind.Windows1252))
                Fail("XML encoding declaration contradicts the byte-order mark or signature.");
            // The declaration parser has consumed its final ASCII '>' before this hook.
            // No payload has been decoded, and published characters are never replayed.
            if (_characterPosition != _characterLength) Fail("Encoding selection has pending decoded characters.");
            SetEncoding(requested);
        }
        _configured = true;
    }

    private void SelectSignature()
    {
        var prefix = RawBytes[.._byteLength];
        int skip = 0;
        bool allowUtf32 = !_strictUtf8Utf16 || _allowAdditionalEncodings;
        if (allowUtf32 && prefix is [0, 0, 0xFE, 0xFF, ..]) { _kind = Kind.Utf32Be; skip = 4; }
        else if (allowUtf32 && prefix is [0xFF, 0xFE, 0, 0, ..]) { _kind = Kind.Utf32Le; skip = 4; }
        else if (allowUtf32 && prefix is [0, 0, 0, 0x3C, ..]) _kind = Kind.Utf32Be;
        else if (allowUtf32 && prefix is [0x3C, 0, 0, 0, ..]) _kind = Kind.Utf32Le;
        else if (_allowAdditionalEncodings && prefix is [0x4C, 0x6F, 0xA7, 0x94, ..])
        {
            Encoding? ebcdic = XmlEncoding.ResolveXmlEncoding("IBM037", _encodingProvider);
            if (ebcdic is null || !XmlEncoding.IsEbcdicCompatibleForXmlDecl(ebcdic))
                UnsupportedSignature();
            _kind = Kind.Custom;
            _encoding = ebcdic;
            _decoder = null;
            _isEbcdicSignature = true;
            _bom = false;
            _bytePosition = 0;
            _initialized = true;
            return;
        }
        else if (Utf8XmlPrimitives.UnsupportedByteSignature(prefix)) UnsupportedSignature();
        else if (prefix is [0xEF, 0xBB, 0xBF, ..]) { _kind = Kind.Utf8; skip = 3; }
        else if (prefix is [0xFE, 0xFF, ..]) { _kind = Kind.Utf16Be; skip = 2; }
        else if (prefix is [0xFF, 0xFE, ..]) { _kind = Kind.Utf16Le; skip = 2; }
        else if (prefix is [0, 0x3C, 0, 0x3F, ..]) _kind = Kind.Utf16Be;
        else if (prefix is [0x3C, 0, 0x3F, 0, ..]) _kind = Kind.Utf16Le;
        else _kind = Kind.Utf8;
        // Reject excluded signatures before creating a decoder or publishing any characters.
        if (_strictUtf8Utf16 && !_allowAdditionalEncodings && _kind is not (Kind.Utf8 or Kind.Utf16Le or Kind.Utf16Be))
            UnsupportedSignature();
        if (skip == 0 && _kind != Kind.Utf8 && _source is XmlUtf8TransportStream)
            Fail("UTF-16 without a BOM conflicts with the UTF-8 transport charset.");
        _bom = skip != 0;
        _bytePosition = skip;
        SetEncoding(_kind);
        _initialized = true;
    }

    private (int Offset, int Count) GetRawReadRequest()
    {
        CheckReadState();
        if (_bytes.Length == 0)
        {
            _bytes = ArrayPool<byte>.Shared.Rent(_byteBufferSize);
            CheckReadState();
        }
        if (!_initialized) return (_byteLength, 4 - _byteLength);
        if (!_configured) return (0, 1);
        int unread = _byteLength - _bytePosition;
        if (unread > 0 && _bytePosition > 0)
            _bytes.AsSpan(_bytePosition, unread).CopyTo(_bytes);
        _bytePosition = 0;
        _byteLength = unread;
        return (unread, _byteBufferSize - unread);
    }

    private void CommitRawRead(int offset, int count, int read)
    {
        CheckReadState();
        if (read < 0 || read > count) ThrowHelper.ThrowIOException("Stream returned an invalid byte count.");
        if (read == 0) _eof = true;
        if (!_initialized) _byteLength = offset + read;
        else if (!_configured) { _bytePosition = 0; _byteLength = read; }
        else { _bytePosition = 0; _byteLength = offset + read; }
    }

    private void BeginRead(bool needsOwner)
    {
        lock (_operationGate)
        {
            RejectPendingRead();
            ObjectDisposedException.ThrowIf(_closed, this);
            // A missing owner is an admission error, not a terminal transport fault.
            if (!_failed && needsOwner && _input is null)
                ThrowHelper.ThrowInvalidOperationException("Byte input needs a parser owner.");
            _reading = true;
        }
    }

    private void CheckReadState()
    {
        // Utf16ParserInput is inside its source callback; do not enter its reentrancy guard.
        if (_failed || _input!.State != ParserInputState.Active)
            _input!.Throw(ParserErrorCode.ReentrantOperation, "Stream callback changed parser input state.");
    }

    private void RejectPendingRead()
    {
        lock (_operationGate)
        {
            if (!_reading) return;
            Fault();
            if (_input is null) ThrowHelper.ThrowInvalidOperationException("A byte input read is already in progress.");
            _input.Throw(ParserErrorCode.ReentrantOperation, "A byte input read is already in progress.");
        }
    }

    private void EndRead()
    {
        lock (_operationGate)
        {
            if (_failed) ClearBuffers();
            _reading = false;
        }
    }

    private void SetEncoding(Kind kind)
    {
        _kind = kind;
        _encoding = kind switch
        {
            Kind.Utf8 => Utf8XmlPrimitives.StrictUtf8,
            Kind.Utf16Le => XmlTranscodingReadStream.Utf16Le,
            Kind.Utf16Be => XmlTranscodingReadStream.Utf16Be,
            Kind.Utf32Le => XmlEncoding.StrictUtf32LeNoBom,
            Kind.Utf32Be => XmlEncoding.StrictUtf32BeNoBom,
            Kind.Latin1 => Encoding.Latin1, // Every byte has a mapping.
            Kind.Ascii => XmlEncoding.StrictAscii,
            Kind.Windows1252 => XmlTranscodingReadStream.Windows1252,
            _ => throw new InvalidOperationException("Unknown XML encoding kind.")
        };
        // Decoder state belongs to this reader. The configured single-byte
        // paths never need a separate stateful decoder.
        _decoder = null;
        _utf8ScalarBoundary = kind == Kind.Utf8;
    }

    private void Fail(string message) => _input!.Throw(ParserErrorCode.InvalidEncoding, message);
    private void UnsupportedSignature() => _input!.Throw(ParserErrorCode.UnsupportedEncoding, "Unsupported XML byte signature/order.");
    internal void Fault()
    {
        lock (_operationGate)
        {
            _failed = true;
            // A pending transport still owns the byte memory until its await settles.
            if (!_reading) ClearBuffers();
        }
    }

    // Called under the operation gate or by its exclusive read owner at EOF.
    private void ReleaseBytes()
    {
        if (!_poolBytes || _bytes.Length == 0) return;
        byte[] bytes = _bytes;
        _bytes = [];
        _bytePosition = _byteLength = 0;
        ZeroingArrayPool.Return(bytes);
    }

    private void ClearBuffers()
    {
        _bytePosition = _byteLength = _characterPosition = _characterLength = 0;
        // Release caller-owned ReadOnlyMemory<byte> without mutating or zeroing it.
        _memory = default;
        if (_poolBytes) ReleaseBytes();
        else if (_bytes.Length > 0) CryptographicOperations.ZeroMemory(_bytes);
        _characters = default;
        _firstUtf16Byte = null;
        _decoder = null;
        _customDecoderFlushed = false;
        _utf8ScalarBoundary = false;
        _decodingError = null;
    }
    protected override void Dispose(bool disposing)
    {
        lock (_operationGate)
        {
            RejectPendingRead();
            Fault();
            _closed = true;
        }
        base.Dispose(disposing);
        // Own this wrapper only. Never dispose/close/seek the caller's stream.
    }
}
