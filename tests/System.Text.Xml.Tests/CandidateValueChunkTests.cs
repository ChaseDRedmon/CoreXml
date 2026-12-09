using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

// ReadValueChunk currently chunks an already-materialized Value; these tests assert semantics,
// not bounded-memory/true streaming behavior.
public sealed class CandidateValueChunkTests
{
    [Theory]
    [InlineData(1)] [InlineData(7)] [InlineData(64)]
    public void Value_nodes_return_native_utf16_chunks(int buffer)
    {
        const string xml = "<?xml version='1.0'?><!DOCTYPE r [<!ELEMENT r (#PCDATA)>]><r>text😀tail<![CDATA[cdata😀tail]]>  \n<!--comment😀tail--><?pi data😀tail?></r>";
        using var candidate = Candidate(xml, buffer);
        using var native = Native(xml);
        while (candidate.Read())
        {
            Assert.True(native.Read());
            Assert.Equal((CoreXmlNodeType)(int)native.NodeType, candidate.NodeType);
            if (!HasValue((XmlNodeType)(int)candidate.NodeType)) continue;
            AssertChunks(candidate, native);
        }
        Assert.False(native.Read());
    }

    [Theory]
    [InlineData(1)] [InlineData(7)] [InlineData(64)]
    public void Stream_and_textreader_inputs_match_native(int buffer)
    {
        const string xml = "<r>leading😀tail</r>";
        using var text = Candidate(xml, buffer);
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var stream = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
        using var native = Native(xml);
        Assert.True(text.Read()); Assert.True(stream.Read()); Assert.True(native.Read());
        Assert.True(text.Read()); Assert.True(stream.Read()); Assert.True(native.Read());
        AssertChunks(text, native);
        using var nativeAgain = Native(xml); nativeAgain.Read(); nativeAgain.Read();
        AssertChunks(stream, nativeAgain);
    }

    [Fact]
    public void Attribute_chunks_value_getter_and_navigation_preserve_current_remainder()
    {
        const string xml = "<r a='alpha😀omega' b='second'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        Assert.True(c.Read()); Assert.True(n.Read());
        Assert.True(c.MoveToAttribute("a")); Assert.True(n.MoveToAttribute("a"));
        Assert.Equal("alpha😀omega", c.Value); Assert.Equal("alpha😀omega", n.Value);
        Assert.Equal(2, c.ReadValueChunk(new char[2], 0, 2));
        Assert.Equal(2, n.ReadValueChunk(new char[2], 0, 2));
        Assert.Equal("pha😀omega", c.Value); Assert.Equal("pha😀omega", n.Value);
        Assert.True(c.MoveToAttribute("b")); Assert.True(n.MoveToAttribute("b"));
        Assert.Equal("second", c.Value); Assert.Equal("second", n.Value);
        Assert.True(c.ReadAttributeValue()); Assert.True(n.ReadAttributeValue());
        Assert.Equal("second", c.Value); Assert.Equal("second", n.Value);
    }

    [Fact]
    public void Failed_attribute_move_preserves_offset_and_attribute_value_navigation_resets_it()
    {
        const string xml = "<r a='abcdef'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read(); n.Read(); c.MoveToAttribute("a"); n.MoveToAttribute("a");
        var cb = new char[2]; var nb = new char[2];
        Assert.Equal(2, c.ReadValueChunk(cb, 0, 2)); Assert.Equal(2, n.ReadValueChunk(nb, 0, 2));
        Assert.False(c.MoveToAttribute("missing")); Assert.False(n.MoveToAttribute("missing"));
        Assert.Equal(c.ReadValueChunk(cb, 0, 2), n.ReadValueChunk(nb, 0, 2)); Assert.Equal(nb, cb);
        Assert.True(c.MoveToElement()); Assert.True(n.MoveToElement());
    }

    [Theory]
    [InlineData(XmlNodeType.Text)] [InlineData(XmlNodeType.CDATA)] [InlineData(XmlNodeType.Whitespace)]
    [InlineData(XmlNodeType.SignificantWhitespace)] [InlineData(XmlNodeType.Comment)]
    [InlineData(XmlNodeType.ProcessingInstruction)] [InlineData(XmlNodeType.XmlDeclaration)]
    [InlineData(XmlNodeType.DocumentType)] [InlineData(XmlNodeType.Attribute)]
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
        if (type == XmlNodeType.Attribute) { Assert.True(c.MoveToAttribute("a")); Assert.True(n.MoveToAttribute("a")); }
        var cb = new[] { '#', '#', '#' }; var nb = new[] { '#', '#', '#' };
        Assert.Equal(0, c.ReadValueChunk(cb, 1, 0)); Assert.Equal(0, n.ReadValueChunk(nb, 1, 0));
        Assert.Equal(nb, cb);
    }

    [Fact]
    public void Invalid_arguments_are_nonfatal_and_do_not_consume_value()
    {
        using var c = Candidate("<r>abcdef</r>"); Assert.True(c.Read());
        var b = new char[4];
        Assert.Throws<InvalidOperationException>(() => c.ReadValueChunk(b, 0, 1));
        Assert.True(c.Read());
        Assert.Throws<ArgumentNullException>(() => c.ReadValueChunk(null!, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => c.ReadValueChunk(b, 3, 2));
        Assert.Equal(CoreXmlReadState.Interactive, c.ReadState);
        Assert.Equal(4, c.ReadValueChunk(b, 0, 4)); Assert.Equal("abcd", new string(b));
    }

    [Fact]
    public void Split_surrogate_pair_is_terminal_candidate_error()
    {
        using var c = Candidate("<r>😀</r>"); c.Read(); c.Read();
        Assert.ThrowsAny<System.Text.Xml.XmlProcessingException>(() => c.ReadValueChunk(new char[1], 0, 1));
        Assert.Equal(CoreXmlReadState.Error, c.ReadState);
        Assert.Equal(CoreXmlNodeType.None, c.NodeType);
    }

    [Fact]
    public void Read_abandons_chunks_and_helpers_skip_or_consume_content()
    {
        using var c = Candidate("<r>first<e>inside</e><x>last</x></r>");
        c.Read(); c.Read(); var b = new char[2]; Assert.Equal(2, c.ReadValueChunk(b, 0, 2));
        Assert.True(c.Read()); Assert.Equal("e", c.Name);
        c.Skip(); Assert.Equal("x", c.Name); Assert.Equal("last", c.ReadElementContentAsString());
        Assert.Equal(CoreXmlNodeType.EndElement, c.NodeType);
    }

    [Fact]
    public void Empty_attribute_and_comment_do_not_produce_endless_chunks()
    {
        using var c = Candidate("<r a=''/><!-- --><!---->");
        Assert.True(c.Read()); Assert.True(c.MoveToAttribute("a"));
        Assert.Equal(0, c.ReadValueChunk(new char[1], 0, 1));
        Assert.True(c.MoveToElement()); Assert.True(c.Read());
        Assert.Equal(CoreXmlNodeType.Comment, c.NodeType); // the nonempty whitespace comment
        Assert.Equal(1, c.ReadValueChunk(new char[1], 0, 1));
        Assert.True(c.Read()); Assert.Equal(CoreXmlNodeType.Comment, c.NodeType);
        Assert.Equal(0, c.ReadValueChunk(new char[1], 0, 1));
    }

    [Fact]
    public void Attribute_value_text_chunks_begin_at_whole_value_after_navigation_reset()
    {
        using var c = Candidate("<r a='abcdef'/>"); c.Read(); c.MoveToAttribute("a");
        var b = new char[2]; Assert.Equal(2, c.ReadValueChunk(b, 0, 2));
        Assert.True(c.ReadAttributeValue());
        Assert.Equal("abcdef", c.Value);
        Assert.Equal(2, c.ReadValueChunk(b, 0, 2)); Assert.Equal("ab", new string(b));
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, -1, false)]
    [InlineData(-1, -1, false)]
    [InlineData(-1, 1, false)]
    [InlineData(3, 2, false)]
    [InlineData(5, 0, false)]
    [InlineData(int.MaxValue, 0, false)]
    [InlineData(1, int.MaxValue, false)]
    public void Argument_precedence_matches_native_without_consuming_a_partial_value(int index, int count, bool nullBuffer)
    {
        using var c = Candidate("<r>abcdef</r>"); using var n = Native("<r>abcdef</r>");
        c.Read(); c.Read(); n.Read(); n.Read();
        Assert.Equal("ab", Chunk(c, 2)); Assert.Equal("ab", Chunk(n, 2));
        char[]? buffer = nullBuffer ? null : new char[4];
        var actual = Xunit.Record.Exception(() => c.ReadValueChunk(buffer!, index, count));
        var expected = Xunit.Record.Exception(() => n.ReadValueChunk(buffer!, index, count));
        Assert.NotNull(actual); Assert.NotNull(expected);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(((ArgumentException)expected).ParamName, ((ArgumentException)actual).ParamName);
        Assert.Equal(CoreXmlReadState.Interactive, c.ReadState);
        Assert.Equal("cd", Chunk(c, 2)); Assert.Equal("cd", Chunk(n, 2));
    }

    [Theory]
    [InlineData("initial")] [InlineData("element")] [InlineData("end")]
    [InlineData("eof")] [InlineData("closed")]
    public void Non_value_state_precedes_bad_buffer_arguments(string state)
    {
        using var c = Candidate("<r></r>"); using var n = Native("<r></r>");
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            if (state is "element" or "end" or "eof") Assert.True(reader.Read());
            if (state is "end" or "eof") Assert.True(reader.Read());
            if (string.Equals(state, "eof", StringComparison.Ordinal)) Assert.False(reader.Read());
            if (string.Equals(state, "closed", StringComparison.Ordinal)) reader.Close();
            Assert.True(reader.CanReadValueChunk);
            Assert.Throws<InvalidOperationException>(() => reader.ReadValueChunk(null!, -1, -1));
        }
        void CheckNative(XmlReader reader)
        {
            if (state is "element" or "end" or "eof") Assert.True(reader.Read());
            if (state is "end" or "eof") Assert.True(reader.Read());
            if (string.Equals(state, "eof", StringComparison.Ordinal)) Assert.False(reader.Read());
            if (string.Equals(state, "closed", StringComparison.Ordinal)) reader.Close();
            Assert.True(reader.CanReadValueChunk);
            Assert.Throws<InvalidOperationException>(() => reader.ReadValueChunk(null!, -1, -1));
        }
        Assert.Equal((CoreXmlReadState)(int)n.ReadState, c.ReadState);
    }

    [Theory]
    [InlineData("a😀z", 2)] [InlineData("😀z", 2)] [InlineData("ab😀z", 3)]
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
            Assert.Equal(wanted, got);
            Assert.Equal(nb.AsSpan(1, got).ToArray(), cb.AsSpan(1, got).ToArray());
            Assert.Equal('#', cb[1 + got]);
            if (got == 0) break;
            Assert.False(char.IsHighSurrogate(cb[got]));
            actual.Append(cb, 1, got);
        }
        Assert.Equal(value, actual.ToString());
    }

    [Fact]
    public void Attribute_backing_value_and_false_navigation_match_native_after_chunks()
    {
        const string xml = "<r a='abcdef'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
            Assert.Equal("ab", Chunk(reader, 2));
            Assert.Equal("abcdef", reader.GetAttribute("a"));
            Assert.Equal("abcdef", reader.GetAttribute("a", ""));
            Assert.Equal("abcdef", reader.GetAttribute(0));
            Assert.False(reader.MoveToAttribute("missing"));
            Assert.False(reader.MoveToAttribute("a", "urn:missing"));
            Assert.False(reader.MoveToNextAttribute());
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(1));
            Assert.Equal("cd", Chunk(reader, 2));
            Assert.Equal("ef", reader.Value); // Observing Value returns the current cursor remainder without mutating _node.Attributes (#419).
            Assert.Equal("abcdef", reader.GetAttribute("a"));
            reader.MoveToAttribute(0); Assert.Equal("a", Chunk(reader, 1));
            Assert.True(reader.MoveToAttribute("a", "")); Assert.Equal("a", Chunk(reader, 1));
            Assert.True(reader.MoveToElement()); Assert.True(reader.MoveToFirstAttribute());
            Assert.Equal("a", Chunk(reader, 1));
            Assert.True(reader.ReadAttributeValue()); Assert.Equal("a", Chunk(reader, 1));
            Assert.False(reader.ReadAttributeValue()); Assert.Equal("b", Chunk(reader, 1));
            Assert.Equal("abcdef", reader.GetAttribute("a"));
            Assert.Equal("cdef", reader.Value);
            Assert.True(reader.MoveToAttribute("a")); Assert.Equal("a", Chunk(reader, 1));
        }
        void CheckNative(XmlReader reader)
        {
            Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
            Assert.Equal("ab", Chunk(reader, 2));
            Assert.Equal("abcdef", reader.GetAttribute("a"));
            Assert.Equal("abcdef", reader.GetAttribute("a", ""));
            Assert.Equal("abcdef", reader.GetAttribute(0));
            Assert.False(reader.MoveToAttribute("missing"));
            Assert.False(reader.MoveToAttribute("a", "urn:missing"));
            Assert.False(reader.MoveToNextAttribute());
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(1));
            Assert.Equal("cd", Chunk(reader, 2));
            // CheckNative retains System.Xml's destructive attribute trim quirk, which #419 intentionally fixes.
            Assert.Equal("ef", reader.Value); // Observing Value commits the trimmed cached attribute.
            Assert.Equal("ef", reader.GetAttribute("a"));
            reader.MoveToAttribute(0); Assert.Equal("e", Chunk(reader, 1));
            Assert.True(reader.MoveToAttribute("a", "")); Assert.Equal("e", Chunk(reader, 1));
            Assert.True(reader.MoveToElement()); Assert.True(reader.MoveToFirstAttribute());
            Assert.Equal("e", Chunk(reader, 1));
            Assert.True(reader.ReadAttributeValue()); Assert.Equal("e", Chunk(reader, 1));
            Assert.False(reader.ReadAttributeValue()); Assert.Equal("f", Chunk(reader, 1));
            Assert.Equal("ef", reader.GetAttribute("a"));
            Assert.Equal("", reader.Value); // Trimming value Text does not trim its parent attribute.
            Assert.True(reader.MoveToAttribute("a")); Assert.Equal("e", Chunk(reader, 1));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_and_entity_expanded_attribute_values_match_native(bool defaultAttribute)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e ' x '><!ATTLIST r a NMTOKENS ' a   b '>]><r b='&e;z'/>";
        using var c = Candidate(xml); using var n = Native(xml);
        c.Read(); c.Read(); n.Read(); n.Read();
        Assert.True(c.MoveToAttribute(defaultAttribute ? "a" : "b"));
        Assert.True(n.MoveToAttribute(defaultAttribute ? "a" : "b"));
        Assert.Equal(defaultAttribute, c.IsDefault); Assert.Equal(n.IsDefault, c.IsDefault);
        AssertChunks(c, n);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Content_helpers_consume_only_the_remaining_value_after_partial_chunks(bool readString)
    {
        const string xml = "<r>abcdef<e/></r>";
        using var c = Candidate(xml); using var n = Native(xml);
        CheckActual(c); CheckNative(n);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.Read(); Assert.Equal("ab", Chunk(reader, 2));
            Assert.Equal("cdef", readString ? reader.ReadString() : reader.ReadContentAsString());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("e", reader.Name);
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read(); Assert.Equal("ab", Chunk(reader, 2));
            Assert.Equal("cdef", readString ? reader.ReadString() : reader.ReadContentAsString());
            Assert.Equal(XmlNodeType.Element, reader.NodeType); Assert.Equal("e", reader.Name);
        }
    }

    [Fact]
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
                Assert.True(subtree.CanReadValueChunk); subtree.Read(); subtree.Read();
                Assert.Equal("ab", Chunk(subtree, 2)); Assert.Equal("cdef", subtree.Value);
            }
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("e", reader.Name);
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read();
            using (var subtree = reader.ReadSubtree())
            {
                Assert.True(subtree.CanReadValueChunk); subtree.Read(); subtree.Read();
                Assert.Equal("ab", Chunk(subtree, 2)); Assert.Equal("cdef", subtree.Value);
            }
            Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("e", reader.Name);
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
            Assert.Equal(n, c); Assert.Equal(nb.AsSpan(0, n).ToArray(), cb.AsSpan(0, c).ToArray());
            actual.Append(cb, 0, c); expected.Append(nb, 0, n);
        } while (c != 0);
        Assert.Equal(value, expected.ToString()); Assert.Equal(expected.ToString(), actual.ToString());
    }

    private static void AssertNode(CoreXmlReader reader, CoreXmlNodeType type)
    {
        while (reader.Read()) if (reader.NodeType == type) return;
        throw new Xunit.Sdk.XunitException($"Did not encounter {type}.");
    }

    private static void AssertNode(XmlReader reader, XmlNodeType type)
    {
        while (reader.Read()) if (reader.NodeType == type) return;
        throw new Xunit.Sdk.XunitException($"Did not encounter {type}.");
    }

    private static CandidateXmlReader Candidate(string xml, int buffer = 4096) => new(new StringReader(xml), allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
}
