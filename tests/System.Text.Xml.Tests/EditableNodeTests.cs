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
        Assert.Throws<ArgumentException>(() => child.AppendChild(new XmlAttributeNode("id", "v")));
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
