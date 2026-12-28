using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

[NonParallelizable]
public sealed class SoapSecurityAuditTelemetryTests
{
    private const string SentinelPhi = "PHI-SOAP-999-88-7777";
    private static readonly DateTimeOffset HistoricalClock = new(2026, 4, 1, 12, 5, 0, TimeSpan.Zero);

    [Test]
    public async Task Middlewares_EmitEnrichedSoapSecurityAuditEvents_AndTelemetry()
    {
        var metricCount = 0L;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, listener) =>
        {
            if (string.Equals(inst.Meter.Name, XmlSecurityTelemetry.MeterName, StringComparison.Ordinal) &&
                string.Equals(inst.Name, "corexml.security.decisions", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(inst);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, val, _, _) => Interlocked.Add(ref metricCount, val));
        meterListener.Start();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using RSA clientRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=audit-client.invalid", now);

        // 1. WsSecuritySoapMiddleware
        var wsEvents = new List<SoapSecurityAuditEvent>();
        byte[] rawSoap = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<env:Header><a:Action env:mustUnderstand=\"1\">urn:example:ping</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://svc.example.invalid/ping</a:To>" +
            "<a:MessageID>urn:uuid:" + Guid.NewGuid().ToString("D") + "</a:MessageID></env:Header>" +
            $"<env:Body><Ping xmlns=\"urn:example\">{SentinelPhi}</Ping></env:Body></env:Envelope>");
        byte[] protectedSoap = await WsSecuritySoapProtector.ProtectAsync(rawSoap, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            TimeProvider = clock,
        });

        var wsMw = new WsSecuritySoapMiddleware(_ => Task.CompletedTask, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(),
            TimeProvider = clock,
            AuditCallback = wsEvents.Add,
        });
        var wsCtx = CreatePostContext("/soap/ws", "application/soap+xml; charset=utf-8", protectedSoap, "trace-ws-1");
        await wsMw.InvokeAsync(wsCtx);

        wsEvents.ShouldHaveSingleItem();
        wsEvents[0].Succeeded.ShouldBeTrue();
        wsEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        wsEvents[0].SecurityTier.ShouldNotBeNull();
        wsEvents[0].TraceId.ShouldBe("trace-ws-1");
        wsEvents[0].EndpointPath.ShouldBe("/soap/ws");

        // 2. SoapAttachmentMiddleware
        var attEvents = new List<SoapSecurityAuditEvent>();
        byte[] mtomSoap = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
            "<env:Header><a:Action env:mustUnderstand=\"1\">urn:example:doc</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://svc.example.invalid/doc</a:To>" +
            "<a:MessageID>urn:uuid:" + Guid.NewGuid().ToString("D") + "</a:MessageID></env:Header>" +
            $"<env:Body><Doc xmlns=\"urn:example\"><Note>{SentinelPhi}</Note><Data><xop:Include href=\"cid:bin-1@example.invalid\"/></Data></Doc></env:Body></env:Envelope>");
        using var wireStream = new MemoryStream();
        string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            mtomSoap,
            [new SoapAttachmentInput { ContentId = "bin-1@example.invalid", ContentType = "application/octet-stream", PayloadBytes = new byte[] { 1, 2, 3 } }],
            wireStream,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = clock,
            });
        var attMw = new SoapAttachmentMiddleware(_ => Task.CompletedTask, new SoapAttachmentValidationOptions
        {
            Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(),
            TimeProvider = clock,
            AuditCallback = attEvents.Add,
        });
        await attMw.InvokeAsync(CreatePostContext("/soap/att", ct, wireStream.ToArray(), "trace-att-1"));
        attEvents.ShouldHaveSingleItem();
        attEvents[0].Succeeded.ShouldBeTrue();
        attEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        attEvents[0].SecurityTier.ShouldNotBeNull();
        attEvents[0].TraceId.ShouldBe("trace-att-1");

        // 3. XuaSoapSecurityMiddleware
        string fixtureDir = LocateXuaFixtureDirectory();
        using X509Certificate2 xuaCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(fixtureDir, "trusted.pem")));
        string assertionXml = File.ReadAllText(Path.Combine(fixtureDir, "intact.xml"), new UTF8Encoding(false, true));
        byte[] xuaEnvelope = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<env:Header><wsse:Security env:mustUnderstand=\"true\">" + assertionXml + "</wsse:Security></env:Header>" +
            $"<env:Body><Ping>{SentinelPhi}</Ping></env:Body></env:Envelope>");
        var xuaEvents = new List<SoapSecurityAuditEvent>();
        var xuaClock = new FixedClock(HistoricalClock);
        var xuaMw = new XuaSoapSecurityMiddleware(_ => Task.CompletedTask, new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([xuaCert], enforceValidityWindow: true, timeProvider: xuaClock),
            ValidIssuers = ["https://issuer.example.invalid/xua"],
            ValidAudiences = ["https://service.example.invalid/xua"],
            ReplayCache = new BoundedMemoryReplayCache(),
            TimeProvider = xuaClock,
            AuditCallback = xuaEvents.Add,
        });
        await xuaMw.InvokeAsync(CreatePostContext("/soap/xua", "application/soap+xml; charset=utf-8", xuaEnvelope, "trace-xua-1"));
        xuaEvents.ShouldHaveSingleItem();
        xuaEvents[0].Succeeded.ShouldBeTrue();
        xuaEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        xuaEvents[0].SecurityTier.ShouldNotBeNull();
        xuaEvents[0].TraceId.ShouldBe("trace-xua-1");

        Interlocked.Read(ref metricCount).ShouldBeGreaterThanOrEqualTo(3);
    }

    private static DefaultHttpContext CreatePostContext(string path, string contentType, byte[] body, string traceId)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Post;
        ctx.Request.Path = path;
        ctx.Request.QueryString = new QueryString($"?patient={SentinelPhi}");
        ctx.Request.ContentType = contentType;
        ctx.Request.Body = new MemoryStream(body);
        ctx.Request.ContentLength = body.Length;
        ctx.Response.Body = new MemoryStream();
        ctx.TraceIdentifier = traceId;
        return ctx;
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

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
