#nullable enable
using System.Net;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CoreXml.Mtom;
using CoreXml.Serialization;
using global::CoreWCF.Channels;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests
{

[Flags]
[DataContract(Name = "ParityFlags", Namespace = "urn:corewcf:parity:dc")]
public enum ParityDcFlags
{
    [EnumMember(Value = "none")]
    None = 0,
    [EnumMember(Value = "read")]
    Read = 1,
    [EnumMember(Value = "write")]
    Write = 2,
    [EnumMember(Value = "audit")]
    Audit = 4,
}

[DataContract(Namespace = "urn:corewcf:parity:dc")]
[KnownType(typeof(ParityDerivedPayload))]
public class ParityBasePayload
{
    [DataMember(Order = 0, IsRequired = true)]
    public string Kind { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:corewcf:parity:dc:ext")]
public sealed class ParityDerivedPayload : ParityBasePayload
{
    [DataMember(Order = 0, EmitDefaultValue = false)]
    public string? Note { get; set; }

    [DataMember(Order = 1)]
    public decimal Amount { get; set; }
}

[DataContract(Namespace = "urn:corewcf:parity:dc")]
public sealed class ParityDcEnvelope
{
    [DataMember(Order = 0, IsRequired = true)]
    public Guid CorrelationId { get; set; }

    [DataMember(Order = 1)]
    public DateTimeOffset OccurredAt { get; set; }

    [DataMember(Order = 2)]
    public TimeSpan Elapsed { get; set; }

    [DataMember(Order = 3)]
    public ParityDcFlags Permissions { get; set; }

    [DataMember(Order = 4)]
    public byte[]? Digest { get; set; }

    [DataMember(Order = 5)]
    public List<int?>? Scores { get; set; }

    [DataMember(Order = 6)]
    public Dictionary<string, decimal>? Totals { get; set; }

    [DataMember(Order = 7)]
    public ParityBasePayload? Payload { get; set; }

    [DataMember(Order = 8, EmitDefaultValue = false)]
    public int OptionalCount { get; set; }
}

[DataContract(Namespace = "urn:corewcf:parity:fault")]
public sealed class ParityFaultDetail
{
    [DataMember(Order = 0)]
    public string Code { get; set; } = string.Empty;

    [DataMember(Order = 1)]
    public string Message { get; set; } = string.Empty;
}

public enum ParityChoiceKind
{
    TextChoice,
    NumericChoice,
}

[System.Xml.Serialization.XmlRoot("ParityXmlDoc", Namespace = "urn:corewcf:parity:xml")]
[XmlRoot("ParityXmlDoc", Namespace = "urn:corewcf:parity:xml")]
public sealed class ParityXmlDoc
{
    [System.Xml.Serialization.XmlAttribute("version")]
    [XmlAttribute("version")]
    public string Version { get; set; } = "1.0";

    [System.Xml.Serialization.XmlElement("Item", Namespace = "urn:corewcf:parity:xml")]
    [XmlElement("Item", Namespace = "urn:corewcf:parity:xml", IsUnwrapped = true)]
    public List<string>? Items { get; set; }

    [System.Xml.Serialization.XmlElement("NullableValue", Namespace = "urn:corewcf:parity:xml", IsNullable = true)]
    [XmlElement("NullableValue", Namespace = "urn:corewcf:parity:xml")]
    public int? NullableValue { get; set; }

    [System.Xml.Serialization.XmlElement("TextChoice", typeof(string), Namespace = "urn:corewcf:parity:xml")]
    [System.Xml.Serialization.XmlElement("NumericChoice", typeof(int), Namespace = "urn:corewcf:parity:xml")]
    [System.Xml.Serialization.XmlChoiceIdentifier(nameof(ChoiceKind))]
    public object? Choice { get; set; }

    [System.Xml.Serialization.XmlIgnore]
    [XmlIgnore]
    public ParityChoiceKind ChoiceKind { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(ParityDcEnvelope))]
[XmlSerializable(typeof(ParityFaultDetail))]
public partial class ParityDcContext : XmlSerializerContext;

[XmlSerializable(typeof(ParityXmlDoc))]
public partial class ParityXmlContext : XmlSerializerContext;

namespace DropInServer
{
    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:svc")]
    public interface INativeDcService
    {
        [global::CoreWCF.OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);

        [global::CoreWCF.OperationContract]
        [global::CoreWCF.FaultContract(typeof(ParityFaultDetail), Action = "urn:corewcf:parity:fault/Detail", Name = "ParityFaultDetail", Namespace = "urn:corewcf:parity:fault")]
        string ThrowDcFault(string code);
    }

    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:svc")]
    public interface ICoreXmlReflDcService
    {
        [UseCoreXml]
        [global::CoreWCF.OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);

        [UseCoreXml(FormatFaults = true)]
        [global::CoreWCF.OperationContract]
        [global::CoreWCF.FaultContract(typeof(ParityFaultDetail), Action = "urn:corewcf:parity:fault/Detail", Name = "ParityFaultDetail", Namespace = "urn:corewcf:parity:fault")]
        string ThrowDcFault(string code);
    }

    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:svc")]
    public interface ICoreXmlGenDcService
    {
        [UseCoreXml(typeof(ParityDcContext))]
        [global::CoreWCF.OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);

        [UseCoreXml(typeof(ParityDcContext), FormatFaults = true)]
        [global::CoreWCF.OperationContract]
        [global::CoreWCF.FaultContract(typeof(ParityFaultDetail), Action = "urn:corewcf:parity:fault/Detail", Name = "ParityFaultDetail", Namespace = "urn:corewcf:parity:fault")]
        string ThrowDcFault(string code);
    }

    public sealed class ParityDcService : INativeDcService, ICoreXmlReflDcService, ICoreXmlGenDcService
    {
        public ParityDcEnvelope EchoDc(ParityDcEnvelope env) => env;

        public string ThrowDcFault(string code) =>
            throw new global::CoreWCF.FaultException<ParityFaultDetail>(
                new ParityFaultDetail { Code = code, Message = "Synthetic parity fault." },
                new global::CoreWCF.FaultReason("Parity fault reason."),
                global::CoreWCF.FaultCode.CreateSenderFaultCode("InvalidInput", "urn:corewcf:parity:fault"),
                "urn:corewcf:parity:fault/Detail");
    }

    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:xmlsvc")]
    [global::CoreWCF.XmlSerializerFormat]
    public interface INativeXmlService
    {
        [global::CoreWCF.OperationContract]
        ParityXmlDoc EchoXml(ParityXmlDoc doc);
    }

    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:xmlsvc")]
    [global::CoreWCF.XmlSerializerFormat]
    public interface ICoreXmlReflXmlService
    {
        [UseCoreXml]
        [global::CoreWCF.OperationContract]
        ParityXmlDoc EchoXml(ParityXmlDoc doc);
    }

    [global::CoreWCF.ServiceContract(Namespace = "urn:corewcf:parity:xmlsvc")]
    [global::CoreWCF.XmlSerializerFormat]
    public interface ICoreXmlGenXmlService
    {
        [UseCoreXml(typeof(ParityXmlContext))]
        [global::CoreWCF.OperationContract]
        ParityXmlDoc EchoXml(ParityXmlDoc doc);
    }

    public sealed class ParityXmlService : INativeXmlService, ICoreXmlReflXmlService, ICoreXmlGenXmlService
    {
        public ParityXmlDoc EchoXml(ParityXmlDoc doc) => doc;
    }
}

namespace DropInClient
{
    [ServiceContract(Namespace = "urn:corewcf:parity:svc", Name = "INativeDcService")]
    public interface INativeDcClient
    {
        [OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);
    }

    [ServiceContract(Namespace = "urn:corewcf:parity:svc", Name = "ICoreXmlReflDcService")]
    public interface ICoreXmlReflDcClient
    {
        [OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);
    }

    [ServiceContract(Namespace = "urn:corewcf:parity:svc", Name = "ICoreXmlGenDcService")]
    public interface ICoreXmlGenDcClient
    {
        [OperationContract]
        ParityDcEnvelope EchoDc(ParityDcEnvelope env);
    }
}

public sealed class CoreWcfDropInParityTests
{
    private static readonly XNamespace Soap11 = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Soap12 = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Wsa10 = "http://www.w3.org/2005/08/addressing";

    [TestCase(11)]
    [TestCase(12)]
    public void DataContract_Soap11And12_DropInParity_AgainstStockCoreWcf(int soapVersion)
    {
        using IWebHost host = StartHost();
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single();

        System.ServiceModel.Channels.Binding binding = soapVersion == 11
            ? new BasicHttpBinding()
            : new WSHttpBinding(SecurityMode.None);
        string suffix = soapVersion == 11 ? "11" : "12";

        ParityDcEnvelope input = new()
        {
            CorrelationId = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"),
            OccurredAt = new DateTimeOffset(2026, 9, 1, 14, 22, 33, TimeSpan.FromHours(-4)),
            Elapsed = new TimeSpan(1, 2, 3, 4, 500),
            Permissions = ParityDcFlags.Read | ParityDcFlags.Audit,
            Digest = [0xDE, 0xAD, 0xBE, 0xEF],
            Scores = [10, null, 42],
            Totals = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["sub"] = 12.50m, ["tax"] = 1.00m },
            Payload = new ParityDerivedPayload { Kind = "derived", Note = "parity-check", Amount = 99.90m },
            OptionalCount = 0,
        };

        ParityDcEnvelope native = CallDc<DropInClient.INativeDcClient>(binding, $"{baseUrl}/dc{suffix}/native", c => c.EchoDc(input));
        ParityDcEnvelope refl = CallDc<DropInClient.ICoreXmlReflDcClient>(binding, $"{baseUrl}/dc{suffix}/refl", c => c.EchoDc(input));
        ParityDcEnvelope gen = CallDc<DropInClient.ICoreXmlGenDcClient>(binding, $"{baseUrl}/dc{suffix}/gen", c => c.EchoDc(input));

        AssertDcEqual(native, refl);
        AssertDcEqual(native, gen);
    }

    [TestCase(11)]
    [TestCase(12)]
    public async Task TypedFault_Soap11And12_WireParity_AgainstStockCoreWcf(int soapVersion)
    {
        using IWebHost host = StartHost();
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(15) };

        string suffix = soapVersion == 11 ? "11" : "12";
        XElement nativeFault = await PostRawFaultAsync(http, $"/dc{suffix}/native", "INativeDcService", soapVersion, baseUrl);
        XElement reflFault = await PostRawFaultAsync(http, $"/dc{suffix}/refl", "ICoreXmlReflDcService", soapVersion, baseUrl);
        XElement genFault = await PostRawFaultAsync(http, $"/dc{suffix}/gen", "ICoreXmlGenDcService", soapVersion, baseUrl);

        foreach (XElement candidate in new[] { reflFault, genFault })
        {
            if (soapVersion == 11)
            {
                XElement nDetail = nativeFault.Element("detail")!.Elements().Single();
                XElement cDetail = candidate.Element("detail")!.Elements().Single();
                cDetail.Name.ShouldBe(nDetail.Name);
                cDetail.Element(XName.Get("Code", "urn:corewcf:parity:fault"))!.Value.ShouldBe("E_PARITY");
                cDetail.Element(XName.Get("Message", "urn:corewcf:parity:fault"))!.Value.ShouldBe("Synthetic parity fault.");
                candidate.Element("faultstring")!.Value.ShouldBe(nativeFault.Element("faultstring")!.Value);
            }
            else
            {
                XElement nDetail = nativeFault.Element(Soap12 + "Detail")!.Elements().Single();
                XElement cDetail = candidate.Element(Soap12 + "Detail")!.Elements().Single();
                cDetail.Name.ShouldBe(nDetail.Name);
                cDetail.Element(XName.Get("Code", "urn:corewcf:parity:fault"))!.Value.ShouldBe("E_PARITY");
                cDetail.Element(XName.Get("Message", "urn:corewcf:parity:fault"))!.Value.ShouldBe("Synthetic parity fault.");
                candidate.Element(Soap12 + "Reason")!.Element(Soap12 + "Text")!.Value
                    .ShouldBe(nativeFault.Element(Soap12 + "Reason")!.Element(Soap12 + "Text")!.Value);
            }
        }
    }

    [Test]
    public async Task XmlSerializerFormat_Soap11_ChoiceNilUnwrapped_ParityAgainstStockCoreWcf()
    {
        using IWebHost host = StartHost();
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(15) };

        string body =
            "<EchoXml xmlns=\"urn:corewcf:parity:xmlsvc\"><doc version=\"2.1\">" +
            "<Item xmlns=\"urn:corewcf:parity:xml\">alpha</Item>" +
            "<Item xmlns=\"urn:corewcf:parity:xml\">beta</Item>" +
            "<NullableValue xmlns=\"urn:corewcf:parity:xml\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\"/>" +
            "<NumericChoice xmlns=\"urn:corewcf:parity:xml\">77</NumericChoice>" +
            "</doc></EchoXml>";

        XDocument nativeResp = await PostRawSoap11Async(http, "/xml/native", "urn:corewcf:parity:xmlsvc/INativeXmlService/EchoXml", body);
        XDocument reflResp = await PostRawSoap11Async(http, "/xml/refl", "urn:corewcf:parity:xmlsvc/ICoreXmlReflXmlService/EchoXml", body);
        XDocument genResp = await PostRawSoap11Async(http, "/xml/gen", "urn:corewcf:parity:xmlsvc/ICoreXmlGenXmlService/EchoXml", body);

        foreach (XDocument resp in new[] { nativeResp, reflResp, genResp })
        {
            XElement doc = resp.Descendants(XName.Get("EchoXmlResult", "urn:corewcf:parity:xmlsvc")).Single();
            doc.Attribute("version")!.Value.ShouldBe("2.1");
            doc.Elements(XName.Get("Item", "urn:corewcf:parity:xml")).Select(static e => e.Value).ToArray().ShouldBe(["alpha", "beta"]);
            XElement? nilElem = doc.Element(XName.Get("NullableValue", "urn:corewcf:parity:xml"));
            nilElem.ShouldNotBeNull();
            nilElem.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))?.Value.ShouldBe("true");
            doc.Element(XName.Get("NumericChoice", "urn:corewcf:parity:xml"))!.Value.ShouldBe("77");
        }
    }

    [TestCase(11)]
    [TestCase(12)]
    public void MtomXop_ThresholdInlineVsExternal_RoundTripParity(int soapVersion)
    {
        var version = soapVersion == 11 ? global::CoreWCF.Channels.MessageVersion.Soap11 : global::CoreWCF.Channels.MessageVersion.Soap12WSAddressing10;
        var elem = new CoreXmlMtomMessageEncodingBindingElement(version, Encoding.UTF8) { MtomThresholdBytes = 128 };
        MessageEncoder encoder = elem.CreateMessageEncoderFactory().Encoder;
        var bm = BufferManager.CreateBufferManager(1024 * 1024, 256 * 1024);

        byte[] small = new byte[64];
        Array.Fill(small, (byte)0x2A);
        using (global::CoreWCF.Channels.Message m = global::CoreWCF.Channels.Message.CreateMessage(version, "urn:mtom:small", new RawBinaryBodyWriter(small)))
        {
            ArraySegment<byte> wire = encoder.WriteMessage(m, 64 * 1024, bm, 0);
            string text = Encoding.UTF8.GetString(wire.Array!, wire.Offset, wire.Count);
            text.ShouldNotContain("<xop:Include", Case.Sensitive);
            bm.ReturnBuffer(wire.Array!);
        }

        byte[] large = new byte[512];
        Array.Fill(large, (byte)0x5B);
        using (global::CoreWCF.Channels.Message m = global::CoreWCF.Channels.Message.CreateMessage(version, "urn:mtom:large", new RawBinaryBodyWriter(large)))
        {
            ArraySegment<byte> wire = encoder.WriteMessage(m, 64 * 1024, bm, 0);
            string ct = encoder.ContentType;
            string text = Encoding.UTF8.GetString(wire.Array!, wire.Offset, wire.Count);
            text.ShouldContain("<xop:Include", Case.Sensitive);
            using global::CoreWCF.Channels.Message back = encoder.ReadMessage(wire, bm, ct);
            using XmlDictionaryReader bodyReader = back.GetReaderAtBodyContents();
            bodyReader.ReadStartElement("Payload", "urn:mtom:parity");
            bodyReader.MoveToContent();
            bodyReader.LocalName.ShouldBe("Include");
            bodyReader.NamespaceURI.ShouldBe(XmlXopConstants.XopNamespace);
            string href = bodyReader.GetAttribute("href")!;
            string cid = XmlXopCid.ParseCidHref(href);
            var xopProvider = (IXmlXopResolverProvider)bodyReader;
            xopProvider.XopResolver!.TryOpenAttachment(cid, out Stream? attStream).ShouldBeTrue();
            using (attStream)
            using (var ms = new MemoryStream())
            {
                attStream!.CopyTo(ms);
                ms.ToArray().ShouldBe(large);
            }
        }
    }

    private sealed class RawBinaryBodyWriter(byte[] data) : BodyWriter(isBuffered: true)
    {
        protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
        {
            writer.WriteStartElement("Payload", "urn:mtom:parity");
            writer.WriteBase64(data, 0, data.Length);
            writer.WriteEndElement();
        }
    }

    private static ParityDcEnvelope CallDc<TClient>(System.ServiceModel.Channels.Binding binding, string url, Func<TClient, ParityDcEnvelope> call)
        where TClient : class
    {
        using var factory = new ChannelFactory<TClient>(binding, new EndpointAddress(url));
        TClient client = factory.CreateChannel();
        var ch = (IClientChannel)client;
        try
        {
            ParityDcEnvelope reply = call(client);
            ch.Close();
            return reply;
        }
        catch
        {
            ch.Abort();
            throw;
        }
    }

    private static void AssertDcEqual(ParityDcEnvelope expected, ParityDcEnvelope actual)
    {
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.OccurredAt.ShouldBe(expected.OccurredAt);
        actual.Elapsed.ShouldBe(expected.Elapsed);
        actual.Permissions.ShouldBe(expected.Permissions);
        actual.Digest.ShouldBe(expected.Digest);
        actual.Scores.ShouldBe(expected.Scores);
        actual.Totals.ShouldBe(expected.Totals);
        actual.OptionalCount.ShouldBe(expected.OptionalCount);
        var expD = expected.Payload.ShouldBeOfType<ParityDerivedPayload>();
        var actD = actual.Payload.ShouldBeOfType<ParityDerivedPayload>();
        actD.Kind.ShouldBe(expD.Kind);
        actD.Note.ShouldBe(expD.Note);
        actD.Amount.ShouldBe(expD.Amount);
    }

    private static async Task<XElement> PostRawFaultAsync(HttpClient http, string path, string contractName, int soapVersion, string baseUrl)
    {
        string action = $"urn:corewcf:parity:svc/{contractName}/ThrowDcFault";
        string xml = soapVersion == 11
            ? $"<s:Envelope xmlns:s=\"{Soap11}\"><s:Body><ThrowDcFault xmlns=\"urn:corewcf:parity:svc\"><code>E_PARITY</code></ThrowDcFault></s:Body></s:Envelope>"
            : $"<s:Envelope xmlns:s=\"{Soap12}\" xmlns:a=\"{Wsa10}\"><s:Header><a:Action s:mustUnderstand=\"1\">{action}</a:Action><a:To s:mustUnderstand=\"1\">{baseUrl}{path}</a:To></s:Header><s:Body><ThrowDcFault xmlns=\"urn:corewcf:parity:svc\"><code>E_PARITY</code></ThrowDcFault></s:Body></s:Envelope>";
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(xml, Encoding.UTF8, soapVersion == 11 ? "text/xml" : "application/soap+xml") };
        if (soapVersion == 11) req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{action}\"");
        using HttpResponseMessage resp = await http.SendAsync(req);
        resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        XDocument doc = XDocument.Parse(await resp.Content.ReadAsStringAsync());
        XNamespace soap = soapVersion == 11 ? Soap11 : Soap12;
        if (soapVersion == 12)
        {
            doc.Root!.Element(Soap12 + "Header")?.Element(Wsa10 + "Action")?.Value.ShouldBe("urn:corewcf:parity:fault/Detail");
        }
        return doc.Root!.Element(soap + "Body")!.Element(soap + "Fault")!;
    }

    private static async Task<XDocument> PostRawSoap11Async(HttpClient http, string path, string action, string bodyInner)
    {
        string xml = $"<s:Envelope xmlns:s=\"{Soap11}\"><s:Body>{bodyInner}</s:Body></s:Envelope>";
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") };
        req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{action}\"");
        using HttpResponseMessage resp = await http.SendAsync(req);
        resp.StatusCode.ShouldBe(HttpStatusCode.OK);
        return XDocument.Parse(await resp.Content.ReadAsStringAsync());
    }

    private static IWebHost StartHost()
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(s => s.AddServiceModelServices())
            .Configure(app => app.UseServiceModel(builder =>
            {
                builder.AddService<DropInServer.ParityDcService>();
                var b11 = new global::CoreWCF.BasicHttpBinding();
                var b12 = new global::CoreWCF.WSHttpBinding(global::CoreWCF.SecurityMode.None);
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.INativeDcService>(b11, "/dc11/native");
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.ICoreXmlReflDcService>(b11, "/dc11/refl");
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.ICoreXmlGenDcService>(b11, "/dc11/gen");
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.INativeDcService>(b12, "/dc12/native");
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.ICoreXmlReflDcService>(b12, "/dc12/refl");
                builder.AddServiceEndpoint<DropInServer.ParityDcService, DropInServer.ICoreXmlGenDcService>(b12, "/dc12/gen");

                builder.AddService<DropInServer.ParityXmlService>();
                builder.AddServiceEndpoint<DropInServer.ParityXmlService, DropInServer.INativeXmlService>(b11, "/xml/native");
                builder.AddServiceEndpoint<DropInServer.ParityXmlService, DropInServer.ICoreXmlReflXmlService>(b11, "/xml/refl");
                builder.AddServiceEndpoint<DropInServer.ParityXmlService, DropInServer.ICoreXmlGenXmlService>(b11, "/xml/gen");
            }))
            .Build();
        host.Start();
        return host;
    }
}
}
