using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

/// <summary>
/// Streaming writer for ZIP-based XML containers with spec-compliant OCF/ODF/ASiC stored-first-entry
/// emission and zero full-part buffering XML writing via <see cref="Utf8XmlStreamWriter"/>.
/// </summary>
public sealed class XmlZipPackageWriter : IDisposable
{
    private const ushort VersionNeededDefault = 20;
    private const ushort VersionNeededZip64 = 45;
    private const ushort VersionMadeByDefault = 20;
    private const ushort FlagDataDescriptor = 0x0008;
    private const ushort FlagUtf8 = 0x0800;

    private readonly Stream _stream;
    private readonly CountingWriteStream? _nonSeekCounter;
    private readonly bool _leaveOpen;
    private readonly XmlZipPackageLimits _limits;
    private readonly bool _canSeek;
    private readonly long _baseOffset;
    private readonly List<WrittenEntry> _entries = [];
    private readonly HashSet<string> _caseSeen = [with(StringComparer.Ordinal)];
    private Stream? _activeEntryStream;
    private bool _finished;
    private bool _faulted;
    private bool _disposed;

    private sealed class WrittenEntry
    {
        public required byte[] NameBytes { get; init; }
        public required ushort Flags { get; set; }
        public required ushort Method { get; init; }
        public required long LocalHeaderOffset { get; init; }
        public uint Crc32 { get; set; }
        public long CompressedLength { get; set; }
        public long UncompressedLength { get; set; }
    }

    private XmlZipPackageWriter(Stream stream, bool leaveOpen, XmlZipPackageLimits limits)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            throw new ArgumentException("Stream must be writable.", nameof(stream));

        _stream = stream;
        _leaveOpen = leaveOpen;
        _limits = limits;
        _canSeek = stream.CanSeek;
        _baseOffset = _canSeek ? stream.Position : 0;
        if (!_canSeek)
        {
            _nonSeekCounter = new CountingWriteStream(stream, leaveOpen: leaveOpen);
            _stream = _nonSeekCounter;
        }
    }

    /// <summary>Creates a new ZIP package writer over <paramref name="stream"/>.</summary>
    public static XmlZipPackageWriter Create(Stream stream, XmlZipPackageLimits? limits = null, bool leaveOpen = false)
    {
        XmlZipPackageLimits validated = limits is null ? XmlZipPackageLimits.Default.CloneValidated() : limits.CloneValidated();
        return new XmlZipPackageWriter(stream, leaveOpen, validated);
    }

    /// <summary>
    /// Writes a spec-compliant stored first entry (entry index <c>0</c>, compression method <c>0</c>,
    /// zero extra-field bytes, no data descriptor) for OCF (EPUB), ODF, or ASiC containers.
    /// </summary>
    /// <param name="mediaType">The exact ASCII media type (for example, <c>application/epub+zip</c>).</param>
    /// <param name="entryPath">The entry name; defaults to <c>mimetype</c>.</param>
    public void WriteStoredFirstEntry(string mediaType, string entryPath = "mimetype")
    {
        ThrowIfUnavailable();
        EnsureNoActiveEntry();
        ArgumentException.ThrowIfNullOrEmpty(mediaType);

        if (_entries.Count != 0)
            throw new InvalidOperationException("WriteStoredFirstEntry must be called before any other entries are added.");

        for (int i = 0; i < mediaType.Length; i++)
        {
            if (mediaType[i] > 0x7F)
                throw new ArgumentException("Media type must contain only ASCII characters.", nameof(mediaType));
        }

        string validatedPath = ValidatePath(entryPath, out string lower);
        byte[] nameBytes = Encoding.UTF8.GetBytes(validatedPath);
        byte[] payload = Encoding.ASCII.GetBytes(mediaType);
        uint crc = Crc32Helper.Compute(payload);

        long localOffset = CurrentOffset();
        try
        {
            WriteLocalHeader(nameBytes, flags: 0, method: ZipHeaderInspector.MethodStored, crc, (uint)payload.Length, (uint)payload.Length);
            _stream.Write(payload);
        }
        catch
        {
            _faulted = true;
            throw;
        }

        _caseSeen.Add(lower);
        _entries.Add(new WrittenEntry
        {
            NameBytes = nameBytes,
            Flags = 0,
            Method = ZipHeaderInspector.MethodStored,
            LocalHeaderOffset = localOffset,
            Crc32 = crc,
            CompressedLength = payload.Length,
            UncompressedLength = payload.Length,
        });
    }

    /// <summary>Adds an entry containing <paramref name="content"/> bytes.</summary>
    public void AddEntry(string path, ReadOnlySpan<byte> content, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        Stream s = OpenEntryStream(path, compressionLevel);
        try
        {
            s.Write(content);
        }
        catch
        {
            if (s is BufferedEntryWriteStream buffered)
                buffered.Abort();
            throw;
        }
        finally
        {
            s.Dispose();
        }
    }

    /// <summary>Adds an entry by copying all bytes from <paramref name="content"/>.</summary>
    public void AddEntry(string path, Stream content, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ArgumentNullException.ThrowIfNull(content);
        Stream s = OpenEntryStream(path, compressionLevel);
        try
        {
            content.CopyTo(s);
        }
        catch
        {
            if (s is BufferedEntryWriteStream buffered)
                buffered.Abort();
            throw;
        }
        finally
        {
            s.Dispose();
        }
    }

    /// <summary>Opens a writable entry stream that streams compressed or stored bytes directly to the archive.</summary>
    public Stream OpenEntryStream(string path, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ThrowIfUnavailable();
        EnsureNoActiveEntry();
        if (!Enum.IsDefined(compressionLevel))
            throw new ArgumentOutOfRangeException(nameof(compressionLevel));

        string validatedPath = ValidatePath(path, out string lower);
        byte[] nameBytes = Encoding.UTF8.GetBytes(validatedPath);
        bool useDeflate = compressionLevel != CompressionLevel.NoCompression;
        ushort method = useDeflate ? ZipHeaderInspector.MethodDeflate : ZipHeaderInspector.MethodStored;
        ushort flags = FlagUtf8;
        if (!_canSeek)
            flags |= FlagDataDescriptor;

        long localOffset = CurrentOffset();
        ushort lfhVersionNeeded = localOffset >= uint.MaxValue ? VersionNeededZip64 : VersionNeededDefault;

        var entry = new WrittenEntry
        {
            NameBytes = nameBytes,
            Flags = flags,
            Method = method,
            LocalHeaderOffset = localOffset,
        };

        var rawCounting = new CountingWriteStream(_stream, leaveOpen: true);
        var buffered = new BufferedEntryWriteStream(
            rawCounting,
            useDeflate,
            compressionLevel,
            onClose: (uncompressedLength, crc32) =>
            {
                try
                {
                    long compressedLength = rawCounting.BytesWritten;
                    entry.Crc32 = crc32;
                    entry.CompressedLength = compressedLength;
                    entry.UncompressedLength = uncompressedLength;

                    bool sizesNeedZip64 = compressedLength >= uint.MaxValue || uncompressedLength >= uint.MaxValue;
                    if (_canSeek && !sizesNeedZip64)
                    {
                        long savedPos = _stream.Position;
                        _stream.Position = _baseOffset + localOffset + 14;
                        StackBuffer16<byte> patchStorage = default;
                        Span<byte> patch = patchStorage.AsSpan(12);
                        BinaryPrimitives.WriteUInt32LittleEndian(patch[..4], crc32);
                        BinaryPrimitives.WriteUInt32LittleEndian(patch.Slice(4, 4), (uint)compressedLength);
                        BinaryPrimitives.WriteUInt32LittleEndian(patch.Slice(8, 4), (uint)uncompressedLength);
                        _stream.Write(patch);
                        _stream.Position = savedPos;
                    }
                    else if (sizesNeedZip64)
                    {
                        if (_canSeek)
                        {
                            entry.Flags |= FlagDataDescriptor;
                            long savedPos = _stream.Position;
                            _stream.Position = _baseOffset + localOffset + 4;
                            StackBuffer4<byte> lfhPatchStorage = default;
                            Span<byte> lfhPatch = lfhPatchStorage.AsSpan();
                            BinaryPrimitives.WriteUInt16LittleEndian(lfhPatch[..2], VersionNeededZip64);
                            BinaryPrimitives.WriteUInt16LittleEndian(lfhPatch.Slice(2, 2), entry.Flags);
                            _stream.Write(lfhPatch);
                            _stream.Position = savedPos;
                        }

                        // 24-byte ZIP64 Data Descriptor: signature + CRC32 + 8-byte compressed + 8-byte uncompressed.
                        StackBuffer32<byte> descriptorStorage = default;
                        Span<byte> descriptor = descriptorStorage.AsSpan(24);
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor[..4], ZipHeaderInspector.DataDescriptorSignature);
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(4, 4), crc32);
                        BinaryPrimitives.WriteUInt64LittleEndian(descriptor.Slice(8, 8), (ulong)compressedLength);
                        BinaryPrimitives.WriteUInt64LittleEndian(descriptor.Slice(16, 8), (ulong)uncompressedLength);
                        _stream.Write(descriptor);
                    }
                    else
                    {
                        StackBuffer16<byte> descriptorStorage = default;
                        Span<byte> descriptor = descriptorStorage.AsSpan();
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor[..4], ZipHeaderInspector.DataDescriptorSignature);
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(4, 4), crc32);
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(8, 4), (uint)compressedLength);
                        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.Slice(12, 4), (uint)uncompressedLength);
                        _stream.Write(descriptor);
                    }
                }
                catch
                {
                    _faulted = true;
                    throw;
                }
                finally
                {
                    _activeEntryStream = null;
                }
            },
            onAbort: () =>
            {
                _activeEntryStream = null;
                _faulted = true;
            });

        try
        {
            WriteLocalHeader(nameBytes, flags, method, crc32: 0, compressedLength: 0, uncompressedLength: 0, lfhVersionNeeded);
        }
        catch
        {
            buffered.Abort();
            buffered.Dispose();
            throw;
        }

        _caseSeen.Add(lower);
        _entries.Add(entry);
        _activeEntryStream = buffered;
        return buffered;
    }

    /// <summary>
    /// Opens a streaming <see cref="XmlZipXmlPartWriter"/> wrapping <see cref="Utf8XmlStreamWriter"/>
    /// that writes UTF-8 XML directly into the entry stream with zero full-part buffering.
    /// </summary>
    public XmlZipXmlPartWriter OpenXmlWriter(
        string path,
        XmlWriterOptions? options = null,
        CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        XmlWriterOptions effective = options ?? new XmlWriterOptions { MaxDocumentBytes = _limits.MaxEntryBytes, LexicalMode = true, NamespaceMode = true };
        Stream entryStream = OpenEntryStream(path, compressionLevel);
        return new XmlZipXmlPartWriter(entryStream, effective);
    }

    /// <summary>Finalizes the central directory and end-of-central-directory record and flushes the output stream.</summary>
    public void Finish()
    {
        if (_finished)
            return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("Cannot finish ZIP package after an entry write failed or was aborted.");
        EnsureNoActiveEntry();
        try
        {
            FinishCore();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    private void FinishCore()
    {

        long cdOffset = CurrentOffset();
        StackBuffer64<byte> cdHeaderStorage = default;
        Span<byte> cdHeader = cdHeaderStorage.AsSpan(46);
        StackBuffer32<byte> zip64ExtraStorage = default;
        Span<byte> zip64Extra = zip64ExtraStorage.AsSpan(28);

        foreach (WrittenEntry entry in _entries)
        {
            bool needsZip64 = entry.CompressedLength >= uint.MaxValue
                || entry.UncompressedLength >= uint.MaxValue
                || entry.LocalHeaderOffset >= uint.MaxValue;

            int extraLen = 0;
            if (needsZip64)
            {
                int q = 4;
                if (entry.UncompressedLength >= uint.MaxValue)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(zip64Extra.Slice(q, 8), (ulong)entry.UncompressedLength);
                    q += 8;
                }
                if (entry.CompressedLength >= uint.MaxValue)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(zip64Extra.Slice(q, 8), (ulong)entry.CompressedLength);
                    q += 8;
                }
                if (entry.LocalHeaderOffset >= uint.MaxValue)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(zip64Extra.Slice(q, 8), (ulong)entry.LocalHeaderOffset);
                    q += 8;
                }
                BinaryPrimitives.WriteUInt16LittleEndian(zip64Extra[..2], 0x0001);
                BinaryPrimitives.WriteUInt16LittleEndian(zip64Extra.Slice(2, 2), (ushort)(q - 4));
                extraLen = q;
            }

            cdHeader.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(cdHeader[..4], ZipHeaderInspector.CentralDirectoryHeaderSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(4, 2), VersionMadeByDefault);
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(6, 2), needsZip64 ? VersionNeededZip64 : VersionNeededDefault);
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(8, 2), entry.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(10, 2), entry.Method);
            BinaryPrimitives.WriteUInt32LittleEndian(cdHeader.Slice(16, 4), entry.Crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(cdHeader.Slice(20, 4), (uint)Math.Min(entry.CompressedLength, uint.MaxValue));
            BinaryPrimitives.WriteUInt32LittleEndian(cdHeader.Slice(24, 4), (uint)Math.Min(entry.UncompressedLength, uint.MaxValue));
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(28, 2), (ushort)entry.NameBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(cdHeader.Slice(30, 2), (ushort)extraLen);
            BinaryPrimitives.WriteUInt32LittleEndian(cdHeader.Slice(42, 4), (uint)Math.Min(entry.LocalHeaderOffset, uint.MaxValue));

            _stream.Write(cdHeader);
            _stream.Write(entry.NameBytes);
            if (extraLen > 0)
                _stream.Write(zip64Extra[..extraLen]);
        }

        long cdEnd = CurrentOffset();
        long cdSize = cdEnd - cdOffset;

        if (_entries.Count >= ushort.MaxValue || cdSize >= uint.MaxValue || cdOffset >= uint.MaxValue)
        {
            long zip64EocdOffset = cdEnd;
            StackBuffer64<byte> z64Storage = default;
            Span<byte> z64 = z64Storage.AsSpan(56);
            z64.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(z64[..4], ZipHeaderInspector.Zip64EndOfCentralDirectorySignature);
            BinaryPrimitives.WriteUInt64LittleEndian(z64.Slice(4, 8), 44);
            BinaryPrimitives.WriteUInt16LittleEndian(z64.Slice(12, 2), VersionNeededZip64);
            BinaryPrimitives.WriteUInt16LittleEndian(z64.Slice(14, 2), VersionNeededZip64);
            BinaryPrimitives.WriteUInt64LittleEndian(z64.Slice(24, 8), (ulong)_entries.Count);
            BinaryPrimitives.WriteUInt64LittleEndian(z64.Slice(32, 8), (ulong)_entries.Count);
            BinaryPrimitives.WriteUInt64LittleEndian(z64.Slice(40, 8), (ulong)cdSize);
            BinaryPrimitives.WriteUInt64LittleEndian(z64.Slice(48, 8), (ulong)cdOffset);
            _stream.Write(z64);

            StackBuffer32<byte> locatorStorage = default;
            Span<byte> locator = locatorStorage.AsSpan(20);
            locator.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(locator[..4], ZipHeaderInspector.Zip64EndOfCentralDirectoryLocatorSignature);
            BinaryPrimitives.WriteUInt64LittleEndian(locator.Slice(8, 8), (ulong)zip64EocdOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(locator.Slice(16, 4), 1);
            _stream.Write(locator);
        }

        StackBuffer32<byte> eocdStorage = default;
        Span<byte> eocd = eocdStorage.AsSpan(22);
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[..4], ZipHeaderInspector.EndOfCentralDirectorySignature);
        ushort count16 = (ushort)Math.Min(_entries.Count, ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.Slice(8, 2), count16);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.Slice(10, 2), count16);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.Slice(12, 4), (uint)Math.Min(cdSize, uint.MaxValue));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.Slice(16, 4), (uint)Math.Min(cdOffset, uint.MaxValue));
        _stream.Write(eocd);

        _stream.Flush();
        _finished = true;
    }

    /// <summary>
    /// Disposes the writer and underlying stream (unless <c>leaveOpen</c> was specified).
    /// Unfinished archives are aborted without writing a central directory or EOCD; call <see cref="Finish"/> explicitly to finalize.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                if (!_finished && _activeEntryStream is not null)
                {
                    if (_activeEntryStream is BufferedEntryWriteStream buffered)
                        buffered.Abort();
                    _activeEntryStream.Dispose();
                    _activeEntryStream = null;
                }
            }
            finally
            {
                if (_nonSeekCounter is not null)
                    _nonSeekCounter.Dispose();
                else if (!_leaveOpen)
                    _stream.Dispose();
            }
        }
    }

    private string ValidatePath(string rawPath, out string lower)
    {
        if (_entries.Count >= _limits.MaxEntries)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.MaxEntriesExceeded, string.Create(CultureInfo.InvariantCulture, $"Package exceeds MaxEntries ({_limits.MaxEntries})."), rawPath);

        string normalized = ZipPathValidator.ValidateZipEntryPath(rawPath, _limits, allowDirectoryTrailingSlash: false);
        lower = ZipPathValidator.ToAsciiLowerKey(normalized);
        if (_caseSeen.Contains(lower))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.CaseCollision, $"Duplicate or ASCII case-colliding ZIP entry '{normalized}'.", normalized);

        return normalized;
    }

    private void WriteLocalHeader(byte[] nameBytes, ushort flags, ushort method, uint crc32, uint compressedLength, uint uncompressedLength, ushort versionNeeded = VersionNeededDefault)
    {
        StackBuffer32<byte> lfhStorage = default;
        Span<byte> lfh = lfhStorage.AsSpan(30);
        lfh.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[..4], ZipHeaderInspector.LocalFileHeaderSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh.Slice(4, 2), versionNeeded);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh.Slice(6, 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh.Slice(8, 2), method);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh.Slice(14, 4), crc32);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh.Slice(18, 4), compressedLength);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh.Slice(22, 4), uncompressedLength);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh.Slice(26, 2), (ushort)nameBytes.Length);
        _stream.Write(lfh);
        _stream.Write(nameBytes);
    }

    private long CurrentOffset() => _canSeek ? _stream.Position - _baseOffset : _nonSeekCounter!.BytesWritten;

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
            throw new InvalidOperationException("The package writer has already been finished.");
        if (_faulted)
            throw new InvalidOperationException("The package writer has faulted and cannot accept further writes.");
    }

    private void EnsureNoActiveEntry()
    {
        if (_activeEntryStream is not null)
            throw new InvalidOperationException("Dispose the currently open entry stream before adding another entry.");
    }
}
