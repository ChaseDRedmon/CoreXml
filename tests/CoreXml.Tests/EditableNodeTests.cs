using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using CoreXml.Nodes;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class EditableNodeTests
{
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public async Task Mapped_subtrees_are_editable_after_the_input_is_released(bool generated, bool pipe)
    {
        const string input = """
            <R xmlns:p="urn:outer" xmlns:t="urn:type"><n class="v">before<p:b ref="t:Code">old</p:b> after</n><next>42</next></R>
            """;
        var options = new XmlSerializerOptions { DefaultBufferSize = 256, WriteIndented = true };
        var context = generated ? new OrderedContext(options) : null;
        OrderedBox box = await Read(input, options, context, pipe);
        XmlElementNode node = box.Node!;
        node.Attributes.ShouldHaveSingleItem().Value.ShouldBe("v");
        node.ChildNodes[0].ShouldBeOfType<XmlTextNode>().Value.ShouldBe("before");
        var bold = node.ChildNodes[1].ShouldBeOfType<XmlElementNode>();
        ((bold.Prefix, bold.LocalName, bold.NamespaceUri)).ShouldBe(("p", "b", "urn:outer"));
        node.ChildNodes[2].ShouldBeOfType<XmlTextNode>().Value.ShouldBe(" after");

        // Prime the replay cache on the outer element; the nested mutation must invalidate it.
        (await Write(box, options, context, pipe)).Element("n")!.Value.ShouldBe("beforeold after");
        bold.RemoveChild(bold.ChildNodes.ShouldHaveSingleItem()).ShouldBeTrue();
        const string revised = "two & <three> 💊";
        bold.AppendChild(new XmlTextNode(revised));
        bold.SetAttribute(new XmlAttributeNode("id", "a\"&\tb", "urn:v", "v"));
        XElement copy = await Write(box, options, context, pipe);
        copy.Element("next")!.Value.ShouldBe("42");
        XElement n = copy.Element("n")!;
        XElement changed = n.Element(XName.Get("b", "urn:outer"))!;
        n.Value.ShouldBe("before" + revised + " after");
        changed.Attribute(XName.Get("id", "urn:v"))!.Value.ShouldBe("a\"&\tb");
        changed.Attribute("ref")!.Value.ShouldBe("t:Code");
        changed.GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:type");
        Render(bold).GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:type");
        node.RemoveChild(bold).ShouldBeTrue();
        node.RemoveChild(bold).ShouldBeFalse();
        (await Write(box, options, context, pipe)).Element("n")!.Value.ShouldBe("before after");

        var other = new XmlElementNode("n");
        other.SetAttribute(new XmlAttributeNode("code", "outer", "urn:different", "t"));
        other.AppendChild(bold);
        box.Node = other;
        XElement moved = (await Write(box, options, context, pipe)).Element("n")!;
        moved.GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:different");
        moved.Elements().Single().GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:type");
        var reread = await Read(moved.Parent!.ToString(SaveOptions.DisableFormatting), options, context, pipe);
        var inner = reread.Node!.ChildNodes.ShouldHaveSingleItem().ShouldBeOfType<XmlElementNode>();
        inner.ChildNodes.ShouldHaveSingleItem().ShouldBeOfType<XmlTextNode>().Value.ShouldBe(revised);
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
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
        first.GetNamespaceOfPrefix("t").ShouldBeNull();
        ancestor.SetAttribute(new XmlAttributeNode("id", "1", "urn:type", "t"));
        XElement current = (await Write(box, options, context, pipe)).Element("n")!;
        current.GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:type");
        current.Value.ShouldBe("t:label");
        ancestor.RemoveChild(child).ShouldBeTrue();
        ancestor.SetAttribute(new XmlAttributeNode("other", "2", "urn:after", "v"));
        XElement detached = (await Write(box, options, context, pipe)).Element("n")!;
        detached.GetNamespaceOfPrefix("t")!.NamespaceName.ShouldBe("urn:type");
        detached.GetNamespaceOfPrefix("v").ShouldBeNull();
    }

    [Test]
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
        children.Count.ShouldBe(3);
        element.SetAttribute(new XmlAttributeNode("id", "1"));
        element.SetAttribute(new XmlAttributeNode("id", "2", "urn:ids", "p"));
        element.SetAttribute(new XmlAttributeNode("id", "3", "urn:ids", "other"));
        attrs.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => element.SetAttribute(new XmlAttributeNode("other", "x", "urn:other", "p")));
        XElement result = Render(element);
        result.Name.ShouldBe(XName.Get("section", "urn:section"));
        result.Value.ShouldBe("startmiddleend");
        result.Element("content")!.Value.ShouldBe("middle");
        result.Attribute("id")!.Value.ShouldBe("1");
        result.Attribute(XName.Get("id", "urn:ids"))!.Value.ShouldBe("3");
        element.RemoveAttribute("id", "urn:ids").ShouldBeTrue();
        element.RemoveAttribute("id", "urn:ids").ShouldBeFalse();
        Render(element).Attribute(XName.Get("id", "urn:ids")).ShouldBeNull();
        attrs.ShouldHaveSingleItem();
    }

    [Test]
    public void Invalid_mutations_do_not_change_ownership_or_expose_writable_lists()
    {
        var parent = new XmlElementNode("p");
        var child = new XmlElementNode("b");
        var next = new XmlElementNode("next");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => parent.InsertChild(1, child));
        parent.AppendChild(child);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => child.AppendChild(parent));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => next.AppendChild(child));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => parent.AppendChild(parent));
        typeof(XmlNode).IsAssignableFrom(typeof(XmlAttributeNode)).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => child.AppendChild(null!));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlNode>)parent.ChildNodes).Clear());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlAttributeNode>)parent.Attributes).Add(new XmlAttributeNode("id", "1")));
        parent.ChildNodes.ShouldHaveSingleItem().ShouldBeSameAs(child);
        child.ChildNodes.ShouldBeEmpty();
        next.ChildNodes.ShouldBeEmpty();
        parent.Attributes.ShouldBeEmpty();
    }

    [Test]
    public void Invalid_names_bindings_and_characters_fail_before_writing()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlElementNode("p:x"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlElementNode("x", "", "p"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlElementNode("x", "urn:x", "xmlns"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlAttributeNode("xmlns", "urn:x"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlAttributeNode("lang", "en", "urn:wrong", "xml"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlAttributeNode("id", "42", "urn:id"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlAttributeNode("id", "\0"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTextNode("\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlTextNode(null!));
        var node = new XmlElementNode("b");
        node.SetAttribute(new XmlAttributeNode("lang", "en", XNamespace.Xml.NamespaceName, "xml"));
        Render(node).Attribute(XNamespace.Xml + "lang")!.Value.ShouldBe("en");
    }

    [Test]
    public void Cached_edits_still_obey_writer_edition_and_depth()
    {
        var node = new XmlElementNode("n");
        node.AppendChild(new XmlElementNode("\u037F"));
        var box = new OrderedBox { Node = node };
        var fifth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth, MaxDepth = 3 };
        XmlSerializer.Serialize(box, fifth).ShouldContain("<\u037F",Shouldly.Case.Sensitive);
        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(box, fourth));
        var limited = new XmlSerializerOptions { MaxDepth = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(box, limited));
        node.AppendChild(new XmlTextNode("more"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(box, limited));
        XmlSerializer.Serialize(box, fifth).ShouldContain("more",Shouldly.Case.Sensitive);
    }

    [Test]
    public async Task Multi_block_captures_keep_local_bindings_and_chunk_large_text()
    {
        string children = string.Concat(Enumerable.Repeat("""<a xmlns:z="urn:inner" t="z:token"/>""", 260));
        var options = new XmlSerializerOptions { DefaultBufferSize = 256 };
        var box = await Read($"<R xmlns:z=\"urn:outer\"><n>{children}</n><next>7</next></R>", options, null, true);
        var node = box.Node!;
        node.ChildNodes.Count.ShouldBe(260);
        var last = node.ChildNodes[^1].ShouldBeOfType<XmlElementNode>();
        string text = new string('x', 8191) + "💊" + new string('y', 80000);
        last.AppendChild(new XmlTextNode(text));
        XElement copy = await Write(box, options, null, true);
        XElement n = copy.Element("n")!;
        n.Elements().Count().ShouldBe(260);
        n.GetNamespaceOfPrefix("z")!.NamespaceName.ShouldBe("urn:outer");
        n.Elements().Last().GetNamespaceOfPrefix("z")!.NamespaceName.ShouldBe("urn:inner");
        n.Elements().Last().Value.ShouldBe(text);
    }

    [Test]
    public void Prefixed_elements_do_not_emit_spurious_empty_xmlns_and_child_attributes_can_shadow_ancestor_prefixes()
    {
        var prefixed = new XmlElementNode("item", "urn:one", "p");
        string rendered = prefixed.ToXmlString();
        rendered.ShouldNotContain("xmlns=\"\"",Shouldly.Case.Sensitive);
        rendered.ShouldContain("xmlns:p=\"urn:one\"",Shouldly.Case.Sensitive);

        // Child attribute shadowing an ancestor prefix bound to another URI is valid XML Namespaces 1.0.
        var outer = new XmlElementNode("outer");
        outer.SetAttribute(new XmlAttributeNode("a", "1", "urn:one", "p"));
        var inner = new XmlElementNode("inner");
        outer.AppendChild(inner);
        inner.SetAttribute(new XmlAttributeNode("b", "2", "urn:two", "p"));
        XElement parsed = XElement.Parse(outer.ToXmlString(), LoadOptions.PreserveWhitespace);
        parsed.Attribute(XName.Get("a", "urn:one"))!.Value.ShouldBe("1");
        XElement childEl = parsed.Elements().ShouldHaveSingleItem();
        childEl.Attribute(XName.Get("b", "urn:two"))!.Value.ShouldBe("2");
        childEl.GetNamespaceOfPrefix("p")!.NamespaceName.ShouldBe("urn:two");

        // Same-element conflict (sibling attribute inheriting prefix from ancestor) must still throw.
        var captured = XmlElementNode.Parse("<outer xmlns:p='urn:one'><inner p:a='1'/></outer>");
        var capturedInner = captured.Elements().ShouldHaveSingleItem();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => capturedInner.SetAttribute(new XmlAttributeNode("b", "2", "urn:two", "p")));

        // Same-element conflict against element's own prefix must throw.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => prefixed.SetAttribute(new XmlAttributeNode("x", "1", "urn:other", "p")));
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public async Task Lexical_nodes_survive_capture_editing_and_replay(bool generated, bool pipe)
    {
        const string input = "<R><n>a<![CDATA[<b>&]]><!--note--><?pi data?>z</n><next>3</next></R>";
        var options = new XmlSerializerOptions { DefaultBufferSize = 128 };
        var context = generated ? new OrderedContext(options) : null;
        OrderedBox box = await Read(input, options, context, pipe);
        XmlElementNode n = box.Node!;
        n.ChildNodes.Count.ShouldBe(5);
        n.ChildNodes[0].ShouldBeOfType<XmlTextNode>().Value.ShouldBe("a");
        n.ChildNodes[1].ShouldBeOfType<XmlCDataNode>().Value.ShouldBe("<b>&");
        n.ChildNodes[2].ShouldBeOfType<XmlCommentNode>().Value.ShouldBe("note");
        var pi = n.ChildNodes[3].ShouldBeOfType<XmlProcessingInstructionNode>();
        pi.Target.ShouldBe("pi");
        pi.Data.ShouldBe("data");
        n.ChildNodes[4].ShouldBeOfType<XmlTextNode>().Value.ShouldBe("z");
        n.GetInnerText().ShouldBe("a<b>&z");

        // Round-trip through serializer preserves all lexical nodes.
        XElement copy = await Write(box, options, context, pipe);
        XElement outN = copy.Element("n")!;
        outN.Nodes().OfType<XCData>().ShouldHaveSingleItem().Value.ShouldBe("<b>&");
        outN.Nodes().OfType<XComment>().ShouldHaveSingleItem().Value.ShouldBe("note");
        XProcessingInstruction outPi = outN.Nodes().OfType<XProcessingInstruction>().ShouldHaveSingleItem();
        outPi.Target.ShouldBe("pi");
        outPi.Data.ShouldBe("data");

        // Round-trip through Utf8XmlWriter also preserves all lexical nodes.
        var sink = new ArrayBufferWriter<byte>();
        var u8Writer = new Utf8XmlWriter(sink, maxDepth: 64, maxNameLength: 1024, maxAttributes: 64, maxDocumentBytes: 1024 * 1024, namespaceMode: true, lexicalMode: true);
        n.WriteTo(u8Writer);
        u8Writer.Complete();
        XElement fromU8 = XElement.Parse(Encoding.UTF8.GetString(sink.WrittenSpan), LoadOptions.PreserveWhitespace);
        fromU8.Nodes().OfType<XCData>().ShouldHaveSingleItem().Value.ShouldBe("<b>&");
        fromU8.Nodes().OfType<XComment>().ShouldHaveSingleItem().Value.ShouldBe("note");
        fromU8.Nodes().OfType<XProcessingInstruction>().ShouldHaveSingleItem().Data.ShouldBe("data");
    }

    [Test]
    public void Lexical_node_constructors_validate_xml_constraints()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlCDataNode(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCDataNode("a]]>b"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCDataNode("a\rb"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCDataNode("\0"));

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlCommentNode(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCommentNode("a--b"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCommentNode("trailing-"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlCommentNode("a\rb"));

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlProcessingInstructionNode(null!, ""));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlProcessingInstructionNode("pi", null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("xml", "v"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("XML", "v"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("p:target", "v"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("pi", "a?>b"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("pi", " leading"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlProcessingInstructionNode("pi", "a\rb"));
    }

    [Test]
    public void Dom_ergonomics_navigation_clone_detach_parse_and_deep_trees_work()
    {
        var root = XmlElementNode.Parse("<root xmlns='urn:r' xmlns:q='urn:q' id='1' q:tag='v'><a/>hi<b/><b>2</b></root>");
        root.Parent.ShouldBeNull();
        root.HasAttributes.ShouldBeTrue();
        root.GetAttribute("id").ShouldBe("1");
        root.GetAttribute("missing").ShouldBeNull();
        root.TryGetAttribute("tag", out string? tagVal, "urn:q").ShouldBeTrue();
        tagVal.ShouldBe("v");
        root.GetInnerText().ShouldBe("hi2");
        root.Elements().Count().ShouldBe(3);
        root.Elements("b", "urn:r").Count().ShouldBe(2);

        var b0 = root.Elements("b", "urn:r").First();
        b0.Parent.ShouldBeSameAs(root);

        // Clone preserves inherited scope independently of mutations to the original.
        XmlElementNode clonedB = b0.Clone();
        clonedB.Parent.ShouldBeNull();
        XElement.Parse(clonedB.ToXmlString()).GetNamespaceOfPrefix("q")!.NamespaceName.ShouldBe("urn:q");
        b0.AppendChild(new XmlTextNode("mutated"));
        clonedB.ChildNodes.ShouldBeEmpty();

        // ReplaceChild & RemoveChildAt & Detach
        var replacement = new XmlElementNode("c", "urn:r");
        root.ReplaceChild(b0, replacement);
        b0.Parent.ShouldBeNull();
        replacement.Parent.ShouldBeSameAs(root);
        replacement.Detach().ShouldBeTrue();
        replacement.Detach().ShouldBeFalse();
        replacement.Parent.ShouldBeNull();
        root.RemoveChildAt(0); // removes <a/>
        root.ChildNodes.Count.ShouldBe(2); // "hi" and <b>2</b>

        // Parse overloads (UTF-8 span & stream) + trailing-content rejection
        byte[] utf8 = "<ok>x</ok>"u8.ToArray();
        XmlElementNode.Parse(utf8).GetInnerText().ShouldBe("x");
        using var ms = new MemoryStream(utf8);
        XmlElementNode.Parse(ms).GetInnerText().ShouldBe("x");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlElementNode.Parse("<a/><b/>"));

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
        deepParsed.Value.ShouldBe("leaf");

        // Eager argument validation on Elements(localName, namespaceUri).
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => root.Elements(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => root.Elements("a", null!));
    }

    [Test]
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
        openParsed.Name.ShouldBe(XName.Get("outer", "urn:outer"));
        openParsed.Elements().ShouldHaveSingleItem().Name.ShouldBe(XName.Get("inner", ""));

        // 2. Shadowing ancestor prefix on mid must not silently rebind descendant leaf's p:k attribute.
        var outer = XmlElementNode.Parse("<outer xmlns:p='urn:one'><mid><leaf p:k='v'/></mid></outer>");
        var mid = outer.Elements().ShouldHaveSingleItem();
        var leaf = mid.Elements().ShouldHaveSingleItem();
        mid.SetAttribute(new XmlAttributeNode("x", "1", "urn:two", "p"));

        var u8Sink2 = new ArrayBufferWriter<byte>();
        var u82 = new Utf8XmlWriter(u8Sink2, 64, 1024, 64, 1024 * 1024, namespaceMode: true, lexicalMode: true);
        outer.WriteTo(u82);
        u82.Complete();
        XElement shadowedTree = XElement.Parse(Encoding.UTF8.GetString(u8Sink2.WrittenSpan));
        XElement outMid = shadowedTree.Elements().ShouldHaveSingleItem();
        XElement outLeaf = outMid.Elements().ShouldHaveSingleItem();
        outMid.Attribute(XName.Get("x", "urn:two"))!.Value.ShouldBe("1");
        outLeaf.Attribute(XName.Get("k", "urn:one"))!.Value.ShouldBe("v");

        // Standalone WriteTo(CoreXmlWriter), WriteTo(Utf8XmlWriter), Clone, and Detach on leaf preserve p -> urn:one.
        XElement.Parse(leaf.ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value.ShouldBe("v");
        XElement.Parse(leaf.Clone().ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value.ShouldBe("v");
        var leafSink = new ArrayBufferWriter<byte>();
        var u8Leaf = new Utf8XmlWriter(leafSink, 64, 1024, 64, 1024 * 1024, namespaceMode: true, lexicalMode: true);
        leaf.WriteTo(u8Leaf);
        u8Leaf.Complete();
        XElement.Parse(Encoding.UTF8.GetString(leafSink.WrittenSpan)).Attribute(XName.Get("k", "urn:one"))!.Value.ShouldBe("v");
        leaf.Detach().ShouldBeTrue();
        XElement.Parse(leaf.ToXmlString()).Attribute(XName.Get("k", "urn:one"))!.Value.ShouldBe("v");

        // 3. Empty XmlTextNode("") closes the start tag consistently on the fast path (<n></n>, not <n />).
        var emptyTextRoot = new XmlElementNode("n");
        emptyTextRoot.AppendChild(new XmlTextNode(""));
        emptyTextRoot.ToXmlString().ShouldBe("<n></n>");

        // 4. Parse honors AllowDtd = true for internal DTDs.
        var dtdOptions = new XmlSerializerOptions { AllowDtd = true };
        var fromDtd = XmlElementNode.Parse("<!DOCTYPE r [<!ENTITY x 'hi'>]><r>&x;</r>", dtdOptions);
        fromDtd.GetInnerText().ShouldBe("hi");

        // 5. Fast-path content ending with "]]" preserves Utf8XmlWriter._bracketSuffix so subsequent WriteRaw(">") rejects "]]>".
        var bracketNode = new XmlElementNode("n");
        bracketNode.AppendChild(new XmlTextNode("foo]]"));
        var rawSink = new ArrayBufferWriter<byte>();
        using (var rawWriter = CoreUtf8XmlWriter.Create(rawSink, XmlSerializerOptions.Default))
        {
            rawWriter.WriteStartElement("n");
            new XmlElementNodeConverter().Write(rawWriter, bracketNode, XmlSerializerOptions.Default);
            Exception rawEx = Should.Throw<Exception>(() => rawWriter.WriteRaw(">"));
            rawEx.Message.ShouldContain("]]>",Shouldly.Case.Sensitive);
        }

        // 6. Quota-bounded writer rejects oversized XmlElementNode without bypassing _maxDocumentBytes.
        var bigNode = new XmlElementNode("n");
        bigNode.AppendChild(new XmlTextNode(new string('a', 512)));
        var smallSink = new ArrayBufferWriter<byte>();
        using var smallWriter = new CoreUtf8XmlWriter(smallSink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 64);
        smallWriter.WriteStartElement("n");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => new XmlElementNodeConverter().Write(smallWriter, bigNode, XmlSerializerOptions.Default));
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
