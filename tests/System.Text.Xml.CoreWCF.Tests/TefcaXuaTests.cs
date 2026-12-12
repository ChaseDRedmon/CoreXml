// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using static System.Text.Xml.CoreWCF.Tests.XcpdWire;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class TefcaXuaTests
{
    private static readonly XNamespace Security = CarequalityNamespaces.Wsse;
    private static readonly XNamespace Utility = CarequalityNamespaces.Wsu;
    private static readonly XNamespace Saml = CarequalityNamespaces.Saml2;
    private static readonly XNamespace Dsig = CarequalityNamespaces.XmlDsig;
    private const string Xspa = "urn:oasis:names:tc:xspa:1.0:subject:";
    private const string Resource = "urn:oasis:names:tc:xacml:2.0:resource:resource-id";
    private const string Role = "urn:oasis:names:tc:xacml:2.0:subject:role";
    private const string SystemId = "2.16.840.1.113883.3.7204.1.5.2.1";
    private const string PatientId = "LOCAL-0001^^^&2.16.840.1.113883.3.99999.1.9&ISO";
    private static readonly string[] Modes = ["stock", "reflection", "generated"];

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
    public async Task Synthetic_message_parts_use_qualified_ids_and_types_on_both_sides(string mode)
    {
        var endpoint = new TefcaXuaHost();
        using var host = endpoint.Open(mode);
        using var client = XcpdWire.Client(host);
        foreach (var (purpose, holder) in new[] { ("T-TREAT", false), ("T-TRTMNT", true), ("T-IAS", false) })
        {
            string label = $"xua-{mode}-{purpose}";
            string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
            var query = TefcaXuaHost.Query(purpose, holder);
            // A receiver must locate a claim by its name, independent of producer order.
            query.Security.Assertion.AttributeStatements.Single().Attributes.Reverse();
            var bytes = endpoint.Envelope(client, mode, query, id);
            Capture(label, "request", bytes);
            var outgoing = XElement.Load(new MemoryStream(bytes));
            var header = Assert.Single(outgoing.Elements(Soap + "Header"));
            Assert.Equal(TefcaNamespaces.Iti55Action, header.Element(Wsa + "Action").Value);
            Assert.Equal(id, header.Element(Wsa + "MessageID").Value);
            Header(Assert.Single(header.Elements(Security + "Security")), purpose, holder);
            int calls = endpoint.Service.Calls;
            var reply = await TefcaXuaHost.Send(client, bytes);
            Capture(label, "reply", reply);
            Assert.Equal(calls + 1, endpoint.Service.Calls);
            var actual = endpoint.Service.Last;
            Assert.Equal("MSG-0001", actual.Request.Id.Extension);
            Claims(actual.Security, purpose, holder);
            var response = XElement.Load(new MemoryStream(reply));
            var addressing = Assert.Single(response.Elements(Soap + "Header"));
            Assert.Equal(id, addressing.Element(Wsa + "RelatesTo").Value);
            Assert.Equal(TefcaNamespaces.Iti55ReplyAction, addressing.Element(Wsa + "Action").Value);
            Assert.Empty(addressing.Elements(Security + "Security"));
            XElement result = Assert.Single(response.Element(Soap + "Body").Elements());
            var value = Assert.Single(result.Descendants(Hl7 + "queryMatchObservation")).Element(Hl7 + "value");
            Assert.Equal(Hl7 + "INT", TypeName(value));
            Assert.Equal("98", (string)value.Attribute("value"));
            foreach (string reader in Modes)
            {
                var patient = Read<XcpdResponse>(result, reader).ControlActProcess.Subjects.Single()
                    .RegistrationEvent.Subject1.Patient;
                var score = patient.SubjectOf1.QueryMatchObservation.Value;
                Assert.Equal(98, score.Value);
                Assert.Equal(new XmlQualifiedName("INT", Hl7.NamespaceName), score.ExplicitType);
            }
        }
    }

    [Theory]
    [InlineData("T-TREAT", "Treatment")]
    [InlineData("T-TRTMNT", "Treatment")]
    [InlineData("T-PYMNT", "Payment")]
    [InlineData("T-HCO", "Health Care Operations")]
    [InlineData("T-PH", "Public Health")]
    [InlineData("T-IAS", "Individual Access Services")]
    [InlineData("T-GOVDTRM", "Government Benefits Determination")]
    public void Profile_codes_and_claims_cross_read_by_name(string purpose, string display)
    {
        Assert.NotNull(TefcaXmlContext.Default.GetTypeInfo(typeof(WsseSecurityHeader)));
        var sample = TefcaXuaHost.Query(purpose, false).Security;
        foreach (string writer in Modes)
        {
            var wire = Write(sample, writer);
            Header(wire, purpose, false);
            Assert.Equal(display, (string)wire.Descendants(Hl7 + "PurposeOfUse").Single().Attribute("displayName"));
            foreach (string reader in Modes) Claims(Read<WsseSecurityHeader>(wire, reader), purpose, false);
        }
    }

    [Fact]
    public void Profile_rejects_missing_authority_and_unsupported_exchange_purposes()
    {
        var query = XcpdFixtures.Request();
        Assert.Throws<ArgumentOutOfRangeException>(() => TefcaXuaFixtures.Create(query, "TREATMENT"));
        Assert.Throws<ArgumentOutOfRangeException>(() => TefcaXuaFixtures.Create(query, "T-PH-ELR"));
        query.ControlActProcess.QueryByParameter.ParameterList.LivingSubjectIds.Single().Value.Root = null;
        Assert.Throws<ArgumentException>(() => TefcaXuaFixtures.Create(query));
    }

    [Theory]
    [InlineData("TREATMENT", "Treatment")]
    [InlineData("PAYMENT", "Payment")]
    [InlineData("TEST-ONLY", null)]
    public void Carequality_keeps_its_distinct_vocabulary_and_never_guesses_treatment(string purpose, string display)
    {
        var sample = CarequalitySyntheticFixtures.CreateXuaSecurityHeader(purpose);
        foreach (string writer in Modes)
        {
            var wire = Write(sample, writer);
            var timestamp = wire.Element(Utility + "Timestamp");
            Assert.Null(timestamp.Attribute("Id"));
            Assert.Equal("TS-SYNTH-0001", (string)timestamp.Attribute(Utility + "Id"));
            var element = wire.Descendants(Hl7 + "PurposeOfUse").Single();
            Assert.Equal(purpose, (string)element.Attribute("code"));
            Assert.Equal(display, (string)element.Attribute("displayName"));
            Assert.Equal("2.16.840.1.113883.3.18.7.1", (string)element.Attribute("codeSystem"));
            Assert.Equal(Hl7 + "CE", TypeName(element));
            Assert.Equal(Hl7 + "CE", TypeName(wire.Descendants(Hl7 + "Role").Single()));
        }
    }

    private static void Header(XElement root, string purpose, bool holder)
    {
        Assert.Equal(Security + "Security", root.Name);
        var timestamp = Assert.Single(root.Elements(Utility + "Timestamp"));
        Assert.Null(timestamp.Attribute("Id"));
        Assert.Equal("TS-TEFCA-0001", (string)timestamp.Attribute(Utility + "Id"));
        var assertion = Assert.Single(root.Elements(Saml + "Assertion"));
        Assert.Equal(purpose is "T-IAS" ? "alex@example.invalid" : "clinician@example.invalid",
            assertion.Element(Saml + "Subject").Element(Saml + "NameID").Value);
        Assert.Equal("https://responder.example.invalid/tefca/iti55",
            Assert.Single(assertion.Element(Saml + "Conditions").Element(Saml + "AudienceRestriction").Elements(Saml + "Audience")).Value);
        Assert.Equal((string)assertion.Attribute("IssueInstant"), (string)assertion.Element(Saml + "Conditions").Attribute("NotBefore"));
        var data = Assert.Single(assertion.Descendants(Saml + "SubjectConfirmationData"));
        if (holder) Assert.Equal("synthetic-holder-01", data.Element(Dsig + "KeyInfo").Element(Dsig + "KeyName").Value);
        else Assert.Empty(data.Elements(Dsig + "KeyInfo"));
        Assert.Equal("192.0.2.10", (string)assertion.Descendants(Saml + "SubjectLocality").Single().Attribute("Address"));
        XElement Value(string name) => Assert.Single(Assert.Single(assertion.Descendants(Saml + "Attribute"),
            a => string.Equals(name, (string)a.Attribute("Name"), StringComparison.Ordinal)).Elements(Saml + "AttributeValue"));
        Assert.Equal(PatientId, Value(Resource).Value);
        Assert.Equal("Organization/clinic-0001", Value(Xspa + "organization-id").Value);
        Assert.Equal("urn:oid:2.16.840.1.113883.3.99999.1", Value("urn:ihe:iti:xca:2010:homeCommunityId").Value);
        Assert.Equal(Hl7 + "CE", TypeName(Value(Role).Element(Hl7 + "Role")));
        XElement xp = Value(Xspa + "purposeofuse").Element(Hl7 + "PurposeOfUse");
        Assert.Equal(Hl7 + "CE", TypeName(xp));
        Assert.Equal(SystemId, (string)xp.Attribute("codeSystem"));
        Assert.Equal(purpose, (string)xp.Attribute("code"));
    }

    private static XName TypeName(XElement value)
    {
        var parts = value.Attribute(Xsi + "type").Value.Split(':');
        XNamespace ns = parts.Length == 1 ? value.GetDefaultNamespace() : value.GetNamespaceOfPrefix(Assert.Single(parts[..^1]));
        return ns + parts[^1];
    }

    private static void Claims(WsseSecurityHeader header, string purpose, bool holder)
    {
        Assert.Equal("TS-TEFCA-0001", header.Timestamp.Id);
        var assertion = header.Assertion;
        Assert.Equal("client.example.invalid", assertion.AuthnStatement.SubjectLocality.DnsName);
        var confirmation = assertion.Subject.SubjectConfirmation;
        Assert.Equal("urn:oasis:names:tc:SAML:2.0:cm:" + (holder ? "holder-of-key" : "bearer"), confirmation.Method);
        Assert.Equal(holder ? "synthetic-holder-01" : null, confirmation.SubjectConfirmationData.KeyInfo?.KeyName);
        var claims = assertion.AttributeStatements.SelectMany(s => s.Attributes).ToArray();
        SamlAttributeValue Claim(string name) => Assert.Single(Assert.Single(claims,
            a => string.Equals(name, a.Name, StringComparison.Ordinal)).AttributeValues);
        Assert.Equal(PatientId, Claim(Resource).StringValue);
        Assert.Equal("Organization/clinic-0001", Claim(Xspa + "organization-id").StringValue);
        Assert.Equal("Synthetic Initiating Clinic", Claim(Xspa + "organization").StringValue);
        bool individual = purpose is "T-IAS";
        Assert.Equal(individual ? "Alex Example" : "Synthetic Clinician", Claim(Xspa + "subject-id").StringValue);
        if (individual) Assert.DoesNotContain(claims, a => string.Equals(a.Name, Xspa + "npi", StringComparison.Ordinal));
        else Assert.Equal("0000000000", Claim(Xspa + "npi").StringValue);
        Assert.Equal(individual ? "PATIENT" : "CLINICIAN", Claim(Role).Role.Code);
        Assert.Equal(new XmlQualifiedName("CE", Hl7.NamespaceName), Claim(Role).Role.ExplicitType);
        var xp = Claim(Xspa + "purposeofuse").PurposeOfUse;
        Assert.Equal(new XmlQualifiedName("CE", Hl7.NamespaceName), xp.ExplicitType);
        Assert.Equal((purpose, SystemId), (xp.Code, xp.CodeSystem));
    }
}
