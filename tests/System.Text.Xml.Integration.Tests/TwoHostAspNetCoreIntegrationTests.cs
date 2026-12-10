using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

/// <summary>
/// Two-application in-process Kestrel integration tests (<c>AllowSynchronousIO = false</c>)
/// verifying XML serialization and deserialization across real loopback TCP/HTTP boundaries:
/// Client -&gt; Gateway App A (ASP.NET Core) -&gt; Backend App B (ASP.NET Core) -&gt; Gateway App A -&gt; Client.
/// </summary>
public sealed class TwoHostAspNetCoreIntegrationTests
{
    [Theory]
    [InlineData(false, false, 5)]     // Gateway: Reflection -> Backend: Reflection (small)
    [InlineData(true, true, 5)]       // Gateway: Source-Gen -> Backend: Source-Gen (small)
    [InlineData(true, false, 150)]    // Gateway: Source-Gen -> Backend: Reflection (mixed mode, medium)
    [InlineData(false, true, 7500)]   // Gateway: Reflection -> Backend: Source-Gen (>1 MiB streaming PipeReader/PipeWriter)
    public async Task Two_aspnetcore_apps_pipe_xml_back_and_forth_over_real_kestrel_http(
        bool gatewaySourceGen, bool backendSourceGen, int lineCount)
    {
        await using WebApplication backendApp = await StartBackendAppAsync(backendSourceGen);
        string backendBaseUrl = GetBaseUrl(backendApp);

        await using WebApplication gatewayApp = await StartGatewayAppAsync(gatewaySourceGen, backendBaseUrl);
        string gatewayBaseUrl = GetBaseUrl(gatewayApp);

        InvoiceDocument requestDoc = IntegrationFixtures.CreateInvoice(lineCount);
        byte[] requestXmlBytes = Serializer.SerializeToUtf8Bytes(requestDoc);

        using var client = new HttpClient { BaseAddress = new Uri(gatewayBaseUrl), Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/gateway/process")
        {
            Content = new ByteArrayContent(requestXmlBytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);

        byte[] responseBytes = await response.Content.ReadAsByteArrayAsync();
        InvoiceDocument? roundTripped = Serializer.Deserialize<InvoiceDocument>(responseBytes.AsSpan());

        // Compute the expected DTO after Gateway (v1 -> v2, tag "gateway-in") -> Backend (v2 -> v3, Approved, tag "backend-ok") -> Gateway (v3 -> v4, tag "gateway-out")
        InvoiceDocument expected = IntegrationFixtures.CreateInvoice(lineCount);
        expected.Version = 4;
        expected.Status = InvoiceStatus.Approved;
        expected.Tags = [.. expected.Tags, "gateway-in", "backend-ok", "gateway-out"];
        expected.Metadata["hop1"] = "gateway";
        expected.Metadata["hop2"] = "backend";

        IntegrationFixtures.AssertInvoiceEqual(expected, roundTripped);

        // Also verify re-serializing the final DTO produces the exact XML bytes returned by Gateway App A
        Assert.Equal(Encoding.UTF8.GetString(responseBytes), Serializer.Serialize(expected));
    }

    private static async Task<WebApplication> StartBackendAppAsync(bool useSourceGen)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });

        IMvcBuilder mvc = builder.Services.AddControllers()
            .AddApplicationPart(typeof(BackendInvoiceController).Assembly);
        if (useSourceGen)
        {
            mvc.AddSystemTextXmlFormatters(IntegrationXmlContext.Default);
        }
        else
        {
            mvc.AddSystemTextXmlFormatters();
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static async Task<WebApplication> StartGatewayAppAsync(bool useSourceGen, string backendBaseUrl)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });

        builder.Services.AddSingleton(new BackendEndpoint(backendBaseUrl, useSourceGen));
        IMvcBuilder mvc = builder.Services.AddControllers()
            .AddApplicationPart(typeof(GatewayInvoiceController).Assembly);
        if (useSourceGen)
        {
            mvc.AddSystemTextXmlFormatters(IntegrationXmlContext.Default);
        }
        else
        {
            mvc.AddSystemTextXmlFormatters();
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static string GetBaseUrl(WebApplication app)
    {
        IServerAddressesFeature feature = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        return feature.Addresses.First();
    }
}

public sealed record BackendEndpoint(string BaseUrl, bool UseSourceGen);

[ApiController]
[Route("api/backend")]
public sealed class BackendInvoiceController : ControllerBase
{
    [HttpPost("approve")]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public ActionResult<InvoiceDocument> Approve([FromBody] InvoiceDocument invoice)
    {
        invoice.Version += 1;
        invoice.Status = InvoiceStatus.Approved;
        invoice.Tags = [.. invoice.Tags, "backend-ok"];
        invoice.Metadata["hop2"] = "backend";
        return Ok(invoice);
    }
}

[ApiController]
[Route("api/gateway")]
public sealed class GatewayInvoiceController(BackendEndpoint backend) : ControllerBase
{
    [HttpPost("process")]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public async Task<ActionResult<InvoiceDocument>> Process([FromBody] InvoiceDocument invoice, CancellationToken ct)
    {
        invoice.Version += 1;
        invoice.Tags = [.. invoice.Tags, "gateway-in"];
        invoice.Metadata["hop1"] = "gateway";

        byte[] outboundBytes = backend.UseSourceGen
            ? Serializer.SerializeToUtf8Bytes(invoice, IntegrationXmlContext.Default)
            : Serializer.SerializeToUtf8Bytes(invoice);

        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl), Timeout = TimeSpan.FromSeconds(60) };
        using var forward = new HttpRequestMessage(HttpMethod.Post, "/api/backend/approve")
        {
            Content = new ByteArrayContent(outboundBytes),
        };
        forward.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        forward.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        using HttpResponseMessage reply = await http.SendAsync(forward, ct);
        reply.EnsureSuccessStatusCode();

        await using Stream replyStream = await reply.Content.ReadAsStreamAsync(ct);
        InvoiceDocument? approved = backend.UseSourceGen
            ? await Serializer.DeserializeAsync<InvoiceDocument>(replyStream, IntegrationXmlContext.Default, ct)
            : await Serializer.DeserializeAsync<InvoiceDocument>(replyStream, options: null, ct);

        if (approved is null)
        {
            return Problem("Backend returned empty invoice.");
        }

        approved.Version += 1;
        approved.Tags = [.. approved.Tags, "gateway-out"];
        return Ok(approved);
    }
}
