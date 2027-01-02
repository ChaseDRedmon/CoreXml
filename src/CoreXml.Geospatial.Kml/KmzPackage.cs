using System.IO.Compression;
using CoreXml.Packaging.Zip;

namespace CoreXml.Geospatial.Kml;

/// <summary>Security and archive options for <see cref="KmzPackageReader"/> and <see cref="KmzPackageWriter"/>.</summary>
public sealed class KmzPackageOptions
{
    /// <summary>Gets the default hardened KMZ options.</summary>
    public static KmzPackageOptions Default { get; } = new();

    /// <summary>Gets or sets hardened ZIP package limits (ZIP-slip, duplicate, symlink, nested archive, compression-ratio bomb caps).</summary>
    public XmlZipPackageLimits ZipLimits { get; set; } = new()
    {
        AllowDirectoryEntries = true,
        AllowNestedArchives = false,
        MaxEntries = 1024,
        MaxEntryBytes = 64L * 1024 * 1024,
        MaxTotalBytes = 128L * 1024 * 1024,
        MaxCompressionRatio = 100.0,
    };

    /// <summary>Gets or sets KML reader/writer options (defaults to deny-by-default <see cref="KmlLinkPolicy.DenyAll"/>).</summary>
    public KmlOptions KmlOptions { get; set; } = KmlOptions.Default;

    /// <summary>Gets or sets whether a single root-level <c>*.kml</c> entry may be used when <c>doc.kml</c> is absent. Defaults to <see langword="true"/>.</summary>
    public bool AllowFallbackRootKml { get; set; } = true;
}

/// <summary>
/// Hardened KMZ package reader built over <see cref="XmlZipPackageReader"/>.
/// Enforces ZIP-slip, duplicate-entry, case-collision, symlink, nested-archive, and compression-ratio bomb defenses.
/// </summary>
public sealed class KmzPackageReader : IDisposable
{
    private readonly XmlZipPackageReader _zip;
    private readonly KmzPackageOptions _options;
    private bool _disposed;

    private KmzPackageReader(XmlZipPackageReader zip, KmzPackageOptions options)
    {
        _zip = zip;
        _options = options;
    }

    /// <summary>Gets the underlying hardened <see cref="XmlZipPackageReader"/>.</summary>
    public XmlZipPackageReader PackageReader => _zip;

    /// <summary>Gets the resolved normalized path of the primary KML entry (<c>doc.kml</c> or unique root-level <c>*.kml</c>).</summary>
    public string MainKmlEntryPath { get; private set; } = KmlConstants.MainKmlEntryPath;

    /// <summary>Opens a KMZ archive stream with hardened ZIP validation and primary KML selection.</summary>
    public static KmzPackageReader Open(Stream stream, KmzPackageOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        KmzPackageOptions effective = options ?? KmzPackageOptions.Default;
        XmlZipPackageReader zip;
        try
        {
            zip = XmlZipPackageReader.Open(stream, effective.ZipLimits, leaveOpen);
        }
        catch (XmlZipPackageException)
        {
            throw new KmlException(KmlFailureKind.InvalidArchive, "Invalid or malformed KMZ archive.");
        }

        try
        {
            string mainPath = SelectMainKmlEntry(zip, effective.AllowFallbackRootKml);
            return new KmzPackageReader(zip, effective) { MainKmlEntryPath = mainPath };
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>Opens a streaming <see cref="KmlReader"/> over the selected primary KML entry.</summary>
    public KmlReader OpenMainKmlReader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stream entryStream;
        try
        {
            entryStream = _zip.OpenEntryStream(MainKmlEntryPath);
        }
        catch (Exception ex) when (ex is XmlZipPackageException or InvalidDataException or IOException)
        {
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to open primary KML entry from KMZ archive.");
        }

        GuardedKmzEntryStream? guarded = null;
        try
        {
            guarded = new GuardedKmzEntryStream(entryStream);
            return new KmlReader(guarded, _options.KmlOptions, leaveOpen: false);
        }
        catch
        {
            if (guarded is not null)
                guarded.Dispose();
            else
                entryStream.Dispose();
            throw;
        }
    }

    private sealed class GuardedKmzEntryStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                return inner.Read(buffer, offset, count);
            }
            catch (Exception ex) when (ex is XmlZipPackageException or InvalidDataException)
            {
                throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to decompress KMZ entry stream.");
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Reads and validates the primary KML document from the KMZ package.</summary>
    public KmlDocument ReadMainKml()
    {
        using KmlReader reader = OpenMainKmlReader();
        return reader.ReadDocument();
    }

    /// <summary>Reads raw bytes of a referenced resource entry inside the KMZ package if present.</summary>
    public byte[]? TryReadResourceBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(normalizedPath);
        try
        {
            return _zip.TryReadEntryBytes(normalizedPath);
        }
        catch (Exception ex) when (ex is XmlZipPackageException or InvalidDataException or IOException)
        {
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to read resource entry from KMZ archive.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _zip.Dispose();
    }

    private static string SelectMainKmlEntry(XmlZipPackageReader zip, bool allowFallbackRootKml)
    {
        if (zip.EntryExists(KmlConstants.MainKmlEntryPath))
            return KmlConstants.MainKmlEntryPath;

        if (!allowFallbackRootKml)
            throw new KmlException(KmlFailureKind.InvalidArchive, "KMZ archive is missing required 'doc.kml' entry.", KmlConstants.MainKmlEntryPath);

        string? found = null;
        foreach (XmlZipEntryInfo entry in zip.Entries)
        {
            if (entry.NormalizedPath.IndexOf('/', StringComparison.Ordinal) < 0 && entry.NormalizedPath.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
            {
                if (found is not null)
                    throw new KmlException(KmlFailureKind.InvalidArchive, "KMZ archive contains multiple root-level '.kml' entries and no 'doc.kml'.");
                found = entry.NormalizedPath;
            }
        }

        return found ?? throw new KmlException(KmlFailureKind.InvalidArchive, "KMZ archive contains no 'doc.kml' or root-level '.kml' entry.");
    }
}

/// <summary>
/// KMZ package writer built over <see cref="XmlZipPackageWriter"/>.
/// Writes <c>doc.kml</c> and bounded auxiliary resources with safe path checks.
/// </summary>
public sealed class KmzPackageWriter : IDisposable
{
    private readonly XmlZipPackageWriter _zip;
    private readonly KmzPackageOptions _options;
    private bool _mainWritten;
    private bool _finished;
    private bool _faulted;
    private bool _disposed;

    private KmzPackageWriter(XmlZipPackageWriter zip, KmzPackageOptions options)
    {
        _zip = zip;
        _options = options;
    }

    /// <summary>Creates a KMZ package writer over a writable stream.</summary>
    public static KmzPackageWriter Create(Stream stream, KmzPackageOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        KmzPackageOptions effective = options ?? KmzPackageOptions.Default;
        try
        {
            XmlZipPackageWriter zip = XmlZipPackageWriter.Create(stream, effective.ZipLimits, leaveOpen);
            return new KmzPackageWriter(zip, effective);
        }
        catch (XmlZipPackageException)
        {
            if (!leaveOpen)
                stream.Dispose();
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to initialize KMZ archive writer.");
        }
    }

    /// <summary>Writes the primary <c>doc.kml</c> document.</summary>
    public void WriteMainKml(KmlDocument document, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(document);
        if (_faulted)
            throw new InvalidOperationException("KMZ package writer is faulted and cannot accept further writes.");
        if (_finished)
            throw new InvalidOperationException("KMZ package writer has already been finished.");
        if (_mainWritten)
            throw new InvalidOperationException("doc.kml has already been written.");

        try
        {
            _options.KmlOptions.Validate();
            int maxBytes = (int)Math.Min(_options.KmlOptions.MaxDocumentBytes, Array.MaxLength);
            using var staged = new XmlPooledBufferWriter(initialCapacity: Math.Min(4096, Math.Max(1, maxBytes)), zeroBuffersOnDispose: true, maxBytes: maxBytes);
            using (var kmlWriter = new KmlWriter(staged, _options.KmlOptions))
            {
                kmlWriter.WriteDocument(document);
            }

            _zip.AddEntry(KmlConstants.MainKmlEntryPath, staged.WrittenSpan, compressionLevel);
            _mainWritten = true;
        }
        catch (XmlZipPackageException)
        {
            _faulted = true;
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to write primary KML entry to KMZ archive.");
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Writes raw UTF-8 bytes as the primary <c>doc.kml</c> entry.</summary>
    public void WriteMainKmlBytes(ReadOnlySpan<byte> utf8Kml, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("KMZ package writer is faulted and cannot accept further writes.");
        if (_finished)
            throw new InvalidOperationException("KMZ package writer has already been finished.");
        if (_mainWritten)
            throw new InvalidOperationException("doc.kml has already been written.");

        try
        {
            _zip.AddEntry(KmlConstants.MainKmlEntryPath, utf8Kml, compressionLevel);
            _mainWritten = true;
        }
        catch (XmlZipPackageException)
        {
            _faulted = true;
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to write primary KML entry to KMZ archive.");
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Adds an auxiliary resource entry (for example <c>files/icon.png</c>) to the KMZ archive.</summary>
    public void AddResource(string entryPath, ReadOnlySpan<byte> content, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entryPath);
        if (_faulted)
            throw new InvalidOperationException("KMZ package writer is faulted and cannot accept further writes.");
        if (_finished)
            throw new InvalidOperationException("KMZ package writer has already been finished.");

        try
        {
            _zip.AddEntry(entryPath, content, compressionLevel);
        }
        catch (XmlZipPackageException)
        {
            _faulted = true;
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to write auxiliary resource entry to KMZ archive.");
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Finalizes the central directory of the KMZ archive.</summary>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("KMZ package writer is faulted and cannot be finalized.");
        if (_finished)
            return;

        try
        {
            _zip.Finish();
            _finished = true;
        }
        catch (XmlZipPackageException)
        {
            _faulted = true;
            throw new KmlException(KmlFailureKind.InvalidArchive, "Failed to finalize KMZ archive.");
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _zip.Dispose();
    }
}
