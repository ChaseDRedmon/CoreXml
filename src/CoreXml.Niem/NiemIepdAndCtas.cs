using System.Globalization;
using CoreXml.Catalogs;
using CoreXml.Dom;
using CoreXml.Packaging.Zip;
using CoreXml.Schema;
using System.Text;

namespace CoreXml.Niem;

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

        XmlSchemaCompilationOptions effective = options is null
            ? new XmlSchemaCompilationOptions { Resolver = _schemaResolver }
            : new XmlSchemaCompilationOptions
            {
                Resolver = options.Resolver ?? _schemaResolver,
                MaxSchemaDocuments = options.MaxSchemaDocuments,
                MaxSchemaBytes = options.MaxSchemaBytes,
                MaxIncludeDepth = options.MaxIncludeDepth,
                MaxCompilationDepth = options.MaxCompilationDepth,
                MaxComponents = options.MaxComponents,
                MaxParticles = options.MaxParticles,
                MaxPatternLength = options.MaxPatternLength,
                RegexMatchTimeout = options.RegexMatchTimeout,
                EnforceUniqueParticleAttribution = options.EnforceUniqueParticleAttribution,
            };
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

    /// <summary>
    /// Reads an offline NIEM IEPD package from a local directory with dangling-symlink, reparse-point, traversal, and sibling-prefix guards.
    /// </summary>
    /// <remarks>
    /// Fails closed with <see cref="UnauthorizedAccessException"/> on any symbolic link (including dangling symbolic links),
    /// reparse point, root-boundary escape, or enumerated entry that vanishes or cannot be re-verified during directory traversal.
    /// Throws <see cref="DirectoryNotFoundException"/> if <paramref name="rootDirectory"/> itself does not exist and is not a symbolic link or reparse point.
    /// </remarks>
    public static NiemIepdPackage ReadFromDirectory(string rootDirectory, NiemIepdOptions? options = null) =>
        ReadFromDirectoryCore(rootDirectory, options, beforeEnumerateDirectory: null, beforeInspectEntry: null, beforeOpenFile: null);

    internal static NiemIepdPackage ReadFromDirectoryCore(
        string rootDirectory,
        NiemIepdOptions? options,
        Action<DirectoryInfo>? beforeEnumerateDirectory,
        Action<FileSystemInfo>? beforeInspectEntry,
        Action<string>? beforeOpenFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        NiemIepdOptions effective = options ?? new NiemIepdOptions();
        effective.Validate();

        // IEPD directory loading uses XmlSymlinkRootPolicy.Reject (plus lexical '..' rejection)
        // so symlinked roots, ancestors, and link/../real_dir collapse bypasses fail closed.
        XmlPathConfinementResult rootCheck = XmlPathConfinement.ValidateAbsolutePath(
            rootDirectory,
            XmlSymlinkRootPolicy.Reject,
            rejectParentTraversal: true);
        if (!rootCheck.IsValid)
            throw CreateUnauthorizedException(rootCheck, rootDirectory);

        string fullRoot = rootCheck.CanonicalPath!;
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
            if (!ReferenceEquals(currentDir, rootInfo))
            {
                beforeEnumerateDirectory?.Invoke(currentDir);
                RejectIfSymlinkReparseOrVanished(currentDir, currentDir.FullName);
            }

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = currentDir.EnumerateFileSystemInfos();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw CreateVanishedEntryException(currentDir.FullName, ex);
            }

            using IEnumerator<FileSystemInfo> enumerator = entries.GetEnumerator();
            while (true)
            {
                FileSystemInfo fsi;
                try
                {
                    if (!enumerator.MoveNext())
                        break;
                    fsi = enumerator.Current;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw CreateVanishedEntryException(currentDir.FullName, ex);
                }

                beforeInspectEntry?.Invoke(fsi);

                // Inspect LinkTarget / ReparsePoint on EVERY entry before checking Exists (catches dangling symlinks),
                // then refresh and verify the enumerated entry has not vanished mid-walk.
                RejectIfSymlinkReparseOrVanished(fsi, fsi.FullName);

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

                    long fileLength;
                    try
                    {
                        fileLength = file.Length;
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        throw CreateVanishedEntryException(canonicalItem, ex);
                    }

                    if (fileLength > effective.MaxSchemaBytes)
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{file.Name}' exceeds MaxSchemaBytes ({effective.MaxSchemaBytes})."));

                    if (checked(totalBytes + fileLength) > effective.MaxTotalBytes)
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package exceeds MaxTotalBytes ({effective.MaxTotalBytes})."));

                    string rel = canonicalItem[rootWithSep.Length..].Replace('\\', '/');
                    ValidateRelativePath(rel);

                    beforeOpenFile?.Invoke(canonicalItem);

                    byte[] bytes;
                    try
                    {
                        bytes = ReadBoundedFileBytes(canonicalItem, effective.MaxSchemaBytes, totalBytes, effective.MaxTotalBytes, out long bytesRead);
                        totalBytes = checked(totalBytes + bytesRead);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        throw CreateVanishedEntryException(canonicalItem, ex);
                    }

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

        long remainingTotalBudget = maxTotalBytes - priorTotalBytes;
        long effectiveMax = Math.Min(maxEntryBytes, remainingTotalBudget);
        if (effectiveMax == 0)
        {
            byte probeByte = 0;
            Span<byte> probe = new(ref probeByte);
            if (fs.Read(probe) > 0)
                throw CreateBoundedReadLimitException(path, maxEntryBytes, remainingTotalBudget, maxTotalBytes, exceededBufferCap: false);

            bytesRead = 0;
            return [];
        }

        int pooledMax = (int)Math.Min(effectiveMax, Array.MaxLength);
        int initialCapacity = (int)Math.Min(declared, pooledMax);
        using var pooled = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: pooledMax);
        if (!pooled.TryReadFrom(fs))
            throw CreateBoundedReadLimitException(path, maxEntryBytes, remainingTotalBudget, maxTotalBytes, exceededBufferCap: effectiveMax > Array.MaxLength);

        bytesRead = pooled.WrittenCount;
        return pooled.ToArray();
    }

    private static InvalidDataException CreateBoundedReadLimitException(
        string path,
        long maxEntryBytes,
        long remainingTotalBudget,
        long maxTotalBytes,
        bool exceededBufferCap)
    {
        if (exceededBufferCap)
            return new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{Path.GetFileName(path)}' exceeded maximum contiguous buffer length ({Array.MaxLength})."));

        if (maxEntryBytes <= remainingTotalBudget)
            return new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD entry '{Path.GetFileName(path)}' grew beyond MaxSchemaBytes ({maxEntryBytes})."));

        return new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"IEPD package grew beyond MaxTotalBytes ({maxTotalBytes})."));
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

    private static readonly XmlVirtualPathOptions s_relativeEntryOptions = new()
    {
        RejectColonInSegments = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    private static UnauthorizedAccessException CreateUnauthorizedException(XmlPathConfinementResult result, string displayPath) =>
        result.Status switch
        {
            XmlPathConfinementStatus.ControlCharacter => new UnauthorizedAccessException("IEPD path contains prohibited control characters."),
            XmlPathConfinementStatus.UncPath or XmlPathConfinementStatus.RemoteFileAuthority => new UnauthorizedAccessException("UNC paths are prohibited for IEPD loading."),
            XmlPathConfinementStatus.ParentTraversal => new UnauthorizedAccessException($"Traversal segments ('..') are prohibited in IEPD root path: '{displayPath}'."),
            XmlPathConfinementStatus.ReparsePointDetected => new UnauthorizedAccessException($"Reparse point component prohibited in IEPD path: '{displayPath}'."),
            XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded => new UnauthorizedAccessException($"Symlink component prohibited in IEPD path: '{displayPath}'."),
            _ => new UnauthorizedAccessException($"Unable to safely inspect IEPD path: '{displayPath}' ({result.Status})."),
        };

    private static UnauthorizedAccessException CreateVanishedEntryException(string displayPath, Exception? innerException = null) =>
        new($"Dangling symlink or vanished entry prohibited inside IEPD packages: '{displayPath}'.", innerException);

    private static void RejectIfSymlinkOrReparse(FileSystemInfo info, string displayPath)
    {
        XmlPathConfinementResult check = XmlPathConfinement.InspectEntryNoFollow(info);
        if (!check.IsValid)
            throw CreateUnauthorizedException(check, displayPath);
    }

    private static void RejectIfSymlinkReparseOrVanished(FileSystemInfo info, string displayPath)
    {
        // Inspect LinkTarget / ReparsePoint BEFORE Refresh/Exists so dangling symlinks always report SymlinkDetected.
        RejectIfSymlinkOrReparse(info, displayPath);

        // XmlPathConfinement.InspectEntryNoFollow intentionally returns Ok for nonexistent non-symlink paths.
        // For already-enumerated IEPD directory entries, refresh metadata and fail closed if the entry vanished
        // or was replaced by a symlink/reparse point between enumeration and access.
        try
        {
            info.Refresh();
            RejectIfSymlinkOrReparse(info, displayPath);
            if (!info.Exists || info.Attributes == (FileAttributes)(-1))
                throw CreateVanishedEntryException(displayPath);
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw CreateVanishedEntryException(displayPath, ex);
        }
        catch (IOException ex)
        {
            throw new UnauthorizedAccessException($"Unable to safely inspect IEPD entry attributes: '{displayPath}'.", ex);
        }
    }

    private static void ValidateRelativePath(string path)
    {
        XmlVirtualPathResult result = XmlVirtualPath.Normalize(path, baseDirectory: null, s_relativeEntryOptions);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlVirtualPathStatus.AbsolutePath => new UnauthorizedAccessException($"IEPD entry path must be relative: '{path}'."),
                XmlVirtualPathStatus.ControlCharacter or XmlVirtualPathStatus.BackslashProhibited =>
                    new UnauthorizedAccessException($"IEPD entry path contains prohibited characters: '{path}'."),
                XmlVirtualPathStatus.DrivePrefix or XmlVirtualPathStatus.UriScheme or XmlVirtualPathStatus.ColonInSegment =>
                    new UnauthorizedAccessException($"IEPD entry path must not contain drive or scheme qualifiers: '{path}'."),
                _ => new UnauthorizedAccessException($"IEPD entry path contains invalid traversal segment or encoding: '{path}'."),
            };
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
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xsdXml);
        }
        catch (EncoderFallbackException ex)
        {
            return new NiemValidationResult(
                expectedVersion,
                [],
                [new NiemDiagnostic("NIEM-XML-SYNTAX", NiemDiagnosticSeverity.Error, "/schema", ex.Message)]);
        }

        return ValidateSchema(utf8, expectedVersion);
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
