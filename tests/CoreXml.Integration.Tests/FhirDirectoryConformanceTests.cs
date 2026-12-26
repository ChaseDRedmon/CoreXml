using CoreXml.Healthcare.Contracts.Fhir;
using System.Xml.Linq;
using static CoreXml.Healthcare.Contracts.Fhir.FhirDirectoryFixtures;
using static CoreXml.Healthcare.Contracts.Fhir.FhirNamespaces;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Integration.Tests;

public sealed partial class FhirDirectoryHealthcareTests
{
    private static readonly string? CaptureDirectory = Environment.GetEnvironmentVariable("STX_DIRECTORY_WIRE_DIR");
    [TestCase(0,0)]
    [TestCase(1,1)]
    [TestCase(3,2)]
    [TestCase(10,5)]
    public async Task Search_results_count_only_matches(int size, int total)
    {
        var bundle = CreateDirectoryBundle(size);
        await VerifyFullParityAsync(bundle, (_, actual) =>
        {
            actual.Total!.Value.ShouldBe(total);
            (actual.Entries?.Count ?? 0).ShouldBe(size);
            actual.Timestamp!.Value.ShouldBe("2026-04-01T12:00:00Z");
            for (int i = 0; i < size; i++)
            {
                var entry = actual.Entries![i];
                if ((i & 1) == 0)
                {
                    entry.Search!.Mode!.Value.ShouldBe("match");
                    var org = entry.Resource!.Organization!;
                    var location = (org.Contained!).ShouldHaveSingleItem().Location!;
                    var ext = ((org.Addresses!).ShouldHaveSingleItem().Extensions!).ShouldHaveSingleItem();
                    ext.Url.ShouldBe(SequoiaLocationExt);
                    ext.ValueReference!.Reference!.Value.ShouldBe("#" + location.Id!.Value);
                }
                else
                {
                    entry.Search!.Mode!.Value.ShouldBe("include");
                    var org = actual.Entries[i - 1].Resource!.Organization!;
                    var endpoint = entry.Resource!.Endpoint!;
                    (org.Endpoints!).ShouldHaveSingleItem().Reference!.Value.ShouldBe("Endpoint/" + endpoint.Id!.Value);
                    endpoint.ManagingOrganization!.Reference!.Value.ShouldBe("Organization/" + org.Id!.Value);
                }
            }
        });
    }
    [TestCase(0,ConnectionType,"ihe-xcpd","XCPD ITI-55")]
    [TestCase(1,ConnectionType,"ihe-xca","XCA ITI-38")]
    [TestCase(2,ConnectionType,"ihe-xca","XCA ITI-39")]
    [TestCase(3,SequoiaConnectionType,"ihe-xcdr","XCDR ITI-80")]
    [TestCase(4,ConnectionType,"hl7-fhir-rest","FHIR REST")]
    public void Endpoint_codes_match_their_system_and_keep_the_transaction_distinct(int index, string system, string protocol, string transaction)
    {
        var ep = CreateEndpoint(index);
        ep.ConnectionType!.System!.Value.ShouldBe(system);
        ep.ConnectionType.Code!.Value.ShouldBe(protocol);
        if (protocol is "hl7-fhir-rest")
            ep.Extensions!.Single(x => x.Url is SequoiaVersionExt).ValueString!.Value.ShouldBe("4.0.1");
        foreach (var extensions in new[] { ep.Extensions!, CreateOrganization(index).Extensions! })
        {
            var coding = (extensions.Single(x => x.Url is SequoiaTransactionExt).ValueCodeableConcept!.Codings!).ShouldHaveSingleItem();
            coding.System!.Value.ShouldBe(SequoiaTransactionCode);
            coding.Code!.Value.ShouldBe(transaction);
            var purpose = (extensions.Single(x => x.Url is SequoiaPurposesOfUseExt).ValueCodeableConcept!.Codings!).ShouldHaveSingleItem();
            purpose.System!.Value.ShouldBe(SequoiaPurposeCode);
            purpose.Code!.Value.ShouldBe("T-TREAT");
        }
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task Directory_nodes_distinguish_assigned_from_new_entities(bool assigned)
    {
        var org = CreateDirectoryNode(1, assigned);
        await VerifyFullParityAsync(org, (_, actual) =>
        {
            actual.Identifiers!.Count.ShouldBe(assigned ? 3 : 2);
            var hcid = actual.Identifiers.Single(x => x.Type?.Codings?[0].Code?.Value is "HCID");
            hcid.Value!.Value.ShouldBe("urn:oid:" + actual.Id!.Value);
            actual.Identifiers.Single(x => x.System?.Value is UsNpi).Value!.Value!.Length.ShouldBe(10);
            var tefca = actual.Identifiers.Where(x => x.Type?.Codings?[0].Code?.Value is "TEFCAID");
            if (!assigned) tefca.ShouldBeEmpty();
            else
            {
                var id = tefca.ShouldHaveSingleItem();
                id.System!.Value.ShouldBe("urn:ietf:rfc:3986");
                id.Value!.Value.ShouldBe(SyntheticOidPrefix + "2.2");
                var coding = (id.Type!.Codings!).ShouldHaveSingleItem();
                coding.System!.Value.ShouldBe(SequoiaIdentifierCode);
                coding.Code!.Value.ShouldBe("TEFCAID");
            }
            var endpoint = actual.Contained![1].Endpoint!;
            (actual.Endpoints!).ShouldHaveSingleItem().Reference!.Value.ShouldBe("#" + endpoint.Id!.Value);
            endpoint.ManagingOrganization!.Reference!.Value.ShouldBe("#");
            actual.Text!.Div.ShouldBe(actual.Name!.Value);
            endpoint.Period!.Start!.Value.ShouldBe("2026-01-01");
            endpoint.Period.End!.Value.ShouldBe("2027-01-01");
            (endpoint.Headers!).ShouldHaveSingleItem().Value.ShouldBe("X-Example: synthetic");
            (endpoint.Contacts!).ShouldHaveSingleItem().Value!.Value.ShouldBe("service@example.invalid");
            var contact = (actual.Contacts!).ShouldHaveSingleItem();
            (contact.Purpose!.Codings!).ShouldHaveSingleItem().Code!.Value.ShouldBe("ADMIN");
            contact.Name!.Text!.Value.ShouldBe("Example, Alex");
            NUnit.Framework.Assert.That(contact.Telecoms!.Select(t => t.System!.Value!), Is.EqualTo(["phone", "email"]).Using((IEqualityComparer<string>)StringComparer.Ordinal));
            var address = (actual.Addresses!).ShouldHaveSingleItem();
            (address.Lines!).ShouldHaveSingleItem().Value!.ShouldContain("Suite 100",Case.Sensitive);
            address.Text!.Value!.ShouldContain("Testville",Case.Sensitive);
        });
        CheckAndCapture(assigned ? "published" : "new", org);
    }

    [Test]
    public async Task Primitive_id_and_absent_reason_survive_without_inventing_false_zero_or_empty_values()
    {
        var org = CreateOrganization(1);
        org.Active = new() { Id = "flag", Extensions = Missing() };
        org.Aliases = [new() { Id = "alias", Extensions = Missing() }];
        var position = org.Contained![0].Location!.Position!;
        position.Longitude = new() { Id = "lng", Extensions = Missing() };
        position.Latitude = new() { Value = 0 };
        await VerifyFullParityAsync(org, (_, actual) =>
        {
            actual.Active!.Value.ShouldBeNull();
            actual.Active.Id.ShouldBe("flag");
            (actual.Active.Extensions!).ShouldHaveSingleItem().ValueCode!.Value.ShouldBe("unknown");
            var alias = (actual.Aliases!).ShouldHaveSingleItem();
            alias.Value.ShouldBeNull();
            alias.Id.ShouldBe("alias");
            (alias.Extensions!).ShouldHaveSingleItem().Url.ShouldBe(DataAbsentReason);
            var point = actual.Contained![0].Location!.Position!;
            point.Longitude!.Value.ShouldBeNull();
            point.Latitude!.Value.ShouldBe(0m);
        });
        CheckAndCapture("absent", org);
        var bundle = CreateDirectoryBundle(0);
        bundle.Total = new() { Id = "total", Extensions = Missing() };
        await VerifyFullParityAsync(bundle, (_, actual) =>
        {
            actual.Total!.Value.ShouldBeNull();
            (actual.Total.Extensions!).ShouldHaveSingleItem().ValueCode!.Value.ShouldBe("unknown");
        });
        var endpoint = CreateEndpoint(0);
        endpoint.Address = new() { Extensions = Missing() };
        endpoint.Id = new() { Extensions = Missing() };
        endpoint.Status = new() { Extensions = Missing() };
        endpoint.Meta!.LastUpdated = new() { Extensions = Missing() };
        endpoint.Identifiers![0].System = new() { Extensions = Missing() };
        await VerifyFullParityAsync(endpoint, (_, actual) =>
        {
            actual.Id!.Value.ShouldBeNull();
            actual.Address!.Value.ShouldBeNull();
            actual.Status!.Value.ShouldBeNull();
            actual.Meta!.LastUpdated!.Value.ShouldBeNull();
            (actual.Identifiers!).ShouldHaveSingleItem().System!.Value.ShouldBeNull();
        });

        static List<FhirPrimitiveExtension> Missing() =>
            [new() { Url = DataAbsentReason, ValueCode = new() { Value = "unknown" } }];
    }

    [Test]
    public async Task Nested_extensions_and_explicit_false_round_trip()
    {
        var org = CreateOrganization(0);
        org.Active!.Value = false;
        org.Extensions!.Add(new()
        {
            Url = "https://example.invalid/StructureDefinition/local",
            Extensions =
            [
                new() { Url = "domain", ValueCode = new() { Value = "RCE" } },
                new()
                {
                    Url = "service",
                    Extensions = [new() { Url = "label", ValueString = new() { Value = "A & B" } }],
                },
            ],
        });
        await VerifyFullParityAsync(org, (_, actual) =>
        {
            actual.Active!.Value.ShouldBe(false);
            var children = actual.Extensions![^1].Extensions!;
            children[0].ValueCode!.Value.ShouldBe("RCE");
            (children[1].Extensions!).ShouldHaveSingleItem().ValueString!.Value.ShouldBe("A & B");
        });
    }

    [Test]
    public void Reject_empty_attribute_values_and_negative_unsigned_numbers()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new FhirString { Value = "" });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new FhirId { Value = "  " });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new FhirCode { Id = "\t" });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new FhirPrimitiveExtension { Url = " " });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new FhirUnsignedInt { Value = -1 });
    }

    private static void CheckAndCapture<T>(string scenario, T value) where T : class
    {
        using var stream = new MemoryStream();
        new BclSerializer(typeof(T)).Serialize(stream, value);
        Check("native", stream.ToArray());
        Check("stx-reflection", StxSerializer.SerializeToUtf8Bytes(value, s_stxOptions));
        Check("stx-sourcegen", StxSerializer.SerializeToUtf8Bytes(value, FhirDirectoryXmlContext.Default));

        void Check(string mode, byte[] data)
        {
            using var source = new MemoryStream(data, writable: false);
            var node = XElement.Load(source);
            node.DescendantsAndSelf().Attributes().Any(a => string.IsNullOrWhiteSpace(a.Value)).ShouldBeFalse();
            if (scenario is "absent")
            {
                var missing = node.Descendants().Where(x => (string?)x.Attribute("id") is "alias" or "flag" or "lng").ToArray();
                missing.Length.ShouldBe(3);
                missing.ShouldAllMatch(x => x.Attribute("value").ShouldBeNull());
            }
            else node.Descendants(XName.Get("div", Xhtml)).ShouldHaveSingleItem();
            Capture(mode, scenario, data);
        }
    }

    private static void Capture(string mode, string scenario, byte[] data)
    {
        if (CaptureDirectory is not { Length: > 0 } root) return;
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        string folder = Path.Combine(root, config, Environment.Version.ToString());
        Directory.CreateDirectory(folder);
        using var output = File.Open(Path.Combine(folder, mode + "-" + scenario + ".xml"), FileMode.CreateNew);
        output.Write(data);
    }
}
