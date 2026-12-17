using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlTokenScanTests
{
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        internal Segment(ReadOnlyMemory<byte> bytes) => Memory = bytes;
        internal Segment Append(ReadOnlyMemory<byte> bytes)
        {
            var tail = new Segment(bytes) { RunningIndex = RunningIndex + Memory.Length };
            Next = tail;
            return tail;
        }
    }

    private static ReadOnlySequence<byte> Split(ReadOnlyMemory<byte> data, int index)
    {
        if (index <= 0 || index >= data.Length) return new ReadOnlySequence<byte>(data);
        var first = new Segment(data[..index]);
        var last = first.Append(ReadOnlyMemory<byte>.Empty).Append(data[index..]);
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("double")]
    [InlineData("single")]
    [InlineData("comment")]
    [InlineData("cdata")]
    [InlineData("pi")]
    public void Index_StopsBeforeSyntaxNormalizationAndInvalidBytes(string kind)
    {
        XmlTokenScan scan = kind switch
        {
            "text" => XmlTokenScan.Text,
            "double" => XmlTokenScan.DoubleQuoted,
            "single" => XmlTokenScan.SingleQuoted,
            "comment" => XmlTokenScan.Comment,
            "cdata" => XmlTokenScan.CData,
            _ => XmlTokenScan.ProcessingInstruction
        };
        byte[] data = Enumerable.Repeat((byte)'x', 196).ToArray();
        foreach (int length in new[] { 1, 15, 16, 31, 32, 63, 64, 65, 127, 128, 129, 191 })
        {
            Span<byte> value = data.AsSpan(3, length);
            Assert.Equal(-1, scan.IndexOfNonPlainAscii(value));
            for (int code = 0; code <= byte.MaxValue; code++)
            {
                bool special = code >= 128 || (code < 32 && code is not (9 or 10)) ||
                    (kind switch
                    {
                        "text" => code is '<' or '&' or ']',
                        "double" => code is '<' or '&' or '"' or 9 or 10,
                        "single" => code is '<' or '&' or '\'' or 9 or 10,
                        "comment" => code == '-',
                        "cdata" => code == ']',
                        _ => code == '?'
                    });
                int at = code % length;
                value[at] = (byte)code;
                Assert.Equal(special ? at : -1, scan.IndexOfNonPlainAscii(value));
                value[at] = (byte)'x';
            }
        }
    }

    private static (string Prefix, string Suffix) Wrap(XmlTokenType type, char quote = '"') => type switch
    {
        XmlTokenType.Text => ("<e>", "</e>"),
        XmlTokenType.Attribute => ($"<e a={quote}", $"{quote}/>"),
        XmlTokenType.Comment => ("<e><!--", "--></e>"),
        XmlTokenType.CData => ("<e><![CDATA[", "]]></e>"),
        XmlTokenType.ProcessingInstruction => ("<e><?p ", "?></e>"),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    [Theory]
    [InlineData(XmlTokenType.Text, '"')]
    [InlineData(XmlTokenType.Attribute, '"')]
    [InlineData(XmlTokenType.Attribute, '\'')]
    [InlineData(XmlTokenType.Comment, '"')]
    [InlineData(XmlTokenType.CData, '"')]
    [InlineData(XmlTokenType.ProcessingInstruction, '"')]
    public void Values_PreserveLexicalBytesAndNormalizeAcrossAllSplits(XmlTokenType type, char quote)
    {
        var (prefix, suffix) = Wrap(type, quote);
        bool references = type is XmlTokenType.Text or XmlTokenType.Attribute;
        string body = new string('x', 65) + string.Concat(Enumerable.Repeat("中文😀Ω", 9)) + "\r\n\t\n" +
            (type == XmlTokenType.Attribute ? (quote == '"' ? "'" : "\"") : "]-?") + "&amp;" + new string('z', 66);
        string expected = body.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (references) expected = expected.Replace("&amp;", "&", StringComparison.Ordinal);
        if (type == XmlTokenType.Attribute) expected = expected.Replace('\t', ' ').Replace('\n', ' ');
        byte[] wire = Encoding.UTF8.GetBytes(prefix + body + suffix);
        byte[] raw = Encoding.UTF8.GetBytes(body);
        byte[] normalized = Encoding.UTF8.GetBytes(expected);
        for (int split = 0; split <= wire.Length; split++)
            AssertValue(type, wire, split, raw, normalized, expected);
    }

    private static void AssertValue(XmlTokenType type, byte[] wire, int split, byte[] raw, byte[] normalized, string expected)
    {
        var input = Split(wire, split);
        var reader = new Utf8XmlReader(input);
        int seen = 0;
        while (reader.Read())
        {
            if (reader.TokenType != type) continue;
            seen++;
            Assert.True(reader.ValueIsEscaped);
            Assert.Equal(raw, reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan.ToArray());
            Assert.True(reader.ValueTextEquals(normalized));
            Assert.Equal(expected, reader.GetString());
        }
        Assert.Equal(1, seen);
        Assert.Equal(wire.Length, reader.BytesConsumed);

        // The initial block can end within a reference, CRLF, delimiter or scalar.
        var partial = new Utf8XmlReader(Split(wire.AsMemory(0, split), split / 2), isFinalBlock: false);
        var decoded = new StringBuilder();
        while (partial.Read())
            if (partial.TokenType == type) decoded.Append(partial.GetString());
        int consumed = checked((int)partial.BytesConsumed);
        var rest = new Utf8XmlReader(Split(wire.AsMemory(consumed), split - consumed), true, partial.CurrentState);
        while (rest.Read())
            if (rest.TokenType == type) decoded.Append(rest.GetString());
        Assert.Equal(wire.Length, consumed + rest.BytesConsumed);
        Assert.Equal(expected, decoded.ToString());
    }

    [Theory]
    [InlineData(XmlTokenType.Text, "a\r\n\t")]
    [InlineData(XmlTokenType.Attribute, "x\r\n\t")]
    [InlineData(XmlTokenType.Comment, "x-a\r")]
    [InlineData(XmlTokenType.CData, "x]a]\r")]
    [InlineData(XmlTokenType.ProcessingInstruction, "x?a\r")]
    public void DensePunctuationAndWhitespace_AcrossWindowAndPartialBoundaries(XmlTokenType type, string unit)
    {
        var (prefix, suffix) = Wrap(type, '"');
        string body = string.Concat(Enumerable.Repeat(unit, 150)) + "漢😀";
        string expected = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (type == XmlTokenType.Attribute) expected = expected.Replace('\t', ' ').Replace('\n', ' ');
        byte[] wire = Encoding.UTF8.GetBytes(prefix + body + suffix);
        byte[] raw = Encoding.UTF8.GetBytes(body);
        byte[] normalized = Encoding.UTF8.GetBytes(expected);
        foreach (int split in new[] { 0, 15, 16, 31, 63, 64, 127, 511, 512, 513, 514, 515, 516, 517,
            wire.Length - suffix.Length, wire.Length - suffix.Length + 1, wire.Length - suffix.Length + 2 })
            AssertValue(type, wire, split, raw, normalized, expected);
    }

    [Theory]
    [InlineData(XmlTokenType.Text, '"')]
    [InlineData(XmlTokenType.Attribute, '"')]
    [InlineData(XmlTokenType.Attribute, '\'')]
    public void PredefinedReferences_ConsumeOneSpellingAtEverySplit(XmlTokenType type, char quote)
    {
        var (prefix, suffix) = Wrap(type, quote);
        const string body = "αA&amp;B&lt;&gt;&quot;&apos;&amp;lt;&#x9;&#x1F600;Z";
        const string expected = "αA&B<>\"'&lt;\t😀Z";
        byte[] wire = Encoding.UTF8.GetBytes(prefix + body + suffix);
        byte[] raw = Encoding.UTF8.GetBytes(body);
        byte[] normalized = Encoding.UTF8.GetBytes(expected);
        for (int split = 0; split <= wire.Length; split++)
            AssertValue(type, wire, split, raw, normalized, expected);

        foreach (string bad in new[] { "&;", "&AMP;", "&ampx;", "&ltx;", "&gt", "&quotx;", "&aposx;", "&#x;" })
        {
            byte[] invalid = Encoding.UTF8.GetBytes(prefix + body + bad + suffix);
            for (int split = prefix.Length + raw.Length; split <= invalid.Length; split++)
                Assert.Throws<FormatException>(() => Consume(Split(invalid, split)));
        }
    }

    [Theory]
    [InlineData(XmlTokenType.Text)]
    [InlineData(XmlTokenType.Attribute)]
    public void PartialReference_OnlyWaitsWithinTheBodyLimit(XmlTokenType type)
    {
        var (prefix, _) = Wrap(type);
        string first = prefix + "&amp;&#" + new string('0', 61) + "65";
        byte[] pending = Encoding.UTF8.GetBytes(first);
        byte[] tooLong = Encoding.UTF8.GetBytes(first + "0");
        for (int split = 0; split <= pending.Length; split++)
        {
            ConsumePartial(Split(pending, split));
            Assert.Throws<FormatException>(() => ConsumePartial(Split(tooLong, split)));
        }

        static void ConsumePartial(ReadOnlySequence<byte> value)
        {
            var reader = new Utf8XmlReader(value, isFinalBlock: false);
            while (reader.Read()) { }
        }
    }

    [Fact]
    public void ScalarReference_MissesDoNotCommitTheElement()
    {
        var element = new XmlScalarElement("v");
        foreach (string name in new[] { "amp", "lt", "gt", "quot", "apos" })
        {
            byte[] wire = Encoding.UTF8.GetBytes($"<r><v>&{name};</v></r>");
            for (int end = 7; end <= 7 + name.Length; end++)
            {
                var reader = new Utf8XmlReader(wire.AsSpan(0, end), isFinalBlock: false);
                Assert.True(reader.Read());
                long before = reader.BytesConsumed;
                Assert.False(reader.TryReadScalarElement(element, out _, out _));
                Assert.Equal(before, reader.BytesConsumed);
            }
            var complete = new Utf8XmlReader(wire);
            Assert.True(complete.Read());
            Assert.True(complete.TryReadScalarElement(element, out var raw, out bool escaped));
            Assert.True(escaped);
            Assert.Equal($"&{name};", Encoding.UTF8.GetString(raw));
        }
    }

    [Theory]
    [InlineData(XmlTokenType.Text)]
    [InlineData(XmlTokenType.Attribute)]
    public void ReferenceBodyLimit_IsIndependentOfSegmentBoundaries(XmlTokenType type)
    {
        var (prefix, suffix) = Wrap(type, '"');
        string lead = prefix + new string('x', 67) + "&amp;";
        foreach (int count in new[] { 63, 64, 65 })
        {
            string entity = "&#" + new string('0', count - 3) + "65;";
            byte[] wire = Encoding.UTF8.GetBytes(lead + entity + suffix);
            for (int split = 0; split < wire.Length; split++)
            {
                if (count == 65)
                {
                    Assert.Throws<FormatException>(() => Consume(Split(wire, split)));
                    continue;
                }
                var reader = new Utf8XmlReader(Split(wire, split));
                int seen = 0;
                while (reader.Read())
                {
                    if (reader.TokenType != type) continue;
                    Assert.True(reader.ValueIsEscaped);
                    Assert.Equal(new string('x', 67) + "&A", reader.GetString());
                    seen++;
                }
                Assert.Equal(1, seen);
            }
        }
    }

    private static void Consume(ReadOnlySequence<byte> input, Utf8XmlReaderOptions options = default)
    {
        var reader = new Utf8XmlReader(input, state: new Utf8XmlReaderState(options));
        while (reader.Read()) { }
        Assert.Equal(input.Length, reader.BytesConsumed);
    }

    [Theory]
    [InlineData(XmlTokenType.Text)]
    [InlineData(XmlTokenType.Attribute)]
    [InlineData(XmlTokenType.Comment)]
    [InlineData(XmlTokenType.CData)]
    [InlineData(XmlTokenType.ProcessingInstruction)]
    public void InvalidScalars_AreNeverSkippedAcrossBlocks(XmlTokenType type)
    {
        var (prefix, suffix) = Wrap(type);
        byte[] before = Encoding.UTF8.GetBytes(prefix + string.Concat(Enumerable.Repeat("é中😀", 115)));
        byte[] after = Encoding.UTF8.GetBytes(new string('a', 96) + suffix);
        byte[][] invalid = [[1], [0x80], [0xC0, 0x80], [0xEF, 0xBF, 0xBE], [0xEF, 0xBF, 0xBF],
            [0xED, 0xA0, 0x80], [0xF4, 0x90, 0x80, 0x80], [0xF0, 0x9F]];
        foreach (byte[] bad in invalid)
        {
            byte[] wire = [.. before, .. bad, .. after];
            foreach (int split in new[] { 0, 8, 64, 511, 512, 513, before.Length - 1, before.Length, before.Length + 1, before.Length + 2 })
                Assert.Throws<FormatException>(() => Consume(Split(wire, split)));
        }
    }

    [Theory]
    [InlineData("<e a='", "<'/>")]
    [InlineData("<e a=\"", "&bad;\"/>")]
    [InlineData("<e><!--", "--x--></e>")]
    [InlineData("<e><![CDATA[", "]]</e>")]
    [InlineData("<e><?q ", "?</e>")]
    [InlineData("<e>", "]]></e>")]
    public void SpecialBytes_RemainVisibleToTheParser(string prefix, string suffix)
    {
        byte[] wire = Encoding.UTF8.GetBytes(prefix + string.Concat(Enumerable.Repeat("αβ一", 77)) + suffix);
        for (int split = wire.Length - suffix.Length - 1; split < wire.Length; split++)
            Assert.Throws<FormatException>(() => Consume(Split(wire, split)));
    }

    [Fact]
    public void AttributeMembershipAndQuotas_AreStillCheckedAfterLongValues()
    {
        string value = new('x', 8192);
        byte[] valid = Encoding.UTF8.GetBytes($"<r a=\"{value}\" b=\"2\"/>");
        byte[] duplicate = Encoding.UTF8.GetBytes($"<r a=\"{value}\" a=\"2\"/>");
        Consume(Split(valid, 4096), new Utf8XmlReaderOptions { MaxAttributes = 2 });
        var ex = Assert.Throws<XmlProcessingException>(() => Consume(Split(valid, 4096), new Utf8XmlReaderOptions { MaxAttributes = 1 }));
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, ex.FailureKind);
        Assert.Throws<FormatException>(() => Consume(Split(duplicate, 4096)));
    }

    [Fact]
    public void Declaration_SplitInsideLongWhitespace_IsStillValidated()
    {
        string pad = new(' ', 513);
        byte[] valid = Encoding.UTF8.GetBytes($"<?xml version='1.0'{pad}encoding='UTF-8'?><e/>");
        byte[] invalid = Encoding.UTF8.GetBytes($"<?xml version='1.0'{pad}encoding='not-utf8'?><e/>");
        foreach (int split in new[] { 1, 17, 64, 257, 511, 512, 513, valid.Length - 5 })
        {
            Consume(Split(valid, split));
            Assert.Throws<NotSupportedException>(() => Consume(Split(invalid, split)));
        }
    }

    [Fact]
    public void ScalarElement_HandlesUnicodeAndLeavesNonTextMarkupForTheTokenReader()
    {
        string prefix = new('a', 127);
        string unicode = string.Concat(Enumerable.Repeat("漢😀", 64));
        byte[] wire = Encoding.UTF8.GetBytes($"<r><v>{prefix}&amp;</v><v>{unicode}</v><v>pre<!--c-->post</v></r>");
        var element = new XmlScalarElement("v");
        var reader = new Utf8XmlReader(wire);
        Assert.True(reader.Read());
        Assert.True(reader.TryReadScalarElement(element, out var raw, out bool escaped));
        Assert.True(escaped);
        Assert.Equal(prefix + "&amp;", Encoding.UTF8.GetString(raw));
        Assert.True(reader.TryReadScalarElement(element, out var unicodeRaw, out bool unicodeEscaped));
        Assert.False(unicodeEscaped);
        Assert.Equal(unicode, Encoding.UTF8.GetString(unicodeRaw));
        long position = reader.BytesConsumed;
        Assert.False(reader.TryReadScalarElement(element, out _, out _));
        Assert.Equal(position, reader.BytesConsumed);
        Assert.True(reader.Read()); // <v>
        Assert.True(reader.Read()); // "pre"
        Assert.Equal("pre", reader.GetString());
        while (reader.Read()) { }
        Assert.Equal(wire.Length, reader.BytesConsumed);
    }

    [Theory]
    [InlineData(XmlTokenType.Text)]
    [InlineData(XmlTokenType.Attribute)]
    [InlineData(XmlTokenType.Comment)]
    [InlineData(XmlTokenType.CData)]
    [InlineData(XmlTokenType.ProcessingInstruction)]
    public void EscapedValues_PreserveInputAndCopyOnlyWrittenBytes(XmlTokenType type)
    {
        var (prefix, suffix) = Wrap(type, '"');
        string raw = "a\r\n\t&#x1F600;&amp;漢&#13;\r";
        string normalized = type switch
        {
            XmlTokenType.Attribute => "a  😀&漢\r ",
            XmlTokenType.Text => "a\n\t😀&漢\r\n",
            _ => "a\n\t&#x1F600;&amp;漢&#13;\n"
        };
        foreach (int length in new[] { 127, 128, 129, 511, 512, 513, 8193 })
        {
            string tail = new('x', length - Encoding.UTF8.GetByteCount(raw));
            byte[] expected = Encoding.UTF8.GetBytes(normalized + tail);
            byte[] wire = Encoding.UTF8.GetBytes(prefix + raw + tail + suffix);
            byte[] original = wire.ToArray();
            foreach (int split in new[] { 0, prefix.Length + 2, prefix.Length + 8, prefix.Length + length - 1 })
            {
                var reader = new Utf8XmlReader(Split(wire, split));
                while (reader.Read() && reader.TokenType != type) { }
                Assert.Equal(type, reader.TokenType);
                Assert.Equal(split != 0, reader.HasValueSequence);
                Assert.True(reader.ValueIsEscaped);
                Assert.Equal(normalized + tail, reader.GetString());
                Assert.True(reader.ValueTextEquals(expected));
                Assert.False(reader.ValueTextEquals(expected.AsSpan(1)));
                foreach (int size in new[] { expected.Length - 1, expected.Length, length, length + 31 })
                {
                    byte[] buffer = new byte[size + 67];
                    Array.Fill(buffer, (byte)0xCC);
                    bool ok = reader.TryCopyValueTo(buffer.AsSpan(3, size), out int written);
                    Assert.Equal(size >= expected.Length, ok);
                    Assert.Equal(ok ? expected.Length : 0, written);
                    if (ok) Assert.True(buffer.AsSpan(3, written).SequenceEqual(expected));
                    Assert.False(buffer.AsSpan(0, 3).ContainsAnyExcept((byte)0xCC));
                    Assert.False(buffer.AsSpan(3 + written).ContainsAnyExcept((byte)0xCC));
                }
                Assert.Equal(original, wire);
                while (reader.Read()) { }
                Assert.Equal(wire.Length, reader.BytesConsumed);
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void EscapedCopy_MayOverlapSourceOnEitherSide(int offset)
    {
        foreach (int size in new[] { 64, 1024 })
        {
            string prefix = new('p', size);
            string raw = prefix + "&#x1F600;&lt;\r\nz";
            byte[] expected = Encoding.UTF8.GetBytes(prefix + "😀<\nz");
            foreach (int split in new[] { 0, 17, size + 5 })
            {
                byte[] wire = Encoding.UTF8.GetBytes("<e>" + raw + "</e>");
                var reader = new Utf8XmlReader(Split(wire, split));
                Assert.True(reader.Read());
                Assert.True(reader.Read());
                Assert.Equal(XmlTokenType.Text, reader.TokenType);
                byte[] original = wire.ToArray();
                Span<byte> target = wire.AsSpan(3 + offset, raw.Length);
                Assert.False(reader.TryCopyValueTo(target[..(expected.Length - 1)], out int failed));
                Assert.Equal(0, failed);
                Assert.Equal(original, wire);
                Assert.True(reader.TryCopyValueTo(target, out int written));
                Assert.Equal(expected.Length, written);
                expected.CopyTo(original.AsSpan(3 + offset));
                Assert.Equal(original, wire);
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(128)]
    [InlineData(512)]
    [InlineData(8192)]
    public void TypedValues_TrimPrivateStorageBeforeParsing(int padding)
    {
        string spaces = new(' ', padding);
        foreach (string scalar in new[] { "42", "&#52;2", "2024-07-15T12:34:56Z", "2024-07-15T12&#58;34:56Z", new string('9', 129) })
        {
            byte[] wire = Encoding.UTF8.GetBytes($"<e>{spaces}{scalar}{spaces}</e>");
            foreach (int split in new[] { 0, 4, padding + 5 })
            {
                var reader = new Utf8XmlReader(Split(wire, split));
                Assert.True(reader.Read());
                Assert.True(reader.Read());
                Assert.Equal(XmlTokenType.Text, reader.TokenType);
                if (scalar.Length > 128) Assert.False(reader.TryGetInt32(out _));
                else if (scalar.Contains('T')) Assert.Equal(new DateTimeOffset(2024, 7, 15, 12, 34, 56, TimeSpan.Zero), reader.GetDateTimeOffset());
                else Assert.Equal(42, reader.GetInt32());
            }
        }
    }
}
