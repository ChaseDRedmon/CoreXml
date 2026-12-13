using System.Text;
using System.Text.Xml;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.IntegrationBenchmarks;
using Xunit;

namespace SystemTextXml.Integration.Tests;

public sealed class DirectorySearchWireTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(50)]
    [InlineData(500)]
    public void Generated_pages_distinguish_matches_from_includes(int count)
    {
        var bundle = FhirDirectoryFixtures.CreateDirectoryBundle(count);
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(bundle, FhirDirectoryXmlContext.Default);
        DirectorySearchWire.Verify(xml, count);
        Assert.Throws<InvalidDataException>(() => DirectorySearchWire.Verify(xml, count + 1));
    }

    private const string TwoEntries = """
        <Bundle xmlns="http://hl7.org/fhir">
          <type value="searchset"/><total value="1"/>
          <entry><resource><Organization/></resource><search><mode value="match"/></search></entry>
          <entry><resource><Endpoint/></resource><search><mode value="include"/></search></entry>
        </Bundle>
        """;

    [Theory]
    [InlineData("searchset", "collection")]
    [InlineData("<total value=\"1\"/>", "")]
    [InlineData("<total value=\"1\"/>", "<total value=\"1\"/><total value=\"1\"/>")]
    [InlineData("value=\"1\"", "value=\"2\"")]
    [InlineData("value=\"1\"", "value=\"-1\"")]
    [InlineData("<Organization/>", "<Endpoint/>")]
    [InlineData("<Endpoint/>", "<Organization/>")]
    [InlineData("<Endpoint/>", "")]
    [InlineData("<Endpoint/>", "<Endpoint/><Organization/>")]
    [InlineData("include", "match")]
    [InlineData("match", "include")]
    [InlineData("<mode value=\"match\"/>", "")]
    [InlineData("<mode value=\"match\"/>", "<mode value=\"match\"/><mode value=\"match\"/>")]
    [InlineData("<search>", "<search xmlns=\"urn:other\">")]
    [InlineData("<resource><Endpoint/></resource>", "<resource/><other><Endpoint/></other>")]
    [InlineData("<search><mode value=\"include\"/></search>", "<mode value=\"include\"/>")]
    public void Rejects_totals_and_modes_that_do_not_describe_the_wire(string original, string replacement)
    {
        DirectorySearchWire.Verify(Encoding.UTF8.GetBytes(TwoEntries), 2);
        string changed = TwoEntries.Replace(original, replacement, StringComparison.Ordinal);
        Assert.NotEqual(TwoEntries, changed, StringComparer.Ordinal);
        Assert.Throws<InvalidDataException>(() => DirectorySearchWire.Verify(Encoding.UTF8.GetBytes(changed), 2));
    }
}
