using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Native, streaming UTF-8 bounded enveloped XMLDSig signing and verification over whole XML documents (<c>URI=""</c>)
/// and uniquely identified elements (<c>URI="#ID"</c>), with zero <c>System.Security.Cryptography.Xml</c> dependency
/// and full NativeAOT compatibility.
/// </summary>
public static class XmlEnvelopedSignature
{
    private const string ExcC14nNamespace = "http://www.w3.org/2001/10/xml-exc-c14n#";
    private const string SubtreeUnsignedScope = "Outer document elements and siblings outside the selected target element (excluded from cryptographic coverage)";

    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> ExcC14nNamespaceUtf8 => "http://www.w3.org/2001/10/xml-exc-c14n#"u8;
    private static ReadOnlySpan<byte> XmlnsPrefixUtf8 => "xmlns"u8;
    private static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

    /// <summary>
    /// Signs the whole XML document or a caller-designated identified element using an enveloped XMLDSig signature.
    /// Supports UTF-8 and UTF-16 inputs and preserves whitespace, comments, and namespace context.
    /// </summary>
    public static byte[] Sign(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        XmlSigningOptions effectiveOptions = options ?? XmlSigningOptions.Default;
        XmlSignatureProfile profile = effectiveOptions.Profile;
        XmlSecurityLimits limits = effectiveOptions.Limits;

        ValidateSigningConfiguration(targetSelector, effectiveOptions);

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        byte[]? rentedUtf8 = null;
        int rentedLen = 0;
        string? originalDeclaredEncoding = null;

        try
        {
            ReadOnlySpan<byte> utf8;
            if (XmlEncodingTranscoder.IsUtf16(detectedEncoding))
            {
                rentedUtf8 = XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(
                    xmlBytes,
                    detectedEncoding,
                    limits,
                    out rentedLen,
                    out originalDeclaredEncoding);
                utf8 = rentedUtf8.AsSpan(0, rentedLen);
            }
            else
            {
                utf8 = xmlBytes;
            }

            // Stage 1: Bounded preflight with full Sign/Verify parity (DTD prohibition, limits, ID uniqueness, exact target).
            XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
                utf8,
                targetSelector,
                signatureProfile: profile,
                encryptionProfile: null,
                limits);

            // Stage 2: Locate exact target splice point and reject already-signed documents.
            SigningTargetLocation targetLoc = LocateSigningTarget(utf8, targetSelector, profile.IdAttributeRule, limits);
            if (!targetSelector.IsWholeDocument &&
                !string.Equals(targetLoc.TargetId, preflight.TargetId, StringComparison.Ordinal))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_TARGET_ID_MISMATCH");
            }

            // Stage 3: Stream canonical UTF-8 of the target directly into IncrementalHash (zero complete-document buffer!).
            if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(profile.RequiredTransforms[1], out XmlCanonicalizationAlgorithm refC14nAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
            var refC14nOptions = new XmlCanonicalizationOptions
            {
                Algorithm = refC14nAlg,
                InclusiveNamespacePrefixes = effectiveOptions.InclusiveNamespacePrefixes,
                Limits = limits,
                TargetSelector = targetSelector,
                ExcludeEnvelopedSignature = true,
            };

            Span<byte> digestBuf = stackalloc byte[64];
            int digestLen = Utf8Canonicalizer.ComputeDigest(utf8, effectiveOptions.DigestAlgorithm, digestBuf, refC14nOptions);
            string digestBase64 = Convert.ToBase64String(digestBuf[..digestLen]);

            // Stage 4: Build canonical <SignedInfo> UTF-8 bytes in its actual document ancestor context and sign directly.
            string referenceUri = targetSelector.IsWholeDocument ? string.Empty : "#" + targetLoc.TargetId!;
            byte[] signedInfoCanonical = BuildCanonicalSignedInfo(
                utf8,
                targetLoc,
                effectiveOptions,
                referenceUri,
                digestBase64);

            string signatureBase64;
            RSA signingKey = credentials.AcquireRsaHandle(out bool shouldDisposeKey);
            try
            {
                if (signingKey.KeySize < profile.MinimumRsaKeySizeBits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");

                HashAlgorithmName sigHashName = GetSignatureHashAlgorithmName(effectiveOptions.SignatureAlgorithm);
                byte[] signatureBytes;
                try
                {
                    signatureBytes = signingKey.SignData(signedInfoCanonical, sigHashName, RSASignaturePadding.Pkcs1);
                }
                catch (CryptographicException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGN_FAILED", ex);
                }

                signatureBase64 = Convert.ToBase64String(signatureBytes);
            }
            finally
            {
                if (shouldDisposeKey)
                    signingKey.Dispose();
                CryptographicOperations.ZeroMemory(signedInfoCanonical);
            }

            // Stage 5: Assemble <Signature> and splice directly before target closing tag (or expand self-closing tag).
            byte[] signatureElementUtf8 = BuildSignatureElementUtf8(
                effectiveOptions,
                referenceUri,
                digestBase64,
                signatureBase64,
                credentials);

            byte[] signedUtf8 = SpliceSignatureIntoUtf8(utf8, targetLoc, signatureElementUtf8);
            if (detectedEncoding == XmlDetectedEncoding.Utf8 ||
                (detectedEncoding == XmlDetectedEncoding.Utf8WithBom &&
                 signedUtf8.Length >= 3 && signedUtf8[0] == 0xEF && signedUtf8[1] == 0xBB && signedUtf8[2] == 0xBF))
            {
                return signedUtf8;
            }

            try
            {
                return XmlEncodingTranscoder.EncodeSignedUtf8ToDetectedEncoding(
                    signedUtf8,
                    detectedEncoding,
                    originalDeclaredEncoding);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(signedUtf8);
            }
        }
        finally
        {
            if (rentedUtf8 is not null)
            {
                CryptographicOperations.ZeroMemory(rentedUtf8.AsSpan(0, rentedLen));
                ArrayPool<byte>.Shared.Return(rentedUtf8);
            }
        }
    }

    /// <summary>
    /// Reads a bounded XML stream, signs it atomically in memory, and writes the signed output to <paramref name="destination"/>
    /// only after signing succeeds so failures never leave an accidentally consumable unsigned document.
    /// </summary>
    public static void Sign(
        Stream source,
        Stream destination,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));

        XmlSigningOptions effectiveOptions = options ?? XmlSigningOptions.Default;
        byte[] rented = XmlEncodingTranscoder.ReadBoundedStream(source, effectiveOptions.Limits.MaxInputBytes, out int length);
        byte[] signed;
        try
        {
            signed = Sign(rented.AsSpan(0, length), targetSelector, credentials, effectiveOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, length));
            ArrayPool<byte>.Shared.Return(rented);
        }

        destination.Write(signed, 0, signed.Length);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> using a source-generated <see cref="XmlSerializerContext"/> and signs the final UTF-8 XML
    /// in its serialized namespace context (NativeAOT-compatible).
    /// </summary>
    public static byte[] SerializeAndSign<T>(
        T value,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSerializerContext context,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(context);

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, context);
        try
        {
            return Sign(serialized, targetSelector, credentials, options);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>
    /// Serializes <paramref name="value"/> using reflection or configured <see cref="XmlSerializerOptions"/> and signs the final UTF-8 XML
    /// in its serialized namespace context.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may require types and members removed by trimming. Use the XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation. Use the XmlSerializerContext overload for AOT.")]
    public static byte[] SerializeAndSign<T>(
        T value,
        XmlTargetSelector targetSelector,
        XmlSigningCredentials credentials,
        XmlSerializerOptions? serializerOptions = null,
        XmlSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, serializerOptions);
        try
        {
            return Sign(serialized, targetSelector, credentials, options);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>
    /// Verifies an enveloped XMLDSig signature over UTF-8 or UTF-16 XML bytes under the caller's profile, resource limits,
    /// target selector, and trust policy, returning an owned <see cref="VerifiedXmlSelection"/> containing only the authenticated target.
    /// </summary>
    public static VerifiedXmlSelection Verify(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        XmlVerificationOptions effectiveOptions = options ?? XmlVerificationOptions.Default;
        XmlSignatureProfile profile = effectiveOptions.Profile;
        XmlSecurityLimits limits = effectiveOptions.Limits;

        ValidateVerificationProfile(targetSelector, profile);

        using XmlSecurityAdmissionLease? lease = effectiveOptions.AdmissionGate?.AcquireImmediate();

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        byte[]? rentedUtf8 = null;
        int rentedLen = 0;

        try
        {
            ReadOnlySpan<byte> utf8;
            if (XmlEncodingTranscoder.IsUtf16(detectedEncoding))
            {
                rentedUtf8 = XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(
                    xmlBytes,
                    detectedEncoding,
                    limits,
                    out rentedLen,
                    out _);
                utf8 = rentedUtf8.AsSpan(0, rentedLen);
            }
            else
            {
                utf8 = xmlBytes;
            }

            // Stage 1: Fail-closed bounded UTF-8 preflight (DTD prohibition, limits, ID uniqueness, structural allowlists).
            XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
                utf8,
                targetSelector,
                signatureProfile: profile,
                encryptionProfile: null,
                limits);

            // Stage 2: Single zero-DOM UTF-8 structural pass validating enveloped signature placement, SignedInfo, Reference, Transforms, and Base64 lengths.
            InspectedSignature inspected = InspectEnvelopedSignature(utf8, targetSelector, profile, limits);
            if (!targetSelector.IsWholeDocument &&
                !string.Equals(inspected.TargetId, preflight.TargetId, StringComparison.Ordinal))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_TARGET_ID_MISMATCH");
            }

            // Stage 3: Resolve and evaluate caller-trusted candidate certificates (ds:KeyInfo is strictly an untrusted hint).
            IReadOnlyList<X509Certificate2> candidates = trustPolicy.ResolveCandidateCertificates(preflight.UntrustedSignerHint);
            if (candidates is null || candidates.Count == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "STX_SEC_NO_TRUSTED_CANDIDATE");

            var trustedCandidates = new List<(X509Certificate2 Cert, XmlTrustDecision Decision)>(candidates.Count);
            string lastTrustCode = "STX_SEC_UNTRUSTED_SIGNER";
            for (int i = 0; i < candidates.Count; i++)
            {
                X509Certificate2 candidate = candidates[i];
                if (candidate is null)
                    continue;

                XmlTrustDecision decision = trustPolicy.EvaluateSigner(candidate, inspected.SignatureAlgorithm, profile.MinimumRsaKeySizeBits);
                if (decision.IsTrusted && decision.Signer is not null)
                    trustedCandidates.Add((candidate, decision));
                else
                    lastTrustCode = decision.DiagnosticCode;
            }

            if (trustedCandidates.Count == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

            // Stage 4: Canonicalize <ds:SignedInfo> with its inherited ancestor namespace context and verify RSA signature directly.
            var signedInfoC14nOptions = new XmlCanonicalizationOptions
            {
                Algorithm = inspected.CanonicalizationAlgorithm,
                InclusiveNamespacePrefixes = inspected.SignedInfoPrefixList ?? [],
                Limits = limits,
            };

            var signedInfoWriter = new PooledZeroBufferWriter(1024);
            XmlVerifiedSigner? verifiedSigner = null;
            try
            {
                _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                    utf8,
                    inspected.SignedInfoElementOrdinal,
                    signedInfoWriter,
                    signedInfoC14nOptions);

                HashAlgorithmName sigHashName = GetSignatureHashAlgorithmName(inspected.SignatureAlgorithm);
                ReadOnlySpan<byte> canonicalSignedInfo = signedInfoWriter.WrittenSpan;

                for (int i = 0; i < trustedCandidates.Count; i++)
                {
                    (X509Certificate2 cert, XmlTrustDecision decision) = trustedCandidates[i];
                    using RSA? rsa = cert.GetRSAPublicKey();
                    if (rsa is null || rsa.KeySize < profile.MinimumRsaKeySizeBits)
                        continue;

                    bool valid;
                    try
                    {
                        valid = rsa.VerifyData(canonicalSignedInfo, inspected.SignatureValueBytes, sigHashName, RSASignaturePadding.Pkcs1);
                    }
                    catch (CryptographicException)
                    {
                        valid = false;
                    }

                    if (valid)
                    {
                        verifiedSigner = decision.Signer!;
                        break;
                    }
                }
            }
            finally
            {
                signedInfoWriter.Dispose();
            }

            if (verifiedSigner is null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

            // Stage 5: Single-pass streaming canonicalization + IncrementalHash digest verification of the target!
            // Simultaneously computes the SHA-256/384/512 digest AND materializes the exact authenticated UTF-8 bytes.
            var targetC14nOptions = new XmlCanonicalizationOptions
            {
                Algorithm = inspected.ReferenceCanonicalizationAlgorithm,
                InclusiveNamespacePrefixes = inspected.ReferencePrefixList ?? [],
                Limits = limits,
                TargetSelector = targetSelector,
                ExcludeEnvelopedSignature = true,
            };

            int initialCap = Math.Min(Math.Max(utf8.Length, 512), limits.MaxExpandedCanonicalBytes);
            var canonicalTargetWriter = new PooledZeroBufferWriter(initialCap);
            try
            {
                Span<byte> computedDigest = stackalloc byte[64];
                int digestLen = Utf8Canonicalizer.CanonicalizeAndHash(
                    utf8,
                    inspected.DigestAlgorithm,
                    computedDigest,
                    canonicalTargetWriter,
                    targetC14nOptions);

                if (!CryptographicOperations.FixedTimeEquals(computedDigest[..digestLen], inspected.DeclaredDigestBytes))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_CANONICAL_DIGEST_MISMATCH");

                var targetName = new XmlExpandedName(inspected.TargetLocalName, inspected.TargetNamespaceUri);
                string unsignedScope = targetSelector.IsWholeDocument
                    ? GetWholeDocumentUnsignedScope(inspected.ReferenceCanonicalizationAlgorithm)
                    : SubtreeUnsignedScope;

                return VerifiedXmlSelection.CreateFromSlice(
                    canonicalTargetWriter.WrittenSpan,
                    profile.Name,
                    targetName,
                    targetSelector.IsWholeDocument ? null : inspected.TargetId,
                    verifiedSigner,
                    unsignedScope);
            }
            finally
            {
                canonicalTargetWriter.Dispose();
            }
        }
        finally
        {
            if (rentedUtf8 is not null)
            {
                CryptographicOperations.ZeroMemory(rentedUtf8.AsSpan(0, rentedLen));
                ArrayPool<byte>.Shared.Return(rentedUtf8);
            }
        }
    }

    /// <summary>
    /// Reads a bounded XML stream and verifies its enveloped XMLDSig signature under the caller's profile, limits,
    /// target selector, and trust policy.
    /// </summary>
    public static VerifiedXmlSelection Verify(
        Stream source,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        XmlVerificationOptions effectiveOptions = options ?? XmlVerificationOptions.Default;
        byte[] rented = XmlEncodingTranscoder.ReadBoundedStream(source, effectiveOptions.Limits.MaxInputBytes, out int length);
        try
        {
            return Verify(rented.AsSpan(0, length), targetSelector, trustPolicy, effectiveOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, length));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void ValidateSigningConfiguration(XmlTargetSelector targetSelector, XmlSigningOptions options)
    {
        XmlSignatureProfile profile = options.Profile;
        ValidateVerificationProfile(targetSelector, profile);

        if (targetSelector.IsWholeDocument && !profile.AllowWholeDocumentReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_WHOLE_DOC_REF_DISALLOWED");
        if (!targetSelector.IsWholeDocument && !profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_REF_DISALLOWED");

        string sigUri = XmlSecurityAlgorithmUris.GetUri(options.SignatureAlgorithm);
        if (!profile.IsSignatureAlgorithmAllowed(sigUri, out XmlSignatureAlgorithm sigAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
        EnsureSupportedEnvelopedRsaAlgorithm(sigAlg);
        XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);

        string digestUri = XmlSecurityAlgorithmUris.GetUri(options.DigestAlgorithm);
        if (!profile.IsDigestAlgorithmAllowed(digestUri, out XmlDigestAlgorithm digestAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);

        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out _))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
        }

        if (options.InclusiveNamespacePrefixes.Count > 0 &&
            !XmlSecurityAlgorithmUris.IsExclusiveTransform(profile.RequiredTransforms[1]))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCLUSIVE_PREFIXES_FOR_INCLUSIVE_C14N");
        }
    }

    private static void ValidateVerificationProfile(XmlTargetSelector targetSelector, XmlSignatureProfile profile)
    {
        if (!targetSelector.IsWholeDocument && targetSelector.IdAttributeRule is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_REQUIRED");
        if (targetSelector.IdAttributeRule is not null && !profile.IsIdAttributeRuleAllowed(targetSelector.IdAttributeRule))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");

        if (profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_UNSUPPORTED");

        if (profile.RequiredTransforms.Count != 2 ||
            profile.RequiredTransforms[0] != XmlTransformAlgorithm.EnvelopedSignature ||
            !XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(profile.RequiredTransforms[1], out _))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNSUPPORTED_TRANSFORM_PROFILE");
        }
    }

    private static void EnsureSupportedEnvelopedRsaAlgorithm(XmlSignatureAlgorithm algorithm)
    {
        if (algorithm is not (XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
    }

    private static HashAlgorithmName GetSignatureHashAlgorithmName(XmlSignatureAlgorithm algorithm) => algorithm switch
    {
        XmlSignatureAlgorithm.RsaSha256 => HashAlgorithmName.SHA256,
        XmlSignatureAlgorithm.RsaSha384 => HashAlgorithmName.SHA384,
        XmlSignatureAlgorithm.RsaSha512 => HashAlgorithmName.SHA512,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG"),
    };

    private static string GetWholeDocumentUnsignedScope(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments =>
            "None (whole document root covered; XML declaration and comments excluded by Exclusive C14N without comments)",
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments =>
            "None (whole document root and comments covered; XML declaration excluded by Exclusive C14N with comments)",
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments =>
            "None (whole document root covered; XML declaration and comments excluded by Inclusive C14N 1.0 without comments)",
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments =>
            "None (whole document root covered; XML declaration and comments excluded by Canonical XML 1.1 without comments)",
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments =>
            "None (whole document root and comments covered; XML declaration excluded by Canonical XML 1.1 with comments)",
        _ => "None (whole document root covered; XML declaration excluded by canonicalization)",
    };

    private static byte[] BuildCanonicalSignedInfo(
        ReadOnlySpan<byte> hostUtf8,
        SigningTargetLocation targetLoc,
        XmlSigningOptions options,
        string referenceUri,
        string digestBase64)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string refC14nTransformUri = XmlSecurityAlgorithmUris.GetUri(options.Profile.RequiredTransforms[1]);
        string sigUri = XmlSecurityAlgorithmUris.GetUri(options.SignatureAlgorithm);
        string digestUri = XmlSecurityAlgorithmUris.GetUri(options.DigestAlgorithm);
        string? prefixList = options.InclusiveNamespacePrefixes.Count > 0
            ? string.Join(' ', options.InclusiveNamespacePrefixes)
            : null;

        if (XmlSecurityAlgorithmUris.IsExclusive(options.CanonicalizationAlgorithm))
        {
            using var rawSink = new PooledZeroBufferWriter(512);
            using (var writer = new Utf8XmlWriter(rawSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
            {
                WriteSignedInfoElement(writer, includeXmlns: true, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBase64);
                writer.Complete();
            }

            return Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                rawSink.WrittenSpan,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                });
        }

        // Inclusive C14N 1.0 / 1.1 inherits ancestor xmlns:* and xml:* (lang/space/base fixup) from the enclosing document.
        // Splice a provisional <Signature><SignedInfo>...</SignedInfo></Signature> into the host document and canonicalize in place.
        using var provisionalSig = new PooledZeroBufferWriter(512);
        using (var writer = new Utf8XmlWriter(provisionalSig, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
        {
            writer.StartElement("Signature");
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteSignedInfoElement(writer, includeXmlns: false, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBase64);
            writer.EndElement();
            writer.Complete();
        }

        byte[] provisionalDoc = SpliceSignatureIntoUtf8(hostUtf8, targetLoc, provisionalSig.WrittenSpan);
        try
        {
            using var canonicalWriter = new PooledZeroBufferWriter(1024);
            _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                provisionalDoc,
                targetLoc.SignedInfoOrdinal,
                canonicalWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                });
            return canonicalWriter.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(provisionalDoc);
        }
    }

    private static void WriteSignedInfoElement(
        Utf8XmlWriter writer,
        bool includeXmlns,
        string c14nUri,
        string refC14nTransformUri,
        string sigUri,
        string digestUri,
        string referenceUri,
        string? prefixList,
        string digestBase64)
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
        writer.StartElement("Reference");
        writer.Attribute("URI", referenceUri);
        writer.StartElement("Transforms");
        writer.StartElement("Transform");
        writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.EnvelopedSignature);
        writer.EndElement();
        writer.StartElement("Transform");
        writer.Attribute("Algorithm", refC14nTransformUri);
        if (prefixList is not null)
        {
            writer.StartElement("InclusiveNamespaces");
            writer.Attribute("xmlns", ExcC14nNamespace);
            writer.Attribute("PrefixList", prefixList);
            writer.EndElement();
        }
        writer.EndElement();
        writer.EndElement();
        writer.StartElement("DigestMethod");
        writer.Attribute("Algorithm", digestUri);
        writer.EndElement();
        writer.StartElement("DigestValue");
        writer.Text(digestBase64);
        writer.EndElement();
        writer.EndElement();
        writer.EndElement();
    }

    private static byte[] BuildSignatureElementUtf8(
        XmlSigningOptions options,
        string referenceUri,
        string digestBase64,
        string signatureBase64,
        XmlSigningCredentials credentials)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string refC14nTransformUri = XmlSecurityAlgorithmUris.GetUri(options.Profile.RequiredTransforms[1]);
        string sigUri = XmlSecurityAlgorithmUris.GetUri(options.SignatureAlgorithm);
        string digestUri = XmlSecurityAlgorithmUris.GetUri(options.DigestAlgorithm);
        string? prefixList = options.InclusiveNamespacePrefixes.Count > 0
            ? string.Join(' ', options.InclusiveNamespacePrefixes)
            : null;

        bool emitCert = options.IncludeKeyInfoCertificate && credentials.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(options.KeyName);
        if (emitKeyName)
        {
            try
            {
                XmlConvert.VerifyXmlChars(options.KeyName!);
            }
            catch (XmlException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_KEY_NAME", ex);
            }
        }

        using var sink = new PooledZeroBufferWriter(2048);
        using (var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 1024 * 1024, namespaceMode: true))
        {
            writer.StartElement("Signature");
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteSignedInfoElement(writer, includeXmlns: false, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBase64);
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

            writer.EndElement();
            writer.Complete();
        }

        return sink.ToArray();
    }

    private static byte[] SpliceSignatureIntoUtf8(
        ReadOnlySpan<byte> utf8,
        SigningTargetLocation targetLoc,
        ReadOnlySpan<byte> signatureElementUtf8)
    {
        if (targetLoc.IsEmptyElement)
        {
            // Expand `<Name .../>` -> `<Name ...><Signature ...>...</Signature></Name>`
            int slashIdx = targetLoc.SpliceOffset;
            ReadOnlySpan<byte> prefix = utf8[..slashIdx];
            ReadOnlySpan<byte> suffix = utf8[(slashIdx + 2)..];
            int totalLen = prefix.Length + 1 + signatureElementUtf8.Length + 2 + targetLoc.QualifiedNameUtf8.Length + 1 + suffix.Length;
            byte[] emptyExpanded = new byte[totalLen];
            int pos = 0;
            prefix.CopyTo(emptyExpanded.AsSpan(pos)); pos += prefix.Length;
            emptyExpanded[pos++] = (byte)'>';
            signatureElementUtf8.CopyTo(emptyExpanded.AsSpan(pos)); pos += signatureElementUtf8.Length;
            emptyExpanded[pos++] = (byte)'<';
            emptyExpanded[pos++] = (byte)'/';
            targetLoc.QualifiedNameUtf8.CopyTo(emptyExpanded.AsSpan(pos)); pos += targetLoc.QualifiedNameUtf8.Length;
            emptyExpanded[pos++] = (byte)'>';
            suffix.CopyTo(emptyExpanded.AsSpan(pos));
            return emptyExpanded;
        }

        // Splice `<Signature ...>...</Signature>` right before `</Name>`
        int closeStart = targetLoc.SpliceOffset;
        byte[] result = new byte[utf8.Length + signatureElementUtf8.Length];
        utf8[..closeStart].CopyTo(result);
        signatureElementUtf8.CopyTo(result.AsSpan(closeStart));
        utf8[closeStart..].CopyTo(result.AsSpan(closeStart + signatureElementUtf8.Length));
        return result;
    }

    private static SigningTargetLocation LocateSigningTarget(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector targetSelector,
        XmlIdAttributeRule profileIdRule,
        XmlSecurityLimits limits)
    {
        var reader = CreateReader(utf8, limits);
        var arena = new Utf8ByteArena(4096, Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024));
        var stack = new List<ScanFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var attrs = new List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)>(8);

        byte[]? expectedRootLocal = targetSelector.IsWholeDocument && targetSelector.ElementName is { } er ? Encoding.UTF8.GetBytes(er.Name) : null;
        byte[]? expectedRootNs = targetSelector.IsWholeDocument && targetSelector.ElementName is { } er2 ? Encoding.UTF8.GetBytes(er2.Namespace) : null;
        byte[]? targetLocal = !targetSelector.IsWholeDocument ? Encoding.UTF8.GetBytes(targetSelector.ElementName!.Name) : null;
        byte[]? targetNs = !targetSelector.IsWholeDocument ? Encoding.UTF8.GetBytes(targetSelector.ElementName!.Namespace) : null;
        XmlIdAttributeRule idRule = targetSelector.IdAttributeRule ?? profileIdRule;
        byte[] idLocal = Encoding.UTF8.GetBytes(idRule.LocalName);
        byte[] idNs = Encoding.UTF8.GetBytes(idRule.NamespaceUri);

        byte[][]? ancestorLocals = null;
        byte[][]? ancestorNamespaces = null;
        if (!targetSelector.IsWholeDocument)
        {
            int ac = targetSelector.ExpectedAncestorPath.Count;
            ancestorLocals = new byte[ac][];
            ancestorNamespaces = new byte[ac][];
            for (int i = 0; i < ac; i++)
            {
                ancestorLocals[i] = Encoding.UTF8.GetBytes(targetSelector.ExpectedAncestorPath[i].Name);
                ancestorNamespaces[i] = Encoding.UTF8.GetBytes(targetSelector.ExpectedAncestorPath[i].Namespace);
            }
        }

        string? foundTargetId = null;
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

                    ArenaSlice elemQName = arena.AppendName(ref reader);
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

                    ArenaSlice elemNs = ResolveNs(nsResolver, ref arena, elemPrefix, isAttribute: false);

                    if (arena.Equals(elemLocal, "Signature"u8) && arena.Equals(elemNs, XmlDsigNamespaceUtf8))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ALREADY_SIGNED");

                    string? matchedId = null;
                    if (!targetSelector.IsWholeDocument)
                    {
                        for (int i = 0; i < attrs.Count; i++)
                        {
                            ArenaSlice aNs = ResolveNs(nsResolver, ref arena, attrs[i].Prefix, isAttribute: true);
                            if (arena.Equals(attrs[i].Local, idLocal) && arena.Equals(aNs, idNs))
                            {
                                matchedId = Encoding.UTF8.GetString(arena.GetSpan(attrs[i].Value));
                                break;
                            }
                        }
                    }

                    bool isTarget = false;
                    if (targetSelector.IsWholeDocument)
                    {
                        if (depth == 1)
                        {
                            if (expectedRootLocal is not null &&
                                (!arena.Equals(elemLocal, expectedRootLocal) || !arena.Equals(elemNs, expectedRootNs!)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_ROOT_MISMATCH");
                            }
                            isTarget = true;
                            matchCount++;
                            foundQName = arena.GetSpan(elemQName).ToArray();
                        }
                    }
                    else if (matchedId is not null &&
                        arena.Equals(elemLocal, targetLocal!) &&
                        arena.Equals(elemNs, targetNs!) &&
                        ScanAncestorPathMatches(stack, ref arena, ancestorLocals!, ancestorNamespaces!))
                    {
                        matchCount++;
                        if (matchCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                        isTarget = true;
                        foundTargetId = matchedId;
                        foundQName = arena.GetSpan(elemQName).ToArray();
                    }

                    stack.Add(new ScanFrame(elemLocal, elemNs, depth, arenaMark, isTarget, role: InspectRole.None));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    ScanFrame frame = stack[^1];
                    stack.RemoveAt(stack.Count - 1);

                    if (frame.IsTarget)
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
                            int closeStart = utf8[..endPos].LastIndexOf((byte)'<');
                            if (closeStart < 0)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
                            spliceOffset = closeStart;
                        }
                    }

                    nsResolver.PopScope();
                    arena.Rewind(frame.ArenaMark);
                }

                more = reader.Read();
            }

            if (matchCount == 0 || foundQName is null || spliceOffset < 0 || signedInfoOrdinal < 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");

            return new SigningTargetLocation(foundTargetId, foundQName, foundEmpty, spliceOffset, signedInfoOrdinal);
        }
        finally
        {
            arena.Dispose();
        }
    }

    private static InspectedSignature InspectEnvelopedSignature(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits)
    {
        var reader = CreateReader(utf8, limits);
        var arena = new Utf8ByteArena(4096, Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024));
        var stack = new List<ScanFrame>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var attrs = new List<(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value)>(8);
        var leafText = new StringBuilder(256);

        byte[]? expectedRootLocal = targetSelector.IsWholeDocument && targetSelector.ElementName is { } er ? Encoding.UTF8.GetBytes(er.Name) : null;
        byte[]? expectedRootNs = targetSelector.IsWholeDocument && targetSelector.ElementName is { } er2 ? Encoding.UTF8.GetBytes(er2.Namespace) : null;
        byte[]? targetLocal = !targetSelector.IsWholeDocument ? Encoding.UTF8.GetBytes(targetSelector.ElementName!.Name) : null;
        byte[]? targetNs = !targetSelector.IsWholeDocument ? Encoding.UTF8.GetBytes(targetSelector.ElementName!.Namespace) : null;
        XmlIdAttributeRule idRule = targetSelector.IdAttributeRule ?? profile.IdAttributeRule;
        byte[] idLocal = Encoding.UTF8.GetBytes(idRule.LocalName);
        byte[] idNs = Encoding.UTF8.GetBytes(idRule.NamespaceUri);

        byte[][]? ancestorLocals = null;
        byte[][]? ancestorNamespaces = null;
        if (!targetSelector.IsWholeDocument)
        {
            int ac = targetSelector.ExpectedAncestorPath.Count;
            ancestorLocals = new byte[ac][];
            ancestorNamespaces = new byte[ac][];
            for (int i = 0; i < ac; i++)
            {
                ancestorLocals[i] = Encoding.UTF8.GetBytes(targetSelector.ExpectedAncestorPath[i].Name);
                ancestorNamespaces[i] = Encoding.UTF8.GetBytes(targetSelector.ExpectedAncestorPath[i].Namespace);
            }
        }

        int elementOrdinal = 0;
        int signatureCount = 0;
        int signedInfoOrdinal = -1;
        int targetMatchCount = 0;
        string? targetLocalName = null;
        string? targetNamespaceUri = null;
        string? targetId = null;
        bool signatureIsDirectChildOfTarget = false;

        int signedInfoCount = 0;
        int sigValueCount = 0;
        int keyInfoCount = 0;
        int c14nCount = 0;
        int sigMethodCount = 0;
        int referenceCount = 0;
        int transformsCount = 0;
        int digestMethodCount = 0;
        int digestValueCount = 0;
        int signedInfoInclusiveCount = 0;
        int refExcC14nInclusiveCount = 0;

        string? c14nAlgUri = null;
        string? sigAlgUri = null;
        string? digestAlgUri = null;
        string? referenceUri = null;
        bool hasReferenceUriAttr = false;
        var transformAlgUris = new List<string>(2);
        string[]? signedInfoPrefixList = null;
        string[]? refPrefixList = null;
        string? digestValueB64 = null;
        string? sigValueB64 = null;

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

                    ArenaSlice elemNs = ResolveNs(nsResolver, ref arena, elemPrefix, isAttribute: false);

                    string? matchedId = null;
                    if (!targetSelector.IsWholeDocument)
                    {
                        for (int i = 0; i < attrs.Count; i++)
                        {
                            ArenaSlice aNs = ResolveNs(nsResolver, ref arena, attrs[i].Prefix, isAttribute: true);
                            if (arena.Equals(attrs[i].Local, idLocal) && arena.Equals(aNs, idNs))
                            {
                                matchedId = Encoding.UTF8.GetString(arena.GetSpan(attrs[i].Value));
                                break;
                            }
                        }
                    }

                    bool isTarget = false;
                    if (targetSelector.IsWholeDocument)
                    {
                        if (depth == 1)
                        {
                            if (expectedRootLocal is not null &&
                                (!arena.Equals(elemLocal, expectedRootLocal) || !arena.Equals(elemNs, expectedRootNs!)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_ROOT_MISMATCH");
                            }
                            isTarget = true;
                            targetMatchCount++;
                            targetLocalName = Encoding.UTF8.GetString(arena.GetSpan(elemLocal));
                            targetNamespaceUri = Encoding.UTF8.GetString(arena.GetSpan(elemNs));
                        }
                    }
                    else if (matchedId is not null &&
                        arena.Equals(elemLocal, targetLocal!) &&
                        arena.Equals(elemNs, targetNs!) &&
                        ScanAncestorPathMatches(stack, ref arena, ancestorLocals!, ancestorNamespaces!))
                    {
                        targetMatchCount++;
                        if (targetMatchCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                        isTarget = true;
                        targetLocalName = Encoding.UTF8.GetString(arena.GetSpan(elemLocal));
                        targetNamespaceUri = Encoding.UTF8.GetString(arena.GetSpan(elemNs));
                        targetId = matchedId;
                    }

                    InspectRole parentRole = stack.Count > 0 ? stack[^1].Role : InspectRole.None;
                    InspectRole role = ClassifyStrictSignatureRole(
                        ref arena,
                        elemNs,
                        elemLocal,
                        parentRole,
                        transformAlgUris.Count);

                    switch (role)
                    {
                        case InspectRole.Signature:
                            signatureCount++;
                            if (signatureCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_MULTIPLE_SIGNATURES");
                            signatureIsDirectChildOfTarget = stack.Count > 0 && stack[^1].IsTarget;
                            break;

                        case InspectRole.SignedInfo:
                            signedInfoCount++;
                            if (signedInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNED_INFO");
                            signedInfoOrdinal = elementOrdinal;
                            break;

                        case InspectRole.SignatureValue:
                            sigValueCount++;
                            if (sigValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_VALUE");
                            leafText.Clear();
                            break;

                        case InspectRole.KeyInfo:
                            keyInfoCount++;
                            if (keyInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            break;

                        case InspectRole.CanonicalizationMethod:
                            c14nCount++;
                            if (c14nCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N");
                            c14nAlgUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case InspectRole.SignatureMethod:
                            sigMethodCount++;
                            if (sigMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_METHOD");
                            sigAlgUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case InspectRole.Reference:
                            referenceCount++;
                            if (referenceCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");
                            string? typeAttr = GetUnqualifiedAttr(attrs, ref arena, "Type"u8);
                            if (!string.IsNullOrEmpty(typeAttr))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_TYPE");
                            referenceUri = GetUnqualifiedAttr(attrs, ref arena, "URI"u8, out hasReferenceUriAttr);
                            break;

                        case InspectRole.Transforms:
                            transformsCount++;
                            if (transformsCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_TRANSFORMS");
                            break;

                        case InspectRole.Transform:
                            string? tAlg = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            transformAlgUris.Add(tAlg ?? string.Empty);
                            break;

                        case InspectRole.DigestMethod:
                            digestMethodCount++;
                            if (digestMethodCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                            digestAlgUri = GetUnqualifiedAttr(attrs, ref arena, "Algorithm"u8);
                            break;

                        case InspectRole.DigestValue:
                            digestValueCount++;
                            if (digestValueCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_VALUE");
                            leafText.Clear();
                            break;

                        case InspectRole.InclusiveNamespaces:
                            string? rawPrefixList = GetUnqualifiedAttr(attrs, ref arena, "PrefixList"u8, out bool hasPrefixList);
                            if (!hasPrefixList)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INVALID_PREFIX_LIST");
                            string[]? parsedPrefixes = ParseAndValidatePrefixList(rawPrefixList!);
                            if (parentRole == InspectRole.CanonicalizationMethod)
                            {
                                signedInfoInclusiveCount++;
                                if (signedInfoInclusiveCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N_PARAM");
                                signedInfoPrefixList = parsedPrefixes;
                            }
                            else
                            {
                                refExcC14nInclusiveCount++;
                                if (refExcC14nInclusiveCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N_PARAM");
                                refPrefixList = parsedPrefixes;
                            }
                            break;
                    }

                    stack.Add(new ScanFrame(elemLocal, elemNs, depth, arenaMark, isTarget, role));
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.Whitespace or XmlTokenType.CData && stack.Count > 0)
                {
                    InspectRole topRole = stack[^1].Role;
                    if (topRole is InspectRole.DigestValue or InspectRole.SignatureValue)
                        leafText.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    ScanFrame frame = stack[^1];
                    stack.RemoveAt(stack.Count - 1);

                    if (frame.Role == InspectRole.DigestValue)
                        digestValueB64 = leafText.ToString();
                    else if (frame.Role == InspectRole.SignatureValue)
                        sigValueB64 = leafText.ToString();

                    nsResolver.PopScope();
                    arena.Rewind(frame.ArenaMark);
                }

                more = reader.Read();
            }

            if (signatureCount == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_SIGNATURE_MISSING");
            if (targetMatchCount == 0 || targetLocalName is null || targetNamespaceUri is null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");
            if (!signatureIsDirectChildOfTarget)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_SIGNATURE_LOCATION_MISMATCH");
            if (signedInfoCount != 1 || sigValueCount != 1 || signedInfoOrdinal < 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNATURE");
            if (c14nCount != 1 || sigMethodCount != 1 || referenceCount != 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNED_INFO");
            if (transformsCount != 1 || digestMethodCount != 1 || digestValueCount != 1)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_REFERENCE");

            if (!profile.IsCanonicalizationAlgorithmAllowed(c14nAlgUri, out XmlCanonicalizationAlgorithm c14nAlg))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
            }
            if (signedInfoInclusiveCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(c14nAlg))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
            }

            if (!profile.IsSignatureAlgorithmAllowed(sigAlgUri, out XmlSignatureAlgorithm sigAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
            EnsureSupportedEnvelopedRsaAlgorithm(sigAlg);
            XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);

            if (!hasReferenceUriAttr || referenceUri is null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MISSING_REFERENCE_URI");

            if (targetSelector.IsWholeDocument)
            {
                if (!profile.AllowWholeDocumentReference || referenceUri.Length != 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_REFERENCE_URI_MISMATCH");
            }
            else
            {
                if (!profile.AllowSameDocumentIdReference || !string.Equals(referenceUri, "#" + targetId, StringComparison.Ordinal))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_REFERENCE_URI_MISMATCH");
            }

            if (transformAlgUris.Count != 2 || !profile.MatchesRequiredTransforms(transformAlgUris))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");

            if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(profile.RequiredTransforms[1], out XmlCanonicalizationAlgorithm refC14nAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
            if (refExcC14nInclusiveCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(refC14nAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_PARAM");

            if (!profile.IsDigestAlgorithmAllowed(digestAlgUri, out XmlDigestAlgorithm digestAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);

            byte[] declaredDigest = DecodeStrictBase64(digestValueB64, "STX_SEC_INVALID_DIGEST_VALUE");
            _ = Utf8Canonicalizer.GetHashAlgorithmName(digestAlg, out int expectedDigestLen);
            if (declaredDigest.Length != expectedDigestLen)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_INVALID_DIGEST_LENGTH");

            byte[] signatureBytes = DecodeStrictBase64(sigValueB64, "STX_SEC_INVALID_SIGNATURE_VALUE");
            if (signatureBytes.Length < profile.MinimumRsaKeySizeBits / 8)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

            return new InspectedSignature(
                signedInfoOrdinal,
                c14nAlg,
                refC14nAlg,
                sigAlg,
                digestAlg,
                signedInfoPrefixList,
                refPrefixList,
                declaredDigest,
                signatureBytes,
                targetLocalName,
                targetNamespaceUri,
                targetId);
        }
        finally
        {
            arena.Dispose();
        }
    }

    private static InspectRole ClassifyStrictSignatureRole(
        ref Utf8ByteArena arena,
        ArenaSlice elemNs,
        ArenaSlice elemLocal,
        InspectRole parentRole,
        int seenTransformsCount)
    {
        if (parentRole == InspectRole.SignatureMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIG_METHOD_PARAM");
        if (parentRole == InspectRole.DigestMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DIGEST_PARAM");
        if (parentRole == InspectRole.InclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
        if (parentRole is InspectRole.DigestValue or InspectRole.SignatureValue)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

        if (parentRole == InspectRole.CanonicalizationMethod)
        {
            if (arena.Equals(elemNs, ExcC14nNamespaceUtf8) && arena.Equals(elemLocal, "InclusiveNamespaces"u8))
                return InspectRole.InclusiveNamespaces;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
        }

        if (parentRole == InspectRole.Transform)
        {
            // Transform #1 is EnvelopedSignature (zero child params); Transform #2 is Exc-C14N (optional InclusiveNamespaces only).
            if (seenTransformsCount == 2 &&
                arena.Equals(elemNs, ExcC14nNamespaceUtf8) &&
                arena.Equals(elemLocal, "InclusiveNamespaces"u8))
            {
                return InspectRole.InclusiveNamespaces;
            }
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_PARAM");
        }

        bool isDs = arena.Equals(elemNs, XmlDsigNamespaceUtf8);

        if (isDs && arena.Equals(elemLocal, "Signature"u8))
            return InspectRole.Signature;

        if (parentRole == InspectRole.KeyInfo)
            return InspectRole.KeyInfoDescendant;
        if (parentRole == InspectRole.KeyInfoDescendant)
            return InspectRole.KeyInfoDescendant;

        if (parentRole == InspectRole.Signature)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");
            if (arena.Equals(elemLocal, "SignedInfo"u8)) return InspectRole.SignedInfo;
            if (arena.Equals(elemLocal, "SignatureValue"u8)) return InspectRole.SignatureValue;
            if (arena.Equals(elemLocal, "KeyInfo"u8)) return InspectRole.KeyInfo;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");
        }

        if (parentRole == InspectRole.SignedInfo)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
            if (arena.Equals(elemLocal, "CanonicalizationMethod"u8)) return InspectRole.CanonicalizationMethod;
            if (arena.Equals(elemLocal, "SignatureMethod"u8)) return InspectRole.SignatureMethod;
            if (arena.Equals(elemLocal, "Reference"u8)) return InspectRole.Reference;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
        }

        if (parentRole == InspectRole.Reference)
        {
            if (!isDs)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");
            if (arena.Equals(elemLocal, "Transforms"u8)) return InspectRole.Transforms;
            if (arena.Equals(elemLocal, "DigestMethod"u8)) return InspectRole.DigestMethod;
            if (arena.Equals(elemLocal, "DigestValue"u8)) return InspectRole.DigestValue;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");
        }

        if (parentRole == InspectRole.Transforms)
        {
            if (isDs && arena.Equals(elemLocal, "Transform"u8))
                return InspectRole.Transform;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_CHILD");
        }

        return InspectRole.None;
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

    private static string[]? ParseAndValidatePrefixList(string prefixList)
    {
        string[] tokens = prefixList.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (!string.Equals(token, "#default", StringComparison.Ordinal))
            {
                try
                {
                    XmlConvert.VerifyNCName(token);
                }
                catch (XmlException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_PREFIX_LIST", ex);
                }
            }
        }
        return tokens.Length == 0 ? null : tokens;
    }

    private static byte[] DecodeStrictBase64(string? text, string failureCode)
    {
        if (text is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, failureCode);
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, failureCode, ex);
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

    private static ArenaSlice ResolveNs(Utf8XmlNamespaceResolver nsResolver, ref Utf8ByteArena arena, ArenaSlice prefix, bool isAttribute)
    {
        if (!nsResolver.TryLookupNamespace(arena.GetSpan(prefix), isAttribute, out ReadOnlySpan<byte> uri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNBOUND_PREFIX");
        return uri.IsEmpty ? ArenaSlice.Empty : arena.Append(uri);
    }

    private static bool ScanAncestorPathMatches(
        List<ScanFrame> stack,
        ref Utf8ByteArena arena,
        byte[][] expectedLocals,
        byte[][] expectedNamespaces)
    {
        if (stack.Count != expectedLocals.Length)
            return false;
        for (int i = 0; i < expectedLocals.Length; i++)
        {
            if (!arena.Equals(stack[i].Local, expectedLocals[i]) ||
                !arena.Equals(stack[i].Namespace, expectedNamespaces[i]))
            {
                return false;
            }
        }
        return true;
    }

    private enum InspectRole : byte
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
        InclusiveNamespaces = 13,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct ScanFrame(ArenaSlice local, ArenaSlice ns, int depth, int arenaMark, bool isTarget, InspectRole role)
    {
        public readonly ArenaSlice Local = local;
        public readonly ArenaSlice Namespace = ns;
        public readonly int Depth = depth;
        public readonly int ArenaMark = arenaMark;
        public readonly bool IsTarget = isTarget;
        public readonly InspectRole Role = role;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SigningTargetLocation(
        string? TargetId,
        byte[] QualifiedNameUtf8,
        bool IsEmptyElement,
        int SpliceOffset,
        int SignedInfoOrdinal);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InspectedSignature(
        int SignedInfoElementOrdinal,
        XmlCanonicalizationAlgorithm CanonicalizationAlgorithm,
        XmlCanonicalizationAlgorithm ReferenceCanonicalizationAlgorithm,
        XmlSignatureAlgorithm SignatureAlgorithm,
        XmlDigestAlgorithm DigestAlgorithm,
        string[]? SignedInfoPrefixList,
        string[]? ReferencePrefixList,
        byte[] DeclaredDigestBytes,
        byte[] SignatureValueBytes,
        string TargetLocalName,
        string TargetNamespaceUri,
        string? TargetId);
}
