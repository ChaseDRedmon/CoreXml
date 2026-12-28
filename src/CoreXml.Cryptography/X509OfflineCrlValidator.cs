using System.Collections.Immutable;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

/// <summary>
/// Strict offline ASN.1 DER X.509 CRL validator built on <see cref="System.Formats.Asn1"/>.
/// Performs zero network calls and fails closed on missing <c>nextUpdate</c>, stale windows,
/// weak/unknown signature algorithms, unhandled critical extensions, or missing covering CRLs.
/// </summary>
internal static class X509OfflineCrlValidator
{
    private const int MaxCrlDerBytes = 8 * 1024 * 1024;
    private const string RsaSha256Oid = "1.2.840.113549.1.1.11";
    private const string RsaSha384Oid = "1.2.840.113549.1.1.12";
    private const string RsaSha512Oid = "1.2.840.113549.1.1.13";
    private const string RsaPssOid = "1.2.840.113549.1.1.10";
    private const string Mgf1Oid = "1.2.840.113549.1.1.8";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    private const string Sha384Oid = "2.16.840.1.101.3.4.2.2";
    private const string Sha512Oid = "2.16.840.1.101.3.4.2.3";
    private const string EcdsaSha256Oid = "1.2.840.10045.4.3.2";
    private const string EcdsaSha384Oid = "1.2.840.10045.4.3.3";
    private const string EcdsaSha512Oid = "1.2.840.10045.4.3.4";

    private static readonly Asn1Tag Context0Constructed = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag Context1Constructed = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag Context2Constructed = new(TagClass.ContextSpecific, 2, isConstructed: true);
    private static readonly Asn1Tag Context3Constructed = new(TagClass.ContextSpecific, 3, isConstructed: true);

    private enum CrlSignatureKind
    {
        RsaPkcs1,
        RsaPss,
        Ecdsa,
    }

    internal static bool ValidateCertificateAgainstCrls(
        X509Certificate2 subjectCert,
        X509Certificate2 issuerCert,
        ImmutableArray<ReadOnlyMemory<byte>> crls,
        DateTimeOffset evaluationTimeUtc,
        TimeSpan clockSkew,
        out string failureCode)
    {
        failureCode = "CXML_TRUST_REVOCATION_UNKNOWN";
        if (crls.IsDefaultOrEmpty)
            return false;

        string? lastFailureCode = null;
        bool sawValidNotRevoked = false;
        ReadOnlySpan<byte> issuerSubjectDer = issuerCert.SubjectName.RawData;
        ReadOnlySpan<byte> targetSerial = NormalizeUnsignedSerial(subjectCert.SerialNumberBytes.Span);
        long nowTicks = evaluationTimeUtc.UtcTicks;
        long skewTicks = clockSkew.Ticks;

        for (int i = 0; i < crls.Length; i++)
        {
            ReadOnlyMemory<byte> crlDer = crls[i];
            if (crlDer.IsEmpty || crlDer.Length > MaxCrlDerBytes)
            {
                lastFailureCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                continue;
            }

            try
            {
                CrlCheckStatus status = EvaluateSingleCrl(
                    crlDer,
                    issuerCert,
                    issuerSubjectDer,
                    targetSerial,
                    nowTicks,
                    skewTicks,
                    out string? crlError);

                switch (status)
                {
                    case CrlCheckStatus.NotRevoked:
                        sawValidNotRevoked = true;
                        break;
                    case CrlCheckStatus.Revoked:
                        failureCode = "CXML_TRUST_CERT_REVOKED";
                        return false;
                    case CrlCheckStatus.IssuerMismatch:
                        break;
                    default:
                        lastFailureCode = crlError ?? "CXML_TRUST_REVOCATION_UNKNOWN";
                        break;
                }
            }
            catch (AsnContentException)
            {
                lastFailureCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            }
            catch (CryptographicException)
            {
                lastFailureCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            }
        }

        if (sawValidNotRevoked)
        {
            failureCode = string.Empty;
            return true;
        }

        failureCode = lastFailureCode ?? "CXML_TRUST_REVOCATION_UNKNOWN";
        return false;
    }

    private enum CrlCheckStatus
    {
        IssuerMismatch,
        Invalid,
        Revoked,
        NotRevoked,
    }

    private static CrlCheckStatus EvaluateSingleCrl(
        ReadOnlyMemory<byte> crlDer,
        X509Certificate2 issuerCert,
        ReadOnlySpan<byte> issuerSubjectDer,
        ReadOnlySpan<byte> targetSerial,
        long nowTicks,
        long skewTicks,
        out string? errorCode)
    {
        errorCode = null;
        var top = new AsnReader(crlDer, AsnEncodingRules.DER);
        AsnReader certList = top.ReadSequence();
        top.ThrowIfNotEmpty();

        ReadOnlyMemory<byte> tbsDer = certList.PeekEncodedValue();
        AsnReader tbs = certList.ReadSequence();

        // Optional version: v1 (0) or v2 (1)
        if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Integer)
        {
            ReadOnlySpan<byte> verBytes = tbs.ReadIntegerBytes().Span;
            if (verBytes.Length != 1 || (verBytes[0] != 0 && verBytes[0] != 1))
            {
                errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                return CrlCheckStatus.Invalid;
            }
        }

        ReadOnlyMemory<byte> innerAlgIdDer = tbs.HasData ? tbs.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
        if (!TryParseSignatureAlgorithm(tbs, out CrlSignatureKind innerKind, out HashAlgorithmName innerHash))
        {
            errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            return CrlCheckStatus.Invalid;
        }

        ReadOnlyMemory<byte> crlIssuerDer = tbs.ReadEncodedValue();
        if (!crlIssuerDer.Span.SequenceEqual(issuerSubjectDer))
            return CrlCheckStatus.IssuerMismatch;

        DateTimeOffset thisUpdate = ReadTime(tbs);
        if (!tbs.HasData || (tbs.PeekTag() != Asn1Tag.UtcTime && tbs.PeekTag() != Asn1Tag.GeneralizedTime))
        {
            // Missing nextUpdate fails closed — freshness cannot be proven.
            errorCode = "CXML_TRUST_REVOCATION_STALE";
            return CrlCheckStatus.Invalid;
        }

        DateTimeOffset nextUpdate = ReadTime(tbs);

        // Optional revokedCertificates SEQUENCE
        bool foundRevoked = false;
        if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Sequence)
        {
            AsnReader revokedSeq = tbs.ReadSequence();
            while (revokedSeq.HasData)
            {
                AsnReader entry = revokedSeq.ReadSequence();
                ReadOnlySpan<byte> serialBytes = entry.ReadIntegerBytes().Span;
                if (serialBytes.IsEmpty || (serialBytes[0] & 0x80) != 0)
                {
                    errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                    return CrlCheckStatus.Invalid;
                }

                _ = ReadTime(entry); // revocationDate
                if (entry.HasData && entry.PeekTag() == Asn1Tag.Sequence)
                {
                    if (HasCriticalExtension(entry.ReadSequence()))
                    {
                        errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                        return CrlCheckStatus.Invalid;
                    }
                }

                entry.ThrowIfNotEmpty();

                if (!foundRevoked && NormalizeUnsignedSerial(serialBytes).SequenceEqual(targetSerial))
                    foundRevoked = true;
            }
        }

        // Optional crlExtensions [0] EXPLICIT Extensions
        if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
        {
            AsnReader extCtx = tbs.ReadSequence(Context0Constructed);
            AsnReader extSeq = extCtx.ReadSequence();
            if (HasCriticalExtension(extSeq))
            {
                errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                return CrlCheckStatus.Invalid;
            }
            extCtx.ThrowIfNotEmpty();
        }

        tbs.ThrowIfNotEmpty();

        ReadOnlyMemory<byte> outerAlgIdDer = certList.HasData ? certList.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
        if (!TryParseSignatureAlgorithm(certList, out CrlSignatureKind outerKind, out HashAlgorithmName outerHash) ||
            outerKind != innerKind ||
            outerHash != innerHash ||
            !innerAlgIdDer.Span.SequenceEqual(outerAlgIdDer.Span))
        {
            errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            return CrlCheckStatus.Invalid;
        }

        byte[] signatureBytes = certList.ReadBitString(out int unusedBits);
        if (unusedBits != 0)
        {
            errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            return CrlCheckStatus.Invalid;
        }

        certList.ThrowIfNotEmpty();

        if (!CanIssuerSignCrl(issuerCert) || !VerifyCrlSignature(tbsDer.Span, signatureBytes, outerKind, outerHash, issuerCert))
        {
            errorCode = "CXML_TRUST_REVOCATION_UNKNOWN";
            return CrlCheckStatus.Invalid;
        }

        // Enforce freshness window only after verifying the issuer signature on the CRL.
        if (nextUpdate.UtcTicks < thisUpdate.UtcTicks ||
            thisUpdate.UtcTicks - nowTicks > skewTicks ||
            nowTicks - nextUpdate.UtcTicks > skewTicks)
        {
            errorCode = "CXML_TRUST_REVOCATION_STALE";
            return CrlCheckStatus.Invalid;
        }

        return foundRevoked ? CrlCheckStatus.Revoked : CrlCheckStatus.NotRevoked;
    }

    private static bool CanIssuerSignCrl(X509Certificate2 issuerCert)
    {
        foreach (X509Extension extension in issuerCert.Extensions)
        {
            if (extension is X509KeyUsageExtension keyUsage &&
                !keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.CrlSign))
            {
                return false;
            }
        }
        return true;
    }

    private static bool VerifyCrlSignature(
        ReadOnlySpan<byte> tbsDer,
        ReadOnlySpan<byte> signatureBytes,
        CrlSignatureKind kind,
        HashAlgorithmName hashAlg,
        X509Certificate2 issuerCert)
    {
        switch (kind)
        {
            case CrlSignatureKind.RsaPkcs1:
            {
                using RSA? rsa = issuerCert.GetRSAPublicKey();
                if (rsa is null || rsa.KeySize < 2048)
                    return false;
                return rsa.VerifyData(tbsDer, signatureBytes, hashAlg, RSASignaturePadding.Pkcs1);
            }
            case CrlSignatureKind.RsaPss:
            {
                using RSA? rsa = issuerCert.GetRSAPublicKey();
                if (rsa is null || rsa.KeySize < 2048)
                    return false;
                return rsa.VerifyData(tbsDer, signatureBytes, hashAlg, RSASignaturePadding.Pss);
            }
            case CrlSignatureKind.Ecdsa:
            {
                using ECDsa? ecdsa = issuerCert.GetECDsaPublicKey();
                if (ecdsa is null)
                    return false;
                ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: false);
                string? curveOid = parameters.Curve.IsNamed ? parameters.Curve.Oid?.Value : null;
                if (!XmlKeyConstraintPolicy.TryGetEcCurveFromOid(curveOid, out _))
                    return false;
                return ecdsa.VerifyData(tbsDer, signatureBytes, hashAlg, DSASignatureFormat.Rfc3279DerSequence);
            }
            default:
                return false;
        }
    }

    internal static bool HasAllowedCertificateSignatureAlgorithm(X509Certificate2 certificate)
    {
        try
        {
            var top = new AsnReader(certificate.RawDataMemory, AsnEncodingRules.DER);
            AsnReader certSeq = top.ReadSequence();
            top.ThrowIfNotEmpty();

            AsnReader tbs = certSeq.ReadSequence();
            if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
                _ = tbs.ReadEncodedValue(); // optional [0] EXPLICIT version
            _ = tbs.ReadIntegerBytes(); // serialNumber
            ReadOnlyMemory<byte> innerAlgDer = tbs.HasData ? tbs.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!TryParseCertificateSignatureAlgorithm(tbs, out CrlSignatureKind innerKind, out HashAlgorithmName innerHash, out string? innerModernOid))
                return false;

            ReadOnlyMemory<byte> outerAlgDer = certSeq.HasData ? certSeq.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!TryParseCertificateSignatureAlgorithm(certSeq, out CrlSignatureKind outerKind, out HashAlgorithmName outerHash, out string? outerModernOid))
                return false;

            return innerKind == outerKind &&
                innerHash == outerHash &&
                string.Equals(innerModernOid, outerModernOid, StringComparison.Ordinal) &&
                innerAlgDer.Span.SequenceEqual(outerAlgDer.Span);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static bool TryParseCertificateSignatureAlgorithm(
        AsnReader parent,
        out CrlSignatureKind kind,
        out HashAlgorithmName hashAlg,
        out string? modernOid)
    {
        kind = default;
        hashAlg = default;
        modernOid = null;
        if (!parent.HasData || parent.PeekTag() != Asn1Tag.Sequence)
            return false;

        ReadOnlyMemory<byte> algIdDer = parent.PeekEncodedValue();
        var probe = new AsnReader(algIdDer, AsnEncodingRules.DER);
        AsnReader seq = probe.ReadSequence();
        string oid = seq.ReadObjectIdentifier();
        if (oid is "2.16.840.1.101.3.4.3.17" or "2.16.840.1.101.3.4.3.18" or "2.16.840.1.101.3.4.3.19" or "1.3.101.112" or "1.3.101.113")
        {
            seq.ThrowIfNotEmpty();
            _ = parent.ReadEncodedValue();
            modernOid = oid;
            return true;
        }

        return TryParseSignatureAlgorithm(parent, out kind, out hashAlg);
    }

    private static bool TryParseSignatureAlgorithm(
        AsnReader parent,
        out CrlSignatureKind kind,
        out HashAlgorithmName hashAlg)
    {
        kind = default;
        hashAlg = default;
        if (!parent.HasData || parent.PeekTag() != Asn1Tag.Sequence)
            return false;

        AsnReader algId = parent.ReadSequence();
        string oid = algId.ReadObjectIdentifier();

        switch (oid)
        {
            case RsaSha256Oid:
                SkipOptionalNull(algId);
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.RsaPkcs1;
                hashAlg = HashAlgorithmName.SHA256;
                return true;
            case RsaSha384Oid:
                SkipOptionalNull(algId);
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.RsaPkcs1;
                hashAlg = HashAlgorithmName.SHA384;
                return true;
            case RsaSha512Oid:
                SkipOptionalNull(algId);
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.RsaPkcs1;
                hashAlg = HashAlgorithmName.SHA512;
                return true;
            case EcdsaSha256Oid:
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.Ecdsa;
                hashAlg = HashAlgorithmName.SHA256;
                return true;
            case EcdsaSha384Oid:
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.Ecdsa;
                hashAlg = HashAlgorithmName.SHA384;
                return true;
            case EcdsaSha512Oid:
                algId.ThrowIfNotEmpty();
                kind = CrlSignatureKind.Ecdsa;
                hashAlg = HashAlgorithmName.SHA512;
                return true;
            case RsaPssOid:
                return TryParseRsaPssParams(algId, out kind, out hashAlg);
            default:
                return false;
        }
    }

    private static bool TryParseRsaPssParams(
        AsnReader algId,
        out CrlSignatureKind kind,
        out HashAlgorithmName hashAlg)
    {
        kind = default;
        hashAlg = default;
        if (!algId.HasData || algId.PeekTag() != Asn1Tag.Sequence)
            return false;

        AsnReader pss = algId.ReadSequence();
        algId.ThrowIfNotEmpty();

        // Fail closed unless hashAlgorithm [0] and maskGenAlgorithm [1] explicitly match a strong SHA-2 hash.
        if (!pss.HasData || pss.PeekTag() != Context0Constructed)
            return false;

        AsnReader hashCtx = pss.ReadSequence(Context0Constructed);
        if (!TryReadDigestAlgorithmId(hashCtx, out string digestOid, out hashAlg))
            return false;
        hashCtx.ThrowIfNotEmpty();

        if (!pss.HasData || pss.PeekTag() != Context1Constructed)
            return false;

        AsnReader mgfCtx = pss.ReadSequence(Context1Constructed);
        AsnReader mgfAlg = mgfCtx.ReadSequence();
        if (!string.Equals(mgfAlg.ReadObjectIdentifier(), Mgf1Oid, StringComparison.Ordinal))
            return false;
        if (!TryReadDigestAlgorithmId(mgfAlg, out string mgfDigestOid, out _) ||
            !string.Equals(mgfDigestOid, digestOid, StringComparison.Ordinal))
        {
            return false;
        }
        mgfAlg.ThrowIfNotEmpty();
        mgfCtx.ThrowIfNotEmpty();

        if (pss.HasData && pss.PeekTag() == Context2Constructed)
        {
            AsnReader saltCtx = pss.ReadSequence(Context2Constructed);
            if (!saltCtx.TryReadInt32(out int saltLength) || saltLength < 0)
                return false;
            saltCtx.ThrowIfNotEmpty();
        }

        if (pss.HasData && pss.PeekTag() == Context3Constructed)
        {
            AsnReader trailerCtx = pss.ReadSequence(Context3Constructed);
            if (!trailerCtx.TryReadInt32(out int trailer) || trailer != 1)
                return false;
            trailerCtx.ThrowIfNotEmpty();
        }

        pss.ThrowIfNotEmpty();
        kind = CrlSignatureKind.RsaPss;
        return true;
    }

    private static bool TryReadDigestAlgorithmId(
        AsnReader parent,
        out string digestOid,
        out HashAlgorithmName hashAlg)
    {
        digestOid = string.Empty;
        hashAlg = default;
        if (!parent.HasData || parent.PeekTag() != Asn1Tag.Sequence)
            return false;

        AsnReader seq = parent.ReadSequence();
        digestOid = seq.ReadObjectIdentifier();
        SkipOptionalNull(seq);
        seq.ThrowIfNotEmpty();

        switch (digestOid)
        {
            case Sha256Oid:
                hashAlg = HashAlgorithmName.SHA256;
                return true;
            case Sha384Oid:
                hashAlg = HashAlgorithmName.SHA384;
                return true;
            case Sha512Oid:
                hashAlg = HashAlgorithmName.SHA512;
                return true;
            default:
                return false;
        }
    }

    private static void SkipOptionalNull(AsnReader reader)
    {
        if (reader.HasData && reader.PeekTag() == Asn1Tag.Null)
            reader.ReadNull();
    }

    private static bool HasCriticalExtension(AsnReader extSeq)
    {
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
                return true;
        }
        return false;
    }

    private static DateTimeOffset ReadTime(AsnReader reader)
    {
        Asn1Tag tag = reader.PeekTag();
        if (tag == Asn1Tag.UtcTime)
            return reader.ReadUtcTime().ToUniversalTime();
        if (tag == Asn1Tag.GeneralizedTime)
            return reader.ReadGeneralizedTime().ToUniversalTime();
        throw new AsnContentException("Expected UTCTime or GeneralizedTime.");
    }

    private static ReadOnlySpan<byte> NormalizeUnsignedSerial(ReadOnlySpan<byte> serial)
    {
        int start = 0;
        while (start < serial.Length - 1 && serial[start] == 0)
            start++;
        return serial[start..];
    }
}
