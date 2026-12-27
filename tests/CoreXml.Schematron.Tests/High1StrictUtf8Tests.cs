using CoreXml.Schematron;
using NUnit.Framework;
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

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => SchematronSchema.Compile(ValidSchematron.Replace("ok", "\uD800", StringComparison.Ordinal)));

        SchematronSchema schema = SchematronSchema.Compile(ValidSchematron);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => schema.Validate("<r>bad\uDC00</r>"));
    }
}
