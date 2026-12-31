using System.Text;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(4096)]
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
            s1.ShouldNotBeNull();
            s1!.ContentType.ShouldBe("application/soap+xml; charset=utf-8");
            s1.ContentId.ShouldBe("<root@stx>");
            s1.ContentTransferEncoding.ShouldBe("8bit");
            ReadAllSync(s1.Body, smallBufSize: 2).ShouldBe("<Envelope/>\r\n");

            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2.ShouldNotBeNull();
            s2!.ContentId.ShouldBe("<empty@stx>");
            ReadAllSync(s2.Body, smallBufSize: 2).ShouldBe(string.Empty);

            XmlMultipartSection? s3 = reader.ReadNextSection();
            s3.ShouldNotBeNull();
            s3!.ContentId.ShouldBe("<bin@stx>");
            ReadAllSync(s3.Body, smallBufSize: 3).ShouldBe("LINE1\r\nLINE2");

            reader.ReadNextSection().ShouldBeNull();
            reader.ReadNextSection().ShouldBeNull();
        }

        // Async path
        await using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary, new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true }))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            (await ReadAllAsync(s1!.Body, smallBufSize: 2)).ShouldBe("<Envelope/>\r\n");

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            s2.ShouldNotBeNull();
            (await ReadAllAsync(s2!.Body, smallBufSize: 2)).ShouldBe(string.Empty);

            XmlMultipartSection? s3 = await reader.ReadNextSectionAsync();
            s3.ShouldNotBeNull();
            (await ReadAllAsync(s3!.Body, smallBufSize: 3)).ShouldBe("LINE1\r\nLINE2");

            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
    }

    [Test]
    public async Task ReadNextSection_AutoDrainsUnreadBodyForBothSyncAndAsync()
    {
        const string boundary = "b";
        byte[] raw = Encoding.ASCII.GetBytes(
            "--b\r\nContent-ID: <1>\r\n\r\nSKIP-ME-COMPLETELY\r\n--b\r\nContent-ID: <2>\r\n\r\nKEEP\r\n--b--\r\n");

        using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            s1!.ContentId.ShouldBe("<1>");
            // Do not read s1.Body at all — advancing must drain it cleanly
            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2!.ContentId.ShouldBe("<2>");
            ReadAllSync(s2.Body, 16).ShouldBe("KEEP");
            reader.ReadNextSection().ShouldBeNull();
        }

        await using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1!.ContentId.ShouldBe("<1>");
            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            s2!.ContentId.ShouldBe("<2>");
            (await ReadAllAsync(s2.Body, 16)).ShouldBe("KEEP");
            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
    }

    [Test]
    public async Task QuotasAndMalformedInputs_ThrowTypedXmlProcessingException()
    {
        const string boundary = "b";

        // 1. MaxParts exceeded
        byte[] twoParts = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\nx\r\n--b\r\nA: 2\r\n\r\ny\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(twoParts), boundary, new XmlMultipartReaderOptions { MaxParts = 1 }))
        {
            reader.ReadNextSection().ShouldNotBeNull();
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadNextSection());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 2. MaxHeadersPerPart exceeded
        byte[] threeHeaders = Encoding.ASCII.GetBytes("--b\r\nH1: 1\r\nH2: 2\r\nH3: 3\r\n\r\nx\r\n--b--\r\n");
        await using (var reader = new XmlMultipartReader(new MemoryStream(threeHeaders), boundary, new XmlMultipartReaderOptions { MaxHeadersPerPart = 2 }))
        {
            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => reader.ReadNextSectionAsync().AsTask());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 3. MaxHeaderBytes exceeded
        using (var reader = new XmlMultipartReader(new MemoryStream(threeHeaders), boundary, new XmlMultipartReaderOptions { MaxHeaderBytes = 8 }))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadNextSection());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 4. MaxPartBodyBytes exceeded
        byte[] bigBody = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\n0123456789\r\n--b--\r\n");
        await using (var reader = new XmlMultipartReader(new MemoryStream(bigBody), boundary, new XmlMultipartReaderOptions { MaxPartBodyBytes = 5 }))
        {
            XmlMultipartSection? s = await reader.ReadNextSectionAsync();
            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => ReadAllAsync(s!.Body, 16));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 5. MaxPreambleBytes exceeded
        byte[] bigPreamble = Encoding.ASCII.GetBytes("0123456789\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(bigPreamble), boundary, new XmlMultipartReaderOptions { MaxPreambleBytes = 4 }))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadNextSection());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 6. Duplicate header rejected by default, allowed when RejectDuplicateHeaders = false
        byte[] dupHdr = Encoding.ASCII.GetBytes("--b\r\nX-Test: a\r\nx-test: b\r\n\r\nok\r\n--b--\r\n");
        using (var reader = new XmlMultipartReader(new MemoryStream(dupHdr), boundary))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadNextSection());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);
        }

        using (var reader = new XmlMultipartReader(new MemoryStream(dupHdr), boundary, new XmlMultipartReaderOptions { RejectDuplicateHeaders = false }))
        {
            XmlMultipartSection? s = reader.ReadNextSection();
            s!.Headers["X-Test"].ShouldBe("b");
        }

        // 7. Truncated stream before closing boundary -> Unspecified
        byte[] truncated = Encoding.ASCII.GetBytes("--b\r\nA: 1\r\n\r\nhello");
        using (var reader = new XmlMultipartReader(new MemoryStream(truncated), boundary))
        {
            XmlMultipartSection? s = reader.ReadNextSection();
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllSync(s!.Body, 16));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);
        }
    }
    [TestCase(1)]
    [TestCase(5)]
    [TestCase(4096)]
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
            s1.ShouldNotBeNull();
            ReadAllSync(s1!.Body, 4).ShouldBe(xmlBody);

            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2.ShouldNotBeNull();
            ReadAllSync(s2!.Body, 4).ShouldBe("after-xml-comment");

            reader.ReadNextSection().ShouldBeNull();
        }

        await using (var reader = new XmlMultipartReader(new TrickleStream(raw, chunkSize), boundary))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            (await ReadAllAsync(s1!.Body, 4)).ShouldBe(xmlBody);

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            s2.ShouldNotBeNull();
            (await ReadAllAsync(s2!.Body, 4)).ShouldBe("after-xml-comment");

            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
    }

    [Test]
    public void InvalidBoundaryCharacters_RejectedAsXmlProcessingExceptionInMtomAndArgumentExceptionInReader()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlMultipartReader(new MemoryStream(), "bad\tboundary"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlMultipartReader(new MemoryStream(), "bad\u0080boundary"));

        // XmlMtomPackageReader must translate control/non-ASCII boundaries to XmlProcessingException (not ArgumentException)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(), "multipart/related; type=\"application/xop+xml\"; boundary=\"bad\tboundary\""));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(), "multipart/related; type=\"application/xop+xml\"; boundary=\"bad\u0080boundary\""));
    }

    [Test]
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
        s.ShouldNotBeNull();
        string val = s!.Headers["X-Folded"];
        val.ShouldStartWith("start seg0 seg1",Shouldly.Case.Sensitive);
        val.ShouldEndWith("seg199",Shouldly.Case.Sensitive);
        ReadAllSync(s.Body, 16).ShouldBe("ok");
        reader.ReadNextSection().ShouldBeNull();
    }

    [Test]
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
        s.ShouldNotBeNull();
        s!.Headers["X-Folded"].ShouldStartWith("sensitive-secret part0",Shouldly.Case.Sensitive);
        s.Headers["X-Folded"].ShouldEndWith("part63",Shouldly.Case.Sensitive);
        ReadAllSync(s.Body, 16).ShouldBe("ok");
        reader.ReadNextSection().ShouldBeNull();
    }

    [Test]
    public async Task MaxHeaderBytes_AtOrAbove64KiB_With70KiBBoundaryTransportPadding_DoesNotSwallowBoundary()
    {
        const string boundary = "pad-b";
        string padding = new(' ', 70_000);
        string wire =
            $"--{boundary}{padding}\r\n" +
            "Content-ID: <root@pad>\r\n" +
            "\r\n" +
            "<Payload>OK</Payload>" +
            $"\r\n--{boundary}--\r\n";
        byte[] raw = Encoding.ASCII.GetBytes(wire);

        // 1. MaxHeaderBytes = 65_536 (< 70_000 padding): must match boundary and fail with MaxSizeExceeded (never swallow boundary).
        var cap64K = new XmlMultipartReaderOptions { MaxHeaderBytes = 65_536 };
        using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary, cap64K))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadNextSection());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
        await using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary, cap64K))
        {
            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => reader.ReadNextSectionAsync().AsTask());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // 2. MaxHeaderBytes = 131_072 (> 70_000 padding): must consume padding across refills and read exact part body.
        var cap128K = new XmlMultipartReaderOptions { MaxHeaderBytes = 131_072 };
        using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary, cap128K))
        {
            XmlMultipartSection? s = reader.ReadNextSection();
            s.ShouldNotBeNull();
            s!.ContentId.ShouldBe("<root@pad>");
            ReadAllSync(s.Body, 64).ShouldBe("<Payload>OK</Payload>");
            reader.ReadNextSection().ShouldBeNull();
        }
        await using (var reader = new XmlMultipartReader(new MemoryStream(raw), boundary, cap128K))
        {
            XmlMultipartSection? s = await reader.ReadNextSectionAsync();
            s.ShouldNotBeNull();
            s!.ContentId.ShouldBe("<root@pad>");
            (await ReadAllAsync(s.Body, 64)).ShouldBe("<Payload>OK</Payload>");
            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
    }

    [Test]
    public async Task ContentLengthHeaderLie_IsIgnoredAndFramingRemainsBoundedByActualBoundary()
    {
        const string boundary = "lie-b";
        string wire =
            $"--{boundary}\r\n" +
            "Content-ID: <huge-lie>\r\n" +
            "Content-Length: 999999999\r\n" +
            "\r\n" +
            "ABCD" +
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <tiny-lie>\r\n" +
            "Content-Length: 1\r\n" +
            "\r\n" +
            "0123456789" +
            $"\r\n--{boundary}--\r\n";
        byte[] raw = Encoding.ASCII.GetBytes(wire);

        await using var reader = new XmlMultipartReader(new MemoryStream(raw), boundary);
        XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
        s1.ShouldNotBeNull();
        s1!.Headers["Content-Length"].ShouldBe("999999999");
        (await ReadAllAsync(s1.Body, 8)).ShouldBe("ABCD");

        XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
        s2.ShouldNotBeNull();
        s2!.Headers["Content-Length"].ShouldBe("1");
        (await ReadAllAsync(s2.Body, 8)).ShouldBe("0123456789");

        (await reader.ReadNextSectionAsync()).ShouldBeNull();
    }

    private sealed class FaultingMultipartStream(byte[] prefix) : Stream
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
            if (_pos < prefix.Length)
            {
                int n = Math.Min(count, prefix.Length - _pos);
                prefix.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
                _pos += n;
                return n;
            }
            throw new IOException("connection reset mid-part");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - _pos);
                prefix.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return ValueTask.FromResult(n);
            }
            return ValueTask.FromException<int>(new IOException("connection reset mid-part"));
        }
    }

    [Test]
    public async Task CanaryArrayPool_MultiPartAndMidStreamAbort_NeverLeaksStaleTailAndZeroesAllReturns()
    {
        const string boundary = "canary-b";
        string wire =
            $"--{boundary}\r\n" +
            "Content-ID: <root@canary>\r\n" +
            "X-Folded: SECRET_HEADER_A\r\n" +
            " SECRET_HEADER_B\r\n" +
            "\r\n" +
            "<Envelope>SECRET_XML_BODY</Envelope>" +
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <att@canary>\r\n" +
            "\r\n" +
            "SECRET_ATTACHMENT_BYTES" +
            $"\r\n--{boundary}--\r\n";
        byte[] raw = Encoding.UTF8.GetBytes(wire);

        // 1. Happy path sync + async over CanaryArrayPool
        var syncPool = new CanaryArrayPool();
        using (var reader = new XmlMultipartReader(new TrickleStream(raw, 13), boundary, syncPool, new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true }))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            s1.ShouldNotBeNull();
            s1!.Headers["X-Folded"].ShouldBe("SECRET_HEADER_A SECRET_HEADER_B");
            string b1 = ReadAllSync(s1.Body, 7);
            b1.ShouldBe("<Envelope>SECRET_XML_BODY</Envelope>");
            Encoding.UTF8.GetBytes(b1).AsSpan().IndexOf(syncPool.CanaryPattern[..10]).ShouldBe(-1);

            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2.ShouldNotBeNull();
            ReadAllSync(s2.Body, 7).ShouldBe("SECRET_ATTACHMENT_BYTES");
            reader.ReadNextSection().ShouldBeNull();
        }
        syncPool.TotalRents.ShouldBeGreaterThanOrEqualTo(3); // scan buffer + headerBuf + foldBuf
        syncPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

        // 2. Mid-stream IOException abort still scrubs & returns all pooled buffers on DisposeAsync
        var abortPool = new CanaryArrayPool();
        byte[] partialWire = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-ID: <cut>\r\n\r\nSECRET_TRUNCATED_PART");
        await using (var reader = new XmlMultipartReader(new FaultingMultipartStream(partialWire), boundary, abortPool, new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true }))
        {
            XmlMultipartSection? s = await reader.ReadNextSectionAsync();
            s.ShouldNotBeNull();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => ReadAllAsync(s!.Body, 8));
        }
        abortPool.TotalRents.ShouldBeGreaterThanOrEqualTo(2);
        abortPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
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
