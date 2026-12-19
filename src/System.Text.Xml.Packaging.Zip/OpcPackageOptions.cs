using System.IO.Compression;

namespace System.Text.Xml.Packaging.Zip;

/// <summary>Specifies whether an ECMA-376 OPC relationship targets a part inside the package or an external resource.</summary>
public enum OpcTargetMode
{
    /// <summary>The relationship target resolves to a part inside the OPC package.</summary>
    Internal = 0,

    /// <summary>The relationship target references an external URI outside the OPC package.</summary>
    External = 1,
}

/// <summary>Configuration options for <see cref="OpcPackageReader"/> and <see cref="OpcPackageWriter"/>.</summary>
public sealed class OpcPackageOptions
{
    /// <summary>Gets a default, standard-hardened OPC options instance.</summary>
    public static OpcPackageOptions Default { get; } = new();

    /// <summary>Gets or sets the underlying ZIP container resource and security limits.</summary>
    public XmlZipPackageLimits Limits { get; set; } = new();

    /// <summary>
    /// Gets or sets a value indicating whether <c>TargetMode="External"</c> relationships are allowed.
    /// Defaults to <see langword="false"/> (fail-closed guard against SSRF and remote template injection).
    /// </summary>
    public bool AllowExternalRelationships { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether ECMA-376 interleaved piece parts (<c>[0].piece</c> / <c>.last.piece</c>)
    /// are permitted. Defaults to <see langword="false"/>.
    /// </summary>
    public bool AllowInterleavedPieceParts { get; set; }

    /// <summary>Gets or sets the default compression level used by <see cref="OpcPackageWriter"/>. Defaults to <see cref="CompressionLevel.Fastest"/>.</summary>
    public CompressionLevel CompressionLevel { get; set; } = CompressionLevel.Fastest;

    /// <summary>Gets or sets default <see cref="Utf8XmlReaderOptions"/> applied when reading OPC XML parts.</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; set; }

    /// <summary>Gets or sets default <see cref="XmlWriterOptions"/> applied when writing OPC XML parts. When <see langword="null"/>, <see cref="XmlWriterOptions.MaxDocumentBytes"/> tracks <see cref="XmlZipPackageLimits.MaxEntryBytes"/>.</summary>
    public XmlWriterOptions? WriterOptions { get; set; }
}
