using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.As4;

/// <summary>
/// Signs and verifies AS4 NRR receipt SOAP 1.2 envelopes whose <c>eb:Messaging/eb:SignalMessage/eb:Receipt</c>
/// contains spec-mandated <c>ebbp:MessagePartNRInformation/ds:Reference</c> elements (which sit outside
/// <c>ds:SignedInfo</c> and therefore cannot use <c>XmlSecurityPreflight</c>'s strict non-receipt rule).
/// Uses <see cref="Utf8Canonicalizer"/>, <see cref="Utf8XmlWriter"/>, <see cref="IXmlSignerTrustPolicy"/>,
/// and BCL cryptography exclusively.
/// </summary>
internal static class As4ReceiptSignatureHelper
{
    internal static byte[] SignReceiptEnvelope(
        byte[] soapEnvelopeUtf8,
        string messagingWsuId,
        string bodyWsuId,
        string? timestampWsuId,
        As4PMode pMode,
        XmlSigningCredentials credentials,
        IXmlCustomSignatureProvider? customProvider)
    {
        As4Limits limits = pMode.Limits;
        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        XmlSignatureProfile profile = pMode.SecurityProfile.SignatureProfile;

        string sigAlgUri = XmlSecurityAlgorithmUris.GetUri(pMode.SignatureAlgorithm);
        if (!profile.IsSignatureAlgorithmAllowed(sigAlgUri, out XmlSignatureAlgorithm sigAlg))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_RECEIPT_SIG_ALG_DISALLOWED");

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

        var refs = new List<(string Uri, string DigestB64)>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            byte[] digest = Utf8Canonicalizer.ComputeDigest(
                soapEnvelopeUtf8,
                pMode.DigestAlgorithm,
                new XmlCanonicalizationOptions
                {
                    Algorithm = pMode.CanonicalizationAlgorithm,
                    TargetSelector = targets[i].Selector,
                    Limits = xmlLimits,
                });
            refs.Add(("#" + targets[i].WsuId, Convert.ToBase64String(digest)));
        }

        byte[] signedInfoUtf8 = BuildSignedInfoUtf8(c14nAlgUri, sigAlgUri, digestAlgUri, refs, limits);
        byte[] canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            signedInfoUtf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = pMode.CanonicalizationAlgorithm,
                Limits = xmlLimits,
            });

        byte[] sigBytes = SignBytes(canonicalSignedInfo, sigAlg, credentials, profile, customProvider);

        byte[] sigXml = BuildSignatureElementUtf8(signedInfoUtf8, sigBytes, credentials.Certificate, limits);
        return SpliceIntoSecurity(soapEnvelopeUtf8, sigXml);
    }

    internal static (XmlVerifiedSigner Signer, List<EbMs3NonRepudiationReference> VerifiedRefs) VerifyReceiptEnvelope(
        byte[] soapEnvelopeUtf8,
        As4SoapEnvelopeInfo envInfo,
        As4PMode pMode,
        IXmlSignerTrustPolicy trustPolicy,
        IXmlCustomSignatureProvider? customProvider)
    {
        As4Limits limits = pMode.Limits;
        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        XmlSignatureProfile profile = pMode.SecurityProfile.SignatureProfile;

        if (string.IsNullOrEmpty(envInfo.MessagingWsuId) || string.IsNullOrEmpty(envInfo.BodyWsuId))
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_SIGNED_TARGET_WSU_ID");

        ExtractSignatureParts(
            soapEnvelopeUtf8,
            limits,
            out byte[] signedInfoXml,
            out string c14nUri,
            out string sigAlgUri,
            out byte[] signatureValue,
            out byte[]? certDer,
            out List<EbMs3NonRepudiationReference> declaredRefs);

        if (As4SecurityProfile.IsPermanentlyBannedUri(c14nUri) || As4SecurityProfile.IsPermanentlyBannedUri(sigAlgUri))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_ALGORITHM_URI");

        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_C14N");

        if (!profile.IsSignatureAlgorithmAllowed(sigAlgUri, out XmlSignatureAlgorithm sigAlg))
            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_SIG_ALG");

        if (sigAlg == XmlSignatureAlgorithm.Ed25519 && (customProvider is null || !customProvider.Supports(sigAlg)))
            throw As4Exception.Create(As4FailureKind.UnsupportedProvider, "AS4_UNSUPPORTED_PROVIDER_SIGNATURE");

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

        byte[] canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            signedInfoXml,
            new XmlCanonicalizationOptions
            {
                Algorithm = c14nAlg,
                Limits = xmlLimits,
            });

        XmlVerifiedSigner? verifiedSigner = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 candidate = candidates[i];
            if (candidate is null) continue;
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(candidate, sigAlg, profile.MinimumRsaKeySizeBits);
            if (!decision.IsTrusted || decision.Signer is null)
                continue;

            if (VerifyBytes(canonicalSignedInfo, signatureValue, sigAlg, candidate, profile.MinimumRsaKeySizeBits, customProvider))
            {
                verifiedSigner = decision.Signer;
                break;
            }
        }

        if (verifiedSigner is null)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_SIGNATURE_INVALID");

        // Verify every referenced target digest strictly before returning.
        var seen = new Dictionary<string, bool>(declaredRefs.Count, StringComparer.Ordinal);
        for (int i = 0; i < declaredRefs.Count; i++)
        {
            EbMs3NonRepudiationReference r = declaredRefs[i];
            if (!seen.TryAdd(r.Uri, true) || !expectedSelectors.TryGetValue(r.Uri, out XmlTargetSelector? selector))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_UNEXPECTED_REFERENCE_URI");

            if (!profile.IsDigestAlgorithmAllowed(r.DigestMethodAlgorithm, out XmlDigestAlgorithm dAlg))
                throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_DIGEST_ALG");

            byte[] expectedDigest = Convert.FromBase64String(r.DigestValueBase64);
            byte[] actualDigest = Utf8Canonicalizer.ComputeDigest(
                soapEnvelopeUtf8,
                dAlg,
                new XmlCanonicalizationOptions
                {
                    Algorithm = c14nAlg,
                    TargetSelector = selector,
                    Limits = xmlLimits,
                });

            if (expectedDigest.Length != actualDigest.Length || !CryptographicOperations.FixedTimeEquals(expectedDigest, actualDigest))
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_REFERENCE_DIGEST_MISMATCH");
        }

        return (verifiedSigner, declaredRefs);
    }

    private static byte[] BuildSignedInfoUtf8(
        string c14nUri,
        string sigAlgUri,
        string digestAlgUri,
        List<(string Uri, string DigestB64)> refs,
        As4Limits limits)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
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
        var tailBuf = new ArrayBufferWriter<byte>(1024);
        var opts = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = limits.MaxEnvelopeBytes,
        };
        using (var w = new Utf8XmlWriter(tailBuf, opts))
        {
            w.StartElement("ds:Signature");
            w.Attribute("xmlns:ds", As4Namespaces.XmlDsig);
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

        ReadOnlySpan<byte> tailSpan = tailBuf.WrittenSpan;
        int insertAt = tailSpan.IndexOf("<ds:SignatureValue>"u8);
        byte[] result = new byte[tailSpan.Length + signedInfoUtf8.Length];
        tailSpan[..insertAt].CopyTo(result);
        signedInfoUtf8.CopyTo(result.AsSpan(insertAt));
        tailSpan[insertAt..].CopyTo(result.AsSpan(insertAt + signedInfoUtf8.Length));
        return result;
    }

    private static byte[] SpliceIntoSecurity(byte[] envelope, byte[] signatureXml)
    {
        ReadOnlySpan<byte> span = envelope;
        int closeIdx = span.IndexOf("</wsse:Security>"u8);
        if (closeIdx < 0)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_SECURITY_HEADER_MISSING");

        byte[] result = new byte[envelope.Length + signatureXml.Length];
        span[..closeIdx].CopyTo(result);
        signatureXml.CopyTo(result.AsSpan(closeIdx));
        span[closeIdx..].CopyTo(result.AsSpan(closeIdx + signatureXml.Length));
        return result;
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
            return effective.Sign(data, alg, creds);
        }

        HashAlgorithmName hash = alg switch
        {
            XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.EcdsaSha256 => HashAlgorithmName.SHA256,
            XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.EcdsaSha384 => HashAlgorithmName.SHA384,
            _ => HashAlgorithmName.SHA512,
        };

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

        if (alg is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
        {
            using ECDsa? ec = cert.GetECDsaPublicKey();
            return ec is not null && ec.VerifyData(data, sig, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        using RSA? rsa = cert.GetRSAPublicKey();
        if (rsa is null || rsa.KeySize < minRsaBits)
            return false;
        RSASignaturePadding padding = alg is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512
            ? RSASignaturePadding.Pss
            : RSASignaturePadding.Pkcs1;
        return rsa.VerifyData(data, sig, hash, padding);
    }

    private static void ExtractSignatureParts(
        ReadOnlySpan<byte> envelope,
        As4Limits limits,
        out byte[] signedInfoXml,
        out string c14nUri,
        out string sigAlgUri,
        out byte[] signatureValue,
        out byte[]? certDer,
        out List<EbMs3NonRepudiationReference> refs)
    {
        var reader = new Utf8XmlReader(envelope, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            SkipComments = false,
            SkipWhitespace = true,
        }));

        int depth = 0;
        int sigDepth = -1;
        int signedInfoDepth = -1;
        int signedInfoStart = -1;
        int signedInfoEnd = -1;
        int refDepth = -1;
        int textMode = 0; // 1 = SigVal, 2 = Cert, 3 = DigestVal
        var textBuf = new StringBuilder();
        var nsScopes = new List<Dictionary<string, string>>();
        string? foundC14n = null;
        string? foundSigAlg = null;
        string? foundSigVal = null;
        string? foundCert = null;
        string? curRefUri = null;
        string? curDigestAlg = null;
        string? curDigestVal = null;
        var curTransforms = new List<string>();
        refs = [];

        bool hasToken = reader.Read();
        while (hasToken)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int startOff = checked((int)reader.TokenStartIndex);
                depth++;
                string pfx = reader.PrefixSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(reader.PrefixSpan);
                string local = Encoding.UTF8.GetString(reader.LocalNameSpan);
                var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                string? algAttr = null;
                string? uriAttr = null;

                hasToken = reader.Read();
                while (hasToken && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.PrefixSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(reader.PrefixSpan);
                    string al = Encoding.UTF8.GetString(reader.LocalNameSpan);
                    string av = Encoding.UTF8.GetString(reader.ValueSpan);
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        scope[string.Empty] = av;
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        scope[al] = av;
                    else if (ap.Length == 0 && string.Equals(al, "Algorithm", StringComparison.Ordinal))
                        algAttr = av;
                    else if (ap.Length == 0 && string.Equals(al, "URI", StringComparison.Ordinal))
                        uriAttr = av;
                    hasToken = reader.Read();
                }

                nsScopes.Add(scope);
                string ns = ResolveNs(nsScopes, pfx);

                if (sigDepth < 0 && depth == 4 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "Signature", StringComparison.Ordinal))
                {
                    sigDepth = depth;
                }
                else if (sigDepth == 4 && depth == 5 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "SignedInfo", StringComparison.Ordinal))
                    {
                        signedInfoDepth = depth;
                        signedInfoStart = startOff;
                    }
                    else if (string.Equals(local, "SignatureValue", StringComparison.Ordinal))
                    {
                        textMode = 1;
                        textBuf.Clear();
                    }
                }
                else if (signedInfoDepth == 5 && depth == 6 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "CanonicalizationMethod", StringComparison.Ordinal))
                        foundC14n = algAttr;
                    else if (string.Equals(local, "SignatureMethod", StringComparison.Ordinal))
                        foundSigAlg = algAttr;
                    else if (string.Equals(local, "Reference", StringComparison.Ordinal))
                    {
                        refDepth = depth;
                        curRefUri = uriAttr;
                        curDigestAlg = null;
                        curDigestVal = null;
                        curTransforms = [];
                    }
                }
                else if (refDepth == 6 && depth == 7 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                        curDigestAlg = algAttr;
                    else if (string.Equals(local, "DigestValue", StringComparison.Ordinal))
                    {
                        textMode = 3;
                        textBuf.Clear();
                    }
                }
                else if (refDepth == 6 && depth == 8 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "Transform", StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(algAttr))
                        curTransforms.Add(algAttr);
                }
                else if (sigDepth == 4 && depth == 7 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "X509Certificate", StringComparison.Ordinal))
                {
                    textMode = 2;
                    textBuf.Clear();
                }
                continue;
            }

            if (textMode != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                textBuf.Append(Encoding.UTF8.GetString(reader.ValueSpan));
            else if (reader.TokenType == XmlTokenType.EndElement)
            {
                if (textMode == 1) { foundSigVal = textBuf.ToString().Trim(); textMode = 0; }
                else if (textMode == 2) { foundCert = textBuf.ToString().Trim(); textMode = 0; }
                else if (textMode == 3) { curDigestVal = textBuf.ToString().Trim(); textMode = 0; }

                if (depth == refDepth)
                {
                    if (!string.IsNullOrEmpty(curRefUri) && !string.IsNullOrEmpty(curDigestAlg) && !string.IsNullOrEmpty(curDigestVal))
                    {
                        refs.Add(new EbMs3NonRepudiationReference(
                            curRefUri,
                            curDigestAlg,
                            curDigestVal,
                            curTransforms.Count > 0 ? curTransforms : null));
                    }
                    refDepth = -1;
                }
                if (depth == signedInfoDepth)
                {
                    signedInfoEnd = checked((int)reader.BytesConsumed);
                    signedInfoDepth = -1;
                }
                if (depth == sigDepth) sigDepth = -1;
                if (nsScopes.Count > 0) nsScopes.RemoveAt(nsScopes.Count - 1);
                depth--;
            }

            hasToken = reader.Read();
        }

        if (signedInfoStart < 0 || signedInfoEnd <= signedInfoStart || foundC14n is null || foundSigAlg is null || foundSigVal is null)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MALFORMED_RECEIPT_SIGNATURE");

        signedInfoXml = envelope.Slice(signedInfoStart, signedInfoEnd - signedInfoStart).ToArray();
        c14nUri = foundC14n;
        sigAlgUri = foundSigAlg;
        signatureValue = Convert.FromBase64String(foundSigVal);
        certDer = foundCert is null ? null : Convert.FromBase64String(foundCert);
    }

    private static string ResolveNs(List<Dictionary<string, string>> scopes, string prefix)
    {
        for (int i = scopes.Count - 1; i >= 0; i--)
        {
            if (scopes[i].TryGetValue(prefix, out string? uri))
                return uri;
        }
        return string.Empty;
    }
}
