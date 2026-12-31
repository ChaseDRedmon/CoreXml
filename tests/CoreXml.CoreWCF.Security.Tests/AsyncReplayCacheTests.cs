using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class AsyncReplayCacheTests
{
    private static readonly DateTimeOffset HistoricalClock = new(2026, 4, 1, 12, 5, 0, TimeSpan.Zero);

    [Test]
    public async Task AsyncXmlReplayCacheAdapter_WorksNonBlocking_AcrossWsSecurity_Attachments_AndXuaMiddleware()
    {
        // 1. WS-Security SOAP envelope validation via AsyncXmlReplayCacheAdapter
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using RSA clientRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=async-client.invalid", now);
        byte[] rawSoap = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<env:Header><a:Action env:mustUnderstand=\"1\">urn:example:ping</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://svc.example.invalid/ping</a:To>" +
            "<a:MessageID>urn:uuid:" + Guid.NewGuid().ToString("D") + "</a:MessageID></env:Header>" +
            "<env:Body><Ping xmlns=\"urn:example\">ok</Ping></env:Body></env:Envelope>");

        byte[] protectedSoap = await WsSecuritySoapProtector.ProtectAsync(rawSoap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            TimeProvider = clock,
        });

        var wsAsyncOnly = new AsyncOnlyReplayCache(new BoundedXmlReplayCache(maxEntries: 8));
        var wsAdapter = new AsyncXmlReplayCacheAdapter(wsAsyncOnly);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            wsAdapter.CheckAndRecord("sync", now.AddMinutes(5), now));

        var wsValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], timeProvider: clock),
            ReplayCache = wsAdapter,
            TimeProvider = clock,
        };

        using (await WsSecuritySoapProtector.ValidateAsync(protectedSoap, wsValOpts))
        {
        }
        wsAsyncOnly.AsyncCalls.ShouldBe(1);

        XmlSecurityException wsReplay = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(protectedSoap, wsValOpts));
        wsReplay.FailureCode.ShouldBe("CXML_WSSEC_REPLAY_DETECTED");

        // 2. SOAP attachment processor validation via AsyncXmlReplayCacheAdapter
        var attAsyncOnly = new AsyncOnlyReplayCache(new BoundedXmlReplayCache(maxEntries: 8));
        var attValOpts = new SoapAttachmentValidationOptions
        {
            Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], timeProvider: clock),
            ReplayCache = new AsyncXmlReplayCacheAdapter(attAsyncOnly),
            TimeProvider = clock,
        };
        byte[] mtomSoap = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
            "<env:Header><a:Action env:mustUnderstand=\"1\">urn:example:doc</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://svc.example.invalid/doc</a:To>" +
            "<a:MessageID>urn:uuid:" + Guid.NewGuid().ToString("D") + "</a:MessageID></env:Header>" +
            "<env:Body><Doc xmlns=\"urn:example\"><Data><xop:Include href=\"cid:bin-1@example.invalid\"/></Data></Doc></env:Body></env:Envelope>");

        using var wireStream = new MemoryStream();
        string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            mtomSoap,
            [new SoapAttachmentInput
            {
                ContentId = "bin-1@example.invalid",
                ContentType = "application/octet-stream",
                PayloadBytes = new byte[] { 1, 2, 3, 4 },
            }],
            wireStream,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = clock,
            });
        byte[] wireBytes = wireStream.ToArray();

        using (ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
            new MemoryStream(wireBytes), ct, attValOpts))
        {
            pkg.Attachments.ShouldHaveSingleItem();
        }
        attAsyncOnly.AsyncCalls.ShouldBe(1);

        XmlSecurityException attReplay = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(wireBytes), ct, attValOpts));
        attReplay.FailureCode.ShouldBe("CXML_WSSEC_REPLAY_DETECTED");

        // 3. XUA validator + middleware non-blocking async replay check
        string fixtureDir = LocateXuaFixtureDirectory();
        using X509Certificate2 xuaCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(fixtureDir, "trusted.pem")));
        string assertionXml = File.ReadAllText(Path.Combine(fixtureDir, "intact.xml"), new UTF8Encoding(false, true));
        byte[] xuaEnvelope = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<env:Header><wsse:Security env:mustUnderstand=\"true\">" + assertionXml + "</wsse:Security></env:Header>" +
            "<env:Body><Ping/></env:Body></env:Envelope>");

        var xuaClock = new FixedClock(HistoricalClock);
        var xuaAsyncOnly = new AsyncOnlyReplayCache(new BoundedXmlReplayCache(maxEntries: 8));
        var xuaOpts = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([xuaCert], enforceValidityWindow: true, timeProvider: xuaClock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new AsyncXmlReplayCacheAdapter(xuaAsyncOnly),
            TimeProvider = xuaClock,
        };

        var validator = new XuaSamlAssertionValidator(xuaOpts);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => validator.Validate(xuaEnvelope));

        int nextCalls = 0;
        var middleware = new XuaSoapSecurityMiddleware(_ =>
        {
            nextCalls++;
            return Task.CompletedTask;
        }, xuaOpts);

        var ctx1 = new DefaultHttpContext();
        ctx1.Request.Method = HttpMethods.Post;
        ctx1.Request.Path = "/xua";
        ctx1.Request.Body = new MemoryStream(xuaEnvelope);
        ctx1.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctx1);
        nextCalls.ShouldBe(1);
        xuaAsyncOnly.AsyncCalls.ShouldBe(1);

        var ctx2 = new DefaultHttpContext();
        ctx2.Request.Method = HttpMethods.Post;
        ctx2.Request.Path = "/xua";
        ctx2.Request.Body = new MemoryStream(xuaEnvelope);
        ctx2.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctx2);
        nextCalls.ShouldBe(1);
        ctx2.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);

        // 4. Shared BoundedMemoryReplayCache satisfies IXmlAsyncReplayCache directly.
        var shared = new BoundedMemoryReplayCache(maxEntries: 2);
        IXmlAsyncReplayCache unified = shared;
        (await unified.CheckAndRecordAsync("shared-key", now.AddMinutes(5), now)).ShouldBe(XmlReplayCheckOutcome.Accepted);
        shared.CheckAndRecord("shared-key", now.AddMinutes(5), now).ShouldBe(XmlReplayCheckResult.Replayed);
    }

    private static X509Certificate2 CreateSelfSigned(RSA rsa, string subject, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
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

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AsyncOnlyReplayCache(BoundedXmlReplayCache inner) : IXmlAsyncReplayCache
    {
        public int AsyncCalls { get; private set; }

        public async ValueTask<XmlReplayCheckOutcome> CheckAndRecordAsync(
            string replayKey,
            DateTimeOffset expiresAtUtc,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default)
        {
            AsyncCalls++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return inner.CheckAndRecord(replayKey, expiresAtUtc, nowUtc);
        }
    }
}
