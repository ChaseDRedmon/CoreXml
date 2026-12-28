using System.Net;
using CoreXml;
using CoreXml.AspNetCore;
using CoreXml.Http;
using CoreXml.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CoreXml.AspNetCore.Sample;

[XmlRoot("order", Namespace = "urn:corexml:samples:orders")]
public sealed class SampleOrder
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("customer", Namespace = "urn:corexml:samples:orders")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("line", Namespace = "urn:corexml:samples:orders", IsUnwrapped = true)]
    public List<SampleOrderLine> Lines { get; set; } = [];
}

public sealed class SampleOrderLine
{
    [XmlAttribute("sku")]
    public string Sku { get; set; } = string.Empty;

    [XmlElement("qty", Namespace = "urn:corexml:samples:orders")]
    public int Quantity { get; set; }
}

[XmlSerializable(typeof(SampleOrder))]
public sealed partial class OrderSampleContext : XmlSerializerContext;

[ApiController]
[Route("api/orders")]
public sealed class OrdersController : ControllerBase
{
    [HttpPost]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public ActionResult<SampleOrder> Echo([FromBody] SampleOrder order)
    {
        return Ok(new SampleOrder
        {
            Id = order.Id,
            Customer = order.Customer,
            Lines = order.Lines,
        });
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AllowSynchronousIO = false;
            kestrel.Listen(IPAddress.Loopback, 0);
        });

        builder.Services.AddControllers()
            .AddCoreXmlFormatters(OrderSampleContext.Default);

        await using WebApplication app = builder.Build();
        app.MapControllers();

        app.MapPost("/minimal/orders", async (HttpContext httpContext) =>
        {
            SampleOrder? incoming = await XmlSerializer.DeserializeAsync<SampleOrder>(
                httpContext.Request.BodyReader,
                OrderSampleContext.Default,
                httpContext.RequestAborted);
            if (incoming is null)
            {
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            httpContext.Response.ContentType = "application/xml; charset=utf-8";
            await XmlSerializer.SerializeAsync(
                httpContext.Response.BodyWriter,
                incoming,
                OrderSampleContext.Default,
                httpContext.RequestAborted);
        });

        await app.StartAsync();

        if (args.Contains("--serve", StringComparer.Ordinal))
        {
            string url = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            Console.WriteLine($"Serving MVC (/api/orders) and Minimal API (/minimal/orders) at {url}");
            await app.WaitForShutdownAsync();
            return 0;
        }

        string baseAddress = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using var http = new HttpClient { BaseAddress = new Uri(baseAddress), Timeout = TimeSpan.FromSeconds(15) };
        var requestOrder = new SampleOrder
        {
            Id = 1042,
            Customer = "Synthetic Buyer",
            Lines =
            [
                new SampleOrderLine { Sku = "TEA-01", Quantity = 2 },
                new SampleOrderLine { Sku = "CUP-09", Quantity = 4 },
            ],
        };

        foreach (string path in new[] { "/api/orders", "/minimal/orders" })
        {
            using HttpResponseMessage response = await http.PostAsXmlAsync(path, requestOrder, OrderSampleContext.Default);
            response.EnsureSuccessStatusCode();
            SampleOrder? echoed = await response.Content.ReadFromXmlAsync<SampleOrder>(OrderSampleContext.Default);
            if (echoed is null || echoed.Id != 1042 || echoed.Lines.Count != 2 || !string.Equals(echoed.Customer, "Synthetic Buyer", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Round-trip mismatch on {path}.");
            }
        }

        await app.StopAsync();
        Console.WriteLine("PASS CoreXml.AspNetCore.Sample");
        return 0;
    }
}
