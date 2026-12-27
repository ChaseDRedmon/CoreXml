using System.Text;
using CoreXml.Geospatial.Gpx;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class Med4MaxDocumentBytesTests
{
    private const string MinimalGpx = "<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><wpt lat=\"45\" lon=\"-122\"><name>A</name></wpt></gpx>";

    [Test]
    public void Issue1319_GpxReader_EnforcesMaxDocumentBytesAcrossSpanMemoryStringAndStream()
    {
        byte[] exactBytes = Encoding.UTF8.GetBytes(MinimalGpx);
        var exactOpts = new GpxOptions { MaxDocumentBytes = exactBytes.Length };

        // Exact limit succeeds across all entry points.
        GpxReader.Read(exactBytes.AsSpan(), exactOpts).ShouldNotBeNull();
        GpxReader.Read(MinimalGpx, exactOpts).ShouldNotBeNull();
        using (var memExact = new GpxReader(exactBytes.AsMemory(), exactOpts))
            memExact.ReadDocument().ShouldNotBeNull();
        using (var msExact = new MemoryStream(exactBytes, writable: false))
            GpxReader.Read(msExact, exactOpts).ShouldNotBeNull();
        using (var shortExact = new ChunkedTrackingStream(exactBytes, maxChunk: 1))
            GpxReader.Read(shortExact, exactOpts).ShouldNotBeNull();

        // 1 byte over the limit fails closed with LimitExceeded across all entry points.
        var strictOpts = new GpxOptions { MaxDocumentBytes = exactBytes.Length - 1 };

        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(exactBytes.AsSpan(), strictOpts)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(MinimalGpx, strictOpts)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => new GpxReader(exactBytes.AsMemory(), strictOpts)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);

        using (var msOver = new MemoryStream(exactBytes, writable: false))
            ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(msOver, strictOpts)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);

        using var shortOver = new ChunkedTrackingStream(exactBytes, maxChunk: 1);
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(shortOver, strictOpts, leaveOpen: true)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
        shortOver.Disposed.ShouldBeFalse();
        shortOver.TotalBytesDelivered.ShouldBe(strictOpts.MaxDocumentBytes + 1);
    }

    [Test]
    public void Issue1319_GpxReader_StreamDisposalAndInfiniteStreamBoundedBudget()
    {
        var opts = new GpxOptions { MaxDocumentBytes = 160 };
        var infinite = new InfiniteFillerStream(Encoding.UTF8.GetBytes("<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><desc>"));

        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(infinite, opts, leaveOpen: false));
        ex.FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
        infinite.Disposed.ShouldBeTrue();
        infinite.TotalBytesDelivered.ShouldBe(opts.MaxDocumentBytes + 1);
    }

    [Test]
    public void Issue1319_GpxReader_MultibyteUtf8String_EnforcesUtf8ByteBudget()
    {
        string xml = "<gpx version=\"1.1\" creator=\"Med4\" xmlns=\"http://www.topografix.com/GPX/1/1\"><metadata><name>αβγδεζηθικλμνξοπρστυφχψω</name></metadata></gpx>";
        int utf8Len = Encoding.UTF8.GetByteCount(xml);
        (xml.Length < utf8Len).ShouldBeTrue();

        var opts = new GpxOptions { MaxDocumentBytes = xml.Length };
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(xml, opts));
        ex.FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);

        // long.MaxValue MaxDocumentBytes must not overflow remaining calculations.
        using var msMax = new MemoryStream(Encoding.UTF8.GetBytes(MinimalGpx), writable: false);
        GpxReader.Read(msMax, new GpxOptions { MaxDocumentBytes = long.MaxValue }).ShouldNotBeNull();
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(utf8.AsSpan())).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
        using var ms = new MemoryStream(utf8, writable: false);
        ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read(ms)).FailureKind.ShouldBe(GpxFailureKind.LimitExceeded);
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
