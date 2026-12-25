using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using Xunit;

namespace CoreXml.Http.Tests;

public sealed class Low1HttpTransportEncodingTests
{
    private const string SampleXml = "<HttpOrder xmlns=\"urn:stx:http:v1\" id=\"1320\"><Customer>Café 🚀</Customer></HttpOrder>";

    [Theory]
    [InlineData("unicode")]
    [InlineData("UNICODE")]
    [InlineData("unicodeFFFE")]
    [InlineData("UNICODEFFFE")]
    public async Task Issue1320_HttpReadAndWrite_RejectNonStandardBclCharsetAliases(string badCharset)
    {
        using var readContent = new ByteArrayContent(Encoding.Unicode.GetBytes(SampleXml));
        readContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = badCharset };
        await Assert.ThrowsAsync<InvalidOperationException>(() => readContent.ReadFromXmlAsync<HttpOrderDto>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => readContent.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default));

        var order = new HttpOrderDto { Id = "1", Customer = "Alice" };
        using var writeContent = XmlContent.Create(order, new MediaTypeHeaderValue("application/xml") { CharSet = badCharset });
        using var sink = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => writeContent.CopyTo(sink, context: null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writeContent.CopyToAsync(sink));
    }

    [Theory]
    [InlineData("utf-32", false, true)]
    [InlineData("utf-32", true, true)]
    [InlineData("utf-32", false, false)]
    [InlineData("utf-32le", false, false)]
    [InlineData("utf-32le", false, true)]
    [InlineData("utf-32be", true, false)]
    [InlineData("utf-32be", true, true)]
    public async Task Issue1320_Utf32TransportCharsets_HonorDeclaredEndianAndBom(string charset, bool bigEndian, bool includeBom)
    {
        var enc = new UTF32Encoding(bigEndian, byteOrderMark: includeBom, throwOnInvalidCharacters: true);
        byte[] payload = [.. enc.GetPreamble(), .. enc.GetBytes(SampleXml)];

        using var fixedContent = new ByteArrayContent(payload);
        fixedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
        HttpOrderDto? result = await fixedContent.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        Assert.NotNull(result);
        Assert.Equal("1320", result!.Id);
        Assert.Equal("Café 🚀", result.Customer);
    }

    [Fact]
    public async Task Issue1320_Utf32TransportCharsets_RejectConflictingBomsAndWriteExpectedPreamble()
    {
        byte[] utf32LeBom = [0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes(SampleXml)];
        byte[] utf32BeBom = [0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes(SampleXml)];
        byte[] utf32BeNoBom = new UTF32Encoding(true, false).GetBytes(SampleXml);
        byte[] utf32LeNoBom = new UTF32Encoding(false, false).GetBytes(SampleXml);
        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(SampleXml)];
        byte[] utf16BeBom = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(SampleXml)];

        // utf-32le rejects UTF-32BE BOM, BOMless UTF-32BE, UTF-8 BOM, UTF-16 BOM
        foreach (byte[] bad in new[] { utf32BeBom, utf32BeNoBom, utf8Bom, utf16BeBom })
        {
            using var content = new ByteArrayContent(bad);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-32le" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        }

        // utf-32be rejects UTF-32LE BOM, BOMless UTF-32LE, UTF-8 BOM, UTF-16 BOM
        foreach (byte[] bad in new[] { utf32LeBom, utf32LeNoBom, utf8Bom, utf16BeBom })
        {
            using var content = new ByteArrayContent(bad);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-32be" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        }

        // Generic utf-32 without BOM rejects BOMless UTF-32BE
        using (var beNoBomContent = new ByteArrayContent(utf32BeNoBom))
        {
            beNoBomContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-32" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => beNoBomContent.ReadFromXmlAsync<HttpOrderDto>());
        }

        // XmlContent emits UTF-32LE BOM for generic utf-32, and no BOM for explicit utf-32le / utf-32be
        var dto = new HttpOrderDto { Id = "32", Customer = "Café 🚀" };
        using (var c32 = XmlContent.Create(dto, HttpXmlTestContext.Default, new MediaTypeHeaderValue("application/xml") { CharSet = "utf-32" }))
        {
            byte[] wire = await c32.ReadAsByteArrayAsync();
            Assert.True(wire.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]));
            HttpOrderDto? back = await c32.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
            Assert.Equal("Café 🚀", back?.Customer);
        }

        using (var c32Be = XmlContent.Create(dto, HttpXmlTestContext.Default, new MediaTypeHeaderValue("application/xml") { CharSet = "utf-32be" }))
        {
            byte[] wire = await c32Be.ReadAsByteArrayAsync();
            Assert.True(wire.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x3C]));
            HttpOrderDto? back = await c32Be.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
            Assert.Equal("Café 🚀", back?.Customer);
        }
    }

    [Fact]
    public async Task Issue1320_ExplicitUtf8Charset_CannotBypassTransportConflictChecksViaContiguousFastPath()
    {
        var optIn = new XmlSerializerOptions
        {
            AllowLatin1AndWindows1252 = true,
            AllowAdditionalEncodings = true,
            EncodingProvider = CodePagesEncodingProvider.Instance,
        };
        var ctx = new HttpXmlTestContext(new XmlSerializerOptions(optIn));

        byte[][] conflicts =
        [
            // UTF-8 BOM + contradictory ISO-8859-1 / UTF-16 declaration (previously bypassed CanUseContiguous!)
            [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" + SampleXml.Replace("Café 🚀", "Cafe"))],
            [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + SampleXml.Replace("Café 🚀", "Cafe"))],
            Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" + SampleXml.Replace("Café 🚀", "Cafe")),
            Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + SampleXml.Replace("Café 🚀", "Cafe")),
            // UTF-32 BOMs paired with charset=utf-8
            [0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes(SampleXml)],
            [0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes(SampleXml)],
            // BOMless UTF-16 paired with charset=utf-8
            Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + SampleXml),
            // Invalid UTF-8 byte sequence paired with charset=utf-8 -> XmlProcessingException (not raw DecoderFallbackException)
            [.. "<HttpOrder xmlns=\"urn:stx:http:v1\" id=\"1\"><Customer>bad"u8, 0xFF, .. "</Customer></HttpOrder>"u8],
        ];

        foreach (byte[] payload in conflicts)
        {
            using var fixedRefl = new ByteArrayContent(payload);
            fixedRefl.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => fixedRefl.ReadFromXmlAsync<HttpOrderDto>(optIn));

            using var fixedCtx = new ByteArrayContent(payload);
            fixedCtx.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => fixedCtx.ReadFromXmlAsync<HttpOrderDto>(ctx));

            using var chunkedRefl = new ChunkedByteContent(payload);
            chunkedRefl.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => chunkedRefl.ReadFromXmlAsync<HttpOrderDto>(optIn));

            using var chunkedCtx = new ChunkedByteContent(payload);
            chunkedCtx.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            await Assert.ThrowsAsync<XmlProcessingException>(() => chunkedCtx.ReadFromXmlAsync<HttpOrderDto>(ctx));
        }
    }

    private sealed class ChunkedByteContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
