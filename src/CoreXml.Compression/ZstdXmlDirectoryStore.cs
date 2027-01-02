using System.Buffers;
using System.Collections.Frozen;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Compression;

/// <summary>An immutable version of a compressed directory, safe for simultaneous readers.</summary>
/// <remarks>
/// Atomically replace the snapshot reference on refresh. Each request must capture one reference,
/// including for header negotiation. Retire an old snapshot after its requests have drained.
/// The caller owns the output pipe. Keep selected keys unchanged throughout a write.
/// </remarks>
/// <typeparam name="TKey">An immutable entry or page identifier.</typeparam>
public sealed class ZstdXmlDirectoryStore<TKey> : IDisposable where TKey : notnull
{
    private const int FlushSize = 64 * 1024;
    private const int BlockSize = 16 * 1024;
    private static readonly int MaxIdle = Math.Clamp(Environment.ProcessorCount, 4, 64);
    private readonly DirectoryFrame _header;
    private readonly DirectoryFrame _footer;
    private readonly DirectoryFrame? _empty;
    private readonly DirectoryFrame[] _frames;
    private readonly FrozenDictionary<TKey, int> _index;
    private readonly Lock _gate = new();
    private readonly Stack<ZstandardDecoder> _idle = new(Math.Min(MaxIdle, 8));
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposed outside _gate in Dispose()/Return()/ReleaseActiveSlot() once _activeDecoders reaches zero so active ZstandardDecoder instances never reference a disposed dictionary.")]
    private ZstandardDictionary? _nativeDictionary;
    private int _activeDecoders;
    private volatile bool _disposed;

    internal ZstdXmlDirectoryStore(long version, DirectoryFrame header, DirectoryFrame footer,
        DirectoryFrame? empty, DirectoryFrame[] frames, Dictionary<TKey, int> index, ZstdXmlDictionary? dictionary, long slabBytes)
    {
        Version = version;
        _header = header;
        _footer = footer;
        _empty = empty;
        _frames = frames;
        _index = index.ToFrozenDictionary(index.Comparer);
        Dictionary = dictionary;
        SlabBytes = slabBytes;
        if (frames.Length == 0 && empty is { } document)
        {
            CompressedBytes = (long)document.Data.Length + (dictionary?.Header.Length ?? 0);
            XmlBytes = document.XmlLength;
            return;
        }
        CompressedBytes = (long)header.Data.Length + footer.Data.Length + (dictionary?.Header.Length ?? 0);
        XmlBytes = (long)header.XmlLength + footer.XmlLength;
        foreach (DirectoryFrame frame in frames)
        {
            CompressedBytes += frame.Data.Length;
            XmlBytes += frame.XmlLength;
        }
    }

    /// <summary>Gets the application-defined snapshot version.</summary>
    public long Version { get; }

    /// <summary>Gets the number of selectable keys. Each key addresses one entry or page.</summary>
    public int Count => _frames.Length;

    /// <summary>Gets the number of uncompressed bytes in the complete document.</summary>
    public long XmlBytes { get; }

    /// <summary>Gets the complete compressed length including the optional dcz header.</summary>
    public long CompressedBytes { get; }

    /// <summary>Gets the byte capacity of the owned slabs, excluding the index, dictionary and decoder pool.</summary>
    public long SlabBytes { get; }

    /// <summary>Gets the external dictionary, or null for ordinary, self-contained zstd.</summary>
    public ZstdXmlDictionary? Dictionary { get; }

    internal static int MaxIdleDecoderCount => MaxIdle;

    internal int IdleDecoderCount
    {
        get
        {
            lock (_gate) return _idle.Count;
        }
    }

    internal bool HasCompiledDictionary
    {
        get
        {
            lock (_gate) return _nativeDictionary is not null;
        }
    }

    /// <summary>Writes the original compressed frames in insertion order and flushes the destination.</summary>
    public ValueTask WriteConcatenatedFramesAsync(PipeWriter output, CancellationToken cancellationToken = default) =>
        WriteAsync(output, null, decompress: false, cancellationToken);

    /// <summary>Writes just the selected frames in key order, including repeats, enclosed by the wrapper.</summary>
    /// <remarks>Unknown keys fail before the first write. An empty selection sends an empty wrapper.</remarks>
    public ValueTask WriteConcatenatedFramesAsync(PipeWriter output, ReadOnlyMemory<TKey> keys,
        CancellationToken cancellationToken = default) => WriteAsync(output, keys, decompress: false, cancellationToken);

    /// <summary>Incrementally decodes the entire document into the destination and flushes it.</summary>
    public ValueTask WriteDecompressedAsync(PipeWriter output, CancellationToken cancellationToken = default) =>
        WriteAsync(output, null, decompress: true, cancellationToken);

    /// <summary>Decodes just the selected frames in key order, including repeats, enclosed by the wrapper.</summary>
    public ValueTask WriteDecompressedAsync(PipeWriter output, ReadOnlyMemory<TKey> keys,
        CancellationToken cancellationToken = default) => WriteAsync(output, keys, decompress: true, cancellationToken);

    /// <summary>Chooses the coding, applies response headers before writing and sends the entire representation.</summary>
    /// <param name="output">The response body writer, owned by the caller.</param>
    /// <param name="acceptEncoding">Combined Accept-Encoding field value, or null.</param>
    /// <param name="availableDictionary">Available-Dictionary field value, or null.</param>
    /// <param name="allowDictionary">True only after the caller checks dictionary authorization, origin and response readability.</param>
    /// <param name="applyHeaders">Sets Content-Encoding when the first argument is non-null. Merges the second into Vary.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>False for an unacceptable representation. In that case no body or headers have been written.</returns>
    public async ValueTask<bool> TryWriteHttpAsync(PipeWriter output, string? acceptEncoding,
        string? availableDictionary, bool allowDictionary, Action<string?, string> applyHeaders,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(applyHeaders);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TrySelectHttpEncoding(acceptEncoding, availableDictionary, allowDictionary, out string? coding))
            return false;
        applyHeaders(coding, Vary);
        await WriteAsync(output, null, decompress: coding is null, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Gets the Vary fields for cacheable HTTP responses, including identity fallback.</summary>
    /// <remarks>Include additional fields that influence access policy, or use private, non-cacheable responses.</remarks>
    public string Vary => Dictionary?.AvailableDictionary is not null
        ? "Accept-Encoding, Available-Dictionary" : "Accept-Encoding";

    /// <summary>Chooses the coding for a full or filtered response. A null coding means identity.</summary>
    /// <remarks>
    /// Returns false if no acceptable representation is available. A trained dictionary is never labeled zstd or dcz.
    /// Only allow dictionary negotiation after enforcing the origin, access and content policies in RFC 9842 section 9.
    /// </remarks>
    public bool TrySelectHttpEncoding(string? acceptEncoding, string? availableDictionary, bool allowDictionary,
        out string? contentEncoding)
    {
        string? candidate = Dictionary is null ? "zstd" : null;
        if (allowDictionary && Dictionary?.AvailableDictionary is { } expected &&
            FixedTimeEqualsHeaderValue(availableDictionary.AsSpan().Trim(" \t"), expected))
            candidate = "dcz";
        return CodingPreference.TrySelect(acceptEncoding, candidate, out contentEncoding);
    }

    private static bool FixedTimeEqualsHeaderValue(ReadOnlySpan<char> actual, ReadOnlySpan<char> expected) =>
        actual.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(MemoryMarshal.AsBytes(actual), MemoryMarshal.AsBytes(expected));

    private async ValueTask WriteAsync(PipeWriter output, ReadOnlyMemory<TKey>? keys, bool decompress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        int[]? resolvedIndices = null;
        ZstandardDecoder? decoder = null;
        bool succeeded = false;
        try
        {
            if (keys is { Length: > 0 } selection)
            {
                resolvedIndices = ArrayPool<int>.Shared.Rent(selection.Length);
                ReadOnlySpan<TKey> span = selection.Span;
                for (int i = 0; i < span.Length; ++i)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_index.TryGetValue(span[i], out int frameIndex))
                        throw new KeyNotFoundException("Unknown directory key.");
                    resolvedIndices[i] = frameIndex;
                }
            }

            decoder = decompress ? Rent() : null;
            // Keep segment hints local to the frame. A full 64 KiB hint raised
            // per-request allocations in the Kestrel directory benchmark.
            int pending = 0;
            if (!decompress && Dictionary is { } dictionary && !dictionary.Header.IsEmpty)
            {
                output.Write(dictionary.Header.Span);
                pending = dictionary.Header.Length;
            }

            int count = keys?.Length ?? Count;
            DirectoryFrame? completeEmpty = count == 0 ? _empty : null;
            int last = completeEmpty.HasValue ? -1 : count;
            for (int i = -1; i <= last; ++i)
            {
                DirectoryFrame frame = i < 0 ? completeEmpty ?? _header : i == count ? _footer :
                    _frames[resolvedIndices is not null ? resolvedIndices[i] : i];
                ReadOnlyMemory<byte> source = frame.Data;
                int remaining = frame.XmlLength;
                decoder?.Reset();
                bool complete;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int capacity = Math.Min(BlockSize, FlushSize - pending);
                    int written;
                    if (decoder is null)
                    {
                        written = Math.Min(capacity, source.Length);
                        output.Write(source.Span[..written]);
                        source = source[written..];
                        complete = source.IsEmpty;
                    }
                    else
                    {
                        capacity = Math.Min(capacity, Math.Max(remaining, 1));
                        OperationStatus status = decoder.Decompress(source.Span, output.GetSpan(capacity)[..capacity],
                            out int consumed, out written);
                        source = source[consumed..];
                        remaining -= written;
                        complete = status == OperationStatus.Done;
                        if (status is not (OperationStatus.Done or OperationStatus.DestinationTooSmall) ||
                            (consumed == 0 && written == 0 && !complete) || remaining < 0 ||
                            (complete && (!source.IsEmpty || remaining != 0)))
                            throw new InvalidDataException("Unexpected stored frame length or status.");
                        output.Advance(written);
                    }
                    pending += written;
                    if (pending == FlushSize)
                    {
                        CheckFlush(await output.FlushAsync(cancellationToken).ConfigureAwait(false), cancellationToken);
                        pending = 0;
                    }
                }
                while (!complete);
            }
            if (pending != 0)
                CheckFlush(await output.FlushAsync(cancellationToken).ConfigureAwait(false), cancellationToken);
            succeeded = true;
        }
        finally
        {
            if (resolvedIndices is not null) ArrayPool<int>.Shared.Return(resolvedIndices, clearArray: true);
            if (decoder is not null)
                Return(decoder, canReuse: succeeded);
        }
    }

    private static void CheckFlush(FlushResult result, CancellationToken cancellationToken)
    {
        if (result.IsCanceled) throw new OperationCanceledException(cancellationToken);
        if (result.IsCompleted) throw new IOException("The response body stopped accepting bytes.");
    }

    private ZstandardDecoder Rent()
    {
        ZstandardDictionary? sharedDict;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_idle.TryPop(out ZstandardDecoder? cached))
            {
                _activeDecoders++;
                return cached;
            }

            sharedDict = _nativeDictionary;
            if (sharedDict is not null || Dictionary is null)
                _activeDecoders++;
        }

        if (sharedDict is null && Dictionary is { } dictionary)
        {
            ZstandardDictionary created = dictionary.Create();
            bool disposeCreated = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    disposeCreated = true;
                }
                else if (_nativeDictionary is null)
                {
                    _nativeDictionary = created;
                    sharedDict = created;
                    _activeDecoders++;
                }
                else
                {
                    disposeCreated = true;
                    sharedDict = _nativeDictionary;
                    _activeDecoders++;
                }
            }

            if (disposeCreated)
            {
                try
                {
                    created.Dispose();
                }
                catch when (sharedDict is not null)
                {
                    ReleaseActiveSlot();
                    throw;
                }
                ObjectDisposedException.ThrowIf(sharedDict is null, typeof(ZstdXmlDirectoryStore<>));
            }
        }

        try
        {
            return sharedDict is null ? new ZstandardDecoder() : new ZstandardDecoder(sharedDict);
        }
        catch
        {
            ReleaseActiveSlot();
            throw;
        }
    }

    private void ReleaseActiveSlot()
    {
        ZstandardDictionary? dictToDispose = null;
        lock (_gate)
        {
            _activeDecoders--;
            if (_disposed && _activeDecoders == 0)
            {
                dictToDispose = _nativeDictionary;
                _nativeDictionary = null;
            }
        }
        dictToDispose?.Dispose();
    }

    private void Return(ZstandardDecoder decoder, bool canReuse)
    {
        if (canReuse)
        {
            try
            {
                decoder.Reset();
            }
            catch
            {
                // Dispose faulted decoder instead of returning it to the idle pool.
                canReuse = false;
            }
        }

        ZstandardDecoder? toDispose = decoder;
        ZstandardDictionary? dictToDispose = null;
        lock (_gate)
        {
            if (canReuse && !_disposed && _idle.Count < MaxIdle)
            {
                _idle.Push(decoder);
                toDispose = null;
                _activeDecoders--;
                if (_disposed && _activeDecoders == 0)
                {
                    dictToDispose = _nativeDictionary;
                    _nativeDictionary = null;
                }
            }
        }

        if (toDispose is not null)
        {
            try
            {
                toDispose.Dispose();
            }
            finally
            {
                ReleaseActiveSlot();
            }
        }
        else
        {
            dictToDispose?.Dispose();
        }
    }

    /// <summary>Releases idle native decoders. Active requests release theirs and any shared dictionary on return.</summary>
    public void Dispose()
    {
        ZstandardDecoder[]? toDispose = null;
        ZstandardDictionary? dictToDispose = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            int idleCount = _idle.Count;
            if (idleCount > 0)
            {
                toDispose = new ZstandardDecoder[idleCount];
                for (int i = 0; i < idleCount; i++)
                    toDispose[i] = _idle.Pop();
            }

            if (_activeDecoders == 0)
            {
                dictToDispose = _nativeDictionary;
                _nativeDictionary = null;
            }
        }

        try
        {
            DisposeDecodersIsolated(toDispose);
        }
        finally
        {
            dictToDispose?.Dispose();
        }
    }

    private static void DisposeDecodersIsolated(ZstandardDecoder[]? decoders)
    {
        if (decoders is null)
            return;

        ExceptionDispatchInfo? firstError = null;
        for (int i = 0; i < decoders.Length; i++)
        {
            try
            {
                decoders[i].Dispose();
            }
            catch (Exception ex)
            {
                firstError ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        firstError?.Throw();
    }
}
