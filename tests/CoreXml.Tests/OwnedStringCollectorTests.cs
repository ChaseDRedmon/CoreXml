using System.Text;
using CoreXml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OwnedStringCollectorTests
{
    [TestCase(false,Xml10Edition.Fourth)]
    [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)]
    [TestCase(true,Xml10Edition.Fifth)]
    public void Public_collectors_concatenate_literal_nodes_and_leave_the_expected_cursor(bool bytes, Xml10Edition edition)
    {
        foreach (bool element in new[] { false, true })
        {
            using var reader = Public("<r><value> \tA<![CDATA[B]]><!--note--><?note ok?>C\n </value><next/></r>", bytes, edition);
            reader.ReadStartElement("r");
            reader.Name.ShouldBe("value");
            if (!element) reader.ReadStartElement("value");
            (element ? reader.ReadElementContentAsString() : reader.ReadContentAsString()).ShouldBe(" \tABC\n ");
            reader.NodeType.ShouldBe(element ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe(element ? "next" : "value");
            if (!element) reader.ReadEndElement();
            reader.Name.ShouldBe("next");
        }
    }
    [TestCase(false,Xml10Edition.Fourth)]
    [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)]
    [TestCase(true,Xml10Edition.Fifth)]
    public void Attribute_and_attribute_value_collectors_use_only_the_chunk_remainder(bool bytes, Xml10Edition edition)
    {
        foreach (bool valueNode in new[] { false, true })
        {
            using var reader = Public("<r a='abcdef'><next/></r>", bytes, edition);
            reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
            if (valueNode) reader.ReadAttributeValue().ShouldBeTrue();
            var chunk = new char[2];
            reader.ReadValueChunk(chunk, 0, chunk.Length).ShouldBe(2);
            new string(chunk).ShouldBe("ab");
            reader.ReadContentAsString().ShouldBe("cdef");
            reader.NodeType.ShouldBe(valueNode ? CoreXmlNodeType.Text : CoreXmlNodeType.Attribute);
            reader.Name.ShouldBe(valueNode ? "" : "a");
            reader.MoveToElement().ShouldBeTrue(); reader.Name.ShouldBe("r");
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("next");
        }
    }
    [TestCase(false,Xml10Edition.Fourth)]
    [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)]
    [TestCase(true,Xml10Edition.Fifth)]
    public void Empty_and_explicit_close_elements_read_past_the_close(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r><empty/><explicit></explicit><next>last</next></r>", bytes, edition);
        reader.ReadStartElement("r");
        reader.ReadElementContentAsString().ShouldBe(""); reader.Name.ShouldBe("explicit");
        reader.ReadElementContentAsString().ShouldBe(""); reader.Name.ShouldBe("next");
        reader.ReadElementContentAsString("next", "").ShouldBe("last");
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement); reader.Name.ShouldBe("r");
        reader.ReadContentAsString().ShouldBe(""); reader.Name.ShouldBe("r");
        reader.ReadEndElement(); reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)]
    [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)]
    [TestCase(true,Xml10Edition.Fifth)]
    public void Wrong_method_node_and_name_do_not_terminally_fault_the_reader(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r>text</r>", bytes, edition);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadElementContentAsString());
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadContentAsString()).Message.ShouldBe("The ReadContentAsString method is not supported on node type Element. If you want to read typed content of an element, use the ReadElementContentAs method. Line 1, position 1.");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementContentAsString("other", ""));
        reader.ReadState.ShouldBe(CoreXmlReadState.Interactive); reader.Name.ShouldBe("r");
        reader.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadElementContentAsString()).Message.ShouldBe("The ReadElementContentAsString method is not supported on node type Text. Line 1, position 4.");
        reader.ReadContentAsString().ShouldBe("text");
        reader.ReadEndElement(); reader.EOF.ShouldBeTrue();
        reader.Close();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadContentAsString());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadElementContentAsString());
        reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
    }
    [TestCase(false,Xml10Edition.Fourth)]
    [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)]
    [TestCase(true,Xml10Edition.Fifth)]
    public void Nested_child_shape_errors_are_owned_but_not_terminal(bool bytes, Xml10Edition edition)
    {
        foreach (bool immediate in new[] { false, true })
        {
            string xml = immediate ? "<r><child/></r>" : "<r>text\n<child/></r>";
            using var reader = Public(xml, bytes, edition);
            reader.Read().ShouldBeTrue();
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementContentAsString());
            error.Message.ShouldBe(immediate
                ? "ReadElementContentAs() methods cannot be called on an element that has child elements. Line 1, position 4."
                : "'Element' is an invalid XmlNodeType.");
            error.LineNumber.ShouldBe(immediate ? 1 : 0);
            error.LinePosition.ShouldBe(immediate ? 4 : 0);
            error.SourceUri.ShouldBe(immediate ? "" : null);
            error.InnerException.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("child");
            var location = reader;
            location.LineNumber.ShouldBe(immediate ? 1 : 2);
            location.LinePosition.ShouldBe(immediate ? 4 : 1);
            reader.ReadElementContentAsString().ShouldBe("");
            reader.ReadEndElement(); reader.EOF.ShouldBeTrue();

            using var native = HistoricalNativeReaderFactory.CreateReader(new StringReader(xml), new XmlSerializerOptions());
            native.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => native.ReadElementContentAsString());
            native.ReadState.ShouldBe(CoreXmlReadState.Interactive); native.Name.ShouldBe("child");
            native.ReadElementContentAsString().ShouldBe("");
            native.ReadEndElement(); native.EOF.ShouldBeTrue();
        }
    }

    [Test]
    public void Private_candidate_and_injected_readers_keep_framework_shape_errors()
    {
        const string xml = "<r><child/></r>";
        using var raw = new XmlSerializerOptions().CreateCandidateReader(new StringReader(xml));
        raw.Read().ShouldBeTrue();
        // Historical fact name retained: private candidate shape helpers now throw owned errors,
        // while parser failures stay raw; the injected native guard/adapter keeps framework helpers.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => raw.ReadElementContentAsString());
        using var injected = new FrameworkNativeReaderAdapter(
            new FrameworkNativeReaderGuard(XmlReader.Create(new StringReader(xml)), 64));
        injected.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => injected.ReadElementContentAsString());
    }

    [Test]
    public void Captured_input_failure_precedes_wrong_node_errors_for_both_collectors()
    {
        var failure = new IOException("borrowed input failed");
        using var input = new OneCharacterReader("<r>text</r>", failure);
        using var reader = new XmlSerializerOptions().CreateReader(input);
        input.Fail = true;
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()).ShouldBeSameAs(failure);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.ReadContentAsString()).ShouldBeSameAs(failure);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.ReadElementContentAsString()).ShouldBeSameAs(failure);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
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
