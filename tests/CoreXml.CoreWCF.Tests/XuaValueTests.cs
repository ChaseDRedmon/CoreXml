using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml.Healthcare.Contracts.Carequality;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreXml.Serialization;
using System.Xml;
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

// A local, unsigned echo operation. No application identity is derived from this header.
[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IXuaWireStock
{
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:echo")]
    CarequalityIti55SoapRequest Echo(CarequalityIti55SoapRequest message);
}

[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IXuaWireReflection
{
    [UseCoreXml]
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:echo")]
    CarequalityIti55SoapRequest Echo(CarequalityIti55SoapRequest message);
}

[ServiceContract(Namespace = "urn:example:xua"), XmlSerializerFormat]
public interface IXuaWireGenerated
{
    [UseCoreXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = "urn:example:xua:read", ReplyAction = "urn:example:xua:echo")]
    CarequalityIti55SoapRequest Echo(CarequalityIti55SoapRequest message);
}

public sealed class XuaEcho : IXuaWireStock, IXuaWireReflection, IXuaWireGenerated
{
    public CarequalityIti55SoapRequest Echo(CarequalityIti55SoapRequest message) => message;
}

public sealed class XuaValueTests
{
    private const string Subject = "urn:oasis:names:tc:xspa:1.0:subject:subject-id";
    private const string Role = "urn:oasis:names:tc:xacml:2.0:subject:role";
    private const string Organization = "urn:oasis:names:tc:xspa:1.0:subject:organization";
    private const string Purpose = "urn:oasis:names:tc:xspa:1.0:subject:purposeofuse";
    private static readonly XNamespace Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private static readonly XNamespace Saml = "urn:oasis:names:tc:SAML:2.0:assertion";
    private static readonly XNamespace Hl7 = "urn:hl7-org:v3";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XmlSerializerOptions Reflection = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    // Independent examples of the ITI-40 subject ID, role and purpose projections.
    // Both prefixed and default-namespace CE QNames occur in the same assertion.
    private const string Header = """
        <w:Security xmlns:w="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
          <s:Assertion xmlns:s="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                       ID="_synthetic_40" Version="2.0" IssueInstant="2026-01-01T00:00:00Z">
            <s:Issuer>https://issuer.example.invalid</s:Issuer>
            <s:AttributeStatement>
              <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:subject-id">
                <s:AttributeValue>Zoë &amp; 李</s:AttributeValue>
                <s:AttributeValue>46255001</s:AttributeValue>
              </s:Attribute>
              <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:organization">
                <s:AttributeValue>North &lt;A&gt;</s:AttributeValue>
              </s:Attribute>
              <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:organization">
                <s:AttributeValue>South</s:AttributeValue>
              </s:Attribute>
              <s:Attribute Name="urn:oasis:names:tc:xacml:2.0:subject:role">
                <s:AttributeValue><Role xmlns="urn:hl7-org:v3" xsi:type="CE" code="46255001"
                    codeSystem="2.16.840.1.113883.6.96" codeSystemName="SNOMED_CT" displayName="Pharmacist"/></s:AttributeValue>
              </s:Attribute>
            </s:AttributeStatement>
            <s:AttributeStatement xmlns:v="urn:hl7-org:v3">
              <s:Attribute Name="urn:oasis:names:tc:xacml:2.0:subject:role">
                <s:AttributeValue><v:Role xsi:type="v:CE" code="46255001" codeSystem="2.16.840.1.113883.6.96"
                    codeSystemName="SNOMED_CT" displayName="Pharmacist"/></s:AttributeValue>
              </s:Attribute>
              <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:purposeofuse">
                <s:AttributeValue><v:PurposeOfUse xsi:type="v:CE" code="12" codeSystem="1.0.14265.1"
                    codeSystemName="ISO 14265" displayName="Law Enforcement"/></s:AttributeValue>
              </s:Attribute>
            </s:AttributeStatement>
          </s:Assertion>
        </w:Security>
        """;

    [Test]
    public void Repeated_values_keep_statement_attribute_and_value_boundaries()
    {
        Inspect(XElement.Parse(Header));
        CarequalityXmlContext.Default.GetTypeInfo(typeof(SamlAttributeValue)).ShouldNotBeNull();
        var stock = new Native(typeof(WsseSecurityHeader));
        using var input = new StringReader(Header);
        using var output = new StringWriter();
        WsseSecurityHeader bcl = (WsseSecurityHeader)stock.Deserialize(input);
        stock.Serialize(output, bcl);
        var reflection = XmlSerializer.Deserialize<WsseSecurityHeader>(Header, Reflection);
        var generated = XmlSerializer.Deserialize<WsseSecurityHeader>(Header, CarequalityXmlContext.Default);
        foreach (var header in new[] { bcl, reflection, generated })
        {
            var statements = header.Assertion.AttributeStatements;
            statements.Count.ShouldBe(2);
            var first = statements[0].Attributes;
            var second = statements[1].Attributes;
            NUnit.Framework.Assert.That(first.Select(a => a.Name), Is.EqualTo(new[] { Subject, Organization, Organization, Role }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(second.Select(a => a.Name), Is.EqualTo(new[] { Role, Purpose }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(first[0].AttributeValues.Select(v => v.StringValue), Is.EqualTo(new[] { "Zoë & 李", "46255001" }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
            first[0].AttributeValues.ShouldAllMatch(v => v.Role.ShouldBeNull());
            foreach (var attribute in new[] { first[3], second[0] })
            {
                var v = attribute.AttributeValues.ShouldHaveSingleItem();
                v.StringValue.ShouldBeNull();
                ((v.Role.Code, v.Role.CodeSystem, v.Role.CodeSystemName, v.Role.DisplayName)).ShouldBe(("46255001", "2.16.840.1.113883.6.96", "SNOMED_CT", "Pharmacist"));
                v.Role.ExplicitType.ShouldBe(new XmlQualifiedName("CE", Hl7.NamespaceName));
            }
            second[1].AttributeValues.ShouldHaveSingleItem().PurposeOfUse.Code.ShouldBe("12");
        }
        Inspect(XElement.Parse(output.ToString()));
        Inspect(XElement.Parse(XmlSerializer.Serialize(reflection, Reflection)));
        Inspect(XElement.Parse(XmlSerializer.Serialize(generated, CarequalityXmlContext.Default)));
    }
    [TestCase("v:CE","s:CE")]
    [TestCase("v:CE","unknown:CE")]
    [TestCase("v:CE","v:Other")]
    [TestCase("Zoë &amp; 李","<s:Value>nested</s:Value>")]
    [TestCase("<v:Role","extra<v:Role")]
    public void Choice_rejects_unknown_qnames_and_unsupported_content(string oldValue, string replacement)
    {
        string input = Header.Replace(oldValue, replacement, StringComparison.Ordinal);
        Assert.That(input, Is.Not.EqualTo(Header));
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => XmlSerializer.Deserialize<WsseSecurityHeader>(input, Reflection));
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => XmlSerializer.Deserialize<WsseSecurityHeader>(input, CarequalityXmlContext.Default));
    }

    [Test]
    public async Task Known_security_header_survives_public_soap_dispatch()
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
                builder.AddService<XuaEcho>();
                builder.AddServiceEndpoint<XuaEcho, IXuaWireStock>(binding, "/stock");
                builder.AddServiceEndpoint<XuaEcho, IXuaWireReflection>(binding, "/reflection");
                builder.AddServiceEndpoint<XuaEcho, IXuaWireGenerated>(binding, "/generated");
            })).Build();
        await host.StartAsync();
        string address = host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };
        XNamespace env = "http://www.w3.org/2003/05/soap-envelope";
        string body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        foreach (string mode in new[] { "stock", "reflection", "generated" })
        {
            var endpoint = new Uri(client.BaseAddress, mode);
            string envelope = $"""
                <soap:Envelope xmlns:soap="{env}" xmlns:a="http://www.w3.org/2005/08/addressing">
                  <soap:Header>
                    <a:Action soap:mustUnderstand="1">urn:example:xua:read</a:Action>
                    <a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID>
                    <a:To soap:mustUnderstand="1">{endpoint.AbsoluteUri}</a:To>
                    {Header.Replace("<w:Security ", "<w:Security soap:mustUnderstand=\"1\" ", StringComparison.Ordinal)}
                  </soap:Header>
                  <soap:Body>{body}</soap:Body>
                </soap:Envelope>
                """;
            using var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
            content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", "\"urn:example:xua:read\""));
            using var reply = await client.PostAsync(endpoint, content);
            string xml = await reply.Content.ReadAsStringAsync();
            reply.IsSuccessStatusCode.ShouldBeTrue(mode + " " + xml);
            XElement root = XElement.Parse(xml);
            root.Name.ShouldBe(env + "Envelope");
            Inspect(root.Element(env + "Header").Elements(Wsse + "Security").ShouldHaveSingleItem());
            root.Element(env + "Body").Elements().ShouldHaveSingleItem().Name.ShouldBe(Hl7 + "PRPA_IN201305UV02");
        }
    }

    private static void Inspect(XElement header)
    {
        header.Name.ShouldBe(Wsse + "Security");
        var assertion = header.Elements(Saml + "Assertion").ShouldHaveSingleItem();
        ((string)assertion.Attribute("ID")).ShouldBe("_synthetic_40");
        assertion.Descendants(Saml + "Value").ShouldBeEmpty();
        var statements = assertion.Elements(Saml + "AttributeStatement").ToArray();
        statements.Length.ShouldBe(2);
        var first = Attributes(statements[0], [Subject, Organization, Organization, Role]);
        var second = Attributes(statements[1], [Role, Purpose]);
        first[0].Length.ShouldBe(2);
        Text(first[0][0], "Zoë & 李");
        Text(first[0][1], "46255001");
        Text(first[1].ShouldHaveSingleItem(), "North <A>");
        Text(first[2].ShouldHaveSingleItem(), "South");
        foreach (var role in new[] { first[3].ShouldHaveSingleItem(), second[0].ShouldHaveSingleItem() })
            Code(role, "Role", "46255001", "2.16.840.1.113883.6.96", "SNOMED_CT", "Pharmacist");
        Code(second[1].ShouldHaveSingleItem(), "PurposeOfUse", "12", "1.0.14265.1", "ISO 14265", "Law Enforcement");

        static XElement[][] Attributes(XElement statement, string[] names)
        {
            var attributes = statement.Elements().ToArray();
            attributes.ShouldAllMatch(e => e.Name.ShouldBe(Saml + "Attribute"));
            NUnit.Framework.Assert.That(attributes.Select(e => (string)e.Attribute("Name")), Is.EqualTo(names).Using((IEqualityComparer<string>)StringComparer.Ordinal));
            return attributes.Select(a =>
            {
                var values = a.Elements().ToArray();
                values.ShouldAllMatch(e => e.Name.ShouldBe(Saml + "AttributeValue"));
                return values;
            }).ToArray();
        }

        static void Text(XElement element, string text)
        {
            element.Elements().ShouldBeEmpty();
            element.Value.ShouldBe(text);
        }

        static void Code(XElement value, string name, string code, string system, string label, string display)
        {
            var element = value.Elements().ShouldHaveSingleItem();
            string.IsNullOrWhiteSpace(value.Value).ShouldBeTrue();
            element.Name.ShouldBe(Hl7 + name);
            (((string)element.Attribute("code"),
                (string)element.Attribute("codeSystem"), (string)element.Attribute("codeSystemName"),
                (string)element.Attribute("displayName"))).ShouldBe((code, system, label, display));
            var type = element.Attribute(Xsi + "type").ShouldBeOfType<XAttribute>().Value;
            int i = type.IndexOf(':');
            XNamespace resolved = i < 0 ? element.GetDefaultNamespace() : element.GetNamespaceOfPrefix(type[..i]);
            resolved.ShouldBe(Hl7);
            type[(i + 1)..].ShouldBe("CE");
        }
    }
}
