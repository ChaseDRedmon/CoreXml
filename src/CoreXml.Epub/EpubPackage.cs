using System.Globalization;
using CoreXml.Dom;
using CoreXml.Packaging.Zip;

namespace CoreXml.Epub;

/// <summary>
/// Hardened EPUB 3.3 OCF container reader backed by <see cref="XmlZipPackageReader"/>.
/// Validates stored-first <c>mimetype</c>, ZIP-slip/duplicate/case-collision/symlink/bomb defenses,
/// and DTD-prohibited <c>META-INF/container.xml</c> / OPF package parsing.
/// </summary>
public sealed class EpubPackage : IDisposable
{
    private readonly List<string> _additionalRootfilePaths;
    private bool _disposed;

    private EpubPackage(
        XmlZipPackageReader zipReader,
        EpubPackageLimits limits,
        string rootfilePath,
        List<string> additionalRootfilePaths,
        EpubPackageDocument packageDocument,
        IReadOnlyList<EpubDiagnostic> containerDiagnostics)
    {
        ZipReader = zipReader;
        Limits = limits;
        RootfilePath = rootfilePath;
        _additionalRootfilePaths = additionalRootfilePaths;
        PackageDocument = packageDocument;
        ContainerDiagnostics = containerDiagnostics;
    }

    /// <summary>Gets the underlying hardened <see cref="XmlZipPackageReader"/>.</summary>
    public XmlZipPackageReader ZipReader { get; }

    /// <summary>Gets the effective validated <see cref="EpubPackageLimits"/>.</summary>
    public EpubPackageLimits Limits { get; }

    /// <summary>Gets the normalized container-relative path of the primary OPF package document.</summary>
    public string RootfilePath { get; }

    /// <summary>Gets any additional OPF rendition rootfile paths declared in <c>META-INF/container.xml</c>.</summary>
    public IReadOnlyList<string> AdditionalRootfilePaths => _additionalRootfilePaths;

    /// <summary>Gets the parsed primary OPF package document.</summary>
    public EpubPackageDocument PackageDocument { get; }

    internal IReadOnlyList<EpubDiagnostic> ContainerDiagnostics { get; }

    /// <summary>
    /// Opens an EPUB 3.3 container stream, enforcing OCF stored-first <c>mimetype</c>,
    /// ZIP security caps, and DTD-prohibited <c>META-INF/container.xml</c> + OPF parsing.
    /// </summary>
    public static EpubPackage Open(Stream stream, EpubPackageLimits? limits = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EpubPackageLimits effective = limits is null ? EpubPackageLimits.Default.CloneValidated() : limits.CloneValidated();

        XmlZipPackageReader zipReader;
        try
        {
            zipReader = XmlZipPackageReader.Open(stream, effective.ZipLimits, leaveOpen);
        }
        catch (XmlZipPackageException ex)
        {
            if (!leaveOpen)
                stream.Dispose();
            throw MapZipException(ex, effective.PrivacySafeDiagnostics);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            if (!leaveOpen)
                stream.Dispose();
            throw CreateIoException(EpubFailureKind.InvalidContainer, "Failed to open EPUB archive.", null, ex, effective.PrivacySafeDiagnostics);
        }

        try
        {
            try
            {
                zipReader.ValidateStoredFirstEntry(EpubConstants.MediaType);
            }
            catch (Exception ex) when (ex is XmlZipPackageException or InvalidDataException or IOException)
            {
                throw CreateIoException(EpubFailureKind.InvalidMimetype, "Invalid EPUB OCF stored-first mimetype entry.", EpubConstants.MimetypePath, ex, effective.PrivacySafeDiagnostics);
            }

            if (!zipReader.EntryExists(EpubConstants.ContainerPath))
            {
                throw new EpubException(
                    EpubFailureKind.InvalidContainer,
                    $"Missing required OCF entry '{EpubConstants.ContainerPath}'.",
                    EpubConstants.ContainerPath);
            }

            byte[] containerBytes = ReadBoundedEntryBytes(zipReader, EpubConstants.ContainerPath, effective.MaxXmlBytes, effective.PrivacySafeDiagnostics);
            (string primaryRootfile, List<string> additionalRootfiles, List<EpubDiagnostic> containerDiags) =
                ParseContainerXml(containerBytes, zipReader, effective);

            byte[] opfBytes = ReadBoundedEntryBytes(zipReader, primaryRootfile, effective.MaxXmlBytes, effective.PrivacySafeDiagnostics);
            EpubPackageDocument packageDoc = ParseOpfDocument(opfBytes, primaryRootfile, effective);

            return new EpubPackage(zipReader, effective, primaryRootfile, additionalRootfiles, packageDoc, containerDiags);
        }
        catch
        {
            zipReader.Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether an entry with the exact normalized path exists in the archive.</summary>
    public bool EntryExists(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ZipReader.EntryExists(normalizedPath);
    }

    /// <summary>Opens a bounded streaming reader over the specified normalized entry path.</summary>
    public Stream OpenEntryStream(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            return ZipReader.OpenEntryStream(normalizedPath);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex, Limits.PrivacySafeDiagnostics);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw CreateIoException(EpubFailureKind.InvalidContainer, "Failed to open EPUB archive entry stream.", Limits.PrivacySafeDiagnostics ? null : normalizedPath, ex, Limits.PrivacySafeDiagnostics);
        }
    }

    /// <summary>Reads all bytes of the specified entry subject to package limits.</summary>
    public byte[] ReadEntryBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            return ZipReader.ReadEntryBytes(normalizedPath);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex, Limits.PrivacySafeDiagnostics);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw CreateIoException(EpubFailureKind.InvalidContainer, "Failed to read EPUB archive entry.", Limits.PrivacySafeDiagnostics ? null : normalizedPath, ex, Limits.PrivacySafeDiagnostics);
        }
    }

    /// <summary>Attempts to read all bytes of the specified entry, returning <see langword="null"/> if absent.</summary>
    public byte[]? TryReadEntryBytes(string normalizedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            return ZipReader.TryReadEntryBytes(normalizedPath);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex, Limits.PrivacySafeDiagnostics);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw CreateIoException(EpubFailureKind.InvalidContainer, "Failed to read EPUB archive entry.", Limits.PrivacySafeDiagnostics ? null : normalizedPath, ex, Limits.PrivacySafeDiagnostics);
        }
    }

    /// <summary>Parses an XML entry inside the EPUB using DTD-prohibited <see cref="XmlDocument.Parse(ReadOnlySpan{byte}, Utf8XmlReaderOptions, int)"/>.</summary>
    public XmlDocument ReadXmlDocument(string normalizedPath) =>
        ReadXmlDocument(normalizedPath, Limits.PrivacySafeDiagnostics);

    internal XmlDocument ReadXmlDocument(string normalizedPath, bool privacySafe)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] bytes = ReadBoundedEntryBytes(ZipReader, normalizedPath, Limits.MaxXmlBytes, privacySafe);
        return ParseXmlStrict(bytes, normalizedPath, Limits.MaxXmlBytes, EpubFailureKind.InvalidPackageDocument, privacySafe);
    }

    internal static string? SanitizeEntryPath(string? entryPath, bool privacySafe)
    {
        if (!privacySafe || entryPath is null)
            return entryPath;

        return entryPath is EpubConstants.MimetypePath
            or EpubConstants.ContainerPath
            or EpubConstants.EncryptionPath
            or EpubConstants.SignaturesPath
            ? entryPath
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            ZipReader.Dispose();
        }
    }

    internal static byte[] ReadBoundedEntryBytes(XmlZipPackageReader zipReader, string normalizedPath, int maxBytes, bool privacySafe = true)
    {
        if (!zipReader.TryGetEntry(normalizedPath, out XmlZipEntryInfo? info) || info is null)
        {
            throw new EpubException(
                EpubFailureKind.InvalidPath,
                privacySafe ? "Required EPUB archive entry was not found." : $"Required entry '{normalizedPath}' was not found in the EPUB archive.",
                privacySafe ? null : normalizedPath);
        }

        if (info.UncompressedLength > maxBytes)
        {
            throw new EpubException(
                EpubFailureKind.LimitExceeded,
                privacySafe
                    ? string.Create(CultureInfo.InvariantCulture, $"EPUB archive entry exceeds configured byte limit ({maxBytes}).")
                    : string.Create(CultureInfo.InvariantCulture, $"Entry '{normalizedPath}' exceeds MaxXmlBytes ({maxBytes})."),
                privacySafe ? null : normalizedPath);
        }

        try
        {
            return zipReader.ReadEntryBytes(normalizedPath, maxBytes);
        }
        catch (XmlZipPackageException ex) when (ex.FailureKind == XmlZipPackageFailureKind.EntryNotFound)
        {
            throw new EpubException(
                EpubFailureKind.InvalidPath,
                privacySafe ? "Required EPUB archive entry was not found." : $"Required entry '{normalizedPath}' was not found in the EPUB archive.",
                privacySafe ? null : normalizedPath,
                privacySafe ? null : ex);
        }
        catch (XmlZipPackageException ex) when (ex.FailureKind == XmlZipPackageFailureKind.MaxEntryBytesExceeded)
        {
            throw new EpubException(
                EpubFailureKind.LimitExceeded,
                privacySafe
                    ? string.Create(CultureInfo.InvariantCulture, $"EPUB archive entry exceeded configured byte limit ({maxBytes}) during decompression.")
                    : string.Create(CultureInfo.InvariantCulture, $"Entry '{normalizedPath}' exceeded MaxXmlBytes ({maxBytes}) during decompression."),
                privacySafe ? null : normalizedPath,
                privacySafe ? null : ex);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex, privacySafe);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw CreateIoException(EpubFailureKind.InvalidContainer, "Failed to decompress EPUB archive entry.", privacySafe ? null : normalizedPath, ex, privacySafe);
        }
    }

    internal static XmlDocument ParseXmlStrict(byte[] utf8Bytes, string entryPath, int maxBytes, EpubFailureKind failureKind, bool privacySafe = true)
    {
        if (utf8Bytes.Length > maxBytes)
        {
            throw new EpubException(
                EpubFailureKind.LimitExceeded,
                privacySafe
                    ? string.Create(CultureInfo.InvariantCulture, $"EPUB XML entry exceeds configured byte limit ({maxBytes}).")
                    : string.Create(CultureInfo.InvariantCulture, $"XML entry '{entryPath}' exceeds MaxXmlBytes ({maxBytes})."),
                privacySafe ? null : entryPath);
        }

        var options = new Utf8XmlReaderOptions
        {
            MaxDepth = 128,
        };

        try
        {
            return XmlDocument.Parse(utf8Bytes, options, maxBytes);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw CreateXmlException(EpubFailureKind.SecurityViolation, "DTD/DOCTYPE declarations are prohibited in EPUB XML.", entryPath, ex, privacySafe);
        }
        catch (XmlProcessingException ex)
        {
            throw CreateXmlException(failureKind, "Malformed or prohibited EPUB XML entry.", entryPath, ex, privacySafe);
        }
        catch (FormatException ex)
        {
            throw CreateXmlException(failureKind, "Malformed or prohibited EPUB XML entry.", entryPath, ex, privacySafe);
        }
        catch (InvalidOperationException ex)
        {
            throw CreateXmlException(EpubFailureKind.SecurityViolation, "Rejected EPUB XML entry.", entryPath, ex, privacySafe);
        }
    }

    private static (string Primary, List<string> Additional, List<EpubDiagnostic> Diagnostics) ParseContainerXml(
        byte[] containerBytes,
        XmlZipPackageReader zipReader,
        EpubPackageLimits limits)
    {
        using XmlDocument doc = ParseXmlStrict(containerBytes, EpubConstants.ContainerPath, limits.MaxXmlBytes, EpubFailureKind.InvalidContainer, limits.PrivacySafeDiagnostics);
        XmlElementView root = doc.RootElement;
        if (!root.LocalNameEquals("container"u8) || !root.NamespaceUriEquals(EpubConstants.ContainerNamespace))
        {
            throw new EpubException(
                EpubFailureKind.InvalidContainer,
                $"Expected <container xmlns='{EpubConstants.ContainerNamespace}'> in '{EpubConstants.ContainerPath}'.",
                EpubConstants.ContainerPath);
        }

        var diags = new List<EpubDiagnostic>();
        string? version = root.GetAttribute("version");
        if (!string.Equals(version, "1.0", StringComparison.Ordinal))
        {
            diags.Add(new EpubDiagnostic(
                EpubSeverity.Warning,
                "EPUB_CONTAINER_VERSION",
                limits.PrivacySafeDiagnostics
                    ? "OCF container version is not '1.0'."
                    : $"OCF container version is '{version ?? "<missing>"}'; expected '1.0'.",
                EpubConstants.ContainerPath));
        }

        XmlElementView? rootfilesElement = null;
        foreach (XmlElementView child in root.EnumerateElements())
        {
            if (child.LocalNameEquals("rootfiles"u8) && child.NamespaceUriEquals(EpubConstants.ContainerNamespace))
            {
                if (rootfilesElement is not null)
                {
                    throw new EpubException(
                        EpubFailureKind.DuplicateId,
                        $"Duplicate <rootfiles> element in '{EpubConstants.ContainerPath}'.",
                        EpubConstants.ContainerPath);
                }

                rootfilesElement = child;
            }
        }

        if (rootfilesElement is null)
        {
            throw new EpubException(
                EpubFailureKind.InvalidContainer,
                $"Missing <rootfiles> element in '{EpubConstants.ContainerPath}'.",
                EpubConstants.ContainerPath);
        }

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packagePaths = new List<string>(2);
        foreach (XmlElementView rf in rootfilesElement.Value.EnumerateElements())
        {
            if (!rf.LocalNameEquals("rootfile"u8) || !rf.NamespaceUriEquals(EpubConstants.ContainerNamespace))
                continue;

            string? fullPath = rf.GetAttribute("full-path");
            string? mediaType = rf.GetAttribute("media-type");

            if (!EpubPathGuard.TryNormalizeContainerPath(fullPath, limits.ZipLimits.MaxPathLength, out string? normalized, out string? reason))
            {
                throw new EpubException(
                    EpubFailureKind.InvalidPath,
                    limits.PrivacySafeDiagnostics
                        ? "Invalid rootfile full-path in container.xml."
                        : $"Invalid rootfile full-path '{fullPath}': {reason}",
                    EpubConstants.ContainerPath);
            }

            if (!seenPaths.Add(normalized))
            {
                throw new EpubException(
                    EpubFailureKind.DuplicateHref,
                    limits.PrivacySafeDiagnostics
                        ? "Duplicate rootfile path in container.xml."
                        : $"Duplicate rootfile path '{normalized}' in '{EpubConstants.ContainerPath}'.",
                    EpubConstants.ContainerPath);
            }

            if (!string.Equals(mediaType, EpubConstants.PackageMediaType, StringComparison.Ordinal))
            {
                diags.Add(new EpubDiagnostic(
                    EpubSeverity.Warning,
                    "EPUB_CONTAINER_ROOTFILE_MEDIATYPE",
                    limits.PrivacySafeDiagnostics
                        ? $"Rootfile declares unexpected media-type instead of '{EpubConstants.PackageMediaType}'."
                        : $"Rootfile '{normalized}' declares media-type '{mediaType ?? "<missing>"}' instead of '{EpubConstants.PackageMediaType}'.",
                    EpubConstants.ContainerPath));
                continue;
            }

            if (!zipReader.EntryExists(normalized))
            {
                throw new EpubException(
                    EpubFailureKind.InvalidContainer,
                    limits.PrivacySafeDiagnostics
                        ? "Declared OPF rootfile does not exist in the archive."
                        : $"Declared OPF rootfile '{normalized}' does not exist in the archive.",
                    limits.PrivacySafeDiagnostics ? null : normalized);
            }

            packagePaths.Add(normalized);
        }

        if (packagePaths.Count == 0)
        {
            throw new EpubException(
                EpubFailureKind.InvalidContainer,
                $"No '{EpubConstants.PackageMediaType}' rootfile found in '{EpubConstants.ContainerPath}'.",
                EpubConstants.ContainerPath);
        }

        string primary = packagePaths[0];
        var additional = packagePaths.Count > 1 ? packagePaths.GetRange(1, packagePaths.Count - 1) : [];
        return (primary, additional, diags);
    }

    private static EpubPackageDocument ParseOpfDocument(byte[] opfBytes, string opfPath, EpubPackageLimits limits)
    {
        using XmlDocument doc = ParseXmlStrict(opfBytes, opfPath, limits.MaxXmlBytes, EpubFailureKind.InvalidPackageDocument, limits.PrivacySafeDiagnostics);
        XmlElementView root = doc.RootElement;
        if (!root.LocalNameEquals("package"u8) || !root.NamespaceUriEquals(EpubConstants.OpfNamespace))
        {
            throw new EpubException(
                EpubFailureKind.InvalidPackageDocument,
                limits.PrivacySafeDiagnostics
                    ? $"Expected <package xmlns='{EpubConstants.OpfNamespace}'> root element."
                    : $"Expected <package xmlns='{EpubConstants.OpfNamespace}'> in '{opfPath}'.",
                limits.PrivacySafeDiagnostics ? null : opfPath);
        }

        var diags = new List<EpubDiagnostic>();
        string? safeOpfPath = limits.PrivacySafeDiagnostics ? null : opfPath;
        string version = root.GetAttribute("version") ?? string.Empty;
        string? uniqueIdAttr = root.GetAttribute("unique-identifier");
        string? packageLang = root.GetAttribute("lang", EpubConstants.XmlNamespace);
        string opfDir = EpubPathGuard.GetDirectory(opfPath);

        XmlElementView? metadataEl = null;
        XmlElementView? manifestEl = null;
        XmlElementView? spineEl = null;

        foreach (XmlElementView child in root.EnumerateElements())
        {
            if (!child.NamespaceUriEquals(EpubConstants.OpfNamespace))
                continue;

            if (child.LocalNameEquals("metadata"u8))
            {
                if (metadataEl is not null)
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_DUPLICATE_METADATA", "Duplicate <metadata> element in OPF package.", safeOpfPath));
                else
                    metadataEl = child;
            }
            else if (child.LocalNameEquals("manifest"u8))
            {
                if (manifestEl is not null)
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_DUPLICATE_MANIFEST", "Duplicate <manifest> element in OPF package.", safeOpfPath));
                else
                    manifestEl = child;
            }
            else if (child.LocalNameEquals("spine"u8))
            {
                if (spineEl is not null)
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_DUPLICATE_SPINE", "Duplicate <spine> element in OPF package.", safeOpfPath));
                else
                    spineEl = child;
            }
        }

        var metadata = new List<EpubMetadataProperty>();
        string? uniqueIdValue = null;
        int uniqueIdMatches = 0;
        string? primaryLanguage = null;
        string? primaryTitle = null;

        if (metadataEl is not null)
        {
            foreach (XmlElementView prop in metadataEl.Value.EnumerateElements())
            {
                if (metadata.Count >= limits.MaxMetadataEntries)
                {
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_METADATA_LIMIT", string.Create(CultureInfo.InvariantCulture, $"Metadata entries exceeded MaxMetadataEntries ({limits.MaxMetadataEntries})."), safeOpfPath));
                    break;
                }

                string? id = prop.GetAttribute("id");
                string? lang = prop.GetAttribute("lang", EpubConstants.XmlNamespace) ?? packageLang;
                string value = prop.GetInnerText().Trim();

                if (prop.NamespaceUriEquals(EpubConstants.DcNamespace))
                {
                    string name = "dc:" + prop.LocalName;
                    metadata.Add(new EpubMetadataProperty(name, value, Property: null, Refines: null, Id: id, Language: lang));

                    if (prop.LocalNameEquals("identifier"u8) &&
                        !string.IsNullOrEmpty(uniqueIdAttr) &&
                        string.Equals(id, uniqueIdAttr, StringComparison.Ordinal))
                    {
                        uniqueIdMatches++;
                        if (uniqueIdMatches == 1)
                            uniqueIdValue = value;
                    }
                    else if (prop.LocalNameEquals("language"u8) && primaryLanguage is null && !string.IsNullOrWhiteSpace(value))
                    {
                        primaryLanguage = value;
                    }
                    else if (prop.LocalNameEquals("title"u8) && primaryTitle is null && !string.IsNullOrWhiteSpace(value))
                    {
                        primaryTitle = value;
                    }
                }
                else if (prop.NamespaceUriEquals(EpubConstants.OpfNamespace) && prop.LocalNameEquals("meta"u8))
                {
                    string? property = prop.GetAttribute("property");
                    string? refines = prop.GetAttribute("refines");
                    string? legacyName = prop.GetAttribute("name");
                    string? legacyContent = prop.GetAttribute("content");
                    string effectiveName = property ?? legacyName ?? "meta";
                    string effectiveValue = property is not null ? value : (legacyContent ?? value);
                    metadata.Add(new EpubMetadataProperty(effectiveName, effectiveValue, property, refines, id, lang));
                }
            }
        }
        else
        {
            diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MISSING_METADATA", "Missing required <metadata> element in OPF package.", safeOpfPath));
        }

        if (uniqueIdMatches > 1)
        {
            diags.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_OPF_DUPLICATE_UNIQUE_ID",
                limits.PrivacySafeDiagnostics
                    ? "Multiple <dc:identifier> elements match unique-identifier."
                    : $"Multiple <dc:identifier> elements match unique-identifier '{uniqueIdAttr}'.",
                safeOpfPath));
        }

        var manifest = new List<EpubManifestItem>();
        if (manifestEl is not null)
        {
            foreach (XmlElementView item in manifestEl.Value.EnumerateElements())
            {
                if (!item.NamespaceUriEquals(EpubConstants.OpfNamespace) || !item.LocalNameEquals("item"u8))
                    continue;

                if (manifest.Count >= limits.MaxManifestItems)
                {
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MANIFEST_LIMIT", string.Create(CultureInfo.InvariantCulture, $"Manifest items exceeded MaxManifestItems ({limits.MaxManifestItems})."), safeOpfPath));
                    break;
                }

                string id = item.GetAttribute("id") ?? string.Empty;
                string href = item.GetAttribute("href") ?? string.Empty;
                string mediaType = item.GetAttribute("media-type") ?? string.Empty;
                string? properties = item.GetAttribute("properties");
                string? fallback = item.GetAttribute("fallback");
                string? mediaOverlay = item.GetAttribute("media-overlay");

                string resolved = string.Empty;
                if (EpubPathGuard.LooksLikeExternalUri(href, out _))
                {
                    resolved = href;
                }
                else if (!EpubPathGuard.TryResolveRelativePath(opfDir, href, limits.ZipLimits.MaxPathLength, out string? norm, out _, out string? reason, allowFragment: false))
                {
                    diags.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_MANIFEST_INVALID_HREF",
                        limits.PrivacySafeDiagnostics
                            ? "Manifest item has an invalid href."
                            : $"Manifest item '{id}' has invalid href '{href}': {reason}",
                        safeOpfPath));
                }
                else
                {
                    resolved = norm;
                }

                manifest.Add(new EpubManifestItem(id, href, resolved, mediaType, properties, fallback, mediaOverlay));
            }
        }
        else
        {
            diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MISSING_MANIFEST", "Missing required <manifest> element in OPF package.", safeOpfPath));
        }

        var spine = new List<EpubSpineItem>();
        if (spineEl is not null)
        {
            foreach (XmlElementView itemRef in spineEl.Value.EnumerateElements())
            {
                if (!itemRef.NamespaceUriEquals(EpubConstants.OpfNamespace) || !itemRef.LocalNameEquals("itemref"u8))
                    continue;

                if (spine.Count >= limits.MaxSpineItems)
                {
                    diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_SPINE_LIMIT", string.Create(CultureInfo.InvariantCulture, $"Spine items exceeded MaxSpineItems ({limits.MaxSpineItems})."), safeOpfPath));
                    break;
                }

                string idRef = itemRef.GetAttribute("idref") ?? string.Empty;
                string? linearAttr = itemRef.GetAttribute("linear");
                bool linear = !string.Equals(linearAttr, "no", StringComparison.OrdinalIgnoreCase);
                string? properties = itemRef.GetAttribute("properties");
                spine.Add(new EpubSpineItem(idRef, linear, properties));
            }
        }
        else
        {
            diags.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MISSING_SPINE", "Missing required <spine> element in OPF package.", safeOpfPath));
        }

        return new EpubPackageDocument(
            opfPath,
            version,
            uniqueIdAttr,
            uniqueIdValue,
            metadata,
            manifest,
            spine,
            primaryLanguage,
            primaryTitle,
            diags);
    }

    private static EpubException MapZipException(XmlZipPackageException ex, bool privacySafe)
    {
        EpubFailureKind kind = ex.FailureKind switch
        {
            XmlZipPackageFailureKind.InvalidStoredFirstEntry => EpubFailureKind.InvalidMimetype,
            XmlZipPackageFailureKind.InvalidPath or XmlZipPackageFailureKind.SymlinkEntry => EpubFailureKind.InvalidPath,
            XmlZipPackageFailureKind.DuplicateEntry or XmlZipPackageFailureKind.CaseCollision => EpubFailureKind.DuplicateHref,
            XmlZipPackageFailureKind.MaxEntriesExceeded or XmlZipPackageFailureKind.MaxEntryBytesExceeded
                or XmlZipPackageFailureKind.MaxTotalBytesExceeded or XmlZipPackageFailureKind.CompressionRatioExceeded => EpubFailureKind.LimitExceeded,
            _ => EpubFailureKind.InvalidContainer,
        };
        return new EpubException(
            kind,
            privacySafe ? $"EPUB ZIP archive validation failed ({ex.FailureKind})." : ex.Message,
            privacySafe ? null : ex.EntryPath,
            privacySafe ? null : ex);
    }

    private static EpubException CreateIoException(EpubFailureKind kind, string safeMessage, string? entryPath, Exception ex, bool privacySafe) =>
        new(kind, privacySafe ? safeMessage : $"{safeMessage} {ex.Message}", privacySafe ? null : entryPath, privacySafe ? null : ex);

    private static EpubException CreateXmlException(EpubFailureKind kind, string safeMessage, string entryPath, Exception ex, bool privacySafe) =>
        new(kind, privacySafe ? safeMessage : $"{safeMessage} ('{entryPath}'): {ex.Message}", privacySafe ? null : entryPath, privacySafe ? null : ex);
}
