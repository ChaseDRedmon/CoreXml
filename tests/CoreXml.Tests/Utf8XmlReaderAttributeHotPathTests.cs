using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlReaderAttributeHotPathTests
{
    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> SplitIntoOneByteSegments(byte[] data)
    {
        if (data.Length == 0)
            return ReadOnlySequence<byte>.Empty;

        var first = new ByteSegment(data.AsMemory(0, 1));
        ByteSegment last = first;
        for (int i = 1; i < data.Length; i++)
            last = last.Append(data.AsMemory(i, 1));

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private static string DecodeName(in Utf8XmlReader reader) =>
        reader.HasNameSequence
            ? Encoding.UTF8.GetString(reader.NameSequence.ToArray())
            : Encoding.UTF8.GetString(reader.NameSpan);

    private static string DecodeValue(in Utf8XmlReader reader) =>
        reader.HasValueSequence
            ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
            : Encoding.UTF8.GetString(reader.ValueSpan);

    private static List<(XmlTokenType Type, string Name, string Value, bool IsEmpty)> ReadAll(
        ReadOnlySequence<byte> data,
        Utf8XmlReaderOptions? options = null)
    {
        var tokens = new List<(XmlTokenType, string, string, bool)>();
        var reader = new Utf8XmlReader(data, isFinalBlock: true, state: new Utf8XmlReaderState(options ?? default));
        while (reader.Read())
        {
            tokens.Add((
                reader.TokenType,
                DecodeName(in reader),
                reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text ? DecodeValue(in reader) : string.Empty,
                reader.IsEmptyElement));
        }
        return tokens;
    }

    [Test]
    public void Bloom_collision_names_succeed_when_distinct_and_fail_when_duplicated_inline()
    {
        // Identical (length=5, first='a', mid='1', last='b') -> guaranteed identical 2-bit bloom mask.
        byte[] distinct = "<r ax1yb=\"1\" az1wb=\"2\"/>"u8.ToArray();
        var tokens = ReadAll(new ReadOnlySequence<byte>(distinct));
        tokens.Count(t => t.Type == XmlTokenType.Attribute).ShouldBe(2);

        byte[] dupFirst = "<r ax1yb=\"1\" az1wb=\"2\" ax1yb=\"3\"/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAll(new ReadOnlySequence<byte>(dupFirst)));

        byte[] dupSecond = "<r ax1yb=\"1\" az1wb=\"2\" az1wb=\"3\"/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAll(new ReadOnlySequence<byte>(dupSecond)));
    }

    [Test]
    public void Bloom_collision_names_succeed_when_distinct_and_fail_when_duplicated_overflow()
    {
        var sb = new StringBuilder("<r");
        for (int i = 0; i < 26; i++)
            sb.Append(CultureInfo.InvariantCulture, $" attr_{i:D2}=\"{i}\"");
        sb.Append(" ax1yb=\"1\" az1wb=\"2\"/>");
        byte[] distinct = Encoding.UTF8.GetBytes(sb.ToString());
        var tokens = ReadAll(new ReadOnlySequence<byte>(distinct));
        tokens.Count(t => t.Type == XmlTokenType.Attribute).ShouldBe(28);

        byte[] dupOverflow = Encoding.UTF8.GetBytes(sb.ToString().Replace("/>", " ax1yb=\"dup\"/>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAll(new ReadOnlySequence<byte>(dupOverflow)));

        byte[] dupInlineInOverflow = Encoding.UTF8.GetBytes(sb.ToString().Replace("/>", " attr_00=\"dup\"/>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAll(new ReadOnlySequence<byte>(dupInlineInOverflow)));
    }
    [TestCase("<r p:a=\"1\"/>","p:a","1")]
    [TestCase("<r a = \"1\"/>","a","1")]
    [TestCase("<r a=\t\"1\"/>","a","1")]
    [TestCase("<r a='1'/>","a","1")]
    [TestCase("<r a=\"\"/>","a","")]
    [TestCase("<r café=\"1\"/>","café","1")]
    [TestCase("<r p:café=\"1\"/>","p:café","1")]
    [TestCase("<r a_1-2.3=\"ok\"/>","a_1-2.3","ok")]
    public void Valid_attribute_qnames_and_spacing_parse_identically(string xml, string expectedName, string expectedValue)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var single = ReadAll(new ReadOnlySequence<byte>(bytes));
        var split = ReadAll(SplitIntoOneByteSegments(bytes));
        split.ShouldBe(single);
        var attr = single.Where(t => t.Type == XmlTokenType.Attribute).ShouldHaveSingleItem();
        attr.Name.ShouldBe(expectedName);
        attr.Value.ShouldBe(expectedValue);
    }
    [TestCase("<r :a=\"1\"/>")]
    [TestCase("<r a:=\"1\"/>")]
    [TestCase("<r a:b:c=\"1\"/>")]
    [TestCase("<r a:1=\"1\"/>")]
    [TestCase("<r 1a=\"1\"/>")]
    [TestCase("<r a=\"1\"b=\"2\"/>")]
    public void Invalid_attribute_qnames_and_missing_whitespace_throw(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAll(new ReadOnlySequence<byte>(bytes)));
    }

    [Test]
    public void Xml10_fourth_vs_fifth_edition_non_ascii_attribute_name()
    {
        // U+0370 (Greek capital letter Heta) is valid in 5th Ed, invalid in 4th Ed.
        byte[] bytes = Encoding.UTF8.GetBytes("<r \u0370=\"1\"/>");
        var fifth = ReadAll(new ReadOnlySequence<byte>(bytes), new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth });
        fifth.Where(t => t.Type == XmlTokenType.Attribute).ShouldHaveSingleItem().Name.ShouldBe("\u0370");

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            ReadAll(new ReadOnlySequence<byte>(bytes), new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));
    }

    [Test]
    public void Xml11_nel_and_ls_whitespace_around_attributes_and_equals()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r\u0085a\u2028=\u0085\"v\"/>");
        var tokens = ReadAll(new ReadOnlySequence<byte>(bytes), new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 });
        var attr = tokens.Where(t => t.Type == XmlTokenType.Attribute).ShouldHaveSingleItem();
        attr.Name.ShouldBe("a");
        attr.Value.ShouldBe("v");
    }

    [Test]
    public void Attribute_quotas_enforced_for_ascii_and_non_ascii_names()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(
            new ReadOnlySequence<byte>("<r a=\"1\" b=\"2\"/>"u8.ToArray()),
            new Utf8XmlReaderOptions { MaxAttributes = 1 }));

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(
            new ReadOnlySequence<byte>("<r xmlns:a=\"urn:a\" xmlns:b=\"urn:b\"/>"u8.ToArray()),
            new Utf8XmlReaderOptions { MaxAttributes = 4, MaxNamespaceDeclarations = 1 }));

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(
            new ReadOnlySequence<byte>("<r abcdef=\"1\"/>"u8.ToArray()),
            new Utf8XmlReaderOptions { MaxNameLength = 5 }));

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(
            new ReadOnlySequence<byte>("<r abc:def=\"1\"/>"u8.ToArray()),
            new Utf8XmlReaderOptions { MaxNameLength = 6 }));
    }

    [Test]
    public void Byte_by_byte_chunk_splits_and_state_roundtrip_match_single_segment()
    {
        byte[] data = "<el a=\"1\" p:b=\"x&amp;y\" c='2' d=\"\"/>"u8.ToArray();
        var expected = ReadAll(new ReadOnlySequence<byte>(data));

        for (int split = 1; split < data.Length; split++)
        {
            var actual = new List<(XmlTokenType, string, string, bool)>();
            var state = new Utf8XmlReaderState();
            var r1 = new Utf8XmlReader(data.AsSpan(0, split), isFinalBlock: false, state: state);
            while (r1.Read())
            {
                actual.Add((
                    r1.TokenType,
                    DecodeName(in r1),
                    r1.TokenType is XmlTokenType.Attribute or XmlTokenType.Text ? DecodeValue(in r1) : string.Empty,
                    r1.IsEmptyElement));
            }
            int consumed = (int)r1.BytesConsumed;
            state = r1.CurrentState;

            var r2 = new Utf8XmlReader(data.AsSpan(consumed), isFinalBlock: true, state: state);
            while (r2.Read())
            {
                actual.Add((
                    r2.TokenType,
                    DecodeName(in r2),
                    r2.TokenType is XmlTokenType.Attribute or XmlTokenType.Text ? DecodeValue(in r2) : string.Empty,
                    r2.IsEmptyElement));
            }
            actual.ShouldBe(expected);
        }

        ReadAll(SplitIntoOneByteSegments(data)).ShouldBe(expected);
    }
}
