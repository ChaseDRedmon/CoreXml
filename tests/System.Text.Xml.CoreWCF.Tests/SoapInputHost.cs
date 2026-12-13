using System.Net;
using System.Net.Http.Headers;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace System.Text.Xml.CoreWCF.Tests;

public enum InputState { Yes, No }

[XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Disallow)]
public sealed class InputPayload
{
    public int Number { get; set; }
    public InputState State { get; set; }
    public byte[] Bytes { get; set; }
}

[XmlSerializable(typeof(InputPayload))]
[XmlSerializable(typeof(InputEnvelope))]
public partial class InputContractContext : XmlSerializerContext;

[XmlRoot("Item", Namespace = "urn:source")]
public sealed class InputEnvelope
{
    public string Text { get; set; }
}

[ServiceContract(Namespace = SoapInputHost.Namespace), XmlSerializerFormat]
public interface IInputContract
{
    [UseSystemTextXml]
    [OperationContract(Action = SoapInputHost.Namespace + "/Read")]
    int Read(int count, InputState state, Version revision, InputPayload payload);

    [UseSystemTextXml(typeof(InputContractContext))]
    [OperationContract(Action = SoapInputHost.Namespace + "/Generated")]
    int Generated(int count, InputState state, Version revision, InputPayload payload);
}

public sealed class InputService : IInputContract
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);

    public int Read(int count, InputState state, Version revision, InputPayload payload)
    {
        Interlocked.Increment(ref _calls);
        if (count == -1) throw new InvalidOperationException("Service failure");
        return count + payload.Number + payload.Bytes.Length;
    }

    public int Generated(int count, InputState state, Version revision, InputPayload payload) =>
        Read(count, state, revision, payload);
}

internal static class SoapInputHost
{
    internal const string Namespace = "urn:example:soap-quotas";
    internal const string Valid = "<count>2</count><state>Yes</state><revision>1.2</revision>" +
        "<payload><Number>3</Number><State>Yes</State><Bytes>AQIDBA==</Bytes></payload>";

    internal static string Envelope(int soap) => soap == 11
        ? "http://schemas.xmlsoap.org/soap/envelope/" : "http://www.w3.org/2003/05/soap-envelope";

    internal static WebApplication Create(int soap, InputService service)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(service);
        builder.Services.AddServiceModelServices();
        var app = builder.Build();
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var text = new TextMessageEncodingBindingElement(soap == 11 ? MessageVersion.Soap11 : MessageVersion.Soap12,
                Encoding.UTF8);
            text.ReaderQuotas.MaxDepth = 16;
            text.ReaderQuotas.MaxStringContentLength = 4096;
            text.ReaderQuotas.MaxArrayLength = 4;
            var binding = new CustomBinding(text, new HttpTransportBindingElement());
            services.AddService<InputService>();
            services.AddServiceEndpoint<InputService, IInputContract>(binding, "/input");
        });
        return app;
    }

    internal static HttpRequestMessage Request(int soap, string operation, string parts)
    {
        string action = $"\"{Namespace}/{operation}\"";
        string xml = $"""
            <s:Envelope xmlns:s="{Envelope(soap)}" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <s:Body><{operation} xmlns="{Namespace}">{parts}</{operation}></s:Body>
            </s:Envelope>
            """;
        var request = new HttpRequestMessage(HttpMethod.Post, "/input")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(xml))
        };
        var type = new MediaTypeHeaderValue(soap == 11 ? "text/xml" : "application/soap+xml") { CharSet = "utf-8" };
        if (soap == 11) request.Headers.Add("SOAPAction", action);
        else type.Parameters.Add(new NameValueHeaderValue("action", action));
        request.Content.Headers.ContentType = type;
        return request;
    }

    internal static void Check(int soap, string operation, HttpStatusCode status, byte[] bytes, bool? sender)
    {
        XNamespace env = Envelope(soap);
        XNamespace ns = Namespace;
        var root = XElement.Parse(Encoding.UTF8.GetString(bytes));
        var body = root.Element(env + "Body")!.Elements().Single();
        if (root.Name != env + "Envelope") throw new InvalidDataException("Incorrect envelope.");
        if (sender is null)
        {
            if (status != HttpStatusCode.OK || body.Name != ns + (operation + "Response") ||
                (int?)body.Element(ns + (operation + "Result")) != 9)
                throw new InvalidDataException(body.ToString());
            return;
        }

        if ((int)status < 400 || body.Name != env + "Fault") throw new InvalidDataException(body.ToString());
        var node = soap == 11 ? body.Element("faultcode")! : body.Element(env + "Code")!.Element(env + "Value")!;
        string value = node.Value.Trim();
        int split = value.IndexOf(':');
        XName code = split < 0 ? node.GetDefaultNamespace() + value :
            node.GetNamespaceOfPrefix(value[..split]) + value[(split + 1)..];
        if (sender.Value)
        {
            if (code != env + (soap == 11 ? "Client" : "Sender") ||
                body.Value.Contains("private-input", StringComparison.Ordinal))
                throw new InvalidDataException(body.ToString());
            if (soap == 12)
            {
                var sub = body.Element(env + "Code")!.Element(env + "Subcode")!.Element(env + "Value")!;
                if (!sub.Value.EndsWith(":DeserializationFailed", StringComparison.Ordinal))
                    throw new InvalidDataException(body.ToString());
            }
        }
        else if (code.LocalName is not ("Server" or "Receiver" or "InternalServiceFault"))
        {
            throw new InvalidDataException(body.ToString());
        }
    }
}
