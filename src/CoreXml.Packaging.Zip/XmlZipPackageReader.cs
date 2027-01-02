using System.Globalization;
using System.IO.Compression;
using System.Text;
using CoreXml.Dom;

namespace CoreXml.Packaging.Zip;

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
        var pooled = new XmlPooledBufferWriter(initialCapacity: 16384, zeroBuffersOnDispose: true, maxBytes: maxBufferBytes);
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

        var pooledStream = pooled.AsReadStream(leaveOpen: false);
        XmlZipPackageReader reader;
        try
        {
            reader = new XmlZipPackageReader(pooledStream, leaveOpen: false, validated, opcMode);
        }
        catch
        {
            pooledStream.Dispose();
            throw;
        }

        if (!leaveOpen)
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        return reader;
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

    /// <summary>
    /// Opens a bounded runtime-counting stream for reading the specified entry's decompressed bytes,
    /// enforcing the stricter of <see cref="XmlZipPackageLimits.MaxEntryBytes"/> and <paramref name="maxBytes"/>
    /// along with <see cref="XmlZipPackageLimits.MaxTotalBytes"/> and <see cref="XmlZipPackageLimits.MaxCompressionRatio"/>.
    /// </summary>
    /// <param name="normalizedPath">The exact normalized entry path.</param>
    /// <param name="maxBytes">The per-call maximum decompressed byte cap (must be positive; cannot relax <see cref="XmlZipPackageLimits.MaxEntryBytes"/>).</param>
    public Stream OpenEntryStream(string normalizedPath, long maxBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        return OpenEntryStreamCore(entry, maxBytes);
    }

    /// <summary>Reads all decompressed bytes for the specified entry under runtime limit enforcement.</summary>
    public byte[] ReadEntryBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        return ReadEntryBytesCore(entry);
    }

    /// <summary>
    /// Reads all decompressed bytes for the specified entry under runtime limit enforcement,
    /// enforcing the stricter of <see cref="XmlZipPackageLimits.MaxEntryBytes"/> and <paramref name="maxBytes"/>.
    /// </summary>
    /// <param name="normalizedPath">The exact normalized entry path.</param>
    /// <param name="maxBytes">The per-call maximum decompressed byte cap (must be positive; cannot relax <see cref="XmlZipPackageLimits.MaxEntryBytes"/>).</param>
    public byte[] ReadEntryBytes(string normalizedPath, long maxBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        XmlZipEntryInfo entry = GetRequiredEntry(normalizedPath);
        return ReadEntryBytesCore(entry, maxBytes);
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

    /// <summary>
    /// Virtual-root read delegate hook: returns the decompressed bytes for <paramref name="normalizedPath"/>
    /// under the stricter of <see cref="XmlZipPackageLimits.MaxEntryBytes"/> and <paramref name="maxBytes"/>
    /// if the entry exists, or <see langword="null"/> if not found.
    /// </summary>
    /// <param name="normalizedPath">The exact normalized entry path.</param>
    /// <param name="maxBytes">The per-call maximum decompressed byte cap (must be positive; cannot relax <see cref="XmlZipPackageLimits.MaxEntryBytes"/>).</param>
    public byte[]? TryReadEntryBytes(string normalizedPath, long maxBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (string.IsNullOrEmpty(normalizedPath) || !_byNormalizedPath.TryGetValue(normalizedPath, out XmlZipEntryInfo? entry))
            return null;
        return ReadEntryBytesCore(entry, maxBytes);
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
        catch (NotSupportedException ex)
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

    internal Stream OpenEntryStreamCore(XmlZipEntryInfo entry, long? maxEntryBytes = null)
    {
        long effectiveMaxBytes = maxEntryBytes.HasValue
            ? Math.Min(_limits.MaxEntryBytes, maxEntryBytes.Value)
            : _limits.MaxEntryBytes;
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

        return new BoundedCountingStream(inner, slice, _budget, _limits, entry.NormalizedPath, isCompressed, effectiveMaxBytes);
    }

    internal byte[] ReadEntryBytesCore(XmlZipEntryInfo entry, long? maxEntryBytes = null)
    {
        long effectiveMaxBytes = maxEntryBytes.HasValue
            ? Math.Min(_limits.MaxEntryBytes, maxEntryBytes.Value)
            : _limits.MaxEntryBytes;
        using Stream stream = OpenEntryStreamCore(entry, effectiveMaxBytes);
        // Never pre-allocate from untrusted ZIP header UncompressedLength.
        // BoundedCountingStream enforces MaxEntryBytes (and any stricter per-call maxBytes) with XmlZipPackageException.
        int pooledMax = (int)Math.Min(effectiveMaxBytes, Array.MaxLength);
        int initialCapacity = entry.CompressedLength > 0
            ? (int)Math.Min(Math.Min(entry.CompressedLength, pooledMax), 1024 * 1024)
            : Math.Min(256, pooledMax);
        using var pooled = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: pooledMax);
        try
        {
            if (!pooled.TryReadFrom(stream))
                throw new XmlZipPackageException(XmlZipPackageFailureKind.MaxEntryBytesExceeded, $"Entry '{entry.NormalizedPath}' exceeded maximum contiguous buffer length.", entry.NormalizedPath);
        }
        catch (InvalidDataException ex)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidArchive,
                $"Entry '{entry.NormalizedPath}' contains corrupt compressed data.",
                entry.NormalizedPath,
                ex);
        }
        return pooled.ToArray();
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
