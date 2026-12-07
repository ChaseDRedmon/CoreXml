using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateDtdDeclarationNameDiagnosticTests
{
    [Theory]
    [InlineData("<!ENTITY :a 'value'>")]
    [InlineData("<!ENTITY a:b 'value'>")]
    [InlineData("<!NOTATION :a SYSTEM 'notation'>")]
    [InlineData("<!NOTATION a:b SYSTEM 'notation'>")]
    public void Colon_declaration_names_have_the_owned_diagnostic(string declaration)
    {
        string xml = "<!DOCTYPE r [" + declaration + "]><r/>";
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using var reader = bytes
                ? new CandidateXmlReader(stream, allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(ParserErrorCode.ColonInDtdDeclarationName, error.Code);
            Assert.Contains("DTD entity and notation declaration names must not contain a colon.", error.Message);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.False(reader.Read());
        }
    }
}
