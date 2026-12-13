using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace System.Text.Xml.CoreWCF.Tests;

[MessageContract(IsWrapped = false)]
public sealed class CarequalityIti55SoapRequest
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; }

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class CarequalityIti38SoapRequest
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; }

    [MessageBodyMember(Name = "AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class CarequalityIti39SoapRequest
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; }

    [MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest Request { get; set; }
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface INativeCarequalitySoap12Service
{
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(CarequalityIti55SoapRequest request);

    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(CarequalityIti38SoapRequest request);

    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(CarequalityIti39SoapRequest request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface IStxReflectionCarequalitySoap12Service
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(CarequalityIti55SoapRequest request);

    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(CarequalityIti38SoapRequest request);

    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(CarequalityIti39SoapRequest request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface IStxSourceGenCarequalitySoap12Service
{
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(CarequalityIti55SoapRequest request);

    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(CarequalityIti38SoapRequest request);

    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(CarequalityIti39SoapRequest request);
}

public sealed class CarequalitySoap12ServiceImpl :
    INativeCarequalitySoap12Service,
    IStxReflectionCarequalitySoap12Service,
    IStxSourceGenCarequalitySoap12Service
{
    private static void ValidateXua(WsseSecurityHeader security)
    {
        if (security?.Assertion?.AttributeStatements is not [{ Attributes: { Count: 7 } attrs }])
            throw new InvalidOperationException("Missing Carequality XUA SAML 2.0 assertion claims.");
        var claim = attrs.Single(a => string.Equals(a.Name, "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse", StringComparison.Ordinal));
        string purpose = claim.AttributeValues.Single().PurposeOfUse?.Code;
        if (!string.Equals(purpose, "TREATMENT", StringComparison.Ordinal))
            throw new InvalidOperationException($"Unexpected XUA PurposeOfUse '{purpose}'.");
    }

    public Iti55SoapResponseMessage Iti55(CarequalityIti55SoapRequest request)
    {
        ValidateXua(request.Security);
        var resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1);
        resp.Acknowledgement.TargetMessage.Id = request.Request.Id;
        return new Iti55SoapResponseMessage { Response = resp };
    }

    public Iti38SoapResponseMessage Iti38(CarequalityIti38SoapRequest request)
    {
        ValidateXua(request.Security);
        if (request.Request?.AdhocQuery?.Slots is not { Count: > 0 } slots)
            throw new InvalidOperationException("Missing ITI-38 slots.");
        return new Iti38SoapResponseMessage { Response = TefcaSyntheticFixtures.CreateIti38Response(slots.Count) };
    }

    public Iti39SoapResponseMessage Iti39(CarequalityIti39SoapRequest request)
    {
        ValidateXua(request.Security);
        if (request.Request?.DocumentRequests is not { Count: > 0 })
            throw new InvalidOperationException("Missing ITI-39 DocumentRequests.");
        return new Iti39SoapResponseMessage { Response = CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(entriesPerSection: 6) };
    }
}

public sealed class CarequalitySoap12Tests
{
    [Theory]
    [InlineData("native")]
    [InlineData("stx-reflection")]
    [InlineData("stx-sourcegen")]
    public async Task CoreWcf_Soap12_Qbdx_round_trips_Xua_Saml2_header_and_Ccda_Iti39(string mode)
    {
        using IWebHost host = StartSoap12Host();
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.First();
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
        string path = mode switch
        {
            "native" => "/cq/native",
            "stx-reflection" => "/cq/stx-reflection",
            "stx-sourcegen" => "/cq/stx-sourcegen",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        string toUrl = baseUrl.TrimEnd('/') + path;

        // Build XUA WS-Security header with s:mustUnderstand="1"
        string wsseHeader = AddSoap12MustUnderstand(StxSerializer.Serialize(CarequalitySyntheticFixtures.CreateXuaSecurityHeader(), CarequalityXmlContext.Default));

        // 1. ITI-55 + XUA SAML 2.0
        var iti55Req = TefcaSyntheticFixtures.CreateIti55Request();
        string r55Body = ExtractSoap12BodyXml(await PostSoap12Async(http, path, toUrl, TefcaNamespaces.Iti55Action, wsseHeader, StxSerializer.Serialize(iti55Req, CarequalityXmlContext.Default)));
        var iti55Resp = StxSerializer.Deserialize<Iti55PatientDiscoveryResponse>(r55Body, CarequalityXmlContext.Default);
        Assert.Equal(iti55Req.Id.Extension, iti55Resp.Acknowledgement.TargetMessage.Id.Extension);

        // 2. ITI-38 + XUA SAML 2.0
        var iti38Req = TefcaSyntheticFixtures.CreateIti38Request();
        string r38Body = ExtractSoap12BodyXml(await PostSoap12Async(http, path, toUrl, TefcaNamespaces.Iti38Action, wsseHeader, StxSerializer.Serialize(iti38Req, CarequalityXmlContext.Default)));
        var iti38Resp = StxSerializer.Deserialize<Iti38AdhocQueryResponse>(r38Body, CarequalityXmlContext.Default);
        Assert.Equal(5, iti38Resp.RegistryObjectList.ExtrinsicObjects.Count);

        // 3. ITI-39 + XUA SAML 2.0 -> unwrap the synthetic C-CDA-shaped benchmark document
        var iti39Req = TefcaSyntheticFixtures.CreateIti39Request();
        string r39Body = ExtractSoap12BodyXml(await PostSoap12Async(http, path, toUrl, TefcaNamespaces.Iti39Action, wsseHeader, StxSerializer.Serialize(iti39Req, CarequalityXmlContext.Default)));
        var iti39Resp = StxSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(r39Body, CarequalityXmlContext.Default);
        var ccda = StxSerializer.Deserialize<CcdaClinicalDocument>(iti39Resp.DocumentResponses[0].Document.AsSpan(), CarequalityXmlContext.Default);
        Assert.NotNull(ccda);
        Assert.Equal(5, ccda.Component.StructuredBody.Components.Count);
        Assert.Equal(6, ccda.Component.StructuredBody.Components[0].Section.Entries.Count);
    }

    [Fact]
    public void WsseSecurity_and_Qbdx_body_are_canonicalization_safe_under_StartCanonicalization()
    {
        var security = CarequalitySyntheticFixtures.CreateXuaSecurityHeader();
        var body = TefcaSyntheticFixtures.CreateIti38Request();
        var secPart = new StxXmlSerializer.PartInfo("Security", typeof(WsseSecurityHeader), 0, CarequalityNamespaces.Wsse, CarequalityNamespaces.Wsse);
        var bodyPart = new StxXmlSerializer.PartInfo("AdhocQueryRequest", typeof(Iti38AdhocQueryRequest), 0, TefcaNamespaces.EbXmlQuery, TefcaNamespaces.EbXmlQuery);

        byte[] SerializeCanonical(bool useSourceGen)
        {
            var ctx = useSourceGen ? CarequalityXmlContext.Default : null;
            var secSer = new StxXmlSerializer(null, null, hasReturnValue: false, [secPart], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: true, ctx);
            var bodySer = new StxXmlSerializer(null, null, hasReturnValue: false, [bodyPart], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: true, ctx);

            using var wire = new MemoryStream();
            using var c14n = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateTextWriter(wire, Encoding.UTF8, ownsStream: false))
            {
                writer.WriteStartElement("s", "Envelope", "http://www.w3.org/2003/05/soap-envelope");
                writer.StartCanonicalization(c14n, includeComments: false, inclusivePrefixes: null);
                writer.WriteStartElement("s", "Header", "http://www.w3.org/2003/05/soap-envelope");
                secSer.SerializeBody(writer, null, [security]);
                writer.WriteEndElement();
                writer.WriteStartElement("s", "Body", "http://www.w3.org/2003/05/soap-envelope");
                bodySer.SerializeBody(writer, null, [body]);
                writer.WriteEndElement();
                writer.EndCanonicalization();
                writer.WriteEndElement();
                writer.Flush();
            }
            return c14n.ToArray();
        }

        byte[] reflC14n = SerializeCanonical(useSourceGen: false);
        byte[] sgC14n = SerializeCanonical(useSourceGen: true);
        Assert.True(reflC14n.Length > 1_500);
        Assert.True(sgC14n.Length > 1_500);

        // Exclusive C14N expands self-closing elements (e.g. <PurposeOfUse ...></PurposeOfUse>) and preserves well-formed XML
        string sgC14nText = Encoding.UTF8.GetString(sgC14n);
        Assert.Contains("TREATMENT", sgC14nText, StringComparison.Ordinal);
        Assert.Contains("</PurposeOfUse>", sgC14nText, StringComparison.Ordinal);
        Assert.Contains("$XDSDocumentEntryPatientId", sgC14nText, StringComparison.Ordinal);
        // Repeated canonicalization under SourceGen is deterministic byte-for-byte
        Assert.Equal(sgC14n, SerializeCanonical(useSourceGen: true));
    }

    private static string AddSoap12MustUnderstand(string wsseXml)
    {
        var el = XElement.Parse(wsseXml);
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        el.SetAttributeValue(soap12 + "mustUnderstand", "1");
        return el.ToString(SaveOptions.DisableFormatting);
    }

    private static string ExtractSoap12BodyXml(string soapEnvelope)
    {
        var doc = XDocument.Parse(soapEnvelope);
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        return doc.Root.Element(soap12 + "Body").Elements().First().ToString(SaveOptions.DisableFormatting);
    }

    private static async Task<string> PostSoap12Async(HttpClient http, string path, string toUrl, string action, string extraHeaderXml, string bodyXml)
    {
        string envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUrl}</a:To>" +
            extraHeaderXml +
            "</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            "</s:Envelope>";

        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(envelope)),
        };
        var mediaType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        mediaType.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = mediaType;

        using HttpResponseMessage resp = await http.SendAsync(req);
        string respBody = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.StatusCode == HttpStatusCode.OK, $"Carequality SOAP 1.2 {action} failed ({(int)resp.StatusCode}): {respBody}");
        return respBody;
    }

    private static IWebHost StartSoap12Host()
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services => services.AddServiceModelServices())
            .Configure(app =>
            {
                app.UseServiceModel(builder =>
                {
                    var binding = new CustomBinding(
                        new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                        new HttpTransportBindingElement
                        {
                            MaxReceivedMessageSize = 32 * 1024 * 1024,
                            MaxBufferSize = 32 * 1024 * 1024,
                        });
                    builder.AddService<CarequalitySoap12ServiceImpl>(s => s.DebugBehavior.IncludeExceptionDetailInFaults = true);
                    builder.AddServiceEndpoint<CarequalitySoap12ServiceImpl, INativeCarequalitySoap12Service>(binding, "/cq/native");
                    builder.AddServiceEndpoint<CarequalitySoap12ServiceImpl, IStxReflectionCarequalitySoap12Service>(binding, "/cq/stx-reflection");
                    builder.AddServiceEndpoint<CarequalitySoap12ServiceImpl, IStxSourceGenCarequalitySoap12Service>(binding, "/cq/stx-sourcegen");
                });
            })
            .Build();
        host.Start();
        return host;
    }
}
