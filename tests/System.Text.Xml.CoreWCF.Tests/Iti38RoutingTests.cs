using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Native = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.CoreWCF.Tests;

// A receiving test endpoint makes an independently authored response the input
// to CoreWCF dispatch. The local echo reply is test instrumentation only.
[ServiceContract(Namespace = TefcaNamespaces.EbXmlQuery), XmlSerializerFormat]
public interface IStockQuerySink
{
    [OperationContract(Action = TefcaNamespaces.Iti38ReplyAction, ReplyAction = "urn:example:echo")]
    Iti38SoapResponseMessage Inspect(Iti38SoapResponseMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.EbXmlQuery), XmlSerializerFormat]
public interface IReflectionQuerySink
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti38ReplyAction, ReplyAction = "urn:example:echo")]
    Iti38SoapResponseMessage Inspect(Iti38SoapResponseMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.EbXmlQuery), XmlSerializerFormat]
public interface IGeneratedQuerySink
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti38ReplyAction, ReplyAction = "urn:example:echo")]
    Iti38SoapResponseMessage Inspect(Iti38SoapResponseMessage message);
}

public sealed class QuerySink : IStockQuerySink, IReflectionQuerySink, IGeneratedQuerySink
{
    public Iti38SoapResponseMessage Inspect(Iti38SoapResponseMessage message) => message;
}

public sealed class Iti38RoutingTests
{
    private const string Success = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success";
    private const string Partial = "urn:ihe:iti:2007:ResponseStatusType:PartialSuccess";
    private const string Failure = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Failure";
    private const string Error = "urn:oasis:names:tc:ebxml-regrep:ErrorSeverityType:Error";
    private const string First = "urn:uuid:20000001-1100-4000-8000-000000000001";
    private const string Second = "urn:uuid:20000002-1100-4000-8000-000000000002";
    private const string Home1 = "urn:oid:2.16.840.1.113883.3.99999.1";
    private const string Home2 = "urn:oid:2.16.840.1.113883.3.99999.2";
    private const string FailedHome = "urn:oid:2.16.840.1.113883.3.99999.3";
    private const string Context = "Community 3 query failed & was rolled back.";
    private static readonly XNamespace Rim = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0";
    private static readonly XNamespace Query = "urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0";
    private static readonly XNamespace Rs = "urn:oasis:names:tc:ebxml-regrep:xsd:rs:3.0";
    private static readonly Native Stock = new(typeof(Iti38AdhocQueryResponse));
    private static readonly XmlSerializerOptions Reflection = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    [Theory]
    [InlineData("TwoReferences", Success, 2, false)]
    [InlineData("Consolidated", Partial, 2, true)]
    [InlineData("Failure", Failure, 0, true)]
    [InlineData("Empty", Success, 0, false)]
    [InlineData("NoHome", Success, 2, false)]
    public void Literal_responses_keep_routing_error_context_and_empty_lists(string fixture, string status, int count, bool errors)
    {
        string body = Fixture(fixture);
        string home = string.Equals(fixture, "NoHome", StringComparison.Ordinal) ? null : Home2;
        Inspect(XElement.Parse(body), status, count, errors, home);
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var response = Read(body, mode);
            Assert.Equal(status, response.Status);
            var list = Assert.IsType<EbXmlRegistryObjectList>(response.RegistryObjectList);
            Assert.Empty(list.ExtrinsicObjects ?? []);
            Assert.Empty(list.RegistryPackages ?? []);
            Assert.Empty(list.Associations ?? []);
            Assert.Equal(count, list.ObjectRefs?.Count ?? 0);
            if (count != 0)
            {
                Assert.Equal((First, Home1), (list.ObjectRefs[0].Id, list.ObjectRefs[0].Home));
                Assert.Equal((Second, home), (list.ObjectRefs[1].Id, list.ObjectRefs[1].Home));
            }
            if (errors)
            {
                Assert.Equal(Error, response.RegistryErrorList.HighestSeverity);
                var error = Assert.Single(response.RegistryErrorList.Errors);
                Assert.Equal(("XDSRegistryError", Context, Error, FailedHome),
                    (error.ErrorCode, error.CodeContext, error.Severity, error.Location));
            }
            else Assert.Null(response.RegistryErrorList);
            Inspect(XElement.Parse(Write(response, mode)), status, count, errors, home);
        }
    }

    [Fact]
    public void Gateway_reports_missing_home_to_initiator_without_mutating_wire_data()
    {
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var input = Read(Fixture("NoHome"), mode);
            Assert.Null(input.RegistryObjectList.ObjectRefs[1].Home);
            var result = ReportToInitiator(input, "urn:example:responding-gateway", FailedHome);
            Assert.Equal(Failure, result.Status);
            var error = Assert.Single(result.RegistryErrorList.Errors);
            Assert.Equal("XDSMissingHomeCommunityId", error.ErrorCode);
            Assert.Equal((FailedHome, Error), (error.Location, error.Severity));
            Assert.Contains("urn:example:responding-gateway", error.CodeContext);
            Assert.Contains("ObjectRef", error.CodeContext);
            Assert.Contains(Second, error.CodeContext);
            Assert.DoesNotContain(First, error.CodeContext);
            Assert.Null(input.RegistryObjectList.ObjectRefs[1].Home);
            Assert.Equal(Success, input.Status);
            var valid = Read(Fixture("TwoReferences"), mode);
            Assert.Same(valid, ReportToInitiator(valid, "urn:example:responding-gateway", FailedHome));
        }

        static Iti38AdhocQueryResponse ReportToInitiator(Iti38AdhocQueryResponse wire, string gateway, string sendingCommunity)
        {
            var missing = (wire.RegistryObjectList.ObjectRefs ?? []).Where(r => string.IsNullOrEmpty(r.Home))
                .Select(r => new EbXmlRegistryError
                {
                    ErrorCode = "XDSMissingHomeCommunityId",
                    Location = sendingCommunity,
                    Severity = Error,
                    CodeContext = $"{gateway} omitted home on ObjectRef {r.Id}.",
                }).ToList();
            if (missing.Count == 0) return wire;
            // This test gateway rejects the incomplete result and reports every
            // offending element. The sending community is known independently
            // of the missing home on the individual reference.
            return new()
            {
                Status = Failure, RegistryObjectList = new(),
                RegistryErrorList = new() { Errors = missing },
            };
        }
    }

    [Fact]
    public void LeafClass_and_ObjectRef_request_remain_distinct()
    {
        var request = TefcaSyntheticFixtures.CreateIti38Request();
        Assert.Equal("LeafClass", request.ResponseOption.ReturnType);
        request.ResponseOption.ReturnType = "ObjectRef";
        string xml = XmlSerializer.Serialize(request, TefcaXmlContext.Default);
        Assert.Equal("ObjectRef", (string)XElement.Parse(xml).Element(Query + "ResponseOption").Attribute("returnType"));
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var response = TefcaSyntheticFixtures.CreateIti38Response(2);
            XElement body = XElement.Parse(Write(response, mode));
            Assert.Equal(Success, (string)body.Attribute("status"));
            XElement list = body.Elements(Rim + "RegistryObjectList").Single();
            Assert.Empty(list.Elements(Rim + "ObjectRef"));
            var copy = Read(body.ToString(), mode);
            Assert.Equal(2, copy.RegistryObjectList.ExtrinsicObjects.Count);
            Assert.Empty(copy.RegistryObjectList.ObjectRefs ?? []);
            Assert.Equal(response.RegistryObjectList.ExtrinsicObjects.Select(e => (e.Id, e.Home)),
                list.Elements(Rim + "ExtrinsicObject").Select(e => ((string)e.Attribute("id"), (string)e.Attribute("home"))));
        }
    }

    [Fact]
    public async Task Literal_partial_success_reaches_public_message_contract_in_all_three_modes()
    {
        using IWebHost host = new WebHostBuilder()
            .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
            .ConfigureServices(services => services.AddServiceModelServices())
            .ConfigureLogging(logging => logging.ClearProviders())
            .Configure(app => app.UseServiceModel(builder =>
            {
                var binding = new CustomBinding(
                    new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                    new HttpTransportBindingElement());
                builder.AddService<QuerySink>();
                builder.AddServiceEndpoint<QuerySink, IStockQuerySink>(binding, "/stock");
                builder.AddServiceEndpoint<QuerySink, IReflectionQuerySink>(binding, "/reflection");
                builder.AddServiceEndpoint<QuerySink, IGeneratedQuerySink>(binding, "/generated");
            })).Build();
        await host.StartAsync();
        string address = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };
        XNamespace env = "http://www.w3.org/2003/05/soap-envelope";
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var endpoint = new Uri(client.BaseAddress, mode);
            string envelope = $"""
                <soap:Envelope xmlns:soap="{env}" xmlns:a="http://www.w3.org/2005/08/addressing">
                  <soap:Header>
                    <a:Action soap:mustUnderstand="1">urn:ihe:iti:2007:CrossGatewayQueryResponse</a:Action>
                    <a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID>
                    <a:To soap:mustUnderstand="1">{endpoint.AbsoluteUri}</a:To>
                  </soap:Header>
                  <soap:Body>{Fixture("Consolidated")}</soap:Body>
                </soap:Envelope>
                """;
            using var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
            content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", $"\"{TefcaNamespaces.Iti38ReplyAction}\""));
            using var reply = await client.PostAsync(endpoint, content);
            string xml = await reply.Content.ReadAsStringAsync();
            Assert.True(reply.IsSuccessStatusCode, xml);
            XElement root = XElement.Parse(xml);
            Assert.Equal(env + "Envelope", root.Name);
            Inspect(root.Element(env + "Body").Elements().Single(), Partial, 2, true, Home2);
        }
    }

    private static string Fixture(string name)
    {
        using var stream = typeof(Iti38RoutingTests).Assembly.GetManifestResourceStream($"Iti38.{name}.xml");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static Iti38AdhocQueryResponse Read(string xml, string mode)
    {
        if (string.Equals(mode, "generated", StringComparison.Ordinal)) return XmlSerializer.Deserialize<Iti38AdhocQueryResponse>(xml, TefcaXmlContext.Default);
        if (string.Equals(mode, "reflection", StringComparison.Ordinal)) return XmlSerializer.Deserialize<Iti38AdhocQueryResponse>(xml, Reflection);
        using var input = new StringReader(xml);
        return (Iti38AdhocQueryResponse)Stock.Deserialize(input);
    }

    private static string Write(Iti38AdhocQueryResponse response, string mode)
    {
        if (string.Equals(mode, "generated", StringComparison.Ordinal)) return XmlSerializer.Serialize(response, TefcaXmlContext.Default);
        if (string.Equals(mode, "reflection", StringComparison.Ordinal)) return XmlSerializer.Serialize(response, Reflection);
        using var output = new StringWriter();
        Stock.Serialize(output, response);
        return output.ToString();
    }

    private static void Inspect(XElement root, string status, int count, bool errors, string secondHome)
    {
        Assert.Equal(Query + "AdhocQueryResponse", root.Name);
        Assert.Equal(status, (string)root.Attribute("status"));
        XName[] names = errors ? [Rs + "RegistryErrorList", Rim + "RegistryObjectList"] : [Rim + "RegistryObjectList"];
        Assert.Equal(names, root.Elements().Select(e => e.Name));
        XElement list = Assert.Single(root.Elements(Rim + "RegistryObjectList"));
        List<XElement> references = list.Elements().ToList();
        Assert.Equal(count, references.Count);
        for (int i = 0; i < references.Count; ++i)
        {
            XElement entry = references[i];
            Assert.Equal(Rim + "ObjectRef", entry.Name);
            Assert.Equal(i == 0 ? First : Second, (string)entry.Attribute("id"));
            Assert.Equal(i == 0 ? Home1 : secondHome, (string)entry.Attribute("home"));
            Assert.Empty(entry.Elements());
            Assert.All(entry.Attributes().Where(a => !a.IsNamespaceDeclaration),
                a => Assert.True(a.Name.Namespace == XNamespace.None && a.Name.LocalName is "id" or "home"));
        }
        if (!errors) return;
        var errorList = Assert.Single(root.Elements(Rs + "RegistryErrorList"));
        Assert.Equal(Error, (string)errorList.Attribute("highestSeverity"));
        XElement error = Assert.Single(errorList.Elements());
        Assert.Equal(Rs + "RegistryError", error.Name);
        Assert.Equal("XDSRegistryError", (string)error.Attribute("errorCode"));
        Assert.Equal(Error, (string)error.Attribute("severity"));
        Assert.Equal(Context, (string)error.Attribute("codeContext"));
        Assert.Equal(FailedHome, (string)error.Attribute("location"));
    }
}
