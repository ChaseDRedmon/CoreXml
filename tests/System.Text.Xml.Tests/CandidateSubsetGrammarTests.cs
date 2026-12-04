using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class CandidateSubsetGrammarTests
{
    [Theory]
    [InlineData("<!BOGUS r>")]
    [InlineData("<!element r EMPTY>")]
    [InlineData("<!Element r EMPTY>")]
    [InlineData("<!ATTLISTr a CDATA #IMPLIED>")]
    [InlineData("<!Attlist r a CDATA #IMPLIED>")]
    [InlineData("<!ENTITYe 'x'>")]
    [InlineData("<!entity e 'x'>")]
    [InlineData("<!NOTATIONn SYSTEM 's'>")]
    [InlineData("<!notation n SYSTEM 's'>")]
    [InlineData("[")]
    [InlineData(">")]
    [InlineData("&e;")]
    [InlineData("<![INCLUDE[]]>")]
    [InlineData("<![IGNORE[]]>")]
    [InlineData("<![CDATA[]]>")]
    public void Invalid_internal_subset_grammar_is_structured_malformed_not_an_unsupported_feature(string subset)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
            Assert.Equal(ParserInputState.Error, input.State);
            int reads = source.Requests.Count;
            Assert.Equal(-1, input.Read()); input.Dispose();
            Assert.Equal(reads, source.Requests.Count); Assert.False(source.IsDisposed);

            foreach (bool pe in new[] { false, true })
            {
                string declarations = pe ? "<!ENTITY % p \"" + subset + "\">%p;" : subset;
                string document = "<!DOCTYPE r [" + declarations + "]><r/>";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
                using var reader = new CandidateXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true);
                Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
                Assert.Equal(0, reader.Input.EntityDepth); Assert.False(reader.Read());
                reader.Close(); reader.Close(); Assert.True(stream.CanRead);
            }
        }
    }

    [Theory]
    [InlineData("<!ENT", "ITY e 'x'>")]
    [InlineData("<!ATTLI", "ST r a CDATA #IMPLIED>")]
    [InlineData("<!ELE", "MENT r EMPTY>")]
    [InlineData("<!NOTA", "TION n SYSTEM 's'>")]
    public void Legal_keyword_prefix_at_frame_EOF_remains_truncated_not_an_invalid_keyword(string prefix, string tail)
    {
        using var source = new RecordingReader(tail, 1);
        using var input = new ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", true, prefix));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Empty(source.Requests);
        Assert.Equal(0, input.EntityDepth);
        Assert.Equal(-1, input.Read());
    }

    [Fact]
    public void All_legal_internal_subset_dispatches_still_work_together()
    {
        const string subset = "<!--comment--><?p data?><!ELEMENT r EMPTY><!ATTLIST r a CDATA 'v'><!ENTITY e 'text'><!NOTATION n PUBLIC 'public'><!ENTITY % p ''>%p;";
        int comments = 0, instructions = 0;
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input, (_, _) => comments++, (_, _, _) => instructions++).ReadModel();
        Assert.Equal(1, comments); Assert.Equal(1, instructions);
        Assert.Single(model.Elements); Assert.Single(model.Attributes); Assert.Single(model.Notations);
        Assert.Equal(2, model.Entities.Count);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
    }

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
}
