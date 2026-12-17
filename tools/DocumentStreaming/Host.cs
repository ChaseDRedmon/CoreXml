using System.Net;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using CoreWCF;
using CoreWCF.Configuration;

namespace DocumentStreaming;

[ServiceContract(Name = "Transfer", Namespace = Names.Service), XmlSerializerFormat]
public interface IStock
{
    [OperationContract(Action = Names.Upload, ReplyAction = Names.Upload + "Response")]
    Task<string> Upload(Stream content);

    [OperationContract(Action = Names.Download, ReplyAction = Names.Download + "Response")]
    Stream Download();
}

[ServiceContract(Name = "Transfer", Namespace = Names.Service), XmlSerializerFormat]
public interface IReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = Names.Upload, ReplyAction = Names.Upload + "Response")]
    Task<string> Upload(Stream content);

    [UseSystemTextXml]
    [OperationContract(Action = Names.Download, ReplyAction = Names.Download + "Response")]
    Stream Download();
}

[ServiceContract(Name = "Transfer", Namespace = Names.Service), XmlSerializerFormat]
public interface IGenerated
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = Names.Upload, ReplyAction = Names.Upload + "Response")]
    Task<string> Upload(Stream content);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = Names.Download, ReplyAction = Names.Download + "Response")]
    Stream Download();
}

public sealed class Service : IStock, IReflection, IGenerated
{
    private readonly Trial _trial;

    internal Service(Trial trial) => _trial = trial;

    private void Enter(string action)
    {
        ++_trial.ServiceCalls;
        var endpoint = OperationContext.Current.EndpointDispatcher;
        _trial.Formatter = endpoint.DispatchRuntime.Operations.Single(o => string.Equals(o.Action, action, StringComparison.Ordinal))
            .Formatter.GetType().FullName;
    }

    public async Task<string> Upload(Stream content)
    {
        Enter(Names.Upload);
        try { return await _trial.ReadAsync(content); }
        catch (Exception e)
        {
            _trial.Record(e);
            throw;
        }
    }

    public Stream Download()
    {
        Enter(Names.Download);
        return _trial.Source = new PatternSource(_trial);
    }
}

internal static class Names
{
    internal const string Service = "urn:example:document-stream";
    internal const string Upload = Service + "/Upload";
    internal const string Download = Service + "/Download";
}

internal static class Host
{
    internal static async Task<WebApplication> StartAsync(Trial trial)
    {
        Case spec = trial.Spec;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            // CoreWCF 1.9.2 reads the streamed envelope synchronously. Limit this
            // opt-in to the single-transfer test host on loopback.
            k.AllowSynchronousIO = true;
            k.Limits.MaxRequestBodySize = Case.Limit;
        });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new Service(trial));
        builder.Services.AddServiceModelServices();
        var app = builder.Build();
        Observe(app, trial);
        var binding = new BasicHttpBinding
        {
            TransferMode = TransferMode.Streamed,
            MaxBufferSize = Case.Buffer,
            MaxReceivedMessageSize = spec.ReceiveLimit(server: true),
            MessageEncoding = string.Equals(spec.Shape, "mtom", StringComparison.Ordinal) ? WSMessageEncoding.Mtom : WSMessageEncoding.Text,
        };
        trial.TransferMode = binding.TransferMode.ToString();
        trial.Encoder = binding.MessageEncoding.ToString();
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            services.AddService<Service>();
            switch (spec.Mode)
            {
                case "stock": services.AddServiceEndpoint<Service, IStock>(binding, "/transfer"); break;
                case "reflection": services.AddServiceEndpoint<Service, IReflection>(binding, "/transfer"); break;
                case "generated": services.AddServiceEndpoint<Service, IGenerated>(binding, "/transfer"); break;
                default: throw new ArgumentException("Unknown formatter.");
            }
        });
        await app.StartAsync();
        return app;
    }

    internal static void Observe(WebApplication app, Trial trial)
    {
        app.Use(async (http, next) =>
        {
            bool measured = trial.Measuring;
            using var signal = http.RequestAborted.Register(() =>
            {
                if (measured) trial.Signals[Slot.RequestAborted] = 1;
            });
            try
            {
                if (measured && string.Equals(trial.Spec.Experiment, "wire", StringComparison.Ordinal))
                    await WireTap.CaptureAsync(trial.Spec, http, next);
                else await next(http);
            }
            finally
            {
                if (measured)
                {
                    trial.StatusCode = http.Response.StatusCode;
                    trial.Signals[Slot.ServerDone] = 1;
                }
                else trial.Signals[Slot.WarmServerDone] = 1;
            }
        });
    }
}
