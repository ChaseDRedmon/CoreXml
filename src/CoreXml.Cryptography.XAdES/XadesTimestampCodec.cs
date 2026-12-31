using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.XAdES;

/// <summary>
/// Deterministic, AOT-compatible RFC 3161 / CMS <c>ContentInfo</c> + <c>SignedData</c> + <c>TSTInfo</c>
/// and RFC 5035 <c>IssuerSerial</c> DER encoder and strict validator built on <see cref="System.Formats.Asn1"/>.
/// </summary>
public static class XadesTimestampCodec
{
    private static readonly Asn1Tag Context0Constructed = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag Context1Constructed = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag Context2Constructed = new(TagClass.ContextSpecific, 2, isConstructed: true);
    private static readonly Asn1Tag Context4Constructed = new(TagClass.ContextSpecific, 4, isConstructed: true);

    /// <summary>
    /// Builds a DER-encoded RFC 3161 timestamp token (CMS <c>ContentInfo</c>/<c>SignedData</c>/<c>TSTInfo</c>)
    /// signed by <paramref name="tsaCredentials"/> for deterministic offline signing and tests.
    /// </summary>
    public static byte[] CreateSyntheticTimestampToken(
        ReadOnlySpan<byte> messageImprint,
        XmlDigestAlgorithm digestAlgorithm,
        XmlSigningCredentials tsaCredentials,
        DateTimeOffset genTimeUtc,
        ReadOnlySpan<byte> serialNumber = default,
        string policyOid = XadesConstants.DefaultSyntheticTsaPolicyOid,
        ReadOnlySpan<byte> nonce = default,
        XmlSignatureAlgorithm? tsaSignatureAlgorithm = null)
    {
        ArgumentNullException.ThrowIfNull(tsaCredentials);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyOid);

        if (!XadesConstants.IsAllowedDigestAlgorithm(digestAlgorithm))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TST_DIGEST", "Unsupported or disallowed timestamp digest algorithm.");
        if (messageImprint.Length != XadesConstants.GetDigestLength(digestAlgorithm))
            throw new ArgumentException("Message imprint length does not match digest algorithm.", nameof(messageImprint));

        X509Certificate2 tsaCert = tsaCredentials.Certificate
            ?? throw new ArgumentException("TSA signing credentials must include the TSA X.509 certificate.", nameof(tsaCredentials));

        XmlSignatureAlgorithm effectiveSigAlg = tsaSignatureAlgorithm ?? ResolveDefaultSignatureAlgorithm(tsaCredentials, digestAlgorithm);
        if (!XadesConstants.IsAllowedSignatureAlgorithm(effectiveSigAlg))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TSA_SIG_ALG", "Unsupported or disallowed TSA signature algorithm.");

        XmlDigestAlgorithm sigDigestAlg = XadesConstants.GetDigestAlgorithmForSignature(effectiveSigAlg);
        BigInteger serialBigInt = serialNumber.IsEmpty
            ? new BigInteger(1)
            : new BigInteger(serialNumber, isUnsigned: true, isBigEndian: true);
        if (serialBigInt <= 0)
            serialBigInt = BigInteger.One;

        byte[] tstInfoDer = EncodeTstInfo(messageImprint, digestAlgorithm, serialBigInt, genTimeUtc.ToUniversalTime(), policyOid, nonce);
        byte[] cmsSignature = SignCmsData(tstInfoDer, effectiveSigAlg, tsaCredentials);
        return EncodeCmsSignedData(tstInfoDer, sigDigestAlg, effectiveSigAlg, tsaCert, cmsSignature);
    }

    /// <summary>
    /// Parses an RFC 3161 timestamp token DER without trusting or verifying the signer.
    /// Call <see cref="ParseAndValidateTimestampToken"/> for security verification.
    /// </summary>
    public static XadesTimestampInfo ParseTimestampToken(ReadOnlySpan<byte> tokenDer, XadesLimits? limits = null)
    {
        XadesLimits effective = limits ?? XadesLimits.Default;
        ParsedCmsTimestamp parsed = ParseCmsTimestampCore(tokenDer, effective);
        return new XadesTimestampInfo(
            parsed.ImprintDigestAlgorithm,
            parsed.MessageImprint,
            parsed.GenTimeUtc,
            parsed.SerialNumber,
            parsed.PolicyOid,
            parsed.TsaCertificateDer,
            tokenDer.ToArray());
    }

    /// <summary>
    /// Strictly parses and cryptographically verifies an RFC 3161 timestamp token DER against
    /// <paramref name="expectedMessageImprint"/> and caller-supplied trust policy / validator.
    /// </summary>
    public static XadesTimestampInfo ParseAndValidateTimestampToken(
        ReadOnlySpan<byte> tokenDer,
        ReadOnlySpan<byte> expectedMessageImprint,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? trustPolicy,
        IXadesTimestampTrustValidator? trustValidator,
        int minimumRsaKeySizeBits = 2048,
        DateTimeOffset? evaluationTimeUtc = null)
        => ParseAndValidateTimestampTokenCore(
            tokenDer,
            expectedMessageImprint,
            allowedDigestAlgorithms,
            limits,
            trustPolicy,
            trustValidator,
            minimumRsaKeySizeBits,
            evaluationTimeUtc,
            allowedEcCurves: null);

    internal static XadesTimestampInfo ParseAndValidateTimestampTokenCore(
        ReadOnlySpan<byte> tokenDer,
        ReadOnlySpan<byte> expectedMessageImprint,
        IReadOnlyList<XmlDigestAlgorithm> allowedDigestAlgorithms,
        XadesLimits limits,
        IXmlSignerTrustPolicy? trustPolicy,
        IXadesTimestampTrustValidator? trustValidator,
        int minimumRsaKeySizeBits,
        DateTimeOffset? evaluationTimeUtc,
        IReadOnlyList<XmlEcCurve>? allowedEcCurves)
    {
        ArgumentNullException.ThrowIfNull(allowedDigestAlgorithms);
        ArgumentNullException.ThrowIfNull(limits);

        if (trustPolicy is null && trustValidator is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_TSA_TRUST_REQUIRED", "A TSA trust policy or timestamp trust validator is required to verify timestamps.");

        IReadOnlyList<XmlEcCurve> effectiveCurves = allowedEcCurves ?? XmlKeyConstraintPolicy.Default.AllowedEcCurves;
        ParsedCmsTimestamp parsed = ParseCmsTimestampCore(tokenDer, limits);

        if (!ContainsDigestAlgorithm(allowedDigestAlgorithms, parsed.ImprintDigestAlgorithm) ||
            !ContainsDigestAlgorithm(allowedDigestAlgorithms, parsed.SignerDigestAlgorithm) ||
            !ContainsDigestAlgorithm(allowedDigestAlgorithms, parsed.SignedDataDigestAlgorithm))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "Timestamp token uses a disallowed digest algorithm.");
        }

        if (parsed.SignerDigestAlgorithm != parsed.SignedDataDigestAlgorithm)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TST_DIGEST_MISMATCH", "SignedData digestAlgorithms does not match SignerInfo digestAlgorithm.");

        if (expectedMessageImprint.Length != parsed.MessageImprint.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedMessageImprint, parsed.MessageImprint))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TST_IMPRINT_MISMATCH", "Timestamp messageImprint does not match the canonicalized target bytes.");
        }

        using X509Certificate2 tsaCert = LoadCertificateBounded(parsed.TsaCertificateDer, limits.MaxCertificateDerBytes);

        // Verify IssuerAndSerialNumber matches the embedded TSA certificate.
        if (!tsaCert.IssuerName.RawData.AsSpan().SequenceEqual(parsed.SignerIssuerDer) ||
            !SerialNumbersEqual(tsaCert.SerialNumberBytes.Span, parsed.SignerSerialBytes))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TST_SIGNER_ID_MISMATCH", "Timestamp SignerInfo IssuerAndSerialNumber does not match the embedded TSA certificate.");
        }

        // Evaluate caller trust policy BEFORE signature crypto, EKU, and lifetime checks
        // to avoid unauthenticated cryptographic oracles over untrusted embedded certificates.
        if (trustPolicy is not null)
        {
            var hint = new XmlSignerHint(parsed.TsaCertificateDer);
            IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(hint);
            bool trusted = false;
            string lastCode = "CXML_XADES_TSA_UNTRUSTED";
            int evaluationAttempts = 0;
            if (candidates is not null)
            {
                var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, effectiveCurves);
                string sigAlgUri = XmlSecurityAlgorithmUris.GetUri(parsed.SignerSignatureAlgorithm);
                for (int i = 0; i < candidates.Count; i++)
                {
                    X509Certificate2 candidate = candidates[i];
                    if (candidate is null)
                        continue;
                    if (!candidate.RawDataMemory.Span.SequenceEqual(parsed.TsaCertificateDer))
                        continue;
                    if (++evaluationAttempts > limits.MaxCandidateVerificationAttempts)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CANDIDATE_KEY_LIMIT", "Candidate TSA certificate verification attempts exceeded configured limit.");

                    var evalCtx = new XmlSignerEvaluationContext(
                        candidate,
                        sigAlgUri,
                        parsed.SignerSignatureAlgorithm,
                        keyPolicy,
                        XmlCryptoProviderSet.Empty);
                    XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
                    if (decision.IsTrusted)
                    {
                        trusted = true;
                        break;
                    }
                    lastCode = decision.DiagnosticCode;
                }
            }

            if (!trusted)
                throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, lastCode, "TSA certificate is not trusted by the configured trust policy.");
        }

        // Verify cryptographic signature over raw DER TSTInfo bytes.
        if (!VerifyCmsSignature(parsed.TstInfoDer, parsed.SignatureBytes, parsed.SignerSignatureAlgorithm, parsed.SignerDigestAlgorithm, tsaCert, minimumRsaKeySizeBits, effectiveCurves))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TST_SIGNATURE_INVALID", "Timestamp token signature verification failed.");

        // Enforce RFC 3161 §2.3 critical id-kp-timeStamping EKU on the TSA certificate.
        if (!HasCriticalTimeStampingEku(tsaCert))
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_TSA_MISSING_EKU", "TSA certificate must contain a critical id-kp-timeStamping extended key usage extension.");

        // Check TSA certificate lifetime at genTime (and evaluationTimeUtc if specified).
        DateTimeOffset notBeforeUtc = new(tsaCert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        DateTimeOffset notAfterUtc = new(tsaCert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        if (parsed.GenTimeUtc < notBeforeUtc || parsed.GenTimeUtc > notAfterUtc)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_TSA_CERT_EXPIRED", "Timestamp generation time is outside the TSA certificate validity period.");
        if (evaluationTimeUtc is { } evalTime && (evalTime < notBeforeUtc || evalTime > notAfterUtc))
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_TSA_CERT_EXPIRED", "TSA certificate is not valid at the requested evaluation time.");

        var info = new XadesTimestampInfo(
            parsed.ImprintDigestAlgorithm,
            parsed.MessageImprint,
            parsed.GenTimeUtc,
            parsed.SerialNumber,
            parsed.PolicyOid,
            parsed.TsaCertificateDer,
            tokenDer.ToArray());

        if (trustValidator is not null && !trustValidator.ValidateTimestampToken(info, tsaCert, out string validatorCode))
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, string.IsNullOrWhiteSpace(validatorCode) ? "CXML_XADES_TSA_UNTRUSTED" : validatorCode, "TSA certificate or timestamp token was rejected by the timestamp trust validator.");

        return info;
    }

    /// <summary>Encodes RFC 5035 <c>IssuerSerial</c> DER for <paramref name="certificate"/>.</summary>
    public static byte[] EncodeIssuerSerial(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            // issuer GeneralNames ::= SEQUENCE SIZE (1..MAX) OF GeneralName (directoryName [4] EXPLICIT Name)
            using (writer.PushSequence())
            {
                using (writer.PushSequence(Context4Constructed))
                {
                    writer.WriteEncodedValue(certificate.IssuerName.RawData);
                }
            }

            // serialNumber CertificateSerialNumber ::= INTEGER
            BigInteger serial = new(certificate.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);
            writer.WriteInteger(serial);
        }

        return writer.Encode();
    }

    /// <summary>Validates that RFC 5035 <c>IssuerSerial</c> DER matches <paramref name="certificate"/>.</summary>
    internal static bool VerifyIssuerSerialMatches(ReadOnlySpan<byte> issuerSerialDer, X509Certificate2 certificate)
    {
        if (issuerSerialDer.IsEmpty)
            return false;

        try
        {
            var reader = new AsnReader(issuerSerialDer.ToArray(), AsnEncodingRules.DER);
            AsnReader seq = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            AsnReader generalNames = seq.ReadSequence();
            if (!generalNames.HasData)
                return false;

            AsnReader dirNameWrapper = generalNames.ReadSequence(Context4Constructed);
            ReadOnlyMemory<byte> issuerDer = dirNameWrapper.ReadEncodedValue();
            dirNameWrapper.ThrowIfNotEmpty();
            generalNames.ThrowIfNotEmpty();

            BigInteger serial = seq.ReadInteger();
            seq.ThrowIfNotEmpty();

            if (!issuerDer.Span.SequenceEqual(certificate.IssuerName.RawData))
                return false;

            BigInteger certSerial = new(certificate.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);
            return serial == certSerial;
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    internal static X509Certificate2 LoadCertificateBounded(ReadOnlySpan<byte> certDer, int maxBytes)
    {
        if (certDer.IsEmpty || certDer.Length > maxBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CERT_SIZE_INVALID", "X.509 certificate DER length is empty or exceeds configured limit.");

        try
        {
            return X509CertificateLoader.LoadCertificate(certDer);
        }
        catch (CryptographicException)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_CERT_DER", "Invalid X.509 certificate DER.");
        }
    }

    internal static bool SerialNumbersEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        ReadOnlySpan<byte> normA = TrimLeadingZeros(a);
        ReadOnlySpan<byte> normB = TrimLeadingZeros(b);
        return normA.SequenceEqual(normB);
    }

    internal static bool TryParseAlgorithmIdentifier(
        AsnReader parentReader,
        out string oid,
        out XmlDigestAlgorithm? pssDigestAlg)
    {
        oid = string.Empty;
        pssDigestAlg = null;

        AsnReader algSeq = parentReader.ReadSequence();
        oid = algSeq.ReadObjectIdentifier();
        if (string.Equals(oid, XadesConstants.RsaPssOid, StringComparison.Ordinal))
        {
            if (!algSeq.HasData)
                return false;

            AsnReader pssParams = algSeq.ReadSequence();
            algSeq.ThrowIfNotEmpty();

            // [0] EXPLICIT hashAlgorithm
            if (!pssParams.HasData || pssParams.PeekTag() != Context0Constructed)
                return false;
            AsnReader hashCtx = pssParams.ReadSequence(Context0Constructed);
            AsnReader hashAlgSeq = hashCtx.ReadSequence();
            string hashOid = hashAlgSeq.ReadObjectIdentifier();
            if (hashAlgSeq.HasData)
                hashAlgSeq.ReadNull();
            hashAlgSeq.ThrowIfNotEmpty();
            hashCtx.ThrowIfNotEmpty();
            if (!XadesConstants.TryParseDigestOid(hashOid, out XmlDigestAlgorithm parsedHash))
                return false;

            // [1] EXPLICIT maskGenAlgorithm (required for SHA-256/384/512; must be MGF1 with matching hash — omitted MGF defaults to SHA-1 per RFC 8017)
            if (!pssParams.HasData || pssParams.PeekTag() != Context1Constructed)
                return false;
            AsnReader mgfCtx = pssParams.ReadSequence(Context1Constructed);
            AsnReader mgfSeq = mgfCtx.ReadSequence();
            string mgfOid = mgfSeq.ReadObjectIdentifier();
            if (!string.Equals(mgfOid, XadesConstants.Mgf1Oid, StringComparison.Ordinal))
                return false;
            AsnReader mgfHashSeq = mgfSeq.ReadSequence();
            string mgfHashOid = mgfHashSeq.ReadObjectIdentifier();
            if (mgfHashSeq.HasData)
                mgfHashSeq.ReadNull();
            mgfHashSeq.ThrowIfNotEmpty();
            mgfSeq.ThrowIfNotEmpty();
            mgfCtx.ThrowIfNotEmpty();
            if (!string.Equals(mgfHashOid, hashOid, StringComparison.Ordinal))
                return false;

            // [2] EXPLICIT saltLength (required; must match digest length for strict RSASSA-PSS profile)
            if (!pssParams.HasData || pssParams.PeekTag() != Context2Constructed)
                return false;
            AsnReader saltCtx = pssParams.ReadSequence(Context2Constructed);
            BigInteger saltLen = saltCtx.ReadInteger();
            if (saltLen != XadesConstants.GetDigestLength(parsedHash))
                return false;
            saltCtx.ThrowIfNotEmpty();

            if (pssParams.HasData)
                return false;

            pssDigestAlg = parsedHash;
            return true;
        }

        if (algSeq.HasData)
        {
            if (algSeq.PeekTag() == Asn1Tag.Null)
                algSeq.ReadNull();
            else
                return false;
        }

        algSeq.ThrowIfNotEmpty();
        return true;
    }

    internal static bool TryMapSignatureAlgorithmOid(
        string sigOid,
        XmlDigestAlgorithm? pssDigestAlg,
        XmlDigestAlgorithm? fallbackDigestAlg,
        out XmlSignatureAlgorithm signatureAlgorithm)
    {
        switch (sigOid)
        {
            case XadesConstants.Sha256WithRsaOid:
                signatureAlgorithm = XmlSignatureAlgorithm.RsaSha256;
                return true;
            case XadesConstants.Sha384WithRsaOid:
                signatureAlgorithm = XmlSignatureAlgorithm.RsaSha384;
                return true;
            case XadesConstants.Sha512WithRsaOid:
                signatureAlgorithm = XmlSignatureAlgorithm.RsaSha512;
                return true;
            case XadesConstants.EcdsaWithSha256Oid:
                signatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256;
                return true;
            case XadesConstants.EcdsaWithSha384Oid:
                signatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384;
                return true;
            case XadesConstants.EcdsaWithSha512Oid:
                signatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha512;
                return true;
            case XadesConstants.RsaPssOid:
                signatureAlgorithm = pssDigestAlg switch
                {
                    XmlDigestAlgorithm.Sha256 => XmlSignatureAlgorithm.RsaPssSha256,
                    XmlDigestAlgorithm.Sha384 => XmlSignatureAlgorithm.RsaPssSha384,
                    XmlDigestAlgorithm.Sha512 => XmlSignatureAlgorithm.RsaPssSha512,
                    _ => default,
                };
                return pssDigestAlg is not null;
            case XadesConstants.RsaEncryptionOid when fallbackDigestAlg is not null:
                signatureAlgorithm = fallbackDigestAlg.Value switch
                {
                    XmlDigestAlgorithm.Sha256 => XmlSignatureAlgorithm.RsaSha256,
                    XmlDigestAlgorithm.Sha384 => XmlSignatureAlgorithm.RsaSha384,
                    XmlDigestAlgorithm.Sha512 => XmlSignatureAlgorithm.RsaSha512,
                    _ => default,
                };
                return true;
            default:
                signatureAlgorithm = default;
                return false;
        }
    }

    internal static void WriteAlgorithmIdentifier(AsnWriter writer, XmlDigestAlgorithm digestAlgorithm)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(XadesConstants.GetDigestOid(digestAlgorithm));
            writer.WriteNull();
        }
    }

    internal static void WriteSignatureAlgorithmIdentifier(AsnWriter writer, XmlSignatureAlgorithm signatureAlgorithm)
    {
        using (writer.PushSequence())
        {
            switch (signatureAlgorithm)
            {
                case XmlSignatureAlgorithm.RsaSha256:
                    writer.WriteObjectIdentifier(XadesConstants.Sha256WithRsaOid);
                    writer.WriteNull();
                    break;
                case XmlSignatureAlgorithm.RsaSha384:
                    writer.WriteObjectIdentifier(XadesConstants.Sha384WithRsaOid);
                    writer.WriteNull();
                    break;
                case XmlSignatureAlgorithm.RsaSha512:
                    writer.WriteObjectIdentifier(XadesConstants.Sha512WithRsaOid);
                    writer.WriteNull();
                    break;
                case XmlSignatureAlgorithm.EcdsaSha256:
                    writer.WriteObjectIdentifier(XadesConstants.EcdsaWithSha256Oid);
                    break;
                case XmlSignatureAlgorithm.EcdsaSha384:
                    writer.WriteObjectIdentifier(XadesConstants.EcdsaWithSha384Oid);
                    break;
                case XmlSignatureAlgorithm.EcdsaSha512:
                    writer.WriteObjectIdentifier(XadesConstants.EcdsaWithSha512Oid);
                    break;
                case XmlSignatureAlgorithm.RsaPssSha256:
                case XmlSignatureAlgorithm.RsaPssSha384:
                case XmlSignatureAlgorithm.RsaPssSha512:
                {
                    XmlDigestAlgorithm dAlg = XadesConstants.GetDigestAlgorithmForSignature(signatureAlgorithm);
                    string hashOid = XadesConstants.GetDigestOid(dAlg);
                    int saltLen = XadesConstants.GetDigestLength(dAlg);
                    writer.WriteObjectIdentifier(XadesConstants.RsaPssOid);
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence(Context0Constructed))
                        {
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(hashOid);
                                writer.WriteNull();
                            }
                        }
                        using (writer.PushSequence(Context1Constructed))
                        {
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(XadesConstants.Mgf1Oid);
                                using (writer.PushSequence())
                                {
                                    writer.WriteObjectIdentifier(hashOid);
                                    writer.WriteNull();
                                }
                            }
                        }
                        using (writer.PushSequence(Context2Constructed))
                        {
                            writer.WriteInteger(saltLen);
                        }
                    }
                    break;
                }
                default:
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or disallowed signature algorithm.");
            }
        }
    }

    internal static bool VerifyRawSignature(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 certificate,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve>? allowedEcCurves = null)
    {
        try
        {
            HashAlgorithmName hashAlg = XadesConstants.GetHashAlgorithmName(algorithm);
            switch (algorithm)
            {
                case XmlSignatureAlgorithm.RsaSha256:
                case XmlSignatureAlgorithm.RsaSha384:
                case XmlSignatureAlgorithm.RsaSha512:
                {
                    using RSA? rsa = certificate.GetRSAPublicKey();
                    if (rsa is null || rsa.KeySize < minimumRsaKeySizeBits)
                        return false;
                    return rsa.VerifyData(data, signatureBytes, hashAlg, RSASignaturePadding.Pkcs1);
                }
                case XmlSignatureAlgorithm.RsaPssSha256:
                case XmlSignatureAlgorithm.RsaPssSha384:
                case XmlSignatureAlgorithm.RsaPssSha512:
                {
                    using RSA? rsa = certificate.GetRSAPublicKey();
                    if (rsa is null || rsa.KeySize < minimumRsaKeySizeBits)
                        return false;
                    return rsa.VerifyData(data, signatureBytes, hashAlg, RSASignaturePadding.Pss);
                }
                case XmlSignatureAlgorithm.EcdsaSha256:
                case XmlSignatureAlgorithm.EcdsaSha384:
                case XmlSignatureAlgorithm.EcdsaSha512:
                {
                    using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
                    if (ecdsa is null || !IsMatchingEcdsaCurve(ecdsa, algorithm))
                        return false;
                    ECParameters ecParams = ecdsa.ExportParameters(includePrivateParameters: false);
                    var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, allowedEcCurves ?? XmlKeyConstraintPolicy.Default.AllowedEcCurves);
                    if (!keyPolicy.IsEcCurveAllowed(ecParams.Curve.Oid?.Value))
                        return false;
                    return ecdsa.VerifyData(data, signatureBytes, hashAlg, DSASignatureFormat.Rfc3279DerSequence);
                }
                default:
                    return false;
            }
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static byte[] SignRawDataDer(
        ReadOnlySpan<byte> data,
        XmlSignatureAlgorithm algorithm,
        XmlSigningCredentials credentials)
    {
        HashAlgorithmName hashAlg = XadesConstants.GetHashAlgorithmName(algorithm);
        switch (algorithm)
        {
            case XmlSignatureAlgorithm.RsaSha256:
            case XmlSignatureAlgorithm.RsaSha384:
            case XmlSignatureAlgorithm.RsaSha512:
            {
                RSA? key = credentials.RsaPrivateKey ?? credentials.Certificate?.GetRSAPrivateKey();
                bool dispose = credentials.RsaPrivateKey is null && key is not null;
                if (key is null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_SIGNING_KEY_UNAVAILABLE", "RSA private key is required.");
                try
                {
                    if (key.KeySize < 2048)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_SIZE_TOO_SMALL", "RSA key size must be at least 2048 bits.");
                    return key.SignData(data, hashAlg, RSASignaturePadding.Pkcs1);
                }
                finally
                {
                    if (dispose)
                        key.Dispose();
                }
            }
            case XmlSignatureAlgorithm.RsaPssSha256:
            case XmlSignatureAlgorithm.RsaPssSha384:
            case XmlSignatureAlgorithm.RsaPssSha512:
            {
                RSA? key = credentials.RsaPrivateKey ?? credentials.Certificate?.GetRSAPrivateKey();
                bool dispose = credentials.RsaPrivateKey is null && key is not null;
                if (key is null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_SIGNING_KEY_UNAVAILABLE", "RSA private key is required.");
                try
                {
                    if (key.KeySize < 2048)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_SIZE_TOO_SMALL", "RSA key size must be at least 2048 bits.");
                    return key.SignData(data, hashAlg, RSASignaturePadding.Pss);
                }
                finally
                {
                    if (dispose)
                        key.Dispose();
                }
            }
            case XmlSignatureAlgorithm.EcdsaSha256:
            case XmlSignatureAlgorithm.EcdsaSha384:
            case XmlSignatureAlgorithm.EcdsaSha512:
            {
                ECDsa? key = credentials.EcdsaPrivateKey ?? credentials.Certificate?.GetECDsaPrivateKey();
                bool dispose = credentials.EcdsaPrivateKey is null && key is not null;
                if (key is null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_SIGNING_KEY_UNAVAILABLE", "ECDSA private key is required.");
                try
                {
                    if (!IsMatchingEcdsaCurve(key, algorithm))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_CURVE_MISMATCH", "ECDSA curve does not match the requested signature algorithm.");
                    return key.SignData(data, hashAlg, DSASignatureFormat.Rfc3279DerSequence);
                }
                finally
                {
                    if (dispose)
                        key.Dispose();
                }
            }
            default:
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or disallowed signature algorithm.");
        }
    }

    private static ReadOnlySpan<byte> TrimLeadingZeros(ReadOnlySpan<byte> value)
    {
        int i = 0;
        while (i < value.Length - 1 && value[i] == 0)
            i++;
        return value[i..];
    }

    private static bool ContainsDigestAlgorithm(IReadOnlyList<XmlDigestAlgorithm> allowlist, XmlDigestAlgorithm candidate)
    {
        for (int i = 0; i < allowlist.Count; i++)
        {
            if (allowlist[i] == candidate)
                return true;
        }
        return false;
    }

    private static bool IsMatchingEcdsaCurve(ECDsa key, XmlSignatureAlgorithm algorithm)
    {
        (int expectedBits, string expectedOid) = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => (256, ECCurve.NamedCurves.nistP256.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha384 => (384, ECCurve.NamedCurves.nistP384.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha512 => (521, ECCurve.NamedCurves.nistP521.Oid.Value!),
            _ => (-1, string.Empty),
        };
        if (key.KeySize != expectedBits)
            return false;
        ECParameters p = key.ExportParameters(includePrivateParameters: false);
        return p.Curve.IsNamed && string.Equals(p.Curve.Oid?.Value, expectedOid, StringComparison.Ordinal);
    }

    private static XmlSignatureAlgorithm ResolveDefaultSignatureAlgorithm(XmlSigningCredentials credentials, XmlDigestAlgorithm digestAlgorithm)
    {
        bool hasEcdsa = credentials.EcdsaPrivateKey is not null;
        if (!hasEcdsa && credentials.RsaPrivateKey is null && credentials.Certificate is not null)
        {
            using ECDsa? ec = credentials.Certificate.GetECDsaPublicKey();
            hasEcdsa = ec is not null;
        }

        if (hasEcdsa)
        {
            return digestAlgorithm switch
            {
                XmlDigestAlgorithm.Sha256 => XmlSignatureAlgorithm.EcdsaSha256,
                XmlDigestAlgorithm.Sha384 => XmlSignatureAlgorithm.EcdsaSha384,
                XmlDigestAlgorithm.Sha512 => XmlSignatureAlgorithm.EcdsaSha512,
                _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_DIGEST", "Unsupported digest algorithm."),
            };
        }

        return digestAlgorithm switch
        {
            XmlDigestAlgorithm.Sha256 => XmlSignatureAlgorithm.RsaSha256,
            XmlDigestAlgorithm.Sha384 => XmlSignatureAlgorithm.RsaSha384,
            XmlDigestAlgorithm.Sha512 => XmlSignatureAlgorithm.RsaSha512,
            _ => throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_DIGEST", "Unsupported digest algorithm."),
        };
    }

    private static byte[] EncodeTstInfo(
        ReadOnlySpan<byte> messageImprint,
        XmlDigestAlgorithm digestAlgorithm,
        BigInteger serialNumber,
        DateTimeOffset genTimeUtc,
        string policyOid,
        ReadOnlySpan<byte> nonce)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1); // version v1
            writer.WriteObjectIdentifier(policyOid);
            using (writer.PushSequence()) // MessageImprint
            {
                WriteAlgorithmIdentifier(writer, digestAlgorithm);
                writer.WriteOctetString(messageImprint);
            }
            writer.WriteInteger(serialNumber);
            writer.WriteGeneralizedTime(genTimeUtc, omitFractionalSeconds: true);
            if (!nonce.IsEmpty)
            {
                BigInteger nonceVal = new(nonce, isUnsigned: true, isBigEndian: true);
                writer.WriteInteger(nonceVal);
            }
        }
        return writer.Encode();
    }

    private static byte[] SignCmsData(ReadOnlySpan<byte> tstInfoDer, XmlSignatureAlgorithm sigAlg, XmlSigningCredentials credentials)
        => SignRawDataDer(tstInfoDer, sigAlg, credentials);

    private static bool VerifyCmsSignature(
        ReadOnlySpan<byte> tstInfoDer,
        ReadOnlySpan<byte> signatureBytes,
        XmlSignatureAlgorithm signerSigAlg,
        XmlDigestAlgorithm signerDigestAlg,
        X509Certificate2 tsaCert,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve>? allowedEcCurves = null)
    {
        if (XadesConstants.GetDigestAlgorithmForSignature(signerSigAlg) != signerDigestAlg)
            return false;
        return VerifyRawSignature(tstInfoDer, signatureBytes, signerSigAlg, tsaCert, minimumRsaKeySizeBits, allowedEcCurves);
    }

    private static byte[] EncodeCmsSignedData(
        ReadOnlySpan<byte> tstInfoDer,
        XmlDigestAlgorithm digestAlgorithm,
        XmlSignatureAlgorithm sigAlgorithm,
        X509Certificate2 tsaCert,
        ReadOnlySpan<byte> signatureBytes)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) // ContentInfo
        {
            writer.WriteObjectIdentifier(XadesConstants.SignedDataOid);
            using (writer.PushSequence(Context0Constructed))
            {
                using (writer.PushSequence()) // SignedData
                {
                    writer.WriteInteger(3); // version v3 (eContentType != id-data)
                    using (writer.PushSetOf()) // digestAlgorithms
                    {
                        WriteAlgorithmIdentifier(writer, digestAlgorithm);
                    }
                    using (writer.PushSequence()) // encapContentInfo
                    {
                        writer.WriteObjectIdentifier(XadesConstants.TstInfoContentTypeOid);
                        using (writer.PushSequence(Context0Constructed))
                        {
                            writer.WriteOctetString(tstInfoDer);
                        }
                    }
                    using (writer.PushSetOf(Context0Constructed)) // certificates [0] IMPLICIT
                    {
                        writer.WriteEncodedValue(tsaCert.RawData);
                    }
                    using (writer.PushSetOf()) // signerInfos
                    {
                        using (writer.PushSequence()) // SignerInfo
                        {
                            writer.WriteInteger(1); // version v1 (IssuerAndSerialNumber)
                            using (writer.PushSequence()) // IssuerAndSerialNumber
                            {
                                writer.WriteEncodedValue(tsaCert.IssuerName.RawData);
                                BigInteger serial = new(tsaCert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);
                                writer.WriteInteger(serial);
                            }
                            WriteAlgorithmIdentifier(writer, digestAlgorithm);
                            WriteSignatureAlgorithmIdentifier(writer, sigAlgorithm);
                            writer.WriteOctetString(signatureBytes);
                        }
                    }
                }
            }
        }
        return writer.Encode();
    }

    private static ParsedCmsTimestamp ParseCmsTimestampCore(ReadOnlySpan<byte> tokenDer, XadesLimits limits)
    {
        if (tokenDer.IsEmpty || tokenDer.Length > limits.MaxTimestampDerBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_TST_SIZE_INVALID", "Timestamp token DER length is empty or exceeds configured limit.");

        try
        {
            var top = new AsnReader(tokenDer.ToArray(), AsnEncodingRules.DER);
            AsnReader contentInfo = top.ReadSequence();
            top.ThrowIfNotEmpty();

            string contentType = contentInfo.ReadObjectIdentifier();
            if (!string.Equals(contentType, XadesConstants.SignedDataOid, StringComparison.Ordinal))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_NOT_SIGNED_DATA", "Timestamp ContentInfo is not CMS SignedData.");

            AsnReader contentWrapper = contentInfo.ReadSequence(Context0Constructed);
            AsnReader signedData = contentWrapper.ReadSequence();
            contentWrapper.ThrowIfNotEmpty();
            contentInfo.ThrowIfNotEmpty();

            BigInteger sdVersion = signedData.ReadInteger();
            if (sdVersion != 3 && sdVersion != 1)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_BAD_VERSION", "Unsupported CMS SignedData version in timestamp token.");

            // digestAlgorithms SET OF AlgorithmIdentifier (require single allowed algorithm)
            AsnReader digestAlgs = signedData.ReadSetOf();
            if (!TryParseAlgorithmIdentifier(digestAlgs, out string sdDigestOid, out _) ||
                !XadesConstants.TryParseDigestOid(sdDigestOid, out XmlDigestAlgorithm sdDigestAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "Timestamp SignedData declares a disallowed digest algorithm.");
            }
            if (digestAlgs.HasData)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TST_MULTIPLE_DIGEST_ALGS", "Timestamp SignedData must declare exactly one digest algorithm.");

            // encapContentInfo
            AsnReader encapInfo = signedData.ReadSequence();
            string eContentType = encapInfo.ReadObjectIdentifier();
            if (!string.Equals(eContentType, XadesConstants.TstInfoContentTypeOid, StringComparison.Ordinal))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_NOT_TSTINFO", "Timestamp encapsulated content is not RFC 3161 TSTInfo.");
            AsnReader eContentWrapper = encapInfo.ReadSequence(Context0Constructed);
            byte[] tstInfoDer = eContentWrapper.ReadOctetString();
            eContentWrapper.ThrowIfNotEmpty();
            encapInfo.ThrowIfNotEmpty();

            // certificates [0] IMPLICIT CertificateSet (collect bounded list and match signer by IssuerAndSerialNumber below)
            if (!signedData.HasData || signedData.PeekTag() != Context0Constructed)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_MISSING_CERT", "Timestamp SignedData must embed the TSA certificate.");
            AsnReader certsSet = signedData.ReadSetOf(Context0Constructed);
            var embeddedCerts = new List<ReadOnlyMemory<byte>>(4);
            while (certsSet.HasData)
            {
                if (embeddedCerts.Count >= limits.MaxCertificateCount)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CERTS", "Too many certificates embedded in timestamp token.");
                ReadOnlyMemory<byte> certEntry = certsSet.ReadEncodedValue();
                if (certEntry.Length > limits.MaxCertificateDerBytes)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CERT_SIZE_INVALID", "Embedded TSA certificate exceeds configured limit.");
                embeddedCerts.Add(certEntry);
            }
            if (embeddedCerts.Count == 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_MISSING_CERT", "Timestamp SignedData CertificateSet is empty.");

            // Skip optional crls [1] IMPLICIT if present (bounded)
            if (signedData.HasData && signedData.PeekTag() == Context1Constructed)
                _ = signedData.ReadEncodedValue();

            // signerInfos SET OF SignerInfo (require exactly 1)
            AsnReader signerInfos = signedData.ReadSetOf();
            signedData.ThrowIfNotEmpty();
            AsnReader signerInfo = signerInfos.ReadSequence();
            if (signerInfos.HasData)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TST_MULTIPLE_SIGNERS", "Timestamp SignedData must contain exactly one SignerInfo.");

            BigInteger siVersion = signerInfo.ReadInteger();
            if (siVersion != 1)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_BAD_SIGNER_VERSION", "Timestamp SignerInfo must use IssuerAndSerialNumber (version 1).");

            AsnReader iasn = signerInfo.ReadSequence();
            byte[] signerIssuerDer = iasn.ReadEncodedValue().ToArray();
            BigInteger signerSerial = iasn.ReadInteger();
            if (signerSerial < 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_INVALID_SERIAL", "Timestamp SignerInfo serial number cannot be negative.");
            byte[] signerSerialBytes = signerSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
            iasn.ThrowIfNotEmpty();

            // Match the TSA certificate inside CertificateSet by IssuerAndSerialNumber (never assume index 0).
            byte[]? matchedTsaCertDer = null;
            for (int i = 0; i < embeddedCerts.Count; i++)
            {
                using X509Certificate2 candidateCert = LoadCertificateBounded(embeddedCerts[i].Span, limits.MaxCertificateDerBytes);
                if (candidateCert.IssuerName.RawData.AsSpan().SequenceEqual(signerIssuerDer) &&
                    SerialNumbersEqual(candidateCert.SerialNumberBytes.Span, signerSerialBytes))
                {
                    matchedTsaCertDer = embeddedCerts[i].ToArray();
                    break;
                }
            }
            if (matchedTsaCertDer is null)
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TST_SIGNER_ID_MISMATCH", "No embedded TSA certificate matches SignerInfo IssuerAndSerialNumber.");

            if (!TryParseAlgorithmIdentifier(signerInfo, out string siDigestOid, out _) ||
                !XadesConstants.TryParseDigestOid(siDigestOid, out XmlDigestAlgorithm siDigestAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "Timestamp SignerInfo uses a disallowed digest algorithm.");
            }

            // Reject unexpected signedAttrs for strict simplicity in synthetic/offline tokens
            if (!signerInfo.HasData || signerInfo.PeekTag() == Context0Constructed)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TST_UNSUPPORTED_SIGNED_ATTRS", "Timestamp SignerInfo with signedAttrs is not supported.");

            if (!TryParseAlgorithmIdentifier(signerInfo, out string siSigOid, out XmlDigestAlgorithm? pssDigest) ||
                !TryMapSignatureAlgorithmOid(siSigOid, pssDigest, siDigestAlg, out XmlSignatureAlgorithm siSigAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TSA_SIG_ALG", "Timestamp SignerInfo uses a disallowed signature algorithm.");
            }

            byte[] signatureBytes = signerInfo.ReadOctetString();
            // Validate optional unsignedAttrs [1] framing if present, then require no trailing bytes.
            if (signerInfo.HasData)
            {
                if (signerInfo.PeekTag() != Context1Constructed)
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_TRAILING_DATA", "Unexpected trailing data in timestamp SignerInfo.");
                AsnReader unsignedAttrs = signerInfo.ReadSetOf(Context1Constructed);
                while (unsignedAttrs.HasData)
                    _ = unsignedAttrs.ReadEncodedValue();
            }
            signerInfo.ThrowIfNotEmpty();

            // Parse TSTInfo strictly
            var tstReader = new AsnReader(tstInfoDer, AsnEncodingRules.DER);
            AsnReader tstSeq = tstReader.ReadSequence();
            tstReader.ThrowIfNotEmpty();

            BigInteger tstVersion = tstSeq.ReadInteger();
            if (tstVersion != 1)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_BAD_VERSION", "TSTInfo version must be 1.");

            string policyOid = tstSeq.ReadObjectIdentifier();

            AsnReader imprintSeq = tstSeq.ReadSequence();
            if (!TryParseAlgorithmIdentifier(imprintSeq, out string imprintDigestOid, out _) ||
                !XadesConstants.TryParseDigestOid(imprintDigestOid, out XmlDigestAlgorithm imprintDigestAlg))
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "TSTInfo messageImprint uses a disallowed digest algorithm.");
            }
            byte[] messageImprint = imprintSeq.ReadOctetString();
            imprintSeq.ThrowIfNotEmpty();
            if (messageImprint.Length != XadesConstants.GetDigestLength(imprintDigestAlg))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_BAD_IMPRINT_LEN", "TSTInfo messageImprint length does not match its declared digest algorithm.");

            BigInteger tstSerial = tstSeq.ReadInteger();
            if (tstSerial < 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_INVALID_SERIAL", "TSTInfo serial number cannot be negative.");
            byte[] tstSerialBytes = tstSerial.ToByteArray(isUnsigned: true, isBigEndian: true);
            DateTimeOffset genTimeUtc = tstSeq.ReadGeneralizedTime().ToUniversalTime();

            // Consume optional RFC 3161 TSTInfo trailing fields strictly: accuracy, ordering, nonce, tsa [0], extensions [1].
            if (tstSeq.HasData && tstSeq.PeekTag() == Asn1Tag.Sequence)
                _ = tstSeq.ReadEncodedValue(); // accuracy
            if (tstSeq.HasData && tstSeq.PeekTag() == Asn1Tag.Boolean)
                _ = tstSeq.ReadBoolean(); // ordering
            if (tstSeq.HasData && tstSeq.PeekTag() == Asn1Tag.Integer)
            {
                BigInteger nonce = tstSeq.ReadInteger();
                if (nonce < 0)
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_MALFORMED_DER", "TSTInfo nonce cannot be negative.");
            }
            if (tstSeq.HasData && tstSeq.PeekTag() == Context0Constructed)
                _ = tstSeq.ReadEncodedValue(); // tsa [0] EXPLICIT GeneralName
            if (tstSeq.HasData && tstSeq.PeekTag() == Context1Constructed)
                _ = tstSeq.ReadEncodedValue(); // extensions [1] IMPLICIT Extensions
            tstSeq.ThrowIfNotEmpty();

            return new ParsedCmsTimestamp(
                sdDigestAlg,
                siDigestAlg,
                siSigAlg,
                imprintDigestAlg,
                messageImprint,
                genTimeUtc,
                tstSerialBytes,
                policyOid,
                matchedTsaCertDer,
                tstInfoDer,
                signerIssuerDer,
                signerSerialBytes,
                signatureBytes);
        }
        catch (AsnContentException)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_TST_MALFORMED_DER", "Timestamp token is not valid ASN.1 DER.");
        }
    }

    private static bool HasCriticalTimeStampingEku(X509Certificate2 cert)
    {
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509EnhancedKeyUsageExtension eku && eku.Critical)
            {
                foreach (Oid oid in eku.EnhancedKeyUsages)
                {
                    if (string.Equals(oid.Value, XadesConstants.TimeStampingEkuOid, StringComparison.Ordinal))
                        return true;
                }
            }
        }
        return false;
    }

    private sealed record ParsedCmsTimestamp(
        XmlDigestAlgorithm SignedDataDigestAlgorithm,
        XmlDigestAlgorithm SignerDigestAlgorithm,
        XmlSignatureAlgorithm SignerSignatureAlgorithm,
        XmlDigestAlgorithm ImprintDigestAlgorithm,
        byte[] MessageImprint,
        DateTimeOffset GenTimeUtc,
        byte[] SerialNumber,
        string PolicyOid,
        byte[] TsaCertificateDer,
        byte[] TstInfoDer,
        byte[] SignerIssuerDer,
        byte[] SignerSerialBytes,
        byte[] SignatureBytes);
}
