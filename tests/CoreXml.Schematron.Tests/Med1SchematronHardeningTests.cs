using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schematron.Tests;

public sealed class Med1SchematronHardeningTests
{
    private const string ValidSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <pattern id="p1"><rule context="r"><assert test="true()">ok</assert></rule></pattern>
        </schema>
        """;

    [Test]
    public void StringEntryPoints_RejectLeadingUfeff_WhileUtf8BomBytesRemainValid()
    {
        var resolver = new DictionarySchematronIncludeResolver();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => resolver.Add("inc.sch", "\uFEFF<assert xmlns='http://purl.oclc.org/dsdl/schematron' test='true()'>ok</assert>"));

        SchematronException compileEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile("\uFEFF" + ValidSchematron));
        compileEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        compileEx.InnerException.ShouldBeOfType<FormatException>();

        SchematronSchema schema = SchematronSchema.Compile(ValidSchematron);
        SchematronException valEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate("\uFEFF<r/>"));
        valEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        valEx.InnerException.ShouldBeOfType<FormatException>();

        byte[] bomDoc = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        schema.Validate(bomDoc).IsValid.ShouldBeTrue();
    }
}
