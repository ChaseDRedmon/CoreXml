using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.CoreWCF.Tests;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using static System.Text.Xml.CoreWCF.Tests.XcpdWire;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const int warm = 512, iterations = 1024;
string mode = args.Single();
var endpoint = new TefcaXuaHost();
using var host = endpoint.Open(mode);
using var http = Client(host);
var url = new Uri(http.BaseAddress, "discover");
Console.WriteLine("runtime,mode,purpose,warm,requests,request_bytes,response_bytes,B_per_op,rps,p95_ms,gen0,gen1,gen2");
foreach (var purpose in new[] { "T-TREAT", "T-TRTMNT", "T-IAS" })
{
    int calls = endpoint.Service.Calls;
    var query = TefcaXuaHost.Query(purpose, purpose == "T-TRTMNT");
    var security = Write(query.Security, "stock");
    var body = Write(query.Request, "stock");
    string envelope = $"""
        <s:Envelope xmlns:s="{Soap}" xmlns:a="{Wsa}"><s:Header>
        <a:Action s:mustUnderstand="1">{TefcaNamespaces.Iti55Action}</a:Action>
        <a:MessageID>urn:uuid:00000000-0000-0000-0000-000000000000</a:MessageID>
        <a:To s:mustUnderstand="1">{url}</a:To>
        <a:ReplyTo><a:Address>{Wsa}/anonymous</a:Address></a:ReplyTo>
        {security.ToString(SaveOptions.DisableFormatting)}
        </s:Header><s:Body>{body.ToString(SaveOptions.DisableFormatting)}</s:Body></s:Envelope>
        """;
    int offset = envelope.IndexOf("00000000-0000-", StringComparison.Ordinal);
    byte[] request = Encoding.UTF8.GetBytes(envelope);
    byte[] reply = await Send();
    var result = XElement.Load(new MemoryStream(reply));
    if ((string)result.Descendants(Hl7 + "queryResponseCode").Single().Attribute("code") != "OK" ||
        result.Descendants(Wsa + "Action").Single().Value != TefcaNamespaces.Iti55ReplyAction ||
        (string)result.Descendants(Hl7 + "queryMatchObservation").Single().Element(Hl7 + "value").Attribute("value") != "98")
        throw new InvalidDataException();
    VerifyClaims();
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
    if (endpoint.Service.Calls != calls + 1 + warm + iterations) throw new InvalidDataException("Dispatch");
    VerifyClaims();
    Array.Sort(times);
    double p95 = times[(int)Math.Ceiling(times.Length * 0.95) - 1];
    Console.WriteLine($"{Environment.Version},{mode},{purpose},{warm},{iterations},{request.Length},{reply.Length},{allocation:F2},{iterations / seconds:F3},{p95:F4},{c0},{c1},{c2}");

    void VerifyClaims()
    {
        var actual = endpoint.Service.Last.Security;
        var xp = actual.Assertion.AttributeStatements.Single().Attributes
            .Single(a => a.Name == "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse").AttributeValues.Single().PurposeOfUse;
        var key = actual.Assertion.Subject.SubjectConfirmation.SubjectConfirmationData.KeyInfo?.KeyName;
        if (xp.Code != purpose || xp.CodeSystem != TefcaXuaFixtures.ExchangePurposeOid ||
            actual.Timestamp.Id != "TS-TEFCA-0001" || key != (purpose == "T-TRTMNT" ? "synthetic-holder-01" : null))
            throw new InvalidDataException("Unexpected security header");
    }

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
