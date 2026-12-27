using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// ReadValueChunk currently chunks an already-materialized Value; these tests assert semantics,
// not bounded-memory/true streaming behavior.
public sealed class CandidateValueChunkTests
{
    [TestCase(1)] [TestCase(7)] [TestCase(64)]
    public void Value_nodes_return_native_utf16_chunks(int buffer)
    {
        const string xml = "<?xml version='1.0'?><!DOCTYPE r [<!ELEMENT r (#PCDATA)>]><r>text😀tail<![CDATA[cdata😀tail]]>  \n<!--comment😀tail--><?pi data😀tail?></r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        while (candidate.Read())
        {
            native.Read().ShouldBeTrue();
            candidate.NodeType.ShouldBe((CoreXmlNodeType)(int)native.NodeType);
            if (!HasValue((XmlNodeType)(int)candidate.NodeType)) continue;
            AssertChunks(candidate, native);
        }
        native.Read().ShouldBeFalse();
    }
    [TestCase(1)] [TestCase(7)] [TestCase(64)]
    public void Stream_and_textreader_inputs_match_native(int buffer)
    {
        const string xml = "<r>leading😀tail</r>";
        using var text = Candidate(xml, buffer);
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var stream = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
        using var native = Native(xml);
        text.Read().ShouldBeTrue(); stream.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        text.Read().ShouldBeTrue(); stream.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        AssertChunks(text, native);
        using var nativeAgain = Native(xml); nativeAgain.Read(); nativeAgain.Read();
        AssertChunks(stream, nativeAgain);
    }

    [Test]
    public void Attribute_chunks_value_getter_and_navigation_preserve_current_remainder()
    {
        const string xml = "<r a='alpha😀omega' b='second'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read().ShouldBeTrue(); n.Read().ShouldBeTrue();
        c.MoveToAttribute("a").ShouldBeTrue(); n.MoveToAttribute("a").ShouldBeTrue();
        c.Value.ShouldBe("alpha😀omega"); n.Value.ShouldBe("alpha😀omega");
        c.ReadValueChunk(new char[2], 0, 2).ShouldBe(2);
        n.ReadValueChunk(new char[2], 0, 2).ShouldBe(2);
        c.Value.ShouldBe("pha😀omega"); n.Value.ShouldBe("pha😀omega");
        c.MoveToAttribute("b").ShouldBeTrue(); n.MoveToAttribute("b").ShouldBeTrue();
        c.Value.ShouldBe("second"); n.Value.ShouldBe("second");
        c.ReadAttributeValue().ShouldBeTrue(); n.ReadAttributeValue().ShouldBeTrue();
        c.Value.ShouldBe("second"); n.Value.ShouldBe("second");
    }

    [Test]
    public void Failed_attribute_move_preserves_offset_and_attribute_value_navigation_resets_it()
    {
        const string xml = "<r a='abcdef'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read(); n.Read(); c.MoveToAttribute("a"); n.MoveToAttribute("a");
        var cb = new char[2]; var nb = new char[2];
        c.ReadValueChunk(cb, 0, 2).ShouldBe(2); n.ReadValueChunk(nb, 0, 2).ShouldBe(2);
        c.MoveToAttribute("missing").ShouldBeFalse(); n.MoveToAttribute("missing").ShouldBeFalse();
        n.ReadValueChunk(nb, 0, 2).ShouldBe(c.ReadValueChunk(cb, 0, 2)); cb.ShouldBe(nb);
        c.MoveToElement().ShouldBeTrue(); n.MoveToElement().ShouldBeTrue();
    }
    [TestCase(XmlNodeType.Text)] [TestCase(XmlNodeType.CDATA)] [TestCase(XmlNodeType.Whitespace)]
    [TestCase(XmlNodeType.SignificantWhitespace)] [TestCase(XmlNodeType.Comment)]
    [TestCase(XmlNodeType.ProcessingInstruction)] [TestCase(XmlNodeType.XmlDeclaration)]
    [TestCase(XmlNodeType.DocumentType)] [TestCase(XmlNodeType.Attribute)]
    public void Zero_count_and_destination_sentinels_are_preserved(XmlNodeType type)
    {
        string xml = type switch
        {
            XmlNodeType.XmlDeclaration => "<?xml version='1.0'?><r>x</r>",
            XmlNodeType.DocumentType => "<!DOCTYPE r [<!ELEMENT r (#PCDATA)>]><r>x</r>",
            XmlNodeType.Attribute => "<r a='value'/>",
            XmlNodeType.SignificantWhitespace => "<r xml:space='preserve'><e/>  </r>",
            _ => "<r>text<![CDATA[cd]]>  <!--comment--><?pi data?></r>"
        };
        using var c = Candidate(xml); using var n = Native(xml);
        AssertNode(c, (CoreXmlNodeType)(int)(type == XmlNodeType.Attribute ? XmlNodeType.Element : type));
        AssertNode(n, type == XmlNodeType.Attribute ? XmlNodeType.Element : type);
        if (type == XmlNodeType.Attribute) { c.MoveToAttribute("a").ShouldBeTrue(); n.MoveToAttribute("a").ShouldBeTrue(); }
        var cb = new[] { '#', '#', '#' }; var nb = new[] { '#', '#', '#' };
        c.ReadValueChunk(cb, 1, 0).ShouldBe(0); n.ReadValueChunk(nb, 1, 0).ShouldBe(0);
        cb.ShouldBe(nb);
    }

    [Test]
    public void Invalid_arguments_are_nonfatal_and_do_not_consume_value()
    {
        using var c = Candidate("<r>abcdef</r>"); c.Read().ShouldBeTrue();
        var b = new char[4];
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => c.ReadValueChunk(b, 0, 1));
        c.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => c.ReadValueChunk(null!, 0, 1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, 0, -1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, -1, 1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, 3, 2));
        c.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        c.ReadValueChunk(b, 0, 4).ShouldBe(4); new string(b).ShouldBe("abcd");
    }

    [Test]
    public void Split_surrogate_pair_is_terminal_candidate_error()
    {
        using var c = Candidate("<r>😀</r>"); c.Read(); c.Read();
        Should.Throw<CoreXml.XmlProcessingException>(() => c.ReadValueChunk(new char[1], 0, 1));
        c.ReadState.ShouldBe(CoreXmlReadState.Error);
        c.NodeType.ShouldBe(CoreXmlNodeType.None);
    }

    [Test]
    public void Read_abandons_chunks_and_helpers_skip_or_consume_content()
    {
        using var c = Candidate("<r>first<e>inside</e><x>last</x></r>");
        c.Read(); c.Read(); var b = new char[2]; c.ReadValueChunk(b, 0, 2).ShouldBe(2);
        c.Read().ShouldBeTrue(); c.Name.ShouldBe("e");
        c.Skip(); c.Name.ShouldBe("x"); c.ReadElementContentAsString().ShouldBe("last");
        c.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
    }

    [Test]
    public void Empty_attribute_and_comment_do_not_produce_endless_chunks()
    {
        using var c = Candidate("<r a=''/><!-- --><!---->");
        c.Read().ShouldBeTrue(); c.MoveToAttribute("a").ShouldBeTrue();
        c.ReadValueChunk(new char[1], 0, 1).ShouldBe(0);
        c.MoveToElement().ShouldBeTrue(); c.Read().ShouldBeTrue();
        c.NodeType.ShouldBe(CoreXmlNodeType.Comment); // the nonempty whitespace comment
        c.ReadValueChunk(new char[1], 0, 1).ShouldBe(1);
        c.Read().ShouldBeTrue(); c.NodeType.ShouldBe(CoreXmlNodeType.Comment);
        c.ReadValueChunk(new char[1], 0, 1).ShouldBe(0);
    }

    [Test]
    public void Attribute_value_text_chunks_begin_at_whole_value_after_navigation_reset()
    {
        using var c = Candidate("<r a='abcdef'/>"); c.Read(); c.MoveToAttribute("a");
        var b = new char[2]; c.ReadValueChunk(b, 0, 2).ShouldBe(2);
        c.ReadAttributeValue().ShouldBeTrue();
        c.Value.ShouldBe("abcdef");
        c.ReadValueChunk(b, 0, 2).ShouldBe(2); new string(b).ShouldBe("ab");
    }
    [TestCase(0,1,true)]
    [TestCase(0,-1,false)]
    [TestCase(-1,-1,false)]
    [TestCase(-1,1,false)]
    [TestCase(3,2,false)]
    [TestCase(5,0,false)]
    [TestCase(int.MaxValue,0,false)]
    [TestCase(1,int.MaxValue,false)]
    public void Argument_precedence_matches_native_without_consuming_a_partial_value(int index, int count, bool nullBuffer)
    {
        using var c = Candidate("<r>abcdef</r>"); using var n = Native("<r>abcdef</r>");
        c.Read(); c.Read(); n.Read(); n.Read();
        Chunk(c, 2).ShouldBe("ab"); Chunk(n, 2).ShouldBe("ab");
        char[]? buffer = nullBuffer ? null : new char[4];
        var actual = TestRecord.Exception(() => c.ReadValueChunk(buffer!, index, count));
        var expected = TestRecord.Exception(() => n.ReadValueChunk(buffer!, index, count));
        actual.ShouldNotBeNull(); expected.ShouldNotBeNull();
        actual.GetType().ShouldBe(expected.GetType());
        ((ArgumentException)actual).ParamName.ShouldBe(((ArgumentException)expected).ParamName);
        c.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        Chunk(c, 2).ShouldBe("cd"); Chunk(n, 2).ShouldBe("cd");
    }
    [TestCase("initial")] [TestCase("element")] [TestCase("end")]
    [TestCase("eof")] [TestCase("closed")]
    public void Non_value_state_precedes_bad_buffer_arguments(string state)
    {
        using var c = Candidate("<r></r>"); using var n = Native("<r></r>");
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            if (state is "element" or "end" or "eof") reader.Read().ShouldBeTrue();
            if (state is "end" or "eof") reader.Read().ShouldBeTrue();
            if (string.Equals(state, "eof", StringComparison.Ordinal)) reader.Read().ShouldBeFalse();
            if (string.Equals(state, "closed", StringComparison.Ordinal)) reader.Close();
            reader.CanReadValueChunk.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadValueChunk(null!, -1, -1));
        }
        void CheckNative(XmlReader reader)
        {
            if (state is "element" or "end" or "eof") reader.Read().ShouldBeTrue();
            if (state is "end" or "eof") reader.Read().ShouldBeTrue();
            if (string.Equals(state, "eof", StringComparison.Ordinal)) reader.Read().ShouldBeFalse();
            if (string.Equals(state, "closed", StringComparison.Ordinal)) reader.Close();
            reader.CanReadValueChunk.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadValueChunk(null!, -1, -1));
        }
        c.ReadState.ShouldBe((CoreXmlReadState)(int)n.ReadState);
    }
    [TestCase("a😀z",2)] [TestCase("😀z",2)] [TestCase("ab😀z",3)]
    public void Surrogate_backoff_and_partial_destination_writes_match_native(string value, int count)
    {
        string xml = "<r>" + value + "</r>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read(); c.Read(); n.Read(); n.Read();
        var cb = Enumerable.Repeat('#', count + 2).ToArray(); var nb = cb.ToArray();
        var actual = new StringBuilder();
        while (true)
        {
            Array.Fill(cb, '#');
            Array.Fill(nb, '#');
            int got = c.ReadValueChunk(cb, 1, count), wanted = n.ReadValueChunk(nb, 1, count);
            got.ShouldBe(wanted);
            cb.AsSpan(1, got).ToArray().ShouldBe(nb.AsSpan(1, got).ToArray());
            cb[1 + got].ShouldBe('#');
            if (got == 0) break;
            char.IsHighSurrogate(cb[got]).ShouldBeFalse();
            actual.Append(cb, 1, got);
        }
        actual.ToString().ShouldBe(value);
    }

    [Test]
    public void Attribute_backing_value_and_false_navigation_match_native_after_chunks()
    {
        const string xml = "<r a='abcdef'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
            Chunk(reader, 2).ShouldBe("ab");
            reader.GetAttribute("a").ShouldBe("abcdef");
            reader.GetAttribute("a", "").ShouldBe("abcdef");
            reader.GetAttribute(0).ShouldBe("abcdef");
            reader.MoveToAttribute("missing").ShouldBeFalse();
            reader.MoveToAttribute("a", "urn:missing").ShouldBeFalse();
            reader.MoveToNextAttribute().ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(1));
            Chunk(reader, 2).ShouldBe("cd");
            reader.Value.ShouldBe("ef"); // Observing Value returns the current cursor remainder without mutating _node.Attributes (#419).
            reader.GetAttribute("a").ShouldBe("abcdef");
            reader.MoveToAttribute(0); Chunk(reader, 1).ShouldBe("a");
            reader.MoveToAttribute("a", "").ShouldBeTrue(); Chunk(reader, 1).ShouldBe("a");
            reader.MoveToElement().ShouldBeTrue(); reader.MoveToFirstAttribute().ShouldBeTrue();
            Chunk(reader, 1).ShouldBe("a");
            reader.ReadAttributeValue().ShouldBeTrue(); Chunk(reader, 1).ShouldBe("a");
            reader.ReadAttributeValue().ShouldBeFalse(); Chunk(reader, 1).ShouldBe("b");
            reader.GetAttribute("a").ShouldBe("abcdef");
            reader.Value.ShouldBe("cdef");
            reader.MoveToAttribute("a").ShouldBeTrue(); Chunk(reader, 1).ShouldBe("a");
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
            Chunk(reader, 2).ShouldBe("ab");
            reader.GetAttribute("a").ShouldBe("abcdef");
            reader.GetAttribute("a", "").ShouldBe("abcdef");
            reader.GetAttribute(0).ShouldBe("abcdef");
            reader.MoveToAttribute("missing").ShouldBeFalse();
            reader.MoveToAttribute("a", "urn:missing").ShouldBeFalse();
            reader.MoveToNextAttribute().ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(1));
            Chunk(reader, 2).ShouldBe("cd");
            // CheckNative retains System.Xml's destructive attribute trim quirk, which #419 intentionally fixes.
            reader.Value.ShouldBe("ef"); // Observing Value commits the trimmed cached attribute.
            reader.GetAttribute("a").ShouldBe("ef");
            reader.MoveToAttribute(0); Chunk(reader, 1).ShouldBe("e");
            reader.MoveToAttribute("a", "").ShouldBeTrue(); Chunk(reader, 1).ShouldBe("e");
            reader.MoveToElement().ShouldBeTrue(); reader.MoveToFirstAttribute().ShouldBeTrue();
            Chunk(reader, 1).ShouldBe("e");
            reader.ReadAttributeValue().ShouldBeTrue(); Chunk(reader, 1).ShouldBe("e");
            reader.ReadAttributeValue().ShouldBeFalse(); Chunk(reader, 1).ShouldBe("f");
            reader.GetAttribute("a").ShouldBe("ef");
            reader.Value.ShouldBe(""); // Trimming value Text does not trim its parent attribute.
            reader.MoveToAttribute("a").ShouldBeTrue(); Chunk(reader, 1).ShouldBe("e");
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_and_entity_expanded_attribute_values_match_native(bool defaultAttribute)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e ' x '><!ATTLIST r a NMTOKENS ' a   b '>]><r b='&e;z'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read(); c.Read(); n.Read(); n.Read();
        c.MoveToAttribute(defaultAttribute ? "a" : "b").ShouldBeTrue();
        n.MoveToAttribute(defaultAttribute ? "a" : "b").ShouldBeTrue();
        c.IsDefault.ShouldBe(defaultAttribute); c.IsDefault.ShouldBe(n.IsDefault);
        AssertChunks(c, n);
    }
    [TestCase(false)] [TestCase(true)]
    public void Content_helpers_consume_only_the_remaining_value_after_partial_chunks(bool readString)
    {
        const string xml = "<r>abcdef<e/></r>";
        using var c = Candidate(xml); using var n = Native(xml);
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.Read(); Chunk(reader, 2).ShouldBe("ab");
            (readString ? reader.ReadString() : reader.ReadContentAsString()).ShouldBe("cdef");
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("e");
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read(); Chunk(reader, 2).ShouldBe("ab");
            (readString ? reader.ReadString() : reader.ReadContentAsString()).ShouldBe("cdef");
            reader.NodeType.ShouldBe(XmlNodeType.Element); reader.Name.ShouldBe("e");
        }
    }

    [Test]
    public void Subtree_wrapper_forwards_chunk_capability_and_restores_parent_cursor()
    {
        const string xml = "<r><sub>abcdef</sub><e/></r>";
        using var c = Candidate(xml); using var n = Native(xml);
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.Read();
            using (var subtree = reader.ReadSubtree())
            {
                subtree.CanReadValueChunk.ShouldBeTrue(); subtree.Read(); subtree.Read();
                Chunk(subtree, 2).ShouldBe("ab"); subtree.Value.ShouldBe("cdef");
            }
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("e");
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read();
            using (var subtree = reader.ReadSubtree())
            {
                subtree.CanReadValueChunk.ShouldBeTrue(); subtree.Read(); subtree.Read();
                Chunk(subtree, 2).ShouldBe("ab"); subtree.Value.ShouldBe("cdef");
            }
            reader.NodeType.ShouldBe(XmlNodeType.EndElement);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("e");
        }
    }

    private static string Chunk(CoreXmlReader reader, int count)
    {
        var buffer = new char[count];
        int read = reader.ReadValueChunk(buffer, 0, count);
        return new string(buffer, 0, read);
    }

    private static string Chunk(XmlReader reader, int count)
    {
        var buffer = new char[count];
        int read = reader.ReadValueChunk(buffer, 0, count);
        return new string(buffer, 0, read);
    }

    private static bool HasValue(XmlNodeType type) => type is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace
        or XmlNodeType.SignificantWhitespace or XmlNodeType.Comment or XmlNodeType.ProcessingInstruction
        or XmlNodeType.XmlDeclaration or XmlNodeType.DocumentType;

    private static void AssertChunks(CoreXmlReader candidate, XmlReader native)
    {
        string value = native.Value; // Materialize before chunking; native partial-input behavior is runtime-dependent.
        var actual = new StringBuilder(); var expected = new StringBuilder();
        var cb = new char[3]; var nb = new char[3];
        int c, n;
        do
        {
            c = candidate.ReadValueChunk(cb, 0, cb.Length); n = native.ReadValueChunk(nb, 0, nb.Length);
            c.ShouldBe(n); cb.AsSpan(0, c).ToArray().ShouldBe(nb.AsSpan(0, n).ToArray());
            actual.Append(cb, 0, c); expected.Append(nb, 0, n);
        } while (c != 0);
        expected.ToString().ShouldBe(value); actual.ToString().ShouldBe(expected.ToString());
    }

    private static void AssertNode(CoreXmlReader reader, CoreXmlNodeType type)
    {
        while (reader.Read()) if (reader.NodeType == type) return;
        throw new ShouldAssertException($"Did not encounter {type}.");
    }

    private static void AssertNode(XmlReader reader, XmlNodeType type)
    {
        while (reader.Read()) if (reader.NodeType == type) return;
        throw new ShouldAssertException($"Did not encounter {type}.");
    }

    private static Utf16ConformanceXmlReader Candidate(string xml, int buffer = 4096) => new(new StringReader(xml), allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
}
