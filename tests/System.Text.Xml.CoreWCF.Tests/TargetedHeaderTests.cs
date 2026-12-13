using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Serialization;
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
using Xunit;
using Xunit.Abstractions;

namespace System.Text.Xml.CoreWCF.Tests;

internal static class TargetRoles
{
    internal const string Ns = "urn:example:directory";
    internal const string Actor = "urn:example:receiver";
    internal const string Call = Ns + ":probe";
    internal const string Reply = Ns + ":receipt";
    internal const string Addressing = "http://www.w3.org/2005/08/addressing";
    internal const string Anonymous = Addressing + "/anonymous";
    internal const string Dispatcher = "http://schemas.microsoft.com/net/2005/12/windowscommunicationfoundation/dispatcher";
}

[System.Xml.Serialization.XmlRoot("Route", Namespace = TargetRoles.Ns)]
[XmlRoot("Route", Namespace = TargetRoles.Ns)]
public sealed class RouteHeader
{
    [System.Xml.Serialization.XmlElement("Code", Namespace = TargetRoles.Ns)]
    [XmlElement("Code", Namespace = TargetRoles.Ns)]
    public int Code { get; set; }
}

[XmlSerializable(typeof(RouteHeader))]
public sealed partial class RouteHeaderContext : XmlSerializerContext;

[MessageContract(IsWrapped = false)]
public sealed class TargetRequest
{
    [MessageHeader(Name = "Route", Namespace = TargetRoles.Ns, Actor = TargetRoles.Actor, MustUnderstand = true, Relay = true)]
    public RouteHeader Route { get; set; }

    [MessageBodyMember(Name = "Probe", Namespace = TargetRoles.Ns)]
    public string Probe { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class TargetReply
{
    [MessageHeader(Name = "Route", Namespace = TargetRoles.Ns, Actor = TargetRoles.Actor, MustUnderstand = true, Relay = true)]
    public RouteHeader Route { get; set; }

    [MessageBodyMember(Name = "Receipt", Namespace = TargetRoles.Ns)]
    public string Receipt { get; set; }
}

[ServiceContract(Namespace = TargetRoles.Ns), XmlSerializerFormat]
public interface IStockTarget
{
    [OperationContract(Action = TargetRoles.Call, ReplyAction = TargetRoles.Reply)]
    TargetReply RouteProbe(TargetRequest request);
}

[ServiceContract(Namespace = TargetRoles.Ns), XmlSerializerFormat]
public interface IReflectionTarget
{
    [UseSystemTextXml]
    [OperationContract(Action = TargetRoles.Call, ReplyAction = TargetRoles.Reply)]
    TargetReply RouteProbe(TargetRequest request);
}

[ServiceContract(Namespace = TargetRoles.Ns), XmlSerializerFormat]
public interface IGeneratedTarget
{
    [UseSystemTextXml(typeof(RouteHeaderContext))]
    [OperationContract(Action = TargetRoles.Call, ReplyAction = TargetRoles.Reply)]
    TargetReply RouteProbe(TargetRequest request);
}

public sealed class HeaderObservations
{
    internal int Invocations;
    internal string Action;
    internal string Destination;
    internal string ReplyTo;
    internal string MessageId;
    internal string[] Consumed;
}

public sealed class TargetService(HeaderObservations observed) : IStockTarget, IReflectionTarget, IGeneratedTarget
{
    public TargetReply RouteProbe(TargetRequest request)
    {
        MessageHeaders incoming = OperationContext.Current.IncomingMessageHeaders;
        observed.Action = incoming.Action;
        observed.Destination = incoming.To?.AbsoluteUri;
        observed.ReplyTo = incoming.ReplyTo is null or { IsAnonymous: true }
            ? TargetRoles.Anonymous : incoming.ReplyTo.Uri.AbsoluteUri;
        observed.MessageId = incoming.MessageId?.ToString();
        observed.Consumed = incoming.UnderstoodHeaders
            .Where(h => string.Equals(h.Name, "Route", StringComparison.Ordinal) && string.Equals(h.Namespace, TargetRoles.Ns, StringComparison.Ordinal)).Select(h => h.Actor).ToArray();
        Interlocked.Increment(ref observed.Invocations);
        return new TargetReply { Route = request.Route ?? new RouteHeader { Code = -1 }, Receipt = request.Probe };
    }
}

// Give CoreWCF's built-in protocol converter a chance only if the HTTP channel left the fault unset.
internal sealed class ProtocolFaultBehavior : IServiceBehavior, IErrorHandler
{
    public void Validate(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase) { }

    public void AddBindingParameters(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase,
        Collection<ServiceEndpoint> endpoints, BindingParameterCollection bindingParameters) { }

    public void ApplyDispatchBehavior(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
    {
        foreach (var dispatcher in serviceHostBase.ChannelDispatchers.OfType<ChannelDispatcher>())
            dispatcher.ErrorHandlers.Add(this);
    }

    public void ProvideFault(Exception error, MessageVersion version, ref Message fault)
    {
        if (fault is null && FaultConverter.GetDefaultFaultConverter(version).TryCreateFaultMessage(error, out Message result))
            fault = result;
    }

    public bool HandleError(Exception error) => false;
}

public sealed class TargetedHeaderTests(ITestOutputHelper output)
{
    private static readonly XNamespace App = TargetRoles.Ns;
    private static readonly XNamespace Wsa = TargetRoles.Addressing;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Live_service_compares_header_targeting_faults_and_correlation(bool addressed, bool protocolFaults)
    {
        var observed = new HeaderObservations();
        using IWebHost host = Host(addressed, observed, protocolFaults);
        string address = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };
        XNamespace env = (addressed ? EnvelopeVersion.Soap12 : EnvelopeVersion.Soap11).Namespace;
        string actor = addressed ? "role" : "actor";
        string Route(string role, string code, bool required) =>
            $"""<p:Route s:{actor}="{role}" s:mustUnderstand="{(required ? 1 : 0)}"><p:Code>{code}</p:Code></p:Route>""";
        string route = Route(TargetRoles.Actor, "42", true);
        string other = Route("urn:example:other", "91", false);

        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            bool stock = string.Equals(mode, "stock", StringComparison.Ordinal);
            if (!protocolFaults)
            {
                await SendAsync("unconfigured", route + """<p:Unrecognized s:mustUnderstand="1"/>""", expected: null);
                continue;
            }

            await SendAsync("known", route, expected: 42);
            await SendAsync("optional-unknown", route + "<p:Unrecognized/>", expected: 42, explicitReply: false);
            await SendAsync("foreign-first", other + route, expected: stock ? 91 : 42);
            await SendAsync("foreign-last", route + other, expected: 42);
            await SendAsync("foreign-only", other, expected: stock ? 91 : -1);
            await SendAsync("duplicate", route + Route(TargetRoles.Actor, "43", true), expected: stock ? 42 : null);
            await SendAsync("unknown-mandatory", route + """<p:Unrecognized s:mustUnderstand="1"/>""", expected: null);
            await SendAsync("malformed", Route(TargetRoles.Actor, "NaN", true), expected: null);

            async Task SendAsync(string label, string headers, int? expected, bool explicitReply = true)
            {
                var endpoint = new Uri(client.BaseAddress, mode);
                string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
                string replyTo = explicitReply ? $"<a:ReplyTo><a:Address>{TargetRoles.Anonymous}</a:Address></a:ReplyTo>" : "";
                string maps = addressed ? $"""
                    <a:Action s:mustUnderstand="1">{TargetRoles.Call}</a:Action>
                    <a:To s:mustUnderstand="1">{endpoint.AbsoluteUri}</a:To>
                    <a:MessageID>{id}</a:MessageID>{replyTo}
                    """ : "";
                string xml = $"""
                    <s:Envelope xmlns:s="{env}" xmlns:a="{Wsa}" xmlns:p="{App}">
                      <s:Header>{maps}{headers}</s:Header>
                      <s:Body><p:Probe>round-trip</p:Probe></s:Body>
                    </s:Envelope>
                    """;
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(xml, Encoding.UTF8, addressed ? "application/soap+xml" : "text/xml"),
                };
                if (addressed)
                    request.Content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", $"\"{TargetRoles.Call}\""));
                else
                    request.Headers.Add("SOAPAction", $"\"{TargetRoles.Call}\"");

                int before = Volatile.Read(ref observed.Invocations);
                using HttpResponseMessage response = await client.SendAsync(request);
                string wire = await response.Content.ReadAsStringAsync();
                output.WriteLine($"{mode}/{label} {request.Content.Headers.ContentType} {request.Headers} {xml}");
                output.WriteLine($"{(int)response.StatusCode} {response.Content.Headers.ContentType} {wire}");
                Assert.Equal(expected.HasValue ? HttpStatusCode.OK : HttpStatusCode.InternalServerError, response.StatusCode);
                Assert.Equal(before + (expected.HasValue ? 1 : 0), Volatile.Read(ref observed.Invocations));
                XElement root = XElement.Parse(wire);
                Assert.Equal(env + "Envelope", root.Name);
                XElement head = root.Element(env + "Header");
                XElement body = root.Element(env + "Body");
                if (addressed)
                {
                    string faultAction = string.Equals(label, "unknown-mandatory", StringComparison.Ordinal)
                        ? TargetRoles.Addressing + "/soap/fault" : TargetRoles.Dispatcher + "/fault";
                    Assert.Equal(expected.HasValue ? TargetRoles.Reply : faultAction, head.Element(Wsa + "Action")?.Value);
                    XElement relation = Assert.Single(head.Elements(Wsa + "RelatesTo"));
                    Assert.Equal(id, relation.Value);
                    Assert.Equal(TargetRoles.Addressing + "/reply",
                        (string)relation.Attribute("RelationshipType") ?? TargetRoles.Addressing + "/reply");
                    Assert.Equal(TargetRoles.Anonymous, head.Element(Wsa + "To")?.Value ?? TargetRoles.Anonymous);
                }
                else Assert.DoesNotContain(root.Descendants(), e => e.Name.Namespace == Wsa);

                if (expected.HasValue)
                {
                    Assert.Equal("round-trip", body.Element(App + "Receipt")?.Value);
                    XElement selected = Assert.Single(head.Elements(App + "Route"));
                    Assert.Equal(expected.Value, (int)selected.Element(App + "Code"));
                    CheckFlags(selected, env, addressed);
                    if (!stock)
                    {
                        if (expected == -1) Assert.Empty(observed.Consumed);
                        else Assert.Equal(TargetRoles.Actor, Assert.Single(observed.Consumed));
                    }
                    if (addressed)
                    {
                        Assert.Equal(TargetRoles.Call, observed.Action);
                        Assert.Equal(endpoint.AbsoluteUri, observed.Destination);
                        Assert.Equal(TargetRoles.Anonymous, observed.ReplyTo);
                        Assert.Equal(id, observed.MessageId);
                    }
                    return;
                }

                XElement fault = Assert.Single(body.Elements(env + "Fault"));
                XElement code = addressed ? fault.Element(env + "Code").Element(env + "Value") : fault.Element("faultcode");
                XName faultCode = Resolve(code, code.Value);
                // A malformed declaration, a duplicate selected slot, and the unconfigured
                // control use the dispatcher fallback. Check the SOAP 1.2 subcode as well.
                if (!string.Equals(label, "unknown-mandatory", StringComparison.Ordinal))
                {
                    XElement subcode = addressed ? fault.Element(env + "Code").Element(env + "Subcode").Element(env + "Value") : code;
                    if (addressed) Assert.Equal(env + "Receiver", faultCode);
                    Assert.Equal(XName.Get("InternalServiceFault", TargetRoles.Dispatcher), Resolve(subcode, subcode.Value));
                }
                else
                {
                    Assert.Equal(env + "MustUnderstand", faultCode);
                    if (addressed)
                    {
                        XElement note = Assert.Single(head.Elements(env + "NotUnderstood"));
                        Assert.Equal(App + "Unrecognized", Resolve(note, (string)note.Attribute("qname")));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Outgoing_request_carries_declaration_and_only_targeted_headers_are_consumed(bool soap12)
    {
        var contract = new ContractDescription("RouteProbe", TargetRoles.Ns) { ContractType = typeof(IGeneratedTarget) };
        var operation = new OperationDescription("RouteProbe", contract);
        var request = new MessageDescription(TargetRoles.Call, MessageDirection.Input);
        request.Headers.Add(new MessageHeaderDescription("Route", TargetRoles.Ns)
        {
            Type = typeof(RouteHeader), Index = 0, MustUnderstand = true, Actor = TargetRoles.Actor, Relay = true,
        });
        operation.Messages.Add(request);
        var formatter = new StxOperationFormatter(operation, false, false, RouteHeaderContext.Default);
        MessageVersion version = soap12 ? MessageVersion.Soap12WSAddressing10 : MessageVersion.Soap11;
        XNamespace env = version.Envelope.Namespace;
        using var outgoing = formatter.SerializeRequest(version, [new RouteHeader { Code = 27 }]);
        using var stream = new MemoryStream();
        using (var writer = XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, ownsStream: false))
            outgoing.WriteMessage(writer);
        XElement envelope = XElement.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        XElement target = envelope.Element(env + "Header").Element(App + "Route");
        CheckFlags(target, env, soap12);
        Assert.Equal(27, (int)target.Element(App + "Code"));
        var corrupt = new XElement(envelope);
        corrupt.Descendants(App + "Code").Single().Value = "NaN";
        using (var badReader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(corrupt.ToString()), XmlDictionaryReaderQuotas.Max))
        using (var bad = Message.CreateMessage(badReader, 65536, version))
        {
            Assert.Throws<CommunicationException>(() => formatter.DeserializeRequest(bad, new object[1]));
            Assert.DoesNotContain(bad.Headers.UnderstoodHeaders, h => string.Equals(h.Name, "Route", StringComparison.Ordinal));
        }
        target.SetAttributeValue(env + (soap12 ? "role" : "actor"), "urn:elsewhere");
        using var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(envelope.ToString()), XmlDictionaryReaderQuotas.Max);
        using var incoming = Message.CreateMessage(reader, 65536, version);
        object[] parameters = new object[1];
        formatter.DeserializeRequest(incoming, parameters);
        Assert.Null(parameters[0]);
        Assert.DoesNotContain(incoming.Headers.UnderstoodHeaders, h => string.Equals(h.Name, "Route", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_target_prefers_ultimate_and_recognizes_next(bool soap12)
    {
        var part = new StxXmlSerializer.PartInfo("Route", typeof(string), 0, TargetRoles.Ns, TargetRoles.Ns);
        MessageVersion version = soap12 ? MessageVersion.Soap12WSAddressing10 : MessageVersion.Soap11;
        var headers = new MessageHeaders(version)
        {
            MessageHeader.CreateHeader("Route", TargetRoles.Ns, "not ours", false, "urn:elsewhere"),
        };
        Assert.Equal(-1, part.FindHeader(headers));
        headers.Add(MessageHeader.CreateHeader("Route", TargetRoles.Ns, "hop", true, version.Envelope.NextDestinationActorValue));
        Assert.Equal(1, part.FindHeader(headers));
        headers.Add(MessageHeader.CreateHeader("Route", TargetRoles.Ns, "final", true));
        Assert.Equal(2, part.FindHeader(headers));
        string ultimate = soap12 ? "http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver" : "";
        headers.Add(MessageHeader.CreateHeader("Route", TargetRoles.Ns, "again", true, ultimate));
        Assert.Throws<MessageHeaderException>(() => part.FindHeader(headers));
    }

    private static void CheckFlags(XElement route, XNamespace env, bool addressed)
    {
        Assert.Equal(TargetRoles.Actor, (string)route.Attribute(env + (addressed ? "role" : "actor")));
        Assert.Equal("1", (string)route.Attribute(env + "mustUnderstand"));
        Assert.Equal(addressed ? "1" : null, (string)route.Attribute(env + "relay"));
        Assert.Null(route.Attribute(env + (addressed ? "actor" : "role")));
    }

    private static XName Resolve(XElement context, string value)
    {
        int split = value.IndexOf(':');
        return split < 0 ? context.GetDefaultNamespace() + value :
            context.GetNamespaceOfPrefix(value[..split]) + value[(split + 1)..];
    }

    private static IWebHost Host(bool addressed, HeaderObservations observations, bool protocolFaults)
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k => k.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddSingleton(observations);
                if (protocolFaults) services.AddSingleton<IServiceBehavior, ProtocolFaultBehavior>();
                services.AddTransient<TargetService>();
                services.AddServiceModelServices();
            })
            .Configure(app => app.UseServiceModel(builder =>
            {
                Binding binding = addressed
                    ? new CustomBinding(new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                        new HttpTransportBindingElement())
                    : new BasicHttpBinding();
                builder.AddService<TargetService>();
                builder.AddServiceEndpoint<TargetService, IStockTarget>(binding, "/stock");
                builder.AddServiceEndpoint<TargetService, IReflectionTarget>(binding, "/reflection");
                builder.AddServiceEndpoint<TargetService, IGeneratedTarget>(binding, "/generated");
            }))
            .Build();
        host.Start();
        return host;
    }
}
