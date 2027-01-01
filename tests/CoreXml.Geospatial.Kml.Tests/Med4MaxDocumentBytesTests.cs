using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Kml.Tests;

public sealed class Med4MaxDocumentBytesTests
{
    private const string MinimalKml = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><name>A</name></Placemark></kml>";

    [Test]
    public void Issue1319_KmlReader_EnforcesMaxDocumentBytesAcrossSpanStringAndStream()
    {
        byte[] exactBytes = Encoding.UTF8.GetBytes(MinimalKml);
        var exactOpts = new KmlOptions { MaxDocumentBytes = exactBytes.Length };

        // Exact limit succeeds across all entry points.
        KmlReader.Read(exactBytes.AsSpan(), exactOpts).ShouldNotBeNull();
        KmlReader.Read(MinimalKml, exactOpts).ShouldNotBeNull();
        using (var msExact = new MemoryStream(exactBytes, writable: false))
            KmlReader.Read(msExact, exactOpts).ShouldNotBeNull();
        using (var shortExact = new ChunkedTrackingStream(exactBytes, maxChunk: 1))
            KmlReader.Read(shortExact, exactOpts).ShouldNotBeNull();

        // 1 byte over the limit fails closed with LimitExceeded across all entry points.
        var strictOpts = new KmlOptions { MaxDocumentBytes = exactBytes.Length - 1 };

        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(exactBytes.AsSpan(), strictOpts)).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(MinimalKml, strictOpts)).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);

        using (var msOver = new MemoryStream(exactBytes, writable: false))
            ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(msOver, strictOpts)).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);

        using var shortOver = new ChunkedTrackingStream(exactBytes, maxChunk: 1);
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(shortOver, strictOpts, leaveOpen: true)).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
        shortOver.Disposed.ShouldBeFalse();
        shortOver.TotalBytesDelivered.ShouldBe(strictOpts.MaxDocumentBytes + 1);
    }

    [Test]
    public void Issue1319_KmlReader_StreamDisposalAndInfiniteStreamBoundedBudget()
    {
        var opts = new KmlOptions { MaxDocumentBytes = 128 };
        var infinite = new InfiniteFillerStream(Encoding.UTF8.GetBytes("<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><description>"));

        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(infinite, opts, leaveOpen: false));
        ex.FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
        infinite.Disposed.ShouldBeTrue();
        infinite.TotalBytesDelivered.ShouldBe(opts.MaxDocumentBytes + 1);
    }

    [Test]
    public void Issue1319_KmlReader_MultibyteUtf8String_EnforcesUtf8ByteBudget()
    {
        // Multi-byte UTF-8 characters make byte count exceed MaxDocumentBytes even when string.Length does not.
        string xml = "<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><name>αβγδεζηθικλμνξοπρστυφχψω</name></Placemark></kml>";
        int utf8Len = Encoding.UTF8.GetByteCount(xml);
        (xml.Length < utf8Len).ShouldBeTrue();

        var opts = new KmlOptions { MaxDocumentBytes = xml.Length };
        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(xml, opts));
        ex.FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);

        // long.MaxValue MaxDocumentBytes must not overflow remaining calculations.
        using var msMax = new MemoryStream(Encoding.UTF8.GetBytes(MinimalKml), writable: false);
        KmlReader.Read(msMax, new KmlOptions { MaxDocumentBytes = long.MaxValue }).ShouldNotBeNull();
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(utf8.AsSpan())).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
        using var ms = new MemoryStream(utf8, writable: false);
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(ms)).FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
    }

    [TestCase(40_000)]
    [TestCase(65_536)]
    public void KmlReader_Stream_TrailingBytesPastMaxDocumentBytes_FailsClosedWithLimitExceeded(int maxDocumentBytes)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(MinimalKml);
        byte[] paddedOver = new byte[maxDocumentBytes + 1];
        prefix.CopyTo(paddedOver, 0);
        Array.Fill(paddedOver, (byte)' ', prefix.Length, paddedOver.Length - prefix.Length);

        var opts = new KmlOptions { MaxDocumentBytes = maxDocumentBytes };
        using (var ms = new MemoryStream(paddedOver, writable: false))
        {
            KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(ms, opts));
            ex.FailureKind.ShouldBe(KmlFailureKind.LimitExceeded);
        }

        // Exact limit with trailing whitespace still succeeds
        using (var msExact = new MemoryStream(paddedOver, 0, maxDocumentBytes, writable: false))
            KmlReader.Read(msExact, opts).ShouldNotBeNull();

        // Trailing non-whitespace content after </kml> within limit fails closed as InvalidXml
        byte[] trailingMarkup = Encoding.UTF8.GetBytes(MinimalKml + "<extra/>");
        using var msTrailing = new MemoryStream(trailingMarkup, writable: false);
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(msTrailing, opts)).FailureKind.ShouldBe(KmlFailureKind.InvalidXml);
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
