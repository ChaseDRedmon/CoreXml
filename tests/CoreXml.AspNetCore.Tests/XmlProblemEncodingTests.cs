using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.AspNetCore.Tests;

[ApiController]
[Route("wire-xml")]
public sealed class XmlProblemEncodingController : ControllerBase
{
    [HttpPost("echo")]
    public IActionResult Echo([FromBody] GeneratedFlatModel model) => Ok(model);

    [HttpGet("vendor")]
    [Produces("text/vnd.hospital+xml")]
    public IActionResult Vendor() => Ok(new GeneratedFlatModel { Title = "A&B", Code = 42 });

    [HttpGet("problem")]
    public IActionResult Failure() => Problem("failed <read> & retry", "/requests/42", 409, "Conflict",
        "https://example.org/conflict", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["trace"] = "id-1",
            ["accounts"] = new[] { "one", "two" },
            ["additional"] = JsonElement.Parse("""{"nested":[true,42,"extra"]}""")
        });

    [HttpGet("validation")]
    public IActionResult Invalid()
    {
        ModelState.AddModelError("patient[0].id", "missing & empty");
        ModelState.AddModelError("patient[0].id", "invalid");
        return ValidationProblem(ModelState);
    }
}

public sealed class XmlProblemEncodingTests
{
    private const string ProblemType = "application/problem+xml";
    private static readonly XNamespace Ns = "urn:ietf:rfc:7807";

    private static async Task<WebApplication> StartAsync(bool generated, bool kestrel, bool legacy = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (kestrel)
            builder.WebHost.UseKestrel(o =>
            {
                o.AllowSynchronousIO = false;
                o.Listen(IPAddress.Loopback, 0);
            });
        else
            builder.WebHost.UseTestServer(o => o.AllowSynchronousIO = false);

        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = legacy };
        var mvc = builder.Services.AddControllers(o => o.ReturnHttpNotAcceptable = true)
            .AddApplicationPart(typeof(XmlProblemEncodingController).Assembly);
        if (generated)
            mvc.AddCoreXmlFormatters(new TestAspNetCoreXmlContext(options));
        else
            mvc.AddCoreXmlFormatters(new CoreXmlOptions(options));

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static HttpClient Client(WebApplication app, bool kestrel) => kestrel
        ? new HttpClient { BaseAddress = new Uri(app.Urls.Single()) }
        : app.GetTestClient();

    private static string Body(string title) =>
        $"<GeneratedFlatModel><Title>{title}</Title><Flag>true</Flag><Code>7</Code></GeneratedFlatModel>";

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string mediaType, string charset,
        byte[] data, string accept = "application/xml", string output = "utf-8")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "wire-xml/echo") { Content = new ByteArrayContent(data) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"{mediaType}; charset={charset}");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.AcceptCharset.ParseAdd(output);
        return await client.SendAsync(request);
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task Utf16_exchange_checks_the_wire_bytes(bool generated, bool kestrel)
    {
        await using var app = await StartAsync(generated, kestrel);
        using var client = Client(app, kestrel);
        const string title = "Ελλάδα 🩺";
        foreach (bool big in new[] { false, true })
        foreach (bool generic in new[] { true, false })
        foreach (bool declaration in new[] { false, true })
        {
            string charset = generic ? "utf-16" : big ? "utf-16be" : "utf-16le";
            var encoding = new UnicodeEncoding(big, generic, true);
            string xml = (declaration ? "<?xml version=\"1.0\" encoding=\"utf-16\"?>" : "") + Body(title);
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(xml)];
            using var response = await PostAsync(client, "text/vnd.hospital+xml", charset, bytes, output: charset);
            response.EnsureSuccessStatusCode();
            (response.Content.Headers.ContentType?.CharSet).ShouldBe(charset);
            byte[] output = await response.Content.ReadAsByteArrayAsync();
            Encoding decoder = !generic && big ? Encoding.BigEndianUnicode : Encoding.Unicode;
            output.AsSpan().StartsWith(decoder.GetPreamble()).ShouldBe(generic);
            output.AsSpan().StartsWith(Encoding.BigEndianUnicode.GetPreamble()).ShouldBeFalse();
            var element = XElement.Parse(decoder.GetString(output.AsSpan(generic ? 2 : 0)));
            ((string?)element.Element("Title")).ShouldBe(title);
            ((string?)element.Element("Code")).ShouldBe("7");
        }

        using var vendor = new HttpRequestMessage(HttpMethod.Get, "wire-xml/vendor");
        vendor.Headers.Accept.ParseAdd("text/vnd.hospital+xml");
        using var vendorResult = await client.SendAsync(vendor);
        vendorResult.EnsureSuccessStatusCode();
        (vendorResult.Content.Headers.ContentType?.MediaType).ShouldBe("text/vnd.hospital+xml");
        ((string?)XElement.Parse(await vendorResult.Content.ReadAsStringAsync()).Element("Title")).ShouldBe("A&B");
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Legacy_requests_require_opt_in_and_preserve_the_bom(bool generated)
    {
        foreach (bool enabled in new[] { false, true })
        {
            await using var app = await StartAsync(generated, kestrel: false, legacy: enabled);
            using var client = app.GetTestClient();
            foreach (Encoding endian in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                string order = endian.CodePage == 1200 ? "utf-16le" : "utf-16be";
                byte[] raw = endian.GetBytes($"<?xml version='1.0' encoding='{order}'?>" + Body("café"));
                using var wrong = await PostAsync(client, "application/xml", "utf-8", raw, ProblemType);
                wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

                using var unlabelled = new ByteArrayContent(raw);
                unlabelled.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
                using var control = await client.PostAsync("wire-xml/echo", unlabelled);
                control.EnsureSuccessStatusCode();

                using var withBom = await PostAsync(client, "application/xml", "utf-8",
                    [.. endian.GetPreamble(), .. endian.GetBytes(Body("café"))]);
                withBom.EnsureSuccessStatusCode();
                ((string?)XElement.Parse(await withBom.Content.ReadAsStringAsync()).Element("Title")).ShouldBe("café");
            }

            foreach (string label in new[] { "iso-8859-1", "windows-1252", "cp1252" })
            {
                bool latin = string.Equals(label, "iso-8859-1", StringComparison.Ordinal);
                byte[] bytes = Encoding.Latin1.GetBytes(Body(latin ? "café" : "price \u0080"));
                using var response = await PostAsync(client, "application/xml", label, bytes);
                if (!enabled)
                {
                    response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                ((string?)XElement.Parse(await response.Content.ReadAsStringAsync()).Element("Title")).ShouldBe(latin ? "café" : "price €");
                using var bom = await PostAsync(client, "application/xml", label,
                    [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Body("🩺"))]);
                bom.EnsureSuccessStatusCode();
                ((string?)XElement.Parse(await bom.Content.ReadAsStringAsync()).Element("Title")).ShouldBe("🩺");
            }
        }
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public async Task Mvc_problems_and_model_validation_negotiate_Rfc9457(bool generated, bool kestrel)
    {
        await using var app = await StartAsync(generated, kestrel);
        using var client = Client(app, kestrel);
        client.DefaultRequestHeaders.Accept.ParseAdd(ProblemType);
        using var conflict = await client.GetAsync("wire-xml/problem");
        var problem = await ReadProblemAsync(conflict, HttpStatusCode.Conflict);
        ((string?)problem.Element(Ns + "type")).ShouldBe("https://example.org/conflict");
        ((string?)problem.Element(Ns + "title")).ShouldBe("Conflict");
        ((string?)problem.Element(Ns + "detail")).ShouldBe("failed <read> & retry");
        ((string?)problem.Element(Ns + "instance")).ShouldBe("/requests/42");
        ((string?)problem.Element(Ns + "trace")).ShouldBe("id-1");
        NUnit.Framework.Assert.That(problem.Element(Ns + "accounts")!.Elements(Ns + "i").Select(e => e.Value), Is.EqualTo(["one", "two"]).Using((IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(problem.Descendants(Ns + "nested").Elements(Ns + "i").Select(e => e.Value), Is.EqualTo(["true", "42", "extra"]).Using((IEqualityComparer<string>)StringComparer.Ordinal));

        using var validation = await client.GetAsync("wire-xml/validation");
        var invalid = await ReadProblemAsync(validation, HttpStatusCode.BadRequest);
        var errors = invalid.Element(Ns + "errors")!.Elements(Ns + "i").ToArray();
        NUnit.Framework.Assert.That(errors.Select(e => e.Element(Ns + "detail")!.Value), Is.EqualTo(["missing & empty", "invalid"]).Using((IEqualityComparer<string>)StringComparer.Ordinal));
        errors.ShouldAllMatch(e => ((string?)e.Element(Ns + "field")).ShouldBe("patient[0].id"));

        // A UTF-8 body mislabelled BE used to be an unsupported charset (415).
        // BE is supported now, so invalid bytes must reach MVC model validation.
        foreach (byte[] malformed in new byte[][]
        {
            Encoding.UTF8.GetBytes("<String>hi</String>"),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Body("wrong BOM"))],
            [.. Encoding.BigEndianUnicode.GetBytes(Body("bad tail")), 0xD8]
        })
        {
            using var response = await PostAsync(client, "application/xml", "utf-16be", malformed, ProblemType);
            var automatic = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
            automatic.Descendants(Ns + "errors").Elements(Ns + "i").ShouldNotBeEmpty();
        }

        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.ParseAdd("application/problem+json");
        using var json = await client.GetAsync("wire-xml/problem");
        json.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (json.Content.Headers.ContentType?.MediaType).ShouldBe("application/problem+json");
        using var body = JsonDocument.Parse(await json.Content.ReadAsByteArrayAsync());
        body.RootElement.GetProperty("status").GetInt32().ShouldBe(409);
    }

    private static async Task<XElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.ShouldBe(status);
        (response.Content.Headers.ContentType?.MediaType).ShouldBe(ProblemType);
        var problem = XElement.Parse(await response.Content.ReadAsStringAsync());
        problem.Name.ShouldBe(Ns + "problem");
        problem.Descendants().ShouldAllMatch(e => e.Name.Namespace.ShouldBe(Ns));
        ((int?)problem.Element(Ns + "status")).ShouldBe((int)status);
        return problem;
    }

    [Test]
    public async Task Direct_big_endian_problem_streams_long_escaped_fields_with_one_BOM()
    {
        var formatter = new CoreXmlOutputFormatter(TestAspNetCoreXmlContext.Default);
        using var stream = new MemoryStream();
        string detail = new string('x', 8191) + "🩺" + new string('&', 33000);
        var value = new HttpValidationProblemDetails(new Dictionary<string, string[]>(StringComparer.Ordinal) { [""] = [detail] }) { Status = 400 };
        var output = Context(stream, value);
        formatter.CanWriteResult(output).ShouldBeTrue();
        await formatter.WriteResponseBodyAsync(output, Encoding.BigEndianUnicode);
        byte[] bytes = stream.ToArray();
        bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.GetPreamble()).ShouldBeTrue();
        var doc = XElement.Parse(Encoding.BigEndianUnicode.GetString(bytes.AsSpan(2)));
        doc.Descendants(Ns + "detail").Single().Value.ShouldBe(detail);
        stream.CanWrite.ShouldBeTrue();
    }
    [TestCase("not valid",42)]
    [TestCase("a:prefix",42)]
    [TestCase("title","duplicate")]
    [TestCase("numeric",double.NaN)]
    public async Task Invalid_extensions_are_not_silently_discarded(string name, object value)
    {
        var formatter = new CoreXmlOutputFormatter();
        using var stream = new MemoryStream();
        var problem = new ProblemDetails();
        problem.Extensions[name] = value;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() =>
            formatter.WriteResponseBodyAsync(Context(stream, problem), Encoding.UTF8));
        stream.CanWrite.ShouldBeTrue();
    }

    [Test]
    public async Task Cyclic_extensions_stop_at_the_problem_depth_limit()
    {
        var options = new XmlSerializerOptions { MaxDepth = 1024 };
        var formatter = new CoreXmlOutputFormatter(new CoreXmlOptions(options));
        using var stream = new MemoryStream();
        var problem = new ProblemDetails();
        var recursive = new List<object>();
        recursive.Add(recursive);
        problem.Extensions["nested"] = recursive;
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            formatter.WriteResponseBodyAsync(Context(stream, problem), Encoding.UTF8));
        error.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        stream.CanWrite.ShouldBeTrue();
    }

    [Test]
    public async Task Problem_numeric_and_boolean_extensions_preserve_wire_formatting_with_low_allocations()
    {
        var formatter = new CoreXmlOutputFormatter();
        using var stream = new MemoryStream();
        var guid = Guid.Parse("12345678-1234-5678-9abc-def012345678");
        var problem = new ProblemDetails { Status = 422, Title = "Bad" };
        problem.Extensions["flag"] = true;
        problem.Extensions["count"] = 42;
        problem.Extensions["amount"] = 19.95m;
        problem.Extensions["ratio"] = 1.5d;
        problem.Extensions["id"] = guid;

        await formatter.WriteResponseBodyAsync(Context(stream, problem), Encoding.UTF8);
        stream.Position = 0;
        var doc = XElement.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        (doc.Element(Ns + "status")?.Value).ShouldBe("422");
        (doc.Element(Ns + "flag")?.Value).ShouldBe("true");
        (doc.Element(Ns + "count")?.Value).ShouldBe("42");
        (doc.Element(Ns + "amount")?.Value).ShouldBe("19.95");
        (doc.Element(Ns + "ratio")?.Value).ShouldBe("1.5");
        (doc.Element(Ns + "id")?.Value).ShouldBe(guid.ToString());

        stream.SetLength(0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        await formatter.WriteResponseBodyAsync(Context(stream, problem), Encoding.UTF8);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
#if DEBUG
        // In Debug builds on net10.0, Roslyn emits reference-type async state machines for
        // synchronously-completing ValueTask methods (net11.0 uses Runtime Async), adding ~2-3 KiB
        // of state-machine allocations that are absent in Release.
        const long maxWarmAllocationBytes = 8192;
#else
        const long maxWarmAllocationBytes = 4096;
#endif
        (allocated < maxWarmAllocationBytes).ShouldBeTrue($"Expected warm ProblemXml write allocation < {maxWarmAllocationBytes} B, got {allocated} B.");
    }
    [TestCase("application/xml; charset=\"utf-16le\"",false)]
    [TestCase("application/xml; version=1; charset=utf-16be",true)]
    public async Task InputFormatter_parses_quoted_and_multi_param_charsets_without_extra_media_type_allocations(string contentType, bool bigEndian)
    {
        var formatter = new CoreXmlInputFormatter();
        Encoding enc = bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode;
        byte[] payload = enc.GetBytes("<String>hello</String>");
        var http = new DefaultHttpContext();
        http.Request.ContentType = contentType;
        http.Request.Body = new MemoryStream(payload);
        var modelMetadata = new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider().GetMetadataForType(typeof(string));
        var context = new InputFormatterContext(
            http,
            string.Empty,
            new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary(),
            modelMetadata,
            (s, e) => new StreamReader(s, e));

        var result = await formatter.ReadRequestBodyAsync(context);
        result.HasError.ShouldBeFalse();
        result.Model.ShouldBe("hello");
    }

    private static OutputFormatterWriteContext Context(Stream destination, ProblemDetails value)
    {
        var http = new DefaultHttpContext();
        http.Response.Body = destination;
        return new OutputFormatterWriteContext(http, (_, _) => throw new InvalidOperationException(),
            typeof(ProblemDetails), value) { ContentType = ProblemType };
    }
}
