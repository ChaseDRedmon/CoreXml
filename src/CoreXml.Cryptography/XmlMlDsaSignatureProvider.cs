using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

/// <summary>
/// Post-quantum XMLDSig signature algorithm provider for FIPS 204 <c>ML-DSA-44</c>, <c>ML-DSA-65</c>, and <c>ML-DSA-87</c>
/// built directly on .NET 10 / .NET 11 BCL <see cref="MLDsa"/> (zero third-party native crypto libraries).
/// Gated by <c>CXMLPQC001</c> while <c>draft-eastlake-rfc9231bis</c> finalizes and cross-implementation interop completes.
/// </summary>
[Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
public sealed class XmlMlDsaSignatureProvider : IXmlSignatureAlgorithmProvider
{
    /// <summary>Maximum permitted <c>dsig-more:SignatureContext</c> byte length per FIPS 204.</summary>
    public const int MaxContextBytes = 255;

    private readonly ImmutableArray<XmlAlgorithmUri> _supportedAlgorithms;
    private readonly ImmutableHashSet<string> _supportedUris;

    /// <summary>Gets a provider supporting <c>ML-DSA-44</c>, <c>ML-DSA-65</c>, and <c>ML-DSA-87</c>.</summary>
    public static XmlMlDsaSignatureProvider Default { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlDsa44,
        XmlSecurityAlgorithmUris.MlDsa65,
        XmlSecurityAlgorithmUris.MlDsa87,
    ]);

    /// <summary>Gets a provider supporting <c>ML-DSA-65</c> and <c>ML-DSA-87</c>.</summary>
    public static XmlMlDsaSignatureProvider PostQuantumDefault { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlDsa65,
        XmlSecurityAlgorithmUris.MlDsa87,
    ]);

    /// <summary>Gets a CNSA 2.0 provider supporting <c>ML-DSA-87</c> exclusively.</summary>
    public static XmlMlDsaSignatureProvider Cnsa20 { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlDsa87,
    ]);

    /// <summary>Initializes a new <see cref="XmlMlDsaSignatureProvider"/> restricted to the specified ML-DSA algorithm URIs.</summary>
    public XmlMlDsaSignatureProvider(IEnumerable<string> allowedAlgorithmUris)
    {
        ArgumentNullException.ThrowIfNull(allowedAlgorithmUris);
        var list = ImmutableArray.CreateBuilder<XmlAlgorithmUri>();
        var set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string uri in allowedAlgorithmUris)
        {
            if (!TryMapAlgorithm(uri, out _, out _))
                throw new ArgumentException($"Unsupported ML-DSA algorithm URI '{uri}'.", nameof(allowedAlgorithmUris));
            if (set.Add(uri))
                list.Add(new XmlAlgorithmUri(uri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Preview));
        }
        if (list.Count == 0)
            throw new ArgumentException("At least one ML-DSA algorithm URI must be allowed.", nameof(allowedAlgorithmUris));
        _supportedAlgorithms = list.ToImmutable();
        _supportedUris = set.ToImmutable();
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supportedAlgorithms;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        !string.IsNullOrEmpty(algorithmUri) && _supportedUris.Contains(algorithmUri);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) =>
        Supports(algorithmUri) && PqBclInterop.IsMlDsaSupported;

    /// <inheritdoc/>
    public bool AllowsSignatureMethodParameters(string algorithmUri) => Supports(algorithmUri);

    /// <inheritdoc/>
    public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) =>
        TryMapAlgorithm(algorithmUri, out _, out int expectedSigLen) &&
        Supports(algorithmUri) &&
        signatureByteLength == expectedSigLen;

    /// <inheritdoc/>
    public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (!TryMapAlgorithm(algorithmUri, out MLDsaAlgorithm expectedAlg, out _) || !Supports(algorithmUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
        if (!PqBclInterop.IsMlDsaSupported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_MLDSA");

        MLDsa? key = AcquireSigningKey(credentials, out bool dispose);
        if (key is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE");
        try
        {
            if (key.Algorithm != expectedAlg)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_KEY_ALG_MISMATCH");
        }
        finally
        {
            if (dispose)
                key.Dispose();
        }
    }

    /// <inheritdoc/>
    public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!TryMapAlgorithm(algorithmUri, out MLDsaAlgorithm expectedAlg, out _) || !Supports(algorithmUri))
            return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
        if (!PqBclInterop.IsMlDsaSupported)
            return XmlTrustDecision.Untrusted("CXML_SEC_UNSUPPORTED_PROVIDER_MLDSA");

        using MLDsa? pub = PqBclInterop.GetMlDsaPublicKey(certificate);
        if (pub is null)
            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
        if (pub.Algorithm != expectedAlg)
            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_ALG_MISMATCH");

        return XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(certificate));
    }

    /// <inheritdoc/>
    public byte[] Sign(
        ReadOnlySpan<byte> canonicalSignedInfo,
        string algorithmUri,
        XmlSigningCredentials credentials,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (!TryMapAlgorithm(algorithmUri, out MLDsaAlgorithm expectedAlg, out int sigLen) || !Supports(algorithmUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
        if (!PqBclInterop.IsMlDsaSupported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_MLDSA");

        ReadOnlySpan<byte> contextBytes = parameters is null ? [] : parameters.ContextBytes.Span;
        if (contextBytes.Length > MaxContextBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_SIGNATURE_CONTEXT");

        MLDsa? key = AcquireSigningKey(credentials, out bool dispose);
        if (key is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE");
        try
        {
            if (key.Algorithm != expectedAlg)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_KEY_ALG_MISMATCH");

            byte[] signature = new byte[sigLen];
            key.SignData(canonicalSignedInfo, signature, contextBytes);
            return signature;
        }
        finally
        {
            if (dispose)
                key.Dispose();
        }
    }

    /// <inheritdoc/>
    public bool Verify(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        string algorithmUri,
        X509Certificate2 signerCertificate,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);
        if (!TryMapAlgorithm(algorithmUri, out MLDsaAlgorithm expectedAlg, out int sigLen) || !Supports(algorithmUri))
            return false;
        if (!PqBclInterop.IsMlDsaSupported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_MLDSA");
        if (signatureBytes.Length != sigLen)
            return false;

        ReadOnlySpan<byte> contextBytes = parameters is null ? [] : parameters.ContextBytes.Span;
        if (contextBytes.Length > MaxContextBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_SIGNATURE_CONTEXT");

        using MLDsa? pub = PqBclInterop.GetMlDsaPublicKey(signerCertificate);
        if (pub is null || pub.Algorithm != expectedAlg)
            return false;

        return pub.VerifyData(canonicalSignedInfo, signatureBytes, contextBytes);
    }

    internal static bool TryMapAlgorithm(string? uri, out MLDsaAlgorithm algorithm, out int signatureSizeBytes)
    {
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlDsa44, StringComparison.Ordinal))
        {
            algorithm = MLDsaAlgorithm.MLDsa44;
            signatureSizeBytes = 2420;
            return true;
        }
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlDsa65, StringComparison.Ordinal))
        {
            algorithm = MLDsaAlgorithm.MLDsa65;
            signatureSizeBytes = 3309;
            return true;
        }
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlDsa87, StringComparison.Ordinal))
        {
            algorithm = MLDsaAlgorithm.MLDsa87;
            signatureSizeBytes = 4627;
            return true;
        }
        algorithm = default!;
        signatureSizeBytes = 0;
        return false;
    }

    private static MLDsa? AcquireSigningKey(XmlSigningCredentials credentials, out bool shouldDispose)
    {
        if (credentials.KeyHandle is MLDsa direct)
        {
            shouldDispose = false;
            return direct;
        }

        if (credentials.Certificate is not null)
        {
            MLDsa? fromCert = PqBclInterop.GetMlDsaPrivateKey(credentials.Certificate);
            if (fromCert is not null)
            {
                shouldDispose = true;
                return fromCert;
            }
        }

        shouldDispose = false;
        return null;
    }
}
