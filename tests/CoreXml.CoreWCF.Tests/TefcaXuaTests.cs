// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CoreXml.Healthcare.Contracts.Carequality;
using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using static CoreXml.CoreWCF.Tests.XcpdWire;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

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
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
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
            var header = outgoing.Elements(Soap + "Header").ShouldHaveSingleItem();
            header.Element(Wsa + "Action").Value.ShouldBe(TefcaNamespaces.Iti55Action);
            header.Element(Wsa + "MessageID").Value.ShouldBe(id);
            Header(header.Elements(Security + "Security").ShouldHaveSingleItem(), purpose, holder);
            int calls = endpoint.Service.Calls;
            var reply = await TefcaXuaHost.Send(client, bytes);
            Capture(label, "reply", reply);
            endpoint.Service.Calls.ShouldBe(calls + 1);
            var actual = endpoint.Service.Last;
            actual.Request.Id.Extension.ShouldBe("MSG-0001");
            Claims(actual.Security, purpose, holder);
            var response = XElement.Load(new MemoryStream(reply));
            var addressing = response.Elements(Soap + "Header").ShouldHaveSingleItem();
            addressing.Element(Wsa + "RelatesTo").Value.ShouldBe(id);
            addressing.Element(Wsa + "Action").Value.ShouldBe(TefcaNamespaces.Iti55ReplyAction);
            addressing.Elements(Security + "Security").ShouldBeEmpty();
            XElement result = response.Element(Soap + "Body").Elements().ShouldHaveSingleItem();
            var value = result.Descendants(Hl7 + "queryMatchObservation").ShouldHaveSingleItem().Element(Hl7 + "value");
            TypeName(value).ShouldBe(Hl7 + "INT");
            ((string)value.Attribute("value")).ShouldBe("98");
            foreach (string reader in Modes)
            {
                var patient = Read<XcpdResponse>(result, reader).ControlActProcess.Subjects.Single()
                    .RegistrationEvent.Subject1.Patient;
                var score = patient.SubjectOf1.QueryMatchObservation.Value;
                score.Value.ShouldBe(98);
                score.ExplicitType.ShouldBe(new XmlQualifiedName("INT", Hl7.NamespaceName));
            }
        }
    }
    [TestCase("T-TREAT","Treatment")]
    [TestCase("T-TRTMNT","Treatment")]
    [TestCase("T-PYMNT","Payment")]
    [TestCase("T-HCO","Health Care Operations")]
    [TestCase("T-PH","Public Health")]
    [TestCase("T-IAS","Individual Access Services")]
    [TestCase("T-GOVDTRM","Government Benefits Determination")]
    public void Profile_codes_and_claims_cross_read_by_name(string purpose, string display)
    {
        TefcaXmlContext.Default.GetTypeInfo(typeof(WsseSecurityHeader)).ShouldNotBeNull();
        var sample = TefcaXuaHost.Query(purpose, false).Security;
        foreach (string writer in Modes)
        {
            var wire = Write(sample, writer);
            Header(wire, purpose, false);
            ((string)wire.Descendants(Hl7 + "PurposeOfUse").Single().Attribute("displayName")).ShouldBe(display);
            foreach (string reader in Modes) Claims(Read<WsseSecurityHeader>(wire, reader), purpose, false);
        }
    }

    [Test]
    public void Profile_rejects_missing_authority_and_unsupported_exchange_purposes()
    {
        var query = XcpdFixtures.Request();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => TefcaXuaFixtures.Create(query, "TREATMENT"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => TefcaXuaFixtures.Create(query, "T-PH-ELR"));
        query.ControlActProcess.QueryByParameter.ParameterList.LivingSubjectIds.Single().Value.Root = null;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => TefcaXuaFixtures.Create(query));
    }
    [TestCase("TREATMENT","Treatment")]
    [TestCase("PAYMENT","Payment")]
    [TestCase("TEST-ONLY",null)]
    public void Carequality_keeps_its_distinct_vocabulary_and_never_guesses_treatment(string purpose, string display)
    {
        var sample = CarequalitySyntheticFixtures.CreateXuaSecurityHeader(purpose);
        foreach (string writer in Modes)
        {
            var wire = Write(sample, writer);
            var timestamp = wire.Element(Utility + "Timestamp");
            timestamp.Attribute("Id").ShouldBeNull();
            ((string)timestamp.Attribute(Utility + "Id")).ShouldBe("TS-SYNTH-0001");
            var element = wire.Descendants(Hl7 + "PurposeOfUse").Single();
            ((string)element.Attribute("code")).ShouldBe(purpose);
            ((string)element.Attribute("displayName")).ShouldBe(display);
            ((string)element.Attribute("codeSystem")).ShouldBe("2.16.840.1.113883.3.18.7.1");
            TypeName(element).ShouldBe(Hl7 + "CE");
            TypeName(wire.Descendants(Hl7 + "Role").Single()).ShouldBe(Hl7 + "CE");
        }
    }

    private static void Header(XElement root, string purpose, bool holder)
    {
        root.Name.ShouldBe(Security + "Security");
        var timestamp = root.Elements(Utility + "Timestamp").ShouldHaveSingleItem();
        timestamp.Attribute("Id").ShouldBeNull();
        ((string)timestamp.Attribute(Utility + "Id")).ShouldBe("TS-TEFCA-0001");
        var assertion = root.Elements(Saml + "Assertion").ShouldHaveSingleItem();
        assertion.Element(Saml + "Subject").Element(Saml + "NameID").Value.ShouldBe(purpose is "T-IAS" ? "alex@example.invalid" : "clinician@example.invalid");
        assertion.Element(Saml + "Conditions").Element(Saml + "AudienceRestriction").Elements(Saml + "Audience").ShouldHaveSingleItem().Value.ShouldBe("https://responder.example.invalid/tefca/iti55");
        ((string)assertion.Element(Saml + "Conditions").Attribute("NotBefore")).ShouldBe((string)assertion.Attribute("IssueInstant"));
        var data = assertion.Descendants(Saml + "SubjectConfirmationData").ShouldHaveSingleItem();
        if (holder) data.Element(Dsig + "KeyInfo").Element(Dsig + "KeyName").Value.ShouldBe("synthetic-holder-01");
        else data.Elements(Dsig + "KeyInfo").ShouldBeEmpty();
        ((string)assertion.Descendants(Saml + "SubjectLocality").Single().Attribute("Address")).ShouldBe("192.0.2.10");
        XElement Value(string name) => assertion.Descendants(Saml + "Attribute").Where(a => string.Equals(name, (string)a.Attribute("Name"), StringComparison.Ordinal)).ShouldHaveSingleItem().Elements(Saml + "AttributeValue").ShouldHaveSingleItem();
        Value(Resource).Value.ShouldBe(PatientId);
        Value(Xspa + "organization-id").Value.ShouldBe("Organization/clinic-0001");
        Value("urn:ihe:iti:xca:2010:homeCommunityId").Value.ShouldBe("urn:oid:2.16.840.1.113883.3.99999.1");
        TypeName(Value(Role).Element(Hl7 + "Role")).ShouldBe(Hl7 + "CE");
        XElement xp = Value(Xspa + "purposeofuse").Element(Hl7 + "PurposeOfUse");
        TypeName(xp).ShouldBe(Hl7 + "CE");
        ((string)xp.Attribute("codeSystem")).ShouldBe(SystemId);
        ((string)xp.Attribute("code")).ShouldBe(purpose);
    }

    private static XName TypeName(XElement value)
    {
        var parts = value.Attribute(Xsi + "type").Value.Split(':');
        XNamespace ns = parts.Length == 1 ? value.GetDefaultNamespace() : value.GetNamespaceOfPrefix(parts[..^1].ShouldHaveSingleItem());
        return ns + parts[^1];
    }

    private static void Claims(WsseSecurityHeader header, string purpose, bool holder)
    {
        header.Timestamp.Id.ShouldBe("TS-TEFCA-0001");
        var assertion = header.Assertion;
        assertion.AuthnStatement.SubjectLocality.DnsName.ShouldBe("client.example.invalid");
        var confirmation = assertion.Subject.SubjectConfirmation;
        confirmation.Method.ShouldBe("urn:oasis:names:tc:SAML:2.0:cm:" + (holder ? "holder-of-key" : "bearer"));
        (confirmation.SubjectConfirmationData.KeyInfo?.KeyName).ShouldBe(holder ? "synthetic-holder-01" : null);
        var claims = assertion.AttributeStatements.SelectMany(s => s.Attributes).ToArray();
        SamlAttributeValue Claim(string name) => claims.Where(a => string.Equals(name, a.Name, StringComparison.Ordinal)).ShouldHaveSingleItem().AttributeValues.ShouldHaveSingleItem();
        Claim(Resource).StringValue.ShouldBe(PatientId);
        Claim(Xspa + "organization-id").StringValue.ShouldBe("Organization/clinic-0001");
        Claim(Xspa + "organization").StringValue.ShouldBe("Synthetic Initiating Clinic");
        bool individual = purpose is "T-IAS";
        Claim(Xspa + "subject-id").StringValue.ShouldBe(individual ? "Alex Example" : "Synthetic Clinician");
        if (individual) claims.Any(a => string.Equals(a.Name, Xspa + "npi", StringComparison.Ordinal)).ShouldBeFalse();
        else Claim(Xspa + "npi").StringValue.ShouldBe("0000000000");
        Claim(Role).Role.Code.ShouldBe(individual ? "PATIENT" : "CLINICIAN");
        Claim(Role).Role.ExplicitType.ShouldBe(new XmlQualifiedName("CE", Hl7.NamespaceName));
        var xp = Claim(Xspa + "purposeofuse").PurposeOfUse;
        xp.ExplicitType.ShouldBe(new XmlQualifiedName("CE", Hl7.NamespaceName));
        ((xp.Code, xp.CodeSystem)).ShouldBe((purpose, SystemId));
    }
}
