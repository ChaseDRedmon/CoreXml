using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.CoreWCF.Tests;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF.Configuration;
using static System.Text.Xml.CoreWCF.Tests.XcpdWire;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const int warm = 512, iterations = 1024;
string mode = args.Single();
using var host = Start((builder, binding) =>
{
    builder.AddService<XcpdService>();
    switch (mode)
    {
        case "stock": builder.AddServiceEndpoint<XcpdService, IXcpdStock>(binding, "/xcpd"); break;
        case "reflection": builder.AddServiceEndpoint<XcpdService, IXcpdReflection>(binding, "/xcpd"); break;
        case "generated": builder.AddServiceEndpoint<XcpdService, IXcpdGenerated>(binding, "/xcpd"); break;
        default: throw new ArgumentException(mode);
    }
});
using var http = Client(host);
var url = new Uri(http.BaseAddress, "xcpd");
Console.WriteLine("runtime,mode,seed,warm,requests,request_bytes,response_bytes,B_per_op,rps,p95_ms,gen0,gen1,gen2");
foreach (int seed in new[] { 1, 2, 3, 4 })
{
    var body = Write(XcpdFixtures.Request(seed, seed == 3 ? XcpdFixtures.Unserved : XcpdFixtures.Responder), "stock");
    string envelope = $"""
        <s:Envelope xmlns:s="{Soap}" xmlns:a="{Wsa}"><s:Header>
        <a:Action s:mustUnderstand="1">{TefcaNamespaces.Iti55Action}</a:Action>
        <a:MessageID>urn:uuid:00000000-0000-0000-0000-000000000000</a:MessageID>
        <a:To s:mustUnderstand="1">{url}</a:To>
        <a:ReplyTo><a:Address>{Wsa}/anonymous</a:Address></a:ReplyTo>
        </s:Header><s:Body>{body.ToString(SaveOptions.DisableFormatting)}</s:Body></s:Envelope>
        """;
    int offset = envelope.IndexOf("00000000-0000-", StringComparison.Ordinal);
    byte[] request = Encoding.UTF8.GetBytes(envelope);
    byte[] reply = await Send();
    var expected = seed switch { 1 => "OK", 2 => "NF", _ => "AE" };
    var result = XElement.Load(new MemoryStream(reply));
    if ((string)result.Descendants(Hl7 + "queryResponseCode").Single().Attribute("code") != expected ||
        result.Descendants(Wsa + "Action").Single().Value != TefcaNamespaces.Iti55ReplyAction)
        throw new InvalidDataException();
    if (seed >= 3 && (string)result.Descendants(Hl7 + "detectedIssueManagement").Single()
            .Element(Hl7 + "code").Attribute("code") != (seed == 3 ? "AnswerNotAvailable" : "ResponderBusy"))
        throw new InvalidDataException("Issue detail");
    int replyOffset = reply.AsSpan().IndexOf(request.AsSpan(offset, 36));
    if (replyOffset < 0) throw new InvalidDataException("Missing WS-Addressing correlation");
    for (int i = 0; i < warm; i++) Verify(await Send());
    double[] times = new double[iterations];
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long bytes = GC.GetTotalAllocatedBytes(precise: true);
    long start = Stopwatch.GetTimestamp();
    for (int i = 0; i < iterations; i++)
    {
        long t = Stopwatch.GetTimestamp();
        var value = await Send();
        times[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        Verify(value);
    }
    double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
    double allocation = (GC.GetTotalAllocatedBytes(precise: true) - bytes) / (double)iterations;
    int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
    Array.Sort(times);
    double p95 = times[(int)Math.Ceiling(times.Length * 0.95) - 1];
    Console.WriteLine($"{Environment.Version},{mode},{seed},{warm},{iterations},{request.Length},{reply.Length},{allocation:F2},{iterations / seconds:F3},{p95:F4},{c0},{c1},{c2}");

    void Verify(byte[] value)
    {
        request.AsSpan(offset, 36).CopyTo(reply.AsSpan(replyOffset));
        if (!value.AsSpan().SequenceEqual(reply)) throw new InvalidDataException("Unexpected response or RelatesTo");
    }

    async Task<byte[]> Send()
    {
        if (!Guid.NewGuid().TryFormat(request.AsSpan(offset, 36), out _, "D")) throw new InvalidOperationException();
        using var content = new ByteArrayContent(request);
        content.Headers.TryAddWithoutValidation("Content-Type",
            "application/soap+xml; charset=utf-8; action=\"" + TefcaNamespaces.Iti55Action + "\"");
        using var response = await http.PostAsync(url, content);
        return await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync();
    }
}
