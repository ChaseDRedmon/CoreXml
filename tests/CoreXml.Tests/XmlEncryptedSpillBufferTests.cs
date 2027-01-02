using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlEncryptedSpillBufferTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stx-spill-buf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task InMemoryMode_SupportsSpanLeaseReadStreamCopyAndToArray()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(512);
        using var buf = new XmlEncryptedSpillBuffer(inMemoryThresholdBytes: 1024, maxBytes: 4096);

        buf.Write(payload.AsSpan(0, 200));
        await buf.WriteAsync(payload.AsMemory(200, 150));
        using (Stream ws = buf.AsWriteStream(leaveOpen: true))
        {
            ws.Write(payload.AsSpan(350, 100));
            await ws.WriteAsync(payload.AsMemory(450));
        }

        buf.IsSpilledToDisk.ShouldBeFalse();
        buf.Length.ShouldBe(512);
        buf.RetainedMemoryBytes.ShouldBe(512);
        buf.DiskStagingBytes.ShouldBe(0);
        buf.SpillFilePath.ShouldBeNull();

        buf.TryGetWrittenSpan(out ReadOnlySpan<byte> span).ShouldBeTrue();
        span.ToArray().ShouldBe(payload);

        buf.TryLeaseWrittenMemory(out IMemoryOwner<byte>? lease).ShouldBeTrue();
        using (lease!)
            lease!.Memory.ToArray().ShouldBe(payload);

        using (IMemoryOwner<byte> directLease = buf.LeaseWrittenMemory())
            directLease.Memory.ToArray().ShouldBe(payload);

        buf.ToArray().ShouldBe(payload);

        using var syncCopy = new MemoryStream();
        buf.CopyTo(syncCopy);
        syncCopy.ToArray().ShouldBe(payload);

        using var asyncCopy = new MemoryStream();
        await buf.CopyToAsync(asyncCopy);
        asyncCopy.ToArray().ShouldBe(payload);

        using Stream rs = buf.OpenReadStream();
        buf.IsWriteCompleted.ShouldBeTrue();
        rs.CanSeek.ShouldBeTrue();
        rs.Length.ShouldBe(512);
        rs.Seek(100, SeekOrigin.Begin).ShouldBe(100);
        byte[] slice = new byte[64];
        rs.ReadExactly(slice);
        slice.ShouldBe(payload.AsSpan(100, 64).ToArray());

        Should.Throw<InvalidOperationException>(() => buf.Write([1]));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SpillOnThreshold_EncryptsOnDiskConfinesDirectoryAndDeletesOnDispose(bool asyncWrite)
    {
        string dir = CreateTempDir();
        string expectedDir = XmlPathConfinement.CanonicalizeRoot(dir, XmlSymlinkRootPolicy.ResolveCanonical).CanonicalPath!;
        try
        {
            byte[] marker = "PLAINTEXT-MARKER-MUST-NOT-HIT-DISK"u8.ToArray();
            byte[] payload = new byte[80_000];
            for (int i = 0; i < payload.Length; i += marker.Length)
            {
                int n = Math.Min(marker.Length, payload.Length - i);
                marker.AsSpan(0, n).CopyTo(payload.AsSpan(i, n));
            }

            string? spillPath;
            await using (var buf = new XmlEncryptedSpillBuffer(
                inMemoryThresholdBytes: 512,
                maxBytes: 128 * 1024,
                stagingDirectory: dir,
                filePrefix: "unit-spill"))
            {
                if (asyncWrite)
                {
                    await buf.WriteAsync(payload.AsMemory(0, 400));
                    buf.IsSpilledToDisk.ShouldBeFalse();
                    buf.RetainedMemoryBytes.ShouldBe(400);
                    buf.DiskStagingBytes.ShouldBe(0);

                    await buf.WriteAsync(payload.AsMemory(400));
                    await buf.CompleteWritingAsync();
                }
                else
                {
                    buf.Write(payload.AsSpan(0, 400));
                    buf.IsSpilledToDisk.ShouldBeFalse();
                    buf.Write(payload.AsSpan(400));
                    buf.CompleteWriting();
                }

                buf.IsSpilledToDisk.ShouldBeTrue();
                buf.RetainedMemoryBytes.ShouldBe(0);
                buf.DiskStagingBytes.ShouldBe(payload.Length);
                buf.Length.ShouldBe(payload.Length);
                buf.TryGetWrittenSpan(out _).ShouldBeFalse();
                buf.TryLeaseWrittenMemory(out _).ShouldBeFalse();
                Should.Throw<InvalidOperationException>(() => buf.LeaseWrittenMemory());

                spillPath = buf.SpillFilePath;
                spillPath.ShouldNotBeNull();
                Path.GetDirectoryName(spillPath).ShouldBe(expectedDir);
                File.Exists(spillPath).ShouldBeTrue();

                if (!OperatingSystem.IsWindows())
                {
                    UnixFileMode mode = File.GetUnixFileMode(spillPath);
                    mode.ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                byte[] rawCiphertext = buf.SpillFileForTesting!.ReadRawCiphertextForTesting();
                rawCiphertext.AsSpan().IndexOf(marker).ShouldBe(-1);

                buf.ToArray().ShouldBe(payload);

                using var copiedSync = new MemoryStream();
                buf.CopyTo(copiedSync);
                copiedSync.ToArray().ShouldBe(payload);

                using var copiedAsync = new MemoryStream();
                await buf.CopyToAsync(copiedAsync);
                copiedAsync.ToArray().ShouldBe(payload);
            }

            File.Exists(spillPath!).ShouldBeFalse();
            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void ThresholdZero_EmptyWriteDoesNotCreateFile_FirstNonEmptyWriteSpillsImmediately()
    {
        string dir = CreateTempDir();
        try
        {
            string? spillPath;
            using (var buf = new XmlEncryptedSpillBuffer(inMemoryThresholdBytes: 0, maxBytes: 1024, stagingDirectory: dir))
            {
                buf.Write([]);
                buf.IsSpilledToDisk.ShouldBeFalse();
                Directory.GetFiles(dir).ShouldBeEmpty();

                buf.Write("hello"u8);
                buf.IsSpilledToDisk.ShouldBeTrue();
                spillPath = buf.SpillFilePath;
                spillPath.ShouldNotBeNull();
                File.Exists(spillPath).ShouldBeTrue();
                buf.ToArray().ShouldBe("hello"u8.ToArray());
            }

            File.Exists(spillPath!).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task MaxBytes_ExactBoundarySucceeds_ExceedingThrowsWithoutMutatingOrSpilling()
    {
        string dir = CreateTempDir();
        try
        {
            using var buf = new XmlEncryptedSpillBuffer(inMemoryThresholdBytes: 10, maxBytes: 16, stagingDirectory: dir);
            buf.Write("0123456789"u8); // 10 bytes (in memory)
            buf.IsSpilledToDisk.ShouldBeFalse();

            // Writing 7 more bytes would reach 17 > 16: must throw MaxSizeExceeded without spilling or changing Length.
            XmlProcessingException ex = Should.Throw<XmlProcessingException>(() => buf.Write("ABCDEFG"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            buf.Length.ShouldBe(10);
            buf.IsSpilledToDisk.ShouldBeFalse();
            Directory.GetFiles(dir).ShouldBeEmpty();

            // Async overflow also must not mutate or spill.
            XmlProcessingException asyncEx = await Should.ThrowAsync<XmlProcessingException>(async () =>
                await buf.WriteAsync("ABCDEFG"u8.ToArray()));
            asyncEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            buf.Length.ShouldBe(10);
            buf.IsSpilledToDisk.ShouldBeFalse();
            Directory.GetFiles(dir).ShouldBeEmpty();

            // Exact remaining 6 bytes succeeds (and spills because 16 > 10).
            buf.Write("ABCDEF"u8);
            buf.Length.ShouldBe(16);
            buf.IsSpilledToDisk.ShouldBeTrue();
            Encoding.ASCII.GetString(buf.ToArray()).ShouldBe("0123456789ABCDEF");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void NoSpillMode_WhenThresholdEqualsMaxBytes_NeverCreatesTempFile()
    {
        string dir = CreateTempDir();
        try
        {
            using var buf = new XmlEncryptedSpillBuffer(inMemoryThresholdBytes: 32, maxBytes: 32, stagingDirectory: dir);
            buf.Write(new byte[32]);
            buf.IsSpilledToDisk.ShouldBeFalse();
            Directory.GetFiles(dir).ShouldBeEmpty();

            XmlProcessingException ex = Should.Throw<XmlProcessingException>(() => buf.Write([1]));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            buf.IsSpilledToDisk.ShouldBeFalse();
            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OpenReadStream_OutlivingOwnerDispose_RemainsReadableAndCleansUpWhenStreamDisposes(bool spilled)
    {
        string dir = CreateTempDir();
        try
        {
            var trackingPool = new TrackingArrayPool();
            byte[] payload = RandomNumberGenerator.GetBytes(spilled ? 70_000 : 256);
            int threshold = spilled ? 64 : 1024;

            string? spillPath;
            Stream readStream;
            using (var buf = new XmlEncryptedSpillBuffer(
                trackingPool,
                inMemoryThresholdBytes: threshold,
                maxBytes: 128 * 1024,
                stagingDirectory: dir,
                filePrefix: "lifetime",
                zeroBuffersOnDispose: true))
            {
                buf.Write(payload);
                buf.IsSpilledToDisk.ShouldBe(spilled);
                spillPath = buf.SpillFilePath;
                readStream = buf.OpenReadStream();
            }

            // Owner is already disposed, yet the opened stream MUST remain valid and readable!
            if (spilled)
                File.Exists(spillPath!).ShouldBeTrue();
            else
                trackingPool.OutstandingRents.ShouldBeGreaterThan(0);

            using (readStream)
            {
                using var ms = new MemoryStream();
                await readStream.CopyToAsync(ms);
                ms.ToArray().ShouldBe(payload);
            }

            // After stream disposes, temp file is deleted and all pooled buffers are zeroed and returned.
            if (spilled)
                File.Exists(spillPath!).ShouldBeFalse();
            trackingPool.OutstandingRents.ShouldBe(0);
            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class TrackingArrayPool : ArrayPool<byte>
    {
        public int OutstandingRents { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            OutstandingRents++;
            return new byte[Math.Max(64, minimumLength)];
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            OutstandingRents--;
            array.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);
        }
    }
}
