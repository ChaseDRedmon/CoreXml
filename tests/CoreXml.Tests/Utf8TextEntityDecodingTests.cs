using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed class Utf8TextEntityDecodingTests
{
    public sealed class TextDoc
    {
        [XmlAttribute("attr")]
        public string? Attr { get; set; }

        public string? Body { get; set; }
    }

    [XmlDerivedType(typeof(PolymorphicDerived), "derived")]
    public abstract class PolyRoot
    {
        [XmlAttribute("attr")]
        public string? Attr { get; set; }

        public string? Body { get; set; }
    }

    public sealed class PolymorphicDerived : PolyRoot;

    [Theory]
    [InlineData("plain ascii text", "plain attr")]
    [InlineData("multi\nline\ttext [with] brackets ] and ]]not-cdata", "brackets ] and ]]ok")]
    [InlineData("&amp;&lt;&gt;&quot;&apos;", "&amp;&lt;&gt;&quot;&apos;")]
    [InlineData("a&amp;&lt;za&amp;&lt;za&amp;&lt;z", "x&quot;&apos;yx&quot;&apos;y")]
    [InlineData("Ω😀x Ω😀x &amp; &#x1F600; &#937; &lt;end&gt;", "Ω😀 &amp; &#x1F600; &#937;")]
    [InlineData("", "")]
    [InlineData("\u007Fvalid-del\u007F", "\u007Fdel-attr\u007F")]
    public void FastAndGeneralReaders_RoundTripDenseEntitiesAndUnicode(string body, string attr)
    {
        var fastInput = new TextDoc { Attr = attr, Body = body };
        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(fastInput);

        // ReflectionFastRead path (verify direct fast-path success with no fallback + compiled after 2 hits)
        for (int i = 0; i < 3; i++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? fastObj));
            TextDoc parsed = Assert.IsType<TextDoc>(fastObj);
            Assert.Equal(body, parsed.Body);
            Assert.Equal(attr, parsed.Attr);
        }

        // General XmlByteReader path (forced via polymorphism)
        PolyRoot polyInput = new PolymorphicDerived { Attr = attr, Body = body };
        byte[] polyUtf8 = XmlSerializer.SerializeToUtf8Bytes(polyInput);
        PolyRoot? polyParsed = XmlSerializer.Deserialize<PolyRoot>(polyUtf8.AsSpan());
        Assert.NotNull(polyParsed);
        Assert.Equal(body, polyParsed.Body);
        Assert.Equal(attr, polyParsed.Attr);
    }

    [Fact]
    public void LongMixedAsciiAndEntities_CrossesBulkSimdThresholdCorrectly()
    {
        // > 64-byte safe ASCII segments interspersed with predefined & numeric entities and Unicode
        string seg = new string('A', 96);
        string rawXml = $"<TextDoc attr=\"{seg}&amp;{seg}&#x1F600;{seg}\t\r\nend\">" +
                        $"<Body>{seg}&lt;&gt;&amp;&quot;&apos;{seg}Ω😀{seg}\r\n\r{seg}]not-cdata]]still-ok</Body></TextDoc>";
        byte[] utf8 = Encoding.UTF8.GetBytes(rawXml);

        string expectedAttr = $"{seg}&{seg}😀{seg}  end";
        string expectedBody = $"{seg}<>&\"'{seg}Ω😀{seg}\n\n{seg}]not-cdata]]still-ok";

        for (int i = 0; i < 3; i++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? fastObj));
            TextDoc doc = Assert.IsType<TextDoc>(fastObj);
            Assert.Equal(expectedAttr, doc.Attr);
            Assert.Equal(expectedBody, doc.Body);
        }

        // Force general XmlByteReader via CaseInsensitive option
        var generalOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        TextDoc? generalDoc = XmlSerializer.Deserialize<TextDoc>(utf8.AsSpan(), generalOpts);
        Assert.NotNull(generalDoc);
        Assert.Equal(expectedAttr, generalDoc.Attr);
        Assert.Equal(expectedBody, generalDoc.Body);
    }

    [Fact]
    public void MediumSafeAsciiRunsAfterEntity_16To64Bytes_RoundTripAcrossAllLengths()
    {
        var generalOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        for (int len = 0; len <= 72; len++)
        {
            string run = new string('x', len);
            string val = $"'SYNTH&{run}&ISO'";
            var input = new TextDoc { Attr = val, Body = val };
            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(input);

            Assert.True(ReflectionFastRead.TryDeserializeSpan(utf8, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? fastObj));
            TextDoc fast = Assert.IsType<TextDoc>(fastObj);
            Assert.Equal(val, fast.Body);
            Assert.Equal(val, fast.Attr);

            TextDoc? general = XmlSerializer.Deserialize<TextDoc>(utf8.AsSpan(), generalOpts);
            Assert.Equal(val, general?.Body);
            Assert.Equal(val, general?.Attr);
        }
    }

    [Fact]
    public void LargePureUnicodeWithoutEntities_AndNumericWhitespaceCharacterReferences_PreserveExactValues()
    {
        // > 512-byte pure Unicode without entities, CR, or ']' exercises ArrayPool<char> rent in TryTranscodeUtf8WithAsciiPrefix
        string largeUnicode = new string('A', 64) + string.Concat(Enumerable.Repeat("Ω😀日本語", 120));
        byte[] largeUtf8 = Encoding.UTF8.GetBytes($"<TextDoc attr=\"{largeUnicode}\"><Body>{largeUnicode}</Body></TextDoc>");

        Assert.True(ReflectionFastRead.TryDeserializeSpan(largeUtf8, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? fastUnicodeObj));
        TextDoc fastUnicode = Assert.IsType<TextDoc>(fastUnicodeObj);
        Assert.Equal(largeUnicode, fastUnicode.Body);
        Assert.Equal(largeUnicode, fastUnicode.Attr);

        // Numeric character references &#xD; / &#13; / &#x9; / &#xA; must NOT be normalized to '\n' or ' '
        byte[] numRefsXml = "<TextDoc attr=\"a&#xD;b&#13;c&#x9;d&#xA;e\"><Body>x&#xD;y&#13;z&#x9;w&#xA;q</Body></TextDoc>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(numRefsXml, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? fastRefObj));
        TextDoc fastRefs = Assert.IsType<TextDoc>(fastRefObj);
        Assert.Equal("a\rb\rc\td\ne", fastRefs.Attr);
        Assert.Equal("x\ry\rz\tw\nq", fastRefs.Body);

        var generalOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        TextDoc? generalRefs = XmlSerializer.Deserialize<TextDoc>(numRefsXml.AsSpan(), generalOpts);
        Assert.Equal("a\rb\rc\td\ne", generalRefs?.Attr);
        Assert.Equal("x\ry\rz\tw\nq", generalRefs?.Body);

        // Large MaxCharactersInDocument values (long.MaxValue / 2, long.MaxValue) must not overflow * 3L in ByteReaderEligibleCore
        foreach (long maxChars in new[] { long.MaxValue / 2, 6_148_914_691_236_517_206L, long.MaxValue })
        {
            var hugeQuotaOpts = new XmlSerializerOptions
            {
                MaxCharactersInDocument = maxChars,
                PropertyNameCaseInsensitive = true,
            };
            Assert.True(XmlSerializer.IsByteReaderEligible(largeUtf8, hugeQuotaOpts));
            TextDoc? hugeDoc = XmlSerializer.Deserialize<TextDoc>(largeUtf8.AsSpan(), hugeQuotaOpts);
            Assert.Equal(largeUnicode, hugeDoc?.Body);
        }
    }

    [Fact]
    public void RejectsCdataTerminatorAndForbiddenXmlBytesAndInvalidUtf8()
    {
        // Literal ']]>' in element text must be rejected (while allowed in attributes)
        byte[] cdataInBody = "<TextDoc><Body>abc]]>def</Body></TextDoc>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(cdataInBody.AsSpan()));

        byte[] cdataInAttr = "<TextDoc attr=\"abc]]>def\"><Body>ok</Body></TextDoc>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(cdataInAttr, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? attrObj));
        Assert.Equal("abc]]>def", Assert.IsType<TextDoc>(attrObj).Attr);

        // Literal C0 control 0x01 (note: avoid "\x01def" which C# parses greedily as U+01DE + 'f')
        byte[] controlByte = [.."<TextDoc><Body>abc"u8, 0x01, .."def</Body></TextDoc>"u8];
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(controlByte.AsSpan()));

        // Literal U+FFFE (EF BF BE) with and without entities
        byte[] fffePlain = [.."<TextDoc><Body>abc"u8, 0xEF, 0xBF, 0xBE, .."def</Body></TextDoc>"u8];
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(fffePlain.AsSpan()));

        byte[] fffeEntity = [.."<TextDoc><Body>&amp;"u8, 0xEF, 0xBF, 0xBF, .."</Body></TextDoc>"u8];
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(fffeEntity.AsSpan()));

        // Malformed UTF-8 (lone continuation byte 0x80)
        byte[] badUtf8 = [.."<TextDoc><Body>abc"u8, 0x80, .."def</Body></TextDoc>"u8];
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(badUtf8.AsSpan()));

        byte[] badUtf8WithEntity = [.."<TextDoc><Body>&amp;"u8, 0x80, .."def</Body></TextDoc>"u8];
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(badUtf8WithEntity.AsSpan()));

        // Exact-boundary trailing valid entities (&lt;, &gt;, &amp;, &quot;, &apos;)
        foreach ((string entityXml, string expected) in new[]
        {
            ("&lt;", "<"),
            ("&gt;", ">"),
            ("&amp;", "&"),
            ("&quot;", "\""),
            ("&apos;", "'"),
        })
        {
            byte[] validTail = Encoding.UTF8.GetBytes($"<TextDoc attr=\"{entityXml}\"><Body>{entityXml}</Body></TextDoc>");
            Assert.True(ReflectionFastRead.TryDeserializeSpan(validTail, typeof(TextDoc), XmlSerializer.DefaultOptions, rootInfo: null, out object? tailObj));
            TextDoc tailDoc = Assert.IsType<TextDoc>(tailObj);
            Assert.Equal(expected, tailDoc.Body);
            Assert.Equal(expected, tailDoc.Attr);
        }

        // Truncated trailing entities (&, &lt, &amp, &quot) at end of element/attribute span
        foreach (string broken in new[] { "&", "&lt", "&amp", "&quot", "&#", "&#x" })
        {
            byte[] brokenBody = Encoding.UTF8.GetBytes($"<TextDoc><Body>{broken}</Body></TextDoc>");
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(brokenBody.AsSpan()));

            byte[] brokenAttr = Encoding.UTF8.GetBytes($"<TextDoc attr=\"{broken}\"><Body>ok</Body></TextDoc>");
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<TextDoc>(brokenAttr.AsSpan()));
        }
    }
}
