using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Packaging.Zip.Tests;

public sealed class ZipSecurityAndLimitsTests
{
    [Theory]
    [InlineData("../evil.xml")]
    [InlineData("a/../../evil.xml")]
    [InlineData("/leading/slash.xml")]
    [InlineData("back\\slash.xml")]
    [InlineData("C:drive.xml")]
    [InlineData("c:/drive.xml")]
    [InlineData("ctrl\x01char.xml")]
    [InlineData("double//slash.xml")]
    [InlineData("dot/./seg.xml")]
    public void Reader_RejectsUnsafeEntryPaths(string badPath)
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry(badPath, "hello"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        Assert.Equal(XmlZipPackageFailureKind.InvalidPath, ex.FailureKind);
    }

    [Fact]
    public void Reader_RejectsUnixSymlinkModeBits()
    {
        const uint symlinkExternalAttrs = 0xA1FF0000u; // S_IFLNK (0xA000) | 0777
        const ushort unixVersionMadeBy = (3 << 8) | 20;
        byte[] zipBytes = BuildRawZipWithSingleEntry("link.xml", "target.xml"u8.ToArray(), method: 0, externalAttrs: symlinkExternalAttrs, versionMadeBy: unixVersionMadeBy);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        Assert.Equal(XmlZipPackageFailureKind.SymlinkEntry, ex.FailureKind);
    }

    [Fact]
    public void Reader_RejectsDuplicateAndAsciiCaseCollidingEntries()
    {
        byte[] dupZip = BuildRawZipWithEntries([("a/item.xml", "1"u8.ToArray()), ("a/item.xml", "2"u8.ToArray())]);
        using (var ms = new MemoryStream(dupZip))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.DuplicateEntry, ex.FailureKind);
        }

        byte[] caseZip = BuildRawZipWithEntries([("a/Item.xml", "1"u8.ToArray()), ("a/item.xml", "2"u8.ToArray())]);
        using (var ms = new MemoryStream(caseZip))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.CaseCollision, ex.FailureKind);
        }
    }

    [Theory]
    [InlineData("embedded.zip")]
    [InlineData("docs/nested.docx")]
    [InlineData("sheets/child.xlsx")]
    [InlineData("books/sub.epub")]
    public void Reader_RejectsNestedArchivesByDefault_AllowsWhenOptedIn(string nestedName)
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry(nestedName, "PK\x03\x04"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        using (var ms = new MemoryStream(zipBytes))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.NestedArchive, ex.FailureKind);
        }

        using (var ms = new MemoryStream(zipBytes))
        {
            var limits = new XmlZipPackageLimits { AllowNestedArchives = true };
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
            Assert.True(reader.EntryExists(nestedName));
        }
    }

    [Fact]
    public void Reader_RejectsMaxEntriesExceeded()
    {
        byte[] zipBytes = BuildRawZipWithEntries([("a.xml", "<a/>"u8.ToArray()), ("b.xml", "<b/>"u8.ToArray()), ("c.xml", "<c/>"u8.ToArray())]);
        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntries = 2 };
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, limits));
        Assert.Equal(XmlZipPackageFailureKind.MaxEntriesExceeded, ex.FailureKind);
    }

    [Fact]
    public void Reader_EnforcesMaxEntryBytes_EvenWithSpoofedTinyHeaderSize()
    {
        byte[] payload = new byte[128 * 1024]; // 128 KiB zeros
        byte[] compressed = Deflate(payload);
        // Spoof header uncompressed size as 10 bytes!
        byte[] zipBytes = BuildRawZipWithSingleEntry("bomb.xml", compressed, method: 8, externalAttrs: 0, versionMadeBy: 20, spoofedUncompressedSize: 10);

        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 32 * 1024, MaxCompressionRatio = 10_000.0 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        Assert.Equal(10, reader.Entries[0].UncompressedLength); // header really was spoofed

        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ReadEntryBytes("bomb.xml"));
        Assert.Equal(XmlZipPackageFailureKind.MaxEntryBytesExceeded, ex.FailureKind);
    }

    [Fact]
    public void Reader_EnforcesMaxTotalBytesAcrossMultipleEntries()
    {
        byte[] payload = Encoding.UTF8.GetBytes(new string('x', 10_000));
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("one.txt", payload, CompressionLevel.NoCompression);
            writer.AddEntry("two.txt", payload, CompressionLevel.NoCompression);
        }

        ms.Position = 0;
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 20_000, MaxTotalBytes = 15_000 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        Assert.Equal(10_000, reader.ReadEntryBytes("one.txt").Length);

        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ReadEntryBytes("two.txt"));
        Assert.Equal(XmlZipPackageFailureKind.MaxTotalBytesExceeded, ex.FailureKind);
    }

    [Fact]
    public void Reader_EnforcesMaxCompressionRatioBombDefense()
    {
        byte[] payload = new byte[512 * 1024]; // Highly compressible zeros -> ~1000:1 ratio
        byte[] compressed = Deflate(payload);
        byte[] zipBytes = BuildRawZipWithSingleEntry("ratio.xml", compressed, method: 8, externalAttrs: 0, versionMadeBy: 20, spoofedUncompressedSize: 16);

        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 10 * 1024 * 1024, MaxTotalBytes = 10 * 1024 * 1024, MaxCompressionRatio = 25.0 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ReadEntryBytes("ratio.xml"));
        Assert.Equal(XmlZipPackageFailureKind.CompressionRatioExceeded, ex.FailureKind);
    }

    [Fact]
    public void VirtualRootHook_TryReadEntryBytes_ReturnsBytesOrNull()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("catalog.xml", "<catalog/>"u8);
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
        Assert.Equal("<catalog/>", Encoding.UTF8.GetString(reader.TryReadEntryBytes("catalog.xml")!));
        Assert.Null(reader.TryReadEntryBytes("missing.xml"));
        Assert.True(ms.CanRead);
    }

    [Fact]
    public void NonSeekableStream_WriteAndRead_RoundTripSuccessfully()
    {
        using var backing = new MemoryStream();
        using (var nonSeekWrite = new NonSeekableStream(backing))
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(nonSeekWrite, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            writer.AddEntry("a.xml", "<root>one</root>"u8, CompressionLevel.Fastest);
            writer.AddEntry("b.xml", "<root>two</root>"u8, CompressionLevel.NoCompression);
        }

        backing.Position = 0;
        using var nonSeekRead = new NonSeekableStream(backing);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(nonSeekRead, leaveOpen: true);
        reader.ValidateStoredFirstEntry("application/epub+zip");
        Assert.Equal("<root>one</root>", Encoding.UTF8.GetString(reader.ReadEntryBytes("a.xml")));
        Assert.Equal("<root>two</root>", Encoding.UTF8.GetString(reader.ReadEntryBytes("b.xml")));
    }

    [Fact]
    public void WriterOutput_IsReadableByBclZipArchive()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("content.xml");
            xml.XmlDeclaration();
            xml.StartElement("book");
            xml.Attribute("lang", "en");
            xml.Text("Hello ZIP");
            xml.EndElement();
        }

        ms.Position = 0;
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Equal("mimetype", archive.Entries[0].FullName);
        using var sr = new StreamReader(archive.GetEntry("content.xml")!.Open(), Encoding.UTF8);
        string text = sr.ReadToEnd();
        Assert.Contains("<book lang=\"en\">Hello ZIP</book>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reader_RejectsLocalVsCentralCompressionMethodMismatch()
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry("mismatch.xml", "<ok/>"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        // Flip local file header compression method (offset 8) from 0 (stored) to 8 (deflate) while CD stays 0.
        BinaryPrimitives.WriteUInt16LittleEndian(zipBytes.AsSpan(8, 2), 8);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
    }

    [Fact]
    public void Reader_RejectsMalformedZip64LocatorOnShortStreamWithoutUnderflow()
    {
        // Stream length = 42 (< 56): ZIP64 locator (20 bytes) + EOCD (22 bytes) with bogus offset > long.MaxValue.
        byte[] buf = new byte[42];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 0x07064B50u);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(8, 8), ulong.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 1);

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20 + 8, 2), 0xFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20 + 10, 2), 0xFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20 + 12, 4), 0xFFFFFFFFu);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20 + 16, 4), 0xFFFFFFFFu);

        using var ms = new MemoryStream(buf);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
    }

    [Fact]
    public void Reader_EnforcesCompressionRatioAgainstActualCompressedBytes_NotPaddedJunk()
    {
        byte[] payload = new byte[256 * 1024]; // 256 KiB zeros -> tiny deflate stream (~300 B)
        byte[] deflated = Deflate(payload);
        // Pad entry with 16 KiB trailing junk so header CompressedLength looks ~16 KiB (making ratio appear < 16:1).
        byte[] padded = new byte[deflated.Length + 16 * 1024];
        deflated.CopyTo(padded, 0);

        byte[] zipBytes = BuildRawZipWithSingleEntry("padded-bomb.xml", padded, method: 8, externalAttrs: 0, versionMadeBy: 20, spoofedUncompressedSize: 16);
        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 10 * 1024 * 1024, MaxTotalBytes = 10 * 1024 * 1024, MaxCompressionRatio = 25.0 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ReadEntryBytes("padded-bomb.xml"));
        Assert.Equal(XmlZipPackageFailureKind.CompressionRatioExceeded, ex.FailureKind);
    }

    private static byte[] Deflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            ds.Write(raw);
        }
        return ms.ToArray();
    }

    internal static byte[] BuildRawZipWithSingleEntry(
        string name,
        byte[] payload,
        ushort method,
        uint externalAttrs,
        ushort versionMadeBy,
        uint? spoofedUncompressedSize = null,
        byte[]? localExtra = null)
    {
        using var ms = new MemoryStream();
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        byte[] extra = localExtra ?? [];
        uint uncomp = spoofedUncompressedSize ?? (uint)payload.Length;

        // Local file header
        Span<byte> lfh = stackalloc byte[30];
        lfh.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], 0x0800);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[8..], method);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..], uncomp);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[28..], (ushort)extra.Length);
        ms.Write(lfh);
        ms.Write(nameBytes);
        ms.Write(extra);
        ms.Write(payload);

        long cdOffset = ms.Position;

        // Central directory header
        Span<byte> cd = stackalloc byte[46];
        cd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], versionMadeBy);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], 0x0800);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[10..], method);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], uncomp);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[38..], externalAttrs);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], 0);
        ms.Write(cd);
        ms.Write(nameBytes);

        long cdSize = ms.Position - cdOffset;

        // EOCD
        Span<byte> eocd = stackalloc byte[22];
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], (uint)cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], (uint)cdOffset);
        ms.Write(eocd);
        return ms.ToArray();
    }

    internal static byte[] BuildRawZipWithEntries((string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        var offsets = new List<uint>(entries.Length);
        Span<byte> lfh = stackalloc byte[30];
        Span<byte> cd = stackalloc byte[46];
        foreach ((string name, byte[] data) in entries)
        {
            offsets.Add((uint)ms.Position);
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            lfh.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], 0x0800);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..], (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..], (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)nameBytes.Length);
            ms.Write(lfh);
            ms.Write(nameBytes);
            ms.Write(data);
        }

        long cdOffset = ms.Position;
        for (int i = 0; i < entries.Length; i++)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(entries[i].Name);
            byte[] data = entries[i].Data;
            cd.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], 0x0800);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)nameBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], offsets[i]);
            ms.Write(cd);
            ms.Write(nameBytes);
        }

        long cdSize = ms.Position - cdOffset;
        Span<byte> eocd = stackalloc byte[22];
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], (ushort)entries.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], (ushort)entries.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], (uint)cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], (uint)cdOffset);
        ms.Write(eocd);
        return ms.ToArray();
    }

    [Fact]
    public void Reader_ExposesValidStoredDirectoryEntries_AndLeavesFileEntriesUnchanged()
    {
        byte[] zipBytes = BuildRawZipWithEntries(
        [
            ("META-INF/", []),
            ("docs/", []),
            ("docs/item.xml", "<a/>"u8.ToArray()),
        ]);

        using var ms = new MemoryStream(zipBytes);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        Assert.Equal(["META-INF/", "docs/"], reader.DirectoryEntries);
        Assert.IsNotType<List<string>>(reader.DirectoryEntries);
        XmlZipEntryInfo file = Assert.Single(reader.Entries);
        Assert.Equal("docs/item.xml", file.NormalizedPath);
    }

    [Fact]
    public void Reader_RejectsDirectoryEntries_WhenDisallowed()
    {
        byte[] zipBytes = BuildRawZipWithEntries([("META-INF/", []), ("doc.xml", "<a/>"u8.ToArray())]);
        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { AllowDirectoryEntries = false };
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, limits));
        Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
    }

    [Fact]
    public void Reader_RejectsDirectoryEntry_WithNonZeroPayloadOrUncompressedSize()
    {
        byte[] nonZeroPayload = BuildRawZipWithDirectoryCustom("META-INF/", "evil"u8.ToArray(), method: 0, cdFlags: 0x0800, localFlags: 0x0800);
        using (var ms = new MemoryStream(nonZeroPayload))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }

        byte[] spoofedUncomp = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0800, localFlags: 0x0800, spoofedUncompressedSize: 4);
        using (var ms = new MemoryStream(spoofedUncomp))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }
    }

    [Fact]
    public void Reader_RejectsDirectoryEntry_DeflatedOrWithDataDescriptor()
    {
        byte[] deflated = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 8, cdFlags: 0x0800, localFlags: 0x0800);
        using (var ms = new MemoryStream(deflated))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }

        byte[] cdDataDesc = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0808, localFlags: 0x0800);
        using (var ms = new MemoryStream(cdDataDesc))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }

        byte[] localDataDesc = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0800, localFlags: 0x0808);
        using (var ms = new MemoryStream(localDataDesc))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidArchive, ex.FailureKind);
        }
    }

    [Fact]
    public void Reader_RejectsDuplicateCaseCollidingAndFileVsDirectoryCollisions()
    {
        byte[] dupDir = BuildRawZipWithEntries([("META-INF/", []), ("META-INF/", [])]);
        using (var ms = new MemoryStream(dupDir))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.DuplicateEntry, ex.FailureKind);
        }

        byte[] caseDir = BuildRawZipWithEntries([("META-INF/", []), ("meta-inf/", [])]);
        using (var ms = new MemoryStream(caseDir))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.CaseCollision, ex.FailureKind);
        }

        byte[] fileThenDir = BuildRawZipWithEntries([("doc", "x"u8.ToArray()), ("doc/", [])]);
        using (var ms = new MemoryStream(fileThenDir))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.DuplicateEntry, ex.FailureKind);
        }

        byte[] dirThenFile = BuildRawZipWithEntries([("doc/", []), ("doc", "x"u8.ToArray())]);
        using (var ms = new MemoryStream(dirThenFile))
        {
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.DuplicateEntry, ex.FailureKind);
        }
    }

    private static byte[] BuildRawZipWithDirectoryCustom(
        string name,
        byte[] payload,
        ushort method,
        ushort cdFlags,
        ushort localFlags,
        uint? spoofedUncompressedSize = null)
    {
        using var ms = new MemoryStream();
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        uint uncomp = spoofedUncompressedSize ?? (uint)payload.Length;

        Span<byte> lfh = stackalloc byte[30];
        lfh.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], localFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[8..], method);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..], uncomp);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)nameBytes.Length);
        ms.Write(lfh);
        ms.Write(nameBytes);
        ms.Write(payload);

        long cdOffset = ms.Position;
        Span<byte> cd = stackalloc byte[46];
        cd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], cdFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[10..], method);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], uncomp);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], 0);
        ms.Write(cd);
        ms.Write(nameBytes);

        long cdSize = ms.Position - cdOffset;
        Span<byte> eocd = stackalloc byte[22];
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], (uint)cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], (uint)cdOffset);
        ms.Write(eocd);
        return ms.ToArray();
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
