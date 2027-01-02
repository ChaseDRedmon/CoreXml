using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.XAdES;

/// <summary>
/// Strict, offline-only ASN.1 DER validator for embedded X.509 CRLs and RFC 6960 OCSP responses.
/// Built purely on <see cref="System.Formats.Asn1"/> with zero network calls.
/// </summary>
internal static class XadesRevocationCodec
{
    internal static readonly TimeSpan DefaultMaxOcspAge = TimeSpan.FromHours(24);

    private static readonly Asn1Tag Context0Constructed = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag Context0Primitive = new(TagClass.ContextSpecific, 0, isConstructed: false);
    private static readonly Asn1Tag Context1Constructed = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag Context2Constructed = new(TagClass.ContextSpecific, 2, isConstructed: true);
    private static readonly Asn1Tag Context2Primitive = new(TagClass.ContextSpecific, 2, isConstructed: false);

    public static bool ValidateCrlDer(
        ReadOnlySpan<byte> crlDer,
        X509Certificate2 signerCertificate,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? revocationTrustPolicy,
        bool requireSignature,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves,
        DateTimeOffset evaluationTimeUtc,
        out bool signatureVerified)
    {
        signatureVerified = false;
        if (crlDer.IsEmpty || crlDer.Length > limits.MaxCrlDerBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CRL_SIZE_INVALID", "Embedded CRL DER length is empty or exceeds configured limit.");

        if (requireSignature && revocationTrustPolicy is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_REVOCATION_TRUST_REQUIRED", "A revocation trust policy is required to verify CRL signatures.");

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
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_CRL_BAD_VERSION", "Unsupported X.509 CRL version.");
            }

            ReadOnlyMemory<byte> innerAlgIdDer = tbs.HasData ? tbs.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(tbs, out string innerSigOid, out XmlDigestAlgorithm? innerPssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(innerSigOid, innerPssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm innerSigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_CRL_DISALLOWED_ALG", "Embedded CRL uses a disallowed signature algorithm.");
            }

            XmlDigestAlgorithm innerDigestAlg = XadesConstants.GetDigestAlgorithmForSignature(innerSigAlg);
            if (!ContainsDigestAlgorithm(allowedDigestAlgorithms, innerDigestAlg))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_CRL_DISALLOWED_ALG", "Embedded CRL digest algorithm is not allowlisted.");

            ReadOnlyMemory<byte> issuerDer = tbs.ReadEncodedValue();
            DateTimeOffset thisUpdate = ReadTime(tbs);
            DateTimeOffset? nextUpdate = null;
            if (tbs.HasData && (tbs.PeekTag() == Asn1Tag.UtcTime || tbs.PeekTag() == Asn1Tag.GeneralizedTime))
                nextUpdate = ReadTime(tbs);

            bool coversSigner = issuerDer.Span.SequenceEqual(signerCertificate.IssuerName.RawData);
            bool hasNegativeSerial = false;
            bool signerRevoked = false;
            bool hasUnhandledCriticalExtension = false;

            // Optional revokedCertificates SEQUENCE — defer semantic/revocation checks until after issuer signature verification.
            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Sequence)
            {
                AsnReader revokedSeq = tbs.ReadSequence();
                while (revokedSeq.HasData)
                {
                    AsnReader entry = revokedSeq.ReadSequence();
                    BigInteger revokedSerial = entry.ReadInteger();
                    if (revokedSerial < 0)
                        hasNegativeSerial = true;
                    _ = ReadTime(entry); // revocationDate
                    if (entry.HasData && entry.PeekTag() == Asn1Tag.Sequence)
                    {
                        if (HasCriticalExtension(entry.ReadSequence()))
                            hasUnhandledCriticalExtension = true;
                    }
                    entry.ThrowIfNotEmpty();

                    if (coversSigner && revokedSerial >= 0 && !signerRevoked)
                    {
                        byte[] revokedSerialBytes = revokedSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
                        if (XadesTimestampCodec.SerialNumbersEqual(revokedSerialBytes, signerCertificate.SerialNumberBytes.Span))
                            signerRevoked = true;
                    }
                }
            }

            // Optional crlExtensions [0] EXPLICIT SEQUENCE OF Extension — defer unhandled critical extension rejection until after signature verification.
            if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
            {
                AsnReader extCtx = tbs.ReadSequence(Context0Constructed);
                if (HasCriticalExtension(extCtx.ReadSequence()))
                    hasUnhandledCriticalExtension = true;
                extCtx.ThrowIfNotEmpty();
            }
            tbs.ThrowIfNotEmpty();

            ReadOnlyMemory<byte> outerAlgIdDer = certList.HasData ? certList.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(certList, out string outerSigOid, out XmlDigestAlgorithm? outerPssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(outerSigOid, outerPssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm outerSigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_CRL_DISALLOWED_ALG", "Embedded CRL outer signature algorithm is disallowed.");
            }
            if (outerSigAlg != innerSigAlg || !innerAlgIdDer.Span.SequenceEqual(outerAlgIdDer.Span))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_CRL_ALG_MISMATCH", "Embedded CRL inner and outer signature algorithms do not match.");

            byte[] signatureBytes = certList.ReadBitString(out int unusedBits);
            if (unusedBits != 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_CRL_INVALID_SIGNATURE", "Embedded CRL signature bit string has non-zero unused bits.");
            certList.ThrowIfNotEmpty();

            // Verify CRL issuer signature FIRST so unauthenticated CRLs cannot trigger freshness, revocation, or extension oracles.
            if (revocationTrustPolicy is not null)
            {
                VerifyCrlIssuerSignature(
                    tbsCrlDer.Span,
                    signatureBytes,
                    outerSigAlg,
                    issuerDer.Span,
                    revocationTrustPolicy,
                    limits,
                    minimumRsaKeySizeBits,
                    allowedEcCurves,
                    evaluationTimeUtc);
                signatureVerified = true;
            }

            // Enforce mandatory nextUpdate and freshness window fail-closed.
            if (nextUpdate is not { } nu)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_CRL_MISSING_NEXT_UPDATE", "Embedded CRL is missing mandatory nextUpdate.");
            if (nu < thisUpdate)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_CRL_INVALID_WINDOW", "Embedded CRL nextUpdate precedes thisUpdate.");
            if (evaluationTimeUtc < thisUpdate)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_CRL_NOT_YET_VALID", "Embedded CRL is not yet valid at the evaluation time.");
            if (evaluationTimeUtc > nu)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_CRL_EXPIRED", "Embedded CRL has expired at the evaluation time.");

            if (hasNegativeSerial)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_CRL_INVALID_SERIAL", "Embedded CRL contains a negative revoked certificate serial number.");
            if (signerRevoked)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_SIGNER_CERT_REVOKED", "Signer certificate is listed as revoked in embedded CRL.");
            if (hasUnhandledCriticalExtension)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_CRL_UNHANDLED_CRITICAL_EXT", "Embedded CRL contains an unhandled critical extension.");

            return coversSigner;
        }
        catch (AsnContentException)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_CRL_MALFORMED_DER", "Embedded CRL is not valid ASN.1 DER.");
        }
    }

    public static bool ValidateOcspResponseDer(
        ReadOnlySpan<byte> ocspDer,
        X509Certificate2 signerCertificate,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? revocationTrustPolicy,
        bool requireSignature,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves,
        DateTimeOffset evaluationTimeUtc,
        out bool signatureVerified)
    {
        signatureVerified = false;
        if (ocspDer.IsEmpty || ocspDer.Length > limits.MaxOcspDerBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_OCSP_SIZE_INVALID", "Embedded OCSP response DER length is empty or exceeds configured limit.");

        if (requireSignature && revocationTrustPolicy is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_REVOCATION_TRUST_REQUIRED", "A revocation trust policy is required to verify OCSP signatures.");

        try
        {
            var top = new AsnReader(ocspDer.ToArray(), AsnEncodingRules.DER);
            AsnReader ocspResp = top.ReadSequence();
            top.ThrowIfNotEmpty();

            // OCSPResponseStatus ::= ENUMERATED (successful = 0)
            OcspResponseStatus status = ocspResp.ReadEnumeratedValue<OcspResponseStatus>();
            if (status != OcspResponseStatus.Successful)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_UNSUCCESSFUL", "Embedded OCSP response status is not successful.");

            AsnReader respBytesWrapper = ocspResp.ReadSequence(Context0Constructed);
            AsnReader respBytes = respBytesWrapper.ReadSequence();
            respBytesWrapper.ThrowIfNotEmpty();
            ocspResp.ThrowIfNotEmpty();

            string respTypeOid = respBytes.ReadObjectIdentifier();
            if (!string.Equals(respTypeOid, XadesConstants.BasicOcspResponseOid, StringComparison.Ordinal))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_UNSUPPORTED_TYPE", "Embedded OCSP response is not BasicOCSPResponse.");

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
            ReadOnlyMemory<byte>? responderByNameDer = null;
            byte[]? responderByKeyHash = null;
            if (tbs.HasData && tbs.PeekTag() == Context1Constructed)
            {
                AsnReader byNameCtx = tbs.ReadSequence(Context1Constructed);
                responderByNameDer = byNameCtx.ReadEncodedValue();
                byNameCtx.ThrowIfNotEmpty();
            }
            else if (tbs.HasData && tbs.PeekTag() == Context2Constructed)
            {
                AsnReader byKeyCtx = tbs.ReadSequence(Context2Constructed);
                responderByKeyHash = byKeyCtx.ReadOctetString();
                byKeyCtx.ThrowIfNotEmpty();
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_MALFORMED_DER", "Embedded OCSP response is missing responderID.");
            }

            DateTimeOffset producedAt = tbs.ReadGeneralizedTime().ToUniversalTime();

            AsnReader responses = tbs.ReadSequence();
            if (!responses.HasData)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_EMPTY_RESPONSES", "Embedded OCSP response contains no SingleResponse entries.");

            var singleResponses = new List<ParsedOcspSingle>(4);
            bool hasNegativeSerial = false;
            bool hasInvalidWindow = false;
            bool hasUnhandledCriticalExtension = false;
            while (responses.HasData)
            {
                AsnReader single = responses.ReadSequence();
                AsnReader certId = single.ReadSequence();
                if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(certId, out string certIdHashOid, out _) ||
                    !XadesConstants.TryParseDigestOid(certIdHashOid, out XmlDigestAlgorithm certIdHashAlg) ||
                    !ContainsDigestAlgorithm(allowedDigestAlgorithms, certIdHashAlg))
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP CertID uses a disallowed hash algorithm.");
                }
                byte[] issuerNameHash = certId.ReadOctetString();
                byte[] issuerKeyHash = certId.ReadOctetString();
                BigInteger respSerial = certId.ReadInteger();
                certId.ThrowIfNotEmpty();

                byte[] respSerialBytes;
                if (respSerial < 0)
                {
                    hasNegativeSerial = true;
                    respSerialBytes = [];
                }
                else
                {
                    respSerialBytes = respSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
                }
                Asn1Tag statusTag = single.PeekTag();
                OcspCertStatus certStatus;
                if (statusTag == Context0Primitive)
                {
                    _ = single.ReadEncodedValue();
                    certStatus = OcspCertStatus.Good;
                }
                else if (statusTag == Context1Constructed)
                {
                    _ = single.ReadEncodedValue();
                    certStatus = OcspCertStatus.Revoked;
                }
                else if (statusTag == Context2Primitive)
                {
                    _ = single.ReadEncodedValue();
                    certStatus = OcspCertStatus.Unknown;
                }
                else
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_BAD_CERT_STATUS", "Embedded OCSP response has invalid CertStatus tag.");
                }

                DateTimeOffset thisUpdate = single.ReadGeneralizedTime().ToUniversalTime();
                DateTimeOffset? nextUpdate = null;
                if (single.HasData && single.PeekTag() == Context0Constructed)
                {
                    AsnReader nuCtx = single.ReadSequence(Context0Constructed);
                    nextUpdate = nuCtx.ReadGeneralizedTime().ToUniversalTime();
                    nuCtx.ThrowIfNotEmpty();
                }
                if (single.HasData && single.PeekTag() == Context1Constructed)
                {
                    AsnReader sExtCtx = single.ReadSequence(Context1Constructed);
                    if (HasCriticalExtension(sExtCtx.ReadSequence()))
                        hasUnhandledCriticalExtension = true;
                    sExtCtx.ThrowIfNotEmpty();
                }
                single.ThrowIfNotEmpty();

                if (nextUpdate is { } nu && nu < thisUpdate)
                    hasInvalidWindow = true;

                singleResponses.Add(new ParsedOcspSingle(certIdHashAlg, issuerNameHash, issuerKeyHash, respSerialBytes, certStatus, thisUpdate, nextUpdate));
            }

            if (tbs.HasData && tbs.PeekTag() == Context1Constructed)
            {
                AsnReader rExtCtx = tbs.ReadSequence(Context1Constructed);
                if (HasCriticalExtension(rExtCtx.ReadSequence()))
                    hasUnhandledCriticalExtension = true;
                rExtCtx.ThrowIfNotEmpty();
            }
            tbs.ThrowIfNotEmpty();

            if (!XadesTimestampCodec.TryParseAlgorithmIdentifier(basicResp, out string sigOid, out XmlDigestAlgorithm? pssDigest) ||
                !XadesTimestampCodec.TryMapSignatureAlgorithmOid(sigOid, pssDigest, fallbackDigestAlg: null, out XmlSignatureAlgorithm sigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP response uses a disallowed signature algorithm.");
            }
            XmlDigestAlgorithm sigDigest = XadesConstants.GetDigestAlgorithmForSignature(sigAlg);
            if (!ContainsDigestAlgorithm(allowedDigestAlgorithms, sigDigest))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_OCSP_DISALLOWED_ALG", "Embedded OCSP signature digest algorithm is disallowed.");

            byte[] signatureBytes = basicResp.ReadBitString(out int unusedBits);
            if (unusedBits != 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_INVALID_SIGNATURE", "Embedded OCSP signature bit string has non-zero unused bits.");

            // Collect ALL certs in certs [0] EXPLICIT SEQUENCE OF Certificate (bounded).
            var embeddedCerts = new List<ReadOnlyMemory<byte>>(4);
            if (basicResp.HasData && basicResp.PeekTag() == Context0Constructed)
            {
                AsnReader certsCtx = basicResp.ReadSequence(Context0Constructed);
                AsnReader certsSeq = certsCtx.ReadSequence();
                while (certsSeq.HasData)
                {
                    if (embeddedCerts.Count >= limits.MaxCertificateCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CERTS", "Too many certificates embedded in OCSP response.");
                    ReadOnlyMemory<byte> certDer = certsSeq.ReadEncodedValue();
                    if (certDer.Length > limits.MaxCertificateDerBytes)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CERT_SIZE_INVALID", "Embedded OCSP certificate exceeds configured limit.");
                    embeddedCerts.Add(certDer);
                }
                certsCtx.ThrowIfNotEmpty();
            }
            basicResp.ThrowIfNotEmpty();

            // Verify responder signature & resolve the trusted responder certificate BEFORE checking producedAt or SingleResponse entries.
            X509Certificate2? verifiedResponderCert = null;
            if (revocationTrustPolicy is not null)
            {
                verifiedResponderCert = VerifyOcspResponderSignature(
                    tbsRespDataDer.Span,
                    signatureBytes,
                    sigAlg,
                    responderByNameDer,
                    responderByKeyHash,
                    embeddedCerts,
                    signerCertificate,
                    revocationTrustPolicy,
                    limits,
                    minimumRsaKeySizeBits,
                    allowedEcCurves,
                    evaluationTimeUtc);
                signatureVerified = true;
            }

            if (evaluationTimeUtc < producedAt)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_OCSP_NOT_YET_VALID", "Embedded OCSP producedAt is in the future relative to evaluation time.");
            if (hasNegativeSerial)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_INVALID_SERIAL", "Embedded OCSP CertID contains a negative serial number.");
            if (hasInvalidWindow)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_INVALID_WINDOW", "Embedded OCSP nextUpdate precedes thisUpdate.");
            if (hasUnhandledCriticalExtension)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_OCSP_UNHANDLED_CRITICAL_EXT", "Embedded OCSP response contains an unhandled critical extension.");

            // Now bind SingleResponse entries strictly to signerCertificate (issuerNameHash + issuerKeyHash + serial + freshness + status).
            bool coversSigner = false;
            byte[]? verifiedResponderSpki = null;
            byte[]? verifiedResponderKeyBits = null;
            if (verifiedResponderCert is not null)
            {
                try
                {
                    verifiedResponderSpki = verifiedResponderCert.PublicKey.ExportSubjectPublicKeyInfo();
                    verifiedResponderKeyBits = verifiedResponderCert.PublicKey.EncodedKeyValue.RawData;
                }
                catch (CryptographicException)
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_CERT_DER", "Invalid OCSP responder certificate public key.");
                }
            }

            for (int i = 0; i < singleResponses.Count; i++)
            {
                ParsedOcspSingle sr = singleResponses[i];
                if (!XadesTimestampCodec.SerialNumbersEqual(sr.SerialBytes, signerCertificate.SerialNumberBytes.Span))
                    continue;

                byte[] expectedIssuerNameHash = XadesConstants.ComputeHash(sr.CertIdHashAlgorithm, signerCertificate.IssuerName.RawData);
                if (!CryptographicOperations.FixedTimeEquals(expectedIssuerNameHash, sr.IssuerNameHash))
                    continue;

                if (verifiedResponderCert is not null)
                {
                    byte[] expectedSpkiHash = XadesConstants.ComputeHash(sr.CertIdHashAlgorithm, verifiedResponderSpki);
                    byte[] expectedKeyBitsHash = XadesConstants.ComputeHash(sr.CertIdHashAlgorithm, verifiedResponderKeyBits);
                    if (!CryptographicOperations.FixedTimeEquals(expectedSpkiHash, sr.IssuerKeyHash) &&
                        !CryptographicOperations.FixedTimeEquals(expectedKeyBitsHash, sr.IssuerKeyHash))
                    {
                        continue;
                    }
                }

                // Freshness check on the covering response.
                if (evaluationTimeUtc < sr.ThisUpdate)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_OCSP_NOT_YET_VALID", "Embedded OCSP SingleResponse is not yet valid at the evaluation time.");
                if (sr.NextUpdate is { } nu)
                {
                    if (evaluationTimeUtc > nu)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_OCSP_EXPIRED", "Embedded OCSP SingleResponse has expired at the evaluation time.");
                }
                else if (evaluationTimeUtc - sr.ThisUpdate > DefaultMaxOcspAge || evaluationTimeUtc - producedAt > DefaultMaxOcspAge)
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_OCSP_EXPIRED", "Embedded OCSP SingleResponse has no nextUpdate and exceeds maximum allowed age.");
                }

                if (sr.Status == OcspCertStatus.Revoked)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_SIGNER_CERT_REVOKED", "Signer certificate status is revoked in embedded OCSP response.");
                if (sr.Status == OcspCertStatus.Unknown)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_OCSP_CERT_UNKNOWN", "Signer certificate status is unknown in embedded OCSP response.");

                coversSigner = true;
            }

            return coversSigner;
        }
        catch (AsnContentException)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_OCSP_MALFORMED_DER", "Embedded OCSP response is not valid ASN.1 DER.");
        }
    }

    private static void VerifyCrlIssuerSignature(
        ReadOnlySpan<byte> tbsDer,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm sigAlg,
        ReadOnlySpan<byte> issuerDer,
        IXmlSignerTrustPolicy trustPolicy,
        XadesLimits limits,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves,
        DateTimeOffset evaluationTimeUtc)
    {
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        if (candidates is not null)
        {
            var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, allowedEcCurves);
            string sigAlgUri = XmlSecurityAlgorithmUris.GetUri(sigAlg);
            int verificationAttempts = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                X509Certificate2 candidate = candidates[i];
                if (candidate is null)
                    continue;
                if (!candidate.SubjectName.RawData.AsSpan().SequenceEqual(issuerDer))
                    continue;
                if (!IsCertificateValidAt(candidate, evaluationTimeUtc))
                    continue;
                if (!HasCrlSignKeyUsage(candidate))
                    continue;
                if (++verificationAttempts > limits.MaxCandidateVerificationAttempts)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CANDIDATE_KEY_LIMIT", "Candidate CRL issuer verification attempts exceeded configured limit.");

                XmlTrustDecision decision = trustPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
                    candidate,
                    sigAlgUri,
                    sigAlg,
                    keyPolicy,
                    XmlCryptoProviderSet.Empty)
                {
                    RequiredKeyUsage = X509KeyUsageFlags.CrlSign,
                });
                if (!decision.IsTrusted)
                    continue;
                if (XadesTimestampCodec.VerifyRawSignature(tbsDer, signatureBytes, sigAlg, candidate, minimumRsaKeySizeBits, allowedEcCurves))
                    return;
            }
        }

        throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_CRL_SIGNATURE_INVALID", "Embedded CRL signature verification failed against trusted CRL issuers.");
    }

    private static X509Certificate2 VerifyOcspResponderSignature(
        ReadOnlySpan<byte> tbsDer,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm sigAlg,
        ReadOnlyMemory<byte>? responderByNameDer,
        byte[]? responderByKeyHash,
        List<ReadOnlyMemory<byte>> embeddedCerts,
        X509Certificate2 signerCertificate,
        IXmlSignerTrustPolicy trustPolicy,
        XadesLimits limits,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves,
        DateTimeOffset evaluationTimeUtc)
    {
        // Match the hint cert from embeddedCerts against responderID (never assume index 0).
        XmlSignerHint hint = XmlSignerHint.Empty;
        for (int i = 0; i < embeddedCerts.Count; i++)
        {
            using X509Certificate2 emb = XadesTimestampCodec.LoadCertificateBounded(embeddedCerts[i].Span, limits.MaxCertificateDerBytes);
            if (MatchesResponderId(emb, responderByNameDer, responderByKeyHash))
            {
                hint = new XmlSignerHint(embeddedCerts[i]);
                break;
            }
        }

        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(hint);
        if (candidates is not null)
        {
            var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, allowedEcCurves);
            string sigAlgUri = XmlSecurityAlgorithmUris.GetUri(sigAlg);
            int verificationAttempts = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                X509Certificate2 candidate = candidates[i];
                if (candidate is null)
                    continue;
                if (!MatchesResponderId(candidate, responderByNameDer, responderByKeyHash))
                    continue;
                if (!IsCertificateValidAt(candidate, evaluationTimeUtc))
                    continue;
                // Responder must either be the signer's CA issuer itself or possess id-kp-OCSPSigning EKU.
                bool isDirectIssuer = candidate.SubjectName.RawData.AsSpan().SequenceEqual(signerCertificate.IssuerName.RawData);
                if (!isDirectIssuer && !HasOcspSigningEku(candidate))
                    continue;
                if (++verificationAttempts > limits.MaxCandidateVerificationAttempts)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CANDIDATE_KEY_LIMIT", "Candidate OCSP responder verification attempts exceeded configured limit.");

                XmlTrustDecision decision = trustPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
                    candidate,
                    sigAlgUri,
                    sigAlg,
                    keyPolicy,
                    XmlCryptoProviderSet.Empty));
                if (!decision.IsTrusted)
                    continue;
                if (XadesTimestampCodec.VerifyRawSignature(tbsDer, signatureBytes, sigAlg, candidate, minimumRsaKeySizeBits, allowedEcCurves))
                    return candidate;
            }
        }

        throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_OCSP_SIGNATURE_INVALID", "Embedded OCSP response signature verification failed against trusted responders.");
    }

    private static bool MatchesResponderId(X509Certificate2 cert, ReadOnlyMemory<byte>? byNameDer, byte[]? byKeyHash)
    {
        if (byNameDer is { } nameDer)
            return cert.SubjectName.RawData.AsSpan().SequenceEqual(nameDer.Span);
        if (byKeyHash is not null)
        {
            byte[] ski = ExtractSubjectKeyIdentifier(cert);
            if (ski.Length > 0 && ski.AsSpan().SequenceEqual(byKeyHash))
                return true;
            try
            {
                byte[] sha256Spki = SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo());
                if (sha256Spki.AsSpan().SequenceEqual(byKeyHash))
                    return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
        return false;
    }

    private static byte[] ExtractSubjectKeyIdentifier(X509Certificate2 cert)
    {
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509SubjectKeyIdentifierExtension skiExt)
                return skiExt.SubjectKeyIdentifierBytes.ToArray();
        }
        return [];
    }

    private static bool IsCertificateValidAt(X509Certificate2 cert, DateTimeOffset utcTime)
    {
        DateTimeOffset nb = new(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        DateTimeOffset na = new(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        return utcTime >= nb && utcTime <= na;
    }

    private static bool HasCrlSignKeyUsage(X509Certificate2 cert)
    {
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509KeyUsageExtension ku)
                return ku.KeyUsages.HasFlag(X509KeyUsageFlags.CrlSign);
        }
        return true;
    }

    private static bool HasOcspSigningEku(X509Certificate2 cert)
    {
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509EnhancedKeyUsageExtension eku)
            {
                foreach (Oid oid in eku.EnhancedKeyUsages)
                {
                    if (string.Equals(oid.Value, XadesConstants.OcspSigningEkuOid, StringComparison.Ordinal))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasCriticalExtension(AsnReader extSeq)
    {
        bool hasCritical = false;
        while (extSeq.HasData)
        {
            AsnReader ext = extSeq.ReadSequence();
            _ = ext.ReadObjectIdentifier();
            bool critical = false;
            if (ext.HasData && ext.PeekTag() == Asn1Tag.Boolean)
                critical = ext.ReadBoolean();
            _ = ext.ReadOctetString();
            ext.ThrowIfNotEmpty();
            if (critical)
                hasCritical = true;
        }
        return hasCritical;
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

    private sealed record ParsedOcspSingle(
        XmlDigestAlgorithm CertIdHashAlgorithm,
        byte[] IssuerNameHash,
        byte[] IssuerKeyHash,
        byte[] SerialBytes,
        OcspCertStatus Status,
        DateTimeOffset ThisUpdate,
        DateTimeOffset? NextUpdate);

    private enum OcspCertStatus
    {
        Good = 0,
        Revoked = 1,
        Unknown = 2,
    }

    private enum OcspResponseStatus
    {
        Successful = 0,
    }
}
