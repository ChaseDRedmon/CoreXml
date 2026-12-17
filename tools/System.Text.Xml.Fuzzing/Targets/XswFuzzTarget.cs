using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Fuzzing.Targets;

internal static class XswFuzzTarget
{
    private const string EnvNs = "urn:fuzz:env";
    private const string HdrNs = "urn:fuzz:hdr";
    private const string BodyNs = "urn:fuzz:body";

    private static readonly XmlTargetSelector BodySelector = XmlTargetSelector.ForIdentifiedElement(
        new XmlExpandedName("Body", BodyNs),
        XmlIdAttributeRule.Id,
        [new XmlExpandedName("Envelope", EnvNs)]);

    private static readonly XmlSecurityLimits BoundedLimits = new()
    {
        MaxInputBytes = 65_536,
        MaxDecodedCharacters = 65_536,
        MaxDepth = 32,
        MaxAttributesPerElement = 32,
        MaxNamespaceBindings = 32,
        MaxIdsInDocument = 64,
        MaxReferences = 4,
        MaxDecodedBase64Bytes = 32_768,
        MaxExpandedCanonicalBytes = 131_072,
        MaxAggregateWorkUnits = 200_000,
    };

    private static readonly Lazy<XswBaseline> Baseline = new(CreateBaseline);

    private sealed class XswBaseline
    {
        public required X509Certificate2 Cert { get; init; }
        public required PinnedCertificateTrustPolicy TrustPolicy { get; init; }
        public required StaticRsaDecryptionKeyResolver DecryptionResolver { get; init; }
        public required string SignedXml { get; init; }
        public required byte[] SignedUtf8 { get; init; }
        public required string SignedBodyFragment { get; init; }
    }

    private static XswBaseline CreateBaseline()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=fuzz-xsw.stx.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        X509Certificate2 cert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);

        const string unsignedXml =
            """<env:Envelope xmlns:env="urn:fuzz:env" xmlns:hdr="urn:fuzz:hdr" xmlns:b="urn:fuzz:body"><hdr:Header/><b:Body Id="target-1"><b:Order><b:Amount>100</b:Amount><b:Recipient>LEGIT</b:Recipient></b:Order></b:Body></env:Envelope>""";

        byte[] signedUtf8 = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(unsignedXml),
            BodySelector,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1,
                Limits = BoundedLimits,
                IncludeKeyInfoCertificate = true,
            });

        string signedXml = Encoding.UTF8.GetString(signedUtf8);
        int bodyStart = signedXml.IndexOf("<b:Body", StringComparison.Ordinal);
        int bodyEnd = signedXml.IndexOf("</b:Body>", StringComparison.Ordinal) + "</b:Body>".Length;
        string bodyFragment = signedXml.Substring(bodyStart, bodyEnd - bodyStart);

        return new XswBaseline
        {
            Cert = cert,
            TrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false, requireDigitalSignatureKeyUsage: true),
            DecryptionResolver = StaticRsaDecryptionKeyResolver.FromCertificate(cert),
            SignedXml = signedXml,
            SignedUtf8 = signedUtf8,
            SignedBodyFragment = bodyFragment,
        };
    }

    public static void Run(FuzzInput input)
    {
        XswBaseline b = Baseline.Value;
        var verifyOptions = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1,
            Limits = BoundedLimits,
        };

        int mode = input.MutationSelector % 10;
        if (mode == 9)
        {
            // Raw untrusted payload fuzzing of preflight, XMLDSig verify, and XML Encryption decrypt
            FuzzRawCryptoParsers(input.Payload, b, verifyOptions);
            return;
        }

        string safeSnippet = SanitizeForXmlText(input.Payload);
        byte[] mutated;
        bool mustReject = true;

        switch (mode)
        {
            case 0:
                // XSW1: Replace active Body with attacker payload FIRST, then clone-and-wrap authentic
                // signed Body into <hdr:Header><hdr:Wrapper>...</hdr:Wrapper></hdr:Header> so the signed
                // fragment survives intact inside the wrapper while the active Body is forged.
                mutated = Encoding.UTF8.GetBytes(
                    b.SignedXml
                        .Replace(b.SignedBodyFragment, $"""<b:Body Id="forged-1"><b:Order><b:Amount>999999</b:Amount><b:Recipient>ATTACKER{safeSnippet}</b:Recipient></b:Order></b:Body>""", StringComparison.Ordinal)
                        .Replace("<hdr:Header/>", $"<hdr:Header><hdr:Wrapper>{b.SignedBodyFragment}</hdr:Wrapper></hdr:Header>", StringComparison.Ordinal));
                break;

            case 1:
                // XSW2: Duplicate Id="target-1" sibling forged Body injected before or after signed Body
                string forgedDup = $"""<b:Body Id="target-1"><b:Order><b:Amount>999999</b:Amount><b:Recipient>ATTACKER{safeSnippet}</b:Recipient></b:Order></b:Body>""";
                mutated = Encoding.UTF8.GetBytes(
                    (input.SecondarySelector & 1) == 0
                        ? b.SignedXml.Replace("<b:Body", forgedDup + "<b:Body", StringComparison.Ordinal)
                        : b.SignedXml.Replace("</env:Envelope>", forgedDup + "</env:Envelope>", StringComparison.Ordinal));
                break;

            case 2:
                // Cross-ID-attribute collision: inject Body with ID / wsu:Id / xml:id = "target-1"
                string attr = (input.SecondarySelector % 3) switch
                {
                    0 => """ID="target-1" """,
                    1 => """xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd" wsu:Id="target-1" """,
                    _ => """xml:id="target-1" """,
                };
                string crossIdBody = $"""<b:Body {attr}><b:Order><b:Amount>999999</b:Amount><b:Recipient>ATTACKER</b:Recipient></b:Order></b:Body>""";
                mutated = Encoding.UTF8.GetBytes(b.SignedXml.Replace("<hdr:Header/>", $"<hdr:Header>{crossIdBody}</hdr:Header>", StringComparison.Ordinal));
                // Note: cross-ID under Header is NOT at ExpectedAncestorPath=[Envelope], so if verify passes it MUST still return LEGIT, never ATTACKER.
                mustReject = false;
                break;

            case 3:
                // Relocate signed Body inside Header (violates ExpectedAncestorPath=[Envelope])
                mutated = Encoding.UTF8.GetBytes(
                    b.SignedXml
                        .Replace(b.SignedBodyFragment, string.Empty, StringComparison.Ordinal)
                        .Replace("<hdr:Header/>", $"<hdr:Header>{b.SignedBodyFragment}</hdr:Header>", StringComparison.Ordinal));
                break;

            case 4:
                // Namespace URI shift on signed Body
                mutated = Encoding.UTF8.GetBytes(
                    b.SignedXml.Replace("xmlns:b=\"urn:fuzz:body\"", "xmlns:b=\"urn:fuzz:evil\"", StringComparison.Ordinal));
                break;

            case 5:
                // Tamper/strip signature element or inject a second Signature element
                mutated = Encoding.UTF8.GetBytes(
                    (input.SecondarySelector & 1) == 0
                        ? b.SignedXml.Replace("Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"", "Algorithm=\"http://www.w3.org/TR/2001/REC-xml-c14n-20010315\"", StringComparison.Ordinal)
                        : b.SignedXml.Replace("</env:Envelope>", "<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"/> </env:Envelope>", StringComparison.Ordinal));
                break;

            case 6:
                // Direct post-signature payload tampering inside signed Body
                mutated = Encoding.UTF8.GetBytes(
                    b.SignedXml.Replace("<b:Amount>100</b:Amount>", $"<b:Amount>999999</b:Amount><!--{safeSnippet}-->", StringComparison.Ordinal));
                break;

            case 7:
                // Unsigned sibling injection into <hdr:Header>: verify that if verification succeeds,
                // VerifiedXmlSelection strictly binds ONLY to the signed LEGIT node and excludes ATTACKER.
                mutated = Encoding.UTF8.GetBytes(
                    b.SignedXml.Replace("<hdr:Header/>", $"<hdr:Header><hdr:Decoy>ATTACKER{safeSnippet}</hdr:Decoy></hdr:Header>", StringComparison.Ordinal));
                mustReject = false;
                break;

            default:
                // Mode 8: Raw byte-level XOR mutation across the entire signed UTF-8 document (including <ds:Signature>)
                mutated = (byte[])b.SignedUtf8.Clone();
                if (!input.Payload.IsEmpty)
                {
                    int pos = ((input.SecondarySelector << 4) | (input.Payload[0] & 0x0F)) % mutated.Length;
                    byte xorMask = input.Payload[0] == 0 ? (byte)0x01 : input.Payload[0];
                    mutated[pos] ^= xorMask;
                    if (input.Payload.Length > 1)
                    {
                        int pos2 = (pos + (input.Payload[1] << 2) + 1) % mutated.Length;
                        mutated[pos2] ^= (byte)(input.Payload[1] == 0 ? 0x01 : input.Payload[1]);
                    }
                }
                else
                {
                    mutated[mutated.Length / 2] ^= 0x01;
                }
                // A byte flip in unsigned whitespace/header could still yield the intact signed Body,
                // so rely on Invariant 1 (exact LEGIT/100 content check) for mode 8.
                mustReject = false;
                break;
        }

        try
        {
            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(mutated, BodySelector, b.TrustPolicy, verifyOptions);
            string verifiedText = Encoding.UTF8.GetString(verified.ToUtf8Bytes());

            // Invariant 1: Tampered/ATTACKER data must NEVER emerge from a verified selection
            if (verifiedText.Contains("ATTACKER", StringComparison.Ordinal) ||
                verifiedText.Contains("999999", StringComparison.Ordinal) ||
                !verifiedText.Contains("<b:Recipient>LEGIT</b:Recipient>", StringComparison.Ordinal) ||
                !verifiedText.Contains("<b:Amount>100</b:Amount>", StringComparison.Ordinal))
            {
                throw new FuzzOracleViolationException(
                    $"XSW SECURITY BREACH (mode={mode}): VerifiedXmlSelection returned tampered/unexpected content: {verifiedText}");
            }

            // Invariant 2: Mutations known to violate signature integrity/ancestor/uniqueness must never verify
            if (mustReject)
            {
                throw new FuzzOracleViolationException(
                    $"XSW SECURITY BREACH (mode={mode}): Mutation that must be rejected passed XmlEnvelopedSignature.Verify!");
            }
        }
        catch (Exception ex) when (C14nFuzzTarget.IsExpectedCryptoException(ex))
        {
            // Properly rejected.
        }
    }

    private static void FuzzRawCryptoParsers(ReadOnlySpan<byte> payload, XswBaseline b, XmlVerificationOptions verifyOptions)
    {
        try
        {
            _ = XmlSecurityPreflight.Analyze(payload, BodySelector, signatureProfile: null, limits: BoundedLimits);
        }
        catch (Exception ex) when (C14nFuzzTarget.IsExpectedCryptoException(ex))
        {
        }

        try
        {
            using VerifiedXmlSelection _ = XmlEnvelopedSignature.Verify(payload, BodySelector, b.TrustPolicy, verifyOptions);
        }
        catch (Exception ex) when (C14nFuzzTarget.IsExpectedCryptoException(ex))
        {
        }

        try
        {
            using DecryptedXmlResult _ = XmlEncryption.Decrypt(
                payload,
                BodySelector,
                b.DecryptionResolver,
                new XmlDecryptionOptions { Limits = BoundedLimits });
        }
        catch (Exception ex) when (C14nFuzzTarget.IsExpectedCryptoException(ex) || ex is CryptographicException)
        {
        }
    }

    private static string SanitizeForXmlText(ReadOnlySpan<byte> raw)
    {
        if (raw.IsEmpty)
            return string.Empty;
        int len = Math.Min(raw.Length, 32);
        var sb = new StringBuilder(len);
        for (int i = 0; i < len; i++)
        {
            byte ch = raw[i];
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                sb.Append((char)ch);
        }
        return sb.ToString();
    }
}
