using System.Buffers;
using CoreXml.Dom;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

/// <summary>
/// Hardened reader for ECMA-376 Open Packaging Conventions (OPC) packages (<c>.docx</c>, <c>.xlsx</c>,
/// <c>.pptx</c>, <c>.amlx</c>, <c>.nupkg</c>) built on <see cref="XmlZipPackageReader"/> and native
/// <see cref="Utf8XmlReader"/> parsing.
/// </summary>
public sealed class OpcPackageReader : IDisposable
{
    /// <summary>The canonical OPC package relationships part path.</summary>
    public const string PackageRelationshipsPartPath = "_rels/.rels";

    /// <summary>The ECMA-376 relationships XML namespace URI.</summary>
    public const string RelationshipsNamespaceUri = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly XmlZipPackageReader _zip;
    private readonly OpcPackageOptions _options;
    private readonly Dictionary<string, XmlZipEntryInfo> _partsByCaseKey = new(StringComparer.Ordinal);
    private readonly List<string> _partPaths = [];
    private readonly List<OpcRelationship> _packageRelationships;
    private readonly Dictionary<string, IReadOnlyList<OpcRelationship>> _partRelationships = new(StringComparer.Ordinal);
    private bool _disposed;

    private OpcPackageReader(XmlZipPackageReader zip, OpcPackageOptions options)
    {
        _zip = zip;
        _options = options;

        foreach (XmlZipEntryInfo entry in zip.Entries)
        {
            if (!options.AllowInterleavedPieceParts && ZipPathValidator.IsInterleavedPiecePart(entry.NormalizedPath))
            {
                throw new XmlZipPackageException(
                    XmlZipPackageFailureKind.InterleavedPiecePartDisallowed,
                    $"Interleaved OPC piece part '{entry.NormalizedPath}' is disallowed by OpcPackageOptions.AllowInterleavedPieceParts.",
                    entry.NormalizedPath);
            }

            string lower = ZipPathValidator.ToAsciiLowerKey(entry.NormalizedPath);
            _partsByCaseKey[lower] = entry;
            _partPaths.Add(entry.NormalizedPath);
        }

        if (!_partsByCaseKey.TryGetValue(ZipPathValidator.ToAsciiLowerKey(OpcContentTypes.PartPath), out XmlZipEntryInfo? ctEntry))
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidContentTypes,
                $"OPC package is missing required '{OpcContentTypes.PartPath}' part.",
                OpcContentTypes.PartPath);
        }

        byte[] ctBytes = zip.ReadEntryBytesCore(ctEntry);
        ContentTypes = OpcContentTypes.Parse(ctBytes, options.ReaderOptions);

        _packageRelationships = [];
        if (_partsByCaseKey.TryGetValue(ZipPathValidator.ToAsciiLowerKey(PackageRelationshipsPartPath), out XmlZipEntryInfo? rootRelsEntry))
        {
            byte[] relsBytes = zip.ReadEntryBytesCore(rootRelsEntry);
            _packageRelationships = ParseRelationships(relsBytes, PackageRelationshipsPartPath, sourcePartPath: null, options);
        }

        // Eagerly parse & validate all per-part _rels/*.rels so External target guards fail closed on open.
        foreach (XmlZipEntryInfo entry in zip.Entries)
        {
            if (IsPartRelationshipsEntry(entry.NormalizedPath, out string sourcePartPath))
            {
                byte[] relsBytes = zip.ReadEntryBytesCore(entry);
                List<OpcRelationship> rels = ParseRelationships(relsBytes, entry.NormalizedPath, sourcePartPath, options);
                _partRelationships[ZipPathValidator.ToAsciiLowerKey(sourcePartPath)] = rels;
            }
        }
    }

    /// <summary>Opens and validates an OPC package over <paramref name="stream"/>.</summary>
    public static OpcPackageReader Open(Stream stream, OpcPackageOptions? options = null, bool leaveOpen = false)
    {
        OpcPackageOptions effective = options ?? new OpcPackageOptions();
        effective.Limits.Validate();
        XmlZipPackageReader zip = XmlZipPackageReader.OpenOpc(stream, effective.Limits, leaveOpen);
        try
        {
            return new OpcPackageReader(zip, effective);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>Gets the parsed <c>[Content_Types].xml</c> manifest.</summary>
    public OpcContentTypes ContentTypes { get; }

    /// <summary>Gets the validated package-level relationships from <c>_rels/.rels</c>.</summary>
    public IReadOnlyList<OpcRelationship> PackageRelationships => _packageRelationships;

    /// <summary>Gets the normalized part paths present in the package.</summary>
    public IReadOnlyList<string> Parts => _partPaths;

    /// <summary>Gets the effective underlying ZIP package reader.</summary>
    public XmlZipPackageReader PackageReader => _zip;

    /// <summary>Returns the relationships defined for <paramref name="partPath"/>, or an empty list if none exist.</summary>
    public IReadOnlyList<OpcRelationship> GetPartRelationships(string partPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = ZipPathValidator.NormalizeOpcPartPath(partPath, _options.Limits, stripLeadingSlash: true);
        if (_partRelationships.TryGetValue(ZipPathValidator.ToAsciiLowerKey(normalized), out IReadOnlyList<OpcRelationship>? rels))
            return rels;
        return [];
    }

    /// <summary>Gets a value indicating whether the specified part exists (ASCII case-insensitive).</summary>
    public bool PartExists(string partPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = ZipPathValidator.NormalizeOpcPartPath(partPath, _options.Limits, stripLeadingSlash: true);
        return _partsByCaseKey.ContainsKey(ZipPathValidator.ToAsciiLowerKey(normalized));
    }

    /// <summary>Opens a bounded runtime-counting stream for the specified OPC part.</summary>
    public Stream OpenPartStream(string partPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _zip.OpenEntryStreamCore(ResolvePartEntry(partPath));
    }

    /// <summary>Reads all decompressed bytes for the specified OPC part under runtime limit enforcement.</summary>
    public byte[] ReadPartBytes(string partPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _zip.ReadEntryBytesCore(ResolvePartEntry(partPath));
    }

    /// <summary>Virtual-root read delegate hook: returns bytes for <paramref name="partPath"/> or <see langword="null"/> if absent.</summary>
    public byte[]? TryReadPartBytes(string partPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(partPath))
            return null;
        string normalized = ZipPathValidator.NormalizeOpcPartPath(partPath, _options.Limits, stripLeadingSlash: true);
        if (!_partsByCaseKey.TryGetValue(ZipPathValidator.ToAsciiLowerKey(normalized), out XmlZipEntryInfo? entry))
            return null;
        return _zip.ReadEntryBytesCore(entry);
    }

    /// <summary>Opens a streaming <see cref="XmlZipXmlPartReader"/> for the specified OPC XML part (DTD prohibited).</summary>
    public XmlZipXmlPartReader OpenPartXmlReader(string partPath, Utf8XmlReaderOptions options = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = ResolvePartEntry(partPath);
        Stream bounded = _zip.OpenEntryStreamCore(entry);
        return new XmlZipXmlPartReader(bounded, options, _options.Limits.MaxEntryBytes);
    }

    /// <summary>Parses the specified OPC XML part into an <see cref="XmlDocument"/> (DTD prohibited).</summary>
    public XmlDocument ReadPartXmlDocument(string partPath, Utf8XmlReaderOptions options = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        XmlZipEntryInfo entry = ResolvePartEntry(partPath);
        return _zip.ReadXmlDocument(entry.NormalizedPath, options);
    }

    /// <summary>Computes the canonical per-part <c>.rels</c> archive path for <paramref name="sourcePartPath"/>.</summary>
    public static string GetRelationshipsPartPath(string sourcePartPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePartPath);
        string clean = sourcePartPath[0] == '/' ? sourcePartPath[1..] : sourcePartPath;
        int slash = clean.AsSpan().LastIndexOf('/');
        return slash < 0
            ? $"_rels/{clean}.rels"
            : $"{clean[..(slash + 1)]}_rels/{clean[(slash + 1)..]}.rels";
    }

    private XmlZipEntryInfo ResolvePartEntry(string partPath)
    {
        string normalized = ZipPathValidator.NormalizeOpcPartPath(partPath, _options.Limits, stripLeadingSlash: true);
        if (!_partsByCaseKey.TryGetValue(ZipPathValidator.ToAsciiLowerKey(normalized), out XmlZipEntryInfo? entry))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.EntryNotFound, $"OPC part '{normalized}' was not found.", normalized);
        return entry;
    }

    private static bool IsPartRelationshipsEntry(string normalizedPath, out string sourcePartPath)
    {
        sourcePartPath = string.Empty;
        if (string.Equals(normalizedPath, PackageRelationshipsPartPath, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!normalizedPath.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            return false;

        int marker = normalizedPath.IndexOf("_rels/", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            return false;

        if (marker > 0 && normalizedPath[marker - 1] != '/')
            return false;

        string dir = normalizedPath[..marker];
        string file = normalizedPath[(marker + "_rels/".Length)..^".rels".Length];
        if (string.IsNullOrEmpty(file))
            return false;

        sourcePartPath = dir + file;
        return true;
    }

    internal static List<OpcRelationship> ParseRelationships(
        ReadOnlySpan<byte> utf8Xml,
        string relsPartPath,
        string? sourcePartPath,
        OpcPackageOptions options)
    {
        var list = new List<OpcRelationship>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(options.ReaderOptions));
            bool sawRoot = false;
            bool inRel = false;
            string? id = null;
            string? type = null;
            string? target = null;
            string? targetModeStr = null;

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        if (!sawRoot)
                        {
                            if (!reader.LocalNameEquals("Relationships"u8))
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Root element of '{relsPartPath}' must be 'Relationships'.", relsPartPath);
                            sawRoot = true;
                        }
                        else if (reader.LocalNameEquals("Relationship"u8))
                        {
                            inRel = true;
                            id = null;
                            type = null;
                            target = null;
                            targetModeStr = null;
                        }
                        break;

                    case XmlTokenType.Attribute:
                        if (inRel)
                        {
                            if (reader.LocalNameEquals("Id"u8)) id = reader.GetString();
                            else if (reader.LocalNameEquals("Type"u8)) type = reader.GetString();
                            else if (reader.LocalNameEquals("Target"u8)) target = reader.GetString();
                            else if (reader.LocalNameEquals("TargetMode"u8)) targetModeStr = reader.GetString();
                        }
                        break;

                    case XmlTokenType.EndElement:
                        if (inRel)
                        {
                            inRel = false;
                            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(type) || target is null)
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Relationship in '{relsPartPath}' requires Id, Type, and Target attributes.", relsPartPath);

                            if (!ids.Add(id))
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Duplicate relationship Id '{id}' in '{relsPartPath}'.", relsPartPath);

                            OpcTargetMode mode = OpcTargetMode.Internal;
                            if (!string.IsNullOrEmpty(targetModeStr))
                            {
                                if (string.Equals(targetModeStr, "External", StringComparison.Ordinal))
                                    mode = OpcTargetMode.External;
                                else if (string.Equals(targetModeStr, "Internal", StringComparison.Ordinal))
                                    mode = OpcTargetMode.Internal;
                                else
                                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Invalid TargetMode '{targetModeStr}' in '{relsPartPath}'.", relsPartPath);
                            }

                            string? resolved = null;
                            if (mode == OpcTargetMode.External)
                            {
                                if (!options.AllowExternalRelationships)
                                {
                                    throw new XmlZipPackageException(
                                        XmlZipPackageFailureKind.ExternalRelationshipDisallowed,
                                        $"Relationship '{id}' in '{relsPartPath}' uses TargetMode=\"External\" ('{target}') while AllowExternalRelationships is false.",
                                        relsPartPath);
                                }
                            }
                            else
                            {
                                resolved = ResolveInternalTarget(sourcePartPath, target, relsPartPath, options.Limits);
                            }

                            list.Add(new OpcRelationship(id, type, target, mode, resolved));
                        }
                        break;
                }
            }

            if (!sawRoot)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Relationships part '{relsPartPath}' is empty or missing root element.", relsPartPath);
        }
        catch (XmlZipPackageException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, relsPartPath, ex);
        }

        return list;
    }

    internal static string ResolveInternalTarget(
        string? sourcePartPath,
        string target,
        string relsPartPath,
        XmlZipPackageLimits limits)
    {
        if (string.IsNullOrEmpty(target))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidRelationships, $"Internal relationship target in '{relsPartPath}' cannot be empty.", relsPartPath);

        if (target.Contains('\\', StringComparison.Ordinal))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, $"Internal relationship target '{target}' contains backslashes.", relsPartPath);

        if (HasRfc3986Scheme(target))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, $"Internal relationship target '{target}' cannot specify a URI scheme.", relsPartPath);

        // Strip URI fragment if present (e.g. sheet.xml#anchor).
        int hash = target.IndexOf('#', StringComparison.Ordinal);
        string withoutFragment = hash >= 0 ? target[..hash] : target;
        if (string.IsNullOrEmpty(withoutFragment))
            return sourcePartPath ?? string.Empty;

        string combined;
        if (withoutFragment[0] == '/')
        {
            combined = withoutFragment[1..];
        }
        else if (string.IsNullOrEmpty(sourcePartPath))
        {
            combined = withoutFragment;
        }
        else
        {
            int slash = sourcePartPath.AsSpan().LastIndexOf('/');
            string baseDir = slash >= 0 ? sourcePartPath[..(slash + 1)] : string.Empty;
            combined = baseDir + withoutFragment;
        }

        // Resolve relative '.' and '..' segments strictly within the package root (reject escaping above root!).
        ReadOnlySpan<char> combinedSpan = combined.AsSpan();
        char[]? rentedOut = null;
        int[]? rentedStarts = null;
        try
        {
            StackBuffer256<char> outBufStorage = default;
            Span<char> outBuf = combinedSpan.Length <= 256
                ? outBufStorage.AsSpan()
                : (rentedOut = ArrayPool<char>.Shared.Rent(combinedSpan.Length));
            StackBuffer32<int> segmentStartsStorage = default;
            Span<int> segmentStarts = segmentStartsStorage.AsSpan();
            int depth = 0;
            int writePos = 0;

            foreach (Range range in combinedSpan.Split('/'))
            {
                ReadOnlySpan<char> seg = combinedSpan[range];
                if (seg.IsEmpty || seg is ".")
                    continue;

                if (seg is "..")
                {
                    if (depth == 0)
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, $"Internal relationship target '{target}' escapes package root.", relsPartPath);
                    writePos = segmentStarts[--depth];
                }
                else
                {
                    if (depth == segmentStarts.Length)
                    {
                        int[] grown = ArrayPool<int>.Shared.Rent(segmentStarts.Length * 2);
                        segmentStarts.CopyTo(grown);
                        if (rentedStarts is not null)
                            ArrayPool<int>.Shared.Return(rentedStarts, clearArray: true);
                        rentedStarts = grown;
                        segmentStarts = grown;
                    }

                    segmentStarts[depth++] = writePos;
                    if (writePos > 0)
                        outBuf[writePos++] = '/';
                    seg.CopyTo(outBuf[writePos..]);
                    writePos += seg.Length;
                }
            }

            if (depth == 0)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, $"Internal relationship target '{target}' resolved to an empty path.", relsPartPath);

            ReadOnlySpan<char> resolvedSpan = outBuf[..writePos];
            string resolved = resolvedSpan.SequenceEqual(combinedSpan) ? combined : new string(resolvedSpan);
            return ZipPathValidator.NormalizeOpcPartPath(resolved, limits, stripLeadingSlash: false);
        }
        finally
        {
            if (rentedOut is not null)
                ArrayPool<char>.Shared.Return(rentedOut, clearArray: true);
            if (rentedStarts is not null)
                ArrayPool<int>.Shared.Return(rentedStarts, clearArray: true);
        }
    }

    private static bool HasRfc3986Scheme(string target)
    {
        if (target.Length < 2 || !char.IsAsciiLetter(target[0]))
            return false;

        for (int i = 1; i < target.Length; i++)
        {
            char c = target[i];
            if (c == ':')
                return true;
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }
        return false;
    }

    internal static byte[] SerializeRelationships(IReadOnlyList<OpcRelationship> relationships, XmlWriterOptions options = default)
    {
        if (options.MaxDocumentBytes == 0)
            options.MaxDocumentBytes = 16L * 1024 * 1024;
        options.LexicalMode = true;
        options.NamespaceMode = true;

        var buffer = new ArrayBufferWriter<byte>(256 + relationships.Count * 96);
        using var writer = new Utf8XmlWriter(buffer, options);
        writer.XmlDeclaration(includeEncoding: true, standalone: true);
        writer.StartElement("Relationships");
        writer.Attribute("xmlns", RelationshipsNamespaceUri);

        foreach (OpcRelationship rel in relationships)
        {
            writer.StartElement("Relationship");
            writer.Attribute("Id", rel.Id);
            writer.Attribute("Type", rel.Type);
            writer.Attribute("Target", rel.Target);
            if (rel.TargetMode == OpcTargetMode.External)
                writer.Attribute("TargetMode", "External");
            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Disposes the OPC reader and underlying ZIP package reader.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _zip.Dispose();
        }
    }
}
