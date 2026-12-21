using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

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

    [Fact]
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

        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);

        Assert.True(reader.TryReadInt32Element(EInt, out int iv));
        Assert.Equal(42, iv);

        Assert.True(reader.TryReadInt64Element(ELong, out long lv));
        Assert.Equal(long.MinValue, lv);

        Assert.True(reader.TryReadBooleanElement(EBool, out bool bv1));
        Assert.True(bv1);
        Assert.True(reader.TryReadBooleanElement(EBool, out bool bv2));
        Assert.False(bv2);

        Assert.True(reader.TryReadDecimalElement(EDec, out decimal mv));
        Assert.Equal(123.4500m, mv);

        Assert.True(reader.TryReadDoubleElement(EDbl, out double d1));
        Assert.True(double.IsPositiveInfinity(d1));
        Assert.True(reader.TryReadDoubleElement(EDbl, out double d2));
        Assert.True(double.IsNegativeInfinity(d2));
        Assert.True(reader.TryReadDoubleElement(EDbl, out double d3));
        Assert.True(d3 == 0 && double.IsNegative(d3));
        Assert.True(reader.TryReadDoubleElement(EDbl, out double d4));
        Assert.Equal(2.5, d4);

        Assert.True(reader.TryReadGuidElement(EGuid, out Guid gv));
        Assert.Equal(guid, gv);

        Assert.True(reader.TryReadDateTimeElement(EDt, out DateTime dtv));
        Assert.Equal(new DateTime(2026, 12, 21, 18, 30, 45, DateTimeKind.Utc), dtv.ToUniversalTime());

        Assert.True(reader.TryReadDateTimeOffsetElement(EDto, out DateTimeOffset dtov));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 18, 30, 45, TimeSpan.FromHours(-5)), dtov);

        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.EndElement, reader.TokenType);
        Assert.Equal("r", Encoding.UTF8.GetString(reader.NameSpan));
    }

    [Theory]
    [InlineData("<r><other>42</other></r>", "other")]
    [InlineData("<r><i>notanint</i></r>", "i")]
    [InlineData("<r><i>999999999999999999</i></r>", "i")]
    [InlineData("<r><i a=\"1\">42</i></r>", "i")]
    [InlineData("<r><i><child>42</child></i></r>", "i")]
    public void Typed_TryReadElement_rolls_back_cleanly_on_mismatch_or_parse_failure(string xml, string expectedTag)
    {
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var reader = new Utf8XmlReader(data);
        Assert.True(reader.Read());
        long consumedBefore = reader.BytesConsumed;

        Assert.False(reader.TryReadInt32Element(EInt, out int iv));
        Assert.Equal(0, iv);
        Assert.Equal(consumedBefore, reader.BytesConsumed);

        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
        Assert.Equal(expectedTag, Encoding.UTF8.GetString(reader.NameSpan));
    }

    [Fact]
    public void Typed_TryReadElement_respects_max_depth_xml11_and_fourth_edition()
    {
        byte[] data = "<r><i>7</i></r>"u8.ToArray();

        var rDepth = new Utf8XmlReader(data, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxDepth = 1 }));
        Assert.True(rDepth.Read());
        Assert.False(rDepth.TryReadInt32Element(EInt, out _));

        var r4 = new Utf8XmlReader(data, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));
        Assert.True(r4.Read());
        Assert.False(r4.TryReadInt32Element(EInt, out _));

        byte[] data11 = "<?xml version=\"1.1\"?><r><i>7</i></r>"u8.ToArray();
        var r11 = new Utf8XmlReader(data11, true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }));
        Assert.True(r11.Read()); // XmlDeclaration
        Assert.True(r11.Read()); // <r>
        Assert.False(r11.TryReadInt32Element(EInt, out _));
    }

    [Fact]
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
            Assert.True(reader.Read());
            Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"e{i}"), Encoding.UTF8.GetString(reader.NameSpan));
        }

        // Capture CurrentState at depth 35 (>32 overflow) and resume on a fresh slice.
        Utf8XmlReaderState overflowState = reader.CurrentState;
        int resumeAt = (int)reader.BytesConsumed;
        var resumed = new Utf8XmlReader(data.AsSpan(resumeAt), isFinalBlock: true, state: overflowState);

        Assert.True(resumed.Read()); // <leaf
        Assert.True(resumed.Read()); // />
        Assert.True(resumed.IsEmptyElement);
        Assert.Equal("leaf", Encoding.UTF8.GetString(resumed.NameSpan));

        Assert.True(resumed.Read()); // <longName
        Assert.True(resumed.Read()); // />
        Assert.True(resumed.IsEmptyElement);
        Assert.Equal(longName, Encoding.UTF8.GetString(resumed.NameSpan));

        Assert.True(resumed.Read()); // <i>
        Assert.True(resumed.Read()); // 1
        Assert.True(resumed.TryMoveToSibling(EInt));
        Assert.True(resumed.Read()); // 2
        Assert.True(resumed.Read()); // </i>

        Assert.True(resumed.Read()); // <skip>
        Assert.True(resumed.TrySkip());
        Assert.Equal(XmlTokenType.EndElement, resumed.TokenType);
        Assert.Equal("skip", Encoding.UTF8.GetString(resumed.NameSpan));

        for (int i = 34; i >= 0; i--)
        {
            Assert.True(resumed.Read());
            Assert.Equal(XmlTokenType.EndElement, resumed.TokenType);
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"e{i}"), Encoding.UTF8.GetString(resumed.NameSpan));
        }
        Assert.False(resumed.Read());

        // Also test CurrentState capture at depth 10 (<=32 inline offset mode).
        var rInline = new Utf8XmlReader(data);
        for (int i = 0; i < 10; i++)
            Assert.True(rInline.Read());
        Utf8XmlReaderState inlineState = rInline.CurrentState;
        var r2 = new Utf8XmlReader(data.AsSpan((int)rInline.BytesConsumed), isFinalBlock: true, state: inlineState);
        Assert.True(r2.Read());
        Assert.Equal("e10", Encoding.UTF8.GetString(r2.NameSpan));
        Assert.Equal(11, r2.CurrentDepth);

        // Long inline self-closing name at depth 1 (>256 bytes, inline offset slot).
        byte[] longSelfClosing = Encoding.UTF8.GetBytes($"<{longName}/>");
        var rLong = new Utf8XmlReader(longSelfClosing);
        Assert.True(rLong.Read());
        Assert.True(rLong.Read());
        Assert.True(rLong.IsEmptyElement);
        Assert.Equal(longName, Encoding.UTF8.GetString(rLong.NameSpan));
        Assert.False(rLong.Read());
    }
}
