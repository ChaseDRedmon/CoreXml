using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SystemTextXml.CoreWCF.Security.Tests;

[MessageContract(IsWrapped = false)]
public sealed class XuaQueryMessage
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; } = null!;

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class XuaAckMessage
{
    [MessageBodyMember(Name = "Receipt", Namespace = XuaTestNames.App)]
    public string Value { get; set; } = null!;
}

internal static class XuaTestNames
{
    internal const string App = "urn:example:xua";
    internal const string Read = App + ":read";
    internal const string Reply = App + ":received";
    internal const string Organization = "urn:oasis:names:tc:xspa:1.0:subject:organization";
    internal const string Role = "urn:oasis:names:tc:xacml:2.0:subject:role";
    internal const string Display = "urn:oasis:names:tc:xspa:1.0:subject:subject-id";
    internal const string PurposeOfUse = "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse";
    internal const string Issuer = "https://issuer.example.invalid/xua";
    internal const string Audience = "https://service.example.invalid/xua";
    internal static readonly DateTimeOffset HistoricalClock = new(2026, 4, 1, 12, 5, 0, TimeSpan.Zero);
}

[ServiceContract(Namespace = XuaTestNames.App), XmlSerializerFormat]
public interface IXuaStockService
{
    [OperationContract(Action = XuaTestNames.Read, ReplyAction = XuaTestNames.Reply)]
    XuaAckMessage Read(XuaQueryMessage message);
}

[ServiceContract(Namespace = XuaTestNames.App), XmlSerializerFormat]
public interface IXuaReflectionService
{
    [UseSystemTextXml]
    [OperationContract(Action = XuaTestNames.Read, ReplyAction = XuaTestNames.Reply)]
    XuaAckMessage Read(XuaQueryMessage message);
}

[ServiceContract(Namespace = XuaTestNames.App), XmlSerializerFormat]
public interface IXuaGeneratedService
{
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = XuaTestNames.Read, ReplyAction = XuaTestNames.Reply)]
    XuaAckMessage Read(XuaQueryMessage message);
}

public sealed class XuaServiceRecorder
{
    public int Calls;
    public string? LastAssertionId;
    public string? LastBodyIdExtension;
    public bool LastBodyWasProtected = true;
}

public sealed class XuaDispatchService(IHttpContextAccessor accessor, XuaServiceRecorder recorder)
    : IXuaStockService, IXuaReflectionService, IXuaGeneratedService
{
    public XuaAckMessage Read(XuaQueryMessage message)
    {
        Interlocked.Increment(ref recorder.Calls);
        HttpContext http = accessor.HttpContext ?? throw new InvalidOperationException("Missing HttpContext.");
        AuthenticatedXuaContext auth = http.Features.Get<AuthenticatedXuaContext>()
            ?? throw new InvalidOperationException("Missing AuthenticatedXuaContext.");

        // Identity must come strictly from middleware-validated principal, NEVER from deserialized DTO.
        ClaimsPrincipal principal = http.User;
        if (!ReferenceEquals(principal, auth.Principal) || principal.Identity?.IsAuthenticated != true)
            throw new InvalidDataException("Principal mismatch.");

        if (!string.Equals(principal.FindFirstValue(ClaimTypes.NameIdentifier), "synthetic-47", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected NameIdentifier claim.");
        if (!string.Equals(principal.FindFirstValue(XuaTestNames.Display), "Zoë & 李", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected Display claim.");
        if (!principal.FindAll(XuaTestNames.Organization).Select(c => c.Value).SequenceEqual(["North", "South", "West"], StringComparer.Ordinal))
            throw new InvalidDataException("Ordered organization claims did not match.");
        if (principal.Claims.Any(c => !string.Equals(c.Issuer, auth.Issuer, StringComparison.Ordinal)))
            throw new InvalidDataException("Unexpected claim issuer.");

        XElement role = XElement.Parse(principal.FindAll(XuaTestNames.Role).Single().Value);
        if (role.Name != XName.Get("Role", "urn:hl7-org:v3") ||
            !string.Equals((string?)role.Attribute("code"), "46255001", StringComparison.Ordinal) ||
            !string.Equals((string?)role.Attribute("codeSystem"), "2.16.840.1.113883.6.96", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Unexpected coded HL7 Role claim.");
        }

        recorder.LastAssertionId = auth.AssertionId;
        recorder.LastBodyIdExtension = message.Body.Id?.Extension;
        recorder.LastBodyWasProtected = auth.SoapBodyIsProtected;
        return new XuaAckMessage { Value = auth.AssertionId };
    }
}

public sealed class XuaCoreWcfEndToEndTests
{
    private static readonly string FixtureDir = LocateXuaFixtureDirectory();
    private static readonly XNamespace SoapNs = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace WsaNs = "http://www.w3.org/2005/08/addressing";

    [Theory]
    [InlineData(XuaVerificationMode.SingleVerify)]
    [InlineData(XuaVerificationMode.DualVerify)]
    public async Task StockReflectionAndGenerated_PositiveAndNegativeMatrix_MatchesInBothVerifyModes(XuaVerificationMode mode)
    {
        using X509Certificate2 trustedCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(FixtureDir, "trusted.pem")));
        var clock = new FixedTimeProvider(XuaTestNames.HistoricalClock);
        var audits = new ConcurrentQueue<SoapSecurityAuditEvent>();
        var recorder = new XuaServiceRecorder();

        // Use a non-blocking test replay cache for the multi-mode fixture matrix (replay tested separately below)
        var options = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = clock,
            VerificationMode = mode,
            AuditCallback = audits.Enqueue,
        };

        await using WebApplication app = await StartHostAsync(options, recorder);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        string[] cases = ["intact", "changed", "untrusted", "expired", "audience", "missing", "double"];

        foreach (string dispatchMode in new[] { "stock", "reflection", "generated" })
        foreach (bool extraNs in new[] { false, true })
        foreach (string testCase in cases)
        {
            var endpoint = new Uri(new Uri(app.Urls.Single()), dispatchMode);
            string fixtureName = testCase is "missing" or "double" ? "intact" : testCase;
            string assertionXml = File.ReadAllText(Path.Combine(FixtureDir, fixtureName + ".xml"), new UTF8Encoding(false, true));
            string msgId = "urn:uuid:" + Guid.NewGuid().ToString("D");
            string envelope = BuildSoapEnvelope(endpoint, msgId, bodyXml, assertionXml, testCase, extraNs);

            int beforeCalls = Volatile.Read(ref recorder.Calls);
            using HttpResponseMessage response = await SendSoapAsync(client, endpoint, envelope);
            int deltaCalls = Volatile.Read(ref recorder.Calls) - beforeCalls;
            string respBody = await response.Content.ReadAsStringAsync();

            bool expectAccept = string.Equals(testCase, "intact", StringComparison.Ordinal);
            Assert.Equal(expectAccept ? 1 : 0, deltaCalls);

            if (expectAccept)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                XElement reply = XElement.Parse(respBody);
                Assert.Equal("_example_intact", reply.Element(SoapNs + "Body")?.Element(XName.Get("Receipt", XuaTestNames.App))?.Value);
                Assert.Equal(msgId, reply.Element(SoapNs + "Header")?.Element(WsaNs + "RelatesTo")?.Value);
                Assert.False(recorder.LastBodyWasProtected);
            }
            else
            {
                Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("application/soap+xml", response.Content.Headers.ContentType?.MediaType);
                XElement fault = XElement.Parse(respBody);
                Assert.NotNull(fault.Element(SoapNs + "Body")?.Element(SoapNs + "Fault"));
                // Privacy check: fault never leaks assertion ID, claims, or patient data
                Assert.DoesNotContain("synthetic-47", respBody, StringComparison.Ordinal);
                Assert.DoesNotContain("Zoë", respBody, StringComparison.Ordinal);
                Assert.DoesNotContain("MSG-ITI55-REQ-0001", respBody, StringComparison.Ordinal);
            }
        }

        // Verify audit records never contain raw assertion IDs, claims, or patient data
        Assert.NotEmpty(audits);
        foreach (SoapSecurityAuditEvent ev in audits)
        {
            Assert.DoesNotContain("synthetic-47", ev.Stage + ev.FailureCode + ev.EndpointPath + ev.ReplayKeyHashSha256, StringComparison.Ordinal);
            Assert.DoesNotContain("_example_intact", ev.Stage + ev.FailureCode + ev.EndpointPath + ev.ReplayKeyHashSha256, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ConcurrentReplay_StrictlyOneRequestDispatches_AndUnavailableCacheFailsClosed()
    {
        using X509Certificate2 trustedCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(FixtureDir, "trusted.pem")));
        var clock = new FixedTimeProvider(XuaTestNames.HistoricalClock);
        var replayCache = new BoundedMemoryReplayCache(maxEntries: 64);
        var recorder = new XuaServiceRecorder();

        var options = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = replayCache,
            TimeProvider = clock,
        };

        await using WebApplication app = await StartHostAsync(options, recorder);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        string assertionXml = File.ReadAllText(Path.Combine(FixtureDir, "intact.xml"), new UTF8Encoding(false, true));
        var endpoint = new Uri(new Uri(app.Urls.Single()), "generated");

        // Fire 12 simultaneous requests carrying the exact same assertion ID -> strictly 1 succeeds, 11 rejected!
        Task<HttpResponseMessage>[] tasks = new Task<HttpResponseMessage>[12];
        for (int i = 0; i < tasks.Length; i++)
        {
            string env = BuildSoapEnvelope(endpoint, "urn:uuid:" + Guid.NewGuid().ToString("D"), bodyXml, assertionXml, "intact", extraNs: false);
            tasks[i] = SendSoapAsync(client, endpoint, env);
        }

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);
        int okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        int rejectedCount = responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized);
        foreach (HttpResponseMessage r in responses)
            r.Dispose();

        Assert.Equal(1, okCount);
        Assert.Equal(11, rejectedCount);
        Assert.Equal(1, Volatile.Read(ref recorder.Calls));

        // Unavailable / throwing replay cache fails closed (503, 0 calls)
        var throwingRecorder = new XuaServiceRecorder();
        var throwingOptions = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new ThrowingReplayCache(),
            TimeProvider = clock,
        };
        await using WebApplication failApp = await StartHostAsync(throwingOptions, throwingRecorder);
        var failEndpoint = new Uri(new Uri(failApp.Urls.Single()), "stock");
        string failEnv = BuildSoapEnvelope(failEndpoint, "urn:uuid:" + Guid.NewGuid().ToString("D"), bodyXml, assertionXml, "intact", extraNs: false);
        using HttpResponseMessage failResp = await SendSoapAsync(client, failEndpoint, failEnv);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failResp.StatusCode);
        Assert.Equal(0, Volatile.Read(ref throwingRecorder.Calls));
    }

    [Fact]
    public void ExtendedNegativeMatrix_WrongIssuer_FutureToken_KeyRotation_WrongLocation_AmbiguousId_PurposeOfUse_AndBodyUnprotected()
    {
        using var rsa1 = RSA.Create(2048);
        using var cert1 = CreateSelfSigned(rsa1, "CN=xua-v1.invalid");
        using var rsa2 = RSA.Create(2048);
        using var cert2 = CreateSelfSigned(rsa2, "CN=xua-v2.invalid");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedTimeProvider(now);

        byte[] BuildSignedSoap(
            X509Certificate2 signingCert,
            string assertionId,
            string issuer,
            string audience,
            DateTimeOffset notBefore,
            DateTimeOffset notOnOrAfter,
            string? bodyOverride = null,
            bool placeInBody = false,
            bool duplicateIdInBody = false,
            bool omitMustUnderstand = false,
            string? role = null,
            string? recipient = null,
            string? inResponseTo = null,
            string? confirmationMethod = null,
            DateTimeOffset? issueInstantOverride = null)
        {
            string scData = recipient is not null || inResponseTo is not null
                ? $"<saml:SubjectConfirmationData{(recipient is not null ? $" Recipient=\"{recipient}\"" : "")}{(inResponseTo is not null ? $" InResponseTo=\"{inResponseTo}\"" : "")} NotOnOrAfter=\"{notOnOrAfter:O}\"/>"
                : string.Empty;
            string method = confirmationMethod ?? "urn:oasis:names:tc:SAML:2.0:cm:bearer";
            DateTimeOffset issueInstant = issueInstantOverride ?? notBefore;
            string assertion =
                $"<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" Version=\"2.0\" ID=\"{assertionId}\" IssueInstant=\"{issueInstant:O}\">" +
                $"<saml:Issuer>{issuer}</saml:Issuer>" +
                $"<saml:Subject><saml:NameID>clinician-1</saml:NameID><saml:SubjectConfirmation Method=\"{method}\">{scData}</saml:SubjectConfirmation></saml:Subject>" +
                $"<saml:Conditions NotBefore=\"{notBefore:O}\" NotOnOrAfter=\"{notOnOrAfter:O}\"><saml:AudienceRestriction><saml:Audience>{audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
                "<saml:AttributeStatement>" +
                "<saml:Attribute Name=\"urn:oasis:names:tc:xspa:1.0:subject:purposeofuse\"><saml:AttributeValue><PurposeOfUse xmlns=\"urn:hl7-org:v3\" code=\"TREATMENT\" codeSystem=\"2.16.840.1.113883.3.18.7.1\"/></saml:AttributeValue></saml:Attribute>" +
                "</saml:AttributeStatement>" +
                "</saml:Assertion>";

            var assertionSelector = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
                XmlIdAttributeRule.SamlId);
            byte[] signedAssertion = XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes(assertion),
                assertionSelector,
                XmlSigningCredentials.FromCertificate(signingCert),
                new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
            string signedAssertionStr = Encoding.UTF8.GetString(signedAssertion);

            string muAttr = omitMustUnderstand ? "" : " s:mustUnderstand=\"1\"";
            string roleAttr = role is not null ? $" s:role=\"{role}\"" : "";
            string body = bodyOverride ?? "<Ping xmlns=\"urn:example:p\">original</Ping>";
            if (duplicateIdInBody)
                body = $"<Evil xmlns=\"urn:example:p\" ID=\"{assertionId}\">shadow</Evil>";

            string headerSec = placeInBody ? "" : $"<wsse:Security xmlns:wsse=\"{CarequalityNamespaces.Wsse}\"{muAttr}{roleAttr}>{signedAssertionStr}</wsse:Security>";
            string bodyContent = placeInBody ? signedAssertionStr : body;

            return Encoding.UTF8.GetBytes(
                $"<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Header>{headerSec}</s:Header><s:Body>{bodyContent}</s:Body></s:Envelope>");
        }

        XuaSamlAssertionValidator MakeValidator(X509Certificate2[] trusted, string? expectedRecipient = null, string? expectedInResponseTo = null) => new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy(trusted, enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            ExpectedRecipient = expectedRecipient,
            ExpectedInResponseTo = expectedInResponseTo,
        });

        // 1. Key rotation (cert1 + cert2 both trusted, then cert1 retired) + PurposeOfUse claim check
        byte[] envV1 = BuildSignedSoap(cert1, "_id_v1", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), recipient: "https://sp.invalid/xua", inResponseTo: "_req_1");
        byte[] envV2 = BuildSignedSoap(cert2, "_id_v2", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), recipient: "https://sp.invalid/xua", inResponseTo: "_req_1");
        XuaSamlAssertionValidator rotValidator = MakeValidator([cert1, cert2], "https://sp.invalid/xua", "_req_1");

        AuthenticatedXuaContext ctx1 = rotValidator.Validate(envV1);
        Assert.Equal("_id_v1", ctx1.AssertionId);
        Assert.Contains("TREATMENT", ctx1.Principal.FindFirstValue(XuaTestNames.PurposeOfUse), StringComparison.Ordinal);

        AuthenticatedXuaContext ctx2 = rotValidator.Validate(envV2);
        Assert.Equal("_id_v2", ctx2.AssertionId);

        // After retiring cert1, cert1 fails with UntrustedSigner
        XuaSamlAssertionValidator retiredValidator = MakeValidator([cert2], "https://sp.invalid/xua", "_req_1");
        Assert.Equal(XmlSecurityFailureKind.UntrustedSigner, Assert.Throws<XmlSecurityException>(() => retiredValidator.Validate(envV1)).FailureKind);

        // 2. Wrong issuer
        byte[] wrongIssuer = BuildSignedSoap(cert1, "_id_iss", "https://evil.invalid/xua", XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5));
        Assert.Equal("STX_XUA_INVALID_ISSUER", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(wrongIssuer)).FailureCode);

        // 3. Future token (NotBefore in future)
        byte[] futureToken = BuildSignedSoap(cert1, "_id_fut", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(5), now.AddMinutes(10));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(futureToken)).FailureKind);

        // 4. Wrong location (assertion in Body instead of Header/Security)
        byte[] wrongLoc = BuildSignedSoap(cert1, "_id_loc", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), placeInBody: true);
        Assert.Equal("STX_XUA_MISPLACED_ASSERTION", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(wrongLoc)).FailureCode);

        // 5. Ambiguous duplicate IDs (same ID in Body)
        byte[] dupId = BuildSignedSoap(cert1, "_id_dup", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), duplicateIdInBody: true);
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(dupId)).FailureKind);

        // 6. Missing mustUnderstand / unexpected role / wrong recipient / wrong InResponseTo
        byte[] noMu = BuildSignedSoap(cert1, "_id_mu", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), omitMustUnderstand: true);
        Assert.Equal("STX_XUA_MUST_UNDERSTAND_REQUIRED", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(noMu)).FailureCode);

        byte[] badRole = BuildSignedSoap(cert1, "_id_role", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), role: "http://www.w3.org/2003/05/soap-envelope/role/next");
        Assert.Equal("STX_XUA_UNEXPECTED_SECURITY_ROLE", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(badRole)).FailureCode);

        Assert.Equal("STX_XUA_INVALID_RECIPIENT", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1], expectedRecipient: "https://other.invalid/xua").Validate(envV1)).FailureCode);
        Assert.Equal("STX_XUA_INVALID_IN_RESPONSE_TO", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1], expectedInResponseTo: "_wrong_req").Validate(envV1)).FailureCode);

        // 7. Explicit proof: signed SAML assertion ALONE does NOT protect the SOAP <Body> (SoapBodyIsProtected == false)
        byte[] bodyTampered = BuildSignedSoap(cert1, "_id_body", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), bodyOverride: "<Ping xmlns=\"urn:example:p\">TAMPERED_BODY</Ping>");
        AuthenticatedXuaContext bodyCtx = MakeValidator([cert1]).Validate(bodyTampered);
        Assert.False(bodyCtx.SoapBodyIsProtected);

        // 8. Replay cache bounded capacity & expiry eviction
        var tinyCache = new BoundedMemoryReplayCache(maxEntries: 1);
        Assert.Equal(XmlReplayCheckResult.Accepted, tinyCache.CheckAndRecord("k1", now.AddSeconds(10), now));
        Assert.Equal(XmlReplayCheckResult.Replayed, tinyCache.CheckAndRecord("k1", now.AddSeconds(10), now.AddSeconds(5)));
        Assert.Equal(XmlReplayCheckResult.Unavailable, tinyCache.CheckAndRecord("k2", now.AddSeconds(10), now.AddSeconds(5)));
        Assert.Equal(XmlReplayCheckResult.Accepted, tinyCache.CheckAndRecord("k2", now.AddSeconds(30), now.AddSeconds(15))); // k1 expired & evicted!

        // 9. Non-bearer SubjectConfirmation, future IssueInstant, Stage 1 MaxNamespaceBindings, and invalid AuthenticationType
        byte[] nonBearer = BuildSignedSoap(cert1, "_id_hok", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), confirmationMethod: "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key");
        Assert.Equal("STX_XUA_NON_BEARER_CONFIRMATION", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(nonBearer)).FailureCode);

        byte[] futureIssue = BuildSignedSoap(cert1, "_id_fiss", XuaTestNames.Issuer, XuaTestNames.Audience, now.AddMinutes(-1), now.AddMinutes(5), issueInstantOverride: now.AddMinutes(10));
        Assert.Equal("STX_XUA_FUTURE_ISSUE_INSTANT", Assert.Throws<XmlSecurityException>(() => MakeValidator([cert1]).Validate(futureIssue)).FailureCode);

        var tightNsValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert1], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            Limits = new XmlSecurityLimits { MaxNamespaceBindings = 2 },
        });
        byte[] manyNsEnv = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"urn:a\" xmlns:b=\"urn:b\" xmlns:c=\"urn:c\"><s:Header/><s:Body/></s:Envelope>");
        Assert.Equal("STX_SEC_LIMIT_NAMESPACES", Assert.Throws<XmlSecurityException>(() => tightNsValidator.Validate(manyNsEnv)).FailureCode);

        Assert.Throws<ArgumentException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert1], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            AuthenticationType = "   ",
        }));
    }

    [Fact]
    public async Task Middleware_Hardening_CaseInsensitivePrefixes_Limits_NonPost_And_DownstreamExceptions()
    {
        using X509Certificate2 trustedCert = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(FixtureDir, "trusted.pem"), Encoding.UTF8));
        string intactAssertion = await File.ReadAllTextAsync(Path.Combine(FixtureDir, "intact.xml"), Encoding.UTF8);

        var audits = new ConcurrentQueue<SoapSecurityAuditEvent>();
        var recorder = new XuaServiceRecorder();
        var options = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: false),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(XuaTestNames.HistoricalClock),
            ProtectedPathPrefixes = ["/generated/", "/downstream"],
            Limits = new XmlSecurityLimits { MaxInputBytes = 16_384 },
            AuditCallback = audits.Enqueue,
        };

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = 64 * 1024; // larger than middleware limit to exercise middleware 413 check
        });
        builder.Services.AddSingleton(recorder);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<XuaDispatchService>();
        builder.Services.AddServiceModelServices();

        WebApplication app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (XmlSecurityException ex) when (string.Equals(ex.FailureCode, "STX_DOWNSTREAM_MARKER", StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = StatusCodes.Status418ImATeapot;
            }
        });
        app.UseSystemTextXmlXuaSecurity(options);
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                await ctx.Response.WriteAsync("healthy");
                return;
            }
            if (ctx.Request.Path.StartsWithSegments("/downstream", StringComparison.OrdinalIgnoreCase))
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "STX_DOWNSTREAM_MARKER", "Downstream test marker");
            await next();
        });
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = 64 * 1024 });
            services.AddService<XuaDispatchService>();
            services.AddServiceEndpoint<XuaDispatchService, IXuaGeneratedService>(binding, "/generated");
        });

        await app.StartAsync();
        try
        {
            var baseUri = new Uri(app.Urls.Single());
            using var http = new HttpClient();

            // 1. Unprotected /health passes through untouched
            using HttpResponseMessage healthResp = await http.GetAsync(new Uri(baseUri, "/health"));
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

            // 2. Case-variant /GENERATED and trailing-slash /generated/ MUST NOT bypass middleware!
            string unsignedEnv = BuildSoapEnvelope(new Uri(baseUri, "/GENERATED"), "urn:uuid:case-1",
                "<Read xmlns=\"urn:example:xua:service\"><ResourceId>case-bypass</ResourceId></Read>", "", "missing", extraNs: false);
            using HttpResponseMessage upperResp = await SendSoapAsync(http, new Uri(baseUri, "/GENERATED"), unsignedEnv);
            Assert.Equal(HttpStatusCode.BadRequest, upperResp.StatusCode);
            using HttpResponseMessage slashResp = await SendSoapAsync(http, new Uri(baseUri, "/generated/"), unsignedEnv);
            Assert.Equal(HttpStatusCode.BadRequest, slashResp.StatusCode);
            Assert.Equal(0, recorder.Calls);

            // 3. Non-POST on protected prefix returns 405 MethodNotAllowed
            using HttpResponseMessage getProtected = await http.GetAsync(new Uri(baseUri, "/GENERATED"));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, getProtected.StatusCode);

            // 4. Oversized body (> 16 KiB) returns 413 PayloadTooLarge SOAP 1.2 Fault with 0 dispatches
            string oversized = new string('A', 20_000);
            using HttpResponseMessage bigResp = await SendSoapAsync(http, new Uri(baseUri, "/generated"), oversized);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bigResp.StatusCode);
            string bigBody = await bigResp.Content.ReadAsStringAsync();
            Assert.Contains("wsse:InvalidSecurity", bigBody, StringComparison.Ordinal);
            Assert.Equal(0, recorder.Calls);

            // 5. Downstream XmlSecurityException propagates cleanly without emitting a second XUA "preflight" audit
            while (audits.TryDequeue(out _)) { }
            string validDownstreamEnv = BuildSoapEnvelope(new Uri(baseUri, "/downstream"), "urn:uuid:down-1",
                "<Read xmlns=\"urn:example:xua:service\"><ResourceId>down-1</ResourceId></Read>", intactAssertion, "intact", extraNs: false);
            using HttpResponseMessage downResp = await SendSoapAsync(http, new Uri(baseUri, "/downstream"), validDownstreamEnv);
            Assert.Equal((HttpStatusCode)StatusCodes.Status418ImATeapot, downResp.StatusCode);
            SoapSecurityAuditEvent[] downAudits = audits.ToArray();
            Assert.Single(downAudits);
            Assert.True(downAudits[0].Succeeded);
            Assert.Equal("accepted", downAudits[0].Stage);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static async Task<WebApplication> StartHostAsync(XuaSamlValidationOptions options, XuaServiceRecorder recorder)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = options.Limits.MaxInputBytes;
        });
        builder.Services.AddSingleton(recorder);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<XuaDispatchService>();
        builder.Services.AddServiceModelServices();

        WebApplication app = builder.Build();
        app.UseSystemTextXmlXuaSecurity(options);
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = options.Limits.MaxInputBytes });
            services.AddService<XuaDispatchService>();
            services.AddServiceEndpoint<XuaDispatchService, IXuaStockService>(binding, "/stock");
            services.AddServiceEndpoint<XuaDispatchService, IXuaReflectionService>(binding, "/reflection");
            services.AddServiceEndpoint<XuaDispatchService, IXuaGeneratedService>(binding, "/generated");
        });

        await app.StartAsync();
        return app;
    }

    private static string BuildSoapEnvelope(Uri endpoint, string msgId, string bodyXml, string assertionXml, string testCase, bool extraNs)
    {
        string extra = extraNs ? """ xmlns:alternate="urn:example:outer" xmlns="urn:example:unused" """ : "";
        string sec = $"""<w:Security xmlns:w="{CarequalityNamespaces.Wsse}" env:mustUnderstand="1">{assertionXml}</w:Security>""";
        if (string.Equals(testCase, "missing", StringComparison.Ordinal)) sec = "";
        else if (string.Equals(testCase, "double", StringComparison.Ordinal)) sec += sec;

        return $"""
            <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing"{extra}>
              <env:Header>
                <a:Action env:mustUnderstand="1">{XuaTestNames.Read}</a:Action>
                <a:To env:mustUnderstand="1">{endpoint}</a:To>
                <a:MessageID>{msgId}</a:MessageID>
                <a:ReplyTo><a:Address>http://www.w3.org/2005/08/addressing/anonymous</a:Address></a:ReplyTo>
                {sec}
              </env:Header>
              <env:Body>{bodyXml}</env:Body>
            </env:Envelope>
            """;
    }

    private static async Task<HttpResponseMessage> SendSoapAsync(HttpClient client, Uri endpoint, string envelope)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml"),
        };
        request.Content.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("action", $"\"{XuaTestNames.Read}\""));
        return await client.SendAsync(request);
    }

    private static X509Certificate2 CreateSelfSigned(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static string LocateXuaFixtureDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "tools", "XuaVerification", "fixtures");
            if (Directory.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate tools/XuaVerification/fixtures.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AlwaysAcceptReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) => XmlReplayCheckResult.Accepted;
    }

    private sealed class ThrowingReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
            throw new InvalidOperationException("Simulated distributed replay store outage.");
    }
}
