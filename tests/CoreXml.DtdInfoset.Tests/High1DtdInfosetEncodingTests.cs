using System.Text;
using CoreXml.DtdInfoset;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.DtdInfoset.Tests;

public sealed class High1DtdInfosetEncodingTests
{
    private sealed class StubExternalDtdResolver : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) =>
            XmlExternalResource.FromBytes("<!ELEMENT root ANY>"u8.ToArray(), request.SystemId ?? "urn:test:stub");

        public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default) =>
            new(Resolve(request));
    }

    private sealed class OneByteReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length || count <= 0) return 0;
            buffer[offset] = data[_pos++];
            return 1;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length || buffer.IsEmpty) return new ValueTask<int>(0);
            buffer.Span[0] = data[_pos++];
            return new ValueTask<int>(1);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public static IEnumerable<object[]> MalformedUtf8Bytes()
    {
        yield return [new byte[] { 0xFF }];                  // invalid standalone byte
        yield return [new byte[] { 0xC0, 0xAF }];            // overlong '/'
        yield return [new byte[] { 0xED, 0xA0, 0x80 }];      // CESU-8 surrogate U+D800
    }
    [TestCaseSource(nameof(MalformedUtf8Bytes))]
    public async Task PrologRewriter_MalformedUtf8InDoctypeSystemLiteral_ThrowsFormatException(byte[] badBytes)
    {
        byte[] prefix = "<!DOCTYPE root SYSTEM \"http://example.invalid/"u8.ToArray();
        byte[] suffix = ".dtd\"><root/>"u8.ToArray();
        byte[] xml = [.. prefix, .. badBytes, .. suffix];

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            ExternalDtdResolver = new StubExternalDtdResolver(),
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(xml, options));

        using (var ms = new MemoryStream(xml))
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(ms, options));
        }

        using (var msAsync = new MemoryStream(xml))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(async () => await DtdInfosetReader.ParseAsync(msAsync, options));
        }

        using (var msReader = new MemoryStream(xml))
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.CreateReader(msReader, options));
        }
    }
    [TestCaseSource(nameof(MalformedUtf8Bytes))]
    public void PrologRewriter_MalformedUtf8InDoctypePublicLiteral_ThrowsFormatException(byte[] badBytes)
    {
        byte[] prefix = "<!DOCTYPE root PUBLIC \"-//Example//"u8.ToArray();
        byte[] suffix = "//EN\" \"stub.dtd\"><root/>"u8.ToArray();
        byte[] xml = [.. prefix, .. badBytes, .. suffix];

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            ExternalDtdResolver = new StubExternalDtdResolver(),
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(xml, options));
    }

    [Test]
    public void PrologRewriter_UnpairedUtf16SurrogatesInDoctypeSystemLiteral_ThrowFormatException()
    {
        // UTF-16LE with BOM containing lone high surrogate 0xD800 inside SYSTEM literal
        byte[] leHead = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><!DOCTYPE root SYSTEM \"bad")];
        byte[] leTail = Encoding.Unicode.GetBytes(".dtd\"><root/>");
        byte[] utf16LeBad = [.. leHead, 0x00, 0xD8, .. leTail];

        // UTF-16BE with BOM containing lone low surrogate 0xDC00 inside SYSTEM literal
        byte[] beHead = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><!DOCTYPE root SYSTEM \"bad")];
        byte[] beTail = Encoding.BigEndianUnicode.GetBytes(".dtd\"><root/>");
        byte[] utf16BeBad = [.. beHead, 0xDC, 0x00, .. beTail];

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            ExternalDtdResolver = new StubExternalDtdResolver(),
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(utf16LeBad, options));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(utf16BeBad, options));
    }

    [Test]
    public void NamedEntityAugmentingResolver_UnpairedSurrogateInWrappedDoctypeString_ThrowsFormatException()
    {
        string xml = "<!DOCTYPE root SYSTEM \"bad\uD800.dtd\"><root>&copy;</root>";
        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            ExternalDtdResolver = new StubExternalDtdResolver(),
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DtdInfosetReader.Parse(xml, options));
    }
    [TestCase("ISO-8859-1")]
    [TestCase("latin1")]
    [TestCase("Windows-1252")]
    [TestCase("cp1252")]
    public async Task PrologRewriter_BomlessSingleByteDocumentWithoutDoctype_DecodesAndSplicesInDeclaredEncoding(string encodingName)
    {
        // <?xml version="1.0" encoding="..."?> + <caf\xE9>&copy;</caf\xE9>
        byte[] decl = Encoding.ASCII.GetBytes($"<?xml version=\"1.0\" encoding=\"{encodingName}\"?>");
        byte[] body = [.. "<caf"u8, 0xE9, .. ">&copy;</caf"u8, 0xE9, (byte)'>'];
        byte[] xml = [.. decl, .. body];

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            AllowLatin1AndWindows1252 = true,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        using (DtdInfosetDocument fromBytes = DtdInfosetReader.Parse(xml, options))
        {
            fromBytes.Document.RootElement.LocalName.ShouldBe("caf\u00E9");
            fromBytes.Document.RootElement.GetInnerText().ShouldBe("\u00A9");
        }

        using (var chunked = new OneByteReadStream(xml))
        using (DtdInfosetDocument fromStream = DtdInfosetReader.Parse(chunked, options))
        {
            fromStream.Document.RootElement.LocalName.ShouldBe("caf\u00E9");
            fromStream.Document.RootElement.GetInnerText().ShouldBe("\u00A9");
        }

        using (var chunkedAsync = new OneByteReadStream(xml))
        using (DtdInfosetDocument fromAsync = await DtdInfosetReader.ParseAsync(chunkedAsync, options))
        {
            fromAsync.Document.RootElement.LocalName.ShouldBe("caf\u00E9");
            fromAsync.Document.RootElement.GetInnerText().ShouldBe("\u00A9");
        }
    }

    [Test]
    public void PrologRewriter_Windows1252EuroByteInDoctypeLiteral_PreservesCp1252Mapping()
    {
        // 0x80 maps to U+20AC (EURO SIGN) in Windows-1252 (not U+0080 as in Latin-1, and invalid in UTF-8).
        string? observedSystemId = null;
        var resolver = new RecordingExternalDtdResolver(req =>
        {
            observedSystemId = req.SystemId;
            return XmlExternalResource.FromBytes("<!ELEMENT root ANY>"u8.ToArray(), req.SystemId ?? "urn:test:stub");
        });

        byte[] decl = "<?xml version=\"1.0\" encoding=\"Windows-1252\"?>"u8.ToArray();
        byte[] doctype = [.. "<!DOCTYPE root SYSTEM \"price-"u8, 0x80, .. ".dtd\"><root>&copy;</root>"u8];
        byte[] xml = [.. decl, .. doctype];

        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            AllowLatin1AndWindows1252 = true,
            ExternalDtdResolver = resolver,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        using DtdInfosetDocument doc = DtdInfosetReader.Parse(xml, options);
        observedSystemId.ShouldBe("price-\u20AC.dtd");
        doc.Document.RootElement.GetInnerText().ShouldBe("\u00A9");
    }

    [Test]
    public void PrologRewriter_Iso88591WithoutOptIn_FailsClosedWithXmlProcessingException()
    {
        byte[] xml = [.. "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><caf"u8, 0xE9, .. "/>"u8];
        var options = new DtdInfosetOptions
        {
            AllowInternalSubset = false,
            AllowLatin1AndWindows1252 = false,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DtdInfosetReader.Parse(xml, options));
    }

    private sealed class RecordingExternalDtdResolver(Func<XmlExternalResourceRequest, XmlExternalResource?> callback) : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) => callback(request);

        public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default) =>
            new(callback(request));
    }
}
