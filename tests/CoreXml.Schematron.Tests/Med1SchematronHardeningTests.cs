using CoreXml.Schematron;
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

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => SchematronSchema.Compile("\uFEFF" + ValidSchematron));

        SchematronSchema schema = SchematronSchema.Compile(ValidSchematron);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => schema.Validate("\uFEFF<r/>"));

        byte[] bomDoc = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        schema.Validate(bomDoc).IsValid.ShouldBeTrue();
    }
}
