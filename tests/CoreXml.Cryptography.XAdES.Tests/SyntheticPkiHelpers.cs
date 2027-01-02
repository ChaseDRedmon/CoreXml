using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.XAdES.Tests;

internal sealed class SyntheticPki : IDisposable
{
    public RSA SignerRsa { get; }
    public X509Certificate2 SignerRsaCert { get; }
    public RSA OtherRsa { get; }
    public X509Certificate2 OtherRsaCert { get; }
    public ECDsa SignerEcdsaP256 { get; }
    public X509Certificate2 SignerEcdsaP256Cert { get; }
    public RSA TsaRsa { get; }
    public X509Certificate2 TsaCert { get; }
    public RSA CaRsa { get; }
    public X509Certificate2 CaCert { get; }
    public DateTimeOffset BaseTimeUtc { get; }

    public SyntheticPki()
    {
        BaseTimeUtc = new DateTimeOffset(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);
        DateTimeOffset notBefore = BaseTimeUtc.AddDays(-10);
        DateTimeOffset notAfter = BaseTimeUtc.AddDays(365);

        CaRsa = RSA.Create(2048);
        CaCert = CreateSelfSignedRsa("CN=ca.example.invalid", CaRsa, notBefore, notAfter, isCa: true, keyUsage: X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature);

        SignerRsa = RSA.Create(2048);
        SignerRsaCert = CreateIssuedRsa("CN=signer-rsa.example.invalid", SignerRsa, CaCert, CaRsa, [0x01, 0x01], notBefore, notAfter, X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation);

        OtherRsa = RSA.Create(2048);
        OtherRsaCert = CreateIssuedRsa("CN=other-rsa.example.invalid", OtherRsa, CaCert, CaRsa, [0x01, 0x02], notBefore, notAfter, X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation);

        SignerEcdsaP256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        SignerEcdsaP256Cert = CreateIssuedEcdsa("CN=signer-ecdsa.example.invalid", SignerEcdsaP256, CaCert, CaRsa, [0x01, 0x03], notBefore, notAfter);

        TsaRsa = RSA.Create(2048);
        TsaCert = CreateSelfSignedRsa("CN=tsa.example.invalid", TsaRsa, notBefore, notAfter, isCa: false, keyUsage: X509KeyUsageFlags.DigitalSignature, tsaEku: true);
    }

    public IXadesTimestampClient CreateOfflineTsaClient(XmlSignatureAlgorithm? sigAlg = null, byte[]? serial = null)
        => new OfflineMockTimestampClient(XmlSigningCredentials.FromRsa(TsaRsa, TsaCert), BaseTimeUtc, sigAlg, serial);

    public IXadesRevocationProvider CreateOfflineRevocationProvider(bool includeCrl = true, bool includeOcsp = true, bool revokeSigner = false)
        => new OfflineMockRevocationProvider(CaRsa, CaCert, BaseTimeUtc, includeCrl, includeOcsp, revokeSigner);

    public void Dispose()
    {
        SignerRsaCert.Dispose();
        SignerRsa.Dispose();
        OtherRsaCert.Dispose();
        OtherRsa.Dispose();
        SignerEcdsaP256Cert.Dispose();
        SignerEcdsaP256.Dispose();
        TsaCert.Dispose();
        TsaRsa.Dispose();
        CaCert.Dispose();
        CaRsa.Dispose();
    }

    public static byte[] CreateSyntheticCrlDer(
        RSA caKey,
        X509Certificate2 caCert,
        DateTimeOffset thisUpdateUtc,
        DateTimeOffset nextUpdateUtc,
        X509Certificate2? revokedCert = null,
        bool includeCriticalExtension = false,
        bool includeNegativeSerial = false,
        bool omitNextUpdate = false,
        bool includeCriticalEntryExtension = false,
        bool includeNonCriticalEntryExtension = false,
        bool mismatchOuterAlgDer = false)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            tbsWriter.WriteInteger(1); // v2
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(tbsWriter, XmlSignatureAlgorithm.RsaSha256);
            tbsWriter.WriteEncodedValue(caCert.SubjectName.RawData);
            tbsWriter.WriteGeneralizedTime(thisUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
            if (!omitNextUpdate)
                tbsWriter.WriteGeneralizedTime(nextUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
            if (revokedCert is not null || includeNegativeSerial || includeCriticalEntryExtension || includeNonCriticalEntryExtension)
            {
                using (tbsWriter.PushSequence())
                {
                    using (tbsWriter.PushSequence())
                    {
                        BigInteger serial = includeNegativeSerial
                            ? new BigInteger(-7)
                            : revokedCert is not null
                                ? new BigInteger(revokedCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true)
                                : new BigInteger(0x9999);
                        tbsWriter.WriteInteger(serial);
                        tbsWriter.WriteGeneralizedTime(thisUpdateUtc.AddHours(-1).ToUniversalTime(), omitFractionalSeconds: true);
                        if (includeCriticalEntryExtension || includeNonCriticalEntryExtension)
                        {
                            using (tbsWriter.PushSequence())
                            {
                                if (includeCriticalEntryExtension)
                                {
                                    using (tbsWriter.PushSequence())
                                    {
                                        tbsWriter.WriteObjectIdentifier("2.5.29.29"); // certificateIssuer (critical)
                                        tbsWriter.WriteBoolean(true);
                                        tbsWriter.WriteOctetString([0x30, 0x00]);
                                    }
                                }
                                if (includeNonCriticalEntryExtension)
                                {
                                    using (tbsWriter.PushSequence())
                                    {
                                        tbsWriter.WriteObjectIdentifier("2.5.29.21"); // reasonCode (non-critical)
                                        tbsWriter.WriteOctetString([0x0A, 0x01, 0x01]);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            if (includeCriticalExtension)
            {
                using (tbsWriter.PushSequence(ctx0))
                {
                    using (tbsWriter.PushSequence())
                    {
                        using (tbsWriter.PushSequence())
                        {
                            tbsWriter.WriteObjectIdentifier("2.5.29.28"); // issuingDistributionPoint
                            tbsWriter.WriteBoolean(true);
                            tbsWriter.WriteOctetString([0x30, 0x00]);
                        }
                    }
                }
            }
        }

        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = caKey.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var crlWriter = new AsnWriter(AsnEncodingRules.DER);
        using (crlWriter.PushSequence())
        {
            crlWriter.WriteEncodedValue(tbsDer);
            if (mismatchOuterAlgDer)
            {
                using (crlWriter.PushSequence())
                    crlWriter.WriteObjectIdentifier(XadesConstants.Sha256WithRsaOid); // omits NULL -> differs in raw DER
            }
            else
            {
                XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(crlWriter, XmlSignatureAlgorithm.RsaSha256);
            }
            crlWriter.WriteBitString(sig);
        }
        return crlWriter.Encode();
    }

    public static byte[] CreateSyntheticOcspResponseDer(
        RSA responderKey,
        X509Certificate2 responderCert,
        X509Certificate2 targetCert,
        DateTimeOffset producedAtUtc,
        bool revoked = false,
        bool unknown = false,
        DateTimeOffset? nextUpdateUtc = null,
        bool includeCriticalSingleExtension = false,
        bool includeNonCriticalSingleExtension = false,
        bool includeCriticalResponseExtension = false,
        bool includeNonCriticalResponseExtension = false)
    {
        var ctx0Constructed = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var ctx0Primitive = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: false);
        var ctx1Constructed = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
        var ctx2Primitive = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: false);

        byte[] issuerNameHash = SHA256.HashData(responderCert.SubjectName.RawData);
        byte[] issuerKeyHash = SHA256.HashData(responderCert.PublicKey.ExportSubjectPublicKeyInfo());
        BigInteger serial = new(targetCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx1Constructed)) // byName [1]
            {
                tbsWriter.WriteEncodedValue(responderCert.SubjectName.RawData);
            }
            tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
            using (tbsWriter.PushSequence()) // responses
            {
                using (tbsWriter.PushSequence()) // SingleResponse
                {
                    using (tbsWriter.PushSequence()) // CertID
                    {
                        XadesTimestampCodec.WriteAlgorithmIdentifier(tbsWriter, XmlDigestAlgorithm.Sha256);
                        tbsWriter.WriteOctetString(issuerNameHash);
                        tbsWriter.WriteOctetString(issuerKeyHash);
                        tbsWriter.WriteInteger(serial);
                    }
                    if (revoked)
                    {
                        using (tbsWriter.PushSequence(ctx1Constructed))
                        {
                            tbsWriter.WriteGeneralizedTime(producedAtUtc.AddHours(-1).ToUniversalTime(), omitFractionalSeconds: true);
                        }
                    }
                    else if (unknown)
                    {
                        tbsWriter.WriteNull(ctx2Primitive);
                    }
                    else
                    {
                        tbsWriter.WriteNull(ctx0Primitive); // good [0] IMPLICIT NULL
                    }
                    tbsWriter.WriteGeneralizedTime(producedAtUtc.ToUniversalTime(), omitFractionalSeconds: true);
                    if (nextUpdateUtc is { } nu)
                    {
                        using (tbsWriter.PushSequence(ctx0Constructed))
                        {
                            tbsWriter.WriteGeneralizedTime(nu.ToUniversalTime(), omitFractionalSeconds: true);
                        }
                    }
                    if (includeCriticalSingleExtension || includeNonCriticalSingleExtension)
                    {
                        using (tbsWriter.PushSequence(ctx1Constructed))
                        using (tbsWriter.PushSequence())
                        {
                            if (includeCriticalSingleExtension)
                            {
                                using (tbsWriter.PushSequence())
                                {
                                    tbsWriter.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.99");
                                    tbsWriter.WriteBoolean(true);
                                    tbsWriter.WriteOctetString([0x04, 0x02, 0x01, 0x02]);
                                }
                            }
                            if (includeNonCriticalSingleExtension)
                            {
                                using (tbsWriter.PushSequence())
                                {
                                    tbsWriter.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.6"); // archiveCutoff (non-critical)
                                    tbsWriter.WriteOctetString([0x04, 0x02, 0x03, 0x04]);
                                }
                            }
                        }
                    }
                }
            }
            if (includeCriticalResponseExtension || includeNonCriticalResponseExtension)
            {
                using (tbsWriter.PushSequence(ctx1Constructed))
                using (tbsWriter.PushSequence())
                {
                    if (includeCriticalResponseExtension)
                    {
                        using (tbsWriter.PushSequence())
                        {
                            tbsWriter.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.98");
                            tbsWriter.WriteBoolean(true);
                            tbsWriter.WriteOctetString([0x04, 0x02, 0xAA, 0xBB]);
                        }
                    }
                    if (includeNonCriticalResponseExtension)
                    {
                        using (tbsWriter.PushSequence())
                        {
                            tbsWriter.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.2"); // id-pkix-ocsp-nonce (non-critical)
                            tbsWriter.WriteOctetString([0x04, 0x04, 0xDE, 0xAD, 0xBE, 0xEF]);
                        }
                    }
                }
            }
        }

        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = responderKey.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var basicWriter = new AsnWriter(AsnEncodingRules.DER);
        using (basicWriter.PushSequence())
        {
            basicWriter.WriteEncodedValue(tbsDer);
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(basicWriter, XmlSignatureAlgorithm.RsaSha256);
            basicWriter.WriteBitString(sig);
            using (basicWriter.PushSequence(ctx0Constructed))
            {
                using (basicWriter.PushSequence())
                {
                    basicWriter.WriteEncodedValue(responderCert.RawData);
                }
            }
        }
        byte[] basicDer = basicWriter.Encode();

        var ocspWriter = new AsnWriter(AsnEncodingRules.DER);
        using (ocspWriter.PushSequence())
        {
            ocspWriter.WriteEnumeratedValue(OcspStatus.Successful);
            using (ocspWriter.PushSequence(ctx0Constructed))
            {
                using (ocspWriter.PushSequence())
                {
                    ocspWriter.WriteObjectIdentifier(XadesConstants.BasicOcspResponseOid);
                    ocspWriter.WriteOctetString(basicDer);
                }
            }
        }
        return ocspWriter.Encode();
    }

    public static byte[] CreateLegacySha1TimestampTokenDer(ReadOnlySpan<byte> messageImprintSha1, X509Certificate2 tsaCert, RSA tsaKey, DateTimeOffset genTimeUtc)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        const string sha1Oid = "1.3.14.3.2.26";
        const string sha1WithRsaOid = "1.2.840.113549.1.1.5";

        var tstWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tstWriter.PushSequence())
        {
            tstWriter.WriteInteger(1);
            tstWriter.WriteObjectIdentifier(XadesConstants.DefaultSyntheticTsaPolicyOid);
            using (tstWriter.PushSequence())
            {
                using (tstWriter.PushSequence())
                {
                    tstWriter.WriteObjectIdentifier(sha1Oid);
                    tstWriter.WriteNull();
                }
                tstWriter.WriteOctetString(messageImprintSha1);
            }
            tstWriter.WriteInteger(42);
            tstWriter.WriteGeneralizedTime(genTimeUtc.ToUniversalTime(), omitFractionalSeconds: true);
        }
        byte[] tstDer = tstWriter.Encode();
#pragma warning disable CA5350 // Deliberate negative-test fixture using SHA-1.
        byte[] sig = tsaKey.SignData(tstDer, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
#pragma warning restore CA5350

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(XadesConstants.SignedDataOid);
            using (writer.PushSequence(ctx0))
            {
                using (writer.PushSequence())
                {
                    writer.WriteInteger(3);
                    using (writer.PushSetOf())
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier(sha1Oid);
                            writer.WriteNull();
                        }
                    }
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(XadesConstants.TstInfoContentTypeOid);
                        using (writer.PushSequence(ctx0))
                        {
                            writer.WriteOctetString(tstDer);
                        }
                    }
                    using (writer.PushSetOf(ctx0))
                    {
                        writer.WriteEncodedValue(tsaCert.RawData);
                    }
                    using (writer.PushSetOf())
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteInteger(1);
                            using (writer.PushSequence())
                            {
                                writer.WriteEncodedValue(tsaCert.IssuerName.RawData);
                                writer.WriteInteger(new BigInteger(tsaCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true));
                            }
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(sha1Oid);
                                writer.WriteNull();
                            }
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(sha1WithRsaOid);
                                writer.WriteNull();
                            }
                            writer.WriteOctetString(sig);
                        }
                    }
                }
            }
        }
        return writer.Encode();
    }

    public static X509Certificate2 CreateRsaPssSpkiCert(
        string subject,
        RSA key,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool isCa = false,
        X509KeyUsageFlags keyUsage = X509KeyUsageFlags.DigitalSignature,
        bool includeSha256PssParams = false,
        bool tsaEku = false)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var ctx3 = new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true);
        X500DistinguishedName dn = new(subject);
        byte[] rsaPubKeyDer = key.ExportRSAPublicKey();

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx0))
                tbsWriter.WriteInteger(2); // v3
            tbsWriter.WriteInteger(new BigInteger([0x15, 0x71, 0x30], isUnsigned: true, isBigEndian: true));
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(tbsWriter, XmlSignatureAlgorithm.RsaPssSha256);
            tbsWriter.WriteEncodedValue(dn.RawData);
            using (tbsWriter.PushSequence())
            {
                tbsWriter.WriteUtcTime(notBefore.ToUniversalTime());
                tbsWriter.WriteUtcTime(notAfter.ToUniversalTime());
            }
            tbsWriter.WriteEncodedValue(dn.RawData);
            using (tbsWriter.PushSequence())
            {
                if (includeSha256PssParams)
                {
                    XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(tbsWriter, XmlSignatureAlgorithm.RsaPssSha256);
                }
                else
                {
                    using (tbsWriter.PushSequence())
                        tbsWriter.WriteObjectIdentifier(XadesConstants.RsaPssOid);
                }
                tbsWriter.WriteBitString(rsaPubKeyDer, unusedBitCount: 0);
            }
            using (tbsWriter.PushSequence(ctx3))
            using (tbsWriter.PushSequence())
            {
                var bcExt = new X509BasicConstraintsExtension(isCa, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true);
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier(bcExt.Oid!.Value!);
                    tbsWriter.WriteBoolean(true);
                    tbsWriter.WriteOctetString(bcExt.RawData);
                }
                var kuExt = new X509KeyUsageExtension(keyUsage, critical: true);
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier(kuExt.Oid!.Value!);
                    tbsWriter.WriteBoolean(true);
                    tbsWriter.WriteOctetString(kuExt.RawData);
                }
                if (tsaEku)
                {
                    var ekuExt = new X509EnhancedKeyUsageExtension(new OidCollection { new(XadesConstants.TimeStampingEkuOid) }, critical: true);
                    using (tbsWriter.PushSequence())
                    {
                        tbsWriter.WriteObjectIdentifier(ekuExt.Oid!.Value!);
                        tbsWriter.WriteBoolean(true);
                        tbsWriter.WriteOctetString(ekuExt.RawData);
                    }
                }
            }
        }

        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = key.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        var certWriter = new AsnWriter(AsnEncodingRules.DER);
        using (certWriter.PushSequence())
        {
            certWriter.WriteEncodedValue(tbsDer);
            XadesTimestampCodec.WriteSignatureAlgorithmIdentifier(certWriter, XmlSignatureAlgorithm.RsaPssSha256);
            certWriter.WriteBitString(sig, unusedBitCount: 0);
        }
        return X509CertificateLoader.LoadCertificate(certWriter.Encode());
    }

    public static X509Certificate2 CreateSelfSignedRsa(
        string subject,
        RSA key,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool isCa,
        X509KeyUsageFlags keyUsage,
        bool tsaEku = false,
        bool criticalEku = true)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(isCa, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, critical: true));
        if (tsaEku)
        {
            var oids = new OidCollection { new(XadesConstants.TimeStampingEkuOid) };
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: criticalEku));
        }
        return req.CreateSelfSigned(notBefore, notAfter);
    }

    private static X509Certificate2 CreateIssuedRsa(
        string subject,
        RSA key,
        X509Certificate2 issuerCert,
        RSA issuerKey,
        byte[] serial,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        X509KeyUsageFlags keyUsage)
    {
        _ = issuerKey;
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, critical: true));
        using X509Certificate2 cert = req.Create(issuerCert, notBefore, notAfter, serial);
        return cert.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 CreateIssuedEcdsa(
        string subject,
        ECDsa key,
        X509Certificate2 issuerCert,
        RSA issuerKey,
        byte[] serial,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        X509SignatureGenerator gen = X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.Create(issuerCert.SubjectName, gen, notBefore, notAfter, serial);
        return cert.CopyWithPrivateKey(key);
    }

    private sealed class OfflineMockTimestampClient(
        XmlSigningCredentials tsaCreds,
        DateTimeOffset genTimeUtc,
        XmlSignatureAlgorithm? sigAlg,
        byte[]? serial) : IXadesTimestampClient
    {
        private int _counter;

        public ValueTask<ReadOnlyMemory<byte>> RequestTimestampAsync(XadesTimestampRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int seq = Interlocked.Increment(ref _counter);
            byte[] serialBytes = serial ?? [(byte)seq];
            byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(
                request.MessageImprint.Span,
                request.DigestAlgorithm,
                tsaCreds,
                genTimeUtc.AddSeconds(seq),
                serialBytes,
                request.PolicyOid ?? XadesConstants.DefaultSyntheticTsaPolicyOid,
                request.Nonce.Span,
                sigAlg);
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(token);
        }
    }

    private sealed class OfflineMockRevocationProvider(
        RSA caKey,
        X509Certificate2 caCert,
        DateTimeOffset baseTimeUtc,
        bool includeCrl,
        bool includeOcsp,
        bool revokeSigner) : IXadesRevocationProvider
    {
        public ValueTask<XadesRevocationMaterial> GetRevocationMaterialAsync(
            X509Certificate2 signerCertificate,
            IReadOnlyList<X509Certificate2> additionalCertificates,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var crls = new List<ReadOnlyMemory<byte>>();
            var ocsps = new List<ReadOnlyMemory<byte>>();
            if (includeCrl)
                crls.Add(CreateSyntheticCrlDer(caKey, caCert, baseTimeUtc.AddHours(-1), baseTimeUtc.AddDays(7), revokeSigner ? signerCertificate : null));
            if (includeOcsp)
                ocsps.Add(CreateSyntheticOcspResponseDer(caKey, caCert, signerCertificate, baseTimeUtc, revokeSigner));
            return ValueTask.FromResult(new XadesRevocationMaterial([caCert.RawData], crls, ocsps));
        }
    }

    private enum OcspStatus
    {
        Successful = 0,
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
