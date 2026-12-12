using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is not [("reflection" or "generated"), ("kestrel" or "plain" or "escaped" or "partial")])
    throw new ArgumentException("Expected mode and workload.");
long limit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
if (System.Runtime.GCSettings.IsServerGC || Environment.ProcessorCount != 1 || limit != 67108864)
    throw new InvalidOperationException($"Expected one CPU, workstation GC and 64 MiB managed heap limit, got {limit}.");
foreach (var a in new[] { typeof(Part).Assembly, typeof(ProbeController).Assembly,
    typeof(SystemTextXmlInputFormatter).Assembly, typeof(XmlSerializer).Assembly })
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");

bool generated = args[0] == "generated";
var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
var context = new ProbeContext(new XmlSerializerOptions { AllowLatin1AndWindows1252 = true });
var expected = new Expected();
var small = Build(4096);
var large = Build(1 << 20);
Console.WriteLine("runtime,mode,workload,interval,ops,us_op,managed_B_op,gen0,gen1,gen2,pause_ms,heap_B,fragmented_B,committed_B");

if (args[1] == "kestrel")
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.WebHost.ConfigureKestrel(k =>
    {
        k.Listen(IPAddress.Loopback, 0);
        k.AllowSynchronousIO = false;
    });
    builder.Logging.ClearProviders();
    builder.Services.AddSingleton(expected);
    var mvc = builder.Services.AddControllers(o => o.ReturnHttpNotAcceptable = true)
        .AddApplicationPart(typeof(ProbeController).Assembly);
    if (generated) mvc.AddSystemTextXmlFormatters(context);
    else mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(options));
    await using var app = builder.Build();
    app.MapControllers();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    byte[]? smallReply = null, largeReply = null;
    await Measure(async data =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "read") { Content = new ByteArrayContent(data.Wire) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        request.Headers.Accept.ParseAdd("application/xml");
        request.Headers.AcceptCharset.ParseAdd("utf-8");
        using var response = await client.SendAsync(request);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        var type = response.Content.Headers.ContentType;
        if (response.StatusCode != HttpStatusCode.OK || type?.MediaType != "application/xml" || type.CharSet != "utf-8")
            throw new InvalidDataException("Incorrect response.");
        byte[]? verified = data == small ? smallReply : largeReply;
        if (verified is null)
        {
            var root = XElement.Parse(Encoding.UTF8.GetString(bytes));
            if (root.Name != "Receipt" || (int?)root.Element("Count") != expected.Text.Length)
                throw new InvalidDataException("Bad count.");
            if (data == small) smallReply = bytes;
            else largeReply = bytes;
        }
        else if (!bytes.AsSpan().SequenceEqual(verified)) throw new InvalidDataException("Receipt changed.");
    });
    await app.StopAsync();
}
else
{
    await Measure(async data =>
    {
        var pipe = PipeReader.Create(data.Input);
        var model = generated ? await XmlSerializer.DeserializeAsync<Packet>(pipe, context)
            : await XmlSerializer.DeserializeAsync<Packet>(pipe, options);
        await pipe.CompleteAsync();
        if (model?.Text != data.Text) throw new InvalidDataException("Bad model.");
    });
}

Payload Build(int size)
{
    const string prefix = "<Packet><Text>";
    string suffix = args[1] == "partial" ? "<!--end--></Text></Packet>" : "</Text></Packet>";
    string body = args[1] == "escaped" ? "β😀&amp;&#x10300;\r\n" : "β😀";
    string text = args[1] == "escaped" ? "β😀&𐌀\n" : "β😀";
    string padding = new('x', size - Encoding.UTF8.GetByteCount(prefix + body + suffix));
    byte[] wire = Encoding.UTF8.GetBytes(prefix + body + padding + suffix);
    if (wire.Length != size) throw new InvalidDataException("Bad request size.");
    var head = new Part(wire.AsMemory(0, 17));
    var tail = head;
    for (int offset = 17; offset < wire.Length; offset += 997)
        tail = tail.Append(wire.AsMemory(offset, Math.Min(997, wire.Length - offset)));
    return new Payload(wire, new ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length), text + padding);
}

async Task Measure(Func<Payload, ValueTask> action)
{
    expected.Text = small.Text;
    for (int i = 0; i < 512; i++) await action(small);
    expected.Text = large.Text;
    await Interval(-1, 1);
    for (int i = 0; i < 256; i++) await action(large);
    for (int sample = 0; sample < 5; sample++) await Interval(sample, 256);

    async Task Interval(int sample, int count)
    {
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        TimeSpan beforePause = GC.GetTotalPauseDuration();
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++) await action(large);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        TimeSpan pause = GC.GetTotalPauseDuration() - beforePause;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        var gc = GC.GetGCMemoryInfo();
        Console.WriteLine($"{Environment.Version},{args[0]},{args[1]},{sample},{count},{elapsed.TotalMicroseconds / count:F3}," +
            $"{allocated / (double)count:F2},{c0},{c1},{c2},{pause.TotalMilliseconds:F3},{gc.HeapSizeBytes}," +
            $"{gc.FragmentedBytes},{gc.TotalCommittedBytes}");
    }
}

sealed record Payload(byte[] Wire, ReadOnlySequence<byte> Input, string Text);

sealed class Part : ReadOnlySequenceSegment<byte>
{
    public Part(ReadOnlyMemory<byte> bytes) => Memory = bytes;
    public Part Append(ReadOnlyMemory<byte> bytes)
    {
        var next = new Part(bytes) { RunningIndex = RunningIndex + Memory.Length };
        Next = next;
        return next;
    }
}
