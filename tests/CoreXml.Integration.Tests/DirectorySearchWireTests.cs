using System.Text;
using CoreXml;
using CoreXml.Healthcare.Contracts.Fhir;
using CoreXml.IntegrationBenchmarks;
using NUnit.Framework;
using CoreXml.TestSupport;

namespace CoreXml.Integration.Tests;

public sealed class DirectorySearchWireTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(50)]
    [TestCase(500)]
    public void Generated_pages_distinguish_matches_from_includes(int count)
    {
        var bundle = FhirDirectoryFixtures.CreateDirectoryBundle(count);
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(bundle, FhirDirectoryXmlContext.Default);
        DirectorySearchWire.Verify(xml, count);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => DirectorySearchWire.Verify(xml, count + 1));
    }

    private const string TwoEntries = """
        <Bundle xmlns="http://hl7.org/fhir">
          <type value="searchset"/><total value="1"/>
          <entry><resource><Organization/></resource><search><mode value="match"/></search></entry>
          <entry><resource><Endpoint/></resource><search><mode value="include"/></search></entry>
        </Bundle>
        """;
    [TestCase("searchset","collection")]
    [TestCase("<total value=\"1\"/>","")]
    [TestCase("<total value=\"1\"/>","<total value=\"1\"/><total value=\"1\"/>")]
    [TestCase("value=\"1\"","value=\"2\"")]
    [TestCase("value=\"1\"","value=\"-1\"")]
    [TestCase("<Organization/>","<Endpoint/>")]
    [TestCase("<Endpoint/>","<Organization/>")]
    [TestCase("<Endpoint/>","")]
    [TestCase("<Endpoint/>","<Endpoint/><Organization/>")]
    [TestCase("include","match")]
    [TestCase("match","include")]
    [TestCase("<mode value=\"match\"/>","")]
    [TestCase("<mode value=\"match\"/>","<mode value=\"match\"/><mode value=\"match\"/>")]
    [TestCase("<search>","<search xmlns=\"urn:other\">")]
    [TestCase("<resource><Endpoint/></resource>","<resource/><other><Endpoint/></other>")]
    [TestCase("<search><mode value=\"include\"/></search>","<mode value=\"include\"/>")]
    public void Rejects_totals_and_modes_that_do_not_describe_the_wire(string original, string replacement)
    {
        DirectorySearchWire.Verify(Encoding.UTF8.GetBytes(TwoEntries), 2);
        string changed = TwoEntries.Replace(original, replacement, StringComparison.Ordinal);
        Assert.That(changed, Is.Not.EqualTo(TwoEntries));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => DirectorySearchWire.Verify(Encoding.UTF8.GetBytes(changed), 2));
    }
}
