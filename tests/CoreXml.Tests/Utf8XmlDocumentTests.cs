using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Dom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using System.Xml.Linq;
using Xunit;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class Utf8XmlDocumentTests
{
    [Fact]
    public void Views_use_expanded_names_and_only_return_direct_children()
    {
        using var doc = XmlDocument.Parse(
            "<r xmlns='urn:root' id='root'><p:a p:id='A&amp;B' id='' xmlns:p='urn:leaf'><deep/></p:a><b xmlns=''/><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        Assert.Equal("urn:root", root.NamespaceUri);
        Assert.Equal("root", root.GetAttribute("id"));
        Assert.Null(root.GetAttribute("id", "urn:root"));
        XmlElementView[] children = root.EnumerateElements().ToArray();
        Assert.Equal(new[] { "a", "b", "c" }, children.Select(c => c.LocalName), StringComparer.Ordinal);
        Assert.Equal("p", children[0].Prefix);
        Assert.Equal("urn:leaf", children[0].NamespaceUri);
        Assert.Equal("A&B", children[0].GetAttribute("id", "urn:leaf"));
        Assert.Equal("", children[0].GetAttribute("id"));
        Assert.Equal("urn:root", Assert.Single(children[0].EnumerateElements()).NamespaceUri);
        Assert.Equal("", children[1].NamespaceUri);
        Assert.Equal("urn:root", children[2].NamespaceUri);
    }

    [Fact]
    public void Raw_subtree_owns_its_bytes_and_excludes_the_prolog_epilog_and_siblings()
    {
        const string subtree = "<p:x a='&#65;'  >a\r\n<!--discard--><?pi discard?><z />b</p:x>";
        const string root = "<r xmlns:p='urn:leaf'>" + subtree + "<y/></r>";
        byte[] bytes = Encoding.UTF8.GetBytes("\uFEFF<?xml version='1.0'?>\n" + root + "<?done?>");
        using var doc = XmlDocument.Parse(bytes, new Utf8XmlReaderOptions { SkipComments = true, SkipProcessingInstructions = true });
        Array.Clear(bytes);
        XmlElementView first = doc.RootElement.EnumerateElements().First();
        Assert.Equal(root, Raw(doc.RootElement));
        Assert.Equal(subtree, Raw(first));
        Assert.Equal("<z />", Raw(Assert.Single(first.EnumerateElements())));
        Assert.Equal("<y/>", Raw(doc.RootElement.EnumerateElements().Last()));
        Assert.Equal("a\nb", first.GetInnerText());
        Assert.Equal("A", first.GetAttribute("a"));
        var replay = ParseWritten(first);
        Assert.Equal(XName.Get("x", "urn:leaf"), replay.Name);
        Assert.Equal("a\nb", replay.Value);
        Assert.Empty(replay.Nodes().OfType<XComment>());
        Assert.Empty(replay.Nodes().OfType<XProcessingInstruction>());
        Span<byte> tooShort = stackalloc byte[1] { 0x42 };
        Assert.False(first.TryCopyRawUtf8(tooShort, out int written));
        Assert.Equal(0, written);
        Assert.Equal(0x42, tooShort[0]);
    }

    [Fact]
    public void Mixed_content_matches_a_separate_reader_and_replays_lexical_events()
    {
        const string xml = "<r>A&amp;B<!--comment--><b><![CDATA[<body>&]]></b><?pi value?>\r\n&#x1F603; tail</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        var expected = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        Assert.Equal(expected.Value, doc.RootElement.GetInnerText());
        var output = ParseWritten(doc.RootElement);
        Assert.Equal(expected.Value, output.Value);
        Assert.Equal("comment", Assert.Single(output.Nodes().OfType<XComment>()).Value);
        Assert.IsType<XCData>(Assert.Single(Assert.Single(output.Elements()).Nodes()));
        Assert.Equal("value", Assert.Single(output.Nodes().OfType<XProcessingInstruction>()).Data);
    }

    [Fact]
    public void Replay_preserves_inherited_shadowed_and_value_only_bindings()
    {
        using var doc = XmlDocument.Parse(
            "<outer xmlns='urn:one' xmlns:p='urn:old' xmlns:q='urn:q'><mid xmlns:p='urn:new'><p:x v='q:T'><y/></p:x></mid></outer>"u8);
        XmlElementView child = Assert.Single(Assert.Single(doc.RootElement.EnumerateElements()).EnumerateElements());
        var output = ParseWritten(child);
        Assert.Equal(XName.Get("x", "urn:new"), output.Name);
        Assert.Equal("urn:q", output.GetNamespaceOfPrefix("q")?.NamespaceName);
        Assert.Equal(XName.Get("y", "urn:one"), Assert.Single(output.Elements()).Name);
    }

    [Fact]
    public void Replay_below_a_foreign_default_namespace_resets_unqualified_names()
    {
        using var doc = XmlDocument.Parse("<plain><item/></plain>"u8);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
        writer.StartElement("wrapper");
        writer.Attribute("xmlns", "urn:host");
        doc.RootElement.WriteTo(writer);
        writer.EndElement();
        writer.Complete();
        var root = XElement.Parse(Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Equal(XName.Get("wrapper", "urn:host"), root.Name);
        Assert.Equal(XName.Get("plain"), Assert.Single(root.Elements()).Name);
        Assert.Equal(XName.Get("item"), Assert.Single(root.Elements().Elements()).Name);
    }

    [Fact]
    public void Index_growth_and_long_escaped_text_do_not_lose_order()
    {
        string encoded = string.Concat(Enumerable.Repeat("&amp;β", 150));
        string xml = "<r>" + string.Concat(Enumerable.Range(0, 80).Select(i => FormattableString.Invariant($"<i n='{i}'>{encoded}</i>"))) + "</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(80, doc.RootElement.EnumerateElements().Count());
        Assert.Equal("79", doc.RootElement.EnumerateElements().Last().GetAttribute("n"));
        Assert.Equal(XElement.Parse(xml).Value, doc.RootElement.GetInnerText());
    }

    [Fact]
    public void Disposal_invalidates_views_and_lazy_enumeration_but_not_copies()
    {
        var doc = XmlDocument.Parse("<r><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        var children = root.EnumerateElements();
        var child = Assert.Single(children);
        string copy = Raw(child);
        doc.Dispose();
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.RootElement);
        Assert.Throws<ObjectDisposedException>(() => child.LocalName);
        Assert.Throws<ObjectDisposedException>(() => child.GetInnerText());
        Assert.Throws<ObjectDisposedException>(() => Raw(child));
        Assert.Throws<ObjectDisposedException>(() => children.ToArray());
        Assert.Equal("<c/>", copy);
        Assert.Throws<InvalidOperationException>(() => default(XmlElementView).LocalName);
    }

    [Theory]
    [InlineData("<p:root/>")]
    [InlineData("<r xmlns:a='urn:x' xmlns:b='urn:x' a:i='1' b:i='2'/>")]
    [InlineData("<r xmlns:xml='urn:not-xml'/>")]
    [InlineData("<r xmlns:p=''/>")]
    [InlineData("<r><child></r>")]
    [InlineData("<r/><extra/>")]
    [InlineData("<r/>trailing")]
    public void Rejects_malformed_documents_and_invalid_namespace_bindings(string xml) =>
        Assert.Throws<FormatException>(() => XmlDocument.Parse(Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void Honors_reader_and_document_limits()
    {
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded,
            Assert.Throws<XmlProcessingException>(() => XmlDocument.Parse("<r><x/></r>"u8, new Utf8XmlReaderOptions { MaxDepth = 1 })).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => XmlDocument.Parse("<r x='1'/>"u8, new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded,
            Assert.Throws<XmlProcessingException>(() => XmlDocument.Parse("<long/>"u8, new Utf8XmlReaderOptions { MaxNameLength = 2 })).FailureKind);
        XmlProcessingException spanEx = Assert.Throws<XmlProcessingException>(() => XmlDocument.Parse("<r/> "u8, maxDocumentBytes: 4));
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, spanEx.FailureKind);
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 0));
        using var exact = XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 4);
        Assert.Equal("r", exact.RootElement.LocalName);
    }

    [Fact]
    public void Reader_edition_controls_supplementary_element_names()
    {
        using var fifth = XmlDocument.Parse("<\U00010000/>"u8);
        Assert.Equal("\U00010000", fifth.RootElement.LocalName);
        var fourth = new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth };
        Assert.Throws<FormatException>(() => XmlDocument.Parse("<\U00010000/>"u8, fourth));
        using var common = XmlDocument.Parse("<shared/>"u8, fourth);
        Assert.Equal("shared", common.RootElement.LocalName);
    }

    private static string Raw(XmlElementView view)
    {
        byte[] data = new byte[view.RawUtf8Length];
        Assert.True(view.TryCopyRawUtf8(data, out int written));
        Assert.Equal(data.Length, written);
        return Encoding.UTF8.GetString(data);
    }

    private static XElement ParseWritten(XmlElementView view)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true });
        view.WriteTo(writer);
        writer.Complete();
        return XElement.Parse(Encoding.UTF8.GetString(buffer.WrittenSpan), LoadOptions.PreserveWhitespace);
    }

    [Fact]
    public void Enumerates_attributes_mixed_nodes_filtered_elements_and_zero_alloc_span_checks()
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p' a='1' p:b='x&amp;y'>lead<!--c--><p:item k='v'><![CDATA[cd]]></p:item><?pi data?> <item/>tail</r>";
        using var doc = XmlDocument.Parse(xml);
        XmlElementView root = doc.RootElement;

        Assert.Null(root.Parent);
        Assert.True(root.HasAttributes);
        Assert.True(root.LocalNameEquals("r"u8));
        Assert.True(root.LocalNameEquals("r".AsSpan()));
        Assert.True(root.NamespaceUriEquals("urn:root".AsSpan()));
        Assert.False(root.LocalNameEquals("other"u8));

        // EnumerateAttributes excludes xmlns declarations
        var attrs = new List<(string Local, string Prefix, string Ns, string Val)>();
        foreach (XmlAttributeView attr in root.EnumerateAttributes())
            attrs.Add((attr.LocalName, attr.Prefix, attr.NamespaceUri, attr.Value));
        Assert.Equal(2, attrs.Count);
        Assert.Equal(("a", "", "", "1"), attrs[0]);
        Assert.Equal(("b", "p", "urn:p", "x&y"), attrs[1]);

        XmlAttributeView secondAttr = root.EnumerateAttributes().Last();
        Assert.True(secondAttr.LocalNameEquals("b"u8));
        Assert.True(secondAttr.ValueEquals("x&y"u8));
        Assert.True(secondAttr.ValueEquals("x&y".AsSpan()));
        Assert.Equal(secondAttr, root.EnumerateAttributes().Skip(1).First());
        Assert.True(root.TryGetAttribute("b", out string? bVal, "urn:p"));
        Assert.Equal("x&y", bVal);
        Assert.False(root.TryGetAttribute("missing", out _));

        // EnumerateNodes exposes exact mixed-content order
        var nodes = new List<(XmlDomNodeKind Kind, string Target, string Value)>();
        foreach (XmlNodeView node in root.EnumerateNodes())
            nodes.Add((node.Kind, node.Target, node.Value));
        Assert.Equal(7, nodes.Count);
        Assert.Equal((XmlDomNodeKind.Text, "", "lead"), nodes[0]);
        Assert.Equal((XmlDomNodeKind.Comment, "", "c"), nodes[1]);
        Assert.Equal((XmlDomNodeKind.Element, "", "cd"), nodes[2]);
        Assert.Equal((XmlDomNodeKind.ProcessingInstruction, "pi", "data"), nodes[3]);
        Assert.Equal((XmlDomNodeKind.Text, "", " "), nodes[4]);
        Assert.Equal((XmlDomNodeKind.Element, "", ""), nodes[5]);
        Assert.Equal((XmlDomNodeKind.Text, "", "tail"), nodes[6]);

        XmlNodeView elemNode = root.EnumerateNodes().Skip(2).First();
        XmlElementView pItem = elemNode.AsElement();
        Assert.Equal(root, pItem.Parent);
        Assert.Equal("item", pItem.LocalName);
        Assert.Equal("urn:p", pItem.NamespaceUri);
        Assert.Throws<InvalidOperationException>(() => root.EnumerateNodes().First().AsElement());

        // Filtered element enumeration and TryGetElement
        Assert.True(root.TryGetElement("item", out XmlElementView matched, "urn:p"));
        Assert.Equal(pItem, matched);
        Assert.True(matched == pItem && !(matched != pItem));
        Assert.Single(root.EnumerateElements("item", "urn:p"));
        Assert.Single(root.EnumerateElements("item", "urn:root"));
        Assert.Empty(root.EnumerateElements("item", "urn:missing"));
        Assert.Throws<InvalidOperationException>(() => default(XmlAttributeView).Value);
        Assert.Throws<InvalidOperationException>(() => default(XmlNodeView).Kind);
    }

    [Fact]
    public async Task Parse_and_ParseAsync_support_memory_sequence_string_stream_and_pipe_without_closing()
    {
        const string xml = "<root xmlns:p='urn:t'><p:child id='7'>hello</p:child></root>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        // ReadOnlyMemory<byte>
        using (var memDoc = XmlDocument.Parse(bytes.AsMemory()))
            Assert.Equal("hello", memDoc.RootElement.GetInnerText());

        // Multi-segment ReadOnlySequence<byte>
        var firstSeg = new ByteSegment(bytes.AsMemory(0, 15));
        var lastSeg = firstSeg.Append(bytes.AsMemory(15, 20)).Append(bytes.AsMemory(35));
        var seq = new ReadOnlySequence<byte>(firstSeg, 0, lastSeg, lastSeg.Memory.Length);
        using (var seqDoc = XmlDocument.Parse(seq))
            Assert.Equal("7", seqDoc.RootElement.EnumerateElements().First().GetAttribute("id"));

        // string
        using (var strDoc = XmlDocument.Parse(xml))
            Assert.Equal("root", strDoc.RootElement.LocalName);

        // Sync Stream (leaves stream open)
        using (var ms = new MemoryStream(bytes))
        {
            using var streamDoc = XmlDocument.Parse(ms);
            Assert.True(ms.CanRead);
            Assert.Equal("hello", streamDoc.RootElement.GetInnerText());
        }

        // Async Stream (leaves stream open + respects maxDocumentBytes)
        using (var ms = new MemoryStream(bytes))
        {
            using var asyncStreamDoc = await XmlDocument.ParseAsync(ms);
            Assert.True(ms.CanRead);
            Assert.Equal("hello", asyncStreamDoc.RootElement.GetInnerText());
        }
        using (var overStream = new MemoryStream(bytes))
        {
            XmlProcessingException ex = await Assert.ThrowsAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(overStream, maxDocumentBytes: 10).AsTask());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // Async PipeReader (chunked + leaves PipeReader uncompleted + enforces limit)
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes.AsMemory(0, 18));
        await pipe.Writer.FlushAsync();
        await pipe.Writer.WriteAsync(bytes.AsMemory(18));
        await pipe.Writer.CompleteAsync();
        using (var pipeDoc = await XmlDocument.ParseAsync(pipe.Reader))
            Assert.Equal("hello", pipeDoc.RootElement.GetInnerText());
        await pipe.Reader.CompleteAsync();

        var overPipe = new Pipe();
        await overPipe.Writer.WriteAsync(bytes);
        await overPipe.Writer.CompleteAsync();
        XmlProcessingException pipeEx = await Assert.ThrowsAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(overPipe.Reader, maxDocumentBytes: 10).AsTask());
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, pipeEx.FailureKind);
        await overPipe.Reader.CompleteAsync();
    }

    [Theory]
    [InlineData("<?xml version='1.1'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='ISO-8859-1'?><r/>")]
    public void Rejects_xml11_and_non_utf8_declarations(string xml) =>
        Assert.Throws<NotSupportedException>(() => XmlDocument.Parse(Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void Interoperates_with_CoreXmlWriter_and_XmlElementNode()
    {
        const string xml = "<outer xmlns='urn:one' xmlns:p='urn:p'><p:sub attr='v'>hi<b>!</b><!--c--></p:sub></outer>";
        using var doc = XmlDocument.Parse(xml);
        XmlElementView sub = doc.RootElement.EnumerateElements().First();

        // WriteTo(CoreXmlWriter)
        using (var ms = new MemoryStream())
        {
            using (var coreWriter = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
            {
                sub.WriteTo(coreWriter);
                coreWriter.Flush();
            }
            var coreParsed = XElement.Parse(Encoding.UTF8.GetString(ms.ToArray()), LoadOptions.PreserveWhitespace);
            Assert.Equal(XName.Get("sub", "urn:p"), coreParsed.Name);
            Assert.Equal("v", coreParsed.Attribute("attr")?.Value);
            Assert.Equal("hi!", coreParsed.Value);
            Assert.Equal("c", Assert.Single(coreParsed.Nodes().OfType<XComment>()).Value);
        }

        // ToElementNode() -> XmlSerializer round-trip inside a typed wrapper
        XmlElementNode node = sub.ToElementNode();
        var wrapper = new DomNodeEnvelope { Sub = node };
        string serialized = XmlSerializer.Serialize(wrapper);
        var roundTripped = XmlSerializer.Deserialize<DomNodeEnvelope>(serialized);
        Assert.NotNull(roundTripped?.Sub);
        string again = XmlSerializer.Serialize(roundTripped!);
        Assert.Equal(serialized, again);
    }

    [Fact]
    public void WriteTo_CoreXmlWriter_preserves_unprefixed_shadowing_and_default_namespace_resets()
    {
        // 1. Unprefixed child shadowing an ancestor prefix bound to the same URI must stay unprefixed and never collide.
        using (var doc = XmlDocument.Parse("<r xmlns:a='urn:one'><child xmlns:a='urn:two' xmlns='urn:one' a:k='v'/></r>"u8))
        {
            using var ms = new MemoryStream();
            using (var cw = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
            {
                doc.RootElement.WriteTo(cw);
                cw.Flush();
            }
            string xml = Encoding.UTF8.GetString(ms.ToArray());
            var parsed = XElement.Parse(xml);
            XElement child = Assert.Single(parsed.Elements());
            Assert.Equal(XName.Get("child", "urn:one"), child.Name);
            Assert.Equal("v", child.Attribute(XName.Get("k", "urn:two"))?.Value);
            Assert.DoesNotContain("<a:child", xml, StringComparison.Ordinal);
        }

        // 2. Root replay of plain XML must not emit spurious xmlns="".
        using (var doc = XmlDocument.Parse("<plain><item/></plain>"u8))
        {
            using var ms = new MemoryStream();
            using (var cw = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
            {
                doc.RootElement.WriteTo(cw);
                cw.Flush();
            }
            string xml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.DoesNotContain("xmlns", xml, StringComparison.Ordinal);
            Assert.Equal(XName.Get("plain"), XElement.Parse(xml).Name);
        }

        // 3. Prefixed subtree without default namespace replayed under foreign default namespace must reset xmlns="".
        using (var doc = XmlDocument.Parse("<p:sub xmlns:p='urn:p'><item/></p:sub>"u8))
        {
            using var ms = new MemoryStream();
            using (var cw = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
            {
                cw.WriteStartElement(string.Empty, "wrapper", "urn:host");
                doc.RootElement.WriteTo(cw);
                cw.WriteEndElement();
                cw.Flush();
            }
            var parsed = XElement.Parse(Encoding.UTF8.GetString(ms.ToArray()));
            Assert.Equal(XName.Get("wrapper", "urn:host"), parsed.Name);
            XElement sub = Assert.Single(parsed.Elements());
            Assert.Equal(XName.Get("sub", "urn:p"), sub.Name);
            Assert.Equal(XName.Get("item"), Assert.Single(sub.Elements()).Name);
        }
    }

    [Fact]
    public async Task Rejects_unpaired_surrogates_wide_duplicate_attrs_and_exact_nonseekable_stream_limits()
    {
        // Unpaired UTF-16 surrogate rejected by Parse(string)
        Assert.Throws<FormatException>(() => XmlDocument.Parse("<r>\uD800</r>"));

        // Duplicate expanded attribute name with > 16 ordinary attributes
        var sb = new StringBuilder("<r xmlns:a='urn:dup' xmlns:b='urn:dup'");
        for (int i = 0; i < 18; i++)
            sb.Append(FormattableString.Invariant($" k{i}='v'"));
        sb.Append(" a:dup='1' b:dup='2'/>");
        Assert.Throws<FormatException>(() => XmlDocument.Parse(sb.ToString()));

        // Non-seekable stream at exact maxDocumentBytes and maxDocumentBytes + 1 (sync & async)
        byte[] exactBytes = "<root><x>1</x></root>"u8.ToArray();
        using (var ns = new NonSeekableStream(exactBytes))
        {
            using var doc = XmlDocument.Parse(ns, maxDocumentBytes: exactBytes.Length);
            Assert.Equal("1", doc.RootElement.GetInnerText());
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => XmlDocument.Parse(ns, maxDocumentBytes: exactBytes.Length - 1));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            using var doc = await XmlDocument.ParseAsync(ns, maxDocumentBytes: exactBytes.Length);
            Assert.Equal("1", doc.RootElement.GetInnerText());
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            XmlProcessingException ex = await Assert.ThrowsAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(ns, maxDocumentBytes: exactBytes.Length - 1).AsTask());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }
    }

    [Fact]
    public async Task Concurrent_readonly_navigation_is_thread_safe()
    {
        string xml = "<root xmlns:p='urn:t'>" +
            string.Concat(Enumerable.Range(0, 32).Select(i => FormattableString.Invariant($"<p:e{i} p:a{i}='v{i}'>t{i}</p:e{i}>"))) +
            "</root>";
        using var doc = XmlDocument.Parse(xml);
        Task[] tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int iter = 0; iter < 50; iter++)
            {
                int idx = 0;
                foreach (XmlElementView el in doc.RootElement.EnumerateElements())
                {
                    Assert.Equal(FormattableString.Invariant($"e{idx}"), el.LocalName);
                    Assert.Equal("p", el.Prefix);
                    Assert.Equal("urn:t", el.NamespaceUri);
                    Assert.Equal(FormattableString.Invariant($"v{idx}"), el.GetAttribute(FormattableString.Invariant($"a{idx}"), "urn:t"));
                    Assert.Equal(FormattableString.Invariant($"t{idx}"), el.GetInnerText());
                    idx++;
                }
                Assert.Equal(32, idx);
            }
        })).ToArray();
        await Task.WhenAll(tasks);
    }

    [Fact]
    public void ElementAndAttributeViews_ExposeZeroCopyUtf8SpansOffsetsAndNamespaceUriEquals()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<Root xmlns=\"urn:default\" xmlns:u=\"urn:café:🚀\" u:tag=\"v1\">" +
            "<Empty/>" +
            "<u:Item a=\"\" b='' gt=\"x>y\" >hello</u:Item>" +
            "<LastEmpty a=\"x>y\" b = \"\">body</LastEmpty>" +
            "<Bare xmlns=\"\" />" +
            "</Root>";
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] body = Encoding.UTF8.GetBytes(xml);
        byte[] full = [.. bom, .. body];

        XmlElementView rootView;
        XmlAttributeView attrView;
        using (var doc = XmlDocument.Parse(full))
        {
            rootView = doc.RootElement;

            // NamespaceUriEquals(ReadOnlySpan<byte>) — default, non-ASCII UTF-8, empty, invalid UTF-8
            Assert.True(rootView.NamespaceUriEquals("urn:default"u8));
            Assert.False(rootView.NamespaceUriEquals("urn:other"u8));
            Assert.False(rootView.NamespaceUriEquals(ReadOnlySpan<byte>.Empty));

            // Zero-allocation check on NamespaceUriEquals(ReadOnlySpan<byte>) and RawUtf8Span
            for (int i = 0; i < 40; i++)
            {
                _ = rootView.NamespaceUriEquals("urn:default"u8);
                _ = rootView.RawUtf8Span.Length;
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool eq = rootView.NamespaceUriEquals("urn:default"u8);
            int spanLen = rootView.RawUtf8Span.Length;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(eq);
            Assert.Equal(rootView.RawUtf8Length, spanLen);
            Assert.Equal(0L, allocated);

            // Exact raw UTF-8 span and start-tag end offset on root (with BOM!)
            Assert.Equal(full.AsSpan(rootView.RawUtf8StartOffset, rootView.RawUtf8Length).ToArray(), rootView.RawUtf8Span.ToArray());
            string rootStartTag = Encoding.UTF8.GetString(full.AsSpan(rootView.RawUtf8StartOffset, rootView.StartTagEndOffset - rootView.RawUtf8StartOffset));
            Assert.Equal("<Root xmlns=\"urn:default\" xmlns:u=\"urn:café:🚀\" u:tag=\"v1\">", rootStartTag);

            // Attribute NamespaceUriEquals(ReadOnlySpan<byte>) & chars
            attrView = rootView.EnumerateAttributes().Single();
            Assert.True(attrView.LocalNameEquals("tag"u8));
            Assert.True(attrView.NamespaceUriEquals("urn:café:🚀"u8));
            Assert.True(attrView.NamespaceUriEquals("urn:café:🚀".AsSpan()));
            Assert.False(attrView.NamespaceUriEquals([0xFF, 0xFE])); // Invalid UTF-8 never matches

            XmlElementView[] children = rootView.EnumerateElements().ToArray();
            Assert.Equal(4, children.Length);

            // Self-closing <Empty/>
            Assert.Equal("<Empty/>", Encoding.UTF8.GetString(children[0].RawUtf8Span));
            Assert.Equal(children[0].RawUtf8StartOffset + children[0].RawUtf8Length, children[0].StartTagEndOffset);

            // Non-ASCII namespace URI + empty attrs + '>' inside attr value + trailing whitespace before '>'
            Assert.True(children[1].NamespaceUriEquals("urn:café:🚀"u8));
            Assert.False(children[1].NamespaceUriEquals("urn:café"u8));
            Assert.Equal("<u:Item a=\"\" b='' gt=\"x>y\" >hello</u:Item>", Encoding.UTF8.GetString(children[1].RawUtf8Span));
            string itemStartTag = Encoding.UTF8.GetString(full.AsSpan(children[1].RawUtf8StartOffset, children[1].StartTagEndOffset - children[1].RawUtf8StartOffset));
            Assert.Equal("<u:Item a=\"\" b='' gt=\"x>y\" >", itemStartTag);

            // Non-self-closing element whose LAST attribute is empty (exercises attr.Length == 0 path in StartTagEndOffset)
            Assert.Equal("<LastEmpty a=\"x>y\" b = \"\">body</LastEmpty>", Encoding.UTF8.GetString(children[2].RawUtf8Span));
            string lastEmptyStartTag = Encoding.UTF8.GetString(full.AsSpan(children[2].RawUtf8StartOffset, children[2].StartTagEndOffset - children[2].RawUtf8StartOffset));
            Assert.Equal("<LastEmpty a=\"x>y\" b = \"\">", lastEmptyStartTag);

            // Empty namespace undeclaration + self-closing with space
            Assert.True(children[3].NamespaceUriEquals(ReadOnlySpan<byte>.Empty));
            Assert.False(children[3].NamespaceUriEquals("urn:default"u8));
            Assert.Equal("<Bare xmlns=\"\" />", Encoding.UTF8.GetString(children[3].RawUtf8Span));
            Assert.Equal(children[3].RawUtf8StartOffset + children[3].RawUtf8Length, children[3].StartTagEndOffset);
        }

        // Disposal safety: accessing spans, offsets, or namespace comparisons after Dispose() throws ObjectDisposedException
        Assert.Throws<ObjectDisposedException>(() => _ = rootView.RawUtf8StartOffset);
        Assert.Throws<ObjectDisposedException>(() => _ = rootView.StartTagEndOffset);
        Assert.Throws<ObjectDisposedException>(() => _ = rootView.RawUtf8Span.Length);
        Assert.Throws<ObjectDisposedException>(() => rootView.NamespaceUriEquals("urn:default"u8));
        Assert.Throws<ObjectDisposedException>(() => attrView.NamespaceUriEquals("urn:café:🚀"u8));
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, 5), data.Length - _pos);
            if (take <= 0) return 0;
            data.AsSpan(_pos, take).CopyTo(buffer.AsSpan(offset, take));
            _pos += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public sealed class DomNodeEnvelope
    {
        [XmlElement("sub", Namespace = "urn:p")]
        public XmlElementNode? Sub { get; set; }
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
