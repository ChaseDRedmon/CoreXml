using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Geospatial.Gml;

/// <summary>Bounded streaming options for <see cref="GmlCoordinateStreamReader"/> and <see cref="GmlPosListChunkDecoder"/>.</summary>
public sealed class GmlCoordinateOptions
{
    /// <summary>Gets the default options (50M max doubles, finite-only, default dimension 2).</summary>
    public static GmlCoordinateOptions Default { get; } = new();

    /// <summary>Gets or sets the maximum number of numeric coordinate values (doubles) permitted per document. Defaults to 50,000,000.</summary>
    public long MaxCoordinateCount { get; set; } = 50_000_000;

    /// <summary>Gets or sets the default <c>srsDimension</c> when omitted on <c>&lt;gml:posList&gt;</c> and enclosing geometry elements. Defaults to 2.</summary>
    public int DefaultSrsDimension { get; set; } = 2;

    /// <summary>Gets or sets whether <c>NaN</c> and <c>Infinity</c> tokens are permitted. Defaults to <see langword="false"/>.</summary>
    public bool AllowNonFinite { get; set; }

    /// <summary>Gets or sets the maximum byte length of a single numeric coordinate token (carry-over DoS guard). Defaults to 128.</summary>
    public int MaxTokenBytes { get; set; } = 128;

    /// <summary>Gets or sets whether strict GML 3.1/3.2/3.3 namespace URI matching is required. Defaults to <see langword="true"/>.</summary>
    public bool RequireGmlNamespace { get; set; } = true;

    /// <summary>Gets or sets the maximum XML element nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum XML attributes per element. Defaults to 64.</summary>
    public int MaxAttributes { get; set; } = 64;

    internal void Validate()
    {
        if (MaxCoordinateCount < 1)
            throw new InvalidOperationException("MaxCoordinateCount must be positive.");
        if (DefaultSrsDimension < 1)
            throw new InvalidOperationException("DefaultSrsDimension must be positive.");
        if (MaxTokenBytes < 16)
            throw new InvalidOperationException("MaxTokenBytes must be at least 16.");
        if (MaxDepth < 1)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxAttributes < 1)
            throw new InvalidOperationException("MaxAttributes must be positive.");
    }
}

/// <summary>
/// Zero-string incremental UTF-8 <see langword="double"/> decoder for GML <c>&lt;gml:posList&gt;</c> text content.
/// Uses <see cref="Utf8Parser.TryParse(ReadOnlySpan{byte}, out double, out int, char)"/> with a fixed-size
/// carry-over buffer so tokens split across arbitrary chunk boundaries parse with O(1) heap scratch.
/// </summary>
public sealed class GmlPosListChunkDecoder
{
    private readonly byte[] _carry;
    private readonly bool _allowNonFinite;
    private readonly int _maxTokenBytes;
    private int _carryLength;

    /// <summary>Initializes a new <see cref="GmlPosListChunkDecoder"/>.</summary>
    public GmlPosListChunkDecoder(GmlCoordinateOptions? options = null)
    {
        GmlCoordinateOptions effective = options ?? GmlCoordinateOptions.Default;
        effective.Validate();
        _allowNonFinite = effective.AllowNonFinite;
        _maxTokenBytes = effective.MaxTokenBytes;
        _carry = new byte[_maxTokenBytes];
    }

    /// <summary>Gets the number of carried-over partial token bytes waiting for the next chunk.</summary>
    public int CarryLength => _carryLength;

    /// <summary>Gets the fixed byte size of the internal carry-over buffer.</summary>
    public int CarryBufferCapacity => _carry.Length;

    /// <summary>Resets any pending carried-over token bytes for a new coordinate list.</summary>
    public void Reset() => _carryLength = 0;

    /// <summary>
    /// Decodes UTF-8 numeric coordinate tokens from <paramref name="utf8Chunk"/> into <paramref name="destination"/>.
    /// When <paramref name="isFinalBlock"/> is <see langword="false"/>, trailing bytes not terminated by XML whitespace
    /// are retained in the fixed carry buffer until the next call.
    /// </summary>
    public void Decode(
        ReadOnlySpan<byte> utf8Chunk,
        bool isFinalBlock,
        Span<double> destination,
        out int bytesConsumed,
        out int doublesWritten)
    {
        int pos = 0;
        int written = 0;
        int chunkLen = utf8Chunk.Length;
        int destLen = destination.Length;

        if (_carryLength > 0)
        {
            if (destLen == 0)
            {
                bytesConsumed = 0;
                doublesWritten = 0;
                return;
            }

            while (pos < chunkLen && !IsXmlWhitespace(utf8Chunk[pos]))
            {
                if (_carryLength >= _maxTokenBytes)
                    throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Coordinate token exceeded MaxTokenBytes ({_maxTokenBytes})."));
                _carry[_carryLength++] = utf8Chunk[pos++];
            }

            if (pos < chunkLen || isFinalBlock)
            {
                double value = ParseExactToken(_carry.AsSpan(0, _carryLength), _allowNonFinite);
                _carryLength = 0;
                destination[written++] = value;
                if (pos < chunkLen)
                    pos++; // consume terminating whitespace
            }
            else
            {
                bytesConsumed = pos;
                doublesWritten = 0;
                return;
            }
        }

        while (written < destLen)
        {
            while (pos < chunkLen && IsXmlWhitespace(utf8Chunk[pos]))
                pos++;

            if (pos >= chunkLen)
                break;

            ReadOnlySpan<byte> remaining = utf8Chunk[pos..];
            if (!isFinalBlock)
            {
                // Find terminating XML whitespace before parsing so split tokens (e.g. "12." | "34" or "1e" | "-5")
                // are ALWAYS carried over cleanly without mis-parsing a prefix.
                int scanLimit = Math.Min(remaining.Length, _maxTokenBytes + 1);
                int wsIdx = IndexOfXmlWhitespace(remaining[..scanLimit]);
                if (wsIdx < 0)
                {
                    if (remaining.Length > _maxTokenBytes)
                        throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Coordinate token exceeded MaxTokenBytes ({_maxTokenBytes})."));
                    remaining.CopyTo(_carry);
                    _carryLength = remaining.Length;
                    pos = chunkLen;
                    break;
                }

                if (wsIdx > _maxTokenBytes)
                    throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Coordinate token exceeded MaxTokenBytes ({_maxTokenBytes})."));

                ReadOnlySpan<byte> token = remaining[..wsIdx];
                if (!Utf8Parser.TryParse(token, out double val, out int consumed) || consumed != wsIdx)
                    ThrowInvalidToken();
                if (!_allowNonFinite && !double.IsFinite(val))
                    ThrowNonFinite();

                destination[written++] = val;
                pos += wsIdx + 1;
            }
            else
            {
                int scanLimit = Math.Min(remaining.Length, _maxTokenBytes + 1);
                int wsIdx = IndexOfXmlWhitespace(remaining[..scanLimit]);
                int tokLen = wsIdx < 0 ? remaining.Length : wsIdx;
                if (tokLen > _maxTokenBytes)
                    throw new GmlException(GmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"Coordinate token exceeded MaxTokenBytes ({_maxTokenBytes})."));

                ReadOnlySpan<byte> token = remaining[..tokLen];
                if (!Utf8Parser.TryParse(token, out double val, out int consumed) || consumed != tokLen)
                    ThrowInvalidToken();

                if (!_allowNonFinite && !double.IsFinite(val))
                    ThrowNonFinite();

                destination[written++] = val;
                pos = wsIdx < 0 ? chunkLen : pos + wsIdx + 1;
            }
        }

        bytesConsumed = pos;
        doublesWritten = written;
    }

    /// <summary>Finalizes any trailing carried-over token at the end of a coordinate list.</summary>
    public bool TryFlushFinal(out double value)
    {
        if (_carryLength == 0)
        {
            value = 0;
            return false;
        }

        value = ParseExactToken(_carry.AsSpan(0, _carryLength), _allowNonFinite);
        _carryLength = 0;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsXmlWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOfXmlWhitespace(ReadOnlySpan<byte> span)
    {
        // Search for any ASCII byte <= ' ' (space=0x20, tab=0x09, lf=0x0A, cr=0x0D).
        // Valid XML numeric tokens only contain printable ASCII >= 0x2B ('+'), so any byte <= ' ' is whitespace or invalid.
        int i = 0;
        int len = span.Length;
        for (; i < len; i++)
        {
            if (span[i] <= (byte)' ')
            {
                if (IsXmlWhitespace(span[i]))
                    return i;
                ThrowInvalidToken();
            }
        }
        return -1;
    }

    private static double ParseExactToken(ReadOnlySpan<byte> token, bool allowNonFinite)
    {
        if (!Utf8Parser.TryParse(token, out double val, out int consumed) || consumed != token.Length)
            ThrowInvalidToken();
        if (!allowNonFinite && !double.IsFinite(val))
            ThrowNonFinite();
        return val;
    }

    private static void ThrowInvalidToken() =>
        throw new GmlException(GmlFailureKind.InvalidCoordinate, "Invalid GML coordinate token.");

    private static void ThrowNonFinite() =>
        throw new GmlException(GmlFailureKind.InvalidCoordinate, "Non-finite GML coordinate token is disallowed.");
}

/// <summary>
/// Zero-string streaming GML <c>&lt;gml:posList&gt;</c> coordinate reader backed by <see cref="Utf8XmlReader"/>,
/// a single fixed-size pooled byte buffer, and <see cref="GmlPosListChunkDecoder"/>.
/// Streams 10M+ coordinates with constant O(1) heap scratch and near-zero GC activity.
/// </summary>
public sealed class GmlCoordinateStreamReader : IDisposable
{
    private const int DefaultBufferSize = 65536;

    private readonly Utf8XmlStreamBuffer _streamBuffer;
    private readonly GmlCoordinateOptions _options;
    private readonly Utf8XmlReaderOptions _readerOptions;
    private readonly Utf8XmlNamespaceResolver _namespaces;
    private readonly GmlPosListChunkDecoder _decoder;
    private readonly Stack<GmlSrsMetadata> _srsStack = new(8);
    private readonly List<PendingAttr> _pendingAttrs = [with(8)];

    private Utf8XmlReaderState _state;

    private XmlTokenType _tokenType;
    private int _localStart;
    private int _localLength;
    private int _prefixStart;
    private int _prefixLength;
    private int _valueStart;
    private int _valueLength;
    private bool _valueIsEscaped;
    private int _currentDepth;

    private int _posListDepth = -1;
    private bool _inPosList;
    private int _activeTextStart;
    private int _activeTextEnd;
    private byte[]? _unescapedScratch;
    private bool _usingUnescapedScratch;
    private long _currentPosListDoubles;
    private long _totalDoublesRead;
    private int _peakRentedBytes;
    private bool _disposed;

    private readonly struct PendingAttr(string prefix, string localName, string value)
    {
        public readonly string Prefix = prefix;
        public readonly string LocalName = localName;
        public readonly string Value = value;
    }

    /// <summary>Initializes a streaming GML coordinate reader over a UTF-8 XML stream.</summary>
    public GmlCoordinateStreamReader(Stream utf8XmlStream, GmlCoordinateOptions? options = null, bool leaveOpen = false, int bufferSize = DefaultBufferSize)
    {
        ArgumentNullException.ThrowIfNull(utf8XmlStream);
        if (!utf8XmlStream.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(utf8XmlStream));
        if (bufferSize < 256)
            throw new ArgumentOutOfRangeException(nameof(bufferSize), "bufferSize must be at least 256 bytes.");

        _options = options ?? GmlCoordinateOptions.Default;
        _options.Validate();
        _readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = _options.MaxDepth,
            MaxAttributes = _options.MaxAttributes,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = false,
        };
        _state = new Utf8XmlReaderState(_readerOptions);
        _decoder = new GmlPosListChunkDecoder(_options);
        _namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        try
        {
            _streamBuffer = new Utf8XmlStreamBuffer(utf8XmlStream, bufferSize, maxBufferBytes: 16 * 1024 * 1024, leaveOpen);
        }
        catch
        {
            _namespaces.Dispose();
            throw;
        }
        _peakRentedBytes = _streamBuffer.BufferCapacity + _decoder.CarryBufferCapacity;
        _srsStack.Push(new GmlSrsMetadata(null, _options.DefaultSrsDimension, [], []));
    }

    /// <summary>Gets the SRS metadata (<c>srsName</c>, <c>srsDimension</c>, <c>axisLabels</c>, <c>uomLabels</c>, <c>count</c>) for the active <c>&lt;gml:posList&gt;</c>.</summary>
    public GmlSrsMetadata CurrentSrs { get; private set; } = GmlSrsMetadata.Default2D;

    /// <summary>Gets the total number of numeric coordinate values (doubles) yielded across the entire stream.</summary>
    public long TotalDoublesRead => _totalDoublesRead;

    /// <summary>Gets the number of numeric coordinate values (doubles) yielded for the active <c>&lt;gml:posList&gt;</c>.</summary>
    public long CurrentPosListDoubles => _currentPosListDoubles;

    /// <summary>Gets the peak pooled/carry scratch capacity allocated by this reader in bytes (O(1) for streaming unescaped posLists).</summary>
    public int PeakRentedBytes => _peakRentedBytes;

    /// <summary>Advances to the next <c>&lt;gml:posList&gt;</c> element in the stream.</summary>
    /// <returns><see langword="true"/> when positioned on a <c>&lt;gml:posList&gt;</c>; <see langword="false"/> at EOF.</returns>
    public bool MoveNextPosList()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Drain any remaining content of the previous posList and validate its divisibility/count.
        if (_inPosList)
            DrainCurrentPosList();

        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> localSpan = _streamBuffer.GetRetainedSlice(_localStart, _localLength);
                ReadOnlySpan<byte> prefixSpan = _streamBuffer.GetRetainedSlice(_prefixStart, _prefixLength);
                bool isPosListName = localSpan.SequenceEqual("posList"u8);

                string? prefixCopy = prefixSpan.IsEmpty ? null : Encoding.UTF8.GetString(prefixSpan);
                ReadAttributesAndPushScope();
                string ns;
                try
                {
                    ns = prefixCopy is null
                        ? _namespaces.LookupNamespace(ReadOnlySpan<char>.Empty)
                        : _namespaces.LookupNamespace(prefixCopy.AsSpan());
                }
                catch (Exception ex) when (ex is XmlProcessingException or InvalidOperationException or FormatException)
                {
                    throw new GmlException(GmlFailureKind.InvalidXml, "Invalid or undeclared XML namespace in GML document.");
                }

                GmlSrsMetadata parentSrs = _srsStack.Peek();
                GmlSrsMetadata current = ExtractSrsFromPendingAttrs(parentSrs);
                _srsStack.Push(current);

                if (isPosListName && (!_options.RequireGmlNamespace || GmlConstants.IsGmlNamespace(ns)))
                {
                    CurrentSrs = current;
                    _posListDepth = _currentDepth - 1;
                    _inPosList = true;
                    _activeTextStart = 0;
                    _activeTextEnd = 0;
                    _usingUnescapedScratch = false;
                    _currentPosListDoubles = 0;
                    _decoder.Reset();
                    return true;
                }
            }
            else if (_tokenType == XmlTokenType.EndElement)
            {
                _namespaces.PopScope();
                if (_srsStack.Count > 1)
                    _srsStack.Pop();
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DrainCurrentPosList()
    {
        StackBuffer256<double> discardStorage = default;
        Span<double> discard = discardStorage.AsSpan();
        while (ReadDoubles(discard) > 0)
        {
        }
    }

    /// <summary>
    /// Reads zero-allocation coordinate doubles from the active <c>&lt;gml:posList&gt;</c> into <paramref name="destination"/>.
    /// Returns <c>0</c> when the current <c>&lt;gml:posList&gt;</c> ends (after validating <c>srsDimension</c> divisibility and optional <c>count</c>).
    /// </summary>
    public int ReadDoubles(Span<double> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_inPosList || destination.IsEmpty)
            return 0;

        int writtenTotal = 0;

        while (writtenTotal < destination.Length)
        {
            if (_activeTextStart < _activeTextEnd)
            {
                ReadOnlySpan<byte> chunk = _usingUnescapedScratch
                    ? _unescapedScratch.AsSpan(_activeTextStart, _activeTextEnd - _activeTextStart)
                    : _streamBuffer.GetRetainedSlice(_activeTextStart, _activeTextEnd - _activeTextStart);

                _decoder.Decode(chunk, isFinalBlock: false, destination[writtenTotal..], out int consumed, out int wrote);
                _activeTextStart += consumed;
                if (wrote > 0)
                {
                    AccountDoubles(wrote);
                    writtenTotal += wrote;
                }

                if (writtenTotal == destination.Length)
                    return writtenTotal;
                continue;
            }

            // Need next XML token inside <gml:posList>.
            if (!ReadToken())
                throw new GmlException(GmlFailureKind.InvalidXml, "Unexpected end of GML stream inside <posList>.");

            if (_tokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
            {
                if (_valueLength == 0)
                    continue;

                if (!_valueIsEscaped)
                {
                    _usingUnescapedScratch = false;
                    _activeTextStart = _valueStart;
                    _activeTextEnd = _valueStart + _valueLength;
                }
                else
                {
                    int decodedLen = UnescapeToScratch(_streamBuffer.GetRetainedSlice(_valueStart, _valueLength), _tokenType);
                    _usingUnescapedScratch = true;
                    _activeTextStart = 0;
                    _activeTextEnd = decodedLen;
                }
                continue;
            }

            if (_tokenType == XmlTokenType.EndElement && _currentDepth == _posListDepth)
            {
                _namespaces.PopScope();
                if (_srsStack.Count > 1)
                    _srsStack.Pop();

                if (_decoder.TryFlushFinal(out double lastVal))
                {
                    destination[writtenTotal++] = lastVal;
                    AccountDoubles(1);
                }

                _inPosList = false;
                ValidateCompletedPosList();
                return writtenTotal;
            }

            if (_tokenType == XmlTokenType.StartElement)
                throw new GmlException(GmlFailureKind.InvalidStructure, "Unexpected child element inside <gml:posList>.");
        }

        return writtenTotal;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _namespaces.Dispose();
        }
        finally
        {
            try
            {
                _streamBuffer.Dispose();
            }
            finally
            {
                byte[]? scratch = _unescapedScratch;
                _unescapedScratch = null;
                if (scratch is not null)
                    ZeroingArrayPool.Return(scratch);
            }
        }
    }

    private void AccountDoubles(int count)
    {
        _currentPosListDoubles += count;
        _totalDoublesRead += count;
        if (_totalDoublesRead > _options.MaxCoordinateCount)
        {
            throw new GmlException(
                GmlFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Coordinate count exceeded MaxCoordinateCount ({_options.MaxCoordinateCount})."));
        }
    }

    private void ValidateCompletedPosList()
    {
        int dim = CurrentSrs.SrsDimension;
        if (_currentPosListDoubles % dim != 0)
        {
            throw new GmlException(
                GmlFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"posList double count ({_currentPosListDoubles}) is not divisible by srsDimension ({dim})."),
                "posList");
        }

        if (CurrentSrs.Count is long declaredCount)
        {
            if (declaredCount > long.MaxValue / dim)
            {
                throw new GmlException(
                    GmlFailureKind.InvalidCoordinate,
                    string.Create(CultureInfo.InvariantCulture, $"posList count ({declaredCount}) * srsDimension ({dim}) overflows Int64."),
                    "posList");
            }
            long expectedDoubles = declaredCount * dim;
            if (_currentPosListDoubles != expectedDoubles)
            {
                throw new GmlException(
                    GmlFailureKind.InvalidCoordinate,
                    string.Create(CultureInfo.InvariantCulture, $"posList double count ({_currentPosListDoubles}) does not match count ({declaredCount}) * srsDimension ({dim}) = {expectedDoubles}."),
                    "posList");
            }
        }
    }

    private GmlSrsMetadata ExtractSrsFromPendingAttrs(GmlSrsMetadata parent)
    {
        string? srsName = parent.SrsName;
        int dim = parent.SrsDimension;
        string[] axisLabels = [];
        string[] uomLabels = [];
        long? count = null;
        bool hasAny = false;

        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            PendingAttr a = _pendingAttrs[i];
            if (!string.IsNullOrEmpty(a.Prefix))
                continue;

            switch (a.LocalName)
            {
                case "srsName":
                    srsName = a.Value;
                    hasAny = true;
                    break;
                case "srsDimension":
                    if (!int.TryParse(a.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out dim) || dim < 1)
                        throw new GmlException(GmlFailureKind.InvalidCoordinate, "Invalid GML srsDimension attribute.", "srsDimension");
                    hasAny = true;
                    break;
                case "count":
                    if (!long.TryParse(a.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long c) || c < 0)
                        throw new GmlException(GmlFailureKind.InvalidCoordinate, "Invalid GML count attribute.", "count");
                    count = c;
                    hasAny = true;
                    break;
                case "axisLabels":
                    axisLabels = a.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    hasAny = true;
                    break;
                case "uomLabels":
                    uomLabels = a.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    hasAny = true;
                    break;
            }
        }

        if (!hasAny)
            return parent;

        if (axisLabels.Length > 0 && axisLabels.Length != dim)
            throw new GmlException(GmlFailureKind.InvalidCoordinate, string.Create(CultureInfo.InvariantCulture, $"axisLabels count ({axisLabels.Length}) does not match srsDimension ({dim})."), "axisLabels");
        if (uomLabels.Length > 0 && uomLabels.Length != dim)
            throw new GmlException(GmlFailureKind.InvalidCoordinate, string.Create(CultureInfo.InvariantCulture, $"uomLabels count ({uomLabels.Length}) does not match srsDimension ({dim})."), "uomLabels");

        IReadOnlyList<string> effectiveAxisLabels = axisLabels.Length > 0
            ? axisLabels
            : dim == parent.SrsDimension ? parent.AxisLabels : [];
        IReadOnlyList<string> effectiveUomLabels = uomLabels.Length > 0
            ? uomLabels
            : dim == parent.SrsDimension ? parent.UomLabels : [];

        return new GmlSrsMetadata(
            srsName,
            dim,
            effectiveAxisLabels,
            effectiveUomLabels,
            count);
    }

    private void ReadAttributesAndPushScope()
    {
        _pendingAttrs.Clear();
        _namespaces.PushScope();
        while (PeekIsAttribute())
        {
            _ = ReadToken();
            string prefix = _prefixLength == 0 ? string.Empty : Encoding.UTF8.GetString(_streamBuffer.GetRetainedSlice(_prefixStart, _prefixLength));
            string local = Encoding.UTF8.GetString(_streamBuffer.GetRetainedSlice(_localStart, _localLength));
            string value = GetTokenString();
            if ((string.IsNullOrEmpty(prefix) && string.Equals(local, "xmlns", StringComparison.Ordinal))
                || string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            {
                string declaredPrefix = string.IsNullOrEmpty(prefix) ? string.Empty : local;
                try
                {
                    _namespaces.Declare(declaredPrefix.AsSpan(), value.AsSpan());
                }
                catch (Exception ex) when (ex is XmlProcessingException or InvalidOperationException or FormatException or ArgumentException)
                {
                    throw new GmlException(GmlFailureKind.InvalidXml, "Invalid XML namespace declaration in GML document.");
                }
            }
            _pendingAttrs.Add(new PendingAttr(prefix, local, value));
        }
    }

    private bool PeekIsAttribute()
    {
        while (true)
        {
            if (_streamBuffer.Buffer.IsEmpty && !_streamBuffer.IsEndOfStream)
                FillBuffer();
            if (_streamBuffer.Buffer.IsEmpty && _streamBuffer.IsEndOfStream)
                return false;

            var peek = new Utf8XmlReader(_streamBuffer.Buffer, _streamBuffer.IsEndOfStream, _state);
            try
            {
                if (peek.Read())
                    return peek.TokenType == XmlTokenType.Attribute;
            }
            catch (XmlProcessingException)
            {
                throw new GmlException(GmlFailureKind.InvalidXml, "Malformed GML XML stream.");
            }
            catch (FormatException)
            {
                throw new GmlException(GmlFailureKind.InvalidXml, "Malformed GML XML stream.");
            }

            if (_streamBuffer.IsEndOfStream)
                return false;
            int prev = _streamBuffer.Buffer.Length;
            FillBuffer();
            if (_streamBuffer.Buffer.Length == prev && _streamBuffer.IsEndOfStream)
                continue;
        }
    }

    private bool ReadToken()
    {
        while (true)
        {
            if (_streamBuffer.Buffer.IsEmpty && !_streamBuffer.IsEndOfStream)
                FillBuffer();
            if (_streamBuffer.Buffer.IsEmpty && _streamBuffer.IsEndOfStream)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            var reader = new Utf8XmlReader(_streamBuffer.Buffer, _streamBuffer.IsEndOfStream, _state);
            try
            {
                if (reader.Read())
                {
                    int tokenBase = _streamBuffer.BufferOffset;
                    int consumed = (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    _tokenType = reader.TokenType;
                    _currentDepth = reader.CurrentDepth;
                    _valueIsEscaped = reader.ValueIsEscaped;
                    _localStart = reader.TryGetLocalNameRange(out int localRel, out _localLength) && _localLength > 0 ? tokenBase + localRel : 0;
                    _prefixStart = reader.TryGetPrefixRange(out int prefixRel, out _prefixLength) && _prefixLength > 0 ? tokenBase + prefixRel : 0;
                    _valueStart = reader.TryGetValueRange(out int valueRel, out _valueLength) && _valueLength > 0 ? tokenBase + valueRel : 0;
                    _streamBuffer.Advance(consumed);
                    return true;
                }

                int partialConsumed = (int)reader.BytesConsumed;
                if (partialConsumed > 0)
                {
                    _state = reader.CurrentState;
                    _streamBuffer.Advance(partialConsumed);
                }
            }
            catch (XmlProcessingException)
            {
                throw new GmlException(GmlFailureKind.InvalidXml, "Malformed GML XML stream.");
            }
            catch (FormatException)
            {
                throw new GmlException(GmlFailureKind.InvalidXml, "Malformed GML XML stream.");
            }

            if (_streamBuffer.IsEndOfStream)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            int prev = _streamBuffer.Buffer.Length;
            FillBuffer();
            if (_streamBuffer.Buffer.Length == prev && _streamBuffer.IsEndOfStream)
                continue;
        }
    }

    private void FillBuffer()
    {
        if (!_streamBuffer.TryFill(int.MaxValue) && _streamBuffer.IsBufferLimitReached)
            throw new GmlException(GmlFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");
        UpdatePeakRented();
    }

    private void UpdatePeakRented()
    {
        int current = _streamBuffer.BufferCapacity + _decoder.CarryBufferCapacity + (_unescapedScratch?.Length ?? 0);
        if (current > _peakRentedBytes)
            _peakRentedBytes = current;
    }

    private int UnescapeToScratch(ReadOnlySpan<byte> raw, XmlTokenType tokenType)
    {
        int size = Math.Max(256, raw.Length);
        if (_unescapedScratch is null || _unescapedScratch.Length < size)
        {
            byte[]? old = _unescapedScratch;
            _unescapedScratch = null;
            if (old is not null)
                ZeroingArrayPool.Return(old);
            _unescapedScratch = ArrayPool<byte>.Shared.Rent(size);
            UpdatePeakRented();
        }

        while (true)
        {
            try
            {
                if (Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, _readerOptions.Version, _unescapedScratch, out int written))
                    return written;
            }
            catch (FormatException)
            {
                throw new GmlException(GmlFailureKind.InvalidXml, "Malformed GML XML entity or text token.");
            }

            byte[] grown = ArrayPool<byte>.Shared.Rent(checked(_unescapedScratch.Length * 2));
            byte[] oldScratch = _unescapedScratch;
            _unescapedScratch = grown;
            ZeroingArrayPool.Return(oldScratch);
            UpdatePeakRented();
        }
    }

    private string GetTokenString()
    {
        if (_valueLength == 0)
            return string.Empty;
        ReadOnlySpan<byte> raw = _streamBuffer.GetRetainedSlice(_valueStart, _valueLength);
        if (!_valueIsEscaped)
            return Encoding.UTF8.GetString(raw);
        int written = UnescapeToScratch(raw, _tokenType);
        return Encoding.UTF8.GetString(_unescapedScratch.AsSpan(0, written));
    }
}
