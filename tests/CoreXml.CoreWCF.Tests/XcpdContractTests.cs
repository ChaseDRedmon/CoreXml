using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using static CoreXml.CoreWCF.Tests.XcpdWire;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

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
    [UseCoreXml]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(XcpdQueryMessage query);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IXcpdGenerated
{
    [UseCoreXml(typeof(TefcaXmlContext))]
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
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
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
            query.Name.ShouldBe(Hl7 + "PRPA_IN201305UV02");
            Endpoint(query, "receiver", "RCV", target);
            Endpoint(query, "sender", "SND", XcpdFixtures.Initiator);
            var act = One(query, "controlActProcess");
            var local = One(act, "queryByParameter", "parameterList", "livingSubjectId", "value");
            Identifier(One(act, "authorOrPerformer", "assignedDevice", "id"), (string)local.Attribute("root"), null);
            Query(One(act, "queryByParameter"), key);

            XElement response = await PostAsync(http, mode, "urn:hl7-org:v3:PRPA_IN201305UV02:CrossGatewayPatientDiscovery",
                "urn:hl7-org:v3:PRPA_IN201306UV02:CrossGatewayPatientDiscovery", $"sync-{mode}-{seed}",
                query, $"urn:uuid:{Guid.NewGuid():D}");
            response.Name.ShouldBe(Hl7 + "PRPA_IN201306UV02");
            Endpoint(response, "receiver", "RCV", XcpdFixtures.Initiator);
            Endpoint(response, "sender", "SND", XcpdFixtures.Responder);
            response.DescendantsAndSelf().Attributes(Xsi + "nil").ShouldBeEmpty();
            response.DescendantsAndSelf().Attributes().Any(a =>
                a.Name.LocalName is "root" or "code" && string.IsNullOrWhiteSpace(a.Value)).ShouldBeFalse();
            var ack = One(response, "acknowledgement");
            Code(ack, "typeCode").ShouldBe(detail is null ? "AA" : "AE");
            Identifier(One(ack, "targetMessage", "id"), XcpdFixtures.Initiator + ".100", "MSG-" + key);
            var reply = One(response, "controlActProcess");
            var queryAck = One(reply, "queryAck");
            Identifier(One(queryAck, "queryId"), XcpdFixtures.Initiator + ".200", "QRY-" + key);
            Code(queryAck, "queryResponseCode").ShouldBe(code);
            Code(queryAck, "statusCode").ShouldBe(detail is null ? "deliveredResponse" : "aborted");
            foreach (string forbidden in new[] { "resultTotalQuantity", "resultCurrentQuantity", "resultRemainingQuantity" })
                queryAck.Elements(Hl7 + forbidden).ShouldBeEmpty();
            var echo = queryAck.ElementsAfterSelf().ShouldHaveSingleItem();
            echo.Name.ShouldBe(Hl7 + "queryByParameter");
            Query(echo, key);
            if (code is "OK") Match(One(reply, "subject", "registrationEvent"), key);
            else reply.Descendants(Hl7 + "registrationEvent").ShouldBeEmpty();
            if (detail is null)
            {
                reply.Elements(Hl7 + "reasonOf").ShouldBeEmpty();
                ack.Elements(Hl7 + "acknowledgementDetail").ShouldBeEmpty();
            }
            else
            {
                var error = One(ack, "acknowledgementDetail");
                ((string)error.Attribute("typeCode")).ShouldBe("E");
                One(error, "text").Value.ShouldBe(seed == 3 ? "Unknown responding community" : "Service busy");
                if (seed == 3) One(error, "location").Value.ShouldBe("receiver/device/asAgent/representedOrganization/id/@root");
                var issue = One(reply, "reasonOf", "detectedIssueEvent", "mitigatedBy", "detectedIssueManagement", "code");
                ((string)issue.Attribute("code")).ShouldBe(detail);
                ((string)issue.Attribute("codeSystem")).ShouldBe("1.3.6.1.4.1.19376.1.2.27.3");
            }
            var typed = Read<XcpdResponse>(response, mode);
            typed.ControlActProcess.QueryAck.QueryResponseCode.Code.ShouldBe(code);
            typed.ControlActProcess.QueryByParameter.MatchCriterionList.MinimumDegreeMatch.Value.Value.ShouldBe(90);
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
        names.Length.ShouldBe(2);
        Name(One(names[0], "value"), "Alex", "Search" + key);
        Name(One(names[1], "value"), "Alexandra", "Search" + key);
        ((string)One(list, "mothersMaidenName", "value").Attribute("nullFlavor")).ShouldBe("UNK");
        Identifier(One(list, "principalCareProviderId", "value"), XcpdFixtures.Initiator + ".4", "CARE-" + key);
        NUnit.Framework.Assert.That(One(list, "patientAddress").Elements(Hl7 + "value")
            .Select(e => One(e, "houseNumber").Value), Is.EqualTo(new[] { "11", "12" }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(One(list, "patientTelecom").Elements(Hl7 + "value").Select(e => (string)e.Attribute("value")), Is.EqualTo(new[] { "tel:+1-555-010-0000", "mailto:alex@example.invalid" }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
        One(list, "principalCareProviderId", "semanticsText").Value.ShouldBe("AssignedProvider.id");
        One(list, "mothersMaidenName", "semanticsText").Value.ShouldBe("Person.MothersMaidenName");
    }

    private static void Match(XElement registration, string key)
    {
        XElement entity = One(registration, "custodian", "assignedEntity");
        Identifier(One(entity, "id"), "2.16.840.1.113883.3.99999.2", null);
        Code(entity, "code").ShouldBe("NotHealthDataLocator");
        ((string)One(entity, "code").Attribute("codeSystem")).ShouldBe("1.3.6.1.4.1.19376.1.2.27.2");
        var patient = One(registration, "subject1", "patient");
        Identifier(One(patient, "id"), "2.16.840.1.113883.3.99999.10", "MPI-" + key);
        ((string)One(patient, "id").Attribute("displayable")).ShouldBe("true");
        var person = One(patient, "patientPerson");
        var names = person.Elements(Hl7 + "name").ToArray();
        names.Length.ShouldBe(2);
        Name(names[0], "Alexandra", "Record" + key);
        Name(names[1], "Alex", "Record" + key);
        var addresses = person.Elements(Hl7 + "addr").ToArray();
        addresses.Length.ShouldBe(2);
        One(addresses[0], "county").Value.ShouldBe("Test");
        One(addresses[0], "unitID").Value.ShouldBe("4");
        ((string)addresses[1].Attribute("nullFlavor")).ShouldBe("UNK");
        Identifier(One(person, "asOtherIDs", "id"), XcpdFixtures.Responder + ".9", "LOCAL-" + key);
        Integer(One(patient, "subjectOf1", "queryMatchObservation", "value"), "98");
    }

    private static void Integer(XElement element, string number)
    {
        ((string)element.Attribute("value")).ShouldBe(number);
        var parts = element.Attribute(Xsi + "type").Value.Split(':');
        parts[^1].ShouldBe("INT");
        (parts.Length == 1 ? element.GetDefaultNamespace() : element.GetNamespaceOfPrefix(parts[..^1].ShouldHaveSingleItem())).ShouldBe(Hl7);
    }

    private static void Name(XElement name, string given, string family)
    {
        name.Elements().Select(n => n.Name).ShouldBe(new[] { "prefix", "given", "family", "delimiter", "family", "suffix" }
            .Select(n => Hl7 + n));
        NUnit.Framework.Assert.That(name.Elements().Select(n => n.Value), Is.EqualTo(new[] { "Dr", given, family, "-", "Sample", "PhD" }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(name.Elements().Attributes("qualifier").Select(a => a.Value), Is.EqualTo(new[] { "PR", "BR", "AC" }).Using((IEqualityComparer<string>)StringComparer.Ordinal));
    }

    private static XElement One(XElement root, params string[] path)
    {
        foreach (string tag in path) root = root.Elements(Hl7 + tag).ShouldHaveSingleItem();
        return root;
    }

    private static void Endpoint(XElement root, string name, string role, string community)
    {
        ((string)One(root, name).Attribute("typeCode")).ShouldBe(role);
        Identifier(One(root, name, "device", "asAgent", "representedOrganization", "id"), community, null);
    }

    private static void Identifier(XElement id, string root, string extension)
    {
        ((string)id.Attribute("root")).ShouldBe(root);
        ((string)id.Attribute("extension")).ShouldBe(extension);
    }

    private static string Code(XElement parent, string tag) => (string)One(parent, tag).Attribute("code");
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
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
        receivers.Length.ShouldBe(2);
        var unknown = One(receivers[1], "device", "id");
        unknown.Attribute("root").ShouldBeNull();
        ((string)unknown.Attribute("nullFlavor")).ShouldBe("UNK");
        One(result, "processingCode").Attribute("code").ShouldBeNull();
        var parameters = One(result, "controlActProcess", "queryByParameter", "parameterList");
        var gender = One(parameters, "livingSubjectAdministrativeGender", "value");
        ((string)gender.Attribute("codeSystemVersion")).ShouldBe("1");
        ((string)gender.Attribute("codeSystemName")).ShouldBe("AdministrativeGender");
        One(gender, "originalText").Value.ShouldBe("synthetic & example");
        var translations = gender.Elements(Hl7 + "translation").ToArray();
        translations.Length.ShouldBe(2);
        ((string)translations[0].Attribute("code")).ShouldBe("F1");
        ((string)translations[1].Attribute("nullFlavor")).ShouldBe("UNK");
        var name = One(parameters.Elements(Hl7 + "livingSubjectName").First(), "value");
        name.Value.ShouldBe("Sample, Alex");
        ((string)name.Elements().Last().Attribute("nullFlavor")).ShouldBe("UNK");
    }
    [TestCase("reflection")]
    [TestCase("generated")]
    public void Stock_query_with_an_unknown_name_can_be_echoed_by_the_callback_writer(string mode)
    {
        var request = Read<XcpdRequest>(Write(XcpdFixtures.Request(), "stock"), "stock");
        var unknown = request.ControlActProcess.QueryByParameter.ParameterList.MothersMaidenNames[0].Value;
        unknown.Parts.ShouldBeEmpty();

        var response = Write(XcpdFixtures.Response(request), mode);
        var echo = One(response, "controlActProcess", "queryByParameter");
        Query(echo, "0001");
        One(echo, "parameterList", "mothersMaidenName", "value").Nodes().ShouldBeEmpty();
    }
    [TestCase("reflection")]
    [TestCase("generated")]
    public void Absent_parts_preserve_name_attributes_but_unknown_components_are_rejected(string mode)
    {
        var request = XcpdFixtures.Request();
        var name = request.ControlActProcess.QueryByParameter.ParameterList.LivingSubjectNames[0].Value;
        name.Parts = null;
        name.Parts.ShouldBeEmpty();
        var parameters = One(Write(request, mode), "controlActProcess", "queryByParameter", "parameterList");
        var value = One(parameters.Elements(Hl7 + "livingSubjectName").First(), "value");
        ((string)value.Attribute("use")).ShouldBe("L");
        value.Attribute("nullFlavor").ShouldBeNull();
        value.Nodes().ShouldBeEmpty();

        name.Parts = [new object()];
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Write(request, mode));
    }
    [TestCase("reflection")]
    [TestCase("generated")]
    public void Integer_type_is_a_qualified_name_in_scope(string mode)
    {
        XElement xml = Write(XcpdFixtures.Request(), mode);
        var value = One(xml, "controlActProcess", "queryByParameter", "matchCriterionList", "minimumDegreeMatch", "value");
        value.SetAttributeValue(XNamespace.Xmlns + "v", Hl7.NamespaceName);
        value.SetAttributeValue(Xsi + "type", "v:INT");
        Read<XcpdRequest>(xml, mode).ControlActProcess.QueryByParameter.MatchCriterionList.MinimumDegreeMatch.Value.Value.ShouldBe(90);
        value.SetAttributeValue(XNamespace.Xmlns + "v", "urn:unrelated");
        foreach (string invalid in new[] { "v:INT", "missing:INT", "REAL", null })
        {
            value.SetAttributeValue(Xsi + "type", invalid);
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Read<XcpdRequest>(xml, mode));
        }
    }
}
