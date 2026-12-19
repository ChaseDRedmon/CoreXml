namespace System.Text.Xml.Packaging.Zip;

/// <summary>Header metadata describing a validated entry within a ZIP archive.</summary>
public sealed class XmlZipEntryInfo
{
    /// <summary>Initializes a new <see cref="XmlZipEntryInfo"/> instance.</summary>
    /// <param name="normalizedPath">The validated, normalized archive entry path.</param>
    /// <param name="compressedLength">The compressed size reported in the central directory header.</param>
    /// <param name="uncompressedLength">The uncompressed size reported in the central directory header (untrusted until read).</param>
    /// <param name="compressionMethod">The raw ZIP compression method (<c>0</c> = stored, <c>8</c> = deflate).</param>
    /// <param name="hasExtraField">Indicates whether the local or central directory header declares any extra-field bytes.</param>
    /// <param name="localHeaderOffset">The byte offset of the local file header from the start of the archive stream.</param>
    /// <param name="externalAttributes">The raw external file attributes from the central directory header.</param>
    public XmlZipEntryInfo(
        string normalizedPath,
        long compressedLength,
        long uncompressedLength,
        ushort compressionMethod,
        bool hasExtraField,
        long localHeaderOffset,
        uint externalAttributes = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(normalizedPath);
        NormalizedPath = normalizedPath;
        CompressedLength = compressedLength;
        UncompressedLength = uncompressedLength;
        CompressionMethod = compressionMethod;
        HasExtraField = hasExtraField;
        LocalHeaderOffset = localHeaderOffset;
        ExternalAttributes = externalAttributes;
    }

    /// <summary>Gets the validated, normalized archive entry path.</summary>
    public string NormalizedPath { get; }

    /// <summary>Gets the compressed size reported in the central directory header.</summary>
    public long CompressedLength { get; }

    /// <summary>Gets the uncompressed size reported in the central directory header. This value is untrusted and never used in place of runtime byte counting.</summary>
    public long UncompressedLength { get; }

    /// <summary>Gets the raw ZIP compression method (<c>0</c> = stored, <c>8</c> = deflate).</summary>
    public ushort CompressionMethod { get; }

    /// <summary>Gets a value indicating whether the entry's local or central directory header declares extra-field bytes.</summary>
    public bool HasExtraField { get; }

    /// <summary>Gets the byte offset of the entry's local file header from the start of the archive stream.</summary>
    public long LocalHeaderOffset { get; }

    /// <summary>Gets the raw external file attributes from the central directory header.</summary>
    public uint ExternalAttributes { get; }

    internal long DataOffset { get; init; }
    internal ushort LocalCompressionMethod { get; init; }
    internal ushort LocalGeneralPurposeBitFlag { get; init; }
    internal ushort LocalExtraFieldLength { get; init; }
    internal ushort GeneralPurposeBitFlag { get; init; }
    internal ushort CentralExtraFieldLength { get; init; }
    internal int CentralDirectoryIndex { get; init; }
    internal uint Crc32 { get; init; }
    internal string RawEntryName { get; init; } = string.Empty;
}
