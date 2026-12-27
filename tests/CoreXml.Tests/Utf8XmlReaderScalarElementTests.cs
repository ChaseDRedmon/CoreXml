using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class Utf8XmlReaderScalarElementTests
{
    private static readonly XmlScalarElement EInt = new("i");
    private static readonly XmlScalarElement ELong = new("l");
    private static readonly XmlScalarElement EBool = new("b");
    private static readonly XmlScalarElement EDec = new("m");
    private static readonly XmlScalarElement EDbl = new("d");
    private static readonly XmlScalarElement EGuid = new("g");
    private static readonly XmlScalarElement EDt = new("dt");
    private static readonly XmlScalarElement EDto = new("dto");

    [Test]
    public void Typed_TryReadElement_methods_read_values_entities_and_whitespace()
    {
        var guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        string xml = "<r>" +
                     "<i> &#x34;&#x32;\t</i>" +
                     "<l> -9223372036854775808 </l>" +
                     "<b> 1 </b>" +
                     "<b>false</b>" +
                     "<m> 123.4500 </m>" +
                     "<d>INF</d><d>-INF</d><d>-0</d><d>2.5</d>" +
                     $"<g> {guid:D} </g>" +
                     "<dt>\u00A02026-12-21T18:30:45Z\u00A0</dt>" +
                     "<dto> 2026-12-21T18:30:45-05:00 </dto>" +
                     "</r>";
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var reader = new Utf8XmlReader(data);

        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);

        reader.TryReadInt32Element(EInt, out int iv).ShouldBeTrue();
        iv.ShouldBe(42);

        reader.TryReadInt64Element(ELong, out long lv).ShouldBeTrue();
        lv.ShouldBe(long.MinValue);

        reader.TryReadBooleanElement(EBool, out bool bv1).ShouldBeTrue();
        bv1.ShouldBeTrue();
        reader.TryReadBooleanElement(EBool, out bool bv2).ShouldBeTrue();
        bv2.ShouldBeFalse();

        reader.TryReadDecimalElement(EDec, out decimal mv).ShouldBeTrue();
        mv.ShouldBe(123.4500m);

        reader.TryReadDoubleElement(EDbl, out double d1).ShouldBeTrue();
        double.IsPositiveInfinity(d1).ShouldBeTrue();
        reader.TryReadDoubleElement(EDbl, out double d2).ShouldBeTrue();
        double.IsNegativeInfinity(d2).ShouldBeTrue();
        reader.TryReadDoubleElement(EDbl, out double d3).ShouldBeTrue();
        (d3 == 0 && double.IsNegative(d3)).ShouldBeTrue();
        reader.TryReadDoubleElement(EDbl, out double d4).ShouldBeTrue();
        d4.ShouldBe(2.5);

        reader.TryReadGuidElement(EGuid, out Guid gv).ShouldBeTrue();
        gv.ShouldBe(guid);

        reader.TryReadDateTimeElement(EDt, out DateTime dtv).ShouldBeTrue();
        dtv.ToUniversalTime().ShouldBe(new DateTime(2026, 12, 21, 18, 30, 45, DateTimeKind.Utc));

        reader.TryReadDateTimeOffsetElement(EDto, out DateTimeOffset dtov).ShouldBeTrue();
        dtov.ShouldBe(new DateTimeOffset(2026, 12, 21, 18, 30, 45, TimeSpan.FromHours(-5)));

        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.EndElement);
        Encoding.UTF8.GetString(reader.NameSpan).ShouldBe("r");
    }
    [TestCase("<r><other>42</other></r>","other")]
    [TestCase("<r><i>notanint</i></r>","i")]
    [TestCase("<r><i>999999999999999999</i></r>","i")]
    [TestCase("<r><i a=\"1\">42</i></r>","i")]
    [TestCase("<r><i><child>42</child></i></r>","i")]
    public void Typed_TryReadElement_rolls_back_cleanly_on_mismatch_or_parse_failure(string xml, string expectedTag)
    {
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var reader = new Utf8XmlReader(data);
        reader.Read().ShouldBeTrue();
        long consumedBefore = reader.BytesConsumed;

        reader.TryReadInt32Element(EInt, out int iv).ShouldBeFalse();
        iv.ShouldBe(0);
        reader.BytesConsumed.ShouldBe(consumedBefore);

        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        Encoding.UTF8.GetString(reader.NameSpan).ShouldBe(expectedTag);
    }

    [Test]
    public void Typed_TryReadElement_respects_max_depth_xml11_and_fourth_edition()
    {
        byte[] data = "<r><i>7</i></r>"u8.ToArray();

        var rDepth = new Utf8XmlReader(data, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxDepth = 1 }));
        rDepth.Read().ShouldBeTrue();
        rDepth.TryReadInt32Element(EInt, out _).ShouldBeFalse();

        var r4 = new Utf8XmlReader(data, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));
        r4.Read().ShouldBeTrue();
        r4.TryReadInt32Element(EInt, out _).ShouldBeFalse();

        byte[] data11 = "<?xml version=\"1.1\"?><r><i>7</i></r>"u8.ToArray();
        var r11 = new Utf8XmlReader(data11, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }));
        r11.Read().ShouldBeTrue(); // XmlDeclaration
        r11.Read().ShouldBeTrue(); // <r>
        r11.TryReadInt32Element(EInt, out _).ShouldBeFalse();
    }

    [Test]
    public void Zero_copy_element_stack_handles_overflow_self_closing_sibling_skip_and_state_capture()
    {
        // Depth 35 crosses the 32-entry inline offset limit into overflow and back.
        var sb = new StringBuilder();
        for (int i = 0; i < 35; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<e{i}>");
        sb.Append("<leaf/>");
        string longName = "L" + new string('a', 260);
        sb.Append('<').Append(longName).Append("/>");
        sb.Append("<i>1</i><i>2</i>");
        sb.Append("<skip><nested>x</nested></skip>");
        for (int i = 34; i >= 0; i--)
            sb.Append(CultureInfo.InvariantCulture, $"</e{i}>");

        byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
        var reader = new Utf8XmlReader(data);

        for (int i = 0; i < 35; i++)
        {
            reader.Read().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.StartElement);
            Encoding.UTF8.GetString(reader.NameSpan).ShouldBe(string.Create(CultureInfo.InvariantCulture, $"e{i}"));
        }

        // Capture CurrentState at depth 35 (>32 overflow) and resume on a fresh slice.
        Utf8XmlReaderState overflowState = reader.CurrentState;
        int resumeAt = (int)reader.BytesConsumed;
        var resumed = new Utf8XmlReader(data.AsSpan(resumeAt), isFinalBlock: true, state: overflowState);

        resumed.Read().ShouldBeTrue(); // <leaf
        resumed.Read().ShouldBeTrue(); // />
        resumed.IsEmptyElement.ShouldBeTrue();
        Encoding.UTF8.GetString(resumed.NameSpan).ShouldBe("leaf");

        resumed.Read().ShouldBeTrue(); // <longName
        resumed.Read().ShouldBeTrue(); // />
        resumed.IsEmptyElement.ShouldBeTrue();
        Encoding.UTF8.GetString(resumed.NameSpan).ShouldBe(longName);

        resumed.Read().ShouldBeTrue(); // <i>
        resumed.Read().ShouldBeTrue(); // 1
        resumed.TryMoveToSibling(EInt).ShouldBeTrue();
        resumed.Read().ShouldBeTrue(); // 2
        resumed.Read().ShouldBeTrue(); // </i>

        resumed.Read().ShouldBeTrue(); // <skip>
        resumed.TrySkip().ShouldBeTrue();
        resumed.TokenType.ShouldBe(XmlTokenType.EndElement);
        Encoding.UTF8.GetString(resumed.NameSpan).ShouldBe("skip");

        for (int i = 34; i >= 0; i--)
        {
            resumed.Read().ShouldBeTrue();
            resumed.TokenType.ShouldBe(XmlTokenType.EndElement);
            Encoding.UTF8.GetString(resumed.NameSpan).ShouldBe(string.Create(CultureInfo.InvariantCulture, $"e{i}"));
        }
        resumed.Read().ShouldBeFalse();

        // Also test CurrentState capture at depth 10 (<=32 inline offset mode).
        var rInline = new Utf8XmlReader(data);
        for (int i = 0; i < 10; i++)
            rInline.Read().ShouldBeTrue();
        Utf8XmlReaderState inlineState = rInline.CurrentState;
        var r2 = new Utf8XmlReader(data.AsSpan((int)rInline.BytesConsumed), isFinalBlock: true, state: inlineState);
        r2.Read().ShouldBeTrue();
        Encoding.UTF8.GetString(r2.NameSpan).ShouldBe("e10");
        r2.CurrentDepth.ShouldBe(11);

        // Long inline self-closing name at depth 1 (>256 bytes, inline offset slot).
        byte[] longSelfClosing = Encoding.UTF8.GetBytes($"<{longName}/>");
        var rLong = new Utf8XmlReader(longSelfClosing);
        rLong.Read().ShouldBeTrue();
        rLong.Read().ShouldBeTrue();
        rLong.IsEmptyElement.ShouldBeTrue();
        Encoding.UTF8.GetString(rLong.NameSpan).ShouldBe(longName);
        rLong.Read().ShouldBeFalse();
    }
}
