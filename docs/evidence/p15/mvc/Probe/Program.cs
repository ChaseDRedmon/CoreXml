using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
bool baseline = args.Single() switch
{
    "base" => true,
    "candidate" => false,
    _ => throw new ArgumentException("Expected base or candidate")
};
foreach (var assembly in new[] { typeof(ProbeController).Assembly, typeof(SystemTextXmlInputFormatter).Assembly, typeof(XmlSerializer).Assembly })
    Console.Error.WriteLine($"{assembly.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)))}");
Console.WriteLine("runtime,cpus,route,mode,input,output,size,sample,ops,request_bytes,reply_bytes,us_op,managed_B_op,gen0,gen1,gen2");
foreach (bool extraCases in baseline ? new[] { false } : new[] { false, true })
foreach (string mode in new[] { "reflection", "generated" })
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.WebHost.ConfigureKestrel(k =>
    {
        k.Listen(IPAddress.Loopback, 0);
        k.AllowSynchronousIO = false;
    });
    builder.Logging.ClearProviders();
    var expected = new Expected();
    builder.Services.AddSingleton(expected);
    var controller = builder.Services.AddControllers(o => o.ReturnHttpNotAcceptable = true)
        .AddApplicationPart(typeof(ProbeController).Assembly);
    var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
    if (mode == "generated") controller.AddSystemTextXmlFormatters(new ProbeContext(options));
    else controller.AddSystemTextXmlFormatters(new SystemTextXmlOptions(options));
    await using var app = builder.Build();
    app.MapControllers();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    foreach (string input in new[] { "utf-8", "utf-16", "utf-16le", "utf-16be", "iso-8859-1", "windows-1252" })
    {
        if (extraCases == (input == "utf-8")) continue;
        foreach (int size in new[] { 4096, 1048576 })
        {
            string output = input.StartsWith("utf-16", StringComparison.Ordinal) ? input : "utf-8";
            await MeasureAsync("read", input, output, size);
        }
    }
    if (extraCases)
    {
        foreach (string route in new[] { "problem", "validation" })
        foreach (string output in new[] { "utf-8", "utf-16" })
            await MeasureAsync(route, "none", output, 0);
    }
    await app.StopAsync();

    async Task MeasureAsync(string route, string input, string output, int size)
    {
        bool read = route == "read";
        string media = read ? "application/xml" : "application/problem+xml";
        byte[] body = [];
        if (read)
        {
            Encoding codec = input switch
            {
                "windows-1252" => CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback)!,
                "utf-16" => Encoding.BigEndianUnicode,
                _ => Encoding.GetEncoding(input, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            };
            string mark = input == "windows-1252" ? "René €" : "René";
            string declaration = input.StartsWith("utf-16", StringComparison.Ordinal)
                ? "<?xml version='1.0' encoding='utf-16'?>" : "";
            string start = declaration + "<Packet><Text>";
            const string end = "</Text></Packet>";
            string text = mark + new string('x', (size - codec.GetByteCount(start + mark + end)) / codec.GetByteCount("x"));
            byte[] preamble = input == "utf-16" ? codec.GetPreamble() : [];
            body = [.. preamble, .. codec.GetBytes(start + text + end)];
            if (body.Length != size + preamble.Length) throw new InvalidDataException("Incorrect payload size");
            expected.Text = text;
        }

        int replyLength = 0;
        async Task SendAsync(bool verify)
        {
            using var request = new HttpRequestMessage(read ? HttpMethod.Post : HttpMethod.Get, route);
            if (read)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = input };
            }
            request.Headers.Accept.ParseAdd(media);
            request.Headers.AcceptCharset.ParseAdd(output);
            using var response = await client.SendAsync(request);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync();
            var contentType = response.Content.Headers.ContentType;
            int code = read ? 200 : route == "problem" ? 409 : 400;
            if ((int)response.StatusCode != code || contentType?.MediaType != media || contentType.CharSet != output)
                throw new InvalidDataException($"{route} {input} {output} returned {(int)response.StatusCode} {contentType}");
            if (verify)
            {
                Encoding decoder = Encoding.GetEncoding(output, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                if (bytes.AsSpan().StartsWith(decoder.GetPreamble()) != (output == "utf-16"))
                    throw new InvalidDataException("Incorrect BOM");
                int offset = output == "utf-16" ? 2 : 0;
                var root = XElement.Parse(decoder.GetString(bytes.AsSpan(offset)));
                XNamespace ns = "urn:ietf:rfc:7807";
                if (read ? root.Name != "Receipt" || (int?)root.Element("Count") != expected.Text.Length :
                    root.Name != ns + "problem" || (int?)root.Element(ns + "status") != code ||
                    route == "validation" && root.Descendants(ns + "field").Single().Value != "id[0]")
                    throw new InvalidDataException("Incorrect result");
                if (replyLength == 0) replyLength = bytes.Length;
            }
            if (bytes.Length != replyLength) throw new InvalidDataException("Reply length changed");
        }

        int ops = size > 4096 ? 12 : 128;
        await SendAsync(true);
        for (int i = 0; i < Math.Min(64, ops); i++) await SendAsync(false);
        for (int sample = 0; sample < 3; sample++)
        {
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long before = GC.GetTotalAllocatedBytes(true);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < ops; i++) await SendAsync(false);
            long stop = Stopwatch.GetTimestamp();
            long allocated = GC.GetTotalAllocatedBytes(true) - before;
            int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
            double us = (stop - start) * 1e6 / Stopwatch.Frequency / ops;
            Console.WriteLine($"{Environment.Version},{Environment.ProcessorCount},{route},{mode},{input},{output},{size}," +
                $"{sample},{ops},{body.Length},{replyLength},{us:F3},{allocated / (double)ops:F2},{c0},{c1},{c2}");
        }
        await SendAsync(true);
    }
}

public sealed class Expected
{
    public volatile string Text = "";
}

public sealed class Packet
{
    public string Text { get; set; } = "";
}

public sealed class Receipt
{
    public int Count { get; set; }
}

[XmlSerializable(typeof(Packet)), XmlSerializable(typeof(Receipt))]
public partial class ProbeContext : XmlSerializerContext;

[ApiController]
public sealed class ProbeController(Expected expected) : ControllerBase
{
    [HttpPost("read")]
    public IActionResult Read([FromBody] Packet packet) =>
        packet.Text == expected.Text ? Ok(new Receipt { Count = packet.Text.Length }) : BadRequest();

    [HttpGet("problem")]
    public IActionResult Failure() => Problem("unexpected & missing", "/visit/42", 409, "Conflict", "urn:example:conflict");

    [HttpGet("validation")]
    public IActionResult Invalid()
    {
        ModelState.AddModelError("id[0]", "must be nonempty");
        return ValidationProblem(ModelState);
    }
}
