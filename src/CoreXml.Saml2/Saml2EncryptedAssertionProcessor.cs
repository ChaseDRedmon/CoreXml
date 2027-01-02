using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

/// <summary>
/// Encrypts and decrypt-then-verifies SAML 2.0 <c>saml:EncryptedAssertion</c> elements using
/// authenticated XML Encryption 1.1 (<c>AES-128/256-GCM</c> + <c>RSA-OAEP-SHA256</c> or <c>ECDH-ES+HKDF+AES-KW</c>)
/// and <see cref="VerifiedXmlSelection"/>.
/// Never parses or exposes unverified bytes; rejects AES-CBC and unauthenticated ciphertexts fail-closed.
/// </summary>
public static class Saml2EncryptedAssertionProcessor
{
    private static readonly XmlTargetSelector EncryptedAssertionDataSelector =
        XmlTargetSelector.ForElement(
            Saml2Constants.EncryptedDataElement,
            [Saml2Constants.ResponseElement, Saml2Constants.EncryptedAssertionElement]);

    /// <summary>
    /// Encrypts a signed <c>saml:Assertion</c> element into a <c>saml:EncryptedAssertion</c> XML element
    /// using <see cref="XmlEncryption"/> (<c>AES-128/256-GCM</c>).
    /// </summary>
    public static byte[] EncryptAssertion(
        ReadOnlySpan<byte> signedAssertionXml,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null,
        Saml2Limits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        using var buffer = new XmlPooledBufferWriter(signedAssertionXml.Length + 512);
        EncryptAssertion(buffer, signedAssertionXml, recipient, options, limits, cancellationToken);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Encrypts a signed <c>saml:Assertion</c> element into a <c>saml:EncryptedAssertion</c> XML element
    /// using <see cref="XmlEncryption"/> (<c>AES-128/256-GCM</c>) and writes the UTF-8 XML directly into <paramref name="destination"/>.
    /// </summary>
    public static void EncryptAssertion(
        IBufferWriter<byte> destination,
        ReadOnlySpan<byte> signedAssertionXml,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null,
        Saml2Limits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(recipient);
        cancellationToken.ThrowIfCancellationRequested();
        Saml2Limits effectiveLimits = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(signedAssertionXml, effectiveLimits);

        XmlEncryptionOptions effectiveOptions = options ?? XmlEncryptionOptions.Default;
        byte[] encryptedDataElement;
        try
        {
            encryptedDataElement = XmlEncryption.Encrypt(
                signedAssertionXml,
                XmlTargetSelector.ForElement(Saml2Constants.AssertionElement),
                XmlEncryptionMode.Element,
                recipient,
                effectiveOptions,
                cancellationToken: cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }

        try
        {
            using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effectiveLimits));
            writer.StartElement("saml:EncryptedAssertion");
            writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
            writer.WriteRawUtf8(encryptedDataElement);
            writer.EndElement();
            writer.Complete();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encryptedDataElement);
        }
    }

    /// <summary>Wraps a <c>saml:EncryptedAssertion</c> inside a <c>samlp:Response</c> envelope.</summary>
    public static byte[] WrapEncryptedAssertionInResponse(
        string responseId,
        DateTimeOffset issueInstant,
        Saml2Issuer issuer,
        Saml2Status status,
        ReadOnlySpan<byte> encryptedAssertionXml,
        string? destination = null,
        string? inResponseTo = null,
        Saml2Limits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(responseId);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(status);
        using var buffer = new XmlPooledBufferWriter(encryptedAssertionXml.Length + 512);
        WrapEncryptedAssertionInResponse(buffer, responseId, issueInstant, issuer, status, encryptedAssertionXml, destination, inResponseTo, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Wraps a <c>saml:EncryptedAssertion</c> inside a <c>samlp:Response</c> envelope and writes the UTF-8 XML directly into <paramref name="output"/>.</summary>
    public static void WrapEncryptedAssertionInResponse(
        IBufferWriter<byte> output,
        string responseId,
        DateTimeOffset issueInstant,
        Saml2Issuer issuer,
        Saml2Status status,
        ReadOnlySpan<byte> encryptedAssertionXml,
        string? destination = null,
        string? inResponseTo = null,
        Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentException.ThrowIfNullOrWhiteSpace(responseId);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(status);
        Saml2Limits effective = limits ?? Saml2Limits.Default;

        using var writer = new Utf8XmlWriter(output, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("samlp:Response");
        writer.Attribute("xmlns:samlp", Saml2Constants.ProtocolNamespace);
        writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", responseId);
        writer.Attribute("Version", "2.0");
        writer.Attribute("IssueInstant", Saml2ProtocolSerializer.FormatInstant(issueInstant));
        if (destination is not null)
            writer.Attribute("Destination", destination);
        if (inResponseTo is not null)
            writer.Attribute("InResponseTo", inResponseTo);

        writer.StartElement("saml:Issuer");
        if (issuer.Format is not null)
            writer.Attribute("Format", issuer.Format);
        writer.Text(issuer.Value);
        writer.EndElement();

        writer.StartElement("samlp:Status");
        writer.StartElement("samlp:StatusCode");
        writer.Attribute("Value", status.StatusCode.Value);
        writer.EndElement();
        if (status.StatusMessage is not null)
        {
            writer.StartElement("samlp:StatusMessage");
            writer.Text(status.StatusMessage);
            writer.EndElement();
        }
        writer.EndElement();

        writer.WriteRawUtf8(encryptedAssertionXml);
        writer.EndElement();
        writer.Complete();
    }

    /// <summary>
    /// Decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using RSA-OAEP-SHA256 + AES-GCM,
    /// then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static Saml2VerifiedAssertion DecryptAndVerifyAssertion(
        ReadOnlySpan<byte> responseXml,
        IXmlDecryptionKeyResolver decryptionKeyResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decryptionKeyResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmRsaOaepSha256V1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml, decryptionKeyResolver, effectiveDecrypt, effectiveVerify, DecryptWithRsa, cancellationToken);
        return VerifyDecryptedAssertion(decrypted, trustPolicy, effectiveVerify);
    }

    /// <summary>
    /// Decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using ECDH-ES + HKDF-SHA256 + AES-KW + AES-GCM,
    /// then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static Saml2VerifiedAssertion DecryptAndVerifyAssertion(
        ReadOnlySpan<byte> responseXml,
        IXmlKeyAgreementDecryptionKeyResolver keyAgreementKeyResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyAgreementKeyResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmEcdhEsHkdfV1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml, keyAgreementKeyResolver, effectiveDecrypt, effectiveVerify, DecryptWithEcdh, cancellationToken);
        return VerifyDecryptedAssertion(decrypted, trustPolicy, effectiveVerify);
    }

    /// <summary>
    /// Decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using an algorithm-agnostic <see cref="IXmlKeyMaterialResolver"/>
    /// (for example, post-quantum <c>ML-KEM-768/1024</c>), then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static Saml2VerifiedAssertion DecryptAndVerifyAssertion(
        ReadOnlySpan<byte> responseXml,
        IXmlKeyMaterialResolver keyMaterialResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyMaterialResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmRsaOaepStrictClassicalV1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml, keyMaterialResolver, effectiveDecrypt, effectiveVerify, DecryptWithKeyMaterial, cancellationToken);
        return VerifyDecryptedAssertion(decrypted, trustPolicy, effectiveVerify);
    }

    private static XmlDecryptionOptions ResolveDecryptionOptions(
        XmlDecryptionOptions? decryptionOptions,
        XmlEncryptionProfile defaultProfile,
        Saml2VerificationOptions effectiveVerify)
    {
        if (decryptionOptions is null)
        {
            return new XmlDecryptionOptions
            {
                Profile = defaultProfile,
                Limits = effectiveVerify.Limits.ToXmlSecurityLimits(),
                AuditCallback = effectiveVerify.AuditCallback,
            };
        }

        if (decryptionOptions.AuditCallback is null && effectiveVerify.AuditCallback is not null)
        {
            return new XmlDecryptionOptions
            {
                Profile = decryptionOptions.Profile,
                Limits = decryptionOptions.Limits,
                AdmissionGate = decryptionOptions.AdmissionGate,
                KeyAgreementProvider = decryptionOptions.KeyAgreementProvider,
                AuditCallback = effectiveVerify.AuditCallback,
            };
        }

        return decryptionOptions;
    }

    private delegate DecryptedXmlResult SpanDecryptDelegate<TResolver>(
        ReadOnlySpan<byte> responseXml,
        TResolver resolver,
        XmlDecryptionOptions options,
        CancellationToken cancellationToken);

    private static DecryptedXmlResult DecryptAndValidateStructure<TResolver>(
        ReadOnlySpan<byte> responseXml,
        TResolver resolver,
        XmlDecryptionOptions effectiveDecrypt,
        Saml2VerificationOptions effectiveVerify,
        SpanDecryptDelegate<TResolver> decrypt,
        CancellationToken cancellationToken)
    {
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("decrypt-assertion");
        DecryptedXmlResult decrypted;
        try
        {
            ValidateEncryptedResponseStructure(responseXml, effectiveVerify.Limits);
            decrypted = decrypt(responseXml, resolver, effectiveDecrypt, cancellationToken);
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "decrypt-assertion", ex, startTs, effectiveVerify);
            throw;
        }

        try
        {
            Saml2Telemetry.RecordSuccess(
                activity,
                "decrypt-assertion",
                decrypted.ProfileName,
                decrypted.ContentEncryptionAlgorithmUri,
                decrypted.SecurityTier,
                signerThumbprintSha256: null,
                replayKeyHashSha256: null,
                startTs,
                effectiveVerify);
            return decrypted;
        }
        catch
        {
            decrypted.Dispose();
            throw;
        }
    }

    private static void ValidateEncryptedResponseStructure(ReadOnlySpan<byte> responseXml, Saml2Limits limits)
    {
        Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(responseXml, limits);
        if (!string.Equals(wire.RootNamespaceUri, Saml2Constants.ProtocolNamespace, StringComparison.Ordinal) ||
            !string.Equals(wire.RootLocalName, "Response", StringComparison.Ordinal))
        {
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
        }
        if (wire.AnyCipherReference)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_CIPHER_REFERENCE_FORBIDDEN");
        if (wire.TotalAssertionCount != 0 || wire.DirectEncryptedAssertionCount != 1 || wire.TotalEncryptedAssertionCount != 1)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_XSW_DETECTED");
        if (!wire.DirectEncryptedAssertionHasSingleEncryptedData)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_ENCRYPTED_ASSERTION");
    }

    private static DecryptedXmlResult DecryptWithRsa(
        ReadOnlySpan<byte> responseXml,
        IXmlDecryptionKeyResolver resolver,
        XmlDecryptionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return XmlEncryption.Decrypt(responseXml, EncryptedAssertionDataSelector, resolver, options, cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    private static DecryptedXmlResult DecryptWithEcdh(
        ReadOnlySpan<byte> responseXml,
        IXmlKeyAgreementDecryptionKeyResolver resolver,
        XmlDecryptionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return XmlEncryption.Decrypt(responseXml, EncryptedAssertionDataSelector, resolver, options, cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    private static DecryptedXmlResult DecryptWithKeyMaterial(
        ReadOnlySpan<byte> responseXml,
        IXmlKeyMaterialResolver resolver,
        XmlDecryptionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return XmlEncryption.Decrypt(responseXml, EncryptedAssertionDataSelector, resolver, options, cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    /// <summary>
    /// Asynchronously decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using RSA-OAEP-SHA256 + AES-GCM,
    /// then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static async ValueTask<Saml2VerifiedAssertion> DecryptAndVerifyAssertionAsync(
        ReadOnlyMemory<byte> responseXml,
        IXmlDecryptionKeyResolver decryptionKeyResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decryptionKeyResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmRsaOaepSha256V1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml.Span, decryptionKeyResolver, effectiveDecrypt, effectiveVerify, DecryptWithRsa, cancellationToken);
        return await VerifyDecryptedAssertionAsync(decrypted, trustPolicy, effectiveVerify, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asynchronously decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using ECDH-ES + HKDF-SHA256 + AES-KW + AES-GCM,
    /// then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static async ValueTask<Saml2VerifiedAssertion> DecryptAndVerifyAssertionAsync(
        ReadOnlyMemory<byte> responseXml,
        IXmlKeyAgreementDecryptionKeyResolver keyAgreementKeyResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyAgreementKeyResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmEcdhEsHkdfV1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml.Span, keyAgreementKeyResolver, effectiveDecrypt, effectiveVerify, DecryptWithEcdh, cancellationToken);
        return await VerifyDecryptedAssertionAsync(decrypted, trustPolicy, effectiveVerify, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asynchronously decrypts <c>samlp:Response/saml:EncryptedAssertion</c> using an algorithm-agnostic <see cref="IXmlKeyMaterialResolver"/>
    /// (for example, post-quantum <c>ML-KEM-768/1024</c>), then verifies the inner signed <c>saml:Assertion</c> strictly from the decrypted authenticated bytes.
    /// </summary>
    public static async ValueTask<Saml2VerifiedAssertion> DecryptAndVerifyAssertionAsync(
        ReadOnlyMemory<byte> responseXml,
        IXmlKeyMaterialResolver keyMaterialResolver,
        IXmlSignerTrustPolicy trustPolicy,
        XmlDecryptionOptions? decryptionOptions = null,
        Saml2VerificationOptions? verificationOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyMaterialResolver);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        Saml2VerificationOptions effectiveVerify = verificationOptions ?? Saml2VerificationOptions.Default;
        XmlDecryptionOptions effectiveDecrypt = ResolveDecryptionOptions(
            decryptionOptions,
            Saml2EncryptionProfiles.Aes256GcmRsaOaepStrictClassicalV1,
            effectiveVerify);

        using DecryptedXmlResult decrypted = DecryptAndValidateStructure(responseXml.Span, keyMaterialResolver, effectiveDecrypt, effectiveVerify, DecryptWithKeyMaterial, cancellationToken);
        return await VerifyDecryptedAssertionAsync(decrypted, trustPolicy, effectiveVerify, cancellationToken).ConfigureAwait(false);
    }

    private static Saml2VerifiedAssertion VerifyDecryptedAssertion(
        DecryptedXmlResult decrypted,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions options)
    {
        byte[] decryptedBytes = decrypted.ToDecryptedUtf8Bytes();
        try
        {
            return Saml2ProtocolVerifier.VerifyAssertion(decryptedBytes, trustPolicy, options);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decryptedBytes);
        }
    }

    private static async ValueTask<Saml2VerifiedAssertion> VerifyDecryptedAssertionAsync(
        DecryptedXmlResult decrypted,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions options,
        CancellationToken cancellationToken)
    {
        byte[] decryptedBytes = decrypted.ToDecryptedUtf8Bytes();
        try
        {
            return await Saml2ProtocolVerifier.VerifyAssertionAsync(decryptedBytes, trustPolicy, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decryptedBytes);
        }
    }
}
