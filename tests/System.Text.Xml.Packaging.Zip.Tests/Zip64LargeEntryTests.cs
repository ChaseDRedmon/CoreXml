using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Packaging.Zip.Tests;

public sealed class Zip64LargeEntryTests
{
    private const ushort VersionNeededZip64 = 45;
    private const ushort FlagDataDescriptor = 0x0008;
    private const ushort FlagUtf8 = 0x0800;
    private const uint LocalFileHeaderSignature = 0x04034B50u;
    private const uint DataDescriptorSignature = 0x08074B50u;
    private const uint CentralDirectoryHeaderSignature = 0x02014B50u;

    [Fact]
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
                    expectedLargeCrc = Crc32Helper.Update(expectedLargeCrc, slice);
                    remaining -= n;
                }
            }

            writer.AddEntry("after.txt", secondPayload, CompressionLevel.NoCompression);
        }

        // Verify LFH of big.bin: VersionNeeded=45, FlagDataDescriptor set in LFH.
        byte[] lfh = sparse.ReadSlice(0, 30);
        Assert.Equal(LocalFileHeaderSignature, BinaryPrimitives.ReadUInt32LittleEndian(lfh.AsSpan(0, 4)));
        Assert.Equal(VersionNeededZip64, BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(4, 2)));
        ushort lfhFlags = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(6, 2));
        Assert.Equal(FlagUtf8 | FlagDataDescriptor, lfhFlags);
        ushort lfhNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(26, 2));
        ushort lfhExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(28, 2));
        Assert.Equal(0, lfhExtraLen);

        // Verify 24-byte ZIP64 Data Descriptor immediately after big.bin payload.
        long ddOffset = 30 + lfhNameLen + largeSize;
        byte[] dd = sparse.ReadSlice(ddOffset, 24);
        Assert.Equal(DataDescriptorSignature, BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(0, 4)));
        Assert.Equal(expectedLargeCrc, BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(4, 4)));
        Assert.Equal((ulong)largeSize, BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(8, 8)));
        Assert.Equal((ulong)largeSize, BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(16, 8)));

        // Verify CD entry 0 flags/version/sentinels match LFH and data descriptor.
        long secondLfhOffset = ddOffset + 24;
        byte[] secondLfh = sparse.ReadSlice(secondLfhOffset, 30);
        Assert.Equal(LocalFileHeaderSignature, BinaryPrimitives.ReadUInt32LittleEndian(secondLfh.AsSpan(0, 4)));
        Assert.Equal(VersionNeededZip64, BinaryPrimitives.ReadUInt16LittleEndian(secondLfh.AsSpan(4, 2)));
        ushort secondNameLen = BinaryPrimitives.ReadUInt16LittleEndian(secondLfh.AsSpan(26, 2));

        long cdOffset = secondLfhOffset + 30 + secondNameLen + secondPayload.Length;
        byte[] cd0 = sparse.ReadSlice(cdOffset, 46);
        Assert.Equal(CentralDirectoryHeaderSignature, BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(0, 4)));
        Assert.Equal(VersionNeededZip64, BinaryPrimitives.ReadUInt16LittleEndian(cd0.AsSpan(6, 2)));
        Assert.Equal(lfhFlags, BinaryPrimitives.ReadUInt16LittleEndian(cd0.AsSpan(8, 2)));
        Assert.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(20, 4)));
        Assert.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(cd0.AsSpan(24, 4)));

        // Round-trip validation with XmlZipPackageReader (ZipHeaderInspector).
        sparse.Position = 0;
        using (var reader = XmlZipPackageReader.Open(sparse, leaveOpen: true))
        {
            Assert.Equal(2, reader.Entries.Count);

            XmlZipEntryInfo big = reader.Entries[0];
            Assert.Equal("big.bin", big.NormalizedPath);
            Assert.Equal(largeSize, big.CompressedLength);
            Assert.Equal(largeSize, big.UncompressedLength);
            Assert.Equal(0, big.LocalHeaderOffset);
            Assert.Equal(expectedLargeCrc, big.Crc32);
            Assert.NotEqual(0, big.GeneralPurposeBitFlag & FlagDataDescriptor);
            Assert.NotEqual(0, big.LocalGeneralPurposeBitFlag & FlagDataDescriptor);

            XmlZipEntryInfo after = reader.Entries[1];
            Assert.Equal("after.txt", after.NormalizedPath);
            Assert.Equal(secondLfhOffset, after.LocalHeaderOffset);
            Assert.Equal(secondPayload, reader.ReadEntryBytes("after.txt"));
        }

        // Round-trip validation with BCL System.IO.Compression.ZipArchive.
        sparse.Position = 0;
        using (var bcl = new ZipArchive(sparse, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(2, bcl.Entries.Count);
            ZipArchiveEntry bclBig = bcl.Entries[0];
            Assert.Equal("big.bin", bclBig.FullName);
            Assert.Equal(largeSize, bclBig.Length);
            Assert.Equal(largeSize, bclBig.CompressedLength);

            ZipArchiveEntry bclAfter = bcl.Entries[1];
            Assert.Equal("after.txt", bclAfter.FullName);
            using Stream afterStream = bclAfter.Open();
            using var ms = new MemoryStream();
            afterStream.CopyTo(ms);
            Assert.Equal(secondPayload, ms.ToArray());
        }
    }

    [Fact]
    public void NonSeekable_EntryOver4GiB_Writes24ByteZip64DataDescriptor()
    {
        const long largeSize = (long)uint.MaxValue + 3;
        var backing = new SparseVirtualStream(canSeek: true);
        var nonSeek = new NonSeekableStream(backing);

        byte[] zeroChunk = new byte[1024 * 1024];
        uint expectedCrc = 0;

        using (var writer = XmlZipPackageWriter.Create(nonSeek, leaveOpen: true))
        {
            using Stream largeEntry = writer.OpenEntryStream("streamed.bin", CompressionLevel.NoCompression);
            long remaining = largeSize;
            while (remaining > 0)
            {
                int n = (int)Math.Min(remaining, zeroChunk.Length);
                ReadOnlySpan<byte> slice = zeroChunk.AsSpan(0, n);
                largeEntry.Write(slice);
                expectedCrc = Crc32Helper.Update(expectedCrc, slice);
                remaining -= n;
            }
        }

        byte[] lfh = backing.ReadSlice(0, 30);
        ushort lfhNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(26, 2));
        Assert.Equal(FlagUtf8 | FlagDataDescriptor, BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(6, 2)));

        long ddOffset = 30 + lfhNameLen + largeSize;
        byte[] dd = backing.ReadSlice(ddOffset, 24);
        Assert.Equal(DataDescriptorSignature, BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(0, 4)));
        Assert.Equal(expectedCrc, BinaryPrimitives.ReadUInt32LittleEndian(dd.AsSpan(4, 4)));
        Assert.Equal((ulong)largeSize, BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(8, 8)));
        Assert.Equal((ulong)largeSize, BinaryPrimitives.ReadUInt64LittleEndian(dd.AsSpan(16, 8)));

        backing.Position = 0;
        using (var reader = XmlZipPackageReader.Open(backing, leaveOpen: true))
        {
            Assert.Single(reader.Entries);
            XmlZipEntryInfo entry = reader.Entries[0];
            Assert.Equal("streamed.bin", entry.NormalizedPath);
            Assert.Equal(largeSize, entry.CompressedLength);
            Assert.Equal(largeSize, entry.UncompressedLength);
            Assert.Equal(expectedCrc, entry.Crc32);
            Assert.NotEqual(0, entry.GeneralPurposeBitFlag & FlagDataDescriptor);
        }

        backing.Position = 0;
        using (var bcl = new ZipArchive(backing, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Single(bcl.Entries);
            Assert.Equal("streamed.bin", bcl.Entries[0].FullName);
            Assert.Equal(largeSize, bcl.Entries[0].Length);
            Assert.Equal(largeSize, bcl.Entries[0].CompressedLength);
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
