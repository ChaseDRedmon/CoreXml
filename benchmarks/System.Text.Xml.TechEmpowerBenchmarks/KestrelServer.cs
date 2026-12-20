using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SystemTextXml.TechEmpowerBenchmarks;

[ApiController]
public sealed class TfbMvcController : ControllerBase
{
#pragma warning disable CA1822 // ASP.NET Core MVC discovers instance action methods only.
    [HttpGet("/mvc/hello")]
    public TfbCompactHelloMessage GetHello() => new() { Message = "Hello, World!" };

    [HttpGet("/mvc/camt053-10")]
    public Camt053Message GetCamt053Ten() => TfbFixtures.Camt053_10;
#pragma warning restore CA1822
}

internal static class KestrelServer
{
    private const string JsonContentType = "application/json";
    private const string XmlContentType = "application/xml";

    public static WebApplication Build(string? urls, int port, string mvcMode)
    {
        bool isMvc = !string.Equals(mvcMode, "none", StringComparison.OrdinalIgnoreCase);
        WebApplicationBuilder builder = isMvc
            ? WebApplication.CreateBuilder()
            : WebApplication.CreateSlimBuilder();

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            // Keep Server header enabled to satisfy TechEmpower HTTP header requirements.
            k.AddServerHeader = true;
            k.Limits.MaxConcurrentConnections = null;
            if (urls is not null)
            {
                return;
            }
            k.Listen(System.Net.IPAddress.Loopback, port);
        });

        if (urls is not null)
        {
            builder.WebHost.UseUrls(urls);
        }

        if (isMvc)
        {
            IMvcBuilder mvc = builder.Services.AddControllers(o =>
            {
                if (string.Equals(mvcMode, "stx-sourcegen", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mvcMode, "bcl-xml", StringComparison.OrdinalIgnoreCase))
                {
                    o.OutputFormatters.RemoveType<SystemTextJsonOutputFormatter>();
                }
            });

            if (string.Equals(mvcMode, "stj-sourcegen", StringComparison.OrdinalIgnoreCase))
            {
                mvc.AddJsonOptions(o => o.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, TfbJsonContext.Default));
            }
            else if (string.Equals(mvcMode, "stx-sourcegen", StringComparison.OrdinalIgnoreCase))
            {
                mvc.AddSystemTextXmlFormatters(TfbXmlContext.Default);
            }
            else if (string.Equals(mvcMode, "bcl-xml", StringComparison.OrdinalIgnoreCase))
            {
                mvc.AddXmlSerializerFormatters();
            }
            else
            {
                throw new ArgumentException($"Unsupported --mvc-mode '{mvcMode}'. Expected none, stj-sourcegen, stx-sourcegen, or bcl-xml.");
            }
        }

        WebApplication app = builder.Build();

        if (isMvc)
        {
            app.Use(static (ctx, next) =>
            {
                PathString path = ctx.Request.Path;
                if (path.Equals("/__metrics", StringComparison.Ordinal))
                {
                    return WriteMetricsAsync(ctx.Response);
                }
                if (path.Equals("/__gc", StringComparison.Ordinal))
                {
                    return RunGcAsync(ctx.Response);
                }
                return next(ctx);
            });
            app.MapControllers();
        }
        else
        {
            app.Use(static (ctx, next) => DispatchMiddleware(ctx, next));
        }

        return app;
    }

    public static int GetBoundPort(WebApplication app)
    {
        IServerAddressesFeature addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("IServerAddressesFeature missing.");
        string address = addresses.Addresses.First();
        return new Uri(address).Port;
    }

    private static Task DispatchMiddleware(HttpContext ctx, RequestDelegate next)
    {
        HttpResponse res = ctx.Response;
        string? path = ctx.Request.Path.Value;
        switch (path)
        {
            // TechEmpower JSON Serialization payload (27 B) vs compact XML (32 B) vs element-wrapped XML (51 B)
            case "/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbCompactHelloMessage);
                return Task.CompletedTask;

            case "/json-writer":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteJsonHello(res.BodyWriter, new TfbHelloStruct("Hello, World!"));
                return Task.CompletedTask;

            case "/json-reflection":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjReflection(res.BodyWriter, new TfbCompactHelloMessage { Message = "Hello, World!" });
                return Task.CompletedTask;

            case "/json-async":
                res.ContentType = JsonContentType;
                return System.Text.Json.JsonSerializer.SerializeAsync(
                    res.BodyWriter,
                    new TfbCompactHelloMessage { Message = "Hello, World!" },
                    TfbJsonContext.Default.TfbCompactHelloMessage,
                    ctx.RequestAborted);

            case "/xml-stx":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default);
                return Task.CompletedTask;

            case "/xml-stx-writer":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteXmlCompactHello(res.BodyWriter, new TfbHelloStruct("Hello, World!"));
                return Task.CompletedTask;

            case "/xml-stx-reflection":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbSerializers.StxOptions);
                return Task.CompletedTask;

            case "/xml-stx-async":
                res.ContentType = XmlContentType;
                return XmlSerializer.SerializeAsync(
                    res.BodyWriter,
                    new TfbCompactHelloMessage { Message = "Hello, World!" },
                    TfbXmlContext.Default,
                    ctx.RequestAborted);

            case "/xml-stx-elem":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, new TfbHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default);
                return Task.CompletedTask;

            case "/xml-bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclCompactHello, new TfbCompactHelloMessage { Message = "Hello, World!" });
                return Task.CompletedTask;

            case "/xml-dcs":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteDcs(res.BodyWriter, TfbSerializers.DcsHello, new TfbHelloMessage { Message = "Hello, World!" });
                return Task.CompletedTask;

            // Queries (20 rows)
            case "/queries/xml":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, TfbFixtures.Queries20, TfbXmlContext.Default);
                return res.CompleteAsync();

            case "/queries/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, TfbFixtures.Queries20, TfbJsonContext.Default.TfbWorldsResponse);
                return res.CompleteAsync();

            case "/queries/bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclWorlds, TfbFixtures.Queries20);
                return res.CompleteAsync();

            // Fortunes (13 canonical rows with escaping + Unicode)
            case "/fortunes/xml":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, TfbFixtures.Fortunes, TfbXmlContext.Default);
                return res.CompleteAsync();

            case "/fortunes/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, TfbFixtures.Fortunes, TfbJsonContext.Default.TfbFortunesResponse);
                return res.CompleteAsync();

            case "/fortunes/bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclFortunes, TfbFixtures.Fortunes);
                return res.CompleteAsync();

            // Heavy ISO 20022 financial messages
            case "/camt053/1/xml":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, TfbFixtures.Camt053_1, TfbXmlContext.Default);
                return res.CompleteAsync();

            case "/camt053/1/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, TfbFixtures.Camt053_1, TfbJsonContext.Default.Camt053Message);
                return res.CompleteAsync();

            case "/camt053/1/bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclCamt053, TfbFixtures.Camt053_1);
                return res.CompleteAsync();

            case "/camt053/10/xml":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, TfbFixtures.Camt053_10, TfbXmlContext.Default);
                return res.CompleteAsync();

            case "/camt053/10/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, TfbFixtures.Camt053_10, TfbJsonContext.Default.Camt053Message);
                return res.CompleteAsync();

            case "/camt053/10/bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclCamt053, TfbFixtures.Camt053_10);
                return res.CompleteAsync();

            case "/pain001/10/xml":
                res.ContentType = XmlContentType;
                XmlSerializer.Serialize(res.BodyWriter, TfbFixtures.Pain001_10, TfbXmlContext.Default);
                return res.CompleteAsync();

            case "/pain001/10/json":
                res.ContentType = JsonContentType;
                TfbSerializers.WriteStjSourceGen(res.BodyWriter, TfbFixtures.Pain001_10, TfbJsonContext.Default.Pain001Message);
                return res.CompleteAsync();

            case "/pain001/10/bcl":
                res.ContentType = XmlContentType;
                TfbSerializers.WriteBclXml(res.BodyWriter, TfbSerializers.BclPain001, TfbFixtures.Pain001_10);
                return res.CompleteAsync();

            case "/__metrics":
                return WriteMetricsAsync(res);

            case "/__gc":
                return RunGcAsync(res);

            default:
                return next(ctx);
        }
    }

    private static Task WriteMetricsAsync(HttpResponse res)
    {
        res.ContentType = "text/plain";
        long alloc = GC.GetTotalAllocatedBytes(precise: false);
        int g0 = GC.CollectionCount(0);
        int g1 = GC.CollectionCount(1);
        int g2 = GC.CollectionCount(2);
        long rss = Process.GetCurrentProcess().WorkingSet64;
        byte[] body = System.Text.Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{alloc},{g0},{g1},{g2},{rss}"));
        res.ContentLength = body.Length;
        return res.Body.WriteAsync(body).AsTask();
    }

    private static Task RunGcAsync(HttpResponse res)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        res.ContentType = "text/plain";
        byte[] body = "OK"u8.ToArray();
        res.ContentLength = body.Length;
        return res.Body.WriteAsync(body).AsTask();
    }
}
