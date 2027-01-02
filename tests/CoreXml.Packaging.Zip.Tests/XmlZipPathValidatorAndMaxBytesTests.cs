using System.Buffers.Binary;
using System.IO.Compression;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

[TestFixture]
public sealed class XmlZipPathValidatorAndMaxBytesTests
{
    [Test]
    public void XmlZipPathValidator_NestedArchiveExtensions_CoversAll38CaseInsensitively()
    {
        IReadOnlyList<string> extensions = XmlZipPathValidator.NestedArchiveExtensions;
        extensions.Count.ShouldBe(38);

        foreach (string ext in extensions)
        {
            ext.ShouldStartWith(".");
            string lowerPath = $"folder/nested{ext}";
            string upperPath = $"folder/nested{ext.ToUpperInvariant()}";

            XmlZipPathValidator.HasNestedArchiveExtension(lowerPath.AsSpan()).ShouldBeTrue();
            XmlZipPathValidator.HasNestedArchiveExtension(upperPath.AsSpan()).ShouldBeTrue();

            XmlZipPathValidator.ValidateEntryPath(lowerPath.AsSpan())
                .ShouldBe(XmlZipPathValidationStatus.NestedArchiveExtension);
            XmlZipPathValidator.ValidateEntryPath(upperPath.AsSpan())
                .ShouldBe(XmlZipPathValidationStatus.NestedArchiveExtension);
            XmlZipPathValidator.ValidateEntryPath(lowerPath.AsSpan(), new XmlZipPathValidationOptions { AllowNestedArchives = true })
                .ShouldBe(XmlZipPathValidationStatus.Ok);
        }

        XmlZipPathValidator.HasNestedArchiveExtension("folder/document.xml".AsSpan()).ShouldBeFalse();
        XmlZipPathValidator.HasNestedArchiveExtension("README".AsSpan()).ShouldBeFalse();
        XmlZipPathValidator.ValidateEntryPath("folder.zip/".AsSpan(), new XmlZipPathValidationOptions { AllowDirectoryTrailingSlash = true })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
    }

    [Test]
    public void XmlZipPathValidator_ValidateEntryPath_CoversEveryValidationOutcome()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            XmlZipPathValidator.ValidateEntryPath("a.xml".AsSpan(), new XmlZipPathValidationOptions { MaxPathLength = -1 }));

        XmlZipPathValidator.ValidateEntryPath("a/b/file.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath(ReadOnlySpan<char>.Empty).ShouldBe(XmlZipPathValidationStatus.EmptyPath);

        XmlZipPathValidator.ValidateEntryPath("12345".AsSpan(), new XmlZipPathValidationOptions { MaxPathLength = 5 })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath("123456".AsSpan(), new XmlZipPathValidationOptions { MaxPathLength = 5 })
            .ShouldBe(XmlZipPathValidationStatus.PathTooLong);

        // Backslash and UNC paths.
        XmlZipPathValidator.ValidateEntryPath("a\\b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.BackslashProhibited);
        XmlZipPathValidator.ValidateEntryPath("\\\\server\\share\\file.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.BackslashProhibited);
        XmlZipPathValidator.ValidateEntryPath("//server/share/file.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.LeadingSlashProhibited);
        XmlZipPathValidator.ValidateEntryPath("/leading.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.LeadingSlashProhibited);

        // Trailing directory slashes.
        XmlZipPathValidator.IsDirectoryEntry("dir/".AsSpan()).ShouldBeTrue();
        XmlZipPathValidator.IsDirectoryEntry("dir".AsSpan()).ShouldBeFalse();
        XmlZipPathValidator.IsDirectoryEntry(ReadOnlySpan<char>.Empty).ShouldBeFalse();
        XmlZipPathValidator.ValidateEntryPath("dir/".AsSpan()).ShouldBe(XmlZipPathValidationStatus.TrailingSlashProhibited);
        XmlZipPathValidator.ValidateEntryPath("dir/".AsSpan(), new XmlZipPathValidationOptions { AllowDirectoryTrailingSlash = true })
            .ShouldBe(XmlZipPathValidationStatus.Ok);

        // Control characters: ASCII C0/DEL always rejected; Unicode C1 controlled by RejectUnicodeControlCharacters.
        XmlZipPathValidator.ValidateEntryPath("a\0b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.ControlCharacter);
        XmlZipPathValidator.ValidateEntryPath("a\u001Fb.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.ControlCharacter);
        XmlZipPathValidator.ValidateEntryPath("a\u007Fb.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.ControlCharacter);
        XmlZipPathValidator.ValidateEntryPath("a\u0085b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath("a\u0085b.xml".AsSpan(), new XmlZipPathValidationOptions { RejectUnicodeControlCharacters = true })
            .ShouldBe(XmlZipPathValidationStatus.ControlCharacter);

        // Empty and traversal segments.
        XmlZipPathValidator.ValidateEntryPath("a//b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.EmptySegment);
        XmlZipPathValidator.ValidateEntryPath(".".AsSpan()).ShouldBe(XmlZipPathValidationStatus.TraversalSegment);
        XmlZipPathValidator.ValidateEntryPath("..".AsSpan()).ShouldBe(XmlZipPathValidationStatus.TraversalSegment);
        XmlZipPathValidator.ValidateEntryPath("a/./b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.TraversalSegment);
        XmlZipPathValidator.ValidateEntryPath("a/../b.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.TraversalSegment);

        // Windows drive prefixes: first segment vs any segment.
        XmlZipPathValidator.ValidateEntryPath("C:foo.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.DrivePrefix);
        XmlZipPathValidator.ValidateEntryPath("C:/foo.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.DrivePrefix);
        XmlZipPathValidator.ValidateEntryPath("dir/C:foo.xml".AsSpan()).ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath("dir/C:foo.xml".AsSpan(), new XmlZipPathValidationOptions { RejectDrivePrefixInAnySegment = true })
            .ShouldBe(XmlZipPathValidationStatus.DrivePrefix);

        // Subdirectory prohibition (ASiC-S mode).
        XmlZipPathValidator.ValidateEntryPath("root.xml".AsSpan(), new XmlZipPathValidationOptions { DisallowSubdirectories = true })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath("sub/file.xml".AsSpan(), new XmlZipPathValidationOptions { DisallowSubdirectories = true })
            .ShouldBe(XmlZipPathValidationStatus.SubdirectoryProhibited);

        // Unicode NFC vs NFD (plus pure-ASCII fast path).
        const string nfc = "folder/caf\u00E9.xml";
        const string nfd = "folder/cafe\u0301.xml";
        XmlZipPathValidator.ValidateEntryPath("folder/ascii.xml".AsSpan(), new XmlZipPathValidationOptions { RequireUnicodeNfc = true })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath(nfc.AsSpan(), new XmlZipPathValidationOptions { RequireUnicodeNfc = true })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath(nfd.AsSpan(), new XmlZipPathValidationOptions { RequireUnicodeNfc = false })
            .ShouldBe(XmlZipPathValidationStatus.Ok);
        XmlZipPathValidator.ValidateEntryPath(nfd.AsSpan(), new XmlZipPathValidationOptions { RequireUnicodeNfc = true })
            .ShouldBe(XmlZipPathValidationStatus.NotUnicodeNfcNormalized);
    }

    [Test]
    public void XmlZipPathValidator_ToAsciiLowerKey_PreservesReferenceWhenAlreadyLowercase()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
            XmlZipPathValidator.ToAsciiLowerKey(null!));

        const string alreadyLower = "meta-inf/manifest.xml";
        string resultLower = XmlZipPathValidator.ToAsciiLowerKey(alreadyLower);
        ReferenceEquals(alreadyLower, resultLower).ShouldBeTrue();

        XmlZipPathValidator.ToAsciiLowerKey("META-INF/Manifest.XML").ShouldBe("meta-inf/manifest.xml");
        XmlZipPathValidator.ToAsciiLowerKey("Caf\u00C9/FILE.Xml").ShouldBe("caf\u00C9/file.xml");
    }

    [Test]
    public void XmlZipPackageReader_PerCallMaxBytes_RejectsNonPositiveCap()
    {
        using MemoryStream zip = CreateSingleEntryZip("data.bin", new byte[32], CompressionLevel.Fastest);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(zip, leaveOpen: true);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.OpenEntryStream("data.bin", 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.OpenEntryStream("data.bin", -1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.ReadEntryBytes("data.bin", 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.ReadEntryBytes("data.bin", -10));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.TryReadEntryBytes("data.bin", 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.TryReadEntryBytes("data.bin", -10));
    }

    [Test]
    public void XmlZipPackageReader_PerCallMaxBytes_EnforcesTighterCapAndPreservesBudgetOnFailure()
    {
        byte[] payload = CreateDeterministicBytes(100);
        using MemoryStream zip = CreateSingleEntryZip("data.bin", payload, CompressionLevel.Fastest);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 1024, MaxTotalBytes = 4096 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(zip, limits, leaveOpen: true);

        // Exact boundary passes.
        reader.ReadEntryBytes("data.bin", 100).ShouldBe(payload);
        reader.TotalBytesRead.ShouldBe(100);

        byte[]? tryOk = reader.TryReadEntryBytes("data.bin", 100);
        tryOk.ShouldBe(payload);
        reader.TotalBytesRead.ShouldBe(200);

        // Absent entry returns null without throwing.
        reader.TryReadEntryBytes("missing.bin", 50).ShouldBeNull();
        reader.TotalBytesRead.ShouldBe(200);

        // Cap of 99 bytes (+1 overflow) throws MaxEntryBytesExceeded for ReadEntryBytes and TryReadEntryBytes.
        XmlZipPackageException readEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.ReadEntryBytes("data.bin", 99));
        readEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);

        XmlZipPackageException tryEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.TryReadEntryBytes("data.bin", 99));
        tryEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);

        // Streaming OpenEntryStream(path, 99): reading 99 bytes succeeds; the 100th byte throws without charging TotalBytesRead.
        long budgetBeforeStream = reader.TotalBytesRead;
        using Stream stream = reader.OpenEntryStream("data.bin", 99);
        byte[] first99 = new byte[99];
        stream.ReadExactly(first99);
        reader.TotalBytesRead.ShouldBe(budgetBeforeStream + 99);

        byte[] oneMore = new byte[1];
        XmlZipPackageException streamEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            stream.ReadExactly(oneMore));
        streamEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);
        reader.TotalBytesRead.ShouldBe(budgetBeforeStream + 99);
    }

    [Test]
    public void XmlZipPackageReader_PerCallMaxBytes_CannotRelaxConfiguredMaxEntryBytes()
    {
        byte[] payload = CreateDeterministicBytes(200);
        using MemoryStream zip = CreateSingleEntryZip("data.bin", payload, CompressionLevel.Fastest);
        var limits = new XmlZipPackageLimits { MaxEntryBytes = 100, MaxTotalBytes = 4096 };
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(zip, limits, leaveOpen: true);

        XmlZipPackageException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.ReadEntryBytes("data.bin", 500));
        ex1.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);

        XmlZipPackageException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.TryReadEntryBytes("data.bin", 500));
        ex2.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);

        using Stream stream = reader.OpenEntryStream("data.bin", 500);
        byte[] buf = new byte[256];
        XmlZipPackageException ex3 = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
        {
            while (stream.Read(buf, 0, buf.Length) > 0)
            {
            }
        });
        ex3.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);
    }

    [Test]
    public void XmlZipPackageReader_PerCallMaxBytes_LyingHeaderUncompressedZero_EnforcesCapDuringDecompression()
    {
        byte[] payload = CreateDeterministicBytes(500);
        using MemoryStream zip = CreateSingleEntryZip("lying.bin", payload, CompressionLevel.Fastest);
        byte[] raw = zip.ToArray();

        // Patch Local File Header (offset 0, uncompressed size at offset 22) and Central Directory Header (uncompressed size at +24) to 0.
        BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0, 4)).ShouldBe(0x04034B50u);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(22, 4), 0u);

        int cdPos = FindSignature(raw, 0x02014B50u);
        cdPos.ShouldBeGreaterThan(0);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(cdPos + 24, 4), 0u);

        using var patched = new MemoryStream(raw, writable: false);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(patched, leaveOpen: true);
        reader.Entries[0].UncompressedLength.ShouldBe(0);

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.ReadEntryBytes("lying.bin", 100));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxEntryBytesExceeded);

        reader.ReadEntryBytes("lying.bin", 500).ShouldBe(payload);
    }

    [Test]
    public void XmlZipPackageReader_PerCallMaxBytes_CorruptDeflateStream_ThrowsInvalidArchive()
    {
        byte[] payload = CreateDeterministicBytes(256);
        using MemoryStream zip = CreateSingleEntryZip("corrupt.bin", payload, CompressionLevel.Fastest);
        byte[] raw = zip.ToArray();

        ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(26, 2));
        ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(28, 2));
        int dataOffset = 30 + nameLen + extraLen;
        // BFINAL=1, BTYPE=11 (reserved/invalid deflate block type per RFC 1951).
        raw[dataOffset] = 0xFF;
        raw[dataOffset + 1] = 0xFF;

        using var corrupted = new MemoryStream(raw, writable: false);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(corrupted, leaveOpen: true);

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            reader.ReadEntryBytes("corrupt.bin", 1024));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
    }

    private static MemoryStream CreateSingleEntryZip(string entryPath, byte[] payload, CompressionLevel level)
    {
        var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(entryPath, payload, level);
            writer.Finish();
        }
        ms.Position = 0;
        return ms;
    }

    private static byte[] CreateDeterministicBytes(int length)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 31 + 17) & 0xFF);
        return data;
    }

    private static int FindSignature(byte[] buffer, uint signature)
    {
        for (int i = 0; i <= buffer.Length - 4; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i, 4)) == signature)
                return i;
        }
        return -1;
    }
}
