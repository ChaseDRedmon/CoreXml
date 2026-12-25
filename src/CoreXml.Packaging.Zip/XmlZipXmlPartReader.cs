using System.Buffers;
using System.Globalization;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

/// <summary>
/// Streaming UTF-8 XML reader over a bounded ZIP entry stream backed by <see cref="Utf8XmlReader"/>
/// and a rented sliding buffer. Avoids buffering the entire decompressed XML part in memory.
/// </summary>
public sealed class XmlZipXmlPartReader : IDisposable
{
    private const int InitialBufferSize = 65536;

    private readonly Stream _stream;
    private readonly long _maxBufferBytes;
    private readonly Utf8XmlReaderOptions _options;
    private byte[] _buffer;
    private int _offset;
    private int _count;
    private bool _eof;
    private bool _disposed;
    private Utf8XmlReaderState _state;

    private XmlTokenType _tokenType;
    private int _nameStart;
    private int _nameLength;
    private int _localNameStart;
    private int _localNameLength;
    private int _prefixStart;
    private int _prefixLength;
    private int _valueStart;
    private int _valueLength;
    private bool _valueIsEscaped;
    private bool _isEmptyElement;
    private int _currentDepth;

    internal XmlZipXmlPartReader(Stream boundedEntryStream, Utf8XmlReaderOptions options, long maxEntryBytes)
    {
        _stream = boundedEntryStream;
        _options = options;
        _maxBufferBytes = Math.Max(InitialBufferSize, Math.Min(maxEntryBytes, 16L * 1024 * 1024));
        _buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        _state = new Utf8XmlReaderState(options);
    }

    /// <summary>Gets the token type of the current XML token.</summary>
    public XmlTokenType TokenType => _tokenType;

    /// <summary>Gets the current element nesting depth reported by <see cref="Utf8XmlReader"/>.</summary>
    public int CurrentDepth => _currentDepth;

    /// <summary>Gets a value indicating whether the current <see cref="XmlTokenType.StartElement"/> is self-closing.</summary>
    public bool IsEmptyElement => _isEmptyElement;

    /// <summary>Gets a value indicating whether the current value span contains XML escape sequences.</summary>
    public bool ValueIsEscaped => _valueIsEscaped;

    /// <summary>Gets the raw UTF-8 qualified name bytes for the current token (valid until the next read call).</summary>
    public ReadOnlySpan<byte> NameSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer.AsSpan(_nameStart, _nameLength);
        }
    }

    /// <summary>Gets the raw UTF-8 local name bytes for the current token (valid until the next read call).</summary>
    public ReadOnlySpan<byte> LocalNameSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer.AsSpan(_localNameStart, _localNameLength);
        }
    }

    /// <summary>Gets the raw UTF-8 prefix bytes for the current token (valid until the next read call).</summary>
    public ReadOnlySpan<byte> PrefixSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer.AsSpan(_prefixStart, _prefixLength);
        }
    }

    /// <summary>Gets the raw UTF-8 value bytes for the current token (valid until the next read call).</summary>
    public ReadOnlySpan<byte> ValueSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer.AsSpan(_valueStart, _valueLength);
        }
    }

    /// <summary>Gets the unescaped string value of the current token using <see cref="Utf8XmlReader"/> decoding rules.</summary>
    public string GetString()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_valueLength == 0)
            return string.Empty;

        ReadOnlySpan<byte> raw = ValueSpan;
        if (!_valueIsEscaped)
            return System.Text.Encoding.UTF8.GetString(raw);

        byte[]? rented = null;
        try
        {
            StackBuffer256<byte> destStorage = default;
            Span<byte> dest = raw.Length <= 256
                ? destStorage.AsSpan()
                : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));

            while (true)
            {
                int written;
                try
                {
                    if (Utf8XmlReader.TryUnescapeUtf8(raw, _tokenType, _options.Version, dest, out written))
                        return System.Text.Encoding.UTF8.GetString(dest[..written]);
                }
                catch (FormatException ex)
                {
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, innerException: ex);
                }

                int nextSize = checked(dest.Length * 2);
                byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                if (rented is not null)
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                rented = grown;
                dest = grown;
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Gets the qualified name of the current token as a string.</summary>
    public string GetName()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _nameLength == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(NameSpan);
    }

    /// <summary>Gets the local name of the current token as a string.</summary>
    public string GetLocalName()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _localNameLength == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(LocalNameSpan);
    }

    /// <summary>Gets the namespace prefix of the current token as a string.</summary>
    public string GetPrefix()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _prefixLength == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(PrefixSpan);
    }

    /// <summary>Checks whether the current token's UTF-8 local name matches <paramref name="utf8LocalName"/>.</summary>
    public bool LocalNameEquals(ReadOnlySpan<byte> utf8LocalName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return LocalNameSpan.SequenceEqual(utf8LocalName);
    }

    /// <summary>Checks whether the current token's UTF-8 qualified name matches <paramref name="utf8Name"/>.</summary>
    public bool NameEquals(ReadOnlySpan<byte> utf8Name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return NameSpan.SequenceEqual(utf8Name);
    }

    /// <summary>Advances to the next XML token in the stream, refilling the sliding buffer as needed.</summary>
    /// <returns><see langword="true"/> if a token was read; <see langword="false"/> at end of stream.</returns>
    public bool Read()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Advance past previous token only after caller finishes inspecting its spans.
        while (true)
        {
            if (_count == 0 && !_eof)
            {
                FillBuffer();
            }

            if (_count == 0 && _eof)
            {
                _tokenType = XmlTokenType.None;
                ClearTokenSlices();
                return false;
            }

            var reader = new Utf8XmlReader(_buffer.AsSpan(_offset, _count), _eof, _state);
            try
            {
                if (reader.Read())
                {
                    int tokenBase = _offset;
                    int consumed = (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    _tokenType = reader.TokenType;
                    _currentDepth = reader.CurrentDepth;
                    _isEmptyElement = reader.IsEmptyElement;
                    _valueIsEscaped = reader.ValueIsEscaped;

                    CaptureSlice(reader.NameSpan, tokenBase, out _nameStart, out _nameLength);
                    CaptureSlice(reader.LocalNameSpan, tokenBase, out _localNameStart, out _localNameLength);
                    CaptureSlice(reader.PrefixSpan, tokenBase, out _prefixStart, out _prefixLength);
                    CaptureSlice(reader.ValueSpan, tokenBase, out _valueStart, out _valueLength);

                    // Advance past consumed bytes; keep token bytes alive in _buffer until next Read().
                    _offset += consumed;
                    _count -= consumed;
                    return true;
                }
            }
            catch (XmlProcessingException ex)
            {
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, innerException: ex);
            }
            catch (FormatException ex)
            {
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, innerException: ex);
            }
            catch (NotSupportedException ex)
            {
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, innerException: ex);
            }

            if (_eof)
            {
                _tokenType = XmlTokenType.None;
                ClearTokenSlices();
                return false;
            }

            // Need more data for the next token.
            int prevCount = _count;
            FillBuffer(forceGrow: prevCount >= _buffer.Length);
            if (_count == prevCount && _eof)
            {
                // Retry once with _eof = true so Utf8XmlReader validates trailing content / truncation.
                continue;
            }
        }
    }

    /// <summary>
    /// Provides direct access to the currently buffered UTF-8 bytes so callers can run a tight
    /// stack-allocated <see cref="Utf8XmlReader"/> loop across each chunk with zero per-token wrapper overhead.
    /// Call <see cref="AdvanceAndRefill"/> after the inner loop stops.
    /// </summary>
    /// <param name="isFinalBlock">Receives <see langword="true"/> when EOF has been reached on the underlying stream.</param>
    /// <param name="state">Receives the current <see cref="Utf8XmlReaderState"/>.</param>
    /// <returns>The buffered unread UTF-8 span.</returns>
    public ReadOnlySpan<byte> GetBufferedChunk(out bool isFinalBlock, out Utf8XmlReaderState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_eof && _count < _buffer.Length / 2)
        {
            FillBuffer(forceGrow: _count == _buffer.Length);
        }

        isFinalBlock = _eof;
        state = _state;
        return _buffer.AsSpan(_offset, _count);
    }

    /// <summary>
    /// Refills the chunk buffer after <see cref="Utf8XmlReader.Read"/> returned <see langword="false"/>
    /// with <c>isFinalBlock == false</c>, committing <paramref name="bytesConsumed"/> and <paramref name="state"/>.
    /// </summary>
    /// <param name="bytesConsumed">Number of bytes consumed from the last chunk returned by <see cref="GetBufferedChunk"/>.</param>
    /// <param name="state">Updated <see cref="Utf8XmlReaderState"/> from the reader.</param>
    /// <returns><see langword="true"/> if more bytes are available to attempt reading (including final EOF validation pass); otherwise <see langword="false"/>.</returns>
    public bool AdvanceAndRefill(long bytesConsumed, Utf8XmlReaderState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (bytesConsumed < 0 || bytesConsumed > _count)
            throw new ArgumentOutOfRangeException(nameof(bytesConsumed));

        _offset += (int)bytesConsumed;
        _count -= (int)bytesConsumed;
        _state = state;

        if (_eof)
            return false;

        int before = _count;
        FillBuffer(forceGrow: before >= _buffer.Length);
        return _count > before || _eof;
    }

    /// <summary>Releases pooled buffers and disposes the underlying bounded entry stream.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _tokenType = XmlTokenType.None;
            _currentDepth = 0;
            ClearTokenSlices();
            byte[] buf = _buffer;
            _buffer = [];
            if (buf.Length > 0)
                ArrayPool<byte>.Shared.Return(buf, clearArray: true);
            _stream.Dispose();
        }
    }

    private void ClearTokenSlices()
    {
        _nameStart = _nameLength = 0;
        _localNameStart = _localNameLength = 0;
        _prefixStart = _prefixLength = 0;
        _valueStart = _valueLength = 0;
        _valueIsEscaped = false;
        _isEmptyElement = false;
    }

    private void CaptureSlice(ReadOnlySpan<byte> slice, int tokenBase, out int start, out int length)
    {
        if (slice.IsEmpty)
        {
            start = 0;
            length = 0;
            return;
        }

        ReadOnlySpan<byte> baseSpan = _buffer.AsSpan(tokenBase, _count);
        if (baseSpan.Overlaps(slice, out int offsetFromBase))
        {
            start = tokenBase + offsetFromBase;
            length = slice.Length;
            return;
        }

        start = 0;
        length = 0;
    }

    private void FillBuffer(bool forceGrow = false)
    {
        if (forceGrow && _count == _buffer.Length)
        {
            long nextSize = Math.Min(_maxBufferBytes, (long)_buffer.Length * 2);
            if (nextSize <= _buffer.Length)
            {
                throw new XmlZipPackageException(
                    XmlZipPackageFailureKind.InvalidXml,
                    string.Create(CultureInfo.InvariantCulture, $"A single XML token exceeded the streaming buffer limit ({_maxBufferBytes} bytes)."));
            }

            byte[] grown = ArrayPool<byte>.Shared.Rent((int)nextSize);
            _buffer.AsSpan(_offset, _count).CopyTo(grown);
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
            _buffer = grown;
            _offset = 0;
        }
        else if (_offset > 0)
        {
            if (_count > 0)
            {
                _buffer.AsSpan(_offset, _count).CopyTo(_buffer);
            }
            _offset = 0;
        }

        while (_count < _buffer.Length)
        {
            int read = _stream.Read(_buffer.AsSpan(_count, _buffer.Length - _count));
            if (read == 0)
            {
                _eof = true;
                break;
            }
            _count += read;
            // Once we have a decent chunk, let the caller parse immediately instead of looping unnecessarily.
            if (_count >= 32768)
                break;
        }
    }
}
