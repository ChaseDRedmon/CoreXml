using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class StrictBase64PublicApi1497Tests
{
    [TestCase("", true)]
    [TestCase("AAAA", true)]
    [TestCase("AA==", true)]
    [TestCase("AQ==", true)]
    [TestCase("Ag==", true)]
    [TestCase("Aw==", true)]
    [TestCase("AAA=", true)]
    [TestCase("AAE=", true)]
    [TestCase("AA8=", true)]
    [TestCase("AB==", false)]
    [TestCase("AAB=", false)]
    [TestCase("AA=", false)]
    [TestCase("A==", false)]
    [TestCase("A=", false)]
    [TestCase("AAAAA==", false)]
    [TestCase("====", false)]
    public void HasCanonicalPaddingBits_ByteAndCharOverloads_Agree(string input, bool expected)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        Utf8XmlBase64Decoder.HasCanonicalPaddingBits(utf8.AsSpan()).ShouldBe(expected);
        Utf8XmlBase64Decoder.HasCanonicalPaddingBits(input.AsSpan()).ShouldBe(expected);
    }

    [Test]
    public void HasCanonicalPaddingBits_CharOverload_IgnoresWhitespace()
    {
        Utf8XmlBase64Decoder.HasCanonicalPaddingBits(" \t\r\n ".AsSpan()).ShouldBeTrue();
        Utf8XmlBase64Decoder.HasCanonicalPaddingBits(" SGVs \r\n bG8= ".AsSpan()).ShouldBeTrue();
        Utf8XmlBase64Decoder.HasCanonicalPaddingBits(" A B = = ".AsSpan()).ShouldBeFalse();
    }

    [Test]
    public void TryDecodeStrict_CharAndUtf8_ValidWhitespaceAndPooledPaths()
    {
        byte[] raw = new byte[300];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(i * 17 + 3);
        string b64 = Convert.ToBase64String(raw);
        string wrapped = $"  {b64[..100]}\r\n\t{b64[100..250]} \n {b64[250..]}  ";
        byte[] wrappedUtf8 = Encoding.UTF8.GetBytes(wrapped);

        byte[] dstChar = new byte[raw.Length];
        Utf8XmlBase64Decoder.TryDecodeStrict(wrapped.AsSpan(), dstChar, out int charWritten).ShouldBeTrue();
        charWritten.ShouldBe(raw.Length);
        dstChar.ShouldBe(raw);

        byte[] dstUtf8 = new byte[raw.Length];
        Utf8XmlBase64Decoder.TryDecodeStrict(wrappedUtf8.AsSpan(), dstUtf8, out int utf8Written).ShouldBeTrue();
        utf8Written.ShouldBe(raw.Length);
        dstUtf8.ShouldBe(raw);

        // Compact (zero-whitespace) UTF-8 fast path
        byte[] compactUtf8 = Encoding.UTF8.GetBytes(b64);
        byte[] dstCompact = new byte[raw.Length];
        Utf8XmlBase64Decoder.TryDecodeStrict(compactUtf8.AsSpan(), dstCompact, out int compactWritten).ShouldBeTrue();
        compactWritten.ShouldBe(raw.Length);
        dstCompact.ShouldBe(raw);

        // Empty / whitespace-only returns true with 0 bytes written
        Utf8XmlBase64Decoder.TryDecodeStrict(" \t\r\n".AsSpan(), dstChar, out int emptyChar).ShouldBeTrue();
        emptyChar.ShouldBe(0);
        Utf8XmlBase64Decoder.TryDecodeStrict(" \t\r\n"u8, dstUtf8, out int emptyUtf8).ShouldBeTrue();
        emptyUtf8.ShouldBe(0);
    }

    [Test]
    public void TryDecodeStrict_RejectsNonCanonicalPadding_TooSmallBuffer_AndZeroesOnInvalidCharFailure()
    {
        byte[] dst = new byte[16];

        // Non-canonical padding bits rejected
        Utf8XmlBase64Decoder.TryDecodeStrict("AB==".AsSpan(), dst, out int w1).ShouldBeFalse();
        w1.ShouldBe(0);
        Utf8XmlBase64Decoder.TryDecodeStrict("AB=="u8, dst, out int w2).ShouldBeFalse();
        w2.ShouldBe(0);

        // Destination too small rejected
        byte[] tiny = new byte[2];
        Utf8XmlBase64Decoder.TryDecodeStrict("SGVsbG8=".AsSpan(), tiny, out int w3).ShouldBeFalse();
        w3.ShouldBe(0);
        Utf8XmlBase64Decoder.TryDecodeStrict("SGVsbG8="u8, tiny, out int w4).ShouldBeFalse();
        w4.ShouldBe(0);

        // Invalid trailing quartet after valid prefix zeroes partially decoded bytes in destination
        byte[] partialCharDst = new byte[16];
        Utf8XmlBase64Decoder.TryDecodeStrict("SGVsbG8!AAAA".AsSpan(), partialCharDst, out int w5).ShouldBeFalse();
        w5.ShouldBe(0);
        partialCharDst.ShouldAllBe(b => b == 0);

        byte[] partialUtf8Dst = new byte[16];
        Utf8XmlBase64Decoder.TryDecodeStrict("SGVsbG8!AAAA"u8, partialUtf8Dst, out int w6).ShouldBeFalse();
        w6.ShouldBe(0);
        partialUtf8Dst.ShouldAllBe(b => b == 0);

        // Non-XML whitespace rejected on both UTF-8 and UTF-16 overloads
        Utf8XmlBase64Decoder.TryDecodeStrict("SGVs\vbG8="u8, dst, out int w7).ShouldBeFalse();
        w7.ShouldBe(0);
        foreach (string nonXmlWs in new[] { "\v", "\f", "\u00A0", "\u2003", "SGVs\vbG8=", "SGVs\u00A0bG8=" })
        {
            Utf8XmlBase64Decoder.TryDecodeStrict(nonXmlWs.AsSpan(), dst, out int wBad).ShouldBeFalse();
            wBad.ShouldBe(0);
        }
    }
}
