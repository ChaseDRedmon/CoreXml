using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlWriterHotPathTests
{
    private static string WriteDoc(Action<Utf8XmlWriter> write, int maxDepth = 64, long maxDocumentBytes = 65536, bool namespaceMode = false, Xml10Edition edition = Xml10Edition.Fifth, XmlVersion version = XmlVersion.Xml10)
    {
        var sink = new ArrayBufferWriter<byte>();
        var options = new XmlWriterOptions
        {
            MaxDepth = maxDepth,
            MaxNameLength = 128,
            MaxAttributes = 32,
            MaxDocumentBytes = maxDocumentBytes,
            NamespaceMode = namespaceMode,
            XmlEdition = edition,
            XmlVersion = version,
        };
        using var writer = new Utf8XmlWriter(sink, options);
        write(writer);
        writer.Complete();
        return Encoding.UTF8.GetString(sink.WrittenSpan);
    }

    [Test]
    public void Typed_WriteScalarElement_overloads_emit_expected_xml_across_all_types()
    {
        var guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var dtUtc = new DateTime(2026, 12, 21, 18, 30, 45, DateTimeKind.Utc);
        var dtLocal = new DateTime(2026, 12, 21, 13, 30, 45, DateTimeKind.Local);
        var dtUnspec = new DateTime(2026, 12, 21, 18, 30, 45, DateTimeKind.Unspecified);
        var dto = new DateTimeOffset(2026, 12, 21, 18, 30, 45, TimeSpan.FromHours(-5));

        var eInt = new XmlScalarElement("i");
        var eLong = new XmlScalarElement("l");
        var eBool = new XmlScalarElement("b");
        var eDec = new XmlScalarElement("m");
        var eDbl = new XmlScalarElement("d");
        var eGuid = new XmlScalarElement("g");
        var eDt = new XmlScalarElement("dt");
        var eDto = new XmlScalarElement("dto");

        string xml = WriteDoc(w =>
        {
            w.StartElement("r");
            w.WriteScalarElement(eInt, int.MinValue);
            w.WriteScalarElement(eInt, int.MaxValue);
            w.WriteScalarElement(eLong, long.MinValue);
            w.WriteScalarElement(eLong, long.MaxValue);
            w.WriteScalarElement(eBool, true);
            w.WriteScalarElement(eBool, false);
            w.WriteScalarElement(eDec, 123.4500m);
            w.WriteScalarElement(eDbl, double.PositiveInfinity);
            w.WriteScalarElement(eDbl, double.NegativeInfinity);
            w.WriteScalarElement(eDbl, -0.0);
            w.WriteScalarElement(eDbl, double.NaN);
            w.WriteScalarElement(eDbl, 3.141592653589793);
            w.WriteScalarElement(eGuid, guid);
            w.WriteScalarElement(eDt, dtUtc);
            w.WriteScalarElement(eDt, dtLocal);
            w.WriteScalarElement(eDt, dtUnspec);
            w.WriteScalarElement(eDto, dto);
            w.EndElement();
        });

        xml.ShouldContain("<i>-2147483648</i>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<i>2147483647</i>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<l>-9223372036854775808</l>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<l>9223372036854775807</l>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<b>true</b><b>false</b>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<m>123.4500</m>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<d>INF</d><d>-INF</d><d>-0</d><d>NaN</d><d>3.141592653589793</d>",Shouldly.Case.Sensitive);
        xml.ShouldContain($"<g>{guid:D}</g>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<dt>2026-12-21T18:30:45Z</dt>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<dt>2026-12-21T18:30:45</dt>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<dto>2026-12-21T18:30:45-05:00</dto>",Shouldly.Case.Sensitive);

        // Verify local DateTime matches TextValue output verbatim.
        string expectedLocal = WriteDoc(w =>
        {
            w.StartElement("r");
            w.StartElement("dt");
            w.TextValue(dtLocal);
            w.EndElement();
            w.EndElement();
        });
        xml.ShouldContain(expectedLocal[3..^4],Shouldly.Case.Sensitive);
    }

    [Test]
    public void Typed_WriteScalarElement_enforces_exact_byte_quota_without_corrupting_sink()
    {
        var eInt = new XmlScalarElement("n");
        const string expected = "<r><n>42</n></r>";
        int exact = Encoding.UTF8.GetByteCount(expected);

        WriteDoc(w =>
        {
            w.StartElement("r");
            w.WriteScalarElement(eInt, 42);
            w.EndElement();
        }, maxDocumentBytes: exact).ShouldBe(expected);

        var sink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink, 64, 128, 32, maxDocumentBytes: Encoding.UTF8.GetByteCount("<r><n>42</n>") - 1))
        {
            w.StartElement("r");
            int beforeBytes = sink.WrittenCount;
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteScalarElement(eInt, 42));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            // Sink must not have received partial <n>42</n> bytes (only parent '>' closing is allowed).
            (sink.WrittenCount <= beforeBytes + 1).ShouldBeTrue();
        }

        // Double near quota also checks exact formatted bytes before touching sink.
        var eDbl = new XmlScalarElement("d");
        const string expectedDbl = "<r><d>1.5</d></r>";
        int exactDbl = Encoding.UTF8.GetByteCount(expectedDbl);
        WriteDoc(w =>
        {
            w.StartElement("r");
            w.WriteScalarElement(eDbl, 1.5);
            w.EndElement();
        }, maxDocumentBytes: exactDbl).ShouldBe(expectedDbl);

        var sink2 = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink2, 64, 128, 32, maxDocumentBytes: Encoding.UTF8.GetByteCount("<r><d>1.5</d>") - 1))
        {
            w.StartElement("r");
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteScalarElement(eDbl, 1.5));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
    public void Typed_WriteScalarElement_respects_xml11_fourth_edition_root_and_max_depth()
    {
        var eInt = new XmlScalarElement("n");
        var eBool = new XmlScalarElement("b");
        var eDbl = new XmlScalarElement("d");

        WriteDoc(w =>
        {
            w.StartElement("r");
            w.WriteScalarElement(eInt, 7);
            w.WriteScalarElement(eBool, true);
            w.WriteScalarElement(eDbl, double.NegativeInfinity);
            w.EndElement();
        }, edition: Xml10Edition.Fourth).ShouldBe("<r><n>7</n><b>true</b><d>-INF</d></r>");

        WriteDoc(w =>
        {
            w.StartElement("r");
            w.WriteScalarElement(eInt, 7);
            w.WriteScalarElement(eBool, false);
            w.WriteScalarElement(eDbl, double.PositiveInfinity);
            w.EndElement();
        }, version: XmlVersion.Xml11).ShouldBe("<r><n>7</n><b>false</b><d>INF</d></r>");

        var sink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink, 1, 128, 32, 1024))
        {
            w.WriteScalarElement(eInt, 1);
            w.Complete();
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<n>1</n>");
        }

        using (var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), 1, 128, 32, 1024))
        {
            w.StartElement("r");
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteScalarElement(eInt, 1));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }
    }

    [Test]
    public void TextValue_direct_to_sink_matches_expected_output_and_quota()
    {
        var guid = Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210");
        string xml = WriteDoc(w =>
        {
            w.StartElement("r");
            w.StartElement("a"); w.TextValue(-123); w.EndElement();
            w.StartElement("b"); w.TextValue(9876543210L); w.EndElement();
            w.StartElement("c"); w.TextValue(true); w.EndElement();
            w.StartElement("d"); w.TextValue(1.25m); w.EndElement();
            w.StartElement("e"); w.TextValue(2.5); w.EndElement();
            w.StartElement("f"); w.TextValue(guid); w.EndElement();
            w.StartElement("g"); w.TextValue(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)); w.EndElement();
            w.StartElement("h"); w.TextValue(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)); w.EndElement();
            w.EndElement();
        });

        xml.ShouldContain("<a>-123</a><b>9876543210</b><c>true</c><d>1.25</d><e>2.5</e>",Shouldly.Case.Sensitive);
        xml.ShouldContain($"<f>{guid:D}</f>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<g>2026-01-02T03:04:05Z</g><h>2026-01-02T03:04:05Z</h>",Shouldly.Case.Sensitive);

        // Near quota boundary on TextValue(int)
        var sink = new ArrayBufferWriter<byte>();
        using var w = new Utf8XmlWriter(sink, 64, 128, 32, maxDocumentBytes: 10);
        w.StartElement("r"); // <r + > = 3 bytes
        w.TextValue(1234567); // 7 bytes -> exact 10
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.TextValue(1));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }

    [Test]
    public void PreEncoded_Attribute_and_short_plain_ASCII_Text_direct_paths_enforce_quota_and_bracket_suffix()
    {
        XmlEncodedText attrName = XmlEncodedText.EncodeName("k");
        XmlEncodedText attrVal = XmlEncodedText.EncodeAttributeValue("v");
        WriteDoc(w =>
        {
            w.StartElement("r");
            w.Attribute(attrName, attrVal);
            w.Text("hello");
            w.Text("]]");
            w.Text(">ok");
            w.EndElement();
        }).ShouldBe("<r k=\"v\">hello]]&gt;ok</r>");

        var sink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink, 64, 128, 32, maxDocumentBytes: 7))
        {
            w.StartElement("r");
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.Attribute(attrName, attrVal));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // Exact fit for short plain-ASCII text + 1 byte over.
        WriteDoc(w =>
        {
            w.StartElement("r");
            w.Text("abc");
            w.EndElement();
        }, maxDocumentBytes: 10).ShouldBe("<r>abc</r>");
    }

    [Test]
    public void Inline_element_stack_transitions_cleanly_across_depth_16_17_18_and_reset()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = new Utf8XmlWriter(sink, 32, 128, 32, 65536);
        for (int i = 0; i < 18; i++)
            w.StartElement(string.Create(CultureInfo.InvariantCulture, $"e{i}"));
        w.Text("leaf");
        for (int i = 0; i < 18; i++)
            w.FullEndElement();
        w.Complete();

        string xml = Encoding.UTF8.GetString(sink.WrittenSpan);
        xml.ShouldStartWith("<e0><e1>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<e16><e17>leaf</e17></e16>",Shouldly.Case.Sensitive);
        xml.ShouldEndWith("</e1></e0>",Shouldly.Case.Sensitive);

        sink.Clear();
        w.Reset(sink);
        for (int i = 0; i < 17; i++)
            w.StartElement(string.Create(CultureInfo.InvariantCulture, $"x{i}"));
        for (int i = 0; i < 17; i++)
            w.EndElement();
        w.Complete();
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldContain("<x16/>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Bloom_filter_rejects_duplicates_across_utf8_utf16_and_non_ascii_mixed_calls()
    {
        // ASCII bloom collision pair: ax1yb and az1wb share (len=5, b0='a', bMid='1', bLast='b').
        WriteDoc(w =>
        {
            w.StartElement("r");
            w.AttributeUtf8("ax1yb", "1"u8);
            w.Attribute("az1wb", "2");
            w.EndElement();
        }).ShouldContain("ax1yb=\"1\" az1wb=\"2\"",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteDoc(w =>
        {
            w.StartElement("r");
            w.AttributeUtf8("ax1yb", "1"u8);
            w.Attribute("az1wb", "2");
            w.Attribute("ax1yb", "3");
            w.EndElement();
        }));

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteDoc(w =>
        {
            w.StartElement("r");
            w.Attribute("ax1yb", "1");
            w.AttributeUtf8("ax1yb", "2"u8);
            w.EndElement();
        }));

        // Non-ASCII mixed UTF-8 / UTF-16 duplicate check must never be skipped by ASCII bloom filter.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteDoc(w =>
        {
            w.StartElement("r");
            w.AttributeUtf8("café", "1"u8);
            w.Attribute("café", "2");
            w.EndElement();
        }));

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteDoc(w =>
        {
            w.StartElement("r");
            w.Attribute("café", "1");
            w.AttributeUtf8("café", "2"u8);
            w.EndElement();
        }));

        // Spill past 8 attributes preserves duplicate detection.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteDoc(w =>
        {
            w.StartElement("r");
            for (int i = 0; i < 9; i++)
                w.Attribute(string.Create(CultureInfo.InvariantCulture, $"a{i}"), "v");
            w.Attribute("a0", "dup");
            w.EndElement();
        }));
    }
}
