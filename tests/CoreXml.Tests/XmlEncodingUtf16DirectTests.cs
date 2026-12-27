using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlEncodingUtf16DirectTests
{
    [TestCase(XmlDetectedEncoding.Utf16LittleEndian,false,false)]
    [TestCase(XmlDetectedEncoding.Utf16LittleEndianWithBom,true,false)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndian,false,true)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndianWithBom,true,true)]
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

        XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8NoBom, detected).ShouldBe(expected);
        XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8WithBom, detected).ShouldBe(expected);

        byte[] emptyExpected = expectedEnc.GetPreamble();
        XmlEncoding.EncodeUtf8ToDetectedEncoding([], detected).ShouldBe(emptyExpected);
        XmlEncoding.EncodeUtf8ToDetectedEncoding([0xEF, 0xBB, 0xBF], detected).ShouldBe(emptyExpected);
    }
    [TestCase(XmlDetectedEncoding.Utf16LittleEndian)]
    [TestCase(XmlDetectedEncoding.Utf16LittleEndianWithBom)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndian)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndianWithBom)]
    public void EncodeUtf8ToDetectedEncoding_Utf16Direct_RejectsInvalidUtf8(XmlDetectedEncoding detected)
    {
        byte[] invalid = [0x3C, 0x72, 0x3E, 0xFF, 0xFE, 0x3C, 0x2F, 0x72, 0x3E];
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() => XmlEncoding.EncodeUtf8ToDetectedEncoding(invalid, detected));
    }

    [Test]
    public void EncodeUtf8ToDetectedEncoding_WithDeclaredEncodingRewrite_StillRewritesDeclaration()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r>ok</r>");
        byte[] result = XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8, XmlDetectedEncoding.Utf16LittleEndianWithBom, "UTF-16");
        result[0].ShouldBe((byte)0xFF);
        result[1].ShouldBe((byte)0xFE);
        string decoded = Encoding.Unicode.GetString(result.AsSpan(2));
        decoded.ShouldContain("encoding=\"UTF-16\"",Shouldly.Case.Sensitive);
    }
}
