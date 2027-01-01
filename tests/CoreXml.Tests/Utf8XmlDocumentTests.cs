using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlDocumentTests
{
    [Test]
    public void Views_use_expanded_names_and_only_return_direct_children()
    {
        using var doc = XmlDocument.Parse(
            "<r xmlns='urn:root' id='root'><p:a p:id='A&amp;B' id='' xmlns:p='urn:leaf'><deep/></p:a><b xmlns=''/><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        root.NamespaceUri.ShouldBe("urn:root");
        root.GetAttribute("id").ShouldBe("root");
        root.GetAttribute("id", "urn:root").ShouldBeNull();
        XmlElementView[] children = root.EnumerateElements().ToArray();
        NUnit.Framework.Assert.That(children.Select(c => c.LocalName), Is.EqualTo(new[] { "a", "b", "c" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        children[0].Prefix.ShouldBe("p");
        children[0].NamespaceUri.ShouldBe("urn:leaf");
        children[0].GetAttribute("id", "urn:leaf").ShouldBe("A&B");
        children[0].GetAttribute("id").ShouldBe("");
        children[0].EnumerateElements().ShouldHaveSingleItem().NamespaceUri.ShouldBe("urn:root");
        children[1].NamespaceUri.ShouldBe("");
        children[2].NamespaceUri.ShouldBe("urn:root");
    }

    [Test]
    public void Raw_subtree_owns_its_bytes_and_excludes_the_prolog_epilog_and_siblings()
    {
        const string subtree = "<p:x a='&#65;'  >a\r\n<!--discard--><?pi discard?><z />b</p:x>";
        const string root = "<r xmlns:p='urn:leaf'>" + subtree + "<y/></r>";
        byte[] bytes = Encoding.UTF8.GetBytes("\uFEFF<?xml version='1.0'?>\n" + root + "<?done?>");
        using var doc = XmlDocument.Parse(bytes, new Utf8XmlReaderOptions { SkipComments = true, SkipProcessingInstructions = true });
        Array.Clear(bytes);
        XmlElementView first = doc.RootElement.EnumerateElements().First();
        Raw(doc.RootElement).ShouldBe(root);
        Raw(first).ShouldBe(subtree);
        Raw(first.EnumerateElements().ShouldHaveSingleItem()).ShouldBe("<z />");
        Raw(doc.RootElement.EnumerateElements().Last()).ShouldBe("<y/>");
        first.GetInnerText().ShouldBe("a\nb");
        first.GetAttribute("a").ShouldBe("A");
        var replay = ParseWritten(first);
        replay.Name.ShouldBe(XName.Get("x", "urn:leaf"));
        replay.Value.ShouldBe("a\nb");
        replay.Nodes().OfType<XComment>().ShouldBeEmpty();
        replay.Nodes().OfType<XProcessingInstruction>().ShouldBeEmpty();
        Span<byte> tooShort = stackalloc byte[1] { 0x42 };
        first.TryCopyRawUtf8(tooShort, out int written).ShouldBeFalse();
        written.ShouldBe(0);
        tooShort[0].ShouldBe((byte)0x42);
    }

    [Test]
    public void Mixed_content_matches_a_separate_reader_and_replays_lexical_events()
    {
        const string xml = "<r>A&amp;B<!--comment--><b><![CDATA[<body>&]]></b><?pi value?>\r\n&#x1F603; tail</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        var expected = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        doc.RootElement.GetInnerText().ShouldBe(expected.Value);
        var output = ParseWritten(doc.RootElement);
        output.Value.ShouldBe(expected.Value);
        output.Nodes().OfType<XComment>().ShouldHaveSingleItem().Value.ShouldBe("comment");
        output.Elements().ShouldHaveSingleItem().Nodes().ShouldHaveSingleItem().ShouldBeOfType<XCData>();
        output.Nodes().OfType<XProcessingInstruction>().ShouldHaveSingleItem().Data.ShouldBe("value");
    }

    [Test]
    public void Replay_preserves_inherited_shadowed_and_value_only_bindings()
    {
        using var doc = XmlDocument.Parse(
            "<outer xmlns='urn:one' xmlns:p='urn:old' xmlns:q='urn:q'><mid xmlns:p='urn:new'><p:x v='q:T'><y/></p:x></mid></outer>"u8);
        XmlElementView child = doc.RootElement.EnumerateElements().ShouldHaveSingleItem().EnumerateElements().ShouldHaveSingleItem();
        var output = ParseWritten(child);
        output.Name.ShouldBe(XName.Get("x", "urn:new"));
        (output.GetNamespaceOfPrefix("q")?.NamespaceName).ShouldBe("urn:q");
        output.Elements().ShouldHaveSingleItem().Name.ShouldBe(XName.Get("y", "urn:one"));
    }

    [Test]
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
        root.Name.ShouldBe(XName.Get("wrapper", "urn:host"));
        root.Elements().ShouldHaveSingleItem().Name.ShouldBe(XName.Get("plain"));
        root.Elements().Elements().ShouldHaveSingleItem().Name.ShouldBe(XName.Get("item"));
    }

    [Test]
    public void Index_growth_and_long_escaped_text_do_not_lose_order()
    {
        string encoded = string.Concat(Enumerable.Repeat("&amp;β", 150));
        string xml = "<r>" + string.Concat(Enumerable.Range(0, 80).Select(i => FormattableString.Invariant($"<i n='{i}'>{encoded}</i>"))) + "</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        doc.RootElement.EnumerateElements().Count().ShouldBe(80);
        doc.RootElement.EnumerateElements().Last().GetAttribute("n").ShouldBe("79");
        doc.RootElement.GetInnerText().ShouldBe(XElement.Parse(xml).Value);
    }

    [Test]
    public void Disposal_invalidates_views_and_lazy_enumeration_but_not_copies()
    {
        var doc = XmlDocument.Parse("<r><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        var children = root.EnumerateElements();
        var child = children.ShouldHaveSingleItem();
        string copy = Raw(child);
        doc.Dispose();
        doc.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=doc.RootElement);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=child.LocalName);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => child.GetInnerText());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => Raw(child));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => children.ToArray());
        copy.ShouldBe("<c/>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _=default(XmlElementView).LocalName);
    }
    [TestCase("<p:root/>")]
    [TestCase("<r xmlns:a='urn:x' xmlns:b='urn:x' a:i='1' b:i='2'/>")]
    [TestCase("<r xmlns:xml='urn:not-xml'/>")]
    [TestCase("<r xmlns:p=''/>")]
    [TestCase("<r><child></r>")]
    [TestCase("<r/><extra/>")]
    [TestCase("<r/>trailing")]
    public void Rejects_malformed_documents_and_invalid_namespace_bindings(string xml) =>
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse(Encoding.UTF8.GetBytes(xml)));

    [Test]
    public void Honors_reader_and_document_limits()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse("<r><x/></r>"u8, new Utf8XmlReaderOptions { MaxDepth = 1 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse("<r x='1'/>"u8, new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse("<long/>"u8, new Utf8XmlReaderOptions { MaxNameLength = 2 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        XmlProcessingException spanEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse("<r/> "u8, maxDocumentBytes: 4));
        spanEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 0));
        using var exact = XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 4);
        exact.RootElement.LocalName.ShouldBe("r");
    }

    [Test]
    public void Reader_edition_controls_supplementary_element_names()
    {
        using var fifth = XmlDocument.Parse("<\U00010000/>"u8);
        fifth.RootElement.LocalName.ShouldBe("\U00010000");
        var fourth = new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse("<\U00010000/>"u8, fourth));
        using var common = XmlDocument.Parse("<shared/>"u8, fourth);
        common.RootElement.LocalName.ShouldBe("shared");
    }

    private static string Raw(XmlElementView view)
    {
        byte[] data = new byte[view.RawUtf8Length];
        view.TryCopyRawUtf8(data, out int written).ShouldBeTrue();
        written.ShouldBe(data.Length);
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

    [Test]
    public void Enumerates_attributes_mixed_nodes_filtered_elements_and_zero_alloc_span_checks()
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p' a='1' p:b='x&amp;y'>lead<!--c--><p:item k='v'><![CDATA[cd]]></p:item><?pi data?> <item/>tail</r>";
        using var doc = XmlDocument.Parse(xml);
        XmlElementView root = doc.RootElement;

        root.Parent.ShouldBeNull();
        root.HasAttributes.ShouldBeTrue();
        root.LocalNameEquals("r"u8).ShouldBeTrue();
        root.LocalNameEquals("r".AsSpan()).ShouldBeTrue();
        root.NamespaceUriEquals("urn:root".AsSpan()).ShouldBeTrue();
        root.LocalNameEquals("other"u8).ShouldBeFalse();

        // EnumerateAttributes excludes xmlns declarations
        var attrs = new List<(string Local, string Prefix, string Ns, string Val)>();
        foreach (XmlAttributeView attr in root.EnumerateAttributes())
            attrs.Add((attr.LocalName, attr.Prefix, attr.NamespaceUri, attr.Value));
        attrs.Count.ShouldBe(2);
        attrs[0].ShouldBe(("a", "", "", "1"));
        attrs[1].ShouldBe(("b", "p", "urn:p", "x&y"));

        XmlAttributeView secondAttr = root.EnumerateAttributes().Last();
        secondAttr.LocalNameEquals("b"u8).ShouldBeTrue();
        secondAttr.ValueEquals("x&y"u8).ShouldBeTrue();
        secondAttr.ValueEquals("x&y".AsSpan()).ShouldBeTrue();
        root.EnumerateAttributes().Skip(1).First().ShouldBe(secondAttr);
        root.TryGetAttribute("b", out string? bVal, "urn:p").ShouldBeTrue();
        bVal.ShouldBe("x&y");
        root.TryGetAttribute("missing", out _).ShouldBeFalse();

        // EnumerateNodes exposes exact mixed-content order
        var nodes = new List<(XmlDomNodeKind Kind, string Target, string Value)>();
        foreach (XmlNodeView node in root.EnumerateNodes())
            nodes.Add((node.Kind, node.Target, node.Value));
        nodes.Count.ShouldBe(7);
        nodes[0].ShouldBe((XmlDomNodeKind.Text, "", "lead"));
        nodes[1].ShouldBe((XmlDomNodeKind.Comment, "", "c"));
        nodes[2].ShouldBe((XmlDomNodeKind.Element, "", "cd"));
        nodes[3].ShouldBe((XmlDomNodeKind.ProcessingInstruction, "pi", "data"));
        nodes[4].ShouldBe((XmlDomNodeKind.Text, "", " "));
        nodes[5].ShouldBe((XmlDomNodeKind.Element, "", ""));
        nodes[6].ShouldBe((XmlDomNodeKind.Text, "", "tail"));

        XmlNodeView elemNode = root.EnumerateNodes().Skip(2).First();
        XmlElementView pItem = elemNode.AsElement();
        pItem.Parent.ShouldBe(root);
        pItem.LocalName.ShouldBe("item");
        pItem.NamespaceUri.ShouldBe("urn:p");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => root.EnumerateNodes().First().AsElement());

        // Filtered element enumeration and TryGetElement
        root.TryGetElement("item", out XmlElementView matched, "urn:p").ShouldBeTrue();
        matched.ShouldBe(pItem);
        (matched == pItem && !(matched != pItem)).ShouldBeTrue();
        root.EnumerateElements("item", "urn:p").ShouldHaveSingleItem();
        root.EnumerateElements("item", "urn:root").ShouldHaveSingleItem();
        root.EnumerateElements("item", "urn:missing").ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _=default(XmlAttributeView).Value);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _=default(XmlNodeView).Kind);
    }

    [Test]
    public async Task Parse_and_ParseAsync_support_memory_sequence_string_stream_and_pipe_without_closing()
    {
        const string xml = "<root xmlns:p='urn:t'><p:child id='7'>hello</p:child></root>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        // ReadOnlyMemory<byte>
        using (var memDoc = XmlDocument.Parse(bytes.AsMemory()))
            memDoc.RootElement.GetInnerText().ShouldBe("hello");

        // Multi-segment ReadOnlySequence<byte>
        var firstSeg = new ByteSegment(bytes.AsMemory(0, 15));
        var lastSeg = firstSeg.Append(bytes.AsMemory(15, 20)).Append(bytes.AsMemory(35));
        var seq = new ReadOnlySequence<byte>(firstSeg, 0, lastSeg, lastSeg.Memory.Length);
        using (var seqDoc = XmlDocument.Parse(seq))
            seqDoc.RootElement.EnumerateElements().First().GetAttribute("id").ShouldBe("7");

        // string
        using (var strDoc = XmlDocument.Parse(xml))
            strDoc.RootElement.LocalName.ShouldBe("root");

        // Sync Stream (leaves stream open)
        using (var ms = new MemoryStream(bytes))
        {
            using var streamDoc = XmlDocument.Parse(ms);
            ms.CanRead.ShouldBeTrue();
            streamDoc.RootElement.GetInnerText().ShouldBe("hello");
        }

        // Async Stream (leaves stream open + respects maxDocumentBytes)
        using (var ms = new MemoryStream(bytes))
        {
            using var asyncStreamDoc = await XmlDocument.ParseAsync(ms);
            ms.CanRead.ShouldBeTrue();
            asyncStreamDoc.RootElement.GetInnerText().ShouldBe("hello");
        }
        using (var overStream = new MemoryStream(bytes))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(overStream, maxDocumentBytes: 10).AsTask());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // Async PipeReader (chunked + leaves PipeReader uncompleted + enforces limit)
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes.AsMemory(0, 18));
        await pipe.Writer.FlushAsync();
        await pipe.Writer.WriteAsync(bytes.AsMemory(18));
        await pipe.Writer.CompleteAsync();
        using (var pipeDoc = await XmlDocument.ParseAsync(pipe.Reader))
            pipeDoc.RootElement.GetInnerText().ShouldBe("hello");
        await pipe.Reader.CompleteAsync();

        var overPipe = new Pipe();
        await overPipe.Writer.WriteAsync(bytes);
        await overPipe.Writer.CompleteAsync();
        XmlProcessingException pipeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(overPipe.Reader, maxDocumentBytes: 10).AsTask());
        pipeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        await overPipe.Reader.CompleteAsync();
    }
    [Test]
    public void Rejects_xml11_declaration_with_typed_failure_kind()
    {
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(
            () => XmlDocument.Parse(Encoding.UTF8.GetBytes("<?xml version='1.1'?><r/>")));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.UnsupportedXmlVersion);
    }

    [Test]
    public void Rejects_non_utf8_declaration() =>
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(
            () => XmlDocument.Parse(Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='ISO-8859-1'?><r/>")));

    [Test]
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
            coreParsed.Name.ShouldBe(XName.Get("sub", "urn:p"));
            (coreParsed.Attribute("attr")?.Value).ShouldBe("v");
            coreParsed.Value.ShouldBe("hi!");
            coreParsed.Nodes().OfType<XComment>().ShouldHaveSingleItem().Value.ShouldBe("c");
        }

        // ToElementNode() -> XmlSerializer round-trip inside a typed wrapper
        XmlElementNode node = sub.ToElementNode();
        var wrapper = new DomNodeEnvelope { Sub = node };
        string serialized = XmlSerializer.Serialize(wrapper);
        var roundTripped = XmlSerializer.Deserialize<DomNodeEnvelope>(serialized);
        (roundTripped?.Sub).ShouldNotBeNull();
        string again = XmlSerializer.Serialize(roundTripped!);
        again.ShouldBe(serialized);
    }

    [Test]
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
            XElement child = parsed.Elements().ShouldHaveSingleItem();
            child.Name.ShouldBe(XName.Get("child", "urn:one"));
            (child.Attribute(XName.Get("k", "urn:two"))?.Value).ShouldBe("v");
            xml.ShouldNotContain("<a:child",Shouldly.Case.Sensitive);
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
            xml.ShouldNotContain("xmlns",Shouldly.Case.Sensitive);
            XElement.Parse(xml).Name.ShouldBe(XName.Get("plain"));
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
            parsed.Name.ShouldBe(XName.Get("wrapper", "urn:host"));
            XElement sub = parsed.Elements().ShouldHaveSingleItem();
            sub.Name.ShouldBe(XName.Get("sub", "urn:p"));
            sub.Elements().ShouldHaveSingleItem().Name.ShouldBe(XName.Get("item"));
        }
    }

    [Test]
    public async Task Rejects_unpaired_surrogates_wide_duplicate_attrs_and_exact_nonseekable_stream_limits()
    {
        // Unpaired UTF-16 surrogate rejected by Parse(string)
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse("<r>\uD800</r>"));

        // Duplicate expanded attribute name with > 16 ordinary attributes
        var sb = new StringBuilder("<r xmlns:a='urn:dup' xmlns:b='urn:dup'");
        for (int i = 0; i < 18; i++)
            sb.Append(FormattableString.Invariant($" k{i}='v'"));
        sb.Append(" a:dup='1' b:dup='2'/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse(sb.ToString()));

        // Non-seekable stream at exact maxDocumentBytes and maxDocumentBytes + 1 (sync & async)
        byte[] exactBytes = "<root><x>1</x></root>"u8.ToArray();
        using (var ns = new NonSeekableStream(exactBytes))
        {
            using var doc = XmlDocument.Parse(ns, maxDocumentBytes: exactBytes.Length);
            doc.RootElement.GetInnerText().ShouldBe("1");
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse(ns, maxDocumentBytes: exactBytes.Length - 1));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            using var doc = await XmlDocument.ParseAsync(ns, maxDocumentBytes: exactBytes.Length);
            doc.RootElement.GetInnerText().ShouldBe("1");
        }
        using (var ns = new NonSeekableStream(exactBytes))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlDocument.ParseAsync(ns, maxDocumentBytes: exactBytes.Length - 1).AsTask());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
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
                    el.LocalName.ShouldBe(FormattableString.Invariant($"e{idx}"));
                    el.Prefix.ShouldBe("p");
                    el.NamespaceUri.ShouldBe("urn:t");
                    el.GetAttribute(FormattableString.Invariant($"a{idx}"), "urn:t").ShouldBe(FormattableString.Invariant($"v{idx}"));
                    el.GetInnerText().ShouldBe(FormattableString.Invariant($"t{idx}"));
                    idx++;
                }
                idx.ShouldBe(32);
            }
        })).ToArray();
        await Task.WhenAll(tasks);
    }

    [Test]
    [NonParallelizable]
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
            rootView.NamespaceUriEquals("urn:default"u8).ShouldBeTrue();
            rootView.NamespaceUriEquals("urn:other"u8).ShouldBeFalse();
            rootView.NamespaceUriEquals(ReadOnlySpan<byte>.Empty).ShouldBeFalse();

            // Zero-allocation check on NamespaceUriEquals(ReadOnlySpan<byte>) and RawUtf8Span
            long minAllocated = long.MaxValue;
            bool eq = false;
            int spanLen = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                for (int i = 0; i < 40; i++)
                {
                    _ = rootView.NamespaceUriEquals("urn:default"u8);
                    _ = rootView.RawUtf8Span.Length;
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                eq = rootView.NamespaceUriEquals("urn:default"u8);
                spanLen = rootView.RawUtf8Span.Length;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (allocated < minAllocated)
                    minAllocated = allocated;
                if (minAllocated == 0L)
                    break;
            }
            eq.ShouldBeTrue();
            spanLen.ShouldBe(rootView.RawUtf8Length);
            minAllocated.ShouldBe(0L);

            // Exact raw UTF-8 span and start-tag end offset on root (with BOM!)
            rootView.RawUtf8Span.ToArray().ShouldBe(full.AsSpan(rootView.RawUtf8StartOffset, rootView.RawUtf8Length).ToArray());
            string rootStartTag = Encoding.UTF8.GetString(full.AsSpan(rootView.RawUtf8StartOffset, rootView.StartTagEndOffset - rootView.RawUtf8StartOffset));
            rootStartTag.ShouldBe("<Root xmlns=\"urn:default\" xmlns:u=\"urn:café:🚀\" u:tag=\"v1\">");

            // Attribute NamespaceUriEquals(ReadOnlySpan<byte>) & chars
            attrView = rootView.EnumerateAttributes().Single();
            attrView.LocalNameEquals("tag"u8).ShouldBeTrue();
            attrView.NamespaceUriEquals("urn:café:🚀"u8).ShouldBeTrue();
            attrView.NamespaceUriEquals("urn:café:🚀".AsSpan()).ShouldBeTrue();
            attrView.NamespaceUriEquals([0xFF, 0xFE]).ShouldBeFalse(); // Invalid UTF-8 never matches

            XmlElementView[] children = rootView.EnumerateElements().ToArray();
            children.Length.ShouldBe(4);

            // Self-closing <Empty/>
            Encoding.UTF8.GetString(children[0].RawUtf8Span).ShouldBe("<Empty/>");
            children[0].StartTagEndOffset.ShouldBe(children[0].RawUtf8StartOffset + children[0].RawUtf8Length);

            // Non-ASCII namespace URI + empty attrs + '>' inside attr value + trailing whitespace before '>'
            children[1].NamespaceUriEquals("urn:café:🚀"u8).ShouldBeTrue();
            children[1].NamespaceUriEquals("urn:café"u8).ShouldBeFalse();
            Encoding.UTF8.GetString(children[1].RawUtf8Span).ShouldBe("<u:Item a=\"\" b='' gt=\"x>y\" >hello</u:Item>");
            string itemStartTag = Encoding.UTF8.GetString(full.AsSpan(children[1].RawUtf8StartOffset, children[1].StartTagEndOffset - children[1].RawUtf8StartOffset));
            itemStartTag.ShouldBe("<u:Item a=\"\" b='' gt=\"x>y\" >");

            // Non-self-closing element whose LAST attribute is empty (exercises attr.Length == 0 path in StartTagEndOffset)
            Encoding.UTF8.GetString(children[2].RawUtf8Span).ShouldBe("<LastEmpty a=\"x>y\" b = \"\">body</LastEmpty>");
            string lastEmptyStartTag = Encoding.UTF8.GetString(full.AsSpan(children[2].RawUtf8StartOffset, children[2].StartTagEndOffset - children[2].RawUtf8StartOffset));
            lastEmptyStartTag.ShouldBe("<LastEmpty a=\"x>y\" b = \"\">");

            // Empty namespace undeclaration + self-closing with space
            children[3].NamespaceUriEquals(ReadOnlySpan<byte>.Empty).ShouldBeTrue();
            children[3].NamespaceUriEquals("urn:default"u8).ShouldBeFalse();
            Encoding.UTF8.GetString(children[3].RawUtf8Span).ShouldBe("<Bare xmlns=\"\" />");
            children[3].StartTagEndOffset.ShouldBe(children[3].RawUtf8StartOffset + children[3].RawUtf8Length);
        }

        // Disposal safety: accessing spans, offsets, or namespace comparisons after Dispose() throws ObjectDisposedException
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = rootView.RawUtf8StartOffset);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = rootView.StartTagEndOffset);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = rootView.RawUtf8Span.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => rootView.NamespaceUriEquals("urn:default"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => attrView.NamespaceUriEquals("urn:café:🚀"u8));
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
