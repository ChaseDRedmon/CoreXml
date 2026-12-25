using System.IO.Compression;
using System.Text;
using CoreXml.Epub;
using Xunit;

namespace CoreXml.Epub.Tests;

public sealed class TemporalVerticalHardeningTests
{
    private static MemoryStream BuildEpub(string opfXml, string smilXml)
    {
        const string containerXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """;
        const string navXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="en">
              <head><title>TOC</title></head>
              <body><nav epub:type="toc"><ol><li><a href="ch1.xhtml">Ch1</a></li></ol></nav></body>
            </html>
            """;
        const string ch1Xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
              <head><title>Ch1</title></head>
              <body><p id="p1">Hi</p></body>
            </html>
            """;

        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var w = mime.Open())
                w.Write(Encoding.ASCII.GetBytes("application/epub+zip"));

            WriteEntry(zip, "META-INF/container.xml", containerXml);
            WriteEntry(zip, "EPUB/package.opf", opfXml);
            WriteEntry(zip, "EPUB/nav.xhtml", navXml);
            WriteEntry(zip, "EPUB/ch1.xhtml", ch1Xml);
            WriteEntry(zip, "EPUB/ch1.smil", smilXml);
            WriteEntry(zip, "EPUB/audio/ch1.mp3", "ID3");
        }
        ms.Position = 0;
        return ms;
    }

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.Fastest);
        using var w = entry.Open();
        w.Write(Encoding.UTF8.GetBytes(content));
    }

    private static string BuildOpf(string modifiedMetaXml) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="en">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="uid">urn:uuid:11111111-1111-1111-1111-111111111111</dc:identifier>
            <dc:title>Book</dc:title>
            <dc:language>en</dc:language>
            {modifiedMetaXml}
          </metadata>
          <manifest>
            <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
            <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml" media-overlay="mo1"/>
            <item id="mo1" href="ch1.smil" media-type="application/smil+xml"/>
            <item id="aud1" href="audio/ch1.mp3" media-type="audio/mpeg"/>
          </manifest>
          <spine><itemref idref="ch1"/></spine>
        </package>
        """;

    private static string BuildSmil(string audioAttrs) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <smil xmlns="http://www.w3.org/ns/SMIL" xmlns:epub="http://www.idpf.org/2007/ops" version="3.0">
          <body><seq id="s1" epub:textref="ch1.xhtml"><par id="p1"><text src="ch1.xhtml#p1"/><audio src="audio/ch1.mp3" {audioAttrs}/></par></seq></body>
        </smil>
        """;

    [Theory]
    [InlineData("<meta property=\"dcterms:modified\">2026-01-01T00:00:00.1Z</meta>", "EPUB_OPF_INVALID_MODIFIED")]
    [InlineData("<meta property=\"dcterms:modified\">2026-01-01T00:00:00+00:00</meta>", "EPUB_OPF_INVALID_MODIFIED")]
    [InlineData("<meta property=\"dcterms:modified\">2025-02-29T00:00:00Z</meta>", "EPUB_OPF_INVALID_MODIFIED")]
    [InlineData("<meta property=\"dcterms:modified\" refines=\"\">2025-02-29T00:00:00Z</meta>", "EPUB_OPF_INVALID_MODIFIED")]
    [InlineData("<meta property=\"dcterms:modified\">2026-01-01T00:00:00Z</meta><meta property=\"dcterms:modified\">2026-01-02T00:00:00Z</meta>", "EPUB_OPF_DUPLICATE_MODIFIED")]
    [InlineData("<meta property=\"dcterms:modified\">2026-01-01T00:00:00Z</meta><meta property=\"dcterms:modified\" refines=\"\">2026-01-02T00:00:00Z</meta>", "EPUB_OPF_DUPLICATE_MODIFIED")]
    public void Validator_RejectsInvalidOrDuplicateDctermsModified(string metaXml, string expectedCode)
    {
        using MemoryStream ms = BuildEpub(BuildOpf(metaXml), BuildSmil("clipBegin=\"0s\" clipEnd=\"1s\""));
        using EpubPackage pkg = EpubPackage.Open(ms);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, expectedCode, StringComparison.Ordinal) && d.Severity == EpubSeverity.Error);
    }

    [Theory]
    [InlineData("clipBegin=\"1s\" clipEnd=\"1s\"")]
    [InlineData("clipBegin=\"2s\" clipEnd=\"1500ms\"")]
    [InlineData("clipBegin=\"-1s\" clipEnd=\"2s\"")]
    [InlineData("clipBegin=\"0:60:00\" clipEnd=\"1:01:00\"")]
    [InlineData("clipBegin=\"01:00.5\" clipEnd=\"01:00.50\"")]
    public void Validator_RejectsInvalidOrNonIncreasingSmilClipTimes(string audioAttrs)
    {
        using MemoryStream ms = BuildEpub(BuildOpf("<meta property=\"dcterms:modified\">2026-01-01T00:00:00Z</meta>"), BuildSmil(audioAttrs));
        using EpubPackage pkg = EpubPackage.Open(ms);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, "EPUB_SMIL_INVALID_CLIP_TIME", StringComparison.Ordinal) && d.Severity == EpubSeverity.Error);
    }

    [Theory]
    [InlineData("clipBegin=\"0:00:00.5\" clipEnd=\"00:01.0\"")]
    [InlineData("clipBegin=\"500ms\" clipEnd=\"0.02min\"")]
    [InlineData("clipBegin=\"0.5s\" clipEnd=\"0.001h\"")]
    public void Validator_AcceptsValidIncreasingSmilClipTimes(string audioAttrs)
    {
        using MemoryStream ms = BuildEpub(BuildOpf("<meta property=\"dcterms:modified\">2026-01-01T00:00:00Z</meta>"), BuildSmil(audioAttrs));
        using EpubPackage pkg = EpubPackage.Open(ms);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        Assert.True(res.IsValid, string.Join("; ", res.Diagnostics));
    }
}
