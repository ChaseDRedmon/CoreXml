using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateSubsetGrammarTests
{
    [TestCase("<!BOGUS r>")]
    [TestCase("<!element r EMPTY>")]
    [TestCase("<!Element r EMPTY>")]
    [TestCase("<!ATTLISTr a CDATA #IMPLIED>")]
    [TestCase("<!Attlist r a CDATA #IMPLIED>")]
    [TestCase("<!ENTITYe 'x'>")]
    [TestCase("<!entity e 'x'>")]
    [TestCase("<!NOTATIONn SYSTEM 's'>")]
    [TestCase("<!notation n SYSTEM 's'>")]
    [TestCase("[")]
    [TestCase(">")]
    [TestCase("&e;")]
    [TestCase("<![INCLUDE[]]>")]
    [TestCase("<![IGNORE[]]>")]
    [TestCase("<![CDATA[]]>")]
    public void Invalid_internal_subset_grammar_is_structured_malformed_not_an_unsupported_feature(string subset)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
            input.State.ShouldBe(ParserInputState.Error);
            int reads = source.Requests.Count;
            input.Read().ShouldBe(-1); input.Dispose();
            source.Requests.Count.ShouldBe(reads); source.IsDisposed.ShouldBeFalse();

            foreach (bool pe in new[] { false, true })
            {
                string declarations = pe ? "<!ENTITY % p \"" + subset + "\">%p;" : subset;
                string document = "<!DOCTYPE r [" + declarations + "]><r/>";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
                using var reader = new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true);
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.MalformedSubset);
                reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
                reader.Input.EntityDepth.ShouldBe(0); reader.Read().ShouldBeFalse();
                reader.Close(); reader.Close(); stream.CanRead.ShouldBeTrue();
            }
        }
    }
    [TestCase("<!ENT","ITY e 'x'>")]
    [TestCase("<!ATTLI","ST r a CDATA #IMPLIED>")]
    [TestCase("<!ELE","MENT r EMPTY>")]
    [TestCase("<!NOTA","TION n SYSTEM 's'>")]
    public void Legal_keyword_prefix_at_frame_EOF_remains_truncated_not_an_invalid_keyword(string prefix, string tail)
    {
        using var source = new RecordingReader(tail, 1);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", true, prefix));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Requests.ShouldBeEmpty();
        input.EntityDepth.ShouldBe(0);
        input.Read().ShouldBe(-1);
    }

    [Test]
    public void All_legal_internal_subset_dispatches_still_work_together()
    {
        const string subset = "<!--comment--><?p data?><!ELEMENT r EMPTY><!ATTLIST r a CDATA 'v'><!ENTITY e 'text'><!NOTATION n PUBLIC 'public'><!ENTITY % p ''>%p;";
        int comments = 0, instructions = 0;
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input, (_, _) => comments++, (_, _, _) => instructions++).ReadModel();
        comments.ShouldBe(1); instructions.ShouldBe(1);
        (model.Elements).ShouldHaveSingleItem(); (model.Attributes).ShouldHaveSingleItem(); (model.Notations).ShouldHaveSingleItem();
        model.Entities.Count.ShouldBe(2);
        input.State.ShouldBe(ParserInputState.EndOfInput);
    }

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
}
