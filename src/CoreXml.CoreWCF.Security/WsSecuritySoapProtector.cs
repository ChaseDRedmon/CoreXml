using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Internal;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Owned, disposable result of <see cref="WsSecuritySoapProtector.ValidateAsync"/> containing the verified
/// <see cref="AuthenticatedWsSecurityContext"/>, the verified (and decrypted, when encrypted) SOAP 1.2 envelope bytes,
/// and the canonical verified <c>s:Body</c> bytes. Disposing zeros all held XML buffers.
/// </summary>
public sealed class ValidatedSoapEnvelope : IDisposable
{
    private byte[]? _envelopeUtf8;
    private byte[]? _verifiedBodyUtf8;
    private byte[][]? _verifiedHeaderElementsUtf8;
    private readonly XmlSecurityLimits _limits;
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
            return _envelopeUtf8;
        }
    }

    /// <summary>Gets the canonical verified UTF-8 <c>s:Body</c> element bytes directly from the verified XMLDSig selection.</summary>
    public ReadOnlyMemory<byte> VerifiedBodyUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _verifiedBodyUtf8;
        }
    }

    internal ValidatedSoapEnvelope(
        AuthenticatedWsSecurityContext context,
        byte[] envelopeUtf8,
        byte[] verifiedBodyUtf8,
        int securityStart,
        int securityEnd,
        byte[][]? verifiedHeaderElementsUtf8 = null,
        XmlSecurityLimits? limits = null)
    {
        Context = context;
        _envelopeUtf8 = envelopeUtf8;
        _verifiedBodyUtf8 = verifiedBodyUtf8;
        _verifiedHeaderElementsUtf8 = verifiedHeaderElementsUtf8 ?? [];
        _limits = limits ?? XmlSecurityLimits.Default;
        _securityStart = securityStart;
        _securityEnd = securityEnd;
    }

    /// <summary>
    /// Returns a reconstructed canonical UTF-8 SOAP envelope (matching <see cref="AuthenticatedWsSecurityContext.DetectedSoapVersion"/>)
    /// ready for CoreWCF dispatch, containing strictly the SOAP envelope namespace declaration (stripping untrusted ancestor
    /// <c>xmlns:*</c> bindings), canonical verified headers (comments stripped), optionally the
    /// canonicalized <c>wsse:Security</c> header, and the canonical verified <c>s:Body</c>.
    /// Callers should zero the returned buffer once dispatch completes.
    /// </summary>
    public byte[] CreateDispatchEnvelopeUtf8(bool stripVerifiedSecurityHeader = true, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] src = _envelopeUtf8!;
        byte[] body = _verifiedBodyUtf8!;
        byte[][] headers = _verifiedHeaderElementsUtf8!;

        bool isSoap11 = Context.DetectedSoapVersion == SoapEnvelopeVersions.Soap11;
        ReadOnlySpan<byte> envStart = isSoap11
            ? "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">"u8
            : "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\">"u8;
        ReadOnlySpan<byte> hdrStart = "<s:Header>"u8;
        ReadOnlySpan<byte> hdrEnd = "</s:Header>"u8;
        ReadOnlySpan<byte> envEnd = "</s:Envelope>"u8;

        byte[]? canonicalSecurity = null;
        try
        {
            if (!stripVerifiedSecurityHeader && _securityStart >= 0 && _securityEnd > _securityStart && _securityEnd <= src.Length)
            {
                canonicalSecurity = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
                    src,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                        TargetSelector = WsSecuritySoapProtector.GetSecurityParentSelector(Context.DetectedSoapVersion),
                        Limits = _limits,
                    },
                    cancellationToken);
            }

            bool emitHeader = headers.Length > 0 || canonicalSecurity is not null;
            int totalLen = envStart.Length + body.Length + envEnd.Length;
            if (emitHeader)
            {
                totalLen += hdrStart.Length + hdrEnd.Length;
                for (int i = 0; i < headers.Length; i++)
                    totalLen += headers[i].Length;
                if (canonicalSecurity is not null)
                    totalLen += canonicalSecurity.Length;
            }

            byte[] output = new byte[totalLen];
            int offset = 0;
            envStart.CopyTo(output.AsSpan(offset));
            offset += envStart.Length;
            if (emitHeader)
            {
                hdrStart.CopyTo(output.AsSpan(offset));
                offset += hdrStart.Length;
                for (int i = 0; i < headers.Length; i++)
                {
                    headers[i].CopyTo(output.AsSpan(offset));
                    offset += headers[i].Length;
                }
                if (canonicalSecurity is not null)
                {
                    canonicalSecurity.CopyTo(output.AsSpan(offset));
                    offset += canonicalSecurity.Length;
                }
                hdrEnd.CopyTo(output.AsSpan(offset));
                offset += hdrEnd.Length;
            }
            body.CopyTo(output.AsSpan(offset));
            offset += body.Length;
            envEnd.CopyTo(output.AsSpan(offset));
            return output;
        }
        finally
        {
            if (canonicalSecurity is not null)
                CryptographicOperations.ZeroMemory(canonicalSecurity);
        }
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
        if (_verifiedHeaderElementsUtf8 is not null)
        {
            for (int i = 0; i < _verifiedHeaderElementsUtf8.Length; i++)
                CryptographicOperations.ZeroMemory(_verifiedHeaderElementsUtf8[i]);
            _verifiedHeaderElementsUtf8 = null;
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
    internal const string SoapVersionMismatchFailureCode = "CXML_WSSEC_SOAP_VERSION_MISMATCH";
    internal const string UnrecognizedMustUnderstandFailureCode = "CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";
    private const string ExcC14nUri = "http://www.w3.org/2001/10/xml-exc-c14n#";

    private sealed class SoapTargetSelectors
    {
        internal readonly XmlExpandedName EnvelopeName;
        internal readonly XmlExpandedName HeaderName;
        internal readonly XmlExpandedName BodyName;
        internal readonly XmlTargetSelector SecurityParentSelector;
        internal readonly XmlTargetSelector TimestampTargetSelector;
        internal readonly XmlTargetSelector BodyTargetSelector;
        internal readonly XmlTargetSelector ActionTargetSelector;
        internal readonly XmlTargetSelector ToTargetSelector;
        internal readonly XmlTargetSelector MessageIdTargetSelector;
        internal readonly XmlTargetSelector RelatesToTargetSelector;
        internal readonly XmlTargetSelector ReplyToTargetSelector;
        internal readonly XmlTargetSelector FaultToTargetSelector;
        internal readonly XmlTargetSelector FromTargetSelector;
        internal readonly XmlTargetSelector AssertionTargetSelector;
        internal readonly XmlTargetSelector AssertionParentSelector;

        internal SoapTargetSelectors(string soapNamespace)
        {
            EnvelopeName = new("Envelope", soapNamespace);
            HeaderName = new("Header", soapNamespace);
            BodyName = new("Body", soapNamespace);

            var securityName = new XmlExpandedName("Security", WsseNamespace);
            var timestampName = new XmlExpandedName("Timestamp", WsuNamespace);
            var actionName = new XmlExpandedName("Action", WsaNamespace);
            var toName = new XmlExpandedName("To", WsaNamespace);
            var messageIdName = new XmlExpandedName("MessageID", WsaNamespace);
            var relatesToName = new XmlExpandedName("RelatesTo", WsaNamespace);
            var replyToName = new XmlExpandedName("ReplyTo", WsaNamespace);
            var faultToName = new XmlExpandedName("FaultTo", WsaNamespace);
            var fromName = new XmlExpandedName("From", WsaNamespace);
            var assertionName = new XmlExpandedName("Assertion", Saml2Namespace);

            SecurityParentSelector = XmlTargetSelector.ForElement(securityName, [EnvelopeName, HeaderName]);
            TimestampTargetSelector = XmlTargetSelector.ForIdentifiedElement(timestampName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName, securityName]);
            BodyTargetSelector = XmlTargetSelector.ForIdentifiedElement(BodyName, XmlIdAttributeRule.WsuId, [EnvelopeName]);
            ActionTargetSelector = XmlTargetSelector.ForIdentifiedElement(actionName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            ToTargetSelector = XmlTargetSelector.ForIdentifiedElement(toName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            MessageIdTargetSelector = XmlTargetSelector.ForIdentifiedElement(messageIdName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            RelatesToTargetSelector = XmlTargetSelector.ForIdentifiedElement(relatesToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            ReplyToTargetSelector = XmlTargetSelector.ForIdentifiedElement(replyToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            FaultToTargetSelector = XmlTargetSelector.ForIdentifiedElement(faultToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            FromTargetSelector = XmlTargetSelector.ForIdentifiedElement(fromName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
            AssertionTargetSelector = XmlTargetSelector.ForIdentifiedElement(assertionName, XmlIdAttributeRule.SamlId, [EnvelopeName, HeaderName, securityName]);
            AssertionParentSelector = XmlTargetSelector.ForElement(assertionName, [EnvelopeName, HeaderName, securityName]);
        }
    }

    private static readonly SoapTargetSelectors s_soap12 = new(Soap12Namespace);
    private static readonly SoapTargetSelectors s_soap11 = new(Soap11Namespace);

    internal static XmlTargetSelector GetSecurityParentSelector(SoapEnvelopeVersions soapVersion) =>
        soapVersion == SoapEnvelopeVersions.Soap11
            ? s_soap11.SecurityParentSelector
            : s_soap12.SecurityParentSelector;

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
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SigningCredentials, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.EncryptionRecipient is null)
            throw new ArgumentException("EncryptionRecipient is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.TimestampLifetime <= TimeSpan.Zero || options.TimestampLifetime > options.Profile.MaxTimestampLifetime)
            throw new ArgumentOutOfRangeException(nameof(options), "TimestampLifetime must be positive and within Profile.MaxTimestampLifetime.");

        if (soap12EnvelopeUtf8.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WSSEC_EMPTY_INPUT");
        if (soap12EnvelopeUtf8.Length > options.Limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        using XmlSecurityAdmissionLease? lease = options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        SoapEnvelopeLayout layout = InspectSoapEnvelope(
            soap12EnvelopeUtf8.Span,
            options.Limits,
            options.Profile,
            enforceSecurityHeaderRules: false,
            forProtection: true,
            out _,
            cancellationToken);

        bool isSoap11 = layout.DetectedSoapVersion == SoapEnvelopeVersions.Soap11;
        SoapTargetSelectors selectors = isSoap11 ? s_soap11 : s_soap12;

        if (layout.DirectSecuritySignatureCount > 0 || layout.UnexpectedSignatureCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_ALREADY_SIGNED");
        if (layout.TotalEncryptedDataCount > 0 || layout.TotalEncryptedKeyCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_ALREADY_ENCRYPTED");
        if (layout.TimestampCount > 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_DUPLICATE_TIMESTAMP");

        // Verify required WS-Addressing headers exist before modifying envelope.
        if (options.Profile.RequireActionHeader && layout.Action is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_ACTION_HEADER");
        if (options.Profile.RequireToHeader && layout.To is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_TO_HEADER");
        if (options.Profile.RequireMessageIdHeader && layout.MessageId is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_MESSAGE_ID_HEADER");
        if (options.Profile.RequireRelatesToHeader && layout.RelatesTo is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_RELATES_TO_HEADER");

        bool coverAction = options.Profile.RequireActionHeader || layout.Action is not null;
        bool coverTo = options.Profile.RequireToHeader || layout.To is not null;
        bool coverMessageId = options.Profile.RequireMessageIdHeader || layout.MessageId is not null;
        bool coverRelatesTo = options.Profile.RequireRelatesToHeader || (options.Profile.SignRelatesToWhenPresent && layout.RelatesTo is not null);
        bool coverReplyTo = options.Profile.SignReplyToWhenPresent && layout.ReplyTo is not null;
        bool coverFaultTo = options.Profile.SignFaultToWhenPresent && layout.FaultTo is not null;
        bool coverFrom = options.Profile.SignFromWhenPresent && layout.From is not null;
        int refParamCount = layout.ReferenceParameters?.Count ?? 0;
        bool coverRefParams = options.Profile.SignReferenceParametersWhenPresent && refParamCount > 0;
        bool coverSamlAssertion = options.Profile.SignSamlAssertionWhenPresent && layout.DirectAssertion is not null;
        if (coverSamlAssertion && string.IsNullOrEmpty(layout.DirectAssertionSamlId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_ASSERTION_ID");

        string wsuPrefix = layout.EnvelopeWsuPrefix ?? ChooseUnusedPrefix("wsu", layout.EnvelopeBoundPrefixes);
        bool declareWsuOnEnvelope = layout.EnvelopeWsuPrefix is null;
        string soapPrefix = layout.EnvelopePrefix.Length > 0 ? layout.EnvelopePrefix : "s";

        DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = nowUtc + options.TimestampLifetime;

        using var arena = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using var fragmentScratch = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        StackBuffer16<WsSecurityXmlHelpers.ByteEdit> stackEditsStorage = default;
        Span<WsSecurityXmlHelpers.ByteEdit> stackEdits = stackEditsStorage.AsSpan();
        int editCount = 0;
        List<WsSecurityXmlHelpers.ByteEdit>? overflowEdits = null;

        if (declareWsuOnEnvelope)
        {
            int off = arena.WrittenCount;
            arena.Write(" xmlns:"u8);
            WriteUtf8String(arena, wsuPrefix);
            arena.Write("=\""u8);
            arena.Write(WsuNamespaceUtf8);
            arena.Write("\""u8);
            RecordEdit(layout.EnvelopeNameEnd, layout.EnvelopeNameEnd, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
        }

        ElementSpan bodySpan = layout.Body!.Value;
        AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, bodySpan, wsuPrefix, "_stx_body_"u8);
        if (coverAction && layout.Action is { } actSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, actSpan, wsuPrefix, "_stx_act_"u8);
        if (coverTo && layout.To is { } toSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, toSpan, wsuPrefix, "_stx_to_"u8);
        if (coverMessageId && layout.MessageId is { } midSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, midSpan, wsuPrefix, "_stx_mid_"u8);
        if (coverRelatesTo && layout.RelatesTo is { } relSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, relSpan, wsuPrefix, "_stx_rel_"u8);
        if (coverReplyTo && layout.ReplyTo is { } rtoSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, rtoSpan, wsuPrefix, "_stx_rto_"u8);
        if (coverFaultTo && layout.FaultTo is { } ftoSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, ftoSpan, wsuPrefix, "_stx_fto_"u8);
        if (coverFrom && layout.From is { } frmSpan)
            AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, frmSpan, wsuPrefix, "_stx_frm_"u8);
        if (coverRefParams)
        {
            List<RefParamSpan> refParams = layout.ReferenceParameters!;
            for (int i = 0; i < refParams.Count; i++)
                AddWsuIdIfMissing(arena, ref editCount, ref overflowEdits, stackEdits, refParams[i].Span, wsuPrefix, "_stx_rp_"u8);
        }

        WriteTimestampFragmentUtf8(fragmentScratch, wsuPrefix, nowUtc, expiresUtc);
        ReadOnlySpan<byte> timestampUtf8 = fragmentScratch.WrittenSpan;

        if (layout.Security is { } existingSec)
        {
            if (existingSec.IsSelfClosing)
            {
                int off = arena.WrittenCount;
                WriteSelfClosingReplacementUtf8(arena, timestampUtf8, existingSec.RawQName!);
                RecordEdit(existingSec.EndOffset - 2, existingSec.EndOffset, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
            }
            else
            {
                int secCloseStart = soap12EnvelopeUtf8.Span[..existingSec.EndOffset].LastIndexOf((byte)'<');
                int off = arena.WrittenCount;
                arena.Write(timestampUtf8);
                RecordEdit(secCloseStart, secCloseStart, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
            }
        }
        else
        {
            using var secScratch = new XmlPooledBufferWriter(timestampUtf8.Length + 256, zeroBuffersOnDispose: true);
            WriteSecurityElementFragmentUtf8(
                secScratch,
                layout.EnvelopePrefix,
                soapPrefix,
                wsuPrefix,
                isSoap11,
                options.Profile.ExpectedSecurityHeaderRole,
                timestampUtf8);
            ReadOnlySpan<byte> secElementUtf8 = secScratch.WrittenSpan;

            if (layout.Header is { } existingHdr)
            {
                if (existingHdr.IsSelfClosing)
                {
                    int off = arena.WrittenCount;
                    WriteSelfClosingReplacementUtf8(arena, secElementUtf8, existingHdr.RawQName!);
                    RecordEdit(existingHdr.EndOffset - 2, existingHdr.EndOffset, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
                }
                else
                {
                    int hdrCloseStart = soap12EnvelopeUtf8.Span[..existingHdr.EndOffset].LastIndexOf((byte)'<');
                    int off = arena.WrittenCount;
                    arena.Write(secElementUtf8);
                    RecordEdit(hdrCloseStart, hdrCloseStart, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
                }
            }
            else
            {
                int off = arena.WrittenCount;
                WriteHeaderElementFragmentUtf8(arena, layout.EnvelopePrefix, soapPrefix, wsuPrefix, isSoap11, secElementUtf8);
                RecordEdit(bodySpan.StartOffset, bodySpan.StartOffset, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
            }
        }

        Span<WsSecurityXmlHelpers.ByteEdit> activeEdits = overflowEdits is not null
            ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(overflowEdits)
            : stackEdits[..editCount];
        byte[] prepared = WsSecurityXmlHelpers.ApplyByteEdits(soap12EnvelopeUtf8.Span, activeEdits, arena.WrittenSpan);
        byte[]? signed = null;
        try
        {
            int targetCount = 2
                + (coverAction && layout.Action is not null ? 1 : 0)
                + (coverTo && layout.To is not null ? 1 : 0)
                + (coverMessageId && layout.MessageId is not null ? 1 : 0)
                + (coverRelatesTo && layout.RelatesTo is not null ? 1 : 0)
                + (coverReplyTo && layout.ReplyTo is not null ? 1 : 0)
                + (coverFaultTo && layout.FaultTo is not null ? 1 : 0)
                + (coverFrom && layout.From is not null ? 1 : 0)
                + (coverRefParams ? refParamCount : 0)
                + (coverSamlAssertion ? 1 : 0);

            var targets = new XmlTargetSelector[targetCount];
            int tIdx = 0;
            targets[tIdx++] = selectors.TimestampTargetSelector;
            targets[tIdx++] = selectors.BodyTargetSelector;
            if (coverAction && layout.Action is not null) targets[tIdx++] = selectors.ActionTargetSelector;
            if (coverTo && layout.To is not null) targets[tIdx++] = selectors.ToTargetSelector;
            if (coverMessageId && layout.MessageId is not null) targets[tIdx++] = selectors.MessageIdTargetSelector;
            if (coverRelatesTo && layout.RelatesTo is not null) targets[tIdx++] = selectors.RelatesToTargetSelector;
            if (coverReplyTo && layout.ReplyTo is not null) targets[tIdx++] = selectors.ReplyToTargetSelector;
            if (coverFaultTo && layout.FaultTo is not null) targets[tIdx++] = selectors.FaultToTargetSelector;
            if (coverFrom && layout.From is not null) targets[tIdx++] = selectors.FromTargetSelector;
            if (coverRefParams)
            {
                List<RefParamSpan> refParams = layout.ReferenceParameters!;
                for (int i = 0; i < refParams.Count; i++)
                    targets[tIdx++] = XmlTargetSelector.ForIdentifiedElement(refParams[i].ExpandedName, XmlIdAttributeRule.WsuId, [selectors.EnvelopeName, selectors.HeaderName]);
            }
            if (coverSamlAssertion)
                targets[tIdx++] = selectors.AssertionTargetSelector;

            var signOptions = new XmlSigningOptions
            {
                Profile = options.Profile.SignatureProfile,
                Limits = options.Limits,
                IncludeKeyInfoCertificate = options.IncludeKeyInfoCertificate,
                KeyName = options.KeyName,
                SignatureAlgorithmUri = options.SignatureAlgorithmUri,
                DigestAlgorithmUri = options.DigestAlgorithmUri,
                AllowedNestedSignatureParent = coverSamlAssertion && layout.DirectAssertionHasNestedSignature
                    ? selectors.AssertionParentSelector
                    : null,
            };

            // If an enveloped-signed <saml:Assertion> already sits inside <wsse:Security> (and we are not signing it directly),
            // temporarily slice that sibling out during multi-ref signing (siblings do not affect ancestor namespaces) and restore it.
            if (!coverSamlAssertion && layout.DirectAssertion is { } origAssertionSlice)
            {
                int shift = 0;
                for (int i = 0; i < activeEdits.Length; i++)
                {
                    if (activeEdits[i].End <= origAssertionSlice.StartOffset)
                        shift += activeEdits[i].ArenaLength - (activeEdits[i].End - activeEdits[i].Start);
                }
                int shiftedStart = origAssertionSlice.StartOffset + shift;
                int assertionLen = origAssertionSlice.EndOffset - origAssertionSlice.StartOffset;
                int shiftedEnd = shiftedStart + assertionLen;

                byte[] savedAssertion = prepared.AsSpan(shiftedStart, assertionLen).ToArray();
                byte[] withoutAssertion = WsSecurityXmlHelpers.RemoveByteRange(prepared, shiftedStart, shiftedEnd);
                byte[]? signedWithoutAssertion = null;
                try
                {
                    signedWithoutAssertion = await XmlStreamingSignature.SignMultiReferenceAsync(
                        withoutAssertion,
                        targets,
                        selectors.SecurityParentSelector,
                        options.SigningCredentials,
                        detachedResources: null,
                        signOptions,
                        cancellationToken).ConfigureAwait(false);
                    signed = WsSecurityXmlHelpers.InsertBytesAt(signedWithoutAssertion, shiftedStart, savedAssertion);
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
                    selectors.SecurityParentSelector,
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

            // Sign-Then-Encrypt: encrypt <s:Body> content (#Content) using the profile's XML Encryption settings.
            var encOptions = new XmlEncryptionOptions
            {
                Profile = options.Profile.EncryptionProfile,
                Limits = options.Limits,
                ContentEncryptionAlgorithmUri = options.ContentEncryptionAlgorithmUri,
                KeyManagementAlgorithmUri = options.KeyManagementAlgorithmUri,
            };

            return XmlEncryption.Encrypt(
                signed,
                selectors.BodyTargetSelector,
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
        X509Certificate2? tlsClientCertificate = null,
        string? soap11HttpAction = null,
        XmlSecurityException? soap11HttpActionError = null)
    {
        ValidateOptions(options);

        string stage = "preflight";
        string? replayKeyHash = null;
        SoapEnvelopeVersions? detectedVersionForError = null;

        if (soap12EnvelopeUtf8.IsEmpty)
            throw new WsSecurityStageException(SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WSSEC_EMPTY_INPUT"), stage, replayKeyHash);
        if (soap12EnvelopeUtf8.Length > options.Limits.MaxInputBytes)
            throw new WsSecurityStageException(SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES"), stage, replayKeyHash);

        using XmlSecurityAdmissionLease? lease = options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        byte[]? decryptedEnvelope = null;
        bool wasEncrypted = false;

        try
        {
            // Stage 1: Strict SOAP (1.2 default or opt-in 1.1) + WS-Security wire structure & protection-order check.
            SoapEnvelopeLayout wireLayout = InspectSoapEnvelope(
                soap12EnvelopeUtf8.Span,
                options.Limits,
                options.Profile,
                enforceSecurityHeaderRules: true,
                forProtection: false,
                out detectedVersionForError,
                cancellationToken);

            SoapEnvelopeVersions detectedSoapVersion = wireLayout.DetectedSoapVersion;
            if (detectedSoapVersion == SoapEnvelopeVersions.Soap11 && soap11HttpActionError is not null)
                throw soap11HttpActionError;
            string? effectiveHttpAction = detectedSoapVersion == SoapEnvelopeVersions.Soap11
                ? soap11HttpAction ?? httpContentTypeAction
                : httpContentTypeAction;
            SoapTargetSelectors selectors = detectedSoapVersion == SoapEnvelopeVersions.Soap11 ? s_soap11 : s_soap12;

            if (wireLayout.Security is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SECURITY_HEADER");
            if (wireLayout.DirectSecuritySignature is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_MESSAGE_SIGNATURE");
            if (wireLayout.UnexpectedSignatureCount > 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_UNEXPECTED_SIGNATURE_LOCATION");
            if (wireLayout.Timestamp is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_TIMESTAMP");

            if (options.RequireXuaAssertion && wireLayout.DirectAssertion is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_XUA_ASSERTION");
            if (wireLayout.DirectAssertion is not null && options.XuaValidator is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_XUA_ASSERTION");

            ReadOnlyMemory<byte> plaintextMemory;
            SoapEnvelopeLayout plainLayout;

            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly)
            {
                if (wireLayout.TotalEncryptedDataCount > 0 || wireLayout.TotalEncryptedKeyCount > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_ENCRYPTION");

                plaintextMemory = soap12EnvelopeUtf8;
                plainLayout = wireLayout;
            }
            else
            {
                // SignThenEncrypt: enforce encrypted <s:Body> (#Content) before decrypting (rejects plaintext downgrade and wrong targets).
                if (wireLayout.TotalEncryptedDataCount == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_ENCRYPTION_REQUIRED");
                if (wireLayout.TotalEncryptedDataCount != 1 ||
                    wireLayout.BodyEncryptedDataCount != 1 ||
                    wireLayout.BodyDirectChildElementCount != 1 ||
                    wireLayout.BodyHasNonWhitespaceText ||
                    !string.Equals(wireLayout.BodyEncryptedDataType, XmlEncContentType, StringComparison.Ordinal))
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNSUPPORTED_PROTECTION_ORDER");
                }

                // Stage 2: Decrypt-First (AES-256-GCM tag verified BEFORE any plaintext XML is parsed or visible).
                stage = "decryption";
                var decOptions = new XmlDecryptionOptions
                {
                    Profile = options.Profile.EncryptionProfile,
                    Limits = options.Limits,
                };
                using DecryptedXmlResult decrypted = options.KeyMaterialResolver is not null
                    ? XmlEncryption.Decrypt(
                        soap12EnvelopeUtf8.Span,
                        selectors.BodyTargetSelector,
                        options.KeyMaterialResolver,
                        decOptions,
                        cancellationToken)
                    : XmlEncryption.Decrypt(
                        soap12EnvelopeUtf8.Span,
                        selectors.BodyTargetSelector,
                        options.DecryptionKeyResolver!,
                        decOptions,
                        cancellationToken);

                decryptedEnvelope = decrypted.ToReconstructedDocumentUtf8Bytes();
                wasEncrypted = true;

                // Re-inspect decrypted envelope strictly (rejects residual/nested encryption or injected duplicate wsu:Id).
                stage = "preflight";
                plainLayout = InspectSoapEnvelope(
                    decryptedEnvelope,
                    options.Limits,
                    options.Profile,
                    enforceSecurityHeaderRules: true,
                    forProtection: false,
                    out _,
                    cancellationToken);

                if (plainLayout.DetectedSoapVersion != detectedSoapVersion)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, SoapVersionMismatchFailureCode);

                if (plainLayout.TotalEncryptedDataCount > 0 || plainLayout.TotalEncryptedKeyCount > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_RESIDUAL_ENCRYPTION");
                if (plainLayout.Security is null || plainLayout.DirectSecuritySignature is null || plainLayout.Timestamp is null)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_DECRYPTED_STRUCTURE");
                if (plainLayout.UnexpectedSignatureCount > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_UNEXPECTED_SIGNATURE_LOCATION");

                plaintextMemory = decryptedEnvelope;
            }

            ElementSpan bodyLayoutSpan = plainLayout.Body!.Value;
            ElementSpan timestampLayoutSpan = plainLayout.Timestamp!.Value;
            ElementSpan securityLayoutSpan = plainLayout.Security!.Value;
            ElementSpan directSigLayoutSpan = plainLayout.DirectSecuritySignature!.Value;

            if (string.IsNullOrEmpty(bodyLayoutSpan.WsuId) || string.IsNullOrEmpty(timestampLayoutSpan.WsuId))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_WSU_ID");

            bool expectAction = options.Profile.RequireActionHeader || plainLayout.Action is not null;
            bool expectTo = options.Profile.RequireToHeader || plainLayout.To is not null;
            bool expectMessageId = options.Profile.RequireMessageIdHeader || plainLayout.MessageId is not null;
            bool expectRelatesTo = options.Profile.RequireRelatesToHeader || (options.Profile.SignRelatesToWhenPresent && plainLayout.RelatesTo is not null);
            bool expectReplyTo = options.Profile.SignReplyToWhenPresent && plainLayout.ReplyTo is not null;
            bool expectFaultTo = options.Profile.SignFaultToWhenPresent && plainLayout.FaultTo is not null;
            bool expectFrom = options.Profile.SignFromWhenPresent && plainLayout.From is not null;
            int plainRefParamCount = plainLayout.ReferenceParameters?.Count ?? 0;
            bool expectRefParams = options.Profile.SignReferenceParametersWhenPresent && plainRefParamCount > 0;
            bool expectSignedAssertion = options.Profile.SignSamlAssertionWhenPresent &&
                plainLayout.DirectAssertion is not null;

            int expectedRefCount = 2
                + (expectAction ? 1 : 0)
                + (expectTo ? 1 : 0)
                + (expectMessageId ? 1 : 0)
                + (expectRelatesTo ? 1 : 0)
                + (expectReplyTo ? 1 : 0)
                + (expectFaultTo ? 1 : 0)
                + (expectFrom ? 1 : 0)
                + (expectRefParams ? plainRefParamCount : 0)
                + (expectSignedAssertion ? 1 : 0);

            var expectedRefs = new XmlExpectedReference[expectedRefCount];
            int refIdx = 0;
            expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.TimestampTargetSelector);
            expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.BodyTargetSelector);

            if (expectAction)
            {
                if (plainLayout.Action is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_ACTION");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.ActionTargetSelector);
            }
            if (expectTo)
            {
                if (plainLayout.To is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_TO");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.ToTargetSelector);
            }
            if (expectMessageId)
            {
                if (plainLayout.MessageId is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_MESSAGE_ID");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.MessageIdTargetSelector);
            }
            if (expectRelatesTo)
            {
                if (plainLayout.RelatesTo is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_RELATES_TO");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.RelatesToTargetSelector);
            }
            if (expectReplyTo)
            {
                if (plainLayout.ReplyTo is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_REPLY_TO");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.ReplyToTargetSelector);
            }
            if (expectFaultTo)
            {
                if (plainLayout.FaultTo is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_FAULT_TO");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.FaultToTargetSelector);
            }
            if (expectFrom)
            {
                if (plainLayout.From is not { WsuId.Length: > 0 })
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_FROM");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.FromTargetSelector);
            }
            if (expectRefParams)
            {
                List<RefParamSpan> refParams = plainLayout.ReferenceParameters!;
                for (int i = 0; i < refParams.Count; i++)
                {
                    RefParamSpan rp = refParams[i];
                    if (string.IsNullOrEmpty(rp.Span.WsuId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_REF_PARAM");
                    expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(
                        XmlTargetSelector.ForIdentifiedElement(rp.ExpandedName, XmlIdAttributeRule.WsuId, [selectors.EnvelopeName, selectors.HeaderName]));
                }
            }
            if (expectSignedAssertion)
            {
                if (string.IsNullOrEmpty(plainLayout.DirectAssertionSamlId))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_ASSERTION_ID");
                expectedRefs[refIdx++] = XmlExpectedReference.ForIdentifiedElement(selectors.AssertionTargetSelector);
            }

            // Stage 3: Verify multi-reference WS-Security <ds:Signature> over plaintext (decrypted) envelope.
            stage = "signature";
            var verifyOptions = new XmlVerificationOptions
            {
                Profile = options.Profile.SignatureProfile,
                Limits = options.Limits,
                AllowedNestedSignatureParent = expectSignedAssertion && plainLayout.DirectAssertionHasNestedSignature
                    ? selectors.AssertionParentSelector
                    : null,
            };

            VerifiedXmlSignatureBundle bundle;
            if (!expectSignedAssertion && plainLayout.DirectAssertion is { } assertionSlice)
            {
                ReadOnlySpan<byte> plainSpan = plaintextMemory.Span;
                int withoutLen = plainSpan.Length - (assertionSlice.EndOffset - assertionSlice.StartOffset);
                byte[] rentedWithout = ArrayPool<byte>.Shared.Rent(withoutLen);
                try
                {
                    plainSpan[..assertionSlice.StartOffset].CopyTo(rentedWithout);
                    plainSpan[assertionSlice.EndOffset..].CopyTo(rentedWithout.AsSpan(assertionSlice.StartOffset));
                    bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                        rentedWithout.AsMemory(0, withoutLen),
                        expectedRefs,
                        selectors.SecurityParentSelector,
                        options.SignerTrustPolicy,
                        verifyOptions,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ZeroingArrayPool.Return(rentedWithout);
                }
            }
            else
            {
                bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                    plaintextMemory,
                    expectedRefs,
                    selectors.SecurityParentSelector,
                    options.SignerTrustPolicy,
                    verifyOptions,
                    cancellationToken).ConfigureAwait(false);
            }

            using (bundle)
            {
                // Stage 4: Semantic policy checks strictly over the cryptographically verified XML references!
                stage = "policy";
                DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();

                VerifiedXmlReference tsRef = FindVerifiedReferenceById(bundle, timestampLayoutSpan.WsuId!);
                VerifiedXmlReference bodyRef = FindVerifiedReferenceById(bundle, bodyLayoutSpan.WsuId!);

                (DateTimeOffset createdUtc, DateTimeOffset expiresUtc) = WsSecurityXmlHelpers.ParseAndValidateTimestamp(
                    tsRef.XmlSelection!,
                    options.Profile.MaxTimestampLifetime,
                    options.ClockSkew,
                    nowUtc,
                    options.Limits,
                    requireStrictBsp11Utc: options.Profile.Bsp11Checks.HasFlag(Bsp11ComplianceChecks.TimestampSingleAndUtc));

                string? verifiedAction = expectAction
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindVerifiedReferenceById(bundle, plainLayout.Action!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_ACTION")
                    : null;
                string? verifiedTo = expectTo
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindVerifiedReferenceById(bundle, plainLayout.To!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_TO")
                    : null;
                string? verifiedMessageId = expectMessageId
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindVerifiedReferenceById(bundle, plainLayout.MessageId!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_MESSAGE_ID")
                    : null;
                string? verifiedRelatesTo = expectRelatesTo
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindVerifiedReferenceById(bundle, plainLayout.RelatesTo!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_RELATES_TO")
                    : null;
                string? verifiedReplyToAddress = expectReplyTo
                    ? ExtractVerifiedEprAddress(FindVerifiedReferenceById(bundle, plainLayout.ReplyTo!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_REPLY_TO")
                    : null;
                string? verifiedFaultToAddress = expectFaultTo
                    ? ExtractVerifiedEprAddress(FindVerifiedReferenceById(bundle, plainLayout.FaultTo!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_FAULT_TO")
                    : null;
                string? verifiedFromAddress = expectFrom
                    ? ExtractVerifiedEprAddress(FindVerifiedReferenceById(bundle, plainLayout.From!.Value.WsuId!).XmlSelection!, options.Limits, "CXML_WSSEC_INVALID_FROM")
                    : null;

                if (options.AllowedActions.Count > 0)
                {
                    if (verifiedAction is null || !ContainsOrdinal(options.AllowedActions, verifiedAction))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_ACTION_NOT_ALLOWED");
                }
                if (options.AllowedRecipients.Count > 0)
                {
                    if (verifiedTo is null || !ContainsOrdinal(options.AllowedRecipients, verifiedTo))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_RECIPIENT_NOT_ALLOWED");
                }
                if (options.RequireHttpContentTypeActionMatch && !string.IsNullOrEmpty(effectiveHttpAction))
                {
                    if (!string.Equals(effectiveHttpAction, verifiedAction, StringComparison.Ordinal))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_HTTP_ACTION_MISMATCH");
                }

                // Stage 5: Prepare XUA SAML 2.0 assertion validation BEFORE committing any replay-cache entries
                // so a tampered assertion or cancellation cannot burn the legitimate SOAP envelope's replay key.
                using XuaSamlAssertionValidator.PreparedCombinedXuaValidation? preparedXua = plainLayout.DirectAssertion is not null
                    ? PrepareCombinedXua(plaintextMemory.Span, directSigLayoutSpan, plainLayout.DirectAssertionSamlId, options, bundle.Signer, tlsClientCertificate, expectSignedAssertion, cancellationToken, out stage)
                    : null;

                // Stage 6a: Atomic bounded SOAP replay protection (precedes XUA replay commit so replayed SOAP
                // envelopes carrying a fresh assertion cannot burn the fresh assertion's replay entry).
                stage = "replay";
                string replayDiscriminator = !string.IsNullOrEmpty(verifiedMessageId)
                    ? verifiedMessageId
                    : string.Concat(
                        createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                        "\0",
                        Convert.ToHexString(bodyRef.DigestBytes.Span));
                string keyHash = BoundedMemoryReplayCache.ComputeHashedKey(bundle.Signer.ThumbprintSha256, replayDiscriminator);

                DateTimeOffset replayExpiryUtc = WsSecurityXmlHelpers.AddSkewClamped(expiresUtc, options.ClockSkew);
                XmlReplayCheckResult replayResult;
                try
                {
                    replayResult = await options.ReplayCache.CheckAndRecordAsync(keyHash, replayExpiryUtc, nowUtc, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_WSSEC_REPLAY_CACHE_UNAVAILABLE", ex);
                }

                if (replayResult == XmlReplayCheckResult.Replayed)
                {
                    replayKeyHash = keyHash;
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_REPLAY_DETECTED");
                }
                if (replayResult != XmlReplayCheckResult.Accepted)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_WSSEC_REPLAY_CACHE_UNAVAILABLE");
                replayKeyHash = keyHash;

                // Stage 6b: Commit XUA assertion replay entry now that SOAP verification & replay succeeded.
                AuthenticatedXuaContext? xuaContext = null;
                if (preparedXua is not null)
                {
                    stage = "xua-assertion";
                    xuaContext = await options.XuaValidator!.CommitCombinedValidationAsync(preparedXua, cancellationToken).ConfigureAwait(false);
                }

                ClaimsPrincipal principal = xuaContext?.Principal ?? CreateSignerPrincipal(bundle.Signer, options.AuthenticationType);
                byte[]? verifiedBodyBytes = null;
                var verifiedHeaders = new List<byte[]>(8);
                byte[][]? verifiedHeaderArray = null;
                byte[]? ownedEnvelope = null;
                bool ownershipTransferred = false;
                try
                {
                    verifiedBodyBytes = bodyRef.XmlSelection!.ToUtf8Bytes();
                    if (expectAction)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.Action!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectTo)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.To!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectMessageId)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.MessageId!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectRelatesTo)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.RelatesTo!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectReplyTo)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.ReplyTo!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectFaultTo)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.FaultTo!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectFrom)
                        verifiedHeaders.Add(FindVerifiedReferenceById(bundle, plainLayout.From!.Value.WsuId!).XmlSelection!.ToUtf8Bytes());
                    if (expectRefParams)
                    {
                        List<RefParamSpan> refParams = plainLayout.ReferenceParameters!;
                        for (int i = 0; i < refParams.Count; i++)
                            verifiedHeaders.Add(FindVerifiedReferenceById(bundle, refParams[i].Span.WsuId!).XmlSelection!.ToUtf8Bytes());
                    }
                    verifiedHeaderArray = [.. verifiedHeaders];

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
                        verifiedFromAddress,
                        detectedSoapVersion,
                        bundle.AlgorithmUri,
                        bundle.SecurityTier);

                    ownedEnvelope = decryptedEnvelope ?? soap12EnvelopeUtf8.ToArray();

                    var validated = new ValidatedSoapEnvelope(
                        authContext,
                        ownedEnvelope,
                        verifiedBodyBytes,
                        securityLayoutSpan.StartOffset,
                        securityLayoutSpan.EndOffset,
                        verifiedHeaderArray,
                        options.Limits);

                    ownershipTransferred = true;
                    decryptedEnvelope = null;
                    return (validated, "accepted", keyHash);
                }
                finally
                {
                    if (!ownershipTransferred)
                    {
                        if (verifiedHeaderArray is not null)
                        {
                            for (int i = 0; i < verifiedHeaderArray.Length; i++)
                                CryptographicOperations.ZeroMemory(verifiedHeaderArray[i]);
                        }
                        else
                        {
                            for (int i = 0; i < verifiedHeaders.Count; i++)
                                CryptographicOperations.ZeroMemory(verifiedHeaders[i]);
                        }
                        if (verifiedBodyBytes is not null)
                            CryptographicOperations.ZeroMemory(verifiedBodyBytes);
                        if (ownedEnvelope is not null && !ReferenceEquals(ownedEnvelope, decryptedEnvelope))
                            CryptographicOperations.ZeroMemory(ownedEnvelope);
                    }
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            throw new WsSecurityStageException(ex, stage, replayKeyHash, detectedVersionForError);
        }
        finally
        {
            if (decryptedEnvelope is not null)
                CryptographicOperations.ZeroMemory(decryptedEnvelope);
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
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy, nameof(options));
        ArgumentNullException.ThrowIfNull(options.ReplayCache, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt &&
            options.DecryptionKeyResolver is null &&
            options.KeyMaterialResolver is null)
        {
            throw new ArgumentException("DecryptionKeyResolver or KeyMaterialResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        }
        if (options.RequireXuaAssertion && options.XuaValidator is null)
            throw new ArgumentException("XuaValidator is required when RequireXuaAssertion is true.", nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");
        if (string.IsNullOrWhiteSpace(options.AuthenticationType))
            throw new ArgumentException("AuthenticationType cannot be null or whitespace.", nameof(options));
    }

    private static VerifiedXmlReference FindVerifiedReferenceById(VerifiedXmlSignatureBundle bundle, string expectedId)
    {
        for (int i = 0; i < bundle.References.Count; i++)
        {
            string rUri = bundle.References[i].ReferenceUri;
            if (rUri.Length == expectedId.Length + 1 &&
                rUri[0] == '#' &&
                rUri.AsSpan(1).SequenceEqual(expectedId.AsSpan()))
            {
                return bundle.References[i];
            }
        }
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_REQUIRED_REFERENCE_MISSING");
    }

    private static SoapEnvelopeLayout InspectSoapEnvelope(
        ReadOnlySpan<byte> utf8,
        XmlSecurityLimits limits,
        WsSecuritySoapProfile profile,
        bool enforceSecurityHeaderRules,
        bool forProtection,
        out SoapEnvelopeVersions? detectedSoapVersionOut,
        CancellationToken cancellationToken)
    {
        detectedSoapVersionOut = null;
        SoapEnvelopeVersions allowedSoapVersions = profile.AllowedSoapVersions;
        Bsp11ComplianceChecks bsp11Checks = forProtection ? Bsp11ComplianceChecks.None : profile.Bsp11Checks;
        bool requireMustUnderstand = !forProtection && profile.RequireMustUnderstand;
        string? expectedSecurityHeaderRole = profile.ExpectedSecurityHeaderRole;

        bool bspMustUnderstandNumeric = enforceSecurityHeaderRules && bsp11Checks.HasFlag(Bsp11ComplianceChecks.MustUnderstandNumeric);
        bool bspTransformAndC14n = enforceSecurityHeaderRules && bsp11Checks.HasFlag(Bsp11ComplianceChecks.TransformAndC14nAllowlist);
        bool bspStrValueType = enforceSecurityHeaderRules && bsp11Checks.HasFlag(Bsp11ComplianceChecks.SecurityTokenReferenceValueType);

        SoapEnvelopeVersions detectedSoapVersion = SoapEnvelopeVersions.Soap12;
        bool isSoap11 = false;
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        FrameInfo[] stack = ArrayPool<FrameInfo>.Shared.Rent(16);
        int stackDepth = 0;
        var seenIds = default(SmallOrdinalSet);

        string envelopePrefix = string.Empty;
        string? envelopeWsuPrefix = null;
        HashSet<string>? envelopeBoundPrefixes = null;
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
        List<RefParamSpan>? referenceParams = null;

        long workUnits = 0;
        long maxWorkUnits = limits.MaxAggregateWorkUnits;
        int maxBindings = limits.MaxNamespaceBindings;
        long decodedChars = 0;
        int maxDecodedChars = limits.MaxDecodedCharacters;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > maxWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    int depth = stackDepth + 1;
                    int attrCount = tag.AttributeCount;
                    workUnits += attrCount;
                    if (workUnits > maxWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    int elemStart = checked((int)tag.ElementTokenStartIndex);
                    ReadOnlySpan<byte> elemNameSpan = tag.ElementNameUtf8;
                    int elemNameEnd = elemStart + 1 + elemNameSpan.Length;
                    ReadOnlySpan<byte> elemPrefixSpan = tag.ElementPrefixUtf8;
                    ReadOnlySpan<byte> elemLocalSpan = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    string? wsuId = null;
                    string? samlId = null;
                    bool hasMustUnderstand = false;
                    bool mustUnderstandOk = false;
                    bool mustUnderstandMandatory = false;
                    bool mustUnderstandInvalidValue = false;
                    bool mustUnderstandInvalidNumeric = false;
                    ReadOnlySpan<byte> soapRoleUtf8 = default;
                    bool hasSoapRole = false;
                    string? typeAttr = null;
                    bool isReferenceParameter = false;
                    ReadOnlySpan<byte> algorithmAttrUtf8 = default;
                    bool hasNonEmptyValueType = false;

                    for (int i = 0; i < attrCount; i++)
                    {
                        ReadOnlySpan<byte> aVal = tag.GetAttributeValueUtf8(i);
                        decodedChars += XmlEncoding.CountUtf16Chars(aVal);
                        if (decodedChars > maxDecodedChars)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

                        if (tag.GetAttributeIsNamespaceDeclaration(i))
                        {
                            if (forProtection && depth == 1 && !tag.GetAttributePrefixUtf8(i).IsEmpty)
                            {
                                string pStr = Encoding.UTF8.GetString(tag.GetAttributeLocalNameUtf8(i));
                                (envelopeBoundPrefixes ??= [with(StringComparer.Ordinal)]).Add(pStr);
                                if (envelopeWsuPrefix is null && aVal.SequenceEqual(WsuNamespaceUtf8))
                                    envelopeWsuPrefix = pStr;
                            }
                            continue;
                        }

                        ReadOnlySpan<byte> aLocal = tag.GetAttributeLocalNameUtf8(i);
                        ReadOnlySpan<byte> aNs = tag.GetAttributeNamespaceUriUtf8(i);

                        if (aNs.SequenceEqual(WsuNamespaceUtf8) && aLocal.SequenceEqual("Id"u8))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_WSU_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                            wsuId = aValStr;
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("ID"u8))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_SAML_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                            samlId = aValStr;
                        }
                        else if ((aNs.IsEmpty && aLocal.SequenceEqual("Id"u8)) ||
                                 (aNs.SequenceEqual("http://www.w3.org/XML/1998/namespace"u8) && aLocal.SequenceEqual("id"u8)))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                        }
                        else if (aNs.SequenceEqual(WsaNamespaceUtf8) && aLocal.SequenceEqual("IsReferenceParameter"u8))
                        {
                            if (aVal.SequenceEqual("1"u8) || Ascii.EqualsIgnoreCase(aVal, "true"u8))
                                isReferenceParameter = true;
                        }
                        else if (!isSoap11 && aNs.SequenceEqual(Soap12NamespaceUtf8))
                        {
                            if (aLocal.SequenceEqual("mustUnderstand"u8))
                            {
                                hasMustUnderstand = true;
                                bool isOne = aVal.SequenceEqual("1"u8);
                                bool isZero = aVal.SequenceEqual("0"u8);
                                mustUnderstandInvalidNumeric = !isOne && !isZero;
                                mustUnderstandOk = isOne || aVal.SequenceEqual("true"u8);
                                ReadOnlySpan<byte> trimmedMu = XmlWhitespace.Trim(aVal);
                                mustUnderstandMandatory = trimmedMu.SequenceEqual("1"u8) || trimmedMu.SequenceEqual("true"u8);
                                mustUnderstandInvalidValue = !mustUnderstandMandatory && !trimmedMu.SequenceEqual("0"u8) && !trimmedMu.SequenceEqual("false"u8);
                            }
                            else if (aLocal.SequenceEqual("role"u8))
                            {
                                soapRoleUtf8 = aVal;
                                hasSoapRole = true;
                            }
                        }
                        else if (isSoap11 && aNs.SequenceEqual(Soap11NamespaceUtf8))
                        {
                            if (aLocal.SequenceEqual("mustUnderstand"u8))
                            {
                                hasMustUnderstand = true;
                                bool isOne = aVal.SequenceEqual("1"u8);
                                bool isZero = aVal.SequenceEqual("0"u8);
                                mustUnderstandInvalidNumeric = !isOne && !isZero;
                                mustUnderstandOk = isOne;
                                ReadOnlySpan<byte> trimmedMu = XmlWhitespace.Trim(aVal);
                                mustUnderstandMandatory = trimmedMu.SequenceEqual("1"u8) || trimmedMu.SequenceEqual("true"u8);
                                mustUnderstandInvalidValue = !mustUnderstandMandatory && !trimmedMu.SequenceEqual("0"u8) && !trimmedMu.SequenceEqual("false"u8);
                            }
                            else if (aLocal.SequenceEqual("actor"u8))
                            {
                                soapRoleUtf8 = aVal;
                                hasSoapRole = true;
                            }
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("Type"u8))
                        {
                            typeAttr = Encoding.UTF8.GetString(aVal);
                        }
                        else if (bspTransformAndC14n && aNs.IsEmpty && aLocal.SequenceEqual("Algorithm"u8))
                        {
                            algorithmAttrUtf8 = aVal;
                        }
                        else if (bspStrValueType && aNs.IsEmpty && aLocal.SequenceEqual("ValueType"u8))
                        {
                            hasNonEmptyValueType = !IsAllXmlWhitespace(aVal);
                        }
                    }

                    SlotKind slot = SlotKind.None;
                    SlotKind parentSlot = stackDepth > 0 ? stack[stackDepth - 1].Slot : SlotKind.None;
                    bool insideAssertion = stackDepth > 0 && stack[stackDepth - 1].InsideAssertion;

                    if (depth == 1)
                    {
                        if (ns.SequenceEqual(Soap12NamespaceUtf8) && elemLocalSpan.SequenceEqual("Envelope"u8))
                        {
                            if (!allowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap12))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, SoapVersionMismatchFailureCode);
                            detectedSoapVersion = SoapEnvelopeVersions.Soap12;
                            detectedSoapVersionOut = SoapEnvelopeVersions.Soap12;
                            isSoap11 = false;
                        }
                        else if (ns.SequenceEqual(Soap11NamespaceUtf8) && elemLocalSpan.SequenceEqual("Envelope"u8))
                        {
                            if (allowedSoapVersions == SoapEnvelopeVersions.Soap12)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_SOAP11_UNSUPPORTED");
                            if (!allowedSoapVersions.HasFlag(SoapEnvelopeVersions.Soap11))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, SoapVersionMismatchFailureCode);
                            detectedSoapVersion = SoapEnvelopeVersions.Soap11;
                            detectedSoapVersionOut = SoapEnvelopeVersions.Soap11;
                            isSoap11 = true;
                        }
                        else
                        {
                            throw SecurityFailures.Create(
                                XmlSecurityFailureKind.ProfileMismatch,
                                allowedSoapVersions == SoapEnvelopeVersions.Soap12
                                    ? "CXML_WSSEC_NOT_SOAP12_ENVELOPE"
                                    : "CXML_WSSEC_NOT_SOAP_ENVELOPE");
                        }

                        if (forProtection)
                            envelopePrefix = elemPrefixSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemPrefixSpan);
                        envelopeNameEnd = elemNameEnd;
                    }
                    else if (depth == 2 && ns.SequenceEqual(isSoap11 ? Soap11NamespaceUtf8 : Soap12NamespaceUtf8))
                    {
                        if (elemLocalSpan.SequenceEqual("Header"u8))
                        {
                            headerCount++;
                            if (headerCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MULTIPLE_HEADERS");
                            slot = SlotKind.Header;
                        }
                        else if (elemLocalSpan.SequenceEqual("Body"u8))
                        {
                            bodyCount++;
                            if (bodyCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MULTIPLE_BODIES");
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
                        if (bspMustUnderstandNumeric && hasMustUnderstand && mustUnderstandInvalidNumeric)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_BSP11_MUST_UNDERSTAND_NOT_NUMERIC");

                        if (ns.SequenceEqual(WsseNamespaceUtf8) && elemLocalSpan.SequenceEqual("Security"u8))
                        {
                            securityCount++;
                            if (securityCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_DUPLICATE_SECURITY_HEADER");

                            if (enforceSecurityHeaderRules)
                            {
                                if (requireMustUnderstand && !mustUnderstandOk)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MUST_UNDERSTAND_REQUIRED");

                                if (expectedSecurityHeaderRole is null)
                                {
                                    if (hasSoapRole)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_SECURITY_ROLE");
                                }
                                else if (!hasSoapRole || !string.Equals(Encoding.UTF8.GetString(soapRoleUtf8), expectedSecurityHeaderRole, StringComparison.Ordinal))
                                {
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_SECURITY_ROLE");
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
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_ACTION");
                                slot = SlotKind.Action;
                            }
                            else if (elemLocalSpan.SequenceEqual("To"u8))
                            {
                                toCount++;
                                if (toCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_TO");
                                slot = SlotKind.To;
                            }
                            else if (elemLocalSpan.SequenceEqual("MessageID"u8))
                            {
                                messageIdCount++;
                                if (messageIdCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_MESSAGE_ID");
                                slot = SlotKind.MessageId;
                            }
                            else if (elemLocalSpan.SequenceEqual("RelatesTo"u8))
                            {
                                relatesToCount++;
                                if (relatesToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_RELATES_TO");
                                slot = SlotKind.RelatesTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("ReplyTo"u8))
                            {
                                replyToCount++;
                                if (replyToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_REPLY_TO");
                                slot = SlotKind.ReplyTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("FaultTo"u8))
                            {
                                faultToCount++;
                                if (faultToCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_FAULT_TO");
                                slot = SlotKind.FaultTo;
                            }
                            else if (elemLocalSpan.SequenceEqual("From"u8))
                            {
                                fromCount++;
                                if (fromCount > 1)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_FROM");
                                slot = SlotKind.From;
                            }
                        }
                        else if (isReferenceParameter)
                        {
                            slot = SlotKind.ReferenceParameter;
                        }

                        if (enforceSecurityHeaderRules && hasMustUnderstand)
                        {
                            if (mustUnderstandInvalidValue)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WSSEC_INVALID_MUST_UNDERSTAND");

                            if (mustUnderstandMandatory &&
                                !IsUnderstoodHeaderSlot(slot, profile) &&
                                IsSoapHeaderTargetedAtThisNode(isSoap11, hasSoapRole, soapRoleUtf8, expectedSecurityHeaderRole))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, UnrecognizedMustUnderstandFailureCode);
                            }
                        }
                    }
                    else if (depth == 4 && parentSlot == SlotKind.Security)
                    {
                        if (ns.SequenceEqual(WsuNamespaceUtf8) && elemLocalSpan.SequenceEqual("Timestamp"u8))
                        {
                            timestampCount++;
                            if (timestampCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_DUPLICATE_TIMESTAMP");
                            slot = SlotKind.Timestamp;
                        }
                        else if (ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("Signature"u8))
                        {
                            directSigCount++;
                            if (directSigCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_MULTIPLE_SIGNATURES");
                            slot = SlotKind.DirectSignature;
                        }
                        else if (ns.SequenceEqual(Saml2NamespaceUtf8) && elemLocalSpan.SequenceEqual("Assertion"u8))
                        {
                            directAssertionCount++;
                            if (directAssertionCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_MULTIPLE_ASSERTIONS");
                            slot = SlotKind.DirectAssertion;
                            directAssertionSamlId = samlId;
                            insideAssertion = true;
                        }
                    }

                    // Track BSP 1.1 SignedInfo transform/C14N and STR/EncryptedKey structure checks.
                    if (bspTransformAndC14n)
                    {
                        if (parentSlot == SlotKind.DirectSignature && ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("SignedInfo"u8))
                        {
                            slot = SlotKind.DirectSignedInfo;
                        }
                        else if (parentSlot == SlotKind.DirectSignedInfo && ns.SequenceEqual(XmlDsigNamespaceUtf8))
                        {
                            if (elemLocalSpan.SequenceEqual("CanonicalizationMethod"u8))
                            {
                                if (!algorithmAttrUtf8.SequenceEqual(ExcC14nUriUtf8))
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_WSSEC_BSP11_C14N_NOT_ALLOWED");
                            }
                            else if (elemLocalSpan.SequenceEqual("Reference"u8))
                            {
                                slot = SlotKind.DirectReference;
                            }
                        }
                        else if (parentSlot == SlotKind.DirectReference && ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("Transforms"u8))
                        {
                            slot = SlotKind.DirectTransforms;
                        }
                        else if (parentSlot == SlotKind.DirectTransforms && ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("Transform"u8))
                        {
                            if (!algorithmAttrUtf8.SequenceEqual(ExcC14nUriUtf8))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_WSSEC_BSP11_TRANSFORM_NOT_ALLOWED");
                        }
                    }

                    if (bspStrValueType)
                    {
                        if (parentSlot == SlotKind.EncryptedKey && ns.SequenceEqual(XmlDsigNamespaceUtf8) && elemLocalSpan.SequenceEqual("KeyInfo"u8))
                        {
                            if (stackDepth > 0)
                                stack[stackDepth - 1] = stack[stackDepth - 1] with { HasKeyInfoChild = true };
                            slot = SlotKind.EncryptedKeyKeyInfo;
                        }
                        else if (ns.SequenceEqual(WsseNamespaceUtf8) && elemLocalSpan.SequenceEqual("SecurityTokenReference"u8))
                        {
                            if (parentSlot == SlotKind.EncryptedKeyKeyInfo && stackDepth > 0)
                                stack[stackDepth - 1] = stack[stackDepth - 1] with { HasStrChild = true };
                            slot = SlotKind.SecurityTokenReference;
                        }
                        else if (parentSlot == SlotKind.SecurityTokenReference &&
                            ns.SequenceEqual(WsseNamespaceUtf8) &&
                            (elemLocalSpan.SequenceEqual("Reference"u8) || elemLocalSpan.SequenceEqual("KeyIdentifier"u8)))
                        {
                            if (!hasNonEmptyValueType)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_BSP11_STR_VALUE_TYPE_REQUIRED");
                        }
                    }

                    // Track global encryption / misplaced signature / misplaced assertion occurrences.
                    if (ns.SequenceEqual(XmlEncNamespaceUtf8))
                    {
                        if (elemLocalSpan.SequenceEqual("EncryptedData"u8))
                        {
                            totalEncDataCount++;
                        }
                        else if (elemLocalSpan.SequenceEqual("EncryptedKey"u8))
                        {
                            totalEncKeyCount++;
                            if (bspStrValueType && slot == SlotKind.None)
                                slot = SlotKind.EncryptedKey;
                        }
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
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISPLACED_ASSERTION");
                    }
                    else if (ns.SequenceEqual(WsseNamespaceUtf8) &&
                        elemLocalSpan.SequenceEqual("Security"u8) &&
                        slot != SlotKind.Security)
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISPLACED_SECURITY_HEADER");
                    }

                    string? rawQName = forProtection && slot is SlotKind.Header or SlotKind.Security
                        ? Encoding.UTF8.GetString(elemNameSpan)
                        : null;
                    XmlExpandedName? refParamName = slot == SlotKind.ReferenceParameter
                        ? new XmlExpandedName(Encoding.UTF8.GetString(elemLocalSpan), ns.IsEmpty ? string.Empty : Encoding.UTF8.GetString(ns))
                        : null;

                    if (stackDepth == stack.Length)
                    {
                        FrameInfo[] grown = ArrayPool<FrameInfo>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<FrameInfo>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new FrameInfo(elemStart, elemNameEnd, rawQName, wsuId, slot, insideAssertion, refParamName);
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    if (stackDepth == 2 && stack[1].Slot == SlotKind.Body)
                    {
                        if (!IsAllXmlWhitespace(reader.ValueSpan))
                            bodyHasNonWhitespaceText = true;
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (stackDepth > 0)
                    {
                        FrameInfo frame = stack[--stackDepth];

                        if (frame.Slot != SlotKind.None)
                        {
                            if (bspStrValueType &&
                                ((frame.Slot == SlotKind.EncryptedKeyKeyInfo && !frame.HasStrChild) ||
                                 (frame.Slot == SlotKind.EncryptedKey && !frame.HasKeyInfoChild)))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_BSP11_ENCRYPTED_KEY_STR_REQUIRED");
                            }

                            int endOff = checked((int)reader.BytesConsumed);
                            bool isSelfClosing = endOff >= 2 && utf8[endOff - 2] == (byte)'/' && utf8[endOff - 1] == (byte)'>';
                            var span = new ElementSpan(frame.StartOffset, frame.NameEndOffset, endOff, isSelfClosing, frame.RawQName, frame.WsuId);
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
                                case SlotKind.ReferenceParameter: (referenceParams ??= [with(2)]).Add(new RefParamSpan(frame.ExpandedName!, span)); break;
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= maxBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            ArrayPool<FrameInfo>.Shared.Return(stack, clearArray: true);
        }

        if (bodyCount != 1 || bodySpan is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_OR_AMBIGUOUS_BODY");

        return new SoapEnvelopeLayout(
            detectedSoapVersion,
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

    private static XuaSamlAssertionValidator.PreparedCombinedXuaValidation PrepareCombinedXua(
        ReadOnlySpan<byte> plainSpan,
        ElementSpan directSigLayoutSpan,
        string? directAssertionSamlId,
        WsSecuritySoapValidationOptions options,
        XmlVerifiedSigner soapSigner,
        X509Certificate2? tlsClientCertificate,
        bool expectSignedAssertion,
        CancellationToken cancellationToken,
        out string stage)
    {
        stage = "xua-assertion";
        int withoutMsgSigLen = plainSpan.Length - (directSigLayoutSpan.EndOffset - directSigLayoutSpan.StartOffset);
        byte[] rentedWithoutMsgSig = ArrayPool<byte>.Shared.Rent(withoutMsgSigLen);
        try
        {
            plainSpan[..directSigLayoutSpan.StartOffset].CopyTo(rentedWithoutMsgSig);
            plainSpan[directSigLayoutSpan.EndOffset..].CopyTo(rentedWithoutMsgSig.AsSpan(directSigLayoutSpan.StartOffset));
            X509Certificate2? verifiedSoapSignerCert = FindVerifiedSignerCertificate(
                options.SignerTrustPolicy,
                soapSigner.ThumbprintSha256);
            var proof = new XuaProofOfPossession
            {
                SoapMessageSigner = soapSigner,
                SoapMessageSignerCertificate = verifiedSoapSignerCert,
                TlsClientCertificate = tlsClientCertificate,
                SignedAssertionIds = expectSignedAssertion && !string.IsNullOrEmpty(directAssertionSamlId)
                    ? [directAssertionSamlId]
                    : null,
            };
            return options.XuaValidator!.PrepareCombinedValidation(rentedWithoutMsgSig.AsSpan(0, withoutMsgSigLen), proof, cancellationToken);
        }
        finally
        {
            ZeroingArrayPool.Return(rentedWithoutMsgSig);
        }
    }

    private static string ExtractVerifiedEprAddress(VerifiedXmlSelection selection, XmlSecurityLimits limits, string failureCode)
    {
        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        XmlPooledBufferWriter? overflowText = null;
        char[]? rentedChars = null;
        StackBuffer512<byte> stackBytesStorage = default;
        StackBuffer256<byte> addrBufStorage = default;
        StackBuffer256<char> stackCharsStorage = default;
        Span<byte> stackBytes = stackBytesStorage.AsSpan();
        ReadOnlySpan<byte> span = WsSecurityXmlHelpers.CopySelectionUtf8(selection, stackBytes, out byte[]? rentedBytes);
        try
        {
            var reader = new Utf8XmlReader(span, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = limits.MaxDepth,
                MaxAttributes = limits.MaxAttributesPerElement,
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            int depth = 0;
            bool inAddress = false;
            int addressCount = 0;
            Span<byte> addrBuf = addrBufStorage.AsSpan();
            Span<char> stackChars = stackCharsStorage.AsSpan();
            int addrLen = 0;
            string? address = null;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (inAddress)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, failureCode);

                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false))
                        break;

                    depth++;
                    if (depth == 2 &&
                        tag.ElementNamespaceUriUtf8.SequenceEqual(WsaNamespaceUtf8) &&
                        tag.ElementLocalNameUtf8.SequenceEqual("Address"u8))
                    {
                        addressCount++;
                        if (addressCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, failureCode);
                        inAddress = true;
                        addrLen = 0;
                        overflowText?.Reset();
                    }
                    continue;
                }

                if (depth == 2 && inAddress && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    if (overflowText is null)
                    {
                        int copied = WsSecurityXmlHelpers.CopyReaderValueUtf8(in reader, addrBuf[addrLen..]);
                        if (copied >= 0)
                        {
                            addrLen += copied;
                        }
                        else
                        {
                            overflowText = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
                            if (addrLen > 0)
                                overflowText.Write(addrBuf[..addrLen]);
                            addrLen = 0;
                            WsSecurityXmlHelpers.AppendReaderValueUtf8(in reader, overflowText);
                        }
                    }
                    else
                    {
                        WsSecurityXmlHelpers.AppendReaderValueUtf8(in reader, overflowText);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && inAddress)
                    {
                        ReadOnlySpan<byte> utf8Addr = overflowText is not null && overflowText.WrittenCount > 0
                            ? overflowText.WrittenSpan
                            : addrBuf[..addrLen];
                        int charCount = XmlEncoding.CountUtf16Chars(utf8Addr);
                        Span<char> charDest = charCount > stackChars.Length
                            ? (rentedChars = ArrayPool<char>.Shared.Rent(charCount)).AsSpan(0, charCount)
                            : stackChars[..charCount];
                        int actualChars = Encoding.UTF8.GetChars(utf8Addr, charDest);
                        address = charDest[..actualChars].Trim().ToString();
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(addrBufStorage.AsSpan());
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(stackCharsStorage.AsSpan()));
            if (rentedChars is not null)
                ZeroingArrayPool.Return(rentedChars);
            overflowText?.Dispose();
            if (rentedBytes is not null)
            {
                ZeroingArrayPool.Return(rentedBytes);
            }
            else
            {
                CryptographicOperations.ZeroMemory(stackBytes[..span.Length]);
            }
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

    private static void AddWsuIdIfMissing(
        XmlPooledBufferWriter arena,
        ref int editCount,
        ref List<WsSecurityXmlHelpers.ByteEdit>? overflowEdits,
        Span<WsSecurityXmlHelpers.ByteEdit> stackEdits,
        ElementSpan elem,
        string wsuPrefix,
        ReadOnlySpan<byte> idPrefixUtf8)
    {
        if (!string.IsNullOrEmpty(elem.WsuId))
            return;

        int off = arena.WrittenCount;
        arena.Write(" "u8);
        WriteUtf8String(arena, wsuPrefix);
        arena.Write(":Id=\""u8);
        arena.Write(idPrefixUtf8);
        Span<byte> guidBuf = arena.GetSpan(32);
        Guid.NewGuid().TryFormat(guidBuf, out int guidLen, "N");
        arena.Advance(guidLen);
        arena.Write("\""u8);

        RecordEdit(elem.NameEndOffset, elem.NameEndOffset, off, arena.WrittenCount - off, stackEdits, ref editCount, ref overflowEdits);
    }

    private static void RecordEdit(
        int start,
        int end,
        int arenaOffset,
        int arenaLength,
        Span<WsSecurityXmlHelpers.ByteEdit> stackEdits,
        ref int editCount,
        ref List<WsSecurityXmlHelpers.ByteEdit>? overflowEdits)
    {
        var edit = new WsSecurityXmlHelpers.ByteEdit(start, end, arenaOffset, arenaLength);
        if (overflowEdits is not null)
        {
            overflowEdits.Add(edit);
        }
        else if (editCount < stackEdits.Length)
        {
            stackEdits[editCount++] = edit;
        }
        else
        {
            overflowEdits = [with(stackEdits.Length + 8)];
            for (int i = 0; i < stackEdits.Length; i++)
                overflowEdits.Add(stackEdits[i]);
            overflowEdits.Add(edit);
        }
    }

    private static void WriteUtf8String(XmlPooledBufferWriter writer, string value)
    {
        if (value.Length == 0)
            return;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        int written = Encoding.UTF8.GetBytes(value, writer.GetSpan(maxBytes));
        writer.Advance(written);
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

    private static bool IsAllXmlWhitespace(ReadOnlySpan<byte> span) =>
        XmlWhitespace.IsAllXmlWhitespace(span);

    private static bool IsUnderstoodHeaderSlot(SlotKind slot, WsSecuritySoapProfile profile) => slot switch
    {
        SlotKind.Security or SlotKind.Action or SlotKind.To or SlotKind.MessageId => true,
        SlotKind.RelatesTo => profile.RequireRelatesToHeader || profile.SignRelatesToWhenPresent,
        SlotKind.ReplyTo => profile.SignReplyToWhenPresent,
        SlotKind.FaultTo => profile.SignFaultToWhenPresent,
        SlotKind.From => profile.SignFromWhenPresent,
        SlotKind.ReferenceParameter => profile.SignReferenceParametersWhenPresent,
        _ => false,
    };

    /// <summary>
    /// Determines whether a direct SOAP header block with the given <c>role</c> (SOAP 1.2) or <c>actor</c> (SOAP 1.1)
    /// attribute targets this SOAP node. Used by <see cref="WsSecuritySoapProtector"/> and <see cref="SoapAttachmentProcessor"/>
    /// (which reconstruct <c>&lt;s:Header&gt;</c> from verified slots); intentionally NOT applied by
    /// <see cref="XuaSamlAssertionValidator"/>, which preserves non-<c>wsse:Security</c> headers verbatim for downstream CoreWCF.
    /// </summary>
    internal static bool IsSoapHeaderTargetedAtThisNode(
        bool isSoap11,
        bool hasSoapRole,
        ReadOnlySpan<byte> soapRoleUtf8,
        string? expectedSecurityHeaderRole)
    {
        if (!hasSoapRole)
            return true;

        ReadOnlySpan<byte> trimmedRole = XmlWhitespace.Trim(soapRoleUtf8);
        if (trimmedRole.IsEmpty)
            return true;

        if (isSoap11)
        {
            if (trimmedRole.SequenceEqual(Soap11ActorNextUtf8))
                return true;

            return expectedSecurityHeaderRole is not null &&
                EqualsUtf8Ordinal(trimmedRole, expectedSecurityHeaderRole);
        }

        // SOAP 1.2 Part 1 §2.2: A SOAP node MUST NOT act in the "none" role.
        // Check BEFORE expectedSecurityHeaderRole so misconfiguration can never act in role/none.
        if (trimmedRole.SequenceEqual(Soap12RoleNoneUtf8))
            return false;

        if (trimmedRole.SequenceEqual(Soap12RoleNextUtf8) ||
            trimmedRole.SequenceEqual(Soap12RoleUltimateReceiverUtf8))
        {
            return true;
        }

        return expectedSecurityHeaderRole is not null &&
            EqualsUtf8Ordinal(trimmedRole, expectedSecurityHeaderRole);
    }

    private static bool EqualsUtf8Ordinal(ReadOnlySpan<byte> utf8, string expected)
    {
        if (utf8.Length < expected.Length)
            return false;
        return string.Equals(Encoding.UTF8.GetString(utf8), expected, StringComparison.Ordinal);
    }

    private static ReadOnlySpan<byte> Soap11NamespaceUtf8 => "http://schemas.xmlsoap.org/soap/envelope/"u8;
    private static ReadOnlySpan<byte> Soap12NamespaceUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> Soap11ActorNextUtf8 => "http://schemas.xmlsoap.org/soap/actor/next"u8;
    private static ReadOnlySpan<byte> Soap12RoleNoneUtf8 => "http://www.w3.org/2003/05/soap-envelope/role/none"u8;
    private static ReadOnlySpan<byte> Soap12RoleNextUtf8 => "http://www.w3.org/2003/05/soap-envelope/role/next"u8;
    private static ReadOnlySpan<byte> Soap12RoleUltimateReceiverUtf8 => "http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver"u8;
    private static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsaNamespaceUtf8 => "http://www.w3.org/2005/08/addressing"u8;
    private static ReadOnlySpan<byte> Saml2NamespaceUtf8 => "urn:oasis:names:tc:SAML:2.0:assertion"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;
    private static ReadOnlySpan<byte> ExcC14nUriUtf8 => "http://www.w3.org/2001/10/xml-exc-c14n#"u8;

    private static string ChooseUnusedPrefix(string preferred, HashSet<string>? usedPrefixes)
    {
        if (usedPrefixes is null || !usedPrefixes.Contains(preferred))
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

    private static void WriteTimestampFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string wsuPrefix,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresUtc)
    {
        StackBuffer64<byte> guidBufStorage = default;
        Span<byte> guidBuf = guidBufStorage.AsSpan(40);
        "_stx_ts_"u8.CopyTo(guidBuf);
        Guid.NewGuid().TryFormat(guidBuf[8..], out int guidLen, "N");
        ReadOnlySpan<byte> tsIdUtf8 = guidBuf[..(8 + guidLen)];

        StackBuffer32<byte> timeBufStorage = default;
        Span<byte> timeBuf = timeBufStorage.AsSpan();

        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 8,
                MaxNameLength = 256,
                MaxAttributes = 8,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        writer.AddInheritedNamespace(wsuPrefix, WsuNamespace);

        writer.StartElement(wsuPrefix + ":Timestamp");
        writer.AttributeUtf8(wsuPrefix + ":Id", tsIdUtf8);

        writer.StartElement(wsuPrefix + ":Created");
        nowUtc.ToUniversalTime().TryFormat(timeBuf, out int createdLen, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        writer.TextUtf8(timeBuf[..createdLen]);
        writer.EndElement();

        writer.StartElement(wsuPrefix + ":Expires");
        expiresUtc.ToUniversalTime().TryFormat(timeBuf, out int expiresLen, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        writer.TextUtf8(timeBuf[..expiresLen]);
        writer.EndElement();

        writer.EndElement();
        writer.Complete();
    }

    private static void WriteSecurityElementFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string envelopePrefix,
        string soapPrefix,
        string wsuPrefix,
        bool isSoap11,
        string? expectedRole,
        ReadOnlySpan<byte> timestampUtf8)
    {
        string soapNs = isSoap11 ? Soap11Namespace : Soap12Namespace;
        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 8,
                MaxNameLength = 256,
                MaxAttributes = 16,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        if (envelopePrefix.Length > 0)
            writer.AddInheritedNamespace(envelopePrefix, soapNs);
        writer.AddInheritedNamespace(wsuPrefix, WsuNamespace);

        writer.StartElement("wsse:Security");
        writer.Attribute("xmlns:wsse", WsseNamespace);
        if (envelopePrefix.Length == 0)
            writer.Attribute("xmlns:s", soapNs);
        writer.Attribute(soapPrefix + ":mustUnderstand", "1");
        if (expectedRole is not null)
            writer.Attribute(soapPrefix + (isSoap11 ? ":actor" : ":role"), expectedRole);
        writer.WriteRawUtf8(timestampUtf8);
        writer.EndElement();
        writer.Complete();
    }

    private static void WriteHeaderElementFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string envelopePrefix,
        string soapPrefix,
        string wsuPrefix,
        bool isSoap11,
        ReadOnlySpan<byte> securityElementUtf8)
    {
        string soapNs = isSoap11 ? Soap11Namespace : Soap12Namespace;
        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 12,
                MaxNameLength = 256,
                MaxAttributes = 16,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        if (envelopePrefix.Length > 0)
            writer.AddInheritedNamespace(envelopePrefix, soapNs);
        writer.AddInheritedNamespace(wsuPrefix, WsuNamespace);

        if (envelopePrefix.Length > 0)
        {
            writer.StartElement(soapPrefix + ":Header");
        }
        else
        {
            writer.StartElement("Header");
            writer.Attribute("xmlns", soapNs);
        }
        writer.WriteRawUtf8(securityElementUtf8);
        writer.EndElement();
        writer.Complete();
    }

    private static void WriteSelfClosingReplacementUtf8(XmlPooledBufferWriter writer, ReadOnlySpan<byte> innerUtf8, string rawQName)
    {
        writer.Write(">"u8);
        writer.Write(innerUtf8);
        writer.Write("</"u8);
        WriteUtf8String(writer, rawQName);
        writer.Write(">"u8);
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
        DirectSignedInfo,
        DirectReference,
        DirectTransforms,
        EncryptedKey,
        EncryptedKeyKeyInfo,
        SecurityTokenReference,
    }

    private struct SmallOrdinalSet
    {
        [InlineArray(8)]
        private struct InlineBuffer
        {
            private string? _item;
        }

        private InlineBuffer _inline;
        private int _inlineCount;
        private HashSet<string>? _overflow;

        public readonly int Count => _overflow is not null ? _overflow.Count : _inlineCount;

        public bool Add(string value)
        {
            if (_overflow is not null)
                return _overflow.Add(value);

            for (int i = 0; i < _inlineCount; i++)
            {
                if (string.Equals(_inline[i], value, StringComparison.Ordinal))
                    return false;
            }

            if (_inlineCount < 8)
            {
                _inline[_inlineCount++] = value;
                return true;
            }

            _overflow = new HashSet<string>(16, StringComparer.Ordinal);
            for (int i = 0; i < 8; i++)
                _overflow.Add(_inline[i]!);
            return _overflow.Add(value);
        }
    }

    private readonly record struct FrameInfo(
        int StartOffset,
        int NameEndOffset,
        string? RawQName,
        string? WsuId,
        SlotKind Slot,
        bool InsideAssertion,
        XmlExpandedName? ExpandedName = null,
        bool HasStrChild = false,
        bool HasKeyInfoChild = false);

    private readonly record struct ElementSpan(
        int StartOffset,
        int NameEndOffset,
        int EndOffset,
        bool IsSelfClosing,
        string? RawQName,
        string? WsuId);

    private readonly record struct RefParamSpan(XmlExpandedName ExpandedName, ElementSpan Span);

    private readonly record struct SoapEnvelopeLayout(
        SoapEnvelopeVersions DetectedSoapVersion,
        string EnvelopePrefix,
        string? EnvelopeWsuPrefix,
        HashSet<string>? EnvelopeBoundPrefixes,
        int EnvelopeNameEnd,
        ElementSpan? Header,
        ElementSpan? Body,
        ElementSpan? Security,
        ElementSpan? Timestamp,
        ElementSpan? Action,
        ElementSpan? To,
        ElementSpan? MessageId,
        ElementSpan? RelatesTo,
        ElementSpan? ReplyTo,
        ElementSpan? FaultTo,
        ElementSpan? From,
        List<RefParamSpan>? ReferenceParameters,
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
}

internal sealed class WsSecurityStageException(
    XmlSecurityException inner,
    string stage,
    string? replayKeyHash,
    SoapEnvelopeVersions? detectedSoapVersion = null)
    : Exception(inner.Message, inner)
{
    internal XmlSecurityException InnerSecurityException { get; } = inner;
    internal string Stage { get; } = stage;
    internal string? ReplayKeyHash { get; } = replayKeyHash;
    internal SoapEnvelopeVersions? DetectedSoapVersion { get; } = detectedSoapVersion;
}
