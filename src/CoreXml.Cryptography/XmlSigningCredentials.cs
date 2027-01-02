using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

/// <summary>
/// Opt-in extensibility hook for non-BCL XML signature algorithms (such as Ed25519).
/// Implementations must enforce strict key/signature validation and never weaken profile allowlists.
/// </summary>
public interface IXmlCustomSignatureProvider
{
    /// <summary>Returns <see langword="true"/> when this provider implements <paramref name="algorithm"/>.</summary>
    bool Supports(XmlSignatureAlgorithm algorithm);

    /// <summary>Signs canonical <c>ds:SignedInfo</c> UTF-8 bytes using <paramref name="algorithm"/> and <paramref name="credentials"/>.</summary>
    byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, XmlSignatureAlgorithm algorithm, XmlSigningCredentials credentials);

    /// <summary>Verifies <paramref name="signatureBytes"/> over canonical <c>ds:SignedInfo</c> UTF-8 bytes against <paramref name="signerCertificate"/>.</summary>
    bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, XmlSignatureAlgorithm algorithm, X509Certificate2 signerCertificate);
}

/// <summary>
/// Borrowed signing credentials for XMLDSig generation.
/// Caller-supplied <see cref="RSA"/>, <see cref="ECDsa"/> keys and <see cref="X509Certificate2"/> instances are never exported or disposed by this library.
/// </summary>
public sealed class XmlSigningCredentials
{
    /// <summary>Gets the borrowed RSA private key, if supplied directly.</summary>
    public RSA? RsaPrivateKey { get; }

    /// <summary>Gets the borrowed ECDSA private key, if supplied directly.</summary>
    public ECDsa? EcdsaPrivateKey { get; }

    /// <summary>Gets the optional borrowed X.509 certificate associated with the signing key.</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>Gets the optional opt-in custom signature provider (for example, Ed25519).</summary>
    public IXmlCustomSignatureProvider? CustomSignatureProvider { get; }

    /// <summary>Gets the optional algorithm-agnostic borrowed private key handle (for example, <c>MLDsa</c> or a custom provider handle).</summary>
    public object? KeyHandle { get; }

    /// <summary>Gets the optional algorithm URI associated with <see cref="KeyHandle"/>.</summary>
    public string? KeyAlgorithmUri { get; }

    private XmlSigningCredentials(
        RSA? rsaPrivateKey,
        ECDsa? ecdsaPrivateKey,
        X509Certificate2? certificate,
        IXmlCustomSignatureProvider? customSignatureProvider,
        object? keyHandle = null,
        string? keyAlgorithmUri = null)
    {
        RsaPrivateKey = rsaPrivateKey;
        EcdsaPrivateKey = ecdsaPrivateKey;
        Certificate = certificate;
        CustomSignatureProvider = customSignatureProvider;
        KeyHandle = keyHandle;
        KeyAlgorithmUri = keyAlgorithmUri;
    }

    /// <summary>
    /// Creates signing credentials backed by an algorithm-agnostic borrowed private key handle
    /// (for example, a post-quantum or hardware-backed handle) and an optional public <see cref="X509Certificate2"/>.
    /// </summary>
    public static XmlSigningCredentials FromKeyHandle(object privateKeyHandle, string algorithmUri, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKeyHandle);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithmUri);
        return new XmlSigningCredentials(
            rsaPrivateKey: privateKeyHandle as RSA,
            ecdsaPrivateKey: privateKeyHandle as ECDsa,
            certificate,
            customSignatureProvider: null,
            keyHandle: privateKeyHandle,
            keyAlgorithmUri: algorithmUri);
    }

    /// <summary>
    /// Creates signing credentials backed by a borrowed <see cref="MLDsa"/> private key handle
    /// and an optional public <see cref="X509Certificate2"/> for <c>ds:KeyInfo</c> emission.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlSigningCredentials FromMlDsa(MLDsa privateKey, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        string uri = privateKey.Algorithm == MLDsaAlgorithm.MLDsa44
            ? XmlSecurityAlgorithmUris.MlDsa44
            : privateKey.Algorithm == MLDsaAlgorithm.MLDsa65
                ? XmlSecurityAlgorithmUris.MlDsa65
                : privateKey.Algorithm == MLDsaAlgorithm.MLDsa87
                    ? XmlSecurityAlgorithmUris.MlDsa87
                    : throw new ArgumentException($"Unsupported ML-DSA algorithm '{privateKey.Algorithm.Name}'.", nameof(privateKey));
        return FromKeyHandle(privateKey, uri, certificate);
    }

    /// <summary>
    /// Creates signing credentials backed by a borrowed <see cref="RSA"/> handle (including non-exportable hardware or CNG/OpenSSL keys)
    /// and an optional public <see cref="X509Certificate2"/> for <c>ds:KeyInfo</c> emission.
    /// </summary>
    public static XmlSigningCredentials FromRsa(RSA privateKey, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return new XmlSigningCredentials(privateKey, ecdsaPrivateKey: null, certificate, customSignatureProvider: null);
    }

    /// <summary>
    /// Creates signing credentials backed by a borrowed <see cref="ECDsa"/> handle (NIST P-256/P-384/P-521)
    /// and an optional public <see cref="X509Certificate2"/> for <c>ds:KeyInfo</c> emission.
    /// </summary>
    public static XmlSigningCredentials FromEcdsa(ECDsa privateKey, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return new XmlSigningCredentials(rsaPrivateKey: null, privateKey, certificate, customSignatureProvider: null);
    }

    /// <summary>
    /// Creates signing credentials backed by an opt-in <see cref="IXmlCustomSignatureProvider"/> (for example, Ed25519)
    /// and an optional public <see cref="X509Certificate2"/> for <c>ds:KeyInfo</c> emission.
    /// </summary>
    public static XmlSigningCredentials FromCustomProvider(IXmlCustomSignatureProvider provider, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new XmlSigningCredentials(rsaPrivateKey: null, ecdsaPrivateKey: null, certificate, provider);
    }

    /// <summary>
    /// Creates signing credentials backed by a borrowed <see cref="X509Certificate2"/> containing a private key.
    /// The certificate is never exported or disposed by the library.
    /// </summary>
    public static XmlSigningCredentials FromCertificate(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
            throw new ArgumentException("Signing certificate must have an associated private key.", nameof(certificate));
        return new XmlSigningCredentials(rsaPrivateKey: null, ecdsaPrivateKey: null, certificate, customSignatureProvider: null);
    }

    internal RSA AcquireRsaHandle(out bool shouldDispose)
    {
        if (RsaPrivateKey is not null)
        {
            shouldDispose = false;
            return RsaPrivateKey;
        }

        RSA? key = (Certificate?.GetRSAPrivateKey()) ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE");
        shouldDispose = true;
        return key;
    }

    internal ECDsa AcquireEcdsaHandle(out bool shouldDispose)
    {
        if (EcdsaPrivateKey is not null)
        {
            shouldDispose = false;
            return EcdsaPrivateKey;
        }

        ECDsa? key = (Certificate?.GetECDsaPrivateKey()) ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE");
        shouldDispose = true;
        return key;
    }
}

/// <summary>Options controlling bounded enveloped XMLDSig signing behavior.</summary>
public sealed class XmlSigningOptions
{
    private readonly XmlSignatureProfile _profile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;
    private readonly XmlSignatureAlgorithm _signatureAlgorithm = XmlSignatureAlgorithm.RsaSha256;
    private readonly XmlDigestAlgorithm _digestAlgorithm = XmlDigestAlgorithm.Sha256;
    private readonly bool _hasExplicitSignatureAlgorithm;
    private readonly bool _hasExplicitDigestAlgorithm;
    private readonly string? _signatureAlgorithmUri;
    private readonly string? _digestAlgorithmUri;
    private readonly XmlCanonicalizationAlgorithm _canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
    private readonly ImmutableArray<string> _inclusiveNamespacePrefixes = [];

    /// <summary>Gets the default signing options using <see cref="XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1"/>.</summary>
    public static XmlSigningOptions Default { get; } = new();

    /// <summary>Initializes a new <see cref="XmlSigningOptions"/> instance.</summary>
    public XmlSigningOptions()
    {
    }

    private XmlSigningOptions(XmlSigningOptions source, XmlSecurityLimits limits)
    {
        _profile = source._profile;
        _limits = limits;
        _signatureAlgorithm = source._signatureAlgorithm;
        _digestAlgorithm = source._digestAlgorithm;
        _hasExplicitSignatureAlgorithm = source._hasExplicitSignatureAlgorithm;
        _hasExplicitDigestAlgorithm = source._hasExplicitDigestAlgorithm;
        _signatureAlgorithmUri = source._signatureAlgorithmUri;
        _digestAlgorithmUri = source._digestAlgorithmUri;
        _canonicalizationAlgorithm = source._canonicalizationAlgorithm;
        _inclusiveNamespacePrefixes = source._inclusiveNamespacePrefixes;
        IncludeKeyInfoCertificate = source.IncludeKeyInfoCertificate;
        AdditionalKeyInfoCertificates = source.AdditionalKeyInfoCertificates;
        KeyName = source.KeyName;
        SignatureId = source.SignatureId;
        SignatureValueId = source.SignatureValueId;
        CustomSignatureProvider = source.CustomSignatureProvider;
        SignatureMethodParameters = source.SignatureMethodParameters;
        AllowedNestedSignatureParent = source.AllowedNestedSignatureParent;
    }

    /// <summary>Returns a copy of these signing options enforcing <paramref name="limits"/> while preserving explicit algorithm selections.</summary>
    public XmlSigningOptions WithLimits(XmlSecurityLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return new XmlSigningOptions(this, limits);
    }

    /// <summary>Gets or initializes the immutable signature profile enforced during signing.</summary>
    public XmlSignatureProfile Profile
    {
        get => _profile;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _profile = value;
        }
    }

    /// <summary>Gets or initializes the bounded resource limits enforced during preflight and canonicalization.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes the signature algorithm to emit (must be permitted by <see cref="Profile"/>).</summary>
    public XmlSignatureAlgorithm SignatureAlgorithm
    {
        get => _signatureAlgorithm;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _signatureAlgorithm = value;
            _hasExplicitSignatureAlgorithm = true;
        }
    }

    /// <summary>Gets or initializes the reference digest algorithm to emit (must be permitted by <see cref="Profile"/>).</summary>
    public XmlDigestAlgorithm DigestAlgorithm
    {
        get => _digestAlgorithm;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _digestAlgorithm = value;
            _hasExplicitDigestAlgorithm = true;
        }
    }

    /// <summary>Gets or initializes an optional URI-keyed signature algorithm to emit (overrides <see cref="SignatureAlgorithm"/> when set; inherits <see cref="XmlSignatureProfile.OutboundSignatureAlgorithmUri"/> when omitted).</summary>
    public string? SignatureAlgorithmUri
    {
        get => _signatureAlgorithmUri;
        init
        {
            if (value is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _signatureAlgorithmUri = value;
        }
    }

    /// <summary>Gets or initializes an optional URI-keyed digest algorithm to emit (overrides <see cref="DigestAlgorithm"/> when set; inherits <see cref="XmlSignatureProfile.OutboundDigestAlgorithmUri"/> when omitted).</summary>
    public string? DigestAlgorithmUri
    {
        get => _digestAlgorithmUri;
        init
        {
            if (value is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _digestAlgorithmUri = value;
        }
    }

    internal string ResolveSignatureAlgorithmUri() =>
        _signatureAlgorithmUri ??
        (_hasExplicitSignatureAlgorithm
            ? XmlSecurityAlgorithmUris.GetUri(_signatureAlgorithm)
            : _profile.OutboundSignatureAlgorithmUri);

    internal string ResolveDigestAlgorithmUri() =>
        _digestAlgorithmUri ??
        (_hasExplicitDigestAlgorithm
            ? XmlSecurityAlgorithmUris.GetUri(_digestAlgorithm)
            : _profile.OutboundDigestAlgorithmUri);

    /// <summary>Gets or initializes the canonicalization algorithm to emit (must be permitted by <see cref="Profile"/>).</summary>
    public XmlCanonicalizationAlgorithm CanonicalizationAlgorithm
    {
        get => _canonicalizationAlgorithm;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _canonicalizationAlgorithm = value;
        }
    }

    /// <summary>Gets or initializes whether to embed the signer certificate in <c>ds:KeyInfo/ds:X509Data/ds:X509Certificate</c> when supplied (default <see langword="true"/>).</summary>
    public bool IncludeKeyInfoCertificate { get; init; } = true;

    /// <summary>
    /// Gets or initializes optional additional intermediate X.509 certificates emitted after the leaf signer certificate
    /// inside <c>ds:KeyInfo/ds:X509Data</c> when <see cref="IncludeKeyInfoCertificate"/> is <see langword="true"/>.
    /// Duplicate DER entries are skipped and the total emitted count is capped at <see cref="XmlSecurityLimits.MaxKeyInfoCertificates"/>.
    /// Certificates are borrowed and never disposed by the library.
    /// </summary>
    public IReadOnlyList<X509Certificate2>? AdditionalKeyInfoCertificates { get; init; }

    /// <summary>Gets or initializes an optional non-empty <c>ds:KeyName</c> hint to embed in <c>ds:KeyInfo</c>.</summary>
    public string? KeyName { get; init; }

    /// <summary>Gets or initializes an optional NCName <c>Id</c> attribute to emit on <c>ds:Signature</c>.</summary>
    public string? SignatureId { get; init; }

    /// <summary>Gets or initializes an optional NCName <c>Id</c> attribute to emit on <c>ds:SignatureValue</c>.</summary>
    public string? SignatureValueId { get; init; }

    /// <summary>Gets or initializes an optional opt-in custom signature provider (for example, Ed25519).</summary>
    public IXmlCustomSignatureProvider? CustomSignatureProvider { get; init; }

    /// <summary>Gets or initializes optional <c>ds:SignatureMethod</c> child parameter metadata (for example, ML-DSA context strings).</summary>
    public XmlSignatureMethodParameters? SignatureMethodParameters { get; init; }

    /// <summary>
    /// Gets or initializes an optional parent element selector whose direct child <c>ds:Signature</c>
    /// (e.g., an enveloped signature inside <c>wsse:Security/saml:Assertion</c>) is tolerated during
    /// multi-reference signing or verification without triggering <c>CXML_SEC_MULTIPLE_SIGNATURES</c>.
    /// </summary>
    public XmlTargetSelector? AllowedNestedSignatureParent { get; init; }

    /// <summary>Gets or initializes optional Exclusive C14N <c>InclusiveNamespaces PrefixList</c> tokens (valid NCNames or <c>#default</c>).</summary>
    public IReadOnlyList<string> InclusiveNamespacePrefixes
    {
        get => _inclusiveNamespacePrefixes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string token in value)
            {
                if (string.IsNullOrWhiteSpace(token))
                    throw new ArgumentException("InclusiveNamespaces PrefixList cannot contain empty tokens.", nameof(value));
                if (!string.Equals(token, "#default", StringComparison.Ordinal) && !XmlName.IsValidNCName(token))
                {
                    throw new ArgumentException($"Invalid Exclusive C14N prefix token '{token}'.", nameof(value));
                }
                if (seen.Add(token))
                    builder.Add(token);
            }
            _inclusiveNamespacePrefixes = builder.ToImmutable();
        }
    }
}

/// <summary>Options controlling bounded enveloped XMLDSig verification behavior.</summary>
public sealed class XmlVerificationOptions
{
    private readonly XmlSignatureProfile _profile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;

    /// <summary>Gets the default verification options using <see cref="XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1"/>.</summary>
    public static XmlVerificationOptions Default { get; } = new();

    /// <summary>Gets or initializes the immutable signature profile enforced during verification.</summary>
    public XmlSignatureProfile Profile
    {
        get => _profile;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _profile = value;
        }
    }

    /// <summary>Gets or initializes the bounded resource limits enforced before and during verification.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes an optional bounded concurrent admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes an optional opt-in custom signature provider (for example, Ed25519).</summary>
    public IXmlCustomSignatureProvider? CustomSignatureProvider { get; init; }

    /// <summary>Gets or initializes optional <c>ds:SignatureMethod</c> child parameter metadata (for example, ML-DSA context strings).</summary>
    public XmlSignatureMethodParameters? SignatureMethodParameters { get; init; }

    /// <summary>
    /// Gets or initializes an optional parent element selector whose direct child <c>ds:Signature</c>
    /// (e.g., an enveloped signature inside <c>wsse:Security/saml:Assertion</c>) is tolerated during
    /// multi-reference signing or verification without triggering <c>CXML_SEC_MULTIPLE_SIGNATURES</c>.
    /// </summary>
    public XmlTargetSelector? AllowedNestedSignatureParent { get; init; }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every verification outcome.</summary>
    public Action<XmlSecurityAuditEvent>? AuditCallback { get; init; }

    /// <summary>
    /// Gets or initializes an optional opt-in resolver for <c>wsse:SecurityTokenReference</c> elements inside <c>ds:KeyInfo</c>.
    /// Returned certificates are treated strictly as untrusted candidate hints and still require trust policy evaluation and cryptographic verification.
    /// </summary>
    public IXmlSecurityTokenReferenceResolver? SecurityTokenReferenceResolver { get; init; }

    /// <summary>
    /// Gets or initializes whether same-document <c>#id</c> references to <c>wsse:BinarySecurityToken</c>
    /// (<c>#X509v3</c>, <c>Base64Binary</c>) are resolved as untrusted candidate hints (default <see langword="false"/>).
    /// </summary>
    public bool ResolveSameDocumentWsseBinarySecurityTokens { get; init; }

    /// <summary>
    /// Gets or initializes whether <c>wsse:KeyIdentifier</c> with <c>#ThumbprintSHA1</c> is permitted strictly as a
    /// constant-time candidate key lookup hint (default <see langword="false"/>). Never weakens signature or digest algorithm policies.
    /// </summary>
    public bool AllowWsseThumbprintSha1KeyHint { get; init; }
}
