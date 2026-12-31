using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.XAdES;

/// <summary>Identifies the ETSI EN 319 132-1 V1.3.1 XAdES Baseline profile level.</summary>
public enum XadesLevel
{
    /// <summary>XAdES-B-B: basic electronic signature with <c>SigningTime</c> and <c>SigningCertificateV2</c>.</summary>
    BaselineB = 0,

    /// <summary>XAdES-B-T: adds RFC 3161 <c>SignatureTimeStamp</c> over canonicalized <c>ds:SignatureValue</c>.</summary>
    BaselineT = 1,

    /// <summary>XAdES-B-LT: adds embedded <c>CertificateValues</c> and <c>RevocationValues</c> (CRL/OCSP DER).</summary>
    BaselineLT = 2,

    /// <summary>XAdES-B-LTA: adds <c>xades141:ArchiveTimeStamp</c> covering signed data, signature, and validation material.</summary>
    BaselineLTA = 3,
}

/// <summary>Identifies the XAdES signature packaging mode.</summary>
public enum XadesPackaging
{
    /// <summary>Signature is embedded as a direct child of the signed XML document root element.</summary>
    Enveloped = 0,

    /// <summary>Signature is standalone and references caller-supplied detached content.</summary>
    Detached = 1,

    /// <summary>Signature wraps the signed XML payload inside a <c>ds:Object</c> child element.</summary>
    Enveloping = 2,
}

/// <summary>Immutable bounded resource limits enforced by XAdES signing and verification.</summary>
public sealed record XadesLimits
{
    private const int MaxAllowedDepth = 1024;
    private const int MaxAllowedNamespaceBindings = 1024;
    private const int MaxAllowedUnsignedProperties = 256;
    private const int MaxAllowedCandidateVerificationAttempts = 256;

    /// <summary>Gets the default conservative XAdES resource limits.</summary>
    public static XadesLimits Default { get; } = new();

    private readonly int _maxInputBytes = 2 * 1024 * 1024;
    private readonly int _maxDecodedCharacters = 2 * 1024 * 1024;
    private readonly int _maxDepth = 64;
    private readonly int _maxAttributesPerElement = 64;
    private readonly int _maxNamespaceBindings = 64;
    private readonly int _maxIdsInDocument = 256;
    private readonly int _maxReferences = 16;
    private readonly int _maxObjects = 16;
    private readonly int _maxCertificateCount = 16;
    private readonly int _maxCertificateDerBytes = 64 * 1024;
    private readonly int _maxCrlCount = 8;
    private readonly int _maxCrlDerBytes = 1 * 1024 * 1024;
    private readonly int _maxOcspCount = 8;
    private readonly int _maxOcspDerBytes = 128 * 1024;
    private readonly int _maxTimestampCount = 8;
    private readonly int _maxTimestampDerBytes = 128 * 1024;
    private readonly int _maxUnsignedProperties = 32;
    private readonly int _maxCandidateVerificationAttempts = 16;
    private readonly int _maxDecodedBase64Bytes = 4 * 1024 * 1024;
    private readonly int _maxExpandedCanonicalBytes = 4 * 1024 * 1024;
    private readonly long _maxAggregateWorkUnits = 2_000_000;
    private readonly long? _maxDetachedPayloadBytes;

    /// <summary>Gets the maximum permitted input XML byte length (default 2 MiB, sized to fit a Base64-encoded 1 MiB CRL).</summary>
    public int MaxInputBytes { get => _maxInputBytes; init => _maxInputBytes = RequirePositive(value, nameof(MaxInputBytes)); }

    /// <summary>Gets the maximum permitted decoded XML character count (default 2,097,152).</summary>
    public int MaxDecodedCharacters { get => _maxDecodedCharacters; init => _maxDecodedCharacters = RequirePositive(value, nameof(MaxDecodedCharacters)); }

    /// <summary>Gets the maximum permitted XML element nesting depth (default 64, range 1..1024).</summary>
    public int MaxDepth { get => _maxDepth; init => _maxDepth = RequireInRange(value, 1, MaxAllowedDepth, nameof(MaxDepth)); }

    /// <summary>Gets the maximum permitted attributes per XML element (default 64).</summary>
    public int MaxAttributesPerElement { get => _maxAttributesPerElement; init => _maxAttributesPerElement = RequirePositive(value, nameof(MaxAttributesPerElement)); }

    /// <summary>Gets the maximum permitted active namespace declarations (default 64, range 1..1024).</summary>
    public int MaxNamespaceBindings { get => _maxNamespaceBindings; init => _maxNamespaceBindings = RequireInRange(value, 1, MaxAllowedNamespaceBindings, nameof(MaxNamespaceBindings)); }

    /// <summary>Gets the maximum permitted ID attributes in a single document (default 256).</summary>
    public int MaxIdsInDocument { get => _maxIdsInDocument; init => _maxIdsInDocument = RequirePositive(value, nameof(MaxIdsInDocument)); }

    /// <summary>Gets the maximum permitted <c>ds:Reference</c> elements (default 16).</summary>
    public int MaxReferences { get => _maxReferences; init => _maxReferences = RequirePositive(value, nameof(MaxReferences)); }

    /// <summary>Gets the maximum permitted <c>ds:Object</c> elements (default 16).</summary>
    public int MaxObjects { get => _maxObjects; init => _maxObjects = RequirePositive(value, nameof(MaxObjects)); }

    /// <summary>Gets the maximum permitted embedded certificates across <c>KeyInfo</c> and <c>CertificateValues</c> (default 16).</summary>
    public int MaxCertificateCount { get => _maxCertificateCount; init => _maxCertificateCount = RequirePositive(value, nameof(MaxCertificateCount)); }

    /// <summary>Gets the maximum permitted DER byte length per certificate (default 64 KiB).</summary>
    public int MaxCertificateDerBytes { get => _maxCertificateDerBytes; init => _maxCertificateDerBytes = RequirePositive(value, nameof(MaxCertificateDerBytes)); }

    /// <summary>Gets the maximum permitted embedded CRL values (default 8).</summary>
    public int MaxCrlCount { get => _maxCrlCount; init => _maxCrlCount = RequirePositive(value, nameof(MaxCrlCount)); }

    /// <summary>Gets the maximum permitted DER byte length per CRL (default 1 MiB).</summary>
    public int MaxCrlDerBytes { get => _maxCrlDerBytes; init => _maxCrlDerBytes = RequirePositive(value, nameof(MaxCrlDerBytes)); }

    /// <summary>Gets the maximum permitted embedded OCSP responses (default 8).</summary>
    public int MaxOcspCount { get => _maxOcspCount; init => _maxOcspCount = RequirePositive(value, nameof(MaxOcspCount)); }

    /// <summary>Gets the maximum permitted DER byte length per OCSP response (default 128 KiB).</summary>
    public int MaxOcspDerBytes { get => _maxOcspDerBytes; init => _maxOcspDerBytes = RequirePositive(value, nameof(MaxOcspDerBytes)); }

    /// <summary>Gets the maximum permitted timestamp tokens per signature (default 8).</summary>
    public int MaxTimestampCount { get => _maxTimestampCount; init => _maxTimestampCount = RequirePositive(value, nameof(MaxTimestampCount)); }

    /// <summary>Gets the maximum permitted DER byte length per RFC 3161 timestamp token (default 128 KiB).</summary>
    public int MaxTimestampDerBytes { get => _maxTimestampDerBytes; init => _maxTimestampDerBytes = RequirePositive(value, nameof(MaxTimestampDerBytes)); }

    /// <summary>Gets the maximum permitted child elements inside <c>xades:UnsignedSignatureProperties</c> (default 32, range 1..256).</summary>
    public int MaxUnsignedProperties { get => _maxUnsignedProperties; init => _maxUnsignedProperties = RequireInRange(value, 1, MaxAllowedUnsignedProperties, nameof(MaxUnsignedProperties)); }

    /// <summary>Gets the maximum permitted candidate public-key signature verification attempts (default 16, range 1..256).</summary>
    public int MaxCandidateVerificationAttempts { get => _maxCandidateVerificationAttempts; init => _maxCandidateVerificationAttempts = RequireInRange(value, 1, MaxAllowedCandidateVerificationAttempts, nameof(MaxCandidateVerificationAttempts)); }

    /// <summary>Gets the maximum permitted aggregate decoded Base64 bytes (default 4 MiB).</summary>
    public int MaxDecodedBase64Bytes { get => _maxDecodedBase64Bytes; init => _maxDecodedBase64Bytes = RequirePositive(value, nameof(MaxDecodedBase64Bytes)); }

    /// <summary>Gets the maximum permitted expanded canonical UTF-8 byte output (default 4 MiB).</summary>
    public int MaxExpandedCanonicalBytes { get => _maxExpandedCanonicalBytes; init => _maxExpandedCanonicalBytes = RequirePositive(value, nameof(MaxExpandedCanonicalBytes)); }

    /// <summary>Gets the maximum aggregate work units for XML security preflight (default 2,000,000).</summary>
    public long MaxAggregateWorkUnits { get => _maxAggregateWorkUnits; init => _maxAggregateWorkUnits = RequirePositive(value, nameof(MaxAggregateWorkUnits)); }

    /// <summary>
    /// Gets the optional maximum permitted byte size for individual detached payload resources during signing
    /// while keeping <see cref="MaxInputBytes"/> bounded strictly to signature XML.
    /// Applies directly when set (both tighter and looser than <see cref="MaxInputBytes"/>) and must be between <c>1</c> and <c>int.MaxValue - 1024</c>.
    /// When <see langword="null"/>, <see cref="MaxInputBytes"/> applies.
    /// </summary>
    public long? MaxDetachedPayloadBytes
    {
        get => _maxDetachedPayloadBytes;
        init
        {
            if (value is { } v && (v <= 0 || v > int.MaxValue - 1024))
                throw new ArgumentOutOfRangeException(nameof(value), "MaxDetachedPayloadBytes must be between 1 and int.MaxValue - 1024.");
            _maxDetachedPayloadBytes = value;
        }
    }

    internal XmlSecurityLimits ToXmlSecurityLimits() => new()
    {
        MaxInputBytes = MaxInputBytes,
        MaxDecodedCharacters = MaxDecodedCharacters,
        MaxDepth = MaxDepth,
        MaxAttributesPerElement = MaxAttributesPerElement,
        MaxNamespaceBindings = MaxNamespaceBindings,
        MaxIdsInDocument = MaxIdsInDocument,
        MaxReferences = MaxReferences,
        MaxTransformsPerReference = 4,
        MaxCertificatesInKeyInfo = Math.Max(4, MaxCertificateCount),
        MaxDecodedBase64Bytes = MaxDecodedBase64Bytes,
        MaxExpandedCanonicalBytes = MaxExpandedCanonicalBytes,
        MaxAggregateWorkUnits = MaxAggregateWorkUnits,
        MaxCandidateVerificationAttempts = MaxCandidateVerificationAttempts,
    };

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

/// <summary>Optional <c>xades:DataObjectFormat</c> metadata emitted under <c>xades:SignedDataObjectProperties</c>.</summary>
public sealed record XadesDataObjectFormat
{
    /// <summary>Gets the human-readable description of the signed data object.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the MIME media type (for example, <c>text/xml</c> or <c>application/octet-stream</c>).</summary>
    public string? MimeType { get; init; }

    /// <summary>Gets the optional content encoding identifier.</summary>
    public string? Encoding { get; init; }

    /// <summary>Gets the optional explicit <c>ObjectReference</c> URI (defaults to the signed target reference URI).</summary>
    public string? ObjectReference { get; init; }
}

/// <summary>Describes a target <c>ds:Reference</c> discovered while pre-inspecting a detached binary XAdES signature.</summary>
public sealed class XadesDetachedTargetReference
{
    /// <summary>Gets the declared <c>ds:Reference</c> URI.</summary>
    public string Uri { get; }

    /// <summary>Gets the declared digest algorithm.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Initializes a new <see cref="XadesDetachedTargetReference"/>.</summary>
    public XadesDetachedTargetReference(string uri, XmlDigestAlgorithm digestAlgorithm)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        Uri = uri;
        DigestAlgorithm = digestAlgorithm;
    }
}

/// <summary>Describes an <c>xades141:ArchiveTimeStamp</c> child discovered while pre-inspecting a detached binary XAdES signature.</summary>
public sealed class XadesArchiveTimestampSpec
{
    /// <summary>Gets the zero-based element child index within <c>xades:UnsignedSignatureProperties</c>.</summary>
    public int ChildIndex { get; }

    /// <summary>Gets the digest algorithm declared by the timestamp token message imprint.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Initializes a new <see cref="XadesArchiveTimestampSpec"/>.</summary>
    public XadesArchiveTimestampSpec(int childIndex, XmlDigestAlgorithm digestAlgorithm)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(childIndex);
        ChildIndex = childIndex;
        DigestAlgorithm = digestAlgorithm;
    }
}

/// <summary>Metadata returned by <see cref="XadesVerifier.InspectDetachedBinarySignature"/> for single-pass detached verification.</summary>
public sealed class XadesDetachedBinarySignatureInfo
{
    /// <summary>Gets the non-SignedProperties target references in <c>ds:SignedInfo</c> document order.</summary>
    public IReadOnlyList<XadesDetachedTargetReference> TargetReferences { get; }

    /// <summary>Gets any <c>xades141:ArchiveTimeStamp</c> specs discovered under <c>xades:UnsignedSignatureProperties</c>.</summary>
    public IReadOnlyList<XadesArchiveTimestampSpec> ArchiveTimestamps { get; }

    /// <summary>Initializes a new <see cref="XadesDetachedBinarySignatureInfo"/>.</summary>
    public XadesDetachedBinarySignatureInfo(
        IReadOnlyList<XadesDetachedTargetReference> targetReferences,
        IReadOnlyList<XadesArchiveTimestampSpec> archiveTimestamps)
    {
        ArgumentNullException.ThrowIfNull(targetReferences);
        ArgumentNullException.ThrowIfNull(archiveTimestamps);
        TargetReferences = targetReferences is ImmutableArray<XadesDetachedTargetReference> tr ? tr : [.. targetReferences];
        ArchiveTimestamps = archiveTimestamps is ImmutableArray<XadesArchiveTimestampSpec> ats ? ats : [.. archiveTimestamps];
    }
}

/// <summary>Represents a precomputed raw-octet digest supplied to <see cref="XadesVerifier.VerifyDetachedBinaryPrehashed"/>.</summary>
public sealed class XadesDetachedReferenceDigest
{
    /// <summary>Gets the detached reference URI.</summary>
    public string Uri { get; }

    /// <summary>Gets the digest algorithm used to compute <see cref="Digest"/>.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the computed raw digest bytes.</summary>
    public ReadOnlyMemory<byte> Digest { get; }

    /// <summary>Initializes a new <see cref="XadesDetachedReferenceDigest"/>.</summary>
    public XadesDetachedReferenceDigest(string uri, XmlDigestAlgorithm digestAlgorithm, ReadOnlyMemory<byte> digest)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        if (digest.IsEmpty)
            throw new ArgumentException("Digest bytes cannot be empty.", nameof(digest));
        Uri = uri;
        DigestAlgorithm = digestAlgorithm;
        Digest = digest;
    }
}

/// <summary>Request passed to <see cref="IXadesTimestampClient"/> to obtain an RFC 3161 timestamp token offline or via caller-managed transport.</summary>
public sealed class XadesTimestampRequest
{
    /// <summary>Gets the computed message imprint digest bytes.</summary>
    public ReadOnlyMemory<byte> MessageImprint { get; }

    /// <summary>Gets the digest algorithm used to compute <see cref="MessageImprint"/>.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the optional caller-supplied nonce bytes.</summary>
    public ReadOnlyMemory<byte> Nonce { get; }

    /// <summary>Gets the optional requested policy OID.</summary>
    public string? PolicyOid { get; }

    /// <summary>Gets the optional hint timestamp in UTC (for deterministic offline timestampers).</summary>
    public DateTimeOffset? RequestedTimeUtc { get; }

    /// <summary>Initializes a new <see cref="XadesTimestampRequest"/>.</summary>
    public XadesTimestampRequest(
        ReadOnlyMemory<byte> messageImprint,
        XmlDigestAlgorithm digestAlgorithm,
        ReadOnlyMemory<byte> nonce = default,
        string? policyOid = null,
        DateTimeOffset? requestedTimeUtc = null)
    {
        if (messageImprint.IsEmpty)
            throw new ArgumentException("Message imprint cannot be empty.", nameof(messageImprint));
        if (!XadesConstants.IsAllowedDigestAlgorithm(digestAlgorithm))
            throw new ArgumentOutOfRangeException(nameof(digestAlgorithm), "Unsupported or disallowed timestamp digest algorithm.");
        if (messageImprint.Length != XadesConstants.GetDigestLength(digestAlgorithm))
            throw new ArgumentException("Message imprint length does not match the digest algorithm.", nameof(messageImprint));

        MessageImprint = messageImprint.ToArray();
        DigestAlgorithm = digestAlgorithm;
        Nonce = nonce.IsEmpty ? ReadOnlyMemory<byte>.Empty : nonce.ToArray();
        PolicyOid = policyOid;
        RequestedTimeUtc = requestedTimeUtc?.ToUniversalTime();
    }
}

/// <summary>
/// Offline-first hook supplying RFC 3161 CMS <c>ContentInfo</c>/<c>SignedData</c>/<c>TSTInfo</c> DER tokens
/// for XAdES-B-T and XAdES-B-LTA signing. The library never performs ambient HTTP calls.
/// </summary>
public interface IXadesTimestampClient
{
    /// <summary>Returns a DER-encoded RFC 3161 timestamp token for the supplied <paramref name="request"/>.</summary>
    ValueTask<ReadOnlyMemory<byte>> RequestTimestampAsync(XadesTimestampRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Parsed RFC 3161 timestamp token metadata extracted from CMS <c>SignedData</c>/<c>TSTInfo</c>.</summary>
public sealed class XadesTimestampInfo
{
    /// <summary>Gets the digest algorithm declared in <c>TSTInfo.messageImprint</c>.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the message imprint digest bytes.</summary>
    public ReadOnlyMemory<byte> MessageImprint { get; }

    /// <summary>Gets the timestamp generation time in UTC.</summary>
    public DateTimeOffset GenTimeUtc { get; }

    /// <summary>Gets the big-endian serial number bytes of the timestamp token.</summary>
    public ReadOnlyMemory<byte> SerialNumber { get; }

    /// <summary>Gets the TSA policy OID.</summary>
    public string PolicyOid { get; }

    /// <summary>Gets the DER bytes of the embedded TSA signing certificate.</summary>
    public ReadOnlyMemory<byte> TsaCertificateDer { get; }

    /// <summary>Gets the raw DER bytes of the CMS <c>ContentInfo</c> timestamp token.</summary>
    public ReadOnlyMemory<byte> RawTokenDer { get; }

    /// <summary>Initializes a new <see cref="XadesTimestampInfo"/>.</summary>
    public XadesTimestampInfo(
        XmlDigestAlgorithm digestAlgorithm,
        ReadOnlyMemory<byte> messageImprint,
        DateTimeOffset genTimeUtc,
        ReadOnlyMemory<byte> serialNumber,
        string policyOid,
        ReadOnlyMemory<byte> tsaCertificateDer,
        ReadOnlyMemory<byte> rawTokenDer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyOid);
        DigestAlgorithm = digestAlgorithm;
        MessageImprint = messageImprint.ToArray();
        GenTimeUtc = genTimeUtc.ToUniversalTime();
        SerialNumber = serialNumber.ToArray();
        PolicyOid = policyOid;
        TsaCertificateDer = tsaCertificateDer.ToArray();
        RawTokenDer = rawTokenDer.ToArray();
    }
}

/// <summary>Caller-supplied trust validator for RFC 3161 timestamp authority (TSA) certificates and tokens.</summary>
public interface IXadesTimestampTrustValidator
{
    /// <summary>Returns <see langword="true"/> when the cryptographically verified timestamp token and TSA certificate are trusted.</summary>
    bool ValidateTimestampToken(XadesTimestampInfo timestampInfo, X509Certificate2 tsaCertificate, out string diagnosticCode);
}

/// <summary>Immutable offline revocation and certificate chain material embedded into XAdES-B-LT / B-LTA signatures.</summary>
public sealed class XadesRevocationMaterial
{
    private readonly ImmutableArray<ReadOnlyMemory<byte>> _certificates;
    private readonly ImmutableArray<ReadOnlyMemory<byte>> _crls;
    private readonly ImmutableArray<ReadOnlyMemory<byte>> _ocspResponses;

    /// <summary>Gets the DER-encoded X.509 certificates for <c>xades:CertificateValues</c>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Certificates => _certificates;

    /// <summary>Gets the DER-encoded X.509 CRLs for <c>xades:CRLValues</c>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Crls => _crls;

    /// <summary>Gets the DER-encoded RFC 6960 OCSP responses for <c>xades:OCSPValues</c>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> OcspResponses => _ocspResponses;

    /// <summary>Initializes a new <see cref="XadesRevocationMaterial"/> with defensive copies of all DER buffers.</summary>
    public XadesRevocationMaterial(
        IEnumerable<ReadOnlyMemory<byte>>? certificates = null,
        IEnumerable<ReadOnlyMemory<byte>>? crls = null,
        IEnumerable<ReadOnlyMemory<byte>>? ocspResponses = null)
    {
        _certificates = CopyItems(certificates);
        _crls = CopyItems(crls);
        _ocspResponses = CopyItems(ocspResponses);
    }

    private static ImmutableArray<ReadOnlyMemory<byte>> CopyItems(IEnumerable<ReadOnlyMemory<byte>>? source)
    {
        if (source is null)
            return [];
        var builder = ImmutableArray.CreateBuilder<ReadOnlyMemory<byte>>();
        foreach (ReadOnlyMemory<byte> item in source)
        {
            if (item.IsEmpty)
                throw new ArgumentException("DER material entries cannot be empty.", nameof(source));
            builder.Add(item.ToArray());
        }
        return builder.ToImmutable();
    }
}

/// <summary>
/// Offline-first hook supplying DER certificates, CRLs, and OCSP responses for XAdES-B-LT and B-LTA signing.
/// The library never performs ambient HTTP AIA/CRL/OCSP calls.
/// </summary>
public interface IXadesRevocationProvider
{
    /// <summary>Returns offline certificate and revocation DER material for the supplied signer certificate.</summary>
    ValueTask<XadesRevocationMaterial> GetRevocationMaterialAsync(
        X509Certificate2 signerCertificate,
        IReadOnlyList<X509Certificate2> additionalCertificates,
        CancellationToken cancellationToken = default);
}

/// <summary>Options controlling <see cref="XadesSigner"/>.</summary>
public sealed class XadesSigningOptions
{
    private readonly XadesLimits _limits = XadesLimits.Default;
    private readonly int _minimumRsaKeySizeBits = 2048;

    /// <summary>Gets or initializes the target XAdES Baseline level (default <see cref="XadesLevel.BaselineB"/>).</summary>
    public XadesLevel Level { get; init; } = XadesLevel.BaselineB;

    /// <summary>Gets or initializes the signature packaging mode (default <see cref="XadesPackaging.Enveloped"/>).</summary>
    public XadesPackaging Packaging { get; init; } = XadesPackaging.Enveloped;

    /// <summary>Gets or initializes the signature algorithm (default <see cref="XmlSignatureAlgorithm.RsaSha256"/>).</summary>
    public XmlSignatureAlgorithm SignatureAlgorithm { get; init; } = XmlSignatureAlgorithm.RsaSha256;

    /// <summary>Gets or initializes an optional URI-keyed signature algorithm (for example, ML-DSA). Overrides <see cref="SignatureAlgorithm"/> when set.</summary>
    public string? SignatureAlgorithmUri { get; init; }

    /// <summary>Gets or initializes the optional per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; init; } = XmlCryptoProviderSet.Empty;

    /// <summary>Gets or initializes the reference and <c>SigningCertificateV2</c> digest algorithm (default <see cref="XmlDigestAlgorithm.Sha256"/>).</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; init; } = XmlDigestAlgorithm.Sha256;

    /// <summary>Gets or initializes the canonicalization algorithm (default <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments"/>).</summary>
    public XmlCanonicalizationAlgorithm CanonicalizationAlgorithm { get; init; } = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments;

    /// <summary>Gets or initializes the claimed signing time in UTC (defaults to <see cref="DateTimeOffset.UtcNow"/>).</summary>
    public DateTimeOffset? SigningTimeUtc { get; init; }

    /// <summary>Gets or initializes the optional NCName <c>Id</c> for <c>ds:Signature</c>.</summary>
    public string? SignatureId { get; init; }

    /// <summary>Gets or initializes the optional NCName <c>Id</c> for <c>ds:SignatureValue</c>.</summary>
    public string? SignatureValueId { get; init; }

    /// <summary>Gets or initializes the optional NCName <c>Id</c> for <c>xades:SignedProperties</c>.</summary>
    public string? SignedPropertiesId { get; init; }

    /// <summary>Gets or initializes the optional NCName <c>Id</c> for <c>xades:QualifyingProperties</c>.</summary>
    public string? QualifyingPropertiesId { get; init; }

    /// <summary>Gets or initializes the optional NCName <c>Id</c> for the enveloped payload <c>ds:Object</c> in <see cref="XadesPackaging.Enveloping"/> mode.</summary>
    public string? EnvelopingObjectId { get; init; }

    /// <summary>Gets or initializes whether to embed the signer certificate in <c>ds:KeyInfo</c> (default <see langword="true"/>).</summary>
    public bool IncludeKeyInfoCertificate { get; init; } = true;

    /// <summary>Gets or initializes optional <c>xades:DataObjectFormat</c> metadata.</summary>
    public XadesDataObjectFormat? DataObjectFormat { get; init; }

    /// <summary>Gets or initializes the offline-first RFC 3161 timestamp client (required for <see cref="XadesLevel.BaselineT"/> and above).</summary>
    public IXadesTimestampClient? TimestampClient { get; init; }

    /// <summary>Gets or initializes the digest algorithm used for <c>SignatureTimeStamp</c> imprints (defaults to <see cref="DigestAlgorithm"/>).</summary>
    public XmlDigestAlgorithm? TimestampDigestAlgorithm { get; init; }

    /// <summary>Gets or initializes the digest algorithm used for <c>ArchiveTimeStamp</c> imprints (defaults to <see cref="DigestAlgorithm"/>).</summary>
    public XmlDigestAlgorithm? ArchiveTimestampDigestAlgorithm { get; init; }

    /// <summary>Gets or initializes the offline-first revocation provider (required for <see cref="XadesLevel.BaselineLT"/> and above).</summary>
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

    /// <summary>Creates strict classical XAdES signing options (RSA-PSS-SHA384 >= 3072 or ECDSA P-384/P-521, SHA-384 digest).</summary>
    public static XadesSigningOptions CreateStrictClassical(
        XadesLevel level = XadesLevel.BaselineB,
        XadesPackaging packaging = XadesPackaging.Enveloped,
        XmlSignatureAlgorithm signatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments) =>
        new()
        {
            Level = level,
            Packaging = packaging,
            SignatureAlgorithm = signatureAlgorithm,
            DigestAlgorithm = digestAlgorithm,
            CanonicalizationAlgorithm = canonicalizationAlgorithm,
            MinimumRsaKeySizeBits = 3072,
            AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
        };

#pragma warning disable CXMLPQC001
    /// <summary>Creates CNSA 2.0 XAdES signing options (<c>ML-DSA-87</c>, <c>SHA-384</c> digest).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XadesSigningOptions CreateCnsa20(
        XadesLevel level = XadesLevel.BaselineB,
        XadesPackaging packaging = XadesPackaging.Enveloped,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha384,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments) =>
        new()
        {
            Level = level,
            Packaging = packaging,
            SignatureAlgorithmUri = XmlSecurityAlgorithmUris.MlDsa87,
            CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
            DigestAlgorithm = digestAlgorithm,
            CanonicalizationAlgorithm = canonicalizationAlgorithm,
            MinimumRsaKeySizeBits = 3072,
            AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
        };
#pragma warning restore CXMLPQC001

    /// <summary>Gets or initializes bounded XAdES resource limits.</summary>
    public XadesLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }
}

/// <summary>
/// Options controlling offline, zero-network <see cref="XadesVerifier"/> validation.
/// No ambient HTTP/AIA/CRL/OCSP/TSA fetching exists on this type or in the verifier.
/// </summary>
public sealed class XadesVerificationOptions
{
    private static readonly ImmutableArray<XmlSignatureAlgorithm> DefaultSignatureAlgorithms =
    [
        XmlSignatureAlgorithm.RsaSha256,
        XmlSignatureAlgorithm.RsaSha384,
        XmlSignatureAlgorithm.RsaSha512,
        XmlSignatureAlgorithm.RsaPssSha256,
        XmlSignatureAlgorithm.RsaPssSha384,
        XmlSignatureAlgorithm.RsaPssSha512,
        XmlSignatureAlgorithm.EcdsaSha256,
        XmlSignatureAlgorithm.EcdsaSha384,
        XmlSignatureAlgorithm.EcdsaSha512,
    ];

    private static readonly ImmutableArray<XmlDigestAlgorithm> DefaultDigestAlgorithms =
    [
        XmlDigestAlgorithm.Sha256,
        XmlDigestAlgorithm.Sha384,
        XmlDigestAlgorithm.Sha512,
    ];

    private static readonly ImmutableArray<XmlCanonicalizationAlgorithm> DefaultCanonicalizationAlgorithms =
    [
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
    ];

    private readonly ImmutableArray<XmlSignatureAlgorithm> _allowedSignatureAlgorithms = DefaultSignatureAlgorithms;
    private readonly ImmutableArray<XmlDigestAlgorithm> _allowedDigestAlgorithms = DefaultDigestAlgorithms;
    private readonly ImmutableArray<XmlCanonicalizationAlgorithm> _allowedCanonicalizationAlgorithms = DefaultCanonicalizationAlgorithms;
    private readonly XadesLimits _limits = XadesLimits.Default;
    private readonly int _minimumRsaKeySizeBits = 2048;

    /// <summary>Gets default <see cref="XadesVerificationOptions"/> (minimum level <see cref="XadesLevel.BaselineB"/>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassical), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048, P-256, and SHA-256; migrate to StrictClassical.")]
    public static XadesVerificationOptions Default { get; } = new();

    /// <summary>Gets strict classical <see cref="XadesVerificationOptions"/> (RSA >= 3072, P-384/P-521 only, SHA-384/512 digests).</summary>
    public static XadesVerificationOptions StrictClassical { get; } = new()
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
    /// <summary>Gets CNSA 2.0 <see cref="XadesVerificationOptions"/> (<c>ML-DSA-87</c>, <c>SHA-384/512</c> digests).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XadesVerificationOptions Cnsa20 { get; } = new()
    {
        AllowedSignatureAlgorithmUris = [XmlSecurityAlgorithmUris.MlDsa87],
        CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.Cnsa20),
        AllowedDigestAlgorithms = [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        MinimumRsaKeySizeBits = 3072,
        AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
    };

    /// <summary>Gets post-quantum <see cref="XadesVerificationOptions"/> (<c>ML-DSA-65/87</c>, <c>SHA-384/512</c> digests).</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XadesVerificationOptions PostQuantum { get; } = new()
    {
        AllowedSignatureAlgorithmUris = [XmlSecurityAlgorithmUris.MlDsa65, XmlSecurityAlgorithmUris.MlDsa87],
        CryptoProviders = XmlCryptoProviderSet.Empty.WithSignatureProvider(XmlMlDsaSignatureProvider.PostQuantumDefault),
        AllowedDigestAlgorithms = [XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512],
        MinimumRsaKeySizeBits = 3072,
        AllowedEcCurves = XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves,
    };
#pragma warning restore CXMLPQC001

    /// <summary>Gets or initializes optional URI-keyed signature algorithm allowlist (for example, ML-DSA). When set, overrides <see cref="AllowedSignatureAlgorithms"/>.</summary>
    public IReadOnlyList<string>? AllowedSignatureAlgorithmUris { get; init; }

    /// <summary>Gets or initializes the optional per-profile URI-keyed cryptographic provider set.</summary>
    public XmlCryptoProviderSet CryptoProviders { get; init; } = XmlCryptoProviderSet.Empty;

    /// <summary>Gets or initializes the allowlisted NIST elliptic curves for ECDSA verification (default P-256, P-384, P-521).</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves { get; init; } = XmlKeyConstraintPolicy.Default.AllowedEcCurves;

    /// <summary>Gets or initializes the minimum XAdES Baseline level required (default <see cref="XadesLevel.BaselineB"/>).</summary>
    public XadesLevel MinimumLevel { get; init; } = XadesLevel.BaselineB;

    /// <summary>Gets or initializes the optional expected packaging mode.</summary>
    public XadesPackaging? ExpectedPackaging { get; init; }

    /// <summary>Gets or initializes the allowed signature algorithm allowlist.</summary>
    public IReadOnlyList<XmlSignatureAlgorithm> AllowedSignatureAlgorithms
    {
        get => _allowedSignatureAlgorithms;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<XmlSignatureAlgorithm>();
            foreach (XmlSignatureAlgorithm alg in value)
            {
                if (!XadesConstants.IsAllowedSignatureAlgorithm(alg))
                    throw new ArgumentOutOfRangeException(nameof(value), "Weak or unsupported signature algorithm cannot be allowlisted.");
                if (!builder.Contains(alg))
                    builder.Add(alg);
            }
            if (builder.Count == 0)
                throw new ArgumentException("At least one allowed signature algorithm is required.", nameof(value));
            _allowedSignatureAlgorithms = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes the allowed digest algorithm allowlist.</summary>
    public IReadOnlyList<XmlDigestAlgorithm> AllowedDigestAlgorithms
    {
        get => _allowedDigestAlgorithms;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<XmlDigestAlgorithm>();
            foreach (XmlDigestAlgorithm alg in value)
            {
                if (!XadesConstants.IsAllowedDigestAlgorithm(alg))
                    throw new ArgumentOutOfRangeException(nameof(value), "Weak or unsupported digest algorithm cannot be allowlisted.");
                if (!builder.Contains(alg))
                    builder.Add(alg);
            }
            if (builder.Count == 0)
                throw new ArgumentException("At least one allowed digest algorithm is required.", nameof(value));
            _allowedDigestAlgorithms = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes the allowed canonicalization algorithm allowlist.</summary>
    public IReadOnlyList<XmlCanonicalizationAlgorithm> AllowedCanonicalizationAlgorithms
    {
        get => _allowedCanonicalizationAlgorithms;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<XmlCanonicalizationAlgorithm>();
            foreach (XmlCanonicalizationAlgorithm alg in value)
            {
                if (!XadesConstants.IsAllowedCanonicalizationAlgorithm(alg))
                    throw new ArgumentOutOfRangeException(nameof(value), "Unsupported canonicalization algorithm cannot be allowlisted.");
                if (!builder.Contains(alg))
                    builder.Add(alg);
            }
            if (builder.Count == 0)
                throw new ArgumentException("At least one allowed canonicalization algorithm is required.", nameof(value));
            _allowedCanonicalizationAlgorithms = builder.ToImmutable();
        }
    }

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

    /// <summary>Gets or initializes the caller-supplied trust policy for RFC 3161 TSA signing certificates.</summary>
    public IXmlSignerTrustPolicy? TimestampTrustPolicy { get; init; }

    /// <summary>Gets or initializes an optional custom trust validator for RFC 3161 timestamp tokens and TSA certificates.</summary>
    public IXadesTimestampTrustValidator? TimestampTrustValidator { get; init; }

    /// <summary>Gets or initializes an optional trust policy for verifying embedded CRL and OCSP responder signatures.</summary>
    public IXmlSignerTrustPolicy? RevocationTrustPolicy { get; init; }

    /// <summary>Gets or initializes whether embedded CRL/OCSP values must have verified issuer signatures via <see cref="RevocationTrustPolicy"/> (default <see langword="true"/>).</summary>
    public bool RequireRevocationSignatures { get; init; } = true;

    /// <summary>Gets or initializes an optional explicit UTC evaluation time for certificate/timestamp lifetime checks.</summary>
    public DateTimeOffset? EvaluationTimeUtc { get; init; }

    /// <summary>Gets or initializes bounded XAdES resource limits.</summary>
    public XadesLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every verification outcome.</summary>
    public Action<XmlSecurityAuditEvent>? AuditCallback { get; init; }
}

/// <summary>Immutable summary returned by <see cref="XadesVerifier"/> after all required checks succeed.</summary>
public sealed class XadesVerificationResult
{
    /// <summary>Gets a value indicating whether verification succeeded.</summary>
    public bool IsValid { get; } = true;

    /// <summary>Gets the highest verified XAdES Baseline level present in the signature.</summary>
    public XadesLevel VerifiedLevel { get; }

    /// <summary>Gets the verified packaging mode.</summary>
    public XadesPackaging Packaging { get; }

    /// <summary>Gets the verified <c>ds:Signature/@Id</c>.</summary>
    public string SignatureId { get; }

    /// <summary>Gets the optional <c>ds:SignatureValue/@Id</c>.</summary>
    public string? SignatureValueId { get; }

    /// <summary>Gets the verified <c>xades:SignedProperties/@Id</c>.</summary>
    public string SignedPropertiesId { get; }

    /// <summary>Gets the verified signature algorithm.</summary>
    public XmlSignatureAlgorithm SignatureAlgorithm { get; }

    /// <summary>Gets the verified reference digest algorithm.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the verified <c>ds:SignedInfo</c> canonicalization algorithm.</summary>
    public XmlCanonicalizationAlgorithm CanonicalizationAlgorithm { get; }

    /// <summary>Gets the verified signer metadata returned by the trust policy.</summary>
    public XmlVerifiedSigner Signer { get; }

    /// <summary>Gets the claimed <c>xades:SigningTime</c> in UTC if present. This value is NOT an independently verified TSA timestamp.</summary>
    public DateTimeOffset? ClaimedSigningTimeUtc { get; }

    /// <summary>Gets whether at least one <c>xades:SignatureTimeStamp</c> was cryptographically verified and trusted.</summary>
    public bool HasVerifiedSignatureTimestamp => SignatureTimestamps.Count > 0;

    /// <summary>Gets the verified <c>xades:SignatureTimeStamp</c> entries.</summary>
    public IReadOnlyList<XadesTimestampInfo> SignatureTimestamps { get; }

    /// <summary>Gets whether embedded revocation material (<c>CRLValues</c> or <c>OCSPValues</c>) was parsed and validated.</summary>
    public bool HasEmbeddedRevocationData => CrlValueCount > 0 || OcspValueCount > 0;

    /// <summary>Gets the number of validated certificates in <c>xades:CertificateValues</c>.</summary>
    public int CertificateValueCount { get; }

    /// <summary>Gets the number of validated CRLs in <c>xades:CRLValues</c>.</summary>
    public int CrlValueCount { get; }

    /// <summary>Gets the number of validated OCSP responses in <c>xades:OCSPValues</c>.</summary>
    public int OcspValueCount { get; }

    /// <summary>Gets whether at least one <c>xades141:ArchiveTimeStamp</c> was cryptographically verified and trusted.</summary>
    public bool HasVerifiedArchiveTimestamp => ArchiveTimestamps.Count > 0;

    /// <summary>Gets the verified <c>xades141:ArchiveTimeStamp</c> entries.</summary>
    public IReadOnlyList<XadesTimestampInfo> ArchiveTimestamps { get; }

    /// <summary>Gets the verified target reference URI.</summary>
    public string TargetReferenceUri { get; }

    /// <summary>Gets all verified <c>ds:Reference</c> URIs.</summary>
    public IReadOnlyList<string> VerifiedReferenceUris { get; }

    /// <summary>
    /// Gets the canonicalized, cryptographically verified target XML UTF-8 bytes for
    /// <see cref="XadesPackaging.Enveloped"/> and <see cref="XadesPackaging.Enveloping"/> signatures,
    /// or <see cref="ReadOnlyMemory{T}.Empty"/> for <see cref="XadesPackaging.Detached"/> signatures.
    /// Callers should parse authenticated application content strictly from this buffer rather than re-parsing raw input XML.
    /// </summary>
    public ReadOnlyMemory<byte> VerifiedTargetXmlUtf8 { get; }

    /// <summary>Initializes a new <see cref="XadesVerificationResult"/>.</summary>
    public XadesVerificationResult(
        XadesLevel verifiedLevel,
        XadesPackaging packaging,
        string signatureId,
        string? signatureValueId,
        string signedPropertiesId,
        XmlSignatureAlgorithm signatureAlgorithm,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm,
        XmlVerifiedSigner signer,
        DateTimeOffset? claimedSigningTimeUtc,
        IReadOnlyList<XadesTimestampInfo> signatureTimestamps,
        int certificateValueCount,
        int crlValueCount,
        int ocspValueCount,
        IReadOnlyList<XadesTimestampInfo> archiveTimestamps,
        string targetReferenceUri,
        IReadOnlyList<string> verifiedReferenceUris)
        : this(
            verifiedLevel,
            packaging,
            signatureId,
            signatureValueId,
            signedPropertiesId,
            signatureAlgorithm,
            digestAlgorithm,
            canonicalizationAlgorithm,
            signer,
            claimedSigningTimeUtc,
            signatureTimestamps,
            certificateValueCount,
            crlValueCount,
            ocspValueCount,
            archiveTimestamps,
            targetReferenceUri,
            verifiedReferenceUris,
            ReadOnlyMemory<byte>.Empty)
    {
    }

    /// <summary>Initializes a new <see cref="XadesVerificationResult"/> including canonicalized verified target XML bytes.</summary>
    public XadesVerificationResult(
        XadesLevel verifiedLevel,
        XadesPackaging packaging,
        string signatureId,
        string? signatureValueId,
        string signedPropertiesId,
        XmlSignatureAlgorithm signatureAlgorithm,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm,
        XmlVerifiedSigner signer,
        DateTimeOffset? claimedSigningTimeUtc,
        IReadOnlyList<XadesTimestampInfo> signatureTimestamps,
        int certificateValueCount,
        int crlValueCount,
        int ocspValueCount,
        IReadOnlyList<XadesTimestampInfo> archiveTimestamps,
        string targetReferenceUri,
        IReadOnlyList<string> verifiedReferenceUris,
        ReadOnlyMemory<byte> verifiedTargetXmlUtf8)
    {
        VerifiedLevel = verifiedLevel;
        Packaging = packaging;
        SignatureId = signatureId;
        SignatureValueId = signatureValueId;
        SignedPropertiesId = signedPropertiesId;
        SignatureAlgorithm = signatureAlgorithm;
        DigestAlgorithm = digestAlgorithm;
        CanonicalizationAlgorithm = canonicalizationAlgorithm;
        Signer = signer;
        ClaimedSigningTimeUtc = claimedSigningTimeUtc;
        SignatureTimestamps = signatureTimestamps;
        CertificateValueCount = certificateValueCount;
        CrlValueCount = crlValueCount;
        OcspValueCount = ocspValueCount;
        ArchiveTimestamps = archiveTimestamps;
        TargetReferenceUri = targetReferenceUri;
        VerifiedReferenceUris = verifiedReferenceUris;
        VerifiedTargetXmlUtf8 = verifiedTargetXmlUtf8;
    }
}
