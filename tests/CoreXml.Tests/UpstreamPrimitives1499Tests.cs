using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class UpstreamPrimitives1499Tests
{
    [Test]
    public async Task XmlPooledBufferWriter_MaxBytesExceeded_TracksAllOverflowPathsAndClearsOnReset()
    {
        using var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 8);
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 1. Direct GetSpan overflow
        XmlProcessingException spanEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.GetSpan(9));
        spanEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        writer.MaxBytesExceeded.ShouldBeTrue();

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 2. AsWriteStream().Write overflow
        using (Stream writeStream = writer.AsWriteStream(leaveOpen: true))
        {
            writeStream.Write("1234"u8);
            writer.MaxBytesExceeded.ShouldBeFalse();

            XmlProcessingException writeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writeStream.Write("56789"u8));
            writeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
        }
        // Still readable after AsWriteStream(leaveOpen: true) is disposed
        writer.MaxBytesExceeded.ShouldBeTrue();

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 3. AsWriteStream().WriteByte overflow
        using (Stream writeStream = writer.AsWriteStream(leaveOpen: true))
        {
            for (int i = 0; i < 8; i++)
                writeStream.WriteByte((byte)'a');
            writer.MaxBytesExceeded.ShouldBeFalse();

            XmlProcessingException byteEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writeStream.WriteByte((byte)'b'));
            byteEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
        }

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 4. AsWriteStream().WriteAsync overflow
        using (Stream writeStream = writer.AsWriteStream(leaveOpen: true))
        {
            XmlProcessingException asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(
                async () => await writeStream.WriteAsync(new byte[9]));
            asyncEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
        }

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 5. TryReadFrom(Stream) seekable and non-seekable overflow
        using (var seekableOver = new MemoryStream(new byte[9]))
        {
            writer.TryReadFrom(seekableOver).ShouldBeFalse();
            writer.MaxBytesExceeded.ShouldBeTrue();
        }

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        using (var nonSeekableOver = new ChunkedReadStream(new byte[9], chunkSize: 3))
        {
            writer.TryReadFrom(nonSeekableOver).ShouldBeFalse();
            writer.MaxBytesExceeded.ShouldBeTrue();
        }

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 6. TryReadFromAsync(Stream) non-seekable overflow
        using (var nonSeekableOverAsync = new ChunkedReadStream(new byte[9], chunkSize: 4))
        {
            (await writer.TryReadFromAsync(nonSeekableOverAsync)).ShouldBeFalse();
            writer.MaxBytesExceeded.ShouldBeTrue();
        }

        writer.Reset();
        writer.MaxBytesExceeded.ShouldBeFalse();

        // 7. TryReadFromAsync(PipeReader) overflow
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[9]);
        await pipe.Writer.CompleteAsync();
        (await writer.TryReadFromAsync(pipe.Reader)).ShouldBeFalse();
        writer.MaxBytesExceeded.ShouldBeTrue();
        await pipe.Reader.CompleteAsync();

        // Still readable after Dispose()
        writer.Dispose();
        writer.MaxBytesExceeded.ShouldBeTrue();
    }

    [Test]
    public void Utf8XmlReader_UnescapeToString_CoversStackPooledXml10Xml11AndErrors()
    {
        Utf8XmlReader.UnescapeToString([], XmlTokenType.Text).ShouldBe(string.Empty);
        Utf8XmlReader.UnescapeToString("plain text"u8, XmlTokenType.Text).ShouldBe("plain text");
        Utf8XmlReader.UnescapeToString("a&lt;b&gt;&amp;&quot;&apos;&#65;&#x42;"u8, XmlTokenType.Text).ShouldBe("a<b>&\"'AB");

        // Attribute whitespace normalization vs Text line-ending normalization
        Utf8XmlReader.UnescapeToString("a\tb\r\nc\rd"u8, XmlTokenType.Attribute).ShouldBe("a b c d");
        Utf8XmlReader.UnescapeToString("a\tb\r\nc\rd"u8, XmlTokenType.Text).ShouldBe("a\tb\nc\nd");

        // Pooled path (> 512 bytes)
        string repeated = string.Concat(Enumerable.Repeat("&amp;hello&#x21;", 80));
        string expected = string.Concat(Enumerable.Repeat("&hello!", 80));
        Utf8XmlReader.UnescapeToString(Encoding.UTF8.GetBytes(repeated), XmlTokenType.Text).ShouldBe(expected);

        // XML 1.0 vs XML 1.1
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(
            () => Utf8XmlReader.UnescapeToString("&#x1;"u8, XmlTokenType.Text, XmlVersion.Xml10));
        Utf8XmlReader.UnescapeToString("&#x1;"u8, XmlTokenType.Text, XmlVersion.Xml11).ShouldBe("\u0001");
        byte[] xml11LineEnds = Encoding.UTF8.GetBytes("a\u0085b\u2028c");
        Utf8XmlReader.UnescapeToString(xml11LineEnds, XmlTokenType.Text, XmlVersion.Xml11).ShouldBe("a\nb\nc");

        // Argument validation
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(
            () => Utf8XmlReader.UnescapeToString("a"u8, XmlTokenType.StartElement));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(
            () => Utf8XmlReader.UnescapeToString("a"u8, XmlTokenType.Text, (XmlVersion)99));

        // Malformed entity and invalid UTF-8
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(
            () => Utf8XmlReader.UnescapeToString("&unknown;"u8, XmlTokenType.Text));
        ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(
            () => Utf8XmlReader.UnescapeToString([0xFF, 0xFE], XmlTokenType.Text));
    }

    [Test]
    public void XmlEncoding_TryExtractXmlDeclarationEncoding_Utf8_CoversValidAndInvalidForms()
    {
        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><r/>"u8, out ReadOnlySpan<byte> enc).ShouldBeTrue();
        enc.SequenceEqual("ISO-8859-1"u8).ShouldBeTrue();

        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml\tversion='1.0'\r\n encoding = 'windows-1252' standalone='yes'?>"u8, out enc).ShouldBeTrue();
        enc.SequenceEqual("windows-1252"u8).ShouldBeTrue();

        // Absent encoding, unterminated declaration, non-declaration PI, leading whitespace
        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml version=\"1.0\"?><r/>"u8, out enc).ShouldBeFalse();
        enc.IsEmpty.ShouldBeTrue();
        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml version=\"1.0\" encoding=\"UTF-8\""u8, out _).ShouldBeFalse();
        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml-stylesheet encoding=\"UTF-8\"?>"u8, out _).ShouldBeFalse();
        XmlEncoding.TryExtractXmlDeclarationEncoding(" <?xml version=\"1.0\" encoding=\"UTF-8\"?>"u8, out _).ShouldBeFalse();

        // Non-ASCII bytes inside declaration still extract encoding safely without throwing
        byte[] nonAsciiDecl = [.. "<?xml version=\"1.0\" "u8, 0xC3, 0xA9, .. " encoding=\"latin1\"?>"u8];
        XmlEncoding.TryExtractXmlDeclarationEncoding(nonAsciiDecl, out enc).ShouldBeTrue();
        enc.SequenceEqual("latin1"u8).ShouldBeTrue();
    }

    [Test]
    public void XmlEncoding_TrimLeadingBomAndXmlDeclaration_PreservesSecurityInvariants()
    {
        // BOM only
        byte[] bomOnly = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        XmlEncoding.TrimLeadingBomAndXmlDeclaration(bomOnly).SequenceEqual("<r/>"u8).ShouldBeTrue();

        // Decl only (preserves whitespace after ?>)
        byte[] declWithWs = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n  <r/>"u8.ToArray();
        XmlEncoding.TrimLeadingBomAndXmlDeclaration(declWithWs).SequenceEqual("\n  <r/>"u8).ShouldBeTrue();

        // BOM + decl
        byte[] bomAndDecl = [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\"?><r/>"u8];
        XmlEncoding.TrimLeadingBomAndXmlDeclaration(bomAndDecl).SequenceEqual("<r/>"u8).ShouldBeTrue();

        // Double BOM: must strip ONLY the first BOM so downstream parsers still reject double-BOM smuggling
        byte[] doubleBom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        ReadOnlySpan<byte> afterFirstBom = XmlEncoding.TrimLeadingBomAndXmlDeclaration(doubleBom);
        byte[] expectedAfterFirstBom = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        afterFirstBom.SequenceEqual(expectedAfterFirstBom).ShouldBeTrue();

        // Unterminated XML declaration: left intact after optional BOM
        byte[] unterminated = [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\""u8];
        XmlEncoding.TrimLeadingBomAndXmlDeclaration(unterminated).SequenceEqual("<?xml version=\"1.0\""u8).ShouldBeTrue();

        // Non-declaration PI (<?xml-stylesheet ...?>) is not stripped
        byte[] pi = "<?xml-stylesheet type=\"text/xsl\" href=\"a.xsl\"?><r/>"u8.ToArray();
        XmlEncoding.TrimLeadingBomAndXmlDeclaration(pi).SequenceEqual(pi).ShouldBeTrue();
    }

    [Test]
    public void XmlDocument_Parse_Xml11UnderXml10_ThrowsUnsupportedXmlVersion()
    {
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(
            () => XmlDocument.Parse("<?xml version=\"1.1\"?><r/>"u8));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.UnsupportedXmlVersion);
    }

    [TestCase(16, 10, 1)]
    [TestCase(16, 10, 10)]
    [TestCase(10, 10, 1)]
    [TestCase(10, 10, 10)]
    [TestCase(6, 10, 1)]
    [TestCase(6, 10, 6)]
    public void Utf8XmlStreamBuffer_MaxTotalBytes_EnforcesExactAndOverLimitAcrossChunkAndBufferSizes(
        int maxBufferBytes,
        int maxTotalBytes,
        int chunkSize)
    {
        byte[] exact = Encoding.UTF8.GetBytes(new string('x', maxTotalBytes));
        byte[] over = Encoding.UTF8.GetBytes(new string('y', maxTotalBytes + 1));

        // 1. Exact maxTotalBytes succeeds via TryFill() and TryFill(minBytes)
        foreach (int minBytes in new[] { 0, 5, 10, 1024 })
        {
            using var exactStream = new ChunkedReadStream(exact, chunkSize);
            using var buf = new Utf8XmlStreamBuffer(
                exactStream,
                initialBufferSize: Math.Min(4, maxBufferBytes),
                maxBufferBytes: maxBufferBytes,
                leaveOpen: true,
                zeroBuffersOnDispose: true,
                maxTotalBytes: maxTotalBytes);

            buf.MaxTotalBytes.ShouldBe(maxTotalBytes);
            int collected = 0;
            while (true)
            {
                if (!buf.Buffer.IsEmpty)
                {
                    collected += buf.Buffer.Length;
                    buf.Advance(buf.Buffer.Length);
                }
                if (buf.IsEndOfStream)
                    break;
                bool filled = minBytes == 0 ? buf.TryFill() : buf.TryFill(minBytes);
                buf.IsTotalBytesLimitReached.ShouldBeFalse();
                buf.IsBufferLimitReached.ShouldBeFalse();
                if (!filled && buf.IsEndOfStream)
                    break;
            }
            collected.ShouldBe(maxTotalBytes);
            buf.BytesRead.ShouldBe(maxTotalBytes);
            buf.IsEndOfStream.ShouldBeTrue();
            buf.IsTotalBytesLimitReached.ShouldBeFalse();
        }

        // 2. maxTotalBytes + 1 trips IsTotalBytesLimitReached (never IsBufferLimitReached)
        foreach (int minBytes in new[] { 0, 5, 10, 1024 })
        {
            using var overStream = new ChunkedReadStream(over, chunkSize);
            using var buf = new Utf8XmlStreamBuffer(
                overStream,
                initialBufferSize: Math.Min(4, maxBufferBytes),
                maxBufferBytes: maxBufferBytes,
                leaveOpen: true,
                zeroBuffersOnDispose: true,
                maxTotalBytes: maxTotalBytes);

            while (true)
            {
                bool filled = minBytes == 0 ? buf.TryFill() : buf.TryFill(minBytes);
                if (buf.IsTotalBytesLimitReached)
                    break;
                buf.IsBufferLimitReached.ShouldBeFalse();
                if (!filled)
                    Assert.Fail("Expected IsTotalBytesLimitReached to trip before EOF.");
                buf.Advance(buf.Buffer.Length);
            }

            buf.IsTotalBytesLimitReached.ShouldBeTrue();
            buf.IsBufferLimitReached.ShouldBeFalse();
            (buf.BytesRead <= maxTotalBytes).ShouldBeTrue();
            (overStream.TotalBytesDelivered <= maxTotalBytes + 1).ShouldBeTrue();
            // Sticky on subsequent TryFill calls
            buf.TryFill().ShouldBeFalse();
            buf.IsTotalBytesLimitReached.ShouldBeTrue();
        }
    }

    [Test]
    public void Utf8XmlStreamBuffer_MaxTotalBytes_ValidatesArgumentsAndZeroesOverLimitBytes()
    {
        using var ms = new MemoryStream("0123456789"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(
            () => new Utf8XmlStreamBuffer(ms, maxTotalBytes: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(
            () => new Utf8XmlStreamBuffer(ms, maxTotalBytes: -5));

        var trackingPool = new TrackingArrayPool();
        using var secretStream = new MemoryStream("SECRET_PHI_PAYLOAD_EXCEEDING_LIMIT"u8.ToArray());
        using (var buf = new Utf8XmlStreamBuffer(
            secretStream,
            trackingPool,
            initialBufferSize: 32,
            maxBufferBytes: 64,
            leaveOpen: true,
            zeroBuffersOnDispose: true,
            maxTotalBytes: 10))
        {
            buf.TryFill().ShouldBeFalse();
            buf.IsTotalBytesLimitReached.ShouldBeTrue();

            // Even BEFORE Dispose(), the over-limit read bytes in the backing buffer must have been zeroed.
            byte[] backing = trackingPool.LastRented!;
            backing.AsSpan(0, 11).IndexOfAnyExcept((byte)0).ShouldBe(-1);
        }

        trackingPool.AllReturnedZeroed.ShouldBeTrue();
    }

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;
        public long TotalBytesDelivered { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (_pos >= data.Length || buffer.IsEmpty)
                return 0;
            int toCopy = Math.Min(Math.Min(chunkSize, buffer.Length), data.Length - _pos);
            data.AsSpan(_pos, toCopy).CopyTo(buffer);
            _pos += toCopy;
            TotalBytesDelivered += toCopy;
            return toCopy;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingArrayPool : ArrayPool<byte>
    {
        public byte[]? LastRented { get; private set; }
        public bool AllReturnedZeroed { get; private set; } = true;

        public override byte[] Rent(int minimumLength)
        {
            byte[] arr = new byte[Math.Max(minimumLength, 16)];
            LastRented = arr;
            return arr;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            if (array.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                AllReturnedZeroed = false;
        }
    }
}
