using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlEscapeScanTests
{
    private static bool Escape(int value, bool attribute) =>
        value is '&' or '<' or '>' or '\r' || (attribute && value is '"' or '\t' or '\n');

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Search_OnlyTheXmlEscapeSetMatches(bool attribute)
    {
        char[] chars = new char[133];
        byte[] bytes = new byte[133];
        Array.Fill(chars, 'x');
        Array.Fill(bytes, (byte)'x');
        for (int i = 0; i <= char.MaxValue; i++)
        {
            int index = i % chars.Length;
            int expected = Escape(i, attribute) ? index : -1;
            chars[index] = (char)i;
            Assert.Equal(expected, XmlEscapeScan.IndexOf(chars, attribute));
            chars[index] = 'x';
            if (i <= byte.MaxValue)
            {
                bytes[index] = (byte)i;
                Assert.Equal(expected, XmlEscapeScan.IndexOf(bytes, attribute));
                bytes[index] = (byte)'x';
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Search_ReturnsEarliestHitInUnalignedSlices(bool attribute)
    {
        foreach (int length in new[] { 0, 1, 31, 32, 63, 64, 65, 95, 96, 127, 128, 129, 191, 192, 193 })
        {
            string source = "<" + new string('x', length) + ">";
            char[] chars = source.ToCharArray();
            byte[] bytes = Encoding.UTF8.GetBytes(source);
            for (int i = length; i >= 0; i--)
            {
                // The second hit can lie in an earlier packed lane than the first.
                if (i < length)
                {
                    chars[i + 1] = '&';
                    bytes[i + 1] = (byte)'&';
                }
                int expected = i == length ? -1 : i;
                Assert.Equal(expected, XmlEscapeScan.IndexOf(chars.AsSpan(1, length), attribute));
                Assert.Equal(expected, XmlEscapeScan.IndexOf(bytes.AsSpan(1, length), attribute));
            }
        }
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("\"\t\n")]
    [InlineData("\t\n\r<&>\"")]
    [InlineData("\uFFFD\uE000Ω😀")]
    [InlineData("😃\n<\t&\"")]
    public void Writers_KeepEscapedBytesAndUsageFlags(string fragment)
    {
        foreach (int pad in new[] { 0, 30, 31, 32, 62, 63, 64, 65, 127, 1023 })
        {
            string value = new string('x', pad) + fragment + new string('y', pad);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            string text = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;");
            string attr = text.Replace("\"", "&quot;").Replace("\t", "&#x9;").Replace("\n", "&#xA;");
            var builder = new StringBuilder("prefix");
            FastXmlEscape.AppendText(builder, value);
            FastXmlEscape.AppendAttribute(builder, value);
            Assert.Equal("prefix" + text + attr, builder.ToString());
            foreach (var encoded in new[] { XmlEncodedText.EncodeText(value), XmlEncodedText.EncodeText(bytes) })
            {
                Assert.Equal(text, Encoding.UTF8.GetString(encoded.EncodedUtf8Bytes));
                Assert.True(encoded.IsPreEscapedText);
                Assert.Equal(string.Equals(attr, value, StringComparison.Ordinal), encoded.IsPreEscapedAttribute);
            }
            foreach (var encoded in new[] { XmlEncodedText.EncodeAttributeValue(value), XmlEncodedText.EncodeAttributeValue(bytes) })
            {
                Assert.Equal(attr, Encoding.UTF8.GetString(encoded.EncodedUtf8Bytes));
                Assert.True(encoded.IsPreEscapedAttribute);
                Assert.False(encoded.IsPreEscapedText);
            }

            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink);
            writer.StartElement("e");
            writer.Attribute("a", value);
            writer.AttributeUtf8("b", bytes);
            writer.Text(value);
            writer.TextUtf8(bytes);
            writer.EndElement();
            writer.Complete();
            Assert.Equal($"<e a=\"{attr}\" b=\"{attr}\">{text}{text}</e>", Encoding.UTF8.GetString(sink.WrittenSpan));
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(255)]
    public void Append_SwitchesBetweenLongRunsAndDenseEntities(int width)
    {
        string pad = new('漢', width);
        string value = pad + "&" + pad + "\"" + pad + "<>&\n\r\t" + pad + "\r";
        string text = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;");
        string attr = text.Replace("\"", "&quot;").Replace("\t", "&#x9;").Replace("\n", "&#xA;");
        var builder = new StringBuilder("start ");
        FastXmlEscape.AppendAttribute(builder, value);
        FastXmlEscape.AppendText(builder, value);
        Assert.Equal("start " + attr + text, builder.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectUtf8Escaping_HandlesGrowthDenseChunksAndSparseTails(bool attribute)
    {
        foreach (int length in new[] { 31, 32, 33, 84, 85, 86, 510, 511, 512, 513, 1023, 1024 })
        {
            string prefix = new('&', 3 + length);
            string tail = new string('漢', 1025) + "\té\"&\n";
            string value = prefix + "😀" + string.Concat(System.Linq.Enumerable.Repeat("\t<é\r\"🙂\n>&", 129)) + tail;
            string expected = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;");
            if (attribute)
                expected = expected.Replace("\"", "&quot;").Replace("\t", "&#x9;").Replace("\n", "&#xA;");
            byte[] utf8 = Encoding.UTF8.GetBytes("start " + expected);
            foreach (int initialSize in new[] { 0, 17, 535, 8192, utf8.Length })
            {
                var buffer = new FastUtf8Buffer(new byte[initialSize]);
                try
                {
                    buffer.Write("start "u8);
                    if (attribute) FastXmlEscape.WriteAttribute(ref buffer, value);
                    else FastXmlEscape.WriteText(ref buffer, value);
                    Assert.True(utf8.AsSpan().SequenceEqual(buffer.WrittenSpan));
                }
                finally { buffer.Dispose(); }
            }
        }
    }

    [Theory]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(8193)]
    public void NonAsciiChunks_RespectExactByteLimitsAcrossResets(int length)
    {
        string value = new string('漢', length) + "😀" + new string('\uFFFD', 1024) + "]]";
        string xml = $"<e>{value}&gt;</e>";
        int limit = Encoding.UTF8.GetByteCount(xml);
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(output, 8, 32, 4, limit);
        for (int i = 0; i < 2; i++)
        {
            output.ResetWrittenCount();
            writer.Reset();
            writer.StartElement("e");
            writer.Text(value);
            writer.Text(">");
            writer.EndElement();
            writer.Complete();
            Assert.Equal(xml, Encoding.UTF8.GetString(output.WrittenSpan));
            Assert.Equal(limit, output.WrittenCount);
        }
        output.ResetWrittenCount();
        using var limited = new Utf8XmlWriter(output, 8, 32, 4, limit - 1);
        limited.StartElement("e");
        limited.Text(value);
        limited.Text(">");
        Assert.Throws<InvalidOperationException>(() => limited.EndElement());
        Assert.True(output.WrittenCount < limit);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void MixedStringAttribute_ChargesEachScalarAndEscapeOnce(int length)
    {
        const string tail = "é漢\uE000\uFFFD\"&<>\t\n\r😀";
        const string escaped = "é漢\uE000\uFFFD&quot;&amp;&lt;&gt;&#x9;&#xA;&#xD;😀";
        string prefix = new string('x', length - tail.Length);
        byte[] expected = Encoding.UTF8.GetBytes($"<e a=\"{prefix}{escaped}\">x</e>");
        var output = new ArrayBufferWriter<byte>();
        void Write(string value, int quota)
        {
            output.ResetWrittenCount();
            using var writer = new Utf8XmlWriter(output, 8, 32, 4, quota, namespaceMode: true);
            writer.StartElement("e");
            writer.Attribute("a", value);
            writer.Text("x");
            writer.EndElement();
            writer.Complete();
        }

        string value = prefix + tail;
        Assert.True(Utf8XmlPrimitives.HasOnlyValidXmlChars(value));
        Write(value, expected.Length);
        Assert.True(expected.AsSpan().SequenceEqual(output.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => Write(value, expected.Length - 1));

        byte[] pendingTag = Encoding.UTF8.GetBytes($"<e a=\"{prefix}{escaped}\"/>");
        output.ResetWrittenCount();
        using (var exact = new Utf8XmlWriter(output, 8, 32, 4, long.MaxValue, namespaceMode: true,
                   lexicalMode: false, maxPendingTagBytes: pendingTag.Length))
        {
            exact.StartElement("e");
            exact.Attribute("a", value);
            exact.EndElement();
            exact.Complete();
            Assert.True(pendingTag.AsSpan().SequenceEqual(output.WrittenSpan));
        }
        output.ResetWrittenCount();
        using (var limited = new Utf8XmlWriter(output, 8, 32, 4, long.MaxValue, namespaceMode: true,
                   lexicalMode: false, maxPendingTagBytes: pendingTag.Length - 1))
        {
            limited.StartElement("e");
            Assert.Throws<InvalidOperationException>(() => limited.Attribute("a", value));
            Assert.Equal(0, output.WrittenCount);
        }

        foreach (string suffix in new[] { "\uD800\u0001", "\uDC00\uFFFF", "\uFFFF\uD800", "\u0001\uDC00" })
        {
            Assert.False(Utf8XmlPrimitives.HasOnlyValidXmlChars(value + suffix));
            var error = Assert.Throws<ArgumentException>(() => Write(value + suffix, expected.Length + 32));
            Assert.Equal("value", error.ParamName);
            string message = char.IsSurrogate(suffix[0]) ? "Unpaired UTF-16 surrogate" : "An invalid XML character";
            Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NamespaceAttribute_QuotasUseEncodedBytesAndRejectInvalidInput(bool utf8)
    {
        string value = new string('漢', 1023) + "😀";
        string xml = $"<e a=\"{value}\">x</e>";
        int limit = Encoding.UTF8.GetByteCount(xml);
        var output = new ArrayBufferWriter<byte>();
        void Write(string input, int capacity)
        {
            output.ResetWrittenCount();
            using var writer = new Utf8XmlWriter(output, 8, 32, 4, capacity, namespaceMode: true);
            writer.StartElement("e");
            if (utf8) writer.AttributeUtf8("a", Encoding.UTF8.GetBytes(input));
            else writer.Attribute("a", input);
            writer.Text("x");
            writer.EndElement();
            writer.Complete();
        }

        Write(value, limit);
        Assert.Equal(xml, Encoding.UTF8.GetString(output.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => Write(value, limit - 1));
        Assert.Throws<ArgumentException>(() => Write(value + "\uFFFE", limit + 100));
        Assert.Throws<ArgumentException>(() => Write(value + "\u001f", limit + 100));
        if (!utf8) Assert.Throws<ArgumentException>(() => Write(value + "\uD800", limit + 100));
    }

    [Fact]
    public void Expansion_DistinguishesEveryCodeUnitFromEscapes()
    {
        char[] chars = new char[127];
        byte[] bytes = new byte[127];
        Array.Fill(chars, 'x');
        Array.Fill(bytes, (byte)'x');
        for (int code = 0; code <= char.MaxValue; code++)
        {
            int index = code % chars.Length;
            chars[index] = (char)code;
            long expected = Utf8XmlWriter.CharacterEscape((char)code, attribute: true)?.Length - 1L ?? 0;
            Assert.Equal(expected, XmlEscapeScan.AttributeExpansion(chars));
            chars[index] = 'x';
            if (code <= byte.MaxValue)
            {
                bytes[index] = (byte)code;
                Assert.Equal(expected, XmlEscapeScan.AttributeExpansion(bytes));
                bytes[index] = (byte)'x';
            }
        }
    }

    [Fact]
    public void Expansion_AccumulatesFullBlocksAndUnalignedTailsOnce()
    {
        const string unit = "\"&<>a\r\n\t漢😀\uFFFD";
        string chars = string.Concat(Enumerable.Repeat(unit, 32));
        byte[] bytes = Encoding.UTF8.GetBytes(chars);
        for (int start = 0; start < 17; start++)
        {
            long extraChars = 0;
            long extraBytes = 0;
            for (int n = 0; n <= 300; n++)
            {
                if (n > 0)
                {
                    extraChars += Utf8XmlWriter.CharacterEscape(chars[start + n - 1], attribute: true)?.Length - 1L ?? 0;
                    extraBytes += Utf8XmlWriter.CharacterEscape((char)bytes[start + n - 1], attribute: true)?.Length - 1L ?? 0;
                }
                Assert.Equal(extraChars, XmlEscapeScan.AttributeExpansion(chars.AsSpan(start, n)));
                Assert.Equal(extraBytes, XmlEscapeScan.AttributeExpansion(bytes.AsSpan(start, n)));
            }
        }

        const int length = 1_000_003;
        string quotes = new('"', length);
        Assert.Equal(5L * length, XmlEscapeScan.AttributeExpansion(quotes.AsSpan()));
        Assert.Equal(5L * length, XmlEscapeScan.AttributeExpansion(Encoding.ASCII.GetBytes(quotes)));
    }

    [Fact]
    public void NonAsciiChunk_RejectsLiteralEndOfCDataAcrossCalls()
    {
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(output, 8, 32, 4, 8192, namespaceMode: true, lexicalMode: true);
        writer.StartElement("e");
        writer.Text(new string('漢', 2046) + "]]");
        Assert.ThrowsAny<XmlProcessingException>(() => writer.ElementContentFragment(">"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapedAttributes_ChargeExactBytesAndPreserveFirstError(bool utf8)
    {
        string value = new string('x', 65) + string.Concat(Enumerable.Repeat("&<\"😀\n漢\t>\r", 100));
        string escaped = new string('x', 65) + string.Concat(Enumerable.Repeat("&amp;&lt;&quot;😀&#xA;漢&#x9;&gt;&#xD;", 100));
        byte[] expected = Encoding.UTF8.GetBytes($"<e a=\"{escaped}\">x</e>");
        var output = new ArrayBufferWriter<byte>();
        void Write(int limit)
        {
            output.ResetWrittenCount();
            using var writer = new Utf8XmlWriter(output, 8, 32, 4, limit, namespaceMode: true);
            writer.StartElement("e");
            if (utf8) writer.AttributeUtf8("a", Encoding.UTF8.GetBytes(value));
            else writer.Attribute("a", value);
            writer.Text("x");
            writer.EndElement();
            writer.Complete();
        }

        Write(expected.Length);
        Assert.True(expected.AsSpan().SequenceEqual(output.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => Write(expected.Length - 1));

        output.ResetWrittenCount();
        using var invalid = new Utf8XmlWriter(output, 8, 32, 4, expected.Length + 100, namespaceMode: true);
        invalid.StartElement("e");
        var error = utf8
            ? Assert.Throws<ArgumentException>(() => invalid.AttributeUtf8("a", [.. Encoding.UTF8.GetBytes(value), 1, 0xFF]))
            : Assert.Throws<ArgumentException>(() => invalid.Attribute("a", value + "\u0001\uD800"));
        Assert.Equal("value", error.ParamName);
        Assert.StartsWith("An invalid XML character", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Append_BoundedBuilderRejectsWholeRunsAtCapacity(bool attribute)
    {
        const string prefix = "&<>";
        const string escaped = "&amp;&lt;&gt;";
        string value = prefix + new string('x', 80);
        var builder = new StringBuilder(capacity: 32, maxCapacity: 32);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            if (attribute) FastXmlEscape.AppendAttribute(builder, value);
            else FastXmlEscape.AppendText(builder, value);
        });
        Assert.Equal(escaped, builder.ToString());
    }

    [Fact]
    public void PlainAttributeScan_DistinguishesEscapesControlsAndNonAsciiAtEveryOffset()
    {
        byte[] buffer = new byte[193];
        Array.Fill(buffer, (byte)'a');
        Span<byte> text = buffer.AsSpan(5, 159);
        buffer[4] = buffer[164] = (byte)'&';
        for (int offset = 0; offset < text.Length; offset++)
        {
            for (int code = 0; code <= 255; code++)
            {
                text[offset] = (byte)code;
                bool plain = code is >= 0x20 and <= 0x7F && !Escape(code, attribute: true);
                Assert.Equal(plain ? -1 : offset, XmlEscapeScan.IndexOfNonPlainAttributeAscii(text));
            }
            text[offset] = (byte)'a';
        }

        for (int length = 0; length <= text.Length; length++)
        {
            Span<byte> slice = text[(text.Length - length)..];
            Assert.Equal(-1, XmlEscapeScan.IndexOfNonPlainAttributeAscii(slice));
            if (length == 0) continue;
            slice[^1] = (byte)'<';
            slice[length / 2] = 0xC0;
            Assert.Equal(length / 2, XmlEscapeScan.IndexOfNonPlainAttributeAscii(slice));
            slice[^1] = slice[length / 2] = (byte)'a';
        }
    }

    [Fact]
    public void AttributeSuffix_StopsAfterTheLastNonPlainByte()
    {
        byte[] buffer = new byte[200];
        Array.Fill(buffer, (byte)'x');
        buffer[2] = buffer[^1] = (byte)'&';
        Span<byte> text = buffer.AsSpan(3, 196);
        for (int length = 0; length <= text.Length; length++)
        {
            Span<byte> slice = text[^length..];
            Assert.True(XmlEscapeScan.TrimPlainAttributeSuffix(slice).IsEmpty);
            if (length == 0) continue;
            slice[0] = (byte)'"';
            for (int i = 0; i < length; i++)
            {
                slice[i] = 0xEF;
                Assert.True(slice[..(i + 1)].SequenceEqual(XmlEscapeScan.TrimPlainAttributeSuffix(slice)));
                slice[i] = i == 0 ? (byte)'"' : (byte)'x';
            }
            slice[0] = (byte)'x';
        }

        for (int code = 0; code <= byte.MaxValue; code++)
        {
            int i = code % text.Length;
            text[i] = (byte)code;
            bool plain = code is >= 0x20 and <= 0x7F && !Escape(code, attribute: true);
            Assert.Equal(plain ? 0 : i + 1, XmlEscapeScan.TrimPlainAttributeSuffix(text).Length);
            text[i] = (byte)'x';
        }
    }

    [Theory]
    [InlineData("\t", "&#x9;")]
    [InlineData("😀", "😀")]
    [InlineData("é&漢", "é&amp;漢")]
    [InlineData("\"\n\r<>", "&quot;&#xA;&#xD;&lt;&gt;")]
    public void SparseUtf8Attribute_CountsThePlainSuffixInBothByteLimits(string fragment, string escaped)
    {
        int split = 1024 - Encoding.UTF8.GetByteCount(fragment);
        foreach (int trailing in new[] { 0, 59, 60, 62, 63, 64, 65, 127, 128, 129, split - 1, split, split + 1, 10_000 })
        {
            string suffix = new('x', trailing);
            byte[] input = Encoding.UTF8.GetBytes("x" + fragment + suffix);
            byte[] expected = Encoding.UTF8.GetBytes($"<e a=\"x{escaped}{suffix}\"/>");
            var output = new ArrayBufferWriter<byte>();
            void Write(int document, int pending, bool utf8Name)
            {
                output.ResetWrittenCount();
                using var writer = new Utf8XmlWriter(output, 8, 32, 4, document,
                    namespaceMode: true, lexicalMode: false, maxPendingTagBytes: pending);
                writer.StartElement("e");
                if (utf8Name) writer.AttributeUtf8("a"u8, input);
                else writer.AttributeUtf8("a", input);
                writer.EndElement();
                writer.Complete();
            }
            int limit = expected.Length;
            foreach (bool utf8Name in new[] { false, true })
            {
                Write(limit, limit, utf8Name);
                Assert.True(expected.AsSpan().SequenceEqual(output.WrittenSpan));
                Assert.Throws<InvalidOperationException>(() => Write(limit - 1, limit, utf8Name));
                Assert.Throws<InvalidOperationException>(() => Write(limit, limit - 1, utf8Name));
            }
        }
    }

    [Fact]
    public void SparseUtf8Attribute_ReportsTheFirstInvalidByteBeforeAPlainSuffix()
    {
        byte[] suffix = Encoding.ASCII.GetBytes(new string('x', 1025));
        void Reject(byte[] invalid, string message)
        {
            using var writer = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), 8, 32, 4, 4096, namespaceMode: true);
            writer.StartElement("e");
            byte[] value = [(byte)'x', (byte)'&', .. invalid, .. suffix];
            var exception = Assert.Throws<ArgumentException>(() => writer.AttributeUtf8("a", value));
            Assert.Equal("value", exception.ParamName);
            Assert.StartsWith(message, exception.Message, StringComparison.Ordinal);
        }
        Reject([0xF0, 0x9F, 0x98], "Invalid or incomplete UTF-8");
        Reject([0xEF, 0xBF, 0xBE], "An invalid XML character");
        Reject([0xFF, 0x01], "Invalid or incomplete UTF-8");
        Reject([0x01, 0xFF], "An invalid XML character");
    }

    [Theory]
    [InlineData("<&>\t\r\n\"")]
    [InlineData("😀<Ω&\r")]
    [InlineData("Å1234567&<𐀀>")]
    [InlineData("ABC\r\nPneumonia & asthma, history & meds ")]
    public void DenseAndSparseEscapes_PreserveBothWriterOverloadsAndByteQuotas(string unit)
    {
        foreach (int prefix in new[] { 0, 7, 15, 31, 1023 })
        {
            string value = new string('x', prefix) + string.Concat(Enumerable.Repeat(unit, 191)) + "😀]]>";
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            string text = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;");
            string attr = text.Replace("\"", "&quot;").Replace("\t", "&#x9;").Replace("\n", "&#xA;");
            byte[] expected = Encoding.UTF8.GetBytes($"<e a=\"{attr}\" b=\"{attr}\">{text}{text}</e>");
            var output = new ArrayBufferWriter<byte>();
            void Write(int capacity)
            {
                output.ResetWrittenCount();
                using var writer = new Utf8XmlWriter(output, 8, 32, 4, capacity);
                writer.StartElement("e");
                writer.Attribute("a", value);
                writer.AttributeUtf8("b", bytes);
                writer.Text(value);
                writer.TextUtf8(bytes);
                writer.EndElement();
                writer.Complete();
            }
            Write(expected.Length);
            Assert.Equal(expected, output.WrittenSpan.ToArray());
            Assert.Throws<InvalidOperationException>(() => Write(expected.Length - 1));
            Assert.True(output.WrittenCount < expected.Length);
        }
    }
}
