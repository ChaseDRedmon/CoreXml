using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.As4;

/// <summary>
/// Signs and verifies AS4 NRR receipt SOAP 1.2 envelopes whose <c>eb:Messaging/eb:SignalMessage/eb:Receipt</c>
/// contains spec-mandated <c>ebbp:MessagePartNRInformation/ds:Reference</c> elements (which sit outside
/// <c>ds:SignedInfo</c> and therefore cannot use <c>XmlSecurityPreflight</c>'s strict non-receipt rule).
/// Uses <see cref="Utf8Canonicalizer"/>, <see cref="Utf8XmlWriter"/>, <see cref="IXmlSignerTrustPolicy"/>,
/// and BCL cryptography exclusively.
/// </summary>
internal static class As4ReceiptSignatureHelper
{
    private const string ExcC14nNs = "http://www.w3.org/2001/10/xml-exc-c14n#";

    internal static byte[] SignReceiptEnvelope(
        byte[] soapEnvelopeUtf8,
        string messagingWsuId,
        string bodyWsuId,
        string? timestampWsuId,
        As4PMode pMode,
        XmlSigningCredentials credentials,
        IXmlCustomSignatureProvider? customProvider,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        As4Limits limits = pMode.Limits;
        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        XmlSignatureProfile profile = pMode.SecurityProfile.SignatureProfile;

        string sigAlgUri = profile.CryptoProviders.TryGetSignatureProvider(profile.OutboundSignatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? customSigProv) && customSigProv is not null
            ? profile.OutboundSignatureAlgorithmUri
            : XmlSecurityAlgorithmUris.GetUri(pMode.SignatureAlgorithm);
        XmlSignatureAlgorithm sigAlg = default;
        if (!profile.IsSignatureAlgorithmUriAllowed(sigAlgUri) ||
            (customSigProv is null && !profile.IsSignatureAlgorithmAllowed(sigAlgUri, out sigAlg)))
        {
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_RECEIPT_SIG_ALG_DISALLOWED");
        }
        if (customSigProv is not null && !customSigProv.IsSupportedOnCurrentPlatform(sigAlgUri))
            throw As4Exception.Create(As4FailureKind.UnsupportedProvider, "AS4_UNSUPPORTED_PROVIDER_SIGNATURE");

        string digestAlgUri = XmlSecurityAlgorithmUris.GetUri(pMode.DigestAlgorithm);
        string c14nAlgUri = XmlSecurityAlgorithmUris.GetUri(pMode.CanonicalizationAlgorithm);

        var targets = new List<(string WsuId, XmlTargetSelector Selector)>(3)
        {
            (messagingWsuId, XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Messaging", As4Namespaces.EbMs3),
                XmlIdAttributeRule.WsuId,
                [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)])),
            (bodyWsuId, XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Body", As4Namespaces.Soap12),
                XmlIdAttributeRule.WsuId,
                [new XmlExpandedName("Envelope", As4Namespaces.Soap12)])),
        };
        if (timestampWsuId is not null)
        {
            targets.Add((timestampWsuId, XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Timestamp", As4Namespaces.Wsu),
                XmlIdAttributeRule.WsuId,
                [
                    new XmlExpandedName("Envelope", As4Namespaces.Soap12),
                    new XmlExpandedName("Header", As4Namespaces.Soap12),
                    new XmlExpandedName("Security", As4Namespaces.Wsse),
                ])));
        }

        byte[] signedInfoUtf8;
        byte[] canonicalSignedInfo;
        try
        {
            var refs = new List<(string Uri, string DigestB64)>(targets.Count);
            for (int i = 0; i < targets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] digest = Utf8Canonicalizer.ComputeDigest(
                    soapEnvelopeUtf8,
                    pMode.DigestAlgorithm,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = pMode.CanonicalizationAlgorithm,
                        TargetSelector = targets[i].Selector,
                        Limits = xmlLimits,
                    },
                    cancellationToken);
                refs.Add(("#" + targets[i].WsuId, Convert.ToBase64String(digest)));
            }

            signedInfoUtf8 = BuildSignedInfoUtf8(c14nAlgUri, sigAlgUri, digestAlgUri, refs, limits);
            canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                signedInfoUtf8,
                new XmlCanonicalizationOptions
                {
                    Algorithm = pMode.CanonicalizationAlgorithm,
                    Limits = xmlLimits,
                },
                cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw As4SecurityProfile.MapSecurityException(ex);
        }

        byte[] sigBytes;
        if (customSigProv is not null)
        {
            try
            {
                customSigProv.ValidateSigningKey(sigAlgUri, credentials, profile.KeyConstraints);
                sigBytes = customSigProv.Sign(canonicalSignedInfo, sigAlgUri, credentials);
            }
            catch (XmlSecurityException ex)
            {
                throw As4SecurityProfile.MapSecurityException(ex);
            }
            catch (CryptographicException ex)
            {
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGN_FAILED", ex);
            }
        }
        else
        {
            sigBytes = SignBytes(canonicalSignedInfo, sigAlg, credentials, profile, customProvider);
        }
        byte[] sigXml = BuildSignatureElementUtf8(signedInfoUtf8, sigBytes, credentials.Certificate, limits);
        return As4MessageProtector.SpliceIntoWsseSecurity(soapEnvelopeUtf8, sigXml, limits);
    }

    internal static (
        XmlVerifiedSigner Signer,
        List<EbMs3NonRepudiationReference> VerifiedRefs,
        byte[] VerifiedBodyUtf8,
        byte[] VerifiedMessagingUtf8,
        byte[]? VerifiedTimestampUtf8) VerifyReceiptEnvelope(
        byte[] soapEnvelopeUtf8,
        As4SoapEnvelopeInfo envInfo,
        As4PMode pMode,
        IXmlSignerTrustPolicy trustPolicy,
        IXmlCustomSignatureProvider? customProvider,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        As4Limits limits = pMode.Limits;
        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        XmlSignatureProfile profile = pMode.SecurityProfile.SignatureProfile;

        if (string.IsNullOrEmpty(envInfo.MessagingWsuId) || string.IsNullOrEmpty(envInfo.BodyWsuId))
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_SIGNED_TARGET_WSU_ID");

        ExtractSignatureParts(
            soapEnvelopeUtf8,
            limits,
            out string c14nUri,
            out bool hasC14nInclusive,
            out string? c14nPrefixList,
            out string sigAlgUri,
            out byte[] signatureValue,
            out byte[]? certDer,
            out List<(EbMs3NonRepudiationReference Reference, bool HasInclusiveNamespaces)> declaredRefs);

        if (As4SecurityProfile.IsPermanentlyBannedUri(c14nUri) || As4SecurityProfile.IsPermanentlyBannedUri(sigAlgUri))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_ALGORITHM_URI");

        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_C14N");

        IReadOnlyList<string> signedInfoInclusivePrefixes = [];
        if (hasC14nInclusive)
        {
            if (c14nAlg is not (XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments))
                throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNEXPECTED_INCLUSIVE_PREFIXES");
            signedInfoInclusivePrefixes = ParseInclusiveNamespacePrefixList(c14nPrefixList);
        }

        if (!profile.IsSignatureAlgorithmUriAllowed(sigAlgUri))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_SIG_ALG");
        XmlSignatureAlgorithm? builtInSigAlg = null;
        XmlSignatureAlgorithm sigAlg = default;

        if (profile.CryptoProviders.TryGetSignatureProvider(sigAlgUri, out IXmlSignatureAlgorithmProvider? customSigProv) && customSigProv is not null)
        {
            if (!customSigProv.IsSupportedOnCurrentPlatform(sigAlgUri))
                throw As4Exception.Create(As4FailureKind.UnsupportedProvider, "AS4_UNSUPPORTED_PROVIDER_SIGNATURE");
            if (!customSigProv.IsSignatureLengthValid(sigAlgUri, signatureValue.Length, profile.KeyConstraints))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGNATURE_INVALID");
        }
        else if (profile.IsSignatureAlgorithmAllowed(sigAlgUri, out sigAlg))
        {
            builtInSigAlg = sigAlg;
            if (sigAlg == XmlSignatureAlgorithm.Ed25519 && (customProvider is null || !customProvider.Supports(sigAlg)))
                throw As4Exception.Create(As4FailureKind.UnsupportedProvider, "AS4_UNSUPPORTED_PROVIDER_SIGNATURE");
        }
        else
        {
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_SIG_ALG");
        }

        // Ensure exact expected reference set (#messaging, #body, and #timestamp if present).
        var expectedSelectors = new Dictionary<string, XmlTargetSelector>(3, StringComparer.Ordinal)
        {
            ["#" + envInfo.MessagingWsuId] = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Messaging", As4Namespaces.EbMs3),
                XmlIdAttributeRule.WsuId,
                [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)]),
            ["#" + envInfo.BodyWsuId] = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Body", As4Namespaces.Soap12),
                XmlIdAttributeRule.WsuId,
                [new XmlExpandedName("Envelope", As4Namespaces.Soap12)]),
        };
        if (envInfo.HasTimestamp)
        {
            if (string.IsNullOrEmpty(envInfo.TimestampWsuId))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_TIMESTAMP_WSU_ID");
            expectedSelectors["#" + envInfo.TimestampWsuId] = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Timestamp", As4Namespaces.Wsu),
                XmlIdAttributeRule.WsuId,
                [
                    new XmlExpandedName("Envelope", As4Namespaces.Soap12),
                    new XmlExpandedName("Header", As4Namespaces.Soap12),
                    new XmlExpandedName("Security", As4Namespaces.Wsse),
                ]);
        }

        if (declaredRefs.Count != expectedSelectors.Count)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_RECEIPT_REF_COUNT_MISMATCH");

        var hint = new XmlSignerHint(certDer is null ? ReadOnlyMemory<byte>.Empty : certDer);
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(hint);
        if (candidates is null || candidates.Count == 0)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_NO_TRUSTED_CANDIDATE");

        byte[] canonicalSignedInfo;
        try
        {
            var signedInfoSelector = XmlTargetSelector.ForElement(
                new XmlExpandedName("SignedInfo", As4Namespaces.XmlDsig),
                [
                    new XmlExpandedName("Envelope", As4Namespaces.Soap12),
                    new XmlExpandedName("Header", As4Namespaces.Soap12),
                    new XmlExpandedName("Security", As4Namespaces.Wsse),
                    new XmlExpandedName("Signature", As4Namespaces.XmlDsig),
                ]);

            canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                soapEnvelopeUtf8,
                new XmlCanonicalizationOptions
                {
                    Algorithm = c14nAlg,
                    InclusiveNamespacePrefixes = signedInfoInclusivePrefixes,
                    TargetSelector = signedInfoSelector,
                    Limits = xmlLimits,
                },
                cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw As4SecurityProfile.MapSecurityException(ex);
        }

        XmlVerifiedSigner? verifiedSigner = null;
        int verificationAttempts = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 candidate = candidates[i];
            if (candidate is null) continue;
            var evalCtx = new XmlSignerEvaluationContext(candidate, sigAlgUri, builtInSigAlg, profile.KeyConstraints, profile.CryptoProviders);
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
            if (!decision.IsTrusted || decision.Signer is null)
                continue;

            if (customSigProv is null && !IsCertificateKeyCompatibleWithBuiltInAlgorithm(candidate, sigAlg))
                continue;

            if (++verificationAttempts > xmlLimits.MaxCandidateVerificationAttempts)
                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_CANDIDATE_KEY_LIMIT");

            bool validSig = customSigProv is not null
                ? customSigProv.Verify(canonicalSignedInfo, signatureValue, sigAlgUri, candidate)
                : VerifyBytes(canonicalSignedInfo, signatureValue, sigAlg, candidate, profile.MinimumRsaKeySizeBits, customProvider);
            if (validSig)
            {
                verifiedSigner = decision.Signer;
                break;
            }
        }

        if (verifiedSigner is null)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGNATURE_INVALID");

        // Verify every referenced target digest and declared transform strictly before returning.
        string expectedMessagingRefUri = "#" + envInfo.MessagingWsuId;
        string expectedBodyRefUri = "#" + envInfo.BodyWsuId;
        string? expectedTimestampRefUri = envInfo.HasTimestamp ? "#" + envInfo.TimestampWsuId : null;
        byte[]? verifiedBodyUtf8 = null;
        byte[]? verifiedMessagingUtf8 = null;
        byte[]? verifiedTimestampUtf8 = null;
        var seen = new Dictionary<string, bool>(declaredRefs.Count, StringComparer.Ordinal);
        var verifiedRefsList = new List<EbMs3NonRepudiationReference>(declaredRefs.Count);
        bool transferred = false;
        try
        {
            for (int i = 0; i < declaredRefs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (EbMs3NonRepudiationReference r, bool hasRefInclusive) = declaredRefs[i];
                if (!seen.TryAdd(r.Uri, true) || !expectedSelectors.TryGetValue(r.Uri, out XmlTargetSelector? selector))
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_REFERENCE_URI");

                if (As4SecurityProfile.IsPermanentlyBannedUri(r.DigestMethodAlgorithm))
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_ALGORITHM_URI");
                if (!profile.IsDigestAlgorithmAllowed(r.DigestMethodAlgorithm, out XmlDigestAlgorithm dAlg))
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_DIGEST_ALG");

                if (r.TransformAlgorithms is not { Count: 1 })
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_TRANSFORM");

                string tAlgUri = r.TransformAlgorithms[0];
                if (As4SecurityProfile.IsPermanentlyBannedUri(tAlgUri))
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_ALGORITHM_URI");
                if (!profile.IsCanonicalizationAlgorithmAllowed(tAlgUri, out XmlCanonicalizationAlgorithm refC14nAlg))
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_TRANSFORM");

                IReadOnlyList<string> inclusivePrefixes = [];
                if (hasRefInclusive)
                {
                    if (refC14nAlg is not (XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments))
                        throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNEXPECTED_INCLUSIVE_PREFIXES");
                    inclusivePrefixes = ParseInclusiveNamespacePrefixList(r.InclusiveNamespacesPrefixList);
                }

                byte[] expectedDigest = DecodeStrictBase64(r.DigestValueBase64, "AS4_INVALID_DIGEST_BASE64");
                byte[] actualDigest;
                byte[]? canonicalTargetUtf8 = null;
                bool canonicalTargetTransferred = false;
                bool isBodyRef = string.Equals(r.Uri, expectedBodyRefUri, StringComparison.Ordinal);
                bool isMessagingRef = string.Equals(r.Uri, expectedMessagingRefUri, StringComparison.Ordinal);
                bool isTimestampRef = expectedTimestampRefUri is not null && string.Equals(r.Uri, expectedTimestampRefUri, StringComparison.Ordinal);
                var c14nOptions = new XmlCanonicalizationOptions
                {
                    Algorithm = refC14nAlg,
                    InclusiveNamespacePrefixes = inclusivePrefixes,
                    TargetSelector = selector,
                    Limits = xmlLimits,
                };
                try
                {
                    try
                    {
                        if (isBodyRef || isMessagingRef || isTimestampRef)
                        {
                            canonicalTargetUtf8 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                                soapEnvelopeUtf8,
                                c14nOptions,
                                cancellationToken);
                            actualDigest = dAlg switch
                            {
                                XmlDigestAlgorithm.Sha256 => SHA256.HashData(canonicalTargetUtf8),
                                XmlDigestAlgorithm.Sha384 => SHA384.HashData(canonicalTargetUtf8),
                                XmlDigestAlgorithm.Sha512 => SHA512.HashData(canonicalTargetUtf8),
                                _ => throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_DIGEST_ALG"),
                            };
                        }
                        else
                        {
                            actualDigest = Utf8Canonicalizer.ComputeDigest(
                                soapEnvelopeUtf8,
                                dAlg,
                                c14nOptions,
                                cancellationToken);
                        }
                    }
                    catch (XmlSecurityException ex)
                    {
                        throw As4SecurityProfile.MapSecurityException(ex);
                    }

                    if (expectedDigest.Length != actualDigest.Length || !CryptographicOperations.FixedTimeEquals(expectedDigest, actualDigest))
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_REFERENCE_DIGEST_MISMATCH");

                    if (isBodyRef)
                    {
                        verifiedBodyUtf8 = canonicalTargetUtf8;
                        canonicalTargetTransferred = true;
                    }
                    else if (isMessagingRef)
                    {
                        verifiedMessagingUtf8 = canonicalTargetUtf8;
                        canonicalTargetTransferred = true;
                    }
                    else if (isTimestampRef)
                    {
                        verifiedTimestampUtf8 = canonicalTargetUtf8;
                        canonicalTargetTransferred = true;
                    }
                    verifiedRefsList.Add(r);
                }
                finally
                {
                    if (!canonicalTargetTransferred && canonicalTargetUtf8 is not null)
                        CryptographicOperations.ZeroMemory(canonicalTargetUtf8);
                }
            }

            if (verifiedBodyUtf8 is null || verifiedMessagingUtf8 is null || (envInfo.HasTimestamp && verifiedTimestampUtf8 is null))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_VERIFIED_TARGET");

            transferred = true;
            return (verifiedSigner, verifiedRefsList, verifiedBodyUtf8, verifiedMessagingUtf8, verifiedTimestampUtf8);
        }
        finally
        {
            if (!transferred)
            {
                if (verifiedBodyUtf8 is not null)
                    CryptographicOperations.ZeroMemory(verifiedBodyUtf8);
                if (verifiedMessagingUtf8 is not null)
                    CryptographicOperations.ZeroMemory(verifiedMessagingUtf8);
                if (verifiedTimestampUtf8 is not null)
                    CryptographicOperations.ZeroMemory(verifiedTimestampUtf8);
            }
        }
    }

    private static List<string> ParseInclusiveNamespacePrefixList(string? prefixListAttr)
    {
        if (string.IsNullOrWhiteSpace(prefixListAttr))
            return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string[] tokens = prefixListAttr.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (!string.Equals(token, "#default", StringComparison.Ordinal) && !XmlName.IsValidNCName(token))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_INCLUSIVE_PREFIX_LIST");
            if (seen.Add(token))
                result.Add(token);
        }
        return result;
    }

    private static bool IsCertificateKeyCompatibleWithBuiltInAlgorithm(X509Certificate2 cert, XmlSignatureAlgorithm algorithm)
    {
        string? oid = cert.PublicKey.Oid?.Value;
        return algorithm switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 =>
                string.Equals(oid, "1.2.840.113549.1.1.1", StringComparison.Ordinal),
            XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 =>
                string.Equals(oid, "1.2.840.113549.1.1.1", StringComparison.Ordinal) ||
                string.Equals(oid, "1.2.840.113549.1.1.10", StringComparison.Ordinal),
            XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512 =>
                string.Equals(oid, "1.2.840.10045.2.1", StringComparison.Ordinal),
            _ => true,
        };
    }

    private static byte[] BuildSignedInfoUtf8(
        string c14nUri,
        string sigAlgUri,
        string digestAlgUri,
        List<(string Uri, string DigestB64)> refs,
        As4Limits limits)
    {
        using var buffer = new XmlPooledBufferWriter(1024);
        var opts = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = limits.MaxEnvelopeBytes,
        };
        using (var w = new Utf8XmlWriter(buffer, opts))
        {
            w.StartElement("ds:SignedInfo");
            w.Attribute("xmlns:ds", As4Namespaces.XmlDsig);

            w.StartElement("ds:CanonicalizationMethod");
            w.Attribute("Algorithm", c14nUri);
            w.EndElement();

            w.StartElement("ds:SignatureMethod");
            w.Attribute("Algorithm", sigAlgUri);
            w.EndElement();

            for (int i = 0; i < refs.Count; i++)
            {
                w.StartElement("ds:Reference");
                w.Attribute("URI", refs[i].Uri);
                w.StartElement("ds:Transforms");
                w.StartElement("ds:Transform");
                w.Attribute("Algorithm", c14nUri);
                w.EndElement();
                w.EndElement();
                w.StartElement("ds:DigestMethod");
                w.Attribute("Algorithm", digestAlgUri);
                w.EndElement();
                w.StartElement("ds:DigestValue");
                w.Text(refs[i].DigestB64);
                w.EndElement();
                w.EndElement();
            }

            w.EndElement();
            w.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildSignatureElementUtf8(byte[] signedInfoUtf8, byte[] sigBytes, X509Certificate2? cert, As4Limits limits)
    {
        using var buffer = new XmlPooledBufferWriter(1024 + signedInfoUtf8.Length);
        var opts = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = limits.MaxEnvelopeBytes,
        };
        using (var w = new Utf8XmlWriter(buffer, opts))
        {
            w.StartElement("ds:Signature");
            w.Attribute("xmlns:ds", As4Namespaces.XmlDsig);
            w.WriteRawUtf8(signedInfoUtf8);
            w.StartElement("ds:SignatureValue");
            w.Text(Convert.ToBase64String(sigBytes));
            w.EndElement();
            if (cert is not null)
            {
                w.StartElement("ds:KeyInfo");
                w.StartElement("ds:X509Data");
                w.StartElement("ds:X509Certificate");
                w.Text(Convert.ToBase64String(cert.RawData));
                w.EndElement();
                w.EndElement();
                w.EndElement();
            }
            w.EndElement();
            w.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] SignBytes(
        ReadOnlySpan<byte> data,
        XmlSignatureAlgorithm alg,
        XmlSigningCredentials creds,
        XmlSignatureProfile profile,
        IXmlCustomSignatureProvider? customProvider)
    {
        IXmlCustomSignatureProvider? effective = customProvider ?? creds.CustomSignatureProvider;
        if (alg == XmlSignatureAlgorithm.Ed25519)
        {
            if (effective is null || !effective.Supports(alg))
                throw As4Exception.Create(As4FailureKind.UnsupportedProvider, "AS4_UNSUPPORTED_PROVIDER_SIGNATURE");
            try
            {
                return effective.Sign(data, alg, creds);
            }
            catch (CryptographicException ex)
            {
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGN_FAILED", ex);
            }
        }

        HashAlgorithmName hash = alg switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
            XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
            _ => HashAlgorithmName.SHA512,
        };

        try
        {
            if (alg is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
            {
                using ECDsa? ownedEc = creds.EcdsaPrivateKey is null ? creds.Certificate?.GetECDsaPrivateKey() : null;
                ECDsa ec = creds.EcdsaPrivateKey ?? ownedEc ?? throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGNING_KEY_UNAVAILABLE");
                return ec.SignData(data, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }

            using RSA? ownedRsa = creds.RsaPrivateKey is null ? creds.Certificate?.GetRSAPrivateKey() : null;
            RSA rsa = creds.RsaPrivateKey ?? ownedRsa ?? throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGNING_KEY_UNAVAILABLE");
            if (rsa.KeySize < profile.MinimumRsaKeySizeBits)
                throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_RSA_KEY_TOO_SMALL");
            RSASignaturePadding padding = alg is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512
                ? RSASignaturePadding.Pss
                : RSASignaturePadding.Pkcs1;
            return rsa.SignData(data, hash, padding);
        }
        catch (CryptographicException ex)
        {
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGN_FAILED", ex);
        }
    }

    private static bool VerifyBytes(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> sig,
        XmlSignatureAlgorithm alg,
        X509Certificate2 cert,
        int minRsaBits,
        IXmlCustomSignatureProvider? customProvider)
    {
        if (alg == XmlSignatureAlgorithm.Ed25519)
            return customProvider is not null && customProvider.Supports(alg) && customProvider.Verify(data, sig, alg, cert);

        HashAlgorithmName hash = alg switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
            XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
            _ => HashAlgorithmName.SHA512,
        };

        try
        {
            if (alg is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
            {
                int expectedSigLen = alg switch
                {
                    XmlSignatureAlgorithm.EcdsaSha256 => 64,
                    XmlSignatureAlgorithm.EcdsaSha384 => 96,
                    _ => 132,
                };
                if (sig.Length != expectedSigLen)
                    return false;

                int expectedKeySize = alg switch
                {
                    XmlSignatureAlgorithm.EcdsaSha256 => 256,
                    XmlSignatureAlgorithm.EcdsaSha384 => 384,
                    _ => 521,
                };
                string expectedCurveOid = alg switch
                {
                    XmlSignatureAlgorithm.EcdsaSha256 => ECCurve.NamedCurves.nistP256.Oid.Value!,
                    XmlSignatureAlgorithm.EcdsaSha384 => ECCurve.NamedCurves.nistP384.Oid.Value!,
                    _ => ECCurve.NamedCurves.nistP521.Oid.Value!,
                };

                using ECDsa? ec = cert.GetECDsaPublicKey();
                if (ec is null || ec.KeySize != expectedKeySize)
                    return false;

                ECParameters parameters = ec.ExportParameters(includePrivateParameters: false);
                string? curveOid = parameters.Curve.IsNamed ? parameters.Curve.Oid?.Value : null;
                if (!string.Equals(curveOid, expectedCurveOid, StringComparison.Ordinal))
                    return false;

                return ec.VerifyData(data, sig, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }

            using RSA? rsa = cert.GetRSAPublicKey();
            if (rsa is null || rsa.KeySize < minRsaBits)
                return false;
            RSASignaturePadding padding = alg is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512
                ? RSASignaturePadding.Pss
                : RSASignaturePadding.Pkcs1;
            return rsa.VerifyData(data, sig, hash, padding);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] DecodeStrictBase64(string value, string failureCode)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw As4Exception.Create(As4FailureKind.SignatureFailed, failureCode);
        try
        {
            byte[] decoded = Convert.FromBase64String(value);
            if (!HasCanonicalBase64Padding(value.AsSpan()))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, failureCode);
            return decoded;
        }
        catch (FormatException ex)
        {
            throw As4Exception.Create(As4FailureKind.SignatureFailed, failureCode, ex);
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

    private static void ExtractSignatureParts(
        ReadOnlySpan<byte> envelope,
        As4Limits limits,
        out string c14nUri,
        out bool hasC14nInclusive,
        out string? c14nPrefixList,
        out string sigAlgUri,
        out byte[] signatureValue,
        out byte[]? certDer,
        out List<(EbMs3NonRepudiationReference Reference, bool HasInclusiveNamespaces)> refs)
    {
        try
        {
            ExtractSignaturePartsCore(
                envelope,
                limits,
                out c14nUri,
                out hasC14nInclusive,
                out c14nPrefixList,
                out sigAlgUri,
                out signatureValue,
                out certDer,
                out refs);
        }
        catch (As4Exception)
        {
            throw;
        }
        catch (XmlProcessingException ex)
        {
            throw As4Exception.Create(
                ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or
                    XmlProcessingFailureKind.MaxAttributesExceeded or
                    XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
                    XmlProcessingFailureKind.MaxSizeExceeded
                    ? As4FailureKind.LimitExceeded
                    : As4FailureKind.SignatureFailed,
                ex.FailureKind == XmlProcessingFailureKind.DtdProhibited ? "AS4_DTD_PROHIBITED" : "AS4_MALFORMED_RECEIPT_SIGNATURE",
                ex);
        }
        catch (FormatException ex)
        {
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MALFORMED_RECEIPT_SIGNATURE", ex);
        }
    }

    private static void ExtractSignaturePartsCore(
        ReadOnlySpan<byte> envelope,
        As4Limits limits,
        out string c14nUri,
        out bool hasC14nInclusive,
        out string? c14nPrefixList,
        out string sigAlgUri,
        out byte[] signatureValue,
        out byte[]? certDer,
        out List<(EbMs3NonRepudiationReference Reference, bool HasInclusiveNamespaces)> refs)
    {
        var reader = new Utf8XmlReader(envelope, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = true,
        }));

        var elemStack = new List<(string Ns, string Local)>();
        using var nsResolver = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag();
        int sigDepth = -1;
        int sigCount = 0;
        int signedInfoDepth = -1;
        int signedInfoCount = 0;
        int c14nMethodDepth = -1;
        int c14nCount = 0;
        int c14nInclusiveCount = 0;
        int sigMethodCount = 0;
        int sigValCount = 0;
        int keyInfoDepth = -1;
        int keyInfoCount = 0;
        int x509DataDepth = -1;
        int x509DataCount = 0;
        int x509CertCount = 0;
        int refDepth = -1;
        int transformsDepth = -1;
        int transformsCount = 0;
        int transformDepth = -1;
        int digestMethodCount = 0;
        int digestValCount = 0;
        int textMode = 0; // 1 = SigVal, 2 = Cert, 3 = DigestVal
        var textBuf = new StringBuilder();
        string? foundC14n = null;
        string? foundC14nPrefixList = null;
        string? foundSigAlg = null;
        string? foundSigVal = null;
        string? foundCert = null;
        string? curRefUri = null;
        string? curDigestAlg = null;
        string? curDigestVal = null;
        string? curPrefixList = null;
        bool curHasInclusive = false;
        var curTransforms = new List<string>();
        refs = [];

        bool hasToken = reader.Read();
        while (hasToken)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                nsResolver.PushScope();
                startTag.SetElement(in reader);

                hasToken = reader.Read();
                while (hasToken && reader.TokenType == XmlTokenType.Attribute)
                {
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                    {
                        nsResolver.DeclareAttributeValue(declaredPrefix, ref reader);
                    }
                    else
                    {
                        startTag.AddAttribute(in reader, skipNamespaceDeclarations: true);
                    }
                    hasToken = reader.Read();
                }

                if (!startTag.TryResolveNamespaces(nsResolver, out _, checkDuplicateExpandedAttributes: true))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNDECLARED_NAMESPACE");

                string local = Encoding.UTF8.GetString(startTag.ElementLocalNameUtf8);
                string ns = DecodeKnownNamespace(startTag.ElementNamespaceUriUtf8);
                startTag.TryGetAttributeString("Algorithm"u8, out string? algAttr);
                startTag.TryGetAttributeString("URI"u8, out string? uriAttr);
                startTag.TryGetAttributeString("PrefixList"u8, out string? prefixListAttr);

                int depth = elemStack.Count + 1;
                if (sigDepth < 0 && depth == 4 &&
                    string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) &&
                    string.Equals(local, "Signature", StringComparison.Ordinal) &&
                    MatchesSecurityParent(elemStack))
                {
                    if (++sigCount > 1)
                        throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SIGNATURE");
                    sigDepth = depth;
                }
                else if (sigDepth == 4 && depth == 5)
                {
                    if (!string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_DS_CHILD");
                    if (string.Equals(local, "SignedInfo", StringComparison.Ordinal))
                    {
                        if (++signedInfoCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SIGNED_INFO");
                        signedInfoDepth = depth;
                    }
                    else if (string.Equals(local, "SignatureValue", StringComparison.Ordinal))
                    {
                        if (++sigValCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SIGNATURE_VALUE");
                        textMode = 1;
                        textBuf.Clear();
                    }
                    else if (string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                    {
                        if (++keyInfoCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_KEY_INFO");
                        keyInfoDepth = depth;
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_DS_CHILD");
                    }
                }
                else if (signedInfoDepth == 5 && depth == 6)
                {
                    if (!string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_SIGNED_INFO_CHILD");
                    if (string.Equals(local, "CanonicalizationMethod", StringComparison.Ordinal))
                    {
                        if (++c14nCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_C14N_METHOD");
                        c14nMethodDepth = depth;
                        foundC14n = algAttr;
                    }
                    else if (string.Equals(local, "SignatureMethod", StringComparison.Ordinal))
                    {
                        if (++sigMethodCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SIG_METHOD");
                        foundSigAlg = algAttr;
                    }
                    else if (string.Equals(local, "Reference", StringComparison.Ordinal))
                    {
                        refDepth = depth;
                        transformsCount = 0;
                        digestMethodCount = 0;
                        digestValCount = 0;
                        curRefUri = uriAttr;
                        curDigestAlg = null;
                        curDigestVal = null;
                        curPrefixList = null;
                        curHasInclusive = false;
                        curTransforms = [];
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_SIGNED_INFO_CHILD");
                    }
                }
                else if (c14nMethodDepth == 6 && depth == 7)
                {
                    if (string.Equals(ns, ExcC14nNs, StringComparison.Ordinal) &&
                        string.Equals(local, "InclusiveNamespaces", StringComparison.Ordinal))
                    {
                        if (++c14nInclusiveCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_INCLUSIVE_NAMESPACES");
                        foundC14nPrefixList = prefixListAttr;
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNEXPECTED_C14N_PARAM");
                    }
                }
                else if (refDepth == 6 && depth == 7)
                {
                    if (!string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_REF_CHILD");
                    if (string.Equals(local, "Transforms", StringComparison.Ordinal))
                    {
                        if (++transformsCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_TRANSFORMS");
                        transformsDepth = depth;
                    }
                    else if (string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                    {
                        if (++digestMethodCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_DIGEST_METHOD");
                        curDigestAlg = algAttr;
                    }
                    else if (string.Equals(local, "DigestValue", StringComparison.Ordinal))
                    {
                        if (++digestValCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_DIGEST_VALUE");
                        textMode = 3;
                        textBuf.Clear();
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_REF_CHILD");
                    }
                }
                else if (transformsDepth == 7 && depth == 8)
                {
                    if (!string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) ||
                        !string.Equals(local, "Transform", StringComparison.Ordinal))
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_TRANSFORMS_CHILD");
                    }
                    transformDepth = depth;
                    if (!string.IsNullOrEmpty(algAttr))
                        curTransforms.Add(algAttr);
                }
                else if (transformDepth == 8 && depth == 9)
                {
                    if (string.Equals(ns, ExcC14nNs, StringComparison.Ordinal) &&
                        string.Equals(local, "InclusiveNamespaces", StringComparison.Ordinal))
                    {
                        if (curHasInclusive)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_INCLUSIVE_NAMESPACES");
                        curHasInclusive = true;
                        curPrefixList = prefixListAttr;
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNEXPECTED_TRANSFORM_PARAM");
                    }
                }
                else if (keyInfoDepth == 5 && depth == 6)
                {
                    if (string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) &&
                        string.Equals(local, "X509Data", StringComparison.Ordinal))
                    {
                        if (++x509DataCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_X509_DATA");
                        x509DataDepth = depth;
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_KEY_INFO_CHILD");
                    }
                }
                else if (x509DataDepth == 6 && depth == 7)
                {
                    if (string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) &&
                        string.Equals(local, "X509Certificate", StringComparison.Ordinal))
                    {
                        if (++x509CertCount > 1)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_X509_CERT");
                        textMode = 2;
                        textBuf.Clear();
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_X509_DATA_CHILD");
                    }
                }
                else if (sigDepth == 4 && depth > 4)
                {
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_DS_CHILD");
                }

                elemStack.Add((ns, local));
                continue;
            }

            if (textMode != 0 && reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_COMMENT_IN_IDENTIFIER");

            if (textMode != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                textBuf.Append(ReadValueString(ref reader));
            else if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = elemStack.Count;
                if (textMode == 1) { foundSigVal = textBuf.ToString().Trim(); textMode = 0; }
                else if (textMode == 2) { foundCert = textBuf.ToString().Trim(); textMode = 0; }
                else if (textMode == 3) { curDigestVal = textBuf.ToString().Trim(); textMode = 0; }

                if (depth == transformDepth) transformDepth = -1;
                if (depth == transformsDepth) transformsDepth = -1;
                if (depth == refDepth)
                {
                    if (!string.IsNullOrEmpty(curRefUri) && !string.IsNullOrEmpty(curDigestAlg) && !string.IsNullOrEmpty(curDigestVal))
                    {
                        refs.Add((new EbMs3NonRepudiationReference(
                            curRefUri,
                            curDigestAlg,
                            curDigestVal,
                            curTransforms.Count > 0 ? curTransforms : null,
                            curPrefixList), curHasInclusive));
                    }
                    refDepth = -1;
                }
                if (depth == c14nMethodDepth) c14nMethodDepth = -1;
                if (depth == signedInfoDepth) signedInfoDepth = -1;
                if (depth == x509DataDepth) x509DataDepth = -1;
                if (depth == keyInfoDepth) keyInfoDepth = -1;
                if (depth == sigDepth) sigDepth = -1;
                if (nsResolver.CurrentDepth > 0) nsResolver.PopScope();
                if (elemStack.Count > 0) elemStack.RemoveAt(elemStack.Count - 1);
            }

            hasToken = reader.Read();
        }

        if (signedInfoCount != 1 || foundC14n is null || foundSigAlg is null || foundSigVal is null)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MALFORMED_RECEIPT_SIGNATURE");

        c14nUri = foundC14n;
        hasC14nInclusive = c14nInclusiveCount > 0;
        c14nPrefixList = foundC14nPrefixList;
        sigAlgUri = foundSigAlg;
        signatureValue = DecodeStrictBase64(foundSigVal, "AS4_INVALID_SIGNATURE_BASE64");
        certDer = foundCert is null ? null : DecodeStrictBase64(foundCert, "AS4_INVALID_CERT_BASE64");
    }

    private static bool MatchesSecurityParent(List<(string Ns, string Local)> elemStack) =>
        elemStack.Count == 3 &&
        string.Equals(elemStack[0].Ns, As4Namespaces.Soap12, StringComparison.Ordinal) &&
        string.Equals(elemStack[0].Local, "Envelope", StringComparison.Ordinal) &&
        string.Equals(elemStack[1].Ns, As4Namespaces.Soap12, StringComparison.Ordinal) &&
        string.Equals(elemStack[1].Local, "Header", StringComparison.Ordinal) &&
        string.Equals(elemStack[2].Ns, As4Namespaces.Wsse, StringComparison.Ordinal) &&
        string.Equals(elemStack[2].Local, "Security", StringComparison.Ordinal);

    private static string DecodeKnownNamespace(ReadOnlySpan<byte> nsUtf8)
    {
        if (nsUtf8.IsEmpty) return string.Empty;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2003/05/soap-envelope"u8)) return As4Namespaces.Soap12;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8)) return As4Namespaces.Wsse;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#"u8)) return As4Namespaces.XmlDsig;
        if (nsUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8)) return ExcC14nNs;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"u8)) return As4Namespaces.EbMs3;
        if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8)) return As4Namespaces.Wsu;
        return Encoding.UTF8.GetString(nsUtf8);
    }

    private static string ReadValueString(ref Utf8XmlReader reader)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
            return Encoding.UTF8.GetString(reader.ValueSpan);

        int len = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
        if (len == 0)
            return string.Empty;
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            if (!reader.TryCopyValueTo(rented, out int written))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_VALUE_COPY_FAILED");
            return Encoding.UTF8.GetString(rented.AsSpan(0, written));
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }
}
