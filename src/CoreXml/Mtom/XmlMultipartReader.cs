using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Mtom;

/// <summary>Resource and security limits enforced by <see cref="XmlMultipartReader"/>.</summary>
public sealed class XmlMultipartReaderOptions
{
    private int _maxParts = 256;
    private int _maxHeaderBytes = 16 * 1024;
    private int _maxHeadersPerPart = 64;
    private long _maxPartBodyBytes = 256L * 1024 * 1024;
    private int _maxPreambleBytes = 64 * 1024;

    /// <summary>Gets or sets the maximum number of MIME parts permitted. Defaults to 256.</summary>
    public int MaxParts
    {
        get => _maxParts;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxParts = value;
        }
    }

    /// <summary>Gets or sets the maximum raw header block size in bytes per MIME part. Defaults to 16 KiB.</summary>
    public int MaxHeaderBytes
    {
        get => _maxHeaderBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxHeaderBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum number of distinct MIME headers permitted on a single part. Defaults to 64.</summary>
    public int MaxHeadersPerPart
    {
        get => _maxHeadersPerPart;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxHeadersPerPart = value;
        }
    }

    /// <summary>Gets or sets the maximum raw (wire-encoded) body size in bytes per MIME part. Defaults to 256 MiB.</summary>
    public long MaxPartBodyBytes
    {
        get => _maxPartBodyBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxPartBodyBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum number of preamble bytes skipped before the first MIME boundary. Defaults to 64 KiB.</summary>
    public int MaxPreambleBytes
    {
        get => _maxPreambleBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxPreambleBytes = value;
        }
    }

    /// <summary>Gets or sets whether duplicate MIME header names (case-insensitive) within a single part are rejected. Defaults to <see langword="true"/>.</summary>
    public bool RejectDuplicateHeaders { get; set; } = true;

    /// <summary>Gets or sets whether pooled scan and header scratch buffers are zeroed on disposal. Defaults to <see langword="true"/>.</summary>
    public bool ZeroBuffersOnDispose { get; set; } = true;

    /// <summary>Creates a shallow copy of these options.</summary>
    public XmlMultipartReaderOptions Clone() => new()
    {
        MaxParts = _maxParts,
        MaxHeaderBytes = _maxHeaderBytes,
        MaxHeadersPerPart = _maxHeadersPerPart,
        MaxPartBodyBytes = _maxPartBodyBytes,
        MaxPreambleBytes = _maxPreambleBytes,
        RejectDuplicateHeaders = RejectDuplicateHeaders,
        ZeroBuffersOnDispose = ZeroBuffersOnDispose,
    };
}

/// <summary>Represents a single MIME multipart section yielded by <see cref="XmlMultipartReader"/>.</summary>
public sealed class XmlMultipartSection
{
    internal XmlMultipartSection(IReadOnlyDictionary<string, string> headers, Stream body)
    {
        Headers = headers;
        Body = body;
    }

    /// <summary>Gets the RFC 2822 unfolded MIME headers for this part (case-insensitive keys).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Gets the bounded streaming body for this MIME part.</summary>
    public Stream Body { get; }

    /// <summary>Gets the raw <c>Content-ID</c> header value if present.</summary>
    public string? ContentId => Headers.TryGetValue("Content-ID", out string? v) ? v : null;

    /// <summary>Gets the raw <c>Content-Type</c> header value if present.</summary>
    public string? ContentType => Headers.TryGetValue("Content-Type", out string? v) ? v : null;

    /// <summary>Gets the raw <c>Content-Transfer-Encoding</c> header value if present.</summary>
    public string? ContentTransferEncoding => Headers.TryGetValue("Content-Transfer-Encoding", out string? v) ? v : null;

    /// <summary>
    /// Returns a readable <see cref="Stream"/> over the decoded body of this MIME section according to its
    /// <c>Content-Transfer-Encoding</c> header, optionally enforcing a maximum decoded byte limit.
    /// </summary>
    /// <param name="maxDecodedBytes">
    /// Optional hard limit on decoded bytes emitted from the returned stream. Throws
    /// <see cref="XmlProcessingException"/> with <see cref="XmlProcessingFailureKind.MaxSizeExceeded"/>
    /// before emitting bytes beyond this limit.
    /// </param>
    /// <returns>
    /// For absent, empty, <c>binary</c>, <c>8bit</c>, or <c>7bit</c> transfer encodings, returns <see cref="Body"/>
    /// (or a bounded wrapper when <paramref name="maxDecodedBytes"/> is specified). For <c>base64</c>, returns
    /// a strict streaming RFC 2045 Base64 decoding stream.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDecodedBytes"/> is negative.</exception>
    /// <exception cref="XmlProcessingException">
    /// The <c>Content-Transfer-Encoding</c> header specifies an unsupported transfer encoding.
    /// </exception>
    public Stream GetDecodedBodyStream(long? maxDecodedBytes = null)
    {
        if (maxDecodedBytes is long limit)
            ArgumentOutOfRangeException.ThrowIfNegative(limit, nameof(maxDecodedBytes));

        string? cte = ContentTransferEncoding;
        if (string.IsNullOrWhiteSpace(cte) ||
            string.Equals(cte, "binary", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cte, "8bit", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cte, "7bit", StringComparison.OrdinalIgnoreCase))
        {
            return maxDecodedBytes is long maxBytes
                ? new BoundedReadStream(Body, maxBytes)
                : Body;
        }

        if (string.Equals(cte, "base64", StringComparison.OrdinalIgnoreCase))
            return new StreamingBase64DecodeStream(Body, maxDecodedBytes);

        throw new XmlProcessingException(
            $"Unsupported MIME Content-Transfer-Encoding '{cte}'.",
            XmlProcessingFailureKind.Unspecified);
    }
}

/// <summary>
/// Zero-dependency streaming MIME multipart reader with SIMD boundary scanning, RFC 2046 §5.1.1 boundary
/// framing validation, RFC 2822 header unfolding, typed <see cref="XmlProcessingException"/> quota enforcement,
/// and optional pooled-buffer zeroing on disposal.
/// </summary>
public sealed class XmlMultipartReader : IDisposable, IAsyncDisposable
{
    private const int ScanBufferSize = 64 * 1024;

    private enum BoundaryMatchResult
    {
        NotFound,
        NeedMoreData,
        Matched,
    }

    private readonly Stream? _input;
    private ReadOnlyMemory<byte> _memoryInput;
    private readonly ArrayPool<byte> _pool;
    private readonly byte[] _dashBoundary;
    private readonly XmlMultipartReaderOptions _options;
    private readonly bool _leaveOpen;
    private byte[]? _buffer;
    private int _pos;
    private int _filled;
    private bool _eof;
    private bool _foundFirstBoundary;
    private bool _reachedFinalBoundary;
    private int _partCount;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "SectionBodyStream is returned to callers and holds no unmanaged/pooled resources; generation increment invalidates it on Dispose.")]
    private SectionBodyStream? _activeBody;
    private int _sectionGeneration;
    private int _busy;
    private int _disposed;

    /// <summary>Initializes a new streaming <see cref="XmlMultipartReader"/> over <paramref name="input"/>.</summary>
    /// <param name="input">Readable stream containing the MIME multipart body.</param>
    /// <param name="boundary">MIME boundary token (without leading <c>--</c>).</param>
    /// <param name="options">Optional quota and security options.</param>
    /// <param name="leaveOpen">When <see langword="true"/> (default), disposing the reader leaves <paramref name="input"/> open.</param>
    public XmlMultipartReader(
        Stream input,
        string boundary,
        XmlMultipartReaderOptions? options = null,
        bool leaveOpen = true)
        : this(input, boundary, ArrayPool<byte>.Shared, options, leaveOpen)
    {
    }

    internal XmlMultipartReader(
        Stream input,
        string boundary,
        ArrayPool<byte> pool,
        XmlMultipartReaderOptions? options = null,
        bool leaveOpen = true)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(pool);
        if (!input.CanRead)
            throw new ArgumentException("Multipart input stream must be readable.", nameof(input));
        ArgumentException.ThrowIfNullOrEmpty(boundary);
        if (!IsValidBoundary(boundary))
            throw new ArgumentException("MIME multipart boundary is invalid or exceeds maximum permitted length (256).", nameof(boundary));

        _input = input;
        _pool = pool;
        _dashBoundary = Encoding.ASCII.GetBytes("--" + boundary);
        _options = options?.Clone() ?? new XmlMultipartReaderOptions();
        _leaveOpen = leaveOpen;
        _buffer = _pool.Rent(Math.Max(ScanBufferSize, (_dashBoundary.Length * 4) + 1024));
    }

    /// <summary>Initializes a new <see cref="XmlMultipartReader"/> over an in-memory <see cref="ReadOnlyMemory{T}"/> buffer.</summary>
    /// <param name="input">In-memory bytes containing the MIME multipart body. The reader never mutates or zeroes this buffer.</param>
    /// <param name="boundary">MIME boundary token (without leading <c>--</c>).</param>
    /// <param name="options">Optional quota and security options.</param>
    public XmlMultipartReader(
        ReadOnlyMemory<byte> input,
        string boundary,
        XmlMultipartReaderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(boundary);
        if (!IsValidBoundary(boundary))
            throw new ArgumentException("MIME multipart boundary is invalid or exceeds maximum permitted length (256).", nameof(boundary));

        _input = null;
        _memoryInput = input;
        _pool = ArrayPool<byte>.Shared;
        _dashBoundary = Encoding.ASCII.GetBytes("--" + boundary);
        _options = options?.Clone() ?? new XmlMultipartReaderOptions();
        _leaveOpen = true;
        _buffer = null;
        _pos = 0;
        _filled = input.Length;
        _eof = true;
    }

    internal static bool IsValidBoundary([NotNullWhen(true)] string? boundary) =>
        !string.IsNullOrEmpty(boundary) &&
        boundary.Length <= 256 &&
        !boundary.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E');

    internal bool IsMemoryBacked => _input is null;

    private int Available => _filled - _pos;

    private ReadOnlySpan<byte> AvailableSpan =>
        _input is null
            ? _memoryInput.Span[_pos.._filled]
            : _buffer.AsSpan(_pos, _filled - _pos);

    private int CurrentBufferCapacity => _buffer?.Length ?? _filled;

    /// <summary>Reads the next MIME section synchronously, or returns <see langword="null"/> at the closing boundary.</summary>
    public XmlMultipartSection? ReadNextSection()
    {
        EnterOperation();
        try
        {
            if (_activeBody is { } previous)
            {
                Interlocked.Increment(ref _sectionGeneration);
                previous.DrainSync();
                _activeBody = null;
            }

            if (_reachedFinalBoundary)
                return null;

            if (!_foundFirstBoundary)
                SkipPreambleSync();

            EnsureFilledSync(2);
            ReadOnlySpan<byte> closeProbe = AvailableSpan;
            if (closeProbe.Length >= 2 && closeProbe[0] == (byte)'-' && closeProbe[1] == (byte)'-')
            {
                Consume(2);
                _reachedFinalBoundary = true;
                return null;
            }

            ConsumeBoundaryLineBreakSync();

            _partCount++;
            if (_partCount > _options.MaxParts)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"MIME multipart stream exceeds MaxParts limit ({_options.MaxParts})."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }

            Dictionary<string, string> headers = ReadPartHeadersSync();
            int generation = Interlocked.Increment(ref _sectionGeneration);
            var body = new SectionBodyStream(this, generation, _options.MaxPartBodyBytes);
            _activeBody = body;
            return new XmlMultipartSection(headers, body);
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <summary>Reads the next MIME section asynchronously, or returns <see langword="null"/> at the closing boundary.</summary>
    public async ValueTask<XmlMultipartSection?> ReadNextSectionAsync(CancellationToken cancellationToken = default)
    {
        EnterOperation();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_activeBody is { } previous)
            {
                Interlocked.Increment(ref _sectionGeneration);
                await previous.DrainAsync(cancellationToken).ConfigureAwait(false);
                _activeBody = null;
            }

            if (_reachedFinalBoundary)
                return null;

            if (!_foundFirstBoundary)
                await SkipPreambleAsync(cancellationToken).ConfigureAwait(false);

            await EnsureFilledAsync(2, cancellationToken).ConfigureAwait(false);
            ReadOnlySpan<byte> closeProbe = AvailableSpan;
            if (closeProbe.Length >= 2 && closeProbe[0] == (byte)'-' && closeProbe[1] == (byte)'-')
            {
                Consume(2);
                _reachedFinalBoundary = true;
                return null;
            }

            await ConsumeBoundaryLineBreakAsync(cancellationToken).ConfigureAwait(false);

            _partCount++;
            if (_partCount > _options.MaxParts)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"MIME multipart stream exceeds MaxParts limit ({_options.MaxParts})."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }

            Dictionary<string, string> headers = await ReadPartHeadersAsync(cancellationToken).ConfigureAwait(false);
            int generation = Interlocked.Increment(ref _sectionGeneration);
            var body = new SectionBodyStream(this, generation, _options.MaxPartBodyBytes);
            _activeBody = body;
            return new XmlMultipartSection(headers, body);
        }
        finally
        {
            ExitOperation();
        }
    }

    internal bool TryReadMemorySectionBody(XmlMultipartSection section, out ReadOnlySpan<byte> bodySpan)
    {
        if (_input is not null)
        {
            bodySpan = default;
            return false;
        }

        EnterOperation();
        try
        {
            SectionBodyStream? active = _activeBody;
            if (active is null || !ReferenceEquals(section.Body, active))
                ThrowHelper.ThrowInvalidOperationException("This MIME section body stream is no longer active because the reader has advanced.");

            bodySpan = active.ReadAllMemoryBodySpan();
            return true;
        }
        finally
        {
            ExitOperation();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Interlocked.Increment(ref _sectionGeneration);
        TryReturnBuffer();
        if (!_leaveOpen && _input is not null)
            _input.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Interlocked.Increment(ref _sectionGeneration);
        TryReturnBuffer();
        if (!_leaveOpen && _input is not null)
            await _input.DisposeAsync().ConfigureAwait(false);
    }

    private void EnterOperation()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("Concurrent operations on XmlMultipartReader are not supported.");
        if (Volatile.Read(ref _disposed) != 0)
        {
            ExitOperation();
            throw new ObjectDisposedException(nameof(XmlMultipartReader));
        }
    }

    private void ExitOperation()
    {
        Interlocked.Exchange(ref _busy, 0);
        if (Volatile.Read(ref _disposed) != 0)
            TryReturnBuffer();
    }

    private void TryReturnBuffer()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return;
        try
        {
            byte[]? buf = Interlocked.Exchange(ref _buffer, null);
            if (buf is not null)
            {
                ZeroingArrayPool.Return(buf, _pool, zeroBuffersOnDispose: _options.ZeroBuffersOnDispose);
                _pos = 0;
                _filled = 0;
            }
            else if (_input is null)
            {
                // Release caller-owned ReadOnlyMemory<byte> without mutating or zeroing it.
                _memoryInput = default;
                _pos = 0;
                _filled = 0;
            }
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private void Consume(int count)
    {
        if (count <= 0)
            return;
        _pos += count;
        if (_input is not null && _pos == _filled)
        {
            _pos = 0;
            _filled = 0;
        }
    }

    private void CompactIfNeeded()
    {
        if (_pos == 0)
            return;
        int rem = _filled - _pos;
        if (rem > 0)
            _buffer.AsSpan(_pos, rem).CopyTo(_buffer);
        _pos = 0;
        _filled = rem;
    }

    private int EnsureFilledSync(int minBytes)
    {
        if (Available >= minBytes || _eof)
            return Available;

        CompactIfNeeded();
        byte[] buf = _buffer!;
        int target = Math.Min(minBytes, buf.Length);
        while (_filled < target && !_eof)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            int n = _input!.Read(buf, _filled, buf.Length - _filled);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (n == 0)
            {
                _eof = true;
            }
            else
            {
                _filled += n;
            }
        }
        return Available;
    }

    private async ValueTask<int> EnsureFilledAsync(int minBytes, CancellationToken cancellationToken)
    {
        if (Available >= minBytes || _eof)
            return Available;

        CompactIfNeeded();
        byte[] buf = _buffer!;
        int target = Math.Min(minBytes, buf.Length);
        while (_filled < target && !_eof)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            int n = await _input!.ReadAsync(buf.AsMemory(_filled, buf.Length - _filled), cancellationToken).ConfigureAwait(false);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (n == 0)
            {
                _eof = true;
            }
            else
            {
                _filled += n;
            }
        }
        return Available;
    }

    /// <summary>
    /// Scans <paramref name="avail"/> with SIMD <see cref="MemoryExtensions.IndexOf{T}(ReadOnlySpan{T}, ReadOnlySpan{T})"/>
    /// for a valid RFC 2046 §5.1.1 MIME boundary delimiter: must appear at start-of-line (offset 0 with
    /// <paramref name="atLineStart"/> or immediately after <c>'\n'</c>) and be followed by either closing <c>"--"</c>
    /// (followed by EOF, CR, LF, SP, or HTAB) or optional <c>(SP | HTAB)*</c> followed by CR or LF.
    /// </summary>
    private BoundaryMatchResult TryFindBoundary(
        ReadOnlySpan<byte> avail,
        bool atLineStart,
        out int matchIndex,
        out int safePrefixLength)
    {
        matchIndex = -1;
        int searchOffset = 0;

        while (searchOffset < avail.Length)
        {
            int rel = avail[searchOffset..].IndexOf(_dashBoundary);
            if (rel < 0)
                break;

            int idx = searchOffset + rel;
            bool isLineStart = (idx == 0 && atLineStart) || (idx > 0 && avail[idx - 1] == (byte)'\n');
            if (!isLineStart)
            {
                searchOffset = idx + 1;
                continue;
            }

            int after = idx + _dashBoundary.Length;
            if (after >= avail.Length)
            {
                if (_eof)
                {
                    // "--boundary" at exact EOF with no "--" or line break is not a valid delimiter.
                    searchOffset = idx + 1;
                    continue;
                }

                safePrefixLength = ComputeBodyEnd(avail, idx);
                return BoundaryMatchResult.NeedMoreData;
            }

            byte next = avail[after];
            if (next == (byte)'-')
            {
                if (after + 1 >= avail.Length)
                {
                    if (_eof)
                    {
                        searchOffset = idx + 1;
                        continue;
                    }

                    safePrefixLength = ComputeBodyEnd(avail, idx);
                    return BoundaryMatchResult.NeedMoreData;
                }

                if (avail[after + 1] != (byte)'-')
                {
                    // Prefix collision such as "--b-inner"
                    searchOffset = idx + 1;
                    continue;
                }

                // Closing "--boundary--": verify next byte is EOF, CR, LF, SP, or HTAB so "--b--inner" is rejected.
                if (after + 2 >= avail.Length)
                {
                    if (_eof)
                    {
                        matchIndex = idx;
                        safePrefixLength = ComputeBodyEnd(avail, idx);
                        return BoundaryMatchResult.Matched;
                    }

                    safePrefixLength = ComputeBodyEnd(avail, idx);
                    return BoundaryMatchResult.NeedMoreData;
                }

                byte afterClose = avail[after + 2];
                if (afterClose is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t')
                {
                    matchIndex = idx;
                    safePrefixLength = ComputeBodyEnd(avail, idx);
                    return BoundaryMatchResult.Matched;
                }

                searchOffset = idx + 1;
                continue;
            }

            int p = after;
            while (p < avail.Length && avail[p] is (byte)' ' or (byte)'\t')
                p++;

            if (p >= avail.Length)
            {
                if (_eof)
                {
                    searchOffset = idx + 1;
                    continue;
                }

                int safe = ComputeBodyEnd(avail, idx);
                if (safe > 0 || avail.Length < CurrentBufferCapacity)
                {
                    safePrefixLength = safe;
                    return BoundaryMatchResult.NeedMoreData;
                }

                // Entire scan buffer is filled with transport padding after "--boundary":
                // accept as match so ConsumeBoundaryLineBreak consumes remaining padding across refills
                // and enforces MaxHeaderBytes and trailing-character validation accurately.
                matchIndex = idx;
                safePrefixLength = safe;
                return BoundaryMatchResult.Matched;
            }

            if (avail[p] is (byte)'\r' or (byte)'\n')
            {
                matchIndex = idx;
                safePrefixLength = ComputeBodyEnd(avail, idx);
                return BoundaryMatchResult.Matched;
            }

            // Followed by non-delimiter byte (e.g., "--b2" or "--b_extra")
            searchOffset = idx + 1;
        }

        safePrefixLength = Math.Max(0, avail.Length - (_dashBoundary.Length + 2));
        return BoundaryMatchResult.NotFound;
    }

    private static int ComputeBodyEnd(ReadOnlySpan<byte> avail, int bIdx)
    {
        // Strip preceding CRLF or LF belonging to the boundary delimiter per RFC 2046 §5.1.1.
        if (bIdx >= 2 && avail[bIdx - 2] == (byte)'\r' && avail[bIdx - 1] == (byte)'\n')
            return bIdx - 2;
        if (bIdx >= 1 && avail[bIdx - 1] == (byte)'\n')
            return bIdx - 1;
        return bIdx;
    }

    private void SkipPreambleSync()
    {
        long preambleScanned = 0;
        bool atLineStart = true;

        while (true)
        {
            EnsureFilledSync(_dashBoundary.Length + 4);
            ReadOnlySpan<byte> avail = AvailableSpan;
            BoundaryMatchResult result = TryFindBoundary(avail, atLineStart, out int idx, out int safe);

            if (result == BoundaryMatchResult.Matched)
            {
                preambleScanned += idx;
                if (preambleScanned > _options.MaxPreambleBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME multipart preamble exceeds MaxPreambleBytes limit ({_options.MaxPreambleBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                Consume(idx + _dashBoundary.Length);
                _foundFirstBoundary = true;
                return;
            }

            if (_eof)
                throw new XmlProcessingException("MIME multipart stream does not contain the declared boundary.", XmlProcessingFailureKind.Unspecified);

            if (safe > 0)
            {
                preambleScanned += safe;
                if (preambleScanned > _options.MaxPreambleBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME multipart preamble exceeds MaxPreambleBytes limit ({_options.MaxPreambleBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                atLineStart = avail[safe - 1] == (byte)'\n';
                Consume(safe);
            }
            else if (result == BoundaryMatchResult.NeedMoreData)
            {
                EnsureFilledSync(Available + 1);
            }
        }
    }

    private async ValueTask SkipPreambleAsync(CancellationToken cancellationToken)
    {
        long preambleScanned = 0;
        bool atLineStart = true;

        while (true)
        {
            await EnsureFilledAsync(_dashBoundary.Length + 4, cancellationToken).ConfigureAwait(false);
            ReadOnlySpan<byte> avail = AvailableSpan;
            BoundaryMatchResult result = TryFindBoundary(avail, atLineStart, out int idx, out int safe);

            if (result == BoundaryMatchResult.Matched)
            {
                preambleScanned += idx;
                if (preambleScanned > _options.MaxPreambleBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME multipart preamble exceeds MaxPreambleBytes limit ({_options.MaxPreambleBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                Consume(idx + _dashBoundary.Length);
                _foundFirstBoundary = true;
                return;
            }

            if (_eof)
                throw new XmlProcessingException("MIME multipart stream does not contain the declared boundary.", XmlProcessingFailureKind.Unspecified);

            if (safe > 0)
            {
                preambleScanned += safe;
                if (preambleScanned > _options.MaxPreambleBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME multipart preamble exceeds MaxPreambleBytes limit ({_options.MaxPreambleBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                atLineStart = avail[safe - 1] == (byte)'\n';
                Consume(safe);
            }
            else if (result == BoundaryMatchResult.NeedMoreData)
            {
                await EnsureFilledAsync(Available + 1, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void ConsumeBoundaryLineBreakSync()
    {
        int paddingSkipped = 0;
        while (true)
        {
            if (Available == 0)
                EnsureFilledSync(2);
            if (Available == 0)
                throw new XmlProcessingException("Unexpected end of stream after MIME boundary.", XmlProcessingFailureKind.Unspecified);

            byte b = AvailableSpan[0];
            if (b is (byte)' ' or (byte)'\t')
            {
                paddingSkipped++;
                if (paddingSkipped > _options.MaxHeaderBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME boundary transport padding exceeds MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                Consume(1);
                continue;
            }
            if (b == (byte)'\r')
            {
                EnsureFilledSync(2);
                ReadOnlySpan<byte> afterCr = AvailableSpan;
                if (afterCr.Length >= 2 && afterCr[1] == (byte)'\n') Consume(2);
                else Consume(1);
                return;
            }
            if (b == (byte)'\n')
            {
                Consume(1);
                return;
            }
            throw new XmlProcessingException("Expected line break after MIME boundary.", XmlProcessingFailureKind.Unspecified);
        }
    }

    private async ValueTask ConsumeBoundaryLineBreakAsync(CancellationToken cancellationToken)
    {
        int paddingSkipped = 0;
        while (true)
        {
            if (Available == 0)
                await EnsureFilledAsync(2, cancellationToken).ConfigureAwait(false);
            if (Available == 0)
                throw new XmlProcessingException("Unexpected end of stream after MIME boundary.", XmlProcessingFailureKind.Unspecified);

            byte b = AvailableSpan[0];
            if (b is (byte)' ' or (byte)'\t')
            {
                paddingSkipped++;
                if (paddingSkipped > _options.MaxHeaderBytes)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME boundary transport padding exceeds MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                Consume(1);
                continue;
            }
            if (b == (byte)'\r')
            {
                await EnsureFilledAsync(2, cancellationToken).ConfigureAwait(false);
                ReadOnlySpan<byte> afterCr = AvailableSpan;
                if (afterCr.Length >= 2 && afterCr[1] == (byte)'\n') Consume(2);
                else Consume(1);
                return;
            }
            if (b == (byte)'\n')
            {
                Consume(1);
                return;
            }
            throw new XmlProcessingException("Expected line break after MIME boundary.", XmlProcessingFailureKind.Unspecified);
        }
    }

    private Dictionary<string, string> ReadPartHeadersSync()
    {
        using var headerBuf = new XmlPooledBufferWriter(_pool, 256, _options.ZeroBuffersOnDispose);
        while (true)
        {
            if (Available < 4)
                EnsureFilledSync(4);

            ReadOnlySpan<byte> avail = AvailableSpan;
            int endPos = FindHeaderTerminator(avail, allowEmptyHeader: headerBuf.WrittenCount == 0, out int termLen);
            if (endPos >= 0)
            {
                if (endPos > _options.MaxHeaderBytes - headerBuf.WrittenCount)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME part headers exceed MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                if (endPos > 0)
                    headerBuf.Write(avail[..endPos]);
                Consume(endPos + termLen);
                break;
            }

            if (_eof)
                throw new XmlProcessingException("Unexpected end of stream inside MIME part headers.", XmlProcessingFailureKind.Unspecified);

            int safe = Math.Max(0, Available - 3);
            if (safe > 0)
            {
                if (safe > _options.MaxHeaderBytes - headerBuf.WrittenCount)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME part headers exceed MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                headerBuf.Write(avail[..safe]);
                Consume(safe);
            }

            EnsureFilledSync(Math.Min(CurrentBufferCapacity, Math.Max(4, Available + 1)));
        }

        return ParseHeaderBlock(headerBuf.WrittenSpan, _options.MaxHeadersPerPart, _options.RejectDuplicateHeaders, _options.ZeroBuffersOnDispose, _pool);
    }

    private async ValueTask<Dictionary<string, string>> ReadPartHeadersAsync(CancellationToken cancellationToken)
    {
        using var headerBuf = new XmlPooledBufferWriter(_pool, 256, _options.ZeroBuffersOnDispose);
        while (true)
        {
            if (Available < 4)
                await EnsureFilledAsync(4, cancellationToken).ConfigureAwait(false);

            ReadOnlySpan<byte> avail = AvailableSpan;
            int endPos = FindHeaderTerminator(avail, allowEmptyHeader: headerBuf.WrittenCount == 0, out int termLen);
            if (endPos >= 0)
            {
                if (endPos > _options.MaxHeaderBytes - headerBuf.WrittenCount)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME part headers exceed MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                if (endPos > 0)
                    headerBuf.Write(avail[..endPos]);
                Consume(endPos + termLen);
                break;
            }

            if (_eof)
                throw new XmlProcessingException("Unexpected end of stream inside MIME part headers.", XmlProcessingFailureKind.Unspecified);

            int safe = Math.Max(0, Available - 3);
            if (safe > 0)
            {
                if (safe > _options.MaxHeaderBytes - headerBuf.WrittenCount)
                {
                    throw new XmlProcessingException(
                        string.Create(CultureInfo.InvariantCulture, $"MIME part headers exceed MaxHeaderBytes limit ({_options.MaxHeaderBytes})."),
                        XmlProcessingFailureKind.MaxSizeExceeded);
                }
                headerBuf.Write(avail[..safe]);
                Consume(safe);
            }

            await EnsureFilledAsync(Math.Min(CurrentBufferCapacity, Math.Max(4, Available + 1)), cancellationToken).ConfigureAwait(false);
        }

        return ParseHeaderBlock(headerBuf.WrittenSpan, _options.MaxHeadersPerPart, _options.RejectDuplicateHeaders, _options.ZeroBuffersOnDispose, _pool);
    }

    private static int FindHeaderTerminator(ReadOnlySpan<byte> span, bool allowEmptyHeader, out int termLen)
    {
        if (allowEmptyHeader)
        {
            if (span.Length >= 2 && span[0] == (byte)'\r' && span[1] == (byte)'\n') { termLen = 2; return 0; }
            if (span.Length >= 1 && span[0] == (byte)'\n') { termLen = 1; return 0; }
        }

        int crlf = span.IndexOf("\r\n\r\n"u8);
        int lflf = span.IndexOf("\n\n"u8);
        if (crlf >= 0 && (lflf < 0 || crlf < lflf))
        {
            termLen = 4;
            return crlf;
        }
        if (lflf >= 0)
        {
            termLen = 2;
            return lflf;
        }
        termLen = 0;
        return -1;
    }

    private static Dictionary<string, string> ParseHeaderBlock(
        ReadOnlySpan<byte> headerBytes,
        int maxHeadersPerPart,
        bool rejectDuplicateHeaders,
        bool zeroBuffersOnDispose,
        ArrayPool<byte> pool)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (headerBytes.IsEmpty)
            return headers;

        byte[]? foldBuf = null;
        int foldLen = 0;
        int currentStart = -1;
        int currentLen = 0;
        int headerCount = 0;
        int pos = 0;

        try
        {
            while (pos < headerBytes.Length)
            {
                ReadOnlySpan<byte> rem = headerBytes[pos..];
                int nl = rem.IndexOf((byte)'\n');
                ReadOnlySpan<byte> line = nl >= 0 ? rem[..nl] : rem;
                pos = nl >= 0 ? pos + nl + 1 : headerBytes.Length;
                if (nl >= 0 && !line.IsEmpty && line[^1] == (byte)'\r')
                    line = line[..^1];
                if (line.IsEmpty)
                    continue;
                if (line.ContainsAny((byte)'\r', (byte)'\n', (byte)'\0'))
                    throw new XmlProcessingException("MIME part header line contains forbidden CR, LF, or NUL character.", XmlProcessingFailureKind.Unspecified);

                if (line[0] is (byte)' ' or (byte)'\t')
                {
                    if (currentStart < 0 && foldLen == 0)
                        throw new XmlProcessingException("Malformed MIME part header continuation line.", XmlProcessingFailureKind.Unspecified);

                    ReadOnlySpan<byte> trimmedCont = TrimHeaderValueBytes(line);
                    if (foldLen == 0)
                    {
                        int needed = currentLen + 1 + trimmedCont.Length;
                        foldBuf ??= pool.Rent(Math.Max(256, needed));
                        if (needed > foldBuf.Length)
                            GrowFoldBuffer(ref foldBuf, foldLen, needed, zeroBuffersOnDispose, pool);
                        headerBytes.Slice(currentStart, currentLen).CopyTo(foldBuf);
                        foldLen = currentLen;
                        currentStart = -1;
                        currentLen = 0;
                    }
                    else
                    {
                        int needed = foldLen + 1 + trimmedCont.Length;
                        if (needed > foldBuf!.Length)
                            GrowFoldBuffer(ref foldBuf, foldLen, needed, zeroBuffersOnDispose, pool);
                    }
                    foldBuf[foldLen++] = (byte)' ';
                    trimmedCont.CopyTo(foldBuf.AsSpan(foldLen));
                    foldLen += trimmedCont.Length;
                }
                else
                {
                    if (foldLen > 0)
                    {
                        CommitHeaderLine(foldBuf.AsSpan(0, foldLen), headers, rejectDuplicateHeaders);
                        foldLen = 0;
                    }
                    else if (currentStart >= 0)
                    {
                        CommitHeaderLine(headerBytes.Slice(currentStart, currentLen), headers, rejectDuplicateHeaders);
                        currentStart = -1;
                        currentLen = 0;
                    }

                    if (headerCount >= maxHeadersPerPart)
                    {
                        throw new XmlProcessingException(
                            string.Create(CultureInfo.InvariantCulture, $"MIME part exceeds MaxHeadersPerPart limit ({maxHeadersPerPart})."),
                            XmlProcessingFailureKind.MaxSizeExceeded);
                    }

                    headerCount++;
                    currentStart = pos - (nl >= 0 ? nl + 1 : rem.Length);
                    currentLen = line.Length;
                }
            }

            if (foldLen > 0)
                CommitHeaderLine(foldBuf.AsSpan(0, foldLen), headers, rejectDuplicateHeaders);
            else if (currentStart >= 0)
                CommitHeaderLine(headerBytes.Slice(currentStart, currentLen), headers, rejectDuplicateHeaders);
        }
        finally
        {
            if (foldBuf is not null)
                ZeroingArrayPool.Return(foldBuf, pool, zeroBuffersOnDispose: zeroBuffersOnDispose);
        }

        return headers;

        static void GrowFoldBuffer(ref byte[] buf, int used, int needed, bool zero, ArrayPool<byte> arrayPool)
        {
            byte[] next = arrayPool.Rent(Math.Max(buf.Length * 2, needed));
            if (used > 0) buf.AsSpan(0, used).CopyTo(next);
            ZeroingArrayPool.Return(buf, arrayPool, zeroBuffersOnDispose: zero);
            buf = next;
        }

        static ReadOnlySpan<byte> TrimHeaderValueBytes(ReadOnlySpan<byte> span)
        {
            int start = 0;
            while (start < span.Length && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                start++;
            int end = span.Length - 1;
            while (end >= start && span[end] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                end--;
            return span[start..(end + 1)];
        }

        static void CommitHeaderLine(ReadOnlySpan<byte> line, Dictionary<string, string> headers, bool rejectDuplicateHeaders)
        {
            int colon = line.IndexOf((byte)':');
            if (colon <= 0)
                throw new XmlProcessingException("Malformed MIME part header line.", XmlProcessingFailureKind.Unspecified);

            ReadOnlySpan<byte> rawName = TrimHeaderValueBytes(line[..colon]);
            if (rawName.IsEmpty)
                throw new XmlProcessingException("Malformed MIME part header line.", XmlProcessingFailureKind.Unspecified);
            if (rawName.ContainsAny((byte)'\r', (byte)'\n', (byte)'\0'))
                throw new XmlProcessingException("MIME part header name contains forbidden CR, LF, or NUL character.", XmlProcessingFailureKind.Unspecified);

            ReadOnlySpan<byte> rawVal = TrimHeaderValueBytes(line[(colon + 1)..]);
            if (rawVal.ContainsAny((byte)'\r', (byte)'\n', (byte)'\0'))
                throw new XmlProcessingException("MIME part header value contains forbidden CR, LF, or NUL character.", XmlProcessingFailureKind.Unspecified);

            string name = DecodeCommonHeaderName(rawName);
            string value = DecodeCommonHeaderValue(rawVal);

            if (!headers.TryAdd(name, value))
            {
                if (rejectDuplicateHeaders)
                {
                    throw new XmlProcessingException(
                        $"Duplicate MIME header '{name}' on a single part.",
                        XmlProcessingFailureKind.Unspecified);
                }
                headers[name] = value;
            }
        }

        static string DecodeCommonHeaderName(ReadOnlySpan<byte> rawName)
        {
            if (rawName.SequenceEqual("Content-ID"u8)) return "Content-ID";
            if (rawName.SequenceEqual("Content-Type"u8)) return "Content-Type";
            if (rawName.SequenceEqual("Content-Transfer-Encoding"u8)) return "Content-Transfer-Encoding";
            return DecodeStrictHeaderUtf8(rawName);
        }

        static string DecodeCommonHeaderValue(ReadOnlySpan<byte> rawVal)
        {
            if (rawVal.IsEmpty) return string.Empty;
            if (rawVal.SequenceEqual("binary"u8)) return "binary";
            if (rawVal.SequenceEqual("8bit"u8)) return "8bit";
            if (rawVal.SequenceEqual("base64"u8)) return "base64";
            if (rawVal.SequenceEqual("application/octet-stream"u8)) return "application/octet-stream";
            return DecodeStrictHeaderUtf8(rawVal);
        }

        static string DecodeStrictHeaderUtf8(ReadOnlySpan<byte> bytes)
        {
            try
            {
                return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetString(bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw new XmlProcessingException(
                    "Malformed MIME part header contains invalid UTF-8 bytes.",
                    XmlProcessingFailureKind.Unspecified,
                    ex);
            }
        }
    }

    private sealed class SectionBodyStream(XmlMultipartReader owner, int generation, long maxBodyBytes) : Stream
    {
        private long _bytesRead;
        private bool _atLineStart = true;
        private bool _ended;
        private volatile bool _disposed;

        public override bool CanRead =>
            !_disposed &&
            Volatile.Read(ref owner._disposed) == 0 &&
            Volatile.Read(ref owner._sectionGeneration) == generation;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _bytesRead;
            set => throw new NotSupportedException();
        }

        private void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(_disposed || Volatile.Read(ref owner._disposed) != 0, this);
            if (Volatile.Read(ref owner._sectionGeneration) != generation)
                ThrowHelper.ThrowInvalidOperationException("This MIME section body stream is no longer active because the reader has advanced.");
        }

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            EnsureActive();
            if (_ended || buffer.IsEmpty)
                return 0;

            owner.EnterOperation();
            try
            {
                EnsureActive();
                while (true)
                {
                    owner.EnsureFilledSync(owner._dashBoundary.Length + 4);
                    ReadOnlySpan<byte> avail = owner.AvailableSpan;
                    BoundaryMatchResult result = owner.TryFindBoundary(avail, _atLineStart, out int bIdx, out int safe);

                    if (result == BoundaryMatchResult.Matched)
                    {
                        int bodyEnd = safe;
                        if (bodyEnd > buffer.Length)
                        {
                            int toCopy = buffer.Length;
                            Charge(toCopy);
                            avail[..toCopy].CopyTo(buffer);
                            _atLineStart = avail[toCopy - 1] == (byte)'\n';
                            owner.Consume(toCopy);
                            return toCopy;
                        }

                        if (bodyEnd > 0)
                        {
                            Charge(bodyEnd);
                            avail[..bodyEnd].CopyTo(buffer);
                        }

                        owner.Consume(bIdx + owner._dashBoundary.Length);
                        _ended = true;
                        return bodyEnd;
                    }

                    if (owner._eof)
                        throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary.", XmlProcessingFailureKind.Unspecified);

                    if (safe > 0)
                    {
                        int toCopy = Math.Min(safe, buffer.Length);
                        Charge(toCopy);
                        avail[..toCopy].CopyTo(buffer);
                        _atLineStart = avail[toCopy - 1] == (byte)'\n';
                        owner.Consume(toCopy);
                        return toCopy;
                    }

                    if (result == BoundaryMatchResult.NeedMoreData)
                        owner.EnsureFilledSync(owner.Available + 1);
                }
            }
            finally
            {
                owner.ExitOperation();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            if (_ended || buffer.IsEmpty)
                return 0;

            owner.EnterOperation();
            try
            {
                EnsureActive();
                while (true)
                {
                    await owner.EnsureFilledAsync(owner._dashBoundary.Length + 4, cancellationToken).ConfigureAwait(false);
                    EnsureActive();
                    ReadOnlySpan<byte> avail = owner.AvailableSpan;
                    BoundaryMatchResult result = owner.TryFindBoundary(avail, _atLineStart, out int bIdx, out int safe);

                    if (result == BoundaryMatchResult.Matched)
                    {
                        int bodyEnd = safe;
                        if (bodyEnd > buffer.Length)
                        {
                            int toCopy = buffer.Length;
                            Charge(toCopy);
                            avail[..toCopy].CopyTo(buffer.Span);
                            _atLineStart = avail[toCopy - 1] == (byte)'\n';
                            owner.Consume(toCopy);
                            return toCopy;
                        }

                        if (bodyEnd > 0)
                        {
                            Charge(bodyEnd);
                            avail[..bodyEnd].CopyTo(buffer.Span);
                        }

                        owner.Consume(bIdx + owner._dashBoundary.Length);
                        _ended = true;
                        return bodyEnd;
                    }

                    if (owner._eof)
                        throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary.", XmlProcessingFailureKind.Unspecified);

                    if (safe > 0)
                    {
                        int toCopy = Math.Min(safe, buffer.Length);
                        Charge(toCopy);
                        avail[..toCopy].CopyTo(buffer.Span);
                        _atLineStart = avail[toCopy - 1] == (byte)'\n';
                        owner.Consume(toCopy);
                        return toCopy;
                    }

                    if (result == BoundaryMatchResult.NeedMoreData)
                        await owner.EnsureFilledAsync(owner.Available + 1, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                owner.ExitOperation();
            }
        }

        internal void DrainSync()
        {
            while (!_ended)
            {
                owner.EnsureFilledSync(owner._dashBoundary.Length + 4);
                ReadOnlySpan<byte> avail = owner.AvailableSpan;
                BoundaryMatchResult result = owner.TryFindBoundary(avail, _atLineStart, out int bIdx, out int safe);

                if (result == BoundaryMatchResult.Matched)
                {
                    if (safe > 0)
                        Charge(safe);
                    owner.Consume(bIdx + owner._dashBoundary.Length);
                    _ended = true;
                    return;
                }

                if (owner._eof)
                    throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary.", XmlProcessingFailureKind.Unspecified);

                if (safe > 0)
                {
                    Charge(safe);
                    _atLineStart = avail[safe - 1] == (byte)'\n';
                    owner.Consume(safe);
                }
                else if (result == BoundaryMatchResult.NeedMoreData)
                {
                    owner.EnsureFilledSync(owner.Available + 1);
                }
            }
        }

        internal async ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            while (!_ended)
            {
                await owner.EnsureFilledAsync(owner._dashBoundary.Length + 4, cancellationToken).ConfigureAwait(false);
                ReadOnlySpan<byte> avail = owner.AvailableSpan;
                BoundaryMatchResult result = owner.TryFindBoundary(avail, _atLineStart, out int bIdx, out int safe);

                if (result == BoundaryMatchResult.Matched)
                {
                    if (safe > 0)
                        Charge(safe);
                    owner.Consume(bIdx + owner._dashBoundary.Length);
                    _ended = true;
                    return;
                }

                if (owner._eof)
                    throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary.", XmlProcessingFailureKind.Unspecified);

                if (safe > 0)
                {
                    Charge(safe);
                    _atLineStart = avail[safe - 1] == (byte)'\n';
                    owner.Consume(safe);
                }
                else if (result == BoundaryMatchResult.NeedMoreData)
                {
                    await owner.EnsureFilledAsync(owner.Available + 1, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        internal ReadOnlySpan<byte> ReadAllMemoryBodySpan()
        {
            EnsureActive();
            if (_ended)
                return default;

            ReadOnlySpan<byte> avail = owner.AvailableSpan;
            BoundaryMatchResult result = owner.TryFindBoundary(avail, _atLineStart, out int bIdx, out int safe);
            if (result != BoundaryMatchResult.Matched)
                throw new XmlProcessingException("Unexpected end of stream before closing MIME boundary.", XmlProcessingFailureKind.Unspecified);

            if (safe > 0)
                Charge(safe);

            ReadOnlySpan<byte> body = safe > 0 ? avail[..safe] : default;
            owner.Consume(bIdx + owner._dashBoundary.Length);
            _ended = true;
            return body;
        }

        private void Charge(int count)
        {
            if (count > maxBodyBytes - _bytesRead)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"MIME part body exceeds MaxPartBodyBytes limit ({maxBodyBytes} bytes)."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
            _bytesRead += count;
        }
    }
}
