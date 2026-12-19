using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography.X509Certificates;

namespace System.Text.Xml.Cryptography.XAdES;

/// <summary>
/// Strict, offline-only ASN.1 DER validator for embedded X.509 CRLs and RFC 6960 OCSP responses.
/// Built purely on <see cref="System.Formats.Asn1"/> with zero network calls.
/// </summary>
internal static class XadesRevocationCodec
{
    private static readonly Asn1Tag Context0Constructed = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag Context0Primitive = new(TagClass.ContextSpecific, 0, isConstructed: false);
    private static readonly Asn1Tag Context1Constructed = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag Context2Constructed = new(TagClass.ContextSpecific, 2, isConstructed: true);
    private static readonly Asn1Tag Context2Primitive = new(TagClass.ContextSpecific, 2, isConstructed: false);

    public static void ValidateCrlDer(
        ReadOnlySpan<byte> crlDer,
        X509Certificate2 signerCertificate,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? revocationTrustPolicy,
        bool requireSignature,
        int minimumRsaKeySizeBits)
    {
        if (crlDer.IsEmpty || crlDer.Length > limits.MaxCrlDerBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_CRL_SIZE_INVALID", "Embedded CRL DER length is empty or exceeds configured limit.");

        if (requireSignature && revocationTrustPolicy is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_REVOCATION_TRUST_REQUIRED", "A revocation trust policy is required to verify CRL signatures.");

        try
        {
            var top = new AsnReader(crlDer.ToArray(), AsnEncodingRules.DER);
            AsnReader certList = top.ReadSequence();
            top.ThrowIfNotEmpty();

            ReadOnlyMemory<byte> tbsCrlDer = certList.PeekEncodedValue();
            AsnReader tbs = certList.ReadSequence();

            // Optional version (v2 = 1)
            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Integer)
            {
                BigInteger version = tbs.ReadInteger();
                if (version != 1 && version != 0)
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_CRL_BAD_VERSION", "Unsupported X.509 CRL version.");
            }

            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(tbs, out string innerSigOid, out XmlDigestAlgorithm? innerPssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(innerSigOid, innerPssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm innerSigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_CRL_DISALLOWED_ALG", "Embedded CRL uses a disallowed signature algorithm.");
            }

            XmlDigestAlgorithm innerDigestAlg = XadesConstants.GetDigestAlgorithmForSignature(innerSigAlg);
            if (!ContainsDigestAlgorithm(allowedDigestAlgorithms, innerDigestAlg))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_CRL_DISALLOWED_ALG", "Embedded CRL digest algorithm is not allowlisted.");

            ReadOnlyMemory<byte> issuerDer = tbs.ReadEncodedValue();
            _ = ReadTime(tbs); // thisUpdate
            if (tbs.HasData && (tbs.PeekTag() == Asn1Tag.UtcTime || tbs.PeekTag() == Asn1Tag.GeneralizedTime))
                _ = ReadTime(tbs); // nextUpdate

            // Optional revokedCertificates SEQUENCE
            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Sequence)
            {
                bool sameIssuer = issuerDer.Span.SequenceEqual(signerCertificate.IssuerName.RawData);
                AsnReader revokedSeq = tbs.ReadSequence();
                while (revokedSeq.HasData)
                {
                    AsnReader entry = revokedSeq.ReadSequence();
                    BigInteger revokedSerial = entry.ReadInteger();
                    _ = ReadTime(entry); // revocationDate
                    if (entry.HasData && entry.PeekTag() == Asn1Tag.Sequence)
                        _ = entry.ReadEncodedValue(); // crlEntryExtensions
                    entry.ThrowIfNotEmpty();

                    if (sameIssuer)
                    {
                        byte[] revokedSerialBytes = revokedSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
                        if (XadesTimestampCodec.SerialNumbersEqual(revokedSerialBytes, signerCertificate.SerialNumberBytes.Span))
                            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_SIGNER_CERT_REVOKED", "Signer certificate is listed as revoked in embedded CRL.");
                    }
                }
            }

            // Optional crlExtensions [0] EXPLICIT
            if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
                _ = tbs.ReadEncodedValue();
            tbs.ThrowIfNotEmpty();

            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(certList, out string outerSigOid, out XmlDigestAlgorithm? outerPssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(outerSigOid, outerPssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm outerSigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_CRL_DISALLOWED_ALG", "Embedded CRL outer signature algorithm is disallowed.");
            }
            if (outerSigAlg != innerSigAlg)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_CRL_ALG_MISMATCH", "Embedded CRL inner and outer signature algorithms do not match.");

            byte[] signatureBytes = certList.ReadBitString(out int unusedBits);
            if (unusedBits != 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_CRL_INVALID_SIGNATURE", "Embedded CRL signature bit string has non-zero unused bits.");
            certList.ThrowIfNotEmpty();

            if (revocationTrustPolicy is not null)
            {
                VerifyIssuerSignature(tbsCrlDer.Span, signatureBytes, outerSigAlg, revocationTrustPolicy, minimumRsaKeySizeBits, "STX_XADES_CRL_SIGNATURE_INVALID");
            }
        }
        catch (AsnContentException ex)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_CRL_MALFORMED_DER", "Embedded CRL is not valid ASN.1 DER.", ex);
        }
    }

    public static void ValidateOcspResponseDer(
        ReadOnlySpan<byte> ocspDer,
        X509Certificate2 signerCertificate,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? revocationTrustPolicy,
        bool requireSignature,
        int minimumRsaKeySizeBits)
    {
        if (ocspDer.IsEmpty || ocspDer.Length > limits.MaxOcspDerBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_OCSP_SIZE_INVALID", "Embedded OCSP response DER length is empty or exceeds configured limit.");

        if (requireSignature && revocationTrustPolicy is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_REVOCATION_TRUST_REQUIRED", "A revocation trust policy is required to verify OCSP signatures.");

        try
        {
            var top = new AsnReader(ocspDer.ToArray(), AsnEncodingRules.DER);
            AsnReader ocspResp = top.ReadSequence();
            top.ThrowIfNotEmpty();

            // OCSPResponseStatus ::= ENUMERATED (successful = 0)
            OcspResponseStatus status = ocspResp.ReadEnumeratedValue<OcspResponseStatus>();
            if (status != OcspResponseStatus.Successful)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_UNSUCCESSFUL", "Embedded OCSP response status is not successful.");

            AsnReader respBytesWrapper = ocspResp.ReadSequence(Context0Constructed);
            AsnReader respBytes = respBytesWrapper.ReadSequence();
            respBytesWrapper.ThrowIfNotEmpty();
            ocspResp.ThrowIfNotEmpty();

            string respTypeOid = respBytes.ReadObjectIdentifier();
            if (!string.Equals(respTypeOid, XadesConstants.BasicOcspResponseOid, StringComparison.Ordinal))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_UNSUPPORTED_TYPE", "Embedded OCSP response is not BasicOCSPResponse.");

            byte[] basicRespDer = respBytes.ReadOctetString();
            respBytes.ThrowIfNotEmpty();

            var basicTop = new AsnReader(basicRespDer, AsnEncodingRules.DER);
            AsnReader basicResp = basicTop.ReadSequence();
            basicTop.ThrowIfNotEmpty();

            ReadOnlyMemory<byte> tbsRespDataDer = basicResp.PeekEncodedValue();
            AsnReader tbs = basicResp.ReadSequence();

            // Optional version [0] EXPLICIT (v1 = 0)
            if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
            {
                AsnReader verCtx = tbs.ReadSequence(Context0Constructed);
                _ = verCtx.ReadInteger();
                verCtx.ThrowIfNotEmpty();
            }

            // responderID CHOICE { byName [1], byKey [2] }
            if (tbs.HasData && (tbs.PeekTag() == Context1Constructed || tbs.PeekTag() == Context2Constructed))
                _ = tbs.ReadEncodedValue();
            else
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_MALFORMED_DER", "Embedded OCSP response is missing responderID.");

            _ = tbs.ReadGeneralizedTime(); // producedAt

            AsnReader responses = tbs.ReadSequence();
            if (!responses.HasData)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_EMPTY_RESPONSES", "Embedded OCSP response contains no SingleResponse entries.");

            while (responses.HasData)
            {
                AsnReader single = responses.ReadSequence();
                AsnReader certId = single.ReadSequence();
                if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(certId, out string certIdHashOid, out _) ||
                    !XadesConstants.TryParseDigestOid(certIdHashOid, out XmlDigestAlgorithm certIdHashAlg) ||
                    !ContainsDigestAlgorithm(allowedDigestAlgorithms, certIdHashAlg))
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP CertID uses a disallowed hash algorithm.");
                }
                _ = certId.ReadOctetString(); // issuerNameHash
                _ = certId.ReadOctetString(); // issuerKeyHash
                BigInteger respSerial = certId.ReadInteger();
                certId.ThrowIfNotEmpty();

                // CertStatus ::= CHOICE { good [0] IMPLICIT NULL, revoked [1] IMPLICIT RevokedInfo, unknown [2] IMPLICIT UnknownInfo }
                Asn1Tag statusTag = single.PeekTag();
                byte[] respSerialBytes = respSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
                bool matchesSigner = XadesTimestampCodec.SerialNumbersEqual(respSerialBytes, signerCertificate.SerialNumberBytes.Span);
                if (statusTag == Context0Primitive)
                {
                    _ = single.ReadEncodedValue();
                }
                else if (statusTag == Context1Constructed)
                {
                    _ = single.ReadEncodedValue();
                    if (matchesSigner)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_SIGNER_CERT_REVOKED", "Signer certificate status is revoked in embedded OCSP response.");
                }
                else if (statusTag == Context2Primitive)
                {
                    _ = single.ReadEncodedValue();
                    if (matchesSigner)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_OCSP_CERT_UNKNOWN", "Signer certificate status is unknown in embedded OCSP response.");
                }
                else
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_BAD_CERT_STATUS", "Embedded OCSP response has invalid CertStatus tag.");
                }

                _ = single.ReadGeneralizedTime(); // thisUpdate
                if (single.HasData && single.PeekTag() == Context0Constructed)
                    _ = single.ReadEncodedValue(); // nextUpdate
                if (single.HasData && single.PeekTag() == Context1Constructed)
                    _ = single.ReadEncodedValue(); // singleExtensions
                single.ThrowIfNotEmpty();
            }

            if (tbs.HasData && tbs.PeekTag() == Context1Constructed)
                _ = tbs.ReadEncodedValue(); // responseExtensions
            tbs.ThrowIfNotEmpty();

            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(basicResp, out string sigOid, out XmlDigestAlgorithm? pssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(sigOid, pssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm sigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP response uses a disallowed signature algorithm.");
            }
            XmlDigestAlgorithm sigDigest = XadesConstants.GetDigestAlgorithmForSignature(sigAlg);
            if (!ContainsDigestAlgorithm(allowedDigestAlgorithms, sigDigest))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP signature digest algorithm is disallowed.");

            byte[] signatureBytes = basicResp.ReadBitString(out int unusedBits);
            if (unusedBits != 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_INVALID_SIGNATURE", "Embedded OCSP signature bit string has non-zero unused bits.");

            // Optional certs [0] EXPLICIT SEQUENCE OF Certificate
            byte[]? embeddedResponderCertDer = null;
            if (basicResp.HasData && basicResp.PeekTag() == Context0Constructed)
            {
                AsnReader certsCtx = basicResp.ReadSequence(Context0Constructed);
                AsnReader certsSeq = certsCtx.ReadSequence();
                int count = 0;
                while (certsSeq.HasData)
                {
                    count++;
                    if (count > limits.MaxCertificateCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_CERTS", "Too many certificates embedded in OCSP response.");
                    ReadOnlyMemory<byte> certDer = certsSeq.ReadEncodedValue();
                    if (certDer.Length > limits.MaxCertificateDerBytes)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_CERT_SIZE_INVALID", "Embedded OCSP certificate exceeds configured limit.");
                    embeddedResponderCertDer ??= certDer.ToArray();
                }
                certsCtx.ThrowIfNotEmpty();
            }
            basicResp.ThrowIfNotEmpty();

            if (revocationTrustPolicy is not null)
            {
                XmlSignerHint hint = embeddedResponderCertDer is not null
                    ? new XmlSignerHint(embeddedResponderCertDer)
                    : XmlSignerHint.Empty;
                IReadOnlyList<X509Certificate2> candidates = revocationTrustPolicy.ResolveCandidateCertificates(hint);
                bool verified = false;
                if (candidates is not null)
                {
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        X509Certificate2 candidate = candidates[i];
                        if (candidate is null)
                            continue;
                        if (XadesTimestampCodec.VerifyRawSignature(tbsRespDataDer.Span, signatureBytes, sigAlg, candidate, minimumRsaKeySizeBits))
                        {
                            verified = true;
                            break;
                        }
                    }
                }
                if (!verified)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_OCSP_SIGNATURE_INVALID", "Embedded OCSP response signature verification failed.");
            }
        }
        catch (AsnContentException ex)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_OCSP_MALFORMED_DER", "Embedded OCSP response is not valid ASN.1 DER.", ex);
        }
    }

    private static void VerifyIssuerSignature(
        ReadOnlySpan<byte> tbsDer,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm sigAlg,
        IXmlSignerTrustPolicy trustPolicy,
        int minimumRsaKeySizeBits,
        string failureCode)
    {
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        if (candidates is not null)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                X509Certificate2 candidate = candidates[i];
                if (candidate is null)
                    continue;
                if (XadesTimestampCodec.VerifyRawSignature(tbsDer, signatureBytes, sigAlg, candidate, minimumRsaKeySizeBits))
                    return;
            }
        }

        throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, failureCode, "Embedded revocation material signature verification failed.");
    }

    private static DateTimeOffset ReadTime(AsnReader reader) =>
        reader.PeekTag() == Asn1Tag.UtcTime
            ? reader.ReadUtcTime().ToUniversalTime()
            : reader.ReadGeneralizedTime().ToUniversalTime();

    private static bool ContainsDigestAlgorithm(IReadOnlyList<XmlDigestAlgorithm> allowlist, XmlDigestAlgorithm candidate)
    {
        for (int i = 0; i < allowlist.Count; i++)
        {
            if (allowlist[i] == candidate)
                return true;
        }
        return false;
    }

    private enum OcspResponseStatus
    {
        Successful = 0,
    }
}
