using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using CoreXml.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.AspNetCore.Tests;

/// <summary>
/// Integration tests that run the formatters end-to-end through a real ASP.NET Core
/// MVC app hosted by <see cref="TestServer"/> and Kestrel.
/// </summary>
public class SystemTextXmlIntegrationTests : IDisposable
{
    private readonly TestServer _server;

    public SystemTextXmlIntegrationTests()
    {
        #pragma warning disable ASPDEPR004, ASPDEPR008
        _server = new TestServer(new WebHostBuilder()
            .UseStartup<TestStartup>())
        {
            AllowSynchronousIO = false
        };
        #pragma warning restore ASPDEPR004, ASPDEPR008
    }

    public void Dispose() { _server.Dispose(); GC.SuppressFinalize(this); }

    private sealed class TestStartup
    {
        public static void ConfigureServices(IServiceCollection services)
        {
            services.AddMvc().AddCoreXmlFormatters();
        }

        public static void Configure(IApplicationBuilder app)
        {
            app.Use(async (context, next) =>
            {
                var bodyControl = context.Features.Get<IHttpBodyControlFeature>();
                if (bodyControl is not null)
                {
                    bodyControl.AllowSynchronousIO = false;
                }
                await next();
            });
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        }
    }

    [Test]
    public async Task Input_ScalarBinding_StringsEcho()
    {
        var client = _server.CreateClient();
        var content = new StringContent("<String>hello</String>", Encoding.UTF8, "application/xml");
        var response = await client.PostAsync("test/echo", content);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync();
        body.ShouldBe("got:hello");
    }

    [Test]
    public async Task Input_IntBinding_StringsEcho()
    {
        var client = _server.CreateClient();
        var content = new StringContent("<Int32>7</Int32>", Encoding.UTF8, "application/xml");
        var response = await client.PostAsync("test/echo-int", content);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync();
        body.ShouldBe("got:7");
    }

    [Test]
    public async Task Input_ScalarBinding_Utf16Transcoding_AllowSynchronousIOFalse()
    {
        var client = _server.CreateClient();
        var content = new StringContent("<String>hello-utf16</String>", Encoding.Unicode, "application/xml");
        var response = await client.PostAsync("test/echo", content);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync();
        body.ShouldBe("got:hello-utf16");
    }

    [Test]
    public async Task Output_ObjectToXml_Utf8_AllowSynchronousIOFalse()
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/xml");
        var response = await client.GetAsync("test/out");
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync();
        (response.Content.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        body.ShouldContain("hello",Case.Sensitive);
        body.ShouldContain("true",Case.Sensitive);
        body.ShouldContain("42",Case.Sensitive);
    }

    [Test]
    public async Task Output_ObjectToXml_Utf16Transcoding_AllowSynchronousIOFalse()
    {
        var client = _server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "test/out");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        request.Headers.AcceptCharset.Add(new StringWithQualityHeaderValue("utf-16"));

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        (response.Content.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        (response.Content.Headers.ContentType?.CharSet).ShouldBe("utf-16");

        var bytes = await response.Content.ReadAsByteArrayAsync();
        var body = Encoding.Unicode.GetString(bytes);
        body.ShouldContain("hello",Case.Sensitive);
        body.ShouldContain("true",Case.Sensitive);
        body.ShouldContain("42",Case.Sensitive);
    }

    [Test]
    public async Task UnsupportedMediaType_IsRejected()
    {
        var client = _server.CreateClient();
        var content = new StringContent("raw", Encoding.UTF8, "application/octet-stream");
        var response = await client.PostAsync("test/echo", content);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
    }

    [Test]
    public async Task Input_ComplexObjectModel_RoundTripsThroughPipeReader()
    {
        var client = _server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "test/echo-model");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        request.Content = new StringContent("<EchoModel><Name>hello</Name><Enabled>true</Enabled><Count>9</Count></EchoModel>", Encoding.UTF8, "application/xml");

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        (response.Content.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        var xml = await response.Content.ReadAsStringAsync();
        xml.ShouldContain("<Name>hello</Name>",Case.Sensitive);
        xml.ShouldContain("<Enabled>true</Enabled>",Case.Sensitive);
        xml.ShouldContain("<Count>9</Count>",Case.Sensitive);
    }

    [Test]
    public async Task UnsupportedInputModelType_AbstractModel_IsDeclinedByCanReadType()
    {
        var client = _server.CreateClient();
        var content = new StringContent("<AbstractModel><Name>hello</Name></AbstractModel>", Encoding.UTF8, "application/xml");
        var response = await client.PostAsync("test/echo-abstract", content);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
    }

    [Test]
    public async Task Output_NestedObjectModel_SerializesAsXmlThroughPipeWriter()
    {
        var client = _server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "test/out-nested");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        var response = await client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        (response.Content.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        var xml = await response.Content.ReadAsStringAsync();
        xml.ShouldContain("<Child>",Case.Sensitive);
        xml.ShouldContain("<Name>nested</Name>",Case.Sensitive);
    }

    [Test]
    public async Task Kestrel_AllowSynchronousIOFalse_MultiMegabyteStreaming_RoundTripsThroughPipes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(TestController).Assembly)
            .AddCoreXmlFormatters();

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var items = Enumerable.Range(0, 12_000)
            .Select(i => new EchoModel { Name = $"item-{i:D6}-payload-data", Enabled = (i & 1) == 0, Count = i })
            .ToList();
        byte[] requestBytes = XmlSerializer.SerializeToUtf8Bytes(items);
        (requestBytes.Length > 1024 * 1024).ShouldBeTrue($"Expected >1 MiB payload, got {requestBytes.Length}");

        using var req = new HttpRequestMessage(HttpMethod.Post, "test/echo-list");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        req.Content = new ByteArrayContent(requestBytes);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");

        using var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        (resp.Content.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        byte[] responseBytes = await resp.Content.ReadAsByteArrayAsync();
        var echoed = XmlSerializer.Deserialize<System.Collections.Generic.List<EchoModel>>(responseBytes);
        echoed.ShouldNotBeNull();
        echoed.Count.ShouldBe(items.Count);
        echoed[0].Name.ShouldBe(items[0].Name);
        echoed[^1].Count.ShouldBe(items[^1].Count);
    }

    [Test]
    public async Task MalformedXml_ReturnsBadRequest_WithoutLeakingInternalDetails()
    {
        var client = _server.CreateClient();
        var content = new StringContent("<String>hello", Encoding.UTF8, "application/xml");
        var response = await client.PostAsync("test/echo", content);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("XmlProcessingException",Case.Insensitive);
        body.ShouldNotContain("StackTrace",Case.Insensitive);
        body.ShouldNotContain("CoreXml.Internal",Case.Insensitive);
    }

    [Test]
    public async Task Kestrel_AllowSynchronousIOFalse_Utf8AndUtf16RoundTrip()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddMvc().AddApplicationPart(typeof(TestController).Assembly).AddCoreXmlFormatters();

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        var address = app.Urls.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        // UTF-8 input
        var utf8Resp = await client.PostAsync("test/echo", new StringContent("<String>kestrel-utf8</String>", Encoding.UTF8, "application/xml"));
        utf8Resp.EnsureSuccessStatusCode();
        (await utf8Resp.Content.ReadAsStringAsync()).ShouldBe("got:kestrel-utf8");

        // UTF-16 input (Encoding.CreateTranscodingStream)
        var utf16Resp = await client.PostAsync("test/echo", new StringContent("<String>kestrel-utf16</String>", Encoding.Unicode, "application/xml"));
        utf16Resp.EnsureSuccessStatusCode();
        (await utf16Resp.Content.ReadAsStringAsync()).ShouldBe("got:kestrel-utf16");

        // UTF-16 output (Encoding.CreateTranscodingStream)
        using var outReq = new HttpRequestMessage(HttpMethod.Get, "test/out");
        outReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        outReq.Headers.AcceptCharset.Add(new StringWithQualityHeaderValue("utf-16"));
        var outResp = await client.SendAsync(outReq);
        outResp.EnsureSuccessStatusCode();
        (outResp.Content.Headers.ContentType?.CharSet).ShouldBe("utf-16");
        var outXml = Encoding.Unicode.GetString(await outResp.Content.ReadAsByteArrayAsync());
        outXml.ShouldContain("hello",Case.Sensitive);
        outXml.ShouldContain("42",Case.Sensitive);
    }

    [Test]
    public async Task ContextConfiguredFormatters_ServeRegisteredAndDeclineUnregistered()
    {
        #pragma warning disable ASPDEPR004, ASPDEPR008
        using var server = new TestServer(new WebHostBuilder().ConfigureServices(services =>
        {
            services.AddMvc(mvc => mvc.ReturnHttpNotAcceptable = true)
                .AddCoreXmlFormatters(TestAspNetCoreXmlContext.Default);
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        }))
        {
            AllowSynchronousIO = false
        };
        #pragma warning restore ASPDEPR004, ASPDEPR008

        var client = server.CreateClient();

        using var okReq = new HttpRequestMessage(HttpMethod.Get, "test/out-generated");
        okReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        var okResp = await client.SendAsync(okReq);
        okResp.EnsureSuccessStatusCode();
        var okXml = await okResp.Content.ReadAsStringAsync();
        okXml.ShouldContain("gen-title",Case.Sensitive);

        using var rejectedReq = new HttpRequestMessage(HttpMethod.Get, "test/out");
        rejectedReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        var rejectedResp = await client.SendAsync(rejectedReq);
        rejectedResp.StatusCode.ShouldBe(HttpStatusCode.NotAcceptable);
    }

    [Test]
    public async Task MalformedXml_WithAcceptApplicationXml_ReturnsBadRequestNotInternalServerError()
    {
        var client = _server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "test/echo");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        request.Content = new StringContent("<String>hello", Encoding.UTF8, "application/xml");

        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("XmlProcessingException",Case.Insensitive);
        body.ShouldNotContain("NotSupportedException",Case.Insensitive);
    }

    [Test]
    public async Task Kestrel_AllowSynchronousIOFalse_LargeUtf16Payload_RoundTrips()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(TestController).Assembly)
            .AddCoreXmlFormatters(TestAspNetCoreXmlContext.Default);

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        var address = app.Urls.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        string large = new('x', 16_384);
        var inResp = await client.PostAsync("test/echo", new StringContent($"<String>{large}</String>", Encoding.Unicode, "application/xml"));
        inResp.EnsureSuccessStatusCode();
        (await inResp.Content.ReadAsStringAsync()).ShouldBe($"got:{large}");

        using var outReq = new HttpRequestMessage(HttpMethod.Get, "test/out-generated");
        outReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        outReq.Headers.AcceptCharset.Add(new StringWithQualityHeaderValue("utf-16"));
        var outResp = await client.SendAsync(outReq);
        outResp.EnsureSuccessStatusCode();
        var outXml = Encoding.Unicode.GetString(await outResp.Content.ReadAsByteArrayAsync());
        outXml.ShouldContain("gen-title",Case.Sensitive);
    }
}

/// <summary>A public MVC controller so the framework discovers and routes it.</summary>
[ApiController]
[Route("test")]
public class TestController : ControllerBase
{
    [HttpPost("echo")]
    public IActionResult Echo([FromBody] string name)
    {
        return Content($"got:{name}", "text/plain");
    }

    [HttpPost("echo-int")]
    public IActionResult EchoInt([FromBody] int count)
    {
        return Content($"got:{count}", "text/plain");
    }

    [HttpPost("echo-model")]
    public IActionResult EchoModelAction([FromBody] EchoModel model)
    {
        return Ok(model);
    }

    [HttpPost("echo-abstract")]
    public IActionResult EchoAbstractAction([FromBody] AbstractModel model)
    {
        return Ok(model);
    }

    [HttpPost("echo-list")]
    public IActionResult EchoListAction([FromBody] System.Collections.Generic.List<EchoModel> models)
    {
        return Ok(models);
    }

    [HttpGet("out")]
    public IActionResult Out()
    {
        return Ok(new EchoModel { Name = "hello", Enabled = true, Count = 42 });
    }

    [HttpGet("out-nested")]
    public IActionResult OutNested()
    {
        return Ok(new NestedModel { Child = new EchoModel { Name = "nested", Enabled = true, Count = 1 } });
    }

    [HttpGet("out-generated")]
    public IActionResult OutGenerated()
    {
        return Ok(new GeneratedFlatModel { Title = "gen-title", Flag = true, Code = 7 });
    }
}
