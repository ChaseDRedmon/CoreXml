using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;

namespace SystemTextXml.Cryptography.Benchmarks;

internal sealed record Soap11BenchMetric(
    string Variant,
    string Mode,
    int PayloadKiB,
    int WireBytes,
    int Requests,
    double ReqPerSec,
    double P50Ms,
    double P95Ms,
    long AllocBytesPerReq,
    int Gen0,
    int Gen1,
    int Gen2,
    double PeakRssMiB);

[ServiceContract(Namespace = "urn:example:soap11bench")]
public interface ISoap11BenchService
{
    [OperationContract(Action = "urn:example:soap11bench/Echo", ReplyAction = "urn:example:soap11bench/EchoReply")]
    string Echo(string payload);
}

public sealed class Soap11BenchService : ISoap11BenchService
{
    public string Echo(string payload) => payload;
}

internal static class Soap11E2EBenchmarks
{
    private const string Soap11Ns = "http://schemas.xmlsoap.org/soap/envelope/";
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsaNs = "http://www.w3.org/2005/08/addressing";
    private const string EchoAction = "urn:example:soap11bench/Echo";
    private const int MaxMsgBytes = 2 * 1024 * 1024;

    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    internal static async Task<List<Soap11BenchMetric>> RunAllAsync(bool verifyOnly)
    {
        using var senderKey = RSA.Create(2048);
        using var serverKey = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateCert(senderKey, "CN=bench-sender.example.invalid");
        using X509Certificate2 serverCert = CreateCert(serverKey, "CN=bench-server.example.invalid");

        var senderCreds = XmlSigningCredentials.FromRsa(senderKey, senderCert);
        var serverRecipient = XmlEncryptionRecipient.FromRsaPublicKey(serverKey, certificate: serverCert);
        var clock = new FixedClock(FixedNow);
        var senderTrust = new PinnedCertificateTrustPolicy([senderCert], clock);
        var serverDecryptor = StaticRsaDecryptionKeyResolver.FromRsa(serverKey, keyId: "server", certificate: serverCert);
        var limits = new XmlSecurityLimits
        {
            MaxInputBytes = MaxMsgBytes,
            MaxExpandedCanonicalBytes = MaxMsgBytes,
            MaxDecodedBase64Bytes = MaxMsgBytes,
            MaxDecodedCharacters = MaxMsgBytes,
        };
        var acceptAllReplay = new BenchAcceptReplayCache();

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = MaxMsgBytes;
        });
        builder.Services.AddTransient<Soap11BenchService>();
        builder.Services.AddServiceModelServices();

        await using WebApplication app = builder.Build();

        app.UseWhen(c => c.Request.Path.StartsWithSegments("/soap11-signed", StringComparison.OrdinalIgnoreCase), b =>
            b.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = senderTrust,
                ReplayCache = acceptAllReplay,
                TimeProvider = clock,
                Limits = limits,
            }));

        app.UseWhen(c => c.Request.Path.StartsWithSegments("/soap11-enc", StringComparison.OrdinalIgnoreCase), b =>
            b.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SignerTrustPolicy = senderTrust,
                DecryptionKeyResolver = serverDecryptor,
                ReplayCache = acceptAllReplay,
                TimeProvider = clock,
                Limits = limits,
            }));

        app.UseWhen(c => c.Request.Path.StartsWithSegments("/soap12-signed", StringComparison.OrdinalIgnoreCase), b =>
            b.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = senderTrust,
                ReplayCache = acceptAllReplay,
                TimeProvider = clock,
                Limits = limits,
            }));

        app.UseWhen(c => c.Request.Path.StartsWithSegments("/soap12-enc", StringComparison.OrdinalIgnoreCase), b =>
            b.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
                SignerTrustPolicy = senderTrust,
                DecryptionKeyResolver = serverDecryptor,
                ReplayCache = acceptAllReplay,
                TimeProvider = clock,
                Limits = limits,
            }));

        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var s11Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap11WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = MaxMsgBytes });
            var s12Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = MaxMsgBytes });
            var basicBinding = new BasicHttpBinding(BasicHttpSecurityMode.None)
            {
                MaxReceivedMessageSize = MaxMsgBytes,
                ReaderQuotas = { MaxStringContentLength = MaxMsgBytes },
            };

            services.AddService<Soap11BenchService>();
            services.AddServiceEndpoint<Soap11BenchService, ISoap11BenchService>(s11Binding, "/soap11-signed");
            services.AddServiceEndpoint<Soap11BenchService, ISoap11BenchService>(s11Binding, "/soap11-enc");
            services.AddServiceEndpoint<Soap11BenchService, ISoap11BenchService>(s12Binding, "/soap12-signed");
            services.AddServiceEndpoint<Soap11BenchService, ISoap11BenchService>(s12Binding, "/soap12-enc");
            services.AddServiceEndpoint<Soap11BenchService, ISoap11BenchService>(basicBinding, "/basic-control");
        });

        await app.StartAsync();
        var results = new List<Soap11BenchMetric>();
        try
        {
            string baseUrl = app.Urls.Single();
            using var client = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                MaxConnectionsPerServer = 8,
            })
            {
                Timeout = TimeSpan.FromSeconds(30),
            };

            if (verifyOnly)
            {
                await RunNegativeVerificationAsync(client, baseUrl, senderCreds, clock, limits);
            }

            foreach (int kib in new[] { 4, 64, 256 })
            {
                string payloadText = new('A', kib * 1024);
                string bodyXml = $"<Echo xmlns=\"urn:example:soap11bench\"><payload>{payloadText}</payload></Echo>";

                var cases = new (string Variant, string Mode, string Path, bool IsSoap11, WsSecuritySoapProfile? Profile)[]
                {
                    ("corewcf-basic", "NoSecurity", "/basic-control", true, null),
                    ("stx-soap12", "SignedOnly", "/soap12-signed", false, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1),
                    ("stx-soap11", "SignedOnly", "/soap11-signed", true, WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1),
                    ("stx-soap12", "SignThenEncrypt", "/soap12-enc", false, WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1),
                    ("stx-soap11", "SignThenEncrypt", "/soap11-enc", true, WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1),
                };

                foreach (var c in cases)
                {
                    string url = baseUrl + c.Path;
                    byte[] wire;
                    if (c.Profile is null)
                    {
                        wire = BuildEnvelope(isSoap11: true, includeAddressing: false, url, bodyXml);
                    }
                    else
                    {
                        byte[] plain = BuildEnvelope(c.IsSoap11, includeAddressing: true, url, bodyXml);
                        wire = await WsSecuritySoapProtector.ProtectAsync(plain, new WsSecuritySoapProtectionOptions
                        {
                            Profile = c.Profile,
                            SigningCredentials = senderCreds,
                            EncryptionRecipient = c.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt ? serverRecipient : null,
                            TimeProvider = clock,
                            Limits = limits,
                        });
                    }

                    if (verifyOnly)
                    {
                        string respXml = await SendAndReadAsync(client, url, c.IsSoap11, wire);
                        if (!respXml.Contains("EchoResult", StringComparison.Ordinal) || respXml.Length < kib * 1024)
                            throw new InvalidOperationException($"Verification failed for {c.Variant}/{c.Mode}/{kib}KiB.");
                        Console.WriteLine($"VERIFY PASS: {c.Variant} | {c.Mode} | {kib} KiB | wire={wire.Length} B");
                    }
                    else
                    {
                        int warmup = kib == 4 ? 40 : 15;
                        int requests = kib == 4 ? 120 : (kib == 64 ? 60 : 30);
                        results.Add(await MeasureAsync(client, url, c.IsSoap11, c.Variant, c.Mode, kib, wire, warmup, requests));
                    }
                }
            }
        }
        finally
        {
            await app.StopAsync();
        }

        return results;
    }

    private static async Task RunNegativeVerificationAsync(
        HttpClient client,
        string baseUrl,
        XmlSigningCredentials senderCreds,
        TimeProvider clock,
        XmlSecurityLimits limits)
    {
        // SOAP 1.1 arriving on SOAP 1.2 endpoint -> rejected (400, application/soap+xml)
        byte[] s11 = await WsSecuritySoapProtector.ProtectAsync(
            BuildEnvelope(isSoap11: true, includeAddressing: true, baseUrl + "/soap12-signed", "<Echo xmlns=\"urn:example:soap11bench\"><payload>x</payload></Echo>"),
            new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = senderCreds, TimeProvider = clock, Limits = limits });
        using (HttpResponseMessage r = await PostSoapAsync(client, baseUrl + "/soap12-signed", isSoap11: true, s11))
        {
            if (r.StatusCode != HttpStatusCode.BadRequest)
                throw new InvalidOperationException($"Expected 400 for SOAP 1.1 on SOAP 1.2 endpoint, got {(int)r.StatusCode}.");
        }

        // SOAP 1.2 arriving on SOAP 1.1 endpoint -> rejected (400, soap:VersionMismatch)
        byte[] s12 = await WsSecuritySoapProtector.ProtectAsync(
            BuildEnvelope(isSoap11: false, includeAddressing: true, baseUrl + "/soap11-signed", "<Echo xmlns=\"urn:example:soap11bench\"><payload>x</payload></Echo>"),
            new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1, SigningCredentials = senderCreds, TimeProvider = clock, Limits = limits });
        using (HttpResponseMessage r = await PostSoapAsync(client, baseUrl + "/soap11-signed", isSoap11: false, s12))
        {
            string body = await r.Content.ReadAsStringAsync();
            if (r.StatusCode != HttpStatusCode.BadRequest || !body.Contains("soap:VersionMismatch", StringComparison.Ordinal))
                throw new InvalidOperationException($"Expected soap:VersionMismatch for SOAP 1.2 on SOAP 1.1 endpoint, got {(int)r.StatusCode}: {body}");
        }

        Console.WriteLine("VERIFY PASS: negative cross-version rejection (SOAP 1.1->1.2 and SOAP 1.2->1.1 VersionMismatch)");
    }

    private static async Task<Soap11BenchMetric> MeasureAsync(
        HttpClient client,
        string url,
        bool isSoap11,
        string variant,
        string mode,
        int kib,
        byte[] wire,
        int warmup,
        int requests)
    {
        for (int i = 0; i < warmup; i++)
            _ = await SendAndReadAsync(client, url, isSoap11, wire);

        StageBenchmarks.CompactHeap();
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);

        double[] latMs = new double[requests];
        long wallStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < requests; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            _ = await SendAndReadAsync(client, url, isSoap11, wire);
            latMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
        double wallSec = Stopwatch.GetElapsedTime(wallStart).TotalSeconds;
        long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
        int g0 = GC.CollectionCount(0) - g0Before;
        int g1 = GC.CollectionCount(1) - g1Before;
        int g2 = GC.CollectionCount(2) - g2Before;
        double rssMiB = Environment.WorkingSet / (1024.0 * 1024.0);

        Array.Sort(latMs);
        return new Soap11BenchMetric(
            variant,
            mode,
            kib,
            wire.Length,
            requests,
            requests / wallSec,
            StageBenchmarks.Percentile(latMs, 0.50),
            StageBenchmarks.Percentile(latMs, 0.95),
            (allocAfter - allocBefore) / requests,
            g0,
            g1,
            g2,
            rssMiB);
    }

    private static async Task<string> SendAndReadAsync(HttpClient client, string url, bool isSoap11, byte[] payload)
    {
        using HttpResponseMessage resp = await PostSoapAsync(client, url, isSoap11, payload);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)resp.StatusCode} from {url}: {await resp.Content.ReadAsStringAsync()}");
        return await resp.Content.ReadAsStringAsync();
    }

    private static async Task<HttpResponseMessage> PostSoapAsync(HttpClient client, string url, bool isSoap11, byte[] payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(payload),
        };
        if (isSoap11)
        {
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{EchoAction}\"");
        }
        else
        {
            var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
            ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{EchoAction}\""));
            req.Content.Headers.ContentType = ct;
        }
        return await client.SendAsync(req);
    }

    private static byte[] BuildEnvelope(bool isSoap11, bool includeAddressing, string to, string bodyXml)
    {
        string soapNs = isSoap11 ? Soap11Ns : Soap12Ns;
        string header = includeAddressing
            ? $"<s:Header><a:Action>{EchoAction}</a:Action><a:To>{to}</a:To><a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID></s:Header>"
            : "<s:Header/>";
        string addrAttr = includeAddressing ? $" xmlns:a=\"{WsaNs}\"" : string.Empty;
        return Encoding.UTF8.GetBytes($"<s:Envelope xmlns:s=\"{soapNs}\"{addrAttr}>{header}<s:Body>{bodyXml}</s:Body></s:Envelope>");
    }

    private static X509Certificate2 CreateCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class BenchAcceptReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKeyHashSha256, DateTimeOffset expiresUtc, DateTimeOffset nowUtc) =>
            XmlReplayCheckResult.Accepted;
    }
}
