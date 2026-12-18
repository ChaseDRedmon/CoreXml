using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Bounded streaming and multi-layout XMLDSig signing and verification supporting:
/// (1) enveloped signatures over streams/pipes, (2) enveloping <c>ds:Object</c> signatures (XML and Base64 binary),
/// (3) caller-bound detached signatures (binary octets, Base64 transform, canonicalized XML), and
/// (4) bounded multi-reference exact expected target sets with strict holdback until all checks succeed.
/// </summary>
public static class XmlStreamingSignature
{
    private const string ExcC14nNamespace = "http://www.w3.org/2001/10/xml-exc-c14n#";
    private const int WriteChunkBytes = 16 * 1024;

    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> ExcC14nNamespaceUtf8 => "http://www.w3.org/2001/10/xml-exc-c14n#"u8;
    private static ReadOnlySpan<byte> XmlnsPrefixUtf8 => "xmlns"u8;
    private static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

    // -------------------------------------------------------------------------
    // 1. Bounded Streaming Enveloped Signatures (Stream / PipeReader / PipeWriter)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Reads a bounded XML stream, computes an enveloped XMLDSig signature atomically over the immutable snapshot,
    /// and writes to <paramref name="destination"/> only after signing succeeds.
    /// </summary>
    public static async ValueTask SignEnvelopedAsync(
        Stream source,
        Stream destination,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        if (!source.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(source));
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));

        XmlSigningOptions effective = options ?? XmlSigningOptions.Default;
        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        byte[] signed;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = XmlEnvelopedSignature.Sign(staged, targetSelector, credentials, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }

        try
        {
            await WriteToStreamChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>
    /// Reads a bounded XML <see cref="PipeReader"/>, computes an enveloped XMLDSig signature atomically,
    /// and writes to <paramref name="destination"/> with backpressure flushing only after signing succeeds.
    /// </summary>
    public static async ValueTask SignEnvelopedAsync(
        PipeReader source,
        PipeWriter destination,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);

        XmlSigningOptions effective = options ?? XmlSigningOptions.Default;
        byte[] staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        byte[] signed;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = XmlEnvelopedSignature.Sign(staged, targetSelector, credentials, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }

        try
        {
            await WriteToPipeChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>
    /// Serializes <paramref name="value"/> exactly once using a source-generated <see cref="XmlSerializerContext"/> into an immutable UTF-8 snapshot,
    /// signs it atomically, and streams the signed XML to <paramref name="destination"/> with backpressure.
    /// </summary>
    public static async ValueTask SerializeAndSignEnvelopedAsync<T>(
        T value,
        PipeWriter destination,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSerializerContext context,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] signed = XmlEnvelopedSignature.SerializeAndSign(value, targetSelector, credentials, context, options);
        try
        {
            await WriteToPipeChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>
    /// Serializes <paramref name="value"/> exactly once using reflection or configured <see cref="XmlSerializerOptions"/> into an immutable UTF-8 snapshot,
    /// signs it atomically, and streams the signed XML to <paramref name="destination"/> with backpressure.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may require types and members removed by trimming. Use the XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation. Use the XmlSerializerContext overload for AOT.")]
    public static async ValueTask SerializeAndSignEnvelopedAsync<T>(
        T value,
        PipeWriter destination,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSerializerOptions? serializerOptions = null,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] signed = XmlEnvelopedSignature.SerializeAndSign(value, targetSelector, credentials, serializerOptions, options);
        try
        {
            await WriteToPipeChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>Reads a bounded XML stream asynchronously and verifies its enveloped XMLDSig signature with full holdback.</summary>
    public static async ValueTask<VerifiedXmlSelection> VerifyEnvelopedAsync(
        Stream source,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        if (!source.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(source));

        XmlVerificationOptions effective = options ?? XmlVerificationOptions.Default;
        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return XmlEnvelopedSignature.Verify(staged, targetSelector, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
    }

    /// <summary>Reads a bounded XML <see cref="PipeReader"/> asynchronously and verifies its enveloped XMLDSig signature with full holdback.</summary>
    public static async ValueTask<VerifiedXmlSelection> VerifyEnvelopedAsync(
        PipeReader source,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        XmlVerificationOptions effective = options ?? XmlVerificationOptions.Default;
        byte[] staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return XmlEnvelopedSignature.Verify(staged, targetSelector, trustPolicy, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
    }

    // -------------------------------------------------------------------------
    // 2. Enveloping <ds:Object> Signatures (XML and Base64 Binary)
    // -------------------------------------------------------------------------

    /// <summary>Creates an enveloping XMLDSig <c>ds:Signature</c> over an XML payload embedded in <c>&lt;Object Id="..."&gt;</c>.</summary>
    public static byte[] SignEnvelopingXml(
        ReadOnlySpan<byte> utf8XmlPayload,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        XmlExpectedReference.ValidateNcNameId(objectId, nameof(objectId));

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopingRsaSha256ExcC14nV1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");
        XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
        EnsureProfileRequiredTransformsMatch(effective.Profile, [refC14nTransform]);

        if (utf8XmlPayload.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (utf8XmlPayload.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        // Preflight the payload XML before wrapping (prohibits DTDs, malformed XML, excessive depth/attributes).
        _ = XmlSecurityPreflight.Analyze(utf8XmlPayload, XmlTargetSelector.WholeDocument, signatureProfile: null, encryptionProfile: null, effective.Limits);

        ReadOnlySpan<byte> bodyWithoutDecl = StripLeadingBomAndXmlDeclaration(utf8XmlPayload);
        byte[]? isolatedPayload = EnsureDefaultNamespaceUndeclaredIfAbsent(bodyWithoutDecl, effective.Limits);
        ReadOnlySpan<byte> effectiveBody = isolatedPayload is not null ? isolatedPayload.AsSpan() : bodyWithoutDecl;

        byte[] objectElementXml = WrapInDsObjectElement(objectId, effectiveBody);
        byte[]? objectInnerWithoutNs = null;
        try
        {
            // Preflight the wrapped <Object> to confirm no duplicate ID matching objectId exists inside payload.
            var objSelector = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace));
            _ = XmlSecurityPreflight.Analyze(objectElementXml, objSelector, signatureProfile: effective.Profile, encryptionProfile: null, effective.Limits);

            var c14nOpts = new XmlCanonicalizationOptions
            {
                Algorithm = effective.CanonicalizationAlgorithm,
                InclusiveNamespacePrefixes = effective.InclusiveNamespacePrefixes,
                Limits = effective.Limits,
            };

            Span<byte> digestBuf = stackalloc byte[64];
            int digestLen = Utf8Canonicalizer.ComputeDigest(objectElementXml, effective.DigestAlgorithm, digestBuf, c14nOpts);

            var refSpec = new BuiltReference(
                Uri: "#" + objectId,
                DigestBase64: Convert.ToBase64String(digestBuf[..digestLen]),
                Transforms: [refC14nTransform],
                InclusivePrefixes: effective.InclusiveNamespacePrefixes.Count > 0 ? string.Join(' ', effective.InclusiveNamespacePrefixes) : null);

            objectInnerWithoutNs = WrapInDsObjectElementNoXmlns(objectId, effectiveBody);
            return BuildStandaloneSignatureUtf8(effective, credentials, [refSpec], objectInnerWithoutNs);
        }
        finally
        {
            if (isolatedPayload is not null)
                CryptographicOperations.ZeroMemory(isolatedPayload);
            CryptographicOperations.ZeroMemory(objectElementXml);
            if (objectInnerWithoutNs is not null)
                CryptographicOperations.ZeroMemory(objectInnerWithoutNs);
        }
    }

    /// <summary>Serializes <paramref name="value"/> once via a source-generated context and creates an enveloping <c>ds:Object</c> signature.</summary>
    public static byte[] SerializeAndSignEnvelopingXml<T>(
        T value,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSerializerContext context,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, context);
        try
        {
            return SignEnvelopingXml(serialized, objectId, credentials, options);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>Serializes <paramref name="value"/> once via reflection and creates an enveloping <c>ds:Object</c> signature.</summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may require types and members removed by trimming. Use the XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation. Use the XmlSerializerContext overload for AOT.")]
    public static byte[] SerializeAndSignEnvelopingXml<T>(
        T value,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSerializerOptions? serializerOptions = null,
        XmlSigningOptions? options = null)
    {
        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, serializerOptions);
        try
        {
            return SignEnvelopingXml(serialized, objectId, credentials, options);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>Creates an enveloping XMLDSig <c>ds:Signature</c> over raw binary octets embedded as Base64 inside <c>&lt;Object Id="..."&gt;</c> using the XMLDSig Base64 transform.</summary>
    public static byte[] SignEnvelopingBase64(
        ReadOnlySpan<byte> binaryPayload,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        XmlExpectedReference.ValidateNcNameId(objectId, nameof(objectId));

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopingBase64RsaSha256V1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");
        EnsureProfileRequiredTransformsMatch(effective.Profile, [XmlTransformAlgorithm.Base64]);
        if (binaryPayload.Length > effective.Limits.MaxDecodedBase64Bytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");

        HashAlgorithmName hashName = Utf8Canonicalizer.GetHashAlgorithmName(effective.DigestAlgorithm, out _);
        Span<byte> digest = stackalloc byte[64];
        int digestLen;
        using (IncrementalHash hasher = IncrementalHash.CreateHash(hashName))
        {
            hasher.AppendData(binaryPayload);
            digestLen = hasher.GetHashAndReset(digest);
        }

        string base64Text = Convert.ToBase64String(binaryPayload);
        byte[] objectElement = Encoding.UTF8.GetBytes($"<Object Id=\"{objectId}\">{base64Text}</Object>");
        try
        {
            var refSpec = new BuiltReference(
                Uri: "#" + objectId,
                DigestBase64: Convert.ToBase64String(digest[..digestLen]),
                Transforms: [XmlTransformAlgorithm.Base64],
                InclusivePrefixes: null);

            return BuildStandaloneSignatureUtf8(effective, credentials, [refSpec], objectElement);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(objectElement);
        }
    }

    /// <summary>Streams binary octets from <paramref name="binarySource"/> (bounded by <see cref="XmlSecurityLimits.MaxDecodedBase64Bytes"/>) and writes an enveloping Base64 <c>ds:Object</c> signature atomically to <paramref name="destination"/>.</summary>
    public static async ValueTask SignEnvelopingBase64Async(
        Stream binarySource,
        Stream destination,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(binarySource);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(credentials);
        XmlExpectedReference.ValidateNcNameId(objectId, nameof(objectId));
        if (!binarySource.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(binarySource));
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopingBase64RsaSha256V1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");
        EnsureProfileRequiredTransformsMatch(effective.Profile, [XmlTransformAlgorithm.Base64]);

        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(binarySource, effective.Limits.MaxDecodedBase64Bytes, cancellationToken).ConfigureAwait(false);
        byte[] signed;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = SignEnvelopingBase64(staged, objectId, credentials, effective);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }

        try
        {
            await WriteToStreamChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>Verifies an enveloping XMLDSig <c>ds:Signature</c> covering the exact expected <c>ds:Object</c> identifier and kind.</summary>
    public static ValueTask<VerifiedXmlSignatureBundle> VerifyEnvelopingAsync(
        ReadOnlyMemory<byte> signatureXml,
        string expectedObjectId,
        XmlEnvelopingObjectKind expectedKind,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        XmlExpectedReference.ValidateNcNameId(expectedObjectId, nameof(expectedObjectId));
        XmlExpectedReference expected = expectedKind switch
        {
            XmlEnvelopingObjectKind.CanonicalizedXml => XmlExpectedReference.ForEnvelopingXmlObject(expectedObjectId),
            XmlEnvelopingObjectKind.Base64Binary => XmlExpectedReference.ForEnvelopingBase64Object(expectedObjectId),
            _ => throw new ArgumentOutOfRangeException(nameof(expectedKind)),
        };

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions
        {
            Profile = expectedKind == XmlEnvelopingObjectKind.CanonicalizedXml
                ? XmlSignatureProfile.EnvelopingRsaSha256ExcC14nV1
                : XmlSignatureProfile.EnvelopingBase64RsaSha256V1,
        };

        return VerifyMultiReferenceAsync(signatureXml, [expected], expectedSignatureParent: null, trustPolicy, effective, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // 3. Caller-Bound Detached Signatures (Binary, Base64, Canonicalized XML)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Computes a detached XMLDSig <c>ds:Signature</c> over one or more explicitly caller-bound resources.
    /// Binary and Base64 streams/pipes are hashed in a single streaming pass with O(1) memory.
    /// </summary>
    public static async ValueTask<byte[]> SignDetachedAsync(
        IReadOnlyList<XmlDetachedResource> resources,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(credentials);

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowDetachedReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_REFERENCE");
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));
        if (resources.Count > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
        if (resources.Count > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");

        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        var builtRefs = new List<BuiltReference>(resources.Count);

        for (int i = 0; i < resources.Count; i++)
        {
            XmlDetachedResource res = resources[i] ?? throw new ArgumentException("Detached resources cannot contain null entries.", nameof(resources));
            if (res.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !effective.Profile.AllowContentIdReferences)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
            if (!seenUris.Add(res.ReferenceUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_REFERENCE_URI");

            XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
            XmlTransformAlgorithm[] transforms = res.ContentKind switch
            {
                XmlDetachedContentKind.BinaryOctets => [],
                XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
                XmlDetachedContentKind.CanonicalizedXml => [refC14nTransform],
                _ => throw new ArgumentOutOfRangeException(nameof(resources)),
            };
            EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
            (byte[] digest, _) = await res.ComputeDigestAsync(effective.DigestAlgorithm, effective.Limits, overrideInclusivePrefixes: null, effective.CanonicalizationAlgorithm, cancellationToken).ConfigureAwait(false);
            string? prefixList = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                ? string.Join(' ', res.InclusiveNamespacePrefixes)
                : null;

            builtRefs.Add(new BuiltReference(res.ReferenceUri, Convert.ToBase64String(digest), transforms, prefixList));
        }

        return BuildStandaloneSignatureUtf8(effective, credentials, builtRefs, appendedObjectUtf8: null);
    }

    /// <summary>Computes a detached XMLDSig signature and writes it atomically to <paramref name="destination"/> with backpressure.</summary>
    public static async ValueTask SignDetachedAsync(
        IReadOnlyList<XmlDetachedResource> resources,
        PipeWriter destination,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        byte[] signed = await SignDetachedAsync(resources, credentials, options, cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteToPipeChunkedAsync(destination, signed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>Verifies a detached XMLDSig <c>ds:Signature</c> against the exact set of explicitly caller-bound detached resources.</summary>
    public static ValueTask<VerifiedXmlSignatureBundle> VerifyDetachedAsync(
        ReadOnlyMemory<byte> detachedSignatureXml,
        IReadOnlyList<XmlDetachedResource> boundResources,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boundResources);
        if (boundResources.Count == 0)
            throw new ArgumentException("At least one caller-bound detached resource is required.", nameof(boundResources));

        var expected = new XmlExpectedReference[boundResources.Count];
        for (int i = 0; i < boundResources.Count; i++)
            expected[i] = XmlExpectedReference.ForDetachedResource(boundResources[i]);

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1 };
        return VerifyMultiReferenceAsync(detachedSignatureXml, expected, expectedSignatureParent: null, trustPolicy, effective, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // 4. Bounded Multi-Reference Signing & Verification (Exact Target Set)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Signs one or more same-document <c>#ID</c> XML targets (and optional caller-bound detached resources) with a single
    /// <c>ds:Signature</c> spliced into <paramref name="signaturePlacementParent"/> (e.g., <c>wsse:Security</c>).
    /// </summary>
    public static async ValueTask<byte[]> SignMultiReferenceAsync(
        ReadOnlyMemory<byte> utf8XmlDocument,
        IReadOnlyList<XmlTargetSelector> xmlTargets,
        XmlTargetSelector signaturePlacementParent,
        XmlSigningCredentials credentials,
        IReadOnlyList<XmlDetachedResource>? detachedResources = null,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlTargets);
        ArgumentNullException.ThrowIfNull(signaturePlacementParent);
        ArgumentNullException.ThrowIfNull(credentials);

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        ValidateMultiSigningOptions(effective);

        int totalRefs = xmlTargets.Count + (detachedResources?.Count ?? 0);
        if (totalRefs == 0)
            throw new ArgumentException("At least one XML target or detached resource is required.", nameof(xmlTargets));
        if (totalRefs > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
        if (totalRefs > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");
        if (utf8XmlDocument.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (utf8XmlDocument.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        // Preflight whole document once (enforces DTD prohibition, limits, document-wide ID uniqueness).
        _ = XmlSecurityPreflight.Analyze(utf8XmlDocument.Span, signaturePlacementParent, signatureProfile: effective.Profile, encryptionProfile: null, effective.Limits, cancellationToken);

        // Locate signature placement splice point and reject already-signed documents.
        SpliceTarget placement = LocateSpliceParent(utf8XmlDocument.Span, signaturePlacementParent, effective.Limits);

        var builtRefs = new List<BuiltReference>(totalRefs);
        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        string? prefixList = effective.InclusiveNamespacePrefixes.Count > 0 ? string.Join(' ', effective.InclusiveNamespacePrefixes) : null;

        BuildXmlReferenceDigests(utf8XmlDocument.Span, xmlTargets, effective, placement, prefixList, seenUris, builtRefs, cancellationToken);

        if (detachedResources is not null)
        {
            if (detachedResources.Count > 0 && !effective.Profile.AllowDetachedReferences)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_REFERENCE");

            for (int i = 0; i < detachedResources.Count; i++)
            {
                XmlDetachedResource res = detachedResources[i] ?? throw new ArgumentException("Detached resources cannot contain null entries.", nameof(detachedResources));
                if (res.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !effective.Profile.AllowContentIdReferences)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
                if (!seenUris.Add(res.ReferenceUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_REFERENCE_URI");

                XmlTransformAlgorithm detachedC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
                XmlTransformAlgorithm[] transforms = res.ContentKind switch
                {
                    XmlDetachedContentKind.BinaryOctets => [],
                    XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
                    XmlDetachedContentKind.CanonicalizedXml => [detachedC14nTransform],
                    _ => throw new ArgumentOutOfRangeException(nameof(detachedResources)),
                };
                EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
                (byte[] digest, _) = await res.ComputeDigestAsync(effective.DigestAlgorithm, effective.Limits, overrideInclusivePrefixes: null, effective.CanonicalizationAlgorithm, cancellationToken).ConfigureAwait(false);
                string? resPrefixList = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                    ? string.Join(' ', res.InclusiveNamespacePrefixes)
                    : null;

                builtRefs.Add(new BuiltReference(res.ReferenceUri, Convert.ToBase64String(digest), transforms, resPrefixList));
            }
        }

        byte[] sigUtf8 = BuildStandaloneSignatureUtf8(effective, credentials, builtRefs, appendedObjectUtf8: null, hostDocumentUtf8: utf8XmlDocument.Span, hostPlacement: placement);
        return SpliceUtf8(utf8XmlDocument.Span, placement, sigUtf8);
    }

    private static void BuildXmlReferenceDigests(
        ReadOnlySpan<byte> utf8XmlDocument,
        IReadOnlyList<XmlTargetSelector> xmlTargets,
        XmlSigningOptions effective,
        SpliceTarget placement,
        string? prefixList,
        HashSet<string> seenUris,
        List<BuiltReference> builtRefs,
        CancellationToken cancellationToken)
    {
        Span<byte> digestBuf = stackalloc byte[64];
        try
        {
            for (int i = 0; i < xmlTargets.Count; i++)
            {
                XmlTargetSelector target = xmlTargets[i] ?? throw new ArgumentException("XML targets cannot contain null entries.", nameof(xmlTargets));
                if (target.IsWholeDocument || target.IdAttributeRule is null)
                    throw new ArgumentException("Multi-reference XML targets must select identified elements (#ID) via XmlTargetSelector.ForIdentifiedElement.", nameof(xmlTargets));
                if (!effective.Profile.AllowSameDocumentIdReference)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");

                XmlSecurityPreflightResult targetPreflight = XmlSecurityPreflight.Analyze(
                    utf8XmlDocument,
                    target,
                    signatureProfile: effective.Profile,
                    encryptionProfile: null,
                    effective.Limits,
                    cancellationToken);

                // Reject overlapping placement where <ds:Signature> would be spliced inside a signed target (would mutate its digest).
                if (targetPreflight.TargetStartOffset <= placement.Offset &&
                    placement.Offset < targetPreflight.TargetStartOffset + targetPreflight.TargetLength)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_OVERLAPPING_SIGNATURE_PLACEMENT");
                }

                XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
                XmlTransformAlgorithm[] xmlRefTransforms = [refC14nTransform];
                EnsureProfileRequiredTransformsMatch(effective.Profile, xmlRefTransforms);

                string uri = "#" + targetPreflight.TargetId!;
                if (!seenUris.Add(uri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_REFERENCE_URI");

                var c14nOpts = new XmlCanonicalizationOptions
                {
                    Algorithm = effective.CanonicalizationAlgorithm,
                    InclusiveNamespacePrefixes = effective.InclusiveNamespacePrefixes,
                    Limits = effective.Limits,
                    TargetSelector = target,
                    ExcludeEnvelopedSignature = false,
                };

                int digestLen = Utf8Canonicalizer.ComputeDigest(utf8XmlDocument, effective.DigestAlgorithm, digestBuf, c14nOpts, cancellationToken);
                builtRefs.Add(new BuiltReference(
                    uri,
                    Convert.ToBase64String(digestBuf[..digestLen]),
                    xmlRefTransforms,
                    prefixList));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digestBuf);
        }
    }

    /// <summary>
    /// Verifies a multi-reference, enveloping, or detached XMLDSig signature against an exact expected reference set.
    /// Holds back all verified selections until <c>ds:SignedInfo</c> and every expected <c>ds:Reference</c> digest pass;
    /// any absent, repeated, substituted, or extra reference fails closed.
    /// </summary>
    public static async ValueTask<VerifiedXmlSignatureBundle> VerifyMultiReferenceAsync(
        ReadOnlyMemory<byte> xmlInput,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedReferences);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        XmlSignatureProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;

        if (expectedReferences.Count == 0)
            throw new ArgumentException("At least one expected reference is required.", nameof(expectedReferences));
        if (expectedReferences.Count > limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
        if (expectedReferences.Count > 1 && !profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        if (xmlInput.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlInput.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        // Stage 1: Preflight whole XML input (DTD prohibition, limits, ID uniqueness, Base64/algorithm allowlists).
        XmlTargetSelector preflightSelector = expectedSignatureParent
            ?? XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Signature", XmlSecurityAlgorithmUris.XmlDsigNamespace));

        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.AnalyzeCore(
            xmlInput.Span,
            preflightSelector,
            signatureProfile: profile,
            encryptionProfile: null,
            limits,
            requireTargetReferenceMatch: false,
            cancellationToken);

        // Stage 2: Strictly inspect signature placement, SignedInfo, all References, and any <ds:Object> elements.
        InspectedMultiSignature inspected = InspectMultiSignature(
            xmlInput.Span,
            expectedSignatureParent,
            profile,
            limits,
            cancellationToken);

        if (inspected.References.Count != expectedReferences.Count)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_REFERENCE_COUNT_MISMATCH");

        // Stage 3: Build exact 1-to-1 bijection between expected references and declared <ds:Reference> entries.
        var expectedByUri = new Dictionary<string, (XmlExpectedReference Expected, XmlTargetSelector? ResolvedSelector, string? ResolvedObjectId)>(expectedReferences.Count, StringComparer.Ordinal);
        for (int i = 0; i < expectedReferences.Count; i++)
        {
            XmlExpectedReference exp = expectedReferences[i] ?? throw new ArgumentException("Expected references cannot contain null entries.", nameof(expectedReferences));
            string expectedUri;
            XmlTargetSelector? resolvedSelector = null;
            string? resolvedObjId = null;

            switch (exp.Kind)
            {
                case XmlReferenceKind.SameDocumentXml:
                {
                    XmlSecurityPreflightResult targetPf = XmlSecurityPreflight.Analyze(
                        xmlInput.Span,
                        exp.TargetSelector!,
                        signatureProfile: profile,
                        encryptionProfile: null,
                        limits,
                        cancellationToken);
                    expectedUri = "#" + targetPf.TargetId!;
                    resolvedSelector = exp.TargetSelector!;
                    break;
                }
                case XmlReferenceKind.EnvelopingXmlObject:
                case XmlReferenceKind.EnvelopingBase64Object:
                    expectedUri = "#" + exp.ObjectId!;
                    resolvedObjId = exp.ObjectId!;
                    break;
                case XmlReferenceKind.DetachedBinary:
                case XmlReferenceKind.DetachedBase64:
                case XmlReferenceKind.DetachedXml:
                    expectedUri = exp.DetachedResource!.ReferenceUri;
                    if (expectedUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !profile.AllowContentIdReferences)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(expectedReferences));
            }

            if (!expectedByUri.TryAdd(expectedUri, (exp, resolvedSelector, resolvedObjId)))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_EXPECTED_REFERENCE");
        }

        // Verify exact reference URI bijection + exact per-reference transforms before touching crypto or streams!
        var matchedPairs = new (InspectedReference Actual, XmlExpectedReference Expected, XmlTargetSelector? Selector, string? ObjectId)[inspected.References.Count];
        var seenActualUris = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < inspected.References.Count; i++)
        {
            InspectedReference actual = inspected.References[i];
            if (!seenActualUris.Add(actual.Uri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_REFERENCE_URI");

            if (!expectedByUri.TryGetValue(actual.Uri, out var match))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_URI");

            ValidateReferenceTransformsForKind(actual, match.Expected.Kind, profile);
            matchedPairs[i] = (actual, match.Expected, match.ResolvedSelector, match.ResolvedObjectId);
        }

        // Stage 4: Evaluate caller-trusted signer certificates BEFORE cryptographic checks.
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(preflight.UntrustedSignerHint);
        if (candidates is null || candidates.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "STX_SEC_NO_TRUSTED_CANDIDATE");

        var trustedCandidates = new List<(X509Certificate2 Cert, XmlTrustDecision Decision)>(candidates.Count);
        string lastTrustCode = "STX_SEC_UNTRUSTED_SIGNER";
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 candidate = candidates[i];
            if (candidate is null) continue;
            XmlTrustDecision decision = trustPolicy.EvaluateSigner(candidate, inspected.SignatureAlgorithm, profile.MinimumRsaKeySizeBits);
            if (decision.IsTrusted && decision.Signer is not null)
                trustedCandidates.Add((candidate, decision));
            else
                lastTrustCode = decision.DiagnosticCode;
        }
        if (trustedCandidates.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

        // Stage 5: Canonicalize <ds:SignedInfo> and verify RSA signature directly.
        XmlVerifiedSigner? verifiedSigner = null;
        using (var signedInfoWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true))
        {
            _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                xmlInput.Span,
                inspected.SignedInfoOrdinal,
                signedInfoWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = inspected.CanonicalizationAlgorithm,
                    InclusiveNamespacePrefixes = inspected.SignedInfoPrefixList ?? [],
                    Limits = limits,
                },
                cancellationToken);

            HashAlgorithmName sigHashName = GetSignatureHashAlgorithmName(inspected.SignatureAlgorithm);
            for (int i = 0; i < trustedCandidates.Count; i++)
            {
                using RSA? rsa = trustedCandidates[i].Cert.GetRSAPublicKey();
                if (rsa is null || rsa.KeySize < profile.MinimumRsaKeySizeBits)
                    continue;

                bool valid;
                try { valid = rsa.VerifyData(signedInfoWriter.WrittenSpan, inspected.SignatureValueBytes, sigHashName, RSASignaturePadding.Pkcs1); }
                catch (CryptographicException) { valid = false; }

                if (valid)
                {
                    verifiedSigner = trustedCandidates[i].Decision.Signer!;
                    break;
                }
            }
        }

        if (verifiedSigner is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

        // Stage 6: Verify EVERY expected reference digest under strict holdback (dispose/zero all staged selections on ANY failure!).
        var verifiedRefs = ImmutableArray.CreateBuilder<VerifiedXmlReference>(matchedPairs.Length);
        try
        {
            for (int i = 0; i < matchedPairs.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (InspectedReference actual, XmlExpectedReference expected, XmlTargetSelector? selector, string? objId) = matchedPairs[i];

                switch (expected.Kind)
                {
                    case XmlReferenceKind.SameDocumentXml:
                        verifiedRefs.Add(VerifySameDocumentXmlReference(xmlInput.Span, actual, selector!, profile, limits, verifiedSigner, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingXmlObject:
                        verifiedRefs.Add(VerifyEnvelopingXmlObjectReference(xmlInput.Span, inspected, actual, objId!, profile, limits, verifiedSigner, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingBase64Object:
                    {
                        if (!inspected.ObjectOrdinalsById.TryGetValue(objId!, out int objOrdinal))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_OBJECT_NOT_FOUND");

                        (byte[] computedDigest, VerifiedBinarySelection binSel) = HashAndExtractBase64Object(
                            xmlInput.Span,
                            objOrdinal,
                            actual.Uri,
                            actual.DigestAlgorithm,
                            limits);

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                        {
                            binSel.Dispose();
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_REFERENCE_DIGEST_MISMATCH");
                        }

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            XmlReferenceKind.EnvelopingBase64Object,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes.ToArray(),
                            binSel.Length,
                            null,
                            binSel));
                        break;
                    }

                    case XmlReferenceKind.DetachedBinary:
                    case XmlReferenceKind.DetachedBase64:
                    case XmlReferenceKind.DetachedXml:
                    {
                        XmlCanonicalizationAlgorithm detachedC14nAlg = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
                        if (expected.Kind == XmlReferenceKind.DetachedXml &&
                            !XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out detachedC14nAlg))
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
                        }

                        (byte[] computedDigest, long consumedBytes) = await expected.DetachedResource!.ComputeDigestAsync(
                            actual.DigestAlgorithm,
                            limits,
                            actual.PrefixList ?? [],
                            detachedC14nAlg,
                            cancellationToken).ConfigureAwait(false);

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_REFERENCE_DIGEST_MISMATCH");

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            expected.Kind,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes.ToArray(),
                            consumedBytes,
                            null,
                            null));
                        break;
                    }
                }
            }

            return new VerifiedXmlSignatureBundle(profile.Name, verifiedSigner, verifiedRefs.MoveToImmutable());
        }
        catch
        {
            for (int i = 0; i < verifiedRefs.Count; i++)
            {
                verifiedRefs[i].XmlSelection?.Dispose();
                verifiedRefs[i].BinarySelection?.Dispose();
            }
            throw;
        }
    }

    private static VerifiedXmlReference VerifySameDocumentXmlReference(
        ReadOnlySpan<byte> xmlInput,
        InspectedReference actual,
        XmlTargetSelector selector,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        XmlVerifiedSigner verifiedSigner,
        CancellationToken cancellationToken)
    {
        if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm refC14nAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");

        Span<byte> computed = stackalloc byte[64];
        var canonWriter = new XmlPooledBufferWriter(Math.Min(Math.Max(xmlInput.Length, 512), limits.MaxExpandedCanonicalBytes), zeroBuffersOnDispose: true);
        try
        {
            int len = Utf8Canonicalizer.CanonicalizeAndHash(
                xmlInput,
                actual.DigestAlgorithm,
                computed,
                canonWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = refC14nAlg,
                    InclusiveNamespacePrefixes = actual.PrefixList ?? [],
                    Limits = limits,
                    TargetSelector = selector,
                    ExcludeEnvelopedSignature = false,
                },
                cancellationToken);

            if (!CryptographicOperations.FixedTimeEquals(computed[..len], actual.DeclaredDigestBytes))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_REFERENCE_DIGEST_MISMATCH");

            string targetId = actual.Uri[1..];
            var sel = VerifiedXmlSelection.CreateFromSlice(
                canonWriter.WrittenSpan,
                profile.Name,
                selector.ElementName!,
                targetId,
                verifiedSigner,
                "Outer document elements outside this verified multi-reference target");
            return new VerifiedXmlReference(
                actual.Uri,
                XmlReferenceKind.SameDocumentXml,
                actual.DigestAlgorithm,
                actual.DeclaredDigestBytes.ToArray(),
                canonWriter.WrittenSpan.Length,
                sel,
                null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
            canonWriter.Dispose();
        }
    }

    private static VerifiedXmlReference VerifyEnvelopingXmlObjectReference(
        ReadOnlySpan<byte> xmlInput,
        InspectedMultiSignature inspected,
        InspectedReference actual,
        string objId,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        XmlVerifiedSigner verifiedSigner,
        CancellationToken cancellationToken)
    {
        if (!inspected.ObjectOrdinalsById.TryGetValue(objId, out int objOrdinal))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_OBJECT_NOT_FOUND");

        if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm objC14nAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");

        Span<byte> computed = stackalloc byte[64];
        var canonWriter = new XmlPooledBufferWriter(Math.Min(Math.Max(xmlInput.Length, 512), limits.MaxExpandedCanonicalBytes), zeroBuffersOnDispose: true);
        try
        {
            _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                xmlInput,
                objOrdinal,
                canonWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = objC14nAlg,
                    InclusiveNamespacePrefixes = actual.PrefixList ?? [],
                    Limits = limits,
                },
                cancellationToken);

            HashAlgorithmName hName = Utf8Canonicalizer.GetHashAlgorithmName(actual.DigestAlgorithm, out _);
            int len;
            using (IncrementalHash hasher = IncrementalHash.CreateHash(hName))
            {
                hasher.AppendData(canonWriter.WrittenSpan);
                len = hasher.GetHashAndReset(computed);
            }

            if (!CryptographicOperations.FixedTimeEquals(computed[..len], actual.DeclaredDigestBytes))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_REFERENCE_DIGEST_MISMATCH");

            var sel = VerifiedXmlSelection.CreateFromSlice(
                canonWriter.WrittenSpan,
                profile.Name,
                new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace),
                objId,
                verifiedSigner,
                "Enveloping ds:Signature wrapper outside verified ds:Object");
            return new VerifiedXmlReference(
                actual.Uri,
                XmlReferenceKind.EnvelopingXmlObject,
                actual.DigestAlgorithm,
                actual.DeclaredDigestBytes.ToArray(),
                canonWriter.WrittenSpan.Length,
                sel,
                null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
            canonWriter.Dispose();
        }
    }

    /// <summary>Reads a bounded signature XML <see cref="PipeReader"/> and verifies against the exact expected reference set.</summary>
    public static async ValueTask<VerifiedXmlSignatureBundle> VerifyMultiReferenceAsync(
        PipeReader xmlPipeReader,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlPipeReader);
        ArgumentNullException.ThrowIfNull(expectedReferences);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        ValidateMultiVerifyPreconditions(expectedReferences, effective);
        byte[] staged = await XmlDetachedResource.ReadBoundedPipeAsync(xmlPipeReader, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return await VerifyMultiReferenceAsync(staged, expectedReferences, expectedSignatureParent, trustPolicy, effective, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
    }

    /// <summary>Reads a bounded signature XML <see cref="Stream"/> and verifies against the exact expected reference set.</summary>
    public static async ValueTask<VerifiedXmlSignatureBundle> VerifyMultiReferenceAsync(
        Stream xmlStream,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlStream);
        ArgumentNullException.ThrowIfNull(expectedReferences);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        if (!xmlStream.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(xmlStream));
        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        ValidateMultiVerifyPreconditions(expectedReferences, effective);
        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(xmlStream, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return await VerifyMultiReferenceAsync(staged, expectedReferences, expectedSignatureParent, trustPolicy, effective, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
    }

    // -------------------------------------------------------------------------
    // Internal Helpers
    // -------------------------------------------------------------------------

    private static void ValidateMultiSigningOptions(XmlSigningOptions options)
    {
        XmlSignatureProfile profile = options.Profile;
        string sigUri = XmlSecurityAlgorithmUris.GetUri(options.SignatureAlgorithm);
        if (!profile.IsSignatureAlgorithmAllowed(sigUri, out XmlSignatureAlgorithm sigAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
        if (sigAlg is not (XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);

        string digestUri = XmlSecurityAlgorithmUris.GetUri(options.DigestAlgorithm);
        if (!profile.IsDigestAlgorithmAllowed(digestUri, out XmlDigestAlgorithm digestAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);

        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
        }
        if (options.InclusiveNamespacePrefixes.Count > 0 && !XmlSecurityAlgorithmUris.IsExclusive(c14nAlg))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCLUSIVE_PREFIXES_FOR_INCLUSIVE_C14N");
        }
    }

    private static HashAlgorithmName GetSignatureHashAlgorithmName(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 => HashAlgorithmName.SHA256,
        XmlSignatureAlgorithm.RsaSha384 => HashAlgorithmName.SHA384,
        XmlSignatureAlgorithm.RsaSha512 => HashAlgorithmName.SHA512,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    private static void ValidateReferenceTransformsForKind(InspectedReference actual, XmlReferenceKind expectedKind, XmlSignatureProfile profile)
    {
        switch (expectedKind)
        {
            case XmlReferenceKind.DetachedBinary:
                if (actual.Transforms.Count != 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
                break;

            case XmlReferenceKind.DetachedBase64:
            case XmlReferenceKind.EnvelopingBase64Object:
                if (actual.Transforms.Count != 1 || actual.Transforms[0] != XmlTransformAlgorithm.Base64)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
                break;

            case XmlReferenceKind.SameDocumentXml:
            case XmlReferenceKind.EnvelopingXmlObject:
            case XmlReferenceKind.DetachedXml:
                if (actual.Transforms.Count != 1 ||
                    !XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm refC14n) ||
                    !profile.IsCanonicalizationAlgorithmAllowed(XmlSecurityAlgorithmUris.GetUri(refC14n), out _))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
                }
                if (actual.PrefixList is not null && !XmlSecurityAlgorithmUris.IsExclusive(refC14n))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_PARAM");
                break;

            default:
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
        }
    }

    private static byte[] BuildStandaloneSignatureUtf8(
        XmlSigningOptions options,
        XmlSigningCredentials credentials,
        IReadOnlyList<BuiltReference> references,
        byte[]? appendedObjectUtf8,
        ReadOnlySpan<byte> hostDocumentUtf8 = default,
        SpliceTarget? hostPlacement = null)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string sigUri = XmlSecurityAlgorithmUris.GetUri(options.SignatureAlgorithm);
        string digestUri = XmlSecurityAlgorithmUris.GetUri(options.DigestAlgorithm);

        using var signedInfoSink = new XmlPooledBufferWriter(512 * Math.Max(references.Count, 1), zeroBuffersOnDispose: true);
        byte[] canonicalSignedInfo;
        if (!XmlSecurityAlgorithmUris.IsExclusive(options.CanonicalizationAlgorithm) &&
            hostPlacement is { } placement &&
            !hostDocumentUtf8.IsEmpty)
        {
            // Inclusive C14N 1.0 / 1.1 inherits ancestor xmlns:* and xml:* (lang/space/base fixup) from the host document.
            using (var writer = new Utf8XmlWriter(signedInfoSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: Math.Max(256L * 1024L, options.Limits.MaxInputBytes), namespaceMode: true))
            {
                writer.StartElement("Signature");
                writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
                WriteMultiRefSignedInfo(writer, includeXmlns: false, c14nUri, sigUri, digestUri, references);
                writer.EndElement();
                writer.Complete();
            }

            byte[] provisionalDoc = SpliceUtf8(hostDocumentUtf8, placement, signedInfoSink.WrittenSpan);
            try
            {
                using var canonicalWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
                _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                    provisionalDoc,
                    placement.SignedInfoOrdinal,
                    canonicalWriter,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = options.CanonicalizationAlgorithm,
                        Limits = options.Limits,
                    });
                canonicalSignedInfo = canonicalWriter.ToArray();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(provisionalDoc);
            }
        }
        else
        {
            using (var writer = new Utf8XmlWriter(signedInfoSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: Math.Max(256L * 1024L, options.Limits.MaxInputBytes), namespaceMode: true))
            {
                WriteMultiRefSignedInfo(writer, includeXmlns: true, c14nUri, sigUri, digestUri, references);
                writer.Complete();
            }

            canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                signedInfoSink.WrittenSpan,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                });
        }

        string signatureBase64;
        RSA signingKey = credentials.AcquireRsaHandle(out bool shouldDisposeKey);
        try
        {
            if (signingKey.KeySize < options.Profile.MinimumRsaKeySizeBits)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");

            HashAlgorithmName sigHashName = GetSignatureHashAlgorithmName(options.SignatureAlgorithm);
            byte[] sigBytes;
            try
            {
                sigBytes = signingKey.SignData(canonicalSignedInfo, sigHashName, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGN_FAILED", ex);
            }
            signatureBase64 = Convert.ToBase64String(sigBytes);
        }
        finally
        {
            if (shouldDisposeKey)
                signingKey.Dispose();
            CryptographicOperations.ZeroMemory(canonicalSignedInfo);
        }

        bool emitCert = options.IncludeKeyInfoCertificate && credentials.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(options.KeyName);
        if (emitKeyName && !XmlName.IsValidXmlChars(options.KeyName))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_KEY_NAME");
        }

        int extraLen = appendedObjectUtf8?.Length ?? 0;
        long maxDocBytes = Math.Max(1024L * 1024L, (long)signedInfoSink.WrittenCount + extraLen + 65536L);
        int writerMaxDepth = Math.Max(64, (int)Math.Min(int.MaxValue, (long)options.Limits.MaxDepth + 4L));
        int writerMaxAttrs = Math.Max(64, options.Limits.MaxAttributesPerElement);

        using var sigSink = new XmlPooledBufferWriter(signedInfoSink.WrittenCount + extraLen + 2048, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(
            sigSink,
            maxDepth: writerMaxDepth,
            maxNameLength: 4096,
            maxAttributes: writerMaxAttrs,
            maxDocumentBytes: maxDocBytes,
            namespaceMode: true,
            lexicalMode: appendedObjectUtf8 is not null))
        {
            writer.StartElement("Signature");
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteMultiRefSignedInfo(writer, includeXmlns: false, c14nUri, sigUri, digestUri, references);
            writer.StartElement("SignatureValue");
            writer.Text(signatureBase64);
            writer.EndElement();

            if (emitCert || emitKeyName)
            {
                writer.StartElement("KeyInfo");
                if (emitCert)
                {
                    writer.StartElement("X509Data");
                    writer.StartElement("X509Certificate");
                    writer.Base64Value(credentials.Certificate!.RawDataMemory.Span);
                    writer.EndElement();
                    writer.EndElement();
                }
                if (emitKeyName)
                {
                    writer.StartElement("KeyName");
                    writer.Text(options.KeyName!);
                    writer.EndElement();
                }
                writer.EndElement();
            }

            if (appendedObjectUtf8 is not null)
                writer.WriteRawUtf8(appendedObjectUtf8);

            writer.EndElement();
            writer.Complete();
        }

        return sigSink.ToArray();
    }

    private static void WriteMultiRefSignedInfo(
        Utf8XmlWriter writer,
        bool includeXmlns,
        string c14nUri,
        string sigUri,
        string digestUri,
        IReadOnlyList<BuiltReference> references)
    {
        writer.StartElement("SignedInfo");
        if (includeXmlns)
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
        writer.StartElement("CanonicalizationMethod");
        writer.Attribute("Algorithm", c14nUri);
        writer.EndElement();
        writer.StartElement("SignatureMethod");
        writer.Attribute("Algorithm", sigUri);
        writer.EndElement();

        for (int i = 0; i < references.Count; i++)
        {
            BuiltReference r = references[i];
            writer.StartElement("Reference");
            writer.Attribute("URI", r.Uri);
            if (r.Transforms.Length > 0)
            {
                writer.StartElement("Transforms");
                for (int t = 0; t < r.Transforms.Length; t++)
                {
                    string tUri = XmlSecurityAlgorithmUris.GetUri(r.Transforms[t]);
                    writer.StartElement("Transform");
                    writer.Attribute("Algorithm", tUri);
                    if (XmlSecurityAlgorithmUris.IsExclusiveTransform(r.Transforms[t]) && r.InclusivePrefixes is not null)
                    {
                        writer.StartElement("InclusiveNamespaces");
                        writer.Attribute("xmlns", ExcC14nNamespace);
                        writer.Attribute("PrefixList", r.InclusivePrefixes);
                        writer.EndElement();
                    }
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.StartElement("DigestMethod");
            writer.Attribute("Algorithm", digestUri);
            writer.EndElement();
            writer.StartElement("DigestValue");
            writer.Text(r.DigestBase64);
            writer.EndElement();
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static (byte[] Digest, VerifiedBinarySelection Selection) HashAndExtractBase64Object(
        ReadOnlySpan<byte> utf8,
        int objectOrdinal,
        string referenceUri,
        XmlDigestAlgorithm digestAlgorithm,
        XmlSecurityLimits limits)
    {
        HashAlgorithmName hashName = Utf8Canonicalizer.GetHashAlgorithmName(digestAlgorithm, out _);
        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        var capture = new XmlPooledBufferWriter(Math.Min(limits.MaxDecodedBase64Bytes, 4096), zeroBuffersOnDispose: true);
        var decoder = new IncrementalBase64Hasher(hasher, capture, limits.MaxDecodedBase64Bytes);

        var reader = CreateReader(utf8, limits);
        int ordinal = 0;
        int depth = 0;
        int objDepth = -1;

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    ordinal++;
                    depth++;
                    if (ordinal == objectOrdinal)
                        objDepth = depth;
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == objDepth)
                        break;
                    depth--;
                }
                else if (objDepth > 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.Whitespace or XmlTokenType.CData)
                {
                    if (!reader.ValueIsEscaped && !reader.HasValueSequence)
                    {
                        decoder.Append(reader.ValueSpan);
                    }
                    else
                    {
                        string text = reader.GetString();
                        byte[] bytes = Encoding.UTF8.GetBytes(text);
                        try
                        {
                            decoder.Append(bytes);
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(bytes);
                        }
                    }
                }
            }

            decoder.Complete();
            byte[] digest = hasher.GetHashAndReset();
            VerifiedBinarySelection selection = VerifiedBinarySelection.CreateFromSlice(capture.WrittenSpan, referenceUri);
            return (digest, selection);
        }
        finally
        {
            decoder.Dispose();
            capture.Dispose();
        }
    }

    private static InspectedMultiSignature InspectMultiSignature(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector? expectedSignatureParent,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = CreateReader(utf8, limits);
        var arena = new Utf8ByteArena(4096, Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024));
        var stack = new List<MultiFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var attrs = new List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)>(8);
        var leafText = new StringBuilder(256);

        byte[]? expectedParentLocal = null;
        byte[]? expectedParentNs = null;
        byte[]? parentIdLocal = null;
        byte[]? parentIdNs = null;
        byte[][]? parentAncLocals = null;
        byte[][]? parentAncNs = null;

        if (expectedSignatureParent is not null)
        {
            if (expectedSignatureParent.IsWholeDocument && expectedSignatureParent.ElementName is { } er)
            {
                expectedParentLocal = Encoding.UTF8.GetBytes(er.Name);
                expectedParentNs = Encoding.UTF8.GetBytes(er.Namespace);
            }
            else if (!expectedSignatureParent.IsWholeDocument)
            {
                expectedParentLocal = Encoding.UTF8.GetBytes(expectedSignatureParent.ElementName!.Name);
                expectedParentNs = Encoding.UTF8.GetBytes(expectedSignatureParent.ElementName!.Namespace);
                if (expectedSignatureParent.IdAttributeRule is { } pidRule)
                {
                    parentIdLocal = Encoding.UTF8.GetBytes(pidRule.LocalName);
                    parentIdNs = Encoding.UTF8.GetBytes(pidRule.NamespaceUri);
                }
                int ac = expectedSignatureParent.ExpectedAncestorPath.Count;
                parentAncLocals = new byte[ac][];
                parentAncNs = new byte[ac][];
                for (int i = 0; i < ac; i++)
                {
                    parentAncLocals[i] = Encoding.UTF8.GetBytes(expectedSignatureParent.ExpectedAncestorPath[i].Name);
                    parentAncNs[i] = Encoding.UTF8.GetBytes(expectedSignatureParent.ExpectedAncestorPath[i].Namespace);
                }
            }
        }

        int elementOrdinal = 0;
        int sigCount = 0;
        bool sigPlacementOk = false;
        int signedInfoOrdinal = -1;
        int signedInfoCount = 0;
        int sigValCount = 0;
        int keyInfoCount = 0;
        int c14nCount = 0;
        int sigMethodCount = 0;
        int signedInfoIncCount = 0;

        string? c14nUri = null;
        string? sigUri = null;
        string[]? signedInfoPrefixList = null;
        string? sigValueB64 = null;

        var references = new List<InspectedReference>(4);
        var objectOrdinals = new Dictionary<string, int>(StringComparer.Ordinal);

        // Current reference accumulator
        string? curRefUri = null;
        bool curRefHasUri = false;
        var curRefTransforms = new List<XmlTransformAlgorithm>(2);
        string[]? curRefPrefixList = null;
        int curRefIncCount = 0;
        int curRefTransformsElemCount = 0;
        int curRefDigestMethodCount = 0;
        int curRefDigestValueCount = 0;
        string? curRefDigestUri = null;
        string? curRefDigestB64 = null;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    elementOrdinal++;
                    int depth = stack.Count + 1;
                    int arenaMark = arena.Mark();
                    nsResolver.PushScope();

                    ArenaSlice elemPrefix = arena.AppendPrefix(ref reader);
                    ArenaSlice elemLocal = arena.AppendLocalName(ref reader);

                    attrs.Clear();
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        ArenaSlice aPrefix = arena.AppendPrefix(ref reader);
                        ArenaSlice aLocal = arena.AppendLocalName(ref reader);
                        ArenaSlice aVal = arena.AppendNormalizedValue(ref reader);
                        if (!nsResolver.TryDeclare(arena.GetSpan(aPrefix), arena.GetSpan(aLocal), arena.GetSpan(aVal)))
                            attrs.Add((aPrefix, aLocal, aVal));
                    }

                    ArenaSlice elemNs = arena.ResolveNamespace(nsResolver, elemPrefix, isAttribute: false);

                    bool isSigParent = false;
                    if (expectedSignatureParent is not null)
                    {
                        if (expectedSignatureParent.IsWholeDocument)
                        {
                            if (depth == 1 && (expectedParentLocal is null ||
                                (arena.Equals(elemLocal, expectedParentLocal) && arena.Equals(elemNs, expectedParentNs!))))
                            {
                                isSigParent = true;
                            }
                        }
                        else if (arena.Equals(elemLocal, expectedParentLocal!) &&
                            arena.Equals(elemNs, expectedParentNs!) &&
                            MultiAncestorPathMatches(stack, ref arena, parentAncLocals!, parentAncNs!))
                        {
                            if (parentIdLocal is null)
                            {
                                isSigParent = true;
                            }
                            else
                            {
                                for (int i = 0; i < attrs.Count; i++)
                                {
                                    ArenaSlice aNs = arena.ResolveNamespace(nsResolver, attrs[i].Prefix, isAttribute: true);
                                    if (arena.Equals(attrs[i].Local, parentIdLocal) && arena.Equals(aNs, parentIdNs!))
                                    {
                                        isSigParent = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    MultiRole parentRole = stack.Count > 0 ? stack[^1].Role : MultiRole.None;
                    MultiRole role = ClassifyMultiRole(ref arena, elemNs, elemLocal, parentRole, curRefTransforms);

                    switch (role)
                    {
                        case MultiRole.Signature:
                            sigCount++;
                            if (sigCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_MULTIPLE_SIGNATURES");
                            sigPlacementOk = expectedSignatureParent is null
                                ? depth == 1
                                : stack.Count > 0 && stack[^1].IsSigParent;
                            break;

                        case MultiRole.SignedInfo:
                            signedInfoCount++;
                            if (signedInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNED_INFO");
                            signedInfoOrdinal = elementOrdinal;
                            break;

                        case MultiRole.SignatureValue:
                            sigValCount++;
                            if (sigValCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_VALUE");
                            leafText.Clear();
                            break;

                        case MultiRole.KeyInfo:
                            keyInfoCount++;
                            if (keyInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            break;

                        case MultiRole.Object:
                        {
                            string? objId = GetUnqualifiedAttr(attrs, ref arena, "Id"u8);
                            if (!string.IsNullOrEmpty(objId))
                            {
                                if (!XmlName.IsValidNCName(objId))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_ID");
                                if (!objectOrdinals.TryAdd(objId, elementOrdinal))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_ID");
                            }
                            break;
                        }

                        case MultiRole.CanonicalizationMethod:
                            c14nCount++;
                            if (c14nCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N");
                            c14nUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case MultiRole.SignatureMethod:
                            sigMethodCount++;
                            if (sigMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_METHOD");
                            sigUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case MultiRole.Reference:
                            if (references.Count >= limits.MaxReferences)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
                            string? typeAttr = GetUnqualifiedAttr(attrs, ref arena, "Type"u8);
                            if (!string.IsNullOrEmpty(typeAttr))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_TYPE");
                            curRefUri = GetUnqualifiedAttr(attrs, ref arena, "URI"u8, out curRefHasUri);
                            curRefTransforms.Clear();
                            curRefPrefixList = null;
                            curRefIncCount = 0;
                            curRefTransformsElemCount = 0;
                            curRefDigestMethodCount = 0;
                            curRefDigestValueCount = 0;
                            curRefDigestUri = null;
                            curRefDigestB64 = null;
                            break;

                        case MultiRole.Transforms:
                            curRefTransformsElemCount++;
                            if (curRefTransformsElemCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_TRANSFORMS");
                            break;

                        case MultiRole.Transform:
                        {
                            string? tAlg = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            if (!XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(tAlg, out XmlTransformAlgorithm parsedT))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_TRANSFORM");
                            curRefTransforms.Add(parsedT);
                            if (curRefTransforms.Count > limits.MaxTransformsPerReference)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_TRANSFORMS");
                            break;
                        }

                        case MultiRole.DigestMethod:
                            curRefDigestMethodCount++;
                            if (curRefDigestMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                            curRefDigestUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case MultiRole.DigestValue:
                            curRefDigestValueCount++;
                            if (curRefDigestValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_VALUE");
                            leafText.Clear();
                            break;

                        case MultiRole.InclusiveNamespaces:
                        {
                            string? rawPl = GetUnqualifiedAttr(attrs, ref arena, "PrefixList"u8, out bool hasPl);
                            if (!hasPl)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INVALID_PREFIX_LIST");
                            string[]? parsedPl = ParseAndValidatePrefixList(rawPl!);
                            if (parentRole == MultiRole.CanonicalizationMethod)
                            {
                                signedInfoIncCount++;
                                if (signedInfoIncCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N_PARAM");
                                signedInfoPrefixList = parsedPl;
                            }
                            else
                            {
                                curRefIncCount++;
                                if (curRefIncCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N_PARAM");
                                curRefPrefixList = parsedPl;
                            }
                            break;
                        }
                    }

                    stack.Add(new MultiFrame(elemLocal, elemNs, depth, arenaMark, isSigParent, role));
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.Whitespace or XmlTokenType.CData && stack.Count > 0)
                {
                    MultiRole topRole = stack[^1].Role;
                    if (topRole is MultiRole.DigestValue or MultiRole.SignatureValue)
                        leafText.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    MultiFrame frame = stack[^1];
                    stack.RemoveAt(stack.Count - 1);

                    if (frame.Role == MultiRole.DigestValue)
                    {
                        curRefDigestB64 = leafText.ToString();
                    }
                    else if (frame.Role == MultiRole.SignatureValue)
                    {
                        sigValueB64 = leafText.ToString();
                    }
                    else if (frame.Role == MultiRole.Reference)
                    {
                        if (!curRefHasUri || curRefUri is null)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MISSING_REFERENCE_URI");
                        if (curRefDigestMethodCount != 1 || curRefDigestValueCount != 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_REFERENCE");
                        if (!profile.IsDigestAlgorithmAllowed(curRefDigestUri, out XmlDigestAlgorithm dAlg))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
                        XmlCryptoProviderCapabilities.EnsureSupported(dAlg);

                        byte[] digestBytes = DecodeStrictBase64(curRefDigestB64, "STX_SEC_INVALID_DIGEST_VALUE");
                        _ = Utf8Canonicalizer.GetHashAlgorithmName(dAlg, out int expectedLen);
                        if (digestBytes.Length != expectedLen)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_INVALID_DIGEST_LENGTH");

                        references.Add(new InspectedReference(
                            curRefUri,
                            dAlg,
                            digestBytes,
                            curRefTransforms.ToArray(),
                            curRefPrefixList));
                    }

                    nsResolver.PopScope();
                    arena.Rewind(frame.ArenaMark);
                }

                more = reader.Read();
            }

            if (sigCount == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_SIGNATURE_MISSING");
            if (!sigPlacementOk)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_SIGNATURE_LOCATION_MISMATCH");
            if (signedInfoCount != 1 || sigValCount != 1 || signedInfoOrdinal < 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNATURE");
            if (c14nCount != 1 || sigMethodCount != 1 || references.Count == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNED_INFO");

            if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
            }
            if (signedInfoIncCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(c14nAlg))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
            }
            if (!profile.IsSignatureAlgorithmAllowed(sigUri, out XmlSignatureAlgorithm sigAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
            if (sigAlg is not (XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);

            byte[] sigBytes = DecodeStrictBase64(sigValueB64, "STX_SEC_INVALID_SIGNATURE_VALUE");
            if (sigBytes.Length < profile.MinimumRsaKeySizeBits / 8)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

            return new InspectedMultiSignature(
                signedInfoOrdinal,
                c14nAlg,
                sigAlg,
                signedInfoPrefixList,
                sigBytes,
                references,
                objectOrdinals);
        }
        finally
        {
            arena.Dispose();
        }
    }

    private static MultiRole ClassifyMultiRole(
        ref Utf8ByteArena arena,
        ArenaSlice elemNs,
        ArenaSlice elemLocal,
        MultiRole parentRole,
        List<XmlTransformAlgorithm> currentTransforms)
    {
        if (parentRole == MultiRole.SignatureMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIG_METHOD_PARAM");
        if (parentRole == MultiRole.DigestMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DIGEST_PARAM");
        if (parentRole == MultiRole.InclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
        if (parentRole is MultiRole.DigestValue or MultiRole.SignatureValue)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

        bool isDs = arena.Equals(elemNs, XmlDsigNamespaceUtf8);
        if (isDs && arena.Equals(elemLocal, "Signature"u8))
            return MultiRole.Signature;

        if (parentRole == MultiRole.CanonicalizationMethod)
        {
            if (arena.Equals(elemNs, ExcC14nNamespaceUtf8) && arena.Equals(elemLocal, "InclusiveNamespaces"u8))
                return MultiRole.InclusiveNamespaces;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
        }

        if (parentRole == MultiRole.Transform)
        {
            if (currentTransforms.Count > 0 &&
                XmlSecurityAlgorithmUris.IsExclusiveTransform(currentTransforms[^1]) &&
                arena.Equals(elemNs, ExcC14nNamespaceUtf8) &&
                arena.Equals(elemLocal, "InclusiveNamespaces"u8))
            {
                return MultiRole.InclusiveNamespaces;
            }
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_PARAM");
        }

        if (parentRole is MultiRole.KeyInfo or MultiRole.KeyInfoDescendant)
            return MultiRole.KeyInfoDescendant;
        if (parentRole is MultiRole.Object or MultiRole.ObjectDescendant)
            return MultiRole.ObjectDescendant;

        if (parentRole == MultiRole.Signature)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");
            if (arena.Equals(elemLocal, "SignedInfo"u8)) return MultiRole.SignedInfo;
            if (arena.Equals(elemLocal, "SignatureValue"u8)) return MultiRole.SignatureValue;
            if (arena.Equals(elemLocal, "KeyInfo"u8)) return MultiRole.KeyInfo;
            if (arena.Equals(elemLocal, "Object"u8)) return MultiRole.Object;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");
        }

        if (parentRole == MultiRole.SignedInfo)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
            if (arena.Equals(elemLocal, "CanonicalizationMethod"u8)) return MultiRole.CanonicalizationMethod;
            if (arena.Equals(elemLocal, "SignatureMethod"u8)) return MultiRole.SignatureMethod;
            if (arena.Equals(elemLocal, "Reference"u8)) return MultiRole.Reference;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
        }

        if (parentRole == MultiRole.Reference)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");
            if (arena.Equals(elemLocal, "Transforms"u8)) return MultiRole.Transforms;
            if (arena.Equals(elemLocal, "DigestMethod"u8)) return MultiRole.DigestMethod;
            if (arena.Equals(elemLocal, "DigestValue"u8)) return MultiRole.DigestValue;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");
        }

        if (parentRole == MultiRole.Transforms)
        {
            if (isDs && arena.Equals(elemLocal, "Transform"u8))
                return MultiRole.Transform;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_CHILD");
        }

        return MultiRole.None;
    }

    private static SpliceTarget LocateSpliceParent(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector selector,
        XmlSecurityLimits limits)
    {
        var reader = CreateReader(utf8, limits);
        var arena = new Utf8ByteArena(4096, Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024));
        var stack = new List<MultiFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var attrs = new List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)>(8);

        byte[]? expectedLocal = selector.ElementName is { } en ? Encoding.UTF8.GetBytes(en.Name) : null;
        byte[]? expectedNs = selector.ElementName is { } en2 ? Encoding.UTF8.GetBytes(en2.Namespace) : null;
        byte[]? idLocal = selector.IdAttributeRule is { } explicitRule ? Encoding.UTF8.GetBytes(explicitRule.LocalName) : null;
        byte[]? idNs = selector.IdAttributeRule is { } explicitRule2 ? Encoding.UTF8.GetBytes(explicitRule2.NamespaceUri) : null;

        byte[][]? ancLocals = null;
        byte[][]? ancNs = null;
        if (!selector.IsWholeDocument)
        {
            int ac = selector.ExpectedAncestorPath.Count;
            ancLocals = new byte[ac][];
            ancNs = new byte[ac][];
            for (int i = 0; i < ac; i++)
            {
                ancLocals[i] = Encoding.UTF8.GetBytes(selector.ExpectedAncestorPath[i].Name);
                ancNs[i] = Encoding.UTF8.GetBytes(selector.ExpectedAncestorPath[i].Namespace);
            }
        }

        byte[]? foundQName = null;
        bool foundEmpty = false;
        int spliceOffset = -1;
        int signedInfoOrdinal = -1;
        int elementOrdinal = 0;
        int matchCount = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    elementOrdinal++;
                    int depth = stack.Count + 1;
                    int arenaMark = arena.Mark();
                    nsResolver.PushScope();
                    ArenaSlice qname = arena.AppendName(ref reader);
                    ArenaSlice prefix = arena.AppendPrefix(ref reader);
                    ArenaSlice local = arena.AppendLocalName(ref reader);

                    attrs.Clear();
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        ArenaSlice ap = arena.AppendPrefix(ref reader);
                        ArenaSlice al = arena.AppendLocalName(ref reader);
                        ArenaSlice av = arena.AppendNormalizedValue(ref reader);
                        if (!nsResolver.TryDeclare(arena.GetSpan(ap), arena.GetSpan(al), arena.GetSpan(av)))
                            attrs.Add((ap, al, av));
                    }

                    ArenaSlice ns = arena.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    if (arena.Equals(local, "Signature"u8) && arena.Equals(ns, XmlDsigNamespaceUtf8))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ALREADY_SIGNED");

                    bool isMatch = false;
                    if (selector.IsWholeDocument)
                    {
                        if (depth == 1 && (expectedLocal is null || (arena.Equals(local, expectedLocal) && arena.Equals(ns, expectedNs!))))
                        {
                            isMatch = true;
                            matchCount++;
                            foundQName = arena.GetSpan(qname).ToArray();
                        }
                    }
                    else if (arena.Equals(local, expectedLocal!) && arena.Equals(ns, expectedNs!) &&
                        MultiAncestorPathMatches(stack, ref arena, ancLocals!, ancNs!))
                    {
                        if (idLocal is null)
                        {
                            matchCount++;
                            if (matchCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                            isMatch = true;
                            foundQName = arena.GetSpan(qname).ToArray();
                        }
                        else
                        {
                            for (int i = 0; i < attrs.Count; i++)
                            {
                                ArenaSlice aNs = arena.ResolveNamespace(nsResolver, attrs[i].Prefix, isAttribute: true);
                                if (arena.Equals(attrs[i].Local, idLocal) && arena.Equals(aNs, idNs!))
                                {
                                    matchCount++;
                                    if (matchCount > 1)
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                                    isMatch = true;
                                    foundQName = arena.GetSpan(qname).ToArray();
                                    break;
                                }
                            }
                        }
                    }

                    stack.Add(new MultiFrame(local, ns, depth, arenaMark, isMatch, MultiRole.None));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    MultiFrame frame = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    if (frame.IsSigParent)
                    {
                        signedInfoOrdinal = elementOrdinal + 2;
                        int endPos = checked((int)reader.BytesConsumed);
                        if (endPos >= 2 && utf8[endPos - 2] == (byte)'/' && utf8[endPos - 1] == (byte)'>')
                        {
                            foundEmpty = true;
                            spliceOffset = endPos - 2;
                        }
                        else
                        {
                            foundEmpty = false;
                            spliceOffset = utf8[..endPos].LastIndexOf((byte)'<');
                        }
                    }
                    nsResolver.PopScope();
                    arena.Rewind(frame.ArenaMark);
                }

                more = reader.Read();
            }

            if (matchCount == 0 || foundQName is null || spliceOffset < 0 || signedInfoOrdinal < 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");
            return new SpliceTarget(foundQName, foundEmpty, spliceOffset, signedInfoOrdinal);
        }
        finally
        {
            arena.Dispose();
        }
    }

    private static byte[] SpliceUtf8(ReadOnlySpan<byte> utf8, SpliceTarget target, ReadOnlySpan<byte> insertion)
    {
        if (target.IsEmptyElement)
        {
            int slashIdx = target.Offset;
            ReadOnlySpan<byte> prefix = utf8[..slashIdx];
            ReadOnlySpan<byte> suffix = utf8[(slashIdx + 2)..];
            byte[] res = new byte[prefix.Length + 1 + insertion.Length + 2 + target.QualifiedNameUtf8.Length + 1 + suffix.Length];
            int pos = 0;
            prefix.CopyTo(res.AsSpan(pos)); pos += prefix.Length;
            res[pos++] = (byte)'>';
            insertion.CopyTo(res.AsSpan(pos)); pos += insertion.Length;
            res[pos++] = (byte)'<';
            res[pos++] = (byte)'/';
            target.QualifiedNameUtf8.CopyTo(res.AsSpan(pos)); pos += target.QualifiedNameUtf8.Length;
            res[pos++] = (byte)'>';
            suffix.CopyTo(res.AsSpan(pos));
            return res;
        }

        byte[] result = new byte[utf8.Length + insertion.Length];
        utf8[..target.Offset].CopyTo(result);
        insertion.CopyTo(result.AsSpan(target.Offset));
        utf8[target.Offset..].CopyTo(result.AsSpan(target.Offset + insertion.Length));
        return result;
    }

    private static ReadOnlySpan<byte> StripLeadingBomAndXmlDeclaration(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> span = utf8;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            span = span[3..];
        if (span.StartsWith("<?xml"u8) && span.Length > 5 && span[5] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            int end = span.IndexOf("?>"u8);
            if (end >= 0)
                span = span[(end + 2)..];
        }
        return span;
    }

    private static byte[]? EnsureDefaultNamespaceUndeclaredIfAbsent(ReadOnlySpan<byte> bodyWithoutDecl, XmlSecurityLimits limits)
    {
        var reader = CreateReader(bodyWithoutDecl, limits);
        while (reader.Read())
        {
            if (reader.TokenType != XmlTokenType.StartElement)
                continue;

            int nameEnd = checked((int)reader.TokenStartIndex) + 1 + reader.NameSpan.Length;
            bool hasDefaultXmlns = false;
            while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
            {
                if (reader.GetPrefix().Length == 0 && string.Equals(reader.GetLocalName(), "xmlns", StringComparison.Ordinal))
                {
                    hasDefaultXmlns = true;
                    break;
                }
            }

            if (hasDefaultXmlns)
                return null;

            ReadOnlySpan<byte> undecl = " xmlns=\"\""u8;
            byte[] isolated = new byte[bodyWithoutDecl.Length + undecl.Length];
            bodyWithoutDecl[..nameEnd].CopyTo(isolated);
            undecl.CopyTo(isolated.AsSpan(nameEnd));
            bodyWithoutDecl[nameEnd..].CopyTo(isolated.AsSpan(nameEnd + undecl.Length));
            return isolated;
        }
        return null;
    }

    private static void EnsureProfileRequiredTransformsMatch(XmlSignatureProfile profile, XmlTransformAlgorithm[] transforms)
    {
        if (profile.RequiredTransforms.Count == 0)
            return;

        string[] uris = new string[transforms.Length];
        for (int i = 0; i < transforms.Length; i++)
            uris[i] = XmlSecurityAlgorithmUris.GetUri(transforms[i]);

        if (!profile.MatchesRequiredTransforms(uris))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");
    }

    private static void ValidateMultiVerifyPreconditions(IReadOnlyList<XmlExpectedReference> expectedReferences, XmlVerificationOptions effective)
    {
        if (expectedReferences.Count == 0)
            throw new ArgumentException("At least one expected reference is required.", nameof(expectedReferences));
        if (expectedReferences.Count > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_REFERENCES");
        if (expectedReferences.Count > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");
    }

    private static byte[] WrapInDsObjectElement(string objectId, ReadOnlySpan<byte> innerUtf8)
    {
        byte[] open = Encoding.UTF8.GetBytes($"<Object xmlns=\"http://www.w3.org/2000/09/xmldsig#\" Id=\"{objectId}\">");
        ReadOnlySpan<byte> close = "</Object>"u8;
        byte[] buf = new byte[open.Length + innerUtf8.Length + close.Length];
        open.CopyTo(buf, 0);
        innerUtf8.CopyTo(buf.AsSpan(open.Length));
        close.CopyTo(buf.AsSpan(open.Length + innerUtf8.Length));
        return buf;
    }

    private static byte[] WrapInDsObjectElementNoXmlns(string objectId, ReadOnlySpan<byte> innerUtf8)
    {
        byte[] open = Encoding.UTF8.GetBytes($"<Object Id=\"{objectId}\">");
        ReadOnlySpan<byte> close = "</Object>"u8;
        byte[] buf = new byte[open.Length + innerUtf8.Length + close.Length];
        open.CopyTo(buf, 0);
        innerUtf8.CopyTo(buf.AsSpan(open.Length));
        close.CopyTo(buf.AsSpan(open.Length + innerUtf8.Length));
        return buf;
    }

    private static async ValueTask WriteToStreamChunkedAsync(Stream destination, byte[] data, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(WriteChunkBytes, data.Length - offset);
            await destination.WriteAsync(data.AsMemory(offset, len), cancellationToken).ConfigureAwait(false);
            offset += len;
        }
    }

    private static async ValueTask WriteToPipeChunkedAsync(PipeWriter destination, byte[] data, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(WriteChunkBytes, data.Length - offset);
            Span<byte> span = destination.GetSpan(len);
            data.AsSpan(offset, len).CopyTo(span);
            destination.Advance(len);
            FlushResult fr = await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (fr.IsCanceled)
                throw new OperationCanceledException(cancellationToken);
            offset += len;
            if (fr.IsCompleted)
            {
                if (offset < data.Length)
                    throw new IOException("Destination PipeWriter completed before all signed XML bytes were written.");
                break;
            }
        }
    }

    private static string? GetUnqualifiedAttr(
        List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)> attrs,
        ref Utf8ByteArena arena,
        ReadOnlySpan<byte> localName) =>
        GetUnqualifiedAttr(attrs, ref arena, localName, out _);

    private static string? GetUnqualifiedAttr(
        List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)> attrs,
        ref Utf8ByteArena arena,
        ReadOnlySpan<byte> localName,
        out bool found)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.IsEmpty && arena.Equals(attrs[i].Local, localName))
            {
                found = true;
                return Encoding.UTF8.GetString(arena.GetSpan(attrs[i].Value));
            }
        }
        found = false;
        return null;
    }

    private static readonly SearchValues<char> s_prefixListWhitespace = SearchValues.Create(" \t\r\n");

    private static string[]? ParseAndValidatePrefixList(string prefixList)
    {
        ReadOnlySpan<char> span = prefixList.AsSpan();
        List<string>? tokens = null;
        foreach (Range range in span.SplitAny(s_prefixListWhitespace))
        {
            ReadOnlySpan<char> token = span[range];
            if (token.IsEmpty)
                continue;

            if (token is "#default")
            {
                (tokens ??= new List<string>(4)).Add("#default");
            }
            else if (XmlName.IsValidNCName(token))
            {
                (tokens ??= new List<string>(4)).Add(token.ToString());
            }
            else
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_PREFIX_LIST");
            }
        }
        return tokens is null ? null : tokens.ToArray();
    }

    private static byte[] DecodeStrictBase64(string? text, string failureCode)
    {
        if (text is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, failureCode);
        try { return Convert.FromBase64String(text); }
        catch (FormatException ex) { throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, failureCode, ex); }
    }

    private static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8, XmlSecurityLimits limits) =>
        new(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

    private static bool MultiAncestorPathMatches(List<MultiFrame> stack, ref Utf8ByteArena arena, byte[][] expectedLocals, byte[][] expectedNs)
    {
        if (stack.Count != expectedLocals.Length) return false;
        for (int i = 0; i < expectedLocals.Length; i++)
        {
            if (!arena.Equals(stack[i].Local, expectedLocals[i]) || !arena.Equals(stack[i].Namespace, expectedNs[i]))
                return false;
        }
        return true;
    }

    private enum MultiRole : byte
    {
        None = 0,
        Signature = 1,
        SignedInfo = 2,
        CanonicalizationMethod = 3,
        SignatureMethod = 4,
        Reference = 5,
        Transforms = 6,
        Transform = 7,
        DigestMethod = 8,
        DigestValue = 9,
        SignatureValue = 10,
        KeyInfo = 11,
        KeyInfoDescendant = 12,
        Object = 13,
        ObjectDescendant = 14,
        InclusiveNamespaces = 15,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct MultiFrame(ArenaSlice local, ArenaSlice ns, int depth, int arenaMark, bool isSigParent, MultiRole role)
    {
        public readonly ArenaSlice Local = local;
        public readonly ArenaSlice Namespace = ns;
        public readonly int Depth = depth;
        public readonly int ArenaMark = arenaMark;
        public readonly bool IsSigParent = isSigParent;
        public readonly MultiRole Role = role;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BuiltReference(string Uri, string DigestBase64, XmlTransformAlgorithm[] Transforms, string? InclusivePrefixes);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SpliceTarget(byte[] QualifiedNameUtf8, bool IsEmptyElement, int Offset, int SignedInfoOrdinal);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InspectedReference(
        string Uri,
        XmlDigestAlgorithm DigestAlgorithm,
        byte[] DeclaredDigestBytes,
        IReadOnlyList<XmlTransformAlgorithm> Transforms,
        string[]? PrefixList);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InspectedMultiSignature(
        int SignedInfoOrdinal,
        XmlCanonicalizationAlgorithm CanonicalizationAlgorithm,
        XmlSignatureAlgorithm SignatureAlgorithm,
        string[]? SignedInfoPrefixList,
        byte[] SignatureValueBytes,
        List<InspectedReference> References,
        Dictionary<string, int> ObjectOrdinalsById);
}
