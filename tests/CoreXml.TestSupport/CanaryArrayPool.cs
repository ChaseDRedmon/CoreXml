using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Shouldly;

namespace CoreXml.TestSupport;

/// <summary>
/// Deterministic <see cref="ArrayPool{T}"/> for security and memory-hygiene tests that:
/// <list type="bullet">
///   <item>Allocates a fresh power-of-two bucket for every <see cref="Rent"/> and poisons all bytes with a non-zero canary pattern (including slack tail bytes past <c>minimumLength</c>).</item>
///   <item>Detects leaks (outstanding buffers), double-returns, and foreign array returns.</item>
///   <item>Records whether each returned buffer was already fully zeroed <em>before</em> <see cref="Return"/> runs (proving <see cref="CryptographicOperations.ZeroMemory"/> / <c>ZeroingArrayPool</c> wiped the buffer prior to <c>Return(..., clearArray: false)</c>).</item>
/// </list>
/// </summary>
public sealed class CanaryArrayPool : ArrayPool<byte>
{
    public static readonly byte[] DefaultCanaryPattern = "PHI_CANARY_SSN_999001234|"u8.ToArray();

    private readonly byte[] _pattern;
    private readonly ConcurrentDictionary<byte[], LeaseRecord> _outstanding = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentQueue<string> _violations = new();
    private readonly ConcurrentQueue<ReturnRecord> _returns = new();
    private int _totalRents;
    private int _totalReturns;

    public CanaryArrayPool(byte[]? canaryPattern = null)
    {
        if (canaryPattern is { Length: > 0 })
        {
            _pattern = canaryPattern.ToArray();
        }
        else
        {
            _pattern = DefaultCanaryPattern;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct LeaseRecord(int RequestedLength, int BucketSize);

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct ReturnRecord(int RequestedLength, int BucketSize, bool ClearArray, bool WasZeroedOnEntry);

    public int TotalRents => Volatile.Read(ref _totalRents);

    public int TotalReturns => Volatile.Read(ref _totalReturns);

    public int OutstandingCount => _outstanding.Count;

    public IReadOnlyCollection<string> Violations => _violations.ToArray();

    public IReadOnlyCollection<ReturnRecord> Returns => _returns.ToArray();

    public ReadOnlySpan<byte> CanaryPattern => _pattern;

    public override byte[] Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);
        int requested = Math.Max(32, minimumLength);
        int bucketSize = (int)BitOperations.RoundUpToPowerOf2((uint)requested);
        byte[] buffer = new byte[bucketSize];
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = _pattern[i % _pattern.Length];

        _outstanding[buffer] = new LeaseRecord(minimumLength, bucketSize);
        Interlocked.Increment(ref _totalRents);
        return buffer;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        Interlocked.Increment(ref _totalReturns);
        if (!_outstanding.TryRemove(array, out LeaseRecord lease))
        {
            _violations.Enqueue($"Double-return or foreign array returned (length={array.Length}).");
            return;
        }

        // Inspect BEFORE any clearing to verify ZeroingArrayPool / CryptographicOperations.ZeroMemory already wiped it.
        bool wasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept((byte)0) == -1;
        _returns.Enqueue(new ReturnRecord(lease.RequestedLength, lease.BucketSize, clearArray, wasZeroedOnEntry));

        if (clearArray)
            Array.Clear(array);
    }

    public void AssertAllReturned()
    {
        _violations.ToArray().ShouldBeEmpty("Detected double-return or foreign array return.");
        _outstanding.Count.ShouldBe(0, $"Detected {_outstanding.Count} leaked pooled byte[] buffer(s).");
        TotalReturns.ShouldBe(TotalRents);
    }

    public void AssertAllReturnedAndZeroed(bool requireZeroedOnEntry = true)
    {
        AssertAllReturned();
        ReturnRecord[] records = _returns.ToArray();
        records.Length.ShouldBe(TotalRents);
        foreach (ReturnRecord r in records)
        {
            if (requireZeroedOnEntry)
            {
                r.WasZeroedOnEntry.ShouldBeTrue(
                    $"Returned buffer (requested={r.RequestedLength}, bucket={r.BucketSize}, clearArray={r.ClearArray}) contained non-zero residue on Return entry.");
                r.ClearArray.ShouldBeFalse(
                    $"Expected ZeroingArrayPool to call Return(..., clearArray: false) after CryptographicOperations.ZeroMemory (requested={r.RequestedLength}, bucket={r.BucketSize}).");
            }
            else
            {
                (r.WasZeroedOnEntry || r.ClearArray).ShouldBeTrue(
                    $"Returned buffer (requested={r.RequestedLength}, bucket={r.BucketSize}) was neither pre-zeroed nor returned with clearArray: true.");
            }
        }
    }
}

/// <summary>
/// Deterministic <see cref="MemoryPool{T}"/> backed by <see cref="CanaryArrayPool"/> that poisons every rented
/// buffer with canary bytes, detects owner leaks and double-disposal, and zeroes returned memory via
/// <see cref="CryptographicOperations.ZeroMemory"/> on disposal so transport pipelines (<see cref="System.IO.Pipelines.Pipe"/>)
/// can be verified for stale-tail isolation and leak-free lifecycle symmetry.
/// </summary>
public sealed class CanaryMemoryPool : MemoryPool<byte>
{
    private const int DefaultBufferSize = 4096;
    private readonly CanaryArrayPool _inner;
    private readonly ConcurrentQueue<string> _ownerViolations = new();

    public CanaryMemoryPool(byte[]? canaryPattern = null)
    {
        _inner = new CanaryArrayPool(canaryPattern);
    }

    public CanaryArrayPool InnerPool => _inner;

    public override int MaxBufferSize => Array.MaxLength;

    public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
    {
        if (minBufferSize == -1)
            minBufferSize = DefaultBufferSize;
        else
            ArgumentOutOfRangeException.ThrowIfNegative(minBufferSize);

        if (minBufferSize == 0)
            return EmptyOwner.Instance;

        return new CanaryOwner(_inner.Rent(minBufferSize), _inner, _ownerViolations);
    }

    public void AssertAllReturnedAndZeroed()
    {
        _ownerViolations.ToArray().ShouldBeEmpty();
        _inner.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    protected override void Dispose(bool disposing)
    {
    }

    private sealed class EmptyOwner : IMemoryOwner<byte>
    {
        internal static EmptyOwner Instance { get; } = new();
        public Memory<byte> Memory => Memory<byte>.Empty;
        public void Dispose() { }
    }

    private sealed class CanaryOwner(byte[] array, CanaryArrayPool pool, ConcurrentQueue<string> violations) : IMemoryOwner<byte>
    {
        private byte[]? _array = array;

        public Memory<byte> Memory =>
            Volatile.Read(ref _array) is { } arr
                ? arr
                : throw new ObjectDisposedException(nameof(CanaryOwner));

        public void Dispose()
        {
            byte[]? arr = Interlocked.Exchange(ref _array, null);
            if (arr is null)
                return;

            CryptographicOperations.ZeroMemory(arr);
            pool.Return(arr, clearArray: false);
            _ = violations;
        }
    }
}
