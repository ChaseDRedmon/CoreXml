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

[System.Xml.Serialization.XmlRoot("Value", Namespace = SoapLayoutHost.Ns)]
[XmlRoot("Value", Namespace = SoapLayoutHost.Ns)]
public sealed class LayoutValue
{
    [System.Xml.Serialization.XmlElement("Name", Namespace = SoapLayoutHost.Ns)]
    [XmlElement("Name", Namespace = SoapLayoutHost.Ns)]
    public string Name { get; set; }
}

[XmlSerializable(typeof(LayoutValue))]
public sealed partial class SoapLayoutContext : XmlSerializerContext;

[MessageContract(IsWrapped = false)]
public sealed class LayoutDocument
{
    [MessageBodyMember(Name = "Value", Namespace = SoapLayoutHost.Ns)]
    public LayoutValue Value { get; set; }
}

[ServiceContract(Namespace = SoapLayoutHost.Ns), XmlSerializerFormat]
public interface IStockLayout
{
    [OperationContract(Action = SoapLayoutHost.Call, ReplyAction = SoapLayoutHost.Reply)]
    LayoutDocument Exchange(LayoutDocument input);
}

[ServiceContract(Namespace = SoapLayoutHost.Ns), XmlSerializerFormat]
public interface IReflectionLayout
{
    [UseSystemTextXml]
    [OperationContract(Action = SoapLayoutHost.Call, ReplyAction = SoapLayoutHost.Reply)]
    LayoutDocument Exchange(LayoutDocument input);
}

[ServiceContract(Namespace = SoapLayoutHost.Ns), XmlSerializerFormat]
public interface IGeneratedLayout
{
    [UseSystemTextXml(typeof(SoapLayoutContext))]
    [OperationContract(Action = SoapLayoutHost.Call, ReplyAction = SoapLayoutHost.Reply)]
    LayoutDocument Exchange(LayoutDocument input);
}

public sealed class LayoutService : IStockLayout, IReflectionLayout, IGeneratedLayout
{
    public LayoutDocument Exchange(LayoutDocument input) =>
        new() { Value = new LayoutValue { Name = "Hello " + input.Value.Name } };
}

internal static class SoapLayoutHost
{
    internal const string Ns = "urn:example:soap-layout";
    internal const string Call = Ns + ":request";
    internal const string Reply = Ns + ":response";
    internal const string Name = "René 東京 🩺";
    internal static readonly string[] Modes = ["stock", "reflection", "generated"];

    internal static MessageVersion Version(int soap, int addressing) => (soap, addressing) switch
    {
        (11, 0) => MessageVersion.Soap11,
        (11, 10) => MessageVersion.Soap11WSAddressing10,
        (11, 2004) => MessageVersion.Soap11WSAddressingAugust2004,
        (12, 0) => MessageVersion.Soap12,
        (12, 10) => MessageVersion.Soap12WSAddressing10,
        (12, 2004) => MessageVersion.Soap12WSAddressingAugust2004,
        _ => throw new ArgumentOutOfRangeException(nameof(soap))
    };

    internal static Encoding Codec(int codePage) => codePage switch
    {
        65001 => Encoding.UTF8,
        1200 => Encoding.Unicode,
        1201 => Encoding.BigEndianUnicode,
        _ => throw new ArgumentOutOfRangeException(nameof(codePage))
    };

    private static string Charset(Encoding encoding) => encoding.CodePage == 1200 ? "utf-16LE" : encoding.WebName;

    internal static WebApplication Create(MessageVersion version, Encoding encoding)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddTransient<LayoutService>();
        builder.Services.AddServiceModelServices();
        var app = builder.Build();
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(new TextMessageEncodingBindingElement(version, encoding),
                new HttpTransportBindingElement());
            services.AddService<LayoutService>();
            services.AddServiceEndpoint<LayoutService, IStockLayout>(binding, "/stock");
            services.AddServiceEndpoint<LayoutService, IReflectionLayout>(binding, "/reflection");
            services.AddServiceEndpoint<LayoutService, IGeneratedLayout>(binding, "/generated");
        });
        return app;
    }

    internal static HttpRequestMessage Request(Uri endpoint, MessageVersion version, Encoding encoding, out string id)
    {
        bool addressed = !Equals(version.Addressing, AddressingVersion.None);
        bool soap11 = Equals(version.Envelope, EnvelopeVersion.Soap11);
        string envelope = soap11 ? "http://schemas.xmlsoap.org/soap/envelope/" : "http://www.w3.org/2003/05/soap-envelope";
        id = addressed ? "urn:uuid:" + Guid.NewGuid().ToString("D") : "";
        string headers = addressed ? $"""
            <s:Header xmlns:a="{version.Addressing.Namespace}">
              <a:Action s:mustUnderstand="1">{Call}</a:Action>
              <a:To s:mustUnderstand="1">{endpoint.AbsoluteUri}</a:To>
              <a:MessageID>{id}</a:MessageID>
              <a:ReplyTo><a:Address>{version.Addressing.AnonymousUri.AbsoluteUri}</a:Address></a:ReplyTo>
            </s:Header>
            """ : "";
        string xml = $"""
            <s:Envelope xmlns:s="{envelope}">{headers}
              <s:Body><Value xmlns="{Ns}"><Name>{Name}</Name></Value></s:Body>
            </s:Envelope>
            """;
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(encoding.GetBytes(xml))
        };
        var media = new MediaTypeHeaderValue(soap11 ? "text/xml" : "application/soap+xml") { CharSet = Charset(encoding) };
        if (soap11)
            request.Headers.Add("SOAPAction", $"\"{Call}\"");
        else
            media.Parameters.Add(new NameValueHeaderValue("action", $"\"{Call}\""));
        request.Content.Headers.ContentType = media;
        return request;
    }

    internal static void Verify(HttpResponseMessage response, byte[] body, MessageVersion version, Encoding encoding, string id)
    {
        bool soap11 = Equals(version.Envelope, EnvelopeVersion.Soap11);
        var media = response.Content.Headers.ContentType;
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(media?.MediaType, soap11 ? "text/xml" : "application/soap+xml", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(media?.CharSet, Charset(encoding), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unexpected HTTP status or media type {(int)response.StatusCode} {media}. {encoding.GetString(body)}");

        // Parse the actual response bytes and require a non-ASCII round trip.
        using var stream = new MemoryStream(body, writable: false);
        XElement root = XElement.Load(stream);
        XNamespace env = soap11 ? "http://schemas.xmlsoap.org/soap/envelope/" : "http://www.w3.org/2003/05/soap-envelope";
        XNamespace ns = Ns;
        XElement value = root.Element(env + "Body")?.Elements().Single();
        if (root.Name != env + "Envelope" || value?.Name != ns + "Value" ||
            !string.Equals(value.Element(ns + "Name")?.Value, "Hello " + Name, StringComparison.Ordinal) ||
            body.AsSpan().IndexOf(encoding.GetBytes("Envelope")) < 0)
            throw new InvalidDataException("Invalid SOAP body, encoding or namespace.");

        XElement header = root.Element(env + "Header");
        if (Equals(version.Addressing, AddressingVersion.None))
        {
            if (header?.HasElements == true) throw new InvalidDataException("Unexpected WS-Addressing headers.");
        }
        else
        {
            XNamespace address = version.Addressing.Namespace;
            if (!string.Equals(header?.Elements(address + "Action").Single().Value, Reply, StringComparison.Ordinal) ||
                !string.Equals(header?.Elements(address + "RelatesTo").Single().Value, id, StringComparison.Ordinal))
                throw new InvalidDataException("Missing or incorrect reply action or correlation.");
        }
    }
}
