namespace System.Text.Xml.Packaging.Zip;

/// <summary>Resource and security limits enforced by <see cref="XmlZipPackageReader"/> and <see cref="OpcPackageReader"/>.</summary>
public sealed class XmlZipPackageLimits
{
    /// <summary>Gets a default, immutable-by-convention instance representing standard safe limits.</summary>
    public static XmlZipPackageLimits Default { get; } = new();

    /// <summary>Gets or sets the maximum number of entries permitted in the central directory. Defaults to <c>10,000</c>.</summary>
    public int MaxEntries { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum decompressed bytes permitted for a single entry. Defaults to 64 MiB.</summary>
    public long MaxEntryBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum aggregate decompressed bytes read across all entries in a package. Defaults to 256 MiB.</summary>
    public long MaxTotalBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Gets or sets the maximum allowed decompressed-to-compressed byte ratio per entry. Defaults to <c>100.0</c>.</summary>
    public double MaxCompressionRatio { get; set; } = 100.0;

    /// <summary>Gets or sets the maximum allowed length in UTF-16 code units for an entry or part path. Defaults to <c>512</c>.</summary>
    public int MaxPathLength { get; set; } = 512;

    /// <summary>Gets or sets a value indicating whether zero-byte stored directory entries (names ending with <c>/</c>) are allowed. Defaults to <see langword="true"/>.</summary>
    public bool AllowDirectoryEntries { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether nested archive entry extensions (such as <c>.zip</c> or <c>.docx</c>) are allowed. Defaults to <see langword="false"/>.</summary>
    public bool AllowNestedArchives { get; set; }

    /// <summary>Validates that all configured limit values are positive and finite.</summary>
    public void Validate()
    {
        if (MaxEntries <= 0)
            throw new InvalidOperationException("MaxEntries must be positive.");
        if (MaxEntryBytes <= 0)
            throw new InvalidOperationException("MaxEntryBytes must be positive.");
        if (MaxTotalBytes <= 0)
            throw new InvalidOperationException("MaxTotalBytes must be positive.");
        if (MaxPathLength <= 0)
            throw new InvalidOperationException("MaxPathLength must be positive.");
        if (double.IsNaN(MaxCompressionRatio) || double.IsInfinity(MaxCompressionRatio) || MaxCompressionRatio <= 0.0)
            throw new InvalidOperationException("MaxCompressionRatio must be a finite positive value.");
    }

    internal XmlZipPackageLimits CloneValidated()
    {
        Validate();
        return new XmlZipPackageLimits
        {
            MaxEntries = MaxEntries,
            MaxEntryBytes = MaxEntryBytes,
            MaxTotalBytes = MaxTotalBytes,
            MaxCompressionRatio = MaxCompressionRatio,
            MaxPathLength = MaxPathLength,
            AllowDirectoryEntries = AllowDirectoryEntries,
            AllowNestedArchives = AllowNestedArchives,
        };
    }
}
