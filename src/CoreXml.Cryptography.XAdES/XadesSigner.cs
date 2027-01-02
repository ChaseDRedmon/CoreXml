using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Dom;
using StxDomDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.Cryptography.XAdES;

/// <summary>
/// Offline-first ETSI EN 319 132-1 V1.3.1 XAdES Baseline signer supporting
/// <see cref="XadesLevel.BaselineB"/>, <see cref="XadesLevel.BaselineT"/>,
/// <see cref="XadesLevel.BaselineLT"/>, and <see cref="XadesLevel.BaselineLTA"/>
/// across <see cref="XadesPackaging.Enveloped"/>, <see cref="XadesPackaging.Detached"/>,
/// and <see cref="XadesPackaging.Enveloping"/> modes.
/// </summary>
public static class XadesSigner
{
    private const int DefaultMaxWriteNameLength = 4096;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;

    /// <summary>
    /// Signs an XML payload using XAdES <see cref="XadesPackaging.Enveloped"/> or <see cref="XadesPackaging.Enveloping"/> packaging.
    /// For detached signatures, use <see cref="SignDetachedAsync(string, ReadOnlyMemory{byte}, XmlDetachedContentKind, XmlSigningCredentials, XadesSigningOptions?, CancellationToken)"/>
    /// or <see cref="SignDetachedAsync(IReadOnlyList{XmlDetachedResource}, XmlSigningCredentials, XadesSigningOptions?, CancellationToken)"/>.
    /// </summary>
    public static ValueTask<byte[]> SignAsync(
        ReadOnlyMemory<byte> xmlPayloadUtf8,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        XadesSigningOptions effective = options ?? new XadesSigningOptions();
        if (effective.Packaging == XadesPackaging.Detached)
            throw new ArgumentException("Use SignDetachedAsync for detached XAdES signatures.", nameof(options));

        return SignCoreReturningBytesAsync(xmlPayloadUtf8, detachedResources: null, credentials, effective, cancellationToken);
    }

    /// <summary>
    /// Signs an XML payload using XAdES <see cref="XadesPackaging.Enveloped"/> or <see cref="XadesPackaging.Enveloping"/> packaging,
    /// writing the resulting UTF-8 XML directly into <paramref name="destination"/>.
    /// </summary>
    public static ValueTask SignAsync(
        IBufferWriter<byte> destination,
        ReadOnlyMemory<byte> xmlPayloadUtf8,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(credentials);
        XadesSigningOptions effective = options ?? new XadesSigningOptions();
        if (effective.Packaging == XadesPackaging.Detached)
            throw new ArgumentException("Use SignDetachedAsync for detached XAdES signatures.", nameof(options));

        return SignCoreToBufferAsync(destination, xmlPayloadUtf8, detachedResources: null, credentials, effective, cancellationToken);
    }

    /// <summary>
    /// Signs a caller-supplied detached resource (binary octets, Base64 text, or XML) using XAdES <see cref="XadesPackaging.Detached"/> packaging.
    /// </summary>
    public static ValueTask<byte[]> SignDetachedAsync(
        string referenceUri,
        ReadOnlyMemory<byte> content,
        XmlDetachedContentKind contentKind,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        XmlDetachedResource detached = ValidateSingleDetachedResource(referenceUri, content, contentKind, credentials, options, out XadesSigningOptions effective);
        return SignCoreReturningBytesAsync(xmlPayloadUtf8: ReadOnlyMemory<byte>.Empty, detachedResources: [detached], credentials, effective, cancellationToken);
    }

    /// <summary>
    /// Signs a caller-supplied detached resource (binary octets, Base64 text, or XML) using XAdES <see cref="XadesPackaging.Detached"/> packaging,
    /// writing the resulting UTF-8 XML directly into <paramref name="destination"/>.
    /// </summary>
    public static ValueTask SignDetachedAsync(
        IBufferWriter<byte> destination,
        string referenceUri,
        ReadOnlyMemory<byte> content,
        XmlDetachedContentKind contentKind,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        XmlDetachedResource detached = ValidateSingleDetachedResource(referenceUri, content, contentKind, credentials, options, out XadesSigningOptions effective);
        return SignCoreToBufferAsync(destination, xmlPayloadUtf8: ReadOnlyMemory<byte>.Empty, detachedResources: [detached], credentials, effective, cancellationToken);
    }

    /// <summary>
    /// Signs one or more caller-supplied detached resources (binary octets, Base64 text, or XML, including streaming sources)
    /// using XAdES <see cref="XadesPackaging.Detached"/> packaging. All resources are bound by <c>ds:Reference</c> elements
    /// and covered by <c>xades141:ArchiveTimeStamp</c> for <see cref="XadesLevel.BaselineLTA"/>.
    /// </summary>
    public static ValueTask<byte[]> SignDetachedAsync(
        IReadOnlyList<XmlDetachedResource> resources,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(credentials);
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));

        XadesSigningOptions effective = options ?? new XadesSigningOptions { Packaging = XadesPackaging.Detached };
        if (effective.Packaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.Packaging must be XadesPackaging.Detached for SignDetachedAsync.", nameof(options));

        ValidateDetachedResourceList(resources, effective.Limits);

        return SignCoreReturningBytesAsync(xmlPayloadUtf8: ReadOnlyMemory<byte>.Empty, resources, credentials, effective, cancellationToken);
    }

    /// <summary>
    /// Signs one or more caller-supplied detached resources (binary octets, Base64 text, or XML, including streaming sources)
    /// using XAdES <see cref="XadesPackaging.Detached"/> packaging, writing the resulting UTF-8 XML directly into <paramref name="destination"/>.
    /// </summary>
    public static ValueTask SignDetachedAsync(
        IBufferWriter<byte> destination,
        IReadOnlyList<XmlDetachedResource> resources,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(credentials);
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));

        XadesSigningOptions effective = options ?? new XadesSigningOptions { Packaging = XadesPackaging.Detached };
        if (effective.Packaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.Packaging must be XadesPackaging.Detached for SignDetachedAsync.", nameof(options));

        ValidateDetachedResourceList(resources, effective.Limits);

        return SignCoreToBufferAsync(destination, xmlPayloadUtf8: ReadOnlyMemory<byte>.Empty, resources, credentials, effective, cancellationToken);
    }

    private static XmlDetachedResource ValidateSingleDetachedResource(
        string referenceUri,
        ReadOnlyMemory<byte> content,
        XmlDetachedContentKind contentKind,
        XmlSigningCredentials credentials,
        XadesSigningOptions? options,
        out XadesSigningOptions effective)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceUri);
        ArgumentNullException.ThrowIfNull(credentials);
        if (referenceUri[0] == '#')
            throw new ArgumentException("Detached reference URI cannot start with '#'.", nameof(referenceUri));
        if (referenceUri.Length > 2048 || ContainsWhitespaceOrControl(referenceUri))
            throw new ArgumentException("Detached reference URI must be <= 2048 chars without whitespace or control characters.", nameof(referenceUri));
        if (content.IsEmpty)
            throw new ArgumentException("Detached content cannot be empty.", nameof(content));

        effective = options ?? new XadesSigningOptions { Packaging = XadesPackaging.Detached };
        if (effective.Packaging != XadesPackaging.Detached)
            throw new ArgumentException("Options.Packaging must be XadesPackaging.Detached for SignDetachedAsync.", nameof(options));

        return contentKind switch
        {
            XmlDetachedContentKind.BinaryOctets => XmlDetachedResource.FromBinary(referenceUri, content),
            XmlDetachedContentKind.Base64Text => XmlDetachedResource.FromBase64(referenceUri, content),
            XmlDetachedContentKind.CanonicalizedXml => XmlDetachedResource.FromXml(referenceUri, content),
            _ => throw new ArgumentOutOfRangeException(nameof(contentKind), "Unsupported detached content kind."),
        };
    }

    private static async ValueTask<byte[]> SignCoreReturningBytesAsync(
        ReadOnlyMemory<byte> xmlPayloadUtf8,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        XmlSigningCredentials credentials,
        XadesSigningOptions options,
        CancellationToken cancellationToken)
    {
        byte[]? result = await SignCoreAsync(destination: null, xmlPayloadUtf8, detachedResources, credentials, options, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    private static async ValueTask SignCoreToBufferAsync(
        IBufferWriter<byte> destination,
        ReadOnlyMemory<byte> xmlPayloadUtf8,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        XmlSigningCredentials credentials,
        XadesSigningOptions options,
        CancellationToken cancellationToken)
    {
        _ = await SignCoreAsync(destination, xmlPayloadUtf8, detachedResources, credentials, options, cancellationToken).ConfigureAwait(false);
    }

    internal static void ValidateDetachedResourceList(IReadOnlyList<XmlDetachedResource> resources, XadesLimits limits)
    {
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));
        if (resources.Count >= limits.MaxReferences || resources.Count + 1 > limits.MaxReferences)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_REFERENCES", "Detached resource count plus SignedProperties reference exceeds Limits.MaxReferences.");

        var seenUris = new HashSet<string>(resources.Count, StringComparer.Ordinal);
        for (int i = 0; i < resources.Count; i++)
        {
            XmlDetachedResource? res = resources[i] ?? throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Detached resource at index {i} is null."), nameof(resources));
            string uri = res.ReferenceUri;
            if (string.IsNullOrWhiteSpace(uri))
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Detached resource at index {i} has an empty URI."), nameof(resources));
            if (uri[0] == '#')
                throw new ArgumentException("Detached reference URI cannot start with '#'.", nameof(resources));
            if (uri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("MIME Content-ID ('cid:') reference URIs are not permitted in XAdES detached signatures.", nameof(resources));
            if (uri.Length > 2048 || ContainsWhitespaceOrControl(uri))
                throw new ArgumentException("Detached reference URI must be <= 2048 chars without whitespace or control characters.", nameof(resources));
            if (!seenUris.Add(uri))
                throw new ArgumentException($"Duplicate detached reference URI '{uri}'.", nameof(resources));
        }
    }

    private static async ValueTask<byte[]?> SignCoreAsync(
        IBufferWriter<byte>? destination,
        ReadOnlyMemory<byte> xmlPayloadUtf8,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        XmlSigningCredentials credentials,
        XadesSigningOptions options,
        CancellationToken cancellationToken)
    {
        ValidateSigningOptions(options, credentials);
        cancellationToken.ThrowIfCancellationRequested();

        X509Certificate2 signerCert = credentials.Certificate!;
        XadesLimits limits = options.Limits;
        XmlCanonicalizationAlgorithm c14nAlg = options.CanonicalizationAlgorithm;
        XmlSignatureAlgorithm sigAlg = options.SignatureAlgorithm;
        XmlDigestAlgorithm digestAlg = options.DigestAlgorithm;
        DateTimeOffset signingTimeUtc = (options.SigningTimeUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        string? rootLocalName = null;
        string? rootNamespaceUri = null;
        ReadOnlyMemory<byte> envelopedBodyWithoutDecl = ReadOnlyMemory<byte>.Empty;

        if (options.Packaging is XadesPackaging.Enveloped or XadesPackaging.Enveloping)
        {
            if (xmlPayloadUtf8.IsEmpty)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_EMPTY_INPUT", "XML payload cannot be empty.");
            if (xmlPayloadUtf8.Length > limits.MaxInputBytes)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_INPUT_BYTES", "XML payload exceeds configured limit.");

            using StxDomDocument payloadDoc = XadesXmlHelpers.ParseDocumentBounded(xmlPayloadUtf8.Span, limits);
            usedIds = XadesXmlHelpers.CollectAndValidateAllIds(payloadDoc, limits);
            rootLocalName = payloadDoc.RootElement.LocalName;
            rootNamespaceUri = payloadDoc.RootElement.NamespaceUri;
            if (options.Packaging == XadesPackaging.Enveloping)
            {
                ReadOnlySpan<byte> stripped = XadesXmlHelpers.StripLeadingBomAndXmlDeclaration(xmlPayloadUtf8.Span);
                envelopedBodyWithoutDecl = stripped.ToArray();
            }
        }

        string sigId = options.SignatureId ?? GenerateUniqueId(usedIds, "xmldsig-");
        if (options.SignatureId is not null)
            XadesXmlHelpers.ValidateAndReserveId(usedIds, sigId, nameof(options));

        string sigValId = options.SignatureValueId ?? GenerateUniqueId(usedIds, "xmldsig-sigval-");
        if (options.SignatureValueId is not null)
            XadesXmlHelpers.ValidateAndReserveId(usedIds, sigValId, nameof(options));

        string signedPropsId = options.SignedPropertiesId ?? GenerateUniqueId(usedIds, "xades-signedprops-");
        if (options.SignedPropertiesId is not null)
            XadesXmlHelpers.ValidateAndReserveId(usedIds, signedPropsId, nameof(options));

        string? qpId = options.QualifyingPropertiesId;
        if (qpId is not null)
            XadesXmlHelpers.ValidateAndReserveId(usedIds, qpId, nameof(options));

        string? envelopingObjectId = null;
        XmlTransformAlgorithm c14nTransform = XadesConstants.MapCanonicalizationToTransform(c14nAlg);
        var targetRefSpecs = new List<XadesTargetReferenceSpec>(
            detachedResources?.Count ?? 1);
        string firstTargetRefUri;
        XmlTransformAlgorithm[] firstTargetTransforms;

        switch (options.Packaging)
        {
            case XadesPackaging.Enveloped:
                firstTargetRefUri = string.Empty;
                firstTargetTransforms = [XmlTransformAlgorithm.EnvelopedSignature, c14nTransform];
                break;

            case XadesPackaging.Enveloping:
                envelopingObjectId = options.EnvelopingObjectId ?? GenerateUniqueId(usedIds, "xmldsig-obj-");
                if (options.EnvelopingObjectId is not null)
                    XadesXmlHelpers.ValidateAndReserveId(usedIds, envelopingObjectId, nameof(options));
                firstTargetRefUri = "#" + envelopingObjectId;
                firstTargetTransforms = [c14nTransform];
                break;

            case XadesPackaging.Detached:
            {
                firstTargetRefUri = detachedResources![0].ReferenceUri;
                firstTargetTransforms = GetDetachedTransforms(detachedResources[0].ContentKind, c14nTransform);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(options));
        }

        // Validate DataObjectFormat.ObjectReference if explicitly provided for multi-resource detached signing.
        if (options.DataObjectFormat?.ObjectReference is { } explicitObjRef && options.Packaging == XadesPackaging.Detached)
        {
            bool foundMatch = false;
            for (int i = 0; i < detachedResources!.Count; i++)
            {
                if (string.Equals(detachedResources[i].ReferenceUri, explicitObjRef, StringComparison.Ordinal))
                {
                    foundMatch = true;
                    break;
                }
            }
            if (!foundMatch)
                throw new ArgumentException($"DataObjectFormat.ObjectReference '{explicitObjRef}' does not match any detached resource URI.", nameof(options));
        }

        // 1. Build QualifyingProperties XML (with SigningTime, SigningCertificateV2, optional DataObjectFormat).
        byte[] qpXml = XadesXmlHelpers.BuildQualifyingPropertiesXml(
            sigId,
            signedPropsId,
            qpId,
            signingTimeUtc,
            signerCert,
            digestAlg,
            firstTargetRefUri,
            options.DataObjectFormat,
            limits);

        // 2. Compute target reference digest(s). For Detached B-LTA, tee transformed bytes in 1 streaming pass into atsDataHasher.
        XmlDigestAlgorithm atsDigestAlg = options.ArchiveTimestampDigestAlgorithm ?? digestAlg;
        IncrementalHash? detachedAtsDataHasher = null;
        if (options.Packaging == XadesPackaging.Detached && options.Level >= XadesLevel.BaselineLTA)
        {
            if (!XadesConstants.IsAllowedDigestAlgorithm(atsDigestAlg))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TST_DIGEST", "Archive timestamp digest algorithm is disallowed.");
            detachedAtsDataHasher = IncrementalHash.CreateHash(XadesConstants.GetHashAlgorithmName(atsDigestAlg));
        }

        try
        {
            byte[]? envelopingObjXml = null;
            switch (options.Packaging)
            {
                case XadesPackaging.Enveloped:
                {
                    var rootName = new XmlExpandedName(rootLocalName!, rootNamespaceUri!);
                    byte[] targetDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                        xmlPayloadUtf8.Span,
                        digestAlg,
                        c14nAlg,
                        XmlTargetSelector.ForWholeDocument(rootName),
                        excludeEnvelopedSignature: false,
                        limits,
                        cancellationToken);
                    targetRefSpecs.Add(new XadesTargetReferenceSpec(firstTargetRefUri, targetDigest, firstTargetTransforms));
                    break;
                }

                case XadesPackaging.Enveloping:
                {
                    envelopingObjXml = BuildEnvelopingObjectXml(envelopingObjectId!, envelopedBodyWithoutDecl.Span);
                    // Digest in standalone enveloping wrapper context (matches verifier's canonicalization of <ds:Object>).
                    using var provisionalEnvBuf = new XmlPooledBufferWriter(Math.Max(2048, envelopingObjXml.Length + qpXml.Length + 1024), zeroBuffersOnDispose: true);
                    WriteProvisionalSignatureDocument(
                        provisionalEnvBuf,
                        sigId,
                        signedInfoXml: [],
                        sigValId,
                        sigValueBytes: [],
                        keyInfoCert: null,
                        envelopingObjXml,
                        qpXml,
                        limits);
                    byte[] targetDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                        provisionalEnvBuf.WrittenSpan,
                        digestAlg,
                        c14nAlg,
                        XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.DsObjectName, XmlIdAttributeRule.Id, [XadesXmlHelpers.DsSignatureName]),
                        excludeEnvelopedSignature: false,
                        limits,
                        cancellationToken);
                    targetRefSpecs.Add(new XadesTargetReferenceSpec(firstTargetRefUri, targetDigest, firstTargetTransforms));
                    break;
                }

                case XadesPackaging.Detached:
                {
                    XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
                    if (limits.MaxDetachedPayloadBytes is { } payloadMax)
                    {
                        if (payloadMax <= 0 || payloadMax > int.MaxValue - 1024)
                            throw new ArgumentOutOfRangeException(nameof(options), "Limits.MaxDetachedPayloadBytes must be between 1 and int.MaxValue - 1024.");
                        int detachedMax = (int)payloadMax;
                        xmlLimits = xmlLimits with
                        {
                            MaxInputBytes = detachedMax,
                            MaxDecodedBase64Bytes = detachedMax,
                            MaxExpandedCanonicalBytes = detachedMax,
                        };
                    }
                    IReadOnlyList<IncrementalHash>? tee = detachedAtsDataHasher is not null ? [detachedAtsDataHasher] : null;
                    for (int i = 0; i < detachedResources!.Count; i++)
                    {
                        XmlDetachedResource res = detachedResources[i];
                        IReadOnlyList<string>? inclusivePrefixes = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                            ? res.InclusiveNamespacePrefixes
                            : null;
                        if (inclusivePrefixes is not null &&
                            c14nAlg is not (XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments))
                        {
                            throw new ArgumentException("InclusiveNamespacePrefixes require Exclusive C14N canonicalization on detached CanonicalizedXml resources.", nameof(options));
                        }

                        XmlTransformAlgorithm[] transforms = GetDetachedTransforms(res.ContentKind, c14nTransform);
                        XmlDetachedDigestResult digestResult = await res.ComputeDigestAsync(
                            digestAlg,
                            xmlLimits,
                            overrideInclusivePrefixes: null,
                            c14nAlg,
                            tee,
                            cancellationToken).ConfigureAwait(false);
                        targetRefSpecs.Add(new XadesTargetReferenceSpec(res.ReferenceUri, digestResult.Digest, transforms, inclusivePrefixes));
                    }
                    break;
                }

                default:
                    throw new ArgumentOutOfRangeException(nameof(options));
            }

            // 3. Build provisional document to canonicalize SignedProperties in its exact final namespace/ancestor context.
            byte[] signedPropsDigest;
            XmlExpandedName[] sigPath;
            using (var provisionalSpBuf = new XmlPooledBufferWriter(Math.Max(2048, (envelopingObjXml?.Length ?? 0) + qpXml.Length + 1024), zeroBuffersOnDispose: true))
            {
                WriteProvisionalSignatureDocument(
                    provisionalSpBuf,
                    sigId,
                    signedInfoXml: [],
                    sigValId,
                    sigValueBytes: [],
                    keyInfoCert: null,
                    envelopingObjXml,
                    qpXml,
                    limits);

                if (options.Packaging == XadesPackaging.Enveloped)
                {
                    using StxDomDocument hostDoc = XadesXmlHelpers.ParseDocumentBounded(xmlPayloadUtf8.Span, limits);
                    byte[] provisionalHost = XadesXmlHelpers.SpliceBeforeRootClose(xmlPayloadUtf8.Span, hostDoc.RootElement, provisionalSpBuf.WrittenSpan);
                    sigPath = [new XmlExpandedName(rootLocalName!, rootNamespaceUri!), XadesXmlHelpers.DsSignatureName];
                    XmlExpandedName[] spAncestors = [.. sigPath, XadesXmlHelpers.DsObjectName, XadesXmlHelpers.XadesQualifyingPropertiesName];
                    XadesLimits provLimits = EnsureLimitForProvisional(limits, provisionalHost.Length);
                    signedPropsDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                        provisionalHost,
                        digestAlg,
                        c14nAlg,
                        XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.XadesSignedPropertiesName, XmlIdAttributeRule.Id, spAncestors),
                        excludeEnvelopedSignature: false,
                        provLimits,
                        cancellationToken);
                }
                else
                {
                    sigPath = [XadesXmlHelpers.DsSignatureName];
                    XmlExpandedName[] spAncestors = [.. sigPath, XadesXmlHelpers.DsObjectName, XadesXmlHelpers.XadesQualifyingPropertiesName];
                    signedPropsDigest = XadesXmlHelpers.ComputeCanonicalDigest(
                        provisionalSpBuf.WrittenSpan,
                        digestAlg,
                        c14nAlg,
                        XmlTargetSelector.ForIdentifiedElement(XadesXmlHelpers.XadesSignedPropertiesName, XmlIdAttributeRule.Id, spAncestors),
                        excludeEnvelopedSignature: false,
                        limits,
                        cancellationToken);
                }
            }

            // 4. Build SignedInfo XML and canonicalize in exact final context before signing.
            byte[] currentDoc;
            using (var signedInfoBuf = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true))
            {
                WriteSignedInfoFragment(
                    signedInfoBuf,
                    c14nAlg,
                    sigAlg,
                    digestAlg,
                    targetRefSpecs,
                    signedPropsId,
                    signedPropsDigest,
                    c14nAlg,
                    limits,
                    options.SignatureAlgorithmUri);

                byte[] canonicalSignedInfo;
                using (var provisionalSiBuf = new XmlPooledBufferWriter(Math.Max(2048, signedInfoBuf.WrittenCount + 1024), zeroBuffersOnDispose: true))
                {
                    WriteProvisionalSignatureDocument(
                        provisionalSiBuf,
                        sigId,
                        signedInfoBuf.WrittenSpan,
                        sigValId,
                        sigValueBytes: [],
                        keyInfoCert: null,
                        envelopingObjectXml: [],
                        qpXml: [],
                        limits);

                    if (options.Packaging == XadesPackaging.Enveloped)
                    {
                        using StxDomDocument hostDoc = XadesXmlHelpers.ParseDocumentBounded(xmlPayloadUtf8.Span, limits);
                        byte[] provisionalHost = XadesXmlHelpers.SpliceBeforeRootClose(xmlPayloadUtf8.Span, hostDoc.RootElement, provisionalSiBuf.WrittenSpan);
                        XadesLimits provLimits = EnsureLimitForProvisional(limits, provisionalHost.Length);
                        canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                            provisionalHost,
                            new XmlCanonicalizationOptions
                            {
                                Algorithm = c14nAlg,
                                TargetSelector = XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignedInfoName, sigPath),
                                Limits = provLimits.ToXmlSecurityLimits(),
                            },
                            cancellationToken);
                    }
                    else
                    {
                        canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                            provisionalSiBuf.WrittenSpan,
                            new XmlCanonicalizationOptions
                            {
                                Algorithm = c14nAlg,
                                TargetSelector = XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignedInfoName, sigPath),
                                Limits = limits.ToXmlSecurityLimits(),
                            },
                            cancellationToken);
                    }
                }

                // 5. Sign canonical SignedInfo (RSA-PKCS1 / RSA-PSS / ECDSA IEEE P1363 / URI-keyed provider).
                byte[] sigBytes;
                if (!string.IsNullOrEmpty(options.SignatureAlgorithmUri) &&
                    options.CryptoProviders.TryGetSignatureProvider(options.SignatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? customSigProv) &&
                    customSigProv is not null)
                {
                    if (!customSigProv.IsSupportedOnCurrentPlatform(options.SignatureAlgorithmUri))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE", "The registered signature algorithm provider is not supported on the current platform.");
                    var keyPolicy = new XmlKeyConstraintPolicy(options.MinimumRsaKeySizeBits, options.AllowedEcCurves);
                    try
                    {
                        customSigProv.ValidateSigningKey(options.SignatureAlgorithmUri, credentials, keyPolicy);
                        sigBytes = customSigProv.Sign(canonicalSignedInfo, options.SignatureAlgorithmUri, credentials);
                    }
                    catch (XmlSecurityException)
                    {
                        throw;
                    }
                    catch (CryptographicException ex)
                    {
                        throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SIGN_FAILED", "Signature provider failed during signing.", ex);
                    }

                    if (sigBytes is null || !customSigProv.IsSignatureLengthValid(options.SignatureAlgorithmUri, sigBytes.Length, keyPolicy))
                    {
                        if (sigBytes is not null)
                            CryptographicOperations.ZeroMemory(sigBytes);
                        throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_XADES_SIGN_FAILED", "Signature provider returned an invalid signature length.");
                    }
                }
                else
                {
                    sigBytes = SignXmlDsig(canonicalSignedInfo, sigAlg, credentials, options.MinimumRsaKeySizeBits, options.AllowedEcCurves);
                }

                // 6. Emit final XAdES-B-B XML.
                if (destination is not null && options.Level == XadesLevel.BaselineB && options.Packaging != XadesPackaging.Enveloped)
                {
                    WriteProvisionalSignatureDocument(
                        destination,
                        sigId,
                        signedInfoBuf.WrittenSpan,
                        sigValId,
                        sigBytes,
                        options.IncludeKeyInfoCertificate ? signerCert : null,
                        envelopingObjXml,
                        qpXml,
                        limits);
                    return null;
                }

                using var finalSigBuf = new XmlPooledBufferWriter(Math.Max(2048, signedInfoBuf.WrittenCount + (envelopingObjXml?.Length ?? 0) + qpXml.Length + 1024), zeroBuffersOnDispose: true);
                WriteProvisionalSignatureDocument(
                    finalSigBuf,
                    sigId,
                    signedInfoBuf.WrittenSpan,
                    sigValId,
                    sigBytes,
                    options.IncludeKeyInfoCertificate ? signerCert : null,
                    envelopingObjXml,
                    qpXml,
                    limits);

                if (options.Packaging == XadesPackaging.Enveloped)
                {
                    using StxDomDocument hostDoc = XadesXmlHelpers.ParseDocumentBounded(xmlPayloadUtf8.Span, limits);
                    currentDoc = XadesXmlHelpers.SpliceBeforeRootClose(xmlPayloadUtf8.Span, hostDoc.RootElement, finalSigBuf.WrittenSpan);
                }
                else
                {
                    currentDoc = finalSigBuf.WrittenSpan.ToArray();
                }
            }

            if (options.Level == XadesLevel.BaselineB)
            {
                if (destination is not null)
                {
                    destination.Write(currentDoc);
                    CryptographicOperations.ZeroMemory(currentDoc);
                    return null;
                }
                return currentDoc;
            }

            XadesLimits workingLimits = EnsureLimitForProvisional(limits, currentDoc.Length + (256 * 1024));

            // 7. Upgrade to B-T: SignatureTimeStamp over canonicalized ds:SignatureValue.
            if (options.Level >= XadesLevel.BaselineT)
            {
                XmlDigestAlgorithm tsDigestAlg = options.TimestampDigestAlgorithm ?? digestAlg;
                if (!XadesConstants.IsAllowedDigestAlgorithm(tsDigestAlg))
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TST_DIGEST", "Timestamp digest algorithm is disallowed.");

                byte[] sigValImprint = XadesXmlHelpers.ComputeCanonicalDigest(
                    currentDoc,
                    tsDigestAlg,
                    c14nAlg,
                    XmlTargetSelector.ForElement(XadesXmlHelpers.DsSignatureValueName, sigPath),
                    excludeEnvelopedSignature: false,
                    workingLimits,
                    cancellationToken);

                var tsReq = new XadesTimestampRequest(sigValImprint, tsDigestAlg, requestedTimeUtc: signingTimeUtc);
                ReadOnlyMemory<byte> tsTokenDer = await options.TimestampClient!.RequestTimestampAsync(tsReq, cancellationToken).ConfigureAwait(false);
                if (tsTokenDer.IsEmpty || tsTokenDer.Length > limits.MaxTimestampDerBytes)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_TST_SIZE_INVALID", "Returned timestamp token DER is empty or exceeds configured limit.");

                // Validate basic DER structure immediately.
                _ = XadesTimestampCodec.ParseTimestampToken(tsTokenDer.Span, limits);

                currentDoc = XadesXmlHelpers.InsertUnsignedProperties(
                    currentDoc,
                    workingLimits,
                    (writer, _) =>
                    {
                        writer.StartElement("xades:SignatureTimeStamp");
                        writer.StartElement("CanonicalizationMethod");
                        writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(c14nAlg));
                        writer.EndElement();
                        writer.StartElement("xades:EncapsulatedTimeStamp");
                        writer.Base64Value(tsTokenDer.Span);
                        writer.EndElement();
                        writer.EndElement();
                        return true;
                    });
            }

            // 8. Upgrade to B-LT: CertificateValues + RevocationValues.
            if (options.Level >= XadesLevel.BaselineLT)
            {
                workingLimits = EnsureLimitForProvisional(limits, currentDoc.Length + (256 * 1024));
                XadesRevocationMaterial revMaterial = await options.RevocationProvider!.GetRevocationMaterialAsync(signerCert, [], cancellationToken).ConfigureAwait(false) ?? throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_REVOCATION_MATERIAL", "Revocation provider returned null material.");
                if (revMaterial.Certificates.Count == 0)
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_CERT_VALUES", "B-LT requires at least one certificate in CertificateValues.");
                if (revMaterial.Crls.Count == 0 && revMaterial.OcspResponses.Count == 0)
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_REVOCATION_VALUES", "B-LT requires at least one CRL or OCSP response in RevocationValues.");
                if (revMaterial.Certificates.Count > limits.MaxCertificateCount)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CERTS", "Too many certificates returned by revocation provider.");
                if (revMaterial.Crls.Count > limits.MaxCrlCount)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_CRLS", "Too many CRLs returned by revocation provider.");
                if (revMaterial.OcspResponses.Count > limits.MaxOcspCount)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_OCSPS", "Too many OCSP responses returned by revocation provider.");

                workingLimits = EnsureLimitForProvisional(workingLimits, EstimateRevocationXmlSize(currentDoc.Length, revMaterial));

                currentDoc = XadesXmlHelpers.InsertUnsignedProperties(
                    currentDoc,
                    workingLimits,
                    (writer, _) =>
                    {
                        writer.StartElement("xades:CertificateValues");
                        for (int i = 0; i < revMaterial.Certificates.Count; i++)
                        {
                            ReadOnlyMemory<byte> certDer = revMaterial.Certificates[i];
                            if (certDer.Length > limits.MaxCertificateDerBytes)
                                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CERT_SIZE_INVALID", "Certificate DER exceeds configured limit.");
                            writer.StartElement("xades:EncapsulatedX509Certificate");
                            writer.Base64Value(certDer.Span);
                            writer.EndElement();
                        }
                        writer.EndElement(); // CertificateValues

                        writer.StartElement("xades:RevocationValues");
                        if (revMaterial.Crls.Count > 0)
                        {
                            writer.StartElement("xades:CRLValues");
                            for (int i = 0; i < revMaterial.Crls.Count; i++)
                            {
                                ReadOnlyMemory<byte> crlDer = revMaterial.Crls[i];
                                if (crlDer.Length > limits.MaxCrlDerBytes)
                                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_CRL_SIZE_INVALID", "CRL DER exceeds configured limit.");
                                writer.StartElement("xades:EncapsulatedCRLValue");
                                writer.Base64Value(crlDer.Span);
                                writer.EndElement();
                            }
                            writer.EndElement(); // CRLValues
                        }
                        if (revMaterial.OcspResponses.Count > 0)
                        {
                            writer.StartElement("xades:OCSPValues");
                            for (int i = 0; i < revMaterial.OcspResponses.Count; i++)
                            {
                                ReadOnlyMemory<byte> ocspDer = revMaterial.OcspResponses[i];
                                if (ocspDer.Length > limits.MaxOcspDerBytes)
                                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_OCSP_SIZE_INVALID", "OCSP DER exceeds configured limit.");
                                writer.StartElement("xades:EncapsulatedOCSPValue");
                                writer.Base64Value(ocspDer.Span);
                                writer.EndElement();
                            }
                            writer.EndElement(); // OCSPValues
                        }
                        writer.EndElement(); // RevocationValues
                        return true;
                    });
            }

            // 9. Upgrade to B-LTA: xades141:ArchiveTimeStamp covering all data objects, SignedProperties, SignedInfo, SignatureValue, KeyInfo, and all preceding UnsignedSignatureProperties.
            if (options.Level >= XadesLevel.BaselineLTA)
            {
                workingLimits = EnsureLimitForProvisional(workingLimits, currentDoc.Length + (256 * 1024));
                if (!XadesConstants.IsAllowedDigestAlgorithm(atsDigestAlg))
                    throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_TST_DIGEST", "Archive timestamp digest algorithm is disallowed.");

                byte[] atsImprint;
                using (StxDomDocument ltDoc = XadesXmlHelpers.ParseDocumentBounded(currentDoc, workingLimits))
                {
                    XmlElementView sigElem = options.Packaging == XadesPackaging.Enveloped
                        ? XadesXmlHelpers.FindDirectChild(ltDoc.RootElement, "Signature", XadesConstants.XmlDsigNamespace)!.Value
                        : ltDoc.RootElement;
                    XmlElementView qpElem = XadesXmlHelpers.FindSingleDescendant(sigElem, "QualifyingProperties", XadesConstants.Xades132Namespace)!.Value;
                    XmlElementView? upElem = XadesXmlHelpers.FindDirectChild(qpElem, "UnsignedProperties", XadesConstants.Xades132Namespace);
                    XmlElementView? uspElem = upElem is { } up ? XadesXmlHelpers.FindDirectChild(up, "UnsignedSignatureProperties", XadesConstants.Xades132Namespace) : null;

                    atsImprint = detachedAtsDataHasher is not null
                        ? XadesXmlHelpers.ComputeArchiveTimestampImprintFromPrefedHasher(
                            currentDoc,
                            sigElem,
                            options.Packaging,
                            detachedAtsDataHasher,
                            c14nAlg,
                            uspElem,
                            exclusiveArchiveTimestampIndex: -1,
                            workingLimits,
                            cancellationToken)
                        : XadesXmlHelpers.ComputeArchiveTimestampImprint(
                            currentDoc,
                            sigElem,
                            options.Packaging,
                            atsDigestAlg,
                            c14nAlg,
                            c14nAlg,
                            firstTargetTransforms,
                            envelopingObjectId,
                            detachedPayload: null,
                            uspElem,
                            exclusiveArchiveTimestampIndex: -1,
                            workingLimits,
                            cancellationToken);
                }

                var atsReq = new XadesTimestampRequest(atsImprint, atsDigestAlg, requestedTimeUtc: signingTimeUtc);
                ReadOnlyMemory<byte> atsTokenDer = await options.TimestampClient!.RequestTimestampAsync(atsReq, cancellationToken).ConfigureAwait(false);
                if (atsTokenDer.IsEmpty || atsTokenDer.Length > limits.MaxTimestampDerBytes)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_TST_SIZE_INVALID", "Returned archive timestamp token DER is empty or exceeds configured limit.");
                _ = XadesTimestampCodec.ParseTimestampToken(atsTokenDer.Span, limits);

                currentDoc = XadesXmlHelpers.InsertUnsignedProperties(
                    currentDoc,
                    workingLimits,
                    (writer, _) =>
                    {
                        writer.StartElement("xades141:ArchiveTimeStamp");
                        writer.Attribute("xmlns:xades141", XadesConstants.Xades141Namespace);
                        writer.StartElement("CanonicalizationMethod");
                        writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(c14nAlg));
                        writer.EndElement();
                        writer.StartElement("xades:EncapsulatedTimeStamp");
                        writer.Base64Value(atsTokenDer.Span);
                        writer.EndElement();
                        writer.EndElement();
                        return true;
                    });
            }

            if (destination is not null)
            {
                destination.Write(currentDoc);
                CryptographicOperations.ZeroMemory(currentDoc);
                return null;
            }

            return currentDoc;
        }
        finally
        {
            detachedAtsDataHasher?.Dispose();
        }
    }

    private static void ValidateSigningOptions(XadesSigningOptions options, XmlSigningCredentials credentials)
    {
        if (!Enum.IsDefined(options.Level))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid XAdES level.");
        if (!Enum.IsDefined(options.Packaging))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid XAdES packaging mode.");
        if (options.SignatureAlgorithmUri is not null)
        {
            if (string.IsNullOrWhiteSpace(options.SignatureAlgorithmUri) ||
                !options.CryptoProviders.TryGetSignatureProvider(options.SignatureAlgorithmUri, out IXmlSignatureAlgorithmProvider? prov) ||
                prov is null)
            {
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or unregistered SignatureAlgorithmUri.");
            }
            if (!prov.IsSupportedOnCurrentPlatform(options.SignatureAlgorithmUri))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE", "The registered signature algorithm provider is not supported on the current platform.");
        }
        else if (!XadesConstants.IsAllowedSignatureAlgorithm(options.SignatureAlgorithm))
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Unsupported or disallowed signature algorithm.");
        }
        if (!XadesConstants.IsAllowedDigestAlgorithm(options.DigestAlgorithm))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm.");
        if (!XadesConstants.IsAllowedCanonicalizationAlgorithm(options.CanonicalizationAlgorithm))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_C14N", "Unsupported or disallowed canonicalization algorithm.");
        if (credentials.Certificate is null)
            throw new ArgumentException("XAdES signing requires the signer's X.509 certificate for mandatory SigningCertificateV2.", nameof(credentials));
        if (options.Level >= XadesLevel.BaselineT && options.TimestampClient is null)
            throw new ArgumentException("IXadesTimestampClient is required for XAdES-B-T, B-LT, and B-LTA signing.", nameof(options));
        if (options.Level >= XadesLevel.BaselineLT && options.RevocationProvider is null)
            throw new ArgumentException("IXadesRevocationProvider is required for XAdES-B-LT and B-LTA signing.", nameof(options));
    }

    private static byte[] SignXmlDsig(
        ReadOnlySpan<byte> canonicalSignedInfo,
        XmlSignatureAlgorithm algorithm,
        XmlSigningCredentials credentials,
        int minimumRsaKeySizeBits,
        IReadOnlyList<XmlEcCurve> allowedEcCurves)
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
                    if (key.KeySize < minimumRsaKeySizeBits)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_SIZE_TOO_SMALL", "RSA key size is below the minimum requirement.");
                    return key.SignData(canonicalSignedInfo, hashAlg, RSASignaturePadding.Pkcs1);
                }
                finally
                {
                    if (dispose) key.Dispose();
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
                    if (key.KeySize < minimumRsaKeySizeBits)
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_SIZE_TOO_SMALL", "RSA key size is below the minimum requirement.");
                    return key.SignData(canonicalSignedInfo, hashAlg, RSASignaturePadding.Pss);
                }
                finally
                {
                    if (dispose) key.Dispose();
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
                    ValidateEcdsaCurve(key, algorithm);
                    ECParameters ecParams = key.ExportParameters(includePrivateParameters: false);
                    var keyPolicy = new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, allowedEcCurves);
                    if (!keyPolicy.IsEcCurveAllowed(ecParams.Curve.Oid?.Value))
                        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_CURVE_MISMATCH", "ECDSA curve is disallowed by AllowedEcCurves.");
                    return key.SignData(canonicalSignedInfo, hashAlg, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                }
                finally
                {
                    if (dispose) key.Dispose();
                }
            }
            default:
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_UNSUPPORTED_SIG_ALG", "Unsupported signature algorithm.");
        }
    }

    internal static void ValidateEcdsaCurve(ECDsa key, XmlSignatureAlgorithm algorithm)
    {
        (int expectedBits, string expectedOid) = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => (256, ECCurve.NamedCurves.nistP256.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha384 => (384, ECCurve.NamedCurves.nistP384.Oid.Value!),
            XmlSignatureAlgorithm.EcdsaSha512 => (521, ECCurve.NamedCurves.nistP521.Oid.Value!),
            _ => (-1, string.Empty),
        };
        if (key.KeySize != expectedBits)
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_CURVE_MISMATCH", "ECDSA key size does not match signature algorithm.");
        ECParameters p = key.ExportParameters(includePrivateParameters: false);
        if (!p.Curve.IsNamed || !string.Equals(p.Curve.Oid?.Value, expectedOid, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_XADES_KEY_CURVE_MISMATCH", "ECDSA curve does not match signature algorithm.");
    }

    private static XmlTransformAlgorithm[] GetDetachedTransforms(XmlDetachedContentKind contentKind, XmlTransformAlgorithm c14nTransform) =>
        contentKind switch
        {
            XmlDetachedContentKind.BinaryOctets => [],
            XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
            XmlDetachedContentKind.CanonicalizedXml => [c14nTransform],
            _ => throw new ArgumentOutOfRangeException(nameof(contentKind), "Unsupported detached content kind."),
        };

    private static void WriteSignedInfoFragment(
        IBufferWriter<byte> destination,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlSignatureAlgorithm sigAlg,
        XmlDigestAlgorithm digestAlg,
        IReadOnlyList<XadesTargetReferenceSpec> targetReferences,
        string signedPropertiesId,
        ReadOnlySpan<byte> signedPropertiesDigest,
        XmlCanonicalizationAlgorithm signedPropsC14nAlg,
        XadesLimits limits,
        string? signatureAlgorithmUri = null)
    {
        var opts = new XmlWriterOptions
        {
            MaxDepth = Math.Max(64, limits.MaxDepth),
            MaxNameLength = DefaultMaxWriteNameLength,
            MaxAttributes = Math.Max(64, limits.MaxAttributesPerElement),
            MaxDocumentBytes = Math.Max(1024L * 1024L, limits.MaxInputBytes),
            NamespaceMode = true,
            FragmentMode = true,
        };
        using var w = new Utf8XmlWriter(destination, opts);
        w.AddInheritedNamespaceUtf8(""u8, XmlDsigNamespaceUtf8);
        XadesXmlHelpers.WriteSignedInfoXml(
            w,
            includeXmlns: false,
            c14nAlg,
            sigAlg,
            digestAlg,
            targetReferences,
            signedPropertiesId,
            signedPropertiesDigest,
            signedPropsC14nAlg,
            signatureAlgorithmUri);
        w.Complete();
    }

    private static byte[] BuildEnvelopingObjectXml(string objectId, ReadOnlySpan<byte> innerXmlWithoutDecl)
    {
        byte[] prefix = Encoding.UTF8.GetBytes($"<Object Id=\"{objectId}\">");
        ReadOnlySpan<byte> suffix = "</Object>"u8;
        byte[] result = new byte[prefix.Length + innerXmlWithoutDecl.Length + suffix.Length];
        prefix.CopyTo(result);
        innerXmlWithoutDecl.CopyTo(result.AsSpan(prefix.Length));
        suffix.CopyTo(result.AsSpan(prefix.Length + innerXmlWithoutDecl.Length));
        return result;
    }

    private static void WriteProvisionalSignatureDocument(
        IBufferWriter<byte> destination,
        string sigId,
        ReadOnlySpan<byte> signedInfoXml,
        string sigValId,
        ReadOnlySpan<byte> sigValueBytes,
        X509Certificate2? keyInfoCert,
        ReadOnlySpan<byte> envelopingObjectXml,
        ReadOnlySpan<byte> qpXml,
        XadesLimits limits)
    {
        destination.Write("<Signature xmlns=\""u8);
        destination.Write(XmlDsigNamespaceUtf8);
        destination.Write("\" Id=\""u8);
        Encoding.UTF8.GetBytes(sigId, destination);
        destination.Write("\">"u8);

        if (!signedInfoXml.IsEmpty)
            destination.Write(signedInfoXml);

        if (!sigValueBytes.IsEmpty)
        {
            var opts = new XmlWriterOptions
            {
                MaxDepth = Math.Max(64, limits.MaxDepth),
                MaxNameLength = DefaultMaxWriteNameLength,
                MaxAttributes = Math.Max(64, limits.MaxAttributesPerElement),
                MaxDocumentBytes = Math.Max(1024L * 1024L, limits.MaxInputBytes + qpXml.Length + envelopingObjectXml.Length + 65536L),
                NamespaceMode = true,
                FragmentMode = true,
            };
            using var w = new Utf8XmlWriter(destination, opts);
            w.AddInheritedNamespaceUtf8(""u8, XmlDsigNamespaceUtf8);
            w.StartElement("SignatureValue");
            w.Attribute("Id", sigValId);
            w.Base64Value(sigValueBytes);
            w.EndElement();

            if (keyInfoCert is not null)
            {
                w.StartElement("KeyInfo");
                w.StartElement("X509Data");
                w.StartElement("X509Certificate");
                w.Base64Value(keyInfoCert.RawDataMemory.Span);
                w.EndElement();
                w.EndElement();
                w.EndElement();
            }

            w.Complete();
        }

        if (!envelopingObjectXml.IsEmpty)
            destination.Write(envelopingObjectXml);

        if (!qpXml.IsEmpty)
        {
            destination.Write("<Object>"u8);
            destination.Write(qpXml);
            destination.Write("</Object>"u8);
        }

        destination.Write("</Signature>"u8);
    }

    private static string GenerateUniqueId(HashSet<string> usedIds, string prefix)
    {
        for (int i = 1; i < int.MaxValue; i++)
        {
            string candidate = string.Create(CultureInfo.InvariantCulture, $"{prefix}{i}");
            if (usedIds.Add(candidate))
                return candidate;
        }
        throw new InvalidOperationException("Unable to generate unique XML ID.");
    }

    private static XadesLimits EnsureLimitForProvisional(XadesLimits baseLimits, int requiredBytes)
    {
        int padded = requiredBytes + 65536;
        if (baseLimits.MaxInputBytes >= padded && baseLimits.MaxExpandedCanonicalBytes >= padded)
            return baseLimits;

        return baseLimits with
        {
            MaxInputBytes = Math.Max(baseLimits.MaxInputBytes, padded),
            MaxExpandedCanonicalBytes = Math.Max(baseLimits.MaxExpandedCanonicalBytes, padded),
            MaxDecodedCharacters = Math.Max(baseLimits.MaxDecodedCharacters, padded),
            MaxAggregateWorkUnits = Math.Max(baseLimits.MaxAggregateWorkUnits, padded * 4L + 100_000L),
        };
    }

    private static int EstimateRevocationXmlSize(int currentLen, XadesRevocationMaterial material)
    {
        long total = currentLen + 65536L;
        for (int i = 0; i < material.Certificates.Count; i++)
            total += (long)material.Certificates[i].Length * 2 + 128;
        for (int i = 0; i < material.Crls.Count; i++)
            total += (long)material.Crls[i].Length * 2 + 128;
        for (int i = 0; i < material.OcspResponses.Count; i++)
            total += (long)material.OcspResponses[i].Length * 2 + 128;
        return (int)Math.Min(int.MaxValue / 2, total);
    }

    private static bool ContainsWhitespaceOrControl(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c))
                return true;
        }
        return false;
    }
}
