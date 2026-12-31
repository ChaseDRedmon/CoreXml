// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Mtom;
using CoreXml.Serialization;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using CoreWCF.Dispatcher;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

internal static class SoapConformanceNames
{
    internal const string Ns = "urn:example:stx:conformance";
    internal const string Soap11Ns = "http://schemas.xmlsoap.org/soap/envelope/";
    internal const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    internal const string Wsa10Ns = "http://www.w3.org/2005/08/addressing";
    internal const string Soap11ActorNext = "http://schemas.xmlsoap.org/soap/actor/next";
    internal const string Soap12RoleNext = "http://www.w3.org/2003/05/soap-envelope/role/next";
    internal const string Soap12RoleUltimate = "http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver";
    internal const string Soap12RoleNone = "http://www.w3.org/2003/05/soap-envelope/role/none";
    internal const string Soap11EncodingNs = "http://schemas.xmlsoap.org/soap/encoding/";
    internal const string EchoAction = Ns + "/Echo";
    internal const string EchoReplyAction = Ns + "/EchoReply";
    internal const string FaultAction = Ns + "/TriggerFault";
    internal const string FaultReplyAction = Ns + "/TriggerFaultReply";
    internal const string FaultDetailAction = Ns + "/ConformanceFault";
    internal const string RoleAction = Ns + "/RoleProbe";
    internal const string RoleReplyAction = Ns + "/RoleProbeReply";
}

[System.Xml.Serialization.XmlRoot("ConformanceFaultDetail", Namespace = SoapConformanceNames.Ns)]
[XmlRoot("ConformanceFaultDetail", Namespace = SoapConformanceNames.Ns)]
public sealed class SoapConformanceFaultDetail
{
    [System.Xml.Serialization.XmlElement("Code", Namespace = SoapConformanceNames.Ns)]
    [XmlElement("Code", Namespace = SoapConformanceNames.Ns)]
    public string Code { get; set; }

    [System.Xml.Serialization.XmlElement("Detail", Namespace = SoapConformanceNames.Ns)]
    [XmlElement("Detail", Namespace = SoapConformanceNames.Ns)]
    public string Detail { get; set; }
}

[System.Xml.Serialization.XmlRoot("RelayTag", Namespace = SoapConformanceNames.Ns)]
[XmlRoot("RelayTag", Namespace = SoapConformanceNames.Ns)]
public sealed class SoapConformanceRelayHeader
{
    [System.Xml.Serialization.XmlElement("Label", Namespace = SoapConformanceNames.Ns)]
    [XmlElement("Label", Namespace = SoapConformanceNames.Ns)]
    public string Label { get; set; }
}

[System.Xml.Serialization.XmlRoot("ConformanceEchoPayload", Namespace = SoapConformanceNames.Ns)]
[XmlRoot("ConformanceEchoPayload", Namespace = SoapConformanceNames.Ns)]
public sealed class SoapConformanceEchoPayload
{
    [System.Xml.Serialization.XmlElement("Text", Namespace = SoapConformanceNames.Ns)]
    [XmlElement("Text", Namespace = SoapConformanceNames.Ns)]
    public string Text { get; set; }
}

[XmlSerializable(typeof(SoapConformanceEchoPayload))]
[XmlSerializable(typeof(SoapConformanceFaultDetail))]
[XmlSerializable(typeof(SoapConformanceRelayHeader))]
public sealed partial class SoapConformanceXmlContext : XmlSerializerContext;

[MessageContract(IsWrapped = false)]
public sealed class SoapConformanceRoleRequest
{
    [MessageHeader(Name = "NextHop", Namespace = SoapConformanceNames.Ns, Actor = SoapConformanceNames.Soap12RoleNext, MustUnderstand = true, Relay = true)]
    public SoapConformanceRelayHeader NextHop12 { get; set; }

    [MessageHeader(Name = "NextHop11", Namespace = SoapConformanceNames.Ns, Actor = SoapConformanceNames.Soap11ActorNext, MustUnderstand = true)]
    public SoapConformanceRelayHeader NextHop11 { get; set; }

    [MessageHeader(Name = "UltimateTag", Namespace = SoapConformanceNames.Ns, MustUnderstand = true)]
    public SoapConformanceRelayHeader UltimateTag { get; set; }

    [MessageBodyMember(Name = "RolePayload", Namespace = SoapConformanceNames.Ns)]
    public string Payload { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class SoapConformanceRoleReply
{
    [MessageBodyMember(Name = "RoleAck", Namespace = SoapConformanceNames.Ns)]
    public string Ack { get; set; }
}

[ServiceContract(Namespace = SoapConformanceNames.Ns), XmlSerializerFormat]
public interface ISoapConformanceStockService
{
    [OperationContract(Action = SoapConformanceNames.RoleAction, ReplyAction = SoapConformanceNames.RoleReplyAction)]
    SoapConformanceRoleReply RoleProbe(SoapConformanceRoleRequest request);
}

[ServiceContract(Namespace = SoapConformanceNames.Ns), XmlSerializerFormat]
public interface ISoapConformanceReflectionService
{
    [UseCoreXml]
    [OperationContract(Action = SoapConformanceNames.EchoAction, ReplyAction = SoapConformanceNames.EchoReplyAction)]
    string Echo(SoapConformanceEchoPayload payload);

    [UseCoreXml(FormatFaults = true)]
    [OperationContract(Action = SoapConformanceNames.FaultAction, ReplyAction = SoapConformanceNames.FaultReplyAction)]
    [FaultContract(typeof(SoapConformanceFaultDetail), Action = SoapConformanceNames.FaultDetailAction, Name = "ConformanceFaultDetail", Namespace = SoapConformanceNames.Ns)]
    string TriggerFault(string reason);

    [UseCoreXml]
    [OperationContract(Action = SoapConformanceNames.RoleAction, ReplyAction = SoapConformanceNames.RoleReplyAction)]
    SoapConformanceRoleReply RoleProbe(SoapConformanceRoleRequest request);
}

[ServiceContract(Namespace = SoapConformanceNames.Ns), XmlSerializerFormat]
public interface ISoapConformanceGeneratedService
{
    [UseCoreXml(typeof(SoapConformanceXmlContext))]
    [OperationContract(Action = SoapConformanceNames.EchoAction, ReplyAction = SoapConformanceNames.EchoReplyAction)]
    string Echo(SoapConformanceEchoPayload payload);

    [UseCoreXml(typeof(SoapConformanceXmlContext), FormatFaults = true)]
    [OperationContract(Action = SoapConformanceNames.FaultAction, ReplyAction = SoapConformanceNames.FaultReplyAction)]
    [FaultContract(typeof(SoapConformanceFaultDetail), Action = SoapConformanceNames.FaultDetailAction, Name = "ConformanceFaultDetail", Namespace = SoapConformanceNames.Ns)]
    string TriggerFault(string reason);

    [UseCoreXml(typeof(SoapConformanceXmlContext))]
    [OperationContract(Action = SoapConformanceNames.RoleAction, ReplyAction = SoapConformanceNames.RoleReplyAction)]
    SoapConformanceRoleReply RoleProbe(SoapConformanceRoleRequest request);
}

public sealed class SoapConformanceTracker
{
    private int _invocations;
    public int Invocations => Volatile.Read(ref _invocations);
    public string LastEchoText { get; set; }
    public string LastNext12 { get; set; }
    public string LastNext11 { get; set; }
    public string LastUltimate { get; set; }

    public void Record() => Interlocked.Increment(ref _invocations);
}

public sealed class SoapConformanceService(SoapConformanceTracker tracker)
    : ISoapConformanceStockService, ISoapConformanceReflectionService, ISoapConformanceGeneratedService
{
    public string Echo(SoapConformanceEchoPayload payload)
    {
        tracker.Record();
        tracker.LastEchoText = payload?.Text;
        return "echo:" + (payload?.Text ?? string.Empty);
    }

    public string TriggerFault(string reason)
    {
        tracker.Record();
        throw new FaultException<SoapConformanceFaultDetail>(
            new SoapConformanceFaultDetail { Code = "ERR_CONFORMANCE", Detail = "detail:" + reason },
            new FaultReason(new FaultReasonText("Conformance fault: " + reason, "en-US")),
            FaultCode.CreateSenderFaultCode("BadInput", SoapConformanceNames.Ns),
            SoapConformanceNames.FaultDetailAction);
    }

    public SoapConformanceRoleReply RoleProbe(SoapConformanceRoleRequest request)
    {
        tracker.Record();
        tracker.LastNext12 = request.NextHop12?.Label;
        tracker.LastNext11 = request.NextHop11?.Label;
        tracker.LastUltimate = request.UltimateTag?.Label;
        return new SoapConformanceRoleReply
        {
            Ack = string.Create(CultureInfo.InvariantCulture, $"{request.Payload}|n12={request.NextHop12?.Label}|n11={request.NextHop11?.Label}|ult={request.UltimateTag?.Label}"),
        };
    }
}

internal sealed class SoapConformanceProtocolFaultBehavior : IServiceBehavior, IErrorHandler
{
    public void Validate(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase) { }

    public void AddBindingParameters(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase,
        Collection<ServiceEndpoint> endpoints, BindingParameterCollection bindingParameters) { }

    public void ApplyDispatchBehavior(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
    {
        foreach (ChannelDispatcher dispatcher in serviceHostBase.ChannelDispatchers.OfType<ChannelDispatcher>())
            dispatcher.ErrorHandlers.Add(this);
    }

    public void ProvideFault(Exception error, MessageVersion version, ref Message fault)
    {
        if (fault is null && FaultConverter.GetDefaultFaultConverter(version).TryCreateFaultMessage(error, out Message result))
            fault = result;
    }

    public bool HandleError(Exception error) => false;
}

[XmlRoot("MtomBlobDoc", Namespace = SoapConformanceNames.Ns)]
public sealed class SoapConformanceMtomDoc
{
    [XmlAttribute("id")]
    public string Id { get; set; }

    [XmlText]
    public Stream Content { get; set; }
}

[XmlSerializable(typeof(SoapConformanceMtomDoc))]
public sealed partial class SoapConformanceMtomContext : XmlSerializerContext;

[ServiceContract(Namespace = SoapConformanceNames.Ns), XmlSerializerFormat]
public interface ISoapConformanceMtomService
{
    [UseCoreXml(typeof(SoapConformanceMtomContext))]
    [OperationContract(Action = SoapConformanceNames.Ns + "/UploadMtom", ReplyAction = SoapConformanceNames.Ns + "/UploadMtomReply")]
    SoapConformanceMtomDoc Upload(SoapConformanceMtomDoc doc);
}

public sealed class SoapConformanceMtomService(SoapConformanceTracker tracker) : ISoapConformanceMtomService
{
    public SoapConformanceMtomDoc Upload(SoapConformanceMtomDoc doc)
    {
        tracker.Record();
        using Stream incoming = doc.Content;
        using var ms = new MemoryStream();
        incoming?.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        return new SoapConformanceMtomDoc
        {
            Id = doc.Id,
            Content = new MemoryStream(bytes, writable: false),
        };
    }
}

public sealed class SoapSecurityAndProtocolConformanceTests
{
    private static readonly XNamespace Soap11 = SoapConformanceNames.Soap11Ns;
    private static readonly XNamespace Soap12 = SoapConformanceNames.Soap12Ns;
    private static readonly XNamespace Wsa10 = SoapConformanceNames.Wsa10Ns;
    private static readonly XNamespace App = SoapConformanceNames.Ns;

    private static IWebHost StartSoapHost(SoapConformanceTracker tracker, out string baseAddress)
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddSingleton(tracker);
                services.AddSingleton<IServiceBehavior, SoapConformanceProtocolFaultBehavior>();
                services.AddTransient<SoapConformanceService>();
                services.AddServiceModelServices();
            })
            .Configure(app => app.UseServiceModel(builder =>
            {
                builder.AddService<SoapConformanceService>();

                var soap11Binding = new BasicHttpBinding(BasicHttpSecurityMode.None);
                var soap12WsaBinding = new CustomBinding(
                    new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                    new HttpTransportBindingElement());
                var soap12NoneBinding = new CustomBinding(
                    new TextMessageEncodingBindingElement(MessageVersion.Soap12, Encoding.UTF8),
                    new HttpTransportBindingElement());

                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceReflectionService>(soap11Binding, "/soap11/reflection");
                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceGeneratedService>(soap11Binding, "/soap11/generated");
                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceStockService>(soap12WsaBinding, "/soap12/stock");
                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceReflectionService>(soap12WsaBinding, "/soap12/reflection");
                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceGeneratedService>(soap12WsaBinding, "/soap12/generated");
                builder.AddServiceEndpoint<SoapConformanceService, ISoapConformanceReflectionService>(soap12NoneBinding, "/soap12plain/reflection");
            }))
            .Build();
        host.Start();
        baseAddress = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        return host;
    }

    private static HttpClient CreateConformanceClient(string baseAddress, int timeoutSeconds = 15)
    {
        // Conformance tests intentionally send faulting/DTD/streamed-MTOM requests that cause
        // Kestrel to close or reset HTTP/1.1 connections; disable client-side connection pooling
        // without sending Connection: close so later requests never race a server-side close
        // ("Connection reset by peer") and CoreWCF fault responses are never truncated.
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };
    }

    private static async Task<HttpResponseMessage> SendRawSoapAsync(
        HttpClient client,
        string path,
        string xml,
        bool soap12,
        string action = SoapConformanceNames.EchoAction)
    {
        var uri = new Uri(client.BaseAddress, path);
        var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(xml, Encoding.UTF8, soap12 ? "application/soap+xml" : "text/xml"),
        };
        if (soap12 && !string.IsNullOrEmpty(action))
        {
            req.Content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        }
        else if (!soap12)
        {
            req.Headers.Add("SOAPAction", $"\"{action}\"");
        }
        return await client.SendAsync(req);
    }

    private static string BuildValidSoap(
        string endpointAbsoluteUri,
        bool soap12,
        string extraHeaders = "",
        string bodyInner = null,
        string action = SoapConformanceNames.EchoAction,
        bool includeWsa = true)
    {
        string envNs = soap12 ? SoapConformanceNames.Soap12Ns : SoapConformanceNames.Soap11Ns;
        string wsaHeaders = soap12 && includeWsa
            ? $"""<a:Action s:mustUnderstand="1">{action}</a:Action><a:To s:mustUnderstand="1">{endpointAbsoluteUri}</a:To>"""
            : string.Empty;
        string body = bodyInner ?? $"""<p:Echo><p:payload><p:Text>hello</p:Text></p:payload></p:Echo>""";
        return $"""
            <s:Envelope xmlns:s="{envNs}" xmlns:a="{SoapConformanceNames.Wsa10Ns}" xmlns:p="{SoapConformanceNames.Ns}">
              <s:Header>{wsaHeaders}{extraHeaders}</s:Header>
              <s:Body>{body}</s:Body>
            </s:Envelope>
            """;
    }

    private static XName ResolveQName(XElement context, string value)
    {
        int idx = value.IndexOf(':', StringComparison.Ordinal);
        return idx < 0
            ? context.GetDefaultNamespace() + value
            : context.GetNamespaceOfPrefix(value[..idx]) + value[(idx + 1)..];
    }

    private static bool IsClientOrServerError(HttpStatusCode status) => (int)status is >= 400 and <= 599;
    [TestCase(false,"/soap11/reflection")]
    [TestCase(false,"/soap11/generated")]
    [TestCase(true,"/soap12/reflection")]
    [TestCase(true,"/soap12/generated")]
    public async Task DoctypeInjection_InSoap11AndSoap12_IsRejectedWithZeroInvocations(bool soap12, string path)
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        string valid = BuildValidSoap(baseAddress + path, soap12);
        string[] dtdPayloads =
        [
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><!DOCTYPE Envelope [<!ENTITY xxe \"secret\">]>" + valid,
            "<!DOCTYPE s:Envelope SYSTEM \"http://127.0.0.1:1/evil.dtd\">" + valid,
            "<!DOCTYPE s:Envelope [<!ENTITY a \"1234567890\"><!ENTITY b \"&a;&a;&a;&a;\">]>" + valid.Replace("hello", "&b;", StringComparison.Ordinal),
        ];

        foreach (string payload in dtdPayloads)
        {
            int before = tracker.Invocations;
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path, payload, soap12);
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"DTD soap12={soap12} status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue($"Expected HTTP 4xx/5xx for DOCTYPE injection, got {(int)resp.StatusCode}: {wire}");
            tracker.Invocations.ShouldBe(before);
        }

        // Control: valid request succeeds after rejected DTD requests
        using HttpResponseMessage ok = await SendRawSoapAsync(client, path, valid, soap12);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        tracker.Invocations.ShouldBe(1);
    }
    [TestCase(false,"/soap11/reflection")]
    [TestCase(true,"/soap12/reflection")]
    public async Task ProcessingInstructions_InSoap11AndSoap12_EnforceExactProtocolBehavior(bool soap12, string path)
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        string valid = BuildValidSoap(baseAddress + path, soap12);

        // 1. PI in XML prolog before <s:Envelope> (SOAP 1.1 §3 / SOAP 1.2 §5: prohibited -> 400 Bad Request, 0 calls)
        string prologPi = "<?xml version=\"1.0\" encoding=\"utf-8\"?><?target-pi data?>" + valid;
        int beforeProlog = tracker.Invocations;
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, path, prologPi, soap12))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"PI-prolog soap12={soap12} status={(int)resp.StatusCode} calls={tracker.Invocations - beforeProlog} body={wire}");
            resp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            tracker.Invocations.ShouldBe(beforeProlog);
        }

        // 2. PI inside <s:Body> payload element -> rejected with SOAP Client/Sender fault and 0 calls
        string bodyPi = valid.Replace("<p:Text>hello</p:Text>", "<p:Text>he<?evil-pi injected?>llo</p:Text>", StringComparison.Ordinal);
        int beforeBody = tracker.Invocations;
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, path, bodyPi, soap12))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"PI-body soap12={soap12} status={(int)resp.StatusCode} calls={tracker.Invocations - beforeBody} body={wire}");
            resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(beforeBody);
        }
    }
    [TestCase(false,"/soap11/reflection")]
    [TestCase(true,"/soap12/reflection")]
    public async Task UnqualifiedSoapHeaderElement_BehaviorIsValidatedCleanly(bool soap12, string path)
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // Optional unqualified header element <Unqualified/> in <s:Header> -> ignored by CoreWCF (200 OK, 1 call)
        string envOpt = BuildValidSoap(baseAddress + path, soap12, extraHeaders: "<Unqualified>x</Unqualified>");
        int beforeOpt = tracker.Invocations;
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, path, envOpt, soap12))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"Unqualified-optional soap12={soap12} status={(int)resp.StatusCode} calls={tracker.Invocations - beforeOpt} body={wire}");
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            tracker.Invocations.ShouldBe(beforeOpt + 1);
        }

        // Mandatory unqualified header element <Unqualified s:mustUnderstand="1"/> MUST ALWAYS fault with MustUnderstand and 0 invocations
        string envMust = BuildValidSoap(baseAddress + path, soap12, extraHeaders: "<Unqualified s:mustUnderstand=\"1\">x</Unqualified>");
        int beforeMust = tracker.Invocations;
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, path, envMust, soap12))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"Unqualified-mustUnderstand soap12={soap12} status={(int)resp.StatusCode} calls={tracker.Invocations - beforeMust} body={wire}");
            resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(beforeMust);
            XNamespace env = soap12 ? Soap12 : Soap11;
            XElement root = XElement.Parse(wire);
            XElement fault = root.Element(env + "Body").Elements(env + "Fault").ShouldHaveSingleItem();
            XElement codeElem = soap12 ? fault.Element(Soap12 + "Code").Element(Soap12 + "Value") : fault.Element("faultcode");
            ResolveQName(codeElem, codeElem.Value).ShouldBe(env + "MustUnderstand");
        }
    }

    [Test]
    public async Task VersionMismatch_CrossVersionAndUnknownEnvelopeNamespace_FaultWithZeroInvocations()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // 1. SOAP 1.1 envelope sent to SOAP 1.2 endpoint (with SOAP 1.2 Content-Type so it reaches envelope reader)
        string soap11Xml = BuildValidSoap(baseAddress + "/soap12/reflection", soap12: false);
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, "/soap12/reflection", soap11Xml, soap12: true))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"1.1->1.2 status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue();
            tracker.Invocations.ShouldBe(0);
            if (!string.IsNullOrWhiteSpace(wire))
            {
                XElement root = XElement.Parse(wire);
                XElement fault = root.Descendants(Soap12 + "Fault").SingleOrDefault();
                if (fault is not null)
                {
                    XElement codeVal = fault.Element(Soap12 + "Code")?.Element(Soap12 + "Value");
                    codeVal.ShouldNotBeNull();
                    ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap12 + "VersionMismatch");
                }
            }
        }

        // 2. SOAP 1.2 envelope sent to SOAP 1.1 endpoint (with text/xml Content-Type)
        string soap12Xml = BuildValidSoap(baseAddress + "/soap11/reflection", soap12: true);
        using (HttpResponseMessage resp = await SendRawSoapAsync(client, "/soap11/reflection", soap12Xml, soap12: false))
        {
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"1.2->1.1 status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue();
            tracker.Invocations.ShouldBe(0);
            if (!string.IsNullOrWhiteSpace(wire))
            {
                XElement root = XElement.Parse(wire);
                XElement fault = root.Descendants(Soap11 + "Fault").SingleOrDefault();
                if (fault is not null)
                {
                    XElement codeVal = fault.Element("faultcode");
                    codeVal.ShouldNotBeNull();
                    ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap11 + "VersionMismatch");
                }
            }
        }

        // 3. Unknown <Envelope> namespace sent to both SOAP 1.1 and SOAP 1.2 endpoints
        const string unknownEnv = """
            <s:Envelope xmlns:s="urn:example:unknown-soap-version">
              <s:Header/>
              <s:Body><Echo xmlns="urn:example:stx:conformance"><payload><Text>hi</Text></payload></Echo></s:Body>
            </s:Envelope>
            """;

        foreach ((bool is12, string path) in new[] { (false, "/soap11/reflection"), (true, "/soap12/reflection") })
        {
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path, unknownEnv, soap12: is12);
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"UnknownNS soap12={is12} status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue();
            tracker.Invocations.ShouldBe(0);
        }
    }
    [TestCase(false,"/soap11/reflection")]
    [TestCase(false,"/soap11/generated")]
    [TestCase(true,"/soap12/reflection")]
    [TestCase(true,"/soap12/generated")]
    [TestCase(true,"/soap12plain/reflection")]
    public async Task EnvelopeStructureViolations_OutOfOrderDuplicateBodyTrailingElement_RejectedWithZeroInvocations(bool soap12, string path)
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress, timeoutSeconds: 5);

        string envNs = soap12 ? SoapConformanceNames.Soap12Ns : SoapConformanceNames.Soap11Ns;
        bool includeWsa = soap12 && !path.Contains("soap12plain", StringComparison.Ordinal);
        string wsa = includeWsa
            ? $"""<a:Action s:mustUnderstand="1">{SoapConformanceNames.EchoAction}</a:Action><a:To s:mustUnderstand="1">{baseAddress}{path}</a:To><a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID><a:ReplyTo><a:Address>http://www.w3.org/2005/08/addressing/anonymous</a:Address></a:ReplyTo>"""
            : string.Empty;
        const string bodyContent = "<p:Echo><p:payload><p:Text>bad</p:Text></p:payload></p:Echo>";

        // 1. Out-of-order <s:Body> before <s:Header>
        string bodyBeforeHeader = $"""
            <s:Envelope xmlns:s="{envNs}" xmlns:a="{SoapConformanceNames.Wsa10Ns}" xmlns:p="{SoapConformanceNames.Ns}">
              <s:Body>{bodyContent}</s:Body>
              <s:Header>{wsa}</s:Header>
            </s:Envelope>
            """;

        // 2. Duplicate <s:Body> elements
        string duplicateBody = $"""
            <s:Envelope xmlns:s="{envNs}" xmlns:a="{SoapConformanceNames.Wsa10Ns}" xmlns:p="{SoapConformanceNames.Ns}">
              <s:Header>{wsa}</s:Header>
              <s:Body>{bodyContent}</s:Body>
              <s:Body>{bodyContent}</s:Body>
            </s:Envelope>
            """;

        // 3. Trailing spurious element outside <s:Body> inside <s:Envelope>
        string trailingElement = $"""
            <s:Envelope xmlns:s="{envNs}" xmlns:a="{SoapConformanceNames.Wsa10Ns}" xmlns:p="{SoapConformanceNames.Ns}">
              <s:Header>{wsa}</s:Header>
              <s:Body>{bodyContent}</s:Body>
              <p:SpuriousTrailing>attacker</p:SpuriousTrailing>
            </s:Envelope>
            """;

        foreach ((string name, string xml) in new[]
        {
            ("duplicate-body", duplicateBody),
            ("trailing-element", trailingElement),
            ("body-before-header", bodyBeforeHeader),
        })
        {
            int before = tracker.Invocations;
            // On SOAP 1.2 + WS-Addressing, omit the HTTP Content-Type action parameter for body-before-header
            // so CoreWCF rejects cleanly via missing/misplaced header without triggering CoreWCF 1.9.2's
            // ActionMismatchAddressingException channel-pump abort hang.
            string httpAction = includeWsa && string.Equals(name, "body-before-header", StringComparison.Ordinal)
                ? string.Empty
                : SoapConformanceNames.EchoAction;
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path, xml, soap12, httpAction);
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"Structure/{name} soap12={soap12} path={path} status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue($"Expected error for {name} on {path}, got {(int)resp.StatusCode}: {wire}");
            tracker.Invocations.ShouldBe(before);
        }
    }

    [Test]
    public async Task MustUnderstand_Soap12AndSoap11_LexicalEquivalenceShortCircuitingAndInvalidValues()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // --- SOAP 1.2 ---
        string path12 = "/soap12/generated";
        foreach (string truthy in new[] { "true", "1" })
        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path12, soap12: true,
                extraHeaders: $"""<p:UnknownMandatory s:mustUnderstand="{truthy}">x</p:UnknownMandatory>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path12, xml, soap12: true);
            string wire = await resp.Content.ReadAsStringAsync();
            resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(before);

            XElement root = XElement.Parse(wire);
            XElement fault = root.Element(Soap12 + "Body").Elements(Soap12 + "Fault").ShouldHaveSingleItem();
            XElement codeVal = fault.Element(Soap12 + "Code").Element(Soap12 + "Value");
            ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap12 + "MustUnderstand");
            XElement notUnderstood = root.Element(Soap12 + "Header").Elements(Soap12 + "NotUnderstood").ShouldHaveSingleItem();
            ResolveQName(notUnderstood, (string)notUnderstood.Attribute("qname")).ShouldBe(App + "UnknownMandatory");
        }

        foreach (string falsy in new[] { "false", "0" })
        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path12, soap12: true,
                extraHeaders: $"""<p:UnknownOptional s:mustUnderstand="{falsy}">x</p:UnknownOptional>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path12, xml, soap12: true);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            tracker.Invocations.ShouldBe(before + 1);
        }

        foreach (string invalid in new[] { "maybe", "2" })
        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path12, soap12: true,
                extraHeaders: $"""<p:BadMu s:mustUnderstand="{invalid}">x</p:BadMu>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path12, xml, soap12: true);
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"SOAP12 invalid mustUnderstand={invalid} status={(int)resp.StatusCode} body={wire}");
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue();
            tracker.Invocations.ShouldBe(before);
        }

        // --- SOAP 1.1 ---
        string path11 = "/soap11/generated";
        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path11, soap12: false,
                extraHeaders: """<p:UnknownMandatory s:mustUnderstand="1">x</p:UnknownMandatory>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path11, xml, soap12: false);
            string wire = await resp.Content.ReadAsStringAsync();
            resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(before);

            XElement root = XElement.Parse(wire);
            XElement fault = root.Element(Soap11 + "Body").Elements(Soap11 + "Fault").ShouldHaveSingleItem();
            XElement codeVal = fault.Element("faultcode");
            ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap11 + "MustUnderstand");
        }

        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path11, soap12: false,
                extraHeaders: """<p:UnknownOptional s:mustUnderstand="0">x</p:UnknownOptional>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path11, xml, soap12: false);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            tracker.Invocations.ShouldBe(before + 1);
        }

        {
            int before = tracker.Invocations;
            string xml = BuildValidSoap(baseAddress + path11, soap12: false,
                extraHeaders: """<p:BadMu s:mustUnderstand="maybe">x</p:BadMu>""");
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path11, xml, soap12: false);
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue();
            tracker.Invocations.ShouldBe(before);
        }
    }

    [Test]
    public async Task ActorsRolesAndRelay_Soap11Next_Soap12NextUltimateNoneAndRelay()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // 1. SOAP 1.1: actor=".../actor/next" consumed by NextHop11 + optional foreign actor ignored cleanly
        string soap11Path = "/soap11/generated";
        string soap11Xml = BuildValidSoap(
            baseAddress + soap11Path,
            soap12: false,
            extraHeaders:
                $"""<p:NextHop11 s:actor="{SoapConformanceNames.Soap11ActorNext}" s:mustUnderstand="1"><p:Label>hop11</p:Label></p:NextHop11>""" +
                $"""<p:UltimateTag s:mustUnderstand="1"><p:Label>ult11</p:Label></p:UltimateTag>""" +
                """<p:ForeignOnly s:actor="urn:example:other-intermediary" s:mustUnderstand="0">ignore-me</p:ForeignOnly>""",
            bodyInner: "<p:RolePayload>payload11</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);

        using (HttpResponseMessage resp11 = await SendRawSoapAsync(client, soap11Path, soap11Xml, soap12: false, SoapConformanceNames.RoleAction))
        {
            string wire11 = await resp11.Content.ReadAsStringAsync();
            (resp11.StatusCode == HttpStatusCode.OK).ShouldBeTrue($"SOAP 1.1 role probe failed: {(int)resp11.StatusCode} {wire11}");
            tracker.LastNext11.ShouldBe("hop11");
            tracker.LastUltimate.ShouldBe("ult11");
        }

        // 1b. SOAP 1.1: unknown mandatory header targeted at actor=".../actor/next" MUST fault with MustUnderstand and 0 invocations
        int beforeSoap11NextFault = tracker.Invocations;
        string soap11UnknownNext = BuildValidSoap(
            baseAddress + soap11Path,
            soap12: false,
            extraHeaders: $"""<p:UnknownNext11 s:actor="{SoapConformanceNames.Soap11ActorNext}" s:mustUnderstand="1">fail</p:UnknownNext11>""",
            bodyInner: "<p:RolePayload>should-not-run</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);

        using (HttpResponseMessage resp11Fault = await SendRawSoapAsync(client, soap11Path, soap11UnknownNext, soap12: false, SoapConformanceNames.RoleAction))
        {
            string wire = await resp11Fault.Content.ReadAsStringAsync();
            resp11Fault.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(beforeSoap11NextFault);
            XElement root = XElement.Parse(wire);
            XElement codeVal = root.Element(Soap11 + "Body").Element(Soap11 + "Fault").Element("faultcode");
            ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap11 + "MustUnderstand");
        }

        // 2. SOAP 1.2: role=".../role/next" (with relay="true"), role=".../role/ultimateReceiver" (with relay="false"),
        //    and role=".../role/none" (never processed by STX PartInfo.FindHeader even when local name matches a declared header!).
        string soap12Path = "/soap12/generated";
        string soap12Xml = BuildValidSoap(
            baseAddress + soap12Path,
            soap12: true,
            extraHeaders:
                $"""<p:NextHop s:role="{SoapConformanceNames.Soap12RoleNext}" s:mustUnderstand="true" s:relay="true"><p:Label>hop12</p:Label></p:NextHop>""" +
                $"""<p:UltimateTag s:role="{SoapConformanceNames.Soap12RoleUltimate}" s:mustUnderstand="1" s:relay="false"><p:Label>ult12</p:Label></p:UltimateTag>""" +
                $"""<p:UltimateTag s:role="{SoapConformanceNames.Soap12RoleNone}" s:mustUnderstand="0" s:relay="true"><p:Label>role-none-must-ignore</p:Label></p:UltimateTag>""",
            bodyInner: "<p:RolePayload>payload12</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);

        using (HttpResponseMessage resp12 = await SendRawSoapAsync(client, soap12Path, soap12Xml, soap12: true, SoapConformanceNames.RoleAction))
        {
            string wire12 = await resp12.Content.ReadAsStringAsync();
            (resp12.StatusCode == HttpStatusCode.OK).ShouldBeTrue($"SOAP 1.2 role/relay probe failed: {(int)resp12.StatusCode} {wire12}");
            tracker.LastNext12.ShouldBe("hop12");
            // role/none duplicate of UltimateTag was ignored (neither bound nor faulted as duplicate); ultimateReceiver won!
            tracker.LastUltimate.ShouldBe("ult12");
        }

        // 2b. Verify STX PartInfo.FindHeader strictly ignores role=".../role/none" even when mustUnderstand="1"
        {
            var part = new CoreXmlWcfSerializer.PartInfo("UltimateTag", typeof(SoapConformanceRelayHeader), 0, SoapConformanceNames.Ns, SoapConformanceNames.Ns);
            var headers = new MessageHeaders(MessageVersion.Soap12WSAddressing10)
            {
                MessageHeader.CreateHeader("UltimateTag", SoapConformanceNames.Ns, "ignored", mustUnderstand: true, actor: SoapConformanceNames.Soap12RoleNone, relay: false),
            };
            part.FindHeader(headers).ShouldBe(-1);
        }

        // 2c. Document and compare stock CoreWCF 1.9.2 vs STX behavior for role=".../role/none" with s:mustUnderstand="1":
        //     CoreWCF 1.9.2's MustUnderstandBehavior validates all non-understood headers regardless of role/none
        //     on BOTH stock and STX endpoints (parity verified below).
        string roleNoneMustUnderstandStock = BuildValidSoap(
            baseAddress + "/soap12/stock",
            soap12: true,
            extraHeaders: $"""<p:NeverProcessed s:role="{SoapConformanceNames.Soap12RoleNone}" s:mustUnderstand="1" s:relay="true">must-ignore</p:NeverProcessed>""",
            bodyInner: "<p:RolePayload>role-none-mu</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);
        string roleNoneMustUnderstandStx = BuildValidSoap(
            baseAddress + soap12Path,
            soap12: true,
            extraHeaders: $"""<p:NeverProcessed s:role="{SoapConformanceNames.Soap12RoleNone}" s:mustUnderstand="1" s:relay="true">must-ignore</p:NeverProcessed>""",
            bodyInner: "<p:RolePayload>role-none-mu</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);

        using HttpResponseMessage stockRoleNoneResp = await SendRawSoapAsync(client, "/soap12/stock", roleNoneMustUnderstandStock, soap12: true, SoapConformanceNames.RoleAction);
        using HttpResponseMessage stxRoleNoneResp = await SendRawSoapAsync(client, soap12Path, roleNoneMustUnderstandStx, soap12: true, SoapConformanceNames.RoleAction);
        TestContext.Out.WriteLine($"role/none mustUnderstand=1: stock={(int)stockRoleNoneResp.StatusCode} stx={(int)stxRoleNoneResp.StatusCode}");
        stxRoleNoneResp.StatusCode.ShouldBe(stockRoleNoneResp.StatusCode);

        // 3. SOAP 1.2: unknown mandatory header targeted at role=".../role/next" MUST fault with MustUnderstand and 0 invocations
        int beforeNextFault = tracker.Invocations;
        string soap12UnknownNext = BuildValidSoap(
            baseAddress + soap12Path,
            soap12: true,
            extraHeaders: $"""<p:UnknownNext s:role="{SoapConformanceNames.Soap12RoleNext}" s:mustUnderstand="true">fail</p:UnknownNext>""",
            bodyInner: "<p:RolePayload>should-not-run</p:RolePayload>",
            action: SoapConformanceNames.RoleAction);

        using (HttpResponseMessage respNextFault = await SendRawSoapAsync(client, soap12Path, soap12UnknownNext, soap12: true, SoapConformanceNames.RoleAction))
        {
            string wire = await respNextFault.Content.ReadAsStringAsync();
            respNextFault.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(beforeNextFault);
            XElement root = XElement.Parse(wire);
            XElement codeVal = root.Element(Soap12 + "Body").Element(Soap12 + "Fault").Element(Soap12 + "Code").Element(Soap12 + "Value");
            ResolveQName(codeVal, codeVal.Value).ShouldBe(Soap12 + "MustUnderstand");
        }
    }

    [Test]
    public async Task FaultStructures_Soap11VsSoap12_MatchRespectiveSpecifications()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // 1. SOAP 1.1 Fault structure: faultcode, faultstring, detail (no SOAP 1.2 Code/Reason/Detail)
        string req11 = BuildValidSoap(
            baseAddress + "/soap11/generated",
            soap12: false,
            bodyInner: "<p:TriggerFault><p:reason>soap11-check</p:reason></p:TriggerFault>",
            action: SoapConformanceNames.FaultAction);
        using (HttpResponseMessage resp11 = await SendRawSoapAsync(client, "/soap11/generated", req11, soap12: false, SoapConformanceNames.FaultAction))
        {
            resp11.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            string wire11 = await resp11.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine("SOAP 1.1 Fault: " + wire11);
            XElement root11 = XElement.Parse(wire11);
            root11.Name.ShouldBe(Soap11 + "Envelope");
            XElement fault11 = root11.Element(Soap11 + "Body").Elements(Soap11 + "Fault").ShouldHaveSingleItem();
            fault11.Element("faultcode").ShouldNotBeNull();
            fault11.Element("faultstring").ShouldNotBeNull();
            fault11.Element("faultstring").Value.ShouldContain("Conformance fault: soap11-check",Case.Sensitive);
            XElement detail11 = fault11.Element("detail");
            detail11.ShouldNotBeNull();
            XElement typed11 = detail11.Element(App + "ConformanceFaultDetail");
            typed11.ShouldNotBeNull();
            (typed11.Element(App + "Code")?.Value).ShouldBe("ERR_CONFORMANCE");
            (typed11.Element(App + "Detail")?.Value).ShouldBe("detail:soap11-check");
            fault11.Element(Soap12 + "Code").ShouldBeNull();
            fault11.Element(Soap12 + "Reason").ShouldBeNull();
        }

        // 2. SOAP 1.2 Fault structure: Code/Value, Code/Subcode/Value, Reason/Text[@xml:lang], Detail
        string req12 = BuildValidSoap(
            baseAddress + "/soap12/generated",
            soap12: true,
            bodyInner: "<p:TriggerFault><p:reason>soap12-check</p:reason></p:TriggerFault>",
            action: SoapConformanceNames.FaultAction);
        using (HttpResponseMessage resp12 = await SendRawSoapAsync(client, "/soap12/generated", req12, soap12: true, SoapConformanceNames.FaultAction))
        {
            resp12.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            string wire12 = await resp12.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine("SOAP 1.2 Fault: " + wire12);
            XElement root12 = XElement.Parse(wire12);
            root12.Name.ShouldBe(Soap12 + "Envelope");
            XElement fault12 = root12.Element(Soap12 + "Body").Elements(Soap12 + "Fault").ShouldHaveSingleItem();
            XElement code = fault12.Element(Soap12 + "Code");
            code.ShouldNotBeNull();
            ResolveQName(code.Element(Soap12 + "Value"), code.Element(Soap12 + "Value").Value).ShouldBe(Soap12 + "Sender");
            XElement subcodeVal = code.Element(Soap12 + "Subcode")?.Element(Soap12 + "Value");
            subcodeVal.ShouldNotBeNull();
            ResolveQName(subcodeVal, subcodeVal.Value).ShouldBe(App + "BadInput");
            XElement reasonText = fault12.Element(Soap12 + "Reason").Elements(Soap12 + "Text").ShouldHaveSingleItem();
            ((string)reasonText.Attribute(XNamespace.Xml + "lang")).ShouldBe("en-US");
            reasonText.Value.ShouldContain("Conformance fault: soap12-check",Case.Sensitive);
            XElement detail12 = fault12.Element(Soap12 + "Detail");
            detail12.ShouldNotBeNull();
            XElement typed12 = detail12.Element(App + "ConformanceFaultDetail");
            typed12.ShouldNotBeNull();
            (typed12.Element(App + "Code")?.Value).ShouldBe("ERR_CONFORMANCE");
            fault12.Element("faultcode").ShouldBeNull();
            fault12.Element("faultstring").ShouldBeNull();
        }

        // 3. SOAP 1.1 faultactor and SOAP 1.2 Node/Role via MessageFault wire serialization
        var fault11WithActor = MessageFault.CreateFault(
            FaultCode.CreateSenderFaultCode("Client", SoapConformanceNames.Ns),
            new FaultReason("actor-test"),
            new SoapConformanceFaultDetail { Code = "C1", Detail = "D1" },
            new DataContractSerializer(typeof(SoapConformanceFaultDetail)),
            actor: "urn:example:fault-actor",
            node: "urn:example:fault-node");
        using (Message msg11 = Message.CreateMessage(MessageVersion.Soap11, fault11WithActor, SoapConformanceNames.FaultDetailAction))
        {
            string xml11 = WriteMessageToString(msg11);
            XElement f11 = XElement.Parse(xml11).Element(Soap11 + "Body").Element(Soap11 + "Fault");
            (f11.Element("faultactor")?.Value).ShouldBe("urn:example:fault-actor");
        }
        using (Message msg12 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, fault11WithActor, SoapConformanceNames.FaultDetailAction))
        {
            string xml12 = WriteMessageToString(msg12);
            XElement f12 = XElement.Parse(xml12).Element(Soap12 + "Body").Element(Soap12 + "Fault");
            (f12.Element(Soap12 + "Node")?.Value).ShouldBe("urn:example:fault-node");
            (f12.Element(Soap12 + "Role")?.Value).ShouldBe("urn:example:fault-actor");
        }
    }

    [Test]
    public async Task MtomXop_NegativeAndBoundaryCases_AndSoap11RoundTrip()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = new WebHostBuilder()
            .UseKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, 0);
                // CoreWCF 1.9.2 wraps TransferMode.Streamed responses in BufferedStream and calls
                // synchronous Close() -> HttpResponseStream.Flush() in HttpOutput.CloseAsync().
                // Without AllowSynchronousIO, Flush() throws and triggers RequestContextBase.Abort(),
                // racing a TCP RST against Kestrel completing the chunked response.
                k.AllowSynchronousIO = true;
            })
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddSingleton(tracker);
                services.AddTransient<SoapConformanceMtomService>();
                services.AddServiceModelServices();
            })
            .Configure(app => app.UseServiceModel(builder =>
            {
                builder.AddService<SoapConformanceMtomService>();

                var mtom12 = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
                {
                    MtomThresholdBytes = 128,
                };
                var http12 = new HttpTransportBindingElement { TransferMode = TransferMode.Streamed };
                builder.AddServiceEndpoint<SoapConformanceMtomService, ISoapConformanceMtomService>(
                    new CustomBinding(mtom12, http12), "/mtom12");

                var mtom11 = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap11, Encoding.UTF8)
                {
                    MtomThresholdBytes = 128,
                };
                var http11 = new HttpTransportBindingElement { TransferMode = TransferMode.Streamed };
                builder.AddServiceEndpoint<SoapConformanceMtomService, ISoapConformanceMtomService>(
                    new CustomBinding(mtom11, http11), "/mtom11");
            }))
            .Build();
        host.Start();
        string baseAddress = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        using HttpClient client = CreateConformanceClient(baseAddress);

        string BuildMtomBody(string cid, bool soap12, string path, string prefix = "")
        {
            string envNs = soap12 ? SoapConformanceNames.Soap12Ns : SoapConformanceNames.Soap11Ns;
            string hdr = soap12
                ? $"""<s:Header><a:Action s:mustUnderstand="1">{SoapConformanceNames.Ns}/UploadMtom</a:Action><a:To s:mustUnderstand="1">{baseAddress}{path}</a:To></s:Header>"""
                : "<s:Header/>";
            return prefix +
                $"""<s:Envelope xmlns:s="{envNs}" xmlns:a="{SoapConformanceNames.Wsa10Ns}">{hdr}<s:Body>""" +
                $"""<Upload xmlns="{SoapConformanceNames.Ns}"><doc id="doc-1"><xop:Include xmlns:xop="http://www.w3.org/2004/08/xop/include" href="cid:{cid}"/></doc></Upload>""" +
                "</s:Body></s:Envelope>";
        }

        // 1. Dangling / missing cid: reference -> rejected cleanly (no 200 OK)
        {
            using var wire = new MemoryStream();
            string ct;
            using (var pkg = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", leaveOpen: true))
            {
                using (Stream root = pkg.OpenRootXmlStream())
                {
                    byte[] xmlBytes = Encoding.UTF8.GetBytes(BuildMtomBody("missing-cid@invalid", soap12: true, "/mtom12"));
                    root.Write(xmlBytes, 0, xmlBytes.Length);
                }
                pkg.Complete();
                ct = pkg.ContentTypeHeader;
            }
            using var content = new ByteArrayContent(wire.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", ct);
            using HttpResponseMessage resp = await client.PostAsync(new Uri(client.BaseAddress, "/mtom12"), content);
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue($"Expected error for dangling cid:, got {(int)resp.StatusCode}");
        }

        // 2. DTD inside MTOM root XML part -> rejected with 0 invocations
        {
            int before = tracker.Invocations;
            using var wire = new MemoryStream();
            string ct;
            using (var pkg = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", leaveOpen: true))
            {
                string cid = pkg.RegisterAttachment(new MemoryStream(new byte[256]), "application/octet-stream");
                using (Stream root = pkg.OpenRootXmlStream())
                {
                    byte[] xmlBytes = Encoding.UTF8.GetBytes(BuildMtomBody(cid, soap12: true, "/mtom12", prefix: "<!DOCTYPE s:Envelope [<!ENTITY x \"boom\">]>"));
                    root.Write(xmlBytes, 0, xmlBytes.Length);
                }
                pkg.Complete();
                ct = pkg.ContentTypeHeader;
            }
            using var content = new ByteArrayContent(wire.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", ct);
            using HttpResponseMessage resp = await client.PostAsync(new Uri(client.BaseAddress, "/mtom12"), content);
            IsClientOrServerError(resp.StatusCode).ShouldBeTrue($"Expected error for DTD in MTOM root, got {(int)resp.StatusCode}");
            tracker.Invocations.ShouldBe(before);
        }

        // 3. Unreferenced extra attachment alongside a valid referenced attachment -> service still receives exact referenced payload
        {
            byte[] realBytes = new byte[200];
            RandomNumberGenerator.Fill(realBytes);
            byte[] orphanBytes = new byte[200];
            Array.Fill(orphanBytes, (byte)0xEE);

            using var wire = new MemoryStream();
            string ct;
            using (var pkg = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", leaveOpen: true))
            {
                string realCid = pkg.RegisterAttachment(new MemoryStream(realBytes, writable: false), "application/octet-stream");
                _ = pkg.RegisterAttachment(new MemoryStream(orphanBytes, writable: false), "application/octet-stream");
                using (Stream root = pkg.OpenRootXmlStream())
                {
                    byte[] xmlBytes = Encoding.UTF8.GetBytes(BuildMtomBody(realCid, soap12: true, "/mtom12"));
                    root.Write(xmlBytes, 0, xmlBytes.Length);
                }
                pkg.Complete();
                ct = pkg.ContentTypeHeader;
            }
            using var content = new ByteArrayContent(wire.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", ct);
            using HttpResponseMessage resp = await client.PostAsync(new Uri(client.BaseAddress, "/mtom12"), content);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using Stream respStream = await resp.Content.ReadAsStreamAsync();
            using XmlMtomPackageReader respPkg = await XmlMtomPackageReader.ReadAsync(respStream, resp.Content.Headers.ContentType.ToString());
            string attCid = respPkg.AttachmentContentIds.ShouldHaveSingleItem();
            respPkg.Resolver.TryOpenAttachment(attCid, out Stream echoed).ShouldBeTrue();
            using (echoed)
            using (var ms = new MemoryStream())
            {
                await echoed.CopyToAsync(ms);
                ms.ToArray().ShouldBe(realBytes);
            }
        }

        // 4. MtomThresholdBytes boundary (threshold = 128): 127 bytes stays inline base64; 128 bytes externalizes as <xop:Include>
        {
            var bindingElem = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
            {
                MtomThresholdBytes = 128,
            };
            MessageEncoder encoder = bindingElem.CreateMessageEncoderFactory().Encoder;
            var bm = BufferManager.CreateBufferManager(1024 * 1024, 256 * 1024);

            byte[] belowThreshold = new byte[127];
            Array.Fill(belowThreshold, (byte)0x11);
            using (Message msgBelow = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new BinaryBodyWriter(belowThreshold)))
            {
                ArraySegment<byte> wireBelow = encoder.WriteMessage(msgBelow, 64 * 1024, bm, 0);
                string textBelow = Encoding.UTF8.GetString(wireBelow.Array, wireBelow.Offset, wireBelow.Count);
                textBelow.ShouldNotContain("<xop:Include",Case.Sensitive);
                textBelow.ShouldContain(Convert.ToBase64String(belowThreshold),Case.Sensitive);
                bm.ReturnBuffer(wireBelow.Array);
            }

            byte[] atThreshold = new byte[128];
            Array.Fill(atThreshold, (byte)0x22);
            using (Message msgAt = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new BinaryBodyWriter(atThreshold)))
            {
                ArraySegment<byte> wireAt = encoder.WriteMessage(msgAt, 64 * 1024, bm, 0);
                string textAt = Encoding.UTF8.GetString(wireAt.Array, wireAt.Offset, wireAt.Count);
                textAt.ShouldContain("<xop:Include",Case.Sensitive);
                bm.ReturnBuffer(wireAt.Array);
            }
        }

        // 5. SOAP 1.1 MTOM round-trip over Kestrel (start-info="text/xml" + SOAPAction header)
        {
            byte[] payload11 = new byte[512];
            RandomNumberGenerator.Fill(payload11);
            using var wire11 = new MemoryStream();
            string ct11;
            using (var pkg = new XmlMtomPackageWriter(wire11, startInfo: "text/xml", leaveOpen: true))
            {
                string cid = pkg.RegisterAttachment(new MemoryStream(payload11, writable: false), "application/octet-stream");
                using (Stream root = pkg.OpenRootXmlStream())
                {
                    byte[] xmlBytes = Encoding.UTF8.GetBytes(BuildMtomBody(cid, soap12: false, "/mtom11"));
                    root.Write(xmlBytes, 0, xmlBytes.Length);
                }
                pkg.Complete();
                ct11 = pkg.ContentTypeHeader;
            }
            using var req11 = new HttpRequestMessage(HttpMethod.Post, new Uri(client.BaseAddress, "/mtom11"))
            {
                Content = new ByteArrayContent(wire11.ToArray()),
            };
            req11.Content.Headers.TryAddWithoutValidation("Content-Type", ct11);
            req11.Headers.Add("SOAPAction", $"\"{SoapConformanceNames.Ns}/UploadMtom\"");
            using HttpResponseMessage resp11 = await client.SendAsync(req11);
            string respCt11 = resp11.Content.Headers.ContentType?.ToString() ?? string.Empty;
            (resp11.StatusCode == HttpStatusCode.OK).ShouldBeTrue($"SOAP 1.1 MTOM round-trip failed: {(int)resp11.StatusCode} {await resp11.Content.ReadAsStringAsync()}");
            XmlMtomPackageReader.IsMtomContentType(respCt11).ShouldBeTrue($"Expected SOAP 1.1 MTOM response, got '{respCt11}'");
            using Stream respStream11 = await resp11.Content.ReadAsStreamAsync();
            using XmlMtomPackageReader respPkg11 = await XmlMtomPackageReader.ReadAsync(respStream11, respCt11);
            string attCid11 = respPkg11.AttachmentContentIds.ShouldHaveSingleItem();
            respPkg11.Resolver.TryOpenAttachment(attCid11, out Stream echoed11).ShouldBeTrue();
            using (echoed11)
            using (var ms = new MemoryStream())
            {
                await echoed11.CopyToAsync(ms);
                ms.ToArray().ShouldBe(payload11);
            }
        }
    }

    [Test]
    public async Task SoapEncodingInboundWire_EncodingStyleAndHrefIdMultiRef_HandledSafely()
    {
        var tracker = new SoapConformanceTracker();
        using IWebHost host = StartSoapHost(tracker, out string baseAddress);
        using HttpClient client = CreateConformanceClient(baseAddress);

        // SOAP 1.1 Section 5 encodingStyle + multi-ref href="#ref1" targeting a sibling <multiRef id="ref1"> inside <s:Body>.
        // Document/literal STX endpoints do NOT resolve SOAP-ENC multi-ref graphs; verify they either reject with a fault
        // or never dereference the out-of-band multiRef element into payload.Text.
        string multiRefSoap11 = $"""
            <s:Envelope xmlns:s="{SoapConformanceNames.Soap11Ns}"
                        xmlns:soapenc="{SoapConformanceNames.Soap11EncodingNs}"
                        xmlns:p="{SoapConformanceNames.Ns}"
                        s:encodingStyle="{SoapConformanceNames.Soap11EncodingNs}">
              <s:Body>
                <p:Echo>
                  <p:payload href="#ref1"/>
                </p:Echo>
                <p:multiRef id="ref1" soapenc:root="0">
                  <p:Text>multiref-secret</p:Text>
                </p:multiRef>
              </s:Body>
            </s:Envelope>
            """;

        foreach (string path in new[] { "/soap11/reflection", "/soap11/generated" })
        {
            tracker.LastEchoText = null;
            int before = tracker.Invocations;
            using HttpResponseMessage resp = await SendRawSoapAsync(client, path, multiRefSoap11, soap12: false);
            string wire = await resp.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"SOAP-ENC {path} status={(int)resp.StatusCode} calls={tracker.Invocations - before} text={tracker.LastEchoText} body={wire}");
            resp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            tracker.Invocations.ShouldBe(before);
            Assert.That(tracker.LastEchoText, Is.Not.EqualTo("multiref-secret"));
            wire.ShouldContain("DeserializationFailed",Case.Sensitive);
        }
    }

    private static string WriteMessageToString(Message message)
    {
        using var ms = new MemoryStream();
        using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
        {
            message.WriteMessage(writer);
            writer.Flush();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private sealed class BinaryBodyWriter(byte[] data) : BodyWriter(isBuffered: true)
    {
        protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
        {
            writer.WriteStartElement("Blob", SoapConformanceNames.Ns);
            writer.WriteBase64(data, 0, data.Length);
            writer.WriteEndElement();
        }
    }
}
