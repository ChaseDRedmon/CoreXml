using System.Text;
using CoreXml.Geospatial.Gpx;
using Xunit;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class Med4MaxDocumentBytesTests
{
    private const string MinimalGpx = "<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"45\" lon=\"-122\"><name>A</name></wpt></gpx>";

    [Fact]
    public void Issue1319_GpxReader_EnforcesMaxDocumentBytesAcrossSpanMemoryStringAndStream()
    {
        byte[] exactBytes = Encoding.UTF8.GetBytes(MinimalGpx);
        var exactOpts = new GpxOptions { MaxDocumentBytes = exactBytes.Length };

        // Exact limit succeeds across all entry points.
        Assert.NotNull(GpxReader.Read(exactBytes.AsSpan(), exactOpts));
        Assert.NotNull(GpxReader.Read(MinimalGpx, exactOpts));
        using (var memExact = new GpxReader(exactBytes.AsMemory(), exactOpts))
            Assert.NotNull(memExact.ReadDocument());
        using (var msExact = new MemoryStream(exactBytes, writable: false))
            Assert.NotNull(GpxReader.Read(msExact, exactOpts));
        using (var shortExact = new ChunkedTrackingStream(exactBytes, maxChunk: 1))
            Assert.NotNull(GpxReader.Read(shortExact, exactOpts));

        // 1 byte over the limit fails closed with LimitExceeded across all entry points.
        var strictOpts = new GpxOptions { MaxDocumentBytes = exactBytes.Length - 1 };

        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(exactBytes.AsSpan(), strictOpts)).FailureKind);
        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(MinimalGpx, strictOpts)).FailureKind);
        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => new GpxReader(exactBytes.AsMemory(), strictOpts)).FailureKind);

        using (var msOver = new MemoryStream(exactBytes, writable: false))
            Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(msOver, strictOpts)).FailureKind);

        using var shortOver = new ChunkedTrackingStream(exactBytes, maxChunk: 1);
        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(shortOver, strictOpts, leaveOpen: true)).FailureKind);
        Assert.False(shortOver.Disposed);
        Assert.Equal(strictOpts.MaxDocumentBytes + 1, shortOver.TotalBytesDelivered);
    }

    [Fact]
    public void Issue1319_GpxReader_StreamDisposalAndInfiniteStreamBoundedBudget()
    {
        var opts = new GpxOptions { MaxDocumentBytes = 160 };
        var infinite = new InfiniteFillerStream(Encoding.UTF8.GetBytes("<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><desc>"));

        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(infinite, opts, leaveOpen: false));
        Assert.Equal(GpxFailureKind.LimitExceeded, ex.FailureKind);
        Assert.True(infinite.Disposed);
        Assert.Equal(opts.MaxDocumentBytes + 1, infinite.TotalBytesDelivered);
    }

    [Fact]
    public void Issue1319_GpxReader_MultibyteUtf8String_EnforcesUtf8ByteBudget()
    {
        string xml = "<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><name>αβγδεζηθικλμνξοπρστυφχψω</name></metadata></gpx>";
        int utf8Len = Encoding.UTF8.GetByteCount(xml);
        Assert.True(xml.Length < utf8Len);

        var opts = new GpxOptions { MaxDocumentBytes = xml.Length };
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read(xml, opts));
        Assert.Equal(GpxFailureKind.LimitExceeded, ex.FailureKind);

        // long.MaxValue MaxDocumentBytes must not overflow remaining calculations.
        using var msMax = new MemoryStream(Encoding.UTF8.GetBytes(MinimalGpx), writable: false);
        Assert.NotNull(GpxReader.Read(msMax, new GpxOptions { MaxDocumentBytes = long.MaxValue }));
    }

    [Fact]
    public void Issue1319_GpxReader_MultiCdataElementText_IsCappedByTextBudget()
    {
        const int chunkChars = 1024 * 1024;
        string chunk = "<![CDATA[" + new string('x', chunkChars) + "]]>";
        var sb = new StringBuilder(chunk.Length * 17 + 160);
        sb.Append("<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><desc>");
        for (int i = 0; i < 17; i++)
            sb.Append(chunk);
        sb.Append("</desc></metadata></gpx>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(utf8.AsSpan())).FailureKind);
        using var ms = new MemoryStream(utf8, writable: false);
        Assert.Equal(GpxFailureKind.LimitExceeded, Assert.Throws<GpxException>(() => GpxReader.Read(ms)).FailureKind);
    }

    private sealed class ChunkedTrackingStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public long TotalBytesDelivered { get; private set; }
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            if (n <= 0)
                return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, n);
            _pos += n;
            TotalBytesDelivered += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class InfiniteFillerStream(byte[] prefix) : Stream
    {
        private int _prefixPos;
        public long TotalBytesDelivered { get; private set; }
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => TotalBytesDelivered; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int written = 0;
            if (_prefixPos < prefix.Length)
            {
                int take = Math.Min(count, prefix.Length - _prefixPos);
                Buffer.BlockCopy(prefix, _prefixPos, buffer, offset, take);
                _prefixPos += take;
                written += take;
            }
            if (written < count)
            {
                buffer.AsSpan(offset + written, count - written).Fill((byte)'a');
                written = count;
            }
            TotalBytesDelivered += written;
            return written;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
