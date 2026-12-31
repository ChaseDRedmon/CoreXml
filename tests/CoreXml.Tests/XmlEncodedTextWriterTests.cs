using System.Buffers;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlEncodedTextWriterTests
{
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    [Test]
    public void XmlEncodedText_validates_editions_names_qnames_and_content()
    {
        var fifthName = XmlEncodedText.EncodeName("item");
        fifthName.Value.ShouldBe("item");
        fifthName.ToString().ShouldBe("item");
        fifthName.EncodedUtf8Bytes.ToArray().ShouldBe("item"u8.ToArray());
        XmlEncodedText.EncodeName("item".AsSpan()).ShouldBe(fifthName);
        XmlEncodedText.EncodeName("item"u8).ShouldBe(fifthName);
        (fifthName == XmlEncodedText.EncodeName("item"u8)).ShouldBeTrue();
        (fifthName != XmlEncodedText.EncodeName("item"u8)).ShouldBeFalse();
        XmlEncodedText.EncodeName("item"u8).GetHashCode().ShouldBe(fifthName.GetHashCode());

        // U+037F is valid in XML 1.0 Fifth Edition NCName but invalid in Fourth Edition.
        var fifthOnly = XmlEncodedText.EncodeName("\u037F", Xml10Edition.Fifth);
        fifthOnly.Value.ShouldBe("\u037F");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeName("\u037F", Xml10Edition.Fourth));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeName(s_utf8.GetBytes("\u037F"), Xml10Edition.Fourth));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeName("p:item"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeName(""));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlEncodedText.EncodeName((string)null!));

        var qname = XmlEncodedText.EncodeQName("p:item");
        qname.Value.ShouldBe("p:item");
        XmlEncodedText.EncodeQName("p:item".AsSpan()).ShouldBe(qname);
        XmlEncodedText.EncodeQName("p:item"u8).ShouldBe(qname);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeQName("a:b:c"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeQName(":local"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeQName("prefix:"));

        var text = XmlEncodedText.EncodeText("ASCII Ω😀 &<\r\n");
        text.EncodedUtf8Bytes.ToArray().ShouldBe("ASCII Ω😀 &amp;&lt;&#xD;\n"u8.ToArray());
        XmlEncodedText.EncodeText("ASCII Ω😀 &<\r\n".AsSpan()).ShouldBe(text);
        XmlEncodedText.EncodeText(s_utf8.GetBytes("ASCII Ω😀 &<\r\n")).ShouldBe(text);

        var attr = XmlEncodedText.EncodeAttributeValue("Ω😀 &<\"\r\n\t");
        attr.EncodedUtf8Bytes.ToArray().ShouldBe("Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;"u8.ToArray());
        XmlEncodedText.EncodeAttributeValue("Ω😀 &<\"\r\n\t".AsSpan()).ShouldBe(attr);
        XmlEncodedText.EncodeAttributeValue(s_utf8.GetBytes("Ω😀 &<\"\r\n\t")).ShouldBe(attr);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeText("\u0001"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeAttributeValue("\uFFFF"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlEncodedText.EncodeText(new byte[] { 0xFF }));
    }

    [Test]
    public void Dense_encoded_text_preserves_surrogate_pair_at_escape_chunk_boundary()
    {
        string value = "<" + new string('&', 511) + "😀\r\"\n";
        string prefix = "&lt;" + string.Concat(Enumerable.Repeat("&amp;", 511)) + "😀&#xD;";
        XmlEncodedText.EncodeText(value.AsSpan()).EncodedUtf8Bytes.ToArray().ShouldBe(s_utf8.GetBytes(prefix + "\"\n"));
        XmlEncodedText.EncodeAttributeValue(value.AsSpan()).EncodedUtf8Bytes.ToArray().ShouldBe(s_utf8.GetBytes(prefix + "&quot;&#xA;"));
    }

    [Test]
    public void Utf8XmlWriter_encoded_and_utf8_overloads_match_string_wire_output()
    {
        var pRoot = XmlEncodedText.EncodeQName("p:root");
        var xmlnsP = XmlEncodedText.EncodeQName("xmlns:p");
        var uri = XmlEncodedText.EncodeAttributeValue("urn:token");
        var pItem = XmlEncodedText.EncodeQName("p:item");
        var pAttr = XmlEncodedText.EncodeQName("p:a");
        var pEmpty = XmlEncodedText.EncodeQName("p:empty");
        var attrVal = XmlEncodedText.EncodeAttributeValue("Ω😀 &<\"\r\n\t");
        var textVal = XmlEncodedText.EncodeText("ASCII Ω😀 &<\r\n");
        var emptyText = XmlEncodedText.EncodeText("");

        var strSink = new ArrayBufferWriter<byte>();
        var strWriter = new Utf8XmlWriter(strSink, 64, 1024, 256, 65536, namespaceMode: true);
        strWriter.StartElement("p:root");
        strWriter.Attribute("xmlns:p", "urn:token");
        for (int i = 0; i < 4; i++)
        {
            strWriter.StartElement("p:item");
            strWriter.Attribute("p:a", "Ω😀 &<\"\r\n\t");
            strWriter.Text("ASCII Ω😀 &<\r\n");
            strWriter.EndElement();
            strWriter.StartElement("p:empty");
            strWriter.Text("");
            strWriter.EndElement();
        }
        strWriter.EndElement();
        strWriter.Complete();

        var encSink = new ArrayBufferWriter<byte>();
        var encWriter = new Utf8XmlWriter(encSink, 64, 1024, 256, 65536, namespaceMode: true);
        encWriter.StartElement(pRoot);
        encWriter.Attribute(xmlnsP, uri);
        for (int i = 0; i < 4; i++)
        {
            encWriter.StartElement(pItem);
            encWriter.Attribute(pAttr, attrVal);
            encWriter.Text(textVal);
            encWriter.EndElement();
            encWriter.StartElement(pEmpty);
            encWriter.Text(emptyText);
            encWriter.EndElement();
        }
        encWriter.EndElement();
        encWriter.Complete();
        encSink.WrittenSpan.ToArray().ShouldBe(strSink.WrittenSpan.ToArray());

        var utf8Sink = new ArrayBufferWriter<byte>();
        var utf8Writer = new Utf8XmlWriter(utf8Sink, 64, 1024, 256, 65536, namespaceMode: true);
        utf8Writer.StartElementUtf8("p:root"u8);
        utf8Writer.AttributeUtf8("xmlns:p"u8, "urn:token"u8);
        byte[] attrBytes = s_utf8.GetBytes("Ω😀 &<\"\r\n\t");
        byte[] textBytes = s_utf8.GetBytes("ASCII Ω😀 &<\r\n");
        for (int i = 0; i < 4; i++)
        {
            utf8Writer.StartElementUtf8("p:item"u8);
            utf8Writer.AttributeUtf8("p:a"u8, attrBytes);
            utf8Writer.TextUtf8(textBytes);
            utf8Writer.EndElement();
            utf8Writer.StartElementUtf8("p:empty"u8);
            utf8Writer.TextUtf8(ReadOnlySpan<byte>.Empty);
            utf8Writer.EndElement();
        }
        utf8Writer.EndElement();
        utf8Writer.Complete();
        utf8Sink.WrittenSpan.ToArray().ShouldBe(strSink.WrittenSpan.ToArray());
    }

    [Test]
    public void Utf8XmlWriter_enforces_edition_kind_and_quota_rules_for_encoded_text()
    {
        var fifthOnly = XmlEncodedText.EncodeName("\u037F", Xml10Edition.Fifth);
        var qname = XmlEncodedText.EncodeQName("p:item");
        var textOnly = XmlEncodedText.EncodeText("quote\"not-escaped");

        var fourthSink = new ArrayBufferWriter<byte>();
        var fourthWriter = new Utf8XmlWriter(fourthSink, Xml10Edition.Fourth, 16, 64, 16, 4096);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => fourthWriter.StartElement(fifthOnly));

        var nonNsSink = new ArrayBufferWriter<byte>();
        var nonNsWriter = new Utf8XmlWriter(nonNsSink, 16, 64, 16, 4096, namespaceMode: false);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => nonNsWriter.StartElement(qname));

        var attrKindSink = new ArrayBufferWriter<byte>();
        var attrKindWriter = new Utf8XmlWriter(attrKindSink, 16, 64, 16, 4096);
        attrKindWriter.StartElement(XmlEncodedText.EncodeName("r"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => attrKindWriter.Attribute(XmlEncodedText.EncodeName("a"), textOnly));

        var textKindSink = new ArrayBufferWriter<byte>();
        var textKindWriter = new Utf8XmlWriter(textKindSink, 16, 64, 16, 4096);
        textKindWriter.StartElement(XmlEncodedText.EncodeName("r"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => textKindWriter.Text(XmlEncodedText.EncodeName("r")));
    }

    [Test]
    [NonParallelizable]
    public void Utf8XmlWriter_TextValue_formats_scalars_accurately_with_zero_alloc_on_warm_loop()
    {
        var sink = new ArrayBufferWriter<byte>(4096);
        var writer = new Utf8XmlWriter(sink, 16, 64, 16, 65536);
        var root = XmlEncodedText.EncodeName("r");
        var nInt = XmlEncodedText.EncodeName("i");
        var nLong = XmlEncodedText.EncodeName("l");
        var nBool = XmlEncodedText.EncodeName("b");
        var nDbl = XmlEncodedText.EncodeName("d");
        var nDec = XmlEncodedText.EncodeName("m");
        var nGuid = XmlEncodedText.EncodeName("g");
        var nDt = XmlEncodedText.EncodeName("dt");
        var nDto = XmlEncodedText.EncodeName("dto");

        Guid guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef", CultureInfo.InvariantCulture);
        var dt = new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc);
        var dto = new DateTimeOffset(2026, 4, 5, 12, 30, 45, TimeSpan.FromHours(-5));

        writer.StartElement(root);
        writer.StartElement(nInt); writer.TextValue(-42); writer.EndElement();
        writer.StartElement(nLong); writer.TextValue(9876543210123L); writer.EndElement();
        writer.StartElement(nBool); writer.TextValue(true); writer.EndElement();
        writer.StartElement(nDbl); writer.TextValue(3.5); writer.EndElement();
        writer.StartElement(nDbl); writer.TextValue(double.PositiveInfinity); writer.EndElement();
        writer.StartElement(nDec); writer.TextValue(123.45m); writer.EndElement();
        writer.StartElement(nGuid); writer.TextValue(guid); writer.EndElement();
        writer.StartElement(nDt); writer.TextValue(dt); writer.EndElement();
        writer.StartElement(nDto); writer.TextValue(dto); writer.EndElement();
        writer.EndElement();
        writer.Complete();

        string xml = s_utf8.GetString(sink.WrittenSpan);
        xml.ShouldContain("<i>-42</i>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<l>9876543210123</l>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<b>true</b>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<d>3.5</d>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<d>INF</d>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<m>123.45</m>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<g>01234567-89ab-cdef-0123-456789abcdef</g>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<dt>2026-04-05T12:30:45Z</dt>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<dto>2026-04-05T12:30:45-05:00</dto>",Shouldly.Case.Sensitive);

        // Zero managed allocations per item on warm XmlEncodedText + TextValue writes.
        var warmSink = new ArrayBufferWriter<byte>(16384);
        var warmWriter = new Utf8XmlWriter(warmSink, 16, 64, 16, 1_000_000, namespaceMode: true);
        var pRoot = XmlEncodedText.EncodeQName("p:root");
        var xmlnsP = XmlEncodedText.EncodeQName("xmlns:p");
        var uri = XmlEncodedText.EncodeAttributeValue("urn:test");
        var pItem = XmlEncodedText.EncodeQName("p:item");
        var pAttr = XmlEncodedText.EncodeQName("p:a");
        var pVal = XmlEncodedText.EncodeAttributeValue("ok");
        warmWriter.StartElement(pRoot);
        warmWriter.Attribute(xmlnsP, uri);
        // Warm up internal stacks/lists and Tier-1 JIT, retrying up to 3 steady-state windows.
        long minAllocated = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
            {
                warmWriter.StartElement(pItem);
                warmWriter.Attribute(pAttr, pVal);
                warmWriter.TextValue(123);
                warmWriter.EndElement();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
            {
                warmWriter.StartElement(pItem);
                warmWriter.Attribute(pAttr, pVal);
                warmWriter.TextValue(i);
                warmWriter.EndElement();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0L)
                break;
        }
        warmWriter.EndElement();
        warmWriter.Complete();
        minAllocated.ShouldBe(0L);
    }

    [Test]
    public async Task Utf8XmlStreamWriter_encoded_overloads_match_string_output()
    {
        var pRoot = XmlEncodedText.EncodeQName("p:root");
        var xmlnsP = XmlEncodedText.EncodeQName("xmlns:p");
        var uri = XmlEncodedText.EncodeAttributeValue("urn:token");
        var pItem = XmlEncodedText.EncodeQName("p:item");
        var pAttr = XmlEncodedText.EncodeQName("p:a");
        var attrVal = XmlEncodedText.EncodeAttributeValue("Ω😀 &<\"\r\n\t");
        var textVal = XmlEncodedText.EncodeText("ASCII Ω😀 &<\r\n");

        using var ms = new MemoryStream();
        var writer = new Utf8XmlStreamWriter(ms, 64, 1024, 256, 65536, 4096, namespaceMode: true);
        await writer.StartElementAsync(pRoot);
        await writer.AttributeAsync(xmlnsP, uri);
        await writer.StartElementAsync(pItem);
        await writer.AttributeAsync(pAttr, attrVal);
        await writer.TextAsync(textVal);
        await writer.EndElementAsync();
        await writer.EndElementAsync();
        await writer.CompleteAsync();
        await writer.FlushAsync();

        string expected = "<p:root xmlns:p=\"urn:token\"><p:item p:a=\"Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;\">ASCII Ω😀 &amp;&lt;&#xD;\n</p:item></p:root>";
        s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
    }

    [Test]
    public async Task Utf8XmlWriter_and_stream_writer_reject_null_default_and_precanceled_cleanly()
    {
        // Null name on fresh writer (uninitialized name cache) must throw ArgumentNullException, never match null cache slots.
        var sink1 = new ArrayBufferWriter<byte>();
        var w1 = new Utf8XmlWriter(sink1, 16, 64, 16, 4096);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => w1.StartElement((string)null!));

        var sink2 = new ArrayBufferWriter<byte>();
        var w2 = new Utf8XmlWriter(sink2, 16, 64, 16, 4096);
        w2.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => w2.Attribute((string)null!, "v"));

        // Invalid UTF-8 bytes in StartElementUtf8 / AttributeUtf8 throw ArgumentException with parameter name.
        var sink3 = new ArrayBufferWriter<byte>();
        var w3 = new Utf8XmlWriter(sink3, 16, 64, 16, 4096);
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentException>("utf8Name",() => w3.StartElementUtf8(new byte[] { 0xFF }));

        var sink4 = new ArrayBufferWriter<byte>();
        var w4 = new Utf8XmlWriter(sink4, 16, 64, 16, 4096);
        w4.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentException>("utf8Name",() => w4.AttributeUtf8(new byte[] { 0xFF }, "v"u8));

        // default(XmlEncodedText) rejected cleanly on every overload without NullReferenceException.
        var sink5 = new ArrayBufferWriter<byte>();
        var w5 = new Utf8XmlWriter(sink5, 16, 64, 16, 4096);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w5.StartElement(default(XmlEncodedText)));

        var sink6 = new ArrayBufferWriter<byte>();
        var w6 = new Utf8XmlWriter(sink6, 16, 64, 16, 4096);
        w6.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w6.Attribute(default(XmlEncodedText), "v"));

        var sink7 = new ArrayBufferWriter<byte>();
        var w7 = new Utf8XmlWriter(sink7, 16, 64, 16, 4096);
        w7.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w7.Attribute(XmlEncodedText.EncodeName("a"), default(XmlEncodedText)));

        var sink8 = new ArrayBufferWriter<byte>();
        var w8 = new Utf8XmlWriter(sink8, 16, 64, 16, 4096);
        w8.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w8.Text(default(XmlEncodedText)));

        // Pre-canceled token on Utf8XmlStreamWriter must produce a Canceled ValueTask (IsCanceled == true, IsFaulted == false).
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var ms = new MemoryStream();
        var sw = new Utf8XmlStreamWriter(ms, 16, 64, 16, 4096, 256);
        ValueTask vt = sw.StartElementAsync("r", cts.Token);
        vt.IsCanceled.ShouldBeTrue();
        vt.IsFaulted.ShouldBeFalse();
        await Should.ThrowAsync<OperationCanceledException>(() => vt.AsTask());
    }
}
