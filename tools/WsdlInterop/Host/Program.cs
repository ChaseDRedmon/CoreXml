using System.Globalization;
using System.Net;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Literal;

if (args is not [string mode, string folder] || mode is not ("stock" or "reflection" or "generated"))
    throw new ArgumentException("Supply stock, reflection or generated and a new capture directory.");
if (Directory.Exists(folder)) throw new IOException("Capture directory exists.");
Directory.CreateDirectory(folder);
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
builder.Services.AddServiceModelServices().AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
var app = builder.Build();
app.Services.GetRequiredService<ServiceMetadataBehavior>().HttpGetEnabled = true;

int requests = 0;
app.Use(async (context, next) =>
{
    if (!HttpMethods.IsPost(context.Request.Method))
    {
        await next(context);
        return;
    }

    string path = Path.Combine(folder, Interlocked.Increment(ref requests).ToString("00", CultureInfo.InvariantCulture));
    context.Request.EnableBuffering();
    await using (var file = File.Create(path + ".in.xml"))
        await context.Request.Body.CopyToAsync(file);
    context.Request.Body.Position = 0;
    var target = context.Response.Body;
    await using var output = new MemoryStream();
    context.Response.Body = new RecordingStream(target, output);
    try
    {
        int before = DispatchService.Invocations;
        await next(context);
        await File.WriteAllTextAsync(path + ".txt",
            context.Request.Headers["SOAPAction"] + "\n" + context.Response.StatusCode + "\n" +
            (DispatchService.Invocations - before) + "\n");
        await File.WriteAllBytesAsync(path + ".out.xml", output.ToArray());
    }
    finally
    {
        context.Response.Body = target;
    }
});

((IApplicationBuilder)app).UseServiceModel(b =>
{
    b.AddService<DispatchService>();
    var binding = new BasicHttpBinding();
    if (string.Equals(mode, "stock", StringComparison.Ordinal)) b.AddServiceEndpoint<DispatchService, IStock>(binding, "/delivery");
    if (string.Equals(mode, "reflection", StringComparison.Ordinal)) b.AddServiceEndpoint<DispatchService, IReflection>(binding, "/delivery");
    if (string.Equals(mode, "generated", StringComparison.Ordinal)) b.AddServiceEndpoint<DispatchService, IGenerated>(binding, "/delivery");
});
await app.StartAsync();
Console.WriteLine(app.Urls.Single() + "/delivery");
await Console.In.ReadLineAsync();
await app.StopAsync();
