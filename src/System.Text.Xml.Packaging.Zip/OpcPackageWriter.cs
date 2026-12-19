using System.IO.Compression;

namespace System.Text.Xml.Packaging.Zip;

/// <summary>
/// Streaming writer for ECMA-376 Open Packaging Conventions (OPC) packages (<c>.docx</c>, <c>.xlsx</c>,
/// <c>.pptx</c>, <c>.amlx</c>, <c>.nupkg</c>). Emits <c>[Content_Types].xml</c>, <c>_rels/.rels</c>,
/// and per-part <c>_rels/*.rels</c> natively via <see cref="Utf8XmlWriter"/> on completion.
/// </summary>
public sealed class OpcPackageWriter : IDisposable
{
    private readonly XmlZipPackageWriter _zip;
    private readonly OpcPackageOptions _options;
    private readonly List<OpcRelationship> _packageRelationships = [];
    private readonly Dictionary<string, List<OpcRelationship>> _partRelationships = new(StringComparer.OrdinalIgnoreCase);
    private bool _finished;
    private bool _disposed;

    private OpcPackageWriter(XmlZipPackageWriter zip, OpcPackageOptions options)
    {
        _zip = zip;
        _options = options;
        ContentTypes = new OpcContentTypes();
        ContentTypes.AddDefault("rels", "application/vnd.openxmlformats-package.relationships+xml");
        ContentTypes.AddDefault("xml", "application/xml");
    }

    /// <summary>Creates a new OPC package writer over <paramref name="stream"/>.</summary>
    public static OpcPackageWriter Create(Stream stream, OpcPackageOptions? options = null, bool leaveOpen = false)
    {
        OpcPackageOptions effective = options ?? new OpcPackageOptions();
        effective.Limits.Validate();
        XmlZipPackageWriter zip = XmlZipPackageWriter.Create(stream, effective.Limits, leaveOpen);
        return new OpcPackageWriter(zip, effective);
    }

    /// <summary>Gets the mutable <see cref="OpcContentTypes"/> manifest emitted to <c>[Content_Types].xml</c>.</summary>
    public OpcContentTypes ContentTypes { get; }

    /// <summary>Registers a package-level relationship written to <c>_rels/.rels</c>.</summary>
    public OpcRelationship AddPackageRelationship(
        string id,
        string type,
        string target,
        OpcTargetMode targetMode = OpcTargetMode.Internal)
    {
        ThrowIfUnavailable();
        OpcRelationship rel = CreateValidatedRelationship(id, type, target, targetMode, sourcePartPath: null);
        _packageRelationships.Add(rel);
        return rel;
    }

    /// <summary>Registers a relationship originating from <paramref name="sourcePartPath"/>.</summary>
    public OpcRelationship AddPartRelationship(
        string sourcePartPath,
        string id,
        string type,
        string target,
        OpcTargetMode targetMode = OpcTargetMode.Internal)
    {
        ThrowIfUnavailable();
        string normalizedSource = ZipPathValidator.NormalizeOpcPartPath(sourcePartPath, _options.Limits, stripLeadingSlash: true);
        OpcRelationship rel = CreateValidatedRelationship(id, type, target, targetMode, normalizedSource);

        if (!_partRelationships.TryGetValue(normalizedSource, out List<OpcRelationship>? list))
        {
            list = [];
            _partRelationships[normalizedSource] = list;
        }
        list.Add(rel);
        return rel;
    }

    /// <summary>Adds a part containing <paramref name="content"/> bytes and records its content type override if needed.</summary>
    public void AddPart(
        string partPath,
        string contentType,
        ReadOnlySpan<byte> content,
        CompressionLevel? compressionLevel = null)
    {
        ThrowIfUnavailable();
        string normalized = RegisterPart(partPath, contentType);
        _zip.AddEntry(normalized, content, compressionLevel ?? _options.CompressionLevel);
    }

    /// <summary>Opens a writable entry stream for an OPC part and records its content type override if needed.</summary>
    public Stream OpenPartStream(
        string partPath,
        string contentType,
        CompressionLevel? compressionLevel = null)
    {
        ThrowIfUnavailable();
        string normalized = RegisterPart(partPath, contentType);
        return _zip.OpenEntryStream(normalized, compressionLevel ?? _options.CompressionLevel);
    }

    /// <summary>
    /// Opens a streaming <see cref="XmlZipXmlPartWriter"/> wrapping <see cref="Utf8XmlStreamWriter"/>
    /// for an OPC XML part with zero full-part buffering.
    /// </summary>
    public XmlZipXmlPartWriter OpenPartXmlWriter(
        string partPath,
        string contentType,
        XmlWriterOptions? options = null,
        CompressionLevel? compressionLevel = null)
    {
        ThrowIfUnavailable();
        string normalized = RegisterPart(partPath, contentType);
        return _zip.OpenXmlWriter(normalized, options ?? _options.WriterOptions, compressionLevel ?? _options.CompressionLevel);
    }

    /// <summary>Emits <c>[Content_Types].xml</c>, <c>_rels/.rels</c>, per-part <c>.rels</c> parts, and finalizes the ZIP archive.</summary>
    public void Finish()
    {
        if (_finished)
            return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        FinishCore();
    }

    private void FinishCore()
    {
        CompressionLevel level = _options.CompressionLevel;
        byte[] ctBytes = ContentTypes.ToUtf8Bytes(_options.WriterOptions ?? default);
        _zip.AddEntry(OpcContentTypes.PartPath, ctBytes, level);

        if (_packageRelationships.Count > 0)
        {
            byte[] relsBytes = OpcPackageReader.SerializeRelationships(_packageRelationships, _options.WriterOptions ?? default);
            _zip.AddEntry(OpcPackageReader.PackageRelationshipsPartPath, relsBytes, level);
        }

        foreach (KeyValuePair<string, List<OpcRelationship>> kvp in _partRelationships)
        {
            if (kvp.Value.Count > 0)
            {
                string relsPath = OpcPackageReader.GetRelationshipsPartPath(kvp.Key);
                byte[] relsBytes = OpcPackageReader.SerializeRelationships(kvp.Value, _options.WriterOptions ?? default);
                _zip.AddEntry(relsPath, relsBytes, level);
            }
        }

        _zip.Finish();
        _finished = true;
    }

    /// <summary>Finishes the OPC package if not already finished and disposes the underlying ZIP writer.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                if (!_finished)
                    FinishCore();
            }
            finally
            {
                _zip.Dispose();
            }
        }
    }

    private string RegisterPart(string partPath, string contentType)
    {
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        string normalized = ZipPathValidator.NormalizeOpcPartPath(partPath, _options.Limits, stripLeadingSlash: true);
        if (!_options.AllowInterleavedPieceParts && ZipPathValidator.IsInterleavedPiecePart(normalized))
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InterleavedPiecePartDisallowed,
                $"Interleaved OPC piece part '{normalized}' is disallowed by OpcPackageOptions.AllowInterleavedPieceParts.",
                normalized);
        }

        string? existing = ContentTypes.GetContentType(normalized);
        if (!string.Equals(existing, contentType, StringComparison.Ordinal))
        {
            ContentTypes.AddOverride(normalized, contentType);
        }
        return normalized;
    }

    private OpcRelationship CreateValidatedRelationship(
        string id,
        string type,
        string target,
        OpcTargetMode targetMode,
        string? sourcePartPath)
    {
        string relsPath = sourcePartPath is null
            ? OpcPackageReader.PackageRelationshipsPartPath
            : OpcPackageReader.GetRelationshipsPartPath(sourcePartPath);

        string? resolved = null;
        if (targetMode == OpcTargetMode.External)
        {
            if (!_options.AllowExternalRelationships)
            {
                throw new XmlZipPackageException(
                    XmlZipPackageFailureKind.ExternalRelationshipDisallowed,
                    $"Relationship '{id}' uses TargetMode=\"External\" while AllowExternalRelationships is false.",
                    relsPath);
            }
        }
        else
        {
            resolved = OpcPackageReader.ResolveInternalTarget(sourcePartPath, target, relsPath, _options.Limits);
        }

        return new OpcRelationship(id, type, target, targetMode, resolved);
    }

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
            throw new InvalidOperationException("The OPC package writer has already been finished.");
    }
}
