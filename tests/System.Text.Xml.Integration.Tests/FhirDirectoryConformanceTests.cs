using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Xml.Linq;
using Xunit;
using static System.Text.Xml.Healthcare.Contracts.Fhir.FhirDirectoryFixtures;
using static System.Text.Xml.Healthcare.Contracts.Fhir.FhirNamespaces;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

public sealed partial class FhirDirectoryHealthcareTests
{
    private static readonly string? CaptureDirectory = Environment.GetEnvironmentVariable("STX_DIRECTORY_WIRE_DIR");

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(10, 5)]
    public async Task Search_results_count_only_matches(int size, int total)
    {
        var bundle = CreateDirectoryBundle(size);
        await VerifyFullParityAsync(bundle, (_, actual) =>
        {
            Assert.Equal(total, actual.Total!.Value);
            Assert.Equal(size, actual.Entries?.Count ?? 0);
            Assert.Equal("2026-04-01T12:00:00Z", actual.Timestamp!.Value);
            for (int i = 0; i < size; i++)
            {
                var entry = actual.Entries![i];
                if ((i & 1) == 0)
                {
                    Assert.Equal("match", entry.Search!.Mode!.Value);
                    var org = entry.Resource!.Organization!;
                    var location = Assert.Single(org.Contained!).Location!;
                    var ext = Assert.Single(Assert.Single(org.Addresses!).Extensions!);
                    Assert.Equal(SequoiaLocationExt, ext.Url);
                    Assert.Equal("#" + location.Id!.Value, ext.ValueReference!.Reference!.Value);
                }
                else
                {
                    Assert.Equal("include", entry.Search!.Mode!.Value);
                    var org = actual.Entries[i - 1].Resource!.Organization!;
                    var endpoint = entry.Resource!.Endpoint!;
                    Assert.Equal("Endpoint/" + endpoint.Id!.Value, Assert.Single(org.Endpoints!).Reference!.Value);
                    Assert.Equal("Organization/" + org.Id!.Value, endpoint.ManagingOrganization!.Reference!.Value);
                }
            }
        });
    }

    [Theory]
    [InlineData(0, ConnectionType, "ihe-xcpd", "XCPD ITI-55")]
    [InlineData(1, ConnectionType, "ihe-xca", "XCA ITI-38")]
    [InlineData(2, ConnectionType, "ihe-xca", "XCA ITI-39")]
    [InlineData(3, SequoiaConnectionType, "ihe-xcdr", "XCDR ITI-80")]
    [InlineData(4, ConnectionType, "hl7-fhir-rest", "FHIR REST")]
    public void Endpoint_codes_match_their_system_and_keep_the_transaction_distinct(int index, string system, string protocol, string transaction)
    {
        var ep = CreateEndpoint(index);
        Assert.Equal(system, ep.ConnectionType!.System!.Value);
        Assert.Equal(protocol, ep.ConnectionType.Code!.Value);
        if (protocol is "hl7-fhir-rest")
            Assert.Equal("4.0.1", ep.Extensions!.Single(x => x.Url is SequoiaVersionExt).ValueString!.Value);
        foreach (var extensions in new[] { ep.Extensions!, CreateOrganization(index).Extensions! })
        {
            var coding = Assert.Single(extensions.Single(x => x.Url is SequoiaTransactionExt).ValueCodeableConcept!.Codings!);
            Assert.Equal(SequoiaTransactionCode, coding.System!.Value);
            Assert.Equal(transaction, coding.Code!.Value);
            var purpose = Assert.Single(extensions.Single(x => x.Url is SequoiaPurposesOfUseExt).ValueCodeableConcept!.Codings!);
            Assert.Equal(SequoiaPurposeCode, purpose.System!.Value);
            Assert.Equal("T-TREAT", purpose.Code!.Value);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Directory_nodes_distinguish_assigned_from_new_entities(bool assigned)
    {
        var org = CreateDirectoryNode(1, assigned);
        await VerifyFullParityAsync(org, (_, actual) =>
        {
            Assert.Equal(assigned ? 3 : 2, actual.Identifiers!.Count);
            var hcid = actual.Identifiers.Single(x => x.Type?.Codings?[0].Code?.Value is "HCID");
            Assert.Equal("urn:oid:" + actual.Id!.Value, hcid.Value!.Value);
            Assert.Equal(10, actual.Identifiers.Single(x => x.System?.Value is UsNpi).Value!.Value!.Length);
            var tefca = actual.Identifiers.Where(x => x.Type?.Codings?[0].Code?.Value is "TEFCAID");
            if (!assigned) Assert.Empty(tefca);
            else
            {
                var id = Assert.Single(tefca);
                Assert.Equal("urn:ietf:rfc:3986", id.System!.Value);
                Assert.Equal(SyntheticOidPrefix + "2.2", id.Value!.Value);
                var coding = Assert.Single(id.Type!.Codings!);
                Assert.Equal(SequoiaIdentifierCode, coding.System!.Value);
                Assert.Equal("TEFCAID", coding.Code!.Value);
            }
            var endpoint = actual.Contained![1].Endpoint!;
            Assert.Equal("#" + endpoint.Id!.Value, Assert.Single(actual.Endpoints!).Reference!.Value);
            Assert.Equal("#", endpoint.ManagingOrganization!.Reference!.Value);
            Assert.Equal(actual.Name!.Value, actual.Text!.Div);
            Assert.Equal("2026-01-01", endpoint.Period!.Start!.Value);
            Assert.Equal("2027-01-01", endpoint.Period.End!.Value);
            Assert.Equal("X-Example: synthetic", Assert.Single(endpoint.Headers!).Value);
            Assert.Equal("service@example.invalid", Assert.Single(endpoint.Contacts!).Value!.Value);
            var contact = Assert.Single(actual.Contacts!);
            Assert.Equal("ADMIN", Assert.Single(contact.Purpose!.Codings!).Code!.Value);
            Assert.Equal("Example, Alex", contact.Name!.Text!.Value);
            Assert.Equal(["phone", "email"], contact.Telecoms!.Select(t => t.System!.Value!), StringComparer.Ordinal);
            var address = Assert.Single(actual.Addresses!);
            Assert.Contains("Suite 100", Assert.Single(address.Lines!).Value, StringComparison.Ordinal);
            Assert.Contains("Testville", address.Text!.Value, StringComparison.Ordinal);
        });
        CheckAndCapture(assigned ? "published" : "new", org);
    }

    [Fact]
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
            Assert.Null(actual.Active!.Value);
            Assert.Equal("flag", actual.Active.Id);
            Assert.Equal("unknown", Assert.Single(actual.Active.Extensions!).ValueCode!.Value);
            var alias = Assert.Single(actual.Aliases!);
            Assert.Null(alias.Value);
            Assert.Equal("alias", alias.Id);
            Assert.Equal(DataAbsentReason, Assert.Single(alias.Extensions!).Url);
            var point = actual.Contained![0].Location!.Position!;
            Assert.Null(point.Longitude!.Value);
            Assert.Equal(0m, point.Latitude!.Value);
        });
        CheckAndCapture("absent", org);
        var bundle = CreateDirectoryBundle(0);
        bundle.Total = new() { Id = "total", Extensions = Missing() };
        await VerifyFullParityAsync(bundle, (_, actual) =>
        {
            Assert.Null(actual.Total!.Value);
            Assert.Equal("unknown", Assert.Single(actual.Total.Extensions!).ValueCode!.Value);
        });
        var endpoint = CreateEndpoint(0);
        endpoint.Address = new() { Extensions = Missing() };
        endpoint.Id = new() { Extensions = Missing() };
        endpoint.Status = new() { Extensions = Missing() };
        endpoint.Meta!.LastUpdated = new() { Extensions = Missing() };
        endpoint.Identifiers![0].System = new() { Extensions = Missing() };
        await VerifyFullParityAsync(endpoint, (_, actual) =>
        {
            Assert.Null(actual.Id!.Value);
            Assert.Null(actual.Address!.Value);
            Assert.Null(actual.Status!.Value);
            Assert.Null(actual.Meta!.LastUpdated!.Value);
            Assert.Null(Assert.Single(actual.Identifiers!).System!.Value);
        });

        static List<FhirPrimitiveExtension> Missing() =>
            [new() { Url = DataAbsentReason, ValueCode = new() { Value = "unknown" } }];
    }

    [Fact]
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
            Assert.False(actual.Active!.Value);
            var children = actual.Extensions![^1].Extensions!;
            Assert.Equal("RCE", children[0].ValueCode!.Value);
            Assert.Equal("A & B", Assert.Single(children[1].Extensions!).ValueString!.Value);
        });
    }

    [Fact]
    public void Reject_empty_attribute_values_and_negative_unsigned_numbers()
    {
        Assert.Throws<ArgumentException>(() => new FhirString { Value = "" });
        Assert.Throws<ArgumentException>(() => new FhirId { Value = "  " });
        Assert.Throws<ArgumentException>(() => new FhirCode { Id = "\t" });
        Assert.Throws<ArgumentException>(() => new FhirPrimitiveExtension { Url = " " });
        Assert.Throws<ArgumentOutOfRangeException>(() => new FhirUnsignedInt { Value = -1 });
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
            Assert.DoesNotContain(node.DescendantsAndSelf().Attributes(), a => string.IsNullOrWhiteSpace(a.Value));
            if (scenario is "absent")
            {
                var missing = node.Descendants().Where(x => (string?)x.Attribute("id") is "alias" or "flag" or "lng").ToArray();
                Assert.Equal(3, missing.Length);
                Assert.All(missing, x => Assert.Null(x.Attribute("value")));
            }
            else Assert.Single(node.Descendants(XName.Get("div", Xhtml)));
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
