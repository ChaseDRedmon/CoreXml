using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Dom;
using StxDomDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.Cryptography.XAdES;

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
    /// For detached signatures, use <see cref="VerifyDetached(ReadOnlySpan{byte}, string, ReadOnlyMemory{byte}, XmlDetachedContentKind, IXmlSignerTrustPolicy, XadesVerificationOptions?, CancellationToken)"/>
    /// or <see cref="VerifyDetached(ReadOnlySpan{byte}, IReadOnlyList{XmlDetachedResource}, IXmlSignerTrustPolicy, XadesVerificationOptions?, CancellationToken)"/>.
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

        return VerifyCore(signedXmlUtf8, detachedResources: null, trustPolicy, effective, cancellationToken);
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

        XmlDetachedResource detached = contentKind switch
        {
            XmlDetachedContentKind.BinaryOctets => XmlDetachedResource.FromBinary(referenceUri, content),
            XmlDetachedContentKind.Base64Text => XmlDetachedResource.FromBase64(referenceUri, content),
            XmlDetachedContentKind.CanonicalizedXml => XmlDetachedResource.FromXml(referenceUri, content),
            _ => throw new ArgumentOutOfRangeException(nameof(contentKind), "Unsupported detached content kind."),
        };
        return VerifyCore(detachedSignatureXmlUtf8, detachedResources: [detached], trustPolicy, effective, cancellationToken);
    }

    /// <summary>
    /// Verifies a detached XAdES signature against one or more caller-supplied detached resources (binary octets,
    /// Base64 text, or XML, including synchronously completing streams) offline with zero network calls.
    /// Every signed <c>ds:Reference</c> (excluding <c>SignedProperties</c>) must match the supplied resource set 1-to-1.
    /// Truly asynchronous <see cref="Stream"/> or <see cref="System.IO.Pipelines.PipeReader"/> sources are rejected
    /// on this synchronous method to avoid sync-over-async blocking.
    /// </summary>
    public static XadesVerificationResult VerifyDetached(
        ReadOnlySpan<byte> detachedSignatureXmlUtf8,
        IReadOnlyList<XmlDetachedResource> resources,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));

        XadesVerificationOptions effective = options ?? XadesVerificationOptions.Default;
        if (effective.ExpectedPackaging is not null && effective.ExpectedPackaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.ExpectedPackaging conflicts with VerifyDetached.", nameof(options));

        XadesSigner.ValidateDetachedResourceList(resources, effective.Limits);

        return VerifyCore(detachedSignatureXmlUtf8, resources, trustPolicy, effective, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies a detached XAdES signature against one or more caller-supplied detached resources
    /// (including asynchronous <see cref="Stream"/> and <see cref="System.IO.Pipelines.PipeReader"/> sources)
    /// offline with zero network calls.
    /// </summary>
    public static async ValueTask<XadesVerificationResult> VerifyDetachedAsync(
        ReadOnlyMemory<byte> detachedSignatureXmlUtf8,
        IReadOnlyList<XmlDetachedResource> resources,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));

        XadesVerificationOptions effective = options ?? XadesVerificationOptions.Default;
        if (effective.ExpectedPackaging is not null && effective.ExpectedPackaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.ExpectedPackaging conflicts with VerifyDetachedAsync.", nameof(options));

        XadesSigner.ValidateDetachedResourceList(resources, effective.Limits);

        XadesLimits limits = effective.Limits;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = XadesTelemetry.StartActivity("verify-detached-async");
        PreparedVerification? prep = null;
        XadesVerificationResult result;
        string sigMethodUri;
        XmlAlgorithmSecurityTier securityTier;
        try
        {
            prep = PrepareVerification(
                detachedSignatureXmlUtf8.Span,
                resources,
                trustPolicy,
                effective,
                limits,
                prehashedMode: false,
                expectedPrehashedUris: null,
                callerAtsDataHashers: null,
                cancellationToken);
            await VerifyDetachedTargetReferencesAsync(
                prep.TargetRefs,
                resources,
                prep.C14nAlg,
                effective,
                limits,
                prep.OwnedAtsHasherList,
                cancellationToken).ConfigureAwait(false);

            result = FinalizeVerification(
                detachedSignatureXmlUtf8.Span,
                prep,
                effective,
                limits,
                prep.C14nAlg,
                envelopingObjectId: null,
                verifiedTargetXmlUtf8: ReadOnlyMemory<byte>.Empty,
                cancellationToken);
            sigMethodUri = prep.SigMethodUri;
            securityTier = prep.SecurityTier;
        }
        catch (XmlSecurityException ex)
        {
            XadesTelemetry.RecordFailure(activity, ex, startTs, effective);
            throw;
        }
        finally
        {
            prep?.Dispose();
        }

        // Invoke RecordSuccess / AuditCallback outside catch (XmlSecurityException)
        // so a callback throwing XmlSecurityException never triggers a spurious second RecordFailure.
        XadesTelemetry.RecordSuccess(
            activity,
            sigMethodUri,
            securityTier,
            result.Signer.ThumbprintSha256,
            startTs,
            effective);
        return result;
    }

    /// <summary>
    /// Fast bounded pre-inspection of a detached binary XAdES signature to discover its referenced URIs,
    /// required digest algorithms, and any <c>ArchiveTimeStamp</c> child indices/algorithms so callers (e.g., ASiC)
    /// can stream each container entry once without double-reading or opening multiple streams simultaneously.
    /// </summary>
    public static XadesDetachedBinarySignatureInfo InspectDetachedBinarySignature(
        ReadOnlySpan<byte> detachedSignatureXmlUtf8,
        XadesVerificationOptions? options = null)
    {
        XadesVerificationOptions effective = options ?? XadesVerificationOptions.Default;
        XadesLimits limits = effective.Limits;
        using StxDomDocument doc = XadesXmlHelpers.ParseDocumentBounded(detachedSignatureXmlUtf8, limits);
        if (!doc.RootElement.LocalNameEquals("Signature") || !doc.RootElement.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_PACKAGING_MISMATCH", "Detached XAdES signature root element must be ds:Signature.");

        XmlElementView signedInfo = XadesXmlHelpers.FindDirectChild(doc.RootElement, "SignedInfo", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CORE_ELEMENTS", "ds:Signature is missing ds:SignedInfo.");

        XmlElementView c14nElem = XadesXmlHelpers.FindDirectChild(signedInfo, "CanonicalizationMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_C14N", "Missing ds:CanonicalizationMethod.");
        string? c14nUri = c14nElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg) ||
            !Contains(effective.AllowedCanonicalizationAlgorithms, c14nAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "SignedInfo canonicalization algorithm is disallowed.");
        }

        var targetRefs = new List<XadesDetachedTargetReference>();
        var seenTargetUris = new HashSet<string>(StringComparer.Ordinal);
        int refCount = 0;
        foreach (XmlElementView siChild in signedInfo.EnumerateElements())
        {
            if (siChild.NamespaceUriEquals(XadesConstants.XmlDsigNamespace) && siChild.LocalNameEquals("Reference"))
            {
                refCount++;
                if (refCount > limits.MaxReferences)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_REFERENCES", "Too many ds:Reference elements.");
                ParsedReference parsed = ParseReference(siChild, effective, limits);
                if (!string.Equals(parsed.Type, XadesConstants.SignedPropertiesReferenceType, StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(parsed.Uri))
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_INVALID_REF_URI", "Detached binary reference URI cannot be empty.");
                    for (int c = 0; c < parsed.Uri.Length; c++)
                    {
                        if (char.IsControl(parsed.Uri[c]))
                            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_INVALID_REF_URI", "Detached binary reference URI cannot contain control characters.");
                    }
                    if (parsed.HasTransformsElement || parsed.Transforms.Count != 0)
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached binary reference cannot declare transforms.");
                    if (!seenTargetUris.Add(parsed.Uri))
                        throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_REFERENCE", "Duplicate target ds:Reference URI.");
                    targetRefs.Add(new XadesDetachedTargetReference(parsed.Uri, parsed.DigestAlgorithm));
                }
            }
        }

        var atsSpecs = new List<XadesArchiveTimestampSpec>();
        XmlElementView? qpElem = XadesXmlHelpers.FindSingleDescendant(doc.RootElement, "QualifyingProperties", XadesConstants.Xades132Namespace);
        XmlElementView? upElem = qpElem is { } qp ? XadesXmlHelpers.FindDirectChild(qp, "UnsignedProperties", XadesConstants.Xades132Namespace) : null;
        XmlElementView? uspElem = upElem is { } up ? XadesXmlHelpers.FindDirectChild(up, "UnsignedSignatureProperties", XadesConstants.Xades132Namespace) : null;
        if (uspElem is { } usp)
        {
            int idx = 0;
            foreach (XmlElementView child in usp.EnumerateElements())
            {
                if (idx >= limits.MaxUnsignedProperties)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_UNSIGNED_PROPS", "UnsignedSignatureProperties exceeds configured maximum child count.");
                if (child.NamespaceUriEquals(XadesConstants.Xades141Namespace) && child.LocalNameEquals("ArchiveTimeStamp"))
                {
                    if (atsSpecs.Count >= limits.MaxTimestampCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_TIMESTAMPS", "Too many ArchiveTimeStamp elements.");
                    _ = ReadOptionalC14nMethod(child, c14nAlg, effective.AllowedCanonicalizationAlgorithms, out _);
                    byte[] tokenDer = ReadEncapsulatedTimeStamp(child, limits);
                    XadesTimestampInfo info = XadesTimestampCodec.ParseTimestampToken(tokenDer, limits);
                    if (!Contains(effective.AllowedDigestAlgorithms, info.DigestAlgorithm))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "ArchiveTimeStamp uses a disallowed digest algorithm.");
                    atsSpecs.Add(new XadesArchiveTimestampSpec(idx, info.DigestAlgorithm));
                }
                idx++;
            }
        }

        return new XadesDetachedBinarySignatureInfo(targetRefs, atsSpecs);
    }

    /// <summary>
    /// Verifies a detached binary XAdES signature offline using precomputed raw-octet reference digests
    /// and optional precomputed <c>ArchiveTimeStamp</c> data hashers.
    /// </summary>
    public static XadesVerificationResult VerifyDetachedBinaryPrehashed(
        ReadOnlySpan<byte> detachedSignatureXmlUtf8,
        IReadOnlyCollection<string> expectedUris,
        IReadOnlyList<XadesDetachedReferenceDigest> precomputedDigests,
        IReadOnlyDictionary<int, IncrementalHash>? precomputedArchiveTimestampHashers,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedUris);
        ArgumentNullException.ThrowIfNull(precomputedDigests);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        foreach (string expectedUri in expectedUris)
        {
            if (string.IsNullOrEmpty(expectedUri))
                throw new ArgumentException("Expected URI entries cannot be null or empty.", nameof(expectedUris));
        }

        if (precomputedArchiveTimestampHashers is not null)
        {
            foreach (KeyValuePair<int, IncrementalHash> kvp in precomputedArchiveTimestampHashers)
            {
                if (kvp.Value is null)
                    throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Archive timestamp hasher for child index {kvp.Key} cannot be null."), nameof(precomputedArchiveTimestampHashers));
            }
        }

        var digestMap = new Dictionary<(string Uri, XmlDigestAlgorithm Alg), ReadOnlyMemory<byte>>(precomputedDigests.Count);
        for (int i = 0; i < precomputedDigests.Count; i++)
        {
            XadesDetachedReferenceDigest item = precomputedDigests[i]
                ?? throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Precomputed digest at index {i} is null."), nameof(precomputedDigests));
            if (!digestMap.TryAdd((item.Uri, item.DigestAlgorithm), item.Digest))
                throw new ArgumentException($"Duplicate precomputed digest for URI '{item.Uri}' and algorithm {item.DigestAlgorithm}.", nameof(precomputedDigests));
        }

        return VerifyCore(
            detachedSignatureXmlUtf8,
            detachedResources: null,
            trustPolicy,
            options ?? XadesVerificationOptions.Default,
            cancellationToken,
            prehashedMode: true,
            expectedPrehashedUris: expectedUris,
            precomputedBinaryDigests: digestMap,
            callerAtsDataHashers: precomputedArchiveTimestampHashers);
    }

    private sealed class PreparedVerification : IDisposable
    {
        public required StxDomDocument Doc { get; init; }
        public required XadesPackaging Packaging { get; init; }
        public required string SigId { get; init; }
        public required string? SigValId { get; init; }
        public required string SignedPropsId { get; init; }
        public required XmlElementView SigElem { get; init; }
        public required XmlElementView QpObjectElem { get; init; }
        public required List<XmlElementView> ObjectElems { get; init; }
        public required XmlElementView? UnsignedSigProps { get; init; }
        public required XmlExpandedName[] SigPath { get; init; }
        public required XmlCanonicalizationAlgorithm C14nAlg { get; init; }
        public required XmlSignatureAlgorithm SigAlg { get; init; }
        public required string SigMethodUri { get; init; }
        public required XmlAlgorithmSecurityTier SecurityTier { get; init; }
        public required X509Certificate2 VerifiedCert { get; init; }
        public required XmlVerifiedSigner VerifiedSigner { get; init; }
        public required DateTimeOffset? ClaimedSigningTime { get; init; }
        public required List<ParsedReference> TargetRefs { get; init; }
        public required ParsedReference SpRef { get; init; }
        public required ParsedReference FirstTargetRef { get; init; }
        public Dictionary<int, IncrementalHash>? OwnedAtsHashers { get; init; }
        public IncrementalHash[]? OwnedAtsHasherList { get; init; }
        public IReadOnlyDictionary<int, IncrementalHash>? DetachedAtsHashers { get; init; }

        public void Dispose()
        {
            if (OwnedAtsHashers is not null)
            {
                foreach (IncrementalHash h in OwnedAtsHashers.Values)
                    h.Dispose();
            }
            Doc.Dispose();
        }
    }

    private static XadesVerificationResult VerifyCore(
        ReadOnlySpan<byte> signedXmlUtf8,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions options,
        CancellationToken cancellationToken,
        bool prehashedMode = false,
        IReadOnlyCollection<string>? expectedPrehashedUris = null,
        IReadOnlyDictionary<(string Uri, XmlDigestAlgorithm Alg), ReadOnlyMemory<byte>>? precomputedBinaryDigests = null,
        IReadOnlyDictionary<int, IncrementalHash>? callerAtsDataHashers = null)
    {
        XadesLimits limits = options.Limits;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = XadesTelemetry.StartActivity("verify");
        PreparedVerification? prep = null;
        byte[]? canonicalTargetBytes = null;
        bool ownershipTransferred = false;
        try
        {
            XadesVerificationResult result;
            string sigMethodUri;
            XmlAlgorithmSecurityTier securityTier;
            try
            {
                prep = PrepareVerification(
                    signedXmlUtf8,
                    detachedResources,
                    trustPolicy,
                    options,
                    limits,
                    prehashedMode,
                    expectedPrehashedUris,
                    callerAtsDataHashers,
                    cancellationToken);

                // 13. Verify target reference digest(s) according to packaging mode (feeding ATS hashers in SignedInfo document order).
                XmlCanonicalizationAlgorithm targetC14nAlg = prep.C14nAlg;
                string? envelopingObjectId = null;
                ReadOnlyMemory<byte> verifiedTargetXmlUtf8 = ReadOnlyMemory<byte>.Empty;
                if (prep.Packaging == XadesPackaging.Detached)
                {
                    if (prehashedMode)
                    {
                        VerifyPrehashedDetachedBinaryReferences(
                            prep.TargetRefs,
                            expectedPrehashedUris!,
                            precomputedBinaryDigests!);
                    }
                    else
                    {
                        VerifyDetachedTargetReferences(
                            prep.TargetRefs,
                            detachedResources!,
                            prep.C14nAlg,
                            options,
                            limits,
                            prep.OwnedAtsHasherList,
                            cancellationToken);
                    }
                }
                else
                {
                    VerifySingleXmlTargetReference(
                        signedXmlUtf8,
                        prep.Doc,
                        prep.Packaging,
                        prep.FirstTargetRef,
                        prep.ObjectElems,
                        prep.QpObjectElem,
                        prep.SigPath,
                        prep.C14nAlg,
                        options,
                        limits,
                        cancellationToken,
                        out targetC14nAlg,
                        out envelopingObjectId,
                        out canonicalTargetBytes);
                    verifiedTargetXmlUtf8 = canonicalTargetBytes;
                }

                result = FinalizeVerification(
                    signedXmlUtf8,
                    prep,
                    options,
                    limits,
                    targetC14nAlg,
                    envelopingObjectId,
                    verifiedTargetXmlUtf8,
                    cancellationToken);
                sigMethodUri = prep.SigMethodUri;
                securityTier = prep.SecurityTier;
            }
            catch (XmlSecurityException ex)
            {
                XadesTelemetry.RecordFailure(activity, ex, startTs, options);
                throw;
            }
            finally
            {
                prep?.Dispose();
            }

            // Invoke RecordSuccess / AuditCallback outside catch (XmlSecurityException)
            // so a callback throwing XmlSecurityException never triggers a spurious second RecordFailure.
            // Keep ownershipTransferred false until RecordSuccess returns so canonicalTargetBytes is zeroed if it throws.
            XadesTelemetry.RecordSuccess(
                activity,
                sigMethodUri,
                securityTier,
                result.Signer.ThumbprintSha256,
                startTs,
                options);
            ownershipTransferred = true;
            return result;
        }
        finally
        {
            if (!ownershipTransferred && canonicalTargetBytes is not null)
                CryptographicOperations.ZeroMemory(canonicalTargetBytes);
        }
    }

    private static PreparedVerification PrepareVerification(
        ReadOnlySpan<byte> signedXmlUtf8,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        IXmlSignerTrustPolicy trustPolicy,
        XadesVerificationOptions options,
        XadesLimits limits,
        bool prehashedMode,
        IReadOnlyCollection<string>? expectedPrehashedUris,
        IReadOnlyDictionary<int, IncrementalHash>? callerAtsDataHashers,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // 1. Parse bounded XML via CoreXml.Dom.XmlDocument (DTDs rejected by Utf8XmlReader).
        StxDomDocument doc = XadesXmlHelpers.ParseDocumentBounded(signedXmlUtf8, limits);
        Dictionary<int, IncrementalHash>? ownedAtsHashers = null;
        try
        {

        // 2. Reject ANY duplicate ID attributes across the entire document (anti-XSW).
        _ = XadesXmlHelpers.CollectAndValidateAllIds(doc, limits);

        // 3. Reject legacy xades:SigningCertificate (v1) anywhere in the document!
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "SigningCertificate", XadesConstants.Xades132Namespace) > 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_LEGACY_SIGNING_CERT_REJECTED", "Legacy xades:SigningCertificate (v1) is permanently rejected; use SigningCertificateV2.");

        // 4. Reject ds:RetrievalMethod anywhere in the document!
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "RetrievalMethod", XadesConstants.XmlDsigNamespace) > 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_RETRIEVAL_METHOD_REJECTED", "ds:RetrievalMethod is permanently rejected.");

        // 5. Ensure exactly one ds:Signature element and resolve packaging strictly.
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "Signature", XadesConstants.XmlDsigNamespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_SIGNATURE_COUNT_INVALID", "Document must contain exactly one ds:Signature element.");

        XmlElementView sigElem;
        XadesPackaging packaging;
        bool isDetached = detachedResources is not null || prehashedMode;
        if (doc.RootElement.LocalNameEquals("Signature") && doc.RootElement.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
        {
            sigElem = doc.RootElement;
            packaging = isDetached ? XadesPackaging.Detached : XadesPackaging.Enveloping;
        }
        else
        {
            if (isDetached)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_PACKAGING_MISMATCH", "Detached XAdES signature root element must be ds:Signature.");
            sigElem = XadesXmlHelpers.FindDirectChild(doc.RootElement, "Signature", XadesConstants.XmlDsigNamespace)
                ?? throw new XmlSecurityException(XmlSecurityFailureKind.TargetNotFound, "CXML_XADES_SIGNATURE_NOT_DIRECT_CHILD", "Enveloped ds:Signature must be a direct child of the document root element.");
            packaging = XadesPackaging.Enveloped;
        }

        if (options.ExpectedPackaging is { } expectedPkg && expectedPkg != packaging)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_PACKAGING_MISMATCH", "Signature packaging mode does not match expected packaging.");

        string? sigId = sigElem.GetAttribute("Id");
        if (string.IsNullOrEmpty(sigId) || !XmlName.IsValidNCName(sigId))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_SIGNATURE_ID", "ds:Signature must have a valid NCName Id attribute.");

        // 6. Validate direct children of ds:Signature (no duplicates, no unexpected elements).
        XmlElementView? signedInfo = null;
        XmlElementView? sigValue = null;
        XmlElementView? keyInfo = null;
        var objectElems = new List<XmlElementView>(4);
        foreach (XmlElementView child in sigElem.EnumerateElements())
        {
            if (!child.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_DS_CHILD", "Unexpected non-XMLDSig child inside ds:Signature.");

            if (child.LocalNameEquals("SignedInfo"))
            {
                if (signedInfo is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_SIGNED_INFO", "Duplicate ds:SignedInfo element.");
                signedInfo = child;
            }
            else if (child.LocalNameEquals("SignatureValue"))
            {
                if (sigValue is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_SIGNATURE_VALUE", "Duplicate ds:SignatureValue element.");
                sigValue = child;
            }
            else if (child.LocalNameEquals("KeyInfo"))
            {
                if (keyInfo is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_KEY_INFO", "Duplicate ds:KeyInfo element.");
                keyInfo = child;
            }
            else if (child.LocalNameEquals("Object"))
            {
                if (objectElems.Count >= limits.MaxObjects)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_OBJECTS", "ds:Signature exceeds configured maximum ds:Object count.");
                objectElems.Add(child);
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_DS_CHILD", "Unexpected child element inside ds:Signature.");
            }
        }

        if (signedInfo is null || sigValue is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CORE_ELEMENTS", "ds:Signature is missing ds:SignedInfo or ds:SignatureValue.");

        string? sigValId = sigValue.Value.GetAttribute("Id");

        // 7. Strict XSW check: exactly ONE xades:QualifyingProperties and xades:SignedProperties in the entire document,
        //    and BOTH MUST reside directly under this ds:Signature's own ds:Object.
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "QualifyingProperties", XadesConstants.Xades132Namespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_QP_COUNT_INVALID", "Document must contain exactly one xades:QualifyingProperties element.");
        if (XadesXmlHelpers.CountDescendants(doc.RootElement, "SignedProperties", XadesConstants.Xades132Namespace) != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_SP_COUNT_INVALID", "Document must contain exactly one xades:SignedProperties element.");

        XmlElementView? qpElem = null;
        XmlElementView? qpObjectElem = null;
        for (int i = 0; i < objectElems.Count; i++)
        {
            XmlElementView? candidate = XadesXmlHelpers.FindDirectChild(objectElems[i], "QualifyingProperties", XadesConstants.Xades132Namespace);
            if (candidate is not null)
            {
                if (qpElem is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_QP_COUNT_INVALID", "Multiple QualifyingProperties inside ds:Object.");
                qpElem = candidate;
                qpObjectElem = objectElems[i];
            }
        }

        if (qpElem is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_XSW_SP_OUTSIDE_OBJECT", "xades:QualifyingProperties must be a direct child of the signing ds:Signature's own ds:Object.");

        int qpObjectChildCount = 0;
        foreach (XmlElementView _ in qpObjectElem!.Value.EnumerateElements())
            qpObjectChildCount++;
        if (qpObjectChildCount != 1)
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_UNEXPECTED_OBJECT_CHILD", "ds:Object containing QualifyingProperties cannot contain additional child elements.");

        if (packaging == XadesPackaging.Enveloping)
        {
            if (objectElems.Count != 2)
                throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_UNEXPECTED_OBJECT", "Enveloping XAdES signatures must contain exactly two ds:Object elements.");
        }
        else if (objectElems.Count != 1)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_UNEXPECTED_OBJECT", "Enveloped and detached XAdES signatures cannot contain extra unsigned ds:Object elements.");
        }

        string? qpTarget = qpElem.Value.GetAttribute("Target");
        if (!string.Equals(qpTarget, "#" + sigId, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_BINDING_MISMATCH", "xades:QualifyingProperties/@Target does not match ds:Signature/@Id.");

        XmlElementView signedPropsElem = XadesXmlHelpers.FindDirectChild(qpElem.Value, "SignedProperties", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_XSW_SP_OUTSIDE_OBJECT", "xades:SignedProperties must be a direct child of xades:QualifyingProperties.");

        string? signedPropsId = signedPropsElem.GetAttribute("Id");
        if (string.IsNullOrEmpty(signedPropsId) || !XmlName.IsValidNCName(signedPropsId))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_SP_ID", "xades:SignedProperties must have a valid NCName Id attribute.");

        // 8. Parse and validate ds:SignedInfo algorithms and references.
        XmlElementView c14nElem = XadesXmlHelpers.FindDirectChild(signedInfo.Value, "CanonicalizationMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_C14N", "Missing ds:CanonicalizationMethod.");
        string? c14nUri = c14nElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg) ||
            !Contains(options.AllowedCanonicalizationAlgorithms, c14nAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "SignedInfo canonicalization algorithm is disallowed.");
        }
        IReadOnlyList<string> signedInfoInclusivePrefixes = ParseC14nInclusivePrefixes(c14nElem, c14nAlg);

        XmlElementView sigMethodElem = XadesXmlHelpers.FindDirectChild(signedInfo.Value, "SignatureMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_SIG_METHOD", "Missing ds:SignatureMethod.");
        string? sigMethodUri = sigMethodElem.GetAttribute("Algorithm");
        XmlSignatureAlgorithm sigAlg = default;
        XmlSignatureAlgorithm? builtInSigAlg = null;
        IXmlSignatureAlgorithmProvider? customSigProv = null;
        if (!string.IsNullOrEmpty(sigMethodUri) &&
            options.AllowedSignatureAlgorithmUris is not null)
        {
            bool uriAllowed = false;
            for (int i = 0; i < options.AllowedSignatureAlgorithmUris.Count; i++)
            {
                if (string.Equals(options.AllowedSignatureAlgorithmUris[i], sigMethodUri, StringComparison.Ordinal))
                {
                    uriAllowed = true;
                    break;
                }
            }
            if (!uriAllowed)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Signature algorithm is disallowed.");
            if (options.CryptoProviders.TryGetSignatureProvider(sigMethodUri, out customSigProv) && customSigProv is not null)
            {
                if (!customSigProv.IsSupportedOnCurrentPlatform(sigMethodUri))
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE", "The registered signature algorithm provider is not supported on the current platform.");
            }
            else if (XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(sigMethodUri, out sigAlg))
            {
                builtInSigAlg = sigAlg;
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Signature algorithm is disallowed.");
            }
        }
        else if (!XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(sigMethodUri, out sigAlg) ||
                 !Contains(options.AllowedSignatureAlgorithms, sigAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Signature algorithm is disallowed.");
        }
        else
        {
            builtInSigAlg = sigAlg;
        }

        XmlSignatureMethodParameters? sigMethodParams = ParseSignatureMethodParameters(sigMethodElem, sigMethodUri!, customSigProv);

        var refs = new List<ParsedReference>(4);
        int c14nMethodCount = 0;
        int sigMethodCount = 0;
        foreach (XmlElementView siChild in signedInfo.Value.EnumerateElements())
        {
            if (!siChild.NamespaceUriEquals(XadesConstants.XmlDsigNamespace))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_SIGNED_INFO_CHILD", "Unexpected non-XMLDSig child inside ds:SignedInfo.");

            if (siChild.LocalNameEquals("CanonicalizationMethod"))
            {
                c14nMethodCount++;
                if (c14nMethodCount > 1)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_C14N", "Duplicate ds:CanonicalizationMethod element.");
            }
            else if (siChild.LocalNameEquals("SignatureMethod"))
            {
                sigMethodCount++;
                if (sigMethodCount > 1)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_SIGNATURE_METHOD", "Duplicate ds:SignatureMethod element.");
            }
            else if (siChild.LocalNameEquals("Reference"))
            {
                if (refs.Count >= limits.MaxReferences)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_REFERENCES", "Too many ds:Reference elements.");
                refs.Add(ParseReference(siChild, options, limits));
            }
            else
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_SIGNED_INFO_CHILD", "Unexpected child element inside ds:SignedInfo.");
            }
        }

        // Identify SignedProperties reference vs target data reference(s).
        ParsedReference? spRef = null;
        var targetRefs = new List<ParsedReference>(refs.Count);
        var seenTargetUris = new HashSet<string>(refs.Count, StringComparer.Ordinal);
        for (int i = 0; i < refs.Count; i++)
        {
            if (string.Equals(refs[i].Type, XadesConstants.SignedPropertiesReferenceType, StringComparison.Ordinal))
            {
                if (spRef is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_MULTIPLE_SP_REFS", "Multiple SignedProperties references found.");
                spRef = refs[i];
            }
            else
            {
                if (!seenTargetUris.Add(refs[i].Uri))
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_REFERENCE_URI", "Duplicate ds:Reference URI found in ds:SignedInfo.");
                targetRefs.Add(refs[i]);
            }
        }

        if (spRef is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_SP_REFERENCE", "Missing ds:Reference with Type=\"http://uri.etsi.org/01903#SignedProperties\".");
        if (targetRefs.Count == 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_TARGET_REFERENCE", "Missing target data ds:Reference.");

        if (packaging == XadesPackaging.Detached)
        {
            int expectedCount = prehashedMode ? expectedPrehashedUris!.Count : detachedResources!.Count;
            if (targetRefs.Count != expectedCount)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_REFERENCE_COUNT_MISMATCH", "Detached signature ds:Reference count does not match supplied resource count.");
        }
        else if (targetRefs.Count != 1)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_REFERENCE_COUNT_MISMATCH", "Enveloped and enveloping XAdES Baseline require exactly two ds:Reference elements (target and SignedProperties).");
        }

        if (!string.Equals(spRef.Uri, "#" + signedPropsId, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_SP_REF_URI_MISMATCH", "SignedProperties reference URI does not match xades:SignedProperties/@Id.");

        ParsedReference firstTargetRef = targetRefs[0];

        // 9. Resolve and evaluate untrusted KeyInfo hint against caller trust policy BEFORE signature crypto.
        XmlSignerHint hint = ExtractSignerHint(keyInfo, limits);
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(hint);
        if (candidates is null || candidates.Count == 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.UntrustedSigner, "CXML_XADES_NO_TRUSTED_SIGNER", "No trusted signer candidate certificates resolved.");

        var keyConstraints = new XmlKeyConstraintPolicy(options.MinimumRsaKeySizeBits, options.AllowedEcCurves);
        var trustedCandidates = new List<(X509Certificate2 Cert, XmlTrustDecision Decision)>(candidates.Count);
        string lastTrustCode = "CXML_XADES_UNTRUSTED_SIGNER";
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 cand = candidates[i];
            if (cand is null) continue;
            var evalCtx = new XmlSignerEvaluationContext(
                cand,
                sigMethodUri!,
                builtInSigAlg,
                keyConstraints,
                options.CryptoProviders);
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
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
                InclusiveNamespacePrefixes = signedInfoInclusivePrefixes,
                TargetSelector = XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignedInfoName, sigPath),
                Limits = limits.ToXmlSecurityLimits(),
            },
            cancellationToken);

        byte[] sigBytes = XadesXmlHelpers.DecodeBase64Bounded(sigValue.Value.GetInnerText(), limits.MaxDecodedBase64Bytes, "CXML_XADES_LIMIT_BASE64");
        if (customSigProv is not null && !customSigProv.IsSignatureLengthValid(sigMethodUri!, sigBytes.Length, keyConstraints))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SIGNATURE_INVALID", "SignatureValue length is invalid for the configured signature provider.");

        X509Certificate2? verifiedCert = null;
        XmlVerifiedSigner? verifiedSigner = null;
        int verificationAttempts = 0;
        for (int i = 0; i < trustedCandidates.Count; i++)
        {
            X509Certificate2 candidateCert = trustedCandidates[i].Cert;
            if (customSigProv is null && !XmlSignatureCrypto.IsCertificateKeyCompatible(candidateCert, sigAlg))
                continue;
            if (++verificationAttempts > limits.MaxCandidateVerificationAttempts)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CANDIDATE_KEY_LIMIT", "Candidate signer certificate verification attempts exceeded configured limit.");

            bool valid;
            if (customSigProv is not null)
            {
                try
                {
                    valid = customSigProv.Verify(canonicalSignedInfo, sigBytes, sigMethodUri!, candidateCert, sigMethodParams);
                }
                catch (CryptographicException)
                {
                    valid = false;
                }
            }
            else
            {
                valid = VerifyXmlDsig(canonicalSignedInfo, sigBytes, sigAlg, candidateCert, options.MinimumRsaKeySizeBits, options.AllowedEcCurves);
            }
            if (valid)
            {
                verifiedCert = candidateCert;
                verifiedSigner = trustedCandidates[i].Decision.Signer!;
                break;
            }
        }
        if (verifiedCert is null || verifiedSigner is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SIGNATURE_INVALID", "XMLDSig SignatureValue verification failed.");

        // 11. Verify SigningCertificateV2 (CertDigest + IssuerSerialV2) strictly matches verified signer cert.
        XmlElementView signedSigProps = XadesXmlHelpers.FindDirectChild(signedPropsElem, "SignedSignatureProperties", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_SIGNED_SIG_PROPS", "Missing xades:SignedSignatureProperties.");

        VerifySigningCertificateV2(signedSigProps, verifiedCert, options, limits);

        // Parse optional claimed SigningTime (NOT TSA-verified!).
        DateTimeOffset? claimedSigningTime = null;
        if (XadesXmlHelpers.FindDirectChild(signedSigProps, "SigningTime", XadesConstants.Xades132Namespace) is { } stElem)
        {
            foreach (XmlElementView _ in stElem.EnumerateElements())
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_SIGNING_TIME", "Invalid xades:SigningTime lexical value.");

            ReadOnlySpan<char> stText = XmlWhitespace.Trim(stElem.GetInnerText().AsSpan());
            if (!TryParseStrictXsdDateTimeWithZone(stText, out DateTimeOffset parsedSt))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_SIGNING_TIME", "Invalid xades:SigningTime lexical value.");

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
            limits,
            spRef.InclusiveNamespacePrefixes,
            cancellationToken);
        if (!CryptographicOperations.FixedTimeEquals(actualSpDigest, spRef.DigestBytes))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SP_DIGEST_MISMATCH", "xades:SignedProperties digest mismatch.");

        // Reject duplicate UnsignedProperties / UnsignedSignatureProperties siblings (anti-XSW / ambiguity)
        // before verifying target references so ArchiveTimeStamp hashers can be fed in a single streaming pass.
        XmlElementView? unsignedProps = null;
        foreach (XmlElementView qpChild in qpElem.Value.EnumerateElements())
        {
            if (qpChild.NamespaceUriEquals(XadesConstants.Xades132Namespace) && qpChild.LocalNameEquals("UnsignedProperties"))
            {
                if (unsignedProps is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_UNSIGNED_PROPS", "Multiple xades:UnsignedProperties elements found.");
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
                        throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_UNSIGNED_SIG_PROPS", "Multiple xades:UnsignedSignatureProperties elements found.");
                    unsignedSigProps = upChild;
                }
            }
        }

        // Pre-allocate per-ArchiveTimeStamp IncrementalHash instances inside try/finally so any failure disposes all created hashers.
        IncrementalHash[]? ownedAtsHasherList = null;
        IReadOnlyDictionary<int, IncrementalHash>? detachedAtsHashers = callerAtsDataHashers;
        if (packaging == XadesPackaging.Detached && !prehashedMode && unsignedSigProps is { } preUsp)
        {
            int preIdx = 0;
            int atsSeen = 0;
            foreach (XmlElementView child in preUsp.EnumerateElements())
            {
                if (preIdx >= limits.MaxUnsignedProperties)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_UNSIGNED_PROPS", "UnsignedSignatureProperties exceeds configured maximum child count.");
                if (child.NamespaceUriEquals(XadesConstants.Xades141Namespace) && child.LocalNameEquals("ArchiveTimeStamp"))
                {
                    atsSeen++;
                    if (atsSeen > limits.MaxTimestampCount)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_TIMESTAMPS", "Too many ArchiveTimeStamp elements.");
                    _ = ReadOptionalC14nMethod(child, c14nAlg, options.AllowedCanonicalizationAlgorithms, out _);
                    byte[] atsTokenDer = ReadEncapsulatedTimeStamp(child, limits);
                    XadesTimestampInfo unverifiedAts = XadesTimestampCodec.ParseTimestampToken(atsTokenDer, limits);
                    if (!Contains(options.AllowedDigestAlgorithms, unverifiedAts.DigestAlgorithm))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "ArchiveTimeStamp uses a disallowed digest algorithm.");
                    ownedAtsHashers ??= [];
                    ownedAtsHashers[preIdx] = IncrementalHash.CreateHash(XadesConstants.GetHashAlgorithmName(unverifiedAts.DigestAlgorithm));
                }
                preIdx++;
            }
            if (ownedAtsHashers is not null)
            {
                ownedAtsHasherList = [.. ownedAtsHashers.Values];
                detachedAtsHashers = ownedAtsHashers;
            }
        }

        return new PreparedVerification
        {
            Doc = doc,
            Packaging = packaging,
            SigId = sigId,
            SigValId = sigValId,
            SignedPropsId = signedPropsId,
            SigElem = sigElem,
            QpObjectElem = qpObjectElem!.Value,
            ObjectElems = objectElems,
            UnsignedSigProps = unsignedSigProps,
            SigPath = sigPath,
            C14nAlg = c14nAlg,
            SigAlg = sigAlg,
            SigMethodUri = sigMethodUri!,
            SecurityTier = ComputeSecurityTier(sigMethodUri!, verifiedCert, options.CryptoProviders),
            VerifiedCert = verifiedCert,
            VerifiedSigner = verifiedSigner,
            ClaimedSigningTime = claimedSigningTime,
            TargetRefs = targetRefs,
            SpRef = spRef,
            FirstTargetRef = firstTargetRef,
            OwnedAtsHashers = ownedAtsHashers,
            OwnedAtsHasherList = ownedAtsHasherList,
            DetachedAtsHashers = detachedAtsHashers,
        };
        }
        catch
        {
            if (ownedAtsHashers is not null)
            {
                foreach (IncrementalHash h in ownedAtsHashers.Values)
                    h.Dispose();
            }
            doc.Dispose();
            throw;
        }
    }

    private static XmlAlgorithmSecurityTier ComputeSecurityTier(
        string sigMethodUri,
        X509Certificate2 verifiedCert,
        XmlCryptoProviderSet cryptoProviders)
    {
        if (cryptoProviders.TryGetDescriptor(sigMethodUri, out XmlAlgorithmUri desc))
            return desc.SecurityTier;

        int? rsaBits = null;
        using (RSA? rsa = verifiedCert.GetRSAPublicKey())
        {
            if (rsa is not null)
                rsaBits = rsa.KeySize;
        }
        if (rsaBits is null && string.Equals(verifiedCert.PublicKey.Oid?.Value, XadesConstants.RsaPssOid, StringComparison.Ordinal))
        {
            try
            {
                byte[] keyBytes = verifiedCert.PublicKey.EncodedKeyValue.RawData;
                using RSA fallbackRsa = RSA.Create();
                fallbackRsa.ImportRSAPublicKey(keyBytes, out int bytesRead);
                if (bytesRead == keyBytes.Length)
                    rsaBits = fallbackRsa.KeySize;
            }
            catch (CryptographicException)
            {
                // Leave rsaBits null when the SPKI key value cannot be imported.
            }
        }
        return XmlSecurityAlgorithmUris.GetSecurityTier(sigMethodUri, rsaBits);
    }

    private static XadesVerificationResult FinalizeVerification(
        ReadOnlySpan<byte> signedXmlUtf8,
        PreparedVerification prep,
        XadesVerificationOptions options,
        XadesLimits limits,
        XmlCanonicalizationAlgorithm targetC14nAlg,
        string? envelopingObjectId,
        ReadOnlyMemory<byte> verifiedTargetXmlUtf8,
        CancellationToken cancellationToken)
    {
        XadesPackaging packaging = prep.Packaging;
        string sigId = prep.SigId;
        string? sigValId = prep.SigValId;
        string signedPropsId = prep.SignedPropsId;
        XmlElementView sigElem = prep.SigElem;
        XmlElementView? unsignedSigProps = prep.UnsignedSigProps;
        XmlExpandedName[] sigPath = prep.SigPath;
        XmlCanonicalizationAlgorithm c14nAlg = prep.C14nAlg;
        XmlSignatureAlgorithm sigAlg = prep.SigAlg;
        X509Certificate2 verifiedCert = prep.VerifiedCert;
        XmlVerifiedSigner verifiedSigner = prep.VerifiedSigner;
        DateTimeOffset? claimedSigningTime = prep.ClaimedSigningTime;
        List<ParsedReference> targetRefs = prep.TargetRefs;
        ParsedReference spRef = prep.SpRef;
        ParsedReference firstTargetRef = prep.FirstTargetRef;
        IReadOnlyDictionary<int, IncrementalHash>? detachedAtsHashers = prep.DetachedAtsHashers;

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

            if (unsignedSigProps is { } usp)
            {
                var sharedAtsBudget = new XadesXmlHelpers.XadesCanonicalBudget(limits);
                var unsignedPropC14nCache = new Dictionary<(int ChildIndex, XmlCanonicalizationAlgorithm C14nAlg, string PrefixKey), byte[]>();
                int childIndex = 0;
                foreach (XmlElementView child in usp.EnumerateElements())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (childIndex >= limits.MaxUnsignedProperties)
                        throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_UNSIGNED_PROPS", "UnsignedSignatureProperties exceeds configured maximum child count.");

                    if (child.NamespaceUriEquals(XadesConstants.Xades132Namespace) && child.LocalNameEquals("SignatureTimeStamp"))
                    {
                        if (verifiedSigTimestamps.Count >= limits.MaxTimestampCount)
                            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_TIMESTAMPS", "Too many SignatureTimeStamp elements.");

                        XmlCanonicalizationAlgorithm tsC14n = ReadOptionalC14nMethod(child, c14nAlg, options.AllowedCanonicalizationAlgorithms, out IReadOnlyList<string> tsInclusivePrefixes);
                        byte[] tokenDer = ReadEncapsulatedTimeStamp(child, limits);
                        XadesTimestampInfo unverified = XadesTimestampCodec.ParseTimestampToken(tokenDer, limits);
                        if (!Contains(options.AllowedDigestAlgorithms, unverified.DigestAlgorithm))
                            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "SignatureTimeStamp uses a disallowed digest algorithm.");

                        byte[] expectedImprint = XadesXmlHelpers.ComputeCanonicalDigest(
                            signedXmlUtf8,
                            unverified.DigestAlgorithm,
                            tsC14n,
                            XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignatureValueName, sigPath),
                            excludeEnvelopedSignature: false,
                            limits,
                            tsInclusivePrefixes,
                            cancellationToken);

                        XadesTimestampInfo verified = XadesTimestampCodec.ParseAndValidateTimestampTokenCore(
                            tokenDer,
                            expectedImprint,
                            options.AllowedDigestAlgorithms,
                            limits,
                            options.TimestampTrustPolicy,
                            options.TimestampTrustValidator,
                            options.MinimumRsaKeySizeBits,
                            options.EvaluationTimeUtc,
                            options.AllowedEcCurves);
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
                                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CERTS", "Too many certificates in CertificateValues.");
                            byte[] certDer = XadesXmlHelpers.DecodeBase64Bounded(certElem.GetInnerText(), limits.MaxCertificateDerBytes, "CXML_XADES_CERT_SIZE_INVALID");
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
                                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CRLS", "Too many CRLs in CRLValues.");
                                byte[] crlDer = XadesXmlHelpers.DecodeBase64Bounded(crlElem.GetInnerText(), limits.MaxCrlDerBytes, "CXML_XADES_CRL_SIZE_INVALID");
                                bool covers = XadesRevocationCodec.ValidateCrlDer(
                                    crlDer,
                                    verifiedCert,
                                    options.AllowedDigestAlgorithms,
                                    limits,
                                    options.RevocationTrustPolicy,
                                    options.RequireRevocationSignatures,
                                    options.MinimumRsaKeySizeBits,
                                    options.AllowedEcCurves,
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
                                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_OCSPS", "Too many OCSP responses in OCSPValues.");
                                byte[] ocspDer = XadesXmlHelpers.DecodeBase64Bounded(ocspElem.GetInnerText(), limits.MaxOcspDerBytes, "CXML_XADES_OCSP_SIZE_INVALID");
                                bool covers = XadesRevocationCodec.ValidateOcspResponseDer(
                                    ocspDer,
                                    verifiedCert,
                                    options.AllowedDigestAlgorithms,
                                    limits,
                                    options.RevocationTrustPolicy,
                                    options.RequireRevocationSignatures,
                                    options.MinimumRsaKeySizeBits,
                                    options.AllowedEcCurves,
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
                            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_TIMESTAMPS", "Too many ArchiveTimeStamp elements.");

                        XmlCanonicalizationAlgorithm atsC14n = ReadOptionalC14nMethod(child, c14nAlg, options.AllowedCanonicalizationAlgorithms, out IReadOnlyList<string> atsInclusivePrefixes);
                        byte[] atsTokenDer = ReadEncapsulatedTimeStamp(child, limits);
                        XadesTimestampInfo unverifiedAts = XadesTimestampCodec.ParseTimestampToken(atsTokenDer, limits);
                        if (!Contains(options.AllowedDigestAlgorithms, unverifiedAts.DigestAlgorithm))
                            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_TST_DIGEST_DISALLOWED", "ArchiveTimeStamp uses a disallowed digest algorithm.");

                        byte[] expectedAtsImprint = packaging == XadesPackaging.Detached && detachedAtsHashers is not null && detachedAtsHashers.TryGetValue(childIndex, out IncrementalHash? prefed)
                            ? XadesXmlHelpers.ComputeArchiveTimestampImprintFromPrefedHasher(
                                signedXmlUtf8,
                                sigElem,
                                packaging,
                                prefed,
                                atsC14n,
                                usp,
                                exclusiveArchiveTimestampIndex: childIndex,
                                limits,
                                spRef.InclusiveNamespacePrefixes,
                                atsInclusivePrefixes,
                                sharedAtsBudget,
                                unsignedPropC14nCache,
                                cancellationToken)
                            : XadesXmlHelpers.ComputeArchiveTimestampImprint(
                                signedXmlUtf8,
                                sigElem,
                                packaging,
                                unverifiedAts.DigestAlgorithm,
                                atsC14n,
                                targetC14nAlg,
                                firstTargetRef.Transforms,
                                envelopingObjectId,
                                detachedPayload: null,
                                usp,
                                exclusiveArchiveTimestampIndex: childIndex,
                                limits,
                                firstTargetRef.InclusiveNamespacePrefixes,
                                spRef.InclusiveNamespacePrefixes,
                                atsInclusivePrefixes,
                                sharedAtsBudget,
                                unsignedPropC14nCache,
                                cancellationToken);

                        XadesTimestampInfo verifiedAts = XadesTimestampCodec.ParseAndValidateTimestampTokenCore(
                            atsTokenDer,
                            expectedAtsImprint,
                            options.AllowedDigestAlgorithms,
                            limits,
                            options.TimestampTrustPolicy,
                            options.TimestampTrustValidator,
                            options.MinimumRsaKeySizeBits,
                            options.EvaluationTimeUtc,
                            options.AllowedEcCurves);
                        verifiedArchiveTimestamps.Add(verifiedAts);
                        archiveTsIndices.Add(childIndex);
                    }
                    else
                    {
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_UNSIGNED_PROP", "Unexpected or unsupported child element inside xades:UnsignedSignatureProperties.");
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
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_LEVEL_NOT_MET", $"Signature satisfies {verifiedLevel}, below required {options.MinimumLevel}.");

            var verifiedRefUris = new string[targetRefs.Count + 1];
            for (int i = 0; i < targetRefs.Count; i++)
                verifiedRefUris[i] = targetRefs[i].Uri;
            verifiedRefUris[targetRefs.Count] = spRef.Uri;

            return new XadesVerificationResult(
                verifiedLevel,
                packaging,
                sigId,
                sigValId,
                signedPropsId,
                sigAlg,
                firstTargetRef.DigestAlgorithm,
                c14nAlg,
                verifiedSigner,
                claimedSigningTime,
                verifiedSigTimestamps,
                certValueCount,
                crlValueCount,
                ocspValueCount,
                verifiedArchiveTimestamps,
                firstTargetRef.Uri,
                verifiedRefUris,
                verifiedTargetXmlUtf8);
    }

    private static void VerifyPrehashedDetachedBinaryReferences(
        IReadOnlyList<ParsedReference> targetRefs,
        IReadOnlyCollection<string> expectedUris,
        IReadOnlyDictionary<(string Uri, XmlDigestAlgorithm Alg), ReadOnlyMemory<byte>> precomputedDigests)
    {
        var remaining = new HashSet<string>(expectedUris, StringComparer.Ordinal);
        for (int i = 0; i < targetRefs.Count; i++)
        {
            ParsedReference targetRef = targetRefs[i];
            if (!remaining.Remove(targetRef.Uri))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_URI_MISMATCH", "Detached reference URI does not match any expected container entry.");
            if (targetRef.Transforms.Count != 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached binary reference cannot declare transforms.");
            if (!precomputedDigests.TryGetValue((targetRef.Uri, targetRef.DigestAlgorithm), out ReadOnlyMemory<byte> actualDigest))
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_DIGEST_NOT_COMPUTED", "Digest for detached reference was not precomputed.");
            if (!CryptographicOperations.FixedTimeEquals(actualDigest.Span, targetRef.DigestBytes))
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TARGET_DIGEST_MISMATCH", "Detached target digest mismatch.");
        }
        if (remaining.Count != 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_TARGET_REFERENCE", "Not all expected container entries were covered by ds:Reference elements.");
    }

    private static void VerifyDetachedTargetReferences(
        IReadOnlyList<ParsedReference> targetRefs,
        IReadOnlyList<XmlDetachedResource> resources,
        XmlCanonicalizationAlgorithm defaultC14n,
        XadesVerificationOptions options,
        XadesLimits limits,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CancellationToken cancellationToken)
    {
        var byUri = new Dictionary<string, XmlDetachedResource>(resources.Count, StringComparer.Ordinal);
        for (int i = 0; i < resources.Count; i++)
            byUri[resources[i].ReferenceUri] = resources[i];

        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        for (int i = 0; i < targetRefs.Count; i++)
        {
            ParsedReference targetRef = targetRefs[i];
            if (!byUri.Remove(targetRef.Uri, out XmlDetachedResource? res))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_URI_MISMATCH", "Detached reference URI does not match any caller-supplied resource.");

            XmlCanonicalizationAlgorithm targetC14nAlg;
            switch (res.ContentKind)
            {
                case XmlDetachedContentKind.BinaryOctets:
                    if (targetRef.Transforms.Count != 0)
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached binary reference cannot declare transforms.");
                    targetC14nAlg = defaultC14n;
                    break;
                case XmlDetachedContentKind.Base64Text:
                    if (targetRef.Transforms.Count != 1 || targetRef.Transforms[0] != XmlTransformAlgorithm.Base64)
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached Base64 reference must declare Base64 transform.");
                    targetC14nAlg = defaultC14n;
                    break;
                case XmlDetachedContentKind.CanonicalizedXml:
                    targetC14nAlg = ResolveSingleC14nTransform(targetRef.Transforms, defaultC14n, options.AllowedCanonicalizationAlgorithms);
                    break;
                default:
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNSUPPORTED_DETACHED_KIND", "Unsupported detached content kind.");
            }

            XmlDetachedDigestResult digestResult;
            try
            {
                digestResult = res.ComputeDigest(
                    targetRef.DigestAlgorithm,
                    xmlLimits,
                    overrideInclusivePrefixes: res.ContentKind == XmlDetachedContentKind.CanonicalizedXml ? targetRef.InclusiveNamespacePrefixes ?? [] : null,
                    targetC14nAlg,
                    teeHashers,
                    cancellationToken);
            }
            catch (NotSupportedException ex)
            {
                throw new InvalidOperationException("Synchronous VerifyDetached does not support truly asynchronous Stream or PipeReader sources.", ex);
            }
            byte[] actualDigest = digestResult.Digest;

            if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TARGET_DIGEST_MISMATCH", "Detached target digest mismatch.");
        }

        if (byUri.Count != 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_TARGET_REFERENCE", "Not all caller-supplied detached resources were covered by ds:Reference elements.");
    }

    private static async ValueTask VerifyDetachedTargetReferencesAsync(
        IReadOnlyList<ParsedReference> targetRefs,
        IReadOnlyList<XmlDetachedResource> resources,
        XmlCanonicalizationAlgorithm defaultC14n,
        XadesVerificationOptions options,
        XadesLimits limits,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CancellationToken cancellationToken)
    {
        var byUri = new Dictionary<string, XmlDetachedResource>(resources.Count, StringComparer.Ordinal);
        for (int i = 0; i < resources.Count; i++)
            byUri[resources[i].ReferenceUri] = resources[i];

        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        for (int i = 0; i < targetRefs.Count; i++)
        {
            ParsedReference targetRef = targetRefs[i];
            if (!byUri.Remove(targetRef.Uri, out XmlDetachedResource? res))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_URI_MISMATCH", "Detached reference URI does not match any caller-supplied resource.");

            XmlCanonicalizationAlgorithm targetC14nAlg;
            switch (res.ContentKind)
            {
                case XmlDetachedContentKind.BinaryOctets:
                    if (targetRef.Transforms.Count != 0)
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached binary reference cannot declare transforms.");
                    targetC14nAlg = defaultC14n;
                    break;
                case XmlDetachedContentKind.Base64Text:
                    if (targetRef.Transforms.Count != 1 || targetRef.Transforms[0] != XmlTransformAlgorithm.Base64)
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Detached Base64 reference must declare Base64 transform.");
                    targetC14nAlg = defaultC14n;
                    break;
                case XmlDetachedContentKind.CanonicalizedXml:
                    targetC14nAlg = ResolveSingleC14nTransform(targetRef.Transforms, defaultC14n, options.AllowedCanonicalizationAlgorithms);
                    break;
                default:
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNSUPPORTED_DETACHED_KIND", "Unsupported detached content kind.");
            }

            XmlDetachedDigestResult digestResult = await res.ComputeDigestAsync(
                targetRef.DigestAlgorithm,
                xmlLimits,
                overrideInclusivePrefixes: res.ContentKind == XmlDetachedContentKind.CanonicalizedXml ? targetRef.InclusiveNamespacePrefixes ?? [] : null,
                targetC14nAlg,
                teeHashers,
                cancellationToken).ConfigureAwait(false);

            if (!CryptographicOperations.FixedTimeEquals(digestResult.Digest, targetRef.DigestBytes))
                throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TARGET_DIGEST_MISMATCH", "Detached target digest mismatch.");
        }

        if (byUri.Count != 0)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_TARGET_REFERENCE", "Not all caller-supplied detached resources were covered by ds:Reference elements.");
    }

    private static void VerifySingleXmlTargetReference(
        ReadOnlySpan<byte> signedXmlUtf8,
        StxDomDocument doc,
        XadesPackaging packaging,
        ParsedReference targetRef,
        List<XmlElementView> objectElems,
        XmlElementView qpObjectElem,
        XmlExpandedName[] sigPath,
        XmlCanonicalizationAlgorithm defaultC14n,
        XadesVerificationOptions options,
        XadesLimits limits,
        CancellationToken cancellationToken,
        out XmlCanonicalizationAlgorithm targetC14nAlg,
        out string? envelopingObjectId,
        out byte[] verifiedTargetXmlUtf8)
    {
        cancellationToken.ThrowIfCancellationRequested();
        envelopingObjectId = null;
        switch (packaging)
        {
            case XadesPackaging.Enveloped:
            {
                string? rootId = doc.RootElement.GetAttribute("Id");
                bool validUri = targetRef.Uri.Length == 0 || (!string.IsNullOrEmpty(rootId) && string.Equals(targetRef.Uri, "#" + rootId, StringComparison.Ordinal));
                if (!validUri)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_URI_MISMATCH", "Enveloped target reference URI must be empty or match root/@Id.");

                if (targetRef.Transforms.Count != 2 || targetRef.Transforms[0] != XmlTransformAlgorithm.EnvelopedSignature)
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Enveloped target reference must use [EnvelopedSignature, C14N].");
                if (!XadesConstants.TryMapTransformToCanonicalization(targetRef.Transforms[1], out targetC14nAlg) ||
                    !Contains(options.AllowedCanonicalizationAlgorithms, targetC14nAlg))
                {
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "Enveloped target canonicalization transform is disallowed.");
                }

                var rootName = new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri);
                (byte[] canonicalBytes, byte[] actualDigest) = XadesXmlHelpers.ComputeCanonicalBytesAndDigest(
                    signedXmlUtf8,
                    targetRef.DigestAlgorithm,
                    targetC14nAlg,
                    XmlTargetSelector.ForWholeDocument(rootName),
                    excludeEnvelopedSignature: true,
                    limits,
                    targetRef.InclusiveNamespacePrefixes,
                    cancellationToken);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                {
                    CryptographicOperations.ZeroMemory(canonicalBytes);
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TARGET_DIGEST_MISMATCH", "Enveloped target document digest mismatch.");
                }
                verifiedTargetXmlUtf8 = canonicalBytes;
                break;
            }

            case XadesPackaging.Enveloping:
            {
                if (targetRef.Uri.Length < 2 || targetRef.Uri[0] != '#')
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TARGET_URI_MISMATCH", "Enveloping target reference URI must be a same-document #ObjectId fragment.");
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
                    throw new XmlSecurityException(XmlSecurityFailureKind.TargetNotFound, "CXML_XADES_OBJECT_NOT_FOUND", "Enveloping target ds:Object not found.");

                envelopingObjectId = objId;
                targetC14nAlg = ResolveSingleC14nTransform(targetRef.Transforms, defaultC14n, options.AllowedCanonicalizationAlgorithms);
                (byte[] canonicalBytes, byte[] actualDigest) = XadesXmlHelpers.ComputeCanonicalBytesAndDigest(
                    signedXmlUtf8,
                    targetRef.DigestAlgorithm,
                    targetC14nAlg,
                    XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.DsObjectName, XmlIdAttributeRule.Id, sigPath),
                    excludeEnvelopedSignature: false,
                    limits,
                    targetRef.InclusiveNamespacePrefixes,
                    cancellationToken);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, targetRef.DigestBytes))
                {
                    CryptographicOperations.ZeroMemory(canonicalBytes);
                    throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_TARGET_DIGEST_MISMATCH", "Enveloping target ds:Object digest mismatch.");
                }
                verifiedTargetXmlUtf8 = canonicalBytes;
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(packaging));
        }
    }

    private static bool TryParseStrictXsdDateTimeWithZone(ReadOnlySpan<char> s, out DateTimeOffset resultUtc)
    {
        if (!XmlScalar.TryParseXsdDateTime(s, out DateTimeOffset parsed, requireTimezone: true))
        {
            resultUtc = default;
            return false;
        }

        resultUtc = parsed.ToUniversalTime();
        return true;
    }

    private static void VerifySigningCertificateV2(
        XmlElementView signedSigProps,
        X509Certificate2 verifiedCert,
        XadesVerificationOptions options,
        XadesLimits limits)
    {
        XmlElementView signingCertV2 = XadesXmlHelpers.FindDirectChild(signedSigProps, "SigningCertificateV2", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_MISSING_SIGNING_CERT_V2", "Missing mandatory xades:SigningCertificateV2.");

        XmlElementView certElem = XadesXmlHelpers.FindDirectChild(signingCertV2, "Cert", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_SIGNING_CERT_V2", "xades:SigningCertificateV2 is missing xades:Cert.");

        XmlElementView certDigestElem = XadesXmlHelpers.FindDirectChild(certElem, "CertDigest", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CERT_DIGEST", "xades:Cert is missing xades:CertDigest.");

        XmlElementView digestMethodElem = XadesXmlHelpers.FindDirectChild(certDigestElem, "DigestMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CERT_DIGEST", "xades:CertDigest is missing ds:DigestMethod.");

        XmlElementView digestValElem = XadesXmlHelpers.FindDirectChild(certDigestElem, "DigestValue", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CERT_DIGEST", "xades:CertDigest is missing ds:DigestValue.");

        string? algUri = digestMethodElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(algUri, out XmlDigestAlgorithm certDigestAlg) ||
            !Contains(options.AllowedDigestAlgorithms, certDigestAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_CERT_DIGEST", "SigningCertificateV2 uses a disallowed digest algorithm.");
        }

        byte[] claimedHash = XadesXmlHelpers.DecodeBase64Bounded(digestValElem.GetInnerText(), 128, "CXML_XADES_INVALID_BASE64");
        byte[] expectedHash = XadesConstants.ComputeHash(certDigestAlg, verifiedCert.RawDataMemory.Span);
        if (claimedHash.Length != expectedHash.Length || !CryptographicOperations.FixedTimeEquals(claimedHash, expectedHash))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SIGNING_CERT_DIGEST_MISMATCH", "SigningCertificateV2 CertDigest does not match trusted signer certificate.");

        // Validate mandatory DER IssuerSerialV2
        XmlElementView issuerSerialElem = XadesXmlHelpers.FindDirectChild(certElem, "IssuerSerialV2", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_ISSUER_SERIAL_V2", "xades:Cert is missing mandatory xades:IssuerSerialV2.");

        byte[] issuerSerialDer = XadesXmlHelpers.DecodeBase64Bounded(issuerSerialElem.GetInnerText(), limits.MaxCertificateDerBytes, "CXML_XADES_CERT_SIZE_INVALID");
        if (!XadesTimestampCodec.VerifyIssuerSerialMatches(issuerSerialDer, verifiedCert))
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_ISSUER_SERIAL_MISMATCH", "SigningCertificateV2 IssuerSerialV2 does not match trusted signer certificate.");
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
            certDer = XadesXmlHelpers.DecodeBase64Bounded(x509Cert.GetInnerText(), limits.MaxCertificateDerBytes, "CXML_XADES_CERT_SIZE_INVALID");
        }
        if (XadesXmlHelpers.FindDirectChild(keyInfo.Value, "KeyName", XadesConstants.XmlDsigNamespace) is { } kn)
            keyName = kn.GetInnerText();

        return certDer.Length > 0 || keyName is not null
            ? new XmlSignerHint(certDer, keyName)
            : XmlSignerHint.Empty;
    }

    private static ParsedReference ParseReference(XmlElementView refElem, XadesVerificationOptions options, XadesLimits limits)
    {
        string uri = refElem.GetAttribute("URI") ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_REF_URI", "ds:Reference is missing URI attribute.");
        string? type = refElem.GetAttribute("Type");

        var transforms = new List<XmlTransformAlgorithm>(2);
        bool hasTransformsElement = false;
        IReadOnlyList<string>? inclusivePrefixes = null;
        if (XadesXmlHelpers.FindDirectChild(refElem, "Transforms", XadesConstants.XmlDsigNamespace) is { } transformsElem)
        {
            hasTransformsElement = true;
            foreach (XmlElementView tElem in transformsElem.EnumerateElements())
            {
                if (!tElem.NamespaceUriEquals(XadesConstants.XmlDsigNamespace) || !tElem.LocalNameEquals("Transform"))
                    throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_TRANSFORM_CHILD", "Unexpected element inside ds:Transforms.");
                string? tAlgUri = tElem.GetAttribute("Algorithm");
                if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(tAlgUri, out XmlTransformAlgorithm tAlg))
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TRANSFORM", "Reference transform is unsupported or disallowed.");

                foreach (XmlElementView paramElem in tElem.EnumerateElements())
                {
                    if (tAlg is not (XmlTransformAlgorithm.ExclusiveC14n10WithoutComments or XmlTransformAlgorithm.ExclusiveC14n10WithComments))
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_TRANSFORM_CHILD", "Transform parameters are only permitted on Exclusive C14N transforms.");
                    if (!paramElem.NamespaceUriEquals(XadesConstants.ExcC14nNamespace) || !paramElem.LocalNameEquals("InclusiveNamespaces"))
                        throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_TRANSFORM_CHILD", "Unexpected parameter element inside Exclusive C14N transform.");
                    if (inclusivePrefixes is not null)
                        throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_INCLUSIVE_NAMESPACES", "Multiple ec:InclusiveNamespaces elements inside ds:Transform.");

                    inclusivePrefixes = ParseInclusiveNamespacePrefixList(paramElem.GetAttribute("PrefixList"));
                }

                transforms.Add(tAlg);
                if (transforms.Count > 4)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_TRANSFORMS", "Too many transforms on ds:Reference.");
            }
        }

        XmlElementView dmElem = XadesXmlHelpers.FindDirectChild(refElem, "DigestMethod", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_DIGEST_METHOD", "ds:Reference is missing ds:DigestMethod.");
        string? dAlgUri = dmElem.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(dAlgUri, out XmlDigestAlgorithm dAlg) ||
            !Contains(options.AllowedDigestAlgorithms, dAlg))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_DIGEST", "Reference digest algorithm is disallowed.");
        }

        XmlElementView dvElem = XadesXmlHelpers.FindDirectChild(refElem, "DigestValue", XadesConstants.XmlDsigNamespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_DIGEST_VALUE", "ds:Reference is missing ds:DigestValue.");
        byte[] digestBytes = XadesXmlHelpers.DecodeBase64Bounded(dvElem.GetInnerText(), 128, "CXML_XADES_INVALID_BASE64");
        if (digestBytes.Length != XadesConstants.GetDigestLength(dAlg))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_BAD_DIGEST_LENGTH", "Reference DigestValue length does not match declared algorithm.");

        return new ParsedReference(uri, type, transforms, dAlg, digestBytes, inclusivePrefixes, hasTransformsElement);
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
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_PREFIX_LIST", "Invalid Exclusive C14N PrefixList token.");
            if (seen.Add(token))
                result.Add(token);
        }
        return result;
    }

    private static XmlCanonicalizationAlgorithm ResolveSingleC14nTransform(
        IReadOnlyList<XmlTransformAlgorithm> transforms,
        XmlCanonicalizationAlgorithm fallback,
        IReadOnlyList<XmlCanonicalizationAlgorithm> allowlist)
    {
        if (transforms.Count == 0)
            return fallback;
        if (transforms.Count != 1 || !XadesConstants.TryMapTransformToCanonicalization(transforms[0], out XmlCanonicalizationAlgorithm alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_TRANSFORM_MISMATCH", "Expected a single canonicalization transform.");
        if (!Contains(allowlist, alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "Canonicalization transform is disallowed.");
        return alg;
    }

    private static XmlCanonicalizationAlgorithm ReadOptionalC14nMethod(
        XmlElementView timestampElem,
        XmlCanonicalizationAlgorithm defaultAlg,
        IReadOnlyList<XmlCanonicalizationAlgorithm> allowlist,
        out IReadOnlyList<string> inclusivePrefixes)
    {
        XmlElementView? c14nElem = XadesXmlHelpers.FindDirectChild(timestampElem, "CanonicalizationMethod", XadesConstants.XmlDsigNamespace);
        if (c14nElem is null)
        {
            inclusivePrefixes = [];
            return defaultAlg;
        }
        string? uri = c14nElem.Value.GetAttribute("Algorithm");
        if (!XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uri, out XmlCanonicalizationAlgorithm alg) || !Contains(allowlist, alg))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "Timestamp canonicalization algorithm is disallowed.");
        inclusivePrefixes = ParseC14nInclusivePrefixes(c14nElem.Value, alg);
        return alg;
    }

    private static IReadOnlyList<string> ParseC14nInclusivePrefixes(XmlElementView c14nElem, XmlCanonicalizationAlgorithm c14nAlg)
    {
        IReadOnlyList<string>? inclusivePrefixes = null;
        foreach (XmlElementView paramElem in c14nElem.EnumerateElements())
        {
            if (!XadesXmlHelpers.IsExclusiveCanonicalization(c14nAlg))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_C14N_CHILD", "CanonicalizationMethod parameters are only permitted for Exclusive C14N.");
            if (!paramElem.NamespaceUriEquals(XadesConstants.ExcC14nNamespace) || !paramElem.LocalNameEquals("InclusiveNamespaces"))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_C14N_CHILD", "Unexpected parameter element inside CanonicalizationMethod.");
            if (inclusivePrefixes is not null)
                throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_INCLUSIVE_NAMESPACES", "Multiple ec:InclusiveNamespaces elements inside CanonicalizationMethod.");
            inclusivePrefixes = ParseInclusiveNamespacePrefixList(paramElem.GetAttribute("PrefixList"));
        }
        return inclusivePrefixes ?? [];
    }

    private static XmlSignatureMethodParameters? ParseSignatureMethodParameters(
        XmlElementView sigMethodElem,
        string sigMethodUri,
        IXmlSignatureAlgorithmProvider? customSigProv)
    {
        bool allowsParams = customSigProv is not null && customSigProv.AllowsSignatureMethodParameters(sigMethodUri);
        byte[]? contextBytes = null;
        foreach (XmlElementView child in sigMethodElem.EnumerateElements())
        {
            if (!allowsParams)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_SIG_PARAMS", "Unexpected child parameter element inside ds:SignatureMethod.");

            if (!child.NamespaceUriEquals(XadesConstants.XmlDsigMore2026Namespace) || !child.LocalNameEquals("SignatureContext"))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNEXPECTED_SIG_PARAMS", "Unexpected child parameter element inside ds:SignatureMethod.");

            if (contextBytes is not null)
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_DUPLICATE_SIG_CONTEXT", "Multiple dsig-more:SignatureContext elements inside ds:SignatureMethod.");

            foreach (XmlElementView _ in child.EnumerateElements())
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_UNEXPECTED_SIG_PARAMS", "dsig-more:SignatureContext cannot contain child elements.");

            contextBytes = XadesXmlHelpers.DecodeBase64Bounded(child.GetInnerText(), 255, "CXML_XADES_LIMIT_SIGNATURE_CONTEXT");
        }

        return contextBytes is not null ? new XmlSignatureMethodParameters(contextBytes) : null;
    }

    private static byte[] ReadEncapsulatedTimeStamp(XmlElementView timestampElem, XadesLimits limits)
    {
        XmlElementView encap = XadesXmlHelpers.FindDirectChild(timestampElem, "EncapsulatedTimeStamp", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_ENCAPSULATED_TST", "Timestamp element is missing xades:EncapsulatedTimeStamp.");
        return XadesXmlHelpers.DecodeBase64Bounded(encap.GetInnerText(), limits.MaxTimestampDerBytes, "CXML_XADES_TST_SIZE_INVALID");
    }

    private static bool VerifyXmlDsig(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> sigBytes,
        XmlSignatureAlgorithm algorithm,
        X509Certificate2 cert,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves)
    {
        if (!XmlSignatureCrypto.IsCertificateKeyCompatible(cert, algorithm))
            return false;

        try
        {
            if (XmlSignatureCrypto.IsRsaAlgorithm(algorithm))
                return XmlSignatureCrypto.VerifyData(canonicalSignedInfo, sigBytes, algorithm, cert, minimumRsaKeySizeBits);

            if (XmlSignatureCrypto.IsEcdsaAlgorithm(algorithm))
            {
                HashAlgorithmName hashAlg = XadesConstants.GetHashAlgorithmName(algorithm);
                using ECDsa? ecdsa = cert.GetECDsaPublicKey();
                if (ecdsa is null)
                    return false;
                try
                {
                    XadesSigner.ValidateEcdsaCurve(ecdsa, algorithm);
                    ECParameters ecParams = ecdsa.ExportParameters(includePrivateParameters: false);
                    var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, allowedEcCurves);
                    if (!keyPolicy.IsEcCurveAllowed(ecParams.Curve.Oid?.Value))
                        return false;
                }
                catch (XmlSecurityException)
                {
                    return false;
                }
                int expectedLen = XmlSignatureCrypto.GetExpectedEcdsaSignatureByteLength(algorithm);
                return sigBytes.Length == expectedLen && ecdsa.VerifyData(canonicalSignedInfo, sigBytes, hashAlg, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }

            return false;
        }
        catch (CryptographicException)
        {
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
        byte[] DigestBytes,
        IReadOnlyList<string>? InclusiveNamespacePrefixes = null,
        bool HasTransformsElement = false);
}
