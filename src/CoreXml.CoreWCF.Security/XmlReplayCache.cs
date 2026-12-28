using CoreXml.Cryptography;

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

    /// <summary>
    /// Atomically checks whether <paramref name="replayKey"/> has already been observed and records it until <paramref name="expiresAtUtc"/> if unseen without blocking.
    /// </summary>
    ValueTask<XmlReplayCheckResult> CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(CheckAndRecord(replayKey, expiresAtUtc, nowUtc));
    }
}

/// <summary>
/// Bridges a unified <see cref="IXmlAsyncReplayCache"/> (such as a distributed Redis/SQL cache or shared <see cref="BoundedXmlReplayCache"/>)
/// into <see cref="IXmlReplayCache"/> without sync-over-async blocking.
/// </summary>
public sealed class AsyncXmlReplayCacheAdapter : IXmlReplayCache, IXmlAsyncReplayCache
{
    private readonly IXmlAsyncReplayCache _inner;

    /// <summary>Initializes a new <see cref="AsyncXmlReplayCacheAdapter"/>.</summary>
    public AsyncXmlReplayCacheAdapter(IXmlAsyncReplayCache innerCache)
    {
        ArgumentNullException.ThrowIfNull(innerCache);
        _inner = innerCache;
    }

    /// <inheritdoc />
    public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        if (!TryCheckAndRecord(replayKey, expiresAtUtc, nowUtc, out XmlReplayCheckResult result))
            throw new InvalidOperationException("The configured IXmlAsyncReplayCache requires asynchronous execution; call ValidateAsync instead.");
        return result;
    }

    internal bool TryCheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc, out XmlReplayCheckResult result)
    {
        if (!_inner.TryCheckAndRecordSynchronously(replayKey, expiresAtUtc, nowUtc, out XmlReplayCheckOutcome outcome))
        {
            result = XmlReplayCheckResult.Unavailable;
            return false;
        }
        result = MapOutcome(outcome);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<XmlReplayCheckResult> CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        XmlReplayCheckOutcome outcome = await _inner.CheckAndRecordAsync(replayKey, expiresAtUtc, nowUtc, cancellationToken).ConfigureAwait(false);
        return MapOutcome(outcome);
    }

    ValueTask<XmlReplayCheckOutcome> IXmlAsyncReplayCache.CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        _inner.CheckAndRecordAsync(replayKey, expiresAtUtc, nowUtc, cancellationToken);

    bool IXmlAsyncReplayCache.TryCheckAndRecordSynchronously(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        out XmlReplayCheckOutcome outcome) =>
        _inner.TryCheckAndRecordSynchronously(replayKey, expiresAtUtc, nowUtc, out outcome);

    internal static XmlReplayCheckResult MapOutcome(XmlReplayCheckOutcome outcome) => outcome switch
    {
        XmlReplayCheckOutcome.Accepted => XmlReplayCheckResult.Accepted,
        XmlReplayCheckOutcome.Replayed => XmlReplayCheckResult.Replayed,
        _ => XmlReplayCheckResult.Unavailable,
    };
}

/// <summary>
/// Thread-safe, bounded, expiry-aware in-memory <see cref="IXmlReplayCache"/>.
/// Evicts expired entries before enforcing <see cref="MaxEntries"/>; if still at capacity, returns <see cref="XmlReplayCheckResult.Unavailable"/> (fail closed).
/// </summary>
public sealed class BoundedMemoryReplayCache : IXmlReplayCache, IXmlAsyncReplayCache
{
    private readonly BoundedXmlReplayCache _inner;

    /// <summary>Gets the maximum number of unexpired replay entries retained simultaneously.</summary>
    public int MaxEntries => _inner.MaxEntries;

    /// <summary>Gets the current number of tracked entries (for diagnostics).</summary>
    public int Count => _inner.Count;

    /// <summary>Initializes a bounded in-memory replay cache.</summary>
    public BoundedMemoryReplayCache(int maxEntries = 65_536)
    {
        _inner = new BoundedXmlReplayCache(maxEntries);
    }

    /// <inheritdoc />
    public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        AsyncXmlReplayCacheAdapter.MapOutcome(_inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc));

    /// <inheritdoc />
    public ValueTask<XmlReplayCheckResult> CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(CheckAndRecord(replayKey, expiresAtUtc, nowUtc));
    }

    ValueTask<XmlReplayCheckOutcome> IXmlAsyncReplayCache.CheckAndRecordAsync(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        _inner.CheckAndRecordAsync(replayKey, expiresAtUtc, nowUtc, cancellationToken);

    bool IXmlAsyncReplayCache.TryCheckAndRecordSynchronously(
        string replayKey,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        out XmlReplayCheckOutcome outcome) =>
        _inner.TryCheckAndRecordSynchronously(replayKey, expiresAtUtc, nowUtc, out outcome);

    internal static string ComputeHashedKey(string scope, string identifier) =>
        BoundedXmlReplayCache.ComputeHashedKey(scope, identifier);
}
