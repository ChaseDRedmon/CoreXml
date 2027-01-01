using System.Globalization;
using System.Text;

namespace CoreXml.Media.Imf;

/// <summary>
/// Streaming UTF-8 reader for SMPTE IMF package manifests (<c>VOLINDEX</c>, <c>ASSETMAP</c>, <c>PKL</c>, <c>CPL</c>, <c>OPL</c>)
/// with strict canonical IMP root path and symlink confinement.
/// Note: exact SMPTE ST 2067/429 schema year suffixes remain unverified against licensed specifications.
/// </summary>
public static class ImfPackageReader
{
    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        SkipComments = true,
        SkipProcessingInstructions = true,
        SkipWhitespace = true,
        MaxDepth = 128,
        MaxAttributes = 128,
    };

    /// <summary>Resolves an IMP-relative path under strict canonical root and symlink confinement.</summary>
    public static string ResolveAssetPath(string impRootDirectory, string relativePath) =>
        ImfPathConfinement.ResolveAssetPath(impRootDirectory, relativePath);

    /// <summary>Loads an Interoperable Master Package (IMP) from disk under strict path and symlink confinement.</summary>
    public static ImfPackage ReadPackage(string impRootDirectory, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        string rootWithSep = ImfPathConfinement.CanonicalizeRoot(impRootDirectory);

        string volPath = FindManifestFile(rootWithSep, "VOLINDEX.xml", "VOLINDEX");
        string mapPath = FindManifestFile(rootWithSep, "ASSETMAP.xml", "ASSETMAP");

        ImfVolumeIndex volIndex = ReadVolumeIndex(ReadBoundedFile(volPath, opts.MaxXmlBytes), opts);
        ImfAssetMap assetMap = ReadAssetMap(ReadBoundedFile(mapPath, opts.MaxXmlBytes), opts);

        var pkls = new List<ImfPackingList>();
        var cpls = new List<ImfCompositionPlaylist>();
        var opls = new List<ImfOutputProfileList>();

        for (int i = 0; i < assetMap.Assets.Count; i++)
        {
            ImfAssetEntry entry = assetMap.Assets[i];
            if (entry.Chunks.Count == 0)
                continue;

            // Always confine every chunk path even if non-XML!
            string firstPath = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, entry.Chunks[0].Path);
            for (int c = 1; c < entry.Chunks.Count; c++)
                _ = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, entry.Chunks[c].Path);

            if (!File.Exists(firstPath))
                continue;

            if (entry.IsPackingList)
            {
                pkls.Add(ReadPackingList(ReadBoundedFile(firstPath, opts.MaxXmlBytes), opts));
            }
            else if (firstPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                byte[] xmlBytes = ReadBoundedFile(firstPath, opts.MaxXmlBytes);
                string? rootLocal = PeekRootLocalName(xmlBytes, opts.MaxDepth);
                if (string.Equals(rootLocal, "CompositionPlaylist", StringComparison.Ordinal))
                    cpls.Add(ReadCompositionPlaylist(xmlBytes, opts));
                else if (string.Equals(rootLocal, "OutputProfileList", StringComparison.Ordinal))
                    opls.Add(ReadOutputProfileList(xmlBytes, opts));
                else if (string.Equals(rootLocal, "PackingList", StringComparison.Ordinal))
                    pkls.Add(ReadPackingList(xmlBytes, opts));
            }
        }

        return new ImfPackage(rootWithSep, volIndex, assetMap, pkls, cpls, opls);
    }

    /// <summary>Parses a SMPTE <c>VOLINDEX</c> document from UTF-8 bytes.</summary>
    public static ImfVolumeIndex ReadVolumeIndex(ReadOnlySpan<byte> utf8Xml, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        EnsureBounded(utf8Xml.Length, opts);
        try
        {
            var reader = CreateReader(utf8Xml, opts);
            if (!MoveToRoot(ref reader, "VolumeIndex"u8))
                throw new ImfException("IMF_INVALID_VOLINDEX", "Expected root <VolumeIndex> element.");

            int index = 1;
            bool hasCurrent = SkipStartAttrs(ref reader);
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (reader.LocalNameSpan.SequenceEqual("Index"u8))
                    {
                        string text = ReadElementText(ref reader, ref hasCurrent);
                        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                            throw new ImfException("IMF_INVALID_VOLINDEX", "Invalid VolumeIndex <Index> value.");
                        continue;
                    }
                    SkipBody(ref reader, ref hasCurrent);
                    continue;
                }
                hasCurrent = reader.Read();
            }
            return new ImfVolumeIndex(index, ".");
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed VOLINDEX XML.");
        }
    }

    /// <summary>Parses a SMPTE <c>ASSETMAP</c> document from UTF-8 bytes.</summary>
    public static ImfAssetMap ReadAssetMap(ReadOnlySpan<byte> utf8Xml, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        EnsureBounded(utf8Xml.Length, opts);
        try
        {
            var reader = CreateReader(utf8Xml, opts);
            if (!MoveToRoot(ref reader, "AssetMap"u8))
                throw new ImfException("IMF_INVALID_ASSETMAP", "Expected root <AssetMap> element.");

            string id = string.Empty, creator = string.Empty, issuer = string.Empty;
            string? annotation = null;
            int volumeCount = 1;
            DateTimeOffset? issueDate = null;
            var assets = new List<ImfAssetEntry>();

            bool hasCurrent = SkipStartAttrs(ref reader);
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("AnnotationText"u8)) annotation = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Creator"u8)) creator = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Issuer"u8)) issuer = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("VolumeCount"u8)) volumeCount = ParseInt(ReadElementText(ref reader, ref hasCurrent), "VolumeCount");
                else if (local.SequenceEqual("IssueDate"u8)) issueDate = ParseDate(ReadElementText(ref reader, ref hasCurrent));
                else if (local.SequenceEqual("AssetList"u8))
                {
                    hasCurrent = SkipStartAttrs(ref reader);
                    while (hasCurrent)
                    {
                        if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            if (reader.LocalNameSpan.SequenceEqual("Asset"u8))
                            {
                                if (assets.Count >= opts.MaxAssets)
                                    throw new ImfException("IMF_LIMIT_ASSETS", string.Create(CultureInfo.InvariantCulture, $"ASSETMAP asset count exceeds MaxAssets ({opts.MaxAssets})."));
                                assets.Add(ReadAssetMapEntry(ref reader, ref hasCurrent));
                                continue;
                            }
                            SkipBody(ref reader, ref hasCurrent);
                            continue;
                        }
                        hasCurrent = reader.Read();
                    }
                }
                else
                {
                    SkipBody(ref reader, ref hasCurrent);
                }
            }

            return new ImfAssetMap(id, annotation, creator, volumeCount, issueDate, issuer, assets);
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed ASSETMAP XML.");
        }
    }

    /// <summary>Parses a SMPTE Packing List (<c>PKL</c>) document from UTF-8 bytes.</summary>
    public static ImfPackingList ReadPackingList(ReadOnlySpan<byte> utf8Xml, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        EnsureBounded(utf8Xml.Length, opts);
        try
        {
            var reader = CreateReader(utf8Xml, opts);
            if (!MoveToRoot(ref reader, "PackingList"u8))
                throw new ImfException("IMF_INVALID_PKL", "Expected root <PackingList> element.");

            string id = string.Empty, creator = string.Empty, issuer = string.Empty;
            string? annotation = null;
            DateTimeOffset? issueDate = null;
            bool hasSig = false;
            var assets = new List<ImfPackingListAsset>();

            bool hasCurrent = SkipStartAttrs(ref reader);
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("AnnotationText"u8)) annotation = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Creator"u8)) creator = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Issuer"u8)) issuer = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("IssueDate"u8)) issueDate = ParseDate(ReadElementText(ref reader, ref hasCurrent));
                else if (local.SequenceEqual("Signature"u8)) { hasSig = true; SkipBody(ref reader, ref hasCurrent); }
                else if (local.SequenceEqual("AssetList"u8))
                {
                    hasCurrent = SkipStartAttrs(ref reader);
                    while (hasCurrent)
                    {
                        if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            if (reader.LocalNameSpan.SequenceEqual("Asset"u8))
                            {
                                if (assets.Count >= opts.MaxAssets)
                                    throw new ImfException("IMF_LIMIT_ASSETS", string.Create(CultureInfo.InvariantCulture, $"PKL asset count exceeds MaxAssets ({opts.MaxAssets})."));
                                assets.Add(ReadPklAsset(ref reader, ref hasCurrent));
                                continue;
                            }
                            SkipBody(ref reader, ref hasCurrent);
                            continue;
                        }
                        hasCurrent = reader.Read();
                    }
                }
                else
                {
                    SkipBody(ref reader, ref hasCurrent);
                }
            }

            return new ImfPackingList(id, annotation, issueDate, issuer, creator, assets, hasSig);
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed PKL XML.");
        }
    }

    /// <summary>Parses a SMPTE Composition Playlist (<c>CPL</c>) document from UTF-8 bytes.</summary>
    public static ImfCompositionPlaylist ReadCompositionPlaylist(ReadOnlySpan<byte> utf8Xml, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        EnsureBounded(utf8Xml.Length, opts);
        try
        {
            var reader = CreateReader(utf8Xml, opts);
            if (!MoveToRoot(ref reader, "CompositionPlaylist"u8))
                throw new ImfException("IMF_INVALID_CPL", "Expected root <CompositionPlaylist> element.");

            string id = string.Empty, creator = string.Empty, issuer = string.Empty, contentTitle = string.Empty, editRate = "24 1";
            string? annotation = null, originator = null;
            DateTimeOffset? issueDate = null;
            bool hasSig = false;
            var segments = new List<ImfSegment>();

            bool hasCurrent = SkipStartAttrs(ref reader);
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("AnnotationText"u8)) annotation = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Creator"u8)) creator = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Issuer"u8)) issuer = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("ContentTitle"u8)) contentTitle = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("ContentOriginator"u8)) originator = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("EditRate"u8)) editRate = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("IssueDate"u8)) issueDate = ParseDate(ReadElementText(ref reader, ref hasCurrent));
                else if (local.SequenceEqual("Signature"u8)) { hasSig = true; SkipBody(ref reader, ref hasCurrent); }
                else if (local.SequenceEqual("SegmentList"u8))
                {
                    hasCurrent = SkipStartAttrs(ref reader);
                    while (hasCurrent)
                    {
                        if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            if (reader.LocalNameSpan.SequenceEqual("Segment"u8))
                            {
                                segments.Add(ReadSegment(ref reader, ref hasCurrent));
                                continue;
                            }
                            SkipBody(ref reader, ref hasCurrent);
                            continue;
                        }
                        hasCurrent = reader.Read();
                    }
                }
                else
                {
                    SkipBody(ref reader, ref hasCurrent);
                }
            }

            return new ImfCompositionPlaylist(id, annotation, issueDate, issuer, creator, contentTitle, originator, editRate, segments, hasSig);
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed CPL XML.");
        }
    }

    /// <summary>Parses a SMPTE Output Profile List (<c>OPL</c>) document from UTF-8 bytes.</summary>
    public static ImfOutputProfileList ReadOutputProfileList(ReadOnlySpan<byte> utf8Xml, ImfOptions? options = null)
    {
        ImfOptions opts = options ?? ImfOptions.Default;
        EnsureBounded(utf8Xml.Length, opts);
        try
        {
            var reader = CreateReader(utf8Xml, opts);
            if (!MoveToRoot(ref reader, "OutputProfileList"u8))
                throw new ImfException("IMF_INVALID_OPL", "Expected root <OutputProfileList> element.");

            string id = string.Empty, cplId = string.Empty, issuer = string.Empty, creator = string.Empty;
            string? annotation = null;
            DateTimeOffset? issueDate = null;
            var macros = new List<ImfOplMacro>();

            bool hasCurrent = SkipStartAttrs(ref reader);
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("AnnotationText"u8)) annotation = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("CompositionPlaylistId"u8)) cplId = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Issuer"u8)) issuer = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("Creator"u8)) creator = ReadElementText(ref reader, ref hasCurrent);
                else if (local.SequenceEqual("IssueDate"u8)) issueDate = ParseDate(ReadElementText(ref reader, ref hasCurrent));
                else if (local.SequenceEqual("MacroList"u8))
                {
                    hasCurrent = SkipStartAttrs(ref reader);
                    while (hasCurrent)
                    {
                        if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                        if (reader.TokenType == XmlTokenType.StartElement)
                        {
                            if (reader.LocalNameSpan.SequenceEqual("Macro"u8))
                            {
                                macros.Add(ReadOplMacro(ref reader, ref hasCurrent));
                                continue;
                            }
                            SkipBody(ref reader, ref hasCurrent);
                            continue;
                        }
                        hasCurrent = reader.Read();
                    }
                }
                else
                {
                    SkipBody(ref reader, ref hasCurrent);
                }
            }

            return new ImfOutputProfileList(id, annotation, cplId, issueDate, issuer, creator, macros);
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed OPL XML.");
        }
    }

    private static ImfAssetEntry ReadAssetMapEntry(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string id = string.Empty;
        bool isPkl = false;
        var chunks = new List<ImfChunk>();
        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("PackingList"u8))
            {
                string val = ReadElementText(ref reader, ref hasCurrent);
                isPkl = string.Equals(val, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(val, "1", StringComparison.Ordinal);
            }
            else if (local.SequenceEqual("ChunkList"u8))
            {
                hasCurrent = SkipStartAttrs(ref reader);
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        if (reader.LocalNameSpan.SequenceEqual("Chunk"u8))
                        {
                            chunks.Add(ReadChunk(ref reader, ref hasCurrent));
                            continue;
                        }
                        SkipBody(ref reader, ref hasCurrent);
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
            }
            else SkipBody(ref reader, ref hasCurrent);
        }
        return new ImfAssetEntry(id, isPkl, chunks);
    }

    private static ImfChunk ReadChunk(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string path = string.Empty;
        int volIdx = 1;
        long? offset = null, length = null;
        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("Path"u8)) path = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("VolumeIndex"u8)) volIdx = ParseInt(ReadElementText(ref reader, ref hasCurrent), "VolumeIndex");
            else if (local.SequenceEqual("Offset"u8)) offset = ParseLong(ReadElementText(ref reader, ref hasCurrent), "Offset");
            else if (local.SequenceEqual("Length"u8)) length = ParseLong(ReadElementText(ref reader, ref hasCurrent), "Length");
            else SkipBody(ref reader, ref hasCurrent);
        }
        return new ImfChunk(path, volIdx, offset, length);
    }

    private static ImfPackingListAsset ReadPklAsset(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string id = string.Empty, hash = string.Empty, hashAlg = "http://www.w3.org/2001/04/xmlenc#sha256", mime = string.Empty;
        string? annotation = null, origName = null;
        long size = 0;

        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("AnnotationText"u8)) annotation = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("Hash"u8)) hash = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("HashAlgorithm"u8))
            {
                hasCurrent = reader.Read();
                while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
                {
                    if (reader.LocalNameSpan.SequenceEqual("Algorithm"u8))
                        hashAlg = reader.GetString();
                    hasCurrent = reader.Read();
                }
                SkipRemainingBody(ref reader, ref hasCurrent);
            }
            else if (local.SequenceEqual("Size"u8)) size = ParseLong(ReadElementText(ref reader, ref hasCurrent), "Size");
            else if (local.SequenceEqual("Type"u8)) mime = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("OriginalFileName"u8)) origName = ReadElementText(ref reader, ref hasCurrent);
            else SkipBody(ref reader, ref hasCurrent);
        }

        return new ImfPackingListAsset(id, annotation, hash, hashAlg, size, mime, origName);
    }

    private static ImfSegment ReadSegment(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string id = string.Empty;
        var sequences = new List<ImfSequence>();
        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("SequenceList"u8))
            {
                hasCurrent = SkipStartAttrs(ref reader);
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        string kind = Encoding.UTF8.GetString(reader.LocalNameSpan);
                        sequences.Add(ReadSequence(ref reader, ref hasCurrent, kind));
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
            }
            else SkipBody(ref reader, ref hasCurrent);
        }
        return new ImfSegment(id, sequences);
    }

    private static ImfSequence ReadSequence(ref Utf8XmlReader reader, ref bool hasCurrent, string kind)
    {
        string trackId = string.Empty;
        var resources = new List<ImfResource>();
        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("TrackId"u8)) trackId = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("ResourceList"u8))
            {
                hasCurrent = SkipStartAttrs(ref reader);
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        if (reader.LocalNameSpan.SequenceEqual("Resource"u8))
                        {
                            resources.Add(ReadResource(ref reader, ref hasCurrent));
                            continue;
                        }
                        SkipBody(ref reader, ref hasCurrent);
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
            }
            else SkipBody(ref reader, ref hasCurrent);
        }
        return new ImfSequence(trackId, kind, resources);
    }

    private static ImfResource ReadResource(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string id = string.Empty;
        string? trackFileId = null, editRate = null;
        long intrinsic = 0, entryPoint = 0, sourceDuration = 0;
        bool hasSourceDuration = false;
        hasCurrent = SkipStartAttrs(ref reader);
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (local.SequenceEqual("Id"u8)) id = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("TrackFileId"u8)) trackFileId = ReadElementText(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("IntrinsicDuration"u8)) intrinsic = ParseLong(ReadElementText(ref reader, ref hasCurrent), "IntrinsicDuration");
            else if (local.SequenceEqual("EntryPoint"u8)) entryPoint = ParseLong(ReadElementText(ref reader, ref hasCurrent), "EntryPoint");
            else if (local.SequenceEqual("SourceDuration"u8))
            {
                sourceDuration = ParseLong(ReadElementText(ref reader, ref hasCurrent), "SourceDuration");
                hasSourceDuration = true;
            }
            else if (local.SequenceEqual("EditRate"u8)) editRate = ReadElementText(ref reader, ref hasCurrent);
            else SkipBody(ref reader, ref hasCurrent);
        }
        if (intrinsic < 0 || entryPoint < 0 || sourceDuration < 0)
            throw new ImfException("IMF_INVALID_DURATION", "IMF resource duration values cannot be negative.");
        if (entryPoint > intrinsic)
            throw new ImfException("IMF_INVALID_DURATION", "IMF resource EntryPoint exceeds IntrinsicDuration.");
        if (!hasSourceDuration)
            sourceDuration = intrinsic - entryPoint;
        else if (sourceDuration > intrinsic - entryPoint)
            throw new ImfException("IMF_INVALID_DURATION", "IMF resource EntryPoint + SourceDuration exceeds IntrinsicDuration.");
        return new ImfResource(id, trackFileId, intrinsic, entryPoint, sourceDuration, editRate);
    }

    private static ImfOplMacro ReadOplMacro(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        string name = string.Empty, kind = "Macro";
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
        {
            if (reader.LocalNameSpan.SequenceEqual("type"u8))
                kind = reader.GetString();
            hasCurrent = reader.Read();
        }
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            string key = Encoding.UTF8.GetString(reader.LocalNameSpan);
            string val = ReadElementText(ref reader, ref hasCurrent);
            if (string.Equals(key, "Name", StringComparison.Ordinal)) name = val;
            else parameters[key] = val;
        }
        return new ImfOplMacro(name, kind, parameters);
    }

    private static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8Xml, ImfOptions opts) =>
        new(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(s_readerOptions with { MaxDepth = Math.Max(1, opts.MaxDepth) }));

    private static bool MoveToRoot(ref Utf8XmlReader reader, ReadOnlySpan<byte> expectedLocal)
    {
        while (reader.Read() && reader.TokenType != XmlTokenType.StartElement) { }
        return reader.TokenType == XmlTokenType.StartElement && reader.LocalNameSpan.SequenceEqual(expectedLocal);
    }

    private static bool SkipStartAttrs(ref Utf8XmlReader reader)
    {
        bool hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
            hasCurrent = reader.Read();
        return hasCurrent;
    }

    private static string ReadElementText(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        var sb = new StringBuilder();
        int depth = 1;
        hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
            hasCurrent = reader.Read();
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement) depth++;
            else if (reader.TokenType == XmlTokenType.EndElement) depth--;
            else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                sb.Append(reader.GetString());
            hasCurrent = reader.Read();
        }
        string raw = sb.ToString();
        ReadOnlySpan<char> trimmed = XmlWhitespace.Trim(raw.AsSpan());
        return trimmed.Length == raw.Length ? raw : trimmed.ToString();
    }

    private static void SkipBody(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        hasCurrent = SkipStartAttrs(ref reader);
        SkipRemainingBody(ref reader, ref hasCurrent);
    }

    private static void SkipRemainingBody(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement) depth++;
            else if (reader.TokenType == XmlTokenType.EndElement) depth--;
            hasCurrent = reader.Read();
        }
    }

    private static string? PeekRootLocalName(ReadOnlySpan<byte> utf8Xml, int maxDepth)
    {
        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(s_readerOptions with { MaxDepth = Math.Max(1, maxDepth) }));
            // Peek throws ImfException on malformed/DTD XML.
            while (reader.Read() && reader.TokenType != XmlTokenType.StartElement) { }
            return reader.TokenType == XmlTokenType.StartElement ? Encoding.UTF8.GetString(reader.LocalNameSpan) : null;
        }
        catch (ImfException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new ImfException("IMF_MALFORMED_XML", "Malformed IMF XML.");
        }
    }

    private static string FindManifestFile(string rootWithSep, string primary, string fallback)
    {
        string p1 = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, primary);
        if (File.Exists(p1)) return p1;
        string p2 = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, fallback);
        if (File.Exists(p2)) return p2;
        throw new ImfException("IMF_MANIFEST_MISSING", $"Required IMF manifest '{primary}' not found in IMP root.");
    }

    private static byte[] ReadBoundedFile(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pooled = new XmlPooledBufferWriter(
                initialCapacity: Math.Min(4096, Math.Max(1, maxBytes)),
                zeroBuffersOnDispose: true,
                maxBytes: maxBytes);
            if (!pooled.TryReadFrom(fs))
            {
                throw new ImfException(
                    "IMF_DOC_TOO_LARGE",
                    string.Create(CultureInfo.InvariantCulture, $"Manifest exceeds MaxXmlBytes ({maxBytes})."));
            }

            return pooled.WrittenSpan.ToArray();
        }
        catch (ImfException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            throw new ImfException("IMF_MANIFEST_MISSING", "Required IMF manifest file was not found in IMP root.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new ImfException("IMF_MANIFEST_MISSING", "Required IMF manifest file was not found in IMP root.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImfException("IMF_IO_ERROR", "Failed to read IMF manifest file.");
        }
    }

    private static void EnsureBounded(int length, ImfOptions opts)
    {
        if (length > opts.MaxXmlBytes)
            throw new ImfException("IMF_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"IMF XML length {length} exceeds MaxXmlBytes ({opts.MaxXmlBytes})."));
    }

    private static int ParseInt(string v, string name) =>
        int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int r)
            ? r
            : throw new ImfException("IMF_INVALID_INT", $"Invalid integer value for '{name}'.");

    private static long ParseLong(string v, string name) =>
        long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out long r)
            ? r
            : throw new ImfException("IMF_INVALID_LONG", $"Invalid long value for '{name}'.");

    private static DateTimeOffset? ParseDate(string v)
    {
        return XmlScalar.TryParseXsdDateTime(v.AsSpan(), out DateTimeOffset dto)
            ? dto.ToUniversalTime()
            : null;
    }
}
