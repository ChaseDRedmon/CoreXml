using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;

namespace SystemTextXml.Tests;

public sealed class OwnedStringCollectorTests
{
    [Theory]
    [InlineData(false, Xml10Edition.Fourth)]
    [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)]
    [InlineData(true, Xml10Edition.Fifth)]
    public void Public_collectors_concatenate_literal_nodes_and_leave_the_expected_cursor(bool bytes, Xml10Edition edition)
    {
        foreach (bool element in new[] { false, true })
        {
            using var reader = Public("<r><value> \tA<![CDATA[B]]><!--note--><?note ok?>C\n </value><next/></r>", bytes, edition);
            reader.ReadStartElement("r");
            Assert.Equal("value", reader.Name);
            if (!element) reader.ReadStartElement("value");
            Assert.Equal(" \tABC\n ", element ? reader.ReadElementContentAsString() : reader.ReadContentAsString());
            Assert.Equal(element ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal(element ? "next" : "value", reader.Name);
            if (!element) reader.ReadEndElement();
            Assert.Equal("next", reader.Name);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)]
    [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)]
    [InlineData(true, Xml10Edition.Fifth)]
    public void Attribute_and_attribute_value_collectors_use_only_the_chunk_remainder(bool bytes, Xml10Edition edition)
    {
        foreach (bool valueNode in new[] { false, true })
        {
            using var reader = Public("<r a='abcdef'><next/></r>", bytes, edition);
            Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
            if (valueNode) Assert.True(reader.ReadAttributeValue());
            var chunk = new char[2];
            Assert.Equal(2, reader.ReadValueChunk(chunk, 0, chunk.Length));
            Assert.Equal("ab", new string(chunk));
            Assert.Equal("cdef", reader.ReadContentAsString());
            Assert.Equal(valueNode ? CoreXmlNodeType.Text : CoreXmlNodeType.Attribute, reader.NodeType);
            Assert.Equal(valueNode ? "" : "a", reader.Name);
            Assert.True(reader.MoveToElement()); Assert.Equal("r", reader.Name);
            Assert.True(reader.Read()); Assert.Equal("next", reader.Name);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)]
    [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)]
    [InlineData(true, Xml10Edition.Fifth)]
    public void Empty_and_explicit_close_elements_read_past_the_close(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r><empty/><explicit></explicit><next>last</next></r>", bytes, edition);
        reader.ReadStartElement("r");
        Assert.Equal("", reader.ReadElementContentAsString()); Assert.Equal("explicit", reader.Name);
        Assert.Equal("", reader.ReadElementContentAsString()); Assert.Equal("next", reader.Name);
        Assert.Equal("last", reader.ReadElementContentAsString("next", ""));
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal("r", reader.Name);
        Assert.Equal("", reader.ReadContentAsString()); Assert.Equal("r", reader.Name);
        reader.ReadEndElement(); Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)]
    [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)]
    [InlineData(true, Xml10Edition.Fifth)]
    public void Wrong_method_node_and_name_do_not_terminally_fault_the_reader(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r>text</r>", bytes, edition);
        Assert.Throws<InvalidOperationException>(() => reader.ReadElementContentAsString());
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
        Assert.True(reader.Read());
        Assert.Equal("The ReadContentAsString method is not supported on node type Element. If you want to read typed content of an element, use the ReadElementContentAs method. Line 1, position 1.",
            Assert.Throws<InvalidOperationException>(() => reader.ReadContentAsString()).Message);
        Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAsString("other", ""));
        Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState); Assert.Equal("r", reader.Name);
        Assert.True(reader.Read());
        Assert.Equal("The ReadElementContentAsString method is not supported on node type Text. Line 1, position 4.",
            Assert.Throws<InvalidOperationException>(() => reader.ReadElementContentAsString()).Message);
        Assert.Equal("text", reader.ReadContentAsString());
        reader.ReadEndElement(); Assert.True(reader.EOF);
        reader.Close();
        Assert.Throws<InvalidOperationException>(() => reader.ReadContentAsString());
        Assert.Throws<InvalidOperationException>(() => reader.ReadElementContentAsString());
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)]
    [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)]
    [InlineData(true, Xml10Edition.Fifth)]
    public void Nested_child_shape_errors_are_owned_but_not_terminal(bool bytes, Xml10Edition edition)
    {
        foreach (bool immediate in new[] { false, true })
        {
            string xml = immediate ? "<r><child/></r>" : "<r>text\n<child/></r>";
            using var reader = Public(xml, bytes, edition);
            Assert.True(reader.Read());
            var error = Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAsString());
            Assert.Equal(immediate
                ? "ReadElementContentAs() methods cannot be called on an element that has child elements. Line 1, position 4."
                : "'Element' is an invalid XmlNodeType.", error.Message);
            Assert.Equal(immediate ? 1 : 0, error.LineNumber);
            Assert.Equal(immediate ? 4 : 0, error.LinePosition);
            Assert.Equal(immediate ? "" : null, error.SourceUri);
            Assert.Null(error.InnerException);
            Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("child", reader.Name);
            var location = reader;
            Assert.Equal(immediate ? 1 : 2, location.LineNumber);
            Assert.Equal(immediate ? 4 : 1, location.LinePosition);
            Assert.Equal("", reader.ReadElementContentAsString());
            reader.ReadEndElement(); Assert.True(reader.EOF);

            using var native = HistoricalNativeReaderFactory.CreateReader(new StringReader(xml), new XmlSerializerOptions());
            Assert.True(native.Read());
            Assert.Throws<XmlException>(() => native.ReadElementContentAsString());
            Assert.Equal(CoreXmlReadState.Interactive, native.ReadState); Assert.Equal("child", native.Name);
            Assert.Equal("", native.ReadElementContentAsString());
            native.ReadEndElement(); Assert.True(native.EOF);
        }
    }

    [Fact]
    public void Private_candidate_and_injected_readers_keep_framework_shape_errors()
    {
        const string xml = "<r><child/></r>";
        using var raw = new XmlSerializerOptions().CreateCandidateReader(new StringReader(xml));
        Assert.True(raw.Read());
        // Historical fact name retained: private candidate shape helpers now throw owned errors,
        // while parser failures stay raw; the injected native guard/adapter keeps framework helpers.
        Assert.Throws<XmlProcessingException>(() => raw.ReadElementContentAsString());
        using var injected = new FrameworkNativeReaderAdapter(
            new FrameworkNativeReaderGuard(XmlReader.Create(new StringReader(xml)), 64));
        Assert.True(injected.Read());
        Assert.Throws<XmlException>(() => injected.ReadElementContentAsString());
    }

    [Fact]
    public void Captured_input_failure_precedes_wrong_node_errors_for_both_collectors()
    {
        var failure = new IOException("borrowed input failed");
        using var input = new OneCharacterReader("<r>text</r>", failure);
        using var reader = new XmlSerializerOptions().CreateReader(input);
        input.Fail = true;
        Assert.Same(failure, Assert.Throws<IOException>(() => reader.Read()));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Same(failure, Assert.Throws<IOException>(() => reader.ReadContentAsString()));
        Assert.Same(failure, Assert.Throws<IOException>(() => reader.ReadElementContentAsString()));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
    }

    private sealed class OneCharacterReader(string xml, IOException failure) : StringReader(xml)
    {
        public bool Fail { get; set; }
        public override int Read(char[] buffer, int index, int count) =>
            Fail ? throw failure : base.Read(buffer, index, Math.Min(1, count));
    }

    private static CoreXmlReader Public(string xml, bool bytes, Xml10Edition edition)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        return bytes ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            : options.CreateReader(new StringReader(xml));
    }
}
