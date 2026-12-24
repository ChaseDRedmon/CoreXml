using System.Collections.Immutable;
using System.IO.Compression;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Zip;

namespace CoreXml.Packaging.Asic;

/// <summary>Identifies the ETSI EN 319 162-1 Associated Signature Container profile.</summary>
public enum AsicContainerKind
{
    /// <summary>ASiC Simple (ASiC-S): exactly one root-level data object signed by <c>META-INF/signatures.xml</c>.</summary>
    AsicS = 0,

    /// <summary>ASiC Extended (ASiC-E): one or more payload entries with <c>META-INF/manifest.xml</c> and <c>META-INF/signatures*.xml</c>.</summary>
    AsicE = 1,
}

/// <summary>Structured failure categories reported by <see cref="AsicException"/>.</summary>
public enum AsicFailureKind
{
    /// <summary>Container structure or ZIP archive validation failed.</summary>
    InvalidContainer = 1,

    /// <summary>Stored-first <c>mimetype</c> entry is missing, compressed, malformed, or mismatched.</summary>
    InvalidMimetype = 2,

    /// <summary>An entry path violates ASiC path rules (traversal, subdirectory in ASiC-S, invalid characters, etc.).</summary>
    InvalidPath = 3,

    /// <summary>A relative URI reference is malformed, non-canonical, or unsafe.</summary>
    InvalidUri = 4,

    /// <summary><c>META-INF/manifest.xml</c> is missing, malformed, or violates ODF 1.2 / ASiC-E rules.</summary>
    InvalidManifest = 5,

    /// <summary>An <c>asic:XAdESSignatures</c> wrapper is malformed or contains disallowed content.</summary>
    InvalidSignatureWrapper = 6,

    /// <summary>An unexpected entry exists under <c>META-INF/</c>.</summary>
    UnexpectedMetaInfEntry = 7,

    /// <summary>No signatures were found in the container.</summary>
    MissingSignature = 8,

    /// <summary>A manifest entry or expected payload entry is missing from the archive.</summary>
    MissingEntry = 9,

    /// <summary>An unsigned or undeclared entry is present in the archive.</summary>
    ExtraEntry = 10,

    /// <summary>A signature does not cover all required payload entries (and <c>META-INF/manifest.xml</c> for ASiC-E).</summary>
    PartialCoverage = 11,

    /// <summary>XAdES signature, timestamp, revocation, or trust verification failed.</summary>
    SignatureVerificationFailed = 12,

    /// <summary>A configured ASiC, ZIP, or XAdES resource limit was exceeded.</summary>
    LimitExceeded = 13,

    /// <summary>Underlying <c>CoreXml.Packaging.Zip</c> reader or writer reported a failure.</summary>
    ZipPackageError = 14,
}

/// <summary>Exception thrown when an ASiC container violates structural, limit, or cryptographic invariants.</summary>
public sealed class AsicException : Exception
{
    /// <summary>Gets the structured failure category.</summary>
    public AsicFailureKind FailureKind { get; }

    /// <summary>Gets the machine-readable diagnostic failure code.</summary>
    public string FailureCode { get; }

    /// <summary>Gets the associated archive entry path, if applicable.</summary>
    public string? EntryPath { get; }

    /// <summary>Initializes a new <see cref="AsicException"/>.</summary>
    public AsicException(
        AsicFailureKind failureKind,
        string failureCode,
        string message,
        string? entryPath = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureKind = failureKind;
        FailureCode = failureCode;
        EntryPath = entryPath;
    }
}

/// <summary>Immutable bounded resource limits enforced across ASiC container writing and verification.</summary>
public sealed record AsicLimits
{
    /// <summary>Gets conservative default ASiC resource limits.</summary>
    public static AsicLimits Default { get; } = new();

    private readonly int _maxEntries = 1024;
    private readonly long _maxEntryBytes = 64L * 1024 * 1024;
    private readonly long _maxTotalBytes = 256L * 1024 * 1024;
    private readonly double _maxCompressionRatio = 100.0;
    private readonly int _maxPathLength = 512;
    private readonly int _maxManifestBytes = 2 * 1024 * 1024;
    private readonly int _maxSignatureFileBytes = 4 * 1024 * 1024;
    private readonly int _maxSignatureFiles = 16;
    private readonly int _maxSignaturesPerFile = 16;
    private readonly int _maxXmlDepth = 64;
    private readonly int _maxAttributesPerElement = 64;
    private readonly int _maxNamespaceBindings = 64;
    private readonly int _maxReferencesPerSignature = 256;
    private readonly bool _allowNestedArchives;

    /// <summary>Gets the maximum permitted ZIP archive entry count (default 1,024).</summary>
    public int MaxEntries { get => _maxEntries; init => _maxEntries = RequirePositive(value, nameof(MaxEntries)); }

    /// <summary>Gets the maximum permitted uncompressed byte size of a single archive entry (default 64 MiB).</summary>
    public long MaxEntryBytes { get => _maxEntryBytes; init => _maxEntryBytes = RequirePositive(value, nameof(MaxEntryBytes)); }

    /// <summary>Gets the maximum permitted aggregate uncompressed bytes read across the archive (default 256 MiB).</summary>
    public long MaxTotalBytes { get => _maxTotalBytes; init => _maxTotalBytes = RequirePositive(value, nameof(MaxTotalBytes)); }

    /// <summary>Gets the maximum permitted streaming decompression ratio (default 100.0).</summary>
    public double MaxCompressionRatio
    {
        get => _maxCompressionRatio;
        init
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 1.0)
                throw new ArgumentOutOfRangeException(nameof(value), "Compression ratio limit must be >= 1.0.");
            _maxCompressionRatio = value;
        }
    }

    /// <summary>Gets the maximum permitted normalized entry path length (default 512).</summary>
    public int MaxPathLength { get => _maxPathLength; init => _maxPathLength = RequirePositive(value, nameof(MaxPathLength)); }

    /// <summary>Gets the maximum permitted byte size of <c>META-INF/manifest.xml</c> (default 2 MiB).</summary>
    public int MaxManifestBytes { get => _maxManifestBytes; init => _maxManifestBytes = RequirePositive(value, nameof(MaxManifestBytes)); }

    /// <summary>Gets the maximum permitted byte size of a single <c>META-INF/signatures*.xml</c> file (default 4 MiB).</summary>
    public int MaxSignatureFileBytes { get => _maxSignatureFileBytes; init => _maxSignatureFileBytes = RequirePositive(value, nameof(MaxSignatureFileBytes)); }

    /// <summary>Gets the maximum permitted number of <c>META-INF/signatures*.xml</c> files (default 16). Also bounds the maximum distinct non-canonical B-LTA reference orderings verified per container.</summary>
    public int MaxSignatureFiles { get => _maxSignatureFiles; init => _maxSignatureFiles = RequirePositive(value, nameof(MaxSignatureFiles)); }

    /// <summary>Gets the maximum permitted <c>ds:Signature</c> elements inside a single signature wrapper (default 16).</summary>
    public int MaxSignaturesPerFile { get => _maxSignaturesPerFile; init => _maxSignaturesPerFile = RequirePositive(value, nameof(MaxSignaturesPerFile)); }

    /// <summary>Gets the maximum permitted XML nesting depth for manifest and signature wrappers (default 64, max 1024).</summary>
    public int MaxXmlDepth
    {
        get => _maxXmlDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxXmlDepth = value;
        }
    }

    /// <summary>Gets the maximum permitted XML attributes per element (default 64).</summary>
    public int MaxAttributesPerElement { get => _maxAttributesPerElement; init => _maxAttributesPerElement = RequirePositive(value, nameof(MaxAttributesPerElement)); }

    /// <summary>Gets the maximum permitted XML namespace declarations per element (default 64).</summary>
    public int MaxNamespaceBindings { get => _maxNamespaceBindings; init => _maxNamespaceBindings = RequirePositive(value, nameof(MaxNamespaceBindings)); }

    /// <summary>Gets the maximum permitted <c>ds:Reference</c> elements per XAdES signature (default 256).</summary>
    public int MaxReferencesPerSignature { get => _maxReferencesPerSignature; init => _maxReferencesPerSignature = RequirePositive(value, nameof(MaxReferencesPerSignature)); }

    /// <summary>Gets whether nested ZIP archives are permitted (default <see langword="false"/>).</summary>
    public bool AllowNestedArchives { get => _allowNestedArchives; init => _allowNestedArchives = value; }

    internal XmlZipPackageLimits ToZipLimits(bool forReader = false)
    {
        long zipMaxTotal = MaxTotalBytes;
        if (forReader)
        {
            // Reserve room for 1 canonical payload verification pass + up to MaxSignatureFiles distinct
            // non-canonical B-LTA ATS ordering passes (coalesced per distinct URI order) + 1 post-Verify()
            // caller read pass + metadata files. AsicContainerReader enforces payload bytes <= MaxTotalBytes per pass.
            long totalPasses = 2L + MaxSignatureFiles;
            long reserve = MaxTotalBytes <= long.MaxValue / totalPasses ? MaxTotalBytes * totalPasses : long.MaxValue;
            long sigBudget = (long)MaxSignatureFiles * MaxSignatureFileBytes;
            reserve = reserve <= long.MaxValue - MaxManifestBytes ? reserve + MaxManifestBytes : long.MaxValue;
            reserve = reserve <= long.MaxValue - sigBudget ? reserve + sigBudget : long.MaxValue;
            zipMaxTotal = reserve;
        }

        return new XmlZipPackageLimits
        {
            MaxEntries = MaxEntries,
            MaxEntryBytes = MaxEntryBytes,
            MaxTotalBytes = zipMaxTotal,
            MaxCompressionRatio = MaxCompressionRatio,
            MaxPathLength = MaxPathLength,
            AllowNestedArchives = AllowNestedArchives,
        };
    }

    internal XadesLimits ToXadesLimits()
    {
        // Bound XML signature parsing and decoded character/Base64/canonical buffers strictly to MaxSignatureFileBytes.
        int maxXmlInput = MaxSignatureFileBytes;
        int maxDecoded = MaxSignatureFileBytes;
        return new XadesLimits
        {
            MaxInputBytes = maxXmlInput,
            MaxDecodedCharacters = maxDecoded,
            MaxDepth = MaxXmlDepth,
            MaxAttributesPerElement = MaxAttributesPerElement,
            MaxNamespaceBindings = MaxNamespaceBindings,
            MaxIdsInDocument = Math.Max(256, MaxReferencesPerSignature * 2),
            MaxReferences = MaxReferencesPerSignature,
            MaxObjects = 16,
            MaxDecodedBase64Bytes = maxDecoded,
            MaxExpandedCanonicalBytes = maxDecoded,
            MaxAggregateWorkUnits = Math.Max(2_000_000L, (long)maxXmlInput * 4L + 100_000L),
        };
    }

    private static int RequirePositive(int value, string name)
    {
        if (value <= 0)
            throw new ArgumentOutOfRangeException(name, "Limit must be greater than zero.");
        return value;
    }

    private static long RequirePositive(long value, string name)
    {
        if (value <= 0)
            throw new ArgumentOutOfRangeException(name, "Limit must be greater than zero.");
        return value;
    }
}

/// <summary>Represents a payload entry to write and sign inside an ASiC container.</summary>
public sealed class AsicEntryInput
{
    /// <summary>Gets the normalized relative ZIP entry path.</summary>
    public string Path { get; }

    /// <summary>Gets the raw payload bytes.</summary>
    public ReadOnlyMemory<byte> Content { get; }

    /// <summary>Gets the MIME media type declared in <c>META-INF/manifest.xml</c> for ASiC-E containers.</summary>
    public string MediaType { get; }

    /// <summary>Gets the optional per-entry ZIP compression level (defaults to container options).</summary>
    public CompressionLevel? CompressionLevel { get; }

    /// <summary>Initializes a new <see cref="AsicEntryInput"/>.</summary>
    public AsicEntryInput(
        string path,
        ReadOnlyMemory<byte> content,
        string mediaType = "application/octet-stream",
        CompressionLevel? compressionLevel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        Path = path;
        Content = content;
        MediaType = mediaType;
        CompressionLevel = compressionLevel;
    }
}

/// <summary>Describes a payload entry verified inside an ASiC container.</summary>
public sealed class AsicVerifiedEntry
{
    /// <summary>Gets the normalized relative ZIP entry path.</summary>
    public string Path { get; }

    /// <summary>Gets the exact percent-encoded XMLDSig reference URI bound to this entry.</summary>
    public string ReferenceUri { get; }

    /// <summary>Gets the MIME media type from <c>META-INF/manifest.xml</c> (ASiC-E), or <see langword="null"/> for ASiC-S.</summary>
    public string? MediaType { get; }

    /// <summary>Gets the verified uncompressed length in bytes.</summary>
    public long Length { get; }

    /// <summary>Initializes a new <see cref="AsicVerifiedEntry"/>.</summary>
    public AsicVerifiedEntry(string path, string referenceUri, string? mediaType, long length)
    {
        Path = path;
        ReferenceUri = referenceUri;
        MediaType = mediaType;
        Length = length;
    }
}

/// <summary>Options controlling <see cref="AsicContainerWriter"/>.</summary>
public sealed class AsicSigningOptions
{
    private readonly AsicLimits _limits = AsicLimits.Default;
    private readonly int _minimumRsaKeySizeBits = 2048;

    /// <summary>Gets or initializes the target ASiC container profile (default <see cref="AsicContainerKind.AsicE"/>).</summary>
    public AsicContainerKind Kind { get; init; } = AsicContainerKind.AsicE;

    /// <summary>Gets or initializes the XAdES Baseline level (default <see cref="XadesLevel.BaselineB"/>).</summary>
    public XadesLevel XadesLevel { get; init; } = XadesLevel.BaselineB;

    /// <summary>Gets or initializes the signature algorithm (default <see cref="XmlSignatureAlgorithm.RsaSha256"/>).</summary>
    public XmlSignatureAlgorithm SignatureAlgorithm { get; init; } = XmlSignatureAlgorithm.RsaSha256;

    /// <summary>Gets or initializes an optional URI-keyed signature algorithm (for example, ML-DSA). Overrides <see cref="SignatureAlgorithm"/> when set.</summary>
    public string? SignatureAlgorithmUri { get; init; }

    /// <summary>Gets or initializes the optional per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; init; } = XmlCryptoProviderSet.Empty;

    /// <summary>Gets or initializes the reference digest algorithm (default <see cref="XmlDigestAlgorithm.Sha256"/>).</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; init; } = XmlDigestAlgorithm.Sha256;

    /// <summary>Gets or initializes the canonicalization algorithm (default <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments"/>).</summary>
    public XmlCanonicalizationAlgorithm CanonicalizationAlgorithm { get; init; } = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments;

    /// <summary>Gets or initializes the optional claimed signing time in UTC.</summary>
    public DateTimeOffset? SigningTimeUtc { get; init; }

    /// <summary>Gets or initializes whether to embed the signer certificate in <c>ds:KeyInfo</c> (default <see langword="true"/>).</summary>
    public bool IncludeKeyInfoCertificate { get; init; } = true;

    /// <summary>Gets or initializes the offline-first RFC 3161 timestamp client (required for B-T and above).</summary>
    public IXadesTimestampClient? TimestampClient { get; init; }

    /// <summary>Gets or initializes the digest algorithm for <c>SignatureTimeStamp</c> imprints.</summary>
    public XmlDigestAlgorithm? TimestampDigestAlgorithm { get; init; }

    /// <summary>Gets or initializes the digest algorithm for <c>ArchiveTimeStamp</c> imprints.</summary>
    public XmlDigestAlgorithm? ArchiveTimestampDigestAlgorithm { get; init; }

    /// <summary>Gets or initializes the offline-first revocation provider (required for B-LT and above).</summary>
    public IXadesRevocationProvider? RevocationProvider { get; init; }

    /// <summary>Gets or initializes the minimum permitted RSA key size in bits (default 2048, minimum 2048).</summary>
    public int MinimumRsaKeySizeBits
    {
        get => _minimumRsaKeySizeBits;
        init
        {
            if (value < 2048)
                throw new ArgumentOutOfRangeException(nameof(value), "Minimum RSA key size must be at least 2048 bits.");
            _minimumRsaKeySizeBits = value;
        }
    }

    /// <summary>Gets or initializes the allowlisted NIST elliptic curves for ECDSA signing (default P-256, P-384, P-521).</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves { get; init; } = XmlKeyConstraintPolicy.Default.AllowedEcCurves;

    /// <summary>Creates strict classical ASiC signing options (RSA-PSS-SHA384 >= 3072 or ECDSA P-384/P-521, SHA-384 digest).</summary>
    public static AsicSigningOptions CreateStrictClassical(
        AsicContainerKind kind = AsicContainerKind.AsicE,
        XadesLevel xadesLevel = XadesLevel.BaselineB,
        XmlSignatureAlgorithm signatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments) =>
        new()
        {
            Kind = kind,
            XadesLevel = xadesLevel,
            SignatureAlgorithm = signatureAlgorithm,
            DigestAlgorithm = digestAlgorithm,
            CanonicalizationAlgorithm = canonicalizationAlgorithm,
            MinimumRsaKeySizeBits = 3072,
            AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
        };

#pragma warning disable CXMLPQC001
    /// <summary>Creates CNSA 2.0 ASiC signing options (<c>ML-DSA-87</c>, <c>SHA-384</c> digest).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static AsicSigningOptions CreateCnsa20(
        AsicContainerKind kind = AsicContainerKind.AsicE,
        XadesLevel xadesLevel = XadesLevel.BaselineB,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments) =>
        new()
        {
            Kind = kind,
            XadesLevel = xadesLevel,
            SignatureAlgorithmUri = XmlSecurityAlgorithmUris.MlDsa87,
            CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
            DigestAlgorithm = digestAlgorithm,
            CanonicalizationAlgorithm = canonicalizationAlgorithm,
            MinimumRsaKeySizeBits = 3072,
            AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
        };
#pragma warning restore CXMLPQC001

    /// <summary>Gets or initializes the default ZIP compression level for payload and metadata entries.</summary>
    public CompressionLevel CompressionLevel { get; init; } = CompressionLevel.Fastest;

    /// <summary>Gets or initializes the signature entry path (defaults to <c>META-INF/signatures.xml</c>).</summary>
    public string SignaturesEntryPath { get; init; } = AsicConstants.DefaultSignaturesEntryPath;

    /// <summary>Gets or initializes bounded ASiC resource limits.</summary>
    public AsicLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }
}

/// <summary>Options controlling offline, zero-network <see cref="AsicContainerReader"/> verification.</summary>
public sealed class AsicVerificationOptions
{
    private readonly AsicLimits _limits = AsicLimits.Default;
    private readonly int _minimumRsaKeySizeBits = 2048;

    /// <summary>Gets conservative default <see cref="AsicVerificationOptions"/>.</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassical), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048, P-256, and SHA-256; migrate to StrictClassical.")]
    public static AsicVerificationOptions Default { get; } = new();

    /// <summary>Gets strict classical <see cref="AsicVerificationOptions"/> (RSA >= 3072, P-384/P-521 only, SHA-384/512 digests).</summary>
    public static AsicVerificationOptions StrictClassical { get; } = new()
    {
        AllowedSignatureAlgorithms =
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        AllowedDigestAlgorithms = [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        MinimumRsaKeySizeBits = 3072,
        AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
    };

#pragma warning disable CXMLPQC001
    /// <summary>Gets CNSA 2.0 <see cref="AsicVerificationOptions"/> (<c>ML-DSA-87</c>, <c>SHA-384/512</c> digests).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static AsicVerificationOptions Cnsa20 { get; } = new()
    {
        AllowedSignatureAlgorithmUris = [XmlSecurityAlgorithmUris.MlDsa87],
        CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        AllowedDigestAlgorithms = [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        MinimumRsaKeySizeBits = 3072,
        AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
    };

    /// <summary>Gets post-quantum <see cref="AsicVerificationOptions"/> (<c>ML-DSA-65/87</c>, <c>SHA-384/512</c> digests).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static AsicVerificationOptions PostQuantum { get; } = new()
    {
        AllowedSignatureAlgorithmUris = [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        AllowedDigestAlgorithms = [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        MinimumRsaKeySizeBits = 3072,
        AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
    };
#pragma warning restore CXMLPQC001

    /// <summary>Gets or initializes the optional expected container kind (<see cref="AsicContainerKind.AsicS"/> or <see cref="AsicContainerKind.AsicE"/>).</summary>
    public AsicContainerKind? ExpectedKind { get; init; }

    /// <summary>Gets or initializes the minimum required XAdES Baseline level (default <see cref="XadesLevel.BaselineB"/>).</summary>
    public XadesLevel MinimumLevel { get; init; } = XadesLevel.BaselineB;

    /// <summary>Gets or initializes the optional allowed signature algorithm allowlist.</summary>
    public IReadOnlyList<XmlSignatureAlgorithm>? AllowedSignatureAlgorithms { get; init; }

    /// <summary>Gets or initializes optional URI-keyed signature algorithm allowlist (for example, ML-DSA). When set, overrides <see cref="AllowedSignatureAlgorithms"/>.</summary>
    public IReadOnlyList<string>? AllowedSignatureAlgorithmUris { get; init; }

    /// <summary>Gets or initializes the optional per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; init; } = XmlCryptoProviderSet.Empty;

    /// <summary>Gets or initializes the optional allowed digest algorithm allowlist.</summary>
    public IReadOnlyList<XmlDigestAlgorithm>? AllowedDigestAlgorithms { get; init; }

    /// <summary>Gets or initializes the optional allowed canonicalization algorithm allowlist.</summary>
    public IReadOnlyList<XmlCanonicalizationAlgorithm>? AllowedCanonicalizationAlgorithms { get; init; }

    /// <summary>Gets or initializes the minimum permitted RSA key size in bits (default 2048, minimum 2048).</summary>
    public int MinimumRsaKeySizeBits
    {
        get => _minimumRsaKeySizeBits;
        init
        {
            if (value < 2048)
                throw new ArgumentOutOfRangeException(nameof(value), "Minimum RSA key size must be at least 2048 bits.");
            _minimumRsaKeySizeBits = value;
        }
    }

    /// <summary>Gets or initializes the allowlisted NIST elliptic curves for ECDSA verification (default P-256, P-384, P-521).</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves { get; init; } = XmlKeyConstraintPolicy.Default.AllowedEcCurves;

    /// <summary>Gets or initializes the trust policy for RFC 3161 TSA certificates.</summary>
    public IXmlSignerTrustPolicy? TimestampTrustPolicy { get; init; }

    /// <summary>Gets or initializes an optional custom timestamp trust validator.</summary>
    public IXadesTimestampTrustValidator? TimestampTrustValidator { get; init; }

    /// <summary>Gets or initializes the trust policy for embedded CRL/OCSP responder signatures.</summary>
    public IXmlSignerTrustPolicy? RevocationTrustPolicy { get; init; }

    /// <summary>Gets or initializes whether embedded CRL/OCSP values must have verified issuer signatures (default <see langword="true"/>).</summary>
    public bool RequireRevocationSignatures { get; init; } = true;

    /// <summary>Gets or initializes an optional explicit UTC evaluation time.</summary>
    public DateTimeOffset? EvaluationTimeUtc { get; init; }

    /// <summary>Gets or initializes bounded ASiC resource limits.</summary>
    public AsicLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }
}

/// <summary>Immutable summary returned by <see cref="AsicContainerReader"/> after full structural and cryptographic verification.</summary>
public sealed class AsicVerificationResult
{
    /// <summary>Gets the verified ASiC container profile.</summary>
    public AsicContainerKind Kind { get; }

    /// <summary>Gets the verified stored-first <c>mimetype</c> media type string.</summary>
    public string MediaType { get; }

    /// <summary>Gets whether <c>META-INF/manifest.xml</c> was present and validated.</summary>
    public bool ManifestPresent { get; }

    /// <summary>Gets the verified payload entries (excluding <c>mimetype</c> and <c>META-INF/</c> entries).</summary>
    public IReadOnlyList<AsicVerifiedEntry> Entries { get; }

    /// <summary>Gets the verified <c>META-INF/signatures*.xml</c> entry paths.</summary>
    public IReadOnlyList<string> SignatureFiles { get; }

    /// <summary>Gets the verified XAdES results for every signature in the container.</summary>
    public IReadOnlyList<XadesVerificationResult> SignatureResults { get; }

    /// <summary>Gets the total verified uncompressed payload byte count.</summary>
    public long TotalVerifiedPayloadBytes { get; }

    /// <summary>Initializes a new <see cref="AsicVerificationResult"/>.</summary>
    public AsicVerificationResult(
        AsicContainerKind kind,
        string mediaType,
        bool manifestPresent,
        IReadOnlyList<AsicVerifiedEntry> entries,
        IReadOnlyList<string> signatureFiles,
        IReadOnlyList<XadesVerificationResult> signatureResults,
        long totalVerifiedPayloadBytes)
    {
        Kind = kind;
        MediaType = mediaType;
        ManifestPresent = manifestPresent;
        Entries = entries is ImmutableArray<AsicVerifiedEntry> ia ? ia : [.. entries];
        SignatureFiles = signatureFiles is ImmutableArray<string> sf ? sf : [.. signatureFiles];
        SignatureResults = signatureResults is ImmutableArray<XadesVerificationResult> sr ? sr : [.. signatureResults];
        TotalVerifiedPayloadBytes = totalVerifiedPayloadBytes;
    }
}
