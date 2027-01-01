using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using System.Text;

namespace CoreXml.Saml2;

/// <summary>Identifies whether an HTTP-Redirect query carries a SAMLRequest or SAMLResponse.</summary>
public enum Saml2RedirectMessageKind
{
    /// <summary>A <c>SAMLRequest</c> query parameter.</summary>
    Request = 1,

    /// <summary>A <c>SAMLResponse</c> query parameter.</summary>
    Response = 2,
}

/// <summary>Parsed and verified result of an OASIS SAML 2.0 HTTP-Redirect binding query string.</summary>
public sealed record Saml2HttpRedirectMessage(
    Saml2RedirectMessageKind Kind,
    byte[] XmlPayloadUtf8,
    string? RelayState,
    XmlSignatureAlgorithm? SignatureAlgorithm,
    XmlVerifiedSigner? Signer);

/// <summary>
/// OASIS SAML 2.0 HTTP-Redirect binding with bomb-safe raw RFC 1951 DEFLATE compression/decompression
/// and strict detached query-string signing/verification.
/// </summary>
/// <remarks>
/// <para>
/// Decompression enforces BOTH <see cref="Saml2Limits.MaxDecompressedBytes"/> and
/// <see cref="Saml2Limits.MaxCompressionRatio"/> incrementally during inflation, defeating DEFLATE bombs
/// before allocating full output buffers.
/// </para>
/// <para>
/// Detached <c>ECDSA-SHA256/384/512</c> signatures use IEEE P1363 fixed-field concatenation
/// (<c>r || s</c>: 64 bytes for P-256, 96 bytes for P-384, 132 bytes for P-521), matching
/// <c>CoreXml.Cryptography</c>. Weak algorithms (<c>rsa-sha1</c>, <c>dsa-sha1</c>, MD5),
/// duplicate parameters, unexpected parameters, and out-of-order parameters fail closed.
/// </para>
/// </remarks>
public static class Saml2HttpRedirectBinding
{
    private const int InflateChunkBytes = 4096;
    private const int MaxRelayStateEncodedLength = 8192;
    private const int MaxSigAlgEncodedLength = 512;
    private const int MaxSignatureEncodedLength = 2048;

    /// <summary>Compresses raw UTF-8 XML bytes using raw RFC 1951 DEFLATE (no zlib/gzip header).</summary>
    public static byte[] DeflateCompress(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null, CompressionLevel level = CompressionLevel.Optimal)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        if (utf8Xml.Length > effective.MaxDecompressedBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_DECOMPRESSED_BYTES");

        using var pooled = new XmlPooledBufferWriter(
            Math.Min(Math.Max(64, utf8Xml.Length / 2), effective.MaxCompressedBytes),
            zeroBuffersOnDispose: true,
            maxBytes: effective.MaxCompressedBytes);
        using Stream outStream = pooled.AsWriteStream(leaveOpen: true);
        try
        {
            using var deflate = new DeflateStream(outStream, level, leaveOpen: true);
            deflate.Write(utf8Xml);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_COMPRESSED_BYTES", ex);
        }

        return pooled.ToArray();
    }

    /// <summary>
    /// Decompresses raw RFC 1951 DEFLATE bytes while incrementally enforcing BOTH
    /// <see cref="Saml2Limits.MaxDecompressedBytes"/> and <see cref="Saml2Limits.MaxCompressionRatio"/>
    /// during inflation to defeat DEFLATE bombs before allocating full output.
    /// </summary>
    public static byte[] DeflateDecompress(ReadOnlySpan<byte> compressed, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        if (compressed.IsEmpty)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_DEFLATE");
        if (compressed.Length > effective.MaxCompressedBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_COMPRESSED_BYTES");

        long maxByRatio = (long)compressed.Length * effective.MaxCompressionRatio;
        long effectiveCap = Math.Min(effective.MaxDecompressedBytes, maxByRatio);

        using var inBuf = new XmlPooledBufferWriter(compressed.Length, zeroBuffersOnDispose: true, maxBytes: compressed.Length);
        inBuf.Write(compressed);
        using Stream input = inBuf.AsReadStream(leaveOpen: true);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
        int outputMax = checked((int)Math.Max(1, effectiveCap));
        int initialOut = checked((int)Math.Min(outputMax, Math.Max(256, compressed.Length * 4L)));
        using var output = new XmlPooledBufferWriter(initialOut, zeroBuffersOnDispose: true, maxBytes: outputMax);
        byte[] chunk = ArrayPool<byte>.Shared.Rent(InflateChunkBytes);
        long totalRead = 0;

        try
        {
            while (true)
            {
                int remainingAllowed = (int)Math.Min(InflateChunkBytes, effectiveCap - totalRead + 1);
                int read = deflate.Read(chunk, 0, remainingAllowed);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > effective.MaxDecompressedBytes)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_DEFLATE_BOMB_SIZE");
                if (totalRead > maxByRatio)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_DEFLATE_BOMB_RATIO");

                Span<byte> dest = output.GetSpan(read);
                chunk.AsSpan(0, read).CopyTo(dest);
                output.Advance(read);
            }
        }
        catch (InvalidDataException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_DEFLATE", ex);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(chunk);
        }

        return output.ToArray();
    }

    /// <summary>Encodes and optionally signs an HTTP-Redirect <c>SAMLRequest</c> query string (without leading <c>?</c>).</summary>
    public static string EncodeRequest(
        ReadOnlySpan<byte> requestXmlUtf8,
        string? relayState = null,
        XmlSigningCredentials? credentials = null,
        XmlSignatureAlgorithm signatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
        Saml2Limits? limits = null) =>
        EncodeCore(Saml2RedirectMessageKind.Request, requestXmlUtf8, relayState, credentials, signatureAlgorithm, limits);

    /// <summary>Encodes and optionally signs an HTTP-Redirect <c>SAMLResponse</c> query string (without leading <c>?</c>).</summary>
    public static string EncodeResponse(
        ReadOnlySpan<byte> responseXmlUtf8,
        string? relayState = null,
        XmlSigningCredentials? credentials = null,
        XmlSignatureAlgorithm signatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
        Saml2Limits? limits = null) =>
        EncodeCore(Saml2RedirectMessageKind.Response, responseXmlUtf8, relayState, credentials, signatureAlgorithm, limits);

    /// <summary>
    /// Parses, optionally verifies detached query signature, and bomb-safe inflates a SAML 2.0 HTTP-Redirect query string.
    /// </summary>
    public static Saml2HttpRedirectMessage DecodeAndVerify(
        string queryString,
        IXmlSignerTrustPolicy? trustPolicy = null,
        bool requireSignature = true,
        Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(queryString);
        Saml2Limits effective = limits ?? Saml2Limits.Default;

        int maxTotalQueryLength = checked((int)Math.Min(
            int.MaxValue,
            (long)effective.MaxPostBase64Bytes + MaxRelayStateEncodedLength + MaxSigAlgEncodedLength + MaxSignatureEncodedLength + 128));
        if (queryString.Length > maxTotalQueryLength)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_QUERY_LENGTH");

        ReadOnlySpan<char> query = queryString.AsSpan();
        if (query.StartsWith('?'))
            query = query[1..];
        if (query.IsEmpty)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_QUERY");

        // Reject non-ASCII and control/space characters upfront so Encoding.ASCII never folds bytes to '?'.
        for (int i = 0; i < query.Length; i++)
        {
            char c = query[i];
            if (c <= 0x20 || c >= 0x7F)
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_QUERY_CHAR");
        }

        // Strict OASIS SAML 2.0 Bindings §3.4.4.1 parameter ordering:
        // (SAMLRequest | SAMLResponse) [&RelayState=...] [&SigAlg=...&Signature=...]
        // Reject duplicate parameters, unexpected parameters, and out-of-order parameters fail-closed.
        Saml2RedirectMessageKind? kind = null;
        string? encodedPayload = null;
        string? encodedRelayState = null;
        string? encodedSigAlg = null;
        string? encodedSignature = null;
        int signedPrefixEnd = -1;
        int stage = 0; // 0=msg, 1=after msg, 2=after RelayState, 3=after SigAlg, 4=after Signature
        int pos = 0;

        while (pos <= query.Length)
        {
            int amp = query[pos..].IndexOf('&');
            int segEnd = amp < 0 ? query.Length : pos + amp;
            ReadOnlySpan<char> segment = query[pos..segEnd];
            if (segment.IsEmpty)
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_QUERY_PARAM");

            int eq = segment.IndexOf('=');
            if (eq <= 0)
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_QUERY_PARAM");

            ReadOnlySpan<char> name = segment[..eq];
            ReadOnlySpan<char> value = segment[(eq + 1)..];

            if (name is "SAMLRequest" or "SAMLResponse")
            {
                if (kind.HasValue || stage != 0)
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_DUPLICATE_OR_INVALID_PARAM");
                if (value.Length > effective.MaxPostBase64Bytes)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_BASE64_BYTES");
                kind = name is "SAMLRequest" ? Saml2RedirectMessageKind.Request : Saml2RedirectMessageKind.Response;
                encodedPayload = value.ToString();
                stage = 1;
            }
            else if (name is "RelayState")
            {
                if (encodedRelayState is not null || stage != 1)
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_DUPLICATE_OR_INVALID_PARAM");
                if (value.Length > MaxRelayStateEncodedLength)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_RELAY_STATE");
                encodedRelayState = value.ToString();
                stage = 2;
            }
            else if (name is "SigAlg")
            {
                if (encodedSigAlg is not null || stage is not (1 or 2))
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_DUPLICATE_OR_INVALID_PARAM");
                if (value.Length > MaxSigAlgEncodedLength)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_SIGALG");
                encodedSigAlg = value.ToString();
                signedPrefixEnd = segEnd;
                stage = 3;
            }
            else if (name is "Signature")
            {
                if (encodedSignature is not null || stage != 3)
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_DUPLICATE_OR_INVALID_PARAM");
                if (value.Length > MaxSignatureEncodedLength)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_SIGNATURE");
                encodedSignature = value.ToString();
                stage = 4;
            }
            else
            {
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_QUERY_PARAM");
            }

            if (amp < 0)
                break;
            pos = segEnd + 1;
        }

        if (!kind.HasValue || string.IsNullOrEmpty(encodedPayload))
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_PAYLOAD");

        bool hasSigAlg = encodedSigAlg is not null;
        bool hasSig = encodedSignature is not null;
        if (hasSigAlg != hasSig)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INCOMPLETE_SIGNATURE_PARAMS");

        if (requireSignature && !hasSig)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_MISSING_SIGNATURE");

        XmlSignatureAlgorithm? parsedAlg = null;
        XmlVerifiedSigner? verifiedSigner = null;

        if (hasSig)
        {
            if (trustPolicy is null)
                throw Saml2Exception.Create(Saml2FailureKind.UntrustedSigner, "CXML_SAML2_MISSING_TRUST_POLICY");

            string sigAlgUri = PercentDecode(encodedSigAlg!);
            if (!TryMapRedirectSigAlg(sigAlgUri, out XmlSignatureAlgorithm alg))
                throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG");
            parsedAlg = alg;

            byte[] signatureBytes = DecodeStrictBase64(PercentDecode(encodedSignature!), effective.MaxPostBase64Bytes);
            ReadOnlySpan<char> signedChars = query[..signedPrefixEnd];
            byte[] signedBytes = Encoding.ASCII.GetBytes(signedChars.ToString());
            verifiedSigner = VerifyDetachedQuerySignature(signedBytes, signatureBytes, alg, trustPolicy, effective);
        }

        string? relayState = encodedRelayState is not null ? PercentDecode(encodedRelayState) : null;
        byte[] compressed = DecodeStrictBase64(PercentDecode(encodedPayload), effective.MaxPostBase64Bytes);
        byte[] xmlBytes = DeflateDecompress(compressed, effective);

        return new Saml2HttpRedirectMessage(kind.Value, xmlBytes, relayState, parsedAlg, verifiedSigner);
    }

    private static string EncodeCore(
        Saml2RedirectMessageKind kind,
        ReadOnlySpan<byte> utf8Xml,
        string? relayState,
        XmlSigningCredentials? credentials,
        XmlSignatureAlgorithm signatureAlgorithm,
        Saml2Limits? limits)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        byte[] compressed = DeflateCompress(utf8Xml, effective);
        string paramName = kind == Saml2RedirectMessageKind.Request ? "SAMLRequest" : "SAMLResponse";

        var sb = new StringBuilder(256 + compressed.Length * 2);
        sb.Append(paramName).Append('=').Append(Uri.EscapeDataString(Convert.ToBase64String(compressed)));
        if (relayState is not null)
            sb.Append("&RelayState=").Append(Uri.EscapeDataString(relayState));

        if (credentials is not null)
        {
            if (!TryGetRedirectSigAlgUri(signatureAlgorithm, out string sigAlgUri))
                throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG");

            sb.Append("&SigAlg=").Append(Uri.EscapeDataString(sigAlgUri));
            byte[] signedBytes = Encoding.ASCII.GetBytes(sb.ToString());
            byte[] sigBytes = SignDetachedQuery(signedBytes, signatureAlgorithm, credentials);
            sb.Append("&Signature=").Append(Uri.EscapeDataString(Convert.ToBase64String(sigBytes)));
        }

        return sb.ToString();
    }

    private static byte[] SignDetachedQuery(ReadOnlySpan<byte> signedBytes, XmlSignatureAlgorithm algorithm, XmlSigningCredentials credentials)
    {
        HashAlgorithmName hash = GetHashAlgorithmName(algorithm);
        try
        {
            if (IsRsaAlgorithm(algorithm))
            {
                using RSA? ownedRsa = credentials.RsaPrivateKey is null ? credentials.Certificate?.GetRSAPrivateKey() : null;
                RSA rsa = credentials.RsaPrivateKey ?? ownedRsa ?? throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_SIGNING_KEY_UNAVAILABLE");
                if (rsa.KeySize < 2048)
                    throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_KEY_SIZE_TOO_SMALL");
                return rsa.SignData(signedBytes, hash, GetRsaPadding(algorithm));
            }

            if (IsEcdsaAlgorithm(algorithm))
            {
                using ECDsa? ownedEc = credentials.EcdsaPrivateKey is null ? credentials.Certificate?.GetECDsaPrivateKey() : null;
                ECDsa ecdsa = credentials.EcdsaPrivateKey ?? ownedEc ?? throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_SIGNING_KEY_UNAVAILABLE");
                if (!IsEcdsaCurveMatching(ecdsa, algorithm))
                    throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_KEY_CURVE_MISMATCH");
                int expectedLen = GetExpectedEcdsaSignatureLength(algorithm);
                byte[] sig = new byte[expectedLen];
                if (!ecdsa.TrySignData(signedBytes, sig, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation, out int written) || written != expectedLen)
                {
                    CryptographicOperations.ZeroMemory(sig);
                    throw Saml2Exception.Create(Saml2FailureKind.AuthenticationFailed, "CXML_SAML2_SIGN_FAILED");
                }
                return sig;
            }

            throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG");
        }
        catch (CryptographicException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.AuthenticationFailed, "CXML_SAML2_SIGN_FAILED", ex);
        }
    }

    private static XmlVerifiedSigner VerifyDetachedQuerySignature(
        ReadOnlySpan<byte> signedBytes,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm algorithm,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2Limits limits)
    {
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        if (candidates is null || candidates.Count == 0)
            throw Saml2Exception.Create(Saml2FailureKind.UntrustedSigner, "CXML_SAML2_NO_CANDIDATE_KEYS");

        string algUri = XmlSecurityAlgorithmUris.GetUri(algorithm);
        bool anyTrusted = false;
        int verificationAttempts = 0;

        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 candidate = candidates[i];
            if (candidate is null)
                continue;

            var evalCtx = new XmlSignerEvaluationContext(
                candidate,
                algUri,
                algorithm,
                XmlKeyConstraintPolicy.Default,
                XmlCryptoProviderSet.Empty);
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
            if (!decision.IsTrusted || decision.Signer is null)
                continue;

            anyTrusted = true;
            if (!IsCertificateKeyCompatibleWithAlgorithm(candidate, algorithm))
                continue;

            if (++verificationAttempts > limits.MaxCandidateVerificationAttempts)
                throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_CANDIDATE_KEY_LIMIT");

            if (VerifyDetachedSignatureWithCert(signedBytes, signatureBytes, algorithm, candidate))
                return decision.Signer;
        }

        throw Saml2Exception.Create(
            anyTrusted ? Saml2FailureKind.AuthenticationFailed : Saml2FailureKind.UntrustedSigner,
            anyTrusted ? "CXML_SAML2_SIGNATURE_INVALID" : "CXML_SAML2_UNTRUSTED_SIGNER");
    }

    private static bool IsCertificateKeyCompatibleWithAlgorithm(X509Certificate2 certificate, XmlSignatureAlgorithm algorithm)
    {
        string? oid = certificate.PublicKey.Oid?.Value;
        if (IsRsaAlgorithm(algorithm))
        {
            bool isPss = algorithm is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512;
            return string.Equals(oid, "1.2.840.113549.1.1.1", StringComparison.Ordinal) ||
                   (isPss && string.Equals(oid, "1.2.840.113549.1.1.10", StringComparison.Ordinal));
        }

        if (IsEcdsaAlgorithm(algorithm))
            return string.Equals(oid, "1.2.840.10045.2.1", StringComparison.Ordinal);

        return true;
    }

    private static bool VerifyDetachedSignatureWithCert(
        ReadOnlySpan<byte> signedBytes,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 certificate)
    {
        HashAlgorithmName hash = GetHashAlgorithmName(algorithm);
        try
        {
            if (IsRsaAlgorithm(algorithm))
            {
                using RSA? rsa = certificate.GetRSAPublicKey();
                if (rsa is null || rsa.KeySize < 2048 || signatureBytes.Length != (rsa.KeySize + 7) >> 3)
                    return false;
                return rsa.VerifyData(signedBytes, signatureBytes, hash, GetRsaPadding(algorithm));
            }

            if (IsEcdsaAlgorithm(algorithm))
            {
                using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
                if (ecdsa is null || !IsEcdsaCurveMatching(ecdsa, algorithm))
                    return false;
                if (signatureBytes.Length != GetExpectedEcdsaSignatureLength(algorithm))
                    return false;
                return ecdsa.VerifyData(signedBytes, signatureBytes, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }

            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool IsRsaAlgorithm(XmlSignatureAlgorithm algorithm) =>
        algorithm is XmlSignatureAlgorithm.RsaSha256
            or XmlSignatureAlgorithm.RsaSha384
            or XmlSignatureAlgorithm.RsaSha512
            or XmlSignatureAlgorithm.RsaPssSha256
            or XmlSignatureAlgorithm.RsaPssSha384
            or XmlSignatureAlgorithm.RsaPssSha512;

    private static bool IsEcdsaAlgorithm(XmlSignatureAlgorithm algorithm) =>
        algorithm is XmlSignatureAlgorithm.EcdsaSha256
            or XmlSignatureAlgorithm.EcdsaSha384
            or XmlSignatureAlgorithm.EcdsaSha512;

    private static RSASignaturePadding GetRsaPadding(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 => RSASignaturePadding.Pkcs1,
        XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 => RSASignaturePadding.Pss,
        _ => throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG"),
    };

    private static HashAlgorithmName GetHashAlgorithmName(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
        XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
        XmlSignatureAlgorithm.RsaSha512 or XmlSignatureAlgorithm.RsaPssSha512 or XmlSignatureAlgorithm.EcdsaSha512 => HashAlgorithmName.SHA512,
        _ => throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG"),
    };

    private static int GetExpectedEcdsaSignatureLength(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.EcdsaSha256 => 64,
        XmlSignatureAlgorithm.EcdsaSha384 => 96,
        XmlSignatureAlgorithm.EcdsaSha512 => 132,
        _ => throw Saml2Exception.Create(Saml2FailureKind.UnsupportedAlgorithm, "CXML_SAML2_DISALLOWED_SIGALG"),
    };

    private static bool IsEcdsaCurveMatching(ECDsa ecdsa, XmlSignatureAlgorithm algorithm)
    {
        (int expectedBits, string expectedOid) = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => (256, ECCurve.NamedCurves.nistP256.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha384 => (384, ECCurve.NamedCurves.nistP384.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha512 => (521, ECCurve.NamedCurves.nistP521.Oid.Value!),
            _ => (-1, string.Empty),
        };
        if (ecdsa.KeySize != expectedBits)
            return false;
        ECParameters p = ecdsa.ExportParameters(includePrivateParameters: false);
        return p.Curve.IsNamed && string.Equals(p.Curve.Oid?.Value, expectedOid, StringComparison.Ordinal);
    }

    private static bool TryMapRedirectSigAlg(string uri, out XmlSignatureAlgorithm algorithm)
    {
        // Permanently reject rsa-sha1, dsa-sha1, md5, and unknown URIs.
        if (XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(uri, out algorithm) &&
            algorithm is XmlSignatureAlgorithm.RsaSha256
                or XmlSignatureAlgorithm.RsaSha384
                or XmlSignatureAlgorithm.RsaSha512
                or XmlSignatureAlgorithm.RsaPssSha256
                or XmlSignatureAlgorithm.RsaPssSha384
                or XmlSignatureAlgorithm.RsaPssSha512
                or XmlSignatureAlgorithm.EcdsaSha256
                or XmlSignatureAlgorithm.EcdsaSha384
                or XmlSignatureAlgorithm.EcdsaSha512)
        {
            return true;
        }

        algorithm = default;
        return false;
    }

    private static bool TryGetRedirectSigAlgUri(XmlSignatureAlgorithm algorithm, out string uri)
    {
        if (algorithm is XmlSignatureAlgorithm.RsaSha256
            or XmlSignatureAlgorithm.RsaSha384
            or XmlSignatureAlgorithm.RsaSha512
            or XmlSignatureAlgorithm.RsaPssSha256
            or XmlSignatureAlgorithm.RsaPssSha384
            or XmlSignatureAlgorithm.RsaPssSha512
            or XmlSignatureAlgorithm.EcdsaSha256
            or XmlSignatureAlgorithm.EcdsaSha384
            or XmlSignatureAlgorithm.EcdsaSha512)
        {
            uri = XmlSecurityAlgorithmUris.GetUri(algorithm);
            return true;
        }

        uri = string.Empty;
        return false;
    }

    private static string PercentDecode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_PERCENT_ENCODING", ex);
        }
    }

    internal static byte[] DecodeStrictBase64(string base64, int maxBytes)
    {
        if (base64.Length > maxBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_BASE64_BYTES");
        try
        {
            byte[] decoded = Convert.FromBase64String(base64);
            if (!HasCanonicalBase64Padding(base64.AsSpan()))
            {
                CryptographicOperations.ZeroMemory(decoded);
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_BASE64");
            }
            return decoded;
        }
        catch (FormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_BASE64", ex);
        }
    }

    internal static bool HasCanonicalBase64Padding(ReadOnlySpan<char> base64)
    {
        int nonWsLen = 0;
        char last1 = '\0';
        char last2 = '\0';
        char last3 = '\0';
        for (int i = 0; i < base64.Length; i++)
        {
            char c = base64[i];
            if (!char.IsWhiteSpace(c))
            {
                nonWsLen++;
                last3 = last2;
                last2 = last1;
                last1 = c;
            }
        }

        if (nonWsLen == 0)
            return true;
        if (nonWsLen < 4 || (nonWsLen & 3) != 0)
            return false;
        if (last1 != '=')
            return true;
        if (last2 == '=')
            return last3 is 'A' or 'Q' or 'g' or 'w';

        return last2 is 'A' or 'E' or 'I' or 'M'
            or 'Q' or 'U' or 'Y' or 'c'
            or 'g' or 'k' or 'o' or 's'
            or 'w' or '0' or '4' or '8';
    }
}
