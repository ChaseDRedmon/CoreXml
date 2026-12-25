using System.Globalization;
using System.Text;
using CoreXml.Schema;
using Xunit;
using Xunit.Abstractions;

namespace CoreXml.Schema.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class P29SchemaAllocationTests(ITestOutputHelper output)
{
    private const string BenchXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:p29:bench"
                   xmlns:b="urn:p29:bench"
                   elementFormDefault="qualified">
          <xs:simpleType name="ScoreList">
            <xs:list itemType="xs:int"/>
          </xs:simpleType>
          <xs:element name="Batch">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Record" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="Id" type="xs:int"/>
                      <xs:element name="Amount" type="xs:decimal"/>
                      <xs:element name="Scores" type="b:ScoreList"/>
                      <xs:any namespace="##other" processContents="skip" minOccurs="0"/>
                    </xs:sequence>
                    <xs:attribute name="code" type="xs:token" use="required"/>
                    <xs:attribute name="active" type="xs:boolean" default="true"/>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static byte[] BuildInstanceUtf8(int recordCount)
    {
        var sb = new StringBuilder();
        sb.Append("<Batch xmlns=\"urn:p29:bench\" xmlns:ext=\"urn:ext\">\n");
        for (int i = 0; i < recordCount; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"  <Record code=\"R-{i}\" active=\"true\">\n");
            sb.Append(CultureInfo.InvariantCulture, $"    <Id>{i + 1}</Id>\n");
            sb.Append(CultureInfo.InvariantCulture, $"    <Amount>{i}.25</Amount>\n");
            sb.Append("    <Scores>10 20 30 40 50</Scores>\n");
            sb.Append("    <ext:Payload a=\"1\" b=\"two\" c=\"three\">\n");
            sb.Append("      <ext:Nested x=\"100\" y=\"200\">ignored text</ext:Nested>\n");
            sb.Append("    </ext:Payload>\n");
            sb.Append("  </Record>\n");
        }
        sb.Append("</Batch>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    [Fact]
    public void StreamingValidation_And_SchemaCompilation_Allocations_AreBounded()
    {
        byte[] xsdUtf8 = Encoding.UTF8.GetBytes(BenchXsd);
        byte[] xmlUtf8 = BuildInstanceUtf8(20);
        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(xsdUtf8);

        // Warmup JIT
        Assert.True(compiled.Validate(xmlUtf8.AsSpan()).IsValid);
        _ = XmlCompiledSchema.Compile(xsdUtf8);

        long compileBefore = GC.GetAllocatedBytesForCurrentThread();
        XmlCompiledSchema compiled2 = XmlCompiledSchema.Compile(xsdUtf8);
        long compileAllocated = GC.GetAllocatedBytesForCurrentThread() - compileBefore;

        long validateBefore = GC.GetAllocatedBytesForCurrentThread();
        XmlSchemaValidationResult result = compiled2.Validate(xmlUtf8.AsSpan());
        long validateAllocated = GC.GetAllocatedBytesForCurrentThread() - validateBefore;

        Assert.True(result.IsValid);
        output.WriteLine($"Schema Compile allocated: {compileAllocated} bytes (baseline: 66904)");
        output.WriteLine($"Schema Validate (20 records) allocated: {validateAllocated} bytes (baseline: 187144)");

        // Baseline: 66,904 bytes compile / 187,144 bytes validate
        Assert.True(compileAllocated < 65_000, $"Schema compile allocated {compileAllocated} bytes (expected < 65,000).");
        Assert.True(validateAllocated < 65_000, $"Schema validate allocated {validateAllocated} bytes (expected < 65,000).");
    }

    [Fact]
    public void LazyDiagnosticsPath_And_SkipSubtree_PreserveExactDiagnostics()
    {
        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(BenchXsd);

        const string invalidXml = """
            <Batch xmlns="urn:p29:bench" xmlns:ext="urn:ext">
              <Record code="R-0" active="not-bool">
                <Id>1</Id>
                <Amount>1.25</Amount>
                <Scores>10 20</Scores>
                <ext:Payload skippedAttr="1">
                  <ext:Child nested="2"/>
                </ext:Payload>
              </Record>
              <Record code="R-1" active="true">
                <Id>not-an-int</Id>
                <Amount>2.50</Amount>
                <Scores>30</Scores>
              </Record>
            </Batch>
            """;

        XmlSchemaValidationResult result = compiled.Validate(invalidXml);
        Assert.False(result.IsValid);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal("/Batch[1]/Record[1]/@active", result.Diagnostics[0].Path);
        Assert.Equal("/Batch[1]/Record[2]/Id[1]", result.Diagnostics[1].Path);
    }
}
