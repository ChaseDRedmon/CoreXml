using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.Dom;
using StxDomDocument = System.Text.Xml.Dom.XmlDocument;

namespace System.Text.Xml.Cryptography.XAdES;

/// <summary>
/// Offline-only, zero-network ETSI EN 319 132-1 V1.3.1 XAdES Baseline verifier supporting
/// <see cref="XadesLevel.BaselineB"/>, <see cref="XadesLevel.BaselineT"/>,
/// <see cref="XadesLevel.BaselineLT"/>, and <see cref="XadesLevel.BaselineLTA"/>
/// across <see cref="XadesPackaging.Enveloped"/>, <see cref="XadesPackaging.Detached"/>,
/// and <see cref="XadesPackaging.Enveloping"/> modes.
/// </summary>
public static class XadesVerifier
{
    /// <summary>
    /// Verifies an enveloped or enveloping XAdES signature offline with zero network calls.
    /// For detached signatures, use <see cref="VerifyDetached"/>.
    /// </summary>
    public static XadesVerificationResult Verify(
        ReadOnlySpan<byte> signedXmlUtf8,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        XadesVerificationOptions effective = options ?? XadesVerificationOptions.Default;
        if (effective.ExpectedPackaging == XadesPackaging.Detached)
            throw new ArgumentException("Use VerifyDetached for detached XAdES signatures.", nameof(options));

        return VerifyCore(signedXmlUtf8, detachedPayload: null, trustPolicy, effective, cancellationToken);
    }

    /// <summary>
    /// Verifies a detached XAdES signature against caller-supplied detached content offline with zero network calls.
    /// </summary>
    public static XadesVerificationResult VerifyDetached(
        ReadOnlySpan<byte> detachedSignatureXmlUtf8,
        string referenceUri,
        ReadOnlyMemory<byte> content,
        XmlDetachedContentKind contentKind,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceUri);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        if (content.IsEmpty)
            throw new ArgumentException("Detached content cannot be empty.", nameof(content));

        XadesVerificationOptions effective = options ?? XadesVerificationOptions.Default;
        if (effective.ExpectedPackaging is not null && effective.ExpectedPackaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.ExpectedPackaging conflicts with VerifyDetached.", nameof(options));

        var detached = new XadesDetachedPayload(referenceUri, content, contentKind);
        return VerifyCore(detachedSignatureXmlUtf8, detached, trustPolicy, effective, cancellationToken);
    }

    private static XadesVerificationResult VerifyCore(
        ReadOnlySpan<byte> signedXmlUtf8,
        XadesDetachedPayload? detachedPayload,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        XadesLimits limits = options.Limits;

        // 1. Parse bounded XML via System.Text.Xml.Dom.XmlDocument (DTDs rejected by Utf8XmlReader).
        using StxDomDocument doc = XadesXmlHelpers.ParseDocumentBounded(signedXmlUtf8, limits);

        // 2. Reject ANY duplicate ID attributes across the entire document (anti-XSW).
        _ = XadesXmlHelpers.CollectAndValidateAllIds(doc, limits);

        // 3. Reject legacy xades:SigningCertificate (v1) anywhere in the document!
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "SigningCertificate", XadesConstants.Xades132Namespace) > 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_LEGACY_SIGNING_CERT_REJECTED", "Legacy xades:SigningCertificate (v1) is permanently rejected; use SigningCertificateV2.");

        // 4. Reject ds:RetrievalMethod anywhere in the document!
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "RetrievalMethod", XadesConstants.XmlDsigNamespace) > 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_RETRIEVAL_METHOD_REJECTED", "ds:RetrievalMethod is permanently rejected.");

        // 5. Ensure exactly one ds:Signature element and resolve packaging strictly.
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "Signature", XadesConstants.XmlDsigNamespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_SIGNATURE_COUNT_INVALID", "Document must contain exactly one ds:Signature element.");

        XmlElementView sigElem;
        XadesPackaging packaging;
        if (doc.RootElement.LocalNameEquals("Signature") && doc.RootElement.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
        {
            sigElem = doc.RootElement;
            packaging = detachedPayload is not null ? XadesPackaging.Detached : XadesPackaging.Enveloping;
        }
        else
        {
            if (detachedPayload is not null)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_PACKAGING_MISMATCH", "Detached XAdES signature root element must be ds:Signature.");
            sigElem = XadesXmlHelpers.FindDirectChild(doc.RootElement, "Signature", XadesConstants.XmlDsigNamespace)
                ?? throw new XmlSecurityException(XmlSecurityFailureKind.TargetNotFound, "STX_XADES_SIGNATURE_NOT_DIRECT_CHILD", "Enveloped ds:Signature must be a direct child of the document root element.");
            packaging = XadesPackaging.Enveloped;
        }

        if (options.ExpectedPackaging is { } expectedPkg && expectedPkg != packaging)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_PACKAGING_MISMATCH", "Signature packaging mode does not match expected packaging.");

        string? sigId = sigElem.GetAttribute("Id");
        if (string.IsNullOrEmpty(sigId) || !XmlName.IsValidNCName(sigId))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_SIGNATURE_ID", "ds:Signature must have a valid NCName Id attribute.");

        // 6. Validate direct children of ds:Signature (no duplicates, no unexpected elements).
        XmlElementView? signedInfo = null;
        XmlElementView? sigValue = null;
        XmlElementView? keyInfo = null;
        var objectElems = new List<XmlElementView>(4);
        foreach (XmlElementView child in sigElem.EnumerateElements())
        {
            if (!child.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNEXPECTED_DS_CHILD", "Unexpected non-XMLDSig child inside ds:Signature.");

            if (child.LocalNameEquals("SignedInfo"))
            {
                if (signedInfo is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_DUPLICATE_SIGNED_INFO", "Duplicate ds:SignedInfo element.");
                signedInfo = child;
            }
            else if (child.LocalNameEquals("SignatureValue"))
            {
                if (sigValue is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_DUPLICATE_SIGNATURE_VALUE", "Duplicate ds:SignatureValue element.");
                sigValue = child;
            }
            else if (child.LocalNameEquals("KeyInfo"))
            {
                if (keyInfo is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_DUPLICATE_KEY_INFO", "Duplicate ds:KeyInfo element.");
                keyInfo = child;
            }
            else if (child.LocalNameEquals("Object"))
            {
                if (objectElems.Count >= limits.MaxObjects)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_OBJECTS", "ds:Signature exceeds configured maximum ds:Object count.");
                objectElems.Add(child);
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNEXPECTED_DS_CHILD", "Unexpected child element inside ds:Signature.");
            }
        }

        if (signedInfo is null || sigValue is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_CORE_ELEMENTS", "ds:Signature is missing ds:SignedInfo or ds:SignatureValue.");

        string? sigValId = sigValue.Value.GetAttribute("Id");

        // 7. Strict XSW check: exactly ONE xades:QualifyingProperties and xades:SignedProperties in the entire document,
        //    and BOTH MUST reside directly under this ds:Signature's own ds:Object.
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "QualifyingProperties", XadesConstants.Xades132Namespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_QP_COUNT_INVALID", "Document must contain exactly one xades:QualifyingProperties element.");
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "SignedProperties", XadesConstants.Xades132Namespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_SP_COUNT_INVALID", "Document must contain exactly one xades:SignedProperties element.");

        XmlElementView? qpElem = null;
        XmlElementView? qpObjectElem = null;
        for (int i = 0; i < objectElems.Count; i++)
        {
            XmlElementView? candidate = XadesXmlHelpers.FindDirectChild(objectElems[i], "QualifyingProperties", XadesConstants.Xades132Namespace);
            if (candidate is not null)
            {
                if (qpElem is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_QP_COUNT_INVALID", "Multiple QualifyingProperties inside ds:Object.");
                qpElem = candidate;
                qpObjectElem = objectElems[i];
            }
        }

        if (qpElem is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_XSW_SP_OUTSIDE_OBJECT", "xades:QualifyingProperties must be a direct child of the signing ds:Signature's own ds:Object.");

        string? qpTarget = qpElem.Value.GetAttribute("Target");
        if (!string.Equals(qpTarget, "#" + sigId, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TARGET_BINDING_MISMATCH", "xades:QualifyingProperties/@Target does not match ds:Signature/@Id.");

        XmlElementView signedPropsElem = XadesXmlHelpers.FindDirectChild(qpElem.Value, "SignedProperties", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_XSW_SP_OUTSIDE_OBJECT", "xades:SignedProperties must be a direct child of xades:QualifyingProperties.");

        string? signedPropsId = signedPropsElem.GetAttribute("Id");
        if (string.IsNullOrEmpty(signedPropsId) || !XmlName.IsValidNCName(signedPropsId))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_SP_ID", "xades:SignedProperties must have a valid NCName Id attribute.");

        // 8. Parse and validate ds:SignedInfo algorithms and references.
        XmlElementView c14nElem = XadesXmlHelpers.FindDirectChild(signedInfo.Value, "CanonicalizationMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_C14N", "Missing ds:CanonicalizationMethod.");
        string? c14nUri = c14nElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg) ||
            !Contains(options.AllowedCanonicalizationAlgorithms, c14nAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_C14N", "SignedInfo canonicalization algorithm is disallowed.");
        }

        XmlElementView sigMethodElem = XadesXmlHelpers.FindDirectChild(signedInfo.Value, "SignatureMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_SIG_METHOD", "Missing ds:SignatureMethod.");
        string? sigMethodUri = sigMethodElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(sigMethodUri, out XmlSignatureAlgorithm sigAlg) ||
            !Contains(options.AllowedSignatureAlgorithms, sigAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_SIG_ALG", "Signature algorithm is disallowed.");
        }

        var refs = new List<ParsedReference>(4);
        int c14nMethodCount = 0;
        int sigMethodCount = 0;
        foreach (XmlElementView siChild in signedInfo.Value.EnumerateElements())
        {
            if (!siChild.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNEXPECTED_SIGNED_INFO_CHILD", "Unexpected non-XMLDSig child inside ds:SignedInfo.");

            if (siChild.LocalNameEquals("CanonicalizationMethod"))
            {
                c14nMethodCount++;
                if (c14nMethodCount > 1)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_DUPLICATE_C14N", "Duplicate ds:CanonicalizationMethod element.");
            }
            else if (siChild.LocalNameEquals("SignatureMethod"))
            {
                sigMethodCount++;
                if (sigMethodCount > 1)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_DUPLICATE_SIGNATURE_METHOD", "Duplicate ds:SignatureMethod element.");
            }
            else if (siChild.LocalNameEquals("Reference"))
            {
                if (refs.Count >= limits.MaxReferences)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_REFERENCES", "Too many ds:Reference elements.");
                refs.Add(ParseReference(siChild, options, limits));
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNEXPECTED_SIGNED_INFO_CHILD", "Unexpected child element inside ds:SignedInfo.");
            }
        }

        if (refs.Count != 2)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_REFERENCE_COUNT_MISMATCH", "XAdES Baseline requires exactly two ds:Reference elements (target and SignedProperties).");

        // Identify SignedProperties reference vs target reference.
        ParsedReference? spRef = null;
        ParsedReference? targetRef = null;
        for (int i = 0; i < refs.Count; i++)
        {
            if (string.Equals(refs[i].Type, XadesConstants.SignedPropertiesReferenceType, StringComparison.Ordinal))
            {
                if (spRef is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_MULTIPLE_SP_REFS", "Multiple SignedProperties references found.");
                spRef = refs[i];
            }
            else if (targetRef is null)
            {
                targetRef = refs[i];
            }
        }

        if (spRef is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_MISSING_SP_REFERENCE", "Missing ds:Reference with Type=\"http://uri.etsi.org/01903#SignedProperties\".");
        if (targetRef is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_MISSING_TARGET_REFERENCE", "Missing target data ds:Reference.");

        if (!string.Equals(spRef.Uri, "#" + signedPropsId, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_SP_REF_URI_MISMATCH", "SignedProperties reference URI does not match xades:SignedProperties/@Id.");

        // 9. Resolve and evaluate untrusted KeyInfo hint against caller trust policy BEFORE signature crypto.
        XmlSignerHint hint = ExtractSignerHint(keyInfo, limits);
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(hint);
        if (candidates is null || candidates.Count == 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "STX_XADES_NO_TRUSTED_SIGNER", "No trusted signer candidate certificates resolved.");

        var trustedCandidates = new List<(X509Certificate2 Cert, XmlTrustDecision Decision)>(candidates.Count);
        string lastTrustCode = "STX_XADES_UNTRUSTED_SIGNER";
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 cand = candidates[i];
            if (cand is null) continue;
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(cand, sigAlg, options.MinimumRsaKeySizeBits);
            if (decision.IsTrusted && decision.Signer is not null)
                trustedCandidates.Add((cand, decision));
            else
                lastTrustCode = decision.DiagnosticCode;
        }
        if (trustedCandidates.Count == 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode, "Signer certificate was rejected by trust policy.");

        // 10. Canonicalize ds:SignedInfo and verify ds:SignatureValue.
        XmlExpandedName[] sigPath = packaging == XadesPackaging.Enveloped
            ? [new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri), XadesXmlHelpers.DsSignatureName]
            : [XadesXmlHelpers.DsSignatureName];

        byte[] canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            signedXmlUtf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = c14nAlg,
                TargetSelector = XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignedInfoName, sigPath),
                Limits = limits.ToXmlSecurityLimits(),
            },
            cancellationToken);

        byte[] sigBytes = XadesXmlHelpers.DecodeBase64Bounded(sigValue.Value.GetInnerText(), limits.MaxDecodedBase64Bytes, "STX_XADES_LIMIT_BASE64");
        X509Certificate2? verifiedCert = null;
        XmlVerifiedSigner? verifiedSigner = null;
        for (int i = 0; i < trustedCandidates.Count; i++)
        {
            if (VerifyXmlDsig(canonicalSignedInfo, sigBytes, sigAlg, trustedCandidates[i].Cert, options.MinimumRsaKeySizeBits))
            {
                verifiedCert = trustedCandidates[i].Cert;
                verifiedSigner = trustedCandidates[i].Decision.Signer!;
                break;
            }
        }
        if (verifiedCert is null || verifiedSigner is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_SIGNATURE_INVALID", "XMLDSig SignatureValue verification failed.");

        // 11. Verify SigningCertificateV2 (CertDigest + IssuerSerialV2) strictly matches verified signer cert.
        XmlElementView signedSigProps = XadesXmlHelpers.FindDirectChild(signedPropsElem, "SignedSignatureProperties", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_SIGNED_SIG_PROPS", "Missing xades:SignedSignatureProperties.");

        VerifySigningCertificateV2(signedSigProps, verifiedCert, options, limits);

        // Parse optional claimed SigningTime (NOT TSA-verified!).
        DateTimeOffset? claimedSigningTime = null;
        if (XadesXmlHelpers.FindDirectChild(signedSigProps, "SigningTime", XadesConstants.Xades132Namespace) is { } stElem)
        {
            if (DateTimeOffset.TryParse(stElem.GetInnerText().Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedSt))
                claimedSigningTime = parsedSt;
        }

        // 12. Verify SignedProperties digest.
        XmlCanonicalizationAlgorithm spC14nAlg = ResolveSingleC14nTransform(spRef.Transforms, c14nAlg, options.AllowedCanonicalizationAlgorithms);
        XmlExpandedName[] spAncestors = [.. sigPath, XadesXmlHelpers.DsObjectName, XadesXmlHelpers.XadesQualifyingPropertiesName];
        byte[] actualSpDigest = XadesXmlHelpers.ComputeCanonicalDigest(
            signedXmlUtf8,
            spRef.DigestAlgorithm,
            spC14nAlg,
            XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.XadesSignedPropertiesName, XmlIdAttributeRule.Id, spAncestors),
            excludeEnvelopedSignature: false,
            limits);
        if (!CryptographicOperations.FixedTimeEquals(actualSpDigest, spRef.DigestBytes))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_SP_DIGEST_MISMATCH", "xades:SignedProperties digest mismatch.");

        // 13. Verify target reference digest according to packaging mode.
        XmlCanonicalizationAlgorithm targetC14nAlg = c14nAlg;
        string? envelopingObjectId = null;
        VerifyTargetReference(
            signedXmlUtf8,
            doc,
            packaging,
            targetRef,
            objectElems,
            qpObjectElem!.Value,
            detachedPayload,
            sigPath,
            c14nAlg,
            options,
            limits,
            out targetC14nAlg,
            out envelopingObjectId);

        // 14. Validate any UnsignedProperties (ALWAYS validate if present — never ignore forged timestamps/revocation!).
        XadesLevel verifiedLevel = XadesLevel.BaselineB;
        var verifiedSigTimestamps = new List<XadesTimestampInfo>();
        var verifiedArchiveTimestamps = new List<XadesTimestampInfo>();
        var sigTsIndices = new List<int>();
        var certValueIndices = new List<int>();
        var coveringRevIndices = new List<int>();
        var archiveTsIndices = new List<int>();
        int certValueCount = 0;
        int crlValueCount = 0;
        int ocspValueCount = 0;
        int totalRevocationEntries = 0;
        bool allRevocationSigsVerified = true;
        bool revocationCoversSigner = false;

        // Reject duplicate UnsignedProperties / UnsignedSignatureProperties siblings (anti-XSW / ambiguity).
        XmlElementView? unsignedProps = null;
        foreach (XmlElementView qpChild in qpElem.Value.EnumerateElements())
        {
            if (qpChild.NamespaceUriEquals(XadesConstants.Xades132Namespace) && qpChild.LocalNameEquals("UnsignedProperties"))
            {
                if (unsignedProps is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_DUPLICATE_UNSIGNED_PROPS", "Multiple xades:UnsignedProperties elements found.");
                unsignedProps = qpChild;
            }
        }

        XmlElementView? unsignedSigProps = null;
        if (unsignedProps is { } up)
        {
            foreach (XmlElementView upChild in up.EnumerateElements())
            {
                if (upChild.NamespaceUriEquals(XadesConstants.Xades132Namespace) && upChild.LocalNameEquals("UnsignedSignatureProperties"))
                {
                    if (unsignedSigProps is not null)
                        throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "STX_XADES_DUPLICATE_UNSIGNED_SIG_PROPS", "Multiple xades:UnsignedSignatureProperties elements found.");
                    unsignedSigProps = upChild;
                }
            }
        }

        if (unsignedSigProps is { } usp)
        {
            int childIndex = 0;
            foreach (XmlElementView child in usp.EnumerateElements())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (child.NamespaceUriEquals(XadesConstants.Xades132Namespace) && child.LocalNameEquals("SignatureTimeStamp"))
                {
                    if (verifiedSigTimestamps.Count >= limits.MaxTimestampCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_TIMESTAMPS", "Too many SignatureTimeStamp elements.");

                    XmlCanonicalizationAlgorithm tsC14n = ReadOptionalC14nMethod(child, c14nAlg, options.AllowedCanonicalizationAlgorithms);
                    byte[] tokenDer = ReadEncapsulatedTimeStamp(child, limits);
                    XadesTimestampInfo unverified = XadesTimestampCodec.ParseTimestampToken(tokenDer, limits);
                    if (!Contains(options.AllowedDigestAlgorithms, unverified.DigestAlgorithm))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_TST_DIGEST_DISALLOWED", "SignatureTimeStamp uses a disallowed digest algorithm.");

                    byte[] expectedImprint = XadesXmlHelpers.ComputeCanonicalDigest(
                        signedXmlUtf8,
                        unverified.DigestAlgorithm,
                        tsC14n,
                        XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignatureValueName, sigPath),
                        excludeEnvelopedSignature: false,
                        limits);

                    XadesTimestampInfo verified = XadesTimestampCodec.ParseAndValidateTimestampToken(
                        tokenDer,
                        expectedImprint,
                        options.AllowedDigestAlgorithms,
                        limits,
                        options.TimestampTrustPolicy,
                        options.TimestampTrustValidator,
                        options.MinimumRsaKeySizeBits,
                        options.EvaluationTimeUtc);
                    verifiedSigTimestamps.Add(verified);
                    sigTsIndices.Add(childIndex);
                }
                else if (child.NamespaceUriEquals(XadesConstants.Xades132Namespace) && child.LocalNameEquals("CertificateValues"))
                {
                    int localCount = 0;
                    foreach (XmlElementView certElem in child.EnumerateElements())
                    {
                        if (!certElem.NamespaceUriEquals(XadesConstants.Xades132Namespace) || !certElem.LocalNameEquals("EncapsulatedX509Certificate"))
                            continue;
                        certValueCount++;
                        localCount++;
                        if (certValueCount > limits.MaxCertificateCount)
                            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_CERTS", "Too many certificates in CertificateValues.");
                        byte[] certDer = XadesXmlHelpers.DecodeBase64Bounded(certElem.GetInnerText(), limits.MaxCertificateDerBytes, "STX_XADES_CERT_SIZE_INVALID");
                        using X509Certificate2 _ = XadesTimestampCodec.LoadCertificateBounded(certDer, limits.MaxCertificateDerBytes);
                    }
                    if (localCount > 0)
                        certValueIndices.Add(childIndex);
                }
                else if (child.NamespaceUriEquals(XadesConstants.Xades132Namespace) && child.LocalNameEquals("RevocationValues"))
                {
                    DateTimeOffset revEvalTime = options.EvaluationTimeUtc
                        ?? (verifiedSigTimestamps.Count > 0 ? verifiedSigTimestamps[0].GenTimeUtc : DateTimeOffset.UtcNow);
                    bool anyCoveringHere = false;

                    if (XadesXmlHelpers.FindDirectChild(child, "CRLValues", XadesConstants.Xades132Namespace) is { } crlVals)
                    {
                        foreach (XmlElementView crlElem in crlVals.EnumerateElements())
                        {
                            if (!crlElem.NamespaceUriEquals(XadesConstants.Xades132Namespace) || !crlElem.LocalNameEquals("EncapsulatedCRLValue"))
                                continue;
                            crlValueCount++;
                            totalRevocationEntries++;
                            if (crlValueCount > limits.MaxCrlCount)
                                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_CRLS", "Too many CRLs in CRLValues.");
                            byte[] crlDer = XadesXmlHelpers.DecodeBase64Bounded(crlElem.GetInnerText(), limits.MaxCrlDerBytes, "STX_XADES_CRL_SIZE_INVALID");
                            bool covers = XadesRevocationCodec.ValidateCrlDer(
                                crlDer,
                                verifiedCert,
                                options.AllowedDigestAlgorithms,
                                limits,
                                options.RevocationTrustPolicy,
                                options.RequireRevocationSignatures,
                                options.MinimumRsaKeySizeBits,
                                revEvalTime,
                                out bool sigVerified);
                            allRevocationSigsVerified &= sigVerified;
                            if (covers)
                            {
                                revocationCoversSigner = true;
                                anyCoveringHere = true;
                            }
                        }
                    }

                    if (XadesXmlHelpers.FindDirectChild(child, "OCSPValues", XadesConstants.Xades132Namespace) is { } ocspVals)
                    {
                        foreach (XmlElementView ocspElem in ocspVals.EnumerateElements())
                        {
                            if (!ocspElem.NamespaceUriEquals(XadesConstants.Xades132Namespace) || !ocspElem.LocalNameEquals("EncapsulatedOCSPValue"))
                                continue;
                            ocspValueCount++;
                            totalRevocationEntries++;
                            if (ocspValueCount > limits.MaxOcspCount)
                                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_OCSPS", "Too many OCSP responses in OCSPValues.");
                            byte[] ocspDer = XadesXmlHelpers.DecodeBase64Bounded(ocspElem.GetInnerText(), limits.MaxOcspDerBytes, "STX_XADES_OCSP_SIZE_INVALID");
                            bool covers = XadesRevocationCodec.ValidateOcspResponseDer(
                                ocspDer,
                                verifiedCert,
                                options.AllowedDigestAlgorithms,
                                limits,
                                options.RevocationTrustPolicy,
                                options.RequireRevocationSignatures,
                                options.MinimumRsaKeySizeBits,
                                revEvalTime,
                                out bool sigVerified);
                            allRevocationSigsVerified &= sigVerified;
                            if (covers)
                            {
                                revocationCoversSigner = true;
                                anyCoveringHere = true;
                            }
                        }
                    }

                    if (anyCoveringHere)
                        coveringRevIndices.Add(childIndex);
                }
                else if (child.NamespaceUriEquals(XadesConstants.Xades141Namespace) && child.LocalNameEquals("ArchiveTimeStamp"))
                {
                    if (verifiedArchiveTimestamps.Count >= limits.MaxTimestampCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_TIMESTAMPS", "Too many ArchiveTimeStamp elements.");

                    XmlCanonicalizationAlgorithm atsC14n = ReadOptionalC14nMethod(child, c14nAlg, options.AllowedCanonicalizationAlgorithms);
                    byte[] atsTokenDer = ReadEncapsulatedTimeStamp(child, limits);
                    XadesTimestampInfo unverifiedAts = XadesTimestampCodec.ParseTimestampToken(atsTokenDer, limits);
                    if (!Contains(options.AllowedDigestAlgorithms, unverifiedAts.DigestAlgorithm))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_TST_DIGEST_DISALLOWED", "ArchiveTimeStamp uses a disallowed digest algorithm.");

                    byte[] expectedAtsImprint = XadesXmlHelpers.ComputeArchiveTimestampImprint(
                        signedXmlUtf8,
                        sigElem,
                        packaging,
                        unverifiedAts.DigestAlgorithm,
                        atsC14n,
                        targetC14nAlg,
                        targetRef.Transforms,
                        envelopingObjectId,
                        detachedPayload,
                        usp,
                        exclusiveArchiveTimestampIndex: childIndex,
                        limits);

                    XadesTimestampInfo verifiedAts = XadesTimestampCodec.ParseAndValidateTimestampToken(
                        atsTokenDer,
                        expectedAtsImprint,
                        options.AllowedDigestAlgorithms,
                        limits,
                        options.TimestampTrustPolicy,
                        options.TimestampTrustValidator,
                        options.MinimumRsaKeySizeBits,
                        options.EvaluationTimeUtc);
                    verifiedArchiveTimestamps.Add(verifiedAts);
                    archiveTsIndices.Add(childIndex);
                }

                childIndex++;
            }
        }

        // Compute highest verified XAdES level (never promote to B-LT/B-LTA without verified, covering revocation signatures;
        // never promote to B-LTA unless SignatureTimeStamp, CertificateValues, and covering RevocationValues strictly precede the ATS).
        if (verifiedSigTimestamps.Count > 0)
        {
            verifiedLevel = XadesLevel.BaselineT;
            bool revocationQualified = certValueCount > 0
                && totalRevocationEntries > 0
                && allRevocationSigsVerified
                && revocationCoversSigner;

            if (revocationQualified)
            {
                verifiedLevel = XadesLevel.BaselineLT;
                for (int i = 0; i < archiveTsIndices.Count; i++)
                {
                    int atsIdx = archiveTsIndices[i];
                    if (HasElementBefore(sigTsIndices, atsIdx) &&
                        HasElementBefore(certValueIndices, atsIdx) &&
                        HasElementBefore(coveringRevIndices, atsIdx))
                    {
                        verifiedLevel = XadesLevel.BaselineLTA;
                        break;
                    }
                }
            }
        }

        if (verifiedLevel < options.MinimumLevel)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_LEVEL_NOT_MET", $"Signature satisfies {verifiedLevel}, below required {options.MinimumLevel}.");

        return new XadesVerificationResult(
            verifiedLevel,
            packaging,
            sigId,
            sigValId,
            signedPropsId,
            sigAlg,
            targetRef.DigestAlgorithm,
            c14nAlg,
            verifiedSigner,
            claimedSigningTime,
            verifiedSigTimestamps,
            certValueCount,
            crlValueCount,
            ocspValueCount,
            verifiedArchiveTimestamps,
            targetRef.Uri,
            [targetRef.Uri, spRef.Uri]);
    }

    private static void VerifyTargetReference(
        ReadOnlySpan<byte> signedXmlUtf8,
        StxDomDocument doc,
        XadesPackaging packaging,
        ParsedReference targetRef,
        List<XmlElementView> objectElems,
        XmlElementView qpObjectElem,
        XadesDetachedPayload? detachedPayload,
        XmlExpandedName[] sigPath,
        XmlCanonicalizationAlgorithm defaultC14n,
        XadesVerificationOptions options,
        XadesLimits limits,
        out XmlCanonicalizationAlgorithm targetC14nAlg,
        out string? envelopingObjectId)
    {
        envelopingObjectId = null;
        switch (packaging)
        {
            case XadesPackaging.Enveloped:
            {
                string? rootId = doc.RootElement.GetAttribute("Id");
                bool validUri = targetRef.Uri.Length == 0 || (!string.IsNullOrEmpty(rootId) && string.Equals(targetRef.Uri, "#" + rootId, StringComparison.Ordinal));
                if (!validUri)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TARGET_URI_MISMATCH", "Enveloped target reference URI must be empty or match root/@Id.");

                if (targetRef.Transforms.Count != 2 || targetRef.Transforms[0] != XmlTransformAlgorithm.EnvelopedSignature)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TRANSFORM_MISMATCH", "Enveloped target reference must use [EnvelopedSignature, C14N].");
                if (!XadesConstants.TryMapTransformToCanonicalization(targetRef.Transforms[1], out targetC14nAlg) ||
                    !Contains(options.AllowedCanonicalizationAlgorithms, targetC14nAlg))
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_C14N", "Enveloped target canonicalization transform is disallowed.");
                }

                var rootName = new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri);
                byte[] actualDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                    signedXmlUtf8,
                    targetRef.DigestAlgorithm,
                    targetC14nAlg,
                    XmlTargetSelector.ForWholeDocument(rootName),
                    excludeEnvelopedSignature: true,
                    limits);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_TARGET_DIGEST_MISMATCH", "Enveloped target document digest mismatch.");
                break;
            }

            case XadesPackaging.Enveloping:
            {
                if (targetRef.Uri.Length < 2 || targetRef.Uri[0] != '#')
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TARGET_URI_MISMATCH", "Enveloping target reference URI must be a same-document #ObjectId fragment.");
                string objId = targetRef.Uri[1..];
                XmlElementView? targetObj = null;
                for (int i = 0; i < objectElems.Count; i++)
                {
                    if (objectElems[i].Equals(qpObjectElem))
                        continue;
                    if (string.Equals(objectElems[i].GetAttribute("Id"), objId, StringComparison.Ordinal))
                    {
                        targetObj = objectElems[i];
                        break;
                    }
                }
                if (targetObj is null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.TargetNotFound, "STX_XADES_OBJECT_NOT_FOUND", "Enveloping target ds:Object not found.");

                envelopingObjectId = objId;
                targetC14nAlg = ResolveSingleC14nTransform(targetRef.Transforms, defaultC14n, options.AllowedCanonicalizationAlgorithms);
                byte[] actualDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                    signedXmlUtf8,
                    targetRef.DigestAlgorithm,
                    targetC14nAlg,
                    XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.DsObjectName, XmlIdAttributeRule.Id, sigPath),
                    excludeEnvelopedSignature: false,
                    limits);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_TARGET_DIGEST_MISMATCH", "Enveloping target ds:Object digest mismatch.");
                break;
            }

            case XadesPackaging.Detached:
            {
                XadesDetachedPayload dp = detachedPayload!.Value;
                if (!string.Equals(targetRef.Uri, dp.ReferenceUri, StringComparison.Ordinal))
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TARGET_URI_MISMATCH", "Detached reference URI does not match caller-supplied resource URI.");

                switch (dp.ContentKind)
                {
                    case XmlDetachedContentKind.BinaryOctets:
                        if (targetRef.Transforms.Count != 0)
                            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TRANSFORM_MISMATCH", "Detached binary reference cannot declare transforms.");
                        targetC14nAlg = defaultC14n;
                        break;
                    case XmlDetachedContentKind.Base64Text:
                        if (targetRef.Transforms.Count != 1 || targetRef.Transforms[0] != XmlTransformAlgorithm.Base64)
                            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TRANSFORM_MISMATCH", "Detached Base64 reference must declare Base64 transform.");
                        targetC14nAlg = defaultC14n;
                        break;
                    case XmlDetachedContentKind.CanonicalizedXml:
                        targetC14nAlg = ResolveSingleC14nTransform(targetRef.Transforms, defaultC14n, options.AllowedCanonicalizationAlgorithms);
                        break;
                    default:
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNSUPPORTED_DETACHED_KIND", "Unsupported detached content kind.");
                }

                byte[] actualDigest = XadesXmlHelpers.ComputeDetachedDigest(dp, targetRef.DigestAlgorithm, targetC14nAlg, limits);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_TARGET_DIGEST_MISMATCH", "Detached target digest mismatch.");
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(packaging));
        }
    }

    private static void VerifySigningCertificateV2(
        XmlElementView signedSigProps,
        X509Certificate2 verifiedCert,
        XadesVerificationOptions options,
        XadesLimits limits)
    {
        XmlElementView signingCertV2 = XadesXmlHelpers.FindDirectChild(signedSigProps, "SigningCertificateV2", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_MISSING_SIGNING_CERT_V2", "Missing mandatory xades:SigningCertificateV2.");

        XmlElementView certElem = XadesXmlHelpers.FindDirectChild(signingCertV2, "Cert", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_SIGNING_CERT_V2", "xades:SigningCertificateV2 is missing xades:Cert.");

        XmlElementView certDigestElem = XadesXmlHelpers.FindDirectChild(certElem, "CertDigest", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_CERT_DIGEST", "xades:Cert is missing xades:CertDigest.");

        XmlElementView digestMethodElem = XadesXmlHelpers.FindDirectChild(certDigestElem, "DigestMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_CERT_DIGEST", "xades:CertDigest is missing ds:DigestMethod.");

        XmlElementView digestValElem = XadesXmlHelpers.FindDirectChild(certDigestElem, "DigestValue", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_CERT_DIGEST", "xades:CertDigest is missing ds:DigestValue.");

        string? algUri = digestMethodElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(algUri, out XmlDigestAlgorithm certDigestAlg) ||
            !Contains(options.AllowedDigestAlgorithms, certDigestAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_CERT_DIGEST", "SigningCertificateV2 uses a disallowed digest algorithm.");
        }

        byte[] claimedHash = XadesXmlHelpers.DecodeBase64Bounded(digestValElem.GetInnerText(), 128, "STX_XADES_INVALID_BASE64");
        byte[] expectedHash = XadesConstants.ComputeHash(certDigestAlg, verifiedCert.RawDataMemory.Span);
        if (claimedHash.Length != expectedHash.Length || !CryptographicOperations.FixedTimeEquals(claimedHash, expectedHash))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_SIGNING_CERT_DIGEST_MISMATCH", "SigningCertificateV2 CertDigest does not match trusted signer certificate.");

        // Validate mandatory DER IssuerSerialV2
        XmlElementView issuerSerialElem = XadesXmlHelpers.FindDirectChild(certElem, "IssuerSerialV2", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_ISSUER_SERIAL_V2", "xades:Cert is missing mandatory xades:IssuerSerialV2.");

        byte[] issuerSerialDer = XadesXmlHelpers.DecodeBase64Bounded(issuerSerialElem.GetInnerText(), limits.MaxCertificateDerBytes, "STX_XADES_CERT_SIZE_INVALID");
        if (!XadesTimestampCodec.VerifyIssuerSerialMatches(issuerSerialDer, verifiedCert))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "STX_XADES_ISSUER_SERIAL_MISMATCH", "SigningCertificateV2 IssuerSerialV2 does not match trusted signer certificate.");
    }

    private static XmlSignerHint ExtractSignerHint(XmlElementView? keyInfo, XadesLimits limits)
    {
        if (keyInfo is null)
            return XmlSignerHint.Empty;

        byte[] certDer = [];
        string? keyName = null;
        if (XadesXmlHelpers.FindDirectChild(keyInfo.Value, "X509Data", XadesConstants.XmlDsigNamespace) is { } x509Data &&
            XadesXmlHelpers.FindDirectChild(x509Data, "X509Certificate", XadesConstants.XmlDsigNamespace) is { } x509Cert)
        {
            certDer = XadesXmlHelpers.DecodeBase64Bounded(x509Cert.GetInnerText(), limits.MaxCertificateDerBytes, "STX_XADES_CERT_SIZE_INVALID");
        }
        if (XadesXmlHelpers.FindDirectChild(keyInfo.Value, "KeyName", XadesConstants.XmlDsigNamespace) is { } kn)
            keyName = kn.GetInnerText();

        return certDer.Length > 0 || keyName is not null
            ? new XmlSignerHint(certDer, keyName)
            : XmlSignerHint.Empty;
    }

    private static ParsedReference ParseReference(XmlElementView refElem, XadesVerificationOptions options, XadesLimits limits)
    {
        string uri = refElem.GetAttribute("URI") ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_REF_URI", "ds:Reference is missing URI attribute.");
        string? type = refElem.GetAttribute("Type");

        var transforms = new List<XmlTransformAlgorithm>(2);
        if (XadesXmlHelpers.FindDirectChild(refElem, "Transforms", XadesConstants.XmlDsigNamespace) is { } transformsElem)
        {
            foreach (XmlElementView tElem in transformsElem.EnumerateElements())
            {
                if (!tElem.NamespaceUriEquals(XadesConstants.XmlDsigNamespace) || !tElem.LocalNameEquals("Transform"))
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_UNEXPECTED_TRANSFORM_CHILD", "Unexpected element inside ds:Transforms.");
                string? tAlgUri = tElem.GetAttribute("Algorithm");
                if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(tAlgUri, out XmlTransformAlgorithm tAlg))
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_TRANSFORM", "Reference transform is unsupported or disallowed.");
                transforms.Add(tAlg);
                if (transforms.Count > 4)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "STX_XADES_LIMIT_TRANSFORMS", "Too many transforms on ds:Reference.");
            }
        }

        XmlElementView dmElem = XadesXmlHelpers.FindDirectChild(refElem, "DigestMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_DIGEST_METHOD", "ds:Reference is missing ds:DigestMethod.");
        string? dAlgUri = dmElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(dAlgUri, out XmlDigestAlgorithm dAlg) ||
            !Contains(options.AllowedDigestAlgorithms, dAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_DIGEST", "Reference digest algorithm is disallowed.");
        }

        XmlElementView dvElem = XadesXmlHelpers.FindDirectChild(refElem, "DigestValue", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_DIGEST_VALUE", "ds:Reference is missing ds:DigestValue.");
        byte[] digestBytes = XadesXmlHelpers.DecodeBase64Bounded(dvElem.GetInnerText(), 128, "STX_XADES_INVALID_BASE64");
        if (digestBytes.Length != XadesConstants.GetDigestLength(dAlg))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_BAD_DIGEST_LENGTH", "Reference DigestValue length does not match declared algorithm.");

        return new ParsedReference(uri, type, transforms, dAlg, digestBytes);
    }

    private static XmlCanonicalizationAlgorithm ResolveSingleC14nTransform(
        IReadOnlyList<XmlTransformAlgorithm> transforms,
        XmlCanonicalizationAlgorithm fallback,
        IReadOnlyList<XmlCanonicalizationAlgorithm> allowlist)
    {
        if (transforms.Count == 0)
            return fallback;
        if (transforms.Count != 1 || !XadesConstants.TryMapTransformToCanonicalization(transforms[0], out XmlCanonicalizationAlgorithm alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_XADES_TRANSFORM_MISMATCH", "Expected a single canonicalization transform.");
        if (!Contains(allowlist, alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_C14N", "Canonicalization transform is disallowed.");
        return alg;
    }

    private static XmlCanonicalizationAlgorithm ReadOptionalC14nMethod(
        XmlElementView timestampElem,
        XmlCanonicalizationAlgorithm defaultAlg,
        IReadOnlyList<XmlCanonicalizationAlgorithm> allowlist)
    {
        XmlElementView? c14nElem = XadesXmlHelpers.FindDirectChild(timestampElem, "CanonicalizationMethod", XadesConstants.XmlDsigNamespace);
        if (c14nElem is null)
            return defaultAlg;
        string? uri = c14nElem.Value.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uri, out XmlCanonicalizationAlgorithm alg) || !Contains(allowlist, alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_XADES_UNSUPPORTED_C14N", "Timestamp canonicalization algorithm is disallowed.");
        return alg;
    }

    private static byte[] ReadEncapsulatedTimeStamp(XmlElementView timestampElem, XadesLimits limits)
    {
        XmlElementView encap = XadesXmlHelpers.FindDirectChild(timestampElem, "EncapsulatedTimeStamp", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "STX_XADES_MISSING_ENCAPSULATED_TST", "Timestamp element is missing xades:EncapsulatedTimeStamp.");
        return XadesXmlHelpers.DecodeBase64Bounded(encap.GetInnerText(), limits.MaxTimestampDerBytes, "STX_XADES_TST_SIZE_INVALID");
    }

    private static bool VerifyXmlDsig(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> sigBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 cert,
        int minimumRsaKeySizeBits)
    {
        HashAlgorithmName hashAlg = XadesConstants.GetHashAlgorithmName(algorithm);
        switch (algorithm)
        {
            case XmlSignatureAlgorithm.RsaSha256:
            case XmlSignatureAlgorithm.RsaSha384:
            case XmlSignatureAlgorithm.RsaSha512:
            {
                using RSA? rsa = cert.GetRSAPublicKey();
                return rsa is not null && rsa.KeySize >= minimumRsaKeySizeBits && rsa.VerifyData(canonicalSignedInfo, sigBytes, hashAlg, RSASignaturePadding.Pkcs1);
            }
            case XmlSignatureAlgorithm.RsaPssSha256:
            case XmlSignatureAlgorithm.RsaPssSha384:
            case XmlSignatureAlgorithm.RsaPssSha512:
            {
                using RSA? rsa = cert.GetRSAPublicKey();
                return rsa is not null && rsa.KeySize >= minimumRsaKeySizeBits && rsa.VerifyData(canonicalSignedInfo, sigBytes, hashAlg, RSASignaturePadding.Pss);
            }
            case XmlSignatureAlgorithm.EcdsaSha256:
            case XmlSignatureAlgorithm.EcdsaSha384:
            case XmlSignatureAlgorithm.EcdsaSha512:
            {
                using ECDsa? ecdsa = cert.GetECDsaPublicKey();
                if (ecdsa is null)
                    return false;
                try
                {
                    XadesSigner.ValidateEcdsaCurve(ecdsa, algorithm);
                }
                catch (XmlSecurityException)
                {
                    return false;
                }
                int expectedLen = algorithm switch
                {
                    XmlSignatureAlgorithm.EcdsaSha256 => 64,
                    XmlSignatureAlgorithm.EcdsaSha384 => 96,
                    XmlSignatureAlgorithm.EcdsaSha512 => 132,
                    _ => -1,
                };
                return sigBytes.Length == expectedLen && ecdsa.VerifyData(canonicalSignedInfo, sigBytes, hashAlg, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            default:
                return false;
        }
    }

    private static bool HasElementBefore(List<int> indices, int targetIndex)
    {
        for (int i = 0; i < indices.Count; i++)
        {
            if (indices[i] < targetIndex)
                return true;
        }
        return false;
    }

    private static bool Contains<T>(IReadOnlyList<T> list, T value) where T : struct, Enum
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(list[i], value))
                return true;
        }
        return false;
    }

    private sealed record ParsedReference(
        string Uri,
        string? Type,
        IReadOnlyList<XmlTransformAlgorithm> Transforms,
        XmlDigestAlgorithm DigestAlgorithm,
        byte[] DigestBytes);
}
