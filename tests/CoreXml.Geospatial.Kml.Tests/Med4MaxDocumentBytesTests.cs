using System.Text;
using CoreXml.Geospatial.Kml;
using Xunit;

namespace CoreXml.Geospatial.Kml.Tests;

public sealed class Med4MaxDocumentBytesTests
{
    private const string MinimalKml = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><name>A</name></Placemark></kml>";

    [Fact]
    public void Issue1319_KmlReader_EnforcesMaxDocumentBytesAcrossSpanStringAndStream()
    {
        byte[] exactBytes = Encoding.UTF8.GetBytes(MinimalKml);
        var exactOpts = new KmlOptions { MaxDocumentBytes = exactBytes.Length };

        // Exact limit succeeds across all entry points.
        Assert.NotNull(KmlReader.Read(exactBytes.AsSpan(), exactOpts));
        Assert.NotNull(KmlReader.Read(MinimalKml, exactOpts));
        using (var msExact = new MemoryStream(exactBytes, writable: false))
            Assert.NotNull(KmlReader.Read(msExact, exactOpts));
        using (var shortExact = new ChunkedTrackingStream(exactBytes, maxChunk: 1))
            Assert.NotNull(KmlReader.Read(shortExact, exactOpts));

        // 1 byte over the limit fails closed with LimitExceeded across all entry points.
        var strictOpts = new KmlOptions { MaxDocumentBytes = exactBytes.Length - 1 };

        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(exactBytes.AsSpan(), strictOpts)).FailureKind);
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(MinimalKml, strictOpts)).FailureKind);

        using (var msOver = new MemoryStream(exactBytes, writable: false))
            Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(msOver, strictOpts)).FailureKind);

        using var shortOver = new ChunkedTrackingStream(exactBytes, maxChunk: 1);
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(shortOver, strictOpts, leaveOpen: true)).FailureKind);
        Assert.False(shortOver.Disposed);
        Assert.Equal(strictOpts.MaxDocumentBytes + 1, shortOver.TotalBytesDelivered);
    }

    [Fact]
    public void Issue1319_KmlReader_StreamDisposalAndInfiniteStreamBoundedBudget()
    {
        var opts = new KmlOptions { MaxDocumentBytes = 128 };
        var infinite = new InfiniteFillerStream(Encoding.UTF8.GetBytes("<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><description>"));

        KmlException ex = Assert.Throws<KmlException>(() => KmlReader.Read(infinite, opts, leaveOpen: false));
        Assert.Equal(KmlFailureKind.LimitExceeded, ex.FailureKind);
        Assert.True(infinite.Disposed);
        Assert.Equal(opts.MaxDocumentBytes + 1, infinite.TotalBytesDelivered);
    }

    [Fact]
    public void Issue1319_KmlReader_MultibyteUtf8String_EnforcesUtf8ByteBudget()
    {
        // Multi-byte UTF-8 characters make byte count exceed MaxDocumentBytes even when string.Length does not.
        string xml = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><name>αβγδεζηθικλμνξοπρστυφχψω</name></Placemark></kml>";
        int utf8Len = Encoding.UTF8.GetByteCount(xml);
        Assert.True(xml.Length < utf8Len);

        var opts = new KmlOptions { MaxDocumentBytes = xml.Length };
        KmlException ex = Assert.Throws<KmlException>(() => KmlReader.Read(xml, opts));
        Assert.Equal(KmlFailureKind.LimitExceeded, ex.FailureKind);

        // long.MaxValue MaxDocumentBytes must not overflow remaining calculations.
        using var msMax = new MemoryStream(Encoding.UTF8.GetBytes(MinimalKml), writable: false);
        Assert.NotNull(KmlReader.Read(msMax, new KmlOptions { MaxDocumentBytes = long.MaxValue }));
    }

    [Fact]
    public void Issue1319_KmlReader_MultiCdataElementText_IsCappedByTextBudget()
    {
        // 17 x 1 MiB CDATA chunks inside a single <description> exceed 16 MiB element text cap even when MaxDocumentBytes is default (256 MiB).
        const int chunkChars = 1024 * 1024;
        string chunk = "<![CDATA[" + new string('x', chunkChars) + "]]>";
        var sb = new StringBuilder(chunk.Length * 17 + 128);
        sb.Append("<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><description>");
        for (int i = 0; i < 17; i++)
            sb.Append(chunk);
        sb.Append("</description></Placemark></kml>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(utf8.AsSpan())).FailureKind);
        using var ms = new MemoryStream(utf8, writable: false);
        Assert.Equal(KmlFailureKind.LimitExceeded, Assert.Throws<KmlException>(() => KmlReader.Read(ms)).FailureKind);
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
