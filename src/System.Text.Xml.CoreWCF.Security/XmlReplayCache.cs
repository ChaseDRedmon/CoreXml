using System.Security.Cryptography;
using System.Text;

namespace System.Text.Xml.CoreWCF.Security;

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
    private readonly List<string> _evictScratch = [];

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
        _entries = new Dictionary<string, DateTimeOffset>(Math.Min(maxEntries, 1024), StringComparer.Ordinal);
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
                EvictExpiredLocked(nowUtc);
                if (_entries.Count >= MaxEntries)
                    return XmlReplayCheckResult.Unavailable;
            }

            _entries[replayKey] = expiresAtUtc;
            return XmlReplayCheckResult.Accepted;
        }
    }

    private void EvictExpiredLocked(DateTimeOffset nowUtc)
    {
        _evictScratch.Clear();
        foreach (KeyValuePair<string, DateTimeOffset> kvp in _entries)
        {
            if (kvp.Value <= nowUtc)
                _evictScratch.Add(kvp.Key);
        }

        for (int i = 0; i < _evictScratch.Count; i++)
            _entries.Remove(_evictScratch[i]);
        _evictScratch.Clear();
    }

    internal static string ComputeHashedKey(string scope, string identifier)
    {
        byte[] input = Encoding.UTF8.GetBytes(string.Concat(scope, "\0", identifier));
        try
        {
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(input, hash);
            return Convert.ToHexStringLower(hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }
    }
}
