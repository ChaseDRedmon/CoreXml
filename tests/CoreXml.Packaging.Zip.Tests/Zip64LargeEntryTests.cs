using System.Buffers.Binary;
using System.IO.Compression;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class Zip64LargeEntryTests
{
    private const ushort VersionNeededZip64 = 45;
    private const ushort FlagDataDescriptor = 0x0008;
    private const ushort FlagUtf8 = 0x0800;
    private const uint LocalFileHeaderSignature = 0x04034B50u;
    private const uint DataDescriptorSignature = 0x08074B50u;
    private const uint CentralDirectoryHeaderSignature = 0x02014B50u;

    [Test]
    public void Seekable_EntryOver4GiB_AndSecondEntryPast4GiB_WritesValidZip64Metadata()
    {
        // Slightly over 4 GiB without allocating 4 GiB in RAM or on disk.
        const long largeSize = (long)uint.MaxValue + 17;
        byte[] secondPayload = "second-entry-after-4gib"u8.ToArray();
        var sparse = new SparseVirtualStream(canSeek: true);

        byte[] zeroChunk = new byte[1024 * 1024]; // 1 MiB reused chunk
        uint expectedLargeCrc = 0;

        using (var writer = XmlZipPackageWriter.Create(sparse, leaveOpen: true))
        {
            using (Stream largeEntry = writer.OpenEntryStream("big.bin", CompressionLevel.NoCompression))
            {
                long remaining = largeSize;
                while (remaining > 0)
                {
                    int n = (int)Math.Min(remaining, zeroChunk.Length);
                    ReadOnlySpan<byte> slice = zeroChunk.AsSpan(0, n);
                    largeEntry.Write(slice);
                    expectedLargeCrc = CoreXml.Internal.XmlCrc32.Update(expectedLargeCrc, slice);
                    remaining -= n;
                }
            }

            writer.AddEntry("after.txt", secondPayload, CompressionLevel.NoCompression);
            writer.Finish();
        }

        // Verify LFH of big.bin: VersionNeeded=45, FlagDataDescriptor set in LFH.
        byte[] lfh = sparse.ReadSlice(0, 30);
        BinaryPrimitives.ReadUInt32LittleEndian(lfh.AsSpan(0, 4)).ShouldBe(LocalFileHeaderSignature);
        BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(4, 2)).ShouldBe(VersionNeededZip64);
        ushort lfhFlags = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(6, 2));
        lfhFlags.ShouldBe((ushort)(FlagUtf8 | FlagDataDescriptor));
        ushort lfhNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(26, 2));
        ushort lfhExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(28, 2));
        lfhExtraLen.ShouldBe((ushort)0);

        // Verify 24-byte ZIP64 Data Descriptor immediately after big.bin payload.
        long ddOffset = 30 + lfhNameLen + largeSize;
        byte[] dd = sparse.ReadSlice(ddOffset, 24);
        BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(0, 4)).ShouldBe(DataDescriptorSignature);
        BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(4, 4)).ShouldBe(expectedLargeCrc);
        BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(8, 8)).ShouldBe((ulong)largeSize);
        BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(16, 8)).ShouldBe((ulong)largeSize);

        // Verify CD entry 0 flags/version/sentinels match LFH and data descriptor.
        long secondLfhOffset = ddOffset + 24;
        byte[] secondLfh = sparse.ReadSlice(secondLfhOffset, 30);
        BinaryPrimitives.ReadUInt32LittleEndian(secondLfh.AsSpan(0, 4)).ShouldBe(LocalFileHeaderSignature);
        BinaryPrimitives.ReadUInt16LittleEndian(secondLfh.AsSpan(4, 2)).ShouldBe(VersionNeededZip64);
        ushort secondNameLen = BinaryPrimitives.ReadUInt16LittleEndian(secondLfh.AsSpan(26, 2));

        long cdOffset = secondLfhOffset + 30 + secondNameLen + secondPayload.Length;
        byte[] cd0 = sparse.ReadSlice(cdOffset, 46);
        BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(0, 4)).ShouldBe(CentralDirectoryHeaderSignature);
        BinaryPrimitives.ReadUInt16LittleEndian(cd0.AsSpan(6, 2)).ShouldBe(VersionNeededZip64);
        BinaryPrimitives.ReadUInt16LittleEndian(cd0.AsSpan(8, 2)).ShouldBe(lfhFlags);
        BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(20, 4)).ShouldBe(uint.MaxValue);
        BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(24, 4)).ShouldBe(uint.MaxValue);

        // Round-trip validation with XmlZipPackageReader (ZipHeaderInspector).
        sparse.Position = 0;
        using (var reader = XmlZipPackageReader.Open(sparse, leaveOpen: true))
        {
            reader.Entries.Count.ShouldBe(2);

            XmlZipEntryInfo big = reader.Entries[0];
            big.NormalizedPath.ShouldBe("big.bin");
            big.CompressedLength.ShouldBe(largeSize);
            big.UncompressedLength.ShouldBe(largeSize);
            big.LocalHeaderOffset.ShouldBe(0);
            big.Crc32.ShouldBe(expectedLargeCrc);
            (big.GeneralPurposeBitFlag & FlagDataDescriptor).ShouldNotBe(0);
            (big.LocalGeneralPurposeBitFlag & FlagDataDescriptor).ShouldNotBe(0);

            XmlZipEntryInfo after = reader.Entries[1];
            after.NormalizedPath.ShouldBe("after.txt");
            after.LocalHeaderOffset.ShouldBe(secondLfhOffset);
            reader.ReadEntryBytes("after.txt").ShouldBe(secondPayload);
        }

        // Round-trip validation with BCL System.IO.Compression.ZipArchive.
        sparse.Position = 0;
        using (var bcl = new ZipArchive(sparse, ZipArchiveMode.Read, leaveOpen: true))
        {
            bcl.Entries.Count.ShouldBe(2);
            ZipArchiveEntry bclBig = bcl.Entries[0];
            bclBig.FullName.ShouldBe("big.bin");
            bclBig.Length.ShouldBe(largeSize);
            bclBig.CompressedLength.ShouldBe(largeSize);

            ZipArchiveEntry bclAfter = bcl.Entries[1];
            bclAfter.FullName.ShouldBe("after.txt");
            using Stream afterStream = bclAfter.Open();
            using var ms = new MemoryStream();
            afterStream.CopyTo(ms);
            ms.ToArray().ShouldBe(secondPayload);
        }
    }

    [Test]
    public void NonSeekable_EntryOver4GiB_Writes24ByteZip64DataDescriptor()
    {
        const long largeSize = (long)uint.MaxValue + 3;
        var backing = new SparseVirtualStream(canSeek: true);
        var nonSeek = new NonSeekableStream(backing);

        byte[] zeroChunk = new byte[1024 * 1024];
        uint expectedCrc = 0;

        using (var writer = XmlZipPackageWriter.Create(nonSeek, leaveOpen: true))
        {
            using (Stream largeEntry = writer.OpenEntryStream("streamed.bin", CompressionLevel.NoCompression))
            {
                long remaining = largeSize;
                while (remaining > 0)
                {
                    int n = (int)Math.Min(remaining, zeroChunk.Length);
                    ReadOnlySpan<byte> slice = zeroChunk.AsSpan(0, n);
                    largeEntry.Write(slice);
                    expectedCrc = CoreXml.Internal.XmlCrc32.Update(expectedCrc, slice);
                    remaining -= n;
                }
            }
            writer.Finish();
        }

        byte[] lfh = backing.ReadSlice(0, 30);
        ushort lfhNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(26, 2));
        BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(6, 2)).ShouldBe((ushort)(FlagUtf8 | FlagDataDescriptor));

        long ddOffset = 30 + lfhNameLen + largeSize;
        byte[] dd = backing.ReadSlice(ddOffset, 24);
        BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(0, 4)).ShouldBe(DataDescriptorSignature);
        BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(4, 4)).ShouldBe(expectedCrc);
        BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(8, 8)).ShouldBe((ulong)largeSize);
        BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(16, 8)).ShouldBe((ulong)largeSize);

        backing.Position = 0;
        using (var reader = XmlZipPackageReader.Open(backing, leaveOpen: true))
        {
            reader.Entries.ShouldHaveSingleItem();
            XmlZipEntryInfo entry = reader.Entries[0];
            entry.NormalizedPath.ShouldBe("streamed.bin");
            entry.CompressedLength.ShouldBe(largeSize);
            entry.UncompressedLength.ShouldBe(largeSize);
            entry.Crc32.ShouldBe(expectedCrc);
            (entry.GeneralPurposeBitFlag & FlagDataDescriptor).ShouldNotBe(0);
        }

        backing.Position = 0;
        using (var bcl = new ZipArchive(backing, ZipArchiveMode.Read, leaveOpen: true))
        {
            bcl.Entries.ShouldHaveSingleItem();
            bcl.Entries[0].FullName.ShouldBe("streamed.bin");
            bcl.Entries[0].Length.ShouldBe(largeSize);
            bcl.Entries[0].CompressedLength.ShouldBe(largeSize);
        }
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }

    /// <summary>
    /// Minimal sparse virtual stream that stores only non-zero byte writes (plus small metadata ranges)
    /// so >4 GiB ZIP64 structures can be tested deterministically with ~1 MiB RAM and 0 disk.
    /// </summary>
    private sealed class SparseVirtualStream(bool canSeek) : Stream
    {
        private readonly List<(long Offset, byte[] Data)> _segments = [];
        private long _position;
        private long _length;

        public override bool CanRead => true;
        public override bool CanSeek => canSeek;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public byte[] ReadSlice(long offset, int count)
        {
            byte[] buf = new byte[count];
            long saved = _position;
            _position = offset;
            int total = 0;
            while (total < count)
            {
                int r = Read(buf, total, count - total);
                if (r == 0)
                    break;
                total += r;
            }
            _position = saved;
            return buf;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.IsEmpty)
                return;

            // Skip storing large all-zero payload blocks (reads return zero by default).
            if (buffer.Length >= 4096 && !buffer.ContainsAnyExcept((byte)0))
            {
                _position += buffer.Length;
                if (_position > _length)
                    _length = _position;
                return;
            }

            long start = _position;
            _segments.Add((start, buffer.ToArray()));
            _position += buffer.Length;
            if (_position > _length)
                _length = _position;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position >= _length || buffer.IsEmpty)
                return 0;

            int toRead = (int)Math.Min(buffer.Length, _length - _position);
            Span<byte> dest = buffer[..toRead];
            dest.Clear();

            long end = _position + toRead;
            // Replay overlapping segments in write order so later patches win.
            foreach ((long segStart, byte[] data) in _segments)
            {
                long segEnd = segStart + data.Length;
                if (segEnd <= _position || segStart >= end)
                    continue;

                long copyStart = Math.Max(segStart, _position);
                long copyEnd = Math.Min(segEnd, end);
                int srcOff = (int)(copyStart - segStart);
                int dstOff = (int)(copyStart - _position);
                int len = (int)(copyEnd - copyStart);
                data.AsSpan(srcOff, len).CopyTo(dest.Slice(dstOff, len));
            }

            _position += toRead;
            return toRead;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0)
                throw new IOException("Negative seek position.");
            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
