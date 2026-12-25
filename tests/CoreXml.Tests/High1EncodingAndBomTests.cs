using System.Text;
using CoreXml.Dom;
using CoreXml.XInclude;
using Xunit;

namespace CoreXml.Tests;

public sealed class High1EncodingAndBomTests
{
    private sealed class DictionaryIncludeResolver(IReadOnlyDictionary<string, XmlIncludeResource> entries) : IXmlIncludeResolver
    {
        public XmlIncludeResource? Resolve(XmlIncludeRequest request) =>
            entries.TryGetValue(request.Href, out XmlIncludeResource? res) ? res : null;

        public ValueTask<XmlIncludeResource?> ResolveAsync(XmlIncludeRequest request, CancellationToken cancellationToken = default) =>
            new(Resolve(request));
    }

    [Fact]
    public void TranscodeUtf16ToUtf8_RejectsDuplicateUtf16Bom()
    {
        byte[] doubleLeBom = [0xFF, 0xFE, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<r/>")];
        byte[] doubleBeBom = [0xFE, 0xFF, 0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<r/>")];

        using var dst1 = new XmlPooledBufferWriter(256);
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeUtf16ToUtf8(
            doubleLeBom, XmlDetectedEncoding.Utf16LittleEndianWithBom, dst1, 1024, 1024, out _));

        using var dst2 = new XmlPooledBufferWriter(256);
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeUtf16ToUtf8(
            doubleBeBom, XmlDetectedEncoding.Utf16BigEndianWithBom, dst2, 1024, 1024, out _));

        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(doubleLeBom));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(doubleBeBom));
    }

    [Fact]
    public void TranscodeXmlBufferToUtf8_EnforcesW3cUtf16DeclarationRules()
    {
        // BOM-less UTF-16LE/BE without declaration or without encoding -> FormatException
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<r/>")));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.BigEndianUnicode.GetBytes("<r/>")));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<?xml version=\"1.0\"?><r/>")));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\"?><r/>")));

        // BOM-less UTF-16LE/BE with generic encoding="UTF-16" -> FormatException
        FormatException leGeneric = Assert.Throws<FormatException>(() =>
            XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?><r/>")));
        Assert.Contains("byte-order mark", leGeneric.Message, StringComparison.OrdinalIgnoreCase);

        FormatException beGeneric = Assert.Throws<FormatException>(() =>
            XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><r/>")));
        Assert.Contains("byte-order mark", beGeneric.Message, StringComparison.OrdinalIgnoreCase);

        // BOM-less UTF-16LE/BE with matching endianness -> succeeds
        byte[]? leOk = XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?><r>ok</r>"));
        Assert.NotNull(leOk);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>", Encoding.UTF8.GetString(leOk!));

        byte[]? beOk = XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16BE\"?><r>ok</r>"));
        Assert.NotNull(beOk);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>", Encoding.UTF8.GetString(beOk!));

        // Contradictory endianness / non-UTF-16 declarations -> NotSupportedException
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?><r/>")));
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?><r/>")));
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>")));

        // BOM UTF-16LE/BE with no declaration, version-only declaration, generic UTF-16, or matching endianness -> succeeds
        byte[] bomLeNoDecl = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<r/>")];
        Assert.Equal("<r/>", Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(bomLeNoDecl)!));

        byte[] bomBeVersionOnly = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\"?><r/>")];
        Assert.Equal("<?xml version=\"1.0\"?><r/>", Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(bomBeVersionOnly)!));

        byte[] bomBeGeneric = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?><r/>")];
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r/>", Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(bomBeGeneric)!));

        // BOM UTF-16BE with contradictory utf-16le -> NotSupportedException
        byte[] bomBeDeclLe = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?><r/>")];
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(bomBeDeclLe));

        // BOM UTF-16LE/BE with >4096-byte whitespace-padded mismatched encoding="utf-8" declaration -> FormatException (fail closed)
        string paddedMismatch = "<?xml version=\"1.0\"" + new string(' ', 4100) + "encoding=\"utf-8\"?><r/>";
        byte[] paddedLe = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(paddedMismatch)];
        byte[] paddedBe = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(paddedMismatch)];
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(paddedLe));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(paddedBe));

        // BOM UTF-16LE/BE starting with <?xml-stylesheet ...?> (not an XML declaration) still succeeds even if >4096 bytes
        string stylesheetXml = "<?xml-stylesheet type=\"text/xsl\" href=\"" + new string('a', 4100) + ".xsl\"?><r/>";
        byte[] stylesheetLe = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(stylesheetXml)];
        byte[] stylesheetBe = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(stylesheetXml)];
        Assert.Equal(stylesheetXml, Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(stylesheetLe)!));
        Assert.Equal(stylesheetXml, Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(stylesheetBe)!));
    }

    [Fact]
    public void TranscodeXmlBufferToUtf8_EnforcesUtf32DuplicateBomAndDeclarationRules()
    {
        var utf32Le = new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
        var utf32Be = new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);

        // Duplicate UTF-32 BOM -> FormatException
        byte[] doubleLe = [0xFF, 0xFE, 0x00, 0x00, 0xFF, 0xFE, 0x00, 0x00, .. utf32Le.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32\"?><r/>")];
        byte[] doubleBe = [0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0xFE, 0xFF, .. utf32Be.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32\"?><r/>")];
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(doubleLe, allowUtf32: true));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(doubleBe, allowUtf32: true));

        // Missing XML declaration or missing encoding on UTF-32 (BOM or BOM-less) -> FormatException
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32Le.GetBytes("<r/>"), allowUtf32: true));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32Be.GetBytes("<r/>"), allowUtf32: true));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8([0xFF, 0xFE, 0x00, 0x00, .. utf32Le.GetBytes("<r/>")], allowUtf32: true));
        Assert.Throws<FormatException>(() => XmlEncoding.TranscodeXmlBufferToUtf8([0x00, 0x00, 0xFE, 0xFF, .. utf32Be.GetBytes("<?xml version=\"1.0\"?><r/>")], allowUtf32: true));

        // Valid UTF-32 with explicit declaration -> succeeds
        byte[] validBomBe = [0x00, 0x00, 0xFE, 0xFF, .. utf32Be.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32be\"?><r>ok</r>")];
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>", Encoding.UTF8.GetString(XmlEncoding.TranscodeXmlBufferToUtf8(validBomBe, allowUtf32: true)!));

        // Contradictory endianness -> NotSupportedException
        byte[] contraBe = [0x00, 0x00, 0xFE, 0xFF, .. utf32Be.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32le\"?><r/>")];
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(contraBe, allowUtf32: true));
    }

    [Fact]
    public async Task XIncludeAndDom_UnpairedSurrogates_FailClosedWithoutUfffdSubstitution()
    {
        var opts = new XmlIncludeOptions();
        string badRoot = "<root>bad\uD800text</root>";

        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(badRoot, opts));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(badRoot, opts));

        // Included XML resource with unpaired surrogate
        var xmlResolver = new DictionaryIncludeResolver(new Dictionary<string, XmlIncludeResource>(StringComparer.Ordinal)
        {
            ["bad.xml"] = XmlIncludeResource.FromString("<child>bad\uDC00</child>"),
            ["bad.txt"] = XmlIncludeResource.FromString("plain\uD800text"),
        });
        var includeOpts = new XmlIncludeOptions { Resolver = xmlResolver };

        string docWithXmlInc = "<root xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"bad.xml\"/></root>";
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(docWithXmlInc, includeOpts));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(docWithXmlInc, includeOpts));

        string docWithTextInc = "<root xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"bad.txt\" parse=\"text\"/></root>";
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(docWithTextInc, includeOpts));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(docWithTextInc, includeOpts));

        // XmlDocument.Parse(string) rejects unpaired surrogates, and attribute lookup never matches U+FFFD for unpaired surrogate
        Assert.Throws<FormatException>(() => XmlDocument.Parse(badRoot));
        using XmlDocument validDoc = XmlDocument.Parse("<root attr=\"x\" a\uFFFD=\"y\"/>");
        Assert.Equal("y", validDoc.RootElement.GetAttribute("a\uFFFD"));
        Assert.Null(validDoc.RootElement.GetAttribute("a\uD800"));
    }
}
