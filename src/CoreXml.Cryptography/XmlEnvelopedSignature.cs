using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Internal;
using CoreXml.Serialization;

namespace CoreXml.Cryptography;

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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        XmlSigningOptions effectiveOptions = options ?? XmlSigningOptions.Default;
        XmlSignatureProfile profile = effectiveOptions.Profile;
        XmlSecurityLimits limits = effectiveOptions.Limits;

        ValidateSigningConfiguration(targetSelector, effectiveOptions);

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        string? originalDeclaredEncoding = null;
        using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
            ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out originalDeclaredEncoding)
            : null;
        ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

        {

            // Stage 1: Single-pass bounded preflight + target splice location (DTD prohibition, limits, ID uniqueness, already-signed check).
            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EnvelopedSign,
                RejectExistingSignature = true,
                CustomSignatureProvider = effectiveOptions.CustomSignatureProvider ?? credentials.CustomSignatureProvider,
            };
            XmlSecurityPreflightResult preflight = XmlSecurityPreflight.AnalyzeCore(
                utf8,
                targetSelector,
                signatureProfile: profile,
                encryptionProfile: null,
                limits,
                requireTargetReferenceMatch: true,
                ref extraction,
                cancellationToken);

            var targetLoc = new SigningTargetLocation(
                preflight.TargetId,
                extraction.TargetQNameUtf8!,
                extraction.IsEmptyElement,
                extraction.SpliceOffset,
                extraction.SignedInfoOrdinal);

            // Stage 2: Stream canonical UTF-8 of the target directly into IncrementalHash (zero complete-document buffer!).
            if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(profile.RequiredTransforms[1], out XmlCanonicalizationAlgorithm refC14nAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
            var refC14nOptions = new XmlCanonicalizationOptions
            {
                Algorithm = refC14nAlg,
                InclusiveNamespacePrefixes = effectiveOptions.InclusiveNamespacePrefixes,
                Limits = limits,
                TargetSelector = targetSelector,
                ExcludeEnvelopedSignature = true,
            };

            StackBuffer64<byte> digestBufStorage = default;
            Span<byte> digestBuf = digestBufStorage.AsSpan();
            string digestUri = effectiveOptions.ResolveDigestAlgorithmUri();
            string sigUri = effectiveOptions.ResolveSignatureAlgorithmUri();
            int digestLen = Utf8Canonicalizer.ComputeDigestByUri(utf8, digestUri, profile.CryptoProviders, digestBuf, refC14nOptions, cancellationToken);
            ReadOnlySpan<byte> digestBytes = digestBuf[..digestLen];

            // Stage 3: Build canonical <SignedInfo> UTF-8 bytes in its actual document ancestor context and sign directly.
            string referenceUri = targetSelector.IsWholeDocument ? string.Empty : "#" + targetLoc.TargetId!;
            byte[] signedInfoCanonical = BuildCanonicalSignedInfo(
                utf8,
                targetLoc,
                effectiveOptions,
                referenceUri,
                digestBytes,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            byte[]? signatureBytes = null;
            try
            {
                IXmlCustomSignatureProvider? customProvider = effectiveOptions.CustomSignatureProvider ?? credentials.CustomSignatureProvider;
                signatureBytes = XmlSignatureCrypto.SignByUri(
                    signedInfoCanonical,
                    sigUri,
                    credentials,
                    profile,
                    customProvider,
                    effectiveOptions.SignatureMethodParameters);

                // Stage 4: Assemble <Signature> and splice directly before target closing tag (or expand self-closing tag).
                byte[] signatureElementUtf8 = BuildSignatureElementUtf8(
                    effectiveOptions,
                    referenceUri,
                    digestBytes,
                    signatureBytes,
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
                CryptographicOperations.ZeroMemory(signedInfoCanonical);
                if (signatureBytes is not null)
                    CryptographicOperations.ZeroMemory(signatureBytes);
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();

        XmlSigningOptions effectiveOptions = options ?? XmlSigningOptions.Default;
        byte[] signed;
        using (XmlPooledBufferWriter staged = XmlEncodingTranscoder.ReadBoundedStream(source, effectiveOptions.Limits.MaxInputBytes))
        {
            cancellationToken.ThrowIfCancellationRequested();
            signed = Sign(staged.WrittenSpan, targetSelector, credentials, effectiveOptions, cancellationToken);
        }

        try
        {
            destination.Write(signed, 0, signed.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signed);
        }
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, context);
        try
        {
            return Sign(serialized, targetSelector, credentials, options, cancellationToken);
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
        XmlSigningOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, serializerOptions);
        try
        {
            return Sign(serialized, targetSelector, credentials, options, cancellationToken);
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
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        XmlVerificationOptions effectiveOptions = options ?? XmlVerificationOptions.Default;
        XmlSignatureProfile profile = effectiveOptions.Profile;
        XmlSecurityLimits limits = effectiveOptions.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmldsig", "verify-enveloped");

        VerifiedXmlSelection resultSelection;
        string resultSigAlgUri;
        XmlAlgorithmSecurityTier resultTier;
        string resultThumbprint;
        try
        {
            ValidateVerificationProfile(targetSelector, profile);

            using XmlSecurityAdmissionLease? lease = effectiveOptions.AdmissionGate?.AcquireImmediate();

            using XmlPooledBufferWriter? transcodedUtf8 = PrepareUtf8Input(xmlBytes, limits);
            ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

            // Stage 1: Single-pass bounded UTF-8 preflight + structural signature inspection (zero DOM, zero StringBuilder Base64).
            EnvelopedVerifyPlan plan = RunVerifyPreflight(utf8, targetSelector, profile, limits, effectiveOptions, cancellationToken);

            // Stage 2: Resolve untrusted STR / KeyInfo hints and evaluate caller-trusted candidate certificates.
            StrResolutionResult strResolution = ResolveStrAndIntermediates(
                utf8,
                utf8Memory: effectiveOptions.SecurityTokenReferenceResolver is not null && plan.UntrustedSignerHint.SecurityTokenReference is not null
                    ? utf8.ToArray()
                    : ReadOnlyMemory<byte>.Empty,
                plan.UntrustedSignerHint,
                limits,
                effectiveOptions);

            InlineBuffer16<(X509Certificate2 Cert, XmlTrustDecision Decision)> candInline = default;
            var trustedCandidates = new StackList<(X509Certificate2 Cert, XmlTrustDecision Decision)>(candInline, clearOnReturn: true);
            try
            {
                IReadOnlyList<X509Certificate2> candidates = CollectAndFilterCandidates(
                    trustPolicy.ResolveCandidateCertificates(strResolution.EffectiveHint),
                    in strResolution);
                if (strResolution.AdditionalCandidateHints is { Count: > 0 } extraHints)
                {
                    List<X509Certificate2> combined = [.. candidates];
                    for (int h = 0; h < extraHints.Count; h++)
                    {
                        IReadOnlyList<X509Certificate2> more = CollectAndFilterCandidates(
                            trustPolicy.ResolveCandidateCertificates(extraHints[h]),
                            in strResolution);
                        AppendDistinctCertificates(combined, more);
                    }
                    candidates = combined;
                }

                if (candidates.Count == 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_SEC_NO_TRUSTED_CANDIDATE");

                string lastTrustCode = "CXML_SEC_UNTRUSTED_SIGNER";
                for (int i = 0; i < candidates.Count; i++)
                {
                    X509Certificate2 candidate = candidates[i];
                    if (candidate is null)
                        continue;

                    var evalCtx = new XmlSignerEvaluationContext(candidate, plan.SigAlgUri, plan.BuiltInSigAlg, profile.KeyConstraints, profile.CryptoProviders)
                    {
                        UntrustedIntermediateCertificatesDer = strResolution.UntrustedIntermediatesDer,
                    };
                    XmlTrustDecision decision = trustPolicy.EvaluateSigner(evalCtx);
                    if (decision.IsTrusted && decision.Signer is not null)
                        trustedCandidates.Add((candidate, decision));
                    else
                        lastTrustCode = decision.DiagnosticCode;
                }

                if (trustedCandidates.Count == 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

                // Stage 3 & Stage 4: Canonicalize <ds:SignedInfo>, verify signature, and hash/materialize the target.
                (resultSelection, resultSigAlgUri, resultTier, resultThumbprint) = VerifySignatureAndDigest(
                    utf8,
                    targetSelector,
                    profile,
                    limits,
                    effectiveOptions,
                    in plan,
                    trustedCandidates.AsSpan(),
                    cancellationToken);
            }
            finally
            {
                trustedCandidates.Dispose();
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmldsig",
                "verify-enveloped",
                "verify",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effectiveOptions.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmldsig",
                "verify-enveloped",
                profile.Name,
                resultSigAlgUri,
                resultTier,
                resultThumbprint,
                replayKeyHashSha256: null,
                startTimestamp,
                effectiveOptions.AuditCallback);
            return resultSelection;
        }
        catch
        {
            resultSelection.Dispose();
            throw;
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
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        XmlVerificationOptions effectiveOptions = options ?? XmlVerificationOptions.Default;
        using XmlPooledBufferWriter staged = XmlEncodingTranscoder.ReadBoundedStream(source, effectiveOptions.Limits.MaxInputBytes);
        cancellationToken.ThrowIfCancellationRequested();
        return Verify(staged.WrittenSpan, targetSelector, trustPolicy, effectiveOptions, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies an enveloped XMLDSig signature over UTF-8 or UTF-16 XML bytes using an
    /// <see cref="IAsyncXmlSignerTrustPolicy"/> under the caller's profile, resource limits, and target selector.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        ReadOnlyMemory<byte> xml,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifyAsyncCore(xml, stagedUtf8: null, targetSelector, trustPolicy, options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies an enveloped XMLDSig signature over UTF-8 or UTF-16 XML bytes using an
    /// <see cref="IXmlSignerTrustPolicy"/> under the caller's profile, resource limits, and target selector.
    /// </summary>
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        ReadOnlyMemory<byte> xml,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifyAsyncCore(xml, stagedUtf8: null, targetSelector, SyncTrustPolicyAsyncAdapter.Wrap(trustPolicy), options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Reads a bounded XML stream asynchronously and verifies its enveloped XMLDSig signature using an
    /// <see cref="IAsyncXmlSignerTrustPolicy"/> under the caller's profile, limits, and target selector.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        Stream xmlStream,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlStream);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifyStreamAsyncCore(xmlStream, targetSelector, trustPolicy, options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Reads a bounded XML stream asynchronously and verifies its enveloped XMLDSig signature using an
    /// <see cref="IXmlSignerTrustPolicy"/> under the caller's profile, limits, and target selector.
    /// </summary>
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        Stream xmlStream,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xmlStream);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifyStreamAsyncCore(xmlStream, targetSelector, SyncTrustPolicyAsyncAdapter.Wrap(trustPolicy), options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies an enveloped XMLDSig signature over a possibly segmented UTF-8 or UTF-16 XML
    /// <see cref="ReadOnlySequence{T}"/> using an <see cref="IAsyncXmlSignerTrustPolicy"/>.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        ReadOnlySequence<byte> xml,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifySequenceAsyncCore(xml, targetSelector, trustPolicy, options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies an enveloped XMLDSig signature over a possibly segmented UTF-8 or UTF-16 XML
    /// <see cref="ReadOnlySequence{T}"/> using an <see cref="IXmlSignerTrustPolicy"/>.
    /// </summary>
    public static ValueTask<VerifiedXmlSelection> VerifyAsync(
        ReadOnlySequence<byte> xml,
        XmlTargetSelector targetSelector,
        IXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(trustPolicy);

        return VerifySequenceAsyncCore(xml, targetSelector, SyncTrustPolicyAsyncAdapter.Wrap(trustPolicy), options ?? XmlVerificationOptions.Default, cancellationToken);
    }

    private static async ValueTask<VerifiedXmlSelection> VerifyStreamAsyncCore(
        Stream xmlStream,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions effectiveOptions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(
            xmlStream,
            effectiveOptions.Limits.MaxInputBytes,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await VerifyAsyncCore(ReadOnlyMemory<byte>.Empty, staged, targetSelector, trustPolicy, effectiveOptions, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<VerifiedXmlSelection> VerifySequenceAsyncCore(
        ReadOnlySequence<byte> xml,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions effectiveOptions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (xml.IsSingleSegment)
            return await VerifyAsyncCore(xml.First, stagedUtf8: null, targetSelector, trustPolicy, effectiveOptions, cancellationToken).ConfigureAwait(false);
        if (xml.IsEmpty)
            return await VerifyAsyncCore(ReadOnlyMemory<byte>.Empty, stagedUtf8: null, targetSelector, trustPolicy, effectiveOptions, cancellationToken).ConfigureAwait(false);
        if (xml.Length > effectiveOptions.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        int length = (int)xml.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            xml.CopyTo(rented);
            return await VerifyAsyncCore(rented.AsMemory(0, length), stagedUtf8: null, targetSelector, trustPolicy, effectiveOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private static async ValueTask<VerifiedXmlSelection> VerifyAsyncCore(
        ReadOnlyMemory<byte> xml,
        XmlPooledBufferWriter? stagedUtf8,
        XmlTargetSelector targetSelector,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        XmlVerificationOptions effectiveOptions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        XmlSignatureProfile profile = effectiveOptions.Profile;
        XmlSecurityLimits limits = effectiveOptions.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmldsig", "verify-enveloped");

        VerifiedXmlSelection resultSelection;
        string resultSigAlgUri;
        XmlAlgorithmSecurityTier resultTier;
        string resultThumbprint;
        try
        {
            ValidateVerificationProfile(targetSelector, profile);

            using XmlSecurityAdmissionLease? lease = effectiveOptions.AdmissionGate?.AcquireImmediate();
            using XmlPooledBufferWriter? transcodedUtf8 = PrepareUtf8Input(GetInputSpan(xml, stagedUtf8), limits);

            // Stage 1: Single-pass bounded UTF-8 preflight + structural signature inspection.
            EnvelopedVerifyPlan plan = RunVerifyPreflight(
                GetUtf8Span(xml, stagedUtf8, transcodedUtf8),
                targetSelector,
                profile,
                limits,
                effectiveOptions,
                cancellationToken);

            // Stage 2: Asynchronously resolve untrusted STR / KeyInfo hints and evaluate caller-trusted candidate certificates.
            ReadOnlyMemory<byte> utf8MemoryForResolver = ReadOnlyMemory<byte>.Empty;
            if (effectiveOptions.SecurityTokenReferenceResolver is not null && plan.UntrustedSignerHint.SecurityTokenReference is not null)
            {
                utf8MemoryForResolver = (transcodedUtf8 is not null || stagedUtf8 is not null)
                    ? GetUtf8Span(xml, stagedUtf8, transcodedUtf8).ToArray()
                    : xml;
            }
            StrResolutionResult strResolution = ResolveStrAndIntermediates(
                GetUtf8Span(xml, stagedUtf8, transcodedUtf8),
                utf8MemoryForResolver,
                plan.UntrustedSignerHint,
                limits,
                effectiveOptions);

            IReadOnlyList<X509Certificate2> candidates = CollectAndFilterCandidates(
                await trustPolicy.ResolveCandidateCertificatesAsync(strResolution.EffectiveHint, cancellationToken).ConfigureAwait(false),
                in strResolution);
            if (strResolution.AdditionalCandidateHints is { Count: > 0 } extraHints)
            {
                List<X509Certificate2> combined = [.. candidates];
                for (int h = 0; h < extraHints.Count; h++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IReadOnlyList<X509Certificate2> more = CollectAndFilterCandidates(
                        await trustPolicy.ResolveCandidateCertificatesAsync(extraHints[h], cancellationToken).ConfigureAwait(false),
                        in strResolution);
                    AppendDistinctCertificates(combined, more);
                }
                candidates = combined;
            }

            if (candidates.Count == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_SEC_NO_TRUSTED_CANDIDATE");

            var trustedCandidates = new (X509Certificate2 Cert, XmlTrustDecision Decision)[candidates.Count];
            int trustedCount = 0;
            try
            {
                string lastTrustCode = "CXML_SEC_UNTRUSTED_SIGNER";
                for (int i = 0; i < candidates.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    X509Certificate2 candidate = candidates[i];
                    if (candidate is null)
                        continue;

                    var evalCtx = new XmlSignerEvaluationContext(candidate, plan.SigAlgUri, plan.BuiltInSigAlg, profile.KeyConstraints, profile.CryptoProviders)
                    {
                        UntrustedIntermediateCertificatesDer = strResolution.UntrustedIntermediatesDer,
                    };
                    XmlTrustDecision decision = await trustPolicy
                        .EvaluateSignerAsync(evalCtx, cancellationToken)
                        .ConfigureAwait(false);
                    if (decision.IsTrusted && decision.Signer is not null)
                        trustedCandidates[trustedCount++] = (candidate, decision);
                    else
                        lastTrustCode = decision.DiagnosticCode;
                }

                if (trustedCount == 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, lastTrustCode);

                // Stage 3 & Stage 4: Canonicalize <ds:SignedInfo>, verify signature, and hash/materialize the target.
                (resultSelection, resultSigAlgUri, resultTier, resultThumbprint) = VerifySignatureAndDigest(
                    GetUtf8Span(xml, stagedUtf8, transcodedUtf8),
                    targetSelector,
                    profile,
                    limits,
                    effectiveOptions,
                    in plan,
                    trustedCandidates.AsSpan(0, trustedCount),
                    cancellationToken);
            }
            finally
            {
                if (trustedCount > 0)
                    Array.Clear(trustedCandidates, 0, trustedCount);
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmldsig",
                "verify-enveloped",
                "verify",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effectiveOptions.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmldsig",
                "verify-enveloped",
                profile.Name,
                resultSigAlgUri,
                resultTier,
                resultThumbprint,
                replayKeyHashSha256: null,
                startTimestamp,
                effectiveOptions.AuditCallback);
            return resultSelection;
        }
        catch
        {
            resultSelection.Dispose();
            throw;
        }
    }

    private static ReadOnlySpan<byte> GetInputSpan(ReadOnlyMemory<byte> xml, XmlPooledBufferWriter? stagedUtf8) =>
        stagedUtf8 is not null ? stagedUtf8.WrittenSpan : xml.Span;

    private static ReadOnlySpan<byte> GetUtf8Span(ReadOnlyMemory<byte> xml, XmlPooledBufferWriter? stagedUtf8, XmlPooledBufferWriter? transcodedUtf8) =>
        transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : GetInputSpan(xml, stagedUtf8);

    private static XmlPooledBufferWriter? PrepareUtf8Input(ReadOnlySpan<byte> xmlBytes, XmlSecurityLimits limits)
    {
        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        return XmlEncodingTranscoder.IsUtf16(detectedEncoding)
            ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
            : null;
    }

    private static EnvelopedVerifyPlan RunVerifyPreflight(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        XmlVerificationOptions effectiveOptions,
        CancellationToken cancellationToken)
    {
        var extraction = new PreflightExtractionState
        {
            Mode = PreflightMode.EnvelopedVerify,
            CustomSignatureProvider = effectiveOptions.CustomSignatureProvider,
            AllowExternalStrReference = effectiveOptions.SecurityTokenReferenceResolver is not null,
        };
        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.AnalyzeCore(
            utf8,
            targetSelector,
            signatureProfile: profile,
            encryptionProfile: null,
            limits,
            requireTargetReferenceMatch: true,
            ref extraction,
            cancellationToken);

        string sigAlgUri = extraction.SignatureMethodUri ?? XmlSecurityAlgorithmUris.GetUri(extraction.SignatureAlgorithm);
        string digAlgUri = extraction.DigestMethodUri ?? XmlSecurityAlgorithmUris.GetUri(extraction.DigestAlgorithm);
        XmlSignatureAlgorithm? builtInSigAlg = XmlSecurityAlgorithmUris.TryParseSignatureAlgorithm(sigAlgUri, out XmlSignatureAlgorithm parsedBuiltIn)
            ? parsedBuiltIn
            : null;

        return new EnvelopedVerifyPlan(
            preflight.UntrustedSignerHint,
            preflight.TargetId,
            sigAlgUri,
            digAlgUri,
            builtInSigAlg,
            extraction.C14nAlgorithm,
            extraction.RefC14nAlgorithm,
            extraction.SignedInfoPrefixList ?? [],
            extraction.RefPrefixList ?? [],
            extraction.SignedInfoOrdinal,
            extraction.SignatureValueBytes!,
            extraction.DeclaredDigestBytes!,
            extraction.SignatureMethodParameters,
            extraction.TargetLocalName!,
            extraction.TargetNamespaceUri!);
    }

    private static (VerifiedXmlSelection Selection, string SigAlgUri, XmlAlgorithmSecurityTier Tier, string Thumbprint) VerifySignatureAndDigest(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector targetSelector,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        XmlVerificationOptions effectiveOptions,
        in EnvelopedVerifyPlan plan,
        ReadOnlySpan<(X509Certificate2 Cert, XmlTrustDecision Decision)> trustedCandidates,
        CancellationToken cancellationToken)
    {
        // Stage 3: Canonicalize <ds:SignedInfo> with its inherited ancestor namespace context and verify signature directly.
        var signedInfoC14nOptions = new XmlCanonicalizationOptions
        {
            Algorithm = plan.C14nAlgorithm,
            InclusiveNamespacePrefixes = plan.SignedInfoPrefixList,
            Limits = limits,
        };

        var signedInfoWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        XmlVerifiedSigner? verifiedSigner = null;
        X509Certificate2? verifiedCert = null;
        try
        {
            _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                utf8,
                plan.SignedInfoOrdinal,
                signedInfoWriter,
                signedInfoC14nOptions,
                cancellationToken);

            ReadOnlySpan<byte> canonicalSignedInfo = signedInfoWriter.WrittenSpan;
            ReadOnlySpan<byte> sigValueBytes = plan.SignatureValueBytes;

            int verificationAttempts = 0;
            for (int i = 0; i < trustedCandidates.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (X509Certificate2 cert, XmlTrustDecision decision) = trustedCandidates[i];
                if (!XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(cert, plan.BuiltInSigAlg))
                    continue;
                if (verificationAttempts >= limits.MaxCandidateVerificationAttempts)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_CANDIDATE_KEY_LIMIT");
                verificationAttempts++;
                if (XmlSignatureCrypto.VerifyByUri(
                    canonicalSignedInfo,
                    sigValueBytes,
                    plan.SigAlgUri,
                    cert,
                    profile,
                    effectiveOptions.CustomSignatureProvider,
                    plan.SignatureMethodParameters))
                {
                    verifiedSigner = decision.Signer!;
                    verifiedCert = cert;
                    break;
                }
            }
        }
        finally
        {
            signedInfoWriter.Dispose();
        }

        if (verifiedSigner is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGNATURE_INVALID");

        // Stage 4: Single-pass streaming canonicalization + IncrementalHash digest verification of the target.
        // Simultaneously computes the SHA-256/384/512 digest AND materializes the exact authenticated UTF-8 bytes.
        var targetC14nOptions = new XmlCanonicalizationOptions
        {
            Algorithm = plan.RefC14nAlgorithm,
            InclusiveNamespacePrefixes = plan.RefPrefixList,
            Limits = limits,
            TargetSelector = targetSelector,
            ExcludeEnvelopedSignature = true,
        };

        int initialCap = Math.Min(Math.Max(utf8.Length, 512), limits.MaxExpandedCanonicalBytes);
        var canonicalTargetWriter = new XmlPooledBufferWriter(initialCap, zeroBuffersOnDispose: true);
        try
        {
            StackBuffer64<byte> computedDigestStorage = default;
            Span<byte> computedDigest = computedDigestStorage.AsSpan();
            int digestLen = Utf8Canonicalizer.CanonicalizeAndHashByUri(
                utf8,
                plan.DigAlgUri,
                profile.CryptoProviders,
                computedDigest,
                canonicalTargetWriter,
                targetC14nOptions,
                cancellationToken);

            if (!CryptographicOperations.FixedTimeEquals(computedDigest[..digestLen], plan.DeclaredDigestBytes))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_CANONICAL_DIGEST_MISMATCH");

            var targetName = new XmlExpandedName(plan.TargetLocalName, plan.TargetNamespaceUri);
            string unsignedScope = targetSelector.IsWholeDocument
                ? GetWholeDocumentUnsignedScope(plan.RefC14nAlgorithm)
                : SubtreeUnsignedScope;
            int? verifiedRsaBits = null;
            using (RSA? verifiedRsa = XmlSignatureCrypto.TryExtractRsaPublicKey(verifiedCert!, out _))
            {
                if (verifiedRsa is not null)
                    verifiedRsaBits = verifiedRsa.KeySize;
            }
            XmlAlgorithmSecurityTier tier = profile.CryptoProviders.TryGetDescriptor(plan.SigAlgUri, out XmlAlgorithmUri desc)
                ? desc.SecurityTier
                : XmlSecurityAlgorithmUris.GetSecurityTier(plan.SigAlgUri, verifiedRsaBits);

            VerifiedXmlSelection selection = VerifiedXmlSelection.CreateFromSlice(
                canonicalTargetWriter.WrittenSpan,
                profile.Name,
                targetName,
                targetSelector.IsWholeDocument ? null : plan.TargetId,
                verifiedSigner,
                unsignedScope,
                plan.SigAlgUri,
                plan.DigAlgUri,
                tier);
            return (selection, plan.SigAlgUri, tier, verifiedSigner.ThumbprintSha256);
        }
        finally
        {
            canonicalTargetWriter.Dispose();
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct EnvelopedVerifyPlan(
        XmlSignerHint UntrustedSignerHint,
        string? TargetId,
        string SigAlgUri,
        string DigAlgUri,
        XmlSignatureAlgorithm? BuiltInSigAlg,
        XmlCanonicalizationAlgorithm C14nAlgorithm,
        XmlCanonicalizationAlgorithm RefC14nAlgorithm,
        string[] SignedInfoPrefixList,
        string[] RefPrefixList,
        int SignedInfoOrdinal,
        byte[] SignatureValueBytes,
        byte[] DeclaredDigestBytes,
        XmlSignatureMethodParameters? SignatureMethodParameters,
        string TargetLocalName,
        string TargetNamespaceUri);

    private static void ValidateSigningConfiguration(XmlTargetSelector targetSelector, XmlSigningOptions options)
    {
        XmlSignatureProfile profile = options.Profile;
        ValidateVerificationProfile(targetSelector, profile);

        if (targetSelector.IsWholeDocument && !profile.AllowWholeDocumentReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_WHOLE_DOC_REF_DISALLOWED");
        if (!targetSelector.IsWholeDocument && !profile.AllowSameDocumentIdReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_REF_DISALLOWED");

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
        if (!profile.IsCanonicalizationAlgorithmAllowed(c14nUri, out _))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
        }

        if (options.SignatureId is not null)
            XmlExpectedReference.ValidateNcNameId(options.SignatureId, nameof(options));
        if (options.SignatureValueId is not null)
            XmlExpectedReference.ValidateNcNameId(options.SignatureValueId, nameof(options));

        if (options.InclusiveNamespacePrefixes.Count > 0 &&
            !XmlSecurityAlgorithmUris.IsExclusiveTransform(profile.RequiredTransforms[1]))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCLUSIVE_PREFIXES_FOR_INCLUSIVE_C14N");
        }

        if (options.AdditionalKeyInfoCertificates is { Count: > 0 } additionalCerts)
        {
            for (int i = 0; i < additionalCerts.Count; i++)
            {
                if (additionalCerts[i] is null)
                    throw new ArgumentException("AdditionalKeyInfoCertificates cannot contain null entries.", nameof(options));
            }
        }
    }

    private static List<ReadOnlyMemory<byte>>? CollectKeyInfoCertificatesDer(
        X509Certificate2? leafCertificate,
        IReadOnlyList<X509Certificate2>? additionalCertificates,
        XmlSecurityLimits limits)
    {
        if (leafCertificate is null)
            return null;

        int maxCerts = limits.MaxKeyInfoCertificates;
        List<ReadOnlyMemory<byte>> emitted = [with(1 + (additionalCertificates?.Count ?? 0)), leafCertificate.RawDataMemory];

        if (additionalCertificates is { Count: > 0 })
        {
            for (int i = 0; i < additionalCertificates.Count; i++)
            {
                X509Certificate2 extra = additionalCertificates[i]
                    ?? throw new ArgumentException("AdditionalKeyInfoCertificates cannot contain null entries.", nameof(additionalCertificates));
                ReadOnlyMemory<byte> extraDer = extra.RawDataMemory;
                if (ContainsExactDer(emitted, extraDer.Span))
                    continue;
                if (emitted.Count >= maxCerts)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");
                emitted.Add(extraDer);
            }
        }

        return emitted;
    }

    private static bool ContainsExactDer(List<ReadOnlyMemory<byte>> list, ReadOnlySpan<byte> candidate)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Span.SequenceEqual(candidate))
                return true;
        }
        return false;
    }

    private static StrResolutionResult ResolveStrAndIntermediates(
        ReadOnlySpan<byte> utf8,
        ReadOnlyMemory<byte> utf8Memory,
        XmlSignerHint rawHint,
        XmlSecurityLimits limits,
        XmlVerificationOptions effectiveOptions)
    {
        ReadOnlyMemory<byte>[] intermediates = ExtractUntrustedIntermediates(rawHint);
        if (rawHint.SecurityTokenReference is not { } str || !rawHint.RawCertificateDer.IsEmpty)
        {
            return new StrResolutionResult(rawHint, intermediates, [], ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
        }

        // 1. Custom opt-in STR resolver (still strictly untrusted candidates).
        if (effectiveOptions.SecurityTokenReferenceResolver is { } resolver)
        {
            IReadOnlyList<ReadOnlyMemory<byte>> resolved = resolver.ResolveCertificates(str, utf8Memory, limits);
            if (resolved is { Count: > 0 })
            {
                if (resolved.Count > limits.MaxKeyInfoCertificates)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");

                var valid = new List<ReadOnlyMemory<byte>>(resolved.Count);
                for (int i = 0; i < resolved.Count; i++)
                {
                    if (!resolved[i].IsEmpty)
                        valid.Add(resolved[i]);
                }

                if (valid.Count > 0)
                {
                    IReadOnlyList<ReadOnlyMemory<byte>> effectiveIntermediates =
                        intermediates.Length > 0
                            ? intermediates
                            : (valid.Count > 1 ? SliceFrom(valid, 1) : []);
                    var primaryHint = new XmlSignerHint(valid[0], rawHint.KeyName, valid, str);
                    List<XmlSignerHint>? extraHints = null;
                    if (valid.Count > 1)
                    {
                        extraHints = [with(valid.Count - 1)];
                        for (int i = 1; i < valid.Count; i++)
                            extraHints.Add(new XmlSignerHint(valid[i], rawHint.KeyName, null, str));
                    }
                    return new StrResolutionResult(
                        primaryHint,
                        effectiveIntermediates,
                        extraHints ?? [],
                        ReadOnlyMemory<byte>.Empty,
                        ReadOnlyMemory<byte>.Empty);
                }
            }
        }

        // 2. <wsse:Reference URI="..."/> (same-document #id -> wsse:BinarySecurityToken)
        if (!string.IsNullOrEmpty(str.ReferenceUri))
        {
            if (!WsseSecurityTokenReferenceHelper.IsSameDocumentFragmentUri(str.ReferenceUri, out _))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");
            if (!effectiveOptions.ResolveSameDocumentWsseBinarySecurityTokens)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_RESOLUTION_DISABLED");
            if (!string.IsNullOrEmpty(str.ReferenceValueType) &&
                !WsseSecurityTokenReferenceHelper.IsX509v3ValueType(str.ReferenceValueType))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_VALUE_TYPE");
            }

            byte[]? bstDer = WsseSecurityTokenReferenceHelper.ResolveSameDocumentBinarySecurityTokenDer(utf8, str.ReferenceUri, limits);
            if (bstDer is null || bstDer.Length == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_STR_TOKEN_NOT_FOUND");

            var bstHint = new XmlSignerHint(bstDer, rawHint.KeyName, [bstDer], str);
            return new StrResolutionResult(bstHint, intermediates, [], ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
        }

        // 3. <wsse:Embedded> token certificate
        if (str.HasEmbeddedToken && !str.EmbeddedCertificateDer.IsEmpty)
        {
            var embeddedHint = new XmlSignerHint(str.EmbeddedCertificateDer, rawHint.KeyName, [str.EmbeddedCertificateDer], str);
            return new StrResolutionResult(embeddedHint, intermediates, [], ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
        }

        // 4. Nested <ds:X509Data> directly inside <wsse:SecurityTokenReference>
        if (str.NestedX509CertificatesDer.Count > 0)
        {
            IReadOnlyList<ReadOnlyMemory<byte>> nestedChain = str.NestedX509CertificatesDer;
            IReadOnlyList<ReadOnlyMemory<byte>> nestedIntermediates =
                intermediates.Length > 0 ? intermediates : (nestedChain.Count > 1 ? SliceFrom(nestedChain, 1) : []);
            var nestedHint = new XmlSignerHint(nestedChain[0], rawHint.KeyName, nestedChain, str);
            return new StrResolutionResult(nestedHint, nestedIntermediates, [], ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
        }

        // 5. <wsse:KeyIdentifier> (SKI constant-time match, or opt-in ThumbprintSHA1 key-lookup hint ONLY)
        if (!string.IsNullOrEmpty(str.KeyIdentifierValueType) || !str.KeyIdentifierBytes.IsEmpty)
        {
            if (WsseSecurityTokenReferenceHelper.IsSkiValueType(str.KeyIdentifierValueType))
            {
                if (str.KeyIdentifierBytes.IsEmpty)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_IDENTIFIER");
                var skiHint = new XmlSignerHint(ReadOnlyMemory<byte>.Empty, rawHint.KeyName);
                return new StrResolutionResult(skiHint, intermediates, [], str.KeyIdentifierBytes, ReadOnlyMemory<byte>.Empty);
            }

            if (WsseSecurityTokenReferenceHelper.IsThumbprintSha1ValueType(str.KeyIdentifierValueType))
            {
                if (!effectiveOptions.AllowWsseThumbprintSha1KeyHint)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_THUMBPRINT_SHA1_DISABLED");
                if (str.KeyIdentifierBytes.Length != 20)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_IDENTIFIER");
                var thumbHint = new XmlSignerHint(ReadOnlyMemory<byte>.Empty, rawHint.KeyName);
                return new StrResolutionResult(thumbHint, intermediates, [], ReadOnlyMemory<byte>.Empty, str.KeyIdentifierBytes);
            }

            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_RESOLUTION_DISABLED");
        }

        // Empty <wsse:SecurityTokenReference/> without any other key hint must fail closed.
        throw XmlSecurityException.Create(XmlSecurityFailureKind.UntrustedSigner, "CXML_SEC_NO_TRUSTED_CANDIDATE");
    }

    private static ReadOnlyMemory<byte>[] ExtractUntrustedIntermediates(XmlSignerHint rawHint)
    {
        if (rawHint.CertificateChainDer.Count > 1)
            return SliceFrom(rawHint.CertificateChainDer, 1);
        if (rawHint.SecurityTokenReference?.NestedX509CertificatesDer is { Count: > 1 } nested)
            return SliceFrom(nested, 1);
        return [];
    }

    private static ReadOnlyMemory<byte>[] SliceFrom(IReadOnlyList<ReadOnlyMemory<byte>> source, int startIndex)
    {
        int count = source.Count - startIndex;
        if (count <= 0)
            return [];
        var result = new ReadOnlyMemory<byte>[count];
        for (int i = 0; i < count; i++)
            result[i] = source[startIndex + i];
        return result;
    }

    private static IReadOnlyList<X509Certificate2> CollectAndFilterCandidates(
        IReadOnlyList<X509Certificate2>? candidates,
        in StrResolutionResult strResolution)
    {
        if (candidates is null || candidates.Count == 0)
            return [];

        bool filterSki = !strResolution.RequiredSkiMatch.IsEmpty;
        bool filterThumb = !strResolution.RequiredThumbprintSha1Match.IsEmpty;
        if (!filterSki && !filterThumb)
            return candidates;

        var matched = new List<X509Certificate2>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2 candidate = candidates[i];
            if (candidate is null)
                continue;
            if (filterSki && !XmlKeyInfoMatcher.MatchesSubjectKeyIdentifier(candidate, strResolution.RequiredSkiMatch.Span))
                continue;
            if (filterThumb && !XmlKeyInfoMatcher.MatchesSha1Thumbprint(candidate, strResolution.RequiredThumbprintSha1Match.Span))
                continue;
            matched.Add(candidate);
        }
        return matched;
    }

    private static void AppendDistinctCertificates(List<X509Certificate2> target, IReadOnlyList<X509Certificate2> additions)
    {
        for (int i = 0; i < additions.Count; i++)
        {
            X509Certificate2 candidate = additions[i];
            if (candidate is null)
                continue;

            bool exists = false;
            ReadOnlySpan<byte> candDer = candidate.RawDataMemory.Span;
            for (int j = 0; j < target.Count; j++)
            {
                if (target[j] is not null &&
                    (ReferenceEquals(target[j], candidate) ||
                     CryptographicOperations.FixedTimeEquals(target[j].RawDataMemory.Span, candDer)))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
                target.Add(candidate);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct StrResolutionResult(
        XmlSignerHint EffectiveHint,
        IReadOnlyList<ReadOnlyMemory<byte>> UntrustedIntermediatesDer,
        IReadOnlyList<XmlSignerHint> AdditionalCandidateHints,
        ReadOnlyMemory<byte> RequiredSkiMatch,
        ReadOnlyMemory<byte> RequiredThumbprintSha1Match);

    private static void ValidateVerificationProfile(XmlTargetSelector targetSelector, XmlSignatureProfile profile)
    {
        if (!targetSelector.IsWholeDocument && targetSelector.IdAttributeRule is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_REQUIRED");
        if (targetSelector.IdAttributeRule is not null && !profile.IsIdAttributeRuleAllowed(targetSelector.IdAttributeRule))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");

        if (profile.AllowMultipleReferences)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_REFERENCES_UNSUPPORTED");

        if (profile.RequiredTransforms.Count != 2 ||
            profile.RequiredTransforms[0] != XmlTransformAlgorithm.EnvelopedSignature ||
            !XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(profile.RequiredTransforms[1], out _))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNSUPPORTED_TRANSFORM_PROFILE");
        }
    }

    private static string GetWholeDocumentUnsignedScope(XmlCanonicalizationAlgorithm algorithm) => algorithm switch
    {
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments =>
            "None (whole document root covered; XML declaration and comments excluded by Exclusive C14N without comments)",
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments =>
            "None (whole document root and comments covered; XML declaration excluded by Exclusive C14N with comments)",
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments =>
            "None (whole document root covered; XML declaration and comments excluded by Inclusive C14N 1.0 without comments)",
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments =>
            "None (whole document root and comments covered; XML declaration excluded by Inclusive C14N 1.0 with comments)",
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
        ReadOnlySpan<byte> digestBytes,
        CancellationToken cancellationToken)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string refC14nTransformUri = XmlSecurityAlgorithmUris.GetUri(options.Profile.RequiredTransforms[1]);
        string sigUri = options.ResolveSignatureAlgorithmUri();
        string digestUri = options.ResolveDigestAlgorithmUri();
        string? prefixList = options.InclusiveNamespacePrefixes.Count > 0
            ? string.Join(' ', options.InclusiveNamespacePrefixes)
            : null;

        if (XmlSecurityAlgorithmUris.IsExclusive(options.CanonicalizationAlgorithm))
        {
            using var rawSink = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
            using (var writer = new Utf8XmlWriter(rawSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
            {
                WriteSignedInfoElement(writer, includeXmlns: true, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBytes, options.SignatureMethodParameters);
                writer.Complete();
            }

            return Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                rawSink.WrittenSpan,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                },
                cancellationToken);
        }

        // Inclusive C14N 1.0 / 1.1 inherits ancestor xmlns:* and xml:* (lang/space/base fixup) from the enclosing document.
        // Splice a provisional <Signature><SignedInfo>...</SignedInfo></Signature> into the host document and canonicalize in place.
        using var provisionalSig = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(provisionalSig, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
        {
            writer.StartElement("Signature");
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteSignedInfoElement(writer, includeXmlns: false, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBytes, options.SignatureMethodParameters);
            writer.EndElement();
            writer.Complete();
        }

        byte[] provisionalDoc = SpliceSignatureIntoUtf8(hostUtf8, targetLoc, provisionalSig.WrittenSpan);
        try
        {
            using var canonicalWriter = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
            _ = Utf8Canonicalizer.CanonicalizeElementByOrdinal(
                provisionalDoc,
                targetLoc.SignedInfoOrdinal,
                canonicalWriter,
                new XmlCanonicalizationOptions
                {
                    Algorithm = options.CanonicalizationAlgorithm,
                    Limits = options.Limits,
                },
                cancellationToken);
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
        ReadOnlySpan<byte> digestBytes,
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
        writer.Base64Value(digestBytes);
        writer.EndElement();
        writer.EndElement();
        writer.EndElement();
    }

    private static byte[] BuildSignatureElementUtf8(
        XmlSigningOptions options,
        string referenceUri,
        ReadOnlySpan<byte> digestBytes,
        ReadOnlySpan<byte> signatureBytes,
        XmlSigningCredentials credentials)
    {
        string c14nUri = XmlSecurityAlgorithmUris.GetUri(options.CanonicalizationAlgorithm);
        string refC14nTransformUri = XmlSecurityAlgorithmUris.GetUri(options.Profile.RequiredTransforms[1]);
        string sigUri = options.ResolveSignatureAlgorithmUri();
        string digestUri = options.ResolveDigestAlgorithmUri();
        string? prefixList = options.InclusiveNamespacePrefixes.Count > 0
            ? string.Join(' ', options.InclusiveNamespacePrefixes)
            : null;

        bool emitCert = options.IncludeKeyInfoCertificate && credentials.Certificate is not null;
        List<ReadOnlyMemory<byte>>? keyInfoCertsDer = emitCert
            ? CollectKeyInfoCertificatesDer(credentials.Certificate, options.AdditionalKeyInfoCertificates, options.Limits)
            : null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(options.KeyName);
        if (emitKeyName && !XmlName.IsValidXmlChars(options.KeyName))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_NAME");
        }

        using var sink = new XmlPooledBufferWriter(2048, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: Math.Max(1024 * 1024, options.Limits.MaxInputBytes), namespaceMode: true))
        {
            writer.StartElement("Signature");
            writer.Attribute("xmlns", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            if (options.SignatureId is not null)
                writer.Attribute("Id", options.SignatureId);
            WriteSignedInfoElement(writer, includeXmlns: false, c14nUri, refC14nTransformUri, sigUri, digestUri, referenceUri, prefixList, digestBytes, options.SignatureMethodParameters);
            writer.StartElement("SignatureValue");
            if (options.SignatureValueId is not null)
                writer.Attribute("Id", options.SignatureValueId);
            writer.Base64Value(signatureBytes);
            writer.EndElement();

            if (keyInfoCertsDer is { Count: > 0 } || emitKeyName)
            {
                writer.StartElement("KeyInfo");
                if (keyInfoCertsDer is { Count: > 0 })
                {
                    writer.StartElement("X509Data");
                    for (int i = 0; i < keyInfoCertsDer.Count; i++)
                    {
                        writer.StartElement("X509Certificate");
                        writer.Base64Value(keyInfoCertsDer[i].Span);
                        writer.EndElement();
                    }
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

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SigningTargetLocation(
        string? TargetId,
        byte[] QualifiedNameUtf8,
        bool IsEmptyElement,
        int SpliceOffset,
        int SignedInfoOrdinal);
}
