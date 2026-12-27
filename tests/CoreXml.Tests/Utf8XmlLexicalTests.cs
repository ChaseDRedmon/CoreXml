using System;
using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class Utf8XmlLexicalTests
{
    [Test]
    public void Utf8EqualsUtf16_matches_ascii_bmp_astral_long_and_rejects_unpaired_surrogates()
    {
        Utf8XmlPrimitives.Utf8EqualsUtf16([], ReadOnlySpan<char>.Empty).ShouldBeTrue();
        FastXmlReader.IsName([], string.Empty).ShouldBeTrue();
        Utf8XmlPrimitives.Utf8EqualsUtf16("item:name"u8, "item:name").ShouldBeTrue();
        Utf8XmlPrimitives.Utf8EqualsUtf16("item:name"u8, "item:namE").ShouldBeFalse();
        Utf8XmlPrimitives.Utf8EqualsUtf16("abc"u8, "abcd").ShouldBeFalse();
        Utf8XmlPrimitives.Utf8EqualsUtf16("abcd"u8, "abc").ShouldBeFalse();

        const string bmp = "αβγ:δεζ";
        byte[] bmpUtf8 = Encoding.UTF8.GetBytes(bmp);
        Utf8XmlPrimitives.Utf8EqualsUtf16(bmpUtf8, bmp).ShouldBeTrue();
        FastXmlReader.IsName(bmpUtf8, bmp).ShouldBeTrue();
        Utf8XmlPrimitives.Utf8EqualsUtf16(bmpUtf8, "αβγ:δεη").ShouldBeFalse();

        const string astral = "prefix_\U0001F600_end";
        byte[] astralUtf8 = Encoding.UTF8.GetBytes(astral);
        Utf8XmlPrimitives.Utf8EqualsUtf16(astralUtf8, astral).ShouldBeTrue();
        FastXmlReader.IsName(astralUtf8, astral).ShouldBeTrue();

        string longName = new('é', 200); // 400 UTF-8 bytes
        byte[] longUtf8 = Encoding.UTF8.GetBytes(longName);
        Utf8XmlPrimitives.Utf8EqualsUtf16(longUtf8, longName).ShouldBeTrue();
        Utf8XmlPrimitives.Utf8EqualsUtf16(longUtf8.AsSpan(0, longUtf8.Length - 1), longName).ShouldBeFalse();

        string unpaired = "a\uD800b";
        Utf8XmlPrimitives.Utf8EqualsUtf16("a?b"u8, unpaired).ShouldBeFalse();
        FastXmlReader.IsName([0x61, 0xED, 0xA0, 0x80, 0x62], unpaired).ShouldBeFalse();
    }

    [Test]
    public void IndexOfNonXmlSpace_and_SkipXmlSpace_handle_all_lengths()
    {
        Utf8XmlLexical.IndexOfNonXmlSpace([]).ShouldBe(-1);
        Utf8XmlLexical.SkipXmlSpace([]).ShouldBe(0);

        foreach (int len in new[] { 0, 1, 2, 3, 15, 16, 17, 64 })
        {
            byte[] onlyWs = new byte[len];
            for (int i = 0; i < len; i++)
                onlyWs[i] = (byte)(i % 4) switch { 0 => (byte)' ', 1 => (byte)'\t', 2 => (byte)'\r', _ => (byte)'\n' };

            Utf8XmlLexical.IndexOfNonXmlSpace(onlyWs).ShouldBe(-1);
            Utf8XmlLexical.SkipXmlSpace(onlyWs).ShouldBe(len);

            byte[] withTail = new byte[len + 2];
            onlyWs.CopyTo(withTail, 0);
            withTail[len] = (byte)'a';
            withTail[len + 1] = (byte)' ';
            Utf8XmlLexical.IndexOfNonXmlSpace(withTail).ShouldBe(len);
            Utf8XmlLexical.SkipXmlSpace(withTail).ShouldBe(len);
        }
    }

    [Test]
    public void ScanAsciiQName_validates_qnames_and_declines_non_ascii_or_invalid_colons()
    {
        Utf8XmlLexical.ScanAsciiQName("root>"u8, out int colon).ShouldBe(4);
        colon.ShouldBe(-1);

        Utf8XmlLexical.ScanAsciiQName("ns:item_1.2-x=1"u8, out colon).ShouldBe(13);
        colon.ShouldBe(2);

        Utf8XmlLexical.ScanAsciiQName("foo$bar"u8, out colon).ShouldBe(3);
        colon.ShouldBe(-1);

        Utf8XmlLexical.ScanAsciiQName([], out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("a:b:c>"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName(":local>"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("pfx:>"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("pfx:"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("pfx:1bad>"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("café>"u8, out _).ShouldBe(-1);
        Utf8XmlLexical.ScanAsciiQName("1bad>"u8, out _).ShouldBe(-1);
    }

    [Test]
    public void Bloom_mask_matches_between_utf8_and_ascii_and_FastXmlReader_detects_duplicates_across_cap()
    {
        foreach (string name in new[] { "", "a", "id", "xmlns:xsi", "attr_001", "veryLongAttributeName_123456" })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            Utf8XmlLexical.ComputeAsciiAttributeBloomMask(name.AsSpan()).ShouldBe(                Utf8XmlLexical.ComputeAttributeBloomMask(utf8));
        }

        // Verify duplicate detection below, at, and above PairwiseDuplicateCap (32), including bloom collision.
        foreach (int count in new[] { 10, 32, 35 })
        {
            var unique = new StringBuilder("<r");
            for (int i = 0; i < count; i++)
                unique.Append(" a").Append(i).Append("=\"v\"");
            unique.Append("/>");

            var uniqueReader = new FastXmlReader(Encoding.UTF8.GetBytes(unique.ToString()));
            _ = uniqueReader.SkipRootOpenTag();
            uniqueReader.StructuralError.ShouldBeFalse();

            var dup = new StringBuilder("<r");
            for (int i = 0; i < count - 1; i++)
                dup.Append(" a").Append(i).Append("=\"v\"");
            dup.Append(" a0=\"dup\"/>");

            var dupReader = new FastXmlReader(Encoding.UTF8.GetBytes(dup.ToString()));
            _ = dupReader.SkipRootOpenTag();
            dupReader.StructuralError.ShouldBeTrue();
        }

        // Guaranteed Bloom-mask collision: length 4 names sharing bytes [0], [2], [3] (ignoring [1]).
        Utf8XmlLexical.ComputeAttributeBloomMask("axcd"u8).ShouldBe(            Utf8XmlLexical.ComputeAttributeBloomMask("abcd"u8));

        var collisionUnique = new FastXmlReader("<r abcd=\"1\" axcd=\"2\"/>"u8);
        _ = collisionUnique.SkipRootOpenTag();
        collisionUnique.StructuralError.ShouldBeFalse();

        var collisionDup = new FastXmlReader("<r abcd=\"1\" axcd=\"2\" abcd=\"3\"/>"u8);
        _ = collisionDup.SkipRootOpenTag();
        collisionDup.StructuralError.ShouldBeTrue();
    }

    [Test]
    public void Utf8XmlReader_ascii_start_element_fast_path_preserves_limits_streaming_and_xml11()
    {
        // MaxNameLength enforcement
        byte[] longTag = Encoding.UTF8.GetBytes("<abcdefghij/>");
        bool threw = false;
        try
        {
            var limited = new Utf8XmlReader(longTag, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxNameLength = 5 }));
            limited.Read();
        }
        catch (XmlProcessingException ex)
        {
            threw = ex.Message.Contains("name", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("length", StringComparison.OrdinalIgnoreCase);
        }
        threw.ShouldBeTrue();

        // Multi-segment chunk split mid-element-name
        byte[] splitBytes = "<ns:element attr=\"1\"></ns:element>"u8.ToArray();
        var seg1 = new TestSegment(splitBytes.AsMemory(0, 6));
        var seg2 = seg1.Append(splitBytes.AsMemory(6));
        var seq = new ReadOnlySequence<byte>(seg1, 0, seg2, seg2.Memory.Length);
        var multi = new Utf8XmlReader(seq, isFinalBlock: true);
        multi.Read().ShouldBeTrue();
        multi.TokenType.ShouldBe(XmlTokenType.StartElement);
        multi.HasNameSequence.ShouldBeTrue();
        Encoding.UTF8.GetString(multi.NameSequence.ToArray()).ShouldBe("ns:element");
        multi.Read().ShouldBeTrue();
        multi.TokenType.ShouldBe(XmlTokenType.Attribute);
        multi.NameSpan.SequenceEqual("attr"u8).ShouldBeTrue();

        // XML 1.1 NEL (0xC2 0x85) whitespace directly after element name
        byte[] xml11 = [.. "<?xml version=\"1.1\"?><r"u8, 0xC2, 0x85, .. "a=\"1\"/>"u8];
        var reader11 = new Utf8XmlReader(xml11, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }));
        reader11.Read().ShouldBeTrue();
        reader11.TokenType.ShouldBe(XmlTokenType.XmlDeclaration);
        reader11.Read().ShouldBeTrue();
        reader11.TokenType.ShouldBe(XmlTokenType.StartElement);
        reader11.NameSpan.SequenceEqual("r"u8).ShouldBeTrue();
        reader11.Read().ShouldBeTrue();
        reader11.TokenType.ShouldBe(XmlTokenType.Attribute);
        reader11.NameSpan.SequenceEqual("a"u8).ShouldBeTrue();

        // Single-segment streaming truncation right after element name and right after '/'.
        var truncName = new Utf8XmlReader("<root"u8, isFinalBlock: false);
        truncName.Read().ShouldBeFalse();

        var truncSlash = new Utf8XmlReader("<root/"u8, isFinalBlock: false);
        truncSlash.Read().ShouldBeFalse();
    }

    private sealed class TestSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public TestSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new TestSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
