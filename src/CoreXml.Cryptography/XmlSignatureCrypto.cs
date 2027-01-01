using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Shared XML cryptography dispatch helpers enforcing exact algorithm-to-padding, digest, and
/// IEEE P1363 ECDSA curve/length invariants across XMLDSig, SAML 2.0, AS4, XAdES, and ASiC flows.
/// </summary>
public static class XmlSignatureCrypto
{
    internal const int Ed25519SignatureByteLength = 64;

    /// <summary>Gets the <see cref="HashAlgorithmName"/> corresponding to <paramref name="algorithm"/>.</summary>
    public static HashAlgorithmName GetHashAlgorithmName(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => HashAlgorithmName.SHA256,
        XmlDigestAlgorithm.Sha384 => HashAlgorithmName.SHA384,
        XmlDigestAlgorithm.Sha512 => HashAlgorithmName.SHA512,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG"),
    };

    /// <summary>Gets the digest length in bytes for <paramref name="algorithm"/>.</summary>
    public static int GetDigestByteLength(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => SHA256.HashSizeInBytes,
        XmlDigestAlgorithm.Sha384 => SHA384.HashSizeInBytes,
        XmlDigestAlgorithm.Sha512 => SHA512.HashSizeInBytes,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG"),
    };

    /// <summary>Computes a cryptographic digest over <paramref name="data"/> using <paramref name="algorithm"/>.</summary>
    public static byte[] ComputeDigest(XmlDigestAlgorithm algorithm, ReadOnlySpan<byte> data) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => SHA256.HashData(data),
        XmlDigestAlgorithm.Sha384 => SHA384.HashData(data),
        XmlDigestAlgorithm.Sha512 => SHA512.HashData(data),
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG"),
    };

    /// <summary>Attempts to compute a cryptographic digest over <paramref name="data"/> directly into <paramref name="destination"/>.</summary>
    public static bool TryComputeDigest(XmlDigestAlgorithm algorithm, ReadOnlySpan<byte> data, Span<byte> destination, out int bytesWritten) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => SHA256.TryHashData(data, destination, out bytesWritten),
        XmlDigestAlgorithm.Sha384 => SHA384.TryHashData(data, destination, out bytesWritten),
        XmlDigestAlgorithm.Sha512 => SHA512.TryHashData(data, destination, out bytesWritten),
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG"),
    };

    /// <summary>Gets the companion <see cref="XmlDigestAlgorithm"/> paired with <paramref name="algorithm"/>.</summary>
    public static XmlDigestAlgorithm GetDigestAlgorithm(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => XmlDigestAlgorithm.Sha256,
        XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => XmlDigestAlgorithm.Sha384,
        XmlSignatureAlgorithm.RsaSha512 or XmlSignatureAlgorithm.RsaPssSha512 or XmlSignatureAlgorithm.EcdsaSha512 => XmlDigestAlgorithm.Sha512,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is a built-in RSA (PKCS#1 v1.5 or RSASSA-PSS) signature algorithm.</summary>
    public static bool IsRsaAlgorithm(XmlSignatureAlgorithm algorithm) =>
        algorithm is XmlSignatureAlgorithm.RsaSha256
            or XmlSignatureAlgorithm.RsaSha384
            or XmlSignatureAlgorithm.RsaSha512
            or XmlSignatureAlgorithm.RsaPssSha256
            or XmlSignatureAlgorithm.RsaPssSha384
            or XmlSignatureAlgorithm.RsaPssSha512;

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithm"/> is a built-in NIST ECDSA signature algorithm.</summary>
    public static bool IsEcdsaAlgorithm(XmlSignatureAlgorithm algorithm) =>
        algorithm is XmlSignatureAlgorithm.EcdsaSha256
            or XmlSignatureAlgorithm.EcdsaSha384
            or XmlSignatureAlgorithm.EcdsaSha512;

    /// <summary>Gets the <see cref="RSASignaturePadding"/> required by <paramref name="algorithm"/>.</summary>
    public static RSASignaturePadding GetRsaPadding(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 => RSASignaturePadding.Pkcs1,
        XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 => RSASignaturePadding.Pss,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    /// <summary>Gets the <see cref="HashAlgorithmName"/> paired with <paramref name="algorithm"/>.</summary>
    public static HashAlgorithmName GetHashAlgorithmName(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
        XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
        XmlSignatureAlgorithm.RsaSha512 or XmlSignatureAlgorithm.RsaPssSha512 or XmlSignatureAlgorithm.EcdsaSha512 => HashAlgorithmName.SHA512,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    /// <summary>Gets the exact IEEE P1363 signature length in bytes required for an ECDSA <paramref name="algorithm"/>.</summary>
    public static int GetExpectedEcdsaSignatureByteLength(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.EcdsaSha256 => 64,
        XmlSignatureAlgorithm.EcdsaSha384 => 96,
        XmlSignatureAlgorithm.EcdsaSha512 => 132,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    internal static int GetExpectedEcdsaKeySizeBits(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.EcdsaSha256 => 256,
        XmlSignatureAlgorithm.EcdsaSha384 => 384,
        XmlSignatureAlgorithm.EcdsaSha512 => 521,
        _ => -1,
    };

    internal static string GetExpectedEcdsaCurveOid(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.EcdsaSha256 => ECCurve.NamedCurves.nistP256.Oid.Value!,
        XmlSignatureAlgorithm.EcdsaSha384 => ECCurve.NamedCurves.nistP384.Oid.Value!,
        XmlSignatureAlgorithm.EcdsaSha512 => ECCurve.NamedCurves.nistP521.Oid.Value!,
        _ => string.Empty,
    };

    /// <summary>Verifies that <paramref name="key"/> uses the exact NIST curve OID and bit size required by <paramref name="algorithm"/>.</summary>
    public static bool IsEcdsaKeyMatchingAlgorithm(ECDsa key, XmlSignatureAlgorithm algorithm)
    {
        ArgumentNullException.ThrowIfNull(key);
        int expectedKeySize = GetExpectedEcdsaKeySizeBits(algorithm);
        if (key.KeySize != expectedKeySize)
            return false;

        ECParameters parameters = key.ExportParameters(includePrivateParameters: false);
        string? curveOid = parameters.Curve.IsNamed ? parameters.Curve.Oid?.Value : null;
        return string.Equals(curveOid, GetExpectedEcdsaCurveOid(algorithm), StringComparison.Ordinal);
    }

    /// <summary>Validates that <paramref name="signatureLength"/> meets the exact or minimum byte length required by <paramref name="algorithm"/>.</summary>
    public static bool IsSignatureValueLengthValid(XmlSignatureAlgorithm algorithm, int signatureLength, int minimumRsaKeySizeBits = 2048)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRsaKeySizeBits);
        return algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => signatureLength == 64,
            XmlSignatureAlgorithm.EcdsaSha384 => signatureLength == 96,
            XmlSignatureAlgorithm.EcdsaSha512 => signatureLength == 132,
            XmlSignatureAlgorithm.Ed25519 => signatureLength == Ed25519SignatureByteLength,
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512
                or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512
                => signatureLength >= ((minimumRsaKeySizeBits - 1) / 8) + 1,
            _ => false,
        };
    }

    /// <summary>
    /// Verifies that <paramref name="certificate"/> carries a public key OID compatible with <paramref name="algorithm"/>
    /// (enforcing RFC 4055 separation between <c>id-RSASSA-PSS</c> keys and PKCS#1 v1.5 algorithms).
    /// </summary>
    public static bool IsCertificateKeyCompatible(X509Certificate2 certificate, XmlSignatureAlgorithm algorithm)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        string? keyOid = certificate.PublicKey.Oid?.Value;
        return algorithm switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 =>
                string.Equals(keyOid, RsaPublicKeyOid, StringComparison.Ordinal),
            XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 =>
                string.Equals(keyOid, RsaPublicKeyOid, StringComparison.Ordinal) ||
                string.Equals(keyOid, RsaPssPublicKeyOid, StringComparison.Ordinal),
            XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512 =>
                string.Equals(keyOid, EccPublicKeyOid, StringComparison.Ordinal),
            _ => true,
        };
    }

    /// <summary>
    /// Signs raw <paramref name="data"/> using <paramref name="algorithm"/> and <paramref name="credentials"/>,
    /// enforcing minimum RSA key size, exact NIST ECDSA curve/IEEE P1363 length, and zeroing pooled scratch buffers.
    /// </summary>
    public static byte[] SignData(
        ReadOnlySpan<byte> data,
        XmlSignatureAlgorithm algorithm,
        XmlSigningCredentials credentials,
        XmlSignatureProfile? profile = null,
        IXmlCustomSignatureProvider? customProvider = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        return Sign(data, algorithm, credentials, profile ?? XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1, customProvider);
    }

    /// <summary>
    /// Verifies a raw signature over <paramref name="data"/> using <paramref name="algorithm"/> and
    /// <paramref name="certificate"/>, enforcing exact RSA/IEEE P1363 ECDSA lengths, minimum RSA key size, and NIST curve OID matching.
    /// </summary>
    public static bool VerifyData(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 certificate,
        int minimumRsaKeySizeBits = 2048,
        IXmlCustomSignatureProvider? customProvider = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRsaKeySizeBits);
        if (!IsCertificateKeyCompatible(certificate, algorithm))
            return false;
        return Verify(data, signatureBytes, algorithm, certificate, minimumRsaKeySizeBits, customProvider);
    }

    internal static string ComputeSha256Hex(ReadOnlySpan<byte> data, bool lowercase = false)
    {
        StackBuffer32<byte> hashStorage = default;
        Span<byte> hash = hashStorage.AsSpan(SHA256.HashSizeInBytes);
        SHA256.HashData(data, hash);
        return lowercase ? Convert.ToHexStringLower(hash) : Convert.ToHexString(hash);
    }

    internal static void EnsureAlgorithmSupported(XmlSignatureAlgorithm algorithm, IXmlCustomSignatureProvider? customProvider)
    {
        if (customProvider is not null && customProvider.Supports(algorithm))
            return;

        XmlCryptoProviderCapabilities.EnsureSupported(algorithm);
    }

    internal static byte[] Sign(
        ReadOnlySpan<byte> canonicalSignedInfo,
        XmlSignatureAlgorithm algorithm,
        XmlSigningCredentials credentials,
        XmlSignatureProfile profile,
        IXmlCustomSignatureProvider? customProvider)
    {
        IXmlCustomSignatureProvider? effectiveCustom = customProvider ?? credentials.CustomSignatureProvider;
        if (algorithm == XmlSignatureAlgorithm.Ed25519 || (effectiveCustom is not null && effectiveCustom.Supports(algorithm)))
        {
            if (effectiveCustom is null || !effectiveCustom.Supports(algorithm))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");

            byte[] customSig;
            try
            {
                customSig = effectiveCustom.Sign(canonicalSignedInfo, algorithm, credentials);
            }
            catch (XmlSecurityException)
            {
                throw;
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
            }

            if (customSig is null || !IsSignatureValueLengthValid(algorithm, customSig.Length, profile.MinimumRsaKeySizeBits))
            {
                if (customSig is not null)
                    CryptographicOperations.ZeroMemory(customSig);
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED");
            }
            return customSig;
        }

        if (IsRsaAlgorithm(algorithm))
        {
            RSA signingKey = credentials.AcquireRsaHandle(out bool shouldDispose);
            byte[]? rented = null;
            try
            {
                if (signingKey.KeySize < profile.MinimumRsaKeySizeBits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL");

                HashAlgorithmName hashName = GetHashAlgorithmName(algorithm);
                RSASignaturePadding padding = GetRsaPadding(algorithm);
                int maxSigBytes = (signingKey.KeySize + 7) >> 3;
                rented = ArrayPool<byte>.Shared.Rent(maxSigBytes);
                if (!signingKey.TrySignData(canonicalSignedInfo, rented.AsSpan(0, maxSigBytes), hashName, padding, out int sigLen))
                {
                    byte[] fallback = signingKey.SignData(canonicalSignedInfo, hashName, padding);
                    return fallback;
                }
                return rented.AsSpan(0, sigLen).ToArray();
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
            }
            finally
            {
                if (shouldDispose)
                    signingKey.Dispose();
                if (rented is not null)
                    ZeroingArrayPool.Return(rented);
            }
        }

        if (IsEcdsaAlgorithm(algorithm))
        {
            ECDsa signingKey = credentials.AcquireEcdsaHandle(out bool shouldDispose);
            byte[]? signature = null;
            try
            {
                if (!IsEcdsaKeyMatchingAlgorithm(signingKey, algorithm))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH");

                int expectedLen = GetExpectedEcdsaSignatureByteLength(algorithm);
                HashAlgorithmName hashName = GetHashAlgorithmName(algorithm);
                signature = new byte[expectedLen];
                if (!signingKey.TrySignData(canonicalSignedInfo, signature, hashName, DSASignatureFormat.IeeeP1363FixedFieldConcatenation, out int written) ||
                    written != expectedLen)
                {
                    CryptographicOperations.ZeroMemory(signature);
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED");
                }
                return signature;
            }
            catch (CryptographicException ex)
            {
                if (signature is not null)
                    CryptographicOperations.ZeroMemory(signature);
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
            }
            finally
            {
                if (shouldDispose)
                    signingKey.Dispose();
            }
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");
    }

    internal static void EnsureAlgorithmUriSupported(
        string signatureAlgorithmUri,
        XmlSignatureProfile profile,
        IXmlCustomSignatureProvider? customProvider)
    {
        if (profile.CryptoProviders.TryGetSignatureProvider(signatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? provider) &&
            provider is not null)
        {
            if (!provider.IsSupportedOnCurrentPlatform(signatureAlgorithmUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");
            return;
        }

        if (XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(signatureAlgorithmUri, out XmlSignatureAlgorithm builtIn))
        {
            EnsureAlgorithmSupported(builtIn, customProvider);
            return;
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
    }

    internal static byte[] SignByUri(
        ReadOnlySpan<byte> canonicalSignedInfo,
        string signatureAlgorithmUri,
        XmlSigningCredentials credentials,
        XmlSignatureProfile profile,
        IXmlCustomSignatureProvider? customProvider,
        XmlSignatureMethodParameters? parameters = null)
    {
        if (profile.CryptoProviders.TryGetSignatureProvider(signatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? provider) &&
            provider is not null)
        {
            if (!provider.IsSupportedOnCurrentPlatform(signatureAlgorithmUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");

            try
            {
                provider.ValidateSigningKey(signatureAlgorithmUri, credentials, profile.KeyConstraints);
            }
            catch (XmlSecurityException)
            {
                throw;
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
            }

            byte[] provSig;
            try
            {
                provSig = provider.Sign(canonicalSignedInfo, signatureAlgorithmUri, credentials, parameters);
            }
            catch (XmlSecurityException)
            {
                throw;
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
            }

            if (provSig is null || !provider.IsSignatureLengthValid(signatureAlgorithmUri, provSig.Length, profile.KeyConstraints))
            {
                if (provSig is not null)
                    CryptographicOperations.ZeroMemory(provSig);
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED");
            }
            return provSig;
        }

        if (XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(signatureAlgorithmUri, out XmlSignatureAlgorithm builtIn))
        {
            if (IsEcdsaAlgorithm(builtIn))
            {
                ECDsa key = credentials.AcquireEcdsaHandle(out bool shouldDispose);
                try
                {
                    if (!profile.KeyConstraints.IsEcCurveAllowed(key.ExportParameters(includePrivateParameters: false).Curve.Oid?.Value))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH");
                }
                catch (CryptographicException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGN_FAILED", ex);
                }
                finally
                {
                    if (shouldDispose)
                        key.Dispose();
                }
            }
            return Sign(canonicalSignedInfo, builtIn, credentials, profile, customProvider);
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
    }

    private const string RsaPublicKeyOid = "1.2.840.113549.1.1.1";
    private const string RsaPssPublicKeyOid = "1.2.840.113549.1.1.10";
    private const string EccPublicKeyOid = "1.2.840.10045.2.1";

    internal static bool IsCertificateKeyCompatibleWithBuiltInAlgorithm(X509Certificate2 certificate, XmlSignatureAlgorithm? builtInAlgorithm)
    {
        if (builtInAlgorithm is not { } alg)
            return true;

        string? keyOid = certificate.PublicKey.Oid?.Value;
        return alg switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512
                or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 =>
                string.Equals(keyOid, RsaPublicKeyOid, StringComparison.Ordinal) ||
                string.Equals(keyOid, RsaPssPublicKeyOid, StringComparison.Ordinal),
            XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512 =>
                string.Equals(keyOid, EccPublicKeyOid, StringComparison.Ordinal),
            _ => true,
        };
    }

    internal static bool VerifyByUri(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        string signatureAlgorithmUri,
        X509Certificate2 candidateCertificate,
        XmlSignatureProfile profile,
        IXmlCustomSignatureProvider? customProvider,
        XmlSignatureMethodParameters? parameters = null)
    {
        if (profile.CryptoProviders.TryGetSignatureProvider(signatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? provider) &&
            provider is not null)
        {
            if (!provider.IsSupportedOnCurrentPlatform(signatureAlgorithmUri))
                return false;
            if (!provider.IsSignatureLengthValid(signatureAlgorithmUri, signatureBytes.Length, profile.KeyConstraints))
                return false;
            try
            {
                return provider.Verify(canonicalSignedInfo, signatureBytes, signatureAlgorithmUri, candidateCertificate, parameters);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        if (XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(signatureAlgorithmUri, out XmlSignatureAlgorithm builtIn))
        {
            if (IsEcdsaAlgorithm(builtIn))
            {
                string expectedOid = GetExpectedEcdsaCurveOid(builtIn);
                if (!profile.KeyConstraints.IsEcCurveAllowed(expectedOid))
                    return false;
            }
            return Verify(canonicalSignedInfo, signatureBytes, builtIn, candidateCertificate, profile.MinimumRsaKeySizeBits, customProvider);
        }

        return false;
    }

    internal static bool Verify(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 candidateCertificate,
        int minimumRsaKeySizeBits,
        IXmlCustomSignatureProvider? customProvider)
    {
        if (!IsSignatureValueLengthValid(algorithm, signatureBytes.Length, minimumRsaKeySizeBits))
            return false;

        if (algorithm == XmlSignatureAlgorithm.Ed25519 || (customProvider is not null && customProvider.Supports(algorithm)))
        {
            if (customProvider is null || !customProvider.Supports(algorithm))
                return false;
            try
            {
                return customProvider.Verify(canonicalSignedInfo, signatureBytes, algorithm, candidateCertificate);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        if (IsRsaAlgorithm(algorithm))
        {
            using RSA? rsa = candidateCertificate.GetRSAPublicKey();
            if (rsa is null || rsa.KeySize < minimumRsaKeySizeBits)
                return false;
            if (signatureBytes.Length != (rsa.KeySize + 7) >> 3)
                return false;

            HashAlgorithmName hashName = GetHashAlgorithmName(algorithm);
            RSASignaturePadding padding = GetRsaPadding(algorithm);
            try
            {
                return rsa.VerifyData(canonicalSignedInfo, signatureBytes, hashName, padding);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        if (IsEcdsaAlgorithm(algorithm))
        {
            using ECDsa? ecdsa = candidateCertificate.GetECDsaPublicKey();
            if (ecdsa is null)
                return false;

            HashAlgorithmName hashName = GetHashAlgorithmName(algorithm);
            try
            {
                if (!IsEcdsaKeyMatchingAlgorithm(ecdsa, algorithm))
                    return false;
                return ecdsa.VerifyData(canonicalSignedInfo, signatureBytes, hashName, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        return false;
    }
}
