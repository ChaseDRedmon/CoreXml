using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace SystemTextXml.Cryptography.Benchmarks;

internal sealed record SoapE2EMetric(
    string Route,
    string Scenario,
    int Concurrency,
    int WireBytes,
    int Requests,
    double ReqPerSec,
    double TotalP50Ms,
    double TotalP95Ms,
    double TotalP99Ms,
    double VerifyP50Ms,
    long AllocBytesPerReq,
    double PeakManagedMiB,
    double PeakRssMiB);

[MessageContract(IsWrapped = false)]
public sealed class BenchXuaQuery
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; } = null!;

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class BenchXuaAck
{
    [MessageBodyMember(Name = "Receipt", Namespace = "urn:example:xua")]
    public string Value { get; set; } = null!;
}

[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IBenchStock
{
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:received")]
    BenchXuaAck Read(BenchXuaQuery message);
}

[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IBenchReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:received")]
    BenchXuaAck Read(BenchXuaQuery message);
}

[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IBenchGenerated
{
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:received")]
    BenchXuaAck Read(BenchXuaQuery message);
}

public sealed class BenchXuaService(IHttpContextAccessor accessor) : IBenchStock, IBenchReflection, IBenchGenerated
{
    public BenchXuaAck Read(BenchXuaQuery message)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("Missing HttpContext.");
        if (http.User.Identity?.IsAuthenticated != true)
            throw new InvalidOperationException("Unauthenticated dispatch.");
        return new BenchXuaAck { Value = message.Security.Assertion?.Id ?? "unknown" };
    }
}

internal sealed class VerifySampleRecorder
{
    private long[]? _buffer;
    private int _index = -1;

    internal void Begin(int expectedCount)
    {
        _buffer = new long[expectedCount];
        Volatile.Write(ref _index, -1);
    }

    internal void Record(long elapsedTicks)
    {
        long[]? buf = Volatile.Read(ref _buffer);
        if (buf is null) return;
        int slot = Interlocked.Increment(ref _index);
        if ((uint)slot < (uint)buf.Length)
            buf[slot] = elapsedTicks;
    }

    internal double[] EndAndCopyMs()
    {
        long[]? buf = Interlocked.Exchange(ref _buffer, null);
        if (buf is null) return [];
        int count = Math.Min(Volatile.Read(ref _index) + 1, buf.Length);
        double[] ms = new double[count];
        for (int i = 0; i < count; i++)
            ms[i] = buf[i] * 1000.0 / Stopwatch.Frequency;
        Array.Sort(ms);
        return ms;
    }
}

internal static class SoapE2EBenchmarks
{
    private const string SoapNs = "http://www.w3.org/2003/05/soap-envelope";
    private const string AddrNs = "http://www.w3.org/2005/08/addressing";
    private const int MaxBodyBytes = 64 * 1024;

    internal static async Task<List<SoapE2EMetric>> RunAllAsync(string fixtureDir)
    {
        using var trustedCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(fixtureDir, "trusted.pem")));
        string intactAssertion = File.ReadAllText(Path.Combine(fixtureDir, "intact.xml"), new UTF8Encoding(false, true));
        string changedAssertion = File.ReadAllText(Path.Combine(fixtureDir, "changed.xml"), new UTF8Encoding(false, true));
        string body = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        var handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = MaxBodyBytes };
        var tokenPolicy = StageBenchmarks.BuildXuaTokenPolicy(trustedCert);
        var recorder = new VerifySampleRecorder();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = MaxBodyBytes;
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<BenchXuaService>();
        builder.Services.AddServiceModelServices();
        await using var app = builder.Build();

        app.Use(async (http, next) =>
        {
            await using var input = new MemoryStream();
            await http.Request.Body.CopyToAsync(input, http.RequestAborted);
            input.Position = 0;

            long vStart = Stopwatch.GetTimestamp();
            ClaimsPrincipal? user = TryVerifyXua(input, trustedCert, handler, tokenPolicy);
            recorder.Record(Stopwatch.GetTimestamp() - vStart);

            if (user is null)
            {
                http.Response.StatusCode = 401;
                return;
            }

            Stream original = http.Request.Body;
            try
            {
                input.Position = 0;
                http.Request.Body = input;
                http.User = user;
                await next(http);
            }
            finally
            {
                http.Request.Body = original;
            }
        });

        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = MaxBodyBytes });
            services.AddService<BenchXuaService>();
            services.AddServiceEndpoint<BenchXuaService, IBenchStock>(binding, "/stock");
            services.AddServiceEndpoint<BenchXuaService, IBenchReflection>(binding, "/reflection");
            services.AddServiceEndpoint<BenchXuaService, IBenchGenerated>(binding, "/generated");
        });

        await app.StartAsync();
        var results = new List<SoapE2EMetric>();
        try
        {
            using var client = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                MaxConnectionsPerServer = 16,
            }) { Timeout = TimeSpan.FromSeconds(15) };

            string baseUrl = app.Urls.Single();
            foreach (string route in new[] { "stock", "reflection", "generated" })
            {
                Uri endpoint = new(new Uri(baseUrl), route);
                byte[] intactEnvelope = BuildEnvelope(endpoint, intactAssertion, body);
                byte[] changedEnvelope = BuildEnvelope(endpoint, changedAssertion, body);

                results.Add(await MeasureRouteAsync(client, endpoint, route, "accepted-intact", intactEnvelope, HttpStatusCode.OK, concurrency: 1, warmup: 120, requests: 120, recorder));
                results.Add(await MeasureRouteAsync(client, endpoint, route, "accepted-intact", intactEnvelope, HttpStatusCode.OK, concurrency: 4, warmup: 120, requests: 200, recorder));
                if (string.Equals(route, "generated", StringComparison.Ordinal))
                {
                    results.Add(await MeasureRouteAsync(client, endpoint, route, "rejected-tampered", changedEnvelope, HttpStatusCode.Unauthorized, concurrency: 1, warmup: 120, requests: 120, recorder));
                    results.Add(await MeasureRouteAsync(client, endpoint, route, "rejected-tampered", changedEnvelope, HttpStatusCode.Unauthorized, concurrency: 4, warmup: 120, requests: 200, recorder));
                }
            }
        }
        finally
        {
            await app.StopAsync();
        }

        return results;
    }

    private static async Task<SoapE2EMetric> MeasureRouteAsync(
        HttpClient client,
        Uri endpoint,
        string route,
        string scenario,
        byte[] payload,
        HttpStatusCode expectedStatus,
        int concurrency,
        int warmup,
        int requests,
        VerifySampleRecorder recorder)
    {
        const double MinWarmupMs = 500.0;
        long warmStart = Stopwatch.GetTimestamp();
        if (concurrency <= 1)
        {
            for (int i = 0; i < warmup || Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds < MinWarmupMs; i++)
                await SendOnceAsync(client, endpoint, payload, expectedStatus);
        }
        else
        {
            int warmClaims = 0;
            Task[] warmWorkers = new Task[concurrency];
            for (int w = 0; w < concurrency; w++)
            {
                warmWorkers[w] = Task.Run(async () =>
                {
                    while (Interlocked.Increment(ref warmClaims) <= warmup ||
                           Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds < MinWarmupMs)
                    {
                        await SendOnceAsync(client, endpoint, payload, expectedStatus);
                    }
                });
            }
            await Task.WhenAll(warmWorkers);
        }

        StageBenchmarks.CompactHeap();

        double[] totalLatMs = new double[requests];
        recorder.Begin(requests);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        long peakManaged = GC.GetTotalMemory(false);
        int nextIndex = -1;

        long wallStart = Stopwatch.GetTimestamp();
        Task[] workers = new Task[concurrency];
        for (int w = 0; w < concurrency; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (true)
                {
                    int idx = Interlocked.Increment(ref nextIndex);
                    if (idx >= requests) break;
                    long t0 = Stopwatch.GetTimestamp();
                    await SendOnceAsync(client, endpoint, payload, expectedStatus);
                    long dt = Stopwatch.GetTimestamp() - t0;
                    totalLatMs[idx] = dt * 1000.0 / Stopwatch.Frequency;

                    // Periodically sample managed heap during load (no allocation).
                    if ((idx & 15) == 0)
                    {
                        long mem = GC.GetTotalMemory(false);
                        long cur;
                        while (mem > (cur = Volatile.Read(ref peakManaged)) &&
                               Interlocked.CompareExchange(ref peakManaged, mem, cur) != cur)
                        {
                        }
                    }
                }
            });
        }
        await Task.WhenAll(workers);
        double wallSec = (Stopwatch.GetTimestamp() - wallStart) / (double)Stopwatch.Frequency;
        long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
        double[] verifyLatMs = recorder.EndAndCopyMs();

        long finalMem = GC.GetTotalMemory(false);
        if (finalMem > peakManaged) peakManaged = finalMem;
        long rss = Environment.WorkingSet;

        Array.Sort(totalLatMs);

        return new SoapE2EMetric(
            route,
            scenario,
            concurrency,
            payload.Length,
            requests,
            requests / wallSec,
            StageBenchmarks.Percentile(totalLatMs, 0.50),
            StageBenchmarks.Percentile(totalLatMs, 0.95),
            StageBenchmarks.Percentile(totalLatMs, 0.99),
            StageBenchmarks.Percentile(verifyLatMs, 0.50),
            (allocAfter - allocBefore) / requests,
            peakManaged / (1024.0 * 1024.0),
            rss / (1024.0 * 1024.0));
    }

    private static async Task SendOnceAsync(HttpClient client, Uri endpoint, byte[] payload, HttpStatusCode expected)
    {
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", "\"urn:example:xua:read\""));
        using var response = await client.PostAsync(endpoint, content);
        if (response.StatusCode != expected)
            throw new InvalidOperationException($"Expected {(int)expected}, got {(int)response.StatusCode}.");
        _ = await response.Content.ReadAsByteArrayAsync();
    }

    private static byte[] BuildEnvelope(Uri endpoint, string assertionXml, string bodyXml)
    {
        string envelope = $"""
            <env:Envelope xmlns:env="{SoapNs}" xmlns:a="{AddrNs}">
              <env:Header>
                <a:Action env:mustUnderstand="1">urn:example:xua:read</a:Action>
                <a:To env:mustUnderstand="1">{endpoint}</a:To>
                <a:MessageID>urn:uuid:11111111-1111-1111-1111-111111111111</a:MessageID>
                <a:ReplyTo><a:Address>{AddrNs}/anonymous</a:Address></a:ReplyTo>
                <w:Security xmlns:w="{CarequalityNamespaces.Wsse}" env:mustUnderstand="1">{assertionXml}</w:Security>
              </env:Header>
              <env:Body>{bodyXml}</env:Body>
            </env:Envelope>
            """;
        return Encoding.UTF8.GetBytes(envelope);
    }

    private static ClaimsPrincipal? TryVerifyXua(
        Stream message,
        X509Certificate2 trustedCert,
        Saml2SecurityTokenHandler handler,
        TokenValidationParameters policy)
    {
        try
        {
            XmlDocument doc = StageBenchmarks.LoadXmlDoc(message);
            XmlNodeList assertions = doc.GetElementsByTagName("Assertion", CarequalityNamespaces.Saml2);
            XmlNodeList signatures = doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
            if (assertions.Count != 1 || signatures.Count != 1) return null;
            var assertion = (XmlElement)assertions[0]!;
            var signature = (XmlElement)signatures[0]!;

            var sx = new SignedXml(doc) { Resolver = XmlResolver.ThrowingResolver };
            sx.LoadXml(signature);
            if (!sx.CheckSignature(trustedCert, verifySignatureOnly: true))
                return null;

            using var nr = new XmlNodeReader(assertion);
            nr.MoveToContent();
            ClaimsPrincipal principal = handler.ValidateToken(nr, policy, out _);
            return principal.Identity?.IsAuthenticated == true ? principal : null;
        }
        catch (Exception ex) when (ex is XmlException or SecurityTokenException or CryptographicException or FormatException)
        {
            return null;
        }
    }
}
