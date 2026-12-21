using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlEncodingUtf16DirectTests
{
    [Theory]
    [InlineData(XmlDetectedEncoding.Utf16LittleEndian, false, false)]
    [InlineData(XmlDetectedEncoding.Utf16LittleEndianWithBom, true, false)]
    [InlineData(XmlDetectedEncoding.Utf16BigEndian, false, true)]
    [InlineData(XmlDetectedEncoding.Utf16BigEndianWithBom, true, true)]
    public void EncodeUtf8ToDetectedEncoding_Utf16Direct_MatchesExpectedBytes(
        XmlDetectedEncoding detected,
        bool expectBom,
        bool bigEndian)
    {
        const string xml = "<root>Hello é 中 😀</root>";
        byte[] utf8NoBom = Encoding.UTF8.GetBytes(xml);
        byte[] utf8WithBom = [0xEF, 0xBB, 0xBF, .. utf8NoBom];

        Encoding expectedEnc = new UnicodeEncoding(bigEndian, expectBom, throwOnInvalidBytes: true);
        byte[] expected = [.. expectedEnc.GetPreamble(), .. expectedEnc.GetBytes(xml)];

        Assert.Equal(expected, XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8NoBom, detected));
        Assert.Equal(expected, XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8WithBom, detected));

        byte[] emptyExpected = expectedEnc.GetPreamble();
        Assert.Equal(emptyExpected, XmlEncoding.EncodeUtf8ToDetectedEncoding([], detected));
        Assert.Equal(emptyExpected, XmlEncoding.EncodeUtf8ToDetectedEncoding([0xEF, 0xBB, 0xBF], detected));
    }

    [Theory]
    [InlineData(XmlDetectedEncoding.Utf16LittleEndian)]
    [InlineData(XmlDetectedEncoding.Utf16LittleEndianWithBom)]
    [InlineData(XmlDetectedEncoding.Utf16BigEndian)]
    [InlineData(XmlDetectedEncoding.Utf16BigEndianWithBom)]
    public void EncodeUtf8ToDetectedEncoding_Utf16Direct_RejectsInvalidUtf8(XmlDetectedEncoding detected)
    {
        byte[] invalid = [0x3C, 0x72, 0x3E, 0xFF, 0xFE, 0x3C, 0x2F, 0x72, 0x3E];
        Assert.Throws<DecoderFallbackException>(() => XmlEncoding.EncodeUtf8ToDetectedEncoding(invalid, detected));
    }

    [Fact]
    public void EncodeUtf8ToDetectedEncoding_WithDeclaredEncodingRewrite_StillRewritesDeclaration()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r>ok</r>");
        byte[] result = XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8, XmlDetectedEncoding.Utf16LittleEndianWithBom, "UTF-16");
        Assert.Equal(0xFF, result[0]);
        Assert.Equal(0xFE, result[1]);
        string decoded = Encoding.Unicode.GetString(result.AsSpan(2));
        Assert.Contains("encoding=\"UTF-16\"", decoded, StringComparison.Ordinal);
    }
}
