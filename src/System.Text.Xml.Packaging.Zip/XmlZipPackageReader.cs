using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Packaging.Zip;

/// <summary>
/// Hardened, bounded reader for ZIP-based XML containers with raw header validation,
/// runtime decompression bomb defenses, OCF/ODF/ASiC stored-first-entry verification,
/// and streaming <see cref="Utf8XmlReader"/> access.
/// </summary>
public sealed class XmlZipPackageReader : IDisposable
{
    private const string MimetypeEntryName = "mimetype";
    private const ushort FlagDataDescriptor = 0x0008;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly XmlZipPackageLimits _limits;
    private readonly PackageByteBudget _budget;
    private readonly object _seekLock = new();
    private readonly List<XmlZipEntryInfo> _entries;
    private readonly System.Collections.ObjectModel.ReadOnlyCollection<string> _directoryEntries;
    private readonly Dictionary<string, XmlZipEntryInfo> _byNormalizedPath;
    private bool _disposed;

    private XmlZipPackageReader(Stream stream, bool leaveOpen, XmlZipPackageLimits limits, bool opcMode)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _limits = limits;
        _budget = new PackageByteBudget(limits.MaxTotalBytes);
        _entries = ZipHeaderInspector.ReadAndValidateEntries(stream, limits, opcMode, out List<string> directoryEntries);
        _directoryEntries = directoryEntries.AsReadOnly();
        _byNormalizedPath = new Dictionary<string, XmlZipEntryInfo>(_entries.Count, StringComparer.Ordinal);
        foreach (XmlZipEntryInfo entry in _entries)
        {
            _byNormalizedPath[entry.NormalizedPath] = entry;
        }
    }

    /// <summary>Opens a ZIP package reader over <paramref name="stream"/> and validates its central directory and local headers.</summary>
    /// <param name="stream">A readable archive stream. Non-seekable streams are buffered up to <see cref="XmlZipPackageLimits.MaxTotalBytes"/>.</param>
    /// <param name="limits">Optional resource and security limits. Uses <see cref="XmlZipPackageLimits.Default"/> when <see langword="null"/>.</param>
    /// <param name="leaveOpen">If <see langword="true"/>, leaves <paramref name="stream"/> open when disposed.</param>
    public static XmlZipPackageReader Open(Stream stream, XmlZipPackageLimits? limits = null, bool leaveOpen = false) =>
        OpenCore(stream, limits, leaveOpen, opcMode: false);

    internal static XmlZipPackageReader OpenOpc(Stream stream, XmlZipPackageLimits? limits, bool leaveOpen) =>
        OpenCore(stream, limits, leaveOpen, opcMode: true);

    private static XmlZipPackageReader OpenCore(Stream stream, XmlZipPackageLimits? limits, bool leaveOpen, bool opcMode)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(stream));

        XmlZipPackageLimits validated = limits is null ? XmlZipPackageLimits.Default.CloneValidated() : limits.CloneValidated();
        if (stream.CanSeek)
            return new XmlZipPackageReader(stream, leaveOpen, validated, opcMode);

        // Buffer non-seekable streams with a strict upper bound so raw header inspection remains safe.
        int maxBufferBytes = (int)Math.Min(validated.MaxTotalBytes, Array.MaxLength);
        var pooled = new XmlPooledBufferWriter(initialCapacity: 16384, zeroBuffersOnDispose: false, maxBytes: maxBufferBytes);
        try
        {
            if (!pooled.TryReadFrom(stream))
            {
                string message = validated.MaxTotalBytes > Array.MaxLength
                    ? string.Create(CultureInfo.InvariantCulture, $"Non-seekable archive exceeded maximum contiguous buffer length ({maxBufferBytes}; configured MaxTotalBytes={validated.MaxTotalBytes}).")
                    : string.Create(CultureInfo.InvariantCulture, $"Non-seekable archive exceeded MaxTotalBytes ({validated.MaxTotalBytes}).");
                throw new XmlZipPackageException(XmlZipPackageFailureKind.MaxTotalBytesExceeded, message);
            }
        }
        catch
        {
            pooled.Dispose();
            throw;
        }

        if (!leaveOpen)
            stream.Dispose();

        var pooledStream = new PooledReadOnlyMemoryStream(pooled);
        try
        {
            return new XmlZipPackageReader(pooledStream, leaveOpen: false, validated, opcMode);
        }
        catch
        {
            pooledStream.Dispose();
            throw;
        }
    }

    private sealed class PooledReadOnlyMemoryStream(XmlPooledBufferWriter owner) : Stream
    {
        private ReadOnlyMemory<byte> _memory = owner.WrittenMemory;
        private int _position;
        private bool _disposed;

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _memory.Length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _position;
            }
            set
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (value < 0 || value > _memory.Length)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _position = (int)value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int available = _memory.Length - _position;
            if (available <= 0 || buffer.IsEmpty)
                return 0;
            int toCopy = Math.Min(available, buffer.Length);
            _memory.Span.Slice(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }

        public override int ReadByte()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_position >= _memory.Length)
                return -1;
            return _memory.Span[_position++];
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _memory.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0 || target > _memory.Length)
                throw new IOException("Attempted to seek outside the buffered archive bounds.");
            _position = (int)target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _disposed = true;
                _memory = default;
                owner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Gets the validated entries in central directory order.</summary>
    public IReadOnlyList<XmlZipEntryInfo> Entries => _entries;

    /// <summary>Gets the validated normalized directory entries (with trailing <c>/</c>) in central directory order.</summary>
    public IReadOnlyList<string> DirectoryEntries => _directoryEntries;

    /// <summary>Gets the effective validated limits for this reader.</summary>
    public XmlZipPackageLimits Limits => _limits;

    /// <summary>Gets the aggregate decompressed bytes read across all entries opened from this reader.</summary>
    public long TotalBytesRead => _budget.TotalBytesRead;

    /// <summary>Gets a value indicating whether an entry with the specified normalized path exists.</summary>
    public bool EntryExists(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return normalizedPath is not null && _byNormalizedPath.ContainsKey(normalizedPath);
    }

    /// <summary>Attempts to retrieve metadata for the specified normalized entry path.</summary>
    public bool TryGetEntry(string normalizedPath, out XmlZipEntryInfo? entryInfo)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _byNormalizedPath.TryGetValue(normalizedPath, out entryInfo);
    }

    /// <summary>
    /// Opens a bounded runtime-counting stream for reading the specified entry's decompressed bytes.
    /// Enforces <see cref="XmlZipPackageLimits.MaxEntryBytes"/>, <see cref="XmlZipPackageLimits.MaxTotalBytes"/>,
    /// and <see cref="XmlZipPackageLimits.MaxCompressionRatio"/> dynamically during reading.
    /// </summary>
    public Stream OpenEntryStream(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        return OpenEntryStreamCore(entry);
    }

    /// <summary>Reads all decompressed bytes for the specified entry under runtime limit enforcement.</summary>
    public byte[] ReadEntryBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        return ReadEntryBytesCore(entry);
    }

    /// <summary>
    /// Virtual-root read delegate hook: returns the decompressed bytes for <paramref name="normalizedPath"/>
    /// if the entry exists, or <see langword="null"/> if not found.
    /// </summary>
    public byte[]? TryReadEntryBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(normalizedPath) || !_byNormalizedPath.TryGetValue(normalizedPath, out XmlZipEntryInfo? entry))
            return null;
        return ReadEntryBytesCore(entry);
    }

    /// <summary>Opens a streaming <see cref="XmlZipXmlPartReader"/> over the specified entry.</summary>
    public XmlZipXmlPartReader OpenXmlReader(string normalizedPath, Utf8XmlReaderOptions options = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        Stream bounded = OpenEntryStreamCore(entry);
        return new XmlZipXmlPartReader(bounded, options, _limits.MaxEntryBytes);
    }

    /// <summary>Parses the specified entry into an <see cref="XmlDocument"/> using bounded UTF-8 reading (DTD prohibited).</summary>
    public XmlDocument ReadXmlDocument(string normalizedPath, Utf8XmlReaderOptions options = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] bytes = ReadEntryBytes(normalizedPath);
        int maxDocBytes = (int)Math.Min(_limits.MaxEntryBytes, int.MaxValue);
        try
        {
            return XmlDocument.Parse(bytes.AsSpan(), options, maxDocBytes);
        }
        catch (XmlProcessingException ex)
        {
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, normalizedPath, ex);
        }
        catch (FormatException ex)
        {
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, normalizedPath, ex);
        }
    }

    /// <summary>
    /// Validates the OCF / ODF / ASiC <c>mimetype</c> stored-first-entry requirement directly against
    /// raw ZIP local file header bytes: entry index <c>0</c> at offset <c>0</c>, compression method <c>0</c> (stored),
    /// zero extra-field length, no data descriptor, and exact ASCII bytes matching <paramref name="expectedMediaType"/>.
    /// </summary>
    /// <param name="expectedMediaType">The exact expected ASCII media type (for example, <c>application/epub+zip</c>).</param>
    public void ValidateStoredFirstEntry(string expectedMediaType)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(expectedMediaType);

        if (_entries.Count == 0)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, "Archive contains no entries; expected stored 'mimetype' first entry.", MimetypeEntryName);

        XmlZipEntryInfo first = _entries[0];
        if (!string.Equals(first.RawEntryName, MimetypeEntryName, StringComparison.Ordinal))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, $"First entry must be '{MimetypeEntryName}', found '{first.RawEntryName}'.", first.NormalizedPath);

        if (first.CentralDirectoryIndex != 0 || first.LocalHeaderOffset != 0)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, "Entry 'mimetype' must appear at index 0 and local header offset 0.", MimetypeEntryName);

        if (first.CompressionMethod != ZipHeaderInspector.MethodStored || first.LocalCompressionMethod != ZipHeaderInspector.MethodStored)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, "Entry 'mimetype' must be stored (compression method 0).", MimetypeEntryName);

        if (first.LocalExtraFieldLength != 0)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, "Entry 'mimetype' local file header must have zero extra-field bytes.", MimetypeEntryName);

        if ((first.GeneralPurposeBitFlag & FlagDataDescriptor) != 0 || (first.LocalGeneralPurposeBitFlag & FlagDataDescriptor) != 0)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidStoredFirstEntry, "Entry 'mimetype' must not use a data descriptor.", MimetypeEntryName);

        byte[] expectedBytes;
        try
        {
            expectedBytes = Encoding.ASCII.GetBytes(expectedMediaType);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("Expected media type must be valid ASCII.", nameof(expectedMediaType), ex);
        }

        for (int i = 0; i < expectedMediaType.Length; i++)
        {
            if (expectedMediaType[i] > 0x7F)
                throw new ArgumentException("Expected media type must contain only ASCII characters.", nameof(expectedMediaType));
        }

        if (first.CompressedLength != expectedBytes.Length || first.UncompressedLength != expectedBytes.Length)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidStoredFirstEntry,
                string.Create(CultureInfo.InvariantCulture, $"Entry 'mimetype' length mismatch: expected {expectedBytes.Length} bytes, got compressed={first.CompressedLength} uncompressed={first.UncompressedLength}."),
                MimetypeEntryName);
        }

        byte[] actual = new byte[expectedBytes.Length];
        lock (_seekLock)
        {
            ZipHeaderInspector.ReadExact(_stream, first.DataOffset, actual);
        }

        if (!actual.AsSpan().SequenceEqual(expectedBytes))
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidStoredFirstEntry,
                $"Entry 'mimetype' contents do not match expected ASCII media type '{expectedMediaType}'.",
                MimetypeEntryName);
        }
    }

    internal XmlZipEntryInfo GetRequiredEntry(string normalizedPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(normalizedPath);
        if (!_byNormalizedPath.TryGetValue(normalizedPath, out XmlZipEntryInfo? entry))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.EntryNotFound, $"Entry '{normalizedPath}' was not found.", normalizedPath);
        return entry;
    }

    internal Stream OpenEntryStreamCore(XmlZipEntryInfo entry)
    {
        var slice = new CountingSliceStream(_stream, entry.DataOffset, entry.CompressedLength, _seekLock);
        Stream inner;
        bool isCompressed;
        switch (entry.CompressionMethod)
        {
            case ZipHeaderInspector.MethodStored:
                inner = slice;
                isCompressed = false;
                break;
            case ZipHeaderInspector.MethodDeflate:
                inner = new DeflateStream(slice, CompressionMode.Decompress, leaveOpen: false);
                isCompressed = true;
                break;
            default:
                slice.Dispose();
                throw new XmlZipPackageException(
                    XmlZipPackageFailureKind.UnsupportedFeature,
                    $"Unsupported ZIP compression method {entry.CompressionMethod} for entry '{entry.NormalizedPath}'.",
                    entry.NormalizedPath);
        }

        return new BoundedCountingStream(inner, slice, _budget, _limits, entry.NormalizedPath, isCompressed);
    }

    internal byte[] ReadEntryBytesCore(XmlZipEntryInfo entry)
    {
        using Stream stream = OpenEntryStreamCore(entry);
        // Never pre-allocate from untrusted ZIP header UncompressedLength.
        using var ms = new MemoryStream(entry.CompressedLength > 0 ? (int)Math.Min(entry.CompressedLength, 1024 * 1024) : 256);
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Disposes the reader and closes the underlying stream unless <c>leaveOpen</c> was specified.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (!_leaveOpen)
                _stream.Dispose();
        }
    }
}
