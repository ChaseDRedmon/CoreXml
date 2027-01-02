using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schematron.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <pattern id="p1"><rule context="r"><assert test="true()">ok</assert></rule></pattern>
        </schema>
        """;

    [Test]
    public void Schematron_UnpairedSurrogateInResolverCompileOrValidate_ThrowsFormatException()
    {
        var resolver = new DictionarySchematronIncludeResolver();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => resolver.Add("inc.sch", "<assert xmlns='http://purl.oclc.org/dsdl/schematron' test='true()'>\uD800</assert>"));

        SchematronException compileEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(ValidSchematron.Replace("ok", "\uD800", StringComparison.Ordinal)));
        compileEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        compileEx.InnerException.ShouldBeOfType<FormatException>();

        SchematronSchema schema = SchematronSchema.Compile(ValidSchematron);
        SchematronException valEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate("<r>bad\uDC00</r>"));
        valEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        valEx.InnerException.ShouldBeOfType<FormatException>();
    }
}
