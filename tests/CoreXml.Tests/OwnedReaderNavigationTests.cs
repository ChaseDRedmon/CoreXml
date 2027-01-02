using System.Text;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OwnedReaderNavigationTests
{
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Buffered_character_consumption_keeps_normalized_text_and_following_location(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r>\r\n<e>alpha\r\nbeta 😀</e>\r\n<last/></r>", bytes, edition);
        reader.MoveToContent(); reader.ReadStartElement(); reader.MoveToContent();
        reader.LocalName.ShouldBe("e");
        ((reader.LineNumber, reader.LinePosition)).ShouldBe((2, 1));
        reader.ReadElementContentAsString().ShouldBe("alpha\nbeta 😀");
        reader.MoveToContent();
        reader.LocalName.ShouldBe("last");
        ((reader.LineNumber, reader.LinePosition)).ShouldBe((4, 1));
        reader.ReadStartElement(); reader.ReadEndElement();
        reader.EOF.ShouldBeTrue();
    }
    [TestCase(Xml10Edition.Fourth,4096)]
    [TestCase(Xml10Edition.Fifth,4096)]
    [TestCase(Xml10Edition.Fourth,65536)]
    [TestCase(Xml10Edition.Fifth,65536)]
    public void Buffered_printable_text_keeps_public_values_budget_and_following_location(Xml10Edition edition, int length)
    {
        string prefix = new('a', length), suffix = "2025-01-15T10:30:00Z";
        const string middle = " ordinary ] text > &amp; é😀\r\n";
        string content = prefix + middle + suffix;
        string expected = prefix + " ordinary ] text > & é😀\n" + suffix;
        string xml = "<String>" + content + "</String>";
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxCharactersInDocument = xml.Length };
        CoreXml.XmlSerializer.Deserialize<string>(xml.AsSpan(), options).ShouldBe(expected);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        CoreXml.XmlSerializer.Deserialize<string>(bytes.AsSpan(), options).ShouldBe(expected);
        using var stream = new MemoryStream(bytes, writable: false);
        CoreXml.XmlSerializer.Deserialize<string>(stream, options).ShouldBe(expected);
        stream.CanRead.ShouldBeTrue();
        stream.Position.ShouldBe(stream.Length);
        foreach (bool byteInput in new[] { false, true })
        {
            using var reader = Public("<r><e>" + content + "</e><last/></r>", byteInput, edition);
            reader.MoveToContent(); reader.ReadStartElement(); reader.MoveToContent();
            ((reader.LocalName, reader.LineNumber, reader.LinePosition)).ShouldBe(("e", 1, 4));
            reader.ReadElementContentAsString().ShouldBe(expected);
            reader.MoveToContent();
            ((reader.LocalName, reader.LineNumber, reader.LinePosition)).ShouldBe(("last", 2, suffix.Length + 5));
            reader.ReadStartElement(); reader.ReadEndElement();
            reader.EOF.ShouldBeTrue();
            string spaces = new(' ', 4096);
            using var preserved = Public("<r xml:space='preserve'>" + spaces + "</r>", byteInput, edition);
            preserved.Read().ShouldBeTrue(); preserved.Read().ShouldBeTrue();
            preserved.NodeType.ShouldBe(CoreXmlNodeType.SignificantWhitespace);
            preserved.Value.ShouldBe(spaces);
        }
    }
    [TestCase(false,Xml10Edition.Fourth,false)] [TestCase(true,Xml10Edition.Fourth,false)]
    [TestCase(false,Xml10Edition.Fifth,false)] [TestCase(true,Xml10Edition.Fifth,false)]
    [TestCase(false,Xml10Edition.Fourth,true)] [TestCase(true,Xml10Edition.Fourth,true)]
    [TestCase(false,Xml10Edition.Fifth,true)] [TestCase(true,Xml10Edition.Fifth,true)]
    public async Task Transient_text_and_end_cursor_preserves_snapshots_and_subtree_parent(bool bytes, Xml10Edition edition, bool asynchronous)
    {
        const string xml = "<r xmlns:p='urn:p' a='abc' xml:lang='en'><p:e>first</p:e><p:e>second</p:e></r>";
        using var reader = Public(xml, bytes, edition);
        using var other = Public("<other>stable</other>", bytes, edition);
        async Task<bool> Advance(CoreXmlReader r) => asynchronous ? await r.ReadAsync() : r.Read();
        (await Advance(other)).ShouldBeTrue(); (await Advance(other)).ShouldBeTrue();
        string otherText = other.Value;
        (await Advance(reader)).ShouldBeTrue();
        string attribute = reader.GetAttribute("a")!;
        reader.MoveToAttribute("a").ShouldBeTrue(); reader.ReadAttributeValue().ShouldBeTrue();
        string attributeSnapshot = reader.Value;
        reader.MoveToElement().ShouldBeTrue();
        (await Advance(reader)).ShouldBeTrue();
        string name = reader.Name, ns = reader.NamespaceURI;
        string first, remainder;
        using (var subtree = reader.ReadSubtree())
        {
            (await Advance(subtree)).ShouldBeTrue(); (await Advance(subtree)).ShouldBeTrue();
            subtree.NodeType.ShouldBe(CoreXmlNodeType.Text);
            first = subtree.Value;
            char[] chunk = new char[1];
            (asynchronous ? await subtree.ReadValueChunkAsync(chunk, 0, 1) : subtree.ReadValueChunk(chunk, 0, 1)).ShouldBe(1);
            chunk[0].ShouldBe('f');
            remainder = subtree.Value;
            (await Advance(subtree)).ShouldBeTrue();
            ((subtree.NodeType, subtree.Name, subtree.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "p:e", 0));
            (await Advance(subtree)).ShouldBeFalse(); subtree.EOF.ShouldBeTrue();
            subtree.Close();
        }
        ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth, reader.XmlLang, reader.LineNumber, reader.LinePosition)).ShouldBe((CoreXmlNodeType.EndElement, "p:e", "urn:p", 1, "en", 1, xml.IndexOf("</p:e>", StringComparison.Ordinal) + 1));
        reader.Value.ShouldBe(""); reader.AttributeCount.ShouldBe(0);
        (await Advance(reader)).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        (await Advance(reader)).ShouldBeTrue(); reader.Value.ShouldBe("second"); reader.Name.ShouldBe("");
        (await Advance(reader)).ShouldBeTrue(); ((reader.NodeType, reader.Name)).ShouldBe((CoreXmlNodeType.EndElement, "p:e"));
        (await Advance(reader)).ShouldBeTrue(); ((reader.NodeType, reader.Name, reader.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "r", 0));
        (await Advance(reader)).ShouldBeFalse(); reader.EOF.ShouldBeTrue();
        ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Value, reader.AttributeCount)).ShouldBe((CoreXmlNodeType.None, "", "", "", 0));
        reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        ((reader.NodeType, reader.Name, reader.Value)).ShouldBe((CoreXmlNodeType.None, "", ""));
        ((attribute, attributeSnapshot, name, ns, first, remainder, otherText, other.Value)).ShouldBe(("abc", "abc", "p:e", "urn:p", "first", "irst", "stable", "stable"));

        using var spaces = Public("<r><a> </a><b xml:space='preserve'>  </b><c>x</c></r>", bytes, edition);
        var values = new List<(CoreXmlNodeType Type, string Name, string Value)>();
        while (await Advance(spaces))
            if (spaces.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Text)
                values.Add((spaces.NodeType, spaces.Name, spaces.Value));
        values.ShouldBe(new[] { (CoreXmlNodeType.Whitespace, "", " "), (CoreXmlNodeType.SignificantWhitespace, "", "  "),
            (CoreXmlNodeType.Text, "", "x") });
        spaces.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Empty_node_observations_and_attribute_value_snapshots_remain_independent(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r a='abc'><e>text</e></r>", bytes, edition);
        using var other = Public("<other/>", bytes, edition);
        Empty(reader, CoreXmlReadState.Initial);
        Empty(other, CoreXmlReadState.Initial);
        reader.Read().ShouldBeTrue();
        reader.MoveToAttribute("a").ShouldBeTrue();
        reader.ReadAttributeValue().ShouldBeTrue();
        char[] one = new char[1];
        reader.ReadValueChunk(one, 0, 1).ShouldBe(1);
        one[0].ShouldBe('a');
        reader.Value.ShouldBe("bc");
        reader.MoveToElement().ShouldBeTrue();
        reader.GetAttribute("a").ShouldBe("abc");
        reader.ReadStartElement(); reader.ReadStartElement();
        reader.ReadValueChunk(one, 0, 1).ShouldBe(1);
        one[0].ShouldBe('t');
        reader.Value.ShouldBe("ext");
        reader.Read().ShouldBeTrue();
        reader.ReadEndElement(); reader.ReadEndElement();
        Empty(reader, CoreXmlReadState.EndOfFile);
        reader.Close();
        Empty(reader, CoreXmlReadState.Closed);
        Empty(other, CoreXmlReadState.Initial);
        other.Read().ShouldBeTrue();
        other.LocalName.ShouldBe("other");
        other.AttributeCount.ShouldBe(0);
        other.Read().ShouldBeFalse();
        Empty(other, CoreXmlReadState.EndOfFile);

        static void Empty(CoreXmlReader r, CoreXmlReadState state)
        {
            r.ReadState.ShouldBe(state);
            r.NodeType.ShouldBe(CoreXmlNodeType.None);
            ((r.Name, r.LocalName, r.Prefix, r.NamespaceURI, r.Value, r.AttributeCount)).ShouldBe(("", "", "", "", "", 0));
        }
    }
    [TestCase(false,Xml10Edition.Fourth,12)] [TestCase(true,Xml10Edition.Fourth,12)]
    [TestCase(false,Xml10Edition.Fifth,12)] [TestCase(true,Xml10Edition.Fifth,12)]
    [TestCase(false,Xml10Edition.Fourth,4094)] [TestCase(true,Xml10Edition.Fourth,4094)]
    [TestCase(false,Xml10Edition.Fifth,4094)] [TestCase(true,Xml10Edition.Fifth,4094)]
    public void Buffered_qname_continuations_keep_expanded_names_and_locations(bool bytes, Xml10Edition edition, int length)
    {
        string prefix = (length == 12 ? "p-é" : "π") + new string('x', length);
        const string local = "node-09._é-tail", attributeLocal = "attribute-2._é";
        string name = prefix + ":" + local, attributeName = prefix + ":" + attributeLocal;
        string xml = "<r xmlns:" + prefix + "='urn:p'><" + name + " " + attributeName + "='7'>9</" + name + "><last/></r>";
        using var reader = Public(xml, bytes, edition, maxNameLength: 16_384);
        reader.Read().ShouldBeTrue(); reader.LookupNamespace(prefix).ShouldBe("urn:p");
        reader.Read().ShouldBeTrue();
        ((reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition)).ShouldBe((CoreXmlNodeType.Element, name, local, prefix, "urn:p", 1, xml.IndexOf("<" + name, StringComparison.Ordinal) + 1));
        reader.GetAttribute(attributeLocal, "urn:p").ShouldBe("7");
        reader.MoveToAttribute(attributeLocal, "urn:p").ShouldBeTrue();
        ((reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.LineNumber, reader.LinePosition)).ShouldBe((attributeName, attributeLocal, prefix, "urn:p", "7", 1, xml.IndexOf(" " + attributeName, StringComparison.Ordinal) + 2));
        reader.MoveToElement().ShouldBeTrue();
        reader.Read().ShouldBeTrue(); reader.Value.ShouldBe("9");
        reader.Read().ShouldBeTrue();
        ((reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition)).ShouldBe((CoreXmlNodeType.EndElement, name, local, prefix, "urn:p", 1, xml.IndexOf("</" + name, StringComparison.Ordinal) + 1));
        reader.Read().ShouldBeTrue();
        ((reader.LocalName, reader.LineNumber, reader.LinePosition)).ShouldBe(("last", 1, xml.IndexOf("<last/>", StringComparison.Ordinal) + 1));
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth,12)] [TestCase(true,Xml10Edition.Fourth,12)]
    [TestCase(false,Xml10Edition.Fifth,12)] [TestCase(true,Xml10Edition.Fifth,12)]
    [TestCase(false,Xml10Edition.Fourth,4092)] [TestCase(true,Xml10Edition.Fourth,4092)]
    [TestCase(false,Xml10Edition.Fifth,4092)] [TestCase(true,Xml10Edition.Fifth,4092)]
    [TestCase(false,Xml10Edition.Fourth,8193)] [TestCase(true,Xml10Edition.Fourth,8193)]
    [TestCase(false,Xml10Edition.Fifth,8193)] [TestCase(true,Xml10Edition.Fifth,8193)]
    public void Complete_buffered_unprefixed_names_keep_boundaries_and_fallbacks(bool bytes, Xml10Edition edition, int length)
    {
        // Name starts at index4; length4092 places the delimiter at the ordinary 4096 boundary.
        string name = new('n', length), attribute = "a-09._" + new string('x', Math.Min(length, 32));
        string xml = "<r><" + name + " " + attribute + " \t= '7'>9</" + name + "><tail/><p:node xmlns:p='urn:p' p:a='8'/><é a雪='v'/></r>";
        using var reader = Public(xml, bytes, edition, maxNameLength: 16_384);
        reader.Read().ShouldBeTrue(); reader.LocalName.ShouldBe("r");
        reader.Read().ShouldBeTrue();
        ((reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.LineNumber, reader.LinePosition)).ShouldBe((CoreXmlNodeType.Element, name, name, "", "", 1, 4));
        reader.MoveToAttribute(attribute).ShouldBeTrue();
        ((reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.LineNumber, reader.LinePosition)).ShouldBe((attribute, attribute, "", "", "7", 1, xml.IndexOf(" " + attribute, StringComparison.Ordinal) + 2));
        reader.MoveToElement().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.Value.ShouldBe("9");
        reader.Read().ShouldBeTrue();
        ((reader.NodeType, reader.LocalName, reader.LineNumber, reader.LinePosition)).ShouldBe((CoreXmlNodeType.EndElement, name, 1, xml.IndexOf("</" + name, StringComparison.Ordinal) + 1));
        reader.Read().ShouldBeTrue(); reader.LocalName.ShouldBe("tail"); reader.IsEmptyElement.ShouldBeTrue();
        reader.Read().ShouldBeTrue(); ((reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.GetAttribute("a", "urn:p"))).ShouldBe(("p:node", "node", "p", "urn:p", "8"));
        reader.Read().ShouldBeTrue(); ((reader.LocalName, reader.GetAttribute("a雪"))).ShouldBe(("é", "v"));
        reader.Read().ShouldBeTrue(); ((reader.NodeType, reader.LocalName)).ShouldBe((CoreXmlNodeType.EndElement, "r"));
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Short_and_long_names_and_values_keep_independent_strings(bool bytes, Xml10Edition edition)
    {
        string longName = new('n', 2048), longText = new('x', 4096);
        using var reader = Public($"<r><first>alpha &amp; é</first><{longName}>{longText}</{longName}><last>omega</last></r>", bytes, edition);
        reader.MoveToContent(); reader.ReadStartElement();
        string firstName = reader.LocalName;
        string first = reader.ReadElementContentAsString();
        string largeName = reader.LocalName;
        string large = reader.ReadElementContentAsString();
        reader.LocalName.ShouldBe("last");
        reader.ReadElementContentAsString().ShouldBe("omega");
        firstName.ShouldBe("first");
        first.ShouldBe("alpha & é");
        largeName.ShouldBe(longName);
        large.ShouldBe(longText);
        reader.ReadEndElement();
        reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Attribute_free_nodes_do_not_share_mutable_attribute_values(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r a='abc'><empty/><with a='XYZ'>text</with><tail/></r>", bytes, edition);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        reader.AttributeCount.ShouldBe(1);
        reader.MoveToAttribute("a").ShouldBeTrue();
        char[] one = new char[1];
        reader.ReadValueChunk(one, 0, one.Length).ShouldBe(1);
        one[0].ShouldBe('a');
        reader.Value.ShouldBe("bc");
        reader.MoveToElement().ShouldBeTrue();
        reader.ReadStartElement();
        reader.LocalName.ShouldBe("empty");
        reader.AttributeCount.ShouldBe(0);
        reader.GetAttribute("a").ShouldBeNull();
        reader.MoveToFirstAttribute().ShouldBeFalse();
        reader.ReadStartElement();
        reader.LocalName.ShouldBe("with");
        reader.AttributeCount.ShouldBe(1);
        reader.GetAttribute("a").ShouldBe("XYZ");
        reader.ReadStartElement();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        reader.Value.ShouldBe("text");
        reader.AttributeCount.ShouldBe(0);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.AttributeCount.ShouldBe(0);
        reader.ReadEndElement();
        reader.LocalName.ShouldBe("tail");
        reader.AttributeCount.ShouldBe(0);
        reader.ReadStartElement();
        reader.AttributeCount.ShouldBe(0);
        reader.ReadEndElement();
        reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Content_start_end_and_start_queries_match_native_and_literal_cursors(bool bytes, Xml10Edition edition)
    {
        const string xml = " <!--before--><?pi value?><r xmlns:p='urn:p' a='v'><p:c>text</p:c><e/></r> ";
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xml, bytes, edition);
            using var native = Native(xml);
            {
                var current = reader;
                current.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                Cursor(current, CoreXmlNodeType.Element, "r", "", 0);
                current.MoveToAttribute("a").ShouldBeTrue();
                current.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                current.IsStartElement().ShouldBeTrue(); current.IsStartElement("r").ShouldBeTrue();
                current.IsStartElement("r", "").ShouldBeTrue(); current.IsStartElement("other").ShouldBeFalse();
                current.IsStartElement("r", "urn:other").ShouldBeFalse();
                Start(current, overload, "r", "r", "");
                Cursor(current, CoreXmlNodeType.Element, "p:c", "", 1);
                current.IsStartElement("c", "urn:p").ShouldBeTrue();
                Start(current, overload, "p:c", "c", "urn:p");
                Cursor(current, CoreXmlNodeType.Text, "", "text", 2);
                current.ReadString().ShouldBe("text");
                Cursor(current, CoreXmlNodeType.EndElement, "p:c", "", 1);
                current.IsStartElement().ShouldBeFalse(); current.ReadEndElement();
                Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
                current.ReadStartElement(); Cursor(current, CoreXmlNodeType.EndElement, "r", "", 0);
                current.ReadEndElement(); current.MoveToContent().ShouldBe(CoreXmlNodeType.None);
                current.EOF.ShouldBeTrue(); current.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
            {
                var current = native;
                current.MoveToContent().ShouldBe(XmlNodeType.Element);
                Cursor(current, XmlNodeType.Element, "r", "", 0);
                current.MoveToAttribute("a").ShouldBeTrue();
                current.MoveToContent().ShouldBe(XmlNodeType.Element);
                current.IsStartElement().ShouldBeTrue(); current.IsStartElement("r").ShouldBeTrue();
                current.IsStartElement("r", "").ShouldBeTrue(); current.IsStartElement("other").ShouldBeFalse();
                current.IsStartElement("r", "urn:other").ShouldBeFalse();
                Start(current, overload, "r", "r", "");
                Cursor(current, XmlNodeType.Element, "p:c", "", 1);
                current.IsStartElement("c", "urn:p").ShouldBeTrue();
                Start(current, overload, "p:c", "c", "urn:p");
                Cursor(current, XmlNodeType.Text, "", "text", 2);
                current.ReadString().ShouldBe("text");
                Cursor(current, XmlNodeType.EndElement, "p:c", "", 1);
                current.IsStartElement().ShouldBeFalse(); current.ReadEndElement();
                Cursor(current, XmlNodeType.Element, "e", "", 1);
                current.ReadStartElement(); Cursor(current, XmlNodeType.EndElement, "r", "", 0);
                current.ReadEndElement(); current.MoveToContent().ShouldBe(XmlNodeType.None);
                current.EOF.ShouldBeTrue(); current.ReadState.ShouldBe(ReadState.EndOfFile);
            }
            State(reader).ShouldBe(State(native));
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Skip_root_child_empty_and_attribute_preserves_native_boundaries(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><c a='v'><deep/></c><e/><last/></r>";
        foreach (string position in new[] { "root", "child", "empty", "attribute" })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                current.Skip(); current.ReadState.ShouldBe(CoreXmlReadState.Initial);
                current.Read().ShouldBeTrue();
                if (!string.Equals(position, "root", StringComparison.Ordinal)) current.Read().ShouldBeTrue();
                if (string.Equals(position, "empty", StringComparison.Ordinal)) { current.Skip(); Cursor(current, CoreXmlNodeType.Element, "e", "", 1); }
                if (string.Equals(position, "attribute", StringComparison.Ordinal)) current.MoveToAttribute("a").ShouldBeTrue();
                current.Skip();
                if (string.Equals(position, "root", StringComparison.Ordinal)) { current.EOF.ShouldBeTrue(); current.ReadState.ShouldBe(CoreXmlReadState.EndOfFile); }
                else Cursor(current, CoreXmlNodeType.Element, string.Equals(position, "empty", StringComparison.Ordinal) ? "last" : "e", "", 1);
            }
            {
                var current = native;
                current.Skip(); current.ReadState.ShouldBe(ReadState.Initial);
                current.Read().ShouldBeTrue();
                if (!string.Equals(position, "root", StringComparison.Ordinal)) current.Read().ShouldBeTrue();
                if (string.Equals(position, "empty", StringComparison.Ordinal)) { current.Skip(); Cursor(current, XmlNodeType.Element, "e", "", 1); }
                if (string.Equals(position, "attribute", StringComparison.Ordinal)) current.MoveToAttribute("a").ShouldBeTrue();
                current.Skip();
                if (string.Equals(position, "root", StringComparison.Ordinal)) { current.EOF.ShouldBeTrue(); current.ReadState.ShouldBe(ReadState.EndOfFile); }
                else Cursor(current, XmlNodeType.Element, string.Equals(position, "empty", StringComparison.Ordinal) ? "last" : "e", "", 1);
            }
            State(reader).ShouldBe(State(native));
            reader.Close(); reader.Skip(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Following_and_descendant_search_use_initial_depth_and_owned_atoms(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r xmlns:p='urn:p'><box><p:target/></box><p:target/></r>";
        foreach (bool expanded in new[] { false, true })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                current.ReadToDescendant("r").ShouldBeTrue(); Cursor(current, CoreXmlNodeType.Element, "r", "", 0);
                Descendant(current, expanded, "p:target", "target", "urn:p").ShouldBeTrue();
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 2);
                current.Name.ShouldBeSameAs(current.NameTable.Get("p:target"));
                current.LocalName.ShouldBeSameAs(current.NameTable.Get("target"));
                current.NamespaceURI.ShouldBeSameAs(current.NameTable.Get("urn:p"));
                (expanded ? current.ReadToFollowing("target", "urn:p") : current.ReadToFollowing("p:target")).ShouldBeTrue();
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 1);
                current.ReadToFollowing("absent").ShouldBeFalse(); current.EOF.ShouldBeTrue();
                current.NameTable.Get("absent").ShouldNotBeNull();
            }
            {
                var current = native;
                current.ReadToDescendant("r").ShouldBeTrue(); Cursor(current, XmlNodeType.Element, "r", "", 0);
                Descendant(current, expanded, "p:target", "target", "urn:p").ShouldBeTrue();
                Cursor(current, XmlNodeType.Element, "p:target", "", 2);
                current.Name.ShouldBeSameAs(current.NameTable.Get("p:target"));
                current.LocalName.ShouldBeSameAs(current.NameTable.Get("target"));
                current.NamespaceURI.ShouldBeSameAs(current.NameTable.Get("urn:p"));
                (expanded ? current.ReadToFollowing("target", "urn:p") : current.ReadToFollowing("p:target")).ShouldBeTrue();
                Cursor(current, XmlNodeType.Element, "p:target", "", 1);
                current.ReadToFollowing("absent").ShouldBeFalse(); current.EOF.ShouldBeTrue();
                current.NameTable.Get("absent").ShouldNotBeNull();
            }
            State(reader).ShouldBe(State(native));
        }
        using var initial = Public(xml, bytes, edition);
        initial.ReadToDescendant("r", "").ShouldBeTrue(); Cursor(initial, CoreXmlNodeType.Element, "r", "", 0);
        initial.ReadToDescendant("missing").ShouldBeFalse(); Cursor(initial, CoreXmlNodeType.EndElement, "r", "", 0);
        initial.ReadToDescendant("not-added", "urn:not-added").ShouldBeFalse();
        initial.NameTable.Get("not-added").ShouldBeNull(); initial.NameTable.Get("urn:not-added").ShouldBeNull();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Empty_descendant_does_not_atomize_but_sibling_search_does_and_skips_nested_matches(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r xmlns:p='urn:p'><e/><box><p:target/></box><p:target/><tail/></r>";
        foreach (bool expanded in new[] { false, true })
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            {
                var current = reader;
                current.ReadToFollowing("e").ShouldBeTrue();
                var before = State(current);
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToFollowing("uninterned", null!));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToDescendant("uninterned", null!));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToNextSibling("uninterned", null!));
                current.NameTable.Get("uninterned").ShouldBeNull(); State(current).ShouldBe(before);
                Descendant(current, expanded, "not-added", "not-added", "urn:not-added").ShouldBeFalse();
                current.NameTable.Get("not-added").ShouldBeNull(); current.NameTable.Get("urn:not-added").ShouldBeNull();
                Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
                string name = new("p:target".ToCharArray()), local = new("target".ToCharArray()), uri = new("urn:p".ToCharArray());
                current.NameTable.Get(expanded ? local : name).ShouldBeNull();
                (expanded ? current.ReadToNextSibling(local, uri) : current.ReadToNextSibling(name)).ShouldBeTrue();
                Cursor(current, CoreXmlNodeType.Element, "p:target", "", 1);
                (expanded ? current.LocalName : current.Name).ShouldBeSameAs(expanded ? local : name);
                (expanded ? current.LocalName : current.Name).ShouldBeSameAs(current.NameTable.Get(expanded ? local : name));
                if (expanded) current.NamespaceURI.ShouldBeSameAs(current.NameTable.Get(uri));
                current.ReadToNextSibling("missing", "urn:missing").ShouldBeFalse();
                current.NameTable.Get("missing").ShouldNotBeNull(); current.NameTable.Get("urn:missing").ShouldNotBeNull();
                Cursor(current, CoreXmlNodeType.EndElement, "r", "", 0);
            }
            {
                var current = native;
                current.ReadToFollowing("e").ShouldBeTrue();
                var before = State(current);
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToFollowing("uninterned", null!));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToDescendant("uninterned", null!));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => current.ReadToNextSibling("uninterned", null!));
                current.NameTable.Get("uninterned").ShouldBeNull(); State(current).ShouldBe(before);
                Descendant(current, expanded, "not-added", "not-added", "urn:not-added").ShouldBeFalse();
                current.NameTable.Get("not-added").ShouldBeNull(); current.NameTable.Get("urn:not-added").ShouldBeNull();
                Cursor(current, XmlNodeType.Element, "e", "", 1);
                string name = new("p:target".ToCharArray()), local = new("target".ToCharArray()), uri = new("urn:p".ToCharArray());
                current.NameTable.Get(expanded ? local : name).ShouldBeNull();
                (expanded ? current.ReadToNextSibling(local, uri) : current.ReadToNextSibling(name)).ShouldBeTrue();
                Cursor(current, XmlNodeType.Element, "p:target", "", 1);
                (expanded ? current.LocalName : current.Name).ShouldBeSameAs(expanded ? local : name);
                (expanded ? current.LocalName : current.Name).ShouldBeSameAs(current.NameTable.Get(expanded ? local : name));
                if (expanded) current.NamespaceURI.ShouldBeSameAs(current.NameTable.Get(uri));
                current.ReadToNextSibling("missing", "urn:missing").ShouldBeFalse();
                current.NameTable.Get("missing").ShouldNotBeNull(); current.NameTable.Get("urn:missing").ShouldNotBeNull();
                Cursor(current, XmlNodeType.EndElement, "r", "", 0);
            }
            State(reader).ShouldBe(State(native));
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void ReadString_stops_at_comments_and_processing_instructions_and_leaves_empty_start(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><v a='attribute'>a<![CDATA[b]]><!--note-->c<?pi value?>d</v><e/></r>";
        using var reader = Public(xml, bytes, edition); using var native = Native(xml);
        {
            var current = reader;
            current.ReadString().ShouldBe(""); current.ReadState.ShouldBe(CoreXmlReadState.Initial);
            current.ReadToFollowing("v").ShouldBeTrue(); current.MoveToAttribute("a").ShouldBeTrue();
            current.ReadString().ShouldBe("ab"); Cursor(current, CoreXmlNodeType.Comment, "", "note", 2);
            current.ReadString().ShouldBe(""); current.Read().ShouldBeTrue();
            current.ReadString().ShouldBe("c"); Cursor(current, CoreXmlNodeType.ProcessingInstruction, "pi", "value", 2);
            current.ReadString().ShouldBe(""); current.Read().ShouldBeTrue();
            current.ReadString().ShouldBe("d"); Cursor(current, CoreXmlNodeType.EndElement, "v", "", 1);
            current.ReadEndElement(); current.ReadString().ShouldBe(""); Cursor(current, CoreXmlNodeType.Element, "e", "", 1);
        }
        {
            var current = native;
            current.ReadString().ShouldBe(""); current.ReadState.ShouldBe(ReadState.Initial);
            current.ReadToFollowing("v").ShouldBeTrue(); current.MoveToAttribute("a").ShouldBeTrue();
            current.ReadString().ShouldBe("ab"); Cursor(current, XmlNodeType.Comment, "", "note", 2);
            current.ReadString().ShouldBe(""); current.Read().ShouldBeTrue();
            current.ReadString().ShouldBe("c"); Cursor(current, XmlNodeType.ProcessingInstruction, "pi", "value", 2);
            current.ReadString().ShouldBe(""); current.Read().ShouldBeTrue();
            current.ReadString().ShouldBe("d"); Cursor(current, XmlNodeType.EndElement, "v", "", 1);
            current.ReadEndElement(); current.ReadString().ShouldBe(""); Cursor(current, XmlNodeType.Element, "e", "", 1);
        }
        State(reader).ShouldBe(State(native));
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void ElementString_overloads_keep_distinct_shape_diagnostics_and_recoverable_cursor(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r>a<!--note-->b</r>";
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xml, bytes, edition); using var native = Native(xml);
            reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ElementString(reader, overload));
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => ElementString(native, overload));
            error.Message.ShouldBe(overload == 0
                ? "Unexpected node type Comment. ReadElementString method can only be called on elements with simple or empty content. Line 1, position 5."
                : "'Comment' is an invalid XmlNodeType. Line 1, position 5.");
            error.LineNumber.ShouldBe(1); error.LinePosition.ShouldBe(5);
            error.SourceUri.ShouldBe(""); error.InnerException.ShouldBeNull();
            Cursor(reader, CoreXmlNodeType.Comment, "", "note", 1); State(reader).ShouldBe(State(native));
            reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
            reader.Read().ShouldBeTrue(); reader.ReadString().ShouldBe("b"); reader.ReadEndElement(); reader.EOF.ShouldBeTrue();
        }
        foreach (string xmlValue in new[] { "<r/>", "<r></r>", "<r>value</r>" })
        for (int overload = 0; overload < 3; overload++)
        {
            using var reader = Public(xmlValue, bytes, edition); using var native = Native(xmlValue);
            string value = ElementString(reader, overload);
            value.ShouldBe(xmlValue.Contains("value") ? "value" : "");
            value.ShouldBe(ElementString(native, overload));
            State(reader).ShouldBe(State(native)); reader.EOF.ShouldBeTrue();
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Wrong_start_end_and_element_names_are_owned_nonterminal_errors(bool bytes, Xml10Edition edition)
    {
        using var reader = Public("<r><e/></r>", bytes, edition);
        reader.IsStartElement().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadStartElement("other")).Message.ShouldBe("Element 'other' was not found. Line 1, position 1.");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadStartElement("r", "urn:other")).Message.ShouldBe("Element 'r' with namespace name 'urn:other' was not found. Line 1, position 1.");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadEndElement()).Message.ShouldBe("'Element' is an invalid XmlNodeType. Line 1, position 1.");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementString("other"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementString("r", "urn:other"));
        Cursor(reader, CoreXmlNodeType.Element, "r", "", 0); reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        reader.ReadStartElement("r"); reader.Skip(); reader.ReadEndElement(); reader.EOF.ShouldBeTrue();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public void Event_reader_allows_navigation_but_refuses_composite_values_without_moving(bool bytes, Xml10Edition edition)
    {
        const string xml = "<r><v>text</v><e/><last/></r>";
        using var reader = Public(xml, bytes, edition, events: true);
        reader.IsStartElement("r").ShouldBeTrue(); reader.ReadStartElement();
        Cursor(reader, CoreXmlNodeType.Element, "v", "", 1);
        foreach (Action operation in new Action[] { () => reader.ReadString(), () => reader.ReadElementString(),
            () => reader.ReadElementString("v"), () => reader.ReadElementString("v", ""),
            () => reader.ReadElementContentAsString(), () => reader.ReadElementContentAsInt(),
            () => reader.ReadElementContentAsObject() })
        {
            var before = State(reader);
            TestRecord.Exception(operation).ShouldBeOfType<NotSupportedException>();
            State(reader).ShouldBe(before);
        }
        reader.ReadToFollowing("e").ShouldBeTrue(); reader.Skip();
        Cursor(reader, CoreXmlNodeType.Element, "last", "", 1);
        reader.ReadStartElement("last"); reader.ReadEndElement(); reader.EOF.ShouldBeTrue();
    }

    [Test]
    public void Captured_ordinary_input_failure_precedes_navigation_shape_errors()
    {
        var failure = new IOException("borrowed input failed");
        using var input = new RecordingReader("<r>text</r>", 1);
        using var reader = new XmlSerializerOptions().CreateReader(input);
        input.BeforeRead = () => throw failure;
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.MoveToContent()).ShouldBeSameAs(failure);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        foreach (Action operation in new Action[] { () => reader.ReadStartElement("other"), () => reader.ReadEndElement(),
            () => reader.ReadElementString(), () => reader.ReadToFollowing("r"), () => reader.ReadToNextSibling("r") })
            TestRecord.Exception(operation).ShouldBeSameAs(failure);
        reader.Skip(); reader.ReadState.ShouldBe(CoreXmlReadState.Error);
    }

    private static CoreXmlReader Public(string xml, bool bytes, Xml10Edition edition, bool events = false, int? maxNameLength = null)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (maxNameLength.HasValue) options.MaxNameLength = maxNameLength.Value;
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
        ((reader.NodeType, reader.Name, reader.Value, reader.Depth)).ShouldBe((type, name, value, depth));
    private static void Cursor(CoreXmlReader reader, CoreXmlNodeType type, string name, string value, int depth) =>
        ((reader.NodeType, reader.Name, reader.Value, reader.Depth)).ShouldBe((type, name, value, depth));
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
