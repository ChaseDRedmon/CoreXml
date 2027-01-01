using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Epub.Tests;

public sealed class EpubFailurePathTests
{
    private const string ContainerXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles>
            <rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/>
          </rootfiles>
        </container>
        """;

    private const string NavXhtml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="en">
          <head><title>TOC</title></head>
          <body><nav epub:type="toc"><ol><li><a href="ch1.xhtml">Ch1</a></li></ol></nav></body>
        </html>
        """;

    private const string ChapterXhtml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
          <head><title>Ch1</title></head>
          <body><p>Body</p></body>
        </html>
        """;

    private const string OpfWithSvg = """
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="en">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="uid">urn:uuid:12345678-1234-1234-1234-1234567890ab</dc:identifier>
            <dc:title>SVG Security Test</dc:title>
            <dc:language>en</dc:language>
            <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
          </metadata>
          <manifest>
            <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
            <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
            <item id="fig1" href="images/fig1.svg" media-type="image/svg+xml"/>
          </manifest>
          <spine>
            <itemref idref="ch1"/>
          </spine>
        </package>
        """;

    private sealed class DisposeTrackingStream(byte[] data) : MemoryStream(data)
    {
        public bool WasDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    [Test]
    public void EpubValidator_StandaloneSvgWithDtd_WhenSanitizeDisabled_FailsClosedWithInvalidXml()
    {
        const string dtdSvg = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE svg [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <svg xmlns="http://www.w3.org/2000/svg"><text>&xxe;</text></svg>
            """;

        using MemoryStream stream = BuildEpubWithSvg(Encoding.UTF8.GetBytes(dtdSvg));
        using EpubPackage pkg = EpubPackage.Open(stream);

        EpubValidationResult result = EpubValidator.Validate(pkg, new EpubValidationOptions
        {
            SanitizeEmbeddedSvg = false,
            RequireAccessibilityMetadata = false,
        });

        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SVG_INVALID_XML", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void EpubValidator_StandaloneSvgExceedingMaxXmlBytesWithinMaxSvgBytes_StillRejectsXmlStylesheetPi()
    {
        string padding = new('a', 4096);
        string bigSvgWithPi = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/xsl" href="https://evil.example/ssrf.xsl"?>
            <svg xmlns="http://www.w3.org/2000/svg"><desc>{padding}</desc></svg>
            """;

        using MemoryStream stream = BuildEpubWithSvg(Encoding.UTF8.GetBytes(bigSvgWithPi));
        using EpubPackage pkg = EpubPackage.Open(stream, new EpubPackageLimits
        {
            MaxXmlBytes = 2048,
            MaxSvgBytes = 32768,
        });

        EpubValidationResult result = EpubValidator.Validate(pkg, new EpubValidationOptions
        {
            SanitizeEmbeddedSvg = false,
            RequireAccessibilityMetadata = false,
        });

        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_PROHIBITED_XML_STYLESHEET", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public async Task EpubValidator_ValidateAsync_PreCanceledToken_ThrowsOperationCanceledException()
    {
        using MemoryStream stream = BuildEpubWithSvg("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray());
        using EpubPackage pkg = EpubPackage.Open(stream);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() =>
            EpubValidator.ValidateAsync(pkg, cancellationToken: cts.Token).AsTask());
    }

    [Test]
    public void EpubPackage_Open_InvalidZipWithLeaveOpenFalse_DisposesStreamAndWrapsPrivacySafely()
    {
        var tracking = new DisposeTrackingStream("NOT_AN_EPUB_SECRET_MARKER"u8.ToArray());

        EpubException ex = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() =>
            EpubPackage.Open(tracking, limits: null, leaveOpen: false));

        tracking.WasDisposed.ShouldBeTrue();
        ex.FailureKind.ShouldBe(EpubFailureKind.InvalidContainer);
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("NOT_AN_EPUB_SECRET_MARKER", Shouldly.Case.Sensitive);
    }

    [Test]
    public void EpubPackage_CorruptDeflateEntry_WrapsInvalidDataExceptionAndValidatorRecordsDiagnostic()
    {
        using MemoryStream stream = BuildEpubWithSvg("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"100\" height=\"100\"/><rect width=\"200\" height=\"200\"/></svg>"u8.ToArray(), CompressionLevel.Optimal);
        byte[] bytes = stream.ToArray();

        // Locate local file header for EPUB/images/fig1.svg and corrupt its compressed deflate payload.
        byte[] nameBytes = "EPUB/images/fig1.svg"u8.ToArray();
        int nameIndex = bytes.AsSpan().IndexOf(nameBytes);
        (nameIndex > 0).ShouldBeTrue();
        int dataOffset = nameIndex + nameBytes.Length;
        for (int i = dataOffset; i < Math.Min(bytes.Length, dataOffset + 8); i++)
            bytes[i] ^= 0xFF;

        using var corruptStream = new MemoryStream(bytes);
        using EpubPackage pkg = EpubPackage.Open(corruptStream);

        EpubException readEx = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() =>
            pkg.TryReadEntryBytes("EPUB/images/fig1.svg"));
        readEx.FailureKind.ShouldBe(EpubFailureKind.InvalidContainer);
        readEx.InnerException.ShouldBeNull();

        EpubValidationResult validation = EpubValidator.Validate(pkg, new EpubValidationOptions
        {
            RequireAccessibilityMetadata = false,
        });
        validation.IsValid.ShouldBeFalse();
        validation.Diagnostics.Any(d => d.Severity == EpubSeverity.Error).ShouldBeTrue();
    }

    [Test]
    public void EpubPackage_PrivacySafeDiagnosticsOptOut_PreservesDetail()
    {
        using var ms = new MemoryStream("NOT_A_ZIP"u8.ToArray());
        EpubException ex = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() =>
            EpubPackage.Open(ms, new EpubPackageLimits { PrivacySafeDiagnostics = false }));

        ex.FailureKind.ShouldBe(EpubFailureKind.InvalidContainer);
        ex.InnerException.ShouldNotBeNull();
    }

    private static MemoryStream BuildEpubWithSvg(byte[] svgBytes, CompressionLevel level = CompressionLevel.Fastest)
    {
        var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            writer.AddEntry("META-INF/container.xml", Encoding.UTF8.GetBytes(ContainerXml), CompressionLevel.NoCompression);
            writer.AddEntry("EPUB/package.opf", Encoding.UTF8.GetBytes(OpfWithSvg), CompressionLevel.NoCompression);
            writer.AddEntry("EPUB/nav.xhtml", Encoding.UTF8.GetBytes(NavXhtml), CompressionLevel.NoCompression);
            writer.AddEntry("EPUB/ch1.xhtml", Encoding.UTF8.GetBytes(ChapterXhtml), CompressionLevel.NoCompression);
            writer.AddEntry("EPUB/images/fig1.svg", svgBytes, level);
            writer.Finish();
        }

        ms.Position = 0;
        return ms;
    }
}
