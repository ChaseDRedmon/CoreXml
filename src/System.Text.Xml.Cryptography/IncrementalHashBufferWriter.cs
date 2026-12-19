using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Reusable <see cref="IBufferWriter{T}"/> that forwards written bytes directly into a primary
/// <see cref="IncrementalHash"/> and optional tee hashers while zeroing and clearing pooled buffers
/// on resize and disposal.
/// </summary>
public sealed class IncrementalHashBufferWriter : IBufferWriter<byte>, IDisposable
{
    private const int DefaultBufferSize = 4096;

    private readonly IncrementalHash _primary;
    private readonly IncrementalHash[]? _teeHashers;
    private byte[]? _buffer;

    /// <summary>Initializes a new <see cref="IncrementalHashBufferWriter"/> forwarding writes to <paramref name="primary"/>.</summary>
    public IncrementalHashBufferWriter(IncrementalHash primary)
        : this(primary, teeHashers: null)
    {
    }

    /// <summary>Initializes a new <see cref="IncrementalHashBufferWriter"/> forwarding writes to <paramref name="primary"/> and optional <paramref name="teeHashers"/>.</summary>
    public IncrementalHashBufferWriter(IncrementalHash primary, IReadOnlyList<IncrementalHash>? teeHashers)
    {
        ArgumentNullException.ThrowIfNull(primary);
        _primary = primary;
        _teeHashers = ValidateAndSnapshotTeeHashers(teeHashers, nameof(teeHashers));
        _buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
    }

    internal static IncrementalHash[]? ValidateAndSnapshotTeeHashers(IReadOnlyList<IncrementalHash>? teeHashers, string paramName)
    {
        if (teeHashers is null || teeHashers.Count == 0)
            return null;

        var snapshot = new IncrementalHash[teeHashers.Count];
        for (int i = 0; i < snapshot.Length; i++)
        {
            IncrementalHash? hasher = teeHashers[i];
            if (hasher is null)
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Tee hasher at index {i} cannot be null."), paramName);
            snapshot[i] = hasher;
        }
        return snapshot;
    }

    /// <inheritdoc />
    public void Advance(int count)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (count < 0 || count > buf.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return;

        ReadOnlySpan<byte> slice = buf.AsSpan(0, count);
        _primary.AppendData(slice);
        if (_teeHashers is not null)
        {
            for (int i = 0; i < _teeHashers.Length; i++)
                _teeHashers[i].AppendData(slice);
        }
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0) => EnsureCapacity(sizeHint);

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0) => EnsureCapacity(sizeHint);

    /// <inheritdoc />
    public void Dispose()
    {
        byte[]? buf = _buffer;
        _buffer = null;
        if (buf is not null)
        {
            CryptographicOperations.ZeroMemory(buf);
            ArrayPool<byte>.Shared.Return(buf, clearArray: true);
        }
    }

    private byte[] EnsureCapacity(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        byte[]? current = _buffer;
        ObjectDisposedException.ThrowIf(current is null, this);
        if (sizeHint > current.Length)
        {
            _buffer = null;
            CryptographicOperations.ZeroMemory(current);
            ArrayPool<byte>.Shared.Return(current, clearArray: true);
            current = ArrayPool<byte>.Shared.Rent(Math.Max(sizeHint, DefaultBufferSize));
            _buffer = current;
        }
        return current;
    }
}
