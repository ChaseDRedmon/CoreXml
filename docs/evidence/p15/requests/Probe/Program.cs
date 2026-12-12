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
bool candidate = args[0] switch
{
    "base" => false,
    "candidate" => true,
    _ => throw new ArgumentException()
};
foreach (var a in new[] { typeof(SoapInputHost).Assembly, typeof(UseSystemTextXmlAttribute).Assembly,
    typeof(XmlSerializer).Assembly, typeof(CoreWCF.Channels.Message).Assembly })
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");
Console.WriteLine("runtime,soap,operation,sample,ops,request_B,reply_B,us_op,managed_B_op,gen0,gen1,gen2");
using var output = new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write));
foreach (int soap in new[] { 11, 12 })
{
    var service = new InputService();
    await using var app = SoapInputHost.Create(soap, service);
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    string[] names = ["Read", "Generated"];
    byte[][] verified = new byte[2][];
    int[] requestSizes = new int[2];
    const string valid = SoapInputHost.Valid;

    async Task Send(int i)
    {
        using var req = SoapInputHost.Request(soap, names[i], valid);
        using var response = await client.SendAsync(req);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        if (verified[i] == null)
        {
            requestSizes[i] = checked((int)req.Content.Headers.ContentLength.Value);
            SoapInputHost.Check(soap, names[i], response.StatusCode, body, null);
            verified[i] = body;
        }
        if (!response.IsSuccessStatusCode || !body.AsSpan().SequenceEqual(verified[i]))
            throw new InvalidDataException("Incorrect result.");
    }

    for (int i = 0; i < names.Length; i++)
        for (int j = 0; j < 257; j++) await Send(i);
    for (int sample = 0; sample < 6; sample++)
    for (int step = 0; step < names.Length; step++)
    {
        int i = (sample + step) % names.Length;
        const int ops = 512;
        int calls = service.Calls;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        for (int j = 0; j < ops; j++) await Send(i);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        long alloc = GC.GetTotalAllocatedBytes(true) - before;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        if (service.Calls != calls + ops) throw new InvalidDataException("Dispatch count");
        Console.WriteLine($"{Environment.Version},{soap},{names[i]},{sample},{ops},{requestSizes[i]},{verified[i].Length}," +
            $"{elapsed.TotalMicroseconds / ops:F3},{alloc / (double)ops:F2},{c0},{c1},{c2}");
    }

    foreach (string op in names)
    foreach ((string label, string parts) in new[]
    {
        ("ok", valid),
        ("overflow", valid.Replace("<count>2", "<count>2147483648")),
        ("nil", valid.Replace("<count>2</count>", "<count xsi:nil=\"true\"/>")),
        ("enum", valid.Replace("<state>Yes", "<state>private-input")),
        ("nested-enum", valid.Replace("<State>Yes", "<State>private-input")),
        ("version", valid.Replace(">1.2<", ">1<")),
        ("nested-overflow", valid.Replace("<Number>3", "<Number>2147483648")),
        ("format", valid.Replace("<Number>3", "<Number>private-input")),
        ("unknown", valid.Replace("</payload>", "<Unknown/></payload>")),
        ("quota", valid.Replace("AQIDBA==", "AQIDBAU=")),
        ("service", valid.Replace("<count>2", "<count>-1"))
    })
    {
        int before = service.Calls;
        using var req = SoapInputHost.Request(soap, op, parts);
        byte[] sent = await req.Content.ReadAsByteArrayAsync();
        using var response = await client.SendAsync(req);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        int calls = service.Calls - before;
        bool? sender = label switch { "ok" => null, "service" => false, _ => true };
        if (candidate || sender != true)
        {
            SoapInputHost.Check(soap, op, response.StatusCode, body, sender);
            if (calls != (sender == true ? 0 : 1)) throw new InvalidDataException("Invalid service invocation count.");
        }
        XNamespace env = SoapInputHost.Envelope(soap);
        var first = XElement.Parse(Encoding.UTF8.GetString(body)).Element(env + "Body").Elements().Single();
        var node = soap == 11 ? first.Element("faultcode") : first.Element(env + "Code")?.Element(env + "Value");
        string code = "";
        if (node is not null)
        {
            string name = node.Value.Trim();
            int split = name.IndexOf(':');
            XNamespace ns = split < 0 ? node.GetDefaultNamespace() : node.GetNamespaceOfPrefix(name[..split]);
            code = (ns + name[(split + 1)..]).ToString();
        }
        output.WriteLine(JsonSerializer.Serialize(new
        {
            runtime = Environment.Version.ToString(), soap, op, label, calls, code,
            status = (int)response.StatusCode, sent = Encoding.UTF8.GetString(sent), received = Encoding.UTF8.GetString(body)
        }));
    }
    await app.StopAsync();
}
