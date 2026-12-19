namespace System.Text.Xml.Packaging.Zip;

/// <summary>Categorizes failures encountered while reading, validating, or writing XML ZIP and OPC packages.</summary>
public enum XmlZipPackageFailureKind
{
    /// <summary>The archive structure or ZIP header metadata is invalid or corrupt.</summary>
    InvalidArchive = 1,

    /// <summary>An entry or part path violates safety or normalization rules.</summary>
    InvalidPath = 2,

    /// <summary>The archive contains two entries with the exact same normalized path.</summary>
    DuplicateEntry = 3,

    /// <summary>The archive contains two entries whose normalized paths collide under ASCII case-insensitive comparison.</summary>
    CaseCollision = 4,

    /// <summary>An archive entry declares Unix symbolic link mode bits (<c>0xA000</c>).</summary>
    SymlinkEntry = 5,

    /// <summary>An archive entry has a nested archive extension while nested archives are disallowed.</summary>
    NestedArchive = 6,

    /// <summary>The archive exceeds <see cref="XmlZipPackageLimits.MaxEntries"/>.</summary>
    MaxEntriesExceeded = 7,

    /// <summary>An entry exceeds <see cref="XmlZipPackageLimits.MaxEntryBytes"/> during runtime decompression.</summary>
    MaxEntryBytesExceeded = 8,

    /// <summary>Aggregate bytes read across entries exceed <see cref="XmlZipPackageLimits.MaxTotalBytes"/>.</summary>
    MaxTotalBytesExceeded = 9,

    /// <summary>An entry exceeds <see cref="XmlZipPackageLimits.MaxCompressionRatio"/> during runtime decompression.</summary>
    CompressionRatioExceeded = 10,

    /// <summary>The requested entry or part does not exist in the package.</summary>
    EntryNotFound = 11,

    /// <summary>The stored first entry failed OCF/ODF/ASiC validation.</summary>
    InvalidStoredFirstEntry = 12,

    /// <summary>The OPC <c>[Content_Types].xml</c> part is missing or invalid.</summary>
    InvalidContentTypes = 13,

    /// <summary>An OPC <c>.rels</c> part is invalid or contains a forbidden target.</summary>
    InvalidRelationships = 14,

    /// <summary>An OPC relationship uses <c>TargetMode="External"</c> while external relationships are disallowed.</summary>
    ExternalRelationshipDisallowed = 15,

    /// <summary>The OPC package contains interleaved piece parts while piece parts are disallowed.</summary>
    InterleavedPiecePartDisallowed = 16,

    /// <summary>An XML part failed well-formedness or security validation (including DTD rejection).</summary>
    InvalidXml = 17,

    /// <summary>The archive uses an unsupported ZIP feature (such as encryption or multi-disk spanning).</summary>
    UnsupportedFeature = 18,
}

/// <summary>Exception thrown when a ZIP or OPC package fails structural, security, or resource-limit validation.</summary>
public sealed class XmlZipPackageException : Exception
{
    /// <summary>Gets the failure category.</summary>
    public XmlZipPackageFailureKind FailureKind { get; }

    /// <summary>Gets the normalized entry or part path associated with the failure, or <see langword="null"/> if not applicable.</summary>
    public string? EntryPath { get; }

    /// <summary>Initializes a new <see cref="XmlZipPackageException"/>.</summary>
    /// <param name="failureKind">The failure category.</param>
    /// <param name="message">A human-readable error message.</param>
    /// <param name="entryPath">Optional normalized entry or part path associated with the failure.</param>
    /// <param name="innerException">Optional inner exception.</param>
    public XmlZipPackageException(
        XmlZipPackageFailureKind failureKind,
        string message,
        string? entryPath = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        EntryPath = entryPath;
    }
}
