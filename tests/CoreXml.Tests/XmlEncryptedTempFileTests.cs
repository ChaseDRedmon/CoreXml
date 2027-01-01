using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using CoreXml.Mtom;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlEncryptedTempFileTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stx-enc-spill-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task RoundTrip_Empty_Small_ExactChunk_And_MultiChunk_Encrypts_On_Disk_And_Deletes_On_Dispose()
    {
        string dir = CreateTempDir();
        string expectedDir = XmlPathConfinement.CanonicalizeRoot(dir, XmlSymlinkRootPolicy.ResolveCanonical).CanonicalPath!;
        try
        {
            foreach (int size in new[] { 0, 128, 65_520, 65_536, 65_520 * 2, 200_000 })
            {
                byte[] payload = new byte[size];
                byte[] marker = Encoding.ASCII.GetBytes("PHI-PLAINTEXT-MARKER-SHOULD-NEVER-HIT-DISK");
                for (int i = 0; i < size; i += marker.Length)
                {
                    int copy = Math.Min(marker.Length, size - i);
                    marker.AsSpan(0, copy).CopyTo(payload.AsSpan(i, copy));
                }

                string path;
                using (var spill = new XmlEncryptedTempFile("test-spill", dir))
                {
                    path = spill.FilePath;
                    Path.GetDirectoryName(path).ShouldBe(expectedDir);
                    File.Exists(path).ShouldBeTrue();

                    // Exclusive lock: FileShare.None must block other writers.
                    ShouldlyTestExtensions.ShouldThrowExact<IOException>(() =>
                        new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite));

                    if (size > 0)
                    {
                        int half = size / 2;
                        spill.Write(payload.AsSpan(0, half));
                        await spill.WriteAsync(payload.AsMemory(half));
                    }

                    await spill.CompleteWritingAsync();
                    spill.Length.ShouldBe(size);

                    if (size > 0)
                    {
                        const int chunkPlaintextBytes = (64 * 1024) - 16;
                        int expectedChunks = (size + chunkPlaintextBytes - 1) / chunkPlaintextBytes;
                        byte[] raw = spill.ReadRawCiphertextForTesting();
                        raw.Length.ShouldBe(size + (expectedChunks * 16));
                        raw.AsSpan().IndexOf(marker).ShouldBe(-1);
                    }

                    spill.ToArray().ShouldBe(payload);

                    using (var copied = new MemoryStream())
                    {
                        await spill.CopyToAsync(copied);
                        copied.ToArray().ShouldBe(payload);
                    }

                    // Random-access seeking across chunk boundaries.
                    if (size > 70_000)
                    {
                        using Stream rs = spill.OpenReadStream();
                        rs.Seek(65_500, SeekOrigin.Begin).ShouldBe(65_500);
                        byte[] slice = new byte[100];
#pragma warning disable CA1835 // Intentionally exercising the byte[] ReadAsync override.
                        int read = await rs.ReadAsync(slice, 0, slice.Length);
#pragma warning restore CA1835
                        read.ShouldBe(100);
                        slice.ShouldBe(payload.AsSpan(65_500, 100).ToArray());

                        rs.Seek(-50, SeekOrigin.End).ShouldBe(size - 50);
                        byte[] tail = new byte[50];
                        rs.ReadExactly(tail);
                        tail.ShouldBe(payload.AsSpan(size - 50, 50).ToArray());
                    }
                }

                File.Exists(path).ShouldBeFalse();
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void ReadStream_Outliving_Owner_Dispose_Remains_Valid_And_Deletes_File_When_Reader_Disposes()
    {
        string dir = CreateTempDir();
        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(80_000);
            string path;
            Stream reader;

            using (var spill = new XmlEncryptedTempFile("test-lifetime", dir))
            {
                path = spill.FilePath;
                spill.Write(payload);
                reader = spill.OpenReadStream();
            }

            // Owner disposed, but reader still holds a refcount.
            File.Exists(path).ShouldBeTrue();
            using (var ms = new MemoryStream())
            {
                reader.CopyTo(ms);
                ms.ToArray().ShouldBe(payload);
            }

            reader.Dispose();
            File.Exists(path).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task MtomPackageReader_Spills_Encrypted_To_Configured_StagingDirectory_And_Zeros_Memory_On_Dispose()
    {
        string dir = CreateTempDir();
        try
        {
            byte[] bigPayload = new byte[150_000];
            byte[] secretMarker = Encoding.ASCII.GetBytes("MTOM-PHI-MARKER-DO-NOT-STORE-PLAINTEXT");
            for (int i = 0; i < bigPayload.Length; i += secretMarker.Length)
            {
                int copy = Math.Min(secretMarker.Length, bigPayload.Length - i);
                secretMarker.AsSpan(0, copy).CopyTo(bigPayload.AsSpan(i, copy));
            }
            byte[] smallPayload = Encoding.ASCII.GetBytes("SMALL-MTOM-IN-MEMORY-SECRET");

            const string boundary = "mtom-enc-boundary";
            string ct = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; start-info=\"application/xml\"; boundary=\"{boundary}\"";
            using var wire = new MemoryStream();
            wire.Write(Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-Type: application/xop+xml; charset=utf-8; type=\"application/xml\"\r\nContent-ID: <root@test>\r\n\r\n" +
                "<root xmlns:xop=\"http://www.w3.org/2004/08/xop/include\"><big><xop:Include href=\"cid:big@test\"/></big><small><xop:Include href=\"cid:small@test\"/></small></root>\r\n" +
                $"--{boundary}\r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: binary\r\nContent-ID: <big@test>\r\n\r\n"));
            wire.Write(bigPayload);
            wire.Write(Encoding.ASCII.GetBytes(
                $"\r\n--{boundary}\r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: binary\r\nContent-ID: <small@test>\r\n\r\n"));
            wire.Write(smallPayload);
            wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));
            wire.Position = 0;

            var limits = new XmlXopLimits
            {
                MaxInMemoryPartBytes = 1024,
                StagingDirectory = dir,
            };
            limits.Clone().StagingDirectory.ShouldBe(dir);

            ReadOnlyMemory<byte> smallMem;
            using (XmlMtomPackageReader pkg = await XmlMtomPackageReader.ReadAsync(wire, ct, limits))
            {
                string[] files = Directory.GetFiles(dir);
                files.Length.ShouldBe(1);

                pkg.Resolver.TryOpenAttachment("big@test", out Stream? bigStream).ShouldBeTrue();
                using (bigStream)
                using (var readMs = new MemoryStream())
                {
                    await bigStream!.CopyToAsync(readMs);
                    readMs.ToArray().ShouldBe(bigPayload);
                }

                pkg.Resolver.TryReadAttachmentBytes("small@test", out smallMem).ShouldBeTrue();
                smallMem.ToArray().ShouldBe(smallPayload);
            }

            Directory.GetFiles(dir).ShouldBeEmpty();
            foreach (byte b in smallMem.Span)
                b.ShouldBe((byte)0, "Expected in-memory MTOM attachment bytes to be zeroed on package Dispose().");

            // In-memory attachment streams returned by TryOpenAttachment remain readable after package Dispose()
            // and are zeroed once the returned stream itself is disposed.
            wire.Position = 0;
            Stream? keptOpen = null;
            ReadOnlyMemory<byte> smallMem2;
            using (XmlMtomPackageReader pkg2 = await XmlMtomPackageReader.ReadAsync(wire, ct, limits))
            {
                pkg2.Resolver.TryReadAttachmentBytes("small@test", out smallMem2).ShouldBeTrue();
                pkg2.Resolver.TryOpenAttachment("small@test", out keptOpen).ShouldBeTrue();
            }
            keptOpen.ShouldNotBeNull();
            smallMem2.ToArray().ShouldBe(smallPayload);
            using (keptOpen)
            {
                using var copy = new MemoryStream();
                await keptOpen!.CopyToAsync(copy);
                copy.ToArray().ShouldBe(smallPayload);
            }
            foreach (byte b in smallMem2.Span)
                b.ShouldBe((byte)0, "Expected in-memory MTOM attachment bytes to be zeroed after TryOpenAttachment stream Dispose().");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Constructor_Rejects_Invalid_Prefix_And_CompleteWritingAsync_Canceled_Faults_Cleanly()
    {
        string dir = CreateTempDir();
        try
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("../escape", dir));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("sub/dir", dir));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("..", dir));

            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();
            string path;
            using (var spill = new XmlEncryptedTempFile("cancel-test", dir))
            {
                path = spill.FilePath;
                spill.Write(RandomNumberGenerator.GetBytes(1024));
                await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () =>
                    await spill.CompleteWritingAsync(cts.Token));

                // Subsequent CompleteWriting / OpenReadStream after cancellation before flush stays consistent and cleans up.
                spill.ToArray().Length.ShouldBe(1024);
            }
            File.Exists(path).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task WriteFromAsync_And_LeaseWrittenMemory_ZeroCopy_And_DeferredZeroing()
    {
        string dir = CreateTempDir();
        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(150_000);
            using var pooled = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
            payload.CopyTo(pooled.GetSpan(payload.Length));
            pooled.Advance(payload.Length);

            using (var spill = new XmlEncryptedTempFile("test-writefrom", dir))
            {
                await spill.WriteFromAsync(pooled);
                await spill.CompleteWritingAsync();
                spill.ToArray().ShouldBe(payload);
            }

            // WriteToAsync streams written bytes without intermediate copies.
            using (var dest = new MemoryStream())
            {
                await pooled.WriteToAsync(dest);
                dest.ToArray().ShouldBe(payload);
            }

            // Empty writer lease returns an array-backed empty memory segment (non-null ArraySegment.Array).
            using (var empty = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true))
            using (IMemoryOwner<byte> emptyLease = empty.LeaseWrittenMemory())
            {
                MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)emptyLease.Memory, out ArraySegment<byte> emptySeg).ShouldBeTrue();
                emptySeg.Array.ShouldNotBeNull();
                emptySeg.Count.ShouldBe(0);
            }

            // Active lease defers zeroing/pool return when writer is disposed first, then zeroes on lease disposal.
            byte[]? backing;
            IMemoryOwner<byte> lease;
            using (var shortLived = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true))
            {
                byte[] secret = Encoding.ASCII.GetBytes("LEASE-SECRET-PAYLOAD-1234567890");
                secret.CopyTo(shortLived.GetSpan(secret.Length));
                shortLived.Advance(secret.Length);
                lease = shortLived.LeaseWrittenMemory();
                MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)lease.Memory, out ArraySegment<byte> seg).ShouldBeTrue();
                backing = seg.Array;
                backing.ShouldNotBeNull();
                lease.Memory.ToArray().ShouldBe(secret);
            }

            // Writer is disposed, but lease still holds the bytes intact.
            lease.Memory.Span.StartsWith("LEASE-SECRET-PAYLOAD-1234567890"u8).ShouldBeTrue();
            lease.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = lease.Memory);
            foreach (byte b in backing!.AsSpan(0, 31))
                b.ShouldBe((byte)0);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void ZeroingMemoryPool_Zeros_Rented_Buffer_On_Dispose()
    {
        IMemoryOwner<byte> owner = XmlZeroingMemoryPool.Shared.Rent(128);
        MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)owner.Memory, out ArraySegment<byte> seg).ShouldBeTrue();
        seg.Array.ShouldNotBeNull();
        owner.Memory.Span[..16].Fill(0xAB);
        owner.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = owner.Memory);
        foreach (byte b in seg.Array!.AsSpan(0, 16))
            b.ShouldBe((byte)0);
    }

    [Test]
    public async Task CorruptTruncatedAndSwappedChunks_FailClosedWithExpectedExceptions_AndZeroAllBuffers()
    {
        const int chunkPlaintextBytes = (64 * 1024) - 16; // 65_520
        const int chunkRecordBytes = 64 * 1024;           // 65_536
        string dir = CreateTempDir();
        try
        {
            var pool = new CanaryArrayPool();
            byte[] payload = RandomNumberGenerator.GetBytes(chunkPlaintextBytes * 2);

            using (var spill = new XmlEncryptedTempFile("tamper-test", dir, pool))
            {
                await spill.WriteAsync(payload);
                await spill.CompleteWritingAsync();
                byte[] originalRaw = spill.ReadRawCiphertextForTesting();
                originalRaw.Length.ShouldBe(chunkRecordBytes * 2);

                // 1. Truncated file on disk -> EndOfStreamException
                spill.WriteRawCiphertextForTesting(originalRaw.AsSpan(0, originalRaw.Length - 10));
                ShouldlyTestExtensions.ShouldThrowExact<EndOfStreamException>(() => spill.ToArray());

                // 2. Flipped ciphertext byte in chunk 0 -> AuthenticationTagMismatchException
                byte[] flippedCipher = originalRaw.ToArray();
                flippedCipher[128] ^= 0xFF;
                spill.WriteRawCiphertextForTesting(flippedCipher);
                ShouldlyTestExtensions.ShouldThrowExact<AuthenticationTagMismatchException>(() => spill.ToArray());

                // 3. Flipped GCM tag byte in chunk 0 -> AuthenticationTagMismatchException
                byte[] flippedTag = originalRaw.ToArray();
                flippedTag[chunkPlaintextBytes + 5] ^= 0x01;
                spill.WriteRawCiphertextForTesting(flippedTag);
                ShouldlyTestExtensions.ShouldThrowExact<AuthenticationTagMismatchException>(() => spill.ToArray());

                // 4. Swapped chunk 0 <-> chunk 1 (equal record lengths) -> AuthenticationTagMismatchException via AAD/nonce chunk-index binding
                byte[] swapped = new byte[originalRaw.Length];
                originalRaw.AsSpan(chunkRecordBytes, chunkRecordBytes).CopyTo(swapped.AsSpan(0, chunkRecordBytes));
                originalRaw.AsSpan(0, chunkRecordBytes).CopyTo(swapped.AsSpan(chunkRecordBytes, chunkRecordBytes));
                spill.WriteRawCiphertextForTesting(swapped);
                ShouldlyTestExtensions.ShouldThrowExact<AuthenticationTagMismatchException>(() => spill.ToArray());

                // Verify async read stream also fails closed on swapped chunks
                using (Stream rs = spill.OpenReadStream())
                {
                    byte[] sink = new byte[128];
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<AuthenticationTagMismatchException>(async () =>
                        await rs.ReadExactlyAsync(sink));
                }
            }

            pool.TotalRents.ShouldBeGreaterThan(0);
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task CanaryArrayPool_MultiChunkBoundarySizesAndCanceledWrite_NeverLeaksStaleTailOrBuffers()
    {
        string dir = CreateTempDir();
        try
        {
            foreach (int size in new[] { 65_520, 65_536 })
            {
                var pool = new CanaryArrayPool();
                byte[] payload = RandomNumberGenerator.GetBytes(size);
                using (var spill = new XmlEncryptedTempFile("canary-boundary", dir, pool))
                {
                    await spill.WriteAsync(payload);
                    await spill.CompleteWritingAsync();

                    byte[] roundTripped = spill.ToArray();
                    roundTripped.ShouldBe(payload);
                    roundTripped.AsSpan().IndexOf(pool.CanaryPattern[..10]).ShouldBe(-1);

                    using var copyMs = new MemoryStream();
                    await spill.CopyToAsync(copyMs);
                    copyMs.ToArray().ShouldBe(payload);
                }

                pool.TotalRents.ShouldBeGreaterThan(0);
                pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
            }

            // Canceled CompleteWritingAsync still scrubs and returns all pooled buffers on Dispose.
            var cancelPool = new CanaryArrayPool();
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();
            using (var spill = new XmlEncryptedTempFile("canary-cancel", dir, cancelPool))
            {
                spill.Write(Encoding.ASCII.GetBytes("SECRET_CANCELED_SPILL_PAYLOAD"));
                await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () =>
                    await spill.CompleteWritingAsync(cts.Token));
            }

            cancelPool.TotalRents.ShouldBeGreaterThan(0);
            cancelPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void StagingDirectory_Confinement_RejectsUncDeviceControlCharsAndDanglingSymlink_AllowsNestedAndValidSymlinkRoot()
    {
        string[] rejectedPaths =
        [
            @"\\server\share\corexml-secret-unc",
            "//server/share/corexml-secret-unc2",
            @"\\.\NUL",
            "bad\0secret-dir",
            "bad\nsecret-dir",
        ];

        foreach (string badPath in rejectedPaths)
        {
            ArgumentException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("confine", badPath));
            ex.Message.ShouldNotContain("corexml-secret");
            ex.Message.ShouldNotContain("secret-dir");
        }

        string root = CreateTempDir();
        try
        {
            // Non-existent nested subdirectory is created cleanly
            string nested = Path.Combine(root, "sub", "nested");
            using (var spill = new XmlEncryptedTempFile("nested-ok", nested))
            {
                spill.Write("ok"u8);
                spill.CompleteWriting();
                spill.ToArray().ShouldBe("ok"u8.ToArray());
            }

            // Symlink tests on Unix (mirrors macOS /var -> /private/var ancestor symlink handling)
            if (!OperatingSystem.IsWindows())
            {
                string realTarget = Path.Combine(root, "real-target");
                Directory.CreateDirectory(realTarget);
                string linkDir = Path.Combine(root, "sym-link");
                Directory.CreateSymbolicLink(linkDir, realTarget);
                string viaSymlinkNested = Path.Combine(linkDir, "child");

                using (var spill = new XmlEncryptedTempFile("sym-ok", viaSymlinkNested))
                {
                    spill.Write("sym"u8);
                    spill.CompleteWriting();
                    spill.ToArray().ShouldBe("sym"u8.ToArray());
                }

                string danglingLink = Path.Combine(root, "dangling-link");
                Directory.CreateSymbolicLink(danglingLink, Path.Combine(root, "does-not-exist-target"));
                ArgumentException symEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("sym-bad", danglingLink));
                symEx.Message.ShouldNotContain("dangling-link");

                string loopA = Path.Combine(root, "loop-a");
                string loopB = Path.Combine(root, "loop-b");
                Directory.CreateSymbolicLink(loopA, loopB);
                Directory.CreateSymbolicLink(loopB, loopA);
                ArgumentException loopEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("sym-loop", loopA));
                loopEx.Message.ShouldNotContain("loop-a");

                string existingFile = Path.Combine(root, "existing-file.txt");
                File.WriteAllText(existingFile, "x");
                string fileLink = Path.Combine(root, "sym-file-link");
                File.CreateSymbolicLink(fileLink, existingFile);
                ArgumentException fileLinkEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlEncryptedTempFile("sym-file", fileLink));
                fileLinkEx.Message.ShouldNotContain("sym-file-link");
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
