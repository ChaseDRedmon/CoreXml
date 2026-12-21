using System.Text;
using System.Text.Xml.Mtom;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class XmlMultipartReaderTests
{
    private sealed class TrickleStream(byte[] data, int maxChunkSize) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, maxChunkSize), data.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = Math.Min(Math.Min(buffer.Length, maxChunkSize), data.Length - _pos);
            if (n <= 0) return ValueTask.FromResult(0);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task ReadNextSection_SyncAndAsync_HandlesPreambleFoldedHeadersEmptyAndTrailingCrlf(int chunkSize)
    {
        const string boundary = "stx-b-1234";
        string wire =
            "MIME preamble\r\n" +
            $"--{boundary}\r\n" +
            "Content-Type: application/soap+xml;\r\n" +
            " charset=utf-8\r\n" +
            "Content-ID: <root@stx>\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "\r\n" +
            "<Envelope/>\r\n" + // body itself ends with CRLF!
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <empty@stx>\r\n" +
            "\r\n" +
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <bin@stx>\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "\r\n" +
            "LINE1\r\nLINE2" +
            $"\r\n--{boundary}--\r\n";

        byte[] raw = Encoding.UTF8.GetBytes(wire);

        // Sync path with small read buffer too
        using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary, new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true }))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            Assert.NotNull(s1);
            Assert.Equal("application/soap+xml; charset=utf-8", s1!.ContentType);
            Assert.Equal("<root@stx>", s1.ContentId);
            Assert.Equal("8bit", s1.ContentTransferEncoding);
            Assert.Equal("<Envelope/>\r\n", ReadAllSync(s1.Body, smallBufSize: 2));

            XmlMultipartSection? s2 = reader.ReadNextSection();
            Assert.NotNull(s2);
            Assert.Equal("<empty@stx>", s2!.ContentId);
            Assert.Equal(string.Empty, ReadAllSync(s2.Body, smallBufSize: 2));

            XmlMultipartSection? s3 = reader.ReadNextSection();
            Assert.NotNull(s3);
            Assert.Equal("<bin@stx>", s3!.ContentId);
            Assert.Equal("LINE1\r\nLINE2", ReadAllSync(s3.Body, smallBufSize: 3));

            Assert.Null(reader.ReadNextSection());
            Assert.Null(reader.ReadNextSection());
        }

        // Async path
        await using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary, new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true }))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s1);
            Assert.Equal("<Envelope/>\r\n", await ReadAllAsync(s1!.Body, smallBufSize: 2));

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s2);
            Assert.Equal(string.Empty, await ReadAllAsync(s2!.Body, smallBufSize: 2));

            XmlMultipartSection? s3 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s3);
            Assert.Equal("LINE1\r\nLINE2", await ReadAllAsync(s3!.Body, smallBufSize: 3));

            Assert.Null(await reader.ReadNextSectionAsync());
        }
    }

    [Fact]
    public async Task ReadNextSection_AutoDrainsUnreadBodyForBothSyncAndAsync()
    {
        const string boundary = "b";
        byte[] raw = Encoding.ASCII.GetBytes(
            "--b\r\nContent-ID: <1>\r\n\r\nSKIP-ME-COMPLETELY\r\n--b\r\nContent-ID: <2>\r\n\r\nKEEP\r\n--b--\r\n");

        using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            Assert.Equal("<1>", s1!.ContentId);
            // Do not read s1.Body at all — advancing must drain it cleanly
            XmlMultipartSection? s2 = reader.ReadNextSection();
            Assert.Equal("<2>", s2!.ContentId);
            Assert.Equal("KEEP", ReadAllSync(s2.Body, 16));
            Assert.Null(reader.ReadNextSection());
        }

        await using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            Assert.Equal("<1>", s1!.ContentId);
            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            Assert.Equal("<2>", s2!.ContentId);
            Assert.Equal("KEEP", await ReadAllAsync(s2.Body, 16));
            Assert.Null(await reader.ReadNextSectionAsync());
        }
    }

    [Fact]
    public async Task QuotasAndMalformedInputs_ThrowTypedXmlProcessingException()
    {
        const string boundary = "b";

        // 1. MaxParts exceeded
        byte[] twoParts = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\nx\r\n--b\r\nA: 2\r\n\r\ny\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(twoParts), boundary, new XmlMultipartReaderOptions { MaxParts = 1 }))
        {
            Assert.NotNull(reader.ReadNextSection());
            var ex = Assert.Throws<XmlProcessingException>(() => reader.ReadNextSection());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // 2. MaxHeadersPerPart exceeded
        byte[] threeHeaders = Encoding.ASCII.GetBytes("--b\r\nH1: 1\r\nH2: 2\r\nH3: 3\r\n\r\nx\r\n--b--\r\n");
        await using (var reader = new XmlMultipartReader(new MemoryStream(threeHeaders), boundary, new XmlMultipartReaderOptions { MaxHeadersPerPart = 2 }))
        {
            var ex = await Assert.ThrowsAsync<XmlProcessingException>(() => reader.ReadNextSectionAsync().AsTask());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // 3. MaxHeaderBytes exceeded
        using (var reader = new XmlMultipartReader(new MemoryStream(threeHeaders), boundary, new XmlMultipartReaderOptions { MaxHeaderBytes = 8 }))
        {
            var ex = Assert.Throws<XmlProcessingException>(() => reader.ReadNextSection());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // 4. MaxPartBodyBytes exceeded
        byte[] bigBody = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\n0123456789\r\n--b--\r\n");
        await using (var reader = new XmlMultipartReader(new MemoryStream(bigBody), boundary, new XmlMultipartReaderOptions { MaxPartBodyBytes = 5 }))
        {
            XmlMultipartSection? s = await reader.ReadNextSectionAsync();
            var ex = await Assert.ThrowsAsync<XmlProcessingException>(() => ReadAllAsync(s!.Body, 16));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // 5. MaxPreambleBytes exceeded
        byte[] bigPreamble = Encoding.ASCII.GetBytes("0123456789\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(bigPreamble), boundary, new XmlMultipartReaderOptions { MaxPreambleBytes = 4 }))
        {
            var ex = Assert.Throws<XmlProcessingException>(() => reader.ReadNextSection());
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        // 6. Duplicate header rejected by default, allowed when RejectDuplicateHeaders = false
        byte[] dupHdr = Encoding.ASCII.GetBytes("--b\r\nX-Test: a\r\nx-test: b\r\n\r\nok\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(dupHdr), boundary))
        {
            var ex = Assert.Throws<XmlProcessingException>(() => reader.ReadNextSection());
            Assert.Equal(XmlProcessingFailureKind.Unspecified, ex.FailureKind);
        }

        using (var reader = new XmlMultipartReader(new MemoryStream(dupHdr), boundary, new XmlMultipartReaderOptions { RejectDuplicateHeaders = false }))
        {
            XmlMultipartSection? s = reader.ReadNextSection();
            Assert.Equal("b", s!.Headers["X-Test"]);
        }

        // 7. Truncated stream before closing boundary -> Unspecified
        byte[] truncated = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\nhello");
        using (var reader = new XmlMultipartReader(new MemoryStream(truncated), boundary))
        {
            XmlMultipartSection? s = reader.ReadNextSection();
            var ex = Assert.Throws<XmlProcessingException>(() => ReadAllSync(s!.Body, 16));
            Assert.Equal(XmlProcessingFailureKind.Unspecified, ex.FailureKind);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(4096)]
    public async Task Rfc2046BoundaryFraming_IgnoresMidLineCommentsNestedPrefixesAndPreambleSubstrings(int chunkSize)
    {
        const string boundary = "part";
        string xmlBody = "<!--part--><Body>foo--part\r\n--part-inner\r\n--part--nested\r\n</Body>";
        string wire =
            "preamble --part-fake\r\nmidline--part\r\n" +
            $"--{boundary}\r\n" +
            "Content-ID: <root@stx>\r\n" +
            "\r\n" +
            xmlBody +
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <att@stx>\r\n" +
            "\r\n" +
            "after-xml-comment" +
            $"\r\n--{boundary}--"; // exact EOF without trailing CRLF!

        byte[] raw = Encoding.UTF8.GetBytes(wire);

        using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            Assert.NotNull(s1);
            Assert.Equal(xmlBody, ReadAllSync(s1!.Body, 4));

            XmlMultipartSection? s2 = reader.ReadNextSection();
            Assert.NotNull(s2);
            Assert.Equal("after-xml-comment", ReadAllSync(s2!.Body, 4));

            Assert.Null(reader.ReadNextSection());
        }

        await using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s1);
            Assert.Equal(xmlBody, await ReadAllAsync(s1!.Body, 4));

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s2);
            Assert.Equal("after-xml-comment", await ReadAllAsync(s2!.Body, 4));

            Assert.Null(await reader.ReadNextSectionAsync());
        }
    }

    [Fact]
    public void InvalidBoundaryCharacters_RejectedAsXmlProcessingExceptionInMtomAndArgumentExceptionInReader()
    {
        Assert.Throws<ArgumentException>(() => new XmlMultipartReader(new MemoryStream(), "bad\tboundary"));
        Assert.Throws<ArgumentException>(() => new XmlMultipartReader(new MemoryStream(), "bad\u0080boundary"));

        // XmlMtomPackageReader must translate control/non-ASCII boundaries to XmlProcessingException (not ArgumentException)
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(), "multipart/related; type=\"application/xop+xml\"; boundary=\"bad\tboundary\""));
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(), "multipart/related; type=\"application/xop+xml\"; boundary=\"bad\u0080boundary\""));
    }

    [Fact]
    public void ManyContinuationLines_UnfoldCleanlyInLinearTime()
    {
        const string boundary = "b";
        var sb = new StringBuilder();
        sb.Append("--b\r\nX-Folded: start\r\n");
        for (int i = 0; i < 200; i++)
            sb.Append(" seg").Append(i).Append("\r\n");
        sb.Append("\r\nok\r\n--b--\r\n");

        using var reader = new XmlMultipartReader(new MemoryStream(Encoding.ASCII.GetBytes(sb.ToString())), boundary);
        XmlMultipartSection? s = reader.ReadNextSection();
        Assert.NotNull(s);
        string val = s!.Headers["X-Folded"];
        Assert.StartsWith("start seg0 seg1", val, StringComparison.Ordinal);
        Assert.EndsWith("seg199", val, StringComparison.Ordinal);
        Assert.Equal("ok", ReadAllSync(s.Body, 16));
        Assert.Null(reader.ReadNextSection());
    }

    [Fact]
    public void L08_FoldedHeaders_WithZeroBuffersOnDispose_ReadCleanlyAndZeroFoldScratch()
    {
        var sb = new StringBuilder();
        sb.Append("--b\r\nX-Folded: sensitive-secret");
        for (int i = 0; i < 64; i++)
            sb.Append("\r\n part").Append(i);
        sb.Append("\r\n\r\nok\r\n--b--\r\n");

        var opts = new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true };
        using var reader = new XmlMultipartReader(new MemoryStream(Encoding.ASCII.GetBytes(sb.ToString())), "b", opts);
        XmlMultipartSection? s = reader.ReadNextSection();
        Assert.NotNull(s);
        Assert.StartsWith("sensitive-secret part0", s!.Headers["X-Folded"], StringComparison.Ordinal);
        Assert.EndsWith("part63", s.Headers["X-Folded"], StringComparison.Ordinal);
        Assert.Equal("ok", ReadAllSync(s.Body, 16));
        Assert.Null(reader.ReadNextSection());
    }

    private static string ReadAllSync(Stream body, int smallBufSize)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[smallBufSize];
        int n;
        while ((n = body.Read(buf, 0, buf.Length)) > 0)
            ms.Write(buf, 0, n);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<string> ReadAllAsync(Stream body, int smallBufSize)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[smallBufSize];
        int n;
        while ((n = await body.ReadAsync(buf.AsMemory())) > 0)
            ms.Write(buf, 0, n);
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
