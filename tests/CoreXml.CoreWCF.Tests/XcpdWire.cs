using System.Net;
using System.Net.Http.Headers;
using CoreXml.Serialization;
using System.Text;
using System.Xml.Linq;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

internal static class XcpdWire
{
    internal static readonly XNamespace Hl7 = "urn:hl7-org:v3";
    internal static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    internal static readonly XNamespace Wsa = "http://www.w3.org/2005/08/addressing";
    internal static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    internal static IWebHost Start(Action<IServiceBuilder, Binding> endpoints, Action<IServiceCollection> configure = null)
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddServiceModelServices();
                configure?.Invoke(services);
            })
            .Configure(app => app.UseServiceModel(builder => endpoints(builder, new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement()))))
            .Build();
        try
        {
            host.Start();
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    internal static HttpClient Client(IWebHost host) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
    })
    {
        BaseAddress = new Uri(host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single()),
        Timeout = TimeSpan.FromSeconds(20),
    };

    internal static async Task<XElement> PostAsync(HttpClient client, string route, string action, string reply,
        string capture, XElement body, string messageId, string relatesTo = null)
    {
        var destination = new Uri(client.BaseAddress, route);
        if (!client.BaseAddress.IsBaseOf(destination))
            throw new InvalidOperationException("Only the test host may receive a message.");
        var envelope = new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", Soap),
            new XAttribute(XNamespace.Xmlns + "a", Wsa),
            new XElement(Soap + "Header",
                new XElement(Wsa + "Action", new XAttribute(Soap + "mustUnderstand", "1"), action),
                new XElement(Wsa + "MessageID", messageId),
                new XElement(Wsa + "To", new XAttribute(Soap + "mustUnderstand", "1"), destination.AbsoluteUri),
                new XElement(Wsa + "ReplyTo", new XElement(Wsa + "Address", Wsa.NamespaceName + "/anonymous")),
                relatesTo is null ? null : new XElement(Wsa + "RelatesTo", relatesTo)),
            new XElement(Soap + "Body", body));
        byte[] bytes = Encoding.UTF8.GetBytes(envelope.ToString(SaveOptions.DisableFormatting));
        Capture(capture, "request", bytes);
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        using var response = await client.PostAsync(destination, content);
        byte[] result = await response.Content.ReadAsByteArrayAsync();
        Capture(capture, "reply", result);
        (response.StatusCode == HttpStatusCode.OK).ShouldBeTrue(Encoding.UTF8.GetString(result));
        response.Content.Headers.ContentType.MediaType.ShouldBe("application/soap+xml");
        XElement received = XElement.Load(new MemoryStream(result), LoadOptions.PreserveWhitespace);
        received.Name.ShouldBe(Soap + "Envelope");
        XElement header = received.Elements(Soap + "Header").ShouldHaveSingleItem();
        header.Elements(Wsa + "Action").ShouldHaveSingleItem().Value.ShouldBe(reply);
        header.Elements(Wsa + "RelatesTo").ShouldHaveSingleItem().Value.ShouldBe(messageId);
        return received.Elements(Soap + "Body").ShouldHaveSingleItem().Elements().ShouldHaveSingleItem();
    }

    internal static void Capture(string capture, string direction, byte[] bytes)
    {
        string root = Environment.GetEnvironmentVariable("STX_XCPD_WIRE_DIR");
        if (string.IsNullOrEmpty(root) || capture is null) return;
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        string folder = Directory.CreateDirectory(Path.Combine(root, config, Environment.Version.ToString())).FullName;
        using var file = File.Open(Path.Combine(folder, $"{capture}-{direction}.xml"), FileMode.CreateNew);
        file.Write(bytes);
    }

    private static readonly XmlSerializerOptions Reflection = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    internal static XElement Write<T>(T value, string mode)
    {
        using var buffer = new MemoryStream();
        if (mode is "stock")
        {
            using var writer = System.Xml.XmlWriter.Create(buffer, new System.Xml.XmlWriterSettings { Indent = false });
            new BclSerializer(typeof(T)).Serialize(writer, value);
        }
        else
        {
            buffer.Write(mode is "reflection" ? XmlSerializer.SerializeToUtf8Bytes(value, Reflection)
                : XmlSerializer.SerializeToUtf8Bytes(value, Healthcare.Contracts.Tefca.TefcaXmlContext.Default));
        }
        buffer.Position = 0;
        return XElement.Load(buffer, LoadOptions.PreserveWhitespace);
    }

    internal static T Read<T>(XElement xml, string mode)
    {
        if (mode is "stock")
        {
            using var reader = xml.CreateReader();
            return (T)new BclSerializer(typeof(T)).Deserialize(reader);
        }
        byte[] bytes = Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
        return mode is "reflection" ? XmlSerializer.Deserialize<T>(bytes, Reflection)
            : XmlSerializer.Deserialize<T>(bytes, Healthcare.Contracts.Tefca.TefcaXmlContext.Default);
    }
}
