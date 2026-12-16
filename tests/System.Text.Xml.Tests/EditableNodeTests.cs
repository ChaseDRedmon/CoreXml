using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Nodes;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class EditableNodeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Mapped_subtrees_are_editable_after_the_input_is_released(bool generated, bool pipe)
    {
        const string input = """
            <R xmlns:p="urn:outer" xmlns:t="urn:type"><n class="v">before<p:b ref="t:Code">old</p:b> after</n><next>42</next></R>
            """;
        var options = new XmlSerializerOptions { DefaultBufferSize = 256, WriteIndented = true };
        var context = generated ? new OrderedContext(options) : null;
        OrderedBox box = await Read(input, options, context, pipe);
        XmlElementNode node = box.Node!;
        Assert.Equal("v", Assert.Single(node.Attributes).Value);
        Assert.Equal("before", Assert.IsType<XmlTextNode>(node.ChildNodes[0]).Value);
        var bold = Assert.IsType<XmlElementNode>(node.ChildNodes[1]);
        Assert.Equal(("p", "b", "urn:outer"), (bold.Prefix, bold.LocalName, bold.NamespaceUri));
        Assert.Equal(" after", Assert.IsType<XmlTextNode>(node.ChildNodes[2]).Value);

        // Prime the replay cache on the outer element; the nested mutation must invalidate it.
        Assert.Equal("beforeold after", (await Write(box, options, context, pipe)).Element("n")!.Value);
        Assert.True(bold.RemoveChild(Assert.Single(bold.ChildNodes)));
        const string revised = "two & <three> 💊";
        bold.AppendChild(new XmlTextNode(revised));
        bold.SetAttribute(new XmlAttributeNode("id", "a\"&\tb", "urn:v", "v"));
        XElement copy = await Write(box, options, context, pipe);
        Assert.Equal("42", copy.Element("next")!.Value);
        XElement n = copy.Element("n")!;
        XElement changed = n.Element(XName.Get("b", "urn:outer"))!;
        Assert.Equal("before" + revised + " after", n.Value);
        Assert.Equal("a\"&\tb", changed.Attribute(XName.Get("id", "urn:v"))!.Value);
        Assert.Equal("t:Code", changed.Attribute("ref")!.Value);
        Assert.Equal("urn:type", changed.GetNamespaceOfPrefix("t")!.NamespaceName);
        Assert.Equal("urn:type", Render(bold).GetNamespaceOfPrefix("t")!.NamespaceName);
        Assert.True(node.RemoveChild(bold));
        Assert.False(node.RemoveChild(bold));
        Assert.Equal("before after", (await Write(box, options, context, pipe)).Element("n")!.Value);

        var other = new XmlElementNode("n");
        other.SetAttribute(new XmlAttributeNode("code", "outer", "urn:different", "t"));
        other.AppendChild(bold);
        box.Node = other;
        XElement moved = (await Write(box, options, context, pipe)).Element("n")!;
        Assert.Equal("urn:different", moved.GetNamespaceOfPrefix("t")!.NamespaceName);
        Assert.Equal("urn:type", moved.Elements().Single().GetNamespaceOfPrefix("t")!.NamespaceName);
        var reread = await Read(moved.Parent!.ToString(SaveOptions.DisableFormatting), options, context, pipe);
        var inner = Assert.IsType<XmlElementNode>(Assert.Single(reread.Node!.ChildNodes));
        Assert.Equal(revised, Assert.IsType<XmlTextNode>(Assert.Single(inner.ChildNodes)).Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Attached_member_replays_the_current_scope_once_per_write(bool generated, bool pipe)
    {
        var options = new XmlSerializerOptions();
        var context = generated ? new OrderedContext(options) : null;
        var ancestor = new XmlElementNode("owner");
        var child = new XmlElementNode("n");
        child.AppendChild(new XmlTextNode("t:label"));
        ancestor.AppendChild(child);
        var box = new OrderedBox { Node = child };
        XElement first = (await Write(box, options, context, pipe)).Element("n")!;
        Assert.Null(first.GetNamespaceOfPrefix("t"));
        ancestor.SetAttribute(new XmlAttributeNode("id", "1", "urn:type", "t"));
        XElement current = (await Write(box, options, context, pipe)).Element("n")!;
        Assert.Equal("urn:type", current.GetNamespaceOfPrefix("t")!.NamespaceName);
        Assert.Equal("t:label", current.Value);
        Assert.True(ancestor.RemoveChild(child));
        ancestor.SetAttribute(new XmlAttributeNode("other", "2", "urn:after", "v"));
        XElement detached = (await Write(box, options, context, pipe)).Element("n")!;
        Assert.Equal("urn:type", detached.GetNamespaceOfPrefix("t")!.NamespaceName);
        Assert.Null(detached.GetNamespaceOfPrefix("v"));
    }

    [Fact]
    public void A_constructed_tree_preserves_mixed_content_and_default_namespace_resets()
    {
        var element = new XmlElementNode("section", "urn:section");
        var children = element.ChildNodes;
        var attrs = element.Attributes;
        element.AppendChild(new XmlTextNode("end"));
        element.InsertChild(0, new XmlTextNode("start"));
        var child = new XmlElementNode("content");
        child.AppendChild(new XmlTextNode("middle"));
        element.InsertChild(1, child);
        Assert.Equal(3, children.Count);
        element.SetAttribute(new XmlAttributeNode("id", "1"));
        element.SetAttribute(new XmlAttributeNode("id", "2", "urn:ids", "p"));
        element.SetAttribute(new XmlAttributeNode("id", "3", "urn:ids", "other"));
        Assert.Equal(2, attrs.Count);
        Assert.Throws<ArgumentException>(() => element.SetAttribute(new XmlAttributeNode("other", "x", "urn:other", "p")));
        XElement result = Render(element);
        Assert.Equal(XName.Get("section", "urn:section"), result.Name);
        Assert.Equal("startmiddleend", result.Value);
        Assert.Equal("middle", result.Element("content")!.Value);
        Assert.Equal("1", result.Attribute("id")!.Value);
        Assert.Equal("3", result.Attribute(XName.Get("id", "urn:ids"))!.Value);
        Assert.True(element.RemoveAttribute("id", "urn:ids"));
        Assert.False(element.RemoveAttribute("id", "urn:ids"));
        Assert.Null(Render(element).Attribute(XName.Get("id", "urn:ids")));
        Assert.Single(attrs);
    }

    [Fact]
    public void Invalid_mutations_do_not_change_ownership_or_expose_writable_lists()
    {
        var parent = new XmlElementNode("p");
        var child = new XmlElementNode("b");
        var next = new XmlElementNode("next");
        Assert.Throws<ArgumentOutOfRangeException>(() => parent.InsertChild(1, child));
        parent.AppendChild(child);
        Assert.Throws<InvalidOperationException>(() => child.AppendChild(parent));
        Assert.Throws<InvalidOperationException>(() => next.AppendChild(child));
        Assert.Throws<InvalidOperationException>(() => parent.AppendChild(parent));
        Assert.False(typeof(XmlNode).IsAssignableFrom(typeof(XmlAttributeNode)));
        Assert.Throws<ArgumentNullException>(() => child.AppendChild(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<XmlNode>)parent.ChildNodes).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<XmlAttributeNode>)parent.Attributes).Add(new XmlAttributeNode("id", "1")));
        Assert.Same(child, Assert.Single(parent.ChildNodes));
        Assert.Empty(child.ChildNodes);
        Assert.Empty(next.ChildNodes);
        Assert.Empty(parent.Attributes);
    }

    [Fact]
    public void Invalid_names_bindings_and_characters_fail_before_writing()
    {
        Assert.Throws<ArgumentException>(() => new XmlElementNode("p:x"));
        Assert.Throws<ArgumentException>(() => new XmlElementNode("x", "", "p"));
        Assert.Throws<ArgumentException>(() => new XmlElementNode("x", "urn:x", "xmlns"));
        Assert.Throws<ArgumentException>(() => new XmlAttributeNode("xmlns", "urn:x"));
        Assert.Throws<ArgumentException>(() => new XmlAttributeNode("lang", "en", "urn:wrong", "xml"));
        Assert.Throws<ArgumentException>(() => new XmlAttributeNode("id", "42", "urn:id"));
        Assert.Throws<ArgumentException>(() => new XmlAttributeNode("id", "\0"));
        Assert.Throws<ArgumentException>(() => new XmlTextNode("\uD800"));
        Assert.Throws<ArgumentNullException>(() => new XmlTextNode(null!));
        var node = new XmlElementNode("b");
        node.SetAttribute(new XmlAttributeNode("lang", "en", XNamespace.Xml.NamespaceName, "xml"));
        Assert.Equal("en", Render(node).Attribute(XNamespace.Xml + "lang")!.Value);
    }

    [Fact]
    public void Cached_edits_still_obey_writer_edition_and_depth()
    {
        var node = new XmlElementNode("n");
        node.AppendChild(new XmlElementNode("\u037F"));
        var box = new OrderedBox { Node = node };
        var fifth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth, MaxDepth = 3 };
        Assert.Contains("<\u037F", XmlSerializer.Serialize(box, fifth), StringComparison.Ordinal);
        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(box, fourth));
        var limited = new XmlSerializerOptions { MaxDepth = 2 };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(box, limited));
        node.AppendChild(new XmlTextNode("more"));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(box, limited));
        Assert.Contains("more", XmlSerializer.Serialize(box, fifth), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Multi_block_captures_keep_local_bindings_and_chunk_large_text()
    {
        string children = string.Concat(Enumerable.Repeat("""<a xmlns:z="urn:inner" t="z:token"/>""", 260));
        var options = new XmlSerializerOptions { DefaultBufferSize = 256 };
        var box = await Read($"<R xmlns:z=\"urn:outer\"><n>{children}</n><next>7</next></R>", options, null, true);
        var node = box.Node!;
        Assert.Equal(260, node.ChildNodes.Count);
        var last = Assert.IsType<XmlElementNode>(node.ChildNodes[^1]);
        string text = new string('x', 8191) + "💊" + new string('y', 80000);
        last.AppendChild(new XmlTextNode(text));
        XElement copy = await Write(box, options, null, true);
        XElement n = copy.Element("n")!;
        Assert.Equal(260, n.Elements().Count());
        Assert.Equal("urn:outer", n.GetNamespaceOfPrefix("z")!.NamespaceName);
        Assert.Equal("urn:inner", n.Elements().Last().GetNamespaceOfPrefix("z")!.NamespaceName);
        Assert.Equal(text, n.Elements().Last().Value);
    }

    [Fact]
    public void Prefixed_elements_do_not_emit_spurious_empty_xmlns_and_child_attributes_can_shadow_ancestor_prefixes()
    {
        var prefixed = new XmlElementNode("item", "urn:one", "p");
        string rendered = prefixed.ToXmlString();
        Assert.DoesNotContain("xmlns=\"\"", rendered, StringComparison.Ordinal);
        Assert.Contains("xmlns:p=\"urn:one\"", rendered, StringComparison.Ordinal);

        // Child attribute shadowing an ancestor prefix bound to another URI is valid XML Namespaces 1.0.
        var outer = new XmlElementNode("outer");
        outer.SetAttribute(new XmlAttributeNode("a", "1", "urn:one", "p"));
        var inner = new XmlElementNode("inner");
        outer.AppendChild(inner);
        inner.SetAttribute(new XmlAttributeNode("b", "2", "urn:two", "p"));
        XElement parsed = XElement.Parse(outer.ToXmlString(), LoadOptions.PreserveWhitespace);
        Assert.Equal("1", parsed.Attribute(XName.Get("a", "urn:one"))!.Value);
        XElement childEl = Assert.Single(parsed.Elements());
        Assert.Equal("2", childEl.Attribute(XName.Get("b", "urn:two"))!.Value);
        Assert.Equal("urn:two", childEl.GetNamespaceOfPrefix("p")!.NamespaceName);

        // Same-element conflict (sibling attribute inheriting prefix from ancestor) must still throw.
        var captured = XmlElementNode.Parse("<outer xmlns:p='urn:one'><inner p:a='1'/></outer>");
        var capturedInner = Assert.Single(captured.Elements());
        Assert.Throws<ArgumentException>(() => capturedInner.SetAttribute(new XmlAttributeNode("b", "2", "urn:two", "p")));

        // Same-element conflict against element's own prefix must throw.
        Assert.Throws<ArgumentException>(() => prefixed.SetAttribute(new XmlAttributeNode("x", "1", "urn:other", "p")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Lexical_nodes_survive_capture_editing_and_replay(bool generated, bool pipe)
    {
        const string input = "<R><n>a<![CDATA[<b>&]]><!--note--><?pi data?>z</n><next>3</next></R>";
        var options = new XmlSerializerOptions { DefaultBufferSize = 128 };
        var context = generated ? new OrderedContext(options) : null;
        OrderedBox box = await Read(input, options, context, pipe);
        XmlElementNode n = box.Node!;
        Assert.Equal(5, n.ChildNodes.Count);
        Assert.Equal("a", Assert.IsType<XmlTextNode>(n.ChildNodes[0]).Value);
        Assert.Equal("<b>&", Assert.IsType<XmlCDataNode>(n.ChildNodes[1]).Value);
        Assert.Equal("note", Assert.IsType<XmlCommentNode>(n.ChildNodes[2]).Value);
        var pi = Assert.IsType<XmlProcessingInstructionNode>(n.ChildNodes[3]);
        Assert.Equal("pi", pi.Target);
        Assert.Equal("data", pi.Data);
        Assert.Equal("z", Assert.IsType<XmlTextNode>(n.ChildNodes[4]).Value);
        Assert.Equal("a<b>&z", n.GetInnerText());

        // Round-trip through serializer preserves all lexical nodes.
        XElement copy = await Write(box, options, context, pipe);
        XElement outN = copy.Element("n")!;
        Assert.Equal("<b>&", Assert.Single(outN.Nodes().OfType<XCData>()).Value);
        Assert.Equal("note", Assert.Single(outN.Nodes().OfType<XComment>()).Value);
        XProcessingInstruction outPi = Assert.Single(outN.Nodes().OfType<XProcessingInstruction>());
        Assert.Equal("pi", outPi.Target);
        Assert.Equal("data", outPi.Data);

        // Round-trip through Utf8XmlWriter also preserves all lexical nodes.
        var sink = new ArrayBufferWriter<byte>();
        var u8Writer = new Utf8XmlWriter(sink, maxDepth: 64, maxNameLength: 1024, maxAttributes: 64, maxDocumentBytes: 1024 * 1024, namespaceMode: true, lexicalMode: true);
        n.WriteTo(u8Writer);
        u8Writer.Complete();
        XElement fromU8 = XElement.Parse(Encoding.UTF8.GetString(sink.WrittenSpan), LoadOptions.PreserveWhitespace);
        Assert.Equal("<b>&", Assert.Single(fromU8.Nodes().OfType<XCData>()).Value);
        Assert.Equal("note", Assert.Single(fromU8.Nodes().OfType<XComment>()).Value);
        Assert.Equal("data", Assert.Single(fromU8.Nodes().OfType<XProcessingInstruction>()).Data);
    }

    [Fact]
    public void Lexical_node_constructors_validate_xml_constraints()
    {
        Assert.Throws<ArgumentNullException>(() => new XmlCDataNode(null!));
        Assert.Throws<ArgumentException>(() => new XmlCDataNode("a]]>b"));
        Assert.Throws<ArgumentException>(() => new XmlCDataNode("a\rb"));
        Assert.Throws<ArgumentException>(() => new XmlCDataNode("\0"));

        Assert.Throws<ArgumentNullException>(() => new XmlCommentNode(null!));
        Assert.Throws<ArgumentException>(() => new XmlCommentNode("a--b"));
        Assert.Throws<ArgumentException>(() => new XmlCommentNode("trailing-"));
        Assert.Throws<ArgumentException>(() => new XmlCommentNode("a\rb"));

        Assert.Throws<ArgumentNullException>(() => new XmlProcessingInstructionNode(null!, ""));
        Assert.Throws<ArgumentNullException>(() => new XmlProcessingInstructionNode("pi", null!));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("xml", "v"));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("XML", "v"));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("p:target", "v"));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("pi", "a?>b"));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("pi", " leading"));
        Assert.Throws<ArgumentException>(() => new XmlProcessingInstructionNode("pi", "a\rb"));
    }

    [Fact]
    public void Dom_ergonomics_navigation_clone_detach_parse_and_deep_trees_work()
    {
        var root = XmlElementNode.Parse("<root xmlns='urn:r' xmlns:q='urn:q' id='1' q:tag='v'><a/>hi<b/><b>2</b></root>");
        Assert.Null(root.Parent);
        Assert.True(root.HasAttributes);
        Assert.Equal("1", root.GetAttribute("id"));
        Assert.Null(root.GetAttribute("missing"));
        Assert.True(root.TryGetAttribute("tag", out string? tagVal, "urn:q"));
        Assert.Equal("v", tagVal);
        Assert.Equal("hi2", root.GetInnerText());
        Assert.Equal(3, root.Elements().Count());
        Assert.Equal(2, root.Elements("b", "urn:r").Count());

        var b0 = root.Elements("b", "urn:r").First();
        Assert.Same(root, b0.Parent);

        // Clone preserves inherited scope independently of mutations to the original.
        XmlElementNode clonedB = b0.Clone();
        Assert.Null(clonedB.Parent);
        Assert.Equal("urn:q", XElement.Parse(clonedB.ToXmlString()).GetNamespaceOfPrefix("q")!.NamespaceName);
        b0.AppendChild(new XmlTextNode("mutated"));
        Assert.Empty(clonedB.ChildNodes);

        // ReplaceChild & RemoveChildAt & Detach
        var replacement = new XmlElementNode("c", "urn:r");
        root.ReplaceChild(b0, replacement);
        Assert.Null(b0.Parent);
        Assert.Same(root, replacement.Parent);
        Assert.True(replacement.Detach());
        Assert.False(replacement.Detach());
        Assert.Null(replacement.Parent);
        root.RemoveChildAt(0); // removes <a/>
        Assert.Equal(2, root.ChildNodes.Count); // "hi" and <b>2</b>

        // Parse overloads (UTF-8 span & stream) + trailing-content rejection
        byte[] utf8 = "<ok>x</ok>"u8.ToArray();
        Assert.Equal("x", XmlElementNode.Parse(utf8).GetInnerText());
        using var ms = new MemoryStream(utf8);
        Assert.Equal("x", XmlElementNode.Parse(ms).GetInnerText());
        Assert.Throws<XmlProcessingException>(() => XmlElementNode.Parse("<a/><b/>"));

        // Deep tree (> 8 levels to exercise heap spill in WriteContent)
        var deep = new XmlElementNode("d0");
        var cur = deep;
        for (int i = 1; i <= 12; i++)
        {
            var next = new XmlElementNode($"d{i}");
            cur.AppendChild(next);
            cur = next;
        }
        cur.AppendChild(new XmlTextNode("leaf"));
        XElement deepParsed = XElement.Parse(deep.ToXmlString());
        Assert.Equal("leaf", deepParsed.Value);

        // Eager argument validation on Elements(localName, namespaceUri).
        Assert.Throws<ArgumentNullException>(() => root.Elements(null!));
        Assert.Throws<ArgumentNullException>(() => root.Elements("a", null!));
    }

    [Fact]
    public void Review_regression_cases_open_start_tag_shadowing_dtd_empty_text_and_bracket_suffix()
    {
        // 1. WriteTo(Utf8XmlWriter) inside an open start tag with pending xmlns must reset default namespace.
        var sink = new ArrayBufferWriter<byte>();
        var u8 = new Utf8XmlWriter(sink, 64, 1024, 64, 1024 * 1024, namespaceMode: true, lexicalMode: true);
        u8.StartElement("outer");
        u8.Attribute("xmlns", "urn:outer");
        new XmlElementNode("inner").WriteTo(u8);
        u8.EndElement();
        u8.Complete();
        XElement openParsed = XElement.Parse(Encoding.UTF8.GetString(sink.WrittenSpan), LoadOptions.PreserveWhitespace);
        Assert.Equal(XName.Get("outer", "urn:outer"), openParsed.Name);
        Assert.Equal(XName.Get("inner", ""), Assert.Single(openParsed.Elements()).Name);

        // 2. Shadowing ancestor prefix on mid must not silently rebind descendant leaf's p:k attribute.
        var outer = XmlElementNode.Parse("<outer xmlns:p='urn:one'><mid><leaf p:k='v'/></mid></outer>");
        var mid = Assert.Single(outer.Elements());
        var leaf = Assert.Single(mid.Elements());
        mid.SetAttribute(new XmlAttributeNode("x", "1", "urn:two", "p"));

        var u8Sink2 = new ArrayBufferWriter<byte>();
        var u82 = new Utf8XmlWriter(u8Sink2, 64, 1024, 64, 1024 * 1024, namespaceMode: true, lexicalMode: true);
        outer.WriteTo(u82);
        u82.Complete();
        XElement shadowedTree = XElement.Parse(Encoding.UTF8.GetString(u8Sink2.WrittenSpan));
        XElement outMid = Assert.Single(shadowedTree.Elements());
        XElement outLeaf = Assert.Single(outMid.Elements());
        Assert.Equal("1", outMid.Attribute(XName.Get("x", "urn:two"))!.Value);
        Assert.Equal("v", outLeaf.Attribute(XName.Get("k", "urn:one"))!.Value);

        // Standalone WriteTo(CoreXmlWriter), WriteTo(Utf8XmlWriter), Clone, and Detach on leaf preserve p -> urn:one.
        Assert.Equal("v", XElement.Parse(leaf.ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value);
        Assert.Equal("v", XElement.Parse(leaf.Clone().ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value);
        var leafSink = new ArrayBufferWriter<byte>();
        var u8Leaf = new Utf8XmlWriter(leafSink, 64, 1024, 64, 1024 * 1024, namespaceMode: true, lexicalMode: true);
        leaf.WriteTo(u8Leaf);
        u8Leaf.Complete();
        Assert.Equal("v", XElement.Parse(Encoding.UTF8.GetString(leafSink.WrittenSpan)).Attribute(XName.Get("k", "urn:one"))!.Value);
        Assert.True(leaf.Detach());
        Assert.Equal("v", XElement.Parse(leaf.ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value);

        // 3. Empty XmlTextNode("") closes the start tag consistently on the fast path (<n></n>, not <n />).
        var emptyTextRoot = new XmlElementNode("n");
        emptyTextRoot.AppendChild(new XmlTextNode(""));
        Assert.Equal("<n></n>", emptyTextRoot.ToXmlString());

        // 4. Parse honors AllowDtd = true for internal DTDs.
        var dtdOptions = new XmlSerializerOptions { AllowDtd = true };
        var fromDtd = XmlElementNode.Parse("<!DOCTYPE r [<!ENTITY x 'hi'>]><r>&x;</r>", dtdOptions);
        Assert.Equal("hi", fromDtd.GetInnerText());

        // 5. Fast-path content ending with "]]" preserves Utf8XmlWriter._bracketSuffix so subsequent WriteRaw(">") rejects "]]>".
        var bracketNode = new XmlElementNode("n");
        bracketNode.AppendChild(new XmlTextNode("foo]]"));
        var rawSink = new ArrayBufferWriter<byte>();
        using (var rawWriter = CoreUtf8XmlWriter.Create(rawSink, XmlSerializerOptions.Default))
        {
            rawWriter.WriteStartElement("n");
            new XmlElementNodeConverter().Write(rawWriter, bracketNode, XmlSerializerOptions.Default);
            Exception rawEx = Assert.ThrowsAny<Exception>(() => rawWriter.WriteRaw(">"));
            Assert.Contains("]]>", rawEx.Message, StringComparison.Ordinal);
        }

        // 6. Quota-bounded writer rejects oversized XmlElementNode without bypassing _maxDocumentBytes.
        var bigNode = new XmlElementNode("n");
        bigNode.AppendChild(new XmlTextNode(new string('a', 512)));
        var smallSink = new ArrayBufferWriter<byte>();
        using var smallWriter = new CoreUtf8XmlWriter(smallSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 64);
        smallWriter.WriteStartElement("n");
        Assert.Throws<InvalidOperationException>(() => new XmlElementNodeConverter().Write(smallWriter, bigNode, XmlSerializerOptions.Default));
    }

    private static XElement Render(XmlNode node)
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = CoreUtf8XmlWriter.Create(sink, XmlSerializerOptions.Default))
            node.WriteTo(writer);
        return XElement.Parse(Encoding.UTF8.GetString(sink.WrittenSpan), LoadOptions.PreserveWhitespace);
    }

    private static async Task<OrderedBox> Read(string xml, XmlSerializerOptions options, OrderedContext? context, bool pipe)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        try
        {
            if (!pipe)
                return (context is null ? XmlSerializer.Deserialize<OrderedBox>(bytes, options) :
                    XmlSerializer.Deserialize<OrderedBox>(bytes, context))!;
            var reader = PipeReader.Create(new ReadOnlySequence<byte>(bytes));
            try
            {
                return (context is null ? await XmlSerializer.DeserializeAsync<OrderedBox>(reader, options) :
                    await XmlSerializer.DeserializeAsync<OrderedBox>(reader, context))!;
            }
            finally { await reader.CompleteAsync(); }
        }
        finally { Array.Fill(bytes, (byte)'!'); }
    }

    private static async Task<XElement> Write(OrderedBox box, XmlSerializerOptions options, OrderedContext? context, bool pipe)
    {
        if (!pipe)
            return XElement.Parse(context is null ? XmlSerializer.Serialize(box, options) : XmlSerializer.Serialize(box, context),
                LoadOptions.PreserveWhitespace);
        using var output = new MemoryStream();
        var writer = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen: true));
        try
        {
            if (context is null) await XmlSerializer.SerializeAsync(writer, box, options);
            else await XmlSerializer.SerializeAsync(writer, box, context);
        }
        finally { await writer.CompleteAsync(); }
        return XElement.Parse(Encoding.UTF8.GetString(output.ToArray()), LoadOptions.PreserveWhitespace);
    }
}
