using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using Xunit;
using static System.Text.Xml.CoreWCF.Tests.XcpdWire;

namespace System.Text.Xml.CoreWCF.Tests;

[MessageContract(IsWrapped = false)]
public sealed class XcpdQueryMessage
{
    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRequest Request { get; set; }
}

[MessageContract(IsWrapped = false)]
public sealed class XcpdResultMessage
{
    [MessageBodyMember(Name = "PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdResponse Response { get; set; }
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IXcpdStock
{
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(XcpdQueryMessage query);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IXcpdReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(XcpdQueryMessage query);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IXcpdGenerated
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(XcpdQueryMessage query);
}

public sealed class XcpdService : IXcpdStock, IXcpdReflection, IXcpdGenerated
{
    public XcpdResultMessage Discover(XcpdQueryMessage query)
    {
        var request = query.Request;
        var community = request.Receivers.Single().Device.AsAgent.RepresentedOrganization.Id.Root;
        var id = request.ControlActProcess.QueryByParameter.QueryId.Extension;
        var (outcome, seed) = (community, id) switch
        {
            (XcpdFixtures.Responder, "QRY-0001") => (XcpdOutcome.Match, 1),
            (XcpdFixtures.Responder, "QRY-0002") => (XcpdOutcome.NoMatch, 2),
            (XcpdFixtures.Unserved, "QRY-0003") => (XcpdOutcome.UnknownCommunity, 3),
            (XcpdFixtures.Responder, "QRY-0004") => (XcpdOutcome.Busy, 4),
            _ => throw new InvalidOperationException("Unknown test transaction."),
        };
        return new() { Response = XcpdFixtures.Response(request, outcome, seed) };
    }
}

public sealed class XcpdContractTests
{
    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
    public async Task Soap12_returns_targeted_match_no_match_and_application_errors(string mode)
    {
        using var host = Start((builder, binding) =>
        {
            builder.AddService<XcpdService>(s => s.DebugBehavior.IncludeExceptionDetailInFaults = true);
            builder.AddServiceEndpoint<XcpdService, IXcpdStock>(binding, "/stock");
            builder.AddServiceEndpoint<XcpdService, IXcpdReflection>(binding, "/reflection");
            builder.AddServiceEndpoint<XcpdService, IXcpdGenerated>(binding, "/generated");
        });
        using var http = XcpdWire.Client(host);
        foreach (var (seed, target, code, detail) in new[]
        {
            (1, XcpdFixtures.Responder, "OK", (string)null),
            (2, XcpdFixtures.Responder, "NF", null),
            (3, XcpdFixtures.Unserved, "AE", "AnswerNotAvailable"),
            (4, XcpdFixtures.Responder, "AE", "ResponderBusy"),
        })
        {
            string key = $"000{seed}";
            var query = Write(XcpdFixtures.Request(seed, target), "stock");
            Assert.Equal(Hl7 + "PRPA_IN201305UV02", query.Name);
            Endpoint(query, "receiver", "RCV", target);
            Endpoint(query, "sender", "SND", XcpdFixtures.Initiator);
            var act = One(query, "controlActProcess");
            var local = One(act, "queryByParameter", "parameterList", "livingSubjectId", "value");
            Identifier(One(act, "authorOrPerformer", "assignedDevice", "id"), (string)local.Attribute("root"), null);
            Query(One(act, "queryByParameter"), key);

            XElement response = await PostAsync(http, mode, "urn:hl7-org:v3:PRPA_IN201305UV02:CrossGatewayPatientDiscovery",
                "urn:hl7-org:v3:PRPA_IN201306UV02:CrossGatewayPatientDiscovery", $"sync-{mode}-{seed}",
                query, $"urn:uuid:{Guid.NewGuid():D}");
            Assert.Equal(Hl7 + "PRPA_IN201306UV02", response.Name);
            Endpoint(response, "receiver", "RCV", XcpdFixtures.Initiator);
            Endpoint(response, "sender", "SND", XcpdFixtures.Responder);
            Assert.Empty(response.DescendantsAndSelf().Attributes(Xsi + "nil"));
            Assert.DoesNotContain(response.DescendantsAndSelf().Attributes(), a =>
                a.Name.LocalName is "root" or "code" && string.IsNullOrWhiteSpace(a.Value));
            var ack = One(response, "acknowledgement");
            Assert.Equal(detail is null ? "AA" : "AE", Code(ack, "typeCode"));
            Identifier(One(ack, "targetMessage", "id"), XcpdFixtures.Initiator + ".100", "MSG-" + key);
            var reply = One(response, "controlActProcess");
            var queryAck = One(reply, "queryAck");
            Identifier(One(queryAck, "queryId"), XcpdFixtures.Initiator + ".200", "QRY-" + key);
            Assert.Equal(code, Code(queryAck, "queryResponseCode"));
            Assert.Equal(detail is null ? "deliveredResponse" : "aborted", Code(queryAck, "statusCode"));
            foreach (string forbidden in new[] { "resultTotalQuantity", "resultCurrentQuantity", "resultRemainingQuantity" })
                Assert.Empty(queryAck.Elements(Hl7 + forbidden));
            var echo = Assert.Single(queryAck.ElementsAfterSelf());
            Assert.Equal(Hl7 + "queryByParameter", echo.Name);
            Query(echo, key);
            if (code is "OK") Match(One(reply, "subject", "registrationEvent"), key);
            else Assert.Empty(reply.Descendants(Hl7 + "registrationEvent"));
            if (detail is null)
            {
                Assert.Empty(reply.Elements(Hl7 + "reasonOf"));
                Assert.Empty(ack.Elements(Hl7 + "acknowledgementDetail"));
            }
            else
            {
                var error = One(ack, "acknowledgementDetail");
                Assert.Equal("E", (string)error.Attribute("typeCode"));
                Assert.Equal(seed == 3 ? "Unknown responding community" : "Service busy", One(error, "text").Value);
                if (seed == 3) Assert.Equal("receiver/device/asAgent/representedOrganization/id/@root", One(error, "location").Value);
                var issue = One(reply, "reasonOf", "detectedIssueEvent", "mitigatedBy", "detectedIssueManagement", "code");
                Assert.Equal(detail, (string)issue.Attribute("code"));
                Assert.Equal("1.3.6.1.4.1.19376.1.2.27.3", (string)issue.Attribute("codeSystem"));
            }
            var typed = Read<XcpdResponse>(response, mode);
            Assert.Equal(code, typed.ControlActProcess.QueryAck.QueryResponseCode.Code);
            Assert.Equal(90, typed.ControlActProcess.QueryByParameter.MatchCriterionList.MinimumDegreeMatch.Value.Value);
            if (code is "OK")
                Match(One(Write(typed, mode), "controlActProcess", "subject", "registrationEvent"), key);
        }
    }

    private static void Query(XElement parameter, string key)
    {
        Identifier(One(parameter, "queryId"), XcpdFixtures.Initiator + ".200", "QRY-" + key);
        Integer(One(parameter, "matchCriterionList", "minimumDegreeMatch", "value"), "90");
        var list = One(parameter, "parameterList");
        var names = list.Elements(Hl7 + "livingSubjectName").ToArray();
        Assert.Equal(2, names.Length);
        Name(One(names[0], "value"), "Alex", "Search" + key);
        Name(One(names[1], "value"), "Alexandra", "Search" + key);
        Assert.Equal("UNK", (string)One(list, "mothersMaidenName", "value").Attribute("nullFlavor"));
        Identifier(One(list, "principalCareProviderId", "value"), XcpdFixtures.Initiator + ".4", "CARE-" + key);
        Assert.Equal(new[] { "11", "12" }, One(list, "patientAddress").Elements(Hl7 + "value")
            .Select(e => One(e, "houseNumber").Value), StringComparer.Ordinal);
        Assert.Equal(new[] { "tel:+1-555-010-0000", "mailto:alex@example.invalid" },
            One(list, "patientTelecom").Elements(Hl7 + "value").Select(e => (string)e.Attribute("value")), StringComparer.Ordinal);
        Assert.Equal("AssignedProvider.id", One(list, "principalCareProviderId", "semanticsText").Value);
        Assert.Equal("Person.MothersMaidenName", One(list, "mothersMaidenName", "semanticsText").Value);
    }

    private static void Match(XElement registration, string key)
    {
        XElement entity = One(registration, "custodian", "assignedEntity");
        Identifier(One(entity, "id"), "2.16.840.1.113883.3.99999.2", null);
        Assert.Equal("NotHealthDataLocator", Code(entity, "code"));
        Assert.Equal("1.3.6.1.4.1.19376.1.2.27.2", (string)One(entity, "code").Attribute("codeSystem"));
        var patient = One(registration, "subject1", "patient");
        Identifier(One(patient, "id"), "2.16.840.1.113883.3.99999.10", "MPI-" + key);
        Assert.Equal("true", (string)One(patient, "id").Attribute("displayable"));
        var person = One(patient, "patientPerson");
        var names = person.Elements(Hl7 + "name").ToArray();
        Assert.Equal(2, names.Length);
        Name(names[0], "Alexandra", "Record" + key);
        Name(names[1], "Alex", "Record" + key);
        var addresses = person.Elements(Hl7 + "addr").ToArray();
        Assert.Equal(2, addresses.Length);
        Assert.Equal("Test", One(addresses[0], "county").Value);
        Assert.Equal("4", One(addresses[0], "unitID").Value);
        Assert.Equal("UNK", (string)addresses[1].Attribute("nullFlavor"));
        Identifier(One(person, "asOtherIDs", "id"), XcpdFixtures.Responder + ".9", "LOCAL-" + key);
        Integer(One(patient, "subjectOf1", "queryMatchObservation", "value"), "98");
    }

    private static void Integer(XElement element, string number)
    {
        Assert.Equal(number, (string)element.Attribute("value"));
        var parts = element.Attribute(Xsi + "type").Value.Split(':');
        Assert.Equal("INT", parts[^1]);
        Assert.Equal(Hl7, parts.Length == 1 ? element.GetDefaultNamespace() : element.GetNamespaceOfPrefix(Assert.Single(parts[..^1])));
    }

    private static void Name(XElement name, string given, string family)
    {
        Assert.Equal(new[] { "prefix", "given", "family", "delimiter", "family", "suffix" }
            .Select(n => Hl7 + n), name.Elements().Select(n => n.Name));
        Assert.Equal(new[] { "Dr", given, family, "-", "Sample", "PhD" }, name.Elements().Select(n => n.Value), StringComparer.Ordinal);
        Assert.Equal(new[] { "PR", "BR", "AC" }, name.Elements().Attributes("qualifier").Select(a => a.Value), StringComparer.Ordinal);
    }

    private static XElement One(XElement root, params string[] path)
    {
        foreach (string tag in path) root = Assert.Single(root.Elements(Hl7 + tag));
        return root;
    }

    private static void Endpoint(XElement root, string name, string role, string community)
    {
        Assert.Equal(role, (string)One(root, name).Attribute("typeCode"));
        Identifier(One(root, name, "device", "asAgent", "representedOrganization", "id"), community, null);
    }

    private static void Identifier(XElement id, string root, string extension)
    {
        Assert.Equal(root, (string)id.Attribute("root"));
        Assert.Equal(extension, (string)id.Attribute("extension"));
    }

    private static string Code(XElement parent, string tag) => (string)One(parent, tag).Attribute("code");

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
    public void Data_types_preserve_nulls_translations_and_ordered_parts(string mode)
    {
        var request = XcpdFixtures.Request();
        request.Receivers.Add(new() { TypeCode = "RCV", Device = new() { Id = new() { NullFlavor = "UNK" } } });
        var list = request.ControlActProcess.QueryByParameter.ParameterList;
        list.LivingSubjectAdministrativeGender.Value = new()
        {
            Code = "F", CodeSystem = "2.16.840.1.113883.5.1", CodeSystemVersion = "1", CodeSystemName = "AdministrativeGender",
            OriginalText = "synthetic & example",
            Translations = [new() { Code = "F1", CodeSystem = XcpdFixtures.Authority }, new() { NullFlavor = "UNK" }],
        };
        list.LivingSubjectNames[0].Value.Parts =
        [
            new XcpdFamily { Text = "Sample" }, ", ", new XcpdGiven { Qualifier = "CL", Text = "Alex" },
            new XcpdGiven { NullFlavor = "UNK" },
        ];
        request.ProcessingCode = new() { NullFlavor = "UNK" };
        var result = Write(Read<XcpdRequest>(Write(request, mode), mode), mode);
        var receivers = result.Elements(Hl7 + "receiver").ToArray();
        Assert.Equal(2, receivers.Length);
        var unknown = One(receivers[1], "device", "id");
        Assert.Null(unknown.Attribute("root"));
        Assert.Equal("UNK", (string)unknown.Attribute("nullFlavor"));
        Assert.Null(One(result, "processingCode").Attribute("code"));
        var parameters = One(result, "controlActProcess", "queryByParameter", "parameterList");
        var gender = One(parameters, "livingSubjectAdministrativeGender", "value");
        Assert.Equal("1", (string)gender.Attribute("codeSystemVersion"));
        Assert.Equal("AdministrativeGender", (string)gender.Attribute("codeSystemName"));
        Assert.Equal("synthetic & example", One(gender, "originalText").Value);
        var translations = gender.Elements(Hl7 + "translation").ToArray();
        Assert.Equal(2, translations.Length);
        Assert.Equal("F1", (string)translations[0].Attribute("code"));
        Assert.Equal("UNK", (string)translations[1].Attribute("nullFlavor"));
        var name = One(parameters.Elements(Hl7 + "livingSubjectName").First(), "value");
        Assert.Equal("Sample, Alex", name.Value);
        Assert.Equal("UNK", (string)name.Elements().Last().Attribute("nullFlavor"));
    }

    [Theory]
    [InlineData("reflection")]
    [InlineData("generated")]
    public void Stock_query_with_an_unknown_name_can_be_echoed_by_the_callback_writer(string mode)
    {
        var request = Read<XcpdRequest>(Write(XcpdFixtures.Request(), "stock"), "stock");
        var unknown = request.ControlActProcess.QueryByParameter.ParameterList.MothersMaidenNames[0].Value;
        Assert.Empty(unknown.Parts);

        var response = Write(XcpdFixtures.Response(request), mode);
        var echo = One(response, "controlActProcess", "queryByParameter");
        Query(echo, "0001");
        Assert.Empty(One(echo, "parameterList", "mothersMaidenName", "value").Nodes());
    }

    [Theory]
    [InlineData("reflection")]
    [InlineData("generated")]
    public void Absent_parts_preserve_name_attributes_but_unknown_components_are_rejected(string mode)
    {
        var request = XcpdFixtures.Request();
        var name = request.ControlActProcess.QueryByParameter.ParameterList.LivingSubjectNames[0].Value;
        name.Parts = null;
        Assert.Empty(name.Parts);
        var parameters = One(Write(request, mode), "controlActProcess", "queryByParameter", "parameterList");
        var value = One(parameters.Elements(Hl7 + "livingSubjectName").First(), "value");
        Assert.Equal("L", (string)value.Attribute("use"));
        Assert.Null(value.Attribute("nullFlavor"));
        Assert.Empty(value.Nodes());

        name.Parts = [new object()];
        Assert.Throws<XmlException>(() => Write(request, mode));
    }

    [Theory]
    [InlineData("reflection")]
    [InlineData("generated")]
    public void Integer_type_is_a_qualified_name_in_scope(string mode)
    {
        XElement xml = Write(XcpdFixtures.Request(), mode);
        var value = One(xml, "controlActProcess", "queryByParameter", "matchCriterionList", "minimumDegreeMatch", "value");
        value.SetAttributeValue(XNamespace.Xmlns + "v", Hl7.NamespaceName);
        value.SetAttributeValue(Xsi + "type", "v:INT");
        Assert.Equal(90, Read<XcpdRequest>(xml, mode).ControlActProcess.QueryByParameter.MatchCriterionList.MinimumDegreeMatch.Value.Value);
        value.SetAttributeValue(XNamespace.Xmlns + "v", "urn:unrelated");
        foreach (string invalid in new[] { "v:INT", "missing:INT", "REAL", null })
        {
            value.SetAttributeValue(Xsi + "type", invalid);
            Assert.Throws<XmlException>(() => Read<XcpdRequest>(xml, mode));
        }
    }
}
