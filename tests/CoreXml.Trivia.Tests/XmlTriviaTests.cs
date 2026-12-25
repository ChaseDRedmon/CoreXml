using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Trivia;
using Xunit;

namespace CoreXml.Trivia.Tests;

public sealed class XmlTriviaTests
{
    private const string RichDocument =
        "<?xml version='1.0'  encoding=\"UTF-8\"  standalone='yes' ?>\r\n" +
        "<!-- prolog comment -->\n" +
        "<?xml-stylesheet type=\"text/xsl\" href=\"style.xsl\"?>\r\n" +
        "<root xmlns:p=\"urn:example:p\"\r\n" +
        "      a = 'single &amp; &#38; &#x26; &lt; &gt; &quot; &apos;'\n" +
        "      p:b=\"double\r\nline\ttab\" >\r\n" +
        "  <!-- inner comment -->\n" +
        "  <?pi-target   some   data ?>\r\n" +
        "  <empty/>\n" +
        "  <explicit-empty></explicit-empty>\r\n" +
        "  <text>hello &amp; &#38; &#x26; &lt;world&gt;\r\nsecond line</text>\n" +
        "  <cd><![CDATA[raw <markup> & ]]]]><![CDATA[> end]]></cd>\r\n" +
        "  <spaced   attr1=\"1\"   attr2='2'   />\n" +
        "</root>\r\n" +
        "<!-- epilog comment -->\n" +
        "<?end-pi?>\n";

    [Fact]
    public void RoundTrip_WithoutBom_IsByteForByteIdentical()
    {
        byte[] input = Encoding.UTF8.GetBytes(RichDocument);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);

        Assert.False(doc.HasUtf8Bom);
        Assert.True(doc.BomSpan.IsEmpty);
        Assert.Equal(input, doc.ToUtf8Bytes());
        Assert.Equal(RichDocument, doc.ToXmlString());

        var buffer = new ArrayBufferWriter<byte>();
        doc.Save(buffer);
        Assert.Equal(input, buffer.WrittenSpan.ToArray());

        // Patcher with zero edits must also be byte-for-byte identical.
        Assert.Equal(input, new XmlSpanPatcher(doc).ToUtf8Bytes());
    }

    [Fact]
    public void RoundTrip_WithUtf8Bom_PreservesBomBytes()
    {
        byte[] body = Encoding.UTF8.GetBytes(RichDocument);
        byte[] input = [0xEF, 0xBB, 0xBF, .. body];

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        Assert.True(doc.HasUtf8Bom);
        Assert.Equal(new XmlTriviaSpan(0, 3), doc.BomSpan);
        Assert.Equal(input, doc.ToUtf8Bytes());
        Assert.Equal(RichDocument, doc.ToXmlString());

        byte[] patched = new XmlSpanPatcher(doc).ToUtf8Bytes();
        Assert.Equal(input, patched);
        Assert.Equal([0xEF, 0xBB, 0xBF], patched[..3]);
    }

    [Fact]
    public void RoundTrip_ParseFromStringAndReadOnlyMemory_IsImmutableAndExact()
    {
        byte[] mutable = Encoding.UTF8.GetBytes("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        byte[] snapshot = mutable.ToArray();

        XmlTriviaDocument fromMemory = XmlTriviaDocument.Parse(mutable.AsMemory());
        mutable[0] = (byte)'X'; // Caller mutation after Parse must not corrupt document.
        Assert.Equal(snapshot, fromMemory.ToUtf8Bytes());

        XmlTriviaDocument fromString = XmlTriviaDocument.Parse(RichDocument);
        Assert.Equal(Encoding.UTF8.GetBytes(RichDocument), fromString.ToUtf8Bytes());
    }

    [Fact]
    public void NodeSpans_CoverEveryInputByteWithoutGapsOrOverlaps()
    {
        byte[] body = Encoding.UTF8.GetBytes(RichDocument);
        byte[] input = [0xEF, 0xBB, 0xBF, .. body];
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);

        int cursor = 0;
        Assert.Equal(cursor, doc.BomSpan.Start);
        cursor = doc.BomSpan.End;

        foreach (XmlTriviaNode node in doc.PrologNodes)
        {
            Assert.Equal(cursor, node.FullSpan.Start);
            cursor = node.FullSpan.End;
        }

        Assert.Equal(cursor, doc.Root.FullSpan.Start);
        VerifyElementPartition(doc.Root);
        cursor = doc.Root.FullSpan.End;

        foreach (XmlTriviaNode node in doc.EpilogNodes)
        {
            Assert.Equal(cursor, node.FullSpan.Start);
            cursor = node.FullSpan.End;
        }

        Assert.Equal(input.Length, cursor);
    }

    private static void VerifyElementPartition(XmlTriviaElement element)
    {
        int openCursor = element.OpenTagSpan.Start + 1; // skip '<'
        Assert.Equal(openCursor, element.NameSpan.Start);
        openCursor = element.NameSpan.End;

        foreach (XmlTriviaAttribute attr in element.Attributes)
        {
            Assert.Equal(openCursor, attr.FullSpan.Start);
            Assert.Equal(attr.FullSpan.Start, attr.LeadingTriviaSpan.Start);
            Assert.Equal(attr.LeadingTriviaSpan.End, attr.NameSpan.Start);
            Assert.Equal(attr.NameSpan.End, attr.EqualsTriviaSpan.Start);
            Assert.Equal(attr.EqualsTriviaSpan.End, attr.ValueWithQuotesSpan.Start);
            Assert.Equal(attr.ValueWithQuotesSpan.Start + 1, attr.RawValueSpan.Start);
            Assert.Equal(attr.ValueWithQuotesSpan.End - 1, attr.RawValueSpan.End);
            Assert.Equal(attr.ValueWithQuotesSpan.End, attr.FullSpan.End);
            openCursor = attr.FullSpan.End;
        }

        Assert.Equal(openCursor, element.OpenTagClosingTriviaSpan.Start);
        int closeMarkerLen = element.IsSelfClosing ? 2 : 1;
        Assert.Equal(element.OpenTagSpan.End - closeMarkerLen, element.OpenTagClosingTriviaSpan.End);

        if (element.IsSelfClosing)
        {
            Assert.True(element.ContentSpan.IsEmpty);
            Assert.True(element.CloseTagSpan.IsEmpty);
            Assert.Empty(element.Children);
            Assert.Equal(element.OpenTagSpan, element.FullSpan);
            return;
        }

        int childCursor = element.OpenTagSpan.End;
        Assert.Equal(childCursor, element.ContentSpan.Start);
        foreach (XmlTriviaNode child in element.Children)
        {
            Assert.Equal(childCursor, child.FullSpan.Start);
            if (child is XmlTriviaElement childElement)
            {
                VerifyElementPartition(childElement);
            }

            childCursor = child.FullSpan.End;
        }

        Assert.Equal(childCursor, element.ContentSpan.End);
        Assert.Equal(element.ContentSpan.End, element.CloseTagSpan.Start);
        Assert.Equal(element.CloseTagSpan.End, element.FullSpan.End);
    }

    [Fact]
    public void Metadata_DeclarationAttributesEntitiesAndSelfClosingAreAccurate()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(RichDocument);

        Assert.NotNull(doc.Declaration);
        Assert.Equal("1.0", doc.Declaration!.Version);
        Assert.Equal('\'', doc.Declaration.VersionQuoteChar);
        Assert.Equal("UTF-8", doc.Declaration.Encoding);
        Assert.Equal('"', doc.Declaration.EncodingQuoteChar);
        Assert.Equal("yes", doc.Declaration.Standalone);
        Assert.Equal('\'', doc.Declaration.StandaloneQuoteChar);

        XmlTriviaAttribute attrA = doc.Root.GetAttribute("a")!;
        Assert.Equal('\'', attrA.QuoteChar);
        Assert.Equal("single &amp; &#38; &#x26; &lt; &gt; &quot; &apos;", attrA.RawValue);
        Assert.Equal("single & & & < > \" '", attrA.DecodedValue);
        Assert.Equal(" = ", attrA.EqualsTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("\r\n      ", attrA.LeadingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));

        XmlTriviaAttribute attrB = doc.Root.GetAttribute("p:b"u8)!;
        Assert.Equal("p", attrB.Prefix);
        Assert.Equal("b", attrB.LocalName);
        Assert.Equal('"', attrB.QuoteChar);
        Assert.Equal("double\r\nline\ttab", attrB.RawValue);
        Assert.Equal("double line tab", attrB.DecodedValue);

        XmlTriviaElement empty = doc.Root.Element("empty")!;
        XmlTriviaElement explicitEmpty = doc.Root.Element("explicit-empty")!;
        Assert.True(empty.IsSelfClosing);
        Assert.False(explicitEmpty.IsSelfClosing);
        Assert.Equal("<empty/>", empty.GetRawXml());
        Assert.Equal("<explicit-empty></explicit-empty>", explicitEmpty.GetRawXml());

        XmlTriviaElement textEl = doc.Root.Element("text")!;
        var textNode = Assert.IsType<XmlTriviaText>(Assert.Single(textEl.Children));
        Assert.Equal("hello &amp; &#38; &#x26; &lt;world&gt;\r\nsecond line", textNode.RawValue);
        Assert.Equal("hello & & & <world>\nsecond line", textNode.DecodedValue);

        XmlTriviaComment comment = doc.PrologNodes.OfType<XmlTriviaComment>().Single();
        Assert.Equal(" prolog comment ", comment.Value);

        XmlTriviaProcessingInstruction pi = doc.PrologNodes.OfType<XmlTriviaProcessingInstruction>().Single();
        Assert.Equal("xml-stylesheet", pi.Target);
        Assert.Equal("type=\"text/xsl\" href=\"style.xsl\"", pi.Data);
    }

    [Fact]
    public void Patch_ReplaceAttributeValue_IsMinimalDiffPreservingQuoteAndTrivia()
    {
        const string input =
            "<?xml version='1.0' encoding='utf-8'?>\r\n" +
            "<Project Sdk = 'Microsoft.NET.Sdk'  ToolsVersion=\"15.0\">\r\n" +
            "  <!-- keep me &amp; &#x26; -->\r\n" +
            "  <ItemGroup>\r\n" +
            "    <PackageReference Include=\"Foo\" Version=\"1.0.0\" />\r\n" +
            "    <PackageReference Include=\"Bar\" Version='2.0.0'/>\r\n" +
            "  </ItemGroup>\r\n" +
            "</Project>\r\n";

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement bar = doc.Root.Descendants("PackageReference").ElementAt(1);
        XmlTriviaAttribute version = bar.GetAttribute("Version")!;

        byte[] originalBytes = Encoding.UTF8.GetBytes(input);
        byte[] patchedBytes = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(version, "2.1.0 & 'quoted'")
            .ToUtf8Bytes();

        string expected = input.Replace("Version='2.0.0'", "Version='2.1.0 &amp; &apos;quoted&apos;'", StringComparison.Ordinal);
        Assert.Equal(expected, Encoding.UTF8.GetString(patchedBytes));

        // Verify exact prefix and suffix byte identity around RawValueSpan.
        Assert.True(originalBytes.AsSpan(0, version.RawValueSpan.Start).SequenceEqual(patchedBytes.AsSpan(0, version.RawValueSpan.Start)));
        int origTailLen = originalBytes.Length - version.RawValueSpan.End;
        Assert.True(originalBytes.AsSpan(version.RawValueSpan.End, origTailLen).SequenceEqual(patchedBytes.AsSpan(patchedBytes.Length - origTailLen, origTailLen)));
    }

    [Fact]
    public void Patch_SetAttribute_ReplacesExistingOrAppendsNew()
    {
        const string input = "<root>\n  <a x='1' />\n  <b/>\n</root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement a = doc.Root.Element("a")!;
        XmlTriviaElement b = doc.Root.Element("b")!;

        string patched = new XmlSpanPatcher(doc)
            .SetAttribute(a, "x", "2")
            .SetAttribute(b, "y", "a<b&\"c\"")
            .ToXmlString();

        Assert.Equal("<root>\n  <a x='2' />\n  <b y=\"a&lt;b&amp;&quot;c&quot;\"/>\n</root>", patched);
    }

    [Fact]
    public void Patch_RemoveAttribute_PreservesSurroundingFormatting()
    {
        const string input = "<root a=\"1\" b='2' c=\"3\" />";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaAttribute b = doc.Root.GetAttribute("b")!;

        string patched = new XmlSpanPatcher(doc)
            .RemoveAttribute(b)
            .ToXmlString();

        Assert.Equal("<root a=\"1\" c=\"3\" />", patched);
    }

    [Fact]
    public void Patch_ReplaceElementText_HandlesNormalAndSelfClosingElements()
    {
        const string input = "<root>\r\n  <v>1.0.0</v>\r\n  <e attr='x'/>\r\n</root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement v = doc.Root.Element("v")!;
        XmlTriviaElement e = doc.Root.Element("e")!;

        string patched = new XmlSpanPatcher(doc)
            .ReplaceElementText(v, "1.0.1 & <beta>")
            .ReplaceElementText(e, "filled")
            .ToXmlString();

        Assert.Equal("<root>\r\n  <v>1.0.1 &amp; &lt;beta&gt;</v>\r\n  <e attr='x'>filled</e>\r\n</root>", patched);
    }

    [Fact]
    public void Patch_InsertBeforeAfterAndRemoveElement_WorkWithExactTrivia()
    {
        const string input = "<root>\n  <a/>\n  <b>text</b>\n  <c/>\n</root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement a = doc.Root.Element("a")!;
        XmlTriviaElement b = doc.Root.Element("b")!;
        XmlTriviaElement c = doc.Root.Element("c")!;

        string patched = new XmlSpanPatcher(doc)
            .InsertElementBefore(a, "<first/>")
            .InsertElementAfter(b, "<after-b>ok</after-b>")
            .RemoveElement(c)
            .ToXmlString();

        Assert.Equal("<root>\n  <first/><a/>\n  <b>text</b><after-b>ok</after-b>\n  \n</root>", patched);
    }

    [Fact]
    public void Security_AllowDtdIsAlwaysFalse_AndDtdIsRejected()
    {
        XmlTriviaOptions options = default;
        Assert.False(options.AllowDtd);

        const string dtdXml = "<!DOCTYPE root [ <!ENTITY xxe \"boom\"> ]><root>&xxe;</root>";
        XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => XmlTriviaDocument.Parse(dtdXml));
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, ex.FailureKind);

        // DTD injection via InsertElementAfter / InsertElementBefore must also fail closed.
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;
        var patcher = new XmlSpanPatcher(doc);
        XmlProcessingException fragEx = Assert.Throws<XmlProcessingException>(() => patcher.InsertElementAfter(item, dtdXml));
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, fragEx.FailureKind);
    }

    [Fact]
    public void Security_Quotas_EnforceMaxDepthMaxAttributesAndMaxInputBytes()
    {
        XmlProcessingException depthEx = Assert.Throws<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<a><b><c/></b></a>", new XmlTriviaOptions { MaxDepth = 2 }));
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, depthEx.FailureKind);

        XmlProcessingException attrEx = Assert.Throws<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<a x='1' y='2' z='3'/>", new XmlTriviaOptions { MaxAttributes = 2 }));
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, attrEx.FailureKind);

        XmlProcessingException sizeEx = Assert.Throws<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<root>0123456789</root>"u8, new XmlTriviaOptions { MaxInputBytes = 10 }));
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, sizeEx.FailureKind);
    }

    [Fact]
    public void FailClosed_InvalidUtf8AndBomMismatch_AreRejected()
    {
        byte[] invalidUtf8 = [(byte)'<', (byte)'r', (byte)'>', 0xFF, 0xFE, (byte)'<', (byte)'/', (byte)'r', (byte)'>'];
        Assert.ThrowsAny<Exception>(() => XmlTriviaDocument.Parse(invalidUtf8));

        byte[] utf16Bom = [0xFF, 0xFE, (byte)'<', 0x00, (byte)'r', 0x00, (byte)'/', 0x00, (byte)'>', 0x00];
        Assert.Throws<NotSupportedException>(() => XmlTriviaDocument.Parse(utf16Bom));

        byte[] utf8BomWithUtf16Decl = [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\" encoding=\"UTF-16\"?><r/>"u8];
        Assert.Throws<NotSupportedException>(() => XmlTriviaDocument.Parse(utf8BomWithUtf16Decl));
    }

    [Fact]
    public void FailClosed_DuplicateAttributeMalformedFragmentAndOverlappingEdits_AreRejected()
    {
        Assert.Throws<FormatException>(() => XmlTriviaDocument.Parse("<root a='1' a='2'/>"));

        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item a='1'>hello</item><other/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;
        XmlTriviaAttribute attrA = item.GetAttribute("a")!;

        // Overlapping edits must throw immediately.
        var p1 = new XmlSpanPatcher(doc).ReplaceAttributeValue(attrA, "2");
        Assert.Throws<InvalidOperationException>(() => p1.ReplaceAttributeValue(attrA, "3"));
        Assert.Throws<InvalidOperationException>(() => p1.RemoveAttribute(attrA));
        Assert.Throws<InvalidOperationException>(() => p1.RemoveElement(item));

        var p2 = new XmlSpanPatcher(doc).ReplaceElementText(item, "new");
        Assert.Throws<InvalidOperationException>(() => p2.RemoveElement(item));

        // Duplicate new attribute name via SetAttribute must throw.
        var p3 = new XmlSpanPatcher(doc).SetAttribute(item, "newAttr", "1");
        Assert.Throws<InvalidOperationException>(() => p3.SetAttribute(item, "newAttr", "2"));

        // Invalid attribute name / markup injection in SetAttribute must throw.
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(item, "bad\" name", "1"));

        // Malformed fragment / XML declaration / whitespace-only fragment / root sibling must throw.
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<unclosed>"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<?xml version='1.0'?><x/>"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "   "));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "just text"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<x a='1' a='2'/>"));
        Assert.Throws<InvalidOperationException>(() => new XmlSpanPatcher(doc).InsertElementAfter(doc.Root, "<x/>"));
        Assert.Throws<InvalidOperationException>(() => new XmlSpanPatcher(doc).InsertElementBefore(doc.Root, "<x/>"));
        Assert.Throws<InvalidOperationException>(() => new XmlSpanPatcher(doc).RemoveElement(doc.Root));

        // Cross-document node rejection.
        XmlTriviaDocument otherDoc = XmlTriviaDocument.Parse("<root><item/></root>");
        Assert.Throws<ArgumentException>(() => new XmlSpanPatcher(doc).RemoveElement(otherDoc.Root.Element("item")!));

        // Invalid XML control character in replacement value must throw.
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).ReplaceElementText(item, "bad\0text"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).ReplaceAttributeValue(attrA, "bad\u0007value"));
    }

    [Fact]
    public void Patch_SetAttributeAndReplaceElementTextOnSameSelfClosingElement_ProducesValidXml()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;

        string patched = new XmlSpanPatcher(doc)
            .SetAttribute(item, "id", "42")
            .ReplaceElementText(item, "hello")
            .ToXmlString();

        Assert.Equal("<root><item id=\"42\">hello</item></root>", patched);
        Assert.Equal("hello", XmlTriviaDocument.Parse(patched).Root.Element("item")!.GetInnerText());
    }

    [Fact]
    public void RoundTrip_UnicodeAndEmoji_PreservesExactUtf8ByteSpans()
    {
        const string input = "<root label=\"日本語 🚀 café\"><!-- Ω --><item>Привет мир 🎉</item></root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8);

        Assert.Equal(utf8, doc.ToUtf8Bytes());
        Assert.Equal("日本語 🚀 café", doc.Root.GetAttribute("label")!.DecodedValue);
        Assert.Equal("Привет мир 🎉", doc.Root.Element("item")!.GetInnerText());
        Assert.Equal(" Ω ", doc.Root.Children.OfType<XmlTriviaComment>().Single().Value);
    }

    [Fact]
    public void Xml11_NelAndLsWhitespaceAndRestrictedCharEscaping_RoundTripCleanly()
    {
        // U+0085 (NEL, C2 85) and U+2028 (LS, E2 80 A8) as XML 1.1 line-end separators in content, tags, and PI.
        // XML declarations themselves only permit ASCII XML whitespace per XML 1.1 §2.11.
        var options = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        Assert.Throws<FormatException>(() => XmlTriviaDocument.Parse("<?xml\u0085version='1.1'?><r/>", options));

        string xml11 =
            "<?xml version='1.1' encoding='UTF-8'?>\u0085" +
            "<root\u0085a='1'\u2028b='2'>\u2028" +
            "<?pi\u0085payload?>\u0085" +
            "<v>&#x1;</v>\u2028" +
            "</root>\u0085";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml11);

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8, options);
        Assert.Equal(utf8, doc.ToUtf8Bytes());
        Assert.Equal("1.1", doc.Declaration!.Version);
        Assert.Equal("1", doc.Root.GetAttribute("a")!.DecodedValue);
        Assert.Equal("2", doc.Root.GetAttribute("b")!.DecodedValue);
        Assert.Equal("payload", doc.Root.Children.OfType<XmlTriviaProcessingInstruction>().Single().Data);
        Assert.Equal("\u0001", doc.Root.Element("v")!.GetInnerText());

        // Patching with XML 1.1 RestrictedChar + U+0085 + U+2028 must escape them as numeric char refs.
        string patched = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(doc.Root.GetAttribute("a")!, "x\u0001\u001F\u007F\u0085\u2028y")
            .ReplaceElementText(doc.Root.Element("v")!, "t\u0008\u000B\u0085\u2028z")
            .ToXmlString();

        Assert.Contains("a='x&#x1;&#x1F;&#x7F;&#x85;&#x2028;y'", patched, StringComparison.Ordinal);
        Assert.Contains("<v>t&#x8;&#xB;&#x85;&#x2028;z</v>", patched, StringComparison.Ordinal);

        // Re-parsing patched XML 1.1 must succeed and decode back to the exact unescaped values.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched, options);
        Assert.Equal("x\u0001\u001F\u007F\u0085\u2028y", reparsed.Root.GetAttribute("a")!.DecodedValue);
        Assert.Equal("t\u0008\u000B\u0085\u2028z", reparsed.Root.Element("v")!.GetInnerText());
    }

    [Fact]
    public void Patch_SetAttributeAndInsertFragment_EnforceMaxAttributesAndMaxDepth()
    {
        // MaxAttributes quota on SetAttribute, plus freeing a slot via RemoveAttribute.
        var attrOptions = new XmlTriviaOptions { MaxAttributes = 2 };
        XmlTriviaDocument attrDoc = XmlTriviaDocument.Parse("<root a='1' b='2'/>", attrOptions);
        XmlProcessingException attrEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlSpanPatcher(attrDoc).SetAttribute(attrDoc.Root, "c", "3"));
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, attrEx.FailureKind);

        string replacedSlot = new XmlSpanPatcher(attrDoc)
            .RemoveAttribute(attrDoc.Root.GetAttribute("a")!)
            .SetAttribute(attrDoc.Root, "c", "3")
            .ToXmlString();
        Assert.Equal("<root b='2' c=\"3\"/>", replacedSlot);

        // MaxDepth quota on InsertElementAfter / InsertElementBefore (parentDepth + fragmentDepth <= MaxDepth).
        var depthOptions = new XmlTriviaOptions { MaxDepth = 3 };
        XmlTriviaDocument depthDoc = XmlTriviaDocument.Parse("<a><b><c/></b></a>", depthOptions);
        XmlTriviaElement leaf = depthDoc.Root.Element("b")!.Element("c")!; // parentDepth = 2, remaining = 1

        Assert.Equal("<d/>", new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, "<d/>").ToXmlString().Substring("<a><b><c/>".Length, 4));

        XmlProcessingException depthEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, "<d><e/></d>"));
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, depthEx.FailureKind);

        XmlProcessingException depthBeforeEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementBefore(leaf, "<d><e/></d>"));
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, depthBeforeEx.FailureKind);
    }

    [Fact]
    public void Patch_BulkNonOverlappingEdits_AppliesCorrectlyAndRejectsConflicts()
    {
        var sb = new StringBuilder("<root>");
        const int count = 2000;
        for (int i = 0; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<i v=\"{i}\"/>");
        }

        sb.Append("</root>");
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(sb.ToString());
        var patcher = new XmlSpanPatcher(doc);

        XmlTriviaElement[] items = doc.Root.Elements("i").ToArray();
        // Edit in reverse order to exercise binary-search insertion and conflict checks across thousands of edits.
        for (int i = items.Length - 1; i >= 0; i--)
        {
            patcher.ReplaceAttributeValue(items[i].GetAttribute("v")!, string.Create(CultureInfo.InvariantCulture, $"{i + 1}"));
        }

        Assert.Equal(count, patcher.EditCount);
        Assert.Throws<InvalidOperationException>(() => patcher.RemoveElement(items[count / 2]));
        Assert.Throws<InvalidOperationException>(() => patcher.ReplaceAttributeValue(items[0].GetAttribute("v")!, "dup"));

        XmlTriviaDocument patched = XmlTriviaDocument.Parse(patcher.ToUtf8Bytes());
        Assert.Equal("1", patched.Root.Elements("i").First().GetAttribute("v")!.DecodedValue);
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), patched.Root.Elements("i").Last().GetAttribute("v")!.DecodedValue);
    }

    [Fact]
    public void StructStorage_LazyWrappersAndRareTrivia_PreserveExactSpansAndIdentity()
    {
        const string input =
            "\uFEFF" +
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" +
            "<!-- pre -->\n" +
            "<?pi-pre data  ?>\n" +
            "<root\t a='1'   >\n" +
            "  <empty0/>\n" +
            "  <empty1 />\n" +
            "  <empty2   />\n" +
            "  <attr0 x=\"1\"/>\n" +
            "  <attr1 x=\"1\" />\n" +
            "  <attr2 x=\"1\"   />\n" +
            "  <attrEmpty x=\"1\"></attrEmpty   >\n" +
            "  <cd><![CDATA[a & b]]></cd>\n" +
            "  <pi-empty?>\n" +
            "</root   >\n" +
            "<!-- post -->\n";

        // Fix PI syntax (<?pi-empty?>)
        string validInput = input.Replace("<pi-empty?>", "<?pi-empty?>", StringComparison.Ordinal);
        byte[] utf8 = Encoding.UTF8.GetBytes(validInput);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8);

        Assert.True(doc.HasUtf8Bom);
        Assert.Equal(utf8, doc.ToUtf8Bytes());
        Assert.Same(doc.Root, doc.Root);
        Assert.Same(doc.Declaration, doc.PrologNodes[0]);
        Assert.Same(doc.Root, doc.Root.Element("empty0")!.Parent);
        Assert.Same(doc.Root, doc.Root.Children[0].Parent);
        Assert.Null(doc.Declaration!.Parent);
        Assert.Null(doc.Root.Parent);

        int cursor = doc.BomSpan.End;
        foreach (XmlTriviaNode node in doc.PrologNodes)
        {
            Assert.Equal(cursor, node.FullSpan.Start);
            cursor = node.FullSpan.End;
        }

        Assert.Equal(cursor, doc.Root.FullSpan.Start);
        VerifyElementPartition(doc.Root);
        cursor = doc.Root.FullSpan.End;

        foreach (XmlTriviaNode node in doc.EpilogNodes)
        {
            Assert.Equal(cursor, node.FullSpan.Start);
            cursor = node.FullSpan.End;
        }

        Assert.Equal(utf8.Length, cursor);

        Assert.Equal("   ", doc.Root.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("</root   >", doc.Root.CloseTagSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("root", doc.Root.CloseTagNameSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("", doc.Root.Element("empty0")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal(" ", doc.Root.Element("empty1")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("   ", doc.Root.Element("empty2")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("", doc.Root.Element("attr0")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal(" ", doc.Root.Element("attr1")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("   ", doc.Root.Element("attr2")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("</attrEmpty   >", doc.Root.Element("attrEmpty")!.CloseTagSpan.DecodeUtf8(doc.SourceUtf8.Span));
        Assert.Equal("attrEmpty", doc.Root.Element("attrEmpty")!.CloseTagNameSpan.DecodeUtf8(doc.SourceUtf8.Span));

        XmlTriviaProcessingInstruction piEmpty = doc.Root.Children.OfType<XmlTriviaProcessingInstruction>().Single();
        Assert.Equal("pi-empty", piEmpty.Target);
        Assert.Equal(string.Empty, piEmpty.Data);
    }

    [Fact]
    public void StructStorage_ChildCountOverflowSentinel_PreservesAllChildren()
    {
        const int childCount = 65_540; // Exceeds ushort.MaxValue (65,535)
        var sb = new StringBuilder(childCount * 4 + 16);
        sb.Append("<r>");
        for (int i = 0; i < childCount; i++)
        {
            sb.Append("<a/>");
        }

        sb.Append("</r>");
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(sb.ToString());
        Assert.Equal(childCount, doc.Root.Children.Count);
        Assert.Equal("a", ((XmlTriviaElement)doc.Root.Children[0]).Name);
        Assert.Equal("a", ((XmlTriviaElement)doc.Root.Children[childCount - 1]).Name);
    }

    [Fact]
    public void S1b1Adoptions_Xml10EditionsAndLargeUnescapeFallback_WorkAccurately()
    {
        // XML 1.0 Fifth Edition permits U+0132 in names; Fourth Edition rejects it.
        var fifth = new XmlTriviaOptions { XmlEdition = Xml10Edition.Fifth, XmlVersion = XmlVersion.Xml10 };
        var fourth = new XmlTriviaOptions { XmlEdition = Xml10Edition.Fourth, XmlVersion = XmlVersion.Xml10 };

        XmlTriviaDocument doc5 = XmlTriviaDocument.Parse("<root/>", fifth);
        string patched5 = new XmlSpanPatcher(doc5).SetAttribute(doc5.Root, "\u0132", "ok").ToXmlString();
        Assert.Contains("\u0132=\"ok\"", patched5, StringComparison.Ordinal);

        XmlTriviaDocument doc4 = XmlTriviaDocument.Parse("<root/>", fourth);
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc4).SetAttribute(doc4.Root, "\u0132", "no"));

        // Over-512-byte attribute and text values with entities exercise the ArrayPool fallback in TryUnescapeUtf8.
        string prefix = new('x', 600);
        string xml = $"<root a=\"{prefix} &amp; &#x2028; &#x26;\">{prefix}\r\n&lt;end&gt;</root>";
        XmlTriviaDocument largeDoc = XmlTriviaDocument.Parse(xml, fifth);
        Assert.Equal($"{prefix} & \u2028 &", largeDoc.Root.GetAttribute("a")!.DecodedValue);
        Assert.Equal($"{prefix}\n<end>", largeDoc.Root.GetInnerText());

        // ValidateXmlChars rejects unpaired surrogates and U+0000 in both XML 1.0 and XML 1.1.
        var patcher = new XmlSpanPatcher(largeDoc);
        Assert.Throws<FormatException>(() => patcher.ReplaceElementText(largeDoc.Root, "bad\uD800pair"));
        Assert.Throws<FormatException>(() => patcher.ReplaceAttributeValue(largeDoc.Root.GetAttribute("a")!, "bad\0nul"));
        Assert.Throws<FormatException>(() => patcher.ReplaceElementText(largeDoc.Root, "bad\uFFFE"));

        // XML 1.1 permits RestrictedChar references (&#x1;..&#x1F;) while rejecting &#x0;.
        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        string xml11 = $"<?xml version=\"1.1\"?><r a=\"{prefix}&#x1;\">{prefix}\r\u0085&#x1F;</r>";
        XmlTriviaDocument doc11 = XmlTriviaDocument.Parse(xml11, xml11Opts);
        Assert.Equal($"{prefix}\u0001", doc11.Root.GetAttribute("a")!.DecodedValue);
        Assert.Equal($"{prefix}\n\u001F", doc11.Root.GetInnerText());
        Assert.Throws<FormatException>(() => XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><r>&#x0;</r>", xml11Opts));
    }

    [Fact]
    public void PatcherArena_MultipleInsertionsEmptySpanConflictsAndRepeatedOutputs_WorkAccurately()
    {
        const string input = "<root><e a=\"\"></e><m/></root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement empty = doc.Root.Element("e")!;
        XmlTriviaElement marker = doc.Root.Element("m")!;

        // Separate lazy wrappers for the same element must still detect duplicate SetAttribute.
        var dupPatcher = new XmlSpanPatcher(doc);
        dupPatcher.SetAttribute(doc.Root.Element("m")!, "k", "1");
        Assert.Throws<InvalidOperationException>(() => dupPatcher.SetAttribute(doc.Root.Element("m")!, "k", "2"));

        // Empty-span replacement conflict (both empty attribute value and empty element content).
        var emptyPatcher = new XmlSpanPatcher(doc);
        emptyPatcher.ReplaceAttributeValue(empty.GetAttribute("a")!, "filled");
        Assert.Throws<InvalidOperationException>(() => emptyPatcher.ReplaceAttributeValue(empty.GetAttribute("a")!, "again"));
        emptyPatcher.ReplaceElementText(empty, "body");
        Assert.Throws<InvalidOperationException>(() => emptyPatcher.ReplaceElementText(empty, "again"));

        // Multiple insertions at the exact same offset preserve FIFO order via InsertionChain.
        emptyPatcher
            .InsertElementBefore(marker, "<b1/>")
            .InsertElementBefore(marker, "<b2/>")
            .InsertElementAfter(marker, "<a1/>")
            .InsertElementAfter(marker, "<a2/>");

        const string expected = "<root><e a=\"filled\">body</e><b1/><b2/><m/><a1/><a2/></root>";
        Assert.Equal(expected, emptyPatcher.ToXmlString());
        Assert.Equal(Encoding.UTF8.GetBytes(expected), emptyPatcher.ToUtf8Bytes());

        var buffer = new ArrayBufferWriter<byte>();
        emptyPatcher.SaveMinimalDiff(buffer);
        Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void RareCloseTagTriviaOnAttributeFreeElement_PreservesOpenTagClosingTriviaAndSetAttribute()
    {
        // Regression test: <a></a   > without open-tag whitespace must not record ClosingTriviaStart = 0.
        XmlTriviaDocument rootDoc = XmlTriviaDocument.Parse("<a></a   >");
        Assert.Equal(new XmlTriviaSpan(2, 0), rootDoc.Root.OpenTagClosingTriviaSpan);
        Assert.Equal("<a k=\"v\"></a   >", new XmlSpanPatcher(rootDoc).SetAttribute(rootDoc.Root, "k", "v").ToXmlString());

        XmlTriviaDocument nestedDoc = XmlTriviaDocument.Parse("<doc><a></a   ></doc>");
        XmlTriviaElement inner = nestedDoc.Root.Element("a")!;
        Assert.Equal(new XmlTriviaSpan(7, 0), inner.OpenTagClosingTriviaSpan);
        string nestedPatched = new XmlSpanPatcher(nestedDoc).SetAttribute(inner, "k", "v").ToXmlString();
        Assert.Equal("<doc><a k=\"v\"></a   ></doc>", nestedPatched);
        Assert.Equal("v", XmlTriviaDocument.Parse(nestedPatched).Root.Element("a")!.GetAttribute("k")!.DecodedValue);
    }

    [Fact]
    public void Patch_StructuredInsertBeforeAndAfter_AutoEscapesResistsInjectionAndPreservesUntouchedBytes()
    {
        const string input =
            "<?xml version='1.0' encoding='utf-8'?>\r\n" +
            "<!-- keep me -->\r\n" +
            "<root xmlns='urn:default' xmlns:p=\"urn:pref\" keep='1' >\r\n" +
            "  <p:item id='a' />\r\n" +
            "  <p:item id='b'>keep &amp; verbatim</p:item>\r\n" +
            "</root>\r\n";
        byte[] source = Encoding.UTF8.GetBytes(input);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(source);
        XmlTriviaElement a = doc.Root.Elements("p:item").First();
        XmlTriviaElement b = doc.Root.Elements("p:item").Last();

        const string evilAttr = "x\" evil=\"1\"/><injected attr=\"";
        const string evilText = "a < b & c > d \"q\" 's' </p:item><injected/>";

        string patched = new XmlSpanPatcher(doc)
            .InsertElementBefore(a, w =>
            {
                w.StartElement("before");
                w.Attribute("v", evilAttr);
                w.Text(evilText);
                w.EndElement();
            })
            .InsertElementAfter(b, w =>
            {
                w.DocumentWhitespace("\r\n  ");
                w.StartElement("p:after");
                w.Attribute("k", "line1\nline2\t\"q\"");
                w.Text("ok");
                w.FullEndElement();
            })
            .ToXmlString();

        // Untouched prefix/suffix and elements preserved verbatim.
        Assert.StartsWith("<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep me -->\r\n<root xmlns='urn:default' xmlns:p=\"urn:pref\" keep='1' >\r\n  ", patched, StringComparison.Ordinal);
        Assert.Contains("<p:item id='a' />", patched, StringComparison.Ordinal);
        Assert.Contains("<p:item id='b'>keep &amp; verbatim</p:item>", patched, StringComparison.Ordinal);
        Assert.EndsWith("\r\n</root>\r\n", patched, StringComparison.Ordinal);

        // No redundant xmlns declarations synthesized for inherited default or prefixed namespaces.
        Assert.DoesNotContain("xmlns=\"urn:default\"", patched, StringComparison.Ordinal);
        Assert.Single(patched.Split("xmlns:p=\"urn:pref\"", StringSplitOptions.None).Skip(1));

        // Re-parsed tree contains zero injected nodes/attributes and round-trips exact literals.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        Assert.Equal(4, reparsed.Root.Elements().Count());
        XmlTriviaElement before = reparsed.Root.Element("before")!;
        Assert.Equal(evilAttr, before.GetAttribute("v")!.DecodedValue);
        Assert.Single(before.Attributes);
        Assert.Equal(evilText, before.GetInnerText());
        XmlTriviaElement after = reparsed.Root.Element("p:after")!;
        Assert.Equal("line1\nline2\t\"q\"", after.GetAttribute("k")!.DecodedValue);
        Assert.Equal("ok", after.GetInnerText());

        // FIFO ordering across multiple structured insertions at the same offset.
        string fifo = new XmlSpanPatcher(doc)
            .InsertElementBefore(a, w => { w.StartElement("f1"); w.EndElement(); })
            .InsertElementBefore(a, w => { w.StartElement("f2"); w.EndElement(); })
            .InsertElementAfter(b, w => { w.StartElement("g1"); w.EndElement(); })
            .InsertElementAfter(b, w => { w.StartElement("g2"); w.EndElement(); })
            .ToXmlString();
        Assert.Contains("<f1/><f2/><p:item id='a' />", fifo, StringComparison.Ordinal);
        Assert.Contains("<p:item id='b'>keep &amp; verbatim</p:item><g1/><g2/>", fifo, StringComparison.Ordinal);
    }

    [Fact]
    public void Patch_StructuredInsert_EnforcesDepthNamespacesAndFailClosedValidation()
    {
        var depthOptions = new XmlTriviaOptions { MaxDepth = 3 };
        XmlTriviaDocument depthDoc = XmlTriviaDocument.Parse("<a><b><c/></b></a>", depthOptions);
        XmlTriviaElement leaf = depthDoc.Root.Element("b")!.Element("c")!; // parentDepth = 2, remaining = 1

        string okDepth = new XmlSpanPatcher(depthDoc)
            .InsertElementAfter(leaf, w => { w.StartElement("d"); w.EndElement(); })
            .ToXmlString();
        Assert.Equal("<a><b><c/><d/></b></a>", okDepth);

        XmlProcessingException afterDepthEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, w =>
            {
                w.StartElement("d");
                w.StartElement("e");
                w.EndElement();
                w.EndElement();
            }));
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, afterDepthEx.FailureKind);

        XmlProcessingException beforeDepthEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementBefore(leaf, w =>
            {
                w.StartElement("d");
                w.StartElement("e");
                w.EndElement();
                w.EndElement();
            }));
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, beforeDepthEx.FailureKind);

        // Fail closed on empty, text-only, unclosed, null, root-sibling, cross-doc, and unbound-prefix fragments.
        var patcher = new XmlSpanPatcher(depthDoc);
        Assert.Throws<ArgumentNullException>(() => patcher.InsertElementAfter(leaf, (Action<Utf8XmlWriter>)null!));
        Assert.Throws<ArgumentNullException>(() => patcher.InsertElementBefore(leaf, (Action<Utf8XmlWriter>)null!));
        Assert.Throws<FormatException>(() => patcher.InsertElementAfter(leaf, static _ => { }));
        Assert.Throws<FormatException>(() => patcher.InsertElementAfter(leaf, static w => w.Text("only text")));
        Assert.Throws<InvalidOperationException>(() => patcher.InsertElementAfter(leaf, static w => w.StartElement("unclosed")));
        Assert.Throws<InvalidOperationException>(() => patcher.InsertElementAfter(depthDoc.Root, static w => { w.StartElement("x"); w.EndElement(); }));
        Assert.Throws<InvalidOperationException>(() => patcher.InsertElementBefore(depthDoc.Root, static w => { w.StartElement("x"); w.EndElement(); }));
        Assert.Throws<FormatException>(() => patcher.InsertElementAfter(leaf, static w => { w.StartElement("missing:x"); w.EndElement(); }));

        XmlTriviaDocument otherDoc = XmlTriviaDocument.Parse("<a><b/></a>");
        Assert.Throws<ArgumentException>(() => patcher.InsertElementAfter(otherDoc.Root.Element("b")!, static w => { w.StartElement("x"); w.EndElement(); }));

        // Control char rejected without mutating patcher state.
        Assert.Throws<ArgumentException>(() => patcher.InsertElementAfter(leaf, static w => { w.StartElement("x"); w.Text("bad\u0001text"); w.EndElement(); }));
        Assert.Equal(0, patcher.EditCount);

        // Default namespace undeclaration & prefix shadowing propagate cleanly.
        XmlTriviaDocument nsDoc = XmlTriviaDocument.Parse("<r xmlns='urn:outer' xmlns:p='urn:p1'><m xmlns=''><x/></m></r>");
        XmlTriviaElement inner = nsDoc.Root.Element("m")!.Element("x")!;
        string nsPatched = new XmlSpanPatcher(nsDoc)
            .InsertElementAfter(inner, static w => { w.StartElement("y"); w.EndElement(); })
            .ToXmlString();
        Assert.Equal("<r xmlns='urn:outer' xmlns:p='urn:p1'><m xmlns=''><x/><y/></m></r>", nsPatched);

        // XML 1.1 RestrictedChar escapes properly when emitted via structured writer.
        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc11 = XmlTriviaDocument.Parse("<?xml version='1.1'?><r><a/></r>", xml11Opts);
        string patched11 = new XmlSpanPatcher(doc11)
            .InsertElementAfter(doc11.Root.Element("a")!, static w =>
            {
                w.StartElement("b");
                w.Text("t\u0001\u001F\u0085\u2028z");
                w.EndElement();
            })
            .ToXmlString();
        XmlTriviaDocument reparsed11 = XmlTriviaDocument.Parse(patched11, xml11Opts);
        Assert.Equal("t\u0001\u001F\u0085\u2028z", reparsed11.Root.Element("b")!.GetInnerText());
    }

    [Fact]
    public void Issue1278_MaxDepthUpperClamp_AndLazyStackGrowth_WorkSafely()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = 4097 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = int.MaxValue });

        // MaxDepth = 4096 on a shallow document must succeed with lazy stack allocation (zero upfront 4096-slot rental).
        var maxOpts = new XmlTriviaOptions { MaxDepth = 4096 };
        XmlTriviaDocument shallow = XmlTriviaDocument.Parse("<root><leaf>ok</leaf></root>", maxOpts);
        Assert.Equal("ok", shallow.Root.Element("leaf")!.GetInnerText());

        // Nesting beyond 64 stack slots (depth 200) grows the pooled ElementFrame stack lazily and preserves full fidelity.
        const int depth = 200;
        var sb = new StringBuilder(depth * 8 + 16);
        for (int i = 0; i < depth; i++) sb.Append("<n>");
        sb.Append("deep-leaf");
        for (int i = 0; i < depth; i++) sb.Append("</n>");

        XmlTriviaDocument deep = XmlTriviaDocument.Parse(sb.ToString(), new XmlTriviaOptions { MaxDepth = 256 });
        XmlTriviaElement cursor = deep.Root;
        for (int i = 1; i < depth; i++) cursor = cursor.Element("n")!;
        Assert.Equal("deep-leaf", cursor.GetInnerText());
    }
}
