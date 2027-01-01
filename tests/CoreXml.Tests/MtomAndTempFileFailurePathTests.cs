using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class MtomAndTempFileFailurePathTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stx-1524-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task XmlEncryptedTempFile_WriteFromAsync_WhenPoolRentThrows_DoesNotPinSourceLease()
    {
        string dir = CreateTempDir();
        try
        {
            var throwingPool = new ThrowOnFirstRentPool();
            using var spill = new XmlEncryptedTempFile("pin-test", dir, throwingPool);
            var sourcePool = new CountingArrayPool();
            using (var source = new XmlPooledBufferWriter(sourcePool, initialCapacity: 64, zeroBuffersOnDispose: true))
            {
                Span<byte> dst = source.GetSpan(16);
                "PHI-PIN-CHECK-01"u8.CopyTo(dst);
                source.Advance(16);

                await Should.ThrowAsync<InvalidOperationException>(async () =>
                    await spill.WriteFromAsync(source));
            }

            // If WriteFromAsync had leaked the lease, XmlPooledBufferWriter would defer return forever.
            sourcePool.OutstandingRents.ShouldBe(0);
            sourcePool.ReturnedBuffers.ShouldNotBeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void XmlEncryptedTempFile_ToArray_WhenSecondChunkCorrupted_ThrowsAndDeletesOnDispose()
    {
        string dir = CreateTempDir();
        try
        {
            string path;
            using (var spill = new XmlEncryptedTempFile("corrupt-chunk", dir))
            {
                path = spill.FilePath;
                byte[] payload = new byte[100_000]; // Spans 2 chunks (chunk plaintext = 65,520 bytes)
                RandomNumberGenerator.Fill(payload);
                spill.Write(payload);
                spill.CompleteWriting();

                byte[] raw = spill.ReadRawCiphertextForTesting();
                // Corrupt a byte inside chunk 2
                raw[^1] ^= 0xFF;
                spill.WriteRawCiphertextForTesting(raw);

                Should.Throw<CryptographicException>(() => spill.ToArray());
            }

            File.Exists(path).ShouldBeFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void XmlEncryptedTempFile_InvalidStagingFileConflict_ScrubsPathFromIOException()
    {
        string dir = CreateTempDir();
        string blockingFile = Path.Combine(dir, "not-a-directory");
        File.WriteAllText(blockingFile, "block");
        try
        {
            IOException ex = Should.Throw<IOException>(() => new XmlEncryptedTempFile("path-leak", blockingFile));
            ex.Message.ShouldNotContain(blockingFile);
            ex.Message.ShouldNotContain(dir);
            ex.InnerException.ShouldBeNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlMtomPackageReader_SecondAttachmentExceedsQuota_DeletesFirstSpilledTempFile(bool asyncRead)
    {
        string dir = CreateTempDir();
        try
        {
            const string boundary = "mtom-1524-unwind-b1";
            byte[] part1 = new byte[4096];
            Array.Fill(part1, (byte)'A');
            byte[] part2 = new byte[4096];
            Array.Fill(part2, (byte)'B');

            using var wire = new MemoryStream();
            wire.Write(Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-ID: <root@test>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"application/xml\"\r\n\r\n" +
                "<Doc><A>SECRET-ROOT-PHI</A></Doc>\r\n" +
                $"--{boundary}\r\nContent-ID: <a1@test>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\n"));
            wire.Write(part1);
            wire.Write(Encoding.ASCII.GetBytes(
                $"\r\n--{boundary}\r\nContent-ID: <a2@test>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\n"));
            wire.Write(part2);
            wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));
            wire.Position = 0;

            string contentType = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; boundary=\"{boundary}\"; start-info=\"application/xml\"";
            var limits = new XmlXopLimits
            {
                StagingDirectory = dir,
                MaxInMemoryPartBytes = 256, // Force spill of part1
                MaxPartBytes = 16_384,
                MaxTotalAttachmentBytes = 6_000 // Fail part2 after part1 spilled
            };

            if (asyncRead)
                await Should.ThrowAsync<XmlProcessingException>(async () => await XmlMtomPackageReader.ReadAsync(wire, contentType, limits));
            else
                Should.Throw<XmlProcessingException>(() => XmlMtomPackageReader.Read(wire, contentType, limits));

            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public sealed class TwoStreamMtomDto
    {
        public Stream? First { get; set; }
        public Stream? Second { get; set; }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlMtomSerializer_Deserialize_WhenSecondIncludeFails_ReleasesFirstSpilledStreamAndDeletesTempFile(bool asyncRead)
    {
        string dir = CreateTempDir();
        try
        {
            const string boundary = "mtom-1524-lease-b2";
            byte[] payload1 = new byte[4096];
            Array.Fill(payload1, (byte)0x55);

            // Root XML opens <First> (spilled EncryptedReadStream, refCount 1 -> 2), then <Second> references a missing CID!
            string rootXml =
                "<TwoStreamMtomDto>" +
                "<First><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:a1@test\"/></First>" +
                "<Second><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:missing@test\"/></Second>" +
                "</TwoStreamMtomDto>";

            using var wire = new MemoryStream();
            wire.Write(Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-ID: <root@test>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"application/xml\"\r\n\r\n" +
                rootXml + "\r\n" +
                $"--{boundary}\r\nContent-ID: <a1@test>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\n"));
            wire.Write(payload1);
            wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));
            wire.Position = 0;

            string contentType = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; boundary=\"{boundary}\"; start-info=\"application/xml\"";
            var limits = new XmlXopLimits
            {
                StagingDirectory = dir,
                MaxInMemoryPartBytes = 256, // Force spill of a1@test
                MaxPartBytes = 16_384,
                MaxTotalAttachmentBytes = 16_384
            };

            if (asyncRead)
            {
                await Should.ThrowAsync<XmlProcessingException>(async () =>
                    await XmlMtomSerializer.DeserializeAsync<TwoStreamMtomDto>(wire, contentType, options: null, limits));
            }
            else
            {
                Should.Throw<XmlProcessingException>(() =>
                    XmlMtomSerializer.Deserialize<TwoStreamMtomDto>(wire, contentType, options: null, limits));
            }

            // If the child stream lease had been orphaned, refCount would stay 1 and the temp file would survive!
            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void XmlMtomPackageWriter_FailedRootHeaderWrite_DoesNotSetRootStarted()
    {
        var output = new FailOnceWriteStream();
        using var writer = new XmlMtomPackageWriter(output, boundary: "mtom-1524-hdr", leaveOpen: true);

        Should.Throw<IOException>(() => writer.OpenRootXmlStream());

        // Header failure must not permanently mark _rootStarted = true
        using (Stream root = writer.OpenRootXmlStream())
            root.Write("<ok/>"u8);
        writer.Complete();
        output.WrittenBytes.ShouldNotBeEmpty();
    }

    [Test]
    public void XmlMtomPackageWriter_UntrackedOpenRootStream_AbortsWithoutClosingBoundary()
    {
        using var output = new MemoryStream();
        Stream leakedRootRef;
        using (var writer = new XmlMtomPackageWriter(output, boundary: "mtom-1524-abort", leaveOpen: true))
        {
            leakedRootRef = writer.OpenRootXmlStream();
            // Do not dispose leakedRootRef and do not call Complete()
        }

        // The underlying XmlStreamBufferWriter was aborted & disposed by XmlMtomPackageWriter.Dispose()
        Should.Throw<ObjectDisposedException>(() => leakedRootRef.WriteByte((byte)'X'));
        Encoding.ASCII.GetString(output.ToArray()).ShouldNotContain("--mtom-1524-abort--");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlMtomPackageWriter_BrokenSeekSetter_DoesNotMaskPrimaryIOException(bool asyncWrite)
    {
        using var output = new MemoryStream();
        using var writer = new XmlMtomPackageWriter(output, boundary: "mtom-1524-mask", leaveOpen: true);
        string cid = writer.RegisterAttachment(new PrimaryReadFailureBrokenSeekStream(), "application/octet-stream");
        byte[] rootXml = Encoding.UTF8.GetBytes($"<Doc><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\"/></Doc>");

        if (asyncWrite)
        {
            await using Stream root = await writer.OpenRootXmlStreamAsync();
            await root.WriteAsync(rootXml);
            IOException ex = await Should.ThrowAsync<IOException>(async () => await writer.CompleteAsync());
            ex.Message.ShouldBe("primary-read-failure");
        }
        else
        {
            using (Stream root = writer.OpenRootXmlStream())
                root.Write(rootXml);
            IOException ex = Should.Throw<IOException>(() => writer.Complete());
            ex.Message.ShouldBe("primary-read-failure");
        }
    }

    private sealed class ThrowOnFirstRentPool : ArrayPool<byte>
    {
        public override byte[] Rent(int minimumLength) => throw new InvalidOperationException("simulated rent failure");
        public override void Return(byte[] array, bool clearArray = false) { }
    }

    private sealed class CountingArrayPool : ArrayPool<byte>
    {
        public int OutstandingRents { get; private set; }
        public List<byte[]> ReturnedBuffers { get; } = [];

        public override byte[] Rent(int minimumLength)
        {
            OutstandingRents++;
            return new byte[Math.Max(64, minimumLength)];
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            OutstandingRents--;
            if (clearArray) Array.Clear(array);
            ReturnedBuffers.Add(array);
        }
    }

    private sealed class FailOnceWriteStream : Stream
    {
        private bool _failed;
        private readonly MemoryStream _inner = new();
        public byte[] WrittenBytes => _inner.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_failed)
            {
                _failed = true;
                throw new IOException("simulated header write failure");
            }
            _inner.Write(buffer, offset, count);
        }
    }

    private sealed class PrimaryReadFailureBrokenSeekStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 16;
        public override long Position
        {
            get => 0;
            set => throw new IOException("secondary-seek-failure");
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("primary-read-failure");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(new IOException("primary-read-failure"));
        public override long Seek(long offset, SeekOrigin origin) => throw new IOException("secondary-seek-failure");
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
