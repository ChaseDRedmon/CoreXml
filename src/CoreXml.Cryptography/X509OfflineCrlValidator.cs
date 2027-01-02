using System.Collections.Concurrent;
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

    internal enum CrlSignatureKind
    {
        RsaPkcs1,
        RsaPss,
        Ecdsa,
    }

    internal sealed class ParsedOfflineCrl
    {
        private const int MaxCachedIssuersPerCrl = 64;

        private readonly ConcurrentDictionary<Thumbprint256, bool>? _verifiedByIssuerThumbprint;

        internal bool IsValidStructure { get; }
        internal string? ParseFailureCode { get; }
        internal byte[]? IssuerDer { get; }
        internal long ThisUpdateUtcTicks { get; }
        internal long NextUpdateUtcTicks { get; }
        internal ReadOnlyMemory<byte> TbsDer { get; }
        internal byte[]? SignatureBytes { get; }
        internal CrlSignatureKind SignatureKind { get; }
        internal HashAlgorithmName HashAlgorithm { get; }
        internal HashSet<byte[]>? RevokedSerials { get; }

        private ParsedOfflineCrl(string parseFailureCode, byte[]? issuerDer = null)
        {
            IsValidStructure = false;
            ParseFailureCode = parseFailureCode;
            IssuerDer = issuerDer;
        }

        private ParsedOfflineCrl(
            byte[] issuerDer,
            long thisUpdateUtcTicks,
            long nextUpdateUtcTicks,
            ReadOnlyMemory<byte> tbsDer,
            byte[] signatureBytes,
            CrlSignatureKind signatureKind,
            HashAlgorithmName hashAlgorithm,
            HashSet<byte[]>? revokedSerials)
        {
            IsValidStructure = true;
            IssuerDer = issuerDer;
            ThisUpdateUtcTicks = thisUpdateUtcTicks;
            NextUpdateUtcTicks = nextUpdateUtcTicks;
            TbsDer = tbsDer;
            SignatureBytes = signatureBytes;
            SignatureKind = signatureKind;
            HashAlgorithm = hashAlgorithm;
            RevokedSerials = revokedSerials;
            _verifiedByIssuerThumbprint = new ConcurrentDictionary<Thumbprint256, bool>();
        }

        internal static ParsedOfflineCrl Invalid(string failureCode, byte[]? issuerDer = null) =>
            new(failureCode, issuerDer);

        internal static ParsedOfflineCrl Valid(
            byte[] issuerDer,
            long thisUpdateUtcTicks,
            long nextUpdateUtcTicks,
            ReadOnlyMemory<byte> tbsDer,
            byte[] signatureBytes,
            CrlSignatureKind signatureKind,
            HashAlgorithmName hashAlgorithm,
            HashSet<byte[]>? revokedSerials) =>
            new(issuerDer, thisUpdateUtcTicks, nextUpdateUtcTicks, tbsDer, signatureBytes, signatureKind, hashAlgorithm, revokedSerials);

        internal bool IsRevoked(ReadOnlySpan<byte> normalizedSerial)
        {
            if (RevokedSerials is null || RevokedSerials.Count == 0)
                return false;
            HashSet<byte[]>.AlternateLookup<ReadOnlySpan<byte>> lookup = RevokedSerials.GetAlternateLookup<ReadOnlySpan<byte>>();
            return lookup.Contains(normalizedSerial);
        }

        internal bool VerifyIssuerSignatureCached(X509Certificate2 issuerCert, Thumbprint256 issuerThumbprint)
        {
            ConcurrentDictionary<Thumbprint256, bool> cache = _verifiedByIssuerThumbprint!;
            if (cache.TryGetValue(issuerThumbprint, out bool cached))
                return cached;

            bool verified = CanIssuerSignCrl(issuerCert) &&
                VerifyCrlSignature(TbsDer.Span, SignatureBytes!, SignatureKind, HashAlgorithm, issuerCert);
            if (cache.Count < MaxCachedIssuersPerCrl)
                cache.TryAdd(issuerThumbprint, verified);
            return verified;
        }
    }

    private sealed class ByteArraySpanComparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
    {
        internal static readonly ByteArraySpanComparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.AsSpan().SequenceEqual(y));

        public int GetHashCode(byte[] obj)
        {
            HashCode hc = default;
            hc.AddBytes(obj);
            return hc.ToHashCode();
        }

        public bool Equals(ReadOnlySpan<byte> alternate, byte[] other) =>
            alternate.SequenceEqual(other);

        public int GetHashCode(ReadOnlySpan<byte> alternate)
        {
            HashCode hc = default;
            hc.AddBytes(alternate);
            return hc.ToHashCode();
        }

        public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
    }

    internal static ImmutableArray<ParsedOfflineCrl> ParseCrls(ImmutableArray<ReadOnlyMemory<byte>> crls)
    {
        if (crls.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<ParsedOfflineCrl>(crls.Length);
        for (int i = 0; i < crls.Length; i++)
            builder.Add(ParseSingleCrl(crls[i]));
        return builder.MoveToImmutable();
    }

    private static ParsedOfflineCrl ParseSingleCrl(ReadOnlyMemory<byte> crlDer)
    {
        if (crlDer.IsEmpty || crlDer.Length > MaxCrlDerBytes)
            return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN");

        byte[]? parsedIssuerDer = null;
        try
        {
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
                    return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN");
            }

            ReadOnlyMemory<byte> innerAlgIdDer = tbs.HasData ? tbs.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!TryParseSignatureAlgorithm(tbs, out CrlSignatureKind innerKind, out HashAlgorithmName innerHash))
                return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN");

            ReadOnlyMemory<byte> crlIssuerDer = tbs.ReadEncodedValue();
            parsedIssuerDer = crlIssuerDer.ToArray();

            DateTimeOffset thisUpdate = ReadTime(tbs);
            if (!tbs.HasData || (tbs.PeekTag() != Asn1Tag.UtcTime && tbs.PeekTag() != Asn1Tag.GeneralizedTime))
            {
                // Missing nextUpdate fails closed — freshness cannot be proven.
                return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_STALE", parsedIssuerDer);
            }

            DateTimeOffset nextUpdate = ReadTime(tbs);

            // Optional revokedCertificates SEQUENCE
            HashSet<byte[]>? revokedSerials = null;
            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Sequence)
            {
                AsnReader revokedSeq = tbs.ReadSequence();
                if (revokedSeq.HasData)
                {
                    revokedSerials = new HashSet<byte[]>(capacity: 4, ByteArraySpanComparer.Instance);
                    while (revokedSeq.HasData)
                    {
                        AsnReader entry = revokedSeq.ReadSequence();
                        ReadOnlySpan<byte> serialBytes = entry.ReadIntegerBytes().Span;
                        if (serialBytes.IsEmpty || (serialBytes[0] & 0x80) != 0)
                            return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);

                        _ = ReadTime(entry); // revocationDate
                        if (entry.HasData && entry.PeekTag() == Asn1Tag.Sequence)
                        {
                            if (HasCriticalExtension(entry.ReadSequence()))
                                return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);
                        }

                        entry.ThrowIfNotEmpty();
                        revokedSerials.Add(NormalizeUnsignedSerial(serialBytes).ToArray());
                    }
                }
            }

            // Optional crlExtensions [0] EXPLICIT Extensions
            if (tbs.HasData && tbs.PeekTag() == Context0Constructed)
            {
                AsnReader extCtx = tbs.ReadSequence(Context0Constructed);
                AsnReader extSeq = extCtx.ReadSequence();
                if (HasCriticalExtension(extSeq))
                    return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);
                extCtx.ThrowIfNotEmpty();
            }

            tbs.ThrowIfNotEmpty();

            ReadOnlyMemory<byte> outerAlgIdDer = certList.HasData ? certList.PeekEncodedValue() : ReadOnlyMemory<byte>.Empty;
            if (!TryParseSignatureAlgorithm(certList, out CrlSignatureKind outerKind, out HashAlgorithmName outerHash) ||
                outerKind != innerKind ||
                outerHash != innerHash ||
                !innerAlgIdDer.Span.SequenceEqual(outerAlgIdDer.Span))
            {
                return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);
            }

            byte[] signatureBytes = certList.ReadBitString(out int unusedBits);
            if (unusedBits != 0)
                return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);

            certList.ThrowIfNotEmpty();

            return ParsedOfflineCrl.Valid(
                parsedIssuerDer,
                thisUpdate.UtcTicks,
                nextUpdate.UtcTicks,
                tbsDer,
                signatureBytes,
                outerKind,
                outerHash,
                revokedSerials);
        }
        catch (AsnContentException)
        {
            return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);
        }
        catch (CryptographicException)
        {
            return ParsedOfflineCrl.Invalid("CXML_TRUST_REVOCATION_UNKNOWN", parsedIssuerDer);
        }
    }

    internal static bool ValidateCertificateAgainstCrls(
        X509Certificate2 subjectCert,
        X509Certificate2 issuerCert,
        ImmutableArray<ParsedOfflineCrl> crls,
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
        Thumbprint256 issuerThumbprint = default;
        bool hasIssuerThumbprint = false;

        for (int i = 0; i < crls.Length; i++)
        {
            ParsedOfflineCrl crl = crls[i];
            if (crl.IssuerDer is not null && !crl.IssuerDer.AsSpan().SequenceEqual(issuerSubjectDer))
                continue;

            if (!crl.IsValidStructure)
            {
                lastFailureCode = crl.ParseFailureCode ?? "CXML_TRUST_REVOCATION_UNKNOWN";
                continue;
            }

            try
            {
                if (!hasIssuerThumbprint)
                {
                    issuerThumbprint = Thumbprint256.Compute(issuerCert.RawDataMemory.Span);
                    hasIssuerThumbprint = true;
                }
                if (!crl.VerifyIssuerSignatureCached(issuerCert, issuerThumbprint))
                {
                    lastFailureCode = "CXML_TRUST_REVOCATION_UNKNOWN";
                    continue;
                }

                // Enforce freshness window on EVERY evaluation after verifying the issuer signature on the CRL.
                if (crl.NextUpdateUtcTicks < crl.ThisUpdateUtcTicks ||
                    crl.ThisUpdateUtcTicks - nowTicks > skewTicks ||
                    nowTicks - crl.NextUpdateUtcTicks > skewTicks)
                {
                    lastFailureCode = "CXML_TRUST_REVOCATION_STALE";
                    continue;
                }

                if (crl.IsRevoked(targetSerial))
                {
                    failureCode = "CXML_TRUST_CERT_REVOKED";
                    return false;
                }

                sawValidNotRevoked = true;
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
                if (!string.Equals(issuerCert.PublicKey.Oid?.Value, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal))
                    return false;
                using RSA? rsa = issuerCert.GetRSAPublicKey();
                if (rsa is null || rsa.KeySize < 2048 || signatureBytes.Length != (rsa.KeySize + 7) >> 3)
                    return false;
                return rsa.VerifyData(tbsDer, signatureBytes, hashAlg, RSASignaturePadding.Pkcs1);
            }
            case CrlSignatureKind.RsaPss:
            {
                string? keyOid = issuerCert.PublicKey.Oid?.Value;
                if (!string.Equals(keyOid, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal) &&
                    !string.Equals(keyOid, XmlSignatureCrypto.RsaPssPublicKeyOid, StringComparison.Ordinal))
                {
                    return false;
                }
                using RSA? rsa = XmlSignatureCrypto.TryExtractRsaPublicKey(issuerCert, out HashAlgorithmName? pssRestrictedHash);
                if (rsa is null || rsa.KeySize < 2048 || signatureBytes.Length != (rsa.KeySize + 7) >> 3)
                    return false;
                if (pssRestrictedHash is { } restricted && restricted != hashAlg)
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
