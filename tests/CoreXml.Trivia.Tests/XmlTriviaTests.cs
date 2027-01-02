using System.Buffers;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

    [Test]
    public void RoundTrip_WithoutBom_IsByteForByteIdentical()
    {
        byte[] input = Encoding.UTF8.GetBytes(RichDocument);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);

        doc.HasUtf8Bom.ShouldBeFalse();
        doc.BomSpan.IsEmpty.ShouldBeTrue();
        doc.ToUtf8Bytes().ShouldBe(input);
        doc.ToXmlString().ShouldBe(RichDocument);

        var buffer = new ArrayBufferWriter<byte>();
        doc.Save(buffer);
        buffer.WrittenSpan.ToArray().ShouldBe(input);

        // Patcher with zero edits must also be byte-for-byte identical.
        new XmlSpanPatcher(doc).ToUtf8Bytes().ShouldBe(input);
    }

    [Test]
    public void RoundTrip_WithUtf8Bom_PreservesBomBytes()
    {
        byte[] body = Encoding.UTF8.GetBytes(RichDocument);
        byte[] input = [0xEF, 0xBB, 0xBF, .. body];

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        doc.HasUtf8Bom.ShouldBeTrue();
        doc.BomSpan.ShouldBe(new XmlTriviaSpan(0, 3));
        doc.ToUtf8Bytes().ShouldBe(input);
        doc.ToXmlString().ShouldBe(RichDocument);

        byte[] patched = new XmlSpanPatcher(doc).ToUtf8Bytes();
        patched.ShouldBe(input);
        patched[..3].ShouldBe([0xEF, 0xBB, 0xBF]);
    }

    [Test]
    public void RoundTrip_ParseFromStringAndReadOnlyMemory_IsImmutableAndExact()
    {
        byte[] mutable = Encoding.UTF8.GetBytes("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        byte[] snapshot = mutable.ToArray();

        XmlTriviaDocument fromMemory = XmlTriviaDocument.Parse(mutable.AsMemory());
        mutable[0] = (byte)'X'; // Caller mutation after Parse must not corrupt document.
        fromMemory.ToUtf8Bytes().ShouldBe(snapshot);

        XmlTriviaDocument fromString = XmlTriviaDocument.Parse(RichDocument);
        fromString.ToUtf8Bytes().ShouldBe(Encoding.UTF8.GetBytes(RichDocument));
    }

    [Test]
    public void NodeSpans_CoverEveryInputByteWithoutGapsOrOverlaps()
    {
        byte[] body = Encoding.UTF8.GetBytes(RichDocument);
        byte[] input = [0xEF, 0xBB, 0xBF, .. body];
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);

        int cursor = 0;
        doc.BomSpan.Start.ShouldBe(cursor);
        cursor = doc.BomSpan.End;

        foreach (XmlTriviaNode node in doc.PrologNodes)
        {
            node.FullSpan.Start.ShouldBe(cursor);
            cursor = node.FullSpan.End;
        }

        doc.Root.FullSpan.Start.ShouldBe(cursor);
        VerifyElementPartition(doc.Root);
        cursor = doc.Root.FullSpan.End;

        foreach (XmlTriviaNode node in doc.EpilogNodes)
        {
            node.FullSpan.Start.ShouldBe(cursor);
            cursor = node.FullSpan.End;
        }

        cursor.ShouldBe(input.Length);
    }

    private static void VerifyElementPartition(XmlTriviaElement element)
    {
        int openCursor = element.OpenTagSpan.Start + 1; // skip '<'
        element.NameSpan.Start.ShouldBe(openCursor);
        openCursor = element.NameSpan.End;

        foreach (XmlTriviaAttribute attr in element.Attributes)
        {
            attr.FullSpan.Start.ShouldBe(openCursor);
            attr.LeadingTriviaSpan.Start.ShouldBe(attr.FullSpan.Start);
            attr.NameSpan.Start.ShouldBe(attr.LeadingTriviaSpan.End);
            attr.EqualsTriviaSpan.Start.ShouldBe(attr.NameSpan.End);
            attr.ValueWithQuotesSpan.Start.ShouldBe(attr.EqualsTriviaSpan.End);
            attr.RawValueSpan.Start.ShouldBe(attr.ValueWithQuotesSpan.Start + 1);
            attr.RawValueSpan.End.ShouldBe(attr.ValueWithQuotesSpan.End - 1);
            attr.FullSpan.End.ShouldBe(attr.ValueWithQuotesSpan.End);
            openCursor = attr.FullSpan.End;
        }

        element.OpenTagClosingTriviaSpan.Start.ShouldBe(openCursor);
        int closeMarkerLen = element.IsSelfClosing ? 2 : 1;
        element.OpenTagClosingTriviaSpan.End.ShouldBe(element.OpenTagSpan.End - closeMarkerLen);

        if (element.IsSelfClosing)
        {
            element.ContentSpan.IsEmpty.ShouldBeTrue();
            element.CloseTagSpan.IsEmpty.ShouldBeTrue();
            element.Children.ShouldBeEmpty();
            element.FullSpan.ShouldBe(element.OpenTagSpan);
            return;
        }

        int childCursor = element.OpenTagSpan.End;
        element.ContentSpan.Start.ShouldBe(childCursor);
        foreach (XmlTriviaNode child in element.Children)
        {
            child.FullSpan.Start.ShouldBe(childCursor);
            if (child is XmlTriviaElement childElement)
            {
                VerifyElementPartition(childElement);
            }

            childCursor = child.FullSpan.End;
        }

        element.ContentSpan.End.ShouldBe(childCursor);
        element.CloseTagSpan.Start.ShouldBe(element.ContentSpan.End);
        element.FullSpan.End.ShouldBe(element.CloseTagSpan.End);
    }

    [Test]
    public void Metadata_DeclarationAttributesEntitiesAndSelfClosingAreAccurate()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(RichDocument);

        doc.Declaration.ShouldNotBeNull();
        doc.Declaration!.Version.ShouldBe("1.0");
        doc.Declaration.VersionQuoteChar.ShouldBe('\'');
        doc.Declaration.Encoding.ShouldBe("UTF-8");
        doc.Declaration.EncodingQuoteChar.ShouldBe('"');
        doc.Declaration.Standalone.ShouldBe("yes");
        doc.Declaration.StandaloneQuoteChar.ShouldBe('\'');

        XmlTriviaAttribute attrA = doc.Root.GetAttribute("a")!;
        attrA.QuoteChar.ShouldBe('\'');
        attrA.RawValue.ShouldBe("single &amp; &#38; &#x26; &lt; &gt; &quot; &apos;");
        attrA.DecodedValue.ShouldBe("single & & & < > \" '");
        attrA.EqualsTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe(" = ");
        attrA.LeadingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("\r\n      ");

        XmlTriviaAttribute attrB = doc.Root.GetAttribute("p:b"u8)!;
        attrB.Prefix.ShouldBe("p");
        attrB.LocalName.ShouldBe("b");
        attrB.QuoteChar.ShouldBe('"');
        attrB.RawValue.ShouldBe("double\r\nline\ttab");
        attrB.DecodedValue.ShouldBe("double line tab");

        XmlTriviaElement empty = doc.Root.Element("empty")!;
        XmlTriviaElement explicitEmpty = doc.Root.Element("explicit-empty")!;
        empty.IsSelfClosing.ShouldBeTrue();
        explicitEmpty.IsSelfClosing.ShouldBeFalse();
        empty.GetRawXml().ShouldBe("<empty/>");
        explicitEmpty.GetRawXml().ShouldBe("<explicit-empty></explicit-empty>");

        XmlTriviaElement textEl = doc.Root.Element("text")!;
        var textNode = textEl.Children.ShouldHaveSingleItem().ShouldBeOfType<XmlTriviaText>();
        textNode.RawValue.ShouldBe("hello &amp; &#38; &#x26; &lt;world&gt;\r\nsecond line");
        textNode.DecodedValue.ShouldBe("hello & & & <world>\nsecond line");

        XmlTriviaComment comment = doc.PrologNodes.OfType<XmlTriviaComment>().Single();
        comment.Value.ShouldBe(" prolog comment ");

        XmlTriviaProcessingInstruction pi = doc.PrologNodes.OfType<XmlTriviaProcessingInstruction>().Single();
        pi.Target.ShouldBe("xml-stylesheet");
        pi.Data.ShouldBe("type=\"text/xsl\" href=\"style.xsl\"");
    }

    [Test]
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
        Encoding.UTF8.GetString(patchedBytes).ShouldBe(expected);

        // Verify exact prefix and suffix byte identity around RawValueSpan.
        originalBytes.AsSpan(0, version.RawValueSpan.Start).SequenceEqual(patchedBytes.AsSpan(0, version.RawValueSpan.Start)).ShouldBeTrue();
        int origTailLen = originalBytes.Length - version.RawValueSpan.End;
        originalBytes.AsSpan(version.RawValueSpan.End, origTailLen).SequenceEqual(patchedBytes.AsSpan(patchedBytes.Length - origTailLen, origTailLen)).ShouldBeTrue();
    }

    [Test]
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

        patched.ShouldBe("<root>\n  <a x='2' />\n  <b y=\"a&lt;b&amp;&quot;c&quot;\"/>\n</root>");
    }

    [Test]
    public void Patch_RemoveAttribute_PreservesSurroundingFormatting()
    {
        const string input = "<root a=\"1\" b='2' c=\"3\" />";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaAttribute b = doc.Root.GetAttribute("b")!;

        string patched = new XmlSpanPatcher(doc)
            .RemoveAttribute(b)
            .ToXmlString();

        patched.ShouldBe("<root a=\"1\" c=\"3\" />");
    }

    [Test]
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

        patched.ShouldBe("<root>\r\n  <v>1.0.1 &amp; &lt;beta&gt;</v>\r\n  <e attr='x'>filled</e>\r\n</root>");
    }

    [Test]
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

        patched.ShouldBe("<root>\n  <first/><a/>\n  <b>text</b><after-b>ok</after-b>\n  \n</root>");
    }

    [Test]
    public void Security_AllowDtdIsAlwaysFalse_AndDtdIsRejected()
    {
        XmlTriviaOptions options = default;
        options.AllowDtd.ShouldBeFalse();

        const string dtdXml = "<!DOCTYPE root [ <!ENTITY xxe \"boom\"> ]><root>&xxe;</root>";
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlTriviaDocument.Parse(dtdXml));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        // DTD injection via InsertElementAfter / InsertElementBefore must also fail closed.
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;
        var patcher = new XmlSpanPatcher(doc);
        XmlProcessingException fragEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => patcher.InsertElementAfter(item, dtdXml));
        fragEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
    }

    [Test]
    public void Security_Quotas_EnforceMaxDepthMaxAttributesAndMaxInputBytes()
    {
        XmlProcessingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<a><b><c/></b></a>", new XmlTriviaOptions { MaxDepth = 2 }));
        depthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        XmlProcessingException attrEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<a x='1' y='2' z='3'/>", new XmlTriviaOptions { MaxAttributes = 2 }));
        attrEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        XmlProcessingException sizeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlTriviaDocument.Parse("<root>0123456789</root>"u8, new XmlTriviaOptions { MaxInputBytes = 10 }));
        sizeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }

    [Test]
    public void FailClosed_InvalidUtf8AndBomMismatch_AreRejected()
    {
        byte[] invalidUtf8 = [(byte)'<', (byte)'r', (byte)'>', 0xFF, 0xFE, (byte)'<', (byte)'/', (byte)'r', (byte)'>'];
        Should.Throw<Exception>(() => XmlTriviaDocument.Parse(invalidUtf8));

        byte[] utf16Bom = [0xFF, 0xFE, (byte)'<', 0x00, (byte)'r', 0x00, (byte)'/', 0x00, (byte)'>', 0x00];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlTriviaDocument.Parse(utf16Bom));

        byte[] utf8BomWithUtf16Decl = [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\" encoding=\"UTF-16\"?><r/>"u8];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlTriviaDocument.Parse(utf8BomWithUtf16Decl));
    }

    [Test]
    public void FailClosed_DuplicateAttributeMalformedFragmentAndOverlappingEdits_AreRejected()
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlTriviaDocument.Parse("<root a='1' a='2'/>"));

        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item a='1'>hello</item><other/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;
        XmlTriviaAttribute attrA = item.GetAttribute("a")!;

        // Overlapping edits must throw immediately.
        var p1 = new XmlSpanPatcher(doc).ReplaceAttributeValue(attrA, "2");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => p1.ReplaceAttributeValue(attrA, "3"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => p1.RemoveAttribute(attrA));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => p1.RemoveElement(item));

        var p2 = new XmlSpanPatcher(doc).ReplaceElementText(item, "new");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => p2.RemoveElement(item));

        // Duplicate new attribute name via SetAttribute must throw.
        var p3 = new XmlSpanPatcher(doc).SetAttribute(item, "newAttr", "1");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => p3.SetAttribute(item, "newAttr", "2"));

        // Invalid attribute name / markup injection in SetAttribute must throw.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(item, "bad\" name", "1"));

        // Malformed fragment / XML declaration / whitespace-only fragment / root sibling must throw.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<unclosed>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<?xml version='1.0'?><x/>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "   "));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "just text"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).InsertElementAfter(item, "<x a='1' a='2'/>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new XmlSpanPatcher(doc).InsertElementAfter(doc.Root, "<x/>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new XmlSpanPatcher(doc).InsertElementBefore(doc.Root, "<x/>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new XmlSpanPatcher(doc).RemoveElement(doc.Root));

        // Cross-document node rejection.
        XmlTriviaDocument otherDoc = XmlTriviaDocument.Parse("<root><item/></root>");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlSpanPatcher(doc).RemoveElement(otherDoc.Root.Element("item")!));

        // Invalid XML control character in replacement value must throw.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).ReplaceElementText(item, "bad\0text"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).ReplaceAttributeValue(attrA, "bad\u0007value"));
    }

    [Test]
    public void Patch_SetAttributeAndReplaceElementTextOnSameSelfClosingElement_ProducesValidXml()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<root><item/></root>");
        XmlTriviaElement item = doc.Root.Element("item")!;

        string patched = new XmlSpanPatcher(doc)
            .SetAttribute(item, "id", "42")
            .ReplaceElementText(item, "hello")
            .ToXmlString();

        patched.ShouldBe("<root><item id=\"42\">hello</item></root>");
        XmlTriviaDocument.Parse(patched).Root.Element("item")!.GetInnerText().ShouldBe("hello");
    }

    [Test]
    public void RoundTrip_UnicodeAndEmoji_PreservesExactUtf8ByteSpans()
    {
        const string input = "<root label=\"日本語 🚀 café\"><!-- Ω --><item>Привет мир 🎉</item></root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8);

        doc.ToUtf8Bytes().ShouldBe(utf8);
        doc.Root.GetAttribute("label")!.DecodedValue.ShouldBe("日本語 🚀 café");
        doc.Root.Element("item")!.GetInnerText().ShouldBe("Привет мир 🎉");
        doc.Root.Children.OfType<XmlTriviaComment>().Single().Value.ShouldBe(" Ω ");
    }

    [Test]
    public void Xml11_NelAndLsWhitespaceAndRestrictedCharEscaping_RoundTripCleanly()
    {
        // U+0085 (NEL, C2 85) and U+2028 (LS, E2 80 A8) as XML 1.1 line-end separators in content, tags, and PI.
        // XML declarations themselves only permit ASCII XML whitespace per XML 1.1 §2.11.
        var options = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlTriviaDocument.Parse("<?xml\u0085version='1.1'?><r/>", options));

        string xml11 =
            "<?xml version='1.1' encoding='UTF-8'?>\u0085" +
            "<root\u0085a='1'\u2028b='2'>\u2028" +
            "<?pi\u0085payload?>\u0085" +
            "<v>&#x1;</v>\u2028" +
            "</root>\u0085";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml11);

        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8, options);
        doc.ToUtf8Bytes().ShouldBe(utf8);
        doc.Declaration!.Version.ShouldBe("1.1");
        doc.Root.GetAttribute("a")!.DecodedValue.ShouldBe("1");
        doc.Root.GetAttribute("b")!.DecodedValue.ShouldBe("2");
        doc.Root.Children.OfType<XmlTriviaProcessingInstruction>().Single().Data.ShouldBe("payload");
        doc.Root.Element("v")!.GetInnerText().ShouldBe("\u0001");

        // Patching with XML 1.1 RestrictedChar + U+0085 + U+2028 must escape them as numeric char refs.
        string patched = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(doc.Root.GetAttribute("a")!, "x\u0001\u001F\u007F\u0085\u2028y")
            .ReplaceElementText(doc.Root.Element("v")!, "t\u0008\u000B\u0085\u2028z")
            .ToXmlString();

        patched.ShouldContain("a='x&#x1;&#x1F;&#x7F;&#x85;&#x2028;y'",Shouldly.Case.Sensitive);
        patched.ShouldContain("<v>t&#x8;&#xB;&#x85;&#x2028;z</v>",Shouldly.Case.Sensitive);

        // Re-parsing patched XML 1.1 must succeed and decode back to the exact unescaped values.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched, options);
        reparsed.Root.GetAttribute("a")!.DecodedValue.ShouldBe("x\u0001\u001F\u007F\u0085\u2028y");
        reparsed.Root.Element("v")!.GetInnerText().ShouldBe("t\u0008\u000B\u0085\u2028z");
    }

    [Test]
    public void Patch_SetAttributeAndInsertFragment_EnforceMaxAttributesAndMaxDepth()
    {
        // MaxAttributes quota on SetAttribute, plus freeing a slot via RemoveAttribute.
        var attrOptions = new XmlTriviaOptions { MaxAttributes = 2 };
        XmlTriviaDocument attrDoc = XmlTriviaDocument.Parse("<root a='1' b='2'/>", attrOptions);
        XmlProcessingException attrEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new XmlSpanPatcher(attrDoc).SetAttribute(attrDoc.Root, "c", "3"));
        attrEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        string replacedSlot = new XmlSpanPatcher(attrDoc)
            .RemoveAttribute(attrDoc.Root.GetAttribute("a")!)
            .SetAttribute(attrDoc.Root, "c", "3")
            .ToXmlString();
        replacedSlot.ShouldBe("<root b='2' c=\"3\"/>");

        // MaxDepth quota on InsertElementAfter / InsertElementBefore (parentDepth + fragmentDepth <= MaxDepth).
        var depthOptions = new XmlTriviaOptions { MaxDepth = 3 };
        XmlTriviaDocument depthDoc = XmlTriviaDocument.Parse("<a><b><c/></b></a>", depthOptions);
        XmlTriviaElement leaf = depthDoc.Root.Element("b")!.Element("c")!; // parentDepth = 2, remaining = 1

        new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, "<d/>").ToXmlString().Substring("<a><b><c/>".Length, 4).ShouldBe("<d/>");

        XmlProcessingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, "<d><e/></d>"));
        depthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        XmlProcessingException depthBeforeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementBefore(leaf, "<d><e/></d>"));
        depthBeforeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
    }

    [Test]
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

        patcher.EditCount.ShouldBe(count);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => patcher.RemoveElement(items[count / 2]));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => patcher.ReplaceAttributeValue(items[0].GetAttribute("v")!, "dup"));

        XmlTriviaDocument patched = XmlTriviaDocument.Parse(patcher.ToUtf8Bytes());
        patched.Root.Elements("i").First().GetAttribute("v")!.DecodedValue.ShouldBe("1");
        patched.Root.Elements("i").Last().GetAttribute("v")!.DecodedValue.ShouldBe(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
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

        doc.HasUtf8Bom.ShouldBeTrue();
        doc.ToUtf8Bytes().ShouldBe(utf8);
        doc.Root.ShouldBeSameAs(doc.Root);
        doc.PrologNodes[0].ShouldBeSameAs(doc.Declaration);
        doc.Root.Element("empty0")!.Parent.ShouldBeSameAs(doc.Root);
        doc.Root.Children[0].Parent.ShouldBeSameAs(doc.Root);
        doc.Declaration!.Parent.ShouldBeNull();
        doc.Root.Parent.ShouldBeNull();

        int cursor = doc.BomSpan.End;
        foreach (XmlTriviaNode node in doc.PrologNodes)
        {
            node.FullSpan.Start.ShouldBe(cursor);
            cursor = node.FullSpan.End;
        }

        doc.Root.FullSpan.Start.ShouldBe(cursor);
        VerifyElementPartition(doc.Root);
        cursor = doc.Root.FullSpan.End;

        foreach (XmlTriviaNode node in doc.EpilogNodes)
        {
            node.FullSpan.Start.ShouldBe(cursor);
            cursor = node.FullSpan.End;
        }

        cursor.ShouldBe(utf8.Length);

        doc.Root.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("   ");
        doc.Root.CloseTagSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("</root   >");
        doc.Root.CloseTagNameSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("root");
        doc.Root.Element("empty0")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("");
        doc.Root.Element("empty1")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe(" ");
        doc.Root.Element("empty2")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("   ");
        doc.Root.Element("attr0")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("");
        doc.Root.Element("attr1")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe(" ");
        doc.Root.Element("attr2")!.OpenTagClosingTriviaSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("   ");
        doc.Root.Element("attrEmpty")!.CloseTagSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("</attrEmpty   >");
        doc.Root.Element("attrEmpty")!.CloseTagNameSpan.DecodeUtf8(doc.SourceUtf8.Span).ShouldBe("attrEmpty");

        XmlTriviaProcessingInstruction piEmpty = doc.Root.Children.OfType<XmlTriviaProcessingInstruction>().Single();
        piEmpty.Target.ShouldBe("pi-empty");
        piEmpty.Data.ShouldBe(string.Empty);
    }

    [Test]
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
        doc.Root.Children.Count.ShouldBe(childCount);
        ((XmlTriviaElement)doc.Root.Children[0]).Name.ShouldBe("a");
        ((XmlTriviaElement)doc.Root.Children[childCount - 1]).Name.ShouldBe("a");
    }

    [Test]
    public void S1b1Adoptions_Xml10EditionsAndLargeUnescapeFallback_WorkAccurately()
    {
        // XML 1.0 Fifth Edition permits U+0132 in names; Fourth Edition rejects it.
        var fifth = new XmlTriviaOptions { XmlEdition = Xml10Edition.Fifth, XmlVersion = XmlVersion.Xml10 };
        var fourth = new XmlTriviaOptions { XmlEdition = Xml10Edition.Fourth, XmlVersion = XmlVersion.Xml10 };

        XmlTriviaDocument doc5 = XmlTriviaDocument.Parse("<root/>", fifth);
        string patched5 = new XmlSpanPatcher(doc5).SetAttribute(doc5.Root, "\u0132", "ok").ToXmlString();
        patched5.ShouldContain("\u0132=\"ok\"",Shouldly.Case.Sensitive);

        XmlTriviaDocument doc4 = XmlTriviaDocument.Parse("<root/>", fourth);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc4).SetAttribute(doc4.Root, "\u0132", "no"));

        // Over-512-byte attribute and text values with entities exercise the ArrayPool fallback in TryUnescapeUtf8.
        string prefix = new('x', 600);
        string xml = $"<root a=\"{prefix} &amp; &#x2028; &#x26;\">{prefix}\r\n&lt;end&gt;</root>";
        XmlTriviaDocument largeDoc = XmlTriviaDocument.Parse(xml, fifth);
        largeDoc.Root.GetAttribute("a")!.DecodedValue.ShouldBe($"{prefix} & \u2028 &");
        largeDoc.Root.GetInnerText().ShouldBe($"{prefix}\n<end>");

        // ValidateXmlChars rejects unpaired surrogates and U+0000 in both XML 1.0 and XML 1.1.
        var patcher = new XmlSpanPatcher(largeDoc);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.ReplaceElementText(largeDoc.Root, "bad\uD800pair"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.ReplaceAttributeValue(largeDoc.Root.GetAttribute("a")!, "bad\0nul"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.ReplaceElementText(largeDoc.Root, "bad\uFFFE"));

        // XML 1.1 permits RestrictedChar references (&#x1;..&#x1F;) while rejecting &#x0;.
        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        string xml11 = $"<?xml version=\"1.1\"?><r a=\"{prefix}&#x1;\">{prefix}\r\u0085&#x1F;</r>";
        XmlTriviaDocument doc11 = XmlTriviaDocument.Parse(xml11, xml11Opts);
        doc11.Root.GetAttribute("a")!.DecodedValue.ShouldBe($"{prefix}\u0001");
        doc11.Root.GetInnerText().ShouldBe($"{prefix}\n\u001F");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><r>&#x0;</r>", xml11Opts));
    }

    [Test]
    public void PatcherArena_MultipleInsertionsEmptySpanConflictsAndRepeatedOutputs_WorkAccurately()
    {
        const string input = "<root><e a=\"\"></e><m/></root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement empty = doc.Root.Element("e")!;
        XmlTriviaElement marker = doc.Root.Element("m")!;

        // Separate lazy wrappers for the same element must still detect duplicate SetAttribute.
        var dupPatcher = new XmlSpanPatcher(doc);
        dupPatcher.SetAttribute(doc.Root.Element("m")!, "k", "1");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => dupPatcher.SetAttribute(doc.Root.Element("m")!, "k", "2"));

        // Empty-span replacement conflict (both empty attribute value and empty element content).
        var emptyPatcher = new XmlSpanPatcher(doc);
        emptyPatcher.ReplaceAttributeValue(empty.GetAttribute("a")!, "filled");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => emptyPatcher.ReplaceAttributeValue(empty.GetAttribute("a")!, "again"));
        emptyPatcher.ReplaceElementText(empty, "body");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => emptyPatcher.ReplaceElementText(empty, "again"));

        // Multiple insertions at the exact same offset preserve FIFO order via InsertionChain.
        emptyPatcher
            .InsertElementBefore(marker, "<b1/>")
            .InsertElementBefore(marker, "<b2/>")
            .InsertElementAfter(marker, "<a1/>")
            .InsertElementAfter(marker, "<a2/>");

        const string expected = "<root><e a=\"filled\">body</e><b1/><b2/><m/><a1/><a2/></root>";
        emptyPatcher.ToXmlString().ShouldBe(expected);
        emptyPatcher.ToUtf8Bytes().ShouldBe(Encoding.UTF8.GetBytes(expected));

        var buffer = new ArrayBufferWriter<byte>();
        emptyPatcher.SaveMinimalDiff(buffer);
        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldBe(expected);
    }

    [Test]
    public void RareCloseTagTriviaOnAttributeFreeElement_PreservesOpenTagClosingTriviaAndSetAttribute()
    {
        // Regression test: <a></a   > without open-tag whitespace must not record ClosingTriviaStart = 0.
        XmlTriviaDocument rootDoc = XmlTriviaDocument.Parse("<a></a   >");
        rootDoc.Root.OpenTagClosingTriviaSpan.ShouldBe(new XmlTriviaSpan(2, 0));
        new XmlSpanPatcher(rootDoc).SetAttribute(rootDoc.Root, "k", "v").ToXmlString().ShouldBe("<a k=\"v\"></a   >");

        XmlTriviaDocument nestedDoc = XmlTriviaDocument.Parse("<doc><a></a   ></doc>");
        XmlTriviaElement inner = nestedDoc.Root.Element("a")!;
        inner.OpenTagClosingTriviaSpan.ShouldBe(new XmlTriviaSpan(7, 0));
        string nestedPatched = new XmlSpanPatcher(nestedDoc).SetAttribute(inner, "k", "v").ToXmlString();
        nestedPatched.ShouldBe("<doc><a k=\"v\"></a   ></doc>");
        XmlTriviaDocument.Parse(nestedPatched).Root.Element("a")!.GetAttribute("k")!.DecodedValue.ShouldBe("v");
    }

    [Test]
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
        patched.ShouldStartWith("<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep me -->\r\n<root xmlns='urn:default' xmlns:p=\"urn:pref\" keep='1' >\r\n  ",Shouldly.Case.Sensitive);
        patched.ShouldContain("<p:item id='a' />",Shouldly.Case.Sensitive);
        patched.ShouldContain("<p:item id='b'>keep &amp; verbatim</p:item>",Shouldly.Case.Sensitive);
        patched.ShouldEndWith("\r\n</root>\r\n",Shouldly.Case.Sensitive);

        // No redundant xmlns declarations synthesized for inherited default or prefixed namespaces.
        patched.ShouldNotContain("xmlns=\"urn:default\"",Shouldly.Case.Sensitive);
        patched.Split("xmlns:p=\"urn:pref\"", StringSplitOptions.None).Skip(1).ShouldHaveSingleItem();

        // Re-parsed tree contains zero injected nodes/attributes and round-trips exact literals.
        XmlTriviaDocument reparsed = XmlTriviaDocument.Parse(patched);
        reparsed.Root.Elements().Count().ShouldBe(4);
        XmlTriviaElement before = reparsed.Root.Element("before")!;
        before.GetAttribute("v")!.DecodedValue.ShouldBe(evilAttr);
        before.Attributes.ShouldHaveSingleItem();
        before.GetInnerText().ShouldBe(evilText);
        XmlTriviaElement after = reparsed.Root.Element("p:after")!;
        after.GetAttribute("k")!.DecodedValue.ShouldBe("line1\nline2\t\"q\"");
        after.GetInnerText().ShouldBe("ok");

        // FIFO ordering across multiple structured insertions at the same offset.
        string fifo = new XmlSpanPatcher(doc)
            .InsertElementBefore(a, w => { w.StartElement("f1"); w.EndElement(); })
            .InsertElementBefore(a, w => { w.StartElement("f2"); w.EndElement(); })
            .InsertElementAfter(b, w => { w.StartElement("g1"); w.EndElement(); })
            .InsertElementAfter(b, w => { w.StartElement("g2"); w.EndElement(); })
            .ToXmlString();
        fifo.ShouldContain("<f1/><f2/><p:item id='a' />",Shouldly.Case.Sensitive);
        fifo.ShouldContain("<p:item id='b'>keep &amp; verbatim</p:item><g1/><g2/>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Patch_StructuredInsert_EnforcesDepthNamespacesAndFailClosedValidation()
    {
        var depthOptions = new XmlTriviaOptions { MaxDepth = 3 };
        XmlTriviaDocument depthDoc = XmlTriviaDocument.Parse("<a><b><c/></b></a>", depthOptions);
        XmlTriviaElement leaf = depthDoc.Root.Element("b")!.Element("c")!; // parentDepth = 2, remaining = 1

        string okDepth = new XmlSpanPatcher(depthDoc)
            .InsertElementAfter(leaf, w => { w.StartElement("d"); w.EndElement(); })
            .ToXmlString();
        okDepth.ShouldBe("<a><b><c/><d/></b></a>");

        XmlProcessingException afterDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementAfter(leaf, w =>
            {
                w.StartElement("d");
                w.StartElement("e");
                w.EndElement();
                w.EndElement();
            }));
        afterDepthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        XmlProcessingException beforeDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new XmlSpanPatcher(depthDoc).InsertElementBefore(leaf, w =>
            {
                w.StartElement("d");
                w.StartElement("e");
                w.EndElement();
                w.EndElement();
            }));
        beforeDepthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // Fail closed on empty, text-only, unclosed, null, root-sibling, cross-doc, and unbound-prefix fragments.
        var patcher = new XmlSpanPatcher(depthDoc);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => patcher.InsertElementAfter(leaf, (Action<Utf8XmlWriter>)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => patcher.InsertElementBefore(leaf, (Action<Utf8XmlWriter>)null!));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.InsertElementAfter(leaf, static _ => { }));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.InsertElementAfter(leaf, static w => w.Text("only text")));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => patcher.InsertElementAfter(leaf, static w => w.StartElement("unclosed")));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => patcher.InsertElementAfter(depthDoc.Root, static w => { w.StartElement("x"); w.EndElement(); }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => patcher.InsertElementBefore(depthDoc.Root, static w => { w.StartElement("x"); w.EndElement(); }));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => patcher.InsertElementAfter(leaf, static w => { w.StartElement("missing:x"); w.EndElement(); }));

        XmlTriviaDocument otherDoc = XmlTriviaDocument.Parse("<a><b/></a>");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => patcher.InsertElementAfter(otherDoc.Root.Element("b")!, static w => { w.StartElement("x"); w.EndElement(); }));

        // Control char rejected without mutating patcher state.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => patcher.InsertElementAfter(leaf, static w => { w.StartElement("x"); w.Text("bad\u0001text"); w.EndElement(); }));
        patcher.EditCount.ShouldBe(0);

        // Default namespace undeclaration & prefix shadowing propagate cleanly.
        XmlTriviaDocument nsDoc = XmlTriviaDocument.Parse("<r xmlns='urn:outer' xmlns:p='urn:p1'><m xmlns=''><x/></m></r>");
        XmlTriviaElement inner = nsDoc.Root.Element("m")!.Element("x")!;
        string nsPatched = new XmlSpanPatcher(nsDoc)
            .InsertElementAfter(inner, static w => { w.StartElement("y"); w.EndElement(); })
            .ToXmlString();
        nsPatched.ShouldBe("<r xmlns='urn:outer' xmlns:p='urn:p1'><m xmlns=''><x/><y/></m></r>");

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
        reparsed11.Root.Element("b")!.GetInnerText().ShouldBe("t\u0001\u001F\u0085\u2028z");
    }

    [Test]
    public void Issue1278_MaxDepthUpperClamp_AndLazyStackGrowth_WorkSafely()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = -1 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = 4097 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlTriviaOptions { MaxDepth = int.MaxValue });

        // MaxDepth = 4096 on a shallow document must succeed with lazy stack allocation (zero upfront 4096-slot rental).
        var maxOpts = new XmlTriviaOptions { MaxDepth = 4096 };
        XmlTriviaDocument shallow = XmlTriviaDocument.Parse("<root><leaf>ok</leaf></root>", maxOpts);
        shallow.Root.Element("leaf")!.GetInnerText().ShouldBe("ok");

        // Nesting beyond 64 stack slots (depth 200) grows the pooled ElementFrame stack lazily and preserves full fidelity.
        const int depth = 200;
        var sb = new StringBuilder(depth * 8 + 16);
        for (int i = 0; i < depth; i++) sb.Append("<n>");
        sb.Append("deep-leaf");
        for (int i = 0; i < depth; i++) sb.Append("</n>");

        XmlTriviaDocument deep = XmlTriviaDocument.Parse(sb.ToString(), new XmlTriviaOptions { MaxDepth = 256 });
        XmlTriviaElement cursor = deep.Root;
        for (int i = 1; i < depth; i++) cursor = cursor.Element("n")!;
        cursor.GetInnerText().ShouldBe("deep-leaf");
    }

    [TestCase("forward")]
    [TestCase("reverse")]
    [TestCase("random")]
    public void Patch_LargeMixedEdits_ForwardReverseAndRandom_ProduceExactOutput(string order)
    {
        const int count = 20_000;
        var sb = new StringBuilder(count * 16 + 16);
        sb.Append("<root>");
        for (int i = 0; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<i a=\"{i}\" e=\"\"/>");
        }

        sb.Append("</root>");
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(sb.ToString());
        XmlTriviaElement[] items = doc.Root.Elements("i").ToArray();

        int[] indices = Enumerable.Range(0, count).ToArray();
        if (string.Equals(order, "reverse", StringComparison.Ordinal))
        {
            Array.Reverse(indices);
        }
        else if (string.Equals(order, "random", StringComparison.Ordinal))
        {
            var rng = new Random(1576);
            for (int i = indices.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (indices[i], indices[j]) = (indices[j], indices[i]);
            }
        }

        var patcher = new XmlSpanPatcher(doc);
        foreach (int idx in indices)
        {
            XmlTriviaElement item = items[idx];
            switch (idx % 3)
            {
                case 0:
                    patcher.ReplaceAttributeValue(item.GetAttribute("a")!, string.Create(CultureInfo.InvariantCulture, $"r{idx}"));
                    break;
                case 1:
                    patcher.ReplaceAttributeValue(item.GetAttribute("e")!, string.Create(CultureInfo.InvariantCulture, $"e{idx}"));
                    break;
                default:
                    patcher.InsertElementBefore(item, "<p/>");
                    break;
            }
        }

        patcher.EditCount.ShouldBe(count);

        var expected = new StringBuilder(count * 20 + 16);
        expected.Append("<root>");
        for (int i = 0; i < count; i++)
        {
            switch (i % 3)
            {
                case 0:
                    expected.Append(CultureInfo.InvariantCulture, $"<i a=\"r{i}\" e=\"\"/>");
                    break;
                case 1:
                    expected.Append(CultureInfo.InvariantCulture, $"<i a=\"{i}\" e=\"e{i}\"/>");
                    break;
                default:
                    expected.Append(CultureInfo.InvariantCulture, $"<p/><i a=\"{i}\" e=\"\"/>");
                    break;
            }
        }

        expected.Append("</root>");
        patcher.ToXmlString().ShouldBe(expected.ToString());
    }

    [Test]
    public void Patch_ConflictMatrix_ExactOffsetWithRightChild_DetectsStrictlyContainedEdits()
    {
        const string input = "<root><a/><b x=\"\"/><c/><d/><e/></root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement b = doc.Root.Element("b")!;
        XmlTriviaElement d = doc.Root.Element("d")!;
        XmlTriviaElement e = doc.Root.Element("e")!;

        // Insert offsets in order p0, p2, p3 so AVL rotates root to p2 (left=p0, right=p3).
        // Then insert p1 strictly inside b.FullSpan so p1 becomes p0.Right (NOT ancestor p2).
        var emptyContained = new XmlSpanPatcher(doc);
        emptyContained.InsertElementBefore(b, "<i0/>");
        emptyContained.InsertElementBefore(d, "<i2/>");
        emptyContained.InsertElementBefore(e, "<i3/>");
        emptyContained.ReplaceAttributeValue(b.GetAttribute("x")!, "filled");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => emptyContained.RemoveElement(b));

        var insertionContained = new XmlSpanPatcher(doc);
        insertionContained.InsertElementBefore(b, "<i0/>");
        insertionContained.InsertElementBefore(d, "<i2/>");
        insertionContained.InsertElementBefore(e, "<i3/>");
        insertionContained.SetAttribute(b, "y", "1");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => insertionContained.RemoveElement(b));

        const string rangeInput = "<root><a/><b x=\"1\"/><c/><d/><e/></root>";
        XmlTriviaDocument rangeDoc = XmlTriviaDocument.Parse(rangeInput);
        XmlTriviaElement rb = rangeDoc.Root.Element("b")!;
        XmlTriviaElement rd = rangeDoc.Root.Element("d")!;
        XmlTriviaElement re = rangeDoc.Root.Element("e")!;
        var rangeContained = new XmlSpanPatcher(rangeDoc);
        rangeContained.InsertElementBefore(rb, "<i0/>");
        rangeContained.InsertElementBefore(rd, "<i2/>");
        rangeContained.InsertElementBefore(re, "<i3/>");
        rangeContained.ReplaceAttributeValue(rb.GetAttribute("x")!, "2");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => rangeContained.RemoveElement(rb));

        // Same start offset range conflict, partial overlaps, and duplicate empty replacement.
        var overlap = new XmlSpanPatcher(rangeDoc);
        overlap.RemoveElement(rb);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => overlap.RemoveElement(rb));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => overlap.ReplaceAttributeValue(rb.GetAttribute("x")!, "3"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => overlap.InsertElementAfter(rb.OwnerDocument.Root.Element("a")!, "<bad/>")
            .RemoveElement(rb)); // Insert at rb.Start is valid; second RemoveElement must still throw.
        overlap.EditCount.ShouldBe(2);

        var dupEmpty = new XmlSpanPatcher(doc);
        dupEmpty.ReplaceAttributeValue(b.GetAttribute("x")!, "first");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => dupEmpty.ReplaceAttributeValue(b.GetAttribute("x")!, "second"));
    }

    [Test]
    public void Patch_AdjacentRangesAndColocatedEdits_PreserveFifoEmissionOrder()
    {
        const string input = "<root><a/><b/><c/><empty a=\"\"></empty></root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement a = doc.Root.Element("a")!;
        XmlTriviaElement b = doc.Root.Element("b")!;
        XmlTriviaElement c = doc.Root.Element("c")!;
        XmlTriviaElement empty = doc.Root.Element("empty")!;

        string patched = new XmlSpanPatcher(doc)
            .RemoveElement(a)
            .InsertElementBefore(b, "<b1/>")
            .InsertElementBefore(b, "<b2/>")
            .ReplaceElement(b, static w => { w.StartElement("b-new"); w.EndElement(); })
            .RemoveElement(c)
            .ReplaceAttributeValue(empty.GetAttribute("a")!, "v")
            .ReplaceElementText(empty, "body")
            .ToXmlString();

        patched.ShouldBe("<root><b1/><b2/><b-new/><empty a=\"v\">body</empty></root>");
    }

    [Test]
    public void Patch_AtomicRollback_PreservesEditCountAndOutputOnValidationFailures()
    {
        const string input = "<root xmlns=\"urn:ok\"><a x=\"1\"/><b/></root>";
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(input);
        XmlTriviaElement a = doc.Root.Element("a")!;
        XmlTriviaElement b = doc.Root.Element("b")!;

        var patcher = new XmlSpanPatcher(doc);
        patcher.ReplaceAttributeValue(a.GetAttribute("x")!, "2");
        string baseline = patcher.ToXmlString();

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            patcher.ReplaceAttributeValue(doc.Root.GetAttribute("xmlns")!, "http://www.w3.org/2000/xmlns/"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            patcher.ReplaceAttributeValue(a.GetAttribute("x")!, "3"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            patcher.ReplaceElement(a, static w => { w.StartElement("dup"); w.EndElement(); }));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            patcher.ReplaceElement(b, static _ => { }));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            patcher.SetAttribute(b, "bad name", "1"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            patcher.InsertElementAfter(b, "<unclosed>"));

        patcher.EditCount.ShouldBe(1);
        patcher.ToXmlString().ShouldBe(baseline);
    }
}
