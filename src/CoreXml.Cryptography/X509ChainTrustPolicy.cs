using System.Collections.Immutable;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

/// <summary>Configuration for <see cref="X509ChainTrustPolicy"/>.</summary>
public sealed class X509ChainTrustPolicyOptions
{
    /// <summary>Gets or initializes explicit caller-trusted root CA certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> TrustedRootCertificates { get; init; } = [];

    /// <summary>Gets or initializes additional intermediate CA certificates used during chain building (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> IntermediateCertificates { get; init; } = [];

    /// <summary>Gets or initializes optional pre-known leaf signer certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> KnownSignerCertificates { get; init; } = [];

    /// <summary>
    /// Gets or initializes whether to trust the operating system root store instead of <see cref="X509ChainTrustMode.CustomRootTrust"/>.
    /// Defaults to <see langword="false"/> so arbitrary OS roots are never implicitly trusted.
    /// </summary>
    public bool UseSystemRootTrust { get; init; }

    /// <summary>Gets or initializes the revocation checking mode (default: <see cref="X509RevocationMode.Online"/>, fail-closed).</summary>
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.Online;

    /// <summary>Gets or initializes which certificates in the chain are checked for revocation (default: <see cref="X509RevocationFlag.ExcludeRoot"/>).</summary>
    public X509RevocationFlag RevocationFlag { get; init; } = X509RevocationFlag.ExcludeRoot;

    /// <summary>Gets or initializes the timeout for online CRL/OCSP retrieval (default: 15 seconds, max: 2 minutes).</summary>
    public TimeSpan UrlRetrievalTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Gets or initializes whether AIA intermediate certificate downloads are disabled (default: <see langword="true"/>).</summary>
    public bool DisableCertificateDownloads { get; init; } = true;

    /// <summary>
    /// Gets or initializes caller-supplied DER-encoded X.509 CRLs validated offline when <see cref="RevocationMode"/>
    /// is <see cref="X509RevocationMode.Offline"/>. Defensively copied on policy construction.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> OfflineCrls { get; init; } = [];

    /// <summary>Gets or initializes required Extended Key Usage (EKU) OIDs that must all be present on the signer certificate.</summary>
    public IReadOnlyList<string> RequiredExtendedKeyUsageOids { get; init; } = [];

    /// <summary>Gets or initializes whether the <see cref="X509KeyUsageFlags.DigitalSignature"/> key usage extension is required (default: <see langword="true"/>).</summary>
    public bool RequireDigitalSignatureKeyUsage { get; init; } = true;

    /// <summary>Gets or initializes an optional ordinal allowlist of exact X.509 subject distinguished names.</summary>
    public IReadOnlyList<string> AllowedSubjectNames { get; init; } = [];

    /// <summary>Gets or initializes an optional case-insensitive allowlist of SAN DNS names.</summary>
    public IReadOnlyList<string> AllowedDnsNames { get; init; } = [];

    /// <summary>Gets or initializes an optional ordinal allowlist of SAN URI names.</summary>
    public IReadOnlyList<string> AllowedUriNames { get; init; } = [];

    /// <summary>Gets or initializes the time source used for chain and CRL validity evaluation (default: <see cref="TimeProvider.System"/>).</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes allowed clock skew for certificate and CRL validity checks (default: <see cref="TimeSpan.Zero"/>).</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.Zero;

    /// <summary>Gets or initializes whether validity windows are enforced across the chain (default: <see langword="true"/>).</summary>
    public bool EnforceValidityWindow { get; init; } = true;

    /// <summary>Gets or initializes the maximum number of untrusted-hint leaf certificates cached after passing the local anchor gate (default: 64).</summary>
    public int MaxCachedLeafCertificates { get; init; } = 64;

    /// <summary>Gets or initializes the maximum DER byte length permitted when parsing an untrusted <c>ds:KeyInfo</c> certificate hint (default: 16,384).</summary>
    public int MaxCertificateDerBytes { get; init; } = 16_384;
}

/// <summary>
/// Fail-closed X.509 certificate chain trust policy defaulting to <see cref="X509ChainTrustMode.CustomRootTrust"/>
/// with strict CRL/OCSP revocation enforcement, anti-SSRF local anchor gating, EKU/KeyUsage/subject/SAN checks,
/// and <see cref="XmlKeyConstraintPolicy"/> enforcement.
/// </summary>
public sealed class X509ChainTrustPolicy : IXmlSignerTrustPolicy, IAsyncXmlSignerTrustPolicy, IDisposable
{
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromHours(24);
    private static readonly TimeSpan MaxUrlRetrievalTimeout = TimeSpan.FromMinutes(2);
    private static readonly Asn1Tag SanUriTag = new(TagClass.ContextSpecific, 6, isConstructed: false);

    private readonly ImmutableArray<X509Certificate2> _trustedRoots;
    private readonly ImmutableArray<X509Certificate2> _intermediates;
    private readonly ImmutableArray<X509Certificate2> _knownSigners;
    private readonly ImmutableArray<KnownSignerEntry> _knownSignerEntries;
    private readonly ImmutableArray<X509OfflineCrlValidator.ParsedOfflineCrl> _parsedOfflineCrls;
    private readonly ImmutableArray<string> _requiredEkuOids;
    private readonly ImmutableArray<string> _allowedSubjectNames;
    private readonly ImmutableArray<string> _allowedDnsNames;
    private readonly ImmutableArray<string> _allowedUriNames;
    private readonly bool _useSystemRootTrust;
    private readonly X509RevocationMode _revocationMode;
    private readonly X509RevocationFlag _revocationFlag;
    private readonly TimeSpan _urlRetrievalTimeout;
    private readonly bool _disableCertificateDownloads;
    private readonly bool _requireDigitalSignatureKeyUsage;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _clockSkew;
    private readonly bool _enforceValidityWindow;
    private readonly int _maxCachedLeafCertificates;
    private readonly int _maxCertificateDerBytes;

    private readonly Lock _cacheLock = new();
    private readonly Dictionary<Thumbprint256, LeafCacheEntry> _leafCache;
    private readonly LinkedList<Thumbprint256> _leafCacheOrder = [];
    private int _leafCacheCount;
    private bool _disposed;

    /// <summary>Gets the configured trusted root CA certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> TrustedRootCertificates => _trustedRoots;

    /// <summary>Gets the configured intermediate CA certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> IntermediateCertificates => _intermediates;

    /// <summary>Gets the configured revocation checking mode.</summary>
    public X509RevocationMode RevocationMode => _revocationMode;

    /// <summary>Gets the configured revocation flag controlling which chain elements are checked.</summary>
    public X509RevocationFlag RevocationFlag => _revocationFlag;

    /// <summary>Gets the bounded timeout for online CRL/OCSP retrieval.</summary>
    public TimeSpan UrlRetrievalTimeout => _urlRetrievalTimeout;

    /// <summary>Gets the configured clock skew tolerance.</summary>
    public TimeSpan ClockSkew => _clockSkew;

    /// <summary>Gets whether the operating system root store is trusted instead of explicit custom root anchors.</summary>
    public bool UseSystemRootTrust => _useSystemRootTrust;

    /// <summary>Initializes a new fail-closed <see cref="X509ChainTrustPolicy"/>.</summary>
    public X509ChainTrustPolicy(X509ChainTrustPolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > MaxClockSkew)
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between TimeSpan.Zero and 24 hours.");
        if (options.UrlRetrievalTimeout <= TimeSpan.Zero || options.UrlRetrievalTimeout > MaxUrlRetrievalTimeout)
            throw new ArgumentOutOfRangeException(nameof(options), "UrlRetrievalTimeout must be greater than zero and at most 2 minutes.");
        if (!Enum.IsDefined(options.RevocationMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid RevocationMode.");
        if (!Enum.IsDefined(options.RevocationFlag))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid RevocationFlag.");
        if (options.MaxCachedLeafCertificates is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCachedLeafCertificates must be between 1 and 4096.");
        if (options.MaxCertificateDerBytes is < 256 or > 65_536)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCertificateDerBytes must be between 256 and 65536.");

        _trustedRoots = CopyCertificates(options.TrustedRootCertificates, nameof(options.TrustedRootCertificates));
        if (!options.UseSystemRootTrust && _trustedRoots.IsEmpty)
            throw new ArgumentException("At least one trusted root certificate is required when UseSystemRootTrust is false.", nameof(options));

        _intermediates = CopyCertificates(options.IntermediateCertificates, nameof(options.IntermediateCertificates));
        _knownSigners = CopyCertificates(options.KnownSignerCertificates, nameof(options.KnownSignerCertificates));

        ImmutableArray<ReadOnlyMemory<byte>> copiedCrls = CopyCrls(options.OfflineCrls, nameof(options.OfflineCrls));
        _parsedOfflineCrls = X509OfflineCrlValidator.ParseCrls(copiedCrls);
        _requiredEkuOids = CopyNonEmptyStrings(options.RequiredExtendedKeyUsageOids, nameof(options.RequiredExtendedKeyUsageOids));
        _allowedSubjectNames = CopyNonEmptyStrings(options.AllowedSubjectNames, nameof(options.AllowedSubjectNames));
        _allowedDnsNames = CopyNonEmptyStrings(options.AllowedDnsNames, nameof(options.AllowedDnsNames));
        _allowedUriNames = CopyNonEmptyStrings(options.AllowedUriNames, nameof(options.AllowedUriNames));

        _useSystemRootTrust = options.UseSystemRootTrust;
        _revocationMode = options.RevocationMode;
        _revocationFlag = options.RevocationFlag;
        _urlRetrievalTimeout = options.UrlRetrievalTimeout;
        _disableCertificateDownloads = options.DisableCertificateDownloads;
        _requireDigitalSignatureKeyUsage = options.RequireDigitalSignatureKeyUsage;
        _timeProvider = options.TimeProvider;
        _clockSkew = options.ClockSkew;
        _enforceValidityWindow = options.EnforceValidityWindow;
        _maxCachedLeafCertificates = options.MaxCachedLeafCertificates;
        _maxCertificateDerBytes = options.MaxCertificateDerBytes;
        _leafCache = [with(Math.Min(_maxCachedLeafCertificates, 16))];

        var knownBuilder = ImmutableArray.CreateBuilder<KnownSignerEntry>(_knownSigners.Length);
        for (int i = 0; i < _knownSigners.Length; i++)
        {
            X509Certificate2 knownCert = _knownSigners[i];
            knownBuilder.Add(new KnownSignerEntry(knownCert, EvaluateLeafExtensionPolicy(knownCert)));
        }
        _knownSignerEntries = knownBuilder.MoveToImmutable();
    }

    /// <inheritdoc/>
    public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint)
    {
        ArgumentNullException.ThrowIfNull(untrustedHint);
        ThrowIfDisposed();

        if (untrustedHint.RawCertificateDer.IsEmpty)
        {
            using (_cacheLock.EnterScope())
            {
                ThrowIfDisposed();
                if (_leafCache.Count == 0)
                    return _knownSigners;

                var list = new List<X509Certificate2>(_knownSigners.Length + _leafCache.Count);
                for (int i = 0; i < _knownSigners.Length; i++)
                    list.Add(_knownSigners[i]);
                foreach (LeafCacheEntry cached in _leafCache.Values)
                {
                    if (cached.VerifiedByEvaluateSigner)
                        list.Add(cached.Certificate);
                }
                return list;
            }
        }

        ReadOnlySpan<byte> hintedDer = untrustedHint.RawCertificateDer.Span;
        if (hintedDer.Length > _maxCertificateDerBytes)
            return [];

        for (int i = 0; i < _knownSignerEntries.Length; i++)
        {
            if (CryptographicOperations.FixedTimeEquals(_knownSignerEntries[i].Certificate.RawDataMemory.Span, hintedDer))
                return _knownSignerEntries[i].SingleList;
        }

        Thumbprint256 thumbprint = Thumbprint256.Compute(hintedDer);
        using (_cacheLock.EnterScope())
        {
            ThrowIfDisposed();
            if (_leafCache.TryGetValue(thumbprint, out LeafCacheEntry? existing))
                return existing.SingleList;
        }

        X509Certificate2 parsed;
        try
        {
            parsed = X509CertificateLoader.LoadCertificate(hintedDer);
        }
        catch (CryptographicException)
        {
            return [];
        }

        // Local-only anchor gate: never perform network CRL/OCSP fetches or cache entries for untrusted roots.
        List<X509Certificate2>? untrustedIntermediates = LoadUntrustedIntermediates(
            untrustedHint.CertificateChainDer,
            startIndex: 1);
        LeafCacheEntry entry;
        try
        {
            if (!PassesLocalAnchorGate(parsed, out _, untrustedIntermediates))
            {
                parsed.Dispose();
                return [];
            }

            // Extract key and immutable extension metadata before acquiring _cacheLock or mutating eviction state
            // so any native extraction error disposes `parsed` cleanly without corrupting _leafCache/_leafCacheOrder.
            entry = new LeafCacheEntry(parsed, EvaluateLeafExtensionPolicy(parsed));
        }
        catch
        {
            parsed.Dispose();
            throw;
        }
        finally
        {
            DisposeCertificates(untrustedIntermediates);
        }

        using (_cacheLock.EnterScope())
        {
            if (_disposed)
            {
                parsed.Dispose();
                throw new ObjectDisposedException(nameof(X509ChainTrustPolicy));
            }

            if (_leafCache.TryGetValue(thumbprint, out LeafCacheEntry? raced))
            {
                parsed.Dispose();
                return raced.SingleList;
            }

            while (_leafCache.Count >= _maxCachedLeafCertificates && _leafCacheOrder.First is not null)
            {
                // Prefer evicting the oldest unverified entry before FIFO-evicting verified entries so empty-hint
                // thumbprint lookups stay stable while both _leafCache and _leafCacheOrder stay strictly bounded.
                LinkedListNode<Thumbprint256>? victimNode = null;
                for (LinkedListNode<Thumbprint256>? node = _leafCacheOrder.First; node is not null; node = node.Next)
                {
                    if (_leafCache.TryGetValue(node.Value, out LeafCacheEntry? candidate) && !candidate.VerifiedByEvaluateSigner)
                    {
                        victimNode = node;
                        break;
                    }
                }
                victimNode ??= _leafCacheOrder.First;
                _leafCacheOrder.Remove(victimNode);
                // Do not Dispose() evicted handles here so concurrent callers holding a reference never hit
                // ObjectDisposedException; SafeHandle finalization releases evicted entries once unreferenced.
                _leafCache.Remove(victimNode.Value);
            }

            _ = _leafCacheOrder.AddLast(thumbprint);
            _leafCache[thumbprint] = entry;
            Volatile.Write(ref _leafCacheCount, _leafCache.Count);
            return entry.SingleList;
        }
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
        XmlSignerHint untrustedHint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(untrustedHint);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ResolveCandidateCertificates(untrustedHint));
    }

    /// <inheritdoc/>
    public ValueTask<XmlTrustDecision> EvaluateSignerAsync(
        XmlSignerEvaluationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(EvaluateSigner(context));
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ThrowIfDisposed();

        X509Certificate2 verifiedCert = context.VerifiedCertificate;
        FindCachedSigner(verifiedCert, out KnownSignerEntry? knownEntry, out LeafCacheEntry? cachedLeaf);
        LeafExtensionPolicySnapshot? cachedLeafPolicy = knownEntry?.LeafPolicy ?? cachedLeaf?.LeafPolicy;

        XmlTrustDecision? chainFailure = ValidateCertificateChainAndConstraints(
            verifiedCert,
            skipLocalAnchorGate: cachedLeaf is not null,
            context.RequiredKeyUsage,
            cachedLeafPolicy,
            context.UntrustedIntermediateCertificatesDer);
        if (chainFailure is not null)
            return chainFailure;

        XmlTrustDecision? keyFailure = EvaluateKeyConstraintsCached(verifiedCert, context, knownEntry, cachedLeaf);
        if (keyFailure is not null)
            return keyFailure;

        if (cachedLeaf is not null)
            MarkLeafEntryVerified(cachedLeaf);

        return knownEntry?.GetOrCreateTrustedDecision()
            ?? cachedLeaf?.GetOrCreateTrustedDecision()
            ?? XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(verifiedCert));
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
    {
        ArgumentNullException.ThrowIfNull(verifiedCertificate);
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");
        ThrowIfDisposed();

        FindCachedSigner(verifiedCertificate, out KnownSignerEntry? knownEntry, out LeafCacheEntry? cachedLeaf);
        LeafExtensionPolicySnapshot? cachedLeafPolicy = knownEntry?.LeafPolicy ?? cachedLeaf?.LeafPolicy;

        XmlTrustDecision? chainFailure = ValidateCertificateChainAndConstraints(
            verifiedCertificate,
            skipLocalAnchorGate: cachedLeaf is not null,
            cachedLeafPolicy: cachedLeafPolicy);
        if (chainFailure is not null)
            return chainFailure;

        XmlTrustDecision? keyFailure = EvaluateLegacyKeyConstraintsCached(verifiedCertificate, algorithm, minimumRsaKeySizeBits, knownEntry, cachedLeaf);
        if (keyFailure is not null)
            return keyFailure;

        if (cachedLeaf is not null)
            MarkLeafEntryVerified(cachedLeaf);

        return knownEntry?.GetOrCreateTrustedDecision()
            ?? cachedLeaf?.GetOrCreateTrustedDecision()
            ?? XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(verifiedCertificate));
    }

    /// <summary>Disposes cached leaf certificates parsed from untrusted hints. Caller-supplied certificates are never disposed.</summary>
    public void Dispose()
    {
        using (_cacheLock.EnterScope())
        {
            if (_disposed)
                return;
            _disposed = true;
            foreach (LeafCacheEntry entry in _leafCache.Values)
                entry.Certificate.Dispose();
            _leafCache.Clear();
            _leafCacheOrder.Clear();
            Volatile.Write(ref _leafCacheCount, 0);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
    }

    private void FindCachedSigner(
        X509Certificate2 certificate,
        out KnownSignerEntry? knownEntry,
        out LeafCacheEntry? cachedLeaf)
    {
        knownEntry = null;
        cachedLeaf = null;

        if (!_knownSignerEntries.IsEmpty)
        {
            for (int i = 0; i < _knownSignerEntries.Length; i++)
            {
                if (ReferenceEquals(_knownSignerEntries[i].Certificate, certificate))
                {
                    knownEntry = _knownSignerEntries[i];
                    break;
                }
            }

            if (knownEntry is null)
            {
                ReadOnlySpan<byte> certDer = certificate.RawDataMemory.Span;
                for (int i = 0; i < _knownSignerEntries.Length; i++)
                {
                    if (CryptographicOperations.FixedTimeEquals(_knownSignerEntries[i].Certificate.RawDataMemory.Span, certDer))
                    {
                        knownEntry = _knownSignerEntries[i];
                        break;
                    }
                }
            }
            if (knownEntry is not null)
                return;
        }

        if (Volatile.Read(ref _leafCacheCount) == 0)
            return;

        Thumbprint256 thumbprint = Thumbprint256.Compute(certificate.RawDataMemory.Span);
        using (_cacheLock.EnterScope())
        {
            if (!_disposed)
                _leafCache.TryGetValue(thumbprint, out cachedLeaf);
        }
    }

    private void MarkLeafEntryVerified(LeafCacheEntry entry)
    {
        if (entry.VerifiedByEvaluateSigner)
            return;
        using (_cacheLock.EnterScope())
        {
            if (!_disposed)
                entry.VerifiedByEvaluateSigner = true;
        }
    }

    private static XmlTrustDecision? EvaluateKeyConstraintsCached(
        X509Certificate2 certificate,
        XmlSignerEvaluationContext context,
        KnownSignerEntry? knownEntry,
        LeafCacheEntry? cachedLeaf)
    {
        if (context.BuiltInAlgorithm is { } builtIn)
        {
            if (knownEntry is not null)
                return XmlSignerKeyValidation.EvaluateBuiltInConstraints(knownEntry.RsaKeySize, knownEntry.EcdsaKeySize, knownEntry.EcdsaCurveOid, knownEntry.PublicKeyOid, knownEntry.RsaPssRestrictedHash, builtIn, context.KeyConstraints);
            if (cachedLeaf is not null)
                return XmlSignerKeyValidation.EvaluateBuiltInConstraints(cachedLeaf.RsaKeySize, cachedLeaf.EcdsaKeySize, cachedLeaf.EcdsaCurveOid, cachedLeaf.PublicKeyOid, cachedLeaf.RsaPssRestrictedHash, builtIn, context.KeyConstraints);
        }

        return XmlSignerKeyValidation.EvaluateKeyConstraints(certificate, context);
    }

    private static XmlTrustDecision? EvaluateLegacyKeyConstraintsCached(
        X509Certificate2 certificate,
        XmlSignatureAlgorithm algorithm,
        int minimumRsaKeySizeBits,
        KnownSignerEntry? knownEntry,
        LeafCacheEntry? cachedLeaf)
    {
        if (knownEntry is not null)
            return XmlSignerKeyValidation.EvaluateLegacyBuiltInConstraints(knownEntry.RsaKeySize, knownEntry.EcdsaKeySize, knownEntry.EcdsaCurveOid, knownEntry.PublicKeyOid, knownEntry.RsaPssRestrictedHash, algorithm, minimumRsaKeySizeBits);
        if (cachedLeaf is not null)
            return XmlSignerKeyValidation.EvaluateLegacyBuiltInConstraints(cachedLeaf.RsaKeySize, cachedLeaf.EcdsaKeySize, cachedLeaf.EcdsaCurveOid, cachedLeaf.PublicKeyOid, cachedLeaf.RsaPssRestrictedHash, algorithm, minimumRsaKeySizeBits);

        return XmlSignerKeyValidation.EvaluateLegacyKeyConstraints(certificate, algorithm, minimumRsaKeySizeBits);
    }

    private XmlTrustDecision? ValidateCertificateChainAndConstraints(
        X509Certificate2 certificate,
        bool skipLocalAnchorGate,
        X509KeyUsageFlags requiredKeyUsage = X509KeyUsageFlags.DigitalSignature,
        LeafExtensionPolicySnapshot? cachedLeafPolicy = null,
        IReadOnlyList<ReadOnlyMemory<byte>>? untrustedIntermediatesDer = null)
    {
        // Fast local leaf policy checks run before any chain build or online revocation lookup.
        if (cachedLeafPolicy is { } leafPolicy)
        {
            if (!leafPolicy.IsKeyUsageAllowed(requiredKeyUsage, _requireDigitalSignatureKeyUsage))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_USAGE_INVALID");
            if (!leafPolicy.HasAllRequiredEkus)
                return XmlTrustDecision.Untrusted("CXML_TRUST_EKU_MISMATCH");
            if (!leafPolicy.MatchesAllowedNames)
                return XmlTrustDecision.Untrusted("CXML_TRUST_SUBJECT_MISMATCH");
        }
        else
        {
            if (!XmlSignerKeyValidation.IsKeyUsageAllowed(certificate, requiredKeyUsage, _requireDigitalSignatureKeyUsage))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_USAGE_INVALID");
            if (!HasAllRequiredEkus(certificate))
                return XmlTrustDecision.Untrusted("CXML_TRUST_EKU_MISMATCH");
            if (!MatchesAllowedNames(certificate))
                return XmlTrustDecision.Untrusted("CXML_TRUST_SUBJECT_MISMATCH");
        }

        List<X509Certificate2>? extraIntermediates = LoadUntrustedIntermediates(untrustedIntermediatesDer, startIndex: 0);
        try
        {
            // Anti-SSRF pre-gate: in Online mode, verify anchor membership locally before issuing any CRL/OCSP request
            // (cached leaf entries already passed PassesLocalAnchorGate during ResolveCandidateCertificates).
            if (_revocationMode == X509RevocationMode.Online && !skipLocalAnchorGate && !PassesLocalAnchorGate(certificate, out string gateCode, extraIntermediates))
                return XmlTrustDecision.Untrusted(gateCode);

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            bool useOfflineCrls = _revocationMode == X509RevocationMode.Offline && !_parsedOfflineCrls.IsDefaultOrEmpty;

            using var chain = new X509Chain();
            ConfigureChainAnchorAndIntermediates(chain, extraIntermediates);
            chain.ChainPolicy.DisableCertificateDownloads = _disableCertificateDownloads;
            chain.ChainPolicy.VerificationTimeIgnored = false;
            chain.ChainPolicy.VerificationTime = nowUtc.UtcDateTime;
            chain.ChainPolicy.UrlRetrievalTimeout = _urlRetrievalTimeout;
            chain.ChainPolicy.RevocationFlag = _revocationFlag;
            chain.ChainPolicy.RevocationMode = useOfflineCrls ? X509RevocationMode.NoCheck : _revocationMode;
            bool ignoreNotTimeValid = !_enforceValidityWindow || _clockSkew > TimeSpan.Zero;
            chain.ChainPolicy.VerificationFlags = ignoreNotTimeValid
                ? X509VerificationFlags.IgnoreNotTimeValid
                : X509VerificationFlags.NoFlag;

            bool built = chain.Build(certificate);
            string? statusFailure = MapChainStatusFailure(chain, certificate, nowUtc, ignoreNotTimeValid);
            if (statusFailure is not null)
                return XmlTrustDecision.Untrusted(statusFailure);
            if (!built || chain.ChainElements.Count == 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_CHAIN_INVALID");

            int count = chain.ChainElements.Count;
            long nowTicks = nowUtc.UtcTicks;
            long skewTicks = _clockSkew.Ticks;
            if (_enforceValidityWindow)
            {
                for (int i = 0; i < count; i++)
                {
                    X509Certificate2 elemCert = chain.ChainElements[i].Certificate;
                    long notBeforeTicks = elemCert.NotBefore.ToUniversalTime().Ticks;
                    long notAfterTicks = elemCert.NotAfter.ToUniversalTime().Ticks;
                    if (notBeforeTicks - nowTicks > skewTicks)
                        return XmlTrustDecision.Untrusted("CXML_TRUST_CERT_NOT_YET_VALID");
                    if (nowTicks - notAfterTicks > skewTicks)
                        return XmlTrustDecision.Untrusted("CXML_TRUST_CERT_EXPIRED");
                }
            }

            // Enforce chain cryptographic hygiene on non-root elements (or sole self-signed element).
            int hygieneLimit = count > 1 ? count - 1 : 1;
            for (int i = 0; i < hygieneLimit; i++)
            {
                X509Certificate2 elemCert = chain.ChainElements[i].Certificate;
                bool sigAlgAllowed = i == 0 && cachedLeafPolicy is { } cachedLeafHygiene
                    ? cachedLeafHygiene.HasAllowedSignatureAlgorithm
                    : X509OfflineCrlValidator.HasAllowedCertificateSignatureAlgorithm(elemCert);
                if (!sigAlgAllowed)
                    return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");

                if (i > 0)
                {
                    using RSA? caRsa = XmlSignatureCrypto.TryExtractRsaPublicKey(elemCert, out _);
                    if (caRsa is not null)
                    {
                        if (caRsa.KeySize < 2048)
                            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
                        continue;
                    }

                    using ECDsa? caEcdsa = elemCert.GetECDsaPublicKey();
                    if (caEcdsa is not null)
                    {
                        string? curveOid = XmlSignatureCrypto.TryGetEcCurveOidFromCertificate(elemCert) ??
                            XmlSignatureCrypto.TryGetEcCurveOid(caEcdsa);
                        if (!XmlKeyConstraintPolicy.TryGetEcCurveFromOid(curveOid, out _))
                            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_CURVE_MISMATCH");
                        continue;
                    }

                    return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
                }
            }

            if (useOfflineCrls)
            {
                int revocationCount = _revocationFlag switch
                {
                    X509RevocationFlag.EndCertificateOnly => 1,
                    X509RevocationFlag.ExcludeRoot => count > 1 ? count - 1 : 0,
                    _ => count,
                };

                if (count == 1 && _revocationFlag == X509RevocationFlag.ExcludeRoot && !IsExplicitTrustedRoot(chain.ChainElements[0].Certificate))
                    revocationCount = 1;

                for (int i = 0; i < revocationCount; i++)
                {
                    X509Certificate2 subjectCert = chain.ChainElements[i].Certificate;
                    X509Certificate2 issuerCert = i + 1 < count
                        ? chain.ChainElements[i + 1].Certificate
                        : subjectCert;

                    if (!X509OfflineCrlValidator.ValidateCertificateAgainstCrls(
                        subjectCert,
                        issuerCert,
                        _parsedOfflineCrls,
                        nowUtc,
                        _clockSkew,
                        out string crlFailureCode))
                    {
                        return XmlTrustDecision.Untrusted(crlFailureCode);
                    }
                }
            }

            return null;
        }
        finally
        {
            DisposeCertificates(extraIntermediates);
        }
    }

    private bool PassesLocalAnchorGate(
        X509Certificate2 certificate,
        out string failureCode,
        IReadOnlyList<X509Certificate2>? extraIntermediates = null)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        using var gateChain = new X509Chain();
        ConfigureChainAnchorAndIntermediates(gateChain, extraIntermediates);
        gateChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        gateChain.ChainPolicy.DisableCertificateDownloads = true;
        gateChain.ChainPolicy.VerificationTimeIgnored = false;
        gateChain.ChainPolicy.VerificationTime = nowUtc.UtcDateTime;
        gateChain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;

        bool built = gateChain.Build(certificate);
        string? mapped = MapChainStatusFailure(gateChain, certificate, nowUtc, ignoreNotTimeValid: true);
        if (mapped is not null)
        {
            failureCode = mapped;
            return false;
        }
        if (!built || gateChain.ChainElements.Count == 0)
        {
            failureCode = "CXML_TRUST_CHAIN_INVALID";
            return false;
        }

        failureCode = string.Empty;
        return true;
    }

    private void ConfigureChainAnchorAndIntermediates(
        X509Chain chain,
        IReadOnlyList<X509Certificate2>? extraIntermediates = null)
    {
        if (_useSystemRootTrust)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.System;
        }
        else
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            for (int i = 0; i < _trustedRoots.Length; i++)
                chain.ChainPolicy.CustomTrustStore.Add(_trustedRoots[i]);
        }

        for (int i = 0; i < _intermediates.Length; i++)
            chain.ChainPolicy.ExtraStore.Add(_intermediates[i]);

        // Untrusted intermediates from message ds:KeyInfo are added strictly to ExtraStore for chain building only,
        // NEVER to CustomTrustStore.
        if (extraIntermediates is not null)
        {
            for (int i = 0; i < extraIntermediates.Count; i++)
                chain.ChainPolicy.ExtraStore.Add(extraIntermediates[i]);
        }
    }

    private List<X509Certificate2>? LoadUntrustedIntermediates(
        IReadOnlyList<ReadOnlyMemory<byte>>? certificatesDer,
        int startIndex)
    {
        if (certificatesDer is null || certificatesDer.Count <= startIndex)
            return null;

        const int maxUntrustedIntermediates = 64;
        int limit = Math.Min(certificatesDer.Count, startIndex + maxUntrustedIntermediates);
        List<X509Certificate2>? loaded = null;
        for (int i = startIndex; i < limit; i++)
        {
            ReadOnlySpan<byte> der = certificatesDer[i].Span;
            if (der.IsEmpty || der.Length > _maxCertificateDerBytes)
                continue;

            try
            {
                X509Certificate2 intermediate = X509CertificateLoader.LoadCertificate(der);
                (loaded ??= []).Add(intermediate);
            }
            catch (CryptographicException)
            {
                // Ignore malformed untrusted intermediate DER so chain building fails closed if no valid chain exists.
            }
        }
        return loaded;
    }

    private static void DisposeCertificates(List<X509Certificate2>? certificates)
    {
        if (certificates is null)
            return;
        for (int i = 0; i < certificates.Count; i++)
            certificates[i].Dispose();
    }

    private bool IsExplicitTrustedRoot(X509Certificate2 certificate)
    {
        ReadOnlySpan<byte> certDer = certificate.RawDataMemory.Span;
        for (int i = 0; i < _trustedRoots.Length; i++)
        {
            if (CryptographicOperations.FixedTimeEquals(_trustedRoots[i].RawDataMemory.Span, certDer))
                return true;
        }
        return false;
    }

    private static string? MapChainStatusFailure(X509Chain chain, X509Certificate2 leafCert, DateTimeOffset nowUtc, bool ignoreNotTimeValid)
    {
        X509ChainStatusFlags combined = X509ChainStatusFlags.NoError;
        foreach (X509ChainStatus status in chain.ChainStatus)
            combined |= status.Status;
        for (int i = 0; i < chain.ChainElements.Count; i++)
        {
            foreach (X509ChainStatus status in chain.ChainElements[i].ChainElementStatus)
                combined |= status.Status;
        }

        if (ignoreNotTimeValid)
            combined &= ~X509ChainStatusFlags.NotTimeValid;

        if (combined == X509ChainStatusFlags.NoError)
            return null;

        if (combined.HasFlag(X509ChainStatusFlags.Revoked))
            return "CXML_TRUST_CERT_REVOKED";
        if (combined.HasFlag(X509ChainStatusFlags.RevocationStatusUnknown) || combined.HasFlag(X509ChainStatusFlags.OfflineRevocation))
            return "CXML_TRUST_REVOCATION_UNKNOWN";
        if (combined.HasFlag(X509ChainStatusFlags.UntrustedRoot) || combined.HasFlag(X509ChainStatusFlags.PartialChain))
            return "CXML_TRUST_CHAIN_UNTRUSTED_ROOT";
        if (combined.HasFlag(X509ChainStatusFlags.NotTimeValid))
        {
            long nowTicks = nowUtc.UtcTicks;
            for (int i = 0; i < chain.ChainElements.Count; i++)
            {
                X509Certificate2 elemCert = chain.ChainElements[i].Certificate;
                if (nowTicks < elemCert.NotBefore.ToUniversalTime().Ticks)
                    return "CXML_TRUST_CERT_NOT_YET_VALID";
                if (nowTicks > elemCert.NotAfter.ToUniversalTime().Ticks)
                    return "CXML_TRUST_CERT_EXPIRED";
            }
            if (nowTicks < leafCert.NotBefore.ToUniversalTime().Ticks)
                return "CXML_TRUST_CERT_NOT_YET_VALID";
            return "CXML_TRUST_CERT_EXPIRED";
        }
        return "CXML_TRUST_CHAIN_INVALID";
    }

    private bool HasAllRequiredEkus(X509Certificate2 certificate)
    {
        int requiredCount = _requiredEkuOids.Length;
        if (requiredCount == 0)
            return true;

        if (requiredCount <= 4)
        {
            int matchedMask = 0;
            int targetMask = (1 << requiredCount) - 1;
            foreach (X509Extension extension in certificate.Extensions)
            {
                if (extension is X509EnhancedKeyUsageExtension ekuExt)
                {
                    foreach (Oid oid in ekuExt.EnhancedKeyUsages)
                    {
                        string? value = oid.Value;
                        if (string.IsNullOrEmpty(value))
                            continue;
                        for (int i = 0; i < requiredCount; i++)
                        {
                            if ((matchedMask & (1 << i)) == 0 && string.Equals(value, _requiredEkuOids[i], StringComparison.Ordinal))
                            {
                                matchedMask |= 1 << i;
                                if (matchedMask == targetMask)
                                    return true;
                            }
                        }
                    }
                }
            }
            return matchedMask == targetMask;
        }

        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509EnhancedKeyUsageExtension ekuExt)
            {
                foreach (Oid oid in ekuExt.EnhancedKeyUsages)
                {
                    if (!string.IsNullOrEmpty(oid.Value))
                        present.Add(oid.Value);
                }
            }
        }

        for (int i = 0; i < requiredCount; i++)
        {
            if (!present.Contains(_requiredEkuOids[i]))
                return false;
        }
        return true;
    }

    private bool MatchesAllowedNames(X509Certificate2 certificate)
    {
        if (!_allowedSubjectNames.IsEmpty)
        {
            bool matched = false;
            string subject = certificate.Subject;
            for (int i = 0; i < _allowedSubjectNames.Length; i++)
            {
                if (string.Equals(subject, _allowedSubjectNames[i], StringComparison.Ordinal))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
                return false;
        }

        if (!_allowedDnsNames.IsEmpty)
        {
            bool matched = false;
            foreach (X509Extension extension in certificate.Extensions)
            {
                if (extension is X509SubjectAlternativeNameExtension san)
                {
                    foreach (string dnsName in san.EnumerateDnsNames())
                    {
                        for (int i = 0; i < _allowedDnsNames.Length; i++)
                        {
                            if (string.Equals(dnsName, _allowedDnsNames[i], StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }
                        if (matched)
                            break;
                    }
                }
                if (matched)
                    break;
            }
            if (!matched)
                return false;
        }

        if (!_allowedUriNames.IsEmpty)
        {
            bool matched = false;
            foreach (X509Extension extension in certificate.Extensions)
            {
                if (extension is X509SubjectAlternativeNameExtension san &&
                    MatchesAllowedSanUri(san.RawData, _allowedUriNames))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
                return false;
        }

        return true;
    }

    private static bool MatchesAllowedSanUri(byte[] sanRawData, ImmutableArray<string> allowedUris)
    {
        try
        {
            var reader = new AsnReader(sanRawData, AsnEncodingRules.DER);
            AsnReader seq = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            while (seq.HasData)
            {
                if (seq.PeekTag() == SanUriTag)
                {
                    string uri = seq.ReadCharacterString(UniversalTagNumber.IA5String, SanUriTag);
                    for (int i = 0; i < allowedUris.Length; i++)
                    {
                        if (string.Equals(uri, allowedUris[i], StringComparison.Ordinal))
                            return true;
                    }
                }
                else
                {
                    _ = seq.ReadEncodedValue();
                }
            }
        }
        catch (AsnContentException)
        {
            return false;
        }
        return false;
    }

    private static ImmutableArray<X509Certificate2> CopyCertificates(IReadOnlyList<X509Certificate2>? source, string paramName)
    {
        if (source is null || source.Count == 0)
            return [];

        var builder = ImmutableArray.CreateBuilder<X509Certificate2>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            X509Certificate2 cert = source[i] ?? throw new ArgumentException($"{paramName} cannot contain null entries.", paramName);
            builder.Add(cert);
        }
        return builder.MoveToImmutable();
    }

    private static ImmutableArray<ReadOnlyMemory<byte>> CopyCrls(IReadOnlyList<ReadOnlyMemory<byte>>? source, string paramName)
    {
        if (source is null || source.Count == 0)
            return [];

        var builder = ImmutableArray.CreateBuilder<ReadOnlyMemory<byte>>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            if (source[i].IsEmpty)
                throw new ArgumentException("OfflineCrls cannot contain empty entries.", paramName);
            builder.Add(source[i].ToArray());
        }
        return builder.MoveToImmutable();
    }

    private static ImmutableArray<string> CopyNonEmptyStrings(IReadOnlyList<string>? source, string paramName)
    {
        if (source is null || source.Count == 0)
            return [];

        var builder = ImmutableArray.CreateBuilder<string>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            string? value = source[i];
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"{paramName} cannot contain null or whitespace entries.", paramName);
            builder.Add(value);
        }
        return builder.MoveToImmutable();
    }

    private LeafExtensionPolicySnapshot EvaluateLeafExtensionPolicy(X509Certificate2 certificate)
    {
        bool hasKeyUsageExtension = false;
        X509KeyUsageFlags effectiveKeyUsages = X509KeyUsageFlags.None;

        int requiredEkuCount = _requiredEkuOids.Length;
        int ekuMatchedMask = 0;
        int ekuTargetMask = requiredEkuCount is > 0 and <= 4 ? (1 << requiredEkuCount) - 1 : 0;
        HashSet<string>? presentEkus = null;

        bool needDns = !_allowedDnsNames.IsEmpty;
        bool dnsMatched = !needDns;
        bool needUri = !_allowedUriNames.IsEmpty;
        bool uriMatched = !needUri;

        bool subjectMatched = true;
        if (!_allowedSubjectNames.IsEmpty)
        {
            subjectMatched = false;
            string subject = certificate.Subject;
            for (int i = 0; i < _allowedSubjectNames.Length; i++)
            {
                if (string.Equals(subject, _allowedSubjectNames[i], StringComparison.Ordinal))
                {
                    subjectMatched = true;
                    break;
                }
            }
        }

        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509KeyUsageExtension keyUsage)
            {
                if (!hasKeyUsageExtension)
                {
                    hasKeyUsageExtension = true;
                    effectiveKeyUsages = keyUsage.KeyUsages;
                }
                else
                {
                    effectiveKeyUsages &= keyUsage.KeyUsages;
                }
            }
            else if (requiredEkuCount > 0 && extension is X509EnhancedKeyUsageExtension ekuExt)
            {
                if (requiredEkuCount <= 4)
                {
                    if (ekuMatchedMask != ekuTargetMask)
                    {
                        foreach (Oid oid in ekuExt.EnhancedKeyUsages)
                        {
                            string? value = oid.Value;
                            if (string.IsNullOrEmpty(value))
                                continue;
                            for (int i = 0; i < requiredEkuCount; i++)
                            {
                                if ((ekuMatchedMask & (1 << i)) == 0 && string.Equals(value, _requiredEkuOids[i], StringComparison.Ordinal))
                                    ekuMatchedMask |= 1 << i;
                            }
                        }
                    }
                }
                else
                {
                    presentEkus ??= [with(StringComparer.Ordinal)];
                    foreach (Oid oid in ekuExt.EnhancedKeyUsages)
                    {
                        if (!string.IsNullOrEmpty(oid.Value))
                            presentEkus.Add(oid.Value);
                    }
                }
            }
            else if ((!dnsMatched || !uriMatched) && extension is X509SubjectAlternativeNameExtension san)
            {
                if (!dnsMatched)
                {
                    foreach (string dnsName in san.EnumerateDnsNames())
                    {
                        for (int i = 0; i < _allowedDnsNames.Length; i++)
                        {
                            if (string.Equals(dnsName, _allowedDnsNames[i], StringComparison.OrdinalIgnoreCase))
                            {
                                dnsMatched = true;
                                break;
                            }
                        }
                        if (dnsMatched)
                            break;
                    }
                }

                if (!uriMatched && MatchesAllowedSanUri(san.RawData, _allowedUriNames))
                    uriMatched = true;
            }
        }

        bool hasAllRequiredEkus;
        if (requiredEkuCount == 0)
        {
            hasAllRequiredEkus = true;
        }
        else if (requiredEkuCount <= 4)
        {
            hasAllRequiredEkus = ekuMatchedMask == ekuTargetMask;
        }
        else if (presentEkus is null)
        {
            hasAllRequiredEkus = false;
        }
        else
        {
            hasAllRequiredEkus = true;
            for (int i = 0; i < requiredEkuCount; i++)
            {
                if (!presentEkus.Contains(_requiredEkuOids[i]))
                {
                    hasAllRequiredEkus = false;
                    break;
                }
            }
        }

        bool matchesAllowedNames = subjectMatched && dnsMatched && uriMatched;
        bool hasAllowedSignatureAlgorithm = X509OfflineCrlValidator.HasAllowedCertificateSignatureAlgorithm(certificate);
        return new LeafExtensionPolicySnapshot(
            hasKeyUsageExtension,
            effectiveKeyUsages,
            hasAllRequiredEkus,
            matchesAllowedNames,
            hasAllowedSignatureAlgorithm);
    }

    private readonly struct LeafExtensionPolicySnapshot
    {
        public bool HasKeyUsageExtension { get; }
        public X509KeyUsageFlags EffectiveKeyUsages { get; }
        public bool HasAllRequiredEkus { get; }
        public bool MatchesAllowedNames { get; }
        public bool HasAllowedSignatureAlgorithm { get; }

        public LeafExtensionPolicySnapshot(
            bool hasKeyUsageExtension,
            X509KeyUsageFlags effectiveKeyUsages,
            bool hasAllRequiredEkus,
            bool matchesAllowedNames,
            bool hasAllowedSignatureAlgorithm)
        {
            HasKeyUsageExtension = hasKeyUsageExtension;
            EffectiveKeyUsages = effectiveKeyUsages;
            HasAllRequiredEkus = hasAllRequiredEkus;
            MatchesAllowedNames = matchesAllowedNames;
            HasAllowedSignatureAlgorithm = hasAllowedSignatureAlgorithm;
        }

        public bool IsKeyUsageAllowed(X509KeyUsageFlags requiredUsage, bool requireExtensionPresent) =>
            requiredUsage != X509KeyUsageFlags.None &&
            (HasKeyUsageExtension
                ? EffectiveKeyUsages.HasFlag(requiredUsage)
                : !requireExtensionPresent);
    }

    private sealed class KnownSignerEntry
    {
        private XmlTrustDecision? _trustedDecision;

        public X509Certificate2 Certificate { get; }
        public IReadOnlyList<X509Certificate2> SingleList { get; }
        public int RsaKeySize { get; }
        public int EcdsaKeySize { get; }
        public string? EcdsaCurveOid { get; }
        public string? PublicKeyOid { get; }
        public HashAlgorithmName? RsaPssRestrictedHash { get; }
        public LeafExtensionPolicySnapshot LeafPolicy { get; }

        public KnownSignerEntry(X509Certificate2 certificate, LeafExtensionPolicySnapshot leafPolicy)
        {
            Certificate = certificate;
            SingleList = ImmutableArray.Create(certificate);
            (RsaKeySize, EcdsaKeySize, EcdsaCurveOid, PublicKeyOid, RsaPssRestrictedHash) = XmlSignerKeyValidation.ExtractKeyInfo(certificate);
            LeafPolicy = leafPolicy;
        }

        public XmlTrustDecision GetOrCreateTrustedDecision()
        {
            XmlTrustDecision? existing = Volatile.Read(ref _trustedDecision);
            if (existing is not null)
                return existing;

            XmlTrustDecision created = XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(Certificate));
            return Interlocked.CompareExchange(ref _trustedDecision, created, null) ?? created;
        }
    }

    private sealed class LeafCacheEntry
    {
        private XmlTrustDecision? _trustedDecision;
        private bool _verifiedByEvaluateSigner;

        public X509Certificate2 Certificate { get; }
        public IReadOnlyList<X509Certificate2> SingleList { get; }
        public int RsaKeySize { get; }
        public int EcdsaKeySize { get; }
        public string? EcdsaCurveOid { get; }
        public string? PublicKeyOid { get; }
        public HashAlgorithmName? RsaPssRestrictedHash { get; }
        public LeafExtensionPolicySnapshot LeafPolicy { get; }
        public bool VerifiedByEvaluateSigner
        {
            get => Volatile.Read(ref _verifiedByEvaluateSigner);
            set => Volatile.Write(ref _verifiedByEvaluateSigner, value);
        }

        public LeafCacheEntry(X509Certificate2 certificate, LeafExtensionPolicySnapshot leafPolicy)
        {
            Certificate = certificate;
            SingleList = ImmutableArray.Create(certificate);
            (RsaKeySize, EcdsaKeySize, EcdsaCurveOid, PublicKeyOid, RsaPssRestrictedHash) = XmlSignerKeyValidation.ExtractKeyInfo(certificate);
            LeafPolicy = leafPolicy;
        }

        public XmlTrustDecision GetOrCreateTrustedDecision()
        {
            XmlTrustDecision? existing = Volatile.Read(ref _trustedDecision);
            if (existing is not null)
                return existing;

            XmlTrustDecision created = XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(Certificate));
            return Interlocked.CompareExchange(ref _trustedDecision, created, null) ?? created;
        }
    }
}
