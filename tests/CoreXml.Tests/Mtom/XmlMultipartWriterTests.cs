using System.Security.Cryptography;
using System.Text;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests.Mtom;

[TestFixture]
public sealed class XmlMultipartWriterTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task RoundTrip_MultipleTransferEncodingsAndCustomHeaders_WithXmlMultipartReader(bool asyncMode)
    {
        byte[] soapRoot = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/></s:Envelope>"u8.ToArray();
        byte[] binPayload = RandomNumberGenerator.GetBytes(2048);
        byte[] asciiPayload = "Hello 7-bit world!"u8.ToArray();
        byte[] b64Payload = RandomNumberGenerator.GetBytes(13_000); // spans multiple 12 KiB Base64 chunks with non-multiple-of-3 tail

        var customHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "text/evil-override",
            ["Content-Transfer-Encoding"] = "quoted-printable",
            ["Content-ID"] = "<spoofed@evil>",
            ["Content-Description"] = "Clinical Document",
            ["X-Audit-Tag"] = "v1",
        };

        using var wire = new MemoryStream();
        string boundary;
        await using (var writer = new XmlMultipartWriter(wire, leaveOpen: true))
        {
            boundary = writer.Boundary;
            XmlMultipartContentType.IsValidBoundary(boundary).ShouldBeTrue();
            writer.PartCount.ShouldBe(0);
            writer.IsCompleted.ShouldBeFalse();

            if (asyncMode)
            {
                await writer.WritePartAsync(soapRoot, "application/soap+xml; charset=utf-8", "root@test", XmlMultipartTransferEncoding.EightBit);
                await writer.WritePartAsync(binPayload, "application/octet-stream", "<bin@test>", XmlMultipartTransferEncoding.Binary, customHeaders);
                await writer.WritePartAsync(asciiPayload, "text/plain", "txt@test", XmlMultipartTransferEncoding.SevenBit);
                using var b64Stream = new ChunkedReadStream(b64Payload, maxChunkSize: 7);
                long read = await writer.WritePartAsync(b64Stream, "application/pdf", "pdf@test", XmlMultipartTransferEncoding.Base64);
                read.ShouldBe(b64Payload.Length);
                await writer.CompleteAsync();
            }
            else
            {
                writer.WritePart(soapRoot, "application/soap+xml; charset=utf-8", "root@test", XmlMultipartTransferEncoding.EightBit);
                writer.WritePart(binPayload, "application/octet-stream", "<bin@test>", XmlMultipartTransferEncoding.Binary, customHeaders);
                writer.WritePart(asciiPayload, "text/plain", "txt@test", XmlMultipartTransferEncoding.SevenBit);
                using var b64Stream = new ChunkedReadStream(b64Payload, maxChunkSize: 7);
                long read = writer.WritePart(b64Stream, "application/pdf", "pdf@test", XmlMultipartTransferEncoding.Base64);
                read.ShouldBe(b64Payload.Length);
                writer.Complete();
            }

            writer.PartCount.ShouldBe(4);
            writer.IsCompleted.ShouldBeTrue();
        }

        wire.Position = 0;
        using var reader = new XmlMultipartReader(wire, boundary, leaveOpen: true);

        XmlMultipartSection? s0 = reader.ReadNextSection();
        s0.ShouldNotBeNull();
        s0!.ContentId.ShouldBe("<root@test>");
        s0.ContentTransferEncoding.ShouldBe("8bit");
        s0.ContentType.ShouldBe("application/soap+xml; charset=utf-8");
        ReadAll(s0.Body).ShouldBe(soapRoot);

        XmlMultipartSection? s1 = reader.ReadNextSection();
        s1.ShouldNotBeNull();
        s1!.ContentId.ShouldBe("<bin@test>");
        s1.ContentTransferEncoding.ShouldBe("binary");
        s1.ContentType.ShouldBe("application/octet-stream");
        s1.Headers["Content-Description"].ShouldBe("Clinical Document");
        s1.Headers["X-Audit-Tag"].ShouldBe("v1");
        ReadAll(s1.Body).ShouldBe(binPayload);

        XmlMultipartSection? s2 = reader.ReadNextSection();
        s2.ShouldNotBeNull();
        s2!.ContentId.ShouldBe("<txt@test>");
        s2.ContentTransferEncoding.ShouldBe("7bit");
        ReadAll(s2.Body).ShouldBe(asciiPayload);

        XmlMultipartSection? s3 = reader.ReadNextSection();
        s3.ShouldNotBeNull();
        s3!.ContentId.ShouldBe("<pdf@test>");
        s3.ContentTransferEncoding.ShouldBe("base64");
        byte[] decoded = Convert.FromBase64String(Encoding.ASCII.GetString(ReadAll(s3.Body)));
        decoded.ShouldBe(b64Payload);

        reader.ReadNextSection().ShouldBeNull();
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(12287)]
    [TestCase(12288)]
    [TestCase(12289)]
    [TestCase(25000)]
    public async Task StreamingBase64_AcrossNonMultipleOf3ChunkBoundaries_MatchesConvertToBase64(int length)
    {
        byte[] payload = RandomNumberGenerator.GetBytes(length);
        using var wire = new MemoryStream();
        using (var writer = new XmlMultipartWriter(wire, boundary: "b64-chunk-test", leaveOpen: true))
        {
            using var chunked = new ChunkedReadStream(payload, maxChunkSize: 11);
            long written = await writer.WritePartAsync(chunked, "application/octet-stream", "p1@test", XmlMultipartTransferEncoding.Base64);
            written.ShouldBe(length);
            await writer.CompleteAsync();
        }

        wire.Position = 0;
        using var reader = new XmlMultipartReader(wire, "b64-chunk-test", leaveOpen: true);
        XmlMultipartSection? sec = await reader.ReadNextSectionAsync();
        sec.ShouldNotBeNull();
        string b64Text = Encoding.ASCII.GetString(ReadAll(sec!.Body));
        b64Text.ShouldBe(Convert.ToBase64String(payload));
        Convert.FromBase64String(b64Text).ShouldBe(payload);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OpenPartStream_EnforcesActiveStreamGuardAndMaxBytes(bool asyncMode)
    {
        using var wire = new MemoryStream();
        await using var writer = new XmlMultipartWriter(wire, boundary: "open-stream-bnd", leaveOpen: true);

        Stream partStream = asyncMode
            ? await writer.OpenPartStreamAsync("application/xml", "root@test", XmlMultipartTransferEncoding.EightBit, maxBytes: 10)
            : writer.OpenPartStream("application/xml", "root@test", XmlMultipartTransferEncoding.EightBit, maxBytes: 10);

        // Active part stream guard must block WritePart*, OpenPartStream*, and Complete*.
        Should.Throw<InvalidOperationException>(() => writer.WritePart([1], "application/octet-stream"));
        await Should.ThrowAsync<InvalidOperationException>(async () => await writer.WritePartAsync(new byte[1], "application/octet-stream"));
        Should.Throw<InvalidOperationException>(() => writer.OpenPartStream("application/octet-stream"));
        Should.Throw<InvalidOperationException>(() => writer.Complete());
        await Should.ThrowAsync<InvalidOperationException>(async () => await writer.CompleteAsync());

        // Enforce maxBytes on opened stream.
        partStream.Write("<ok/>"u8); // 5 bytes
        XmlProcessingException maxEx = Should.Throw<XmlProcessingException>(() => partStream.Write("123456"u8));
        maxEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        if (asyncMode)
            await partStream.DisposeAsync();
        else
            partStream.Dispose();

        // After disposing partStream, another part and Complete succeed.
        writer.WritePart("tail"u8, "text/plain", "tail@test");
        writer.Complete();
        writer.PartCount.ShouldBe(2);
    }

    [Test]
    public void WritePart_StreamMaxBytesExceeded_ThrowsMaxSizeExceeded()
    {
        using var wire = new MemoryStream();
        using var writer = new XmlMultipartWriter(wire, boundary: "max-stream-bnd", leaveOpen: true);
        using var src = new MemoryStream(new byte[64]);

        XmlProcessingException ex = Should.Throw<XmlProcessingException>(() =>
            writer.WritePart(src, "application/octet-stream", "big@test", XmlMultipartTransferEncoding.Binary, maxBytes: 32));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }

    [Test]
    public void HeaderInjectionAndInvalidBoundary_RejectedBeforeWriting()
    {
        using var wire = new MemoryStream();
        Should.Throw<ArgumentException>(() => new XmlMultipartWriter(wire, boundary: "bad\r\nboundary"));
        Should.Throw<ArgumentException>(() => new XmlMultipartWriter(wire, boundary: new string('a', 71)));

        using var writer = new XmlMultipartWriter(wire, boundary: "safe-bnd", leaveOpen: true);
        Should.Throw<ArgumentException>(() => writer.WritePart([1], "text/plain\r\nX-Injected: 1"));
        Should.Throw<ArgumentException>(() => writer.WritePart([1], "text/plain\0bad"));
        Should.Throw<XmlProcessingException>(() => writer.WritePart([1], "text/plain", contentId: "bad\r\ncid"));

        var badKey = new Dictionary<string, string>(StringComparer.Ordinal) { ["Bad:Key"] = "val" };
        Should.Throw<ArgumentException>(() => writer.WritePart([1], "text/plain", additionalHeaders: badKey));

        var badVal = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Test"] = "val\nEvil: 1" };
        Should.Throw<ArgumentException>(() => writer.WritePart([1], "text/plain", additionalHeaders: badVal));

        wire.Length.ShouldBe(0);
        writer.PartCount.ShouldBe(0);
    }

    [Test]
    public void ContainsBoundaryDelimiter_And_EmptyPackageComplete_WorkAsContracted()
    {
        using var wire = new MemoryStream();
        using (var writer = new XmlMultipartWriter(wire, boundary: "empty-pkg-bnd", leaveOpen: true))
        {
            writer.ContainsBoundaryDelimiter("prefix--empty-pkg-bnd--suffix"u8).ShouldBeTrue();
            writer.ContainsBoundaryDelimiter("safe payload without delimiter"u8).ShouldBeFalse();
            writer.Complete();
        }

        Encoding.ASCII.GetString(wire.ToArray()).ShouldBe("--empty-pkg-bnd--\r\n");
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunkSize) : Stream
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
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int n = Math.Min(Math.Min(rem, count), maxChunkSize);
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset));
            _pos += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunkSize);
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
