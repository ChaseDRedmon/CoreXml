using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

internal static class ZipHeaderInspector
{
    internal const uint LocalFileHeaderSignature = 0x04034B50u;
    internal const uint DataDescriptorSignature = 0x08074B50u;
    internal const uint CentralDirectoryHeaderSignature = 0x02014B50u;
    internal const uint Zip64EndOfCentralDirectorySignature = 0x06064B50u;
    internal const uint Zip64EndOfCentralDirectoryLocatorSignature = 0x07064B50u;
    internal const uint EndOfCentralDirectorySignature = 0x06054B50u;

    internal const ushort MethodStored = 0;
    internal const ushort MethodDeflate = 8;

    private const ushort FlagEncrypted = 0x0001;
    private const ushort FlagDataDescriptor = 0x0008;
    private const uint UnixFileTypeMask = 0xF000u;
    private const uint UnixSymlinkMode = 0xA000u;
    private const byte HostUnix = 3;

    private const int EocdMinSize = 22;
    private const int MaxZipCommentLength = 65535;
    private const int Zip64LocatorSize = 20;

    public static List<XmlZipEntryInfo> ReadAndValidateEntries(
        Stream stream,
        XmlZipPackageLimits limits,
        bool opcMode,
        out List<string> directoryEntries)
    {
        long length = stream.Length;
        if (length < EocdMinSize)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Stream is too short to be a valid ZIP archive.");

        long eocdOffset = FindEndOfCentralDirectory(stream, length);
        StackBuffer32<byte> eocdStorage = default;
        Span<byte> eocd = eocdStorage.AsSpan(EocdMinSize);
        ReadExact(stream, eocdOffset, eocd);

        ushort diskNumber = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(4, 2));
        ushort cdStartDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(6, 2));
        ushort entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(8, 2));
        ushort totalEntries16 = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(10, 2));
        uint cdSize32 = BinaryPrimitives.ReadUInt32LittleEndian(eocd.Slice(12, 4));
        uint cdOffset32 = BinaryPrimitives.ReadUInt32LittleEndian(eocd.Slice(16, 4));

        if (diskNumber != 0 || cdStartDisk != 0 || entriesOnDisk != totalEntries16)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.UnsupportedFeature, "Multi-disk ZIP archives are not supported.");

        long totalEntries = totalEntries16;
        long cdSize = cdSize32;
        long cdOffset = cdOffset32;

        if (totalEntries16 == 0xFFFF || cdSize32 == 0xFFFFFFFFu || cdOffset32 == 0xFFFFFFFFu)
        {
            ReadZip64Eocd(stream, eocdOffset, out totalEntries, out cdSize, out cdOffset);
        }

        if (totalEntries > limits.MaxEntries)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.MaxEntriesExceeded,
                string.Create(CultureInfo.InvariantCulture, $"ZIP archive entry count ({totalEntries}) exceeds MaxEntries ({limits.MaxEntries})."));
        }

        if (cdOffset < 0 || cdSize < 0 || cdOffset + cdSize > length)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Central directory offset or size is out of bounds.");

        var entries = new List<XmlZipEntryInfo>((int)Math.Min(totalEntries, 256));
        directoryEntries = new List<string>();
        var exactSeen = new HashSet<string>(StringComparer.Ordinal);
        var caseSeen = new HashSet<string>(StringComparer.Ordinal);

        StackBuffer64<byte> cdHeaderStorage = default;
        Span<byte> cdHeader = cdHeaderStorage.AsSpan(46);
        StackBuffer32<byte> localHeaderStorage = default;
        Span<byte> localHeader = localHeaderStorage.AsSpan(30);
        long pos = cdOffset;
        long cdEnd = cdOffset + cdSize;
        int cdIndex = 0;

        (long Start, long End)[]? rentedSpans = null;
        int spanCount = 0;
        long prevEnd = 0;
        bool spansSortedAndDisjoint = true;

        try
        {
            while (pos < cdEnd && cdIndex < totalEntries)
            {
                if (pos + 46 > cdEnd)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Truncated central directory header.");

                ReadExact(stream, pos, cdHeader);
                uint sig = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader);
                if (sig != CentralDirectoryHeaderSignature)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Invalid central directory header signature.");

                ushort versionMadeBy = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(4, 2));
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(8, 2));
                ushort method = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(10, 2));
                uint crc32 = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader.Slice(16, 4));
                uint compSize32 = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader.Slice(20, 4));
                uint uncompSize32 = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader.Slice(24, 4));
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(28, 2));
                ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(30, 2));
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cdHeader.Slice(32, 2));
                uint externalAttrs = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader.Slice(38, 4));
                uint localOffset32 = BinaryPrimitives.ReadUInt32LittleEndian(cdHeader.Slice(42, 4));

                long nextPos = pos + 46 + nameLen + extraLen + commentLen;
                if (nextPos > cdEnd)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Central directory entry extends beyond central directory bounds.");

                if ((flags & FlagEncrypted) != 0)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.UnsupportedFeature, "Encrypted ZIP entries are not supported.");

                byte[] nameBytes = ArrayPool<byte>.Shared.Rent(nameLen);
                string rawName;
                try
                {
                    ReadExact(stream, pos + 46, nameBytes.AsSpan(0, nameLen));
                    try
                    {
                        rawName = StrictUtf8.GetString(nameBytes.AsSpan(0, nameLen));
                    }
                    catch (DecoderFallbackException ex)
                    {
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry name contains invalid UTF-8 bytes.", innerException: ex);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(nameBytes, clearArray: true);
                }

                long compSize = compSize32;
                long uncompSize = uncompSize32;
                long localOffset = localOffset32;

                if (extraLen > 0 && (compSize32 == 0xFFFFFFFFu || uncompSize32 == 0xFFFFFFFFu || localOffset32 == 0xFFFFFFFFu))
                {
                    ReadZip64ExtraField(stream, pos + 46 + nameLen, extraLen, ref uncompSize, ref compSize, ref localOffset);
                }

                // Reject Unix symlink mode bits (0xA000 in upper 16 bits of external attributes).
                byte hostSystem = (byte)(versionMadeBy >> 8);
                uint unixMode = externalAttrs >> 16;
                if ((hostSystem == HostUnix || unixMode != 0) && (unixMode & UnixFileTypeMask) == UnixSymlinkMode)
                {
                    throw new XmlZipPackageException(
                        XmlZipPackageFailureKind.SymlinkEntry,
                        $"ZIP entry '{rawName}' declares Unix symbolic link mode bits (0xA000).",
                        rawName);
                }

                if (localOffset < 0 || localOffset > length - 30)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file header offset out of bounds for '{rawName}'.", rawName);

                ReadExact(stream, localOffset, localHeader);
                uint localSig = BinaryPrimitives.ReadUInt32LittleEndian(localHeader);
                if (localSig != LocalFileHeaderSignature)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Invalid local file header signature for '{rawName}'.", rawName);

                ushort localFlags = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(6, 2));
                ushort localMethod = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(8, 2));
                ushort localNameLen = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(26, 2));
                ushort localExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(28, 2));

                if ((localFlags & FlagEncrypted) != 0)
                {
                    throw new XmlZipPackageException(
                        XmlZipPackageFailureKind.UnsupportedFeature,
                        $"Encrypted local file header is not supported for '{rawName}'.",
                        rawName);
                }

                if (localMethod != method)
                {
                    throw new XmlZipPackageException(
                        XmlZipPackageFailureKind.InvalidArchive,
                        string.Create(CultureInfo.InvariantCulture, $"Local file header compression method ({localMethod}) does not match central directory method ({method}) for '{rawName}'."),
                        rawName);
                }

                long headerSize = 30L + localNameLen + localExtraLen;
                if (localOffset > length - headerSize)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file header extends beyond archive bounds for '{rawName}'.", rawName);

                long dataOffset = localOffset + headerSize;
                if (compSize < 0 || compSize > length - dataOffset)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file entry payload out of bounds for '{rawName}'.", rawName);

                long endOffset = checked(dataOffset + compSize);
                if (localOffset < cdEnd && endOffset > cdOffset)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file entry overlaps central directory for '{rawName}'.", rawName);

                // Validate local filename strictly as UTF-8 and ensure it matches the central directory filename exactly.
                byte[] localNameBytes = ArrayPool<byte>.Shared.Rent(localNameLen);
                string localName;
                try
                {
                    ReadExact(stream, localOffset + 30, localNameBytes.AsSpan(0, localNameLen));
                    try
                    {
                        localName = StrictUtf8.GetString(localNameBytes.AsSpan(0, localNameLen));
                    }
                    catch (DecoderFallbackException ex)
                    {
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "Local file header entry name contains invalid UTF-8 bytes.", rawName, ex);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(localNameBytes, clearArray: true);
                }

                if (localNameLen != nameLen)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file header name length mismatch for '{rawName}'.", rawName);

                if (!string.Equals(localName, rawName, StringComparison.Ordinal))
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, $"Local file header name does not match central directory for '{rawName}'.", rawName);

                if (spansSortedAndDisjoint)
                {
                    if (localOffset >= prevEnd)
                        prevEnd = endOffset;
                    else
                        spansSortedAndDisjoint = false;
                }

                if (rentedSpans is null)
                {
                    rentedSpans = ArrayPool<(long Start, long End)>.Shared.Rent((int)Math.Max(1, Math.Min(totalEntries, 256)));
                }
                else if (spanCount == rentedSpans.Length)
                {
                    (long Start, long End)[] grown = ArrayPool<(long Start, long End)>.Shared.Rent(checked(rentedSpans.Length * 2));
                    rentedSpans.AsSpan(0, spanCount).CopyTo(grown);
                    ArrayPool<(long Start, long End)>.Shared.Return(rentedSpans, clearArray: true);
                    rentedSpans = grown;
                }
                rentedSpans[spanCount++] = (localOffset, endOffset);

                if (ZipPathValidator.IsDirectoryEntry(rawName))
                {
                    if (!limits.AllowDirectoryEntries)
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidArchive,
                            $"Directory entry '{rawName}' is disallowed by XmlZipPackageLimits.AllowDirectoryEntries.",
                            rawName);
                    }

                    string dirNormalized = ZipPathValidator.ValidateZipEntryPath(rawName, limits, allowDirectoryTrailingSlash: true);

                    if (compSize != 0 || uncompSize != 0)
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidArchive,
                            string.Create(CultureInfo.InvariantCulture, $"Directory entry '{rawName}' must have zero compressed and uncompressed sizes (compressed={compSize}, uncompressed={uncompSize})."),
                            dirNormalized);
                    }

                    if (method != MethodStored || localMethod != MethodStored)
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidArchive,
                            string.Create(CultureInfo.InvariantCulture, $"Directory entry '{rawName}' must be stored (compression method 0), found cd={method}, local={localMethod}."),
                            dirNormalized);
                    }

                    if ((flags & FlagDataDescriptor) != 0 || (localFlags & FlagDataDescriptor) != 0)
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidArchive,
                            $"Directory entry '{rawName}' must not set the data descriptor flag (0x0008).",
                            dirNormalized);
                    }

                    string dirKey = dirNormalized[..^1];
                    if (!exactSeen.Add(dirKey))
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.DuplicateEntry, $"Duplicate ZIP entry '{dirNormalized}'.", dirNormalized);

                    string dirLowerKey = ZipPathValidator.ToAsciiLowerKey(dirKey);
                    if (!caseSeen.Add(dirLowerKey))
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.CaseCollision, $"ASCII case-colliding ZIP entry '{dirNormalized}'.", dirNormalized);

                    directoryEntries.Add(dirNormalized);
                    pos = nextPos;
                    cdIndex++;
                    continue;
                }

                string normalized = opcMode
                    ? ZipPathValidator.NormalizeOpcPartPath(rawName, limits, stripLeadingSlash: false)
                    : ZipPathValidator.ValidateZipEntryPath(rawName, limits, allowDirectoryTrailingSlash: false);

                if (!exactSeen.Add(normalized))
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.DuplicateEntry, $"Duplicate ZIP entry '{normalized}'.", normalized);

                string lowerKey = ZipPathValidator.ToAsciiLowerKey(normalized);
                if (!caseSeen.Add(lowerKey))
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.CaseCollision, $"ASCII case-colliding ZIP entry '{normalized}'.", normalized);

                entries.Add(new XmlZipEntryInfo(
                    normalized,
                    compSize,
                    uncompSize,
                    method,
                    hasExtraField: localExtraLen > 0 || extraLen > 0,
                    localHeaderOffset: localOffset,
                    externalAttributes: externalAttrs)
                {
                    DataOffset = dataOffset,
                    LocalCompressionMethod = localMethod,
                    LocalGeneralPurposeBitFlag = localFlags,
                    LocalExtraFieldLength = localExtraLen,
                    GeneralPurposeBitFlag = flags,
                    CentralExtraFieldLength = extraLen,
                    CentralDirectoryIndex = cdIndex,
                    Crc32 = crc32,
                    RawEntryName = rawName,
                });

                pos = nextPos;
                cdIndex++;
            }

            if (cdIndex != totalEntries)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, string.Create(CultureInfo.InvariantCulture, $"Central directory entry count mismatch: expected {totalEntries}, found {cdIndex}."));

            if (!spansSortedAndDisjoint && spanCount > 1)
            {
                Span<(long Start, long End)> activeSpans = rentedSpans.AsSpan(0, spanCount);
                activeSpans.Sort();
                for (int i = 1; i < activeSpans.Length; i++)
                {
                    if (activeSpans[i - 1].End > activeSpans[i].Start)
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidArchive,
                            "ZIP archive contains overlapping local file entry ranges.");
                    }
                }
            }
        }
        finally
        {
            if (rentedSpans is not null)
                ArrayPool<(long Start, long End)>.Shared.Return(rentedSpans, clearArray: true);
        }

        return entries;
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static long FindEndOfCentralDirectory(Stream stream, long length)
    {
        int scanLen = (int)Math.Min(length, EocdMinSize + MaxZipCommentLength);
        long scanStart = length - scanLen;
        byte[] buf = ArrayPool<byte>.Shared.Rent(scanLen);
        try
        {
            ReadExact(stream, scanStart, buf.AsSpan(0, scanLen));
            for (int i = scanLen - EocdMinSize; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i, 4)) == EndOfCentralDirectorySignature)
                {
                    ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(i + 20, 2));
                    if (i + EocdMinSize + commentLen == scanLen)
                        return scanStart + i;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf, clearArray: true);
        }

        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "End of Central Directory record not found.");
    }

    private static void ReadZip64Eocd(Stream stream, long eocdOffset, out long totalEntries, out long cdSize, out long cdOffset)
    {
        long locatorOffset = eocdOffset - Zip64LocatorSize;
        if (locatorOffset < 0)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Missing ZIP64 End of Central Directory locator.");

        StackBuffer32<byte> locatorStorage = default;
        Span<byte> locator = locatorStorage.AsSpan(Zip64LocatorSize);
        ReadExact(stream, locatorOffset, locator);
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != Zip64EndOfCentralDirectoryLocatorSignature)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Invalid ZIP64 End of Central Directory locator signature.");

        uint diskWithZip64 = BinaryPrimitives.ReadUInt32LittleEndian(locator.Slice(4, 4));
        ulong zip64EocdOffset = BinaryPrimitives.ReadUInt64LittleEndian(locator.Slice(8, 8));
        uint totalDisks = BinaryPrimitives.ReadUInt32LittleEndian(locator.Slice(16, 4));

        if (diskWithZip64 != 0 || totalDisks > 1)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.UnsupportedFeature, "Multi-disk ZIP64 archives are not supported.");

        if (stream.Length < 56 || zip64EocdOffset > (ulong)(stream.Length - 56))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "ZIP64 End of Central Directory offset is out of bounds.");

        StackBuffer64<byte> zip64Storage = default;
        Span<byte> zip64 = zip64Storage.AsSpan(56);
        ReadExact(stream, (long)zip64EocdOffset, zip64);
        if (BinaryPrimitives.ReadUInt32LittleEndian(zip64) != Zip64EndOfCentralDirectorySignature)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Invalid ZIP64 End of Central Directory signature.");

        ulong entries64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.Slice(32, 8));
        ulong size64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.Slice(40, 8));
        ulong offset64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.Slice(48, 8));

        if (entries64 > long.MaxValue || size64 > long.MaxValue || offset64 > long.MaxValue)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "ZIP64 sizes exceed Int64 bounds.");

        totalEntries = (long)entries64;
        cdSize = (long)size64;
        cdOffset = (long)offset64;
    }

    private static void ReadZip64ExtraField(
        Stream stream,
        long extraOffset,
        ushort extraLen,
        ref long uncompSize,
        ref long compSize,
        ref long localOffset)
    {
        byte[] buf = ArrayPool<byte>.Shared.Rent(extraLen);
        try
        {
            ReadExact(stream, extraOffset, buf.AsSpan(0, extraLen));
            ReadOnlySpan<byte> span = buf.AsSpan(0, extraLen);
            int p = 0;
            while (p + 4 <= span.Length)
            {
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(p, 2));
                ushort size = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(p + 2, 2));
                p += 4;
                if (p + size > span.Length)
                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Truncated extra field in central directory.");

                if (id == 0x0001)
                {
                    int q = p;
                    if (uncompSize == 0xFFFFFFFFL && q + 8 <= p + size)
                    {
                        uncompSize = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(q, 8)));
                        q += 8;
                    }
                    if (compSize == 0xFFFFFFFFL && q + 8 <= p + size)
                    {
                        compSize = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(q, 8)));
                        q += 8;
                    }
                    if (localOffset == 0xFFFFFFFFL && q + 8 <= p + size)
                    {
                        localOffset = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(q, 8)));
                    }
                    return;
                }
                p += size;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf, clearArray: true);
        }
    }

    public static void ReadExact(Stream stream, long offset, Span<byte> destination)
    {
        stream.Position = offset;
        int total = 0;
        while (total < destination.Length)
        {
            int read = stream.Read(destination[total..]);
            if (read <= 0)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidArchive, "Unexpected end of ZIP archive stream.");
            total += read;
        }
    }
}
