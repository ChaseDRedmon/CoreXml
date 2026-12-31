using System.Buffers;
using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase("text")]
    [TestCase("double")]
    [TestCase("single")]
    [TestCase("comment")]
    [TestCase("cdata")]
    [TestCase("pi")]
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
            scan.IndexOfNonPlainAscii(value).ShouldBe(-1);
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
                scan.IndexOfNonPlainAscii(value).ShouldBe(special ? at : -1);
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
    [TestCase(XmlTokenType.Text,'"')]
    [TestCase(XmlTokenType.Attribute,'"')]
    [TestCase(XmlTokenType.Attribute,'\'')]
    [TestCase(XmlTokenType.Comment,'"')]
    [TestCase(XmlTokenType.CData,'"')]
    [TestCase(XmlTokenType.ProcessingInstruction,'"')]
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
            reader.ValueIsEscaped.ShouldBeTrue();
            (reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan.ToArray()).ShouldBe(raw);
            reader.ValueTextEquals(normalized).ShouldBeTrue();
            reader.GetString().ShouldBe(expected);
        }
        seen.ShouldBe(1);
        reader.BytesConsumed.ShouldBe(wire.Length);

        // The initial block can end within a reference, CRLF, delimiter or scalar.
        var partial = new Utf8XmlReader(Split(wire.AsMemory(0, split), split / 2), isFinalBlock: false);
        var decoded = new StringBuilder();
        while (partial.Read())
            if (partial.TokenType == type) decoded.Append(partial.GetString());
        int consumed = checked((int)partial.BytesConsumed);
        var rest = new Utf8XmlReader(Split(wire.AsMemory(consumed), split - consumed), true, partial.CurrentState);
        while (rest.Read())
            if (rest.TokenType == type) decoded.Append(rest.GetString());
        (consumed + rest.BytesConsumed).ShouldBe(wire.Length);
        decoded.ToString().ShouldBe(expected);
    }
    [TestCase(XmlTokenType.Text,"a\r\n\t")]
    [TestCase(XmlTokenType.Attribute,"x\r\n\t")]
    [TestCase(XmlTokenType.Comment,"x-a\r")]
    [TestCase(XmlTokenType.CData,"x]a]\r")]
    [TestCase(XmlTokenType.ProcessingInstruction,"x?a\r")]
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
    [TestCase(XmlTokenType.Text,'"')]
    [TestCase(XmlTokenType.Attribute,'"')]
    [TestCase(XmlTokenType.Attribute,'\'')]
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
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Consume(Split(invalid, split)));
        }
    }
    [TestCase(XmlTokenType.Text)]
    [TestCase(XmlTokenType.Attribute)]
    public void PartialReference_OnlyWaitsWithinTheBodyLimit(XmlTokenType type)
    {
        var (prefix, _) = Wrap(type);

        // Non-numeric named entity bodies remain capped at 64 bytes.
        string firstNamed = prefix + "&amp;&" + new string('a', 64);
        byte[] pendingNamed = Encoding.UTF8.GetBytes(firstNamed);
        byte[] tooLongNamed = Encoding.UTF8.GetBytes(firstNamed + "a");
        for (int split = 0; split <= pendingNamed.Length; split++)
        {
            ConsumePartial(Split(pendingNamed, split));
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ConsumePartial(Split(tooLongNamed, split)));
        }

        // Leading-zero numeric character references wait cleanly past 64 bytes in O(1) space,
        // while invalid digits or > 0x10FFFF overflows fail immediately even when !isFinalBlock.
        byte[] pendingNumeric = Encoding.UTF8.GetBytes(prefix + "&amp;&#" + new string('0', 70) + "65");
        byte[] invalidNumericDigit = Encoding.UTF8.GetBytes(prefix + "&amp;&#" + new string('0', 70) + "g");
        byte[] overflowNumeric = Encoding.UTF8.GetBytes(prefix + "&amp;&#1114112");
        for (int split = 0; split <= pendingNumeric.Length; split++)
            ConsumePartial(Split(pendingNumeric, split));
        for (int split = 0; split <= invalidNumericDigit.Length; split++)
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ConsumePartial(Split(invalidNumericDigit, split)));
        for (int split = 0; split <= overflowNumeric.Length; split++)
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ConsumePartial(Split(overflowNumeric, split)));

        static void ConsumePartial(ReadOnlySequence<byte> value)
        {
            var reader = new Utf8XmlReader(value, isFinalBlock: false);
            while (reader.Read()) { }
        }
    }

    [Test]
    public void ScalarReference_MissesDoNotCommitTheElement()
    {
        var element = new XmlScalarElement("v");
        foreach (string name in new[] { "amp", "lt", "gt", "quot", "apos" })
        {
            byte[] wire = Encoding.UTF8.GetBytes($"<r><v>&{name};</v></r>");
            for (int end = 7; end <= 7 + name.Length; end++)
            {
                var reader = new Utf8XmlReader(wire.AsSpan(0, end), isFinalBlock: false);
                reader.Read().ShouldBeTrue();
                long before = reader.BytesConsumed;
                reader.TryReadScalarElement(element, out _, out _).ShouldBeFalse();
                reader.BytesConsumed.ShouldBe(before);
            }
            var complete = new Utf8XmlReader(wire);
            complete.Read().ShouldBeTrue();
            complete.TryReadScalarElement(element, out var raw, out bool escaped).ShouldBeTrue();
            escaped.ShouldBeTrue();
            Encoding.UTF8.GetString(raw).ShouldBe($"&{name};");
        }
    }
    [TestCase(XmlTokenType.Text)]
    [TestCase(XmlTokenType.Attribute)]
    public void ReferenceBodyLimit_IsIndependentOfSegmentBoundaries(XmlTokenType type)
    {
        var (prefix, suffix) = Wrap(type, '"');
        string lead = prefix + new string('x', 67) + "&amp;";

        // Leading-zero numeric character references decode identically across every segment split,
        // including bodies spanning past 64 bytes.
        foreach (int count in new[] { 63, 64, 65, 80 })
        {
            string entity = "&#" + new string('0', count - 3) + "65;";
            byte[] wire = Encoding.UTF8.GetBytes(lead + entity + suffix);
            for (int split = 0; split < wire.Length; split++)
            {
                var reader = new Utf8XmlReader(Split(wire, split));
                int seen = 0;
                while (reader.Read())
                {
                    if (reader.TokenType != type) continue;
                    reader.ValueIsEscaped.ShouldBeTrue();
                    reader.GetString().ShouldBe(new string('x', 67) + "&A");
                    seen++;
                }
                seen.ShouldBe(1);
            }
        }

        // Oversized non-numeric named entity references fail identically across every segment split.
        foreach (int nameLen in new[] { 64, 65 })
        {
            string entity = "&" + new string('a', nameLen) + ";";
            byte[] wire = Encoding.UTF8.GetBytes(lead + entity + suffix);
            for (int split = 0; split < wire.Length; split++)
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Consume(Split(wire, split)));
        }
    }

    private static void Consume(ReadOnlySequence<byte> input, Utf8XmlReaderOptions options = default)
    {
        var reader = new Utf8XmlReader(input, state: new Utf8XmlReaderState(options));
        while (reader.Read()) { }
        reader.BytesConsumed.ShouldBe(input.Length);
    }
    [TestCase(XmlTokenType.Text)]
    [TestCase(XmlTokenType.Attribute)]
    [TestCase(XmlTokenType.Comment)]
    [TestCase(XmlTokenType.CData)]
    [TestCase(XmlTokenType.ProcessingInstruction)]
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
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Consume(Split(wire, split)));
        }
    }
    [TestCase("<e a='","<'/>")]
    [TestCase("<e a=\"","&bad;\"/>")]
    [TestCase("<e><!--","--x--></e>")]
    [TestCase("<e><![CDATA[","]]</e>")]
    [TestCase("<e><?q ","?</e>")]
    [TestCase("<e>","]]></e>")]
    public void SpecialBytes_RemainVisibleToTheParser(string prefix, string suffix)
    {
        byte[] wire = Encoding.UTF8.GetBytes(prefix + string.Concat(Enumerable.Repeat("αβ一", 77)) + suffix);
        for (int split = wire.Length - suffix.Length - 1; split < wire.Length; split++)
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Consume(Split(wire, split)));
    }

    [Test]
    public void AttributeMembershipAndQuotas_AreStillCheckedAfterLongValues()
    {
        string value = new('x', 8192);
        byte[] valid = Encoding.UTF8.GetBytes($"<r a=\"{value}\" b=\"2\"/>");
        byte[] duplicate = Encoding.UTF8.GetBytes($"<r a=\"{value}\" a=\"2\"/>");
        Consume(Split(valid, 4096), new Utf8XmlReaderOptions { MaxAttributes = 2 });
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Consume(Split(valid, 4096), new Utf8XmlReaderOptions { MaxAttributes = 1 }));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Consume(Split(duplicate, 4096)));
    }

    [Test]
    public void Declaration_SplitInsideLongWhitespace_IsStillValidated()
    {
        string pad = new(' ', 513);
        byte[] valid = Encoding.UTF8.GetBytes($"<?xml version='1.0'{pad}encoding='UTF-8'?><e/>");
        byte[] invalid = Encoding.UTF8.GetBytes($"<?xml version='1.0'{pad}encoding='not-utf8'?><e/>");
        foreach (int split in new[] { 1, 17, 64, 257, 511, 512, 513, valid.Length - 5 })
        {
            Consume(Split(valid, split));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Consume(Split(invalid, split)));
        }
    }

    [Test]
    public void ScalarElement_HandlesUnicodeAndLeavesNonTextMarkupForTheTokenReader()
    {
        string prefix = new('a', 127);
        string unicode = string.Concat(Enumerable.Repeat("漢😀", 64));
        byte[] wire = Encoding.UTF8.GetBytes($"<r><v>{prefix}&amp;</v><v>{unicode}</v><v>pre<!--c-->post</v></r>");
        var element = new XmlScalarElement("v");
        var reader = new Utf8XmlReader(wire);
        reader.Read().ShouldBeTrue();
        reader.TryReadScalarElement(element, out var raw, out bool escaped).ShouldBeTrue();
        escaped.ShouldBeTrue();
        Encoding.UTF8.GetString(raw).ShouldBe(prefix + "&amp;");
        reader.TryReadScalarElement(element, out var unicodeRaw, out bool unicodeEscaped).ShouldBeTrue();
        unicodeEscaped.ShouldBeFalse();
        Encoding.UTF8.GetString(unicodeRaw).ShouldBe(unicode);
        long position = reader.BytesConsumed;
        reader.TryReadScalarElement(element, out _, out _).ShouldBeFalse();
        reader.BytesConsumed.ShouldBe(position);
        reader.Read().ShouldBeTrue(); // <v>
        reader.Read().ShouldBeTrue(); // "pre"
        reader.GetString().ShouldBe("pre");
        while (reader.Read()) { }
        reader.BytesConsumed.ShouldBe(wire.Length);
    }
    [TestCase(XmlTokenType.Text)]
    [TestCase(XmlTokenType.Attribute)]
    [TestCase(XmlTokenType.Comment)]
    [TestCase(XmlTokenType.CData)]
    [TestCase(XmlTokenType.ProcessingInstruction)]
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
                reader.TokenType.ShouldBe(type);
                reader.HasValueSequence.ShouldBe(split != 0);
                reader.ValueIsEscaped.ShouldBeTrue();
                reader.GetString().ShouldBe(normalized + tail);
                reader.ValueTextEquals(expected).ShouldBeTrue();
                reader.ValueTextEquals(expected.AsSpan(1)).ShouldBeFalse();
                foreach (int size in new[] { expected.Length - 1, expected.Length, length, length + 31 })
                {
                    byte[] buffer = new byte[size + 67];
                    Array.Fill(buffer, (byte)0xCC);
                    bool ok = reader.TryCopyValueTo(buffer.AsSpan(3, size), out int written);
                    ok.ShouldBe(size >= expected.Length);
                    written.ShouldBe(ok ? expected.Length : 0);
                    if (ok) buffer.AsSpan(3, written).SequenceEqual(expected).ShouldBeTrue();
                    buffer.AsSpan(0, 3).ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
                    buffer.AsSpan(3 + written).ContainsAnyExcept((byte)0xCC).ShouldBeFalse();
                }
                wire.ShouldBe(original);
                while (reader.Read()) { }
                reader.BytesConsumed.ShouldBe(wire.Length);
            }
        }
    }
    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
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
                reader.Read().ShouldBeTrue();
                reader.Read().ShouldBeTrue();
                reader.TokenType.ShouldBe(XmlTokenType.Text);
                byte[] original = wire.ToArray();
                Span<byte> target = wire.AsSpan(3 + offset, raw.Length);
                reader.TryCopyValueTo(target[..(expected.Length - 1)], out int failed).ShouldBeFalse();
                failed.ShouldBe(0);
                wire.ShouldBe(original);
                reader.TryCopyValueTo(target, out int written).ShouldBeTrue();
                written.ShouldBe(expected.Length);
                expected.CopyTo(original.AsSpan(3 + offset));
                wire.ShouldBe(original);
            }
        }
    }
    [TestCase(8)]
    [TestCase(128)]
    [TestCase(512)]
    [TestCase(8192)]
    public void TypedValues_TrimPrivateStorageBeforeParsing(int padding)
    {
        string spaces = new(' ', padding);
        foreach (string scalar in new[] { "42", "&#52;2", "2024-07-15T12:34:56Z", "2024-07-15T12&#58;34:56Z", new string('9', 129) })
        {
            byte[] wire = Encoding.UTF8.GetBytes($"<e>{spaces}{scalar}{spaces}</e>");
            foreach (int split in new[] { 0, 4, padding + 5 })
            {
                var reader = new Utf8XmlReader(Split(wire, split));
                reader.Read().ShouldBeTrue();
                reader.Read().ShouldBeTrue();
                reader.TokenType.ShouldBe(XmlTokenType.Text);
                if (scalar.Length > 128) reader.TryGetInt32(out _).ShouldBeFalse();
                else if (scalar.Contains('T')) reader.GetDateTimeOffset().ShouldBe(new DateTimeOffset(2024, 7, 15, 12, 34, 56, TimeSpan.Zero));
                else reader.GetInt32().ShouldBe(42);
            }
        }
    }
}
