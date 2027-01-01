using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;

namespace CoreXml.Cryptography;

/// <summary>
/// Describes an additional <c>&lt;ds:Object&gt;</c> element to embed inside <c>&lt;ds:Signature&gt;</c> during multi-reference signing
/// (for example, XAdES <c>&lt;xades:QualifyingProperties&gt;</c>).
/// </summary>
public sealed class XmlSignatureObjectSpec
{
    /// <summary>Gets the optional NCName <c>Id</c> attribute emitted on <c>&lt;ds:Object&gt;</c>.</summary>
    public string? Id { get; }

    /// <summary>Gets the well-formed UTF-8 XML content placed inside <c>&lt;ds:Object&gt;...&lt;/ds:Object&gt;</c>.</summary>
    public ReadOnlyMemory<byte> InnerXmlUtf8 { get; }

    /// <summary>Initializes a new <see cref="XmlSignatureObjectSpec"/>.</summary>
    public XmlSignatureObjectSpec(ReadOnlyMemory<byte> innerXmlUtf8, string? id = null)
    {
        if (innerXmlUtf8.IsEmpty)
            throw new ArgumentException("Object inner XML cannot be empty.", nameof(innerXmlUtf8));
        if (id is not null)
            XmlExpectedReference.ValidateNcNameId(id, nameof(id));
        InnerXmlUtf8 = innerXmlUtf8;
        Id = id;
    }
}

/// <summary>
/// Describes an additional pre-digested <c>&lt;ds:Reference&gt;</c> (for example, a XAdES <c>SignedProperties</c> reference
/// targeting an element embedded via <see cref="XmlSignatureObjectSpec"/>) for multi-reference signing.
/// </summary>
public sealed class XmlAdditionalReference
{
    /// <summary>Gets the <c>URI</c> attribute value.</summary>
    public string Uri { get; }

    /// <summary>Gets the optional <c>Type</c> attribute URI (for example, <c>http://uri.etsi.org/01903#SignedProperties</c>).</summary>
    public string? ReferenceType { get; }

    /// <summary>Gets the digest bytes matching the signing options' <see cref="XmlDigestAlgorithm"/>.</summary>
    public ReadOnlyMemory<byte> DigestBytes { get; }

    /// <summary>Gets the transform sequence declared on the reference.</summary>
    public IReadOnlyList<XmlTransformAlgorithm> Transforms => _transforms;

    /// <summary>Gets optional Exclusive C14N <c>InclusiveNamespaces PrefixList</c> string.</summary>
    public string? InclusivePrefixes { get; }

    private readonly ImmutableArray<XmlTransformAlgorithm> _transforms;

    /// <summary>Initializes a new <see cref="XmlAdditionalReference"/>.</summary>
    public XmlAdditionalReference(
        string uri,
        ReadOnlyMemory<byte> digestBytes,
        IEnumerable<XmlTransformAlgorithm> transforms,
        string? referenceType = null,
        string? inclusivePrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(transforms);
        if (digestBytes.IsEmpty)
            throw new ArgumentException("Digest bytes cannot be empty.", nameof(digestBytes));
        if (referenceType is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(referenceType);
            if (referenceType.Length > 2048 || referenceType.AsSpan().ContainsAny(XmlSecurityPreflight.WhitespaceOrControlChars))
                throw new ArgumentException("Reference Type URI must be a non-empty URI without whitespace or control characters.", nameof(referenceType));
        }

        Uri = uri;
        ReferenceType = referenceType;
        DigestBytes = digestBytes.ToArray();
        _transforms = XmlSignatureProfile.SnapshotEnums(transforms, nameof(transforms), allowEmpty: true);
        InclusivePrefixes = string.IsNullOrWhiteSpace(inclusivePrefixes) ? null : inclusivePrefixes;
    }
}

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
        byte[] signed;
        using (XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = XmlEnvelopedSignature.Sign(staged.WrittenSpan, targetSelector, credentials, effective, cancellationToken);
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
        byte[] signed;
        using (XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = XmlEnvelopedSignature.Sign(staged.WrittenSpan, targetSelector, credentials, effective, cancellationToken);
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

        byte[] signed = XmlEnvelopedSignature.SerializeAndSign(value, targetSelector, credentials, context, options, cancellationToken);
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

        byte[] signed = XmlEnvelopedSignature.SerializeAndSign(value, targetSelector, credentials, serializerOptions, options, cancellationToken);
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
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return XmlEnvelopedSignature.Verify(staged.WrittenSpan, targetSelector, trustPolicy, effective, cancellationToken);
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
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return XmlEnvelopedSignature.Verify(staged.WrittenSpan, targetSelector, trustPolicy, effective, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // 2. Enveloping <ds:Object> Signatures (XML and Base64 Binary)
    // -------------------------------------------------------------------------

    /// <summary>Creates an enveloping XMLDSig <c>ds:Signature</c> over an XML payload embedded in <c>&lt;Object Id="..."&gt;</c>.</summary>
    public static byte[] SignEnvelopingXml(
        ReadOnlySpan<byte> utf8XmlPayload,
        string objectId,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        XmlExpectedReference.ValidateNcNameId(objectId, nameof(objectId));
        cancellationToken.ThrowIfCancellationRequested();

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopingRsaSha256ExcC14nV1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");
        XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
        EnsureProfileRequiredTransformsMatch(effective.Profile, [refC14nTransform]);

        if (utf8XmlPayload.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8XmlPayload.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        // Preflight the payload XML before wrapping (prohibits DTDs, malformed XML, excessive depth/attributes).
        _ = XmlSecurityPreflight.Analyze(utf8XmlPayload, XmlTargetSelector.WholeDocument, signatureProfile: null, encryptionProfile: null, effective.Limits, cancellationToken);

        ReadOnlySpan<byte> bodyWithoutDecl = StripLeadingBomAndXmlDeclaration(utf8XmlPayload);
        byte[]? isolatedPayload = null;
        byte[]? objectElementXml = null;
        byte[]? objectInnerWithoutNs = null;
        try
        {
            isolatedPayload = EnsureDefaultNamespaceUndeclaredIfAbsent(bodyWithoutDecl, effective.Limits);
            ReadOnlySpan<byte> effectiveBody = isolatedPayload is not null ? isolatedPayload.AsSpan() : bodyWithoutDecl;

            objectElementXml = WrapInDsObjectElement(objectId, effectiveBody);
            // Preflight the wrapped <Object> to confirm no duplicate ID matching objectId exists inside payload.
            var objSelector = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace));
            _ = XmlSecurityPreflight.Analyze(objectElementXml, objSelector, signatureProfile: effective.Profile, encryptionProfile: null, effective.Limits, cancellationToken);

            var c14nOpts = new XmlCanonicalizationOptions
            {
                Algorithm = effective.CanonicalizationAlgorithm,
                InclusiveNamespacePrefixes = effective.InclusiveNamespacePrefixes,
                Limits = effective.Limits,
            };

            StackBuffer64<byte> digestBufStorage = default;
            Span<byte> digestBuf = digestBufStorage.AsSpan();
            int digestLen = Utf8Canonicalizer.ComputeDigestByUri(objectElementXml, effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, digestBuf, c14nOpts, cancellationToken);

            var refSpec = new BuiltReference(
                Uri: "#" + objectId,
                DigestBytes: digestBuf[..digestLen].ToArray(),
                Transforms: [refC14nTransform],
                InclusivePrefixes: effective.InclusiveNamespacePrefixes.Count > 0 ? string.Join(' ', effective.InclusiveNamespacePrefixes) : null);

            objectInnerWithoutNs = WrapInDsObjectElementNoXmlns(objectId, effectiveBody);
            return BuildStandaloneSignatureUtf8(effective, credentials, [refSpec], objectInnerWithoutNs, cancellationToken: cancellationToken);
        }
        finally
        {
            if (isolatedPayload is not null)
                CryptographicOperations.ZeroMemory(isolatedPayload);
            if (objectElementXml is not null)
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, context);
        try
        {
            return SignEnvelopingXml(serialized, objectId, credentials, options, cancellationToken);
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, serializerOptions);
        try
        {
            return SignEnvelopingXml(serialized, objectId, credentials, options, cancellationToken);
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        XmlExpectedReference.ValidateNcNameId(objectId, nameof(objectId));
        cancellationToken.ThrowIfCancellationRequested();

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopingBase64RsaSha256V1 };
        ValidateMultiSigningOptions(effective);
        if (!effective.Profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");
        EnsureProfileRequiredTransformsMatch(effective.Profile, [XmlTransformAlgorithm.Base64]);
        if (binaryPayload.Length > effective.Limits.MaxDecodedBase64Bytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");

        StackBuffer64<byte> digestStorage = default;
        Span<byte> digest = digestStorage.AsSpan();
        int digestLen;
        using (IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, out _))
        {
            hasher.AppendData(binaryPayload);
            digestLen = hasher.GetHashAndReset(digest);
        }

        int idByteCount = Encoding.UTF8.GetByteCount(objectId);
        int b64Len = System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(binaryPayload.Length);
        ReadOnlySpan<byte> openStart = "<Object Id=\""u8;
        ReadOnlySpan<byte> openEnd = "\">"u8;
        ReadOnlySpan<byte> close = "</Object>"u8;
        byte[] objectElement = new byte[openStart.Length + idByteCount + openEnd.Length + b64Len + close.Length];
        try
        {
            int pos = 0;
            openStart.CopyTo(objectElement.AsSpan(pos)); pos += openStart.Length;
            pos += Encoding.UTF8.GetBytes(objectId, objectElement.AsSpan(pos));
            openEnd.CopyTo(objectElement.AsSpan(pos)); pos += openEnd.Length;
            OperationStatus status = System.Buffers.Text.Base64.EncodeToUtf8(binaryPayload, objectElement.AsSpan(pos), out _, out int b64Written);
            if (status != OperationStatus.Done)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");
            pos += b64Written;
            close.CopyTo(objectElement.AsSpan(pos));
            pos += close.Length;

            var refSpec = new BuiltReference(
                Uri: "#" + objectId,
                DigestBytes: digest[..digestLen].ToArray(),
                Transforms: [XmlTransformAlgorithm.Base64],
                InclusivePrefixes: null);

            return BuildStandaloneSignatureUtf8(effective, credentials, [refSpec], objectElement.AsSpan(0, pos), cancellationToken: cancellationToken);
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
        if (!effective.Profile.IdAttributeRule.Equals(XmlIdAttributeRule.Id))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");
        EnsureProfileRequiredTransformsMatch(effective.Profile, [XmlTransformAlgorithm.Base64]);

        byte[] signed;
        using (XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(binarySource, effective.Limits.MaxDecodedBase64Bytes, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = SignEnvelopingBase64(staged.WrittenSpan, objectId, credentials, effective, cancellationToken);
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

        return VerifyMultiReferenceAsyncCore(signatureXml, [expected], expectedSignatureParent: null, trustPolicy, effective, "verify-enveloping", cancellationToken);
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_REFERENCE");
        if (resources.Count == 0)
            throw new ArgumentException("At least one detached resource is required.", nameof(resources));
        if (resources.Count > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_REFERENCES");
        if (resources.Count > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_DISALLOWED");

        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        var builtRefs = new List<BuiltReference>(resources.Count);

        for (int i = 0; i < resources.Count; i++)
        {
            XmlDetachedResource res = resources[i] ?? throw new ArgumentException("Detached resources cannot contain null entries.", nameof(resources));
            if (res.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !effective.Profile.AllowContentIdReferences)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
            if (!seenUris.Add(res.ReferenceUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");

            XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
            XmlTransformAlgorithm[] transforms = res.ContentKind switch
            {
                XmlDetachedContentKind.BinaryOctets => [],
                XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
                XmlDetachedContentKind.CanonicalizedXml => [refC14nTransform],
                _ => throw new ArgumentOutOfRangeException(nameof(resources)),
            };
            EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
            XmlDetachedDigestResult digestResult = await res.ComputeDigestByUriAsync(effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, effective.Limits, overrideInclusivePrefixes: null, effective.CanonicalizationAlgorithm, teeHashers: null, cancellationToken).ConfigureAwait(false);
            byte[] digest = digestResult.Digest;
            string? prefixList = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                ? string.Join(' ', res.InclusiveNamespacePrefixes)
                : null;

            builtRefs.Add(new BuiltReference(res.ReferenceUri, digest, transforms, prefixList));
        }

        return BuildStandaloneSignatureUtf8(effective, credentials, builtRefs, appendedObjectUtf8: null, cancellationToken: cancellationToken);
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

    /// <summary>Synchronously verifies a detached XMLDSig <c>ds:Signature</c> against the exact set of explicitly caller-bound detached resources.</summary>
    public static VerifiedXmlSignatureBundle VerifyDetached(
        ReadOnlySpan<byte> detachedSignatureXml,
        IReadOnlyList<XmlDetachedResource> boundResources,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boundResources);
        if (boundResources.Count == 0)
            throw new ArgumentException("At least one caller-bound detached resource is required.", nameof(boundResources));
        cancellationToken.ThrowIfCancellationRequested();

        var expected = new XmlExpectedReference[boundResources.Count];
        for (int i = 0; i < boundResources.Count; i++)
            expected[i] = XmlExpectedReference.ForDetachedResource(boundResources[i]);

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1 };
        return VerifyMultiReferenceCore(detachedSignatureXml, expected, expectedSignatureParent: null, trustPolicy, effective, "verify-detached", cancellationToken);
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
        return VerifyMultiReferenceAsyncCore(detachedSignatureXml, expected, expectedSignatureParent: null, trustPolicy, effective, "verify-detached", cancellationToken);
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
        ValidateAllowedNestedSignatureParent(effective.AllowedNestedSignatureParent, signaturePlacementParent, nameof(options));

        int totalRefs = xmlTargets.Count + (detachedResources?.Count ?? 0);
        if (totalRefs == 0)
            throw new ArgumentException("At least one XML target or detached resource is required.", nameof(xmlTargets));
        if (totalRefs > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_REFERENCES");
        if (totalRefs > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_DISALLOWED");
        if (utf8XmlDocument.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8XmlDocument.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        for (int i = 0; i < xmlTargets.Count; i++)
        {
            XmlTargetSelector target = xmlTargets[i] ?? throw new ArgumentException("XML targets cannot contain null entries.", nameof(xmlTargets));
            if (target.IsWholeDocument || target.IdAttributeRule is null)
                throw new ArgumentException("Multi-reference XML targets must select identified elements (#ID) via XmlTargetSelector.ForIdentifiedElement.", nameof(xmlTargets));
            if (!effective.Profile.AllowSameDocumentIdReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
        }

        // Single-pass preflight: DTD prohibition, limits, document-wide ID uniqueness,
        // reject already-signed documents, locate signature placement splice point, and resolve all xmlTargets.
        var extraction = new PreflightExtractionState
        {
            Mode = PreflightMode.MultiSignatureSign,
            RejectExistingSignature = true,
            ExtraTargets = xmlTargets,
            AllowedNestedSignatureParent = effective.AllowedNestedSignatureParent,
            CustomSignatureProvider = effective.CustomSignatureProvider ?? credentials.CustomSignatureProvider,
        };
        _ = XmlSecurityPreflight.AnalyzeCore(
            utf8XmlDocument.Span,
            signaturePlacementParent,
            signatureProfile: effective.Profile,
            encryptionProfile: null,
            effective.Limits,
            requireTargetReferenceMatch: false,
            ref extraction,
            cancellationToken);

        var placement = new SpliceTarget(
            extraction.TargetQNameUtf8!,
            extraction.IsEmptyElement,
            extraction.SpliceOffset,
            extraction.SignedInfoOrdinal);

        var builtRefs = new BuiltReference[totalRefs];
        int builtCount = 0;
        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        string? prefixList = effective.InclusiveNamespacePrefixes.Count > 0 ? string.Join(' ', effective.InclusiveNamespacePrefixes) : null;

        BuildXmlReferenceDigests(
            utf8XmlDocument.Span,
            xmlTargets,
            extraction.ResolvedExtraTargets!,
            effective,
            placement,
            prefixList,
            seenUris,
            builtRefs,
            ref builtCount,
            cancellationToken);

        if (detachedResources is not null)
        {
            if (detachedResources.Count > 0 && !effective.Profile.AllowDetachedReferences)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_REFERENCE");

            for (int i = 0; i < detachedResources.Count; i++)
            {
                XmlDetachedResource res = detachedResources[i] ?? throw new ArgumentException("Detached resources cannot contain null entries.", nameof(detachedResources));
                if (res.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !effective.Profile.AllowContentIdReferences)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
                if (!seenUris.Add(res.ReferenceUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");

                XmlTransformAlgorithm detachedC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
                XmlTransformAlgorithm[] transforms = res.ContentKind switch
                {
                    XmlDetachedContentKind.BinaryOctets => [],
                    XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
                    XmlDetachedContentKind.CanonicalizedXml => [detachedC14nTransform],
                    _ => throw new ArgumentOutOfRangeException(nameof(detachedResources)),
                };
                EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
                XmlDetachedDigestResult digestResult = await res.ComputeDigestByUriAsync(effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, effective.Limits, overrideInclusivePrefixes: null, effective.CanonicalizationAlgorithm, teeHashers: null, cancellationToken).ConfigureAwait(false);
                byte[] digest = digestResult.Digest;
                string? resPrefixList = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                    ? string.Join(' ', res.InclusiveNamespacePrefixes)
                    : null;

                builtRefs[builtCount++] = new BuiltReference(res.ReferenceUri, digest, transforms, resPrefixList);
            }
        }

        byte[] sigUtf8 = BuildStandaloneSignatureUtf8(effective, credentials, builtRefs, appendedObjectUtf8: default, hostDocumentUtf8: utf8XmlDocument.Span, hostPlacement: placement, cancellationToken: cancellationToken);
        try
        {
            return SpliceUtf8(utf8XmlDocument.Span, placement, sigUtf8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sigUtf8);
        }
    }

    /// <summary>
    /// Signs one or more same-document <c>#ID</c> XML targets, optional caller-bound detached resources,
    /// optional additional <c>&lt;ds:Object&gt;</c> elements, and optional additional <c>&lt;ds:Reference&gt;</c> entries
    /// (supporting <c>Type</c> attributes such as XAdES <c>SignedProperties</c>) with a single <c>ds:Signature</c>.
    /// </summary>
    public static async ValueTask<byte[]> SignMultiReferenceAsync(
        ReadOnlyMemory<byte> utf8XmlDocument,
        IReadOnlyList<XmlTargetSelector> xmlTargets,
        XmlTargetSelector signaturePlacementParent,
        XmlSigningCredentials credentials,
        IReadOnlyList<XmlDetachedResource>? detachedResources,
        IReadOnlyList<XmlSignatureObjectSpec>? additionalObjects,
        IReadOnlyList<XmlAdditionalReference>? additionalReferences,
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlTargets);
        ArgumentNullException.ThrowIfNull(signaturePlacementParent);
        ArgumentNullException.ThrowIfNull(credentials);

        XmlSigningOptions effective = options ?? new XmlSigningOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        ValidateMultiSigningOptions(effective);
        ValidateAllowedNestedSignatureParent(effective.AllowedNestedSignatureParent, signaturePlacementParent, nameof(options));

        int totalRefs = xmlTargets.Count + (detachedResources?.Count ?? 0) + (additionalReferences?.Count ?? 0);
        if (totalRefs == 0)
            throw new ArgumentException("At least one XML target, detached resource, or additional reference is required.", nameof(xmlTargets));
        if (totalRefs > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_REFERENCES");
        if (totalRefs > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_DISALLOWED");
        if (utf8XmlDocument.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8XmlDocument.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        for (int i = 0; i < xmlTargets.Count; i++)
        {
            XmlTargetSelector target = xmlTargets[i] ?? throw new ArgumentException("XML targets cannot contain null entries.", nameof(xmlTargets));
            if (target.IsWholeDocument || target.IdAttributeRule is null)
                throw new ArgumentException("Multi-reference XML targets must select identified elements (#ID) via XmlTargetSelector.ForIdentifiedElement.", nameof(xmlTargets));
            if (!effective.Profile.AllowSameDocumentIdReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");
        }

        var extraction = new PreflightExtractionState
        {
            Mode = PreflightMode.MultiSignatureSign,
            RejectExistingSignature = true,
            ExtraTargets = xmlTargets,
            AllowedNestedSignatureParent = effective.AllowedNestedSignatureParent,
            CustomSignatureProvider = effective.CustomSignatureProvider ?? credentials.CustomSignatureProvider,
        };
        _ = XmlSecurityPreflight.AnalyzeCore(
            utf8XmlDocument.Span,
            signaturePlacementParent,
            signatureProfile: effective.Profile,
            encryptionProfile: null,
            effective.Limits,
            requireTargetReferenceMatch: false,
            ref extraction,
            cancellationToken);

        var placement = new SpliceTarget(
            extraction.TargetQNameUtf8!,
            extraction.IsEmptyElement,
            extraction.SpliceOffset,
            extraction.SignedInfoOrdinal);

        var builtRefs = new BuiltReference[totalRefs];
        int builtCount = 0;
        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        string? prefixList = effective.InclusiveNamespacePrefixes.Count > 0 ? string.Join(' ', effective.InclusiveNamespacePrefixes) : null;

        BuildXmlReferenceDigests(
            utf8XmlDocument.Span,
            xmlTargets,
            extraction.ResolvedExtraTargets!,
            effective,
            placement,
            prefixList,
            seenUris,
            builtRefs,
            ref builtCount,
            cancellationToken);

        if (detachedResources is not null)
        {
            if (detachedResources.Count > 0 && !effective.Profile.AllowDetachedReferences)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_REFERENCE");

            for (int i = 0; i < detachedResources.Count; i++)
            {
                XmlDetachedResource res = detachedResources[i] ?? throw new ArgumentException("Detached resources cannot contain null entries.", nameof(detachedResources));
                if (res.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !effective.Profile.AllowContentIdReferences)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
                if (!seenUris.Add(res.ReferenceUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");

                XmlTransformAlgorithm detachedC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
                XmlTransformAlgorithm[] transforms = res.ContentKind switch
                {
                    XmlDetachedContentKind.BinaryOctets => [],
                    XmlDetachedContentKind.Base64Text => [XmlTransformAlgorithm.Base64],
                    XmlDetachedContentKind.CanonicalizedXml => [detachedC14nTransform],
                    _ => throw new ArgumentOutOfRangeException(nameof(detachedResources)),
                };
                EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
                XmlDetachedDigestResult digestResult = await res.ComputeDigestByUriAsync(effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, effective.Limits, overrideInclusivePrefixes: null, effective.CanonicalizationAlgorithm, teeHashers: null, cancellationToken).ConfigureAwait(false);
                byte[] digest = digestResult.Digest;
                string? resPrefixList = res.ContentKind == XmlDetachedContentKind.CanonicalizedXml && res.InclusiveNamespacePrefixes.Count > 0
                    ? string.Join(' ', res.InclusiveNamespacePrefixes)
                    : null;

                builtRefs[builtCount++] = new BuiltReference(res.ReferenceUri, digest, transforms, resPrefixList);
            }
        }

        if (additionalReferences is not null)
        {
            using IncrementalHash _probe = Utf8Canonicalizer.CreateIncrementalHash(effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, out int expectedDigestLen);
            for (int i = 0; i < additionalReferences.Count; i++)
            {
                XmlAdditionalReference addRef = additionalReferences[i] ?? throw new ArgumentException("Additional references cannot contain null entries.", nameof(additionalReferences));
                if (!seenUris.Add(addRef.Uri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");
                if (addRef.DigestBytes.Length != expectedDigestLen)
                    throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Additional reference digest length must be {expectedDigestLen} bytes for {effective.ResolveDigestAlgorithmUri()}."), nameof(additionalReferences));

                XmlTransformAlgorithm[] transforms = [.. addRef.Transforms];
                EnsureProfileRequiredTransformsMatch(effective.Profile, transforms);
                builtRefs[builtCount++] = new BuiltReference(addRef.Uri, addRef.DigestBytes.ToArray(), transforms, addRef.InclusivePrefixes, addRef.ReferenceType);
            }
        }

        using var objectsWriter = new XmlPooledBufferWriter(additionalObjects is { Count: > 0 } ? 1024 : 0, zeroBuffersOnDispose: true);
        if (additionalObjects is { Count: > 0 })
        {
            for (int i = 0; i < additionalObjects.Count; i++)
            {
                XmlSignatureObjectSpec objSpec = additionalObjects[i] ?? throw new ArgumentException("Additional objects cannot contain null entries.", nameof(additionalObjects));
                ReadOnlySpan<byte> bodyWithoutDecl = StripLeadingBomAndXmlDeclaration(objSpec.InnerXmlUtf8.Span);
                byte[] wrappedForPreflight = objSpec.Id is not null
                    ? WrapInDsObjectElement(objSpec.Id, bodyWithoutDecl)
                    : WrapInDsObjectElementNoId(bodyWithoutDecl);
                try
                {
                    _ = XmlSecurityPreflight.Analyze(
                        wrappedForPreflight,
                        XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace)),
                        signatureProfile: null,
                        encryptionProfile: null,
                        effective.Limits,
                        cancellationToken);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(wrappedForPreflight);
                }

                if (objSpec.Id is not null)
                {
                    objectsWriter.Write("<Object Id=\""u8);
                    byte[] idUtf8 = Encoding.UTF8.GetBytes(objSpec.Id);
                    objectsWriter.Write(idUtf8);
                    objectsWriter.Write("\">"u8);
                }
                else
                {
                    objectsWriter.Write("<Object>"u8);
                }
                objectsWriter.Write(bodyWithoutDecl);
                objectsWriter.Write("</Object>"u8);
            }
        }

        byte[] sigUtf8 = BuildStandaloneSignatureUtf8(effective, credentials, builtRefs, objectsWriter.WrittenSpan, hostDocumentUtf8: utf8XmlDocument.Span, hostPlacement: placement, cancellationToken: cancellationToken);
        try
        {
            return SpliceUtf8(utf8XmlDocument.Span, placement, sigUtf8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sigUtf8);
        }
    }

    private static void BuildXmlReferenceDigests(
        ReadOnlySpan<byte> utf8XmlDocument,
        IReadOnlyList<XmlTargetSelector> xmlTargets,
        ResolvedExtraTarget[] resolvedTargets,
        XmlSigningOptions effective,
        SpliceTarget placement,
        string? prefixList,
        HashSet<string> seenUris,
        BuiltReference[] builtRefs,
        ref int builtCount,
        CancellationToken cancellationToken)
    {
        StackBuffer64<byte> digestBufStorage = default;
        Span<byte> digestBuf = digestBufStorage.AsSpan();
        try
        {
            XmlTransformAlgorithm refC14nTransform = XmlSecurityAlgorithmUris.MapCanonicalizationToTransform(effective.CanonicalizationAlgorithm);
            XmlTransformAlgorithm[] xmlRefTransforms = [refC14nTransform];
            EnsureProfileRequiredTransformsMatch(effective.Profile, xmlRefTransforms);

            for (int i = 0; i < xmlTargets.Count; i++)
            {
                XmlTargetSelector target = xmlTargets[i];
                ResolvedExtraTarget resolved = resolvedTargets[i];

                // Reject overlapping placement where <ds:Signature> would be spliced inside a signed target (would mutate its digest).
                if (resolved.StartOffset <= placement.Offset &&
                    placement.Offset < resolved.StartOffset + resolved.Length)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_OVERLAPPING_SIGNATURE_PLACEMENT");
                }

                string uri = "#" + resolved.TargetId;
                if (!seenUris.Add(uri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");

                var c14nOpts = new XmlCanonicalizationOptions
                {
                    Algorithm = effective.CanonicalizationAlgorithm,
                    InclusiveNamespacePrefixes = effective.InclusiveNamespacePrefixes,
                    Limits = effective.Limits,
                    TargetSelector = target,
                    ExcludeEnvelopedSignature = false,
                };

                int digestLen = Utf8Canonicalizer.ComputeDigestByUri(utf8XmlDocument, effective.ResolveDigestAlgorithmUri(), effective.Profile.CryptoProviders, digestBuf, c14nOpts, cancellationToken);
                builtRefs[builtCount++] = new BuiltReference(
                    uri,
                    digestBuf[..digestLen].ToArray(),
                    xmlRefTransforms,
                    prefixList);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digestBuf);
        }
    }

    /// <summary>
    /// Synchronously verifies a multi-reference, enveloping, or detached XMLDSig signature against an exact expected reference set.
    /// Holds back all verified selections until <c>ds:SignedInfo</c> and every expected <c>ds:Reference</c> digest pass;
    /// any absent, repeated, substituted, or extra reference fails closed.
    /// </summary>
    public static VerifiedXmlSignatureBundle VerifyMultiReference(
        ReadOnlySpan<byte> xmlInput,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        VerifyMultiReferenceCore(
            xmlInput,
            expectedReferences,
            expectedSignatureParent,
            trustPolicy,
            options,
            "verify-multi-reference",
            cancellationToken);

    private static VerifiedXmlSignatureBundle VerifyMultiReferenceCore(
        ReadOnlySpan<byte> xmlInput,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options,
        string auditOperation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedReferences);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        XmlSignatureProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmldsig", auditOperation);

        VerifiedXmlSignatureBundle bundle;
        XmlVerifiedSigner resultSigner;
        string resultSigAlgUri;
        XmlAlgorithmSecurityTier resultSecurityTier;
        try
        {
            ValidateMultiVerifyPreconditions(expectedReferences, expectedSignatureParent, effective);

            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

            if (xmlInput.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
            if (xmlInput.Length > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            var sharedBudget = new CanonicalBudget(limits);
            VerifyMultiReferencePrelude(
                xmlInput,
                expectedReferences,
                expectedSignatureParent,
                effective.AllowedNestedSignatureParent,
                trustPolicy,
                profile,
                limits,
                sharedBudget,
                effective.CustomSignatureProvider,
                cancellationToken,
                out XmlVerifiedSigner verifiedSigner,
                out string sigAlgUri,
                out XmlAlgorithmSecurityTier securityTier,
                out (MultiInspectedRef Actual, XmlExpectedReference Expected, XmlTargetSelector? Selector, string? ObjectId)[] matchedPairs,
                out Dictionary<string, int>? objectOrdinalsById);
            resultSigner = verifiedSigner;
            resultSigAlgUri = sigAlgUri;
            resultSecurityTier = securityTier;

        // Verify EVERY expected reference digest under strict holdback (dispose/zero all staged selections on ANY failure!).
        var verifiedRefs = ImmutableArray.CreateBuilder<VerifiedXmlReference>(matchedPairs.Length);
        try
        {
            for (int i = 0; i < matchedPairs.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (MultiInspectedRef actual, XmlExpectedReference expected, XmlTargetSelector? selector, string? objId) = matchedPairs[i];
                string refDigestUri = actual.DigestAlgorithmUri ?? XmlSecurityAlgorithmUris.GetUri(actual.DigestAlgorithm);

                switch (expected.Kind)
                {
                    case XmlReferenceKind.SameDocumentXml:
                        verifiedRefs.Add(VerifySameDocumentXmlReference(xmlInput, actual, selector!, profile, limits, sharedBudget, verifiedSigner, sigAlgUri, securityTier, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingXmlObject:
                        verifiedRefs.Add(VerifyEnvelopingXmlObjectReference(xmlInput, objectOrdinalsById, actual, objId!, profile, limits, sharedBudget, verifiedSigner, sigAlgUri, securityTier, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingBase64Object:
                    {
                        if (objectOrdinalsById is null || !objectOrdinalsById.TryGetValue(objId!, out int objOrdinal))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_OBJECT_NOT_FOUND");

                        (byte[] computedDigest, VerifiedBinarySelection binSel) = HashAndExtractBase64Object(
                            xmlInput,
                            objOrdinal,
                            actual.Uri,
                            refDigestUri,
                            profile.CryptoProviders,
                            limits);

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                        {
                            binSel.Dispose();
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");
                        }

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            XmlReferenceKind.EnvelopingBase64Object,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes,
                            binSel.Length,
                            null,
                            binSel,
                            actual.ReferenceType,
                            refDigestUri));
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
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
                        }

                        XmlDetachedDigestResult digestResult = expected.DetachedResource!.ComputeDigestByUri(
                            refDigestUri,
                            profile.CryptoProviders,
                            limits,
                            actual.PrefixList ?? [],
                            detachedC14nAlg,
                            teeHashers: null,
                            sharedBudget,
                            cancellationToken: cancellationToken);
                        byte[] computedDigest = digestResult.Digest;
                        long consumedBytes = digestResult.ConsumedBytes;

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            expected.Kind,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes,
                            consumedBytes,
                            null,
                            null,
                            actual.ReferenceType,
                            refDigestUri));
                        break;
                    }
                }
            }

            bundle = new VerifiedXmlSignatureBundle(profile.Name, verifiedSigner, verifiedRefs.MoveToImmutable(), sigAlgUri, securityTier);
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
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmldsig",
                auditOperation,
                "verify",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effective.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmldsig",
                auditOperation,
                profile.Name,
                resultSigAlgUri,
                resultSecurityTier,
                resultSigner.ThumbprintSha256,
                replayKeyHashSha256: null,
                startTimestamp,
                effective.AuditCallback);
            return bundle;
        }
        catch
        {
            bundle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Verifies a multi-reference, enveloping, or detached XMLDSig signature against an exact expected reference set.
    /// Holds back all verified selections until <c>ds:SignedInfo</c> and every expected <c>ds:Reference</c> digest pass;
    /// any absent, repeated, substituted, or extra reference fails closed.
    /// </summary>
    public static ValueTask<VerifiedXmlSignatureBundle> VerifyMultiReferenceAsync(
        ReadOnlyMemory<byte> xmlInput,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        VerifyMultiReferenceAsyncCore(
            xmlInput,
            expectedReferences,
            expectedSignatureParent,
            trustPolicy,
            options,
            "verify-multi-reference",
            cancellationToken);

    private static async ValueTask<VerifiedXmlSignatureBundle> VerifyMultiReferenceAsyncCore(
        ReadOnlyMemory<byte> xmlInput,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options,
        string auditOperation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedReferences);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        XmlVerificationOptions effective = options ?? new XmlVerificationOptions { Profile = XmlSignatureProfile.MultiReferenceRsaSha256ExcC14nV1 };
        XmlSignatureProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmldsig", auditOperation);

        VerifiedXmlSignatureBundle bundle;
        XmlVerifiedSigner resultSigner;
        string resultSigAlgUri;
        XmlAlgorithmSecurityTier resultSecurityTier;
        try
        {
            ValidateMultiVerifyPreconditions(expectedReferences, expectedSignatureParent, effective);

            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

            if (xmlInput.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
            if (xmlInput.Length > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            var sharedBudget = new CanonicalBudget(limits);
            VerifyMultiReferencePrelude(
                xmlInput.Span,
                expectedReferences,
                expectedSignatureParent,
                effective.AllowedNestedSignatureParent,
                trustPolicy,
                profile,
                limits,
                sharedBudget,
                effective.CustomSignatureProvider,
                cancellationToken,
                out XmlVerifiedSigner verifiedSigner,
                out string sigAlgUri,
                out XmlAlgorithmSecurityTier securityTier,
                out (MultiInspectedRef Actual, XmlExpectedReference Expected, XmlTargetSelector? Selector, string? ObjectId)[] matchedPairs,
            out Dictionary<string, int>? objectOrdinalsById);
            resultSigner = verifiedSigner;
            resultSigAlgUri = sigAlgUri;
            resultSecurityTier = securityTier;

        // Verify EVERY expected reference digest under strict holdback (dispose/zero all staged selections on ANY failure!).
        var verifiedRefs = ImmutableArray.CreateBuilder<VerifiedXmlReference>(matchedPairs.Length);
        try
        {
            for (int i = 0; i < matchedPairs.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (MultiInspectedRef actual, XmlExpectedReference expected, XmlTargetSelector? selector, string? objId) = matchedPairs[i];
                string refDigestUri = actual.DigestAlgorithmUri ?? XmlSecurityAlgorithmUris.GetUri(actual.DigestAlgorithm);

                switch (expected.Kind)
                {
                    case XmlReferenceKind.SameDocumentXml:
                        verifiedRefs.Add(VerifySameDocumentXmlReference(xmlInput.Span, actual, selector!, profile, limits, sharedBudget, verifiedSigner, sigAlgUri, securityTier, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingXmlObject:
                        verifiedRefs.Add(VerifyEnvelopingXmlObjectReference(xmlInput.Span, objectOrdinalsById, actual, objId!, profile, limits, sharedBudget, verifiedSigner, sigAlgUri, securityTier, cancellationToken));
                        break;

                    case XmlReferenceKind.EnvelopingBase64Object:
                    {
                        if (objectOrdinalsById is null || !objectOrdinalsById.TryGetValue(objId!, out int objOrdinal))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_OBJECT_NOT_FOUND");

                        (byte[] computedDigest, VerifiedBinarySelection binSel) = HashAndExtractBase64Object(
                            xmlInput.Span,
                            objOrdinal,
                            actual.Uri,
                            refDigestUri,
                            profile.CryptoProviders,
                            limits);

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                        {
                            binSel.Dispose();
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");
                        }

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            XmlReferenceKind.EnvelopingBase64Object,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes,
                            binSel.Length,
                            null,
                            binSel,
                            actual.ReferenceType,
                            refDigestUri));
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
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
                        }

                        XmlDetachedDigestResult digestResult = await expected.DetachedResource!.ComputeDigestByUriAsync(
                            refDigestUri,
                            profile.CryptoProviders,
                            limits,
                            actual.PrefixList ?? [],
                            detachedC14nAlg,
                            teeHashers: null,
                            sharedBudget,
                            cancellationToken).ConfigureAwait(false);
                        byte[] computedDigest = digestResult.Digest;
                        long consumedBytes = digestResult.ConsumedBytes;

                        if (!CryptographicOperations.FixedTimeEquals(computedDigest, actual.DeclaredDigestBytes))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");

                        verifiedRefs.Add(new VerifiedXmlReference(
                            actual.Uri,
                            expected.Kind,
                            actual.DigestAlgorithm,
                            actual.DeclaredDigestBytes,
                            consumedBytes,
                            null,
                            null,
                            actual.ReferenceType,
                            refDigestUri));
                        break;
                    }
                }
            }

            bundle = new VerifiedXmlSignatureBundle(profile.Name, verifiedSigner, verifiedRefs.MoveToImmutable(), sigAlgUri, securityTier);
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
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmldsig",
                auditOperation,
                "verify",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effective.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmldsig",
                auditOperation,
                profile.Name,
                resultSigAlgUri,
                resultSecurityTier,
                resultSigner.ThumbprintSha256,
                replayKeyHashSha256: null,
                startTimestamp,
                effective.AuditCallback);
            return bundle;
        }
        catch
        {
            bundle.Dispose();
            throw;
        }
    }

    private static void VerifyMultiReferencePrelude(
        ReadOnlySpan<byte> xmlSpan,
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        XmlTargetSelector? allowedNestedSignatureParent,
        IXmlSignerTrustPolicy trustPolicy,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        CanonicalBudget sharedBudget,
        IXmlCustomSignatureProvider? customSignatureProvider,
        CancellationToken cancellationToken,
        out XmlVerifiedSigner verifiedSigner,
        out string sigAlgUri,
        out XmlAlgorithmSecurityTier securityTier,
        out (MultiInspectedRef Actual, XmlExpectedReference Expected, XmlTargetSelector? Selector, string? ObjectId)[] matchedPairs,
        out Dictionary<string, int>? objectOrdinalsById)
    {
        XmlTargetSelector preflightSelector = expectedSignatureParent
            ?? XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Signature", XmlSecurityAlgorithmUris.XmlDsigNamespace));

        bool allowRefTypeAttr = false;
        List<XmlTargetSelector>? sameDocTargets = null;
        for (int i = 0; i < expectedReferences.Count; i++)
        {
            XmlExpectedReference exp = expectedReferences[i] ?? throw new ArgumentException("Expected references cannot contain null entries.", nameof(expectedReferences));
            if (exp.ReferenceType is not null)
                allowRefTypeAttr = true;
            if (exp.Kind == XmlReferenceKind.SameDocumentXml)
                (sameDocTargets ??= [with(expectedReferences.Count)]).Add(exp.TargetSelector!);
            else if (exp.Kind is XmlReferenceKind.DetachedBinary or XmlReferenceKind.DetachedBase64 or XmlReferenceKind.DetachedXml)
            {
                if (exp.DetachedResource!.ReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && !profile.AllowContentIdReferences)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");
            }
        }

        // Single-pass preflight + MultiSignature structure/Reference/Object extraction + SameDocumentXml target resolution.
        var extraction = new PreflightExtractionState
        {
            Mode = PreflightMode.MultiSignatureVerify,
            HasSignatureParentSelector = expectedSignatureParent is not null,
            ExtraTargets = sameDocTargets,
            AllowedNestedSignatureParent = allowedNestedSignatureParent,
            AllowReferenceTypeAttribute = allowRefTypeAttr,
            CustomSignatureProvider = customSignatureProvider,
        };
        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.AnalyzeCore(
            xmlSpan,
            preflightSelector,
            signatureProfile: profile,
            encryptionProfile: null,
            limits,
            requireTargetReferenceMatch: false,
            ref extraction,
            cancellationToken);

        List<MultiInspectedRef> inspectedRefs = extraction.References!;
        if (inspectedRefs.Count != expectedReferences.Count)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_REFERENCE_COUNT_MISMATCH");

        // Build exact 1-to-1 bijection between expected references and declared <ds:Reference> entries.
        var expectedByUri = new Dictionary<string, (XmlExpectedReference Expected, XmlTargetSelector? ResolvedSelector, string? ResolvedObjectId)>(expectedReferences.Count, StringComparer.Ordinal);
        int sameDocIdx = 0;
        for (int i = 0; i < expectedReferences.Count; i++)
        {
            XmlExpectedReference exp = expectedReferences[i];
            string expectedUri;
            XmlTargetSelector? resolvedSelector = null;
            string? resolvedObjId = null;

            switch (exp.Kind)
            {
                case XmlReferenceKind.SameDocumentXml:
                {
                    ResolvedExtraTarget resolved = extraction.ResolvedExtraTargets![sameDocIdx++];
                    expectedUri = "#" + resolved.TargetId!;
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
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(expectedReferences));
            }

            if (!expectedByUri.TryAdd(expectedUri, (exp, resolvedSelector, resolvedObjId)))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_EXPECTED_REFERENCE");
        }

        // Verify exact reference URI bijection + exact per-reference transforms before touching crypto or streams!
        matchedPairs = new (MultiInspectedRef Actual, XmlExpectedReference Expected, XmlTargetSelector? Selector, string? ObjectId)[inspectedRefs.Count];
        var seenActualUris = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < inspectedRefs.Count; i++)
        {
            MultiInspectedRef actual = inspectedRefs[i];
            if (!seenActualUris.Add(actual.Uri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_REFERENCE_URI");

            if (!expectedByUri.TryGetValue(actual.Uri, out var match))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_URI");

            if (!string.Equals(actual.ReferenceType, match.Expected.ReferenceType, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_TYPE");

            ValidateReferenceTransformsForKind(actual, match.Expected.Kind, profile);
            matchedPairs[i] = (actual, match.Expected, match.ResolvedSelector, match.ResolvedObjectId);
        }

        // Evaluate caller-trusted signer certificates BEFORE cryptographic checks.
        IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(preflight.UntrustedSignerHint);
        if (candidates is null || candidates.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_SEC_NO_TRUSTED_CANDIDATE");

        InlineBuffer16<(X509Certificate2 Cert, XmlTrustDecision Decision)> trustedInline = default;
        var trustedCandidates = new StackList<(X509Certificate2 Cert, XmlTrustDecision Decision)>(trustedInline, clearOnReturn: true);
        string lastTrustCode = "CXML_SEC_UNTRUSTED_SIGNER";
        sigAlgUri = extraction.SignatureMethodUri ?? XmlSecurityAlgorithmUris.GetUri(extraction.SignatureAlgorithm);
        XmlSignatureAlgorithm? builtInSigAlg = XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(sigAlgUri, out XmlSignatureAlgorithm parsedBuiltIn)
            ? parsedBuiltIn
            : null;
        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                X509Certificate2 candidate = candidates[i];
                if (candidate is null) continue;
                var evalCtx = new XmlSignerEvaluationContext(candidate, sigAlgUri, builtInSigAlg, profile.KeyConstraints, profile.CryptoProviders);
                XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
                if (decision.IsTrusted && decision.Signer is not null)
                    trustedCandidates.Add((candidate, decision));
                else
                    lastTrustCode = decision.DiagnosticCode;
            }
            if (trustedCandidates.Count == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

            // Canonicalize <ds:SignedInfo> and verify signature directly.
            XmlVerifiedSigner? resolvedSigner = null;
            X509Certificate2? resolvedCert = null;
            using (var signedInfoWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true))
            {
                _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                    xmlSpan,
                    extraction.SignedInfoOrdinal,
                    signedInfoWriter,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = extraction.C14nAlgorithm,
                        InclusiveNamespacePrefixes = extraction.SignedInfoPrefixList ?? [],
                        Limits = limits,
                    },
                    sharedBudget,
                    cancellationToken);

                int verificationAttempts = 0;
                for (int i = 0; i < trustedCandidates.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    X509Certificate2 cert = trustedCandidates[i].Cert;
                    if (!XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(cert, builtInSigAlg))
                        continue;
                    if (verificationAttempts >= limits.MaxCandidateVerificationAttempts)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_CANDIDATE_KEY_LIMIT");
                    verificationAttempts++;

                    if (XmlSignatureCrypto.VerifyByUri(
                        signedInfoWriter.WrittenSpan,
                        extraction.SignatureValueBytes!,
                        sigAlgUri,
                        cert,
                        profile,
                        customSignatureProvider,
                        extraction.SignatureMethodParameters))
                    {
                        resolvedSigner = trustedCandidates[i].Decision.Signer!;
                        resolvedCert = cert;
                        break;
                    }
                }
            }

            if (resolvedSigner is null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGNATURE_INVALID");

            int? verifiedRsaBits = null;
            using (RSA? verifiedRsa = resolvedCert!.GetRSAPublicKey())
            {
                if (verifiedRsa is not null)
                    verifiedRsaBits = verifiedRsa.KeySize;
            }
            securityTier = profile.CryptoProviders.TryGetDescriptor(sigAlgUri, out XmlAlgorithmUri desc)
                ? desc.SecurityTier
                : XmlSecurityAlgorithmUris.GetSecurityTier(sigAlgUri, verifiedRsaBits);

            verifiedSigner = resolvedSigner;
            objectOrdinalsById = extraction.ObjectOrdinalsById;
        }
        finally
        {
            trustedCandidates.Dispose();
        }
    }

    private static VerifiedXmlReference VerifySameDocumentXmlReference(
        ReadOnlySpan<byte> xmlInput,
        MultiInspectedRef actual,
        XmlTargetSelector selector,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        CanonicalBudget sharedBudget,
        XmlVerifiedSigner verifiedSigner,
        string sigAlgUri,
        XmlAlgorithmSecurityTier securityTier,
        CancellationToken cancellationToken)
    {
        if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm refC14nAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");

        string refDigestUri = actual.DigestAlgorithmUri ?? XmlSecurityAlgorithmUris.GetUri(actual.DigestAlgorithm);
        StackBuffer64<byte> computedStorage = default;
        Span<byte> computed = computedStorage.AsSpan();
        var canonWriter = new XmlPooledBufferWriter(Math.Min(Math.Max(xmlInput.Length, 512), limits.MaxExpandedCanonicalBytes), zeroBuffersOnDispose: true);
        try
        {
            int len = Utf8Canonicalizer.CanonicalizeAndHashByUri(
                xmlInput,
                refDigestUri,
                profile.CryptoProviders,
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
                sharedBudget,
                cancellationToken);

            if (!CryptographicOperations.FixedTimeEquals(computed[..len], actual.DeclaredDigestBytes))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");

            string targetId = actual.Uri[1..];
            var sel = VerifiedXmlSelection.CreateFromSlice(
                canonWriter.WrittenSpan,
                profile.Name,
                selector.ElementName!,
                targetId,
                verifiedSigner,
                "Outer document elements outside this verified multi-reference target",
                sigAlgUri,
                refDigestUri,
                securityTier);
            return new VerifiedXmlReference(
                actual.Uri,
                XmlReferenceKind.SameDocumentXml,
                actual.DigestAlgorithm,
                actual.DeclaredDigestBytes,
                canonWriter.WrittenSpan.Length,
                sel,
                null,
                actual.ReferenceType,
                refDigestUri);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
            canonWriter.Dispose();
        }
    }

    private static VerifiedXmlReference VerifyEnvelopingXmlObjectReference(
        ReadOnlySpan<byte> xmlInput,
        Dictionary<string, int>? objectOrdinalsById,
        MultiInspectedRef actual,
        string objId,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        CanonicalBudget sharedBudget,
        XmlVerifiedSigner verifiedSigner,
        string sigAlgUri,
        XmlAlgorithmSecurityTier securityTier,
        CancellationToken cancellationToken)
    {
        if (objectOrdinalsById is null || !objectOrdinalsById.TryGetValue(objId, out int objOrdinal))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_OBJECT_NOT_FOUND");

        if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm objC14nAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");

        string refDigestUri = actual.DigestAlgorithmUri ?? XmlSecurityAlgorithmUris.GetUri(actual.DigestAlgorithm);
        StackBuffer64<byte> computedStorage = default;
        Span<byte> computed = computedStorage.AsSpan();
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
                sharedBudget,
                cancellationToken);

            int len;
            using (IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(refDigestUri, profile.CryptoProviders, out _))
            {
                hasher.AppendData(canonWriter.WrittenSpan);
                len = hasher.GetHashAndReset(computed);
            }

            if (!CryptographicOperations.FixedTimeEquals(computed[..len], actual.DeclaredDigestBytes))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_REFERENCE_DIGEST_MISMATCH");

            var sel = VerifiedXmlSelection.CreateFromSlice(
                canonWriter.WrittenSpan,
                profile.Name,
                new XmlExpandedName("Object", XmlSecurityAlgorithmUris.XmlDsigNamespace),
                objId,
                verifiedSigner,
                "Enveloping ds:Signature wrapper outside verified ds:Object",
                sigAlgUri,
                refDigestUri,
                securityTier);
            return new VerifiedXmlReference(
                actual.Uri,
                XmlReferenceKind.EnvelopingXmlObject,
                actual.DigestAlgorithm,
                actual.DeclaredDigestBytes,
                canonWriter.WrittenSpan.Length,
                sel,
                null,
                actual.ReferenceType,
                refDigestUri);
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
        ValidateMultiVerifyPreconditions(expectedReferences, expectedSignatureParent, effective);
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedPipeAsync(xmlPipeReader, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        using IMemoryOwner<byte> stagedLease = staged.LeaseWrittenMemory();
        return await VerifyMultiReferenceAsync(stagedLease.Memory, expectedReferences, expectedSignatureParent, trustPolicy, effective, cancellationToken).ConfigureAwait(false);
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
        ValidateMultiVerifyPreconditions(expectedReferences, expectedSignatureParent, effective);
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(xmlStream, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        using IMemoryOwner<byte> stagedLease = staged.LeaseWrittenMemory();
        return await VerifyMultiReferenceAsync(stagedLease.Memory, expectedReferences, expectedSignatureParent, trustPolicy, effective, cancellationToken).ConfigureAwait(false);
    }

    // -------------------------------------------------------------------------
    // Internal Helpers
    // -------------------------------------------------------------------------

    private static void ValidateMultiSigningOptions(XmlSigningOptions options)
    {
        XmlSignatureProfile profile = options.Profile;
        string sigUri = options.ResolveSignatureAlgorithmUri();
        if (!profile.IsSignatureAlgorithmUriAllowed(sigUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG");
        XmlSignatureCrypto.EnsureAlgorithmUriSupported(sigUri, profile, options.CustomSignatureProvider);

        if (options.SignatureMethodParameters is { ContextBytes.IsEmpty: false } sigParams)
        {
            if (sigParams.ContextBytes.Length > 255)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_SIGNATURE_CONTEXT");
            if (!profile.CryptoProviders.TryGetSignatureProvider(sigUri, out IXmlSignatureAlgorithmProvider? sigProv) ||
                sigProv is null ||
                !sigProv.AllowsSignatureMethodParameters(sigUri))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_SIG_PARAMS");
            }
        }

        string digestUri = options.ResolveDigestAlgorithmUri();
        if (!profile.IsDigestAlgorithmUriAllowed(digestUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");
        if (XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(digestUri, out XmlDigestAlgorithm digestAlg))
            XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);
        else if (!profile.CryptoProviders.TryGetDigestProvider(digestUri, out _))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");

        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
        }
        if (options.SignatureId is not null)
            XmlExpectedReference.ValidateNcNameId(options.SignatureId, nameof(options));
        if (options.SignatureValueId is not null)
            XmlExpectedReference.ValidateNcNameId(options.SignatureValueId, nameof(options));
        if (options.InclusiveNamespacePrefixes.Count > 0 && !XmlSecurityAlgorithmUris.IsExclusive(c14nAlg))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCLUSIVE_PREFIXES_FOR_INCLUSIVE_C14N");
        }
    }

    private static void ValidateReferenceTransformsForKind(MultiInspectedRef actual, XmlReferenceKind expectedKind, XmlSignatureProfile profile)
    {
        switch (expectedKind)
        {
            case XmlReferenceKind.DetachedBinary:
                if (actual.Transforms.Length != 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
                break;

            case XmlReferenceKind.DetachedBase64:
            case XmlReferenceKind.EnvelopingBase64Object:
                if (actual.Transforms.Length != 1 || actual.Transforms[0] != XmlTransformAlgorithm.Base64)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
                break;

            case XmlReferenceKind.SameDocumentXml:
            case XmlReferenceKind.EnvelopingXmlObject:
            case XmlReferenceKind.DetachedXml:
                if (actual.Transforms.Length != 1 ||
                    !XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(actual.Transforms[0], out XmlCanonicalizationAlgorithm refC14n) ||
                    !profile.IsCanonicalizationAlgorithmAllowed(XmlSecurityAlgorithmUris.GetUri(refC14n), out _))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
                }
                if (actual.PrefixList is not null && !XmlSecurityAlgorithmUris.IsExclusive(refC14n))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");
                break;

            default:
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
        }
    }

    private static byte[] BuildStandaloneSignatureUtf8(
        XmlSigningOptions options,
        XmlSigningCredentials credentials,
        IReadOnlyList<BuiltReference> references,
        ReadOnlySpan<byte> appendedObjectUtf8 = default,
        ReadOnlySpan<byte> hostDocumentUtf8 = default,
        SpliceTarget? hostPlacement = null,
        CancellationToken cancellationToken = default)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string sigUri = options.ResolveSignatureAlgorithmUri();
        string digestUri = options.ResolveDigestAlgorithmUri();

        using var signedInfoSink = new XmlPooledBufferWriter(512 * Math.Max(references.Count, 1), zeroBuffersOnDispose: true);
        using var canonicalSignedInfoWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        if (!XmlSecurityAlgorithmUris.IsExclusive(options.CanonicalizationAlgorithm) &&
            hostPlacement is { } placement &&
            !hostDocumentUtf8.IsEmpty)
        {
            // Inclusive C14N 1.0 / 1.1 inherits ancestor xmlns:* and xml:* (lang/space/base fixup) from the host document.
            using (var writer = new Utf8XmlWriter(signedInfoSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: Math.Max(256L * 1024L, options.Limits.MaxInputBytes), namespaceMode: true))
            {
                writer.StartElement("Signature");
                writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
                WriteMultiRefSignedInfo(writer, includeXmlns: false, c14nUri, sigUri, digestUri, references, options.SignatureMethodParameters);
                writer.EndElement();
                writer.Complete();
            }

            byte[] provisionalDoc = SpliceUtf8(hostDocumentUtf8, placement, signedInfoSink.WrittenSpan);
            try
            {
                _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                    provisionalDoc,
                    placement.SignedInfoOrdinal,
                    canonicalSignedInfoWriter,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = options.CanonicalizationAlgorithm,
                        Limits = options.Limits,
                    },
                    cancellationToken);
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
                WriteMultiRefSignedInfo(writer, includeXmlns: true, c14nUri, sigUri, digestUri, references, options.SignatureMethodParameters);
                writer.Complete();
            }

            _ = Utf8Canonicalizer.Canonicalize(
                signedInfoSink.WrittenSpan,
                canonicalSignedInfoWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                },
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[]? sigBytes = null;
        try
        {
            IXmlCustomSignatureProvider? customProvider = options.CustomSignatureProvider ?? credentials.CustomSignatureProvider;
            sigBytes = XmlSignatureCrypto.SignByUri(
                canonicalSignedInfoWriter.WrittenSpan,
                sigUri,
                credentials,
                options.Profile,
                customProvider,
                options.SignatureMethodParameters);

            bool emitCert = options.IncludeKeyInfoCertificate && credentials.Certificate is not null;
            bool emitKeyName = !string.IsNullOrWhiteSpace(options.KeyName);
            if (emitKeyName && !XmlName.IsValidXmlChars(options.KeyName))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_NAME");

            int extraLen = appendedObjectUtf8.Length;
            long maxDocBytes = Math.Max(1024L * 1024L, (long)signedInfoSink.WrittenCount + extraLen + 65536L);
            int writerMaxDepth = Math.Max(64, options.Limits.MaxDepth);
            int writerMaxAttrs = Math.Max(64, options.Limits.MaxAttributesPerElement);

            using var sigSink = new XmlPooledBufferWriter(signedInfoSink.WrittenCount + extraLen + 2048, zeroBuffersOnDispose: true);
            sigSink.Write("<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\""u8);
            if (options.SignatureId is not null)
            {
                sigSink.Write(" Id=\""u8);
                sigSink.Write(Encoding.UTF8.GetBytes(options.SignatureId));
                sigSink.Write("\""u8);
            }
            sigSink.Write(">"u8);

            var fragOpts = new XmlWriterOptions
            {
                MaxDepth = writerMaxDepth,
                MaxNameLength = 4096,
                MaxAttributes = writerMaxAttrs,
                MaxDocumentBytes = maxDocBytes,
                NamespaceMode = true,
                FragmentMode = true,
            };
            using (var writer = new Utf8XmlWriter(sigSink, fragOpts))
            {
                writer.AddInheritedNamespaceUtf8(""u8, XmlDsigNamespaceUtf8);
                WriteMultiRefSignedInfo(writer, includeXmlns: false, c14nUri, sigUri, digestUri, references, options.SignatureMethodParameters);
                writer.StartElement("SignatureValue");
                if (options.SignatureValueId is not null)
                    writer.Attribute("Id", options.SignatureValueId);
                writer.Base64Value(sigBytes);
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

                writer.Complete();
            }

            if (!appendedObjectUtf8.IsEmpty)
                sigSink.Write(appendedObjectUtf8);

            sigSink.Write("</Signature>"u8);
            return sigSink.ToArray();
        }
        finally
        {
            if (sigBytes is not null)
                CryptographicOperations.ZeroMemory(sigBytes);
        }
    }

    private static void WriteMultiRefSignedInfo(
        Utf8XmlWriter writer,
        bool includeXmlns,
        string c14nUri,
        string sigUri,
        string digestUri,
        IReadOnlyList<BuiltReference> references,
        XmlSignatureMethodParameters? sigMethodParams = null)
    {
        writer.StartElement("SignedInfo");
        if (includeXmlns)
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
        writer.StartElement("CanonicalizationMethod");
        writer.Attribute("Algorithm", c14nUri);
        writer.EndElement();
        writer.StartElement("SignatureMethod");
        writer.Attribute("Algorithm", sigUri);
        if (sigMethodParams is not null && !sigMethodParams.ContextBytes.IsEmpty)
        {
            if (sigMethodParams.ContextBytes.Length > 255)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_SIGNATURE_CONTEXT");
            writer.StartElement("dsig-more:SignatureContext");
            writer.Attribute("xmlns:dsig-more", "http://www.w3.org/2026/08/xmldsig-more#");
            writer.Base64Value(sigMethodParams.ContextBytes.Span);
            writer.EndElement();
        }
        writer.EndElement();

        for (int i = 0; i < references.Count; i++)
        {
            BuiltReference r = references[i];
            writer.StartElement("Reference");
            writer.Attribute("URI", r.Uri);
            if (r.ReferenceType is not null)
                writer.Attribute("Type", r.ReferenceType);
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
            writer.Base64Value(r.DigestBytes);
            writer.EndElement();
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static (byte[] Digest, VerifiedBinarySelection Selection) HashAndExtractBase64Object(
        ReadOnlySpan<byte> utf8,
        int objectOrdinal,
        string referenceUri,
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        XmlSecurityLimits limits)
    {
        using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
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
                        int rawLen = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
                        if (rawLen > limits.MaxInputBytes)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

                        byte[] scratch = ArrayPool<byte>.Shared.Rent(Math.Max(rawLen, 1));
                        try
                        {
                            if (!reader.TryCopyValueTo(scratch.AsSpan(0, rawLen), out int written))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
                            decoder.Append(scratch.AsSpan(0, written));
                        }
                        finally
                        {
                            ZeroingArrayPool.Return(scratch);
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
            {
                XmlSecurityPreflight.ValidateXmlDeclarationVersion(span[5..end]);
                span = span[(end + 2)..];
            }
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
                if (reader.PrefixSpan.IsEmpty && reader.LocalNameSpan.SequenceEqual("xmlns"u8))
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

    private static void EnsureProfileRequiredTransformsMatch(XmlSignatureProfile profile, ReadOnlySpan<XmlTransformAlgorithm> transforms)
    {
        if (profile.RequiredTransforms.Count == 0)
            return;
        if (!profile.MatchesRequiredTransforms(transforms))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_TRANSFORM_MISMATCH");
    }

    private static void ValidateMultiVerifyPreconditions(
        IReadOnlyList<XmlExpectedReference> expectedReferences,
        XmlTargetSelector? expectedSignatureParent,
        XmlVerificationOptions effective)
    {
        if (expectedReferences.Count == 0)
            throw new ArgumentException("At least one expected reference is required.", nameof(expectedReferences));
        if (expectedReferences.Count > effective.Limits.MaxReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_REFERENCES");
        if (expectedReferences.Count > 1 && !effective.Profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_DISALLOWED");
        ValidateAllowedNestedSignatureParent(effective.AllowedNestedSignatureParent, expectedSignatureParent, "options");
    }

    private static void ValidateAllowedNestedSignatureParent(
        XmlTargetSelector? allowedNestedSignatureParent,
        XmlTargetSelector? outerSignatureParent,
        string paramName)
    {
        if (allowedNestedSignatureParent is null)
            return;
        if (allowedNestedSignatureParent.IsWholeDocument)
            throw new ArgumentException("AllowedNestedSignatureParent cannot select the whole document.", paramName);
        if (allowedNestedSignatureParent.IdAttributeRule is not null)
            throw new ArgumentException("AllowedNestedSignatureParent cannot specify an IdAttributeRule; use XmlTargetSelector.ForElement.", paramName);
        if (allowedNestedSignatureParent.ElementName is null)
            throw new ArgumentException("AllowedNestedSignatureParent must specify an element name.", paramName);
        if (outerSignatureParent is not null &&
            !outerSignatureParent.IsWholeDocument &&
            SelectorPathEquals(allowedNestedSignatureParent, outerSignatureParent))
        {
            throw new ArgumentException("AllowedNestedSignatureParent cannot match the outer signature parent selector.", paramName);
        }
    }

    private static bool SelectorPathEquals(XmlTargetSelector left, XmlTargetSelector right)
    {
        if (!Equals(left.ElementName, right.ElementName) ||
            left.ExpectedAncestorPath.Count != right.ExpectedAncestorPath.Count)
        {
            return false;
        }
        for (int i = 0; i < left.ExpectedAncestorPath.Count; i++)
        {
            if (!Equals(left.ExpectedAncestorPath[i], right.ExpectedAncestorPath[i]))
                return false;
        }
        return true;
    }

    private static byte[] WrapInDsObjectElement(string objectId, ReadOnlySpan<byte> innerUtf8)
    {
        ReadOnlySpan<byte> openPrefix = "<Object xmlns=\"http://www.w3.org/2000/09/xmldsig#\" Id=\""u8;
        ReadOnlySpan<byte> openSuffix = "\">"u8;
        ReadOnlySpan<byte> close = "</Object>"u8;
        int idLen = Encoding.UTF8.GetByteCount(objectId);
        byte[] buf = new byte[openPrefix.Length + idLen + openSuffix.Length + innerUtf8.Length + close.Length];
        int pos = 0;
        openPrefix.CopyTo(buf.AsSpan(pos)); pos += openPrefix.Length;
        pos += Encoding.UTF8.GetBytes(objectId, buf.AsSpan(pos));
        openSuffix.CopyTo(buf.AsSpan(pos)); pos += openSuffix.Length;
        innerUtf8.CopyTo(buf.AsSpan(pos)); pos += innerUtf8.Length;
        close.CopyTo(buf.AsSpan(pos));
        return buf;
    }

    private static byte[] WrapInDsObjectElementNoId(ReadOnlySpan<byte> innerUtf8)
    {
        ReadOnlySpan<byte> open = "<Object xmlns=\"http://www.w3.org/2000/09/xmldsig#\">"u8;
        ReadOnlySpan<byte> close = "</Object>"u8;
        byte[] buf = new byte[open.Length + innerUtf8.Length + close.Length];
        open.CopyTo(buf);
        innerUtf8.CopyTo(buf.AsSpan(open.Length));
        close.CopyTo(buf.AsSpan(open.Length + innerUtf8.Length));
        return buf;
    }

    private static byte[] WrapInDsObjectElementNoXmlns(string objectId, ReadOnlySpan<byte> innerUtf8)
    {
        ReadOnlySpan<byte> openPrefix = "<Object Id=\""u8;
        ReadOnlySpan<byte> openSuffix = "\">"u8;
        ReadOnlySpan<byte> close = "</Object>"u8;
        int idLen = Encoding.UTF8.GetByteCount(objectId);
        byte[] buf = new byte[openPrefix.Length + idLen + openSuffix.Length + innerUtf8.Length + close.Length];
        int pos = 0;
        openPrefix.CopyTo(buf.AsSpan(pos)); pos += openPrefix.Length;
        pos += Encoding.UTF8.GetBytes(objectId, buf.AsSpan(pos));
        openSuffix.CopyTo(buf.AsSpan(pos)); pos += openSuffix.Length;
        innerUtf8.CopyTo(buf.AsSpan(pos)); pos += innerUtf8.Length;
        close.CopyTo(buf.AsSpan(pos));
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

    private static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8, XmlSecurityLimits limits) =>
        new(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BuiltReference(string Uri, byte[] DigestBytes, XmlTransformAlgorithm[] Transforms, string? InclusivePrefixes, string? ReferenceType = null);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SpliceTarget(byte[] QualifiedNameUtf8, bool IsEmptyElement, int Offset, int SignedInfoOrdinal);
}
