using System.Globalization;

namespace CoreXml.Cryptography;

/// <summary>Immutable bounded resource limits enforced before large allocations or cryptographic operations.</summary>
public sealed record XmlSecurityLimits
{
    /// <summary>Gets the default conservative limits suitable for bounded XML security payloads.</summary>
    public static XmlSecurityLimits Default { get; } = new();

    private readonly int _maxInputBytes = 1 * 1024 * 1024;
    private readonly int _maxDecodedCharacters = 1 * 1024 * 1024;
    private readonly int _maxDepth = 64;
    private readonly int _maxAttributesPerElement = 64;
    private readonly int _maxNamespaceBindings = 64;
    private readonly int _maxIdsInDocument = 256;
    private readonly int _maxReferences = 8;
    private readonly int _maxTransformsPerReference = 4;
    private readonly int _maxCertificatesInKeyInfo = 4;
    private readonly int _maxKeyInfoCertificates = 16;
    private readonly int _maxDecodedBase64Bytes = 256 * 1024;
    private readonly int _maxEncryptedNodes = 8;
    private readonly int _maxExpandedCanonicalBytes = 2 * 1024 * 1024;
    private readonly long _maxAggregateWorkUnits = 500_000;
    private readonly int _maxCandidateVerificationAttempts = 16;

    /// <summary>Gets the maximum permitted input byte length (default 1 MiB).</summary>
    public int MaxInputBytes
    {
        get => _maxInputBytes;
        init => _maxInputBytes = RequirePositive(value, nameof(MaxInputBytes));
    }

    /// <summary>Gets the maximum permitted decoded XML character count across text, attributes, comments, and PIs (default 1,048,576).</summary>
    public int MaxDecodedCharacters
    {
        get => _maxDecodedCharacters;
        init => _maxDecodedCharacters = RequirePositive(value, nameof(MaxDecodedCharacters));
    }

    /// <summary>Gets the maximum permitted element nesting depth (1..1024, default 64).</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init => _maxDepth = RequireInRange(value, 1, 1024, nameof(MaxDepth));
    }

    /// <summary>Gets the maximum permitted attributes per element (default 64).</summary>
    public int MaxAttributesPerElement
    {
        get => _maxAttributesPerElement;
        init => _maxAttributesPerElement = RequirePositive(value, nameof(MaxAttributesPerElement));
    }

    /// <summary>Gets the maximum permitted active namespace declarations in scope (1..1024, default 64).</summary>
    public int MaxNamespaceBindings
    {
        get => _maxNamespaceBindings;
        init => _maxNamespaceBindings = RequireInRange(value, 1, 1024, nameof(MaxNamespaceBindings));
    }

    /// <summary>Gets the maximum permitted profile-recognized ID attributes in a single document (default 256).</summary>
    public int MaxIdsInDocument
    {
        get => _maxIdsInDocument;
        init => _maxIdsInDocument = RequirePositive(value, nameof(MaxIdsInDocument));
    }

    /// <summary>Gets the maximum permitted <c>ds:Reference</c> elements (default 8).</summary>
    public int MaxReferences
    {
        get => _maxReferences;
        init => _maxReferences = RequirePositive(value, nameof(MaxReferences));
    }

    /// <summary>Gets the maximum permitted <c>ds:Transform</c> elements per reference (default 4).</summary>
    public int MaxTransformsPerReference
    {
        get => _maxTransformsPerReference;
        init => _maxTransformsPerReference = RequirePositive(value, nameof(MaxTransformsPerReference));
    }

    /// <summary>Gets the maximum permitted <c>ds:X509Certificate</c> elements in <c>ds:KeyInfo</c> (default 4).</summary>
    public int MaxCertificatesInKeyInfo
    {
        get => _maxCertificatesInKeyInfo;
        init => _maxCertificatesInKeyInfo = RequirePositive(value, nameof(MaxCertificatesInKeyInfo));
    }

    /// <summary>Gets the maximum permitted <c>ds:X509Certificate</c> chain certificates emitted or extracted in <c>ds:KeyInfo</c> (default 16).</summary>
    public int MaxKeyInfoCertificates
    {
        get => _maxKeyInfoCertificates;
        init => _maxKeyInfoCertificates = RequirePositive(value, nameof(MaxKeyInfoCertificates));
    }

    /// <summary>Gets the maximum permitted aggregate decoded Base64 bytes in signature/certificate/cipher elements (default 256 KiB).</summary>
    public int MaxDecodedBase64Bytes
    {
        get => _maxDecodedBase64Bytes;
        init => _maxDecodedBase64Bytes = RequirePositive(value, nameof(MaxDecodedBase64Bytes));
    }

    /// <summary>Gets the maximum permitted <c>xenc:EncryptedData</c> / <c>xenc:EncryptedKey</c> nodes (default 8).</summary>
    public int MaxEncryptedNodes
    {
        get => _maxEncryptedNodes;
        init => _maxEncryptedNodes = RequirePositive(value, nameof(MaxEncryptedNodes));
    }

    /// <summary>Gets the maximum permitted expanded canonical UTF-8 byte output (default 2 MiB).</summary>
    public int MaxExpandedCanonicalBytes
    {
        get => _maxExpandedCanonicalBytes;
        init => _maxExpandedCanonicalBytes = RequirePositive(value, nameof(MaxExpandedCanonicalBytes));
    }

    /// <summary>Gets the maximum aggregate work budget across token visits, attribute checks, namespace bindings, and cryptographic elements (default 500,000).</summary>
    public long MaxAggregateWorkUnits
    {
        get => _maxAggregateWorkUnits;
        init => _maxAggregateWorkUnits = RequirePositive(value, nameof(MaxAggregateWorkUnits));
    }

    /// <summary>Gets the maximum permitted candidate public-key signature verification attempts when verifying a signature (1..256, default 16).</summary>
    public int MaxCandidateVerificationAttempts
    {
        get => _maxCandidateVerificationAttempts;
        init => _maxCandidateVerificationAttempts = RequireInRange(value, 1, 256, nameof(MaxCandidateVerificationAttempts));
    }

    private static int RequireInRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(name, string.Create(CultureInfo.InvariantCulture, $"Resource limit must be between {min} and {max}."));
        return value;
    }

    private static int RequirePositive(int value, string name)
    {
        if (value <= 0)
            throw new ArgumentOutOfRangeException(name, "Resource limit must be greater than zero.");
        return value;
    }

    private static long RequirePositive(long value, string name)
    {
        if (value <= 0)
            throw new ArgumentOutOfRangeException(name, "Resource limit must be greater than zero.");
        return value;
    }
}

/// <summary>Bounded concurrent admission controller for XML security operations.</summary>
public sealed class XmlSecurityAdmissionGate : IDisposable
{
    private static readonly TimeSpan MaxWaitTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _semaphore;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly int _maxConcurrency;
    private int _activeHolders; // Active waiters + held leases
    private bool _disposed;
    private bool _resourcesDisposed;

    /// <summary>Gets the configured maximum number of concurrent security operations.</summary>
    public int MaxConcurrency => _maxConcurrency;

    /// <summary>Gets the number of currently available admission slots.</summary>
    public int AvailableSlots
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _semaphore.CurrentCount;
            }
        }
    }

    /// <summary>Initializes a new bounded concurrent admission gate.</summary>
    public XmlSecurityAdmissionGate(int maxConcurrency)
    {
        if (maxConcurrency <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Maximum concurrency must be greater than zero.");
        _maxConcurrency = maxConcurrency;
        _semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    /// <summary>Immediately acquires an admission lease or fails closed with <see cref="XmlSecurityFailureKind.ConcurrencyLimitExceeded"/>.</summary>
    public XmlSecurityAdmissionLease AcquireImmediate()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
#pragma warning disable MA0040 // Non-blocking 0 ms try-acquire under _sync lock immediately after ObjectDisposedException.ThrowIf(_disposed, this).
            if (!_semaphore.Wait(0))
#pragma warning restore MA0040
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_SEC_CONCURRENCY_LIMIT");
            _activeHolders++;
            return new XmlSecurityAdmissionLease(this);
        }
    }

    /// <summary>Acquires an admission lease asynchronously, waiting up to <paramref name="timeout"/> before failing closed.</summary>
    public async ValueTask<XmlSecurityAdmissionLease> AcquireAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout != Timeout.InfiniteTimeSpan && (timeout < TimeSpan.Zero || timeout > MaxWaitTimeout))
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be InfiniteTimeSpan or between TimeSpan.Zero and int.MaxValue milliseconds.");

        CancellationToken disposeToken;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeHolders++;
            disposeToken = _disposeCts.Token;
        }

        bool leaseHandedOut = false;
        bool slotAcquired = false;
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeToken);
            try
            {
                slotAcquired = await _semaphore.WaitAsync(timeout, linked.Token).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            catch (OperationCanceledException ex) when (disposeToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new ObjectDisposedException("The admission gate has been disposed.", ex);
            }

            if (!slotAcquired)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_SEC_CONCURRENCY_LIMIT");

            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                leaseHandedOut = true;
                return new XmlSecurityAdmissionLease(this);
            }
        }
        finally
        {
            if (!leaseHandedOut)
            {
                ReleaseHolder(releaseSlot: slotAcquired);
            }
        }
    }

    internal void ReleaseLease() => ReleaseHolder(releaseSlot: true);

    private void ReleaseHolder(bool releaseSlot)
    {
        bool shouldDisposeResources = false;
        lock (_sync)
        {
            if (releaseSlot && !_resourcesDisposed)
                _semaphore.Release();
            _activeHolders--;
            if (_disposed && _activeHolders == 0 && !_resourcesDisposed)
            {
                _resourcesDisposed = true;
                shouldDisposeResources = true;
            }
        }

        if (shouldDisposeResources)
        {
            try
            {
                _semaphore.Dispose();
            }
            finally
            {
                _disposeCts.Dispose();
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        bool shouldCancel;
        bool shouldDisposeResources = false;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            shouldCancel = true;
            if (_activeHolders == 0 && !_resourcesDisposed)
            {
                _resourcesDisposed = true;
                shouldDisposeResources = true;
            }
        }

        if (shouldCancel)
        {
            try { _disposeCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        if (shouldDisposeResources)
        {
            try
            {
                _semaphore.Dispose();
            }
            finally
            {
                _disposeCts.Dispose();
            }
        }
    }
}

/// <summary>Represents a held admission slot from an <see cref="XmlSecurityAdmissionGate"/>.</summary>
public sealed class XmlSecurityAdmissionLease : IDisposable
{
    private XmlSecurityAdmissionGate? _gate;

    internal XmlSecurityAdmissionLease(XmlSecurityAdmissionGate gate) => _gate = gate;

    /// <inheritdoc/>
    public void Dispose()
    {
        XmlSecurityAdmissionGate? gate = Interlocked.Exchange(ref _gate, null);
        gate?.ReleaseLease();
    }
}
