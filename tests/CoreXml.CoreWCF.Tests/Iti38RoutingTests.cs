using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreXml.Serialization;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Native = System.Xml.Serialization.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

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
    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti38ReplyAction, ReplyAction = "urn:example:echo")]
    Iti38SoapResponseMessage Inspect(Iti38SoapResponseMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.EbXmlQuery), XmlSerializerFormat]
public interface IGeneratedQuerySink
{
    [UseCoreXml(typeof(TefcaXmlContext))]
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
    [TestCase("TwoReferences",Success,2,false)]
    [TestCase("Consolidated",Partial,2,true)]
    [TestCase("Failure",Failure,0,true)]
    [TestCase("Empty",Success,0,false)]
    [TestCase("NoHome",Success,2,false)]
    public void Literal_responses_keep_routing_error_context_and_empty_lists(string fixture, string status, int count, bool errors)
    {
        string body = Fixture(fixture);
        string home = string.Equals(fixture, "NoHome", StringComparison.Ordinal) ? null : Home2;
        Inspect(XElement.Parse(body), status, count, errors, home);
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var response = Read(body, mode);
            response.Status.ShouldBe(status);
            var list = response.RegistryObjectList.ShouldBeOfType<EbXmlRegistryObjectList>();
            (list.ExtrinsicObjects ?? []).ShouldBeEmpty();
            (list.RegistryPackages ?? []).ShouldBeEmpty();
            (list.Associations ?? []).ShouldBeEmpty();
            (list.ObjectRefs?.Count ?? 0).ShouldBe(count);
            if (count != 0)
            {
                ((list.ObjectRefs[0].Id, list.ObjectRefs[0].Home)).ShouldBe((First, Home1));
                ((list.ObjectRefs[1].Id, list.ObjectRefs[1].Home)).ShouldBe((Second, home));
            }
            if (errors)
            {
                response.RegistryErrorList.HighestSeverity.ShouldBe(Error);
                var error = response.RegistryErrorList.Errors.ShouldHaveSingleItem();
                ((error.ErrorCode, error.CodeContext, error.Severity, error.Location)).ShouldBe(("XDSRegistryError", Context, Error, FailedHome));
            }
            else response.RegistryErrorList.ShouldBeNull();
            Inspect(XElement.Parse(Write(response, mode)), status, count, errors, home);
        }
    }

    [Test]
    public void Gateway_reports_missing_home_to_initiator_without_mutating_wire_data()
    {
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var input = Read(Fixture("NoHome"), mode);
            input.RegistryObjectList.ObjectRefs[1].Home.ShouldBeNull();
            var result = ReportToInitiator(input, "urn:example:responding-gateway", FailedHome);
            result.Status.ShouldBe(Failure);
            var error = result.RegistryErrorList.Errors.ShouldHaveSingleItem();
            error.ErrorCode.ShouldBe("XDSMissingHomeCommunityId");
            ((error.Location, error.Severity)).ShouldBe((FailedHome, Error));
            error.CodeContext.ShouldContain("urn:example:responding-gateway",Case.Sensitive);
            error.CodeContext.ShouldContain("ObjectRef",Case.Sensitive);
            error.CodeContext.ShouldContain(Second,Case.Sensitive);
            error.CodeContext.ShouldNotContain(First,Case.Sensitive);
            input.RegistryObjectList.ObjectRefs[1].Home.ShouldBeNull();
            input.Status.ShouldBe(Success);
            var valid = Read(Fixture("TwoReferences"), mode);
            ReportToInitiator(valid, "urn:example:responding-gateway", FailedHome).ShouldBeSameAs(valid);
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

    [Test]
    public void LeafClass_and_ObjectRef_request_remain_distinct()
    {
        var request = TefcaSyntheticFixtures.CreateIti38Request();
        request.ResponseOption.ReturnType.ShouldBe("LeafClass");
        request.ResponseOption.ReturnType = "ObjectRef";
        string xml = XmlSerializer.Serialize(request, TefcaXmlContext.Default);
        ((string)XElement.Parse(xml).Element(Query + "ResponseOption").Attribute("returnType")).ShouldBe("ObjectRef");
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var response = TefcaSyntheticFixtures.CreateIti38Response(2);
            XElement body = XElement.Parse(Write(response, mode));
            ((string)body.Attribute("status")).ShouldBe(Success);
            XElement list = body.Elements(Rim + "RegistryObjectList").Single();
            list.Elements(Rim + "ObjectRef").ShouldBeEmpty();
            var copy = Read(body.ToString(), mode);
            copy.RegistryObjectList.ExtrinsicObjects.Count.ShouldBe(2);
            (copy.RegistryObjectList.ObjectRefs ?? []).ShouldBeEmpty();
            list.Elements(Rim + "ExtrinsicObject").Select(e => ((string)e.Attribute("id"), (string)e.Attribute("home"))).ShouldBe(response.RegistryObjectList.ExtrinsicObjects.Select(e => (e.Id, e.Home)));
        }
    }

    [Test]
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
            reply.IsSuccessStatusCode.ShouldBeTrue(xml);
            XElement root = XElement.Parse(xml);
            root.Name.ShouldBe(env + "Envelope");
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
        root.Name.ShouldBe(Query + "AdhocQueryResponse");
        ((string)root.Attribute("status")).ShouldBe(status);
        XName[] names = errors ? [Rs + "RegistryErrorList", Rim + "RegistryObjectList"] : [Rim + "RegistryObjectList"];
        root.Elements().Select(e => e.Name).ShouldBe(names);
        XElement list = root.Elements(Rim + "RegistryObjectList").ShouldHaveSingleItem();
        List<XElement> references = list.Elements().ToList();
        references.Count.ShouldBe(count);
        for (int i = 0; i < references.Count; ++i)
        {
            XElement entry = references[i];
            entry.Name.ShouldBe(Rim + "ObjectRef");
            ((string)entry.Attribute("id")).ShouldBe(i == 0 ? First : Second);
            ((string)entry.Attribute("home")).ShouldBe(i == 0 ? Home1 : secondHome);
            entry.Elements().ShouldBeEmpty();
            entry.Attributes().Where(a => !a.IsNamespaceDeclaration).ShouldAllMatch(                a => (a.Name.Namespace == XNamespace.None && a.Name.LocalName is "id" or "home").ShouldBeTrue());
        }
        if (!errors) return;
        var errorList = root.Elements(Rs + "RegistryErrorList").ShouldHaveSingleItem();
        ((string)errorList.Attribute("highestSeverity")).ShouldBe(Error);
        XElement error = errorList.Elements().ShouldHaveSingleItem();
        error.Name.ShouldBe(Rs + "RegistryError");
        ((string)error.Attribute("errorCode")).ShouldBe("XDSRegistryError");
        ((string)error.Attribute("severity")).ShouldBe(Error);
        ((string)error.Attribute("codeContext")).ShouldBe(Context);
        ((string)error.Attribute("location")).ShouldBe(FailedHome);
    }
}
