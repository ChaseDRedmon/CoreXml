using System.Buffers;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// A <see cref="MemoryPool{T}"/> backed by <see cref="ArrayPool{T}.Shared"/> that returns
/// rented buffers through <see cref="ZeroingArrayPool.Return(byte[])"/> (calling
/// <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> before
/// <c>clearArray: false</c>) so residual payload bytes are zeroed before reuse or drop.
/// </summary>
/// <remarks>
/// Pass <see cref="Shared"/> to <see cref="System.IO.Pipelines.PipeOptions"/>,
/// <see cref="System.IO.Pipelines.StreamPipeReaderOptions"/>, or
/// <see cref="System.IO.Pipelines.StreamPipeWriterOptions"/> in regulated workloads so pooled
/// transport buffers are deterministically zeroed when returned.
/// </remarks>
public sealed class XmlZeroingMemoryPool : MemoryPool<byte>
{
    private const int DefaultBufferSize = 4096;
    private readonly ArrayPool<byte> _pool;

    /// <summary>Gets the shared process-wide <see cref="XmlZeroingMemoryPool"/> instance.</summary>
    public static new XmlZeroingMemoryPool Shared { get; } = new();

    private XmlZeroingMemoryPool()
        : this(ArrayPool<byte>.Shared)
    {
    }

    internal XmlZeroingMemoryPool(ArrayPool<byte> pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        _pool = pool;
    }

    /// <inheritdoc />
    public override int MaxBufferSize => Array.MaxLength;

    /// <inheritdoc />
    public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
    {
        if (minBufferSize == -1)
            minBufferSize = DefaultBufferSize;
        else
            ArgumentOutOfRangeException.ThrowIfNegative(minBufferSize);

        if (minBufferSize == 0)
            return EmptyOwner.Instance;

        return new PooledOwner(_pool.Rent(minBufferSize), _pool);
    }

    protected override void Dispose(bool disposing)
    {
        // Process-wide singleton; never disposed.
    }

    private sealed class EmptyOwner : IMemoryOwner<byte>
    {
        internal static EmptyOwner Instance { get; } = new();

        public Memory<byte> Memory => Memory<byte>.Empty;

        public void Dispose()
        {
        }
    }

    private sealed class PooledOwner(byte[] array, ArrayPool<byte> pool) : IMemoryOwner<byte>
    {
        private byte[]? _array = array;

        public Memory<byte> Memory =>
            Volatile.Read(ref _array) is { } arr
                ? arr
                : throw new ObjectDisposedException(nameof(PooledOwner));

        public void Dispose()
        {
            byte[]? arr = Interlocked.Exchange(ref _array, null);
            if (arr is not null)
                ZeroingArrayPool.Return(arr, pool);
        }
    }
}
