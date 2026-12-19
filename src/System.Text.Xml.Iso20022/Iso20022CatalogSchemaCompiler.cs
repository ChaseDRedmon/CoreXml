using System.Text.Xml.Catalogs;
using System.Text.Xml.Schema;

namespace System.Text.Xml.Iso20022;

/// <summary>
/// Compiles offline ISO 20022 W3C XSD 1.0 schema graphs through <see cref="CatalogSchemaResolver"/>
/// with strict containment boundaries and zero network I/O.
/// </summary>
public static class Iso20022CatalogSchemaCompiler
{
    /// <summary>
    /// Loads an OASIS XML catalog from <paramref name="rootDirectory"/>, resolves <paramref name="rootSchemaUri"/>
    /// strictly through the catalog (with zero network or direct filesystem bypass), and compiles the resulting
    /// XSD 1.0 schema graph into an immutable <see cref="XmlCompiledSchema"/>.
    /// </summary>
    /// <param name="rootDirectory">Allowlisted root directory confining the catalog and all schema files.</param>
    /// <param name="rootSchemaUri">Logical URI or system identifier of the root XSD document in the catalog.</param>
    /// <param name="catalogRelativePath">Relative path to the OASIS XML catalog file inside <paramref name="rootDirectory"/>.</param>
    /// <param name="catalogOptions">Optional security quotas and diagnostic settings for catalog loading and resolution.</param>
    /// <param name="schemaOptions">Optional XSD compilation limits. The caller's instance is never mutated.</param>
    /// <returns>An immutable, thread-safe <see cref="XmlCompiledSchema"/>.</returns>
    public static XmlCompiledSchema CompileFromCatalogDirectory(
        string rootDirectory,
        string rootSchemaUri,
        string catalogRelativePath = "catalog.xml",
        XmlCatalogOptions? catalogOptions = null,
        XmlSchemaCompilationOptions? schemaOptions = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSchemaUri);
        ArgumentException.ThrowIfNullOrEmpty(catalogRelativePath);

        XmlCatalog catalog = XmlCatalog.LoadFromDirectory(rootDirectory, catalogRelativePath, catalogOptions);
        return CompileFromCatalog(catalog, rootDirectory, rootSchemaUri, catalogOptions, schemaOptions);
    }

    /// <summary>
    /// Resolves <paramref name="rootSchemaUri"/> and its <c>xs:import</c>/<c>xs:include</c> graph strictly through
    /// <paramref name="catalog"/> confined to <paramref name="rootDirectory"/>, and compiles the resulting
    /// XSD 1.0 schema graph into an immutable <see cref="XmlCompiledSchema"/>.
    /// </summary>
    /// <param name="catalog">Compiled OASIS XML catalog used for offline resolution.</param>
    /// <param name="rootDirectory">Allowlisted root directory confining all resolved schema files.</param>
    /// <param name="rootSchemaUri">Logical URI or system identifier of the root XSD document in <paramref name="catalog"/>.</param>
    /// <param name="catalogOptions">Optional security quotas and diagnostic settings for catalog resolution.</param>
    /// <param name="schemaOptions">Optional XSD compilation limits. The caller's instance is never mutated.</param>
    /// <returns>An immutable, thread-safe <see cref="XmlCompiledSchema"/>.</returns>
    public static XmlCompiledSchema CompileFromCatalog(
        XmlCatalog catalog,
        string rootDirectory,
        string rootSchemaUri,
        XmlCatalogOptions? catalogOptions = null,
        XmlSchemaCompilationOptions? schemaOptions = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSchemaUri);

        var catalogResolver = new CatalogSchemaResolver(catalog, rootDirectory, catalogOptions);
        return CompileCore(catalogResolver, rootSchemaUri, catalogOptions, schemaOptions);
    }

    /// <summary>
    /// Resolves <paramref name="rootSchemaUri"/> and its <c>xs:import</c>/<c>xs:include</c> graph strictly through
    /// <paramref name="catalog"/> backed by <paramref name="resourceProvider"/> (zero filesystem and zero network access),
    /// and compiles the resulting XSD 1.0 schema graph into an immutable <see cref="XmlCompiledSchema"/>.
    /// </summary>
    /// <param name="catalog">Compiled OASIS XML catalog used for offline resolution.</param>
    /// <param name="resourceProvider">Delegate returning UTF-8 schema bytes for a normalized virtual key, or <see langword="null"/> if absent.</param>
    /// <param name="rootSchemaUri">Logical URI or system identifier of the root XSD document in <paramref name="catalog"/>.</param>
    /// <param name="catalogOptions">Optional security quotas and diagnostic settings for catalog resolution.</param>
    /// <param name="schemaOptions">Optional XSD compilation limits. The caller's instance is never mutated.</param>
    /// <returns>An immutable, thread-safe <see cref="XmlCompiledSchema"/>.</returns>
    public static XmlCompiledSchema CompileFromVirtualCatalog(
        XmlCatalog catalog,
        Func<string, ReadOnlyMemory<byte>?> resourceProvider,
        string rootSchemaUri,
        XmlCatalogOptions? catalogOptions = null,
        XmlSchemaCompilationOptions? schemaOptions = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(resourceProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSchemaUri);

        var catalogResolver = new CatalogSchemaResolver(catalog, resourceProvider, catalogOptions);
        return CompileCore(catalogResolver, rootSchemaUri, catalogOptions, schemaOptions);
    }

    private static XmlCompiledSchema CompileCore(
        CatalogSchemaResolver catalogResolver,
        string rootSchemaUri,
        XmlCatalogOptions? catalogOptions,
        XmlSchemaCompilationOptions? schemaOptions)
    {
        bool privacySafe = catalogOptions?.PrivacySafeDiagnostics == true;
        CatalogRestrictedResolver resolver = catalogResolver.Resolver;

        // Mirror CatalogSchemaResolver.ResolveSchema(targetNamespace: null, schemaLocation: rootSchemaUri)
        // lookup order (URI entries first, then system entries) in a single pass per lookup so unlinked
        // delegateURI/delegateSystem/nextCatalog catalogs accurately classify MappedNotFound vs NotMapped.
        CatalogResolutionStatus uriStatus = resolver.ResolveUriBytes(rootSchemaUri, out ReadOnlyMemory<byte> bytes, out _);
        if (uriStatus != CatalogResolutionStatus.Resolved)
        {
            CatalogResolutionStatus systemStatus = resolver.ResolveSystemBytes(rootSchemaUri, out bytes, out _);
            if (systemStatus != CatalogResolutionStatus.Resolved)
            {
                bool isMapped = uriStatus == CatalogResolutionStatus.MappedNotFound ||
                                systemStatus == CatalogResolutionStatus.MappedNotFound;
                string? diagnosticUri = privacySafe ? null : rootSchemaUri;

                if (!isMapped)
                {
                    if (IsUncOrRemoteFileUri(rootSchemaUri))
                    {
                        throw new XmlCatalogException(
                            privacySafe
                                ? "UNC paths and remote file:// authorities are prohibited by offline catalog policy."
                                : $"UNC path or remote file:// authority in '{rootSchemaUri}' is prohibited by offline catalog policy.",
                            XmlCatalogFailureKind.UncPathProhibited,
                            diagnosticUri);
                    }

                    if (TryGetUnmappedNonLocalScheme(rootSchemaUri, out string? scheme))
                    {
                        throw new XmlCatalogException(
                            privacySafe
                                ? $"Unmapped URI scheme '{scheme}' is prohibited by offline catalog policy."
                                : $"Unmapped URI scheme '{scheme}' in '{rootSchemaUri}' is prohibited by offline catalog policy.",
                            XmlCatalogFailureKind.NetworkSchemeProhibited,
                            diagnosticUri);
                    }
                }

                throw new XmlCatalogException(
                    privacySafe
                        ? "Root schema URI could not be resolved from the catalog."
                        : isMapped
                            ? $"Catalog-mapped resource for root schema URI '{rootSchemaUri}' was not found."
                            : $"Root schema URI '{rootSchemaUri}' could not be resolved from the catalog.",
                    XmlCatalogFailureKind.ResourceNotFound,
                    diagnosticUri);
            }
        }

        XmlSchemaCompilationOptions effectiveSchemaOptions = CloneSchemaOptions(schemaOptions, catalogResolver);
        var schemaSet = new XmlSchemaSet();
        schemaSet.Add(targetNamespace: null, bytes, privacySafe ? null : rootSchemaUri);
        return schemaSet.Compile(effectiveSchemaOptions);
    }

    private static XmlSchemaCompilationOptions CloneSchemaOptions(
        XmlSchemaCompilationOptions? source,
        IXmlSchemaResolver resolver)
    {
        if (source is null)
            return new XmlSchemaCompilationOptions { Resolver = resolver };

        return new XmlSchemaCompilationOptions
        {
            Resolver = resolver,
            MaxSchemaDocuments = source.MaxSchemaDocuments,
            MaxSchemaBytes = source.MaxSchemaBytes,
            MaxIncludeDepth = source.MaxIncludeDepth,
            MaxComponents = source.MaxComponents,
            MaxCompilationDepth = source.MaxCompilationDepth,
            MaxParticles = source.MaxParticles,
            MaxPatternLength = source.MaxPatternLength,
            RegexMatchTimeout = source.RegexMatchTimeout,
            EnforceUniqueParticleAttribution = source.EnforceUniqueParticleAttribution,
        };
    }

    private static bool IsUncOrRemoteFileUri(string uri)
    {
        ReadOnlySpan<char> trimmed = uri.AsSpan().TrimStart();
        if (trimmed.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal) ||
            trimmed.StartsWith("//".AsSpan(), StringComparison.Ordinal))
        {
            return true;
        }

        if (trimmed.StartsWith("file://".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> after = trimmed["file://".Length..];
            return !after.StartsWith("/".AsSpan(), StringComparison.Ordinal) &&
                   !after.StartsWith("localhost/".AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool TryGetUnmappedNonLocalScheme(string uri, out string? scheme)
    {
        scheme = null;
        ReadOnlySpan<char> trimmed = uri.AsSpan().TrimStart();
        if (trimmed.Length < 3 || !char.IsAsciiLetter(trimmed[0]))
            return false;

        int colonIndex = -1;
        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == ':')
            {
                colonIndex = i;
                break;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c != '+' && c != '-' && c != '.')
                return false;
        }

        // Require length >= 2 so Windows drive letters (e.g. "C:\...") are not misclassified as URI schemes.
        if (colonIndex < 2)
            return false;

        ReadOnlySpan<char> candidate = trimmed[..colonIndex];
        if (candidate.Equals("file", StringComparison.OrdinalIgnoreCase) ||
            candidate.Equals("urn", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        scheme = candidate.ToString();
        return true;
    }
}
