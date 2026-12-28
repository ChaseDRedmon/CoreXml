using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>Outcome of an atomic replay cache admission check.</summary>
public enum XmlReplayCheckOutcome
{
    /// <summary>The token identifier was not previously seen and has been atomically recorded until expiration.</summary>
    Accepted = 1,

    /// <summary>The token identifier was already recorded and is still within its replay protection window.</summary>
    Replayed = 2,

    /// <summary>The replay cache is saturated or unavailable; callers must fail closed.</summary>
    Unavailable = 3,
}

/// <summary>
/// Unified async-capable, expiry-aware replay cache contract for XML, SAML 2.0, AS4, and WS-Security replay prevention.
/// Implementations must be thread-safe and fail closed (<see cref="XmlReplayCheckOutcome.Unavailable"/>) when backing storage cannot enforce uniqueness.
/// </summary>
public interface IXmlAsyncReplayCache
{
    /// <summary>
    /// Atomically checks whether <paramref name="replayKey"/> has already been observed and records it until <paramref name="expiresAtUtc"/> if unseen.
    /// </summary>
    ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to execute the replay check synchronously without blocking.
    /// Returns <see langword="false"/> for asynchronous-only backends (such as distributed Redis/SQL caches).
    /// </summary>
    bool TryCheckAndRecordSynchronously(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        out XmlReplayCheckOutcome outcome)
    {
        outcome = XmlReplayCheckOutcome.Unavailable;
        return false;
    }
}

/// <summary>
/// Thread-safe, bounded, expiry-aware in-memory <see cref="IXmlAsyncReplayCache"/>.
/// Evicts expired entries before enforcing <see cref="MaxEntries"/>; if still at capacity, returns <see cref="XmlReplayCheckOutcome.Unavailable"/> (fail closed).
/// </summary>
public sealed class BoundedXmlReplayCache : IXmlAsyncReplayCache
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
    public BoundedXmlReplayCache(int maxEntries = 65_536)
    {
        if (maxEntries <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "MaxEntries must be positive.");
        MaxEntries = maxEntries;
        int initialCapacity = Math.Min(maxEntries, 1024);
        _entries = new Dictionary<string, DateTimeOffset>(initialCapacity, StringComparer.Ordinal);
        _expiryQueue = new PriorityQueue<string, DateTimeOffset>(initialCapacity);
    }

    /// <summary>
    /// Atomically checks whether <paramref name="replayKey"/> has already been observed and records it until <paramref name="expiresAtUtc"/> if unseen.
    /// </summary>
    public XmlReplayCheckOutcome CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(replayKey);

        using (_sync.EnterScope())
        {
            if (_entries.TryGetValue(replayKey, out DateTimeOffset existingExpiry))
            {
                if (existingExpiry > nowUtc)
                    return XmlReplayCheckOutcome.Replayed;

                _entries.Remove(replayKey);
            }

            if (_entries.Count >= MaxEntries)
            {
                // O(1) fast-fail when the earliest expiry in the min-heap is still unexpired.
                if (!_expiryQueue.TryPeek(out _, out DateTimeOffset earliest) || earliest > nowUtc)
                    return XmlReplayCheckOutcome.Unavailable;

                EvictExpiredLocked(nowUtc);
                if (_entries.Count >= MaxEntries)
                    return XmlReplayCheckOutcome.Unavailable;
            }

            _entries[replayKey] = expiresAtUtc;
            _expiryQueue.Enqueue(replayKey, expiresAtUtc);
            if (_expiryQueue.Count > Math.Max(MaxEntries * 2L, 64L))
                RebuildExpiryQueueLocked();
            return XmlReplayCheckOutcome.Accepted;
        }
    }

    /// <inheritdoc />
    public ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(CheckAndRecord(replayKey, expiresAtUtc, nowUtc));
    }

    /// <inheritdoc />
    public bool TryCheckAndRecordSynchronously(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        out XmlReplayCheckOutcome outcome)
    {
        outcome = CheckAndRecord(replayKey, expiresAtUtc, nowUtc);
        return true;
    }

    /// <summary>
    /// Computes a deterministic, scope-isolated lowercase hexadecimal SHA-256 digest of <paramref name="scope"/> and <paramref name="identifier"/>
    /// so raw assertion or message identifiers are never retained in replay caches.
    /// </summary>
    public static string ComputeHashedKey(string scope, string identifier)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(identifier);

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
}
