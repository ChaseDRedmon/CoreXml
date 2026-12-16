using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;
using SysXmlAttribute = System.Xml.XmlAttribute;
using SysXmlDocument = System.Xml.XmlDocument;
using SysXmlElement = System.Xml.XmlElement;
using SysXmlNode = System.Xml.XmlNode;
using SysXmlNodeList = System.Xml.XmlNodeList;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Synchronous bounded enveloped XMLDSig signing and verification over whole XML documents (<c>URI=""</c>)
/// and uniquely identified elements (<c>URI="#ID"</c>).
/// </summary>
public static class XmlEnvelopedSignature
{
    private const string ExcC14nNamespace = "http://www.w3.org/2001/10/xml-exc-c14n#";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const string WholeDocUnsignedScope = "None (whole document root covered; XML declaration and comments excluded by Exclusive C14N without comments)";
    private const string SubtreeUnsignedScope = "Outer document elements and siblings outside the selected target element (excluded from cryptographic coverage)";

    private const string TemporarySignedXmlAotMessage =
        "The initial #683 XMLDSig implementation uses an internal SignedXml adapter that requires dynamic code and reflection metadata. " +
        "This boundary will be removed when native streaming UTF-8 canonicalization (#684) replaces SignedXml.";

    /// <summary>
    /// Signs the whole XML document or a caller-designated identified element using an enveloped XMLDSig signature.
    /// Supports UTF-8 and UTF-16 inputs and preserves whitespace and namespace context.
    /// </summary>
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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

        DetectedXmlEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);

        // Enforce bounded preflight (DTD prohibition, limits, ID uniqueness, exact target location) BEFORE System.Xml.XmlDocument loads.
        XmlSecurityPreflightResult preflight = RunBoundedPreflight(
            xmlBytes,
            detectedEncoding,
            targetSelector,
            signatureProfile: profile,
            limits);

        SysXmlDocument document = LoadBoundedXmlDocument(xmlBytes, limits);

        // Fail closed if the input already contains an XMLDSig signature.
        if (document.GetElementsByTagName("Signature", XmlSecurityAlgorithmUris.XmlDsigNamespace).Count > 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ALREADY_SIGNED");

        SysXmlElement targetElement = ResolveExactTargetElement(document, targetSelector, profile.IdAttributeRule, out string? targetId);
        if (!targetSelector.IsWholeDocument &&
            !string.Equals(targetId, preflight.TargetId, StringComparison.Ordinal))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_TARGET_ID_MISMATCH");
        }

        string referenceUri = targetSelector.IsWholeDocument ? string.Empty : "#" + targetId!;
        string? prefixList = effectiveOptions.InclusiveNamespacePrefixes.Count > 0
            ? string.Join(' ', effectiveOptions.InclusiveNamespacePrefixes)
            : null;

        RSA signingKey = credentials.AcquireRsaHandle(out bool shouldDisposeKey);
        try
        {
            if (signingKey.KeySize < profile.MinimumRsaKeySizeBits)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");

            var signedXml = new ProfileBoundSignedXml(document, profile.IdAttributeRule)
            {
                SigningKey = signingKey,
                Resolver = XmlResolver.ThrowingResolver,
            };

            signedXml.SignedInfo!.CanonicalizationMethod = XmlSecurityAlgorithmUris.GetUri(effectiveOptions.CanonicalizationAlgorithm);
            signedXml.SignedInfo.SignatureMethod = XmlSecurityAlgorithmUris.GetUri(effectiveOptions.SignatureAlgorithm);

            var reference = new Reference(referenceUri)
            {
                DigestMethod = XmlSecurityAlgorithmUris.GetUri(effectiveOptions.DigestAlgorithm),
            };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            var excC14nTransform = new XmlDsigExcC14NTransform(includeComments: false);
            if (prefixList is not null)
                excC14nTransform.InclusiveNamespacesPrefixList = prefixList;
            reference.AddTransform(excC14nTransform);
            signedXml.AddReference(reference);

            KeyInfo? keyInfo = BuildKeyInfo(credentials, effectiveOptions);
            if (keyInfo is not null)
                signedXml.KeyInfo = keyInfo;

            try
            {
                signedXml.ComputeSignature();
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGN_FAILED", ex);
            }

            SysXmlElement signatureXml = signedXml.GetXml();
            SysXmlNode importedSignature = document.ImportNode(signatureXml, deep: true);
            targetElement.AppendChild(importedSignature);
        }
        finally
        {
            if (shouldDisposeKey)
                signingKey.Dispose();
        }

        return SerializeXmlDocumentPreservingEncoding(document, detectedEncoding);
    }

    /// <summary>
    /// Reads a bounded XML stream, signs it atomically in memory, and writes the signed output to <paramref name="destination"/>
    /// only after signing succeeds so failures never leave an accidentally consumable unsigned document.
    /// </summary>
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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

        // Write only after signing has fully succeeded.
        destination.Write(signed, 0, signed.Length);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> using a source-generated <see cref="XmlSerializerContext"/> and signs the final UTF-8 XML
    /// in its serialized namespace context.
    /// </summary>
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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

        DetectedXmlEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);

        // Stage 1: Fail-closed bounded UTF-8 preflight (DTD prohibition, limits, ID uniqueness, structural rules, allowlists).
        XmlSecurityPreflightResult preflight = RunBoundedPreflight(
            xmlBytes,
            detectedEncoding,
            targetSelector,
            signatureProfile: profile,
            limits);

        // Stage 2: Load exact original wire bytes into System.Xml.XmlDocument with whitespace preserved and DTDs prohibited.
        SysXmlDocument document = LoadBoundedXmlDocument(xmlBytes, limits);

        // Stage 3: Locate the exact single <ds:Signature> and exact target element; bind enveloped placement.
        SysXmlNodeList signatureNodes = document.GetElementsByTagName("Signature", XmlSecurityAlgorithmUris.XmlDsigNamespace);
        if (signatureNodes.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_SIGNATURE_MISSING");
        if (signatureNodes.Count > 1)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_MULTIPLE_SIGNATURES");
        if (signatureNodes[0] is not SysXmlElement signatureElement)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_SIGNATURE_INVALID_NODE");

        SysXmlElement targetElement = ResolveExactTargetElement(document, targetSelector, profile.IdAttributeRule, out string? targetId);
        if (!targetSelector.IsWholeDocument &&
            !string.Equals(targetId, preflight.TargetId, StringComparison.Ordinal))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_TARGET_ID_MISMATCH");
        }

        // Anti-XSW: The single enveloped signature MUST be a direct child of the exact target element.
        if (!ReferenceEquals(signatureElement.ParentNode, targetElement))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_SIGNATURE_LOCATION_MISMATCH");

        // Stage 4: Validate exact SignedInfo, Reference URI, Transform order & parameters, algorithms, and Base64 lengths.
        VerifiedSignatureStructure sigStructure = ValidateSignatureStructure(
            signatureElement,
            targetSelector,
            targetId,
            profile);

        // Stage 5: Resolve and evaluate caller-trusted candidate certificates (ds:KeyInfo is strictly an untrusted hint).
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

            XmlTrustDecision decision = trustPolicy.EvaluateSigner(candidate, sigStructure.SignatureAlgorithm, profile.MinimumRsaKeySizeBits);
            if (decision.IsTrusted && decision.Signer is not null)
            {
                trustedCandidates.Add((candidate, decision));
            }
            else
            {
                lastTrustCode = decision.DiagnosticCode;
            }
        }

        if (trustedCandidates.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

        // Stage 6: Cryptographic verification of SignedInfo and Reference digest via quarantined ProfileBoundSignedXml.
        XmlVerifiedSigner? verifiedSigner = null;
        var signedXml = new ProfileBoundSignedXml(document, profile.IdAttributeRule)
        {
            Resolver = XmlResolver.ThrowingResolver,
        };

        try
        {
            signedXml.LoadXml(signatureElement);
        }
        catch (CryptographicException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_SIGNATURE_LOAD_FAILED", ex);
        }

        if (!targetSelector.IsWholeDocument &&
            !ReferenceEquals(signedXml.GetIdElement(document, targetId!), targetElement))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_ID_BINDING_MISMATCH");
        }

        for (int i = 0; i < trustedCandidates.Count; i++)
        {
            (X509Certificate2 cert, XmlTrustDecision decision) = trustedCandidates[i];
            using RSA? rsa = cert.GetRSAPublicKey();
            if (rsa is null || rsa.KeySize < profile.MinimumRsaKeySizeBits)
                continue;

            bool valid;
            try
            {
                valid = signedXml.CheckSignature(rsa);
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

        if (verifiedSigner is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

        // Stage 7: Extract exact post-transform canonical UTF-8 bytes of the authenticated target and cross-prove digest equality.
        byte[] canonicalBytes = ExtractAuthenticatedCanonicalUtf8(
            document,
            targetElement,
            signatureElement,
            targetSelector.IsWholeDocument,
            sigStructure.ReferencePrefixList,
            limits.MaxExpandedCanonicalBytes,
            out int canonicalLength);

        try
        {
            VerifyCanonicalDigestMatches(
                canonicalBytes.AsSpan(0, canonicalLength),
                sigStructure.DigestAlgorithm,
                sigStructure.DeclaredDigestBytes);

            var targetName = new XmlExpandedName(targetElement.LocalName, targetElement.NamespaceURI);
            string unsignedScope = targetSelector.IsWholeDocument ? WholeDocUnsignedScope : SubtreeUnsignedScope;

            return VerifiedXmlSelection.CreateFromSlice(
                canonicalBytes.AsSpan(0, canonicalLength),
                profile.Name,
                targetName,
                targetSelector.IsWholeDocument ? null : targetId,
                verifiedSigner,
                unsignedScope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(canonicalBytes.AsSpan(0, canonicalLength));
            ArrayPool<byte>.Shared.Return(canonicalBytes);
        }
    }

    /// <summary>
    /// Reads a bounded XML stream and verifies its enveloped XMLDSig signature under the caller's profile, limits,
    /// target selector, and trust policy.
    /// </summary>
    [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
    [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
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
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out XmlCanonicalizationAlgorithm c14nAlg) ||
            c14nAlg != XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
        }
    }

    private static void ValidateVerificationProfile(XmlTargetSelector targetSelector, XmlSignatureProfile profile)
    {
        if (targetSelector.IdAttributeRule is not null && !targetSelector.IdAttributeRule.Equals(profile.IdAttributeRule))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ID_RULE_MISMATCH");

        if (profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_UNSUPPORTED");

        if (profile.RequiredTransforms.Count != 2 ||
            profile.RequiredTransforms[0] != XmlTransformAlgorithm.EnvelopedSignature ||
            profile.RequiredTransforms[1] != XmlTransformAlgorithm.ExclusiveC14n10WithoutComments)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNSUPPORTED_TRANSFORM_PROFILE");
        }
    }

    private static void EnsureSupportedEnvelopedRsaAlgorithm(XmlSignatureAlgorithm algorithm)
    {
        if (algorithm is not (XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
    }

    private static XmlSecurityPreflightResult RunBoundedPreflight(
        ReadOnlySpan<byte> xmlBytes,
        DetectedXmlEncoding detectedEncoding,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile? signatureProfile,
        XmlSecurityLimits limits)
    {
        if (!XmlEncodingTranscoder.IsUtf16(detectedEncoding))
            return XmlSecurityPreflight.Analyze(xmlBytes, targetSelector, signatureProfile, encryptionProfile: null, limits);

        byte[] utf8Scratch = XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out int utf8Length);
        try
        {
            return XmlSecurityPreflight.Analyze(utf8Scratch.AsSpan(0, utf8Length), targetSelector, signatureProfile, encryptionProfile: null, limits);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8Scratch.AsSpan(0, utf8Length));
            ArrayPool<byte>.Shared.Return(utf8Scratch);
        }
    }

    private static SysXmlDocument LoadBoundedXmlDocument(ReadOnlySpan<byte> xmlBytes, XmlSecurityLimits limits)
    {
        byte[] copy = ArrayPool<byte>.Shared.Rent(xmlBytes.Length);
        xmlBytes.CopyTo(copy);
        try
        {
            using var stream = new MemoryStream(copy, 0, xmlBytes.Length, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = limits.MaxDecodedCharacters,
                MaxCharactersFromEntities = 1,
                CheckCharacters = true,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                IgnoreWhitespace = false,
            });

            var document = new SysXmlDocument
            {
                PreserveWhitespace = true,
                XmlResolver = null,
            };
            document.Load(reader);
            if (document.DocumentElement is null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_DOCUMENT");
            return document;
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (XmlException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy.AsSpan(0, xmlBytes.Length));
            ArrayPool<byte>.Shared.Return(copy);
        }
    }

    private static SysXmlElement ResolveExactTargetElement(
        SysXmlDocument document,
        XmlTargetSelector targetSelector,
        XmlIdAttributeRule profileIdRule,
        out string? targetId)
    {
        SysXmlElement root = document.DocumentElement!;
        if (targetSelector.IsWholeDocument)
        {
            if (targetSelector.ElementName is { } expectedRoot &&
                (!string.Equals(root.LocalName, expectedRoot.Name, StringComparison.Ordinal) ||
                 !string.Equals(root.NamespaceURI, expectedRoot.Namespace, StringComparison.Ordinal)))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_ROOT_MISMATCH");
            }
            targetId = null;
            return root;
        }

        XmlIdAttributeRule idRule = targetSelector.IdAttributeRule ?? profileIdRule;
        SysXmlElement? matched = null;
        string? matchedId = null;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        WalkElementsForTarget(root, targetSelector, idRule, seenIds, ref matched, ref matchedId);

        if (matched is null || string.IsNullOrEmpty(matchedId))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");

        targetId = matchedId;
        return matched;
    }

    private static void WalkElementsForTarget(
        SysXmlElement element,
        XmlTargetSelector targetSelector,
        XmlIdAttributeRule idRule,
        HashSet<string> seenIds,
        ref SysXmlElement? matched,
        ref string? matchedId)
    {
        string? elementId = TryGetProfileId(element, idRule);
        if (elementId is not null)
        {
            try
            {
                XmlConvert.VerifyNCName(elementId);
            }
            catch (XmlException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_ID", ex);
            }

            if (!seenIds.Add(elementId))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_DUPLICATE_ID");

            if (string.Equals(element.LocalName, targetSelector.ElementName!.Name, StringComparison.Ordinal) &&
                string.Equals(element.NamespaceURI, targetSelector.ElementName.Namespace, StringComparison.Ordinal) &&
                AncestorPathMatches(element, targetSelector.ExpectedAncestorPath))
            {
                if (matched is not null)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_AMBIGUOUS_TARGET");
                matched = element;
                matchedId = elementId;
            }
        }

        for (SysXmlNode? child = element.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is SysXmlElement childElement)
                WalkElementsForTarget(childElement, targetSelector, idRule, seenIds, ref matched, ref matchedId);
        }
    }

    internal static string? TryGetProfileId(SysXmlElement element, XmlIdAttributeRule idRule)
    {
        SysXmlAttribute? attr = idRule.NamespaceUri.Length == 0
            ? element.GetAttributeNode(idRule.LocalName)
            : element.GetAttributeNode(idRule.LocalName, idRule.NamespaceUri);

        if (attr is null)
            return null;

        if (!string.Equals(attr.LocalName, idRule.LocalName, StringComparison.Ordinal) ||
            !string.Equals(attr.NamespaceURI, idRule.NamespaceUri, StringComparison.Ordinal))
        {
            return null;
        }

        return attr.Value;
    }

    private static bool AncestorPathMatches(SysXmlElement element, IReadOnlyList<XmlExpandedName> expectedAncestors)
    {
        int expectedCount = expectedAncestors.Count;
        var actualAncestors = new List<SysXmlElement>(expectedCount + 2);
        for (SysXmlNode? parent = element.ParentNode; parent is SysXmlElement parentElem; parent = parentElem.ParentNode)
            actualAncestors.Add(parentElem);

        if (actualAncestors.Count != expectedCount)
            return false;

        for (int i = 0; i < expectedCount; i++)
        {
            SysXmlElement ancestor = actualAncestors[expectedCount - 1 - i];
            XmlExpandedName expected = expectedAncestors[i];
            if (!string.Equals(ancestor.LocalName, expected.Name, StringComparison.Ordinal) ||
                !string.Equals(ancestor.NamespaceURI, expected.Namespace, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static VerifiedSignatureStructure ValidateSignatureStructure(
        SysXmlElement signatureElement,
        XmlTargetSelector targetSelector,
        string? targetId,
        XmlSignatureProfile profile)
    {
        SysXmlElement? signedInfo = null;
        SysXmlElement? signatureValue = null;
        SysXmlElement? keyInfo = null;

        for (SysXmlNode? child = signatureElement.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not SysXmlElement elem)
                continue;
            if (!string.Equals(elem.NamespaceURI, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");

            switch (elem.LocalName)
            {
                case "SignedInfo":
                    if (signedInfo is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNED_INFO");
                    signedInfo = elem;
                    break;
                case "SignatureValue":
                    if (signatureValue is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_VALUE");
                    signatureValue = elem;
                    break;
                case "KeyInfo":
                    if (keyInfo is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                    keyInfo = elem;
                    break;
                default:
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_DS_CHILD");
            }
        }

        if (signedInfo is null || signatureValue is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNATURE");

        SysXmlElement? c14nMethod = null;
        SysXmlElement? sigMethod = null;
        SysXmlElement? reference = null;

        for (SysXmlNode? child = signedInfo.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not SysXmlElement elem)
                continue;
            if (!string.Equals(elem.NamespaceURI, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");

            switch (elem.LocalName)
            {
                case "CanonicalizationMethod":
                    if (c14nMethod is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N");
                    c14nMethod = elem;
                    break;
                case "SignatureMethod":
                    if (sigMethod is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_SIGNATURE_METHOD");
                    sigMethod = elem;
                    break;
                case "Reference":
                    if (reference is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_REFERENCES_DISALLOWED");
                    reference = elem;
                    break;
                default:
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
            }
        }

        if (c14nMethod is null || sigMethod is null || reference is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_SIGNED_INFO");

        string c14nAlgUri = c14nMethod.GetAttribute("Algorithm");
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nAlgUri, out XmlCanonicalizationAlgorithm c14nAlg) ||
            c14nAlg != XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_C14N");
        }
        _ = ValidateExcC14nParametersAndGetPrefixList(c14nMethod);

        string sigAlgUri = sigMethod.GetAttribute("Algorithm");
        if (!profile.IsSignatureAlgorithmAllowed(sigAlgUri, out XmlSignatureAlgorithm sigAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_SIGNATURE_ALG");
        EnsureSupportedEnvelopedRsaAlgorithm(sigAlg);
        XmlCryptoProviderCapabilities.EnsureSupported(sigAlg);
        EnsureNoChildElements(sigMethod, "STX_SEC_UNEXPECTED_SIG_METHOD_PARAM");

        // Strict Reference URI binding: empty URI="" for WholeDocument, exact "#ID" for IdentifiedElement.
        if (!reference.HasAttribute("URI"))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MISSING_REFERENCE_URI");

        string uriAttr = reference.GetAttribute("URI");
        if (reference.HasAttribute("Type") && reference.GetAttribute("Type").Length > 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_TYPE");

        if (targetSelector.IsWholeDocument)
        {
            if (!profile.AllowWholeDocumentReference || uriAttr.Length != 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_REFERENCE_URI_MISMATCH");
        }
        else
        {
            if (!profile.AllowSameDocumentIdReference || !string.Equals(uriAttr, "#" + targetId, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_REFERENCE_URI_MISMATCH");
        }

        SysXmlElement? transformsElem = null;
        SysXmlElement? digestMethodElem = null;
        SysXmlElement? digestValueElem = null;

        for (SysXmlNode? child = reference.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not SysXmlElement elem)
                continue;
            if (!string.Equals(elem.NamespaceURI, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");

            switch (elem.LocalName)
            {
                case "Transforms":
                    if (transformsElem is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_TRANSFORMS");
                    transformsElem = elem;
                    break;
                case "DigestMethod":
                    if (digestMethodElem is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_METHOD");
                    digestMethodElem = elem;
                    break;
                case "DigestValue":
                    if (digestValueElem is not null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_DIGEST_VALUE");
                    digestValueElem = elem;
                    break;
                default:
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_REFERENCE_CHILD");
            }
        }

        if (transformsElem is null || digestMethodElem is null || digestValueElem is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_REFERENCE");

        var transformElems = new List<SysXmlElement>(2);
        for (SysXmlNode? child = transformsElem.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not SysXmlElement elem)
                continue;
            if (!string.Equals(elem.NamespaceURI, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) ||
                !string.Equals(elem.LocalName, "Transform", StringComparison.Ordinal))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_TRANSFORM_CHILD");
            }
            transformElems.Add(elem);
        }

        if (transformElems.Count != 2)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");

        string t0Alg = transformElems[0].GetAttribute("Algorithm");
        string t1Alg = transformElems[1].GetAttribute("Algorithm");
        if (!profile.MatchesRequiredTransforms([t0Alg, t1Alg]))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_TRANSFORM_MISMATCH");

        EnsureNoChildElements(transformElems[0], "STX_SEC_UNEXPECTED_TRANSFORM_PARAM");
        string? referencePrefixList = ValidateExcC14nParametersAndGetPrefixList(transformElems[1]);

        string digestAlgUri = digestMethodElem.GetAttribute("Algorithm");
        if (!profile.IsDigestAlgorithmAllowed(digestAlgUri, out XmlDigestAlgorithm digestAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(digestAlg);
        EnsureNoChildElements(digestMethodElem, "STX_SEC_UNEXPECTED_DIGEST_PARAM");

        byte[] digestBytes = DecodeStrictBase64Element(digestValueElem, "STX_SEC_INVALID_DIGEST_VALUE");
        int expectedDigestLen = digestAlg switch
        {
            XmlDigestAlgorithm.Sha256 => 32,
            XmlDigestAlgorithm.Sha384 => 48,
            XmlDigestAlgorithm.Sha512 => 64,
            _ => -1,
        };
        if (digestBytes.Length != expectedDigestLen)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_INVALID_DIGEST_LENGTH");

        byte[] sigBytes = DecodeStrictBase64Element(signatureValue, "STX_SEC_INVALID_SIGNATURE_VALUE");
        if (sigBytes.Length < profile.MinimumRsaKeySizeBits / 8)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_SIGNATURE_INVALID");

        return new VerifiedSignatureStructure(sigAlg, digestAlg, referencePrefixList, digestBytes);
    }

    private static string? ValidateExcC14nParametersAndGetPrefixList(SysXmlElement parent)
    {
        SysXmlElement? inclusive = null;
        for (SysXmlNode? child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not SysXmlElement elem)
                continue;
            if (!string.Equals(elem.NamespaceURI, ExcC14nNamespace, StringComparison.Ordinal) ||
                !string.Equals(elem.LocalName, "InclusiveNamespaces", StringComparison.Ordinal))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_C14N_PARAM");
            }
            if (inclusive is not null)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_C14N_PARAM");
            EnsureNoChildElements(elem, "STX_SEC_UNEXPECTED_C14N_PARAM");
            inclusive = elem;
        }

        if (inclusive is null)
            return null;

        if (!inclusive.HasAttribute("PrefixList"))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INVALID_PREFIX_LIST");

        string prefixList = inclusive.GetAttribute("PrefixList");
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

        return tokens.Length == 0 ? null : string.Join(' ', tokens);
    }

    private static void EnsureNoChildElements(SysXmlElement element, string failureCode)
    {
        for (SysXmlNode? child = element.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is SysXmlElement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, failureCode);
        }
    }

    private static byte[] DecodeStrictBase64Element(SysXmlElement element, string failureCode)
    {
        EnsureNoChildElements(element, failureCode);
        try
        {
            return Convert.FromBase64String(element.InnerText);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, failureCode, ex);
        }
    }

    private static byte[] ExtractAuthenticatedCanonicalUtf8(
        SysXmlDocument document,
        SysXmlElement targetElement,
        SysXmlElement signatureElement,
        bool isWholeDocument,
        string? referencePrefixList,
        int maxExpandedBytes,
        out int length)
    {
        var canonicalDoc = new SysXmlDocument
        {
            PreserveWhitespace = true,
            XmlResolver = null,
        };

        if (isWholeDocument)
        {
            // Clone whole document and remove the verified enveloped signature node.
            int signatureChildIndex = GetElementChildIndex(targetElement, signatureElement);
            var cloned = (SysXmlDocument)document.CloneNode(deep: true);
            cloned.PreserveWhitespace = true;
            cloned.XmlResolver = null;
            SysXmlElement clonedSig = GetElementChildAtIndex(cloned.DocumentElement!, signatureChildIndex);
            cloned.DocumentElement!.RemoveChild(clonedSig);
            canonicalDoc = cloned;
        }
        else
        {
            // Import the verified target subtree into an isolated document with all inherited in-scope ancestor
            // namespace declarations materialized so Exc-C14N renders visibly utilized ancestor bindings identically.
            int signatureChildIndex = GetElementChildIndex(targetElement, signatureElement);
            var importedTarget = (SysXmlElement)canonicalDoc.ImportNode(targetElement, deep: true);
            SysXmlElement importedSig = GetElementChildAtIndex(importedTarget, signatureChildIndex);
            importedTarget.RemoveChild(importedSig);

            MaterializeInheritedNamespaces(targetElement, importedTarget, canonicalDoc);
            canonicalDoc.AppendChild(importedTarget);
        }

        var transform = new XmlDsigExcC14NTransform(includeComments: false);
        if (referencePrefixList is not null)
            transform.InclusiveNamespacesPrefixList = referencePrefixList;
        transform.LoadInput(canonicalDoc);

        using var outputStream = (Stream)transform.GetOutput(typeof(Stream));
        return XmlEncodingTranscoder.ReadBoundedStream(outputStream, maxExpandedBytes, out length, "STX_SEC_LIMIT_CANONICAL_BYTES");
    }

    private static void MaterializeInheritedNamespaces(
        SysXmlElement originalTarget,
        SysXmlElement importedTarget,
        SysXmlDocument targetDocument)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (SysXmlAttribute attr in importedTarget.Attributes)
        {
            if (string.Equals(attr.NamespaceURI, XmlnsNamespace, StringComparison.Ordinal))
            {
                string prefix = string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal) ? attr.LocalName : string.Empty;
                declared.Add(prefix);
            }
        }

        for (SysXmlNode? ancestor = originalTarget.ParentNode; ancestor is SysXmlElement ancestorElem; ancestor = ancestorElem.ParentNode)
        {
            foreach (SysXmlAttribute attr in ancestorElem.Attributes)
            {
                if (!string.Equals(attr.NamespaceURI, XmlnsNamespace, StringComparison.Ordinal))
                    continue;

                string prefix = string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal) ? attr.LocalName : string.Empty;
                if (!declared.Add(prefix))
                    continue;

                SysXmlAttribute nsAttr = prefix.Length == 0
                    ? targetDocument.CreateAttribute("xmlns", XmlnsNamespace)
                    : targetDocument.CreateAttribute("xmlns", prefix, XmlnsNamespace);
                nsAttr.Value = attr.Value;
                importedTarget.SetAttributeNode(nsAttr);
            }
        }
    }

    private static int GetElementChildIndex(SysXmlElement parent, SysXmlElement childTarget)
    {
        int index = 0;
        for (SysXmlNode? node = parent.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is SysXmlElement elem)
            {
                if (ReferenceEquals(elem, childTarget))
                    return index;
                index++;
            }
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_SIGNATURE_LOCATION_MISMATCH");
    }

    private static SysXmlElement GetElementChildAtIndex(SysXmlElement parent, int targetIndex)
    {
        int index = 0;
        for (SysXmlNode? node = parent.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is SysXmlElement elem)
            {
                if (index == targetIndex)
                    return elem;
                index++;
            }
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_SIGNATURE_LOCATION_MISMATCH");
    }

    private static void VerifyCanonicalDigestMatches(
        ReadOnlySpan<byte> canonicalUtf8,
        XmlDigestAlgorithm digestAlgorithm,
        ReadOnlySpan<byte> declaredDigest)
    {
        Span<byte> computed = stackalloc byte[64];
        int written = digestAlgorithm switch
        {
            XmlDigestAlgorithm.Sha256 => SHA256.HashData(canonicalUtf8, computed),
            XmlDigestAlgorithm.Sha384 => SHA384.HashData(canonicalUtf8, computed),
            XmlDigestAlgorithm.Sha512 => SHA512.HashData(canonicalUtf8, computed),
            _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG"),
        };

        if (!CryptographicOperations.FixedTimeEquals(computed[..written], declaredDigest))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_CANONICAL_DIGEST_MISMATCH");
    }

    private static KeyInfo? BuildKeyInfo(XmlSigningCredentials credentials, XmlSigningOptions options)
    {
        bool emitCert = options.IncludeKeyInfoCertificate && credentials.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(options.KeyName);
        if (!emitCert && !emitKeyName)
            return null;

        var keyInfo = new KeyInfo();
        if (emitCert)
            keyInfo.AddClause(new KeyInfoX509Data(credentials.Certificate!));
        if (emitKeyName)
            keyInfo.AddClause(new KeyInfoName(options.KeyName!));
        return keyInfo;
    }

    private static byte[] SerializeXmlDocumentPreservingEncoding(SysXmlDocument document, DetectedXmlEncoding detectedEncoding)
    {
        bool hasXmlDeclaration = document.FirstChild is XmlDeclaration;
        Encoding outputEncoding = XmlEncodingTranscoder.GetOutputEncoding(detectedEncoding);

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, new XmlWriterSettings
        {
            Encoding = outputEncoding,
            OmitXmlDeclaration = !hasXmlDeclaration,
            CloseOutput = false,
            CheckCharacters = true,
        }))
        {
            document.WriteTo(writer);
            writer.Flush();
        }
        return ms.ToArray();
    }

    private readonly record struct VerifiedSignatureStructure(
        XmlSignatureAlgorithm SignatureAlgorithm,
        XmlDigestAlgorithm DigestAlgorithm,
        string? ReferencePrefixList,
        byte[] DeclaredDigestBytes);

    /// <summary>
    /// Quarantined <see cref="SignedXml"/> adapter that enforces profile-exact ID matching, rejects duplicate IDs,
    /// and never falls back to <see cref="SignedXml.GetIdElement"/>'s unconstrained attribute lookup.
    /// </summary>
    private sealed class ProfileBoundSignedXml : SignedXml
    {
        private readonly XmlIdAttributeRule _idRule;

        [RequiresUnreferencedCode(TemporarySignedXmlAotMessage)]
        [RequiresDynamicCode(TemporarySignedXmlAotMessage)]
        internal ProfileBoundSignedXml(SysXmlDocument document, XmlIdAttributeRule idRule)
            : base(document)
        {
            _idRule = idRule;
        }

        public override SysXmlElement? GetIdElement(SysXmlDocument? document, string idValue)
        {
            if (document?.DocumentElement is null || string.IsNullOrEmpty(idValue))
                return null;

            try
            {
                XmlConvert.VerifyNCName(idValue);
            }
            catch (XmlException)
            {
                return null;
            }

            SysXmlElement? found = null;
            SysXmlNodeList allElements = document.GetElementsByTagName("*");
            for (int i = 0; i < allElements.Count; i++)
            {
                if (allElements[i] is not SysXmlElement elem)
                    continue;

                string? value = TryGetProfileId(elem, _idRule);
                if (value is null || !string.Equals(value, idValue, StringComparison.Ordinal))
                    continue;

                if (found is not null)
                    return null; // Duplicate ID fails closed.

                found = elem;
            }

            return found;
        }
    }
}
