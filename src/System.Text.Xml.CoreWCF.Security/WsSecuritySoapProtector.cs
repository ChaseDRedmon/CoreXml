using System.Buffers;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Xml;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// Owned, disposable result of <see cref="WsSecuritySoapProtector.ValidateAsync"/> containing the verified
/// <see cref="AuthenticatedWsSecurityContext"/>, the verified (and decrypted, when encrypted) SOAP 1.2 envelope bytes,
/// and the canonical verified <c>s:Body</c> bytes. Disposing zeros all held XML buffers.
/// </summary>
public sealed class ValidatedSoapEnvelope : IDisposable
{
    private byte[]? _envelopeUtf8;
    private byte[]? _verifiedBodyUtf8;
    private readonly int _securityStart;
    private readonly int _securityEnd;
    private bool _disposed;

    /// <summary>Gets the authenticated WS-Security (and optional XUA SAML 2.0) context.</summary>
    public AuthenticatedWsSecurityContext Context { get; }

    /// <summary>Gets the verified (and decrypted, if encrypted) UTF-8 SOAP 1.2 envelope bytes.</summary>
    public ReadOnlyMemory<byte> VerifiedEnvelopeUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _envelopeUtf8!;
        }
    }

    /// <summary>Gets the canonical verified UTF-8 <c>s:Body</c> element bytes directly from the verified XMLDSig selection.</summary>
    public ReadOnlyMemory<byte> VerifiedBodyUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _verifiedBodyUtf8!;
        }
    }

    internal ValidatedSoapEnvelope(
        AuthenticatedWsSecurityContext context,
        byte[] envelopeUtf8,
        byte[] verifiedBodyUtf8,
        int securityStart,
        int securityEnd)
    {
        Context = context;
        _envelopeUtf8 = envelopeUtf8;
        _verifiedBodyUtf8 = verifiedBodyUtf8;
        _securityStart = securityStart;
        _securityEnd = securityEnd;
    }

    /// <summary>
    /// Returns a UTF-8 copy of the verified/decrypted SOAP 1.2 envelope ready for CoreWCF dispatch,
    /// optionally stripping the already-verified <c>wsse:Security</c> header.
    /// Callers should zero the returned buffer once dispatch completes.
    /// </summary>
    public byte[] CreateDispatchEnvelopeUtf8(bool stripVerifiedSecurityHeader = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] src = _envelopeUtf8!;
        if (!stripVerifiedSecurityHeader || _securityStart < 0 || _securityEnd <= _securityStart || _securityEnd > src.Length)
            return src.ToArray();

        int removedLen = _securityEnd - _securityStart;
        byte[] stripped = new byte[src.Length - removedLen];
        Buffer.BlockCopy(src, 0, stripped, 0, _securityStart);
        Buffer.BlockCopy(src, _securityEnd, stripped, _securityStart, src.Length - _securityEnd);
        return stripped;
    }

    /// <summary>Zeros and releases all owned XML buffers.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_envelopeUtf8 is not null)
        {
            CryptographicOperations.ZeroMemory(_envelopeUtf8);
            _envelopeUtf8 = null;
        }
        if (_verifiedBodyUtf8 is not null)
        {
            CryptographicOperations.ZeroMemory(_verifiedBodyUtf8);
            _verifiedBodyUtf8 = null;
        }
    }
}

/// <summary>
/// Bounded SOAP 1.2 + WS-Addressing 1.0 + WS-Security 1.1.1 message protector and validator built directly on
/// <see cref="XmlStreamingSignature"/>, <see cref="XmlEncryption"/>, and optional <see cref="XuaSamlAssertionValidator"/>.
/// Enforces exact part coverage, single effective body, strict sign-then-encrypt / decrypt-then-verify order,
/// timestamp freshness, routing header binding, and atomic replay protection.
/// </summary>
public static class WsSecuritySoapProtector
{
    internal const string Soap12Namespace = "http://www.w3.org/2003/05/soap-envelope";
    internal const string Soap11Namespace = "http://schemas.xmlsoap.org/soap/envelope/";
    internal const string WsaNamespace = "http://www.w3.org/2005/08/addressing";
    internal const string WsseNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    internal const string WsuNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    internal const string Saml2Namespace = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";

    private static readonly XmlExpandedName EnvelopeName = new("Envelope", Soap12Namespace);
    private static readonly XmlExpandedName HeaderName = new("Header", Soap12Namespace);
    private static readonly XmlExpandedName BodyName = new("Body", Soap12Namespace);
    private static readonly XmlExpandedName SecurityName = new("Security", WsseNamespace);
    private static readonly XmlExpandedName TimestampName = new("Timestamp", WsuNamespace);
    private static readonly XmlExpandedName ActionName = new("Action", WsaNamespace);
    private static readonly XmlExpandedName ToName = new("To", WsaNamespace);
    private static readonly XmlExpandedName MessageIdName = new("MessageID", WsaNamespace);
    private static readonly XmlExpandedName RelatesToName = new("RelatesTo", WsaNamespace);
    private static readonly XmlExpandedName ReplyToName = new("ReplyTo", WsaNamespace);
    private static readonly XmlExpandedName FaultToName = new("FaultTo", WsaNamespace);
    private static readonly XmlExpandedName FromName = new("From", WsaNamespace);
    private static readonly XmlExpandedName AssertionName = new("Assertion", Saml2Namespace);

    private static readonly XmlTargetSelector SecurityParentSelector =
        XmlTargetSelector.ForElement(SecurityName, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector TimestampTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(TimestampName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName, SecurityName]);

    private static readonly XmlTargetSelector BodyTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(BodyName, XmlIdAttributeRule.WsuId, [EnvelopeName]);

    private static readonly XmlTargetSelector ActionTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(ActionName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector ToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(ToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector MessageIdTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(MessageIdName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector RelatesToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(RelatesToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector ReplyToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(ReplyToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector FaultToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(FaultToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector FromTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(FromName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector AssertionTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(AssertionName, XmlIdAttributeRule.SamlId, [EnvelopeName, HeaderName, SecurityName]);

    /// <summary>
    /// Protects an outbound SOAP 1.2 UTF-8 envelope according to <paramref name="options"/>:
    /// ensures <c>wsu:Id</c> on <c>s:Body</c> and covered WS-Addressing headers, adds <c>wsu:Timestamp</c> inside
    /// <c>wsse:Security</c>, signs all required parts with RSA-SHA256 / Exc-C14N, and when configured encrypts
    /// <c>s:Body</c> content (<c>#Content</c>) using XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256 (sign-then-encrypt).
    /// </summary>
    public static async ValueTask<byte[]> ProtectAsync(
        ReadOnlyMemory<byte> soap12EnvelopeUtf8,
        WsSecuritySoapProtectionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile);
        ArgumentNullException.ThrowIfNull(options.SigningCredentials);
        ArgumentNullException.ThrowIfNull(options.Limits);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.EncryptionRecipient is null)
            throw new ArgumentException("EncryptionRecipient is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.TimestampLifetime <= TimeSpan.Zero || options.TimestampLifetime > options.Profile.MaxTimestampLifetime)
            throw new ArgumentOutOfRangeException(nameof(options), "TimestampLifetime must be positive and within Profile.MaxTimestampLifetime.");

        if (soap12EnvelopeUtf8.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WSSEC_EMPTY_INPUT");
        if (soap12EnvelopeUtf8.Length > options.Limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        using XmlSecurityAdmissionLease? lease = options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        SoapEnvelopeLayout layout = InspectSoapEnvelope(
            soap12EnvelopeUtf8.Span,
            options.Limits,
            requireMustUnderstand: false,
            expectedSecurityHeaderRole: options.Profile.ExpectedSecurityHeaderRole,
            enforceSecurityHeaderRules: false,
            cancellationToken);

        if (layout.DirectSecuritySignatureCount > 0 || layout.UnexpectedSignatureCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_ALREADY_SIGNED");
        if (layout.TotalEncryptedDataCount > 0 || layout.TotalEncryptedKeyCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_ALREADY_ENCRYPTED");
        if (layout.TimestampCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_TIMESTAMP");

        // Verify required WS-Addressing headers exist before modifying envelope.
        if (options.Profile.RequireActionHeader && layout.Action is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_ACTION_HEADER");
        if (options.Profile.RequireToHeader && layout.To is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_TO_HEADER");
        if (options.Profile.RequireMessageIdHeader && layout.MessageId is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_MESSAGE_ID_HEADER");
        if (options.Profile.RequireRelatesToHeader && layout.RelatesTo is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_RELATES_TO_HEADER");

        bool coverAction = options.Profile.RequireActionHeader || layout.Action is not null;
        bool coverTo = options.Profile.RequireToHeader || layout.To is not null;
        bool coverMessageId = options.Profile.RequireMessageIdHeader || layout.MessageId is not null;
        bool coverRelatesTo = options.Profile.RequireRelatesToHeader || (options.Profile.SignRelatesToWhenPresent && layout.RelatesTo is not null);
        bool coverReplyTo = options.Profile.SignReplyToWhenPresent && layout.ReplyTo is not null;
        bool coverFaultTo = options.Profile.SignFaultToWhenPresent && layout.FaultTo is not null;
        bool coverFrom = options.Profile.SignFromWhenPresent && layout.From is not null;
        bool coverRefParams = options.Profile.SignReferenceParametersWhenPresent && layout.ReferenceParameters.Count > 0;
        bool coverSamlAssertion = options.Profile.SignSamlAssertionWhenPresent && layout.DirectAssertion is not null && !layout.DirectAssertionHasNestedSignature;

        string wsuPrefix = layout.EnvelopeWsuPrefix ?? ChooseUnusedPrefix("wsu", layout.EnvelopeBoundPrefixes);
        bool declareWsuOnEnvelope = layout.EnvelopeWsuPrefix is null;
        string soapPrefix = layout.EnvelopePrefix.Length > 0 ? layout.EnvelopePrefix : "s";

        DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = nowUtc + options.TimestampLifetime;
        string tsId = "_stx_ts_" + Guid.NewGuid().ToString("N");
        byte[] timestampUtf8 = BuildTimestampFragmentUtf8(wsuPrefix, tsId, nowUtc, expiresUtc);

        var edits = new List<ByteEdit>(8);
        if (declareWsuOnEnvelope)
            edits.Add(new ByteEdit(layout.EnvelopeNameEnd, layout.EnvelopeNameEnd, Encoding.UTF8.GetBytes($" xmlns:{wsuPrefix}=\"{WsuNamespace}\"")));

        AddWsuIdIfMissing(edits, layout.Body, wsuPrefix, "_stx_body_");
        if (coverAction && layout.Action is not null)
            AddWsuIdIfMissing(edits, layout.Action, wsuPrefix, "_stx_act_");
        if (coverTo && layout.To is not null)
            AddWsuIdIfMissing(edits, layout.To, wsuPrefix, "_stx_to_");
        if (coverMessageId && layout.MessageId is not null)
            AddWsuIdIfMissing(edits, layout.MessageId, wsuPrefix, "_stx_mid_");
        if (coverRelatesTo && layout.RelatesTo is not null)
            AddWsuIdIfMissing(edits, layout.RelatesTo, wsuPrefix, "_stx_rel_");
        if (coverReplyTo && layout.ReplyTo is not null)
            AddWsuIdIfMissing(edits, layout.ReplyTo, wsuPrefix, "_stx_rto_");
        if (coverFaultTo && layout.FaultTo is not null)
            AddWsuIdIfMissing(edits, layout.FaultTo, wsuPrefix, "_stx_fto_");
        if (coverFrom && layout.From is not null)
            AddWsuIdIfMissing(edits, layout.From, wsuPrefix, "_stx_frm_");
        if (coverRefParams)
        {
            for (int i = 0; i < layout.ReferenceParameters.Count; i++)
                AddWsuIdIfMissing(edits, layout.ReferenceParameters[i].Span, wsuPrefix, "_stx_rp_");
        }

        if (layout.Security is { } existingSec)
        {
            if (existingSec.IsSelfClosing)
            {
                edits.Add(new ByteEdit(existingSec.EndOffset - 2, existingSec.EndOffset, WrapSelfClosingReplacementUtf8(timestampUtf8, existingSec.RawQName)));
            }
            else
            {
                int secCloseStart = soap12EnvelopeUtf8.Span[..existingSec.EndOffset].LastIndexOf((byte)'<');
                edits.Add(new ByteEdit(secCloseStart, secCloseStart, timestampUtf8));
            }
        }
        else
        {
            byte[] secElementUtf8 = BuildSecurityElementFragmentUtf8(
                layout.EnvelopePrefix,
                soapPrefix,
                wsuPrefix,
                options.Profile.ExpectedSecurityHeaderRole,
                timestampUtf8);
            if (layout.Header is { } existingHdr)
            {
                if (existingHdr.IsSelfClosing)
                {
                    edits.Add(new ByteEdit(existingHdr.EndOffset - 2, existingHdr.EndOffset, WrapSelfClosingReplacementUtf8(secElementUtf8, existingHdr.RawQName)));
                }
                else
                {
                    int hdrCloseStart = soap12EnvelopeUtf8.Span[..existingHdr.EndOffset].LastIndexOf((byte)'<');
                    edits.Add(new ByteEdit(hdrCloseStart, hdrCloseStart, secElementUtf8));
                }
            }
            else
            {
                byte[] hdrElementUtf8 = BuildHeaderElementFragmentUtf8(layout.EnvelopePrefix, soapPrefix, wsuPrefix, secElementUtf8);
                edits.Add(new ByteEdit(layout.Body.StartOffset, layout.Body.StartOffset, hdrElementUtf8));
            }
        }

        byte[] prepared = ApplyByteEdits(soap12EnvelopeUtf8.Span, edits);
        byte[]? signed = null;
        try
        {
            var targets = new List<XmlTargetSelector>(10) { TimestampTargetSelector, BodyTargetSelector };
            if (coverAction && layout.Action is not null) targets.Add(ActionTargetSelector);
            if (coverTo && layout.To is not null) targets.Add(ToTargetSelector);
            if (coverMessageId && layout.MessageId is not null) targets.Add(MessageIdTargetSelector);
            if (coverRelatesTo && layout.RelatesTo is not null) targets.Add(RelatesToTargetSelector);
            if (coverReplyTo && layout.ReplyTo is not null) targets.Add(ReplyToTargetSelector);
            if (coverFaultTo && layout.FaultTo is not null) targets.Add(FaultToTargetSelector);
            if (coverFrom && layout.From is not null) targets.Add(FromTargetSelector);
            if (coverRefParams)
            {
                for (int i = 0; i < layout.ReferenceParameters.Count; i++)
                {
                    RefParamSpan rp = layout.ReferenceParameters[i];
                    targets.Add(XmlTargetSelector.ForIdentifiedElement(rp.ExpandedName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]));
                }
            }
            if (coverSamlAssertion)
                targets.Add(AssertionTargetSelector);

            var signOptions = new XmlSigningOptions
            {
                Profile = options.Profile.SignatureProfile,
                Limits = options.Limits,
                IncludeKeyInfoCertificate = options.IncludeKeyInfoCertificate,
                KeyName = options.KeyName,
            };

            // If an enveloped-signed <saml:Assertion> already sits inside <wsse:Security> (and we are not signing it directly),
            // temporarily slice that sibling out during multi-ref signing (siblings do not affect ancestor namespaces) and restore it.
            SoapEnvelopeLayout preparedLayout = InspectSoapEnvelope(
                prepared,
                options.Limits,
                requireMustUnderstand: false,
                expectedSecurityHeaderRole: options.Profile.ExpectedSecurityHeaderRole,
                enforceSecurityHeaderRules: false,
                cancellationToken);

            if (!coverSamlAssertion && preparedLayout.DirectAssertion is { } assertionSlice)
            {
                byte[] savedAssertion = prepared.AsSpan(assertionSlice.StartOffset, assertionSlice.EndOffset - assertionSlice.StartOffset).ToArray();
                byte[] withoutAssertion = RemoveByteRange(prepared, assertionSlice.StartOffset, assertionSlice.EndOffset);
                byte[]? signedWithoutAssertion = null;
                try
                {
                    signedWithoutAssertion = await XmlStreamingSignature.SignMultiReferenceAsync(
                        withoutAssertion,
                        targets,
                        SecurityParentSelector,
                        options.SigningCredentials,
                        detachedResources: null,
                        signOptions,
                        cancellationToken).ConfigureAwait(false);
                    signed = InsertBytesAt(signedWithoutAssertion, assertionSlice.StartOffset, savedAssertion);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(savedAssertion);
                    CryptographicOperations.ZeroMemory(withoutAssertion);
                    if (signedWithoutAssertion is not null)
                        CryptographicOperations.ZeroMemory(signedWithoutAssertion);
                }
            }
            else
            {
                signed = await XmlStreamingSignature.SignMultiReferenceAsync(
                    prepared,
                    targets,
                    SecurityParentSelector,
                    options.SigningCredentials,
                    detachedResources: null,
                    signOptions,
                    cancellationToken).ConfigureAwait(false);
            }

            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly)
            {
                byte[] result = signed;
                signed = null;
                return result;
            }

            // Sign-Then-Encrypt: encrypt <s:Body> content (#Content) with XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256.
            var encOptions = new XmlEncryptionOptions
            {
                Profile = options.Profile.EncryptionProfile,
                Limits = options.Limits,
            };

            return XmlEncryption.Encrypt(
                signed,
                BodyTargetSelector,
                XmlEncryptionMode.Content,
                options.EncryptionRecipient!,
                encOptions,
                encryptedDataId: "_stx_enc_" + Guid.NewGuid().ToString("N"),
                cancellationToken: cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(prepared);
            if (signed is not null)
                CryptographicOperations.ZeroMemory(signed);
        }
    }

    /// <summary>
    /// Validates (and decrypts first when configured for <see cref="WsSecurityProtectionMode.SignThenEncrypt"/>)
    /// a bounded inbound SOAP 1.2 UTF-8 envelope according to <paramref name="options"/>.
    /// Fails closed before any application payload is exposed.
    /// </summary>
    public static ValueTask<ValidatedSoapEnvelope> ValidateAsync(
        ReadOnlyMemory<byte> soap12EnvelopeUtf8,
        WsSecuritySoapValidationOptions options,
        string? httpContentTypeAction = null,
        CancellationToken cancellationToken = default) =>
        ValidateCoreAsync(soap12EnvelopeUtf8, options, httpContentTypeAction, tlsClientCertificate: null, cancellationToken);

    internal static async ValueTask<(ValidatedSoapEnvelope Envelope, string Stage, string? ReplayKeyHash)> ValidateCoreWithStageAsync(
        ReadOnlyMemory<byte> soap12EnvelopeUtf8,
        WsSecuritySoapValidationOptions options,
        string? httpContentTypeAction,
        CancellationToken cancellationToken,
        X509Certificate2? tlsClientCertificate = null)
    {
        ValidateOptions(options);

        string stage = "preflight";
        string? replayKeyHash = null;

        if (soap12EnvelopeUtf8.IsEmpty)
            throw new WsSecurityStageException(SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WSSEC_EMPTY_INPUT"), stage, replayKeyHash);
        if (soap12EnvelopeUtf8.Length > options.Limits.MaxInputBytes)
            throw new WsSecurityStageException(SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES"), stage, replayKeyHash);

        using XmlSecurityAdmissionLease? lease = options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        byte[]? plaintextEnvelope = null;
        bool wasEncrypted = false;

        try
        {
            // Stage 1: Strict SOAP 1.2 + WS-Security wire structure & protection-order check.
            SoapEnvelopeLayout wireLayout = InspectSoapEnvelope(
                soap12EnvelopeUtf8.Span,
                options.Limits,
                options.Profile.RequireMustUnderstand,
                options.Profile.ExpectedSecurityHeaderRole,
                enforceSecurityHeaderRules: true,
                cancellationToken);

            if (wireLayout.Security is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SECURITY_HEADER");
            if (wireLayout.DirectSecuritySignature is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_MESSAGE_SIGNATURE");
            if (wireLayout.UnexpectedSignatureCount > 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_UNEXPECTED_SIGNATURE_LOCATION");
            if (wireLayout.Timestamp is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_TIMESTAMP");

            if (options.RequireXuaAssertion && wireLayout.DirectAssertion is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_XUA_ASSERTION");
            if (wireLayout.DirectAssertion is not null && options.XuaValidator is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_XUA_ASSERTION");

            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly)
            {
                if (wireLayout.TotalEncryptedDataCount > 0 || wireLayout.TotalEncryptedKeyCount > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_ENCRYPTION");

                plaintextEnvelope = soap12EnvelopeUtf8.ToArray();
            }
            else
            {
                // SignThenEncrypt: enforce encrypted <s:Body> (#Content) before decrypting (rejects plaintext downgrade and wrong targets).
                if (wireLayout.TotalEncryptedDataCount == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_ENCRYPTION_REQUIRED");
                if (wireLayout.TotalEncryptedDataCount != 1 ||
                    wireLayout.BodyEncryptedDataCount != 1 ||
                    wireLayout.BodyDirectChildElementCount != 1 ||
                    wireLayout.BodyHasNonWhitespaceText ||
                    !string.Equals(wireLayout.BodyEncryptedDataType, XmlEncContentType, StringComparison.Ordinal))
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNSUPPORTED_PROTECTION_ORDER");
                }

                // Stage 2: Decrypt-First (AES-256-GCM tag verified BEFORE any plaintext XML is parsed or visible).
                stage = "decryption";
                var decOptions = new XmlDecryptionOptions
                {
                    Profile = options.Profile.EncryptionProfile,
                    Limits = options.Limits,
                };
                using DecryptedXmlResult decrypted = XmlEncryption.Decrypt(
                    soap12EnvelopeUtf8.Span,
                    BodyTargetSelector,
                    options.DecryptionKeyResolver!,
                    decOptions,
                    cancellationToken);

                plaintextEnvelope = decrypted.ToReconstructedDocumentUtf8Bytes();
                wasEncrypted = true;
            }

            // Re-inspect decrypted/plaintext envelope strictly (rejects residual/nested encryption or injected duplicate wsu:Id).
            stage = "preflight";
            SoapEnvelopeLayout plainLayout = InspectSoapEnvelope(
                plaintextEnvelope,
                options.Limits,
                options.Profile.RequireMustUnderstand,
                options.Profile.ExpectedSecurityHeaderRole,
                enforceSecurityHeaderRules: true,
                cancellationToken);

            if (plainLayout.TotalEncryptedDataCount > 0 || plainLayout.TotalEncryptedKeyCount > 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_RESIDUAL_ENCRYPTION");
            if (plainLayout.Security is null || plainLayout.DirectSecuritySignature is null || plainLayout.Timestamp is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_DECRYPTED_STRUCTURE");
            if (plainLayout.UnexpectedSignatureCount > 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_UNEXPECTED_SIGNATURE_LOCATION");
            if (string.IsNullOrEmpty(plainLayout.Body.WsuId) || string.IsNullOrEmpty(plainLayout.Timestamp.WsuId))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_WSU_ID");

            // Build exact expected reference set mandated by the profile (any absent, altered, or extra reference fails closed).
            var expectedRefs = new List<XmlExpectedReference>(6)
            {
                XmlExpectedReference.ForIdentifiedElement(TimestampTargetSelector),
                XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector),
            };

            bool expectAction = options.Profile.RequireActionHeader || plainLayout.Action is not null;
            bool expectTo = options.Profile.RequireToHeader || plainLayout.To is not null;
            bool expectMessageId = options.Profile.RequireMessageIdHeader || plainLayout.MessageId is not null;
            bool expectRelatesTo = options.Profile.RequireRelatesToHeader || (options.Profile.SignRelatesToWhenPresent && plainLayout.RelatesTo is not null);
            bool expectReplyTo = options.Profile.SignReplyToWhenPresent && plainLayout.ReplyTo is not null;
            bool expectFaultTo = options.Profile.SignFaultToWhenPresent && plainLayout.FaultTo is not null;
            bool expectFrom = options.Profile.SignFromWhenPresent && plainLayout.From is not null;
            bool expectRefParams = options.Profile.SignReferenceParametersWhenPresent && plainLayout.ReferenceParameters.Count > 0;
            bool expectSignedAssertion = options.Profile.SignSamlAssertionWhenPresent &&
                plainLayout.DirectAssertion is not null &&
                !plainLayout.DirectAssertionHasNestedSignature;

            if (expectAction)
            {
                if (plainLayout.Action is null || string.IsNullOrEmpty(plainLayout.Action.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_ACTION");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(ActionTargetSelector));
            }
            if (expectTo)
            {
                if (plainLayout.To is null || string.IsNullOrEmpty(plainLayout.To.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_TO");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(ToTargetSelector));
            }
            if (expectMessageId)
            {
                if (plainLayout.MessageId is null || string.IsNullOrEmpty(plainLayout.MessageId.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_MESSAGE_ID");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(MessageIdTargetSelector));
            }
            if (expectRelatesTo)
            {
                if (plainLayout.RelatesTo is null || string.IsNullOrEmpty(plainLayout.RelatesTo.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_RELATES_TO");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(RelatesToTargetSelector));
            }
            if (expectReplyTo)
            {
                if (plainLayout.ReplyTo is null || string.IsNullOrEmpty(plainLayout.ReplyTo.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_REPLY_TO");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(ReplyToTargetSelector));
            }
            if (expectFaultTo)
            {
                if (plainLayout.FaultTo is null || string.IsNullOrEmpty(plainLayout.FaultTo.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_FAULT_TO");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(FaultToTargetSelector));
            }
            if (expectFrom)
            {
                if (plainLayout.From is null || string.IsNullOrEmpty(plainLayout.From.WsuId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_FROM");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(FromTargetSelector));
            }
            if (expectRefParams)
            {
                for (int i = 0; i < plainLayout.ReferenceParameters.Count; i++)
                {
                    RefParamSpan rp = plainLayout.ReferenceParameters[i];
                    if (string.IsNullOrEmpty(rp.Span.WsuId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_REF_PARAM");
                    expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(
                        XmlTargetSelector.ForIdentifiedElement(rp.ExpandedName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName])));
                }
            }
            if (expectSignedAssertion)
            {
                if (string.IsNullOrEmpty(plainLayout.DirectAssertionSamlId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_ASSERTION_ID");
                expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector));
            }

            // Stage 3: Verify multi-reference WS-Security <ds:Signature> over plaintext (decrypted) envelope.
            stage = "signature";
            var verifyOptions = new XmlVerificationOptions
            {
                Profile = options.Profile.SignatureProfile,
                Limits = options.Limits,
            };

            VerifiedXmlSignatureBundle bundle;
            if (!expectSignedAssertion && plainLayout.DirectAssertion is { } assertionSlice)
            {
                byte[] withoutAssertion = RemoveByteRange(plaintextEnvelope, assertionSlice.StartOffset, assertionSlice.EndOffset);
                try
                {
                    bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                        withoutAssertion,
                        expectedRefs,
                        SecurityParentSelector,
                        options.SignerTrustPolicy,
                        verifyOptions,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(withoutAssertion);
                }
            }
            else
            {
                bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                    plaintextEnvelope,
                    expectedRefs,
                    SecurityParentSelector,
                    options.SignerTrustPolicy,
                    verifyOptions,
                    cancellationToken).ConfigureAwait(false);
            }

            using (bundle)
            {
                // Stage 4: Semantic policy checks strictly over the cryptographically verified XML references!
                stage = "policy";
                DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();

                VerifiedXmlReference tsRef = FindVerifiedReference(bundle, "#" + plainLayout.Timestamp.WsuId!);
                VerifiedXmlReference bodyRef = FindVerifiedReference(bundle, "#" + plainLayout.Body.WsuId!);

                (DateTimeOffset createdUtc, DateTimeOffset expiresUtc) = ParseAndValidateTimestamp(
                    tsRef.XmlSelection!,
                    options.Profile.MaxTimestampLifetime,
                    options.ClockSkew,
                    nowUtc,
                    options.Limits);

                string? verifiedAction = expectAction
                    ? ExtractVerifiedLeafElementText(FindVerifiedReference(bundle, "#" + plainLayout.Action!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_ACTION")
                    : null;
                string? verifiedTo = expectTo
                    ? ExtractVerifiedLeafElementText(FindVerifiedReference(bundle, "#" + plainLayout.To!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_TO")
                    : null;
                string? verifiedMessageId = expectMessageId
                    ? ExtractVerifiedLeafElementText(FindVerifiedReference(bundle, "#" + plainLayout.MessageId!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_MESSAGE_ID")
                    : null;
                string? verifiedRelatesTo = expectRelatesTo
                    ? ExtractVerifiedLeafElementText(FindVerifiedReference(bundle, "#" + plainLayout.RelatesTo!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_RELATES_TO")
                    : null;
                string? verifiedReplyToAddress = expectReplyTo
                    ? ExtractVerifiedEprAddress(FindVerifiedReference(bundle, "#" + plainLayout.ReplyTo!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_REPLY_TO")
                    : null;
                string? verifiedFaultToAddress = expectFaultTo
                    ? ExtractVerifiedEprAddress(FindVerifiedReference(bundle, "#" + plainLayout.FaultTo!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_FAULT_TO")
                    : null;
                string? verifiedFromAddress = expectFrom
                    ? ExtractVerifiedEprAddress(FindVerifiedReference(bundle, "#" + plainLayout.From!.WsuId!).XmlSelection!, options.Limits, "STX_WSSEC_INVALID_FROM")
                    : null;

                if (options.AllowedActions.Count > 0)
                {
                    if (verifiedAction is null || !ContainsOrdinal(options.AllowedActions, verifiedAction))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_ACTION_NOT_ALLOWED");
                }
                if (options.AllowedRecipients.Count > 0)
                {
                    if (verifiedTo is null || !ContainsOrdinal(options.AllowedRecipients, verifiedTo))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_RECIPIENT_NOT_ALLOWED");
                }
                if (options.RequireHttpContentTypeActionMatch && !string.IsNullOrEmpty(httpContentTypeAction))
                {
                    if (!string.Equals(httpContentTypeAction, verifiedAction, StringComparison.Ordinal))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_HTTP_ACTION_MISMATCH");
                }

                // Stage 5: Optional combined IHE XUA SAML 2.0 assertion validation (if present).
                AuthenticatedXuaContext? xuaContext = null;
                if (plainLayout.DirectAssertion is not null)
                {
                    stage = "xua-assertion";
                    ElementSpan msgSigSlice = plainLayout.DirectSecuritySignature!;
                    byte[] withoutMsgSig = RemoveByteRange(plaintextEnvelope, msgSigSlice.StartOffset, msgSigSlice.EndOffset);
                    try
                    {
                        X509Certificate2? verifiedSoapSignerCert = FindVerifiedSignerCertificate(
                            options.SignerTrustPolicy,
                            bundle.Signer.ThumbprintSha256);
                        var proof = new XuaProofOfPossession
                        {
                            SoapMessageSigner = bundle.Signer,
                            SoapMessageSignerCertificate = verifiedSoapSignerCert,
                            TlsClientCertificate = tlsClientCertificate,
                            SignedAssertionIds = expectSignedAssertion && !string.IsNullOrEmpty(plainLayout.DirectAssertionSamlId)
                                ? [plainLayout.DirectAssertionSamlId]
                                : null,
                        };
                        xuaContext = options.XuaValidator!.ValidateCore(withoutMsgSig, proof, out string xuaStage, out _, cancellationToken);
                        _ = xuaStage;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(withoutMsgSig);
                    }
                }

                // Stage 6: Atomic bounded replay protection.
                stage = "replay";
                string replayDiscriminator = !string.IsNullOrEmpty(verifiedMessageId)
                    ? verifiedMessageId
                    : string.Concat(
                        createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                        "\0",
                        Convert.ToHexString(bodyRef.DigestBytes.Span));
                string keyHash = BoundedMemoryReplayCache.ComputeHashedKey(bundle.Signer.ThumbprintSha256, replayDiscriminator);
                replayKeyHash = keyHash;

                DateTimeOffset replayExpiryUtc = AddSkewClamped(expiresUtc, options.ClockSkew);
                XmlReplayCheckResult replayResult;
                try
                {
                    replayResult = options.ReplayCache.TryAdd(keyHash, replayExpiryUtc, nowUtc);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_WSSEC_REPLAY_CACHE_UNAVAILABLE", ex);
                }

                if (replayResult == XmlReplayCheckResult.Replayed)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_REPLAY_DETECTED");
                if (replayResult != XmlReplayCheckResult.Accepted)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_WSSEC_REPLAY_CACHE_UNAVAILABLE");

                ClaimsPrincipal principal = xuaContext?.Principal ?? CreateSignerPrincipal(bundle.Signer, options.AuthenticationType);
                byte[] verifiedBodyBytes = bodyRef.XmlSelection!.ToUtf8Bytes();

                var authContext = new AuthenticatedWsSecurityContext(
                    options.Profile.Name,
                    wasEncrypted,
                    bundle.Signer,
                    principal,
                    verifiedAction,
                    verifiedTo,
                    verifiedMessageId,
                    verifiedRelatesTo,
                    createdUtc,
                    expiresUtc,
                    keyHash,
                    xuaContext,
                    verifiedReplyToAddress,
                    verifiedFaultToAddress,
                    verifiedFromAddress);

                byte[] ownedEnvelope = plaintextEnvelope;
                plaintextEnvelope = null;
                var validated = new ValidatedSoapEnvelope(
                    authContext,
                    ownedEnvelope,
                    verifiedBodyBytes,
                    plainLayout.Security.StartOffset,
                    plainLayout.Security.EndOffset);

                return (validated, "accepted", keyHash);
            }
        }
        catch (XmlSecurityException ex)
        {
            throw new WsSecurityStageException(ex, stage, replayKeyHash);
        }
        finally
        {
            if (plaintextEnvelope is not null)
                CryptographicOperations.ZeroMemory(plaintextEnvelope);
        }
    }

    private static async ValueTask<ValidatedSoapEnvelope> ValidateCoreAsync(
        ReadOnlyMemory<byte> soap12EnvelopeUtf8,
        WsSecuritySoapValidationOptions options,
        string? httpContentTypeAction,
        X509Certificate2? tlsClientCertificate,
        CancellationToken cancellationToken)
    {
        try
        {
            (ValidatedSoapEnvelope env, _, _) = await ValidateCoreWithStageAsync(
                soap12EnvelopeUtf8, options, httpContentTypeAction, cancellationToken, tlsClientCertificate).ConfigureAwait(false);
            return env;
        }
        catch (WsSecurityStageException stageEx)
        {
            throw stageEx.InnerSecurityException;
        }
    }

    private static void ValidateOptions(WsSecuritySoapValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile);
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy);
        ArgumentNullException.ThrowIfNull(options.ReplayCache);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentNullException.ThrowIfNull(options.Limits);

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.DecryptionKeyResolver is null)
            throw new ArgumentException("DecryptionKeyResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.RequireXuaAssertion && options.XuaValidator is null)
            throw new ArgumentException("XuaValidator is required when RequireXuaAssertion is true.", nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));
    }

    private static VerifiedXmlReference FindVerifiedReference(VerifiedXmlSignatureBundle bundle, string expectedUri)
    {
        for (int i = 0; i < bundle.References.Count; i++)
        {
            if (string.Equals(bundle.References[i].ReferenceUri, expectedUri, StringComparison.Ordinal))
                return bundle.References[i];
        }
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_REQUIRED_REFERENCE_MISSING");
    }

    private static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseAndValidateTimestamp(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits)
    {
        byte[] tsBytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(tsBytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
            int depth = 0;
            string? createdText = null;
            string? expiresText = null;
            int createdCount = 0;
            int expiresCount = 0;
            StringBuilder? activeText = null;
            int activeKind = 0; // 1 = Created, 2 = Expires
            Span<byte> unescapeScratch = stackalloc byte[256];
            ReadOnlySpan<byte> tsSpan = tsBytes;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    depth++;
                    nsResolver.PushScope();
                    int elemStart = checked((int)reader.TokenStartIndex);
                    int pLen = reader.PrefixSpan.Length;
                    int lLen = reader.LocalNameSpan.Length;
                    int pOff = elemStart + 1;
                    int lOff = pLen > 0 ? pOff + pLen + 1 : pOff;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declPrefix))
                        {
                            DeclareUtf8Value(nsResolver, declPrefix, ref reader, unescapeScratch);
                        }
                    }

                    ReadOnlySpan<byte> elemPrefix = pLen == 0 ? default : tsSpan.Slice(pOff, pLen);
                    ReadOnlySpan<byte> elemLocal = tsSpan.Slice(lOff, lLen);
                    nsResolver.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> ns);

                    if (depth == 1)
                    {
                        if (!elemLocal.SequenceEqual("Timestamp"u8) || !ns.SequenceEqual(WsuNamespaceUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                    }
                    else if (depth == 2 && ns.SequenceEqual(WsuNamespaceUtf8))
                    {
                        if (elemLocal.SequenceEqual("Created"u8))
                        {
                            createdCount++;
                            if (createdCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 1;
                            activeText = new StringBuilder(32);
                        }
                        else if (elemLocal.SequenceEqual("Expires"u8))
                        {
                            expiresCount++;
                            if (expiresCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 2;
                            activeText = new StringBuilder(32);
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && activeText is not null)
                {
                    activeText.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && activeText is not null)
                    {
                        if (activeKind == 1) createdText = activeText.ToString().Trim();
                        else if (activeKind == 2) expiresText = activeText.ToString().Trim();
                        activeText = null;
                        activeKind = 0;
                    }
                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || string.IsNullOrEmpty(createdText) || string.IsNullOrEmpty(expiresText))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");

            if (!TryParseStrictUtcTimestamp(createdText, out DateTimeOffset createdUtc) ||
                !TryParseStrictUtcTimestamp(expiresText, out DateTimeOffset expiresUtc))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
            }

            if (expiresUtc < createdUtc || (expiresUtc - createdUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (createdUtc > AddSkewClamped(nowUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= AddSkewClamped(expiresUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_EXPIRED");

            return (createdUtc, expiresUtc);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(tsBytes);
        }
    }

    private static bool TryParseStrictUtcTimestamp(string text, out DateTimeOffset valueUtc)
    {
        // Require explicit timezone indicator ('Z' or +/-HH:MM) per WS-Security 1.1.1 §10.
        bool hasZone = text.EndsWith('Z') || text.EndsWith('z') ||
            (text.Length >= 6 && (text[^6] is '+' or '-') && text[^3] == ':');
        if (!hasZone)
        {
            valueUtc = default;
            return false;
        }

        try
        {
            valueUtc = XmlConvert.ToDateTimeOffset(text).ToUniversalTime();
            return true;
        }
        catch (FormatException)
        {
            valueUtc = default;
            return false;
        }
    }

    private static string ExtractVerifiedLeafElementText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string errorCode)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = 4,
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = false,
            }));

            int depth = 0;
            var sb = new StringBuilder(128);
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    depth++;
                    if (depth > 1)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    sb.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                more = reader.Read();
            }

            string value = sb.ToString().Trim();
            if (value.Length == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
            return value;
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static SoapEnvelopeLayout InspectSoapEnvelope(
        ReadOnlySpan<byte> utf8,
        XmlSecurityLimits limits,
        bool requireMustUnderstand,
        string? expectedSecurityHeaderRole,
        bool enforceSecurityHeaderRules,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<FrameInfo>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<AttrRef>(8);
        var seenWsuIds = new HashSet<string>(StringComparer.Ordinal);
        var seenSamlIds = new HashSet<string>(StringComparer.Ordinal);

        string envelopePrefix = string.Empty;
        string? envelopeWsuPrefix = null;
        var envelopeBoundPrefixes = new HashSet<string>(StringComparer.Ordinal);
        int envelopeNameEnd = -1;

        int headerCount = 0;
        int bodyCount = 0;
        int securityCount = 0;
        int timestampCount = 0;
        int actionCount = 0;
        int toCount = 0;
        int messageIdCount = 0;
        int relatesToCount = 0;
        int replyToCount = 0;
        int faultToCount = 0;
        int fromCount = 0;
        int directSigCount = 0;
        int unexpectedSigCount = 0;
        int directAssertionCount = 0;
        string? directAssertionSamlId = null;
        bool directAssertionHasNestedSig = false;
        int totalEncDataCount = 0;
        int totalEncKeyCount = 0;
        int bodyEncDataCount = 0;
        int bodyDirectChildCount = 0;
        bool bodyHasNonWhitespaceText = false;
        string? bodyEncDataType = null;

        ElementSpan? headerSpan = null;
        ElementSpan? bodySpan = null;
        ElementSpan? securitySpan = null;
        ElementSpan? timestampSpan = null;
        ElementSpan? actionSpan = null;
        ElementSpan? toSpan = null;
        ElementSpan? messageIdSpan = null;
        ElementSpan? relatesToSpan = null;
        ElementSpan? replyToSpan = null;
        ElementSpan? faultToSpan = null;
        ElementSpan? fromSpan = null;
        ElementSpan? directSigSpan = null;
        ElementSpan? directAssertionSpan = null;
        var referenceParams = new List<RefParamSpan>();

        long workUnits = 0;
        long maxWorkUnits = limits.MaxAggregateWorkUnits;
        int maxBindings = limits.MaxNamespaceBindings;
        long decodedChars = 0;
        int maxDecodedChars = limits.MaxDecodedCharacters;
        Span<byte> unescapeScratch = stackalloc byte[512];

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > maxWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();

                    int elemStart = checked((int)reader.TokenStartIndex);
                    int elemNameLen = reader.NameSpan.Length;
                    int elemNameEnd = elemStart + 1 + elemNameLen;
                    int elemPrefixLen = reader.PrefixSpan.Length;
                    int elemPrefixOff = elemStart + 1;
                    int elemLocalOff = elemPrefixLen > 0 ? elemPrefixOff + elemPrefixLen + 1 : elemPrefixOff;
                    int elemLocalLen = reader.LocalNameSpan.Length;
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > maxWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        ReadOnlySpan<byte> aPrefixSpan = reader.PrefixSpan;
                        ReadOnlySpan<byte> aLocalSpan = reader.LocalNameSpan;
                        ReadOnlySpan<byte> aValRaw = reader.ValueSpan;
                        bool aValEscaped = reader.ValueIsEscaped;

                        if (!aValEscaped)
                        {
                            decodedChars += Encoding.UTF8.GetCharCount(aValRaw);
                            if (decodedChars > maxDecodedChars)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
                        }
                        else
                        {
                            decodedChars += CountUnescapedUtf8Chars(aValRaw, XmlTokenType.Attribute, unescapeScratch);
                            if (decodedChars > maxDecodedChars)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
                        }

                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(aPrefixSpan, aLocalSpan, out ReadOnlySpan<byte> declaredPrefix))
                        {
                            if (nsResolver.BindingCount >= maxBindings)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
                            ReadOnlySpan<byte> declaredUri = DeclareUtf8Value(nsResolver, declaredPrefix, ref reader, unescapeScratch);
                            if (depth == 1 && !declaredPrefix.IsEmpty)
                            {
                                string pStr = Encoding.UTF8.GetString(declaredPrefix);
                                envelopeBoundPrefixes.Add(pStr);
                                if (envelopeWsuPrefix is null && declaredUri.SequenceEqual(WsuNamespaceUtf8))
                                    envelopeWsuPrefix = pStr;
                            }
                        }
                        else if (aLocalSpan.SequenceEqual("Id"u8) || aLocalSpan.SequenceEqual("ID"u8) ||
                                 aLocalSpan.SequenceEqual("mustUnderstand"u8) || aLocalSpan.SequenceEqual("role"u8) ||
                                 aLocalSpan.SequenceEqual("Type"u8) || aLocalSpan.SequenceEqual("IsReferenceParameter"u8))
                        {
                            int attrStart = checked((int)reader.TokenStartIndex);
                            int apLen = aPrefixSpan.Length;
                            int alOff = apLen > 0 ? attrStart + apLen + 1 : attrStart;
                            int valOff = 0;
                            if (!aValRaw.IsEmpty)
                                utf8.Overlaps(aValRaw, out valOff);
                            rawAttrs.Add(new AttrRef(attrStart, apLen, alOff, aLocalSpan.Length, valOff, aValRaw.Length, aValEscaped));
                        }
                    }

                    ReadOnlySpan<byte> elemPrefixSpan = elemPrefixLen == 0 ? default : utf8.Slice(elemPrefixOff, elemPrefixLen);
                    ReadOnlySpan<byte> elemLocalSpan = utf8.Slice(elemLocalOff, elemLocalLen);
                    nsResolver.TryLookupNamespace(elemPrefixSpan, isAttribute: false, out ReadOnlySpan<byte> ns);

                    string? wsuId = null;
                    string? samlId = null;
                    string? mustUnderstand = null;
                    string? soapRole = null;
                    string? typeAttr = null;
                    bool isReferenceParameter = false;

                    for (int i = 0; i < rawAttrs.Count; i++)
                    {
                        AttrRef ar = rawAttrs[i];
                        ReadOnlySpan<byte> aPrefix = ar.PrefixLen == 0 ? default : utf8.Slice(ar.PrefixOff, ar.PrefixLen);
                        ReadOnlySpan<byte> aLocal = utf8.Slice(ar.LocalOff, ar.LocalLen);
                        nsResolver.TryLookupNamespace(aPrefix, isAttribute: true, out ReadOnlySpan<byte> aNs);

                        if (aNs.SequenceEqual(WsuNamespaceUtf8) && aLocal.SequenceEqual("Id"u8))
                        {
                            string aVal = DecodeAttrString(utf8, ar, unescapeScratch);
                            if (string.IsNullOrWhiteSpace(aVal) || !seenWsuIds.Add(aVal))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_WSU_ID");
                            if (seenWsuIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                            wsuId = aVal;
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("ID"u8))
                        {
                            string aVal = DecodeAttrString(utf8, ar, unescapeScratch);
                            if (!seenSamlIds.Add(aVal))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_SAML_ID");
                            if (seenSamlIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                            samlId = aVal;
                        }
                        else if (aNs.SequenceEqual(WsaNamespaceUtf8) && aLocal.SequenceEqual("IsReferenceParameter"u8))
                        {
                            string aVal = DecodeAttrString(utf8, ar, unescapeScratch);
                            if (string.Equals(aVal, "true", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(aVal, "1", StringComparison.Ordinal))
                            {
                                isReferenceParameter = true;
                            }
                        }
                        else if (aNs.SequenceEqual(Soap12NamespaceUtf8))
                        {
                            if (aLocal.SequenceEqual("mustUnderstand"u8))
                                mustUnderstand = DecodeAttrString(utf8, ar, unescapeScratch);
                            else if (aLocal.SequenceEqual("role"u8))
                                soapRole = DecodeAttrString(utf8, ar, unescapeScratch);
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("Type"u8))
                        {
                            typeAttr = DecodeAttrString(utf8, ar, unescapeScratch);
                        }
                    }

                    SlotKind slot = SlotKind.None;
                    SlotKind parentSlot = stack.Count > 0 ? stack[^1].Slot : SlotKind.None;
                    bool insideAssertion = stack.Count > 0 && stack[^1].InsideAssertion;

                    if (depth == 1)
                    {
                        if (ns.SequenceEqual(Soap11NamespaceUtf8) && elemLocalSpan.SequenceEqual("Envelope"u8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_SOAP11_UNSUPPORTED");
                        if (!ns.SequenceEqual(Soap12NamespaceUtf8) || !elemLocalSpan.SequenceEqual("Envelope"u8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_NOT_SOAP12_ENVELOPE");

                        envelopePrefix = elemPrefixLen == 0 ? string.Empty : Encoding.UTF8.GetString(elemPrefixSpan);
                        envelopeNameEnd = elemNameEnd;
                    }
                    else if (depth == 2 && ns.SequenceEqual(Soap12NamespaceUtf8))
                    {
                        if (elemLocalSpan.SequenceEqual("Header"u8))
                        {
                            headerCount++;
                            if (headerCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MULTIPLE_HEADERS");
                            slot = SlotKind.Header;
                        }
                        else if (elemLocalSpan.SequenceEqual("Body"u8))
                        {
                            bodyCount++;
                            if (bodyCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MULTIPLE_BODIES");
                            slot = SlotKind.Body;
                        }
                    }
                    else if (depth == 3 && parentSlot == SlotKind.Body)
                    {
                        bodyDirectChildCount++;
                        if (ns.SequenceEqual(XmlEncNamespaceUtf8) && elemLocalSpan.SequenceEqual("EncryptedData"u8))
                        {
                            bodyEncDataCount++;
                            bodyEncDataType = typeAttr;
                        }
                    }
                    else if (depth == 3 && parentSlot == SlotKind.Header)
                    {
                        if (ns.SequenceEqual(WsseNamespaceUtf8) && elemLocalSpan.SequenceEqual("Security"u8))
                        {
                            securityCount++;
                            if (securityCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_SECURITY_HEADER");

                            if (enforceSecurityHeaderRules)
                            {
                                if (requireMustUnderstand &&
                                    !string.Equals(mustUnderstand, "1", StringComparison.Ordinal) &&
                                    !string.Equals(mustUnderstand, "true", StringComparison.Ordinal))
                                {
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MUST_UNDERSTAND_REQUIRED");
                                }

                                if (expectedSecurityHeaderRole is null)
                                {
                                    if (soapRole is not null)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                                }
                                else if (!string.Equals(soapRole, expectedSecurityHeaderRole, StringComparison.Ordinal))
                                {
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                                }
                            }
                            slot = SlotKind.Security;
                        }
                        else if (ns.SequenceEqual(WsaNamespaceUtf8))
                        {
                            if (elemLocalSpan.SequenceEqual("Action"u8))
                            {
                                actionCount++;
                                if (actionCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_ACTION");
                                slot = SlotKind.Action;
                            }
                            else if (elemLocalSpan.SequenceEqual("To"u8))
                            {
                                toCount++;
                                if (toCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_TO");
                                slot = SlotKind.To;
                            }
                            else if (elemLocalSpan.SequenceEqual("MessageID"u8))
                            {
                                messageIdCount++;
                                if (messageIdCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_MESSAGE_ID");
                                slot = SlotKind.MessageId;
                            }
                            else if (elemLocalSpan.SequenceEqual("RelatesTo"u8))
                            {
                                relatesToCount++;
                                if (relatesToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_RELATES_TO");
                                slot = SlotKind.RelatesTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("ReplyTo"u8))
                            {
                                replyToCount++;
                                if (replyToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_REPLY_TO");
                                slot = SlotKind.ReplyTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("FaultTo"u8))
                            {
                                faultToCount++;
                                if (faultToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_FAULT_TO");
                                slot = SlotKind.FaultTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("From"u8))
                            {
                                fromCount++;
                                if (fromCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_FROM");
                                slot = SlotKind.From;
                            }
                        }
                        else if (isReferenceParameter)
                        {
                            slot = SlotKind.ReferenceParameter;
                        }
                    }
                    else if (depth == 4 && parentSlot == SlotKind.Security)
                    {
                        if (ns.SequenceEqual(WsuNamespaceUtf8) && elemLocalSpan.SequenceEqual("Timestamp"u8))
                        {
                            timestampCount++;
                            if (timestampCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_TIMESTAMP");
                            slot = SlotKind.Timestamp;
                        }
                        else if (ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("Signature"u8))
                        {
                            directSigCount++;
                            if (directSigCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_MULTIPLE_SIGNATURES");
                            slot = SlotKind.DirectSignature;
                        }
                        else if (ns.SequenceEqual(Saml2NamespaceUtf8) && elemLocalSpan.SequenceEqual("Assertion"u8))
                        {
                            directAssertionCount++;
                            if (directAssertionCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_MULTIPLE_ASSERTIONS");
                            slot = SlotKind.DirectAssertion;
                            directAssertionSamlId = samlId;
                            insideAssertion = true;
                        }
                    }

                    // Track global encryption / misplaced signature / misplaced assertion occurrences.
                    if (ns.SequenceEqual(XmlEncNamespaceUtf8))
                    {
                        if (elemLocalSpan.SequenceEqual("EncryptedData"u8))
                            totalEncDataCount++;
                        else if (elemLocalSpan.SequenceEqual("EncryptedKey"u8))
                            totalEncKeyCount++;
                    }
                    else if (ns.SequenceEqual(XmlDsigNamespaceUtf8) &&
                        elemLocalSpan.SequenceEqual("Signature"u8) &&
                        slot != SlotKind.DirectSignature)
                    {
                        // Only a direct child of a direct <wsse:Security>/<saml:Assertion> is permitted as a nested token signature.
                        if (depth == 5 && parentSlot == SlotKind.DirectAssertion && insideAssertion)
                            directAssertionHasNestedSig = true;
                        else
                            unexpectedSigCount++;
                    }
                    else if (ns.SequenceEqual(Saml2NamespaceUtf8) &&
                        elemLocalSpan.SequenceEqual("Assertion"u8) &&
                        slot != SlotKind.DirectAssertion)
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISPLACED_ASSERTION");
                    }
                    else if (ns.SequenceEqual(WsseNamespaceUtf8) &&
                        elemLocalSpan.SequenceEqual("Security"u8) &&
                        slot != SlotKind.Security)
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISPLACED_SECURITY_HEADER");
                    }

                    string? rawQName = slot != SlotKind.None ? Encoding.UTF8.GetString(utf8.Slice(elemStart + 1, elemNameLen)) : null;
                    XmlExpandedName? refParamName = slot == SlotKind.ReferenceParameter
                        ? new XmlExpandedName(Encoding.UTF8.GetString(elemLocalSpan), ns.IsEmpty ? string.Empty : Encoding.UTF8.GetString(ns))
                        : null;
                    stack.Add(new FrameInfo(elemStart, elemNameEnd, rawQName, wsuId, slot, insideAssertion, refParamName));
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    if (stack.Count == 2 && stack[^1].Slot == SlotKind.Body)
                    {
                        if (!IsAllXmlWhitespace(reader.ValueSpan))
                            bodyHasNonWhitespaceText = true;
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth > 0)
                    {
                        FrameInfo frame = stack[depth - 1];
                        stack.RemoveAt(depth - 1);

                        if (frame.Slot != SlotKind.None)
                        {
                            int endOff = checked((int)reader.BytesConsumed);
                            bool isSelfClosing = endOff >= 2 && utf8[endOff - 2] == (byte)'/' && utf8[endOff - 1] == (byte)'>';
                            var span = new ElementSpan(frame.StartOffset, frame.NameEndOffset, endOff, isSelfClosing, frame.RawQName!, frame.WsuId);
                            switch (frame.Slot)
                            {
                                case SlotKind.Header: headerSpan = span; break;
                                case SlotKind.Body: bodySpan = span; break;
                                case SlotKind.Security: securitySpan = span; break;
                                case SlotKind.Timestamp: timestampSpan = span; break;
                                case SlotKind.Action: actionSpan = span; break;
                                case SlotKind.To: toSpan = span; break;
                                case SlotKind.MessageId: messageIdSpan = span; break;
                                case SlotKind.RelatesTo: relatesToSpan = span; break;
                                case SlotKind.ReplyTo: replyToSpan = span; break;
                                case SlotKind.FaultTo: faultToSpan = span; break;
                                case SlotKind.From: fromSpan = span; break;
                                case SlotKind.ReferenceParameter: referenceParams.Add(new RefParamSpan(frame.ExpandedName!, span)); break;
                                case SlotKind.DirectSignature: directSigSpan = span; break;
                                case SlotKind.DirectAssertion: directAssertionSpan = span; break;
                            }
                        }

                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NotSupportedException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (bodyCount != 1 || bodySpan is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_OR_AMBIGUOUS_BODY");

        return new SoapEnvelopeLayout(
            envelopePrefix,
            envelopeWsuPrefix,
            envelopeBoundPrefixes,
            envelopeNameEnd,
            headerSpan,
            bodySpan,
            securitySpan,
            timestampSpan,
            actionSpan,
            toSpan,
            messageIdSpan,
            relatesToSpan,
            replyToSpan,
            faultToSpan,
            fromSpan,
            referenceParams,
            directSigSpan,
            directAssertionSpan,
            directAssertionSamlId,
            directAssertionHasNestedSig,
            timestampCount,
            directSigCount,
            unexpectedSigCount,
            totalEncDataCount,
            totalEncKeyCount,
            bodyEncDataCount,
            bodyDirectChildCount,
            bodyHasNonWhitespaceText,
            bodyEncDataType);
    }

    private static X509Certificate2? FindVerifiedSignerCertificate(
        IXmlSignerTrustPolicy trustPolicy,
        string expectedThumbprintSha256)
    {
        IReadOnlyList<X509Certificate2>? candidates = trustPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        if (candidates is null)
            return null;
        for (int i = 0; i < candidates.Count; i++)
        {
            X509Certificate2? candidate = candidates[i];
            if (candidate is not null &&
                string.Equals(candidate.GetCertHashString(HashAlgorithmName.SHA256), expectedThumbprintSha256, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }
        return null;
    }

    private static string ExtractVerifiedEprAddress(VerifiedXmlSelection selection, XmlSecurityLimits limits, string failureCode)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = limits.MaxDepth,
                MaxAttributes = limits.MaxAttributesPerElement,
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
            int depth = 0;
            bool inAddress = false;
            int addressCount = 0;
            var sb = new StringBuilder(64);
            string? address = null;
            Span<byte> unescapeScratch = stackalloc byte[256];
            ReadOnlySpan<byte> span = bytes;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (inAddress)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, failureCode);

                    depth++;
                    nsResolver.PushScope();
                    int elemStart = checked((int)reader.TokenStartIndex);
                    int pLen = reader.PrefixSpan.Length;
                    int lLen = reader.LocalNameSpan.Length;
                    int pOff = elemStart + 1;
                    int lOff = pLen > 0 ? pOff + pLen + 1 : pOff;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declPrefix))
                            DeclareUtf8Value(nsResolver, declPrefix, ref reader, unescapeScratch);
                    }

                    ReadOnlySpan<byte> elemPrefix = pLen == 0 ? default : span.Slice(pOff, pLen);
                    ReadOnlySpan<byte> elemLocal = span.Slice(lOff, lLen);
                    nsResolver.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> ns);

                    if (depth == 2 && ns.SequenceEqual(WsaNamespaceUtf8) && elemLocal.SequenceEqual("Address"u8))
                    {
                        addressCount++;
                        if (addressCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, failureCode);
                        inAddress = true;
                        sb.Clear();
                    }
                    continue;
                }

                if (depth == 2 && inAddress && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    sb.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && inAddress)
                    {
                        address = sb.ToString().Trim();
                        inAddress = false;
                    }
                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            if (addressCount != 1 || string.IsNullOrWhiteSpace(address))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, failureCode);
            return address;
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (NotSupportedException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static ClaimsPrincipal CreateSignerPrincipal(XmlVerifiedSigner signer, string authenticationType)
    {
        var claims = new List<Claim>(3)
        {
            new(ClaimTypes.Thumbprint, signer.ThumbprintSha256, ClaimValueTypes.String, signer.Subject ?? signer.ThumbprintSha256),
        };
        if (!string.IsNullOrEmpty(signer.Subject))
        {
            claims.Add(new(ClaimTypes.X500DistinguishedName, signer.Subject, ClaimValueTypes.String, signer.Subject));
            claims.Add(new(ClaimTypes.Name, signer.Subject, ClaimValueTypes.String, signer.Subject));
        }
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    private static void AddWsuIdIfMissing(List<ByteEdit> edits, ElementSpan elem, string wsuPrefix, string idPrefix)
    {
        if (!string.IsNullOrEmpty(elem.WsuId))
            return;
        string id = idPrefix + Guid.NewGuid().ToString("N");
        edits.Add(new ByteEdit(elem.NameEndOffset, elem.NameEndOffset, Encoding.UTF8.GetBytes($" {wsuPrefix}:Id=\"{id}\"")));
    }

    private static byte[] ApplyByteEdits(ReadOnlySpan<byte> source, List<ByteEdit> edits)
    {
        if (edits.Count == 0)
            return source.ToArray();

        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int totalLen = source.Length;
        for (int i = 0; i < edits.Count; i++)
            totalLen += edits[i].Replacement.Length - (edits[i].End - edits[i].Start);

        byte[] output = new byte[totalLen];
        int srcPos = 0;
        int dstPos = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            ByteEdit e = edits[i];
            int chunk = e.Start - srcPos;
            if (chunk > 0)
            {
                source.Slice(srcPos, chunk).CopyTo(output.AsSpan(dstPos));
                dstPos += chunk;
            }
            if (e.Replacement.Length > 0)
            {
                e.Replacement.CopyTo(output.AsSpan(dstPos));
                dstPos += e.Replacement.Length;
            }
            srcPos = e.End;
        }
        int tail = source.Length - srcPos;
        if (tail > 0)
            source.Slice(srcPos, tail).CopyTo(output.AsSpan(dstPos));
        return output;
    }

    private static byte[] RemoveByteRange(ReadOnlySpan<byte> source, int start, int end)
    {
        byte[] result = new byte[source.Length - (end - start)];
        source[..start].CopyTo(result);
        source[end..].CopyTo(result.AsSpan(start));
        return result;
    }

    private static byte[] InsertBytesAt(ReadOnlySpan<byte> source, int offset, ReadOnlySpan<byte> insertion)
    {
        byte[] result = new byte[source.Length + insertion.Length];
        source[..offset].CopyTo(result);
        insertion.CopyTo(result.AsSpan(offset));
        source[offset..].CopyTo(result.AsSpan(offset + insertion.Length));
        return result;
    }

    private static bool ContainsOrdinal(IReadOnlyList<string> list, string target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], target, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsAllXmlWhitespace(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return false;
        }
        return true;
    }

    private static ReadOnlySpan<byte> Soap11NamespaceUtf8 => "http://schemas.xmlsoap.org/soap/envelope/"u8;
    private static ReadOnlySpan<byte> Soap12NamespaceUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsaNamespaceUtf8 => "http://www.w3.org/2005/08/addressing"u8;
    private static ReadOnlySpan<byte> Saml2NamespaceUtf8 => "urn:oasis:names:tc:SAML:2.0:assertion"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;

    private static ReadOnlySpan<byte> DeclareUtf8Value(
        Utf8XmlNamespaceResolver nsResolver,
        scoped ReadOnlySpan<byte> declaredPrefix,
        ref Utf8XmlReader reader,
        scoped Span<byte> scratch)
    {
        ReadOnlySpan<byte> raw = reader.ValueSpan;
        if (!reader.ValueIsEscaped)
        {
            nsResolver.Declare(declaredPrefix, raw);
            nsResolver.GetBinding(nsResolver.BindingCount - 1, out _, out _, out ReadOnlySpan<byte> stored);
            return stored;
        }

        byte[]? rented = raw.Length > scratch.Length ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : scratch;
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, dest, out int written))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
            nsResolver.Declare(declaredPrefix, dest[..written]);
            nsResolver.GetBinding(nsResolver.BindingCount - 1, out _, out _, out ReadOnlySpan<byte> storedUri);
            return storedUri;
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static int CountUnescapedUtf8Chars(ReadOnlySpan<byte> raw, XmlTokenType tokenType, Span<byte> scratch)
    {
        byte[]? rented = raw.Length > scratch.Length ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : scratch;
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, dest, out int written))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
            return Encoding.UTF8.GetCharCount(dest[..written]);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static string DecodeAttrString(ReadOnlySpan<byte> utf8, AttrRef ar, Span<byte> scratch)
    {
        if (ar.ValLen == 0) return string.Empty;
        ReadOnlySpan<byte> raw = utf8.Slice(ar.ValOff, ar.ValLen);
        if (!ar.ValEscaped)
            return Encoding.UTF8.GetString(raw);
        byte[]? rented = raw.Length > scratch.Length ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : scratch;
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, dest, out int written))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
            return Encoding.UTF8.GetString(dest[..written]);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew) =>
        DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;

    private static string ChooseUnusedPrefix(string preferred, HashSet<string> usedPrefixes)
    {
        if (!usedPrefixes.Contains(preferred))
            return preferred;
        const string fallbackBase = "stxwsu";
        if (!usedPrefixes.Contains(fallbackBase))
            return fallbackBase;
        for (int i = 0; ; i++)
        {
            string candidate = fallbackBase + i.ToString(CultureInfo.InvariantCulture);
            if (!usedPrefixes.Contains(candidate))
                return candidate;
        }
    }

    private static byte[] BuildTimestampFragmentUtf8(
        string wsuPrefix,
        string tsId,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresUtc)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        int innerStart;
        int innerEnd;
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 8, maxNameLength: 256, maxAttributes: 8, maxDocumentBytes: 64 * 1024, namespaceMode: true))
        {
            // Scope wrapper supplies inherited envelope xmlns:wsu without emitting a redundant xmlns on <wsu:Timestamp>.
            writer.StartElement("_");
            writer.Attribute("xmlns:" + wsuPrefix, WsuNamespace);
            writer.Text(string.Empty);
            innerStart = buffer.WrittenCount;

            writer.StartElement(wsuPrefix + ":Timestamp");
            writer.Attribute(wsuPrefix + ":Id", tsId);
            writer.StartElement(wsuPrefix + ":Created");
            writer.Text(nowUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            writer.EndElement();
            writer.StartElement(wsuPrefix + ":Expires");
            writer.Text(expiresUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            writer.EndElement();
            writer.EndElement();
            innerEnd = buffer.WrittenCount;

            writer.EndElement();
            writer.Complete();
        }

        return buffer.WrittenSpan[innerStart..innerEnd].ToArray();
    }

    private static byte[] BuildSecurityElementFragmentUtf8(
        string envelopePrefix,
        string soapPrefix,
        string wsuPrefix,
        string? expectedRole,
        ReadOnlySpan<byte> timestampUtf8)
    {
        var buffer = new ArrayBufferWriter<byte>(timestampUtf8.Length + 256);
        int innerStart;
        int innerEnd;
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 8, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 64 * 1024, namespaceMode: true))
        {
            writer.StartElement("_");
            if (envelopePrefix.Length > 0)
                writer.Attribute("xmlns:" + envelopePrefix, Soap12Namespace);
            writer.Attribute("xmlns:" + wsuPrefix, WsuNamespace);
            writer.Text(string.Empty);
            innerStart = buffer.WrittenCount;

            writer.StartElement("wsse:Security");
            writer.Attribute("xmlns:wsse", WsseNamespace);
            if (envelopePrefix.Length == 0)
                writer.Attribute("xmlns:s", Soap12Namespace);
            writer.Attribute(soapPrefix + ":mustUnderstand", "1");
            if (expectedRole is not null)
                writer.Attribute(soapPrefix + ":role", expectedRole);
            writer.WriteRawUtf8(timestampUtf8);
            writer.EndElement();
            innerEnd = buffer.WrittenCount;

            writer.EndElement();
            writer.Complete();
        }

        return buffer.WrittenSpan[innerStart..innerEnd].ToArray();
    }

    private static byte[] BuildHeaderElementFragmentUtf8(
        string envelopePrefix,
        string soapPrefix,
        string wsuPrefix,
        ReadOnlySpan<byte> securityElementUtf8)
    {
        var buffer = new ArrayBufferWriter<byte>(securityElementUtf8.Length + 128);
        int innerStart;
        int innerEnd;
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 12, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 64 * 1024, namespaceMode: true))
        {
            writer.StartElement("_");
            if (envelopePrefix.Length > 0)
                writer.Attribute("xmlns:" + envelopePrefix, Soap12Namespace);
            writer.Attribute("xmlns:" + wsuPrefix, WsuNamespace);
            writer.Text(string.Empty);
            innerStart = buffer.WrittenCount;

            if (envelopePrefix.Length > 0)
            {
                writer.StartElement(soapPrefix + ":Header");
            }
            else
            {
                writer.StartElement("Header");
                writer.Attribute("xmlns", Soap12Namespace);
            }
            writer.WriteRawUtf8(securityElementUtf8);
            writer.EndElement();
            innerEnd = buffer.WrittenCount;

            writer.EndElement();
            writer.Complete();
        }

        return buffer.WrittenSpan[innerStart..innerEnd].ToArray();
    }

    private static byte[] WrapSelfClosingReplacementUtf8(ReadOnlySpan<byte> innerUtf8, string rawQName)
    {
        int qNameBytes = Encoding.UTF8.GetByteCount(rawQName);
        byte[] result = new byte[1 + innerUtf8.Length + 2 + qNameBytes + 1];
        result[0] = (byte)'>';
        innerUtf8.CopyTo(result.AsSpan(1));
        int closeOff = 1 + innerUtf8.Length;
        result[closeOff] = (byte)'<';
        result[closeOff + 1] = (byte)'/';
        Encoding.UTF8.GetBytes(rawQName, result.AsSpan(closeOff + 2, qNameBytes));
        result[^1] = (byte)'>';
        return result;
    }

    private enum SlotKind
    {
        None = 0,
        Header,
        Body,
        Security,
        Timestamp,
        Action,
        To,
        MessageId,
        RelatesTo,
        ReplyTo,
        FaultTo,
        From,
        ReferenceParameter,
        DirectSignature,
        DirectAssertion,
    }

    private readonly record struct AttrRef(
        int PrefixOff,
        int PrefixLen,
        int LocalOff,
        int LocalLen,
        int ValOff,
        int ValLen,
        bool ValEscaped);

    private readonly record struct FrameInfo(
        int StartOffset,
        int NameEndOffset,
        string? RawQName,
        string? WsuId,
        SlotKind Slot,
        bool InsideAssertion,
        XmlExpandedName? ExpandedName = null);

    private sealed record ElementSpan(
        int StartOffset,
        int NameEndOffset,
        int EndOffset,
        bool IsSelfClosing,
        string RawQName,
        string? WsuId);

    private sealed record RefParamSpan(XmlExpandedName ExpandedName, ElementSpan Span);

    private sealed record SoapEnvelopeLayout(
        string EnvelopePrefix,
        string? EnvelopeWsuPrefix,
        HashSet<string> EnvelopeBoundPrefixes,
        int EnvelopeNameEnd,
        ElementSpan? Header,
        ElementSpan Body,
        ElementSpan? Security,
        ElementSpan? Timestamp,
        ElementSpan? Action,
        ElementSpan? To,
        ElementSpan? MessageId,
        ElementSpan? RelatesTo,
        ElementSpan? ReplyTo,
        ElementSpan? FaultTo,
        ElementSpan? From,
        List<RefParamSpan> ReferenceParameters,
        ElementSpan? DirectSecuritySignature,
        ElementSpan? DirectAssertion,
        string? DirectAssertionSamlId,
        bool DirectAssertionHasNestedSignature,
        int TimestampCount,
        int DirectSecuritySignatureCount,
        int UnexpectedSignatureCount,
        int TotalEncryptedDataCount,
        int TotalEncryptedKeyCount,
        int BodyEncryptedDataCount,
        int BodyDirectChildElementCount,
        bool BodyHasNonWhitespaceText,
        string? BodyEncryptedDataType);

    private readonly record struct ByteEdit(int Start, int End, byte[] Replacement);
}

internal sealed class WsSecurityStageException(XmlSecurityException inner, string stage, string? replayKeyHash)
    : Exception(inner.Message, inner)
{
    internal XmlSecurityException InnerSecurityException { get; } = inner;
    internal string Stage { get; } = stage;
    internal string? ReplayKeyHash { get; } = replayKeyHash;
}
