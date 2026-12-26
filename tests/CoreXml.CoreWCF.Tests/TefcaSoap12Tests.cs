using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml.CoreWCF;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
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
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

[MessageContract(IsWrapped = false)]
public sealed class Iti55SoapRequestMessage
{
    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti55SoapResponseMessage
{
    [MessageBodyMember(Name = "PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryResponse Response { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti38SoapRequestMessage
{
    [MessageBodyMember(Name = "AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti38SoapResponseMessage
{
    [MessageBodyMember(Name = "AdhocQueryResponse", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryResponse Response { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti39SoapRequestMessage
{
    [MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti39SoapResponseMessage
{
    [MessageBodyMember(Name = "RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetResponse Response { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti80SoapRequestMessage
{
    [MessageHeader(Name = "homeCommunityBlock", Namespace = TefcaNamespaces.Xdr)]
    public XdrHomeCommunityBlock HomeCommunityBlock { get; set; }

    [MessageBodyMember(Name = "ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti80ProvideAndRegisterDocumentSetRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class Iti80SoapResponseMessage
{
    [MessageBodyMember(Name = "RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    public EbXmlRegistryResponse Response { get; set; }
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface INativeTefcaSoap12Service
{
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(Iti55SoapRequestMessage request);

    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(Iti38SoapRequestMessage request);

    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(Iti39SoapRequestMessage request);

    [OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    Iti80SoapResponseMessage Iti80(Iti80SoapRequestMessage request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface IStxReflectionTefcaSoap12Service
{
    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(Iti55SoapRequestMessage request);

    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(Iti38SoapRequestMessage request);

    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(Iti39SoapRequestMessage request);

    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    Iti80SoapResponseMessage Iti80(Iti80SoapRequestMessage request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[XmlSerializerFormat]
public interface IStxSourceGenTefcaSoap12Service
{
    [UseCoreXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    Iti55SoapResponseMessage Iti55(Iti55SoapRequestMessage request);

    [UseCoreXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    Iti38SoapResponseMessage Iti38(Iti38SoapRequestMessage request);

    [UseCoreXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    Iti39SoapResponseMessage Iti39(Iti39SoapRequestMessage request);

    [UseCoreXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    Iti80SoapResponseMessage Iti80(Iti80SoapRequestMessage request);
}

public sealed class TefcaSoap12ServiceImpl :
    INativeTefcaSoap12Service,
    IStxReflectionTefcaSoap12Service,
    IStxSourceGenTefcaSoap12Service
{
    public Iti55SoapResponseMessage Iti55(Iti55SoapRequestMessage request)
    {
        var resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1);
        resp.Acknowledgement.TargetMessage.Id = request.Request.Id;
        return new Iti55SoapResponseMessage { Response = resp };
    }

    public Iti38SoapResponseMessage Iti38(Iti38SoapRequestMessage request)
    {
        if (request?.Request?.AdhocQuery?.Slots is not { Count: > 0 } slots)
            throw new InvalidOperationException("Missing ITI-38 AdhocQuery slots.");
        return new Iti38SoapResponseMessage { Response = TefcaSyntheticFixtures.CreateIti38Response(slots.Count) };
    }

    public Iti39SoapResponseMessage Iti39(Iti39SoapRequestMessage request)
    {
        if (request?.Request?.DocumentRequests is not { Count: > 0 } docReqs)
            throw new InvalidOperationException("Missing ITI-39 DocumentRequests.");
        return new Iti39SoapResponseMessage
        {
            Response = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 30_000, documentCount: docReqs.Count),
        };
    }

    public Iti80SoapResponseMessage Iti80(Iti80SoapRequestMessage request)
    {
        if (request?.HomeCommunityBlock is null ||
            !string.Equals(request.HomeCommunityBlock.HomeCommunityId, TefcaSyntheticFixtures.SyntheticResponderCommunityOid, StringComparison.Ordinal))
            throw new InvalidOperationException("Missing or mismatched xdr:homeCommunityBlock SOAP 1.2 header.");
        if (request.Request?.Documents is null || request.Request.Documents.Count == 0 || request.Request.Documents[0].Content.Length == 0)
            throw new InvalidOperationException("Missing ITI-80 document payload.");
        return new Iti80SoapResponseMessage { Response = TefcaSyntheticFixtures.CreateSuccessRegistryResponse() };
    }
}

public sealed class TefcaSoap12Tests
{
    [TestCase("native")]
    [TestCase("stx-reflection")]
    [TestCase("stx-sourcegen")]
    public async Task CoreWcf_Soap12_WSAddressing10_round_trips_all_four_TEFCA_transactions_with_XdrHeader(string mode)
    {
        using IWebHost host = StartSoap12Host();
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.First();
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
        string path = mode switch
        {
            "native" => "/tefca/native",
            "stx-reflection" => "/tefca/stx-reflection",
            "stx-sourcegen" => "/tefca/stx-sourcegen",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        string endpointUrl = baseUrl.TrimEnd('/') + path;

        // 1. ITI-55 (bare document-literal PRPA_IN201305UV02 over SOAP 1.2 + WS-Addressing 1.0)
        var iti55Req = TefcaSyntheticFixtures.CreateIti55Request();
        string iti55Body = StxSerializer.Serialize(iti55Req, TefcaXmlContext.Default);
        string iti55RespXml = await PostSoap12Async(http, path, endpointUrl, TefcaNamespaces.Iti55Action, TefcaNamespaces.Iti55ReplyAction, null, iti55Body);
        string iti55BodyXml = ExtractSoap12BodyXml(iti55RespXml);
        var iti55Resp = StxSerializer.Deserialize<Iti55PatientDiscoveryResponse>(iti55BodyXml, TefcaXmlContext.Default);
        iti55Resp.ShouldNotBeNull();
        iti55Resp.Acknowledgement.TargetMessage.Id.Extension.ShouldBe(iti55Req.Id.Extension);
        iti55Resp.ControlActProcess.Subjects.ShouldHaveSingleItem();

        // 2. ITI-38 (bare AdhocQueryRequest)
        var iti38Req = TefcaSyntheticFixtures.CreateIti38Request();
        string iti38Body = StxSerializer.Serialize(iti38Req, TefcaXmlContext.Default);
        string iti38RespXml = await PostSoap12Async(http, path, endpointUrl, TefcaNamespaces.Iti38Action, TefcaNamespaces.Iti38ReplyAction, null, iti38Body);
        string iti38BodyXml = ExtractSoap12BodyXml(iti38RespXml);
        var iti38Resp = StxSerializer.Deserialize<Iti38AdhocQueryResponse>(iti38BodyXml, TefcaXmlContext.Default);
        iti38Resp.ShouldNotBeNull();
        iti38Resp.Status.ShouldBe("urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success");
        iti38Resp.RegistryObjectList.ExtrinsicObjects.Count.ShouldBe(5);
        if (string.Equals(mode, "stx-sourcegen", StringComparison.Ordinal))
            iti38BodyXml.ShouldNotContain("nil=\"true\"",Case.Sensitive);

        // 3. ITI-39 (bare RetrieveDocumentSetRequest -> Base64 DocumentResponse)
        var iti39Req = TefcaSyntheticFixtures.CreateIti39Request();
        string iti39Body = StxSerializer.Serialize(iti39Req, TefcaXmlContext.Default);
        string iti39RespXml = await PostSoap12Async(http, path, endpointUrl, TefcaNamespaces.Iti39Action, TefcaNamespaces.Iti39ReplyAction, null, iti39Body);
        string iti39BodyXml = ExtractSoap12BodyXml(iti39RespXml);
        var iti39Resp = StxSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(iti39BodyXml, TefcaXmlContext.Default);
        iti39Resp.ShouldNotBeNull();
        iti39Resp.RegistryResponse.Status.ShouldBe("urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success");
        (iti39Resp.DocumentResponses[0].Document.Length >= 29_000).ShouldBeTrue();
        if (string.Equals(mode, "stx-sourcegen", StringComparison.Ordinal))
            iti39BodyXml.ShouldNotContain("nil=\"true\"",Case.Sensitive);

        // 4. ITI-80 (bare ProvideAndRegisterDocumentSetRequest + xdr:homeCommunityBlock SOAP 1.2 header with s:mustUnderstand="1")
        var iti80Req = TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 30_000);
        string iti80Body = StxSerializer.Serialize(iti80Req, TefcaXmlContext.Default);
        string xdrHeader = $"<xdr:homeCommunityBlock xmlns:xdr=\"{TefcaNamespaces.Xdr}\" s:mustUnderstand=\"1\"><xdr:homeCommunityId>{TefcaSyntheticFixtures.SyntheticResponderCommunityOid}</xdr:homeCommunityId></xdr:homeCommunityBlock>";
        string iti80RespXml = await PostSoap12Async(http, path, endpointUrl, TefcaNamespaces.Iti80Action, TefcaNamespaces.Iti80ReplyAction, xdrHeader, iti80Body);
        string iti80BodyXml = ExtractSoap12BodyXml(iti80RespXml);
        var iti80Resp = StxSerializer.Deserialize<EbXmlRegistryResponse>(iti80BodyXml, TefcaXmlContext.Default);
        iti80Resp.ShouldNotBeNull();
        iti80Resp.Status.ShouldBe("urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success");
        if (string.Equals(mode, "stx-sourcegen", StringComparison.Ordinal))
            iti80BodyXml.ShouldNotContain("nil=\"true\"",Case.Sensitive);
    }

    private static string ExtractSoap12BodyXml(string soapEnvelope)
    {
        var doc = XDocument.Parse(soapEnvelope);
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        XElement body = doc.Root?.Element(soap12 + "Body")
            ?? throw new InvalidOperationException("Missing SOAP 1.2 Body element.");
        XElement payload = body.Elements().FirstOrDefault()
            ?? throw new InvalidOperationException("Missing SOAP 1.2 Body payload element.");
        return payload.ToString(SaveOptions.DisableFormatting);
    }

    private static async Task<string> PostSoap12Async(HttpClient http, string path, string toUrl, string action, string expectedReplyAction, string extraHeaderXml, string bodyXml)
    {
        string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
        string envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUrl}</a:To>" +
            $"<a:MessageID>{id}</a:MessageID>" +
            "<a:ReplyTo><a:Address>http://www.w3.org/2005/08/addressing/anonymous</a:Address></a:ReplyTo>" +
            (extraHeaderXml ?? "") +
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
        (resp.StatusCode == HttpStatusCode.OK).ShouldBeTrue($"SOAP 1.2 {action} failed ({(int)resp.StatusCode}): {respBody}");
        (resp.Content.Headers.ContentType?.MediaType).ShouldBe("application/soap+xml");
        XNamespace env = "http://www.w3.org/2003/05/soap-envelope";
        XNamespace wsa = "http://www.w3.org/2005/08/addressing";
        XElement header = XElement.Parse(respBody).Elements(env + "Header").ShouldHaveSingleItem();
        header.Elements(wsa + "Action").ShouldHaveSingleItem().Value.ShouldBe(expectedReplyAction);
        header.Elements(wsa + "RelatesTo").ShouldHaveSingleItem().Value.ShouldBe(id);
        return respBody;
    }

    private static IWebHost StartSoap12Host()
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddServiceModelServices();
            })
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
                    builder.AddService<TefcaSoap12ServiceImpl>(s => s.DebugBehavior.IncludeExceptionDetailInFaults = true);
                    builder.AddServiceEndpoint<TefcaSoap12ServiceImpl, INativeTefcaSoap12Service>(binding, "/tefca/native");
                    builder.AddServiceEndpoint<TefcaSoap12ServiceImpl, IStxReflectionTefcaSoap12Service>(binding, "/tefca/stx-reflection");
                    builder.AddServiceEndpoint<TefcaSoap12ServiceImpl, IStxSourceGenTefcaSoap12Service>(binding, "/tefca/stx-sourcegen");
                });
            })
            .Build();
        host.Start();
        return host;
    }

    [Test]
    public void MultiNamespace_healthcare_dtos_use_ExactNamespaceMatch_fast_path_root_attributes_and_canonicalization()
    {
        var spy = new SpyTefcaContext(TefcaXmlContext.Default);

        // 1. ITI-38 AdhocQueryResponse: root attribute status="..." + multi-namespace RimRegistryObjectList child
        var iti38 = TefcaSyntheticFixtures.CreateIti38Response(5);
        var iti38Part = new CoreXmlWcfSerializer.PartInfo("AdhocQueryResponse", typeof(Iti38AdhocQueryResponse), 0, TefcaNamespaces.EbXmlQuery, TefcaNamespaces.EbXmlQuery);
        var iti38Ser = new CoreXmlWcfSerializer(null, null, hasReturnValue: false, [iti38Part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: true, spy);

        byte[] textWire = WritePart(iti38Ser, iti38, binary: false, canonicalize: false);
        byte[] binWire = WritePart(iti38Ser, iti38, binary: true, canonicalize: false);
        byte[] c14nBytes = WritePart(iti38Ser, iti38, binary: false, canonicalize: true);

        (spy.TrySerializeCalls >= 3).ShouldBeTrue($"Expected multi-namespace Iti38AdhocQueryResponse to hit TrySerialize fast path, saw {spy.TrySerializeCalls}.");
        string c14nXml = Encoding.UTF8.GetString(c14nBytes);
        c14nXml.ShouldContain("status=\"urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success\"",Case.Sensitive);
        c14nXml.ShouldContain("RegistryObjectList",Case.Sensitive);

        // Unprefixed text wire + binary wire + prefixed SOAP root all round-trip via ExactNamespaceMatch fast path
        var decodedText = ReadPart(iti38Ser, textWire, binary: false).ShouldBeOfType<Iti38AdhocQueryResponse>();
        decodedText.Status.ShouldBe(iti38.Status);
        decodedText.RegistryObjectList.ExtrinsicObjects.Count.ShouldBe(5);

        var decodedBin = ReadPart(iti38Ser, binWire, binary: true).ShouldBeOfType<Iti38AdhocQueryResponse>();
        decodedBin.Status.ShouldBe(iti38.Status);
        decodedBin.RegistryObjectList.ExtrinsicObjects.Count.ShouldBe(5);

        string textXml = Encoding.UTF8.GetString(textWire);
        textXml.ShouldStartWith("<AdhocQueryResponse ",Case.Sensitive);
        string prefixedXml = "<q:AdhocQueryResponse " + textXml.Substring("<AdhocQueryResponse ".Length)
            .Replace("xmlns=\"urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0\"",
                     "xmlns:q=\"urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0\"", StringComparison.Ordinal)
            .Replace("</AdhocQueryResponse>", "</q:AdhocQueryResponse>", StringComparison.Ordinal);
        var decodedPrefixed = ReadPart(iti38Ser, Encoding.UTF8.GetBytes(prefixedXml), binary: false).ShouldBeOfType<Iti38AdhocQueryResponse>();
        decodedPrefixed.Status.ShouldBe(iti38.Status);
        decodedPrefixed.RegistryObjectList.ExtrinsicObjects.Count.ShouldBe(5);
        (spy.TryDeserializeCalls >= 3).ShouldBeTrue($"Expected Iti38AdhocQueryResponse to hit TryDeserialize fast path, saw {spy.TryDeserializeCalls}.");

        // 2. ITI-39 RetrieveDocumentSetResponse (rs:3.0 + xds-b:2007 Base64) & ITI-80 ProvideAndRegisterDocumentSetRequest (lcm:3.0 + xds-b:2007 [XmlText] byte[])
        int serBefore = spy.TrySerializeCalls;
        int deserBefore = spy.TryDeserializeCalls;
        var iti39 = TefcaSyntheticFixtures.CreateIti39Response(8_192);
        var iti39Part = new CoreXmlWcfSerializer.PartInfo("RetrieveDocumentSetResponse", typeof(Iti39RetrieveDocumentSetResponse), 0, TefcaNamespaces.XdsB, TefcaNamespaces.XdsB);
        var iti39Ser = new CoreXmlWcfSerializer(null, null, hasReturnValue: false, [iti39Part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: true, spy);
        byte[] iti39Wire = WritePart(iti39Ser, iti39, binary: false, canonicalize: false);
        var decoded39 = ReadPart(iti39Ser, iti39Wire, binary: false).ShouldBeOfType<Iti39RetrieveDocumentSetResponse>();
        decoded39.DocumentResponses[0].Document.ShouldBe(iti39.DocumentResponses[0].Document);

        var iti80 = TefcaSyntheticFixtures.CreateBenchmarkIti80Request(8_192);
        var iti80Part = new CoreXmlWcfSerializer.PartInfo("ProvideAndRegisterDocumentSetRequest", typeof(Iti80ProvideAndRegisterDocumentSetRequest), 0, TefcaNamespaces.XdsB, TefcaNamespaces.XdsB);
        var iti80Ser = new CoreXmlWcfSerializer(null, null, hasReturnValue: false, [iti80Part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: true, spy);
        byte[] iti80Wire = WritePart(iti80Ser, iti80, binary: false, canonicalize: false);
        var decoded80 = ReadPart(iti80Ser, iti80Wire, binary: false).ShouldBeOfType<Iti80ProvideAndRegisterDocumentSetRequest>();
        decoded80.Documents[0].Content.ShouldBe(iti80.Documents[0].Content);
        spy.TrySerializeCalls.ShouldBe(serBefore + 2);
        spy.TryDeserializeCalls.ShouldBe(deserBefore + 2);

        // 3. Self-closing attributed root (<RegistryResponse status="..."/>) and entity-escaped root attribute (status="a&amp;b")
        var regPart = new CoreXmlWcfSerializer.PartInfo("RegistryResponse", typeof(EbXmlRegistryResponse), 0, TefcaNamespaces.EbXmlRs, TefcaNamespaces.EbXmlRs);
        var regSer = new CoreXmlWcfSerializer(null, null, hasReturnValue: false, [regPart], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: true, spy);
        foreach (string status in new[] { "urn:ok", "a&b<c" })
        {
            var reg = new EbXmlRegistryResponse { Status = status };
            byte[] wire = WritePart(regSer, reg, binary: false, canonicalize: false);
            var decodedReg = ReadPart(regSer, wire, binary: false).ShouldBeOfType<EbXmlRegistryResponse>();
            decodedReg.Status.ShouldBe(status);
        }

        // 4. XmlBinaryWriter / XmlBinaryReader round-trip for large 64 KiB Base64 payloads (ITI-39 element byte[] and ITI-80 [XmlText] byte[])
        var large39 = TefcaSyntheticFixtures.CreateIti39Response(65_536);
        byte[] binWire39 = WritePart(iti39Ser, large39, binary: true, canonicalize: false);
        var decodedBin39 = ReadPart(iti39Ser, binWire39, binary: true).ShouldBeOfType<Iti39RetrieveDocumentSetResponse>();
        decodedBin39.DocumentResponses[0].Document.ShouldBe(large39.DocumentResponses[0].Document);

        var large80 = TefcaSyntheticFixtures.CreateBenchmarkIti80Request(65_536);
        byte[] binWire80 = WritePart(iti80Ser, large80, binary: true, canonicalize: false);
        var decodedBin80 = ReadPart(iti80Ser, binWire80, binary: true).ShouldBeOfType<Iti80ProvideAndRegisterDocumentSetRequest>();
        decodedBin80.Documents[0].Content.ShouldBe(large80.Documents[0].Content);

        // 5. Direct streaming MessageHeader (contentsOnly: true) via CreateMessageHeaders
        var hdrPart = new CoreXmlWcfSerializer.PartInfo("homeCommunityBlock", typeof(XdrHomeCommunityBlock), 0, TefcaNamespaces.Xdr, TefcaNamespaces.Xdr);
        var hdrSer = new CoreXmlWcfSerializer(null, null, hasReturnValue: false, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), [hdrPart], isTypedMessage: false, spy);
        var hdrValue = new XdrHomeCommunityBlock { HomeCommunityId = "urn:oid:2.16.840.1.113883.3.9999.7" };
        MessageHeader[] headers = hdrSer.CreateMessageHeaders([hdrValue]);
        headers.ShouldHaveSingleItem();
        byte[] hdrWire;
        using (var ms = new MemoryStream())
        {
            using (var w = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                headers[0].WriteHeader(w, MessageVersion.Soap12WSAddressing10);
                w.Flush();
            }
            hdrWire = ms.ToArray();
        }
        string hdrXml = Encoding.UTF8.GetString(hdrWire);
        hdrXml.ShouldContain("urn:oid:2.16.840.1.113883.3.9999.7",Case.Sensitive);
        hdrXml.ShouldContain("homeCommunityBlock",Case.Sensitive);
    }

    private static byte[] WritePart(CoreXmlWcfSerializer serializer, object value, bool binary, bool canonicalize)
    {
        using var wire = new MemoryStream();
        using var c14n = new MemoryStream();
        using XmlDictionaryWriter writer = binary
            ? XmlDictionaryWriter.CreateBinaryWriter(wire, null, null, ownsStream: false)
            : XmlDictionaryWriter.CreateTextWriter(wire, Encoding.UTF8, ownsStream: false);
        if (canonicalize)
        {
            writer.WriteStartElement("Envelope", "http://www.w3.org/2003/05/soap-envelope");
            writer.StartCanonicalization(c14n, includeComments: false, inclusivePrefixes: null);
            serializer.SerializeBody(writer, null, [value]);
            writer.EndCanonicalization();
            writer.WriteEndElement();
        }
        else
        {
            serializer.SerializeBody(writer, null, [value]);
        }
        writer.Flush();
        return canonicalize ? c14n.ToArray() : wire.ToArray();
    }

    private static object ReadPart(CoreXmlWcfSerializer serializer, byte[] payload, bool binary)
    {
        using XmlDictionaryReader reader = binary
            ? XmlDictionaryReader.CreateBinaryReader(payload, XmlDictionaryReaderQuotas.Max)
            : XmlDictionaryReader.CreateTextReader(payload, XmlDictionaryReaderQuotas.Max);
        reader.MoveToContent();
        object[] outParams = new object[1];
        serializer.DeserializeBody(reader, outParams);
        return outParams[0];
    }

    private sealed class SpyTefcaContext(XmlSerializerContext inner) : XmlSerializerContext
    {
        public int TrySerializeCalls { get; private set; }
        public int TryDeserializeCalls { get; private set; }
        public override XmlTypeInfo GetTypeInfo(Type type) => inner.GetTypeInfo(type);
        public override bool TrySerialize(Type type, object value, CoreXmlWriter writer)
        {
            TrySerializeCalls++;
            return inner.TrySerialize(type, value, writer);
        }
        public override bool TryDeserialize(Type type, CoreXmlReader reader, out object value)
        {
            TryDeserializeCalls++;
            return inner.TryDeserialize(type, reader, out value);
        }
    }
}
