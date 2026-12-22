using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.Legacy;

/// <summary>
/// Legacy XML Encryption key transport provider for <c>RSA PKCS#1 v1.5</c> (<c>#rsa-1_5</c>) and
/// <c>RSA-OAEP-MGF1P</c> (<c>#rsa-oaep-mgf1p</c>) backed exclusively by BCL <see cref="RSA"/>.
/// All unwrap failures return uniform <c>CXML_SEC_DECRYPTION_FAILED</c> with <see cref="CryptographicOperations.ZeroMemory"/> cleanup
/// to mitigate Bleichenbacher/MMA adaptive oracle leaks.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted legacy RSA-1.5/RSA-OAEP-MGF1P key transport provider quarantined for explicit partner interoperability.")]
public sealed class XmlLegacyKeyManagementProvider : IXmlKeyManagementProvider
{
    private readonly ImmutableArray<XmlAlgorithmUri> _supported;
    private readonly ImmutableHashSet<string> _supportedUris;

    /// <summary>Gets a provider supporting both <c>#rsa-1_5</c> and <c>#rsa-oaep-mgf1p</c>.</summary>
    public static XmlLegacyKeyManagementProvider Default { get; } = new(
    [
        XmlLegacyAlgorithmUris.Rsa15,
        XmlLegacyAlgorithmUris.RsaOaepMgf1p,
    ]);

    /// <summary>Gets a provider supporting <c>#rsa-1_5</c> exclusively.</summary>
    public static XmlLegacyKeyManagementProvider Rsa15Only { get; } = new([XmlLegacyAlgorithmUris.Rsa15]);

    /// <summary>Gets a provider supporting <c>#rsa-oaep-mgf1p</c> exclusively.</summary>
    public static XmlLegacyKeyManagementProvider RsaOaepMgf1pOnly { get; } = new([XmlLegacyAlgorithmUris.RsaOaepMgf1p]);

    /// <summary>Initializes a new <see cref="XmlLegacyKeyManagementProvider"/> restricted to the specified legacy key transport URIs.</summary>
    public XmlLegacyKeyManagementProvider(IEnumerable<string> allowedAlgorithmUris)
    {
        ArgumentNullException.ThrowIfNull(allowedAlgorithmUris);
        var list = ImmutableArray.CreateBuilder<XmlAlgorithmUri>();
        var set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string uri in allowedAlgorithmUris)
        {
            if (!IsSupportedUri(uri))
                throw new ArgumentException($"Unsupported legacy key management URI '{uri}'.", nameof(allowedAlgorithmUris));
            if (set.Add(uri))
                list.Add(new XmlAlgorithmUri(uri, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Evicted));
        }
        if (list.Count == 0)
            throw new ArgumentException("At least one legacy key management URI must be allowed.", nameof(allowedAlgorithmUris));
        _supported = list.ToImmutable();
        _supportedUris = set.ToImmutable();
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public XmlKeyManagementMode Mode => XmlKeyManagementMode.KeyTransport;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        !string.IsNullOrEmpty(algorithmUri) && _supportedUris.Contains(algorithmUri);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);

    /// <inheritdoc/>
    public XmlWrappedKeyResult WrapKey(
        ReadOnlySpan<byte> cek,
        string algorithmUri,
        XmlEncryptionRecipient recipient,
        XmlKeyManagementContext context)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(context);
        if (!Supports(algorithmUri))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG", "Unsupported legacy key management algorithm URI.");
        if (cek.Length != context.ContentKeyByteLength || cek.Length <= 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY", "Invalid content encryption key length.");

        RSA? rsa = AcquirePublicKey(recipient, out bool dispose);
        if (rsa is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_RECIPIENT_KEY_UNAVAILABLE", "RSA recipient public key is unavailable.");
        try
        {
            if (rsa.KeySize < context.KeyConstraints.MinimumRsaKeySizeBits)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL", "RSA key size is below the required minimum.");

            bool isOaepSha1 = string.Equals(algorithmUri, XmlLegacyAlgorithmUris.RsaOaepMgf1p, StringComparison.Ordinal);
            RSAEncryptionPadding padding = isOaepSha1 ? RSAEncryptionPadding.OaepSHA1 : RSAEncryptionPadding.Pkcs1;
            byte[] wrapped = rsa.Encrypt(cek, padding);
            return new XmlWrappedKeyResult(wrapped, algorithmUri, XmlKeyManagementMode.KeyTransport)
            {
                OaepDigestMethodUri = isOaepSha1 ? XmlLegacyAlgorithmUris.Sha1 : null,
            };
        }
        finally
        {
            if (dispose)
                rsa.Dispose();
        }
    }

    /// <inheritdoc/>
    public string UnwrapKey(
        XmlEncryptedKeyWireData wireData,
        XmlEncryptedKeyHint hint,
        IXmlKeyMaterialResolver keyResolver,
        Span<byte> cekDestination,
        XmlKeyManagementContext context)
    {
        ArgumentNullException.ThrowIfNull(wireData);
        ArgumentNullException.ThrowIfNull(keyResolver);
        ArgumentNullException.ThrowIfNull(context);

        if (!Supports(wireData.EncryptionMethodUri))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG", "Unsupported legacy key management algorithm URI.");

        bool isOaepSha1 = string.Equals(wireData.EncryptionMethodUri, XmlLegacyAlgorithmUris.RsaOaepMgf1p, StringComparison.Ordinal);
        if (!isOaepSha1 && (wireData.OaepDigestMethodUri is not null || wireData.MgfAlgorithmUri is not null))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");
        if (isOaepSha1 &&
            ((wireData.OaepDigestMethodUri is not null && !string.Equals(wireData.OaepDigestMethodUri, XmlLegacyAlgorithmUris.Sha1, StringComparison.Ordinal)) ||
             wireData.MgfAlgorithmUri is not null))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");
        }

        int expectedLen = context.ContentKeyByteLength;
        if (expectedLen <= 0 || cekDestination.Length < expectedLen)
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");

        if (!keyResolver.TryResolveKey(hint, wireData.EncryptionMethodUri, out XmlResolvedKeyMaterial resolved))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");

        RSA? rsa = null;
        bool disposeRsa = false;
        try
        {
            rsa = resolved.PrivateKeyHandle as RSA;
            if (rsa is null && resolved.PrivateKeyHandle is X509Certificate2 cert)
            {
                rsa = cert.GetRSAPrivateKey();
                disposeRsa = rsa is not null;
            }

            if (rsa is null || rsa.KeySize < context.KeyConstraints.MinimumRsaKeySizeBits)
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");

            RSAEncryptionPadding padding = isOaepSha1 ? RSAEncryptionPadding.OaepSHA1 : RSAEncryptionPadding.Pkcs1;
            if (!rsa.TryDecrypt(wireData.WrappedKeyBytes.Span, cekDestination[..expectedLen], padding, out int written) ||
                written != expectedLen)
            {
                CryptographicOperations.ZeroMemory(cekDestination[..expectedLen]);
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");
            }
            return resolved.KeyId;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(cekDestination[..expectedLen]);
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "Decryption failed.");
        }
        finally
        {
            if (disposeRsa)
                rsa?.Dispose();
            if (resolved.OwnsKey && resolved.PrivateKeyHandle is IDisposable owned)
                owned.Dispose();
        }
    }

    private static bool IsSupportedUri(string? uri) =>
        string.Equals(uri, XmlLegacyAlgorithmUris.Rsa15, StringComparison.Ordinal) ||
        string.Equals(uri, XmlLegacyAlgorithmUris.RsaOaepMgf1p, StringComparison.Ordinal);

    private static RSA? AcquirePublicKey(XmlEncryptionRecipient recipient, out bool shouldDispose)
    {
        if (recipient.RsaPublicKey is not null)
        {
            shouldDispose = false;
            return recipient.RsaPublicKey;
        }
        if (recipient.Certificate is not null)
        {
            RSA? rsa = recipient.Certificate.GetRSAPublicKey();
            if (rsa is not null)
            {
                shouldDispose = true;
                return rsa;
            }
        }
        shouldDispose = false;
        return null;
    }
}
