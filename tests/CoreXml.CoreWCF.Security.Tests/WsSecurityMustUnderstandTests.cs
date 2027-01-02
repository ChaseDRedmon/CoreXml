using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class WsSecurityMustUnderstandTests : IDisposable
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string Soap11Ns = "http://schemas.xmlsoap.org/soap/envelope/";
    private const string WsaNs = "http://www.w3.org/2005/08/addressing";
    private const string Soap12RoleNone = "http://www.w3.org/2003/05/soap-envelope/role/none";
    private const string Soap12RoleNext = "http://www.w3.org/2003/05/soap-envelope/role/next";
    private const string Soap12RoleUltimateReceiver = "http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver";
    private const string Soap11ActorNext = "http://schemas.xmlsoap.org/soap/actor/next";
    private const string DefaultEndpoint = "https://service.example.invalid/mustunderstand";
    private const string DefaultAction = WsSecTestNames.EchoAction;

    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly RSA _senderKey = RSA.Create(2048);
    private readonly X509Certificate2 _senderCert;
    private readonly XmlSigningCredentials _senderCreds;
    private readonly IXmlSignerTrustPolicy _senderTrust;
    private readonly FixedTimeProvider _clock = new(FixedNow);

    public WsSecurityMustUnderstandTests()
    {
        var req = new CertificateRequest("CN=mustunderstand-sender.example.invalid", _senderKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _senderCert = req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
        _senderCreds = XmlSigningCredentials.FromRsa(_senderKey, _senderCert);
        _senderTrust = new PinnedCertificateTrustPolicy([_senderCert], _clock);
    }

    public void Dispose()
    {
        _senderCert.Dispose();
        _senderKey.Dispose();
    }

    [TestCase("1", null)]
    [TestCase("true", null)]
    [TestCase(" 1 ", null)]
    [TestCase("1", "")]
    [TestCase("1", Soap12RoleNext)]
    [TestCase("true", Soap12RoleUltimateReceiver)]
    public async Task Soap12_UnrecognizedMandatoryHeader_TargetedAtNode_IsRejected(string mustUnderstandValue, string? roleValue)
    {
        string roleAttr = roleValue is null ? string.Empty : $" s:role=\"{roleValue}\"";
        string customHeader = $"<x:SecretMand xmlns:x=\"urn:attacker:header\" s:mustUnderstand=\"{mustUnderstandValue}\"{roleAttr}>v</x:SecretMand>";
        byte[] signed = await ProtectSoap12Async(customHeader, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1);

        XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signed, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1));

        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        ex.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");
    }

    [Test]
    public async Task Soap12_UnrecognizedMandatoryHeader_MatchingExpectedRole_IsRejected_And_RoleNonePrecedenceHolds()
    {
        const string customRole = "urn:example:custom-sec-role";
        var customRoleProfile = new WsSecuritySoapProfile(
            name: "custom-role/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            expectedSecurityHeaderRole: customRole);

        string matchingHeader = $"<x:CustomMand xmlns:x=\"urn:example:custom\" s:mustUnderstand=\"1\" s:role=\"{customRole}\">v</x:CustomMand>";
        byte[] signedMatching = await ProtectSoap12Async(matchingHeader, customRoleProfile);
        XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signedMatching, customRoleProfile));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        ex.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        // SOAP 1.2 Part 1 §2.2: role/none MUST NEVER be acted upon even if ExpectedSecurityHeaderRole is misconfigured to role/none.
        var noneRoleProfile = new WsSecuritySoapProfile(
            name: "misconfigured-none-role/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            expectedSecurityHeaderRole: Soap12RoleNone);
        string noneHeader = $"<x:NoneMand xmlns:x=\"urn:example:custom\" s:mustUnderstand=\"1\" s:role=\"{Soap12RoleNone}\">v</x:NoneMand>";
        byte[] signedNone = await ProtectSoap12Async(noneHeader, noneRoleProfile);
        using ValidatedSoapEnvelope validated = await ValidateAsync(signedNone, noneRoleProfile);
        validated.Context.SoapBodyIsProtected.ShouldBeTrue();
    }

    [TestCase("1", Soap12RoleNone)]
    [TestCase("true", Soap12RoleNone)]
    [TestCase("1", "urn:example:other-intermediary")]
    [TestCase("0", null)]
    [TestCase("false", null)]
    [TestCase("0", Soap12RoleUltimateReceiver)]
    public async Task Soap12_UnrecognizedHeader_NotTargetedOrNotMandatory_IsAllowed(string mustUnderstandValue, string? roleValue)
    {
        string roleAttr = roleValue is null ? string.Empty : $" s:role=\"{roleValue}\"";
        string customHeader = $"<x:OptionalHdr xmlns:x=\"urn:example:opt\" s:mustUnderstand=\"{mustUnderstandValue}\"{roleAttr}>v</x:OptionalHdr>";
        byte[] signed = await ProtectSoap12Async(customHeader, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1);

        using ValidatedSoapEnvelope validated = await ValidateAsync(signed, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1);
        validated.Context.SoapBodyIsProtected.ShouldBeTrue();
    }

    [Test]
    public async Task Soap12_InvalidMustUnderstandLexicalValue_FailsClosed()
    {
        const string badHeader = "<x:BadMu xmlns:x=\"urn:example:bad\" s:mustUnderstand=\"yes\">v</x:BadMu>";
        byte[] signed = await ProtectSoap12Async(badHeader, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1);

        XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signed, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1));

        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_WSSEC_INVALID_MUST_UNDERSTAND");
    }

    [TestCase("1", null)]
    [TestCase("true", null)]
    [TestCase(" 1 ", null)]
    [TestCase("1", "")]
    [TestCase("1", Soap11ActorNext)]
    public async Task Soap11_UnrecognizedMandatoryHeader_TargetedAtNode_IsRejected_WhenBspNumericOff(string mustUnderstandValue, string? actorValue)
    {
        WsSecuritySoapProfile soap11NoBsp = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1
            .WithBsp11Compliance(Bsp11ComplianceChecks.None);

        string actorAttr = actorValue is null ? string.Empty : $" s:actor=\"{actorValue}\"";
        string customHeader = $"<x:Mand11 xmlns:x=\"urn:example:s11\" s:mustUnderstand=\"{mustUnderstandValue}\"{actorAttr}>v</x:Mand11>";
        byte[] signed = await ProtectSoap11Async(customHeader, soap11NoBsp);

        XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signed, soap11NoBsp));

        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        ex.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");
    }

    [Test]
    public async Task Soap11_ActorMatchingExpectedRole_Rejected_OtherActorAndZeroAllowed_And_Bsp11NumericRunsFirst()
    {
        const string customActor = "urn:example:soap11-actor";
        WsSecuritySoapProfile actorProfile = new WsSecuritySoapProfile(
            name: "soap11-actor/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            expectedSecurityHeaderRole: customActor)
            .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
            .WithBsp11Compliance(Bsp11ComplianceChecks.All);

        // Matching actor rejected with CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND
        string matching = $"<x:Mand11 xmlns:x=\"urn:example:s11\" s:mustUnderstand=\"1\" s:actor=\"{customActor}\">v</x:Mand11>";
        byte[] signedMatch = await ProtectSoap11Async(matching, actorProfile);
        XmlSecurityException matchEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signedMatch, actorProfile));
        matchEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        matchEx.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        // Unrelated custom actor allowed
        const string otherActor = "<x:Other11 xmlns:x=\"urn:example:s11\" s:mustUnderstand=\"1\" s:actor=\"urn:example:other-actor\">v</x:Other11>";
        byte[] signedOther = await ProtectSoap11Async(otherActor, actorProfile);
        using (ValidatedSoapEnvelope okOther = await ValidateAsync(signedOther, actorProfile))
        {
            okOther.Context.DetectedSoapVersion.ShouldBe(SoapEnvelopeVersions.Soap11);
        }

        // mustUnderstand="0" allowed
        const string zeroMu = "<x:Opt11 xmlns:x=\"urn:example:s11\" s:mustUnderstand=\"0\">v</x:Opt11>";
        byte[] signedZero = await ProtectSoap11Async(zeroMu, actorProfile);
        using (ValidatedSoapEnvelope okZero = await ValidateAsync(signedZero, actorProfile))
        {
            okZero.Context.DetectedSoapVersion.ShouldBe(SoapEnvelopeVersions.Soap11);
        }

        // BSP 1.1 R3209 numeric check MUST run BEFORE unrecognized mustUnderstand rejection on mustUnderstand="true"
        const string nonNumericMand = "<x:Mand11 xmlns:x=\"urn:example:s11\" s:mustUnderstand=\"true\">v</x:Mand11>";
        byte[] signedNonNumeric = await ProtectSoap11Async(nonNumericMand, actorProfile);
        XmlSecurityException bspEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await ValidateAsync(signedNonNumeric, actorProfile));
        bspEx.FailureCode.ShouldBe("CXML_WSSEC_BSP11_MUST_UNDERSTAND_NOT_NUMERIC");
    }

    [Test]
    public async Task ProfileCoupledOptionalHeaders_RejectedWhenDisabled_AcceptedWhenEnabled_And_BodyMustUnderstandIgnored()
    {
        WsSecuritySoapProfile baseProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;
        WsSecuritySoapProfile noRelatesToProfile = new(
            name: "no-relatesto/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: true,
            requireMessageIdHeader: true,
            requireRelatesToHeader: false,
            signRelatesToWhenPresent: false);

        (string HeaderXml, WsSecuritySoapProfile DisabledProfile, WsSecuritySoapProfile EnabledProfile)[] cases =
        [
            (
                "<a:ReplyTo s:mustUnderstand=\"1\"><a:Address>https://reply.example.invalid/ep</a:Address></a:ReplyTo>",
                baseProfile,
                baseProfile.WithExtendedHeaderProtection(signReplyToWhenPresent: true)
            ),
            (
                "<a:FaultTo s:mustUnderstand=\"1\"><a:Address>https://fault.example.invalid/ep</a:Address></a:FaultTo>",
                baseProfile,
                baseProfile.WithExtendedHeaderProtection(signFaultToWhenPresent: true)
            ),
            (
                "<a:From s:mustUnderstand=\"1\"><a:Address>https://from.example.invalid/ep</a:Address></a:From>",
                baseProfile,
                baseProfile.WithExtendedHeaderProtection(signFromWhenPresent: true)
            ),
            (
                "<app:Tenant xmlns:app=\"urn:example:tenant\" a:IsReferenceParameter=\"true\" s:mustUnderstand=\"1\">tenant-42</app:Tenant>",
                baseProfile,
                baseProfile.WithExtendedHeaderProtection(signReferenceParametersWhenPresent: true)
            ),
            (
                "<a:RelatesTo s:mustUnderstand=\"1\">urn:uuid:rel-1</a:RelatesTo>",
                noRelatesToProfile,
                baseProfile
            ),
        ];

        foreach ((string headerXml, WsSecuritySoapProfile disabledProfile, WsSecuritySoapProfile enabledProfile) in cases)
        {
            byte[] signedDisabled = await ProtectSoap12Async(headerXml, disabledProfile);
            XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await ValidateAsync(signedDisabled, disabledProfile));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
            ex.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

            byte[] signedEnabled = await ProtectSoap12Async(headerXml, enabledProfile);
            using ValidatedSoapEnvelope ok = await ValidateAsync(signedEnabled, enabledProfile);
            ok.Context.SoapBodyIsProtected.ShouldBeTrue();
        }

        // mustUnderstand inside <s:Body> (depth != 3 in Header) is ignored.
        byte[] bodyMuEnvelope = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{DefaultAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{DefaultEndpoint}</a:To>" +
            $"<a:MessageID>urn:uuid:body-mu-{Guid.NewGuid():N}</a:MessageID>" +
            $"</s:Header>" +
            $"<s:Body><Ping xmlns=\"urn:example:p\" s:mustUnderstand=\"1\">ok</Ping></s:Body>" +
            $"</s:Envelope>");
        byte[] signedBodyMu = await WsSecuritySoapProtector.ProtectAsync(bodyMuEnvelope, new WsSecuritySoapProtectionOptions
        {
            Profile = baseProfile,
            SigningCredentials = _senderCreds,
            TimeProvider = _clock,
        });
        using ValidatedSoapEnvelope okBodyMu = await ValidateAsync(signedBodyMu, baseProfile);
        okBodyMu.Context.SoapBodyIsProtected.ShouldBeTrue();
    }

    [Test]
    public async Task WsSecuritySoapMiddleware_ReturnsHttp500MustUnderstandFault_ForSoap12_Soap11_And_DualModeDisguisedSoap11()
    {
        const string attackerHeader = "<evil:AttackerHeaderName xmlns:evil=\"urn:attacker:secret-ns\" s:mustUnderstand=\"1\">boom</evil:AttackerHeaderName>";

        // 1. SOAP 1.2 middleware -> HTTP 500, application/soap+xml, s:MustUnderstand, zero dispatch, zero QName reflection
        byte[] soap12Signed = await ProtectSoap12Async(attackerHeader, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1);
        var soap12Audits = new List<SoapSecurityAuditEvent>();
        bool soap12Dispatched = false;
        var soap12Middleware = new WsSecuritySoapMiddleware(
            _ => { soap12Dispatched = true; return Task.CompletedTask; },
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = _clock,
                AuditCallback = soap12Audits.Add,
            });

        var ctx12 = new DefaultHttpContext();
        ctx12.Request.Method = HttpMethods.Post;
        ctx12.Request.Path = "/soap12";
        ctx12.Request.ContentType = $"application/soap+xml; charset=utf-8; action=\"{DefaultAction}\"";
        ctx12.Request.Body = new MemoryStream(soap12Signed);
        var resp12 = new MemoryStream();
        ctx12.Response.Body = resp12;

        await soap12Middleware.InvokeAsync(ctx12);

        soap12Dispatched.ShouldBeFalse();
        ctx12.Response.StatusCode.ShouldBe(StatusCodes.Status500InternalServerError);
        ctx12.Response.ContentType.ShouldStartWith("application/soap+xml", Case.Insensitive);
        string fault12Xml = Encoding.UTF8.GetString(resp12.ToArray());
        fault12Xml.ShouldNotContain("AttackerHeaderName", Case.Sensitive);
        fault12Xml.ShouldNotContain("urn:attacker:secret-ns", Case.Sensitive);
        XDocument doc12 = XDocument.Parse(fault12Xml);
        doc12.Root!.Name.NamespaceName.ShouldBe(Soap12Ns);
        doc12.Descendants(XName.Get("Value", Soap12Ns)).Single().Value.ShouldBe("s:MustUnderstand");
        soap12Audits.ShouldHaveSingleItem();
        soap12Audits[0].Succeeded.ShouldBeFalse();
        soap12Audits[0].FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        soap12Audits[0].FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        // 2. SOAP 1.1 disguised with application/soap+xml in dual-mode Soap11AndSoap12 -> HTTP 500, text/xml, soap:MustUnderstand!
        WsSecuritySoapProfile dualProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11AndSoap12);
        byte[] soap11Signed = await ProtectSoap11Async(attackerHeader, dualProfile);
        var dualAudits = new List<SoapSecurityAuditEvent>();
        bool dualDispatched = false;
        var dualMiddleware = new WsSecuritySoapMiddleware(
            _ => { dualDispatched = true; return Task.CompletedTask; },
            new WsSecuritySoapValidationOptions
            {
                Profile = dualProfile,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = _clock,
                AuditCallback = dualAudits.Add,
            });

        var ctxDual = new DefaultHttpContext();
        ctxDual.Request.Method = HttpMethods.Post;
        ctxDual.Request.Path = "/dual";
        ctxDual.Request.ContentType = "application/soap+xml; charset=utf-8";
        ctxDual.Request.Headers["SOAPAction"] = $"\"{DefaultAction}\"";
        ctxDual.Request.Body = new MemoryStream(soap11Signed);
        var respDual = new MemoryStream();
        ctxDual.Response.Body = respDual;

        await dualMiddleware.InvokeAsync(ctxDual);

        dualDispatched.ShouldBeFalse();
        ctxDual.Response.StatusCode.ShouldBe(StatusCodes.Status500InternalServerError);
        ctxDual.Response.ContentType.ShouldStartWith("text/xml", Case.Insensitive);
        string fault11Xml = Encoding.UTF8.GetString(respDual.ToArray());
        fault11Xml.ShouldNotContain("AttackerHeaderName", Case.Sensitive);
        fault11Xml.ShouldNotContain("urn:attacker:secret-ns", Case.Sensitive);
        XDocument doc11 = XDocument.Parse(fault11Xml);
        doc11.Root!.Name.NamespaceName.ShouldBe(Soap11Ns);
        doc11.Descendants("faultcode").Single().Value.ShouldBe("soap:MustUnderstand");
        doc11.Descendants("detail").Single().Value.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");
        dualAudits.ShouldHaveSingleItem();
        dualAudits[0].FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");
    }

    private ValueTask<byte[]> ProtectSoap12Async(string extraHeaderXml, WsSecuritySoapProfile profile)
    {
        byte[] plain = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{DefaultAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{DefaultEndpoint}</a:To>" +
            $"<a:MessageID>urn:uuid:mu12-{Guid.NewGuid():N}</a:MessageID>" +
            extraHeaderXml +
            $"</s:Header>" +
            $"<s:Body><Ping xmlns=\"urn:example:p\">ok</Ping></s:Body>" +
            $"</s:Envelope>");

        return WsSecuritySoapProtector.ProtectAsync(plain, new WsSecuritySoapProtectionOptions
        {
            Profile = profile,
            SigningCredentials = _senderCreds,
            TimeProvider = _clock,
        });
    }

    private ValueTask<byte[]> ProtectSoap11Async(string extraHeaderXml, WsSecuritySoapProfile profile)
    {
        byte[] plain = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action>{DefaultAction}</a:Action>" +
            $"<a:To>{DefaultEndpoint}</a:To>" +
            $"<a:MessageID>urn:uuid:mu11-{Guid.NewGuid():N}</a:MessageID>" +
            extraHeaderXml +
            $"</s:Header>" +
            $"<s:Body><Ping xmlns=\"urn:example:p\">ok</Ping></s:Body>" +
            $"</s:Envelope>");

        return WsSecuritySoapProtector.ProtectAsync(plain, new WsSecuritySoapProtectionOptions
        {
            Profile = profile,
            SigningCredentials = _senderCreds,
            TimeProvider = _clock,
        });
    }

    private ValueTask<ValidatedSoapEnvelope> ValidateAsync(byte[] protectedEnvelope, WsSecuritySoapProfile profile) =>
        WsSecuritySoapProtector.ValidateAsync(protectedEnvelope, new WsSecuritySoapValidationOptions
        {
            Profile = profile,
            SignerTrustPolicy = _senderTrust,
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = _clock,
        });

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
