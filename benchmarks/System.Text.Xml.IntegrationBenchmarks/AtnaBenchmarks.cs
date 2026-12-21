using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Atna;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml;
using System.Xml.Linq;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace System.Text.Xml.IntegrationBenchmarks;

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface IAtnaBenchSoap
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request);
}

public sealed class AtnaBenchSink
{
    public bool Enabled { get; set; }
    private long _count;
    private long _bytes;

    public long Count => Interlocked.Read(ref _count);
    public long Bytes => Interlocked.Read(ref _bytes);

    public void Reset()
    {
        Interlocked.Exchange(ref _count, 0);
        Interlocked.Exchange(ref _bytes, 0);
    }

    public void Emit(AtnaAuditMessage message)
    {
        if (!Enabled)
            return;

        var buf = new ArrayBufferWriter<byte>(2048);
        AtnaSyslogFraming.WriteOctetCountedFrame(buf, message);
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _bytes, buf.WrittenCount);
    }
}

public sealed class AtnaBenchSoapService(AtnaBenchSink sink) : IAtnaBenchSoap
{
    private static readonly Iti55PatientDiscoveryResponse s_iti55Resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1);
    private static readonly Iti38AdhocQueryResponse s_iti38Resp = TefcaSyntheticFixtures.CreateIti38Response(entryCount: 10);
    private static readonly Iti39RetrieveDocumentSetResponse s_iti39Resp = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 8 * 1024);
    private static readonly EbXmlRegistryResponse s_iti80Resp = TefcaSyntheticFixtures.CreateSuccessRegistryResponse();

    public BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request)
    {
        if (sink.Enabled)
            sink.Emit(AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway));
        return new BenchIti55SoapResponse { Response = s_iti55Resp };
    }

    public BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request)
    {
        if (sink.Enabled)
            sink.Emit(AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway));
        return new BenchIti38SoapResponse { Response = s_iti38Resp };
    }

    public BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request)
    {
        if (sink.Enabled)
            sink.Emit(AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 1));
        return new BenchIti39SoapResponse { Response = s_iti39Resp };
    }

    public BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request)
    {
        if (sink.Enabled)
            sink.Emit(AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.RespondingGateway));
        return new BenchIti80SoapResponse { Response = s_iti80Resp };
    }
}

internal static class AtnaBenchmarks
{
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    private static readonly BclSerializer s_bclDicom = new(typeof(AtnaAuditMessage));
    private static readonly BclSerializer s_bclRfc3881 = new(typeof(AtnaRfc3881AuditMessage));

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[atna] Running correctness & parity verification...");

        (string Name, AtnaAuditMessage Message)[] dicomCases = BuildDicomCases();
        foreach ((string name, AtnaAuditMessage msg) in dicomCases)
        {
            byte[] genBytes = StxSerializer.SerializeToUtf8Bytes(msg, AtnaXmlContext.Default);
            byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(msg, s_stxOptions);
            byte[] bclBytes = SerializeBcl(s_bclDicom, msg);

            AssertSemanticEqual(name, "stx-sourcegen", bclBytes, genBytes);
            AssertSemanticEqual(name, "stx-reflection", bclBytes, reflBytes);

            AtnaAuditMessage? back = StxSerializer.Deserialize<AtnaAuditMessage>(genBytes, AtnaXmlContext.Default);
            if (back is null || !string.Equals(back.EventIdentification.EventId.CsdCode, msg.EventIdentification.EventId.CsdCode, StringComparison.Ordinal))
                throw new InvalidOperationException($"[atna/{name}] SourceGen round-trip mismatch.");

            // Verify RFC 5424 + UTF-8 BOM + RFC 6587 framing round-trip
            var framed = new ArrayBufferWriter<byte>(genBytes.Length + 128);
            AtnaSyslogFraming.WriteOctetCountedFrame(framed, msg);
            var seq = new ReadOnlySequence<byte>(framed.WrittenSpan.ToArray());
            if (!AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out AtnaParsedSyslogFrame parsed) || !seq.IsEmpty || !parsed.HasUtf8Bom)
                throw new InvalidOperationException($"[atna/{name}] RFC 5424/6587 framing round-trip failed.");

            Console.WriteLine($"  [PASS] atna/{name}: {genBytes.Length:N0} B XML, {framed.WrittenCount:N0} B framed");
        }

        // Legacy RFC 3881 parity check
        AtnaRfc3881AuditMessage legacy = AtnaSyntheticFixtures.CreateRfc3881Iti38Audit();
        byte[] legGen = StxSerializer.SerializeToUtf8Bytes(legacy, AtnaXmlContext.Default);
        byte[] legRefl = StxSerializer.SerializeToUtf8Bytes(legacy, s_stxOptions);
        byte[] legBcl = SerializeBcl(s_bclRfc3881, legacy);
        AssertSemanticEqual("rfc3881-iti38", "stx-sourcegen", legBcl, legGen);
        AssertSemanticEqual("rfc3881-iti38", "stx-reflection", legBcl, legRefl);
        Console.WriteLine($"  [PASS] atna/rfc3881-iti38: {legGen.Length:N0} B XML");

        // CoreWCF SOAP 1.2 gateway verification with ATNA emission enabled
        var sink = new AtnaBenchSink { Enabled = true };
        await using WebApplication app = await StartSoapHostAsync(sink).ConfigureAwait(false);
        string baseUrl = app.Urls.Single();
        string endpointUrl = baseUrl.TrimEnd('/') + "/atna/soap";
        using var http = CreateHttpClient(baseUrl);

        byte[] s55 = BuildSoap12Envelope(TefcaNamespaces.Iti55Action, endpointUrl, StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), TefcaXmlContext.Default));
        await PostSoap12Async(http, "/atna/soap", TefcaNamespaces.Iti55Action, s55).ConfigureAwait(false);
        if (sink.Count != 1 || sink.Bytes <= 0)
            throw new InvalidOperationException("[atna/corewcf] Expected 1 framed audit event emitted on ITI-55 dispatch.");
        Console.WriteLine($"  [PASS] atna/corewcf-iti55: emitted {sink.Bytes:N0} B RFC 5424/6587 frame");
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync(BenchmarkMetrics metrics)
    {
        var rows = new List<E2eBenchmarkRow>();
        (string Name, AtnaAuditMessage Message)[] dicomCases = BuildDicomCases();

        // Workload 1: Single & Burst (1,000-event) Serialize + Deserialize
        foreach ((string name, AtnaAuditMessage msg) in dicomCases)
        {
            byte[] wire = StxSerializer.SerializeToUtf8Bytes(msg, AtnaXmlContext.Default);
            foreach (string mode in s_modes)
            {
                rows.Add(await metrics.MeasureAsync("atna", name, "SER", mode, 1, wire.Length, 100, 1000, () =>
                {
                    int len = SerializeOne(mode, msg);
                    return Task.FromResult((len, 0.0));
                }).ConfigureAwait(false));

                rows.Add(await metrics.MeasureAsync("atna", name, "DESER", mode, 1, wire.Length, 100, 1000, () =>
                {
                    AtnaAuditMessage res = DeserializeOne(mode, wire);
                    return Task.FromResult((res.ActiveParticipants.Count > 0 ? wire.Length : 0, 0.0));
                }).ConfigureAwait(false));
            }
        }

        // Legacy RFC 3881
        AtnaRfc3881AuditMessage legacy = AtnaSyntheticFixtures.CreateRfc3881Iti38Audit();
        byte[] legacyWire = StxSerializer.SerializeToUtf8Bytes(legacy, AtnaXmlContext.Default);
        foreach (string mode in s_modes)
        {
            rows.Add(await metrics.MeasureAsync("atna", "rfc3881-iti38", "SER", mode, 1, legacyWire.Length, 100, 1000, () =>
            {
                int len = mode switch
                {
                    "native" => SerializeBcl(s_bclRfc3881, legacy).Length,
                    "stx-reflection" => StxSerializer.SerializeToUtf8Bytes(legacy, s_stxOptions).Length,
                    "stx-sourcegen" => StxSerializer.SerializeToUtf8Bytes(legacy, AtnaXmlContext.Default).Length,
                    _ => throw new InvalidOperationException($"Unsupported benchmark mode: {mode}"),
                };
                return Task.FromResult((len, 0.0));
            }).ConfigureAwait(false));
        }

        // Workload 2: RFC 5424 + UTF-8 BOM + RFC 6587 Framing Pipeline (1,000-event bursts)
        AtnaAuditMessage iti55 = AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway);
        byte[] iti55Wire = StxSerializer.SerializeToUtf8Bytes(iti55, AtnaXmlContext.Default);
        foreach (string mode in s_modes)
        {
            rows.Add(await metrics.MeasureAsync("atna-framing", "iti55-rfc5424", "FRAME", mode, 1, iti55Wire.Length, 100, 1000, () =>
            {
                int bytes = mode switch
                {
                    "native" => FrameWithBcl(iti55),
                    "stx-reflection" => FrameWithStx(iti55, useSourceGen: false),
                    "stx-sourcegen" => FrameWithStx(iti55, useSourceGen: true),
                    _ => throw new InvalidOperationException($"Unsupported benchmark mode: {mode}"),
                };
                return Task.FromResult((bytes, 0.0));
            }).ConfigureAwait(false));
        }

        // Workload 3: CoreWCF SOAP 1.2 Gateway Overhead (ATNA disabled vs enabled)
        var sink = new AtnaBenchSink();
        await using WebApplication soapApp = await StartSoapHostAsync(sink).ConfigureAwait(false);
        string baseUrl = soapApp.Urls.Single();
        string endpointUrl = baseUrl.TrimEnd('/') + "/atna/soap";
        using var http = CreateHttpClient(baseUrl);

        byte[] s55 = BuildSoap12Envelope(TefcaNamespaces.Iti55Action, endpointUrl, StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), TefcaXmlContext.Default));
        byte[] s38 = BuildSoap12Envelope(TefcaNamespaces.Iti38Action, endpointUrl, StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti38Request(), TefcaXmlContext.Default));
        byte[] s39 = BuildSoap12Envelope(TefcaNamespaces.Iti39Action, endpointUrl, StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti39Request(), TefcaXmlContext.Default));
        byte[] s80 = BuildSoap12Envelope(TefcaNamespaces.Iti80Action, endpointUrl, StxSerializer.Serialize(TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 8 * 1024), TefcaXmlContext.Default));

        foreach (bool enabled in new[] { false, true })
        {
            sink.Enabled = enabled;
            sink.Reset();
            string modeLabel = enabled ? "atna-enabled" : "atna-disabled";

            rows.Add(await metrics.MeasureAsync("atna-corewcf", "iti55", "SOAP12", modeLabel, 1, s55.Length, 100, 400,
                () => PostSoap12DrainAsync(http, "/atna/soap", TefcaNamespaces.Iti55Action, s55)).ConfigureAwait(false));
            rows.Add(await metrics.MeasureAsync("atna-corewcf", "iti38", "SOAP12", modeLabel, 1, s38.Length, 100, 400,
                () => PostSoap12DrainAsync(http, "/atna/soap", TefcaNamespaces.Iti38Action, s38)).ConfigureAwait(false));
            rows.Add(await metrics.MeasureAsync("atna-corewcf", "iti39", "SOAP12", modeLabel, 1, s39.Length, 100, 400,
                () => PostSoap12DrainAsync(http, "/atna/soap", TefcaNamespaces.Iti39Action, s39)).ConfigureAwait(false));
            rows.Add(await metrics.MeasureAsync("atna-corewcf", "iti80", "SOAP12", modeLabel, 1, s80.Length, 100, 400,
                () => PostSoap12DrainAsync(http, "/atna/soap", TefcaNamespaces.Iti80Action, s80)).ConfigureAwait(false));
        }

        return rows;
    }

    private static (string Name, AtnaAuditMessage Message)[] BuildDicomCases() =>
    [
        ("iti55-pd", AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway)),
        ("iti38-query", AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway)),
        ("iti39-1doc", AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 1)),
        ("iti39-10doc", AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 10)),
        ("iti39-50doc", AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 50)),
        ("iti80-provide", AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.RespondingGateway)),
        ("security-alert", AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
            "signature", "AuthenticationFailed", "STX_XUA_SIGNATURE", "/ihe/iti55",
            ReplayKeyHashSha256: "ABCDEF0123456789", SignerThumbprintSha256: "9876543210FEDCBA"))),
    ];

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_frameOut;

    private static int FrameWithStx(AtnaAuditMessage msg, bool useSourceGen)
    {
        ArrayBufferWriter<byte> outBuf = t_frameOut ??= new ArrayBufferWriter<byte>(8192);
        outBuf.ResetWrittenCount();
        if (useSourceGen)
            AtnaSyslogFraming.WriteOctetCountedFrame(outBuf, msg, context: AtnaXmlContext.Default);
        else
            AtnaSyslogFraming.WriteOctetCountedFrame(outBuf, msg, options: s_stxOptions);
        return outBuf.WrittenCount;
    }

    private static int FrameWithBcl(AtnaAuditMessage msg)
    {
        using var xmlMs = new MemoryStream();
        using (var xw = XmlWriter.Create(xmlMs, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
            s_bclDicom.Serialize(xw, msg);
        byte[] xmlBytes = xmlMs.ToArray();
        var outBuf = new ArrayBufferWriter<byte>(xmlBytes.Length + 128);
        AtnaSyslogFraming.WriteOctetCountedFrame(outBuf, xmlBytes, includeUtf8Bom: true);
        return outBuf.WrittenCount;
    }

    private static int SerializeOne(string mode, AtnaAuditMessage msg) => mode switch
    {
        "native" => SerializeBcl(s_bclDicom, msg).Length,
        "stx-reflection" => StxSerializer.SerializeToUtf8Bytes(msg, s_stxOptions).Length,
        "stx-sourcegen" => StxSerializer.SerializeToUtf8Bytes(msg, AtnaXmlContext.Default).Length,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static AtnaAuditMessage DeserializeOne(string mode, byte[] utf8)
    {
        switch (mode)
        {
            case "native":
                using (var ms = new MemoryStream(utf8, writable: false))
                using (var xr = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    return (AtnaAuditMessage)s_bclDicom.Deserialize(xr)!;
            case "stx-reflection":
                return StxSerializer.Deserialize<AtnaAuditMessage>(utf8.AsSpan(), s_stxOptions)!;
            case "stx-sourcegen":
                return StxSerializer.Deserialize<AtnaAuditMessage>(utf8.AsSpan(), AtnaXmlContext.Default)!;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static byte[] SerializeBcl(BclSerializer serializer, object value)
    {
        using var ms = new MemoryStream();
        serializer.Serialize(ms, value);
        return ms.ToArray();
    }

    private static void AssertSemanticEqual(string workload, string mode, byte[] expectedUtf8, byte[] actualUtf8)
    {
        XElement e = Normalize(XElement.Parse(Encoding.UTF8.GetString(expectedUtf8)));
        XElement a = Normalize(XElement.Parse(Encoding.UTF8.GetString(actualUtf8)));
        if (!XNode.DeepEquals(e, a))
            throw new InvalidOperationException($"[atna/{workload}/{mode}] Semantic XML mismatch vs native BCL.");
    }

    private static XElement Normalize(XElement element)
    {
        var attrs = element.Attributes()
            .Where(static attr => !attr.IsNamespaceDeclaration)
            .OrderBy(static attr => attr.Name.NamespaceName, StringComparer.Ordinal)
            .ThenBy(static attr => attr.Name.LocalName, StringComparer.Ordinal)
            .Select(static attr => new XAttribute(attr.Name, attr.Value));

        object[] children = element.Nodes()
            .Where(static n => n is not XText t || !string.IsNullOrWhiteSpace(t.Value))
            .Select(static n => n is XElement child ? (object)Normalize(child) : n)
            .ToArray();

        return new XElement(element.Name, attrs, children);
    }

    private static async Task<WebApplication> StartSoapHostAsync(AtnaBenchSink sink)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            k.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddServiceModelServices();
        builder.Services.AddSingleton(sink);
        builder.Services.AddTransient<AtnaBenchSoapService>();

        WebApplication app = builder.Build();
        ServiceModelApplicationBuilderExtensions.UseServiceModel((IApplicationBuilder)app, sm =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = 16 * 1024 * 1024, MaxBufferSize = 16 * 1024 * 1024 });
            sm.AddService<AtnaBenchSoapService>();
            sm.AddServiceEndpoint<AtnaBenchSoapService, IAtnaBenchSoap>(binding, "/atna/soap");
        });
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }

    private static byte[] BuildSoap12Envelope(string action, string toUrl, string bodyXml) =>
        Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUrl}</a:To>" +
            "</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            "</s:Envelope>");

    private static HttpClient CreateHttpClient(string baseAddress) =>
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 16 })
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = TimeSpan.FromMinutes(2),
        };

    private static async Task PostSoap12Async(HttpClient client, string path, string action, byte[] envelope)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(envelope) };
        var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = ct;
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        _ = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> PostSoap12DrainAsync(HttpClient client, string path, string action, byte[] envelope)
    {
        long t0 = Diagnostics.Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(envelope) };
        var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = ct;
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfb = Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        await using Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                total += read;
            return (total, ttfb);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
