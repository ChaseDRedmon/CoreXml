using CoreXml.Schematron;
using Xunit;

namespace CoreXml.Schematron.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <pattern id="p1"><rule context="r"><assert test="true()">ok</assert></rule></pattern>
        </schema>
        """;

    [Fact]
    public void Schematron_UnpairedSurrogateInResolverCompileOrValidate_ThrowsFormatException()
    {
        var resolver = new DictionarySchematronIncludeResolver();
        Assert.Throws<FormatException>(() => resolver.Add("inc.sch", "<assert xmlns='http://purl.oclc.org/dsdl/schematron' test='true()'>\uD800</assert>"));

        Assert.Throws<FormatException>(() => SchematronSchema.Compile(ValidSchematron.Replace("ok", "\uD800", StringComparison.Ordinal)));

        SchematronSchema schema = SchematronSchema.Compile(ValidSchematron);
        Assert.Throws<FormatException>(() => schema.Validate("<r>bad\uDC00</r>"));
    }
}
