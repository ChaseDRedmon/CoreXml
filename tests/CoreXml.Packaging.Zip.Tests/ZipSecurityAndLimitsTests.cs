using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class ZipSecurityAndLimitsTests
{
    [TestCase("../evil.xml")]
    [TestCase("a/../../evil.xml")]
    [TestCase("/leading/slash.xml")]
    [TestCase("back\\slash.xml")]
    [TestCase("C:drive.xml")]
    [TestCase("c:/drive.xml")]
    [TestCase("ctrl\x01char.xml")]
    [TestCase("double//slash.xml")]
    [TestCase("dot/./seg.xml")]
    public void Reader_RejectsUnsafeEntryPaths(string badPath)
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry(badPath, "hello"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidPath);
    }

    [Test]
    public void Reader_RejectsUnixSymlinkModeBits()
    {
        const uint symlinkExternalAttrs = 0xA1FF0000u; // S_IFLNK (0xA000) | 0777
        const ushort unixVersionMadeBy = (3 << 8) | 20;
        byte[] zipBytes = BuildRawZipWithSingleEntry("link.xml", "target.xml"u8.ToArray(), method: 0, externalAttrs: symlinkExternalAttrs, versionMadeBy: unixVersionMadeBy);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.SymlinkEntry);
    }

    [Test]
    public void Reader_RejectsDuplicateAndAsciiCaseCollidingEntries()
    {
        byte[] dupZip = BuildRawZipWithEntries([("a/item.xml", "1"u8.ToArray()), ("a/item.xml", "2"u8.ToArray())]);
        using (var ms = new MemoryStream(dupZip))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.DuplicateEntry);
        }

        byte[] caseZip = BuildRawZipWithEntries([("a/Item.xml", "1"u8.ToArray()), ("a/item.xml", "2"u8.ToArray())]);
        using (var ms = new MemoryStream(caseZip))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.CaseCollision);
        }
    }
    [TestCase("embedded.zip")]
    [TestCase("docs/nested.docx")]
    [TestCase("sheets/child.xlsx")]
    [TestCase("books/sub.epub")]
    public void Reader_RejectsNestedArchivesByDefault_AllowsWhenOptedIn(string nestedName)
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry(nestedName, "PK\x03\x04"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        using (var ms = new MemoryStream(zipBytes))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.NestedArchive);
        }

        using (var ms = new MemoryStream(zipBytes))
        {
            var limits = new XmlZipPackageLimits { AllowNestedArchives = true };
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
            reader.EntryExists(nestedName).ShouldBeTrue();
        }
    }

    [Test]
    public void Reader_RejectsMaxEntriesExceeded()
    {
        byte[] zipBytes = BuildRawZipWithEntries([("a.xml", "<a/>"u8.ToArray()), ("b.xml", "<b/>"u8.ToArray()), ("c.xml", "<c/>"u8.ToArray())]);
        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntries = 2 };
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, limits));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntriesExceeded);
    }

    [Test]
    public void Reader_EnforcesMaxEntryBytes_EvenWithSpoofedTinyHeaderSize()
    {
        byte[] payload = new byte[128 * 1024]; // 128 KiB zeros
        byte[] compressed = Deflate(payload);
        // Spoof header uncompressed size as 10 bytes!
        byte[] zipBytes = BuildRawZipWithSingleEntry("bomb.xml", compressed, method: 8, externalAttrs: 0, versionMadeBy: 20, spoofedUncompressedSize: 10);

        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 32 * 1024, MaxCompressionRatio = 10_000.0 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        reader.Entries[0].UncompressedLength.ShouldBe(10); // header really was spoofed

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadEntryBytes("bomb.xml"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);
    }

    [Test]
    public void Reader_EnforcesMaxTotalBytesAcrossMultipleEntries()
    {
        byte[] payload = Encoding.UTF8.GetBytes(new string('x', 10_000));
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("one.txt", payload, CompressionLevel.NoCompression);
            writer.AddEntry("two.txt", payload, CompressionLevel.NoCompression);
            writer.Finish();
        }

        ms.Position = 0;
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 20_000, MaxTotalBytes = 15_000 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        reader.ReadEntryBytes("one.txt").Length.ShouldBe(10_000);

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadEntryBytes("two.txt"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxTotalBytesExceeded);
    }

    [Test]
    public void Reader_EnforcesMaxCompressionRatioBombDefense()
    {
        byte[] payload = new byte[512 * 1024]; // Highly compressible zeros -> ~1000:1 ratio
        byte[] compressed = Deflate(payload);
        byte[] zipBytes = BuildRawZipWithSingleEntry("ratio.xml", compressed, method: 8, externalAttrs: 0, versionMadeBy: 20, spoofedUncompressedSize: 16);

        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 10 * 1024 * 1024, MaxTotalBytes = 10 * 1024 * 1024, MaxCompressionRatio = 25.0 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, limits);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadEntryBytes("ratio.xml"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.CompressionRatioExceeded);
    }

    [Test]
    public void VirtualRootHook_TryReadEntryBytes_ReturnsBytesOrNull()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("catalog.xml", "<catalog/>"u8);
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
        Encoding.UTF8.GetString(reader.TryReadEntryBytes("catalog.xml")!).ShouldBe("<catalog/>");
        reader.TryReadEntryBytes("missing.xml").ShouldBeNull();
        ms.CanRead.ShouldBeTrue();
    }

    [Test]
    public void NonSeekableStream_WriteAndRead_RoundTripSuccessfully()
    {
        using var backing = new MemoryStream();
        using (var nonSeekWrite = new NonSeekableStream(backing))
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(nonSeekWrite, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            writer.AddEntry("a.xml", "<root>one</root>"u8, CompressionLevel.Fastest);
            writer.AddEntry("b.xml", "<root>two</root>"u8, CompressionLevel.NoCompression);
            writer.Finish();
        }

        backing.Position = 0;
        using var nonSeekRead = new NonSeekableStream(backing);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(nonSeekRead, leaveOpen: true);
        reader.ValidateStoredFirstEntry("application/epub+zip");
        Encoding.UTF8.GetString(reader.ReadEntryBytes("a.xml")).ShouldBe("<root>one</root>");
        Encoding.UTF8.GetString(reader.ReadEntryBytes("b.xml")).ShouldBe("<root>two</root>");
    }

    [Test]
    public void WriterOutput_IsReadableByBclZipArchive()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            using (XmlZipXmlPartWriter xml = writer.OpenXmlWriter("content.xml"))
            {
                xml.XmlDeclaration();
                xml.StartElement("book");
                xml.Attribute("lang", "en");
                xml.Text("Hello ZIP");
                xml.EndElement();
                xml.Complete();
            }
            writer.Finish();
        }

        ms.Position = 0;
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true);
        archive.Entries.Count.ShouldBe(2);
        archive.Entries[0].FullName.ShouldBe("mimetype");
        using var sr = new StreamReader(archive.GetEntry("content.xml")!.Open(), Encoding.UTF8);
        string text = sr.ReadToEnd();
        text.ShouldContain("<book lang=\"en\">Hello ZIP</book>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Reader_RejectsLocalVsCentralCompressionMethodMismatch()
    {
        byte[] zipBytes = BuildRawZipWithSingleEntry("mismatch.xml", "<ok/>"u8.ToArray(), method: 0, externalAttrs: 0, versionMadeBy: 20);
        // Flip local file header compression method (offset 8) from 0 (stored) to 8 (deflate) while CD stays 0.
        BinaryPrimitives.WriteUInt16LittleEndian(zipBytes.AsSpan(8, 2), 8);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    [Test]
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
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    [Test]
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
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadEntryBytes("padded-bomb.xml"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.CompressionRatioExceeded);
    }

    [Test]
    public void XmlZipXmlPartReader_ThrowsObjectDisposedExceptionAcrossAllPostDisposeAccessors()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("part.xml", "<ns:root xmlns:ns='urn:test' attr='val'>text</ns:root>"u8);
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader pkg = XmlZipPackageReader.Open(ms, leaveOpen: true);
        XmlZipXmlPartReader xmlReader = pkg.OpenXmlReader("part.xml");
        xmlReader.Read().ShouldBeTrue();
        xmlReader.TokenType.ShouldBe(XmlTokenType.StartElement);
        xmlReader.GetName().ShouldBe("ns:root");
        xmlReader.GetLocalName().ShouldBe("root");
        xmlReader.GetPrefix().ShouldBe("ns");

        xmlReader.Dispose();

        xmlReader.TokenType.ShouldBe(XmlTokenType.None);
        xmlReader.CurrentDepth.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => { _ = xmlReader.NameSpan.Length; });
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => { _ = xmlReader.LocalNameSpan.Length; });
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => { _ = xmlReader.PrefixSpan.Length; });
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => { _ = xmlReader.ValueSpan.Length; });
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.GetName());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.GetLocalName());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.GetPrefix());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.GetString());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.LocalNameEquals("root"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.NameEquals("ns:root"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.Read());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => { _ = xmlReader.GetBufferedChunk(out _, out _).Length; });
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xmlReader.AdvanceAndRefill(0, default));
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

    [Test]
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
        reader.DirectoryEntries.ShouldBe(["META-INF/", "docs/"]);
        reader.DirectoryEntries.ShouldNotBeOfType<List<string>>();
        XmlZipEntryInfo file = reader.Entries.ShouldHaveSingleItem();
        file.NormalizedPath.ShouldBe("docs/item.xml");
    }

    [Test]
    public void Reader_RejectsDirectoryEntries_WhenDisallowed()
    {
        byte[] zipBytes = BuildRawZipWithEntries([("META-INF/", []), ("doc.xml", "<a/>"u8.ToArray())]);
        using var ms = new MemoryStream(zipBytes);
        var limits = new XmlZipPackageLimits { AllowDirectoryEntries = false };
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms, limits));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    [Test]
    public void Reader_RejectsDirectoryEntry_WithNonZeroPayloadOrUncompressedSize()
    {
        byte[] nonZeroPayload = BuildRawZipWithDirectoryCustom("META-INF/", "evil"u8.ToArray(), method: 0, cdFlags: 0x0800, localFlags: 0x0800);
        using (var ms = new MemoryStream(nonZeroPayload))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        byte[] spoofedUncomp = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0800, localFlags: 0x0800, spoofedUncompressedSize: 4);
        using (var ms = new MemoryStream(spoofedUncomp))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }
    }

    [Test]
    public void Reader_RejectsDirectoryEntry_DeflatedOrWithDataDescriptor()
    {
        byte[] deflated = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 8, cdFlags: 0x0800, localFlags: 0x0800);
        using (var ms = new MemoryStream(deflated))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        byte[] cdDataDesc = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0808, localFlags: 0x0800);
        using (var ms = new MemoryStream(cdDataDesc))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        byte[] localDataDesc = BuildRawZipWithDirectoryCustom("META-INF/", [], method: 0, cdFlags: 0x0800, localFlags: 0x0808);
        using (var ms = new MemoryStream(localDataDesc))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }
    }

    [Test]
    public void Reader_RejectsDuplicateCaseCollidingAndFileVsDirectoryCollisions()
    {
        byte[] dupDir = BuildRawZipWithEntries([("META-INF/", []), ("META-INF/", [])]);
        using (var ms = new MemoryStream(dupDir))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.DuplicateEntry);
        }

        byte[] caseDir = BuildRawZipWithEntries([("META-INF/", []), ("meta-inf/", [])]);
        using (var ms = new MemoryStream(caseDir))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.CaseCollision);
        }

        byte[] fileThenDir = BuildRawZipWithEntries([("doc", "x"u8.ToArray()), ("doc/", [])]);
        using (var ms = new MemoryStream(fileThenDir))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.DuplicateEntry);
        }

        byte[] dirThenFile = BuildRawZipWithEntries([("doc/", []), ("doc", "x"u8.ToArray())]);
        using (var ms = new MemoryStream(dirThenFile))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.DuplicateEntry);
        }
    }

    [Test]
    public void Reader_RejectsInvalidUtf8EntryNames_EvenWhenBit11IsCleared()
    {
        // 1. Invalid standalone byte 0xFF in both CD and LFH with General Purpose Bit 11 cleared (0x0000).
        byte[] invalidRawName = [0x62, 0x61, 0x64, 0xFF, 0x2E, 0x78, 0x6D, 0x6C]; // "bad\xFF.xml"
        byte[] zipInvalidBoth = BuildRawZipWithRawNameBytes(invalidRawName, invalidRawName, "<a/>"u8.ToArray(), cdFlags: 0x0000, localFlags: 0x0000);
        using (var ms = new MemoryStream(zipInvalidBoth))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidPath);
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 2. Overlong UTF-8 slash (0xC0 0xAF) with Bit 11 cleared (0x0000).
        byte[] overlongSlash = [0x61, 0xC0, 0xAF, 0x62, 0x2E, 0x78, 0x6D, 0x6C];
        byte[] zipOverlong = BuildRawZipWithRawNameBytes(overlongSlash, overlongSlash, "<a/>"u8.ToArray(), cdFlags: 0x0000, localFlags: 0x0000);
        using (var ms = new MemoryStream(zipOverlong))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidPath);
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 3. Valid UTF-8 in CD ("good.xml"), invalid UTF-8 of equal byte length in LFH with Bit 11 cleared.
        byte[] validCdName = "good.xml"u8.ToArray();
        byte[] invalidLocalName = [0x67, 0x6F, 0x6F, 0xFE, 0x2E, 0x78, 0x6D, 0x6C];
        byte[] zipInvalidLocal = BuildRawZipWithRawNameBytes(validCdName, invalidLocalName, "<a/>"u8.ToArray(), cdFlags: 0x0000, localFlags: 0x0000);
        using (var ms = new MemoryStream(zipInvalidLocal))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidPath);
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }
    }
    [TestCase((ushort)0x0800,(ushort)0x0801)]
    [TestCase((ushort)0x0000,(ushort)0x0001)]
    public void Reader_RejectsLocalFileHeaderEncryptionBit_WhenCentralDirectoryClearsEncryptionBit(ushort cdFlags, ushort localFlags)
    {
        byte[] name = "secret.xml"u8.ToArray();
        byte[] zipBytes = BuildRawZipWithRawNameBytes(name, name, "<secret/>"u8.ToArray(), cdFlags, localFlags);
        using var ms = new MemoryStream(zipBytes);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.UnsupportedFeature);
    }

    [Test]
    public void Reader_RejectsOverlappingLocalFileHeaderAndPayloadRanges_WhileAllowingDisjointOutOfOrderEntries()
    {
        // Build a polyglot stored outer entry whose payload embeds a completely valid LFH + payload for "inner.xml".
        byte[] innerName = "inner.xml"u8.ToArray();
        byte[] innerData = "<inner/>"u8.ToArray();
        byte[] embeddedInnerLfhAndData = new byte[30 + innerName.Length + innerData.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(embeddedInnerLfhAndData.AsSpan(0, 4), 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(embeddedInnerLfhAndData.AsSpan(4, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(embeddedInnerLfhAndData.AsSpan(6, 2), 0x0800);
        BinaryPrimitives.WriteUInt32LittleEndian(embeddedInnerLfhAndData.AsSpan(18, 4), (uint)innerData.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(embeddedInnerLfhAndData.AsSpan(22, 4), (uint)innerData.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(embeddedInnerLfhAndData.AsSpan(26, 2), (ushort)innerName.Length);
        innerName.CopyTo(embeddedInnerLfhAndData.AsSpan(30));
        innerData.CopyTo(embeddedInnerLfhAndData.AsSpan(30 + innerName.Length));

        byte[] outerName = "outer.bin"u8.ToArray();
        uint innerOffset = (uint)(30 + outerName.Length); // inside outer.bin's stored payload!

        // 1. Forward CD order: outer [0, outerEnd) overlaps inner [innerOffset, outerEnd).
        byte[] forwardOverlap = BuildCustomOffsetTwoEntryZip(
            localSection: BuildSingleLfhBlock(outerName, embeddedInnerLfhAndData),
            cd1: (outerName, 0u, (uint)embeddedInnerLfhAndData.Length),
            cd2: (innerName, innerOffset, (uint)innerData.Length));
        using (var ms = new MemoryStream(forwardOverlap))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        // 2. Reverse CD order: inner listed first in CD, outer listed second in CD.
        byte[] reverseOverlap = BuildCustomOffsetTwoEntryZip(
            localSection: BuildSingleLfhBlock(outerName, embeddedInnerLfhAndData),
            cd1: (innerName, innerOffset, (uint)innerData.Length),
            cd2: (outerName, 0u, (uint)embeddedInnerLfhAndData.Length));
        using (var ms = new MemoryStream(reverseOverlap))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }

        // 3. Disjoint out-of-order CD entries remain valid.
        byte[] firstBlock = BuildSingleLfhBlock("first.xml"u8.ToArray(), "<a/>"u8.ToArray());
        byte[] secondBlock = BuildSingleLfhBlock("second.xml"u8.ToArray(), "<bb/>"u8.ToArray());
        byte[] combinedLocal = new byte[firstBlock.Length + secondBlock.Length];
        firstBlock.CopyTo(combinedLocal, 0);
        secondBlock.CopyTo(combinedLocal, firstBlock.Length);

        byte[] disjointReverseCd = BuildCustomOffsetTwoEntryZip(
            localSection: combinedLocal,
            cd1: ("second.xml"u8.ToArray(), (uint)firstBlock.Length, 5u),
            cd2: ("first.xml"u8.ToArray(), 0u, 4u));
        using (var ms = new MemoryStream(disjointReverseCd))
        {
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
            Encoding.UTF8.GetString(reader.ReadEntryBytes("first.xml")).ShouldBe("<a/>");
            Encoding.UTF8.GetString(reader.ReadEntryBytes("second.xml")).ShouldBe("<bb/>");
        }
    }

    private static byte[] BuildSingleLfhBlock(byte[] nameBytes, byte[] payload)
    {
        byte[] block = new byte[30 + nameBytes.Length + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0, 4), 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(6, 2), 0x0800);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(18, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(22, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(26, 2), (ushort)nameBytes.Length);
        nameBytes.CopyTo(block.AsSpan(30));
        payload.CopyTo(block.AsSpan(30 + nameBytes.Length));
        return block;
    }

    private static byte[] BuildCustomOffsetTwoEntryZip(
        byte[] localSection,
        (byte[] Name, uint Offset, uint Size) cd1,
        (byte[] Name, uint Offset, uint Size) cd2)
    {
        using var ms = new MemoryStream();
        ms.Write(localSection);
        long cdOffset = ms.Position;

        Span<byte> cd = stackalloc byte[46];
        foreach ((byte[] name, uint offset, uint size) in new[] { cd1, cd2 })
        {
            cd.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], 0x0800);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], size);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], size);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], offset);
            ms.Write(cd);
            ms.Write(name);
        }

        long cdSize = ms.Position - cdOffset;
        Span<byte> eocd = stackalloc byte[22];
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], (uint)cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], (uint)cdOffset);
        ms.Write(eocd);
        return ms.ToArray();
    }

    private static byte[] BuildRawZipWithRawNameBytes(
        byte[] cdNameBytes,
        byte[] localNameBytes,
        byte[] payload,
        ushort cdFlags,
        ushort localFlags)
    {
        using var ms = new MemoryStream();
        Span<byte> lfh = stackalloc byte[30];
        lfh.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], localFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)localNameBytes.Length);
        ms.Write(lfh);
        ms.Write(localNameBytes);
        ms.Write(payload);

        long cdOffset = ms.Position;
        Span<byte> cd = stackalloc byte[46];
        cd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], cdFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], (uint)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)cdNameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], 0);
        ms.Write(cd);
        ms.Write(cdNameBytes);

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
