using System.Text.Xml.Geospatial.Gpx;
using Xunit;

namespace SystemTextXml.Geospatial.Gpx.Tests;

public sealed class GpxWriterDisposalTests
{
    private sealed class FaultingStream(bool throwOnWrite = false, bool throwOnFlush = false, bool canWrite = true) : Stream
    {
        public int WriteCalls { get; private set; }
        public int FlushCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool Disposed => DisposeCalls > 0;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => canWrite && !Disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
            FlushCalls++;
            if (throwOnFlush)
                throw new IOException("Simulated flush failure.");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCalls++;
            if (throwOnWrite)
                throw new IOException("Simulated write failure.");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void StreamConstructor_InvalidOptions_ThrowsBeforeTouchingStreamAndLeavesOpen()
    {
        using var stream = new FaultingStream();

        Assert.Throws<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MaxDepth = 0 }, leaveOpen: false));
        Assert.Throws<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MaxDocumentBytes = 0 }, leaveOpen: false));
        Assert.Throws<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MinElevation = 100, MaxElevation = 10 }, leaveOpen: false));

        Assert.Equal(0, stream.WriteCalls);
        Assert.Equal(0, stream.FlushCalls);
        Assert.False(stream.Disposed);
    }

    [Fact]
    public void Dispose_WhenFlushThrowsIOException_ClosesOwnedStreamAndIsIdempotent()
    {
        using var owned = new FaultingStream(throwOnFlush: true);
        var writer = new GpxWriter(owned, leaveOpen: false);
        writer.WriteStartDocument();
        writer.WriteWaypoint(new GpxPoint { Latitude = 45.0, Longitude = -122.0, Name = "Peak" });

        Assert.Throws<IOException>(() => writer.Dispose());
        Assert.True(owned.Disposed);
        Assert.Equal(1, owned.DisposeCalls);

        // Double-dispose must remain idempotent after faulted flush.
        writer.Dispose();
        Assert.Equal(1, owned.DisposeCalls);

        // Static GpxWriter.Write must surface IOException (not InvalidOperationException from Dispose) and close owned stream.
        using var staticOwned = new FaultingStream(throwOnFlush: true);
        var doc = new GpxDocument();
        doc.Waypoints.Add(new GpxPoint { Latitude = 10.0, Longitude = 20.0 });
        Assert.Throws<IOException>(() => GpxWriter.Write(staticOwned, doc, leaveOpen: false));
        Assert.True(staticOwned.Disposed);
        Assert.Equal(1, staticOwned.DisposeCalls);

        // leaveOpen: true must leave destination open even when flush throws.
        using var borrowed = new FaultingStream(throwOnFlush: true);
        var borrowedWriter = new GpxWriter(borrowed, leaveOpen: true);
        borrowedWriter.WriteStartDocument();
        borrowedWriter.WriteWaypoint(new GpxPoint { Latitude = 1.0, Longitude = 2.0 });

        Assert.Throws<IOException>(() => borrowedWriter.Dispose());
        Assert.False(borrowed.Disposed);
        Assert.Equal(0, borrowed.DisposeCalls);

        borrowedWriter.Dispose();
        Assert.False(borrowed.Disposed);
    }

    [Fact]
    public void Dispose_WhenWriteThrowsIOException_ClosesOwnedStreamAndIsIdempotent()
    {
        using var owned = new FaultingStream(throwOnWrite: true);
        var writer = new GpxWriter(owned, leaveOpen: false);
        writer.WriteStartDocument();
        writer.WriteWaypoint(new GpxPoint { Latitude = 45.0, Longitude = -122.0 });

        Assert.Throws<IOException>(() => writer.Dispose());
        Assert.True(owned.Disposed);
        Assert.Equal(1, owned.DisposeCalls);

        writer.Dispose();
        Assert.Equal(1, owned.DisposeCalls);

        using var borrowed = new FaultingStream(throwOnWrite: true);
        var borrowedWriter = new GpxWriter(borrowed, leaveOpen: true);
        borrowedWriter.WriteStartDocument();
        borrowedWriter.WriteWaypoint(new GpxPoint { Latitude = 1.0, Longitude = 2.0 });

        Assert.Throws<IOException>(() => borrowedWriter.Dispose());
        Assert.False(borrowed.Disposed);
        Assert.Equal(0, borrowed.DisposeCalls);

        borrowedWriter.Dispose();
        Assert.False(borrowed.Disposed);
    }
}
