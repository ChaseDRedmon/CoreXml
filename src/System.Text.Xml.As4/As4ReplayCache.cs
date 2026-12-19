namespace System.Text.Xml.As4;

/// <summary>
/// Bounded replay-detection hook invoked only after AS4 signature verification succeeds.
/// </summary>
public interface IAs4ReplayCache
{
    /// <summary>
    /// Attempts to record <paramref name="messageId"/> until <paramref name="expiresAtUtc"/>.
    /// Returns <see langword="true"/> when accepted (first sighting); <see langword="false"/> on replay or cache saturation.
    /// </summary>
    bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc);
}

/// <summary>
/// Thread-safe bounded in-memory <see cref="IAs4ReplayCache"/> that evicts expired entries before rejecting on capacity.
/// </summary>
public sealed class BoundedAs4ReplayCache : IAs4ReplayCache
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, DateTimeOffset> _entries;
    private readonly Queue<(string MessageId, DateTimeOffset ExpiresAtUtc)> _expiryQueue;
    private readonly TimeProvider _timeProvider;

    /// <summary>Gets the maximum number of active message IDs tracked by this cache.</summary>
    public int MaxEntries { get; }

    /// <summary>Gets the current number of tracked message IDs.</summary>
    public int Count
    {
        get
        {
            using (_sync.EnterScope())
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Initializes a new <see cref="BoundedAs4ReplayCache"/>.</summary>
    public BoundedAs4ReplayCache(int maxEntries = 10_000, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        MaxEntries = maxEntries;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entries = new Dictionary<string, DateTimeOffset>(Math.Min(maxEntries, 256), StringComparer.Ordinal);
        _expiryQueue = new Queue<(string, DateTimeOffset)>(Math.Min(maxEntries, 256));
    }

    /// <inheritdoc />
    public bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset effectiveExpiry = expiresAtUtc > now ? expiresAtUtc : now.AddMinutes(5);

        using (_sync.EnterScope())
        {
            PurgeExpired(now);

            if (_entries.ContainsKey(messageId))
                return false;

            if (_entries.Count >= MaxEntries)
                return false;

            _entries.Add(messageId, effectiveExpiry);
            _expiryQueue.Enqueue((messageId, effectiveExpiry));
            return true;
        }
    }

    private void PurgeExpired(DateTimeOffset now)
    {
        while (_expiryQueue.Count > 0)
        {
            (string id, DateTimeOffset exp) = _expiryQueue.Peek();
            if (exp > now)
                break;

            _expiryQueue.Dequeue();
            if (_entries.TryGetValue(id, out DateTimeOffset recorded) && recorded <= now)
                _entries.Remove(id);
        }
    }
}
