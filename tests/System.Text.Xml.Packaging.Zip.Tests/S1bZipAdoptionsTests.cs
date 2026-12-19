using System.IO.Compression;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Packaging.Zip.Tests;

public sealed class S1bZipAdoptionsTests
{
    [Fact]
    public void PartReader_GetString_UnescapesViaUtf8XmlReader_IncludingLargeAndAstral()
    {
        string longPrefix = new('x', 300);
        string xml = $"<root a=\"hello &amp; &lt;world&gt; &#x1F600;\">{longPrefix}&amp;lt;&quot;&apos;&#65;&#x1F680;</root>";
        byte[] zipBytes = BuildSingleEntryZip("doc.xml", Encoding.UTF8.GetBytes(xml));

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("doc.xml");

        string? attrValue = null;
        string? textValue = null;
        while (partReader.Read())
        {
            if (partReader.TokenType == XmlTokenType.Attribute && partReader.LocalNameEquals("a"u8))
                attrValue = partReader.GetString();
            else if (partReader.TokenType == XmlTokenType.Text)
                textValue = partReader.GetString();
        }

        Assert.Equal("hello & <world> \U0001F600", attrValue);
        Assert.Equal($"{longPrefix}&lt;\"'A\U0001F680", textValue);
    }

    [Fact]
    public void PartReader_GetString_InvalidEntity_ThrowsXmlZipPackageException()
    {
        byte[] zipBytes = BuildSingleEntryZip("bad.xml", "<root>&unknown;</root>"u8.ToArray());

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("bad.xml");

        var ex = Assert.Throws<XmlZipPackageException>(() =>
        {
            while (partReader.Read())
            {
                if (partReader.TokenType == XmlTokenType.Text)
                    _ = partReader.GetString();
            }
        });
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ex.FailureKind);
    }

    [Fact]
    public void PackageReader_NonSeekableStream_UsesPooledBufferAndEnforcesMaxTotalBytes()
    {
        byte[] payload = new byte[20_000];
        new Random(42).NextBytes(payload);
        byte[] zipBytes = BuildSingleEntryZip("data.bin", payload, CompressionLevel.NoCompression);

        // Exact limit succeeds.
        using (var nonSeek = new NonSeekableReadStream(new MemoryStream(zipBytes)))
        using (var reader = XmlZipPackageReader.Open(nonSeek, new XmlZipPackageLimits { MaxTotalBytes = zipBytes.Length }))
        {
            Assert.Equal(payload, reader.ReadEntryBytes("data.bin"));
        }

        // One byte over limit fails closed.
        using (var nonSeek = new NonSeekableReadStream(new MemoryStream(zipBytes)))
        {
            var ex = Assert.Throws<XmlZipPackageException>(() =>
                XmlZipPackageReader.Open(nonSeek, new XmlZipPackageLimits { MaxTotalBytes = zipBytes.Length - 1 }));
            Assert.Equal(XmlZipPackageFailureKind.MaxTotalBytesExceeded, ex.FailureKind);
        }

        // Corrupt non-seekable archive fails closed and disposes its pooled buffer cleanly.
        using (var corrupt = new NonSeekableReadStream(new MemoryStream("not-a-zip-archive-payload"u8.ToArray())))
        {
            var ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(corrupt));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }
    }

    [Fact]
    public void OpcPackageReader_ResolveInternalTarget_HandlesNormalizationDeepAndLongPaths()
    {
        var limits = XmlZipPackageLimits.Default.CloneValidated();
        Assert.Equal("xl/sharedStrings.xml", OpcPackageReader.ResolveInternalTarget("xl/worksheets/sheet1.xml", "../sharedStrings.xml", "xl/worksheets/_rels/sheet1.xml.rels", limits));
        Assert.Equal("xl/worksheets/sheet2.xml", OpcPackageReader.ResolveInternalTarget("xl/worksheets/sheet1.xml", "./sheet2.xml#A1", "r.rels", limits));
        Assert.Equal("a/b/c.xml", OpcPackageReader.ResolveInternalTarget(null, "/a//b/./x/../c.xml", "_rels/.rels", limits));

        // Escaping root fails.
        Assert.Throws<XmlZipPackageException>(() =>
            OpcPackageReader.ResolveInternalTarget("xl/sheet1.xml", "../../escape.xml", "r.rels", limits));

        // Deep path (>32 segments triggers segmentStarts growth).
        string deepTarget = string.Join('/', Enumerable.Range(0, 40).Select(i => $"d{i}")) + "/leaf.xml";
        Assert.Equal(deepTarget, OpcPackageReader.ResolveInternalTarget(null, deepTarget, "_rels/.rels", limits));

        // Long path (>256 chars triggers ArrayPool<char> rent).
        string longTarget = string.Join('/', Enumerable.Range(0, 20).Select(i => $"segment_{i:D2}_abcdefgh")) + "/file.xml";
        Assert.True(longTarget.Length > 256);
        Assert.Equal(longTarget, OpcPackageReader.ResolveInternalTarget(null, longTarget, "_rels/.rels", limits));
    }

    [Fact]
    public void PartWriter_ZeroAllocUtf8AndScalarOverloads_RoundTripCleanly()
    {
        using var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("part.xml");
            xml.XmlDeclaration();
            xml.StartElementUtf8("root"u8);
            xml.AttributeUtf8("a"u8, "val&1"u8);
            xml.AttributeUtf8("b", "val2"u8);

            xml.StartElementUtf8("i"u8); xml.TextValue(-42); xml.EndElement();
            xml.StartElementUtf8("l"u8); xml.TextValue(9_000_000_000L); xml.EndElement();
            xml.StartElementUtf8("bt"u8); xml.TextValue(true); xml.EndElement();
            xml.StartElementUtf8("bf"u8); xml.TextValue(false); xml.EndElement();
            xml.StartElementUtf8("d"u8); xml.TextValue(3.25); xml.EndElement();
            xml.StartElementUtf8("dn"u8); xml.TextValue(-0.0); xml.EndElement();
            xml.StartElementUtf8("di"u8); xml.TextValue(double.PositiveInfinity); xml.EndElement();
            xml.StartElementUtf8("m"u8); xml.TextValue(123.45m); xml.EndElement();
            xml.StartElementUtf8("t"u8); xml.TextUtf8("hello <world>"u8); xml.EndElement();

            xml.EndElement();
            xml.Complete();
            Assert.True(xml.BytesWritten > 0);
        }

        ms.Position = 0;
        using var reader = XmlZipPackageReader.Open(ms);
        string text = Encoding.UTF8.GetString(reader.ReadEntryBytes("part.xml"));
        Assert.Contains("a=\"val&amp;1\"", text, StringComparison.Ordinal);
        Assert.Contains("b=\"val2\"", text, StringComparison.Ordinal);
        Assert.Contains("<i>-42</i>", text, StringComparison.Ordinal);
        Assert.Contains("<l>9000000000</l>", text, StringComparison.Ordinal);
        Assert.Contains("<bt>true</bt>", text, StringComparison.Ordinal);
        Assert.Contains("<bf>false</bf>", text, StringComparison.Ordinal);
        Assert.Contains("<d>3.25</d>", text, StringComparison.Ordinal);
        Assert.Contains("<dn>-0</dn>", text, StringComparison.Ordinal);
        Assert.Contains("<di>INF</di>", text, StringComparison.Ordinal);
        Assert.Contains("<m>123.45</m>", text, StringComparison.Ordinal);
        Assert.Contains("<t>hello &lt;world&gt;</t>", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PartWriter_SyncAsyncMixing_IsRejected_AndLazyUnderlyingWriterWorks()
    {
        using var ms1 = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms1, leaveOpen: true))
        {
            using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("sync.xml");
            xml.StartElementUtf8("root"u8);
            Assert.Throws<InvalidOperationException>(() => _ = xml.UnderlyingWriter);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await xml.EndElementAsync());
            xml.EndElement();
        }

        using var ms2 = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms2, leaveOpen: true))
        {
            await using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("async.xml");
            Assert.NotNull(xml.UnderlyingWriter);
            await xml.StartElementAsync("root");
            Assert.Throws<InvalidOperationException>(() => xml.StartElement("child"));
            await xml.EndElementAsync();
            await xml.CompleteAsync();
        }
    }

    private static byte[] BuildSingleEntryZip(string name, byte[] content, CompressionLevel level = CompressionLevel.Fastest)
    {
        using var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(name, content, level);
        }
        return ms.ToArray();
    }

    private sealed class NonSeekableReadStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
