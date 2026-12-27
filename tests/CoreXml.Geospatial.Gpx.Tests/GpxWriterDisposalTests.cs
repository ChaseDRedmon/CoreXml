using CoreXml.Geospatial.Gpx;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gpx.Tests;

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

    [Test]
    public void StreamConstructor_InvalidOptions_ThrowsBeforeTouchingStreamAndLeavesOpen()
    {
        using var stream = new FaultingStream();

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MaxDepth = 0 }, leaveOpen: false));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MaxDocumentBytes = 0 }, leaveOpen: false));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new GpxWriter(stream, new GpxOptions { MinElevation = 100, MaxElevation = 10 }, leaveOpen: false));

        stream.WriteCalls.ShouldBe(0);
        stream.FlushCalls.ShouldBe(0);
        stream.Disposed.ShouldBeFalse();
    }

    [Test]
    public void Dispose_WhenFlushThrowsIOException_ClosesOwnedStreamAndIsIdempotent()
    {
        using var owned = new FaultingStream(throwOnFlush: true);
        var writer = new GpxWriter(owned, leaveOpen: false);
        writer.WriteStartDocument();
        writer.WriteWaypoint(new GpxPoint { Latitude = 45.0, Longitude = -122.0, Name = "Peak" });

        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.Dispose());
        owned.Disposed.ShouldBeTrue();
        owned.DisposeCalls.ShouldBe(1);

        // Double-dispose must remain idempotent after faulted flush.
        writer.Dispose();
        owned.DisposeCalls.ShouldBe(1);

        // Static GpxWriter.Write must surface IOException (not InvalidOperationException from Dispose) and close owned stream.
        using var staticOwned = new FaultingStream(throwOnFlush: true);
        var doc = new GpxDocument();
        doc.Waypoints.Add(new GpxPoint { Latitude = 10.0, Longitude = 20.0 });
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => GpxWriter.Write(staticOwned, doc, leaveOpen: false));
        staticOwned.Disposed.ShouldBeTrue();
        staticOwned.DisposeCalls.ShouldBe(1);

        // leaveOpen: true must leave destination open even when flush throws.
        using var borrowed = new FaultingStream(throwOnFlush: true);
        var borrowedWriter = new GpxWriter(borrowed, leaveOpen: true);
        borrowedWriter.WriteStartDocument();
        borrowedWriter.WriteWaypoint(new GpxPoint { Latitude = 1.0, Longitude = 2.0 });

        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => borrowedWriter.Dispose());
        borrowed.Disposed.ShouldBeFalse();
        borrowed.DisposeCalls.ShouldBe(0);

        borrowedWriter.Dispose();
        borrowed.Disposed.ShouldBeFalse();
    }

    [Test]
    public void Dispose_WhenWriteThrowsIOException_ClosesOwnedStreamAndIsIdempotent()
    {
        using var owned = new FaultingStream(throwOnWrite: true);
        var writer = new GpxWriter(owned, leaveOpen: false);
        writer.WriteStartDocument();
        writer.WriteWaypoint(new GpxPoint { Latitude = 45.0, Longitude = -122.0 });

        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.Dispose());
        owned.Disposed.ShouldBeTrue();
        owned.DisposeCalls.ShouldBe(1);

        writer.Dispose();
        owned.DisposeCalls.ShouldBe(1);

        using var borrowed = new FaultingStream(throwOnWrite: true);
        var borrowedWriter = new GpxWriter(borrowed, leaveOpen: true);
        borrowedWriter.WriteStartDocument();
        borrowedWriter.WriteWaypoint(new GpxPoint { Latitude = 1.0, Longitude = 2.0 });

        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => borrowedWriter.Dispose());
        borrowed.Disposed.ShouldBeFalse();
        borrowed.DisposeCalls.ShouldBe(0);

        borrowedWriter.Dispose();
        borrowed.Disposed.ShouldBeFalse();
    }
}
