using System.Globalization;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Dom;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.Schema;

namespace System.Text.Xml.Niem;

/// <summary>Loaded offline NIEM 5.2 / 6.0 IEPD package backed by an OASIS <see cref="XmlCatalog"/> with zero network or ambient filesystem access.</summary>
public sealed class NiemIepdPackage
{
    private readonly Dictionary<string, byte[]> _resources;
    private readonly CatalogSchemaResolver _schemaResolver;
    private readonly NiemIepdOptions _options;

    internal NiemIepdPackage(
        NiemVersion version,
        XmlCatalog catalog,
        Dictionary<string, byte[]> resources,
        IReadOnlyList<string> schemaPaths,
        IReadOnlyList<string> samplePaths,
        ReadOnlyMemory<byte>? metadataXml,
        NiemIepdOptions options)
    {
        Version = version;
        Catalog = catalog;
        _resources = resources;
        SchemaPaths = schemaPaths;
        SamplePaths = samplePaths;
        MetadataXml = metadataXml;
        _options = options;
        _schemaResolver = new CatalogSchemaResolver(
            catalog,
            key => _resources.TryGetValue(key, out byte[]? data) ? (ReadOnlyMemory<byte>?)data : null,
            new XmlCatalogOptions { MaxCatalogBytes = options.MaxCatalogBytes });
    }

    /// <summary>Gets the detected NIEM version across the package schemas.</summary>
    public NiemVersion Version { get; }

    /// <summary>Gets the parsed offline OASIS XML catalog.</summary>
    public XmlCatalog Catalog { get; }

    /// <summary>Gets normalized relative paths of all XSD schema entries.</summary>
    public IReadOnlyList<string> SchemaPaths { get; }

    /// <summary>Gets normalized relative paths of sample XML instances.</summary>
    public IReadOnlyList<string> SamplePaths { get; }

    /// <summary>Gets raw UTF-8 bytes of <c>mpd-metadata.xml</c> / <c>iepd-metadata.xml</c>, if present.</summary>
    public ReadOnlyMemory<byte>? MetadataXml { get; }

    /// <summary>Attempts to read a contained package resource by normalized relative path.</summary>
    public bool TryReadResource(string relativePath, out ReadOnlyMemory<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (_resources.TryGetValue(relativePath.Replace('\\', '/'), out byte[]? data))
        {
            bytes = data;
            return true;
        }

        bytes = default;
        return false;
    }

    /// <summary>Compiles an entry schema from the package using its offline <see cref="CatalogSchemaResolver"/>.</summary>
    public XmlCompiledSchema CompileSchema(string entrySchemaPath, XmlSchemaCompilationOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(entrySchemaPath);
        string normalized = entrySchemaPath.Replace('\\', '/');
        if (!_resources.TryGetValue(normalized, out byte[]? entryBytes))
        {
            if (_schemaResolver.Resolver.ResolveUriOrSystemBytes(entrySchemaPath, out ReadOnlyMemory<byte> resolved, out _) != CatalogResolutionStatus.Resolved)
                throw new FileNotFoundException($"Schema '{entrySchemaPath}' was not found in the offline IEPD package.");
            entryBytes = resolved.ToArray();
        }

        XmlSchemaCompilationOptions effective = options ?? new XmlSchemaCompilationOptions();
        effective.Resolver ??= _schemaResolver;
        var set = new XmlSchemaSet();
        set.Add(targetNamespace: null, entryBytes, normalized);
        return set.Compile(effective);
    }

    /// <summary>Compiles <paramref name="entrySchemaPath"/> offline and validates <paramref name="instanceUtf8"/> against it.</summary>
    public XmlSchemaValidationResult ValidateInstance(
        string entrySchemaPath,
        ReadOnlySpan<byte> instanceUtf8,
        XmlSchemaValidationOptions? options = null)
    {
        XmlCompiledSchema compiled = CompileSchema(entrySchemaPath);
        return compiled.Validate(instanceUtf8, options);
    }

    /// <summary>Runs <see cref="NiemConformanceTargetValidator"/> over every XSD schema in the package.</summary>
    public NiemValidationResult ValidateAllSchemas(NiemVersion expectedVersion = NiemVersion.Unknown)
    {
        var allTargets = new List<string>();
        var targetSet = new HashSet<string>(StringComparer.Ordinal);
        var diagnostics = new List<NiemDiagnostic>();
        NiemVersion detected = expectedVersion;

        for (int i = 0; i < SchemaPaths.Count; i++)
        {
            string path = SchemaPaths[i];
            byte[] bytes = _resources[path];
            NiemValidationResult schemaRes = NiemConformanceTargetValidator.ValidateSchema(bytes, expectedVersion, _options.MaxDepth, path);
            if (detected == NiemVersion.Unknown && schemaRes.Version != NiemVersion.Unknown)
                detected = schemaRes.Version;

            for (int t = 0; t < schemaRes.ConformanceTargets.Count; t++)
            {
                if (targetSet.Add(schemaRes.ConformanceTargets[t]))
                    allTargets.Add(schemaRes.ConformanceTargets[t]);
            }

            for (int d = 0; d < schemaRes.Diagnostics.Count; d++)
                diagnostics.Add(schemaRes.Diagnostics[d]);
        }

        return new NiemValidationResult(detected, allTargets, diagnostics, SchemaPaths.Count);
    }
}

/// <summary>Offline NIEM 5.2 / 6.0 IEPD ZIP and directory reader enforcing symlink, traversal, prefix, and bomb protections.</summary>
public static class NiemIepdReader
{
    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Reads an offline NIEM IEPD package from a ZIP stream via <see cref="XmlZipPackageReader"/>.</summary>
    public static NiemIepdPackage ReadFromZip(Stream zipStream, NiemIepdOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        NiemIepdOptions effective = options ?? new NiemIepdOptions();
        effective.Validate();

        var limits = new XmlZipPackageLimits
        {
            MaxEntries = effective.MaxEntries,
            MaxEntryBytes = effective.MaxSchemaBytes,
            MaxTotalBytes = effective.MaxTotalBytes,
            MaxCompressionRatio = effective.MaxCompressionRatio,
            AllowNestedArchives = false,
            AllowDirectoryEntries = false,
        };

        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(zipStream, limits, leaveOpen);
        for (int i = 0; i < reader.Entries.Count; i++)
        {
            string entryPath = reader.Entries[i].NormalizedPath;
            ValidateRelativePath(entryPath);
            byte[] bytes = reader.ReadEntryBytes(entryPath);
            if (!resources.TryAdd(entryPath, bytes))
                throw new InvalidDataException($"Duplicate normalized IEPD entry '{entryPath}'.");
        }

        return BuildPackage(resources, effective);
    }

    /// <summary>Reads an offline NIEM IEPD package from a local directory with dangling-symlink, reparse-point, traversal, and sibling-prefix guards.</summary>
    public static NiemIepdPackage ReadFromDirectory(string rootDirectory, NiemIepdOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        NiemIepdOptions effective = options ?? new NiemIepdOptions();
        effective.Validate();

        RejectControlCharsAndUnc(rootDirectory);
        InspectRawLexicalSegmentsForTraversalAndSymlinks(rootDirectory);
        string fullRoot = Path.GetFullPath(rootDirectory);
        RejectControlCharsAndUnc(fullRoot);

        // Guard root itself without gating on File.Exists so dangling symlinks are caught immediately.
        var rootInfo = new DirectoryInfo(fullRoot);
        RejectIfSymlinkOrReparse(rootInfo, rootDirectory);
        if (!rootInfo.Exists)
            throw new DirectoryNotFoundException($"IEPD root directory does not exist: '{fullRoot}'.");

        string rootNoSep = Path.TrimEndingDirectorySeparator(fullRoot);
        string rootWithSep = rootNoSep + Path.DirectorySeparatorChar;

        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var pendingDirs = new Stack<DirectoryInfo>();
        pendingDirs.Push(rootInfo);
        long totalBytes = 0;
        int entryCount = 0;

        while (pendingDirs.Count > 0)
        {
            DirectoryInfo currentDir = pendingDirs.Pop();
            foreach (FileSystemInfo fsi in currentDir.EnumerateFileSystemInfos())
            {
                // Inspect LinkTarget / ReparsePoint on EVERY entry before checking Exists (catches dangling symlinks).
                RejectIfSymlinkOrReparse(fsi, fsi.FullName);

                string canonicalItem = Path.GetFullPath(fsi.FullName);
                if (!canonicalItem.StartsWith(rootWithSep, s_pathComparison))
                {
                    throw new UnauthorizedAccessException($"IEPD entry '{fsi.Name}' escapes root directory boundary.");
                }

                if (fsi is DirectoryInfo subDir)
                {
                    pendingDirs.Push(subDir);
                    continue;
                }

                if (fsi is FileInfo file)
                {
                    entryCount++;
                    if (entryCount > effective.MaxEntries)
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package exceeds MaxEntries ({effective.MaxEntries})."));

                    if (file.Length > effective.MaxSchemaBytes)
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{file.Name}' exceeds MaxSchemaBytes ({effective.MaxSchemaBytes})."));

                    if (checked(totalBytes + file.Length) > effective.MaxTotalBytes)
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package exceeds MaxTotalBytes ({effective.MaxTotalBytes})."));

                    string rel = canonicalItem[rootWithSep.Length..].Replace('\\', '/');
                    ValidateRelativePath(rel);
                    byte[] bytes = ReadBoundedFileBytes(canonicalItem, effective.MaxSchemaBytes, totalBytes, effective.MaxTotalBytes, out long bytesRead);
                    totalBytes = checked(totalBytes + bytesRead);
                    if (!resources.TryAdd(rel, bytes))
                        throw new InvalidDataException($"Duplicate normalized IEPD entry '{rel}'.");
                }
            }
        }

        return BuildPackage(resources, effective);
    }

    private static byte[] ReadBoundedFileBytes(string path, long maxEntryBytes, long priorTotalBytes, long maxTotalBytes, out long bytesRead)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long declared = fs.Length;
        if (declared > maxEntryBytes)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{Path.GetFileName(path)}' exceeds MaxSchemaBytes ({maxEntryBytes})."));
        if (checked(priorTotalBytes + declared) > maxTotalBytes)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package exceeds MaxTotalBytes ({maxTotalBytes})."));

        using var ms = new MemoryStream((int)Math.Min(declared, int.MaxValue));
        byte[] chunk = new byte[Math.Min(16384, Math.Max(1, (int)Math.Min(declared, 16384)))];
        long readTotal = 0;
        int read;
        while ((read = fs.Read(chunk, 0, chunk.Length)) > 0)
        {
            readTotal += read;
            if (readTotal > maxEntryBytes)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{Path.GetFileName(path)}' grew beyond MaxSchemaBytes ({maxEntryBytes})."));
            if (checked(priorTotalBytes + readTotal) > maxTotalBytes)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package grew beyond MaxTotalBytes ({maxTotalBytes})."));
            ms.Write(chunk, 0, read);
        }

        bytesRead = readTotal;
        return ms.ToArray();
    }

    private static NiemIepdPackage BuildPackage(Dictionary<string, byte[]> resources, NiemIepdOptions options)
    {
        var schemaPaths = new List<string>();
        var samplePaths = new List<string>();
        ReadOnlyMemory<byte>? metadata = null;
        string? metadataPath = null;
        string? catalogPath = null;

        foreach (KeyValuePair<string, byte[]> kvp in resources)
        {
            string path = kvp.Key;
            if (path.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase))
            {
                schemaPaths.Add(path);
            }
            else if (path.EndsWith("mpd-metadata.xml", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith("iepd-metadata.xml", StringComparison.OrdinalIgnoreCase))
            {
                if (metadataPath is not null)
                    throw new InvalidDataException($"Duplicate IEPD metadata files detected: '{metadataPath}' and '{path}'.");
                metadataPath = path;
                metadata = kvp.Value;
            }
            else if (options.CatalogRelativePath is not null &&
                     string.Equals(path, options.CatalogRelativePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                catalogPath = path;
            }
            else if (options.CatalogRelativePath is null &&
                     (string.Equals(path, "xml-catalog.xml", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(path, "catalog.xml", StringComparison.OrdinalIgnoreCase)))
            {
                if (catalogPath is not null)
                    throw new InvalidDataException($"Ambiguous IEPD catalog files detected: '{catalogPath}' and '{path}'.");
                catalogPath = path;
            }
            else if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                samplePaths.Add(path);
            }
        }

        schemaPaths.Sort(StringComparer.Ordinal);
        samplePaths.Sort(StringComparer.Ordinal);

        XmlCatalog catalog = XmlCatalog.Empty;
        if (catalogPath is not null)
        {
            byte[] catBytes = resources[catalogPath];
            if (catBytes.Length > options.MaxCatalogBytes)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Catalog '{catalogPath}' exceeds MaxCatalogBytes ({options.MaxCatalogBytes})."));
            catalog = XmlCatalog.Parse(catBytes, new XmlCatalogOptions { MaxCatalogBytes = options.MaxCatalogBytes });
        }

        NiemVersion detected = NiemVersion.Unknown;
        for (int i = 0; i < schemaPaths.Count; i++)
        {
            NiemValidationResult res = NiemConformanceTargetValidator.ValidateSchema(resources[schemaPaths[i]], NiemVersion.Unknown, options.MaxDepth, schemaPaths[i]);
            if (res.Version != NiemVersion.Unknown)
            {
                detected = res.Version;
                break;
            }
        }

        return new NiemIepdPackage(detected, catalog, resources, schemaPaths, samplePaths, metadata, options);
    }

    private static void InspectRawLexicalSegmentsForTraversalAndSymlinks(string rawPath)
    {
        bool isRooted = Path.IsPathRooted(rawPath);
        string[] segments = rawPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        string current = isRooted && rawPath[0] is '/' or '\\'
            ? Path.DirectorySeparatorChar.ToString()
            : string.Empty;

        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (string.Equals(seg, "..", StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"Traversal segments ('..') are prohibited in IEPD root path: '{rawPath}'.");

            if (string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            current = current.Length == 0
                ? (seg.Length == 2 && seg[1] == ':' ? seg + Path.DirectorySeparatorChar : seg)
                : Path.Combine(current, seg);

            // Inspect every lexical prefix before Path.GetFullPath can collapse symlinks or '..'.
            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            if (info.LinkTarget is not null)
                throw new UnauthorizedAccessException($"Symlink component prohibited in IEPD root path: '{current}'.");

            try
            {
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new UnauthorizedAccessException($"Reparse point component prohibited in IEPD root path: '{current}'.");
            }
            catch (FileNotFoundException ex)
            {
                if (info.LinkTarget is not null)
                    throw new UnauthorizedAccessException($"Dangling symlink prohibited in IEPD root path: '{current}'.", ex);
            }
        }
    }

    private static void RejectControlCharsAndUnc(string path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c < 0x20 || c == 0x7F)
                throw new UnauthorizedAccessException("IEPD path contains prohibited control characters.");
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("UNC paths are prohibited for IEPD loading.");
    }

    private static void RejectIfSymlinkOrReparse(FileSystemInfo info, string displayPath)
    {
        // Note: check LinkTarget and ReparsePoint directly without requiring Exists (catches dangling symlinks!).
        if (info.LinkTarget is not null)
            throw new UnauthorizedAccessException($"Symlinks are prohibited inside IEPD packages: '{displayPath}'.");

        try
        {
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException($"Reparse points are prohibited inside IEPD packages: '{displayPath}'.");
        }
        catch (FileNotFoundException ex)
        {
            throw new UnauthorizedAccessException($"Dangling symlink or vanished entry prohibited inside IEPD packages: '{displayPath}'.", ex);
        }
        catch (IOException ex)
        {
            throw new UnauthorizedAccessException($"Unable to safely inspect IEPD entry attributes: '{displayPath}'.", ex);
        }
    }

    private static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] is '/' or '\\')
            throw new UnauthorizedAccessException($"IEPD entry path must be relative: '{path}'.");

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c < 0x20 || c == 0x7F || c == '\\')
                throw new UnauthorizedAccessException($"IEPD entry path contains prohibited characters: '{path}'.");
        }

        if (path.Contains(':', StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"IEPD entry path must not contain drive or scheme qualifiers: '{path}'.");

        ReadOnlySpan<char> pathSpan = path.AsSpan();
        foreach (Range segmentRange in pathSpan.Split('/'))
        {
            ReadOnlySpan<char> segment = pathSpan[segmentRange];
            if (segment.IsEmpty || segment is "." || segment is "..")
                throw new UnauthorizedAccessException($"IEPD entry path contains invalid traversal segment: '{path}'.");
        }
    }
}

/// <summary>NIEM 5.2 / 6.0 (NDR 6.0) Conformance Target Attribute Specification (<c>CTAS</c>) validator.</summary>
public static class NiemConformanceTargetValidator
{
    /// <summary>Validates UTF-8 XSD schema bytes against NIEM 5.2 / 6.0 CTAS and core NDR rules.</summary>
    public static NiemValidationResult ValidateSchema(ReadOnlySpan<byte> xsdUtf8, NiemVersion expectedVersion = NiemVersion.Unknown) =>
        ValidateSchema(xsdUtf8, expectedVersion, maxDepth: 64, location: "/schema");

    /// <summary>Validates an XSD schema string against NIEM 5.2 / 6.0 CTAS and core NDR rules.</summary>
    public static NiemValidationResult ValidateSchema(string xsdXml, NiemVersion expectedVersion = NiemVersion.Unknown)
    {
        ArgumentNullException.ThrowIfNull(xsdXml);
        return ValidateSchema(Encoding.UTF8.GetBytes(xsdXml), expectedVersion);
    }

    /// <summary>Validates a parsed <see cref="XmlDocument"/> XSD schema against NIEM 5.2 / 6.0 CTAS and core NDR rules.</summary>
    public static NiemValidationResult ValidateSchema(XmlDocument xsdDocument, NiemVersion expectedVersion = NiemVersion.Unknown)
    {
        ArgumentNullException.ThrowIfNull(xsdDocument);
        return ValidateDocument(xsdDocument, expectedVersion, "/schema");
    }

    internal static NiemValidationResult ValidateSchema(ReadOnlySpan<byte> xsdUtf8, NiemVersion expectedVersion, int maxDepth, string location)
    {
        var diagnostics = new List<NiemDiagnostic>();
        XmlDocument doc;
        try
        {
            doc = XmlDocument.Parse(xsdUtf8, new Utf8XmlReaderOptions
            {
                MaxDepth = maxDepth,
                SkipComments = true,
                SkipProcessingInstructions = true,
            });
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            diagnostics.Add(new NiemDiagnostic("NIEM-DTD-PROHIBITED", NiemDiagnosticSeverity.Error, location, ex.Message));
            return new NiemValidationResult(expectedVersion, [], diagnostics);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            diagnostics.Add(new NiemDiagnostic("NIEM-XML-SYNTAX", NiemDiagnosticSeverity.Error, location, ex.Message));
            return new NiemValidationResult(expectedVersion, [], diagnostics);
        }

        using (doc)
        {
            return ValidateDocument(doc, expectedVersion, location);
        }
    }

    private static NiemValidationResult ValidateDocument(XmlDocument doc, NiemVersion expectedVersion, string location)
    {
        var diagnostics = new List<NiemDiagnostic>();
        var targets = new List<string>();
        XmlElementView root = doc.RootElement;

        if (!string.Equals(root.NamespaceUri, NiemConstants.XsdNamespace, StringComparison.Ordinal) ||
            !string.Equals(root.LocalName, "schema", StringComparison.Ordinal))
        {
            diagnostics.Add(new NiemDiagnostic("NIEM-ROOT", NiemDiagnosticSeverity.Error, location, "Document root must be xs:schema."));
            return new NiemValidationResult(expectedVersion, targets, diagnostics);
        }

        string? ctas30 = root.GetAttribute("conformanceTargets", NiemConstants.Ctas30Namespace);
        string? ctas60 = root.GetAttribute("conformanceTargets", NiemConstants.Ctas60Namespace);

        NiemVersion detected = NiemVersion.Unknown;
        string? rawTargets = null;
        if (ctas30 is not null && ctas60 is not null)
        {
            diagnostics.Add(new NiemDiagnostic("CTAS-CONFLICT", NiemDiagnosticSeverity.Error, location, "Schema declares both CTAS 3.0 and CTAS 6.0 conformanceTargets attributes."));
        }
        else if (ctas60 is not null)
        {
            detected = NiemVersion.Niem60;
            rawTargets = ctas60;
        }
        else if (ctas30 is not null)
        {
            detected = NiemVersion.Niem52;
            rawTargets = ctas30;
        }
        else
        {
            diagnostics.Add(new NiemDiagnostic("CTAS-MISSING", NiemDiagnosticSeverity.Error, location, "Schema is missing required ct:conformanceTargets attribute."));
        }

        if (expectedVersion != NiemVersion.Unknown && detected != NiemVersion.Unknown && detected != expectedVersion)
        {
            diagnostics.Add(new NiemDiagnostic("CTAS-VERSION-MISMATCH", NiemDiagnosticSeverity.Error, location, $"Expected {expectedVersion} conformanceTargets, found {detected}."));
        }

        bool isRefOrExt = false;
        if (!string.IsNullOrWhiteSpace(rawTargets))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string token in rawTargets.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!seen.Add(token))
                {
                    diagnostics.Add(new NiemDiagnostic("CTAS-DUP-TARGET", NiemDiagnosticSeverity.Error, location, $"Duplicate conformance target '{token}'."));
                    continue;
                }

                targets.Add(token);
                if (token.Contains("#ReferenceSchemaDocument", StringComparison.Ordinal) ||
                    token.Contains("#ExtensionSchemaDocument", StringComparison.Ordinal))
                {
                    isRefOrExt = true;
                }

                if (detected == NiemVersion.Niem60 && token.StartsWith("http://reference.niem.gov/", StringComparison.Ordinal))
                {
                    diagnostics.Add(new NiemDiagnostic("CTAS-VERSION-MISMATCH", NiemDiagnosticSeverity.Error, location, $"NIEM 6.0 CTAS attribute references legacy NDR 5.0 target '{token}'."));
                }
                else if (detected == NiemVersion.Niem52 && token.StartsWith("https://docs.oasis-open.org/niemopen/", StringComparison.Ordinal))
                {
                    diagnostics.Add(new NiemDiagnostic("CTAS-VERSION-MISMATCH", NiemDiagnosticSeverity.Error, location, $"NIEM 5.2 CTAS attribute references NDR 6.0 target '{token}'."));
                }
            }
        }
        else if (rawTargets is not null)
        {
            diagnostics.Add(new NiemDiagnostic("CTAS-EMPTY", NiemDiagnosticSeverity.Error, location, "ct:conformanceTargets must contain at least one URI."));
        }

        string? targetNs = root.GetAttribute("targetNamespace");
        if (string.IsNullOrWhiteSpace(targetNs))
        {
            diagnostics.Add(new NiemDiagnostic("NDR-TARGET-NS", NiemDiagnosticSeverity.Error, location, "NIEM schema must declare a non-empty targetNamespace."));
        }

        string? elemFormDefault = root.GetAttribute("elementFormDefault");
        if (!string.Equals(elemFormDefault, "qualified", StringComparison.Ordinal))
        {
            diagnostics.Add(new NiemDiagnostic("NDR-ELEM-FORM", NiemDiagnosticSeverity.Error, location, "NIEM schema should set elementFormDefault=\"qualified\"."));
        }

        foreach (XmlElementView child in root.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, NiemConstants.XsdNamespace, StringComparison.Ordinal))
                continue;

            if (string.Equals(child.LocalName, "redefine", StringComparison.Ordinal))
            {
                diagnostics.Add(new NiemDiagnostic("NDR-NO-REDEFINE", NiemDiagnosticSeverity.Error, $"{location}/xs:redefine", "xs:redefine is prohibited by NIEM NDR."));
            }
            else if (string.Equals(child.LocalName, "complexType", StringComparison.Ordinal))
            {
                string? name = child.GetAttribute("name");
                if (isRefOrExt && !string.IsNullOrEmpty(name) && !name.EndsWith("Type", StringComparison.Ordinal))
                {
                    diagnostics.Add(new NiemDiagnostic("NDR-TYPE-SUFFIX", NiemDiagnosticSeverity.Error, $"{location}/xs:complexType[@name='{name}']", $"NIEM complexType '{name}' must end with 'Type'."));
                }

                if (isRefOrExt && child.TryGetElement("all", out _, NiemConstants.XsdNamespace))
                {
                    diagnostics.Add(new NiemDiagnostic("NDR-NO-XS-ALL", NiemDiagnosticSeverity.Error, $"{location}/xs:complexType[@name='{name}']/xs:all", "xs:all is prohibited in NIEM Reference/Extension schemas."));
                }
            }
            else if (string.Equals(child.LocalName, "element", StringComparison.Ordinal))
            {
                string? name = child.GetAttribute("name");
                if (isRefOrExt && child.TryGetElement("complexType", out _, NiemConstants.XsdNamespace))
                {
                    diagnostics.Add(new NiemDiagnostic("NDR-NO-ANON-TYPE", NiemDiagnosticSeverity.Error, $"{location}/xs:element[@name='{name}']", "Global NIEM elements must not use anonymous complexType definitions."));
                }
            }
        }

        return new NiemValidationResult(detected == NiemVersion.Unknown ? expectedVersion : detected, targets, diagnostics);
    }
}
