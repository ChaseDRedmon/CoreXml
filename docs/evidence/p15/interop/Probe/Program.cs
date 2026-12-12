using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Tests;
using System.Xml.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (Environment.ProcessorCount != 4 || System.Runtime.GCSettings.IsServerGC)
    throw new InvalidOperationException("Expected workstation GC on four processors.");
foreach (var a in new[] { typeof(SoapBoundaryHost).Assembly, typeof(UseSystemTextXmlAttribute).Assembly,
    typeof(XmlSerializer).Assembly, typeof(CoreWCF.Channels.Message).Assembly, typeof(CoreWCF.BasicHttpBinding).Assembly })
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");

Console.WriteLine("runtime,soap,mode,case,sample,ops,request_B,reply_B,us_op,managed_B_op,gen0,gen1,gen2");
if (args is not [_, ("first" or "reverse")]) throw new ArgumentException();
bool reverse = args[1] == "reverse";
using var output = new StreamWriter(new FileStream(args[0], FileMode.CreateNew, FileAccess.Write));
foreach (int soap in new[] { 11, 12 })
foreach (bool adapter in new[] { (soap == 12) ^ reverse, (soap == 11) ^ reverse })
{
    string mode = adapter ? "adapter" : "stock";
    var host = new SoapBoundaryHost(soap, adapter);
    await using var app = host.Create();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    string wsdl = await client.GetStringAsync("/boundary?singleWsdl");
    if (!wsdl.Contains("XmlCode", StringComparison.Ordinal) || wsdl.Contains("AdapterCode", StringComparison.Ordinal))
        throw new InvalidDataException("Unexpected metadata.");
    string target = Environment.Version.Major.ToString(CultureInfo.InvariantCulture);
    await File.WriteAllTextAsync($"net{target}-{soap}-{mode}.wsdl", wsdl);

    var measured = new List<Scenario>();
    async Task Capture(string label, string op, HttpRequestMessage request, int code, int calls, bool time)
    {
        using (request)
        {
            host.Formatter(op);
            int before = host.Service.Calls;
            string sent = await request.Content.ReadAsStringAsync();
            using var response = await client.SendAsync(request);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync();
            string received = Encoding.UTF8.GetString(bytes);
            int dispatched = host.Service.Calls - before;
            if (dispatched != calls || (int)response.StatusCode != code)
                throw new InvalidDataException($"Unexpected dispatch for {label}. {received}");
            XNamespace env = host.Version.Envelope.Namespace;
            XNamespace appNs = SoapBoundaryHost.Namespace;
            XElement child = XElement.Parse(received).Element(env + "Body").Elements().Single();
            if (code == 500)
            {
                if (child.Name != env + "Fault") throw new InvalidDataException(received);
                if (op is "Fail" or "FailXml")
                {
                    var detail = child.Element(soap == 11 ? "detail" : env + "Detail").Elements().Single();
                    if (detail.Name != appNs + (op == "Fail" ? "DataIssue" : "XmlIssue") ||
                        (int?)detail.Element(appNs + (op == "Fail" ? "DataCode" : "XmlCode")) != (op == "Fail" ? 41 : 42))
                        throw new InvalidDataException(received);
                }
            }
            else if (op == "Echo")
            {
                XElement result = child.Element(appNs + "EchoResult");
                if (child.Name != appNs + "EchoResponse") throw new InvalidDataException(received);
                if (label is "omit" or "reference")
                {
                    XName nil = XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance");
                    if (adapter ? (bool?)result?.Attribute(nil) != true : result is not null)
                        throw new InvalidDataException(received);
                }
                else if (result?.Value != "A|7") throw new InvalidDataException(received);
            }
            output.WriteLine(JsonSerializer.Serialize(new
            {
                runtime = Environment.Version.ToString(), soap, mode, label, op, dispatched, code, sent, received
            }));
            if (time) measured.Add(new(label, op, sent, code, bytes));
        }
    }

    await Capture("reference", "Echo", host.Post("Echo", host.Serialize("Echo", null, null)), 200, 1, false);
    await Capture("nullable", "Number", host.Post("Number", host.Serialize("Number", (object)null)), 200, 1, false);
    string header = host.Serialize("Header", new BoundaryHeader { Id = 7 });
    await Capture("header", "Header", host.Post("Header", header), 200, 1, false);
    await Capture("reordered", "Echo", host.Request("Echo", "<count>7</count><text>A</text>"),
        adapter ? 500 : 200, adapter ? 0 : 1, false);
    await Capture("unknown", "Echo", host.Request("Echo", "<text>A</text><later/><count>7</count>"),
        adapter ? 500 : 200, adapter ? 0 : 1, false);
    await Capture("valid", "Echo", host.Request("Echo", "<text>A</text><count>7</count>"), 200, 1, true);
    await Capture("omit", "Echo", host.Request("Echo", "<count xsi:nil=\"true\"/>"), 200, 1, true);
    await Capture("data", "Fail", host.Request("Fail", ""), 500, 1, true);
    await Capture("xml", "FailXml", host.Request("FailXml", ""), 500, 1, true);

    async Task Send(Scenario scenario)
    {
        using var request = host.Post(scenario.Operation, scenario.Xml);
        using var response = await client.SendAsync(request);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        if ((int)response.StatusCode != scenario.Status || !bytes.AsSpan().SequenceEqual(scenario.Reply))
            throw new InvalidDataException("Different status or response body.");
    }

    foreach (var scenario in measured)
        for (int i = 0; i < 256; i++) await Send(scenario);
    for (int sample = 0; sample < 8; sample++)
    for (int pos = 0; pos < measured.Count; pos++)
    {
        const int ops = 256;
        var test = measured[(pos + sample) % measured.Count];
        int calls = host.Service.Calls;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < ops; i++) await Send(test);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        long alloc = GC.GetTotalAllocatedBytes(true) - before;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        if (calls + ops != host.Service.Calls) throw new InvalidDataException("Dispatch count");
        Console.WriteLine($"{Environment.Version},{soap},{mode},{test.Name},{sample},{ops},{Encoding.UTF8.GetByteCount(test.Xml)}," +
            $"{test.Reply.Length},{elapsed.TotalMicroseconds / ops:F3},{alloc / (double)ops:F2},{c0},{c1},{c2}");
    }
    await app.StopAsync();
}

sealed record Scenario(string Name, string Operation, string Xml, int Status, byte[] Reply);
