using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateDtdDeclarationNameDiagnosticTests
{
    [TestCase("<!ENTITY :a 'value'>")]
    [TestCase("<!ENTITY a:b 'value'>")]
    [TestCase("<!NOTATION :a SYSTEM 'notation'>")]
    [TestCase("<!NOTATION a:b SYSTEM 'notation'>")]
    public void Colon_declaration_names_have_the_owned_diagnostic(string declaration)
    {
        string xml = "<!DOCTYPE r [" + declaration + "]><r/>";
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using var reader = bytes
                ? new Utf16ConformanceXmlReader(stream, allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(ParserErrorCode.ColonInDtdDeclarationName);
            error.Message.ShouldContain("DTD entity and notation declaration names must not contain a colon.",Shouldly.Case.Sensitive);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            reader.Read().ShouldBeFalse();
        }
    }
}
