using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

[TestFixture]
public sealed class ZipAndOpcFailurePathTests
{
    [Test]
    public void XmlZipPackageWriter_UnfinishedDispose_DoesNotEmitCentralDirectoryOrEocd()
    {
        // 1. Mid-archive abort after adding an entry without Finish().
        using (var ms = new MemoryStream())
        {
            using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                writer.AddEntry("first.xml", "<a/>"u8);
            }

            ms.Position = 0;
            XmlZipPackageException ex = Should.Throw<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, leaveOpen: true));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        // 2. Mid-XML part producer throw: primary exception is not masked and archive is not committed.
        using (var ms = new MemoryStream())
        {
            InvalidOperationException primary = Should.Throw<InvalidOperationException>(() =>
            {
                using var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true);
                using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("doc.xml");
                xml.StartElement("root");
                xml.Text("partial");
                throw new InvalidOperationException("producer-fault-1527");
            });
            primary.Message.ShouldBe("producer-fault-1527");

            ms.Position = 0;
            XmlZipPackageException openEx = Should.Throw<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, leaveOpen: true));
            openEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }
    }

    [Test]
    public void OpcPackageWriter_UnfinishedDispose_DoesNotCommitContentTypesOrCentralDirectory()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPart("word/document.xml", "application/xml", "<doc/>"u8);
        }

        ms.Position = 0;
        XmlZipPackageException ex = Should.Throw<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    [Test]
    public void XmlZipPackageWriter_NonSeekableStream_LeaveOpenFalse_DisposesCallerStream()
    {
        // Finished path
        using (var backing = new MemoryStream())
        {
            var nonSeek = new TrackingNonSeekableWriteStream(backing);
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(nonSeek, leaveOpen: false))
            {
                writer.AddEntry("a.xml", "<a/>"u8);
                writer.Finish();
            }

            nonSeek.Disposed.ShouldBeTrue();
        }

        // Unfinished/aborted path
        using (var backing = new MemoryStream())
        {
            var nonSeek = new TrackingNonSeekableWriteStream(backing);
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(nonSeek, leaveOpen: false))
            {
                writer.AddEntry("a.xml", "<a/>"u8);
            }

            nonSeek.Disposed.ShouldBeTrue();
        }

        // leaveOpen: true must NOT dispose caller stream
        using (var backing = new MemoryStream())
        {
            var nonSeek = new TrackingNonSeekableWriteStream(backing);
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(nonSeek, leaveOpen: true))
            {
                writer.AddEntry("a.xml", "<a/>"u8);
                writer.Finish();
            }

            nonSeek.Disposed.ShouldBeFalse();
        }
    }

    [Test]
    public void XmlZipPackageWriter_InvalidCompressionLevel_DoesNotWriteLfhOrMutateEntries()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            Should.Throw<ArgumentOutOfRangeException>(() =>
                writer.OpenEntryStream("item.xml", (CompressionLevel)999));

            // Zero bytes written, and "item.xml" was NOT reserved in _caseSeen or _entries.
            ms.Length.ShouldBe(0);

            writer.AddEntry("item.xml", "<ok/>"u8, CompressionLevel.Fastest);
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
        reader.Entries.ShouldHaveSingleItem();
        Encoding.UTF8.GetString(reader.ReadEntryBytes("item.xml")).ShouldBe("<ok/>");
    }

    [Test]
    public void BufferedEntryWriteStream_WriteFailure_DisposesDeflateReleasesActiveEntryAndPreventsFinish()
    {
        using var backing = new MemoryStream();
        var failing = new FailAfterNBytesStream(backing, failAfterBytes: 64);

        using XmlZipPackageWriter writer = XmlZipPackageWriter.Create(failing, leaveOpen: true);
        byte[] largePayload = new byte[128 * 1024];
        new Random(1527).NextBytes(largePayload);

        using (Stream entry = writer.OpenEntryStream("big.bin", CompressionLevel.Fastest))
        {
            Should.Throw<IOException>(() => entry.Write(largePayload));
            // Further writes on faulted stream fail closed.
            Should.Throw<InvalidOperationException>(() => entry.Write("more"u8));
        }

        // Faulted entry was cleanly released and marked the package faulted so Finish() cannot commit.
        Should.Throw<InvalidOperationException>(() => writer.Finish());
    }

    [Test]
    public async Task BufferedEntryWriteStream_CanceledWriteAsync_AbortsEntryAndPreventsFinish()
    {
        using var ms = new MemoryStream();
        using var cts = new CancellationTokenSource();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            using (Stream entry = writer.OpenEntryStream("partial.xml", CompressionLevel.Fastest))
            {
                await entry.WriteAsync("<root>prefix"u8.ToArray(), cts.Token);
                cts.Cancel();
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await entry.WriteAsync("<more/>"u8.ToArray(), cts.Token));
            }

            // Canceled WriteAsync must abort on Dispose() and fault the parent writer so Finish() fails closed.
            Should.Throw<InvalidOperationException>(() => writer.Finish());
        }

        ms.Position = 0;
        Should.Throw<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, leaveOpen: true));
    }

    [Test]
    public void XmlZipPackageWriter_MidFinishWriteFailure_FaultsWriterAndRejectsRetry()
    {
        using var backing = new MemoryStream();
        var failing = new FailAfterNBytesStream(backing, failAfterBytes: 80);

        using XmlZipPackageWriter writer = XmlZipPackageWriter.Create(failing, leaveOpen: true);
        writer.AddEntry("a.xml", "<ok/>"u8, CompressionLevel.NoCompression);

        // LFH + payload fit within 80 bytes, so Finish() fails mid-Central Directory write.
        Should.Throw<IOException>(() => writer.Finish());

        // Subsequent Finish() or AddEntry() must fail closed rather than appending duplicate CD/LFH bytes.
        Should.Throw<InvalidOperationException>(() => writer.Finish());
        Should.Throw<InvalidOperationException>(() => writer.AddEntry("b.xml", "<b/>"u8));
    }

    [Test]
    public async Task XmlZipXmlPartWriter_CompleteAndCompleteAsync_ReleaseActiveEntryImmediately_AllowingSameScopeFinishAndNextEntry()
    {
        // 1. Synchronous using-declaration pattern: Complete() immediately releases _activeEntryStream
        //    so a second entry and writer.Finish() succeed in the same lexical scope before Dispose() runs.
        using (var ms = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                using XmlZipXmlPartWriter a = writer.OpenXmlWriter("a.xml");
                a.StartElement("a");
                a.Text("first");
                a.EndElement();
                a.Complete();
                (a.BytesWritten > 0).ShouldBeTrue();

                using XmlZipXmlPartWriter b = writer.OpenXmlWriter("b.xml");
                b.StartElement("b");
                b.Text("second");
                b.EndElement();
                b.Complete();

                writer.Finish();
            }

            ms.Position = 0;
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
            Encoding.UTF8.GetString(reader.ReadEntryBytes("a.xml")).ShouldBe("<a>first</a>");
            Encoding.UTF8.GetString(reader.ReadEntryBytes("b.xml")).ShouldBe("<b>second</b>");
        }

        // 2. Async await-using-declaration pattern: CompleteAsync() immediately releases _activeEntryStream.
        using (var ms = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                await using XmlZipXmlPartWriter c = writer.OpenXmlWriter("c.xml");
                await c.StartElementAsync("c");
                await c.TextAsync("async-entry");
                await c.EndElementAsync();
                await c.CompleteAsync();
                (c.BytesWritten > 0).ShouldBeTrue();

                writer.Finish();
            }

            ms.Position = 0;
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
            Encoding.UTF8.GetString(reader.ReadEntryBytes("c.xml")).ShouldBe("<c>async-entry</c>");
        }
    }

    [Test]
    public void XmlZipPackageReader_OpenFailure_LeaveOpenFalse_ConsistentBetweenSeekableAndNonSeekable()
    {
        byte[] corrupt = "not-a-valid-zip-header-bytes"u8.ToArray();

        var seekable = new TrackingReadStream(new MemoryStream(corrupt), canSeek: true);
        Should.Throw<XmlZipPackageException>(() => XmlZipPackageReader.Open(seekable, leaveOpen: false));
        seekable.Disposed.ShouldBeFalse();
        seekable.Dispose();

        var nonSeekable = new TrackingReadStream(new MemoryStream(corrupt), canSeek: false);
        Should.Throw<XmlZipPackageException>(() => XmlZipPackageReader.Open(nonSeekable, leaveOpen: false));
        nonSeekable.Disposed.ShouldBeFalse();
        nonSeekable.Dispose();

        // Successful Open with leaveOpen: false disposes both when reader is disposed (or after buffering non-seekable).
        using var validMs = new MemoryStream();
        using (var w = XmlZipPackageWriter.Create(validMs, leaveOpen: true))
        {
            w.AddEntry("ok.xml", "<ok/>"u8);
            w.Finish();
        }
        byte[] validZip = validMs.ToArray();

        var goodSeek = new TrackingReadStream(new MemoryStream(validZip), canSeek: true);
        using (XmlZipPackageReader r = XmlZipPackageReader.Open(goodSeek, leaveOpen: false))
        {
            r.EntryExists("ok.xml").ShouldBeTrue();
        }
        goodSeek.Disposed.ShouldBeTrue();

        var goodNonSeek = new TrackingReadStream(new MemoryStream(validZip), canSeek: false);
        using (XmlZipPackageReader r = XmlZipPackageReader.Open(goodNonSeek, leaveOpen: false))
        {
            r.EntryExists("ok.xml").ShouldBeTrue();
        }
        goodNonSeek.Disposed.ShouldBeTrue();
    }

    [Test]
    public async Task XmlZipPackageReader_CorruptDeflatePayload_NormalizesToXmlZipPackageException()
    {
        // Build a ZIP with method=8 (deflate) containing invalid deflate bytes.
        byte[] garbageDeflate = [0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0xDE, 0xAD, 0xBE, 0xEF];
        byte[] zipBytes = ZipSecurityAndLimitsTests.BuildRawZipWithSingleEntry(
            "corrupt.xml",
            garbageDeflate,
            method: 8,
            externalAttrs: 0,
            versionMadeBy: 20,
            spoofedUncompressedSize: 32);

        using var ms = new MemoryStream(zipBytes);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);

        XmlZipPackageException syncEx = Should.Throw<XmlZipPackageException>(() => reader.ReadEntryBytes("corrupt.xml"));
        syncEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);

        using Stream entryStream = reader.OpenEntryStream("corrupt.xml");
        byte[] buf = new byte[64];
        XmlZipPackageException asyncEx = await Should.ThrowAsync<XmlZipPackageException>(async () =>
            _ = await entryStream.ReadAsync(buf));
        asyncEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    private sealed class TrackingNonSeekableWriteStream(Stream inner) : Stream
    {
        public bool Disposed { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !Disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class TrackingReadStream(Stream inner, bool canSeek) : Stream
    {
        public bool Disposed { get; private set; }
        public override bool CanRead => !Disposed;
        public override bool CanSeek => canSeek;
        public override bool CanWrite => false;
        public override long Length => canSeek ? inner.Length : throw new NotSupportedException();
        public override long Position
        {
            get => canSeek ? inner.Position : throw new NotSupportedException();
            set { if (!canSeek) throw new NotSupportedException(); inner.Position = value; }
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => canSeek ? inner.Seek(offset, origin) : throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class FailAfterNBytesStream(Stream inner, long failAfterBytes) : Stream
    {
        private long _written;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_written + buffer.Length > failAfterBytes)
                throw new IOException("Simulated disk full failure.");
            inner.Write(buffer);
            _written += buffer.Length;
        }
    }
}
