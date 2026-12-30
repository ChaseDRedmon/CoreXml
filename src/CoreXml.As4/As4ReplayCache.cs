using CoreXml.Cryptography;

namespace CoreXml.As4;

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

    /// <summary>
    /// Asynchronously attempts to record <paramref name="messageId"/> until <paramref name="expiresAtUtc"/> without blocking.
    /// Returns <see langword="true"/> when accepted (first sighting); <see langword="false"/> on replay or cache saturation.
    /// </summary>
    ValueTask<bool> TryAcceptAsync(
        string messageId,
        DateTimeOffset timestampUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TryAccept(messageId, timestampUtc, expiresAtUtc));
    }
}

/// <summary>
/// Bridges a unified <see cref="IXmlAsyncReplayCache"/> into <see cref="IAs4ReplayCache"/> without sync-over-async blocking.
/// </summary>
public sealed class AsyncAs4ReplayCacheAdapter : IAs4ReplayCache
{
    private readonly IXmlAsyncReplayCache _inner;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new <see cref="AsyncAs4ReplayCacheAdapter"/>.</summary>
    public AsyncAs4ReplayCacheAdapter(IXmlAsyncReplayCache innerCache, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(innerCache);
        _inner = innerCache;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal static DateTimeOffset ResolveEffectiveExpiry(DateTimeOffset expiresAtUtc, DateTimeOffset now)
    {
        if (expiresAtUtc > now)
            return expiresAtUtc;
        TimeSpan fallback = TimeSpan.FromMinutes(5);
        return DateTimeOffset.MaxValue - now <= fallback ? DateTimeOffset.MaxValue : now + fallback;
    }

    /// <inheritdoc />
    public bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset effectiveExpiry = ResolveEffectiveExpiry(expiresAtUtc, now);
        string keyHash = BoundedXmlReplayCache.ComputeHashedKey("as4", messageId);
        if (!_inner.TryCheckAndRecordSynchronously(keyHash, effectiveExpiry, now, out XmlReplayCheckOutcome outcome))
            throw new InvalidOperationException("The configured IXmlAsyncReplayCache requires asynchronous execution; use As4MessageValidator.ValidateAsync instead.");
        return outcome == XmlReplayCheckOutcome.Accepted;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryAcceptAsync(
        string messageId,
        DateTimeOffset timestampUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset effectiveExpiry = ResolveEffectiveExpiry(expiresAtUtc, now);
        string keyHash = BoundedXmlReplayCache.ComputeHashedKey("as4", messageId);
        XmlReplayCheckOutcome outcome = await _inner.CheckAndRecordAsync(keyHash, effectiveExpiry, now, cancellationToken).ConfigureAwait(false);
        return outcome == XmlReplayCheckOutcome.Accepted;
    }
}

/// <summary>
/// Thread-safe bounded in-memory <see cref="IAs4ReplayCache"/> that hashes message identifiers via
/// <see cref="BoundedXmlReplayCache"/> and evicts expired entries before rejecting on capacity.
/// </summary>
public sealed class BoundedAs4ReplayCache : IAs4ReplayCache
{
    private readonly BoundedXmlReplayCache _inner;
    private readonly TimeProvider _timeProvider;

    /// <summary>Gets the maximum number of active message IDs tracked by this cache.</summary>
    public int MaxEntries => _inner.MaxEntries;

    /// <summary>Gets the current number of tracked message IDs.</summary>
    public int Count => _inner.Count;

    /// <summary>Initializes a new <see cref="BoundedAs4ReplayCache"/>.</summary>
    public BoundedAs4ReplayCache(int maxEntries = 10_000, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        _inner = new BoundedXmlReplayCache(maxEntries);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset effectiveExpiry = AsyncAs4ReplayCacheAdapter.ResolveEffectiveExpiry(expiresAtUtc, now);
        string keyHash = BoundedXmlReplayCache.ComputeHashedKey("as4", messageId);
        return _inner.CheckAndRecord(keyHash, effectiveExpiry, now) == XmlReplayCheckOutcome.Accepted;
    }

    /// <inheritdoc />
    public ValueTask<bool> TryAcceptAsync(
        string messageId,
        DateTimeOffset timestampUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TryAccept(messageId, timestampUtc, expiresAtUtc));
    }
}
