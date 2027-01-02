using System.Buffers;
using System.Text;
using CoreXml.Nodes;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlElementNodePerfTests
{
    private const string CommonRootError =
        "Cannot order XmlElementNode instances that do not share a common root element.";

    private static string WriteWithUtf8XmlWriter(XmlElementNode node, int maxDepth = 128)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writerOptions = new XmlWriterOptions
        {
            MaxDepth = maxDepth,
            NamespaceMode = true,
            LexicalMode = true,
        };
        using (var writer = new Utf8XmlWriter(buffer, writerOptions))
        {
            node.WriteTo(writer);
            writer.Complete();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static XmlElementNode BuildChain(int depth, string? leafText = null)
    {
        var root = new XmlElementNode($"n0");
        XmlElementNode current = root;
        for (int i = 1; i < depth; i++)
        {
            var next = new XmlElementNode($"n{i}");
            current.AppendChild(next);
            current = next;
        }
        if (leafText is not null)
            current.AppendChild(new XmlTextNode(leafText));
        return root;
    }

    [Test]
    public void InDocumentOrder_HandlesEmptyNullsSingleAndDuplicates()
    {
        Array.Empty<XmlElementNode>().InDocumentOrder().ShouldBeEmpty();
        new XmlElementNode[] { null!, null! }.InDocumentOrder().ShouldBeEmpty();

        var single = new XmlElementNode("solo");
        new[] { single }.InDocumentOrder().ShouldBe([single]);

        new XmlElementNode[] { null!, single, single, null! }.InDocumentOrder().ShouldBe([single]);
    }

    [Test]
    public void InDocumentOrder_OrdersAcrossBranchesAncestorsAndMixedLeaves()
    {
        var root = new XmlElementNode("root");
        var a = new XmlElementNode("a");
        var a1 = new XmlElementNode("a1");
        var a2 = new XmlElementNode("a2");
        var b = new XmlElementNode("b");
        var b1 = new XmlElementNode("b1");

        root.AppendChild(new XmlCommentNode("lead"));
        root.AppendChild(a);
        a.AppendChild(new XmlTextNode("t"));
        a.AppendChild(a1);
        a.AppendChild(new XmlCDataNode("c"));
        a.AppendChild(a2);
        root.AppendChild(new XmlProcessingInstructionNode("pi", "data"));
        root.AppendChild(b);
        b.AppendChild(b1);

        var input = new XmlElementNode[] { b1, a2, null!, root, b, a1, a, b1, root };
        input.InDocumentOrder().ShouldBe([root, a, a1, a2, b, b1]);

        var doc = new XmlDocumentNode(root);
        doc.Root.ShouldBeSameAs(root);
        new[] { b1, a2, a1, root }.InDocumentOrder().ShouldBe([root, a1, a2, b1]);
    }

    [Test]
    public void InDocumentOrder_HandlesWideFlatTreeAndDeepSpilledTree()
    {
        var wideRoot = new XmlElementNode("wide");
        const int childCount = 5_000;
        var children = new XmlElementNode[childCount];
        for (int i = 0; i < childCount; i++)
        {
            var child = new XmlElementNode("item");
            children[i] = child;
            wideRoot.AppendChild(child);
        }

        var shuffled = new XmlElementNode[childCount];
        for (int i = 0; i < childCount; i++)
            shuffled[i] = children[childCount - 1 - i];

        shuffled.InDocumentOrder().ShouldBe(children);

        // Depth 80 triggers InlineStack<T> inline->heap spill and multiple resizes.
        const int deepCount = 80;
        var chain = new List<XmlElementNode>(deepCount);
        var deepRoot = new XmlElementNode("d0");
        chain.Add(deepRoot);
        XmlElementNode cur = deepRoot;
        for (int i = 1; i < deepCount; i++)
        {
            var next = new XmlElementNode($"d{i}");
            chain.Add(next);
            cur.AppendChild(next);
            cur = next;
        }

        var reversed = chain.AsEnumerable().Reverse().ToList();
        reversed.InDocumentOrder().ShouldBe(chain);
    }

    [Test]
    public void InDocumentOrder_ThrowsOnDisconnectedTrees()
    {
        var root1 = new XmlElementNode("r1");
        var child1 = new XmlElementNode("c1");
        root1.AppendChild(child1);
        var root2 = new XmlElementNode("r2");

        Should.Throw<InvalidOperationException>(() => new[] { child1, root2 }.InDocumentOrder().ToList())
            .Message.ShouldBe(CommonRootError);

        var doc1 = new XmlDocumentNode(new XmlElementNode("docA"));
        var doc2 = new XmlDocumentNode(new XmlElementNode("docB"));
        Should.Throw<InvalidOperationException>(() => new[] { doc1.Root!, doc2.Root! }.InDocumentOrder().ToList())
            .Message.ShouldBe(CommonRootError);
    }

    [Test]
    public void GetInnerText_ShortCircuitsLeavesAndSpillsDeepTrees()
    {
        new XmlElementNode("empty").GetInnerText().ShouldBe(string.Empty);

        var singleText = new XmlElementNode("t");
        singleText.AppendChild(new XmlTextNode("hello"));
        singleText.GetInnerText().ShouldBe("hello");

        var singleCData = new XmlElementNode("cd");
        singleCData.AppendChild(new XmlCDataNode("<raw>"));
        singleCData.GetInnerText().ShouldBe("<raw>");

        var singleComment = new XmlElementNode("cm");
        singleComment.AppendChild(new XmlCommentNode("ignored"));
        singleComment.GetInnerText().ShouldBe(string.Empty);

        var singlePi = new XmlElementNode("pi");
        singlePi.AppendChild(new XmlProcessingInstructionNode("target", "ignored"));
        singlePi.GetInnerText().ShouldBe(string.Empty);

        // Mixed content exercising leaf element short-circuits (text, cdata, comment, pi, empty).
        var mixed = new XmlElementNode("root");
        mixed.AppendChild(new XmlTextNode("A"));
        var leafT = new XmlElementNode("lt");
        leafT.AppendChild(new XmlTextNode("B"));
        mixed.AppendChild(leafT);
        var leafCd = new XmlElementNode("lcd");
        leafCd.AppendChild(new XmlCDataNode("C"));
        mixed.AppendChild(leafCd);
        var leafCm = new XmlElementNode("lcm");
        leafCm.AppendChild(new XmlCommentNode("x"));
        mixed.AppendChild(leafCm);
        var leafPi = new XmlElementNode("lpi");
        leafPi.AppendChild(new XmlProcessingInstructionNode("t", "x"));
        mixed.AppendChild(leafPi);
        mixed.AppendChild(new XmlElementNode("emptyChild"));
        mixed.AppendChild(BuildChain(9, "D"));
        mixed.GetInnerText().ShouldBe("ABCD");

        BuildChain(8, "inline").GetInnerText().ShouldBe("inline");
        BuildChain(9, "spill").GetInnerText().ShouldBe("spill");
        BuildChain(64, "deep").GetInnerText().ShouldBe("deep");
    }

    [Test]
    public void Clone_AndGetSubtreeDepth_PreserveStructureDepthAndNamespaces()
    {
        var root = new XmlElementNode("root", "urn:root");
        root.SetAttribute(new XmlAttributeNode("id", "1"));
        var child = new XmlElementNode("child", "urn:child", "c");
        child.SetAttribute(new XmlAttributeNode("attr", "val", "urn:attr", "a"));
        child.AppendChild(new XmlTextNode("text"));
        child.AppendChild(new XmlCDataNode("cd"));
        child.AppendChild(new XmlCommentNode("cm"));
        child.AppendChild(new XmlProcessingInstructionNode("pi", "d"));
        child.AppendChild(BuildChain(12, "leaf"));
        root.AppendChild(child);

        XmlElementNode clone = root.Clone();
        clone.ShouldNotBeSameAs(root);
        XmlNode.DeepEquals(root, clone).ShouldBeTrue();
        clone.GetSubtreeDepth(100).ShouldBe(root.GetSubtreeDepth(100));

        // Mutating original must not affect clone.
        root.AppendChild(new XmlElementNode("extra"));
        XmlNode.DeepEquals(root, clone).ShouldBeFalse();

        // Attached subtree clone retains effective ancestor namespace scope.
        XmlElementNode childClone = child.Clone();
        childClone.Parent.ShouldBeNull();
        XmlNode.DeepEquals(child, childClone).ShouldBeTrue();

        // Depth boundary 8 -> 9 -> 60 (triggers InlineStack spill).
        BuildChain(8).GetSubtreeDepth(100).ShouldBe(8);
        BuildChain(9).GetSubtreeDepth(100).ShouldBe(9);
        BuildChain(60).GetSubtreeDepth(100).ShouldBe(60);

        // Early limit exit must not cache a truncated depth (append at leaf to invalidate whole ancestor chain).
        var deep = BuildChain(20);
        XmlElementNode tail = deep;
        while (tail.ChildNodes.Count > 0)
            tail = (XmlElementNode)tail.ChildNodes[0];
        tail.AppendChild(new XmlElementNode("leaf"));
        deep.GetSubtreeDepth(5).ShouldBeGreaterThan(5);
        deep.GetSubtreeDepth(100).ShouldBe(21);

        // Wide flat tree (1,500 siblings) stays at depth 2 with stack depth 1.
        var wide = new XmlElementNode("wide");
        for (int i = 0; i < 1_500; i++)
            wide.AppendChild(new XmlElementNode("s"));
        wide.GetSubtreeDepth(1).ShouldBe(2);
        wide.GetSubtreeDepth(10).ShouldBe(2);
    }

    [Test]
    public void WriteTo_Utf8XmlWriter_MatchesToXmlStringAcrossDepthsAndNamespaces()
    {
        var empty = new XmlElementNode("empty");
        string emptyUtf8 = WriteWithUtf8XmlWriter(empty);
        XmlNode.DeepEquals(XmlElementNode.Parse(emptyUtf8), empty).ShouldBeTrue();

        var root = new XmlElementNode("root", "urn:default");
        root.SetAttribute(new XmlAttributeNode("k", "v"));
        root.AppendChild(new XmlTextNode("hello & <world>"));
        root.AppendChild(new XmlCDataNode("<raw/>"));
        root.AppendChild(new XmlCommentNode("note"));
        root.AppendChild(new XmlProcessingInstructionNode("target", "data"));
        root.AppendChild(new XmlElementNode("emptyChild", "urn:default"));
        var sub = new XmlElementNode("sub", "urn:sub", "p");
        sub.AppendChild(BuildChain(15, "deep"));
        root.AppendChild(sub);

        string utf8Xml = WriteWithUtf8XmlWriter(root);
        XmlElementNode roundTripped = XmlElementNode.Parse(Encoding.UTF8.GetBytes(utf8Xml));
        XmlNode.DeepEquals(roundTripped, root).ShouldBeTrue();

        XmlElementNode fromToXmlString = XmlElementNode.Parse(root.ToXmlString());
        XmlNode.DeepEquals(fromToXmlString, root).ShouldBeTrue();
    }

    [Test]
    public void Parse_FastUtf8Path_MatchesStringParseAcrossValidConstructs()
    {
        string[] samples =
        [
            "<r/>",
            "<?xml version=\"1.0\"?><r/>",
            "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<!--pre--><?pi v?><r a=\"1\" b=\"2\" c=\"3\" d=\"4\" e=\"5\" f=\"6\"/>\n<!--post--><?pi2?>\n",
            "<r a=\"1\" xmlns=\"urn:x\"><c/><d xmlns=\"\"><e/></d><f xmlns=\"urn:x\"/></r>",
            "<r>a&amp;b&lt;c&gt;&#x31;&#x1F600;\r\nline2<![CDATA[raw]]><!--cm--><?t d?></r>",
            "<n0><n1><n2><n3><n4><n5><n6><n7><n8><n9><n10>ok</n10></n9></n8></n7></n6></n5></n4></n3></n2></n1></n0>",
        ];

        foreach (string xml in samples)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(xml);
            XmlElementNode expected = XmlElementNode.Parse(xml);
            XmlElementNode actualBytes = XmlElementNode.Parse(bytes);
            XmlNode.DeepEquals(actualBytes, expected).ShouldBeTrue($"byte mismatch for: {xml}");

            using var stream = new MemoryStream(bytes, writable: false);
            XmlElementNode actualStream = XmlElementNode.Parse(stream);
            XmlNode.DeepEquals(actualStream, expected).ShouldBeTrue($"stream mismatch for: {xml}");
        }

        // UTF-8 BOM prefix
        byte[] bomBytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<r xmlns=\"urn:b\">bom</r>")];
        XmlElementNode bomNode = XmlElementNode.Parse(bomBytes);
        bomNode.NamespaceUri.ShouldBe("urn:b");
        bomNode.GetInnerText().ShouldBe("bom");
    }

    [Test]
    public void Parse_FallbacksAndQuotas_PreserveExactBehavior()
    {
        // Prefixed elements/attributes, xmlns:p, xml:space, xml:lang
        const string prefixedXml = "<p:root xmlns:p=\"urn:p\" xml:space=\"preserve\" xml:lang=\"en\" p:a=\"1\">  hi  </p:root>";
        XmlNode.DeepEquals(
            XmlElementNode.Parse(Encoding.UTF8.GetBytes(prefixedXml)),
            XmlElementNode.Parse(prefixedXml)).ShouldBeTrue();

        // AllowDtd = true internal entity expansion
        const string dtdXml = "<!DOCTYPE r [<!ENTITY e 'expanded'>]><r>&e;</r>";
        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        XmlElementNode.Parse(Encoding.UTF8.GetBytes(dtdXml), dtdOpts).GetInnerText().ShouldBe("expanded");

        // AllowDtd = false prolog DOCTYPE -> DtdProhibited
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(Encoding.UTF8.GetBytes(dtdXml)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        // Misplaced DOCTYPE inside element falls back cleanly and rejects
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r><!DOCTYPE r []></r>"u8));

        // MaxDepth boundary
        var depthOpts = new XmlSerializerOptions { MaxDepth = 2 };
        XmlElementNode.Parse("<r><c/></r>"u8, depthOpts).LocalName.ShouldBe("r");
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r><c><d/></c></r>"u8, depthOpts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // MaxCharactersInDocument boundary (including markup-heavy and multibyte UTF-8)
        var sizeOpts = new XmlSerializerOptions { MaxCharactersInDocument = 10 };
        XmlElementNode.Parse("<r>123</r>"u8, sizeOpts).GetInnerText().ShouldBe("123");
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r>      </r>"u8, sizeOpts));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(Encoding.UTF8.GetBytes("<r>1234</r>"), sizeOpts));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(Encoding.UTF8.GetBytes("<r>\U0001F600\U0001F600</r>"), sizeOpts));

        // 256 ordinary attributes + xmlns succeeds; 257 ordinary attributes throws MaxAttributesExceeded
        var okAttrs = new StringBuilder("<r xmlns=\"urn:a\"");
        for (int i = 0; i < 256; i++)
            okAttrs.Append(" a").Append(i).Append("=\"v\"");
        okAttrs.Append("/>");
        XmlElementNode.Parse(Encoding.UTF8.GetBytes(okAttrs.ToString())).Attributes.Count.ShouldBe(256);

        var tooManyAttrs = new StringBuilder("<r");
        for (int i = 0; i < 257; i++)
            tooManyAttrs.Append(" a").Append(i).Append("=\"v\"");
        tooManyAttrs.Append("/>");
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(Encoding.UTF8.GetBytes(tooManyAttrs.ToString())))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // >4096-byte element name throws MaxNameLengthExceeded
        string longName = new('a', 4097);
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(Encoding.UTF8.GetBytes($"<{longName}/>")))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        // Xml10Edition.Fourth
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        XmlElementNode.Parse("<r>4e</r>"u8, fourthOpts).GetInnerText().ShouldBe("4e");

        // XmlVersion.Xml11
        var v11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        XmlElementNode.Parse("<?xml version=\"1.1\"?><r>11</r>"u8, v11Opts).GetInnerText().ShouldBe("11");

        // UTF-16 LE BOM fallback
        byte[] utf16Bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<r>u16</r>")];
        XmlElementNode.Parse(utf16Bytes).GetInnerText().ShouldBe("u16");

        // Latin-1 fallback
        var latin1Opts = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        byte[] latin1Bytes = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><r>caf\u00e9</r>");
        XmlElementNode.Parse(latin1Bytes, latin1Opts).GetInnerText().ShouldBe("caf\u00e9");

        // Invalid / malformed / reserved cases all throw XmlProcessingException
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r xmlns=\"http://www.w3.org/2000/xmlns/\"/>"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r xmlns=\"http://www.w3.org/XML/1998/namespace\"/>"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r a=\"1\" a=\"2\"/>"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r><c></r>"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<a/><b/>"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<r/>trailing"u8));
        Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse("<?a:b data?><r/>"u8));
    }
}
