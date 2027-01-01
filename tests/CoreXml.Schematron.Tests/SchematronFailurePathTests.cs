using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schematron.Tests;

[TestFixture]
public sealed class SchematronFailurePathTests
{
    private sealed class DictIncludeResolver(Dictionary<string, byte[]> entries) : ISchematronIncludeResolver
    {
        public ReadOnlyMemory<byte>? ResolveInclude(string href) =>
            entries.TryGetValue(href, out byte[]? bytes) ? bytes : null;
    }

    [Test]
    public void SchematronSchema_Compile_MalformedXml_WrapsInSchematronException()
    {
        SchematronException ex1 = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            SchematronSchema.Compile("<schema><broken"));
        ex1.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");

        SchematronException ex2 = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            SchematronSchema.Compile("<schema><broken"u8));
        ex2.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
    }

    [Test]
    public void SchematronSchema_Validate_MalformedXml_WrapsInSchematronException()
    {
        const string validSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern><rule context="root"><assert test="true()">ok</assert></rule></pattern>
            </schema>
            """;
        SchematronSchema schema = SchematronSchema.Compile(validSch);

        SchematronException ex1 = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            schema.Validate("<root><unclosed>"));
        ex1.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");

        SchematronException ex2 = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            schema.Validate("<root><unclosed>"u8));
        ex2.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
    }

    [Test]
    public void SchematronSchema_MalformedIncludedDocument_WrapsInSchematronException()
    {
        const string rootSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <include href="broken.sch"/>
            </schema>
            """;
        var resolver = new DictIncludeResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["broken.sch"] = Encoding.UTF8.GetBytes("<pattern><unclosed>"),
        });

        SchematronException ex = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            SchematronSchema.Compile(rootSch, new SchematronCompilationOptions { IncludeResolver = resolver }));
        ex.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
    }
}
