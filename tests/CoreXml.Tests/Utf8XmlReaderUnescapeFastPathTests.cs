using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class Utf8XmlReaderUnescapeFastPathTests
{
    [Test]
    public void UnescapeToString_FastPath_DecodesPlainAsciiAndUnicodeAndRejectsInvalidUtf8()
    {
        Utf8XmlReader.UnescapeToString([], XmlTokenType.Attribute, XmlVersion.Xml10).ShouldBe(string.Empty);
        Utf8XmlReader.UnescapeToString([], XmlTokenType.Text, XmlVersion.Xml11).ShouldBe(string.Empty);

        const string plain = "hello caf\u00e9 \u20AC \U0001F600 world";
        byte[] plainUtf8 = Encoding.UTF8.GetBytes(plain);
        Utf8XmlReader.UnescapeToString(plainUtf8, XmlTokenType.Attribute, XmlVersion.Xml10).ShouldBe(plain);
        Utf8XmlReader.UnescapeToString(plainUtf8, XmlTokenType.Attribute, XmlVersion.Xml11).ShouldBe(plain);
        Utf8XmlReader.UnescapeToString(plainUtf8, XmlTokenType.Text, XmlVersion.Xml10).ShouldBe(plain);
        Utf8XmlReader.UnescapeToString(plainUtf8, XmlTokenType.Text, XmlVersion.Xml11).ShouldBe(plain);

        // Text fast path preserves literal LF and tab without triggering unescape.
        byte[] textWithLfTab = "line1\n\tline2"u8.ToArray();
        Utf8XmlReader.UnescapeToString(textWithLfTab, XmlTokenType.Text, XmlVersion.Xml10).ShouldBe("line1\n\tline2");
        Utf8XmlReader.UnescapeToString(textWithLfTab, XmlTokenType.Text, XmlVersion.Xml11).ShouldBe("line1\n\tline2");

        // Invalid UTF-8 bytes with no trigger characters must STILL throw DecoderFallbackException on the fast path.
        byte[] badUtf8 = [(byte)'a', 0xFF, 0xFE, (byte)'b'];
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            _ = Utf8XmlReader.UnescapeToString(badUtf8, XmlTokenType.Attribute, XmlVersion.Xml10));
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            _ = Utf8XmlReader.UnescapeToString(badUtf8, XmlTokenType.Attribute, XmlVersion.Xml11));
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            _ = Utf8XmlReader.UnescapeToString(badUtf8, XmlTokenType.Text, XmlVersion.Xml10));
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            _ = Utf8XmlReader.UnescapeToString(badUtf8, XmlTokenType.Text, XmlVersion.Xml11));
    }

    [Test]
    public void UnescapeToString_Triggers_NormalizeEntitiesLineEndingsAndXml11NelLs()
    {
        // Attribute XML 1.0 normalizes \t, \r, \n, \r\n to space and expands entities, leaving U+0085 and U+2028 literal.
        byte[] attrXml10 = Encoding.UTF8.GetBytes("a\tb\r\nc\nd&amp;\u0085\u2028");
        Utf8XmlReader.UnescapeToString(attrXml10, XmlTokenType.Attribute, XmlVersion.Xml10)
            .ShouldBe("a b c d&\u0085\u2028");

        // Attribute XML 1.1 also normalizes U+0085 (NEL) and U+2028 (LS) to space and allows RestrictedChar char refs.
        byte[] attrXml11 = Encoding.UTF8.GetBytes("a\u0085b\u2028c&#x1;&#x1F;");
        Utf8XmlReader.UnescapeToString(attrXml11, XmlTokenType.Attribute, XmlVersion.Xml11)
            .ShouldBe("a b c\u0001\u001F");

        // Text XML 1.0 normalizes CR/CRLF to LF and leaves U+0085/U+2028 literal.
        byte[] textXml10 = Encoding.UTF8.GetBytes("a\r\nb\rc&lt;\u0085\u2028");
        Utf8XmlReader.UnescapeToString(textXml10, XmlTokenType.Text, XmlVersion.Xml10)
            .ShouldBe("a\nb\nc<\u0085\u2028");

        // Text XML 1.1 normalizes CR+NEL, NEL, and LS to LF.
        byte[] textXml11 = Encoding.UTF8.GetBytes("a\r\u0085b\u0085c\u2028d&#x7F;");
        Utf8XmlReader.UnescapeToString(textXml11, XmlTokenType.Text, XmlVersion.Xml11)
            .ShouldBe("a\nb\nc\nd\u007F");

        // Large (>512 byte) values both on fast path and pooled unescape path.
        string largePlain = new('x', 700);
        Utf8XmlReader.UnescapeToString(Encoding.UTF8.GetBytes(largePlain), XmlTokenType.Attribute, XmlVersion.Xml10)
            .ShouldBe(largePlain);
        Utf8XmlReader.UnescapeToString(Encoding.UTF8.GetBytes(largePlain + "&amp;\r\nend"), XmlTokenType.Text, XmlVersion.Xml10)
            .ShouldBe(largePlain + "&\nend");

        // Argument validation.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            _ = Utf8XmlReader.UnescapeToString("a"u8, XmlTokenType.StartElement, XmlVersion.Xml10));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            _ = Utf8XmlReader.UnescapeToString("a"u8, XmlTokenType.Text, (XmlVersion)99));
    }
}
