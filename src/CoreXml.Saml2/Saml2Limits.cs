using System.Globalization;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

/// <summary>Immutable bounded resource limits enforced across SAML 2.0 protocol, metadata, and binding processing.</summary>
public sealed record Saml2Limits
{
    private const int MaxAllowedDepth = 1024;
    private const int MaxAllowedNamespaceBindings = 1024;
    private const int MaxAllowedCertificatesPerEntity = 256;
    private const int MaxAllowedCandidateVerificationAttempts = 256;
    /// <summary>Gets conservative default limits suitable for WebSSO protocol messages and single-entity metadata.</summary>
    public static Saml2Limits Default { get; } = new();

    /// <summary>Gets bounded limits sized for multi-entity federation metadata bundles (up to 10,000 entities and 64 MiB).</summary>
    public static Saml2Limits FederationMetadata { get; } = new()
    {
        MaxXmlBytes = 64 * 1024 * 1024,
        MaxIdsInDocument = 32_768,
        MaxEntitiesInBundle = 10_000,
        MaxExpandedCanonicalBytes = 96 * 1024 * 1024,
        MaxAggregateWorkUnits = 100_000_000,
        MaxDecodedCharacters = 64 * 1024 * 1024,
        MaxDecodedBase64Bytes = 16 * 1024 * 1024,
        MaxCertificatesInKeyInfo = 20_000,
    };

    private readonly int _maxXmlBytes = 2 * 1024 * 1024;
    private readonly int _maxDecodedCharacters = 2 * 1024 * 1024;
    private readonly int _maxDepth = 32;
    private readonly int _maxAttributesPerElement = 64;
    private readonly int _maxNamespaceBindings = 64;
    private readonly int _maxIdsInDocument = 256;
    private readonly int _maxEntitiesInBundle = 1000;
    private readonly int _maxAttributesPerAssertion = 256;
    private readonly int _maxAttributeValuesPerAttribute = 64;
    private readonly int _maxKeyDescriptorsPerRole = 16;
    private readonly int _maxCertificatesInKeyInfo = 16;
    private readonly int _maxCertificatesPerEntity = 16;
    private readonly int _maxCandidateVerificationAttempts = 16;
    private readonly int _maxEndpointsPerRole = 32;
    private readonly int _maxDecompressedBytes = 256 * 1024;
    private readonly int _maxCompressionRatio = 100;
    private readonly int _maxCompressedBytes = 128 * 1024;
    private readonly int _maxPostBase64Bytes = 1024 * 1024;
    private readonly int _maxDecodedBase64Bytes = 768 * 1024;
    private readonly int _maxExpandedCanonicalBytes = 4 * 1024 * 1024;
    private readonly long _maxAggregateWorkUnits = 1_000_000;

    /// <summary>Gets the maximum permitted XML input size in bytes.</summary>
    public int MaxXmlBytes { get => _maxXmlBytes; init => _maxXmlBytes = RequirePositive(value, nameof(MaxXmlBytes)); }

    /// <summary>Gets the maximum permitted decoded XML character count for crypto preflight.</summary>
    public int MaxDecodedCharacters { get => _maxDecodedCharacters; init => _maxDecodedCharacters = RequirePositive(value, nameof(MaxDecodedCharacters)); }

    /// <summary>Gets the maximum permitted XML element nesting depth (default 32, range 1..1024).</summary>
    public int MaxDepth { get => _maxDepth; init => _maxDepth = RequireInRange(value, 1, MaxAllowedDepth, nameof(MaxDepth)); }

    /// <summary>Gets the maximum permitted attributes per XML element.</summary>
    public int MaxAttributesPerElement { get => _maxAttributesPerElement; init => _maxAttributesPerElement = RequirePositive(value, nameof(MaxAttributesPerElement)); }

    /// <summary>Gets the maximum permitted active XML namespace bindings (default 64, range 1..1024).</summary>
    public int MaxNamespaceBindings { get => _maxNamespaceBindings; init => _maxNamespaceBindings = RequireInRange(value, 1, MaxAllowedNamespaceBindings, nameof(MaxNamespaceBindings)); }

    /// <summary>Gets the maximum permitted <c>ID</c> attributes in a single document.</summary>
    public int MaxIdsInDocument { get => _maxIdsInDocument; init => _maxIdsInDocument = RequirePositive(value, nameof(MaxIdsInDocument)); }

    /// <summary>Gets the maximum permitted <c>md:EntityDescriptor</c> entries inside an <c>md:EntitiesDescriptor</c> bundle.</summary>
    public int MaxEntitiesInBundle { get => _maxEntitiesInBundle; init => _maxEntitiesInBundle = RequirePositive(value, nameof(MaxEntitiesInBundle)); }

    /// <summary>Gets the maximum permitted <c>saml:Attribute</c> entries per assertion.</summary>
    public int MaxAttributesPerAssertion { get => _maxAttributesPerAssertion; init => _maxAttributesPerAssertion = RequirePositive(value, nameof(MaxAttributesPerAssertion)); }

    /// <summary>Gets the maximum permitted <c>saml:AttributeValue</c> entries per attribute.</summary>
    public int MaxAttributeValuesPerAttribute { get => _maxAttributeValuesPerAttribute; init => _maxAttributeValuesPerAttribute = RequirePositive(value, nameof(MaxAttributeValuesPerAttribute)); }

    /// <summary>Gets the maximum permitted <c>md:KeyDescriptor</c> entries per SSO role descriptor.</summary>
    public int MaxKeyDescriptorsPerRole { get => _maxKeyDescriptorsPerRole; init => _maxKeyDescriptorsPerRole = RequirePositive(value, nameof(MaxKeyDescriptorsPerRole)); }

    /// <summary>Gets the maximum permitted <c>ds:X509Certificate</c> elements permitted during XMLDSig preflight.</summary>
    public int MaxCertificatesInKeyInfo { get => _maxCertificatesInKeyInfo; init => _maxCertificatesInKeyInfo = RequirePositive(value, nameof(MaxCertificatesInKeyInfo)); }

    /// <summary>Gets the maximum permitted <c>ds:X509Certificate</c> elements per <c>md:EntityDescriptor</c> (default 16, range 1..256).</summary>
    public int MaxCertificatesPerEntity { get => _maxCertificatesPerEntity; init => _maxCertificatesPerEntity = RequireInRange(value, 1, MaxAllowedCertificatesPerEntity, nameof(MaxCertificatesPerEntity)); }

    /// <summary>Gets the maximum permitted candidate public-key signature verification attempts (default 16, range 1..256).</summary>
    public int MaxCandidateVerificationAttempts { get => _maxCandidateVerificationAttempts; init => _maxCandidateVerificationAttempts = RequireInRange(value, 1, MaxAllowedCandidateVerificationAttempts, nameof(MaxCandidateVerificationAttempts)); }

    /// <summary>Gets the maximum permitted endpoint elements per SSO role descriptor.</summary>
    public int MaxEndpointsPerRole { get => _maxEndpointsPerRole; init => _maxEndpointsPerRole = RequirePositive(value, nameof(MaxEndpointsPerRole)); }

    /// <summary>Gets the maximum permitted decompressed byte count for HTTP-Redirect raw DEFLATE payloads.</summary>
    public int MaxDecompressedBytes { get => _maxDecompressedBytes; init => _maxDecompressedBytes = RequirePositive(value, nameof(MaxDecompressedBytes)); }

    /// <summary>Gets the maximum permitted decompressed-to-compressed ratio for HTTP-Redirect raw DEFLATE inflation.</summary>
    public int MaxCompressionRatio { get => _maxCompressionRatio; init => _maxCompressionRatio = RequirePositive(value, nameof(MaxCompressionRatio)); }

    /// <summary>Gets the maximum permitted compressed byte count for HTTP-Redirect raw DEFLATE payloads.</summary>
    public int MaxCompressedBytes { get => _maxCompressedBytes; init => _maxCompressedBytes = RequirePositive(value, nameof(MaxCompressedBytes)); }

    /// <summary>Gets the maximum permitted Base64 payload byte count for HTTP-POST messages.</summary>
    public int MaxPostBase64Bytes { get => _maxPostBase64Bytes; init => _maxPostBase64Bytes = RequirePositive(value, nameof(MaxPostBase64Bytes)); }

    /// <summary>Gets the maximum permitted aggregate decoded Base64 bytes for crypto preflight.</summary>
    public int MaxDecodedBase64Bytes { get => _maxDecodedBase64Bytes; init => _maxDecodedBase64Bytes = RequirePositive(value, nameof(MaxDecodedBase64Bytes)); }

    /// <summary>Gets the maximum permitted expanded canonical UTF-8 byte count during signing/verification.</summary>
    public int MaxExpandedCanonicalBytes { get => _maxExpandedCanonicalBytes; init => _maxExpandedCanonicalBytes = RequirePositive(value, nameof(MaxExpandedCanonicalBytes)); }

    /// <summary>Gets the maximum aggregate work budget passed to <see cref="XmlSecurityLimits"/>.</summary>
    public long MaxAggregateWorkUnits { get => _maxAggregateWorkUnits; init => _maxAggregateWorkUnits = RequirePositive(value, nameof(MaxAggregateWorkUnits)); }

    /// <summary>Converts these limits to an equivalent <see cref="XmlSecurityLimits"/> instance.</summary>
    public XmlSecurityLimits ToXmlSecurityLimits() => new()
    {
        MaxInputBytes = MaxXmlBytes,
        MaxDecodedCharacters = MaxDecodedCharacters,
        MaxDepth = MaxDepth,
        MaxAttributesPerElement = MaxAttributesPerElement,
        MaxNamespaceBindings = MaxNamespaceBindings,
        MaxIdsInDocument = MaxIdsInDocument,
        MaxCertificatesInKeyInfo = MaxCertificatesInKeyInfo,
        MaxDecodedBase64Bytes = MaxDecodedBase64Bytes,
        MaxExpandedCanonicalBytes = MaxExpandedCanonicalBytes,
        MaxAggregateWorkUnits = MaxAggregateWorkUnits,
        MaxCandidateVerificationAttempts = MaxCandidateVerificationAttempts,
    };

    private static int RequireInRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(name, string.Create(CultureInfo.InvariantCulture, $"Limit must be between {min} and {max}."));
        return value;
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
