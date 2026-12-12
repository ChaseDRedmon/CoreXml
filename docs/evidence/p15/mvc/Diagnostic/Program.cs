using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (System.Runtime.GCSettings.IsServerGC || Environment.ProcessorCount != 4) throw new InvalidOperationException("Expected workstation GC and four logical processors.");
if (args is not [("reflection" or "generated"), ("formatter" or "kestrel")])
    throw new ArgumentException("Expected mode and transport.");
foreach (var a in new[] { typeof(Intervals).Assembly, typeof(ProbeController).Assembly,
    typeof(SystemTextXmlInputFormatter).Assembly, typeof(XmlSerializer).Assembly })
    Console.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");

const string open = "<Packet><Text>";
const string close = "</Text></Packet>";
const int size = 1 << 20;
const string mark = "René";
var expected = new Expected { Text = mark + new string('x', size - Encoding.UTF8.GetByteCount(open + mark + close)) };
byte[] body = Encoding.UTF8.GetBytes(open + expected.Text + close);
if (body.Length != size) throw new InvalidDataException("Bad request size.");
var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
bool generated = args[0] == "generated";
if (args[1] == "formatter")
{
    var input = generated ? new SystemTextXmlInputFormatter(new ProbeContext(options))
        : new SystemTextXmlInputFormatter(new SystemTextXmlOptions(options));
    var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(Packet));
    await Run(async () =>
    {
        var http = new DefaultHttpContext();
        await using var stream = new MemoryStream(body, writable: false);
        http.Request.Body = stream;
        http.Request.ContentType = "application/xml; charset=utf-8";
        var context = new InputFormatterContext(http, "packet", new ModelStateDictionary(), metadata,
            (s, encoding) => new StreamReader(s, encoding));
        var result = await input.ReadAsync(context);
        if (result.Model is not Packet packet || packet.Text != expected.Text)
            throw new InvalidDataException("Formatter did not decode the entire text.");
        await http.Request.BodyReader.CompleteAsync();
    });
}
else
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
    if (generated) mvc.AddSystemTextXmlFormatters(new ProbeContext(options));
    else mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(options));
    await using var app = builder.Build();
    app.MapControllers();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    byte[]? verified = null;
    await Run(async () =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "read") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        request.Headers.Accept.ParseAdd("application/xml");
        request.Headers.AcceptCharset.ParseAdd("utf-8");
        using var response = await client.SendAsync(request);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        var type = response.Content.Headers.ContentType;
        if (response.StatusCode != HttpStatusCode.OK || type?.MediaType != "application/xml" || type.CharSet != "utf-8")
            throw new InvalidDataException("Incorrect response.");
        if (verified is null)
        {
            var root = XElement.Parse(Encoding.UTF8.GetString(bytes));
            if (root.Name != "Receipt" || (int?)root.Element("Count") != expected.Text.Length)
                throw new InvalidDataException("Bad count.");
            verified = bytes;
        }
        if (!bytes.AsSpan().SequenceEqual(verified)) throw new InvalidDataException("Receipt changed.");
    });
    await app.StopAsync();
}

async Task Run(Func<Task> action)
{
    const int ops = 96;
    var markers = new Intervals();
    using (markers)
    {
        for (int i = 0; i < 96; i++) await action();
        for (int sample = 0; sample < 5; sample++)
        {
            markers.Begin(sample);
            int gen2 = GC.CollectionCount(2);
            long before = GC.GetTotalAllocatedBytes(true);
            for (int i = 0; i < ops; i++) await action();
            long allocated = GC.GetTotalAllocatedBytes(true) - before;
            int collections = GC.CollectionCount(2) - gen2;
            markers.End(sample);
            Console.WriteLine($"sample,{Environment.Version},{args[0]},{args[1]},{sample},{ops},{allocated},{collections}");
        }
    }
}

[EventSource(Name = "XmlMvcIntervals")]
public sealed class Intervals : EventSource
{
    [Event(1)] public void Begin(int sample) => WriteEvent(1, sample);
    [Event(2)] public void End(int sample) => WriteEvent(2, sample);
}
