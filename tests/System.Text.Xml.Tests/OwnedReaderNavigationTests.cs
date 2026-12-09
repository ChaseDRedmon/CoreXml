using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class OwnedReaderNavigationTests
{
    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Buffered_character_consumption_keeps_normalized_text_and_following_location(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r>\r\n<e>alpha\r\nbeta 😀</e>\r\n<last/></r>", bytes, edition);
        reader.MoveToContent(); reader.ReadStartElement(); reader.MoveToContent();
        Assert.Equal("e", reader.LocalName);
        Assert.Equal((2, 1), (reader.LineNumber, reader.LinePosition));
        Assert.Equal("alpha\nbeta 😀", reader.ReadElementContentAsString());
        reader.MoveToContent();
        Assert.Equal("last", reader.LocalName);
        Assert.Equal((4, 1), (reader.LineNumber, reader.LinePosition));
        reader.ReadStartElement(); reader.ReadEndElement();
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, 4096)]
    [InlineData(Xml10Edition.Fifth, 4096)]
    [InlineData(Xml10Edition.Fourth, 65536)]
    [InlineData(Xml10Edition.Fifth, 65536)]
    public void Buffered_printable_text_keeps_public_values_budget_and_following_location(Xml10Edition edition, int length)
    {
        string prefix = new('a', length), suffix = "2025-01-15T10:30:00Z";
        const string middle = " ordinary ] text > &amp; é😀\r\n";
        string content = prefix + middle + suffix;
        string expected = prefix + " ordinary ] text > & é😀\n" + suffix;
        string xml = "<String>" + content + "</String>";
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxCharactersInDocument = xml.Length };
        Assert.Equal(expected, System.Text.Xml.XmlSerializer.Deserialize<string>(xml.AsSpan(), options));
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.Equal(expected, System.Text.Xml.XmlSerializer.Deserialize<string>(bytes.AsSpan(), options));
        using var stream = new MemoryStream(bytes, writable: false);
        Assert.Equal(expected, System.Text.Xml.XmlSerializer.Deserialize<string>(stream, options));
        Assert.True(stream.CanRead);
        Assert.Equal(stream.Length, stream.Position);
        foreach (bool byteInput in new[] { false, true })
        {
            using var reader = Public("<r><e>" + content + "</e><last/></r>", byteInput, edition);
            reader.MoveToContent(); reader.ReadStartElement(); reader.MoveToContent();
            Assert.Equal(("e", 1, 4), (reader.LocalName, reader.LineNumber, reader.LinePosition));
            Assert.Equal(expected, reader.ReadElementContentAsString());
            reader.MoveToContent();
            Assert.Equal(("last", 2, suffix.Length + 5), (reader.LocalName, reader.LineNumber, reader.LinePosition));
            reader.ReadStartElement(); reader.ReadEndElement();
            Assert.True(reader.EOF);
            string spaces = new(' ', 4096);
            using var preserved = Public("<r xml:space='preserve'>" + spaces + "</r>", byteInput, edition);
            Assert.True(preserved.Read()); Assert.True(preserved.Read());
            Assert.Equal(CoreXmlNodeType.SignificantWhitespace, preserved.NodeType);
            Assert.Equal(spaces, preserved.Value);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth, false)] [InlineData(true, Xml10Edition.Fourth, false)]
    [InlineData(false, Xml10Edition.Fifth, false)] [InlineData(true, Xml10Edition.Fifth, false)]
    [InlineData(false, Xml10Edition.Fourth, true)] [InlineData(true, Xml10Edition.Fourth, true)]
    [InlineData(false, Xml10Edition.Fifth, true)] [InlineData(true, Xml10Edition.Fifth, true)]
    public async Task Transient_text_and_end_cursor_preserves_snapshots_and_subtree_parent(bool bytes, Xml10Edition edition, bool asynchronous)
    {
        const string xml = "<r xmlns:p='urn:p' a='abc' xml:lang='en'><p:e>first</p:e><p:e>second</p:e></r>";
        using var reader = Public(xml, bytes, edition);
        using var other = Public("<other>stable</other>", bytes, edition);
        async Task<bool> Advance(CoreXmlReader r) => asynchronous ? await r.ReadAsync() : r.Read();
        Assert.True(await Advance(other)); Assert.True(await Advance(other));
        string otherText = other.Value;
        Assert.True(await Advance(reader));
        string attribute = reader.GetAttribute("a")!;
        Assert.True(reader.MoveToAttribute("a")); Assert.True(reader.ReadAttributeValue());
        string attributeSnapshot = reader.Value;
        Assert.True(reader.MoveToElement());
        Assert.True(await Advance(reader));
        string name = reader.Name, ns = reader.NamespaceURI;
        string first, remainder;
        using (var subtree = reader.ReadSubtree())
        {
            Assert.True(await Advance(subtree)); Assert.True(await Advance(subtree));
            Assert.Equal(CoreXmlNodeType.Text, subtree.NodeType);
            first = subtree.Value;
            char[] chunk = new char[1];
            Assert.Equal(1, asynchronous ? await subtree.ReadValueChunkAsync(chunk, 0, 1) : subtree.ReadValueChunk(chunk, 0, 1));
            Assert.Equal('f', chunk[0]);
            remainder = subtree.Value;
            Assert.True(await Advance(subtree));
            Assert.Equal((CoreXmlNodeType.EndElement, "p:e", 0), (subtree.NodeType, subtree.Name, subtree.Depth));
            Assert.False(await Advance(subtree)); Assert.True(subtree.EOF);
            subtree.Close();
        }
        Assert.Equal((CoreXmlNodeType.EndElement, "p:e", "urn:p", 1, "en", 1, xml.IndexOf("</p:e>", StringComparison.Ordinal) + 1),
            (reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth, reader.XmlLang, reader.LineNumber, reader.LinePosition));
        Assert.Equal("", reader.Value); Assert.Equal(0, reader.AttributeCount);
        Assert.True(await Advance(reader)); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.True(await Advance(reader)); Assert.Equal("second", reader.Value); Assert.Equal("", reader.Name);
        Assert.True(await Advance(reader)); Assert.Equal((CoreXmlNodeType.EndElement, "p:e"), (reader.NodeType, reader.Name));
        Assert.True(await Advance(reader)); Assert.Equal((CoreXmlNodeType.EndElement, "r", 0), (reader.NodeType, reader.Name, reader.Depth));
        Assert.False(await Advance(reader)); Assert.True(reader.EOF);
        Assert.Equal((CoreXmlNodeType.None, "", "", "", 0), (reader.NodeType, reader.Name, reader.NamespaceURI, reader.Value, reader.AttributeCount));
        reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        Assert.Equal((CoreXmlNodeType.None, "", ""), (reader.NodeType, reader.Name, reader.Value));
        Assert.Equal(("abc", "abc", "p:e", "urn:p", "first", "irst", "stable", "stable"),
            (attribute, attributeSnapshot, name, ns, first, remainder, otherText, other.Value));

        using var spaces = Public("<r><a> </a><b xml:space='preserve'>  </b><c>x</c></r>", bytes, edition);
        var values = new List<(CoreXmlNodeType Type, string Name, string Value)>();
        while (await Advance(spaces))
            if (spaces.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Text)
                values.Add((spaces.NodeType, spaces.Name, spaces.Value));
        Assert.Equal(new[] { (CoreXmlNodeType.Whitespace, "", " "), (CoreXmlNodeType.SignificantWhitespace, "", "  "),
            (CoreXmlNodeType.Text, "", "x") }, values);
        Assert.True(spaces.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Empty_node_observations_and_attribute_value_snapshots_remain_independent(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r a='abc'><e>text</e></r>", bytes, edition);
        using var other = Public("<other/>", bytes, edition);
        Empty(reader, CoreXmlReadState.Initial);
        Empty(other, CoreXmlReadState.Initial);
        Assert.True(reader.Read());
        Assert.True(reader.MoveToAttribute("a"));
        Assert.True(reader.ReadAttributeValue());
        char[] one = new char[1];
        Assert.Equal(1, reader.ReadValueChunk(one, 0, 1));
        Assert.Equal('a', one[0]);
        Assert.Equal("bc", reader.Value);
        Assert.True(reader.MoveToElement());
        Assert.Equal("abc", reader.GetAttribute("a"));
        reader.ReadStartElement(); reader.ReadStartElement();
        Assert.Equal(1, reader.ReadValueChunk(one, 0, 1));
        Assert.Equal('t', one[0]);
        Assert.Equal("ext", reader.Value);
        Assert.True(reader.Read());
        reader.ReadEndElement(); reader.ReadEndElement();
        Empty(reader, CoreXmlReadState.EndOfFile);
        reader.Close();
        Empty(reader, CoreXmlReadState.Closed);
        Empty(other, CoreXmlReadState.Initial);
        Assert.True(other.Read());
        Assert.Equal("other", other.LocalName);
        Assert.Equal(0, other.AttributeCount);
        Assert.False(other.Read());
        Empty(other, CoreXmlReadState.EndOfFile);

        static void Empty(CoreXmlReader r, CoreXmlReadState state)
        {
            Assert.Equal(state, r.ReadState);
            Assert.Equal(CoreXmlNodeType.None, r.NodeType);
            Assert.Equal(("", "", "", "", "", 0), (r.Name, r.LocalName, r.Prefix, r.NamespaceURI, r.Value, r.AttributeCount));
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth, 12)] [InlineData(true, Xml10Edition.Fourth, 12)]
    [InlineData(false, Xml10Edition.Fifth, 12)] [InlineData(true, Xml10Edition.Fifth, 12)]
    [InlineData(false, Xml10Edition.Fourth, 4094)] [InlineData(true, Xml10Edition.Fourth, 4094)]
    [InlineData(false, Xml10Edition.Fifth, 4094)] [InlineData(true, Xml10Edition.Fifth, 4094)]
    public void Buffered_qname_continuations_keep_expanded_names_and_locations(bool bytes, Xml10Edition edition, int length)
    {
        string prefix = (length == 12 ? "p-é" : "π") + new string('x', length);
        const string local = "node-09._é-tail", attributeLocal = "attribute-2._é";
        string name = prefix + ":" + local, attributeName = prefix + ":" + attributeLocal;
        string xml = "<r xmlns:" + prefix + "='urn:p'><" + name + " " + attributeName + "='7'>9</" + name + "><last/></r>";
        using var reader = Public(xml, bytes, edition);
        Assert.True(reader.Read()); Assert.Equal("urn:p", reader.LookupNamespace(prefix));
        Assert.True(reader.Read());
        Assert.Equal((CoreXmlNodeType.Element, name, local, prefix, "urn:p", 1, xml.IndexOf("<" + name, StringComparison.Ordinal) + 1),
            (reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition));
        Assert.Equal("7", reader.GetAttribute(attributeLocal, "urn:p"));
        Assert.True(reader.MoveToAttribute(attributeLocal, "urn:p"));
        Assert.Equal((attributeName, attributeLocal, prefix, "urn:p", "7", 1, xml.IndexOf(" " + attributeName, StringComparison.Ordinal) + 2),
            (reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.MoveToElement());
        Assert.True(reader.Read()); Assert.Equal("9", reader.Value);
        Assert.True(reader.Read());
        Assert.Equal((CoreXmlNodeType.EndElement, name, local, prefix, "urn:p", 1, xml.IndexOf("</" + name, StringComparison.Ordinal) + 1),
            (reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.Read());
        Assert.Equal(("last", 1, xml.IndexOf("<last/>", StringComparison.Ordinal) + 1), (reader.LocalName, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth, 12)] [InlineData(true, Xml10Edition.Fourth, 12)]
    [InlineData(false, Xml10Edition.Fifth, 12)] [InlineData(true, Xml10Edition.Fifth, 12)]
    [InlineData(false, Xml10Edition.Fourth, 4092)] [InlineData(true, Xml10Edition.Fourth, 4092)]
    [InlineData(false, Xml10Edition.Fifth, 4092)] [InlineData(true, Xml10Edition.Fifth, 4092)]
    [InlineData(false, Xml10Edition.Fourth, 8193)] [InlineData(true, Xml10Edition.Fourth, 8193)]
    [InlineData(false, Xml10Edition.Fifth, 8193)] [InlineData(true, Xml10Edition.Fifth, 8193)]
    public void Complete_buffered_unprefixed_names_keep_boundaries_and_fallbacks(bool bytes, Xml10Edition edition, int length)
    {
        // Name starts at index4; length4092 places the delimiter at the ordinary 4096 boundary.
        string name = new('n', length), attribute = "a-09._" + new string('x', Math.Min(length, 32));
        string xml = "<r><" + name + " " + attribute + " \t= '7'>9</" + name + "><tail/><p:node xmlns:p='urn:p' p:a='8'/><é a雪='v'/></r>";
        using var reader = Public(xml, bytes, edition);
        Assert.True(reader.Read()); Assert.Equal("r", reader.LocalName);
        Assert.True(reader.Read());
        Assert.Equal((CoreXmlNodeType.Element, name, name, "", "", 1, 4),
            (reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.MoveToAttribute(attribute));
        Assert.Equal((attribute, attribute, "", "", "7", 1, xml.IndexOf(" " + attribute, StringComparison.Ordinal) + 2),
            (reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.MoveToElement()); Assert.True(reader.Read()); Assert.Equal("9", reader.Value);
        Assert.True(reader.Read());
        Assert.Equal((CoreXmlNodeType.EndElement, name, 1, xml.IndexOf("</" + name, StringComparison.Ordinal) + 1),
            (reader.NodeType, reader.LocalName, reader.LineNumber, reader.LinePosition));
        Assert.True(reader.Read()); Assert.Equal("tail", reader.LocalName); Assert.True(reader.IsEmptyElement);
        Assert.True(reader.Read()); Assert.Equal(("p:node", "node", "p", "urn:p", "8"),
            (reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.GetAttribute("a", "urn:p")));
        Assert.True(reader.Read()); Assert.Equal(("é", "v"), (reader.LocalName, reader.GetAttribute("a雪")));
        Assert.True(reader.Read()); Assert.Equal((CoreXmlNodeType.EndElement, "r"), (reader.NodeType, reader.LocalName));
        Assert.False(reader.Read()); Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Short_and_long_names_and_values_keep_independent_strings(bool bytes, Xml10Edition edition)
    {
        string longName = new('n', 2048), longText = new('x', 4096);
        using var reader = Public($"<r><first>alpha &amp; é</first><{longName}>{longText}</{longName}><last>omega</last></r>", bytes, edition);
        reader.MoveToContent(); reader.ReadStartElement();
        string firstName = reader.LocalName;
        string first = reader.ReadElementContentAsString();
        string largeName = reader.LocalName;
        string large = reader.ReadElementContentAsString();
        Assert.Equal("last", reader.LocalName);
        Assert.Equal("omega", reader.ReadElementContentAsString());
        Assert.Equal("first", firstName);
        Assert.Equal("alpha & é", first);
        Assert.Equal(longName, largeName);
        Assert.Equal(longText, large);
        reader.ReadEndElement();
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Attribute_free_nodes_do_not_share_mutable_attribute_values(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r a='abc'><empty/><with a='XYZ'>text</with><tail/></r>", bytes, edition);
        Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
        Assert.Equal(1, reader.AttributeCount);
        Assert.True(reader.MoveToAttribute("a"));
        char[] one = new char[1];
        Assert.Equal(1, reader.ReadValueChunk(one, 0, one.Length));
        Assert.Equal('a', one[0]);
        Assert.Equal("bc", reader.Value);
        Assert.True(reader.MoveToElement());
        reader.ReadStartElement();
        Assert.Equal("empty", reader.LocalName);
        Assert.Equal(0, reader.AttributeCount);
        Assert.Null(reader.GetAttribute("a"));
        Assert.False(reader.MoveToFirstAttribute());
        reader.ReadStartElement();
        Assert.Equal("with", reader.LocalName);
        Assert.Equal(1, reader.AttributeCount);
        Assert.Equal("XYZ", reader.GetAttribute("a"));
        reader.ReadStartElement();
        Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
        Assert.Equal("text", reader.Value);
        Assert.Equal(0, reader.AttributeCount);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal(0, reader.AttributeCount);
        reader.ReadEndElement();
        Assert.Equal("tail", reader.LocalName);
        Assert.Equal(0, reader.AttributeCount);
        reader.ReadStartElement();
        Assert.Equal(0, reader.AttributeCount);
        reader.ReadEndElement();
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Content_start_end_and_start_queries_match_native_and_literal_cursors(bool bytes, Xml10Edition edition)
    {
        const string xml = " <!--before--><?pi value?><r xmlns:p='urn:p' a='v'><p:c>text</p:c><e/></r> ";
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xml, bytes, edition);
            using var native = Native(xml);
            {
                var current = reader;
                Assert.Equal(CoreXmlNodeType.Element, current.MoveToContent());
                Cursor(current, CoreXmlNodeType.Element, "r", "", 0);
                Assert.True(current.MoveToAttribute("a"));
                Assert.Equal(CoreXmlNodeType.Element, current.MoveToContent());
                Assert.True(current.IsStartElement()); Assert.True(current.IsStartElement("r"));
                Assert.True(current.IsStartElement("r", "")); Assert.False(current.IsStartElement("other"));
                Assert.False(current.IsStartElement("r", "urn:other"));
                Start(current, overload, "r", "r", "");
                Cursor(current, CoreXmlNodeType.Element, "p:c", "", 1);
                Assert.True(current.IsStartElement("c", "urn:p"));
                Start(current, overload, "p:c", "c", "urn:p");
                Cursor(current, CoreXmlNodeType.Text, "", "text", 2);
                Assert.Equal("text", current.ReadString());
                Cursor(current, CoreXmlNodeType.EndElement, "p:c", "", 1);
                Assert.False(current.IsStartElement()); current.ReadEndElement();
                Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
                current.ReadStartElement(); Cursor(current, CoreXmlNodeType.EndElement, "r", "", 0);
                current.ReadEndElement(); Assert.Equal(CoreXmlNodeType.None, current.MoveToContent());
                Assert.True(current.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, current.ReadState);
            }
            {
                var current = native;
                Assert.Equal(XmlNodeType.Element, current.MoveToContent());
                Cursor(current, XmlNodeType.Element, "r", "", 0);
                Assert.True(current.MoveToAttribute("a"));
                Assert.Equal(XmlNodeType.Element, current.MoveToContent());
                Assert.True(current.IsStartElement()); Assert.True(current.IsStartElement("r"));
                Assert.True(current.IsStartElement("r", "")); Assert.False(current.IsStartElement("other"));
                Assert.False(current.IsStartElement("r", "urn:other"));
                Start(current, overload, "r", "r", "");
                Cursor(current, XmlNodeType.Element, "p:c", "", 1);
                Assert.True(current.IsStartElement("c", "urn:p"));
                Start(current, overload, "p:c", "c", "urn:p");
                Cursor(current, XmlNodeType.Text, "", "text", 2);
                Assert.Equal("text", current.ReadString());
                Cursor(current, XmlNodeType.EndElement, "p:c", "", 1);
                Assert.False(current.IsStartElement()); current.ReadEndElement();
                Cursor(current, XmlNodeType.Element, "e", "", 1);
                current.ReadStartElement(); Cursor(current, XmlNodeType.EndElement, "r", "", 0);
                current.ReadEndElement(); Assert.Equal(XmlNodeType.None, current.MoveToContent());
                Assert.True(current.EOF); Assert.Equal(ReadState.EndOfFile, current.ReadState);
            }
            Assert.Equal(State(native), State(reader));
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Skip_root_child_empty_and_attribute_preserves_native_boundaries(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><c a='v'><deep/></c><e/><last/></r>";
        foreach (string position in new[] { "root", "child", "empty", "attribute" })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                current.Skip(); Assert.Equal(CoreXmlReadState.Initial, current.ReadState);
                Assert.True(current.Read());
                if (!string.Equals(position, "root", StringComparison.Ordinal)) Assert.True(current.Read());
                if (string.Equals(position, "empty", StringComparison.Ordinal)) { current.Skip(); Cursor(current, CoreXmlNodeType.Element, "e", "", 1); }
                if (string.Equals(position, "attribute", StringComparison.Ordinal)) Assert.True(current.MoveToAttribute("a"));
                current.Skip();
                if (string.Equals(position, "root", StringComparison.Ordinal)) { Assert.True(current.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, current.ReadState); }
                else Cursor(current, CoreXmlNodeType.Element, string.Equals(position, "empty", StringComparison.Ordinal) ? "last" : "e", "", 1);
            }
            {
                var current = native;
                current.Skip(); Assert.Equal(ReadState.Initial, current.ReadState);
                Assert.True(current.Read());
                if (!string.Equals(position, "root", StringComparison.Ordinal)) Assert.True(current.Read());
                if (string.Equals(position, "empty", StringComparison.Ordinal)) { current.Skip(); Cursor(current, XmlNodeType.Element, "e", "", 1); }
                if (string.Equals(position, "attribute", StringComparison.Ordinal)) Assert.True(current.MoveToAttribute("a"));
                current.Skip();
                if (string.Equals(position, "root", StringComparison.Ordinal)) { Assert.True(current.EOF); Assert.Equal(ReadState.EndOfFile, current.ReadState); }
                else Cursor(current, XmlNodeType.Element, string.Equals(position, "empty", StringComparison.Ordinal) ? "last" : "e", "", 1);
            }
            Assert.Equal(State(native), State(reader));
            reader.Close(); reader.Skip(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Following_and_descendant_search_use_initial_depth_and_owned_atoms(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r xmlns:p='urn:p'><box><p:target/></box><p:target/></r>";
        foreach (bool expanded in new[] { false, true })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                Assert.True(current.ReadToDescendant("r")); Cursor(current, CoreXmlNodeType.Element, "r", "", 0);
                Assert.True(Descendant(current, expanded, "p:target", "target", "urn:p"));
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 2);
                Assert.Same(current.NameTable.Get("p:target"), current.Name);
                Assert.Same(current.NameTable.Get("target"), current.LocalName);
                Assert.Same(current.NameTable.Get("urn:p"), current.NamespaceURI);
                Assert.True(expanded ? current.ReadToFollowing("target", "urn:p") : current.ReadToFollowing("p:target"));
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 1);
                Assert.False(current.ReadToFollowing("absent")); Assert.True(current.EOF);
                Assert.NotNull(current.NameTable.Get("absent"));
            }
            {
                var current = native;
                Assert.True(current.ReadToDescendant("r")); Cursor(current, XmlNodeType.Element, "r", "", 0);
                Assert.True(Descendant(current, expanded, "p:target", "target", "urn:p"));
                Cursor(current, XmlNodeType.Element, "p:target", "", 2);
                Assert.Same(current.NameTable.Get("p:target"), current.Name);
                Assert.Same(current.NameTable.Get("target"), current.LocalName);
                Assert.Same(current.NameTable.Get("urn:p"), current.NamespaceURI);
                Assert.True(expanded ? current.ReadToFollowing("target", "urn:p") : current.ReadToFollowing("p:target"));
                Cursor(current, XmlNodeType.Element, "p:target", "", 1);
                Assert.False(current.ReadToFollowing("absent")); Assert.True(current.EOF);
                Assert.NotNull(current.NameTable.Get("absent"));
            }
            Assert.Equal(State(native), State(reader));
        }
        using var initial = Public(xml, bytes, edition);
        Assert.True(initial.ReadToDescendant("r", "")); Cursor(initial, CoreXmlNodeType.Element, "r", "", 0);
        Assert.False(initial.ReadToDescendant("missing")); Cursor(initial, CoreXmlNodeType.EndElement, "r", "", 0);
        Assert.False(initial.ReadToDescendant("not-added", "urn:not-added"));
        Assert.Null(initial.NameTable.Get("not-added")); Assert.Null(initial.NameTable.Get("urn:not-added"));
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Empty_descendant_does_not_atomize_but_sibling_search_does_and_skips_nested_matches(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r xmlns:p='urn:p'><e/><box><p:target/></box><p:target/><tail/></r>";
        foreach (bool expanded in new[] { false, true })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                Assert.True(current.ReadToFollowing("e"));
                var before = State(current);
                Assert.Throws<ArgumentNullException>(() => current.ReadToFollowing("uninterned", null!));
                Assert.Throws<ArgumentNullException>(() => current.ReadToDescendant("uninterned", null!));
                Assert.Throws<ArgumentNullException>(() => current.ReadToNextSibling("uninterned", null!));
                Assert.Null(current.NameTable.Get("uninterned")); Assert.Equal(before, State(current));
                Assert.False(Descendant(current, expanded, "not-added", "not-added", "urn:not-added"));
                Assert.Null(current.NameTable.Get("not-added")); Assert.Null(current.NameTable.Get("urn:not-added"));
                Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
                string name = new("p:target".ToCharArray()), local = new("target".ToCharArray()), uri = new("urn:p".ToCharArray());
                Assert.Null(current.NameTable.Get(expanded ? local : name));
                Assert.True(expanded ? current.ReadToNextSibling(local, uri) : current.ReadToNextSibling(name));
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 1);
                Assert.Same(expanded ? local : name, expanded ? current.LocalName : current.Name);
                Assert.Same(current.NameTable.Get(expanded ? local : name), expanded ? current.LocalName : current.Name);
                if (expanded) Assert.Same(current.NameTable.Get(uri), current.NamespaceURI);
                Assert.False(current.ReadToNextSibling("missing", "urn:missing"));
                Assert.NotNull(current.NameTable.Get("missing")); Assert.NotNull(current.NameTable.Get("urn:missing"));
                Cursor(current, CoreXmlNodeType.EndElement, "r", "", 0);
            }
            {
                var current = native;
                Assert.True(current.ReadToFollowing("e"));
                var before = State(current);
                Assert.Throws<ArgumentNullException>(() => current.ReadToFollowing("uninterned", null!));
                Assert.Throws<ArgumentNullException>(() => current.ReadToDescendant("uninterned", null!));
                Assert.Throws<ArgumentNullException>(() => current.ReadToNextSibling("uninterned", null!));
                Assert.Null(current.NameTable.Get("uninterned")); Assert.Equal(before, State(current));
                Assert.False(Descendant(current, expanded, "not-added", "not-added", "urn:not-added"));
                Assert.Null(current.NameTable.Get("not-added")); Assert.Null(current.NameTable.Get("urn:not-added"));
                Cursor(current, XmlNodeType.Element, "e", "", 1);
                string name = new("p:target".ToCharArray()), local = new("target".ToCharArray()), uri = new("urn:p".ToCharArray());
                Assert.Null(current.NameTable.Get(expanded ? local : name));
                Assert.True(expanded ? current.ReadToNextSibling(local, uri) : current.ReadToNextSibling(name));
                Cursor(current, XmlNodeType.Element, "p:target", "", 1);
                Assert.Same(expanded ? local : name, expanded ? current.LocalName : current.Name);
                Assert.Same(current.NameTable.Get(expanded ? local : name), expanded ? current.LocalName : current.Name);
                if (expanded) Assert.Same(current.NameTable.Get(uri), current.NamespaceURI);
                Assert.False(current.ReadToNextSibling("missing", "urn:missing"));
                Assert.NotNull(current.NameTable.Get("missing")); Assert.NotNull(current.NameTable.Get("urn:missing"));
                Cursor(current, XmlNodeType.EndElement, "r", "", 0);
            }
            Assert.Equal(State(native), State(reader));
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void ReadString_stops_at_comments_and_processing_instructions_and_leaves_empty_start(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><v a='attribute'>a<![CDATA[b]]><!--note-->c<?pi value?>d</v><e/></r>";
        using var reader = Public(xml, bytes, edition); using var native = Native(xml);
        {
            var current = reader;
            Assert.Equal("", current.ReadString()); Assert.Equal(CoreXmlReadState.Initial, current.ReadState);
            Assert.True(current.ReadToFollowing("v")); Assert.True(current.MoveToAttribute("a"));
            Assert.Equal("ab", current.ReadString()); Cursor(current, CoreXmlNodeType.Comment, "", "note", 2);
            Assert.Equal("", current.ReadString()); Assert.True(current.Read());
            Assert.Equal("c", current.ReadString()); Cursor(current, CoreXmlNodeType.ProcessingInstruction, "pi", "value", 2);
            Assert.Equal("", current.ReadString()); Assert.True(current.Read());
            Assert.Equal("d", current.ReadString()); Cursor(current, CoreXmlNodeType.EndElement, "v", "", 1);
            current.ReadEndElement(); Assert.Equal("", current.ReadString()); Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
        }
        {
            var current = native;
            Assert.Equal("", current.ReadString()); Assert.Equal(ReadState.Initial, current.ReadState);
            Assert.True(current.ReadToFollowing("v")); Assert.True(current.MoveToAttribute("a"));
            Assert.Equal("ab", current.ReadString()); Cursor(current, XmlNodeType.Comment, "", "note", 2);
            Assert.Equal("", current.ReadString()); Assert.True(current.Read());
            Assert.Equal("c", current.ReadString()); Cursor(current, XmlNodeType.ProcessingInstruction, "pi", "value", 2);
            Assert.Equal("", current.ReadString()); Assert.True(current.Read());
            Assert.Equal("d", current.ReadString()); Cursor(current, XmlNodeType.EndElement, "v", "", 1);
            current.ReadEndElement(); Assert.Equal("", current.ReadString()); Cursor(current, XmlNodeType.Element, "e", "", 1);
        }
        Assert.Equal(State(native), State(reader));
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void ElementString_overloads_keep_distinct_shape_diagnostics_and_recoverable_cursor(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r>a<!--note-->b</r>";
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            Assert.True(reader.Read()); Assert.True(native.Read());
            var error = Assert.Throws<XmlProcessingException>(() => ElementString(reader, overload));
            Assert.Throws<XmlException>(() => ElementString(native, overload));
            Assert.Equal(overload == 0
                ? "Unexpected node type Comment. ReadElementString method can only be called on elements with simple or empty content. Line 1, position 5."
                : "'Comment' is an invalid XmlNodeType. Line 1, position 5.", error.Message);
            Assert.Equal(1, error.LineNumber); Assert.Equal(5, error.LinePosition);
            Assert.Equal("", error.SourceUri); Assert.Null(error.InnerException);
            Cursor(reader, CoreXmlNodeType.Comment, "", "note", 1); Assert.Equal(State(native), State(reader));
            Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
            Assert.True(reader.Read()); Assert.Equal("b", reader.ReadString()); reader.ReadEndElement(); Assert.True(reader.EOF);
        }
        foreach (string xmlValue in new[] { "<r/>", "<r></r>", "<r>value</r>" })
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xmlValue, bytes, edition); using var native = Native(xmlValue);
            string value = ElementString(reader, overload);
            Assert.Equal(xmlValue.Contains("value") ? "value" : "", value);
            Assert.Equal(ElementString(native, overload), value);
            Assert.Equal(State(native), State(reader)); Assert.True(reader.EOF);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Wrong_start_end_and_element_names_are_owned_nonterminal_errors(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r><e/></r>", bytes, edition);
        Assert.True(reader.IsStartElement());
        Assert.Equal("Element 'other' was not found. Line 1, position 1.",
            Assert.Throws<XmlProcessingException>(() => reader.ReadStartElement("other")).Message);
        Assert.Equal("Element 'r' with namespace name 'urn:other' was not found. Line 1, position 1.",
            Assert.Throws<XmlProcessingException>(() => reader.ReadStartElement("r", "urn:other")).Message);
        Assert.Equal("'Element' is an invalid XmlNodeType. Line 1, position 1.",
            Assert.Throws<XmlProcessingException>(() => reader.ReadEndElement()).Message);
        Assert.Throws<XmlProcessingException>(() => reader.ReadElementString("other"));
        Assert.Throws<XmlProcessingException>(() => reader.ReadElementString("r", "urn:other"));
        Cursor(reader, CoreXmlNodeType.Element, "r", "", 0); Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
        reader.ReadStartElement("r"); reader.Skip(); reader.ReadEndElement(); Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public void Event_reader_allows_navigation_but_refuses_composite_values_without_moving(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><v>text</v><e/><last/></r>";
        using var reader = Public(xml, bytes, edition, events: true);
        Assert.True(reader.IsStartElement("r")); reader.ReadStartElement();
        Cursor(reader, CoreXmlNodeType.Element, "v", "", 1);
        foreach (Action operation in new Action[] { () => reader.ReadString(), () => reader.ReadElementString(),
            () => reader.ReadElementString("v"), () => reader.ReadElementString("v", ""),
            () => reader.ReadElementContentAsString(), () => reader.ReadElementContentAsInt(),
            () => reader.ReadElementContentAsObject() })
        {
            var before = State(reader);
            Assert.IsType<NotSupportedException>(Xunit.Record.Exception(operation));
            Assert.Equal(before, State(reader));
        }
        Assert.True(reader.ReadToFollowing("e")); reader.Skip();
        Cursor(reader, CoreXmlNodeType.Element, "last", "", 1);
        reader.ReadStartElement("last"); reader.ReadEndElement(); Assert.True(reader.EOF);
    }

    [Fact]
    public void Captured_ordinary_input_failure_precedes_navigation_shape_errors()
    {
        var failure = new IOException("borrowed input failed");
        using var input = new RecordingReader("<r>text</r>", 1);
        using var reader = new XmlSerializerOptions().CreateReader(input);
        input.BeforeRead = () => throw failure;
        Assert.Same(failure, Assert.Throws<IOException>(() => reader.MoveToContent()));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        foreach (Action operation in new Action[] { () => reader.ReadStartElement("other"), () => reader.ReadEndElement(),
            () => reader.ReadElementString(), () => reader.ReadToFollowing("r"), () => reader.ReadToNextSibling("r") })
            Assert.Same(failure, Xunit.Record.Exception(operation));
        reader.Skip(); Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
    }

    private static CoreXmlReader Public(string xml, bool bytes, Xml10Edition edition, bool events = false)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (bytes)
        {
            var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            return events ? options.CreateEventReader(input) : options.CreateReader(input);
        }
        var text = new StringReader(xml);
        return events ? options.CreateEventReader(text) : options.CreateReader(text);
    }

    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml),
        new XmlReaderSettings { IgnoreWhitespace = false, IgnoreComments = false, IgnoreProcessingInstructions = false, XmlResolver = null });
    private static void Cursor(XmlReader reader, XmlNodeType type, string name, string value, int depth) =>
        Assert.Equal((type, name, value, depth), (reader.NodeType, reader.Name, reader.Value, reader.Depth));
    private static void Cursor(CoreXmlReader reader, CoreXmlNodeType type, string name, string value, int depth) =>
        Assert.Equal((type, name, value, depth), (reader.NodeType, reader.Name, reader.Value, reader.Depth));
    private static (string, string, string, int, string, bool) State(XmlReader reader) =>
        (reader.NodeType.ToString(), reader.Name, reader.Value, reader.Depth, reader.ReadState.ToString(), reader.EOF);
    private static (string, string, string, int, string, bool) State(CoreXmlReader reader) =>
        (reader.NodeType.ToString(), reader.Name, reader.Value, reader.Depth, reader.ReadState.ToString(), reader.EOF);
    private static bool Descendant(XmlReader reader, bool expanded, string name, string local, string uri) =>
        expanded ? reader.ReadToDescendant(local, uri) : reader.ReadToDescendant(name);
    private static bool Descendant(CoreXmlReader reader, bool expanded, string name, string local, string uri) =>
        expanded ? reader.ReadToDescendant(local, uri) : reader.ReadToDescendant(name);
    private static string ElementString(XmlReader reader, int overload) => overload switch
    {
        0 => reader.ReadElementString(), 1 => reader.ReadElementString("r"), _ => reader.ReadElementString("r", "")
    };
    private static string ElementString(CoreXmlReader reader, int overload) => overload switch
    {
        0 => reader.ReadElementString(), 1 => reader.ReadElementString("r"), _ => reader.ReadElementString("r", "")
    };
    private static void Start(XmlReader reader, int overload, string name, string local, string uri)
    {
        if (overload == 0) reader.ReadStartElement();
        else if (overload == 1) reader.ReadStartElement(name);
        else reader.ReadStartElement(local, uri);
    }
    private static void Start(CoreXmlReader reader, int overload, string name, string local, string uri)
    {
        if (overload == 0) reader.ReadStartElement();
        else if (overload == 1) reader.ReadStartElement(name);
        else reader.ReadStartElement(local, uri);
    }
}
