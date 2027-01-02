using System.Buffers;
using System.Text;
using CoreXml.Dom;
using StxDomDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.Packaging.Asic;

internal sealed class AsicManifestDocument
{
    public string RootMediaType { get; }
    public IReadOnlyDictionary<string, string> FileEntries { get; }

    public AsicManifestDocument(string rootMediaType, Dictionary<string, string> fileEntries)
    {
        RootMediaType = rootMediaType;
        FileEntries = fileEntries;
    }
}

internal static class AsicManifestCodec
{
    public static byte[] WriteManifest(IReadOnlyList<AsicEntryInput> payloadEntries, string rootMediaType, AsicLimits limits)
    {
        using var buf = new XmlPooledBufferWriter(Math.Max(512, payloadEntries.Count * 128 + 256), zeroBuffersOnDispose: true);
        WriteManifest(buf, payloadEntries, rootMediaType, limits);
        return buf.WrittenSpan.ToArray();
    }

    public static void WriteManifest(IBufferWriter<byte> destination, IReadOnlyList<AsicEntryInput> payloadEntries, string rootMediaType, AsicLimits limits)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var opts = new XmlWriterOptions
        {
            MaxDepth = Math.Max(8, limits.MaxXmlDepth),
            MaxNameLength = 1024,
            MaxAttributes = Math.Max(8, limits.MaxAttributesPerElement),
            MaxDocumentBytes = limits.MaxManifestBytes,
            NamespaceMode = true,
            LexicalMode = true,
        };

        try
        {
            using var w = new Utf8XmlWriter(destination, opts);
            w.XmlDeclaration(includeEncoding: true, standalone: null);
            w.StartElement("manifest:manifest");
            w.Attribute("xmlns:manifest", AsicConstants.OdfManifestNamespace);
            w.Attribute("manifest:version", "1.2");

            w.StartElement("manifest:file-entry");
            w.Attribute("manifest:full-path", "/");
            w.Attribute("manifest:media-type", rootMediaType);
            w.EndElement();

            for (int i = 0; i < payloadEntries.Count; i++)
            {
                AsicEntryInput entry = payloadEntries[i];
                AsicUriCodec.ValidateMediaType(entry.MediaType, entry.Path);
                w.StartElement("manifest:file-entry");
                w.Attribute("manifest:full-path", entry.Path);
                w.Attribute("manifest:media-type", entry.MediaType);
                w.EndElement();
            }

            w.EndElement();
            w.Complete();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_MANIFEST_TOO_LARGE", "Generated META-INF/manifest.xml exceeds MaxManifestBytes.", AsicConstants.ManifestEntryPath, ex);
        }
    }

    public static AsicManifestDocument ParseAndValidateManifest(ReadOnlySpan<byte> manifestXmlUtf8, AsicLimits limits)
    {
        if (manifestXmlUtf8.IsEmpty)
            throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_EMPTY", "META-INF/manifest.xml is empty.", AsicConstants.ManifestEntryPath);
        if (manifestXmlUtf8.Length > limits.MaxManifestBytes)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_MANIFEST_TOO_LARGE", "META-INF/manifest.xml exceeds MaxManifestBytes.", AsicConstants.ManifestEntryPath);

        // Reject comments, processing instructions (other than leading XML declaration), and DTDs.
        RejectCommentsAndProcessingInstructions(manifestXmlUtf8, limits, AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_DISALLOWED_TOKEN", AsicConstants.ManifestEntryPath);

        StxDomDocument doc;
        try
        {
            doc = StxDomDocument.Parse(
                manifestXmlUtf8,
                new XmlDocumentOptions
                {
                    MaxDocumentBytes = limits.MaxManifestBytes,
                    ReaderOptions = new Utf8XmlReaderOptions
                    {
                        MaxDepth = limits.MaxXmlDepth,
                        MaxAttributes = limits.MaxAttributesPerElement,
                        MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    },
                });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MALFORMED", "META-INF/manifest.xml is malformed or uses prohibited XML features.", AsicConstants.ManifestEntryPath, ex);
        }

        using (doc)
        {
            XmlElementView root = doc.RootElement;
            if (!root.LocalNameEquals("manifest") || !root.NamespaceUriEquals(AsicConstants.OdfManifestNamespace))
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_BAD_ROOT", "META-INF/manifest.xml root element must be manifest:manifest in the ODF 1.2 namespace.", AsicConstants.ManifestEntryPath);

            string? version = null;
            foreach (XmlAttributeView attr in root.EnumerateAttributes())
            {
                if (attr.NamespaceUriEquals(AsicConstants.OdfManifestNamespace) && attr.LocalNameEquals("version"u8))
                {
                    version = attr.Value;
                }
                else
                {
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_UNEXPECTED_ATTR", $"Unexpected attribute '{attr.LocalName}' on manifest:manifest.", AsicConstants.ManifestEntryPath);
                }
            }

            if (!string.Equals(version, "1.2", StringComparison.Ordinal))
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_BAD_VERSION", "META-INF/manifest.xml must declare manifest:version=\"1.2\".", AsicConstants.ManifestEntryPath);

            string? rootMediaType = null;
            var fileEntries = new Dictionary<string, string>(StringComparer.Ordinal);
            var caseSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (XmlElementView child in root.EnumerateElements())
            {
                if (!child.LocalNameEquals("file-entry") || !child.NamespaceUriEquals(AsicConstants.OdfManifestNamespace))
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_UNEXPECTED_ELEMENT", "Unexpected child element in META-INF/manifest.xml.", AsicConstants.ManifestEntryPath);

                // No child elements allowed inside manifest:file-entry for ASiC-E Baseline.
                foreach (XmlElementView _ in child.EnumerateElements())
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_UNEXPECTED_ELEMENT", "Unexpected nested element inside manifest:file-entry.", AsicConstants.ManifestEntryPath);

                string? fullPath = null;
                string? mediaType = null;
                foreach (XmlAttributeView attr in child.EnumerateAttributes())
                {
                    if (attr.NamespaceUriEquals(AsicConstants.OdfManifestNamespace) && attr.LocalNameEquals("full-path"u8))
                        fullPath = attr.Value;
                    else if (attr.NamespaceUriEquals(AsicConstants.OdfManifestNamespace) && attr.LocalNameEquals("media-type"u8))
                        mediaType = attr.Value;
                    else
                        throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_UNEXPECTED_ATTR", $"Unexpected attribute '{attr.LocalName}' on manifest:file-entry.", AsicConstants.ManifestEntryPath);
                }

                if (string.IsNullOrEmpty(fullPath))
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MISSING_PATH", "manifest:file-entry is missing manifest:full-path.", AsicConstants.ManifestEntryPath);
                if (mediaType is null)
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MISSING_MEDIA_TYPE", "manifest:file-entry is missing manifest:media-type.", fullPath);

                AsicUriCodec.ValidateMediaType(mediaType, fullPath);

                if (string.Equals(fullPath, "/", StringComparison.Ordinal))
                {
                    if (rootMediaType is not null)
                        throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_DUPLICATE_ROOT", "Duplicate root '/' file-entry in META-INF/manifest.xml.", AsicConstants.ManifestEntryPath);
                    rootMediaType = mediaType;
                    continue;
                }

                _ = AsicUriCodec.ValidateEntryPath(fullPath, limits.MaxPathLength, allowSubdirectories: true);
                if (AsicUriCodec.IsMetaInfPath(fullPath))
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_METAINF_FORBIDDEN", "META-INF/ entries must not be declared as payload file-entries in META-INF/manifest.xml.", fullPath);
                if (string.Equals(fullPath, AsicConstants.MimetypeEntryPath, StringComparison.OrdinalIgnoreCase))
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MIMETYPE_FORBIDDEN", "Entry 'mimetype' must not appear in META-INF/manifest.xml.", fullPath);
                if (!caseSeen.Add(fullPath))
                    throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_DUPLICATE_ENTRY", $"Duplicate or case-colliding manifest entry '{fullPath}'.", fullPath);
                if (fileEntries.Count >= limits.MaxEntries)
                    throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_ENTRIES", "Manifest file-entry count exceeds MaxEntries.", AsicConstants.ManifestEntryPath);

                fileEntries.Add(fullPath, mediaType);
            }

            if (rootMediaType is null)
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MISSING_ROOT", "META-INF/manifest.xml is missing required root '/' file-entry.", AsicConstants.ManifestEntryPath);

            if (!string.Equals(rootMediaType, AsicConstants.AsicEMediaType, StringComparison.Ordinal))
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_BAD_ROOT_MEDIA_TYPE", $"Root '/' manifest media-type must be '{AsicConstants.AsicEMediaType}'.", AsicConstants.ManifestEntryPath);

            return new AsicManifestDocument(rootMediaType, fileEntries);
        }
    }

    internal static void RejectCommentsAndProcessingInstructions(
        ReadOnlySpan<byte> utf8Xml,
        AsicLimits limits,
        AsicFailureKind failureKind,
        string failureCode,
        string entryPath)
    {
        try
        {
            var reader = new Utf8XmlReader(
                utf8Xml,
                isFinalBlock: true,
                new Utf8XmlReaderState(new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxXmlDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                }));
            int depth = 0;
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.Comment)
                    throw new AsicException(failureKind, failureCode, $"XML comments are forbidden in '{entryPath}'.", entryPath);
                if (reader.TokenType == XmlTokenType.ProcessingInstruction)
                    throw new AsicException(failureKind, failureCode, $"XML processing instructions are forbidden in '{entryPath}'.", entryPath);
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!reader.IsEmptyElement)
                        depth++;
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                else if (string.Equals(entryPath, AsicConstants.ManifestEntryPath, StringComparison.Ordinal) && depth >= 1)
                {
                    if (reader.TokenType == XmlTokenType.CData)
                        throw new AsicException(failureKind, failureCode, $"CDATA sections are forbidden in '{entryPath}'.", entryPath);
                    if (reader.TokenType == XmlTokenType.Text)
                    {
                        ReadOnlySpan<byte> val = reader.ValueSpan;
                        for (int i = 0; i < val.Length; i++)
                        {
                            if (val[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                                throw new AsicException(failureKind, failureCode, $"Unexpected non-whitespace text in '{entryPath}'.", entryPath);
                        }
                    }
                }
            }
        }
        catch (AsicException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            throw new AsicException(failureKind, failureCode, $"XML input '{entryPath}' is malformed or uses prohibited features.", entryPath, ex);
        }
    }
}
