using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.CoreWCF.Security;

/// <summary>Outcome of an atomic replay cache admission check.</summary>
public enum XmlReplayCheckResult
{
    /// <summary>The token identifier was not previously seen and has been atomically recorded until expiration.</summary>
    Accepted = 1,

    /// <summary>The token identifier was already recorded and is still within its replay protection window.</summary>
    Replayed = 2,

    /// <summary>The replay cache is saturated or unavailable; callers must fail closed.</summary>
    Unavailable = 3,
}

/// <summary>
/// Atomic, expiry-aware replay cache contract for SAML assertion and WS-Security message replay prevention.
/// Implementations must be thread-safe and fail closed (<see cref="XmlReplayCheckResult.Unavailable"/>) when backing storage cannot enforce uniqueness.
/// </summary>
public interface IXmlReplayCache
{
    /// <summary>
    /// Atomically checks whether <paramref name="replayKey"/> has already been observed and records it until <paramref name="expiresAtUtc"/> if unseen.
    /// </summary>
    XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc);
}

/// <summary>
/// Thread-safe, bounded, expiry-aware in-memory <see cref="IXmlReplayCache"/>.
/// Evicts expired entries before enforcing <see cref="MaxEntries"/>; if still at capacity, returns <see cref="XmlReplayCheckResult.Unavailable"/> (fail closed).
/// </summary>
public sealed class BoundedMemoryReplayCache : IXmlReplayCache
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, DateTimeOffset> _entries;
    private readonly PriorityQueue<string, DateTimeOffset> _expiryQueue;

    /// <summary>Gets the maximum number of unexpired replay entries retained simultaneously.</summary>
    public int MaxEntries { get; }

    /// <summary>Gets the current number of tracked entries (for diagnostics).</summary>
    public int Count
    {
        get
        {
            using (_sync.EnterScope())
                return _entries.Count;
        }
    }

    /// <summary>Initializes a bounded in-memory replay cache.</summary>
    public BoundedMemoryReplayCache(int maxEntries = 65_536)
    {
        if (maxEntries <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "MaxEntries must be positive.");
        MaxEntries = maxEntries;
        int initialCapacity = Math.Min(maxEntries, 1024);
        _entries = new Dictionary<string, DateTimeOffset>(initialCapacity, StringComparer.Ordinal);
        _expiryQueue = new PriorityQueue<string, DateTimeOffset>(initialCapacity);
    }

    /// <inheritdoc />
    public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(replayKey);

        using (_sync.EnterScope())
        {
            if (_entries.TryGetValue(replayKey, out DateTimeOffset existingExpiry))
            {
                if (existingExpiry > nowUtc)
                    return XmlReplayCheckResult.Replayed;

                _entries.Remove(replayKey);
            }

            if (_entries.Count >= MaxEntries)
            {
                // O(1) fast-fail when the earliest expiry in the min-heap is still unexpired.
                if (!_expiryQueue.TryPeek(out _, out DateTimeOffset earliest) || earliest > nowUtc)
                    return XmlReplayCheckResult.Unavailable;

                EvictExpiredLocked(nowUtc);
                if (_entries.Count >= MaxEntries)
                    return XmlReplayCheckResult.Unavailable;
            }

            _entries[replayKey] = expiresAtUtc;
            _expiryQueue.Enqueue(replayKey, expiresAtUtc);
            if (_expiryQueue.Count > Math.Max((long)MaxEntries * 2L, 64L))
                RebuildExpiryQueueLocked();
            return XmlReplayCheckResult.Accepted;
        }
    }

    private void EvictExpiredLocked(DateTimeOffset nowUtc)
    {
        while (_expiryQueue.TryPeek(out string? key, out DateTimeOffset queuedExpiry) && queuedExpiry <= nowUtc)
        {
            _expiryQueue.Dequeue();
            if (_entries.TryGetValue(key, out DateTimeOffset currentExpiry) &&
                currentExpiry <= nowUtc &&
                currentExpiry == queuedExpiry)
            {
                _entries.Remove(key);
            }
        }
    }

    private void RebuildExpiryQueueLocked()
    {
        _expiryQueue.Clear();
        foreach (KeyValuePair<string, DateTimeOffset> kvp in _entries)
            _expiryQueue.Enqueue(kvp.Key, kvp.Value);
    }

    internal static string ComputeHashedKey(string scope, string identifier)
    {
        int scopeMax = Encoding.UTF8.GetMaxByteCount(scope.Length);
        int idMax = Encoding.UTF8.GetMaxByteCount(identifier.Length);
        int maxTotal = checked(scopeMax + 1 + idMax);
        byte[]? rented = maxTotal > 512 ? ArrayPool<byte>.Shared.Rent(maxTotal) : null;
        StackBuffer512<byte> bufStorage = default;
        Span<byte> buf = rented is not null ? rented.AsSpan(0, maxTotal) : bufStorage.AsSpan();
        int written = 0;
        try
        {
            int scopeLen = Encoding.UTF8.GetBytes(scope, buf);
            buf[scopeLen] = 0;
            written = scopeLen + 1;
            int idLen = Encoding.UTF8.GetBytes(identifier, buf[written..]);
            written += idLen;
            StackBuffer32<byte> hashStorage = default;
            Span<byte> hash = hashStorage.AsSpan(SHA256.HashSizeInBytes);
            SHA256.HashData(buf[..written], hash);
            return Convert.ToHexStringLower(hash);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            else
                CryptographicOperations.ZeroMemory(buf[..written]);
        }
    }
}
