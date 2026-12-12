using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.CoreWCF.Tests;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using static System.Text.Xml.CoreWCF.Tests.XdsWire;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (System.Runtime.GCSettings.IsServerGC || Environment.ProcessorCount != 4) throw new InvalidOperationException();
foreach (var a in new[] { typeof(XdsGateway).Assembly, typeof(System.Text.Xml.XmlSerializer).Assembly,
                          typeof(TefcaXmlContext).Assembly, typeof(System.Text.Xml.CoreWCF.UseSystemTextXmlAttribute).Assembly })
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");

const int warm = 512, iterations = 1024;
string mode = args.Single();
var gateway = new XdsGateway();
using var host = gateway.Open(mode);
using var http = XdsGateway.Connect(host);
Console.WriteLine("runtime,mode,scenario,warm,requests,request_bytes,response_bytes,B_per_op,rps,p95_ms,gen0,gen1,gen2");
foreach (string scenario in new[] { "query", "all-dates", "retrieve", "provide", "unavailable", "queued", "bad-size", "bad-hash" })
{
    int calls = gateway.Calls;
    gateway.DeliveryCode = scenario switch
    {
        "queued" => "DocumentQueued",
        "unavailable" => "XDSUnavailableCommunity",
        _ => null,
    };
    var (path, action, expected, body) = Case(scenario, "stock");
    const string zero = "00000000-0000-0000-0000-000000000000";
    var request = Encode(new Uri(http.BaseAddress, path), action, "urn:uuid:" + zero, body);
    int offset = request.Bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(zero));
    if (offset < 0) throw new InvalidDataException("Missing request MessageID");
    byte[] replyAction = Encoding.ASCII.GetBytes(expected);
    string code = scenario is "bad-size" or "bad-hash" ? "XDSRepositoryMetadataError" : gateway.DeliveryCode;
    string resultStatus = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:" +
        (code is null or "DocumentQueued" ? "Success" : "Failure");
    byte[] status = Encoding.ASCII.GetBytes(resultStatus);
    byte[] marker = Encoding.ASCII.GetBytes(code ?? ":Success");
    byte[] payload = scenario is "retrieve" ? TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192) : null;
    var first = await Send();
    await CheckBody(first);
    for (int i = 0; i < warm; i++) Verify(await Send());
    var times = new double[iterations];
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long bytes = GC.GetTotalAllocatedBytes(precise: true);
    long start = Stopwatch.GetTimestamp();
    XdsWire last = null;
    for (int i = 0; i < iterations; i++)
    {
        long t = Stopwatch.GetTimestamp();
        last = await Send();
        times[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        Verify(last);
    }
    double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
    double allocation = (GC.GetTotalAllocatedBytes(precise: true) - bytes) / (double)iterations;
    int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
    if (gateway.Calls != calls + 1 + warm + iterations) throw new InvalidDataException("Dispatch");
    await CheckBody(last);
    Array.Sort(times);
    double p95 = times[(int)Math.Ceiling(times.Length * 0.95) - 1];
    Console.WriteLine($"{Environment.Version},{mode},{scenario},{warm},{iterations},{request.Bytes.Length},{last.Bytes.Length},{allocation:F2},{iterations / seconds:F3},{p95:F4},{c0},{c1},{c2}");

    void Verify(XdsWire value)
    {
        var data = value.Bytes.AsSpan();
        if (data.IndexOf(request.Bytes.AsSpan(offset, 36)) < 0 || data.IndexOf(replyAction) < 0 ||
            data.IndexOf(status) < 0 || data.IndexOf(marker) < 0 || (payload != null && data.IndexOf(payload) < 0))
            throw new InvalidDataException("Unexpected response, attachment or correlation");
    }

    async Task CheckBody(XdsWire value)
    {
        Verify(value);
        string id = "urn:uuid:" + Encoding.ASCII.GetString(request.Bytes, offset, 36);
        XElement result = await value.BodyAsync(expected, id);
        switch (scenario)
        {
            case "query" or "all-dates":
                var entries = Read<Iti38AdhocQueryResponse>(result, "stock").RegistryObjectList.ExtrinsicObjects;
                if (entries.Count != 2 || entries[1].ObjectType != XdsMetadataFixtures.OnDemand)
                    throw new InvalidDataException("Query");
                break;
            case "retrieve":
                var doc = Read<Iti39RetrieveDocumentSetResponse>(result, "stock").DocumentResponses.Single();
                if (!doc.Document.AsSpan().SequenceEqual(payload) || doc.NewDocumentUniqueId is null)
                    throw new InvalidDataException("Retrieve");
                break;
            default:
                var response = Read<EbXmlRegistryResponse>(result, "stock");
                if (response.Status != resultStatus || response.RegistryErrorList?.Errors.Single().ErrorCode != code ||
                    gateway.LastDelivery.Request.Documents.Count != 2) throw new InvalidDataException("Delivery");
                break;
        }
    }

    Task<XdsWire> Send()
    {
        if (!Guid.NewGuid().TryFormat(request.Bytes.AsSpan(offset, 36), out _, "D")) throw new InvalidOperationException();
        return request.SendAsync(http, path, CancellationToken.None);
    }
}
