using System.Collections.Frozen;
using System.Globalization;
using System.Numerics;
using CoreXml.Cryptography;
using CoreXml.Dom;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using CoreXml.Svg.Sanitizer;

namespace CoreXml.Epub;

/// <summary>
/// Validates EPUB 3.3 packages across OCF 3.3, OPF 3.x manifest/spine/fallbacks, XHTML5 Nav TOC,
/// SMIL 3.0 Media Overlays (blocking external SSRF via <see cref="CoreXml.Linking"/>),
/// <c>META-INF/encryption.xml</c> (fail-closed legacy DRM rejection and forbidden target protection),
/// <c>META-INF/signatures.xml</c> (modern XMLDSig verification via <see cref="CoreXml.Cryptography"/>),
/// embedded SVG sanitization (via <see cref="SvgSanitizer"/>), and Accessibility 1.1 / EU EAA checks.
/// </summary>
public static class EpubValidator
{
    private static readonly FrozenSet<string> CoreMediaTypes = new[]
    {
        "application/xhtml+xml",
        "image/svg+xml",
        "application/smil+xml",
        "text/css",
        "text/javascript",
        "application/javascript",
        "image/gif",
        "image/jpeg",
        "image/png",
        "image/webp",
        "font/ttf",
        "font/otf",
        "font/woff",
        "font/woff2",
        "application/vnd.ms-opentype",
        "application/font-woff",
        "audio/mpeg",
        "audio/mp4",
        "audio/ogg",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SpineCoreMediaTypes = new[]
    {
        "application/xhtml+xml",
        "image/svg+xml",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the default modern detached multi-reference XMLDSig profile for EPUB <c>META-INF/signatures.xml</c>.
    /// Permits RSA-SHA256/384/512, RSA-PSS-SHA256, and ECDSA-SHA256/384/512 with SHA-256/384/512 digests only.
    /// Legacy SHA-1, MD5, AES-CBC, and RSA-PKCS1-v1.5 algorithms are rejected fail-closed.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrictClassicalSignatureProfile), TargetEvictionVersion = "2.0", Reason = "Allows RSA-2048, P-256, and SHA-256; migrate to StrictClassicalSignatureProfile.")]
    public static XmlSignatureProfile DefaultSignatureProfile { get; } = new(
        name: "stx-epub33-modern-detached/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaSha256,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
        ],
        allowedDigestAlgorithms:
        [
            XmlDigestAlgorithm.Sha256,
            XmlDigestAlgorithm.Sha384,
            XmlDigestAlgorithm.Sha512,
        ],
        allowedCanonicalizationAlgorithms:
        [
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        ],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: false,
        allowMultipleReferences: true,
        allowDetachedReferences: true);

    /// <summary>
    /// Gets the strict classical detached multi-reference XMLDSig profile for EPUB <c>META-INF/signatures.xml</c>.
    /// Enforces RSA >= 3072, ECDSA P-384/P-521 (rejecting P-256), and SHA-384/512 digests only.
    /// </summary>
    public static XmlSignatureProfile StrictClassicalSignatureProfile { get; } = new XmlSignatureProfile(
        name: "stx-epub33-strict-classical-detached/v1",
        allowedSignatureAlgorithms:
        [
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha512,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha512,
            XmlSignatureAlgorithm.RsaSha384,
            XmlSignatureAlgorithm.RsaSha512,
        ],
        allowedDigestAlgorithms:
        [
            XmlDigestAlgorithm.Sha384,
            XmlDigestAlgorithm.Sha512,
        ],
        allowedCanonicalizationAlgorithms:
        [
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        ],
        requiredTransforms: [],
        idAttributeRule: XmlIdAttributeRule.Id,
        minimumRsaKeySizeBits: 3072,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: false,
        allowMultipleReferences: true,
        allowDetachedReferences: true)
        .WithKeyConstraints(XmlKeyConstraintPolicy.StrictClassical);

    /// <summary>Synchronously validates an opened <see cref="EpubPackage"/>.</summary>
    public static EpubValidationResult Validate(EpubPackage package, EpubValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        EpubValidationOptions opts = options ?? new EpubValidationOptions();
        (List<EpubDiagnostic> diagnostics, Dictionary<string, EpubManifestItem> manifestById, bool hasValidNavToc, bool hasNavTitle) =
            ValidateBeforeSignatures(package, opts, CancellationToken.None);
        int verifiedSignatures = ValidateSignaturesXml(package, opts, diagnostics);
        return FinalizeValidation(package, opts, manifestById, hasValidNavToc, hasNavTitle, verifiedSignatures, diagnostics, CancellationToken.None);
    }

    /// <summary>Asynchronously validates an opened <see cref="EpubPackage"/>.</summary>
    public static async ValueTask<EpubValidationResult> ValidateAsync(
        EpubPackage package,
        EpubValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        cancellationToken.ThrowIfCancellationRequested();

        EpubValidationOptions opts = options ?? new EpubValidationOptions();
        (List<EpubDiagnostic> diagnostics, Dictionary<string, EpubManifestItem> manifestById, bool hasValidNavToc, bool hasNavTitle) =
            ValidateBeforeSignatures(package, opts, cancellationToken);
        int verifiedSignatures = await ValidateSignaturesXmlAsync(package, opts, diagnostics, cancellationToken).ConfigureAwait(false);
        return FinalizeValidation(package, opts, manifestById, hasValidNavToc, hasNavTitle, verifiedSignatures, diagnostics, cancellationToken);
    }

    private static (List<EpubDiagnostic> Diagnostics, Dictionary<string, EpubManifestItem> ManifestById, bool HasValidNavToc, bool HasNavTitle) ValidateBeforeSignatures(
        EpubPackage package,
        EpubValidationOptions opts,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<EpubDiagnostic>();
        AddPackageDiagnostics(diagnostics, package.ContainerDiagnostics, opts.PrivacySafeDiagnostics, package.Limits.PrivacySafeDiagnostics);
        AddPackageDiagnostics(diagnostics, package.PackageDocument.ParseDiagnostics, opts.PrivacySafeDiagnostics, package.Limits.PrivacySafeDiagnostics);

        // 1. Verify OCF stored-first mimetype invariant.
        try
        {
            package.ZipReader.ValidateStoredFirstEntry(EpubConstants.MediaType);
        }
        catch (Exception ex) when (ex is XmlZipPackageException or InvalidDataException or IOException or EpubException)
        {
            string msg = opts.PrivacySafeDiagnostics ? "Invalid EPUB OCF stored-first mimetype entry." : ex.Message;
            diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OCF_INVALID_MIMETYPE", msg, EpubConstants.MimetypePath));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Validate OPF 3.x package document, manifest, fallbacks, spine, and container/OPF stylesheet PIs.
        ValidateEntryXmlStylesheetInstructions(package, EpubConstants.ContainerPath, opts, diagnostics);
        ValidateEntryXmlStylesheetInstructions(package, package.RootfilePath, opts, diagnostics);
        (Dictionary<string, EpubManifestItem> manifestById, EpubManifestItem? navItem) =
            ValidateOpf(package, opts, diagnostics, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Validate XHTML5 Navigation Document.
        (bool hasValidNavToc, bool hasNavTitle) =
            ValidateNavigationDocument(package, navItem, opts, diagnostics, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // 4. Validate SMIL 3.0 Media Overlays (SSRF-hardened).
        ValidateMediaOverlays(package, manifestById, opts, diagnostics, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // 5. Validate META-INF/encryption.xml (fail-closed legacy DRM & forbidden target protection).
        ValidateEncryptionXml(package, manifestById, opts, diagnostics, cancellationToken);

        return (diagnostics, manifestById, hasValidNavToc, hasNavTitle);
    }

    private static void AddPackageDiagnostics(
        List<EpubDiagnostic> target,
        IReadOnlyList<EpubDiagnostic> source,
        bool validatorPrivacySafe,
        bool packagePrivacySafe)
    {
        if (!validatorPrivacySafe || packagePrivacySafe)
        {
            target.AddRange(source);
            return;
        }

        for (int i = 0; i < source.Count; i++)
        {
            EpubDiagnostic d = source[i];
            target.Add(new EpubDiagnostic(
                d.Severity,
                d.Code,
                SanitizePackageDiagnosticMessage(d.Code, d.Message),
                EpubPackage.SanitizeEntryPath(d.EntryPath, privacySafe: true)));
        }
    }

    private static string SanitizePackageDiagnosticMessage(string code, string originalMessage) =>
        code switch
        {
            "EPUB_CONTAINER_VERSION" => "OCF container version is not '1.0'.",
            "EPUB_CONTAINER_ROOTFILE_MEDIATYPE" => $"Rootfile declares unexpected media-type instead of '{EpubConstants.PackageMediaType}'.",
            "EPUB_OPF_DUPLICATE_UNIQUE_ID" => "Multiple <dc:identifier> elements match unique-identifier.",
            "EPUB_MANIFEST_INVALID_HREF" => "Manifest item has an invalid href.",
            "EPUB_OPF_DUPLICATE_METADATA"
                or "EPUB_OPF_DUPLICATE_MANIFEST"
                or "EPUB_OPF_DUPLICATE_SPINE"
                or "EPUB_OPF_METADATA_LIMIT"
                or "EPUB_OPF_MISSING_METADATA"
                or "EPUB_OPF_MANIFEST_LIMIT"
                or "EPUB_OPF_MISSING_MANIFEST"
                or "EPUB_OPF_SPINE_LIMIT"
                or "EPUB_OPF_MISSING_SPINE" => originalMessage,
            _ => $"EPUB package diagnostic ({code}).",
        };

    private static EpubValidationResult FinalizeValidation(
        EpubPackage package,
        EpubValidationOptions opts,
        Dictionary<string, EpubManifestItem> manifestById,
        bool hasValidNavToc,
        bool hasNavTitle,
        int verifiedSignatures,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sanitizedSvgs = new Dictionary<string, SvgSanitizationReport>(StringComparer.Ordinal);
        bool requiresDownstreamCsp = false;

        // 7. Validate & sanitize XHTML5 / SVG content documents.
        if (opts.ValidateContentDocuments)
        {
            requiresDownstreamCsp = ValidateAndSanitizeContentDocuments(package, manifestById, opts, sanitizedSvgs, diagnostics, cancellationToken);
        }
        else
        {
            foreach (EpubManifestItem item in manifestById.Values)
            {
                if (IsActiveMarkupMediaType(item.MediaType))
                {
                    requiresDownstreamCsp = true;
                    break;
                }
            }
        }

        string? safeRootfilePath = EpubPackage.SanitizeEntryPath(package.RootfilePath, opts.PrivacySafeDiagnostics);
        if (requiresDownstreamCsp)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Information,
                "EPUB_CONTENT_REQUIRES_DOWNSTREAM_CSP",
                "Package contains XHTML5, MathML, or SVG content. Downstream renderers must apply HTML/SVG sanitization and a restrictive Content Security Policy (CSP).",
                safeRootfilePath));
        }

        // 8. Build EPUB Accessibility 1.1 / EU EAA report.
        EpubAccessibilityReport a11y = BuildAccessibilityReport(package.PackageDocument, hasValidNavToc, hasNavTitle, opts.RequireAccessibilityCertification);
        if (opts.RequireAccessibilityMetadata && !a11y.IsConformant)
        {
            for (int i = 0; i < a11y.MissingRequirements.Count; i++)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_A11Y_MISSING_REQUIREMENT",
                    a11y.MissingRequirements[i],
                    safeRootfilePath));
            }
        }

        return new EpubValidationResult(diagnostics, a11y, sanitizedSvgs, verifiedSignatures, requiresDownstreamCsp);
    }

    private static (Dictionary<string, EpubManifestItem> ById, EpubManifestItem? NavItem) ValidateOpf(
        EpubPackage package,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EpubPackageDocument opf = package.PackageDocument;
        bool privacySafe = opts.PrivacySafeDiagnostics;
        string? safeOpfPath = EpubPackage.SanitizeEntryPath(opf.Path, privacySafe);
        if (!opf.Version.StartsWith("3.", StringComparison.Ordinal))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_OPF_UNSUPPORTED_VERSION",
                privacySafe ? "OPF package version is not EPUB 3.x." : $"OPF package version '{opf.Version}' is not EPUB 3.x.",
                safeOpfPath));
        }

        if (string.IsNullOrWhiteSpace(opf.UniqueIdentifierId))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_OPF_MISSING_UNIQUE_ID",
                "OPF <package> is missing required 'unique-identifier' attribute.",
                safeOpfPath));
        }
        else if (string.IsNullOrWhiteSpace(opf.UniqueIdentifierValue))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_OPF_UNRESOLVED_UNIQUE_ID",
                privacySafe
                    ? "No non-empty <dc:identifier> matched unique-identifier."
                    : $"No non-empty <dc:identifier id=\"{opf.UniqueIdentifierId}\"> matched unique-identifier.",
                safeOpfPath));
        }

        int modifiedCount = 0;
        foreach (EpubMetadataProperty prop in opf.Metadata)
        {
            if (string.IsNullOrEmpty(prop.Refines) && string.Equals(prop.Name, "dcterms:modified", StringComparison.Ordinal))
            {
                modifiedCount++;
                if (modifiedCount > 1)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_OPF_DUPLICATE_MODIFIED",
                        "OPF <metadata> must not contain multiple unrefined 'dcterms:modified' entries.",
                        safeOpfPath));
                }

                if (!IsValidEpubModifiedTimestamp(prop.Value.AsSpan()))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_OPF_INVALID_MODIFIED",
                        privacySafe
                            ? "OPF 'dcterms:modified' value must match strict UTC CCYY-MM-DDThh:mm:ssZ format."
                            : $"OPF 'dcterms:modified' value '{prop.Value}' must match strict UTC CCYY-MM-DDThh:mm:ssZ format.",
                        safeOpfPath));
                }
            }
        }

        var byId = new Dictionary<string, EpubManifestItem>(StringComparer.Ordinal);
        var seenResolvedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var navItems = new List<EpubManifestItem>();

        foreach (EpubManifestItem item in opf.Manifest)
        {
            if (string.IsNullOrWhiteSpace(item.Id))
            {
                diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_MANIFEST_MISSING_ID", "Manifest <item> is missing required 'id' attribute.", safeOpfPath));
                continue;
            }

            if (!byId.TryAdd(item.Id, item))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_DUPLICATE_ID",
                    privacySafe ? "Duplicate manifest item id." : $"Duplicate manifest item id '{item.Id}'.",
                    safeOpfPath));
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.MediaType))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_MISSING_MEDIATYPE",
                    privacySafe ? "Manifest item is missing required 'media-type' attribute." : $"Manifest item '{item.Id}' is missing required 'media-type' attribute.",
                    safeOpfPath));
            }

            if (item.HasProperty("nav"))
                navItems.Add(item);

            if (string.IsNullOrEmpty(item.ResolvedPath))
                continue;

            if (EpubPathGuard.LooksLikeExternalUri(item.Href, out Uri? externalUri))
            {
                ValidateExternalUri(privacySafe ? "manifest item" : $"manifest item '{item.Id}'", item.Href, externalUri, opts.LinkPolicy, opf.Path, privacySafe, diagnostics);
                continue;
            }

            if (!seenResolvedPaths.Add(item.ResolvedPath))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_DUPLICATE_HREF",
                    privacySafe
                        ? "Manifest item resolves to a duplicate container path (exact or ASCII case collision)."
                        : $"Manifest item '{item.Id}' resolves to duplicate container path '{item.ResolvedPath}' (exact or ASCII case collision).",
                    safeOpfPath));
            }

            if (!package.EntryExists(item.ResolvedPath))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_MISSING_ENTRY",
                    privacySafe
                        ? "Manifest item references a missing archive entry."
                        : $"Manifest item '{item.Id}' references missing archive entry '{item.ResolvedPath}'.",
                    EpubPackage.SanitizeEntryPath(item.ResolvedPath, privacySafe)));
            }
        }

        // Validate fallback chains for cycles, missing targets, and bounded depth.
        foreach (EpubManifestItem item in byId.Values)
        {
            if (!string.IsNullOrEmpty(item.FallbackId))
            {
                ValidateFallbackChain(item, byId, package.Limits.MaxFallbackDepth, requireSpineCoreMediaType: false, opf.Path, privacySafe, diagnostics);
            }

            if (!string.IsNullOrEmpty(item.MediaOverlayId))
            {
                if (!byId.TryGetValue(item.MediaOverlayId, out EpubManifestItem? moItem))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_MANIFEST_MISSING_MEDIA_OVERLAY",
                        privacySafe
                            ? "Manifest item references an unknown media-overlay."
                            : $"Manifest item '{item.Id}' references unknown media-overlay '{item.MediaOverlayId}'.",
                        safeOpfPath));
                }
                else if (!string.Equals(moItem.MediaType, "application/smil+xml", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_MANIFEST_INVALID_MEDIA_OVERLAY_TYPE",
                        privacySafe
                            ? "Media-overlay item does not have media-type 'application/smil+xml'."
                            : $"Media-overlay item '{moItem.Id}' has media-type '{moItem.MediaType}' instead of 'application/smil+xml'.",
                        safeOpfPath));
                }
            }
        }

        // Validate nav document count.
        EpubManifestItem? navItem = null;
        if (navItems.Count == 0)
        {
            diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MISSING_NAV", "EPUB 3.x manifest must contain exactly one item with properties='nav'.", safeOpfPath));
        }
        else if (navItems.Count > 1)
        {
            diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_OPF_MULTIPLE_NAV", string.Create(CultureInfo.InvariantCulture, $"EPUB 3.x manifest contains {navItems.Count} items with properties='nav'; exactly one is permitted."), safeOpfPath));
            navItem = navItems[0];
        }
        else
        {
            navItem = navItems[0];
            if (!string.Equals(navItem.MediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_NAV_INVALID_MEDIATYPE",
                    privacySafe
                        ? "Navigation document must have media-type 'application/xhtml+xml'."
                        : $"Navigation document '{navItem.Id}' must have media-type 'application/xhtml+xml'.",
                    EpubPackage.SanitizeEntryPath(navItem.ResolvedPath, privacySafe)));
            }
        }

        // Validate spine.
        if (opf.Spine.Count == 0)
        {
            diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_SPINE_EMPTY", "OPF <spine> must contain at least one <itemref>.", safeOpfPath));
        }

        var seenSpineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (EpubSpineItem spineItem in opf.Spine)
        {
            if (string.IsNullOrWhiteSpace(spineItem.IdRef))
            {
                diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_SPINE_MISSING_IDREF", "Spine <itemref> is missing required 'idref' attribute.", safeOpfPath));
                continue;
            }

            if (!seenSpineIds.Add(spineItem.IdRef))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SPINE_DUPLICATE_IDREF",
                    privacySafe ? "Duplicate spine idref." : $"Duplicate spine idref '{spineItem.IdRef}'.",
                    safeOpfPath));
                continue;
            }

            if (!byId.TryGetValue(spineItem.IdRef, out EpubManifestItem? target))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SPINE_UNKNOWN_IDREF",
                    privacySafe ? "Spine idref does not match any manifest item." : $"Spine idref '{spineItem.IdRef}' does not match any manifest item.",
                    safeOpfPath));
                continue;
            }

            if (!SpineCoreMediaTypes.Contains(target.MediaType))
            {
                ValidateFallbackChain(target, byId, package.Limits.MaxFallbackDepth, requireSpineCoreMediaType: true, opf.Path, privacySafe, diagnostics);
            }
        }

        return (byId, navItem);
    }

    private static void ValidateFallbackChain(
        EpubManifestItem start,
        Dictionary<string, EpubManifestItem> byId,
        int maxDepth,
        bool requireSpineCoreMediaType,
        string opfPath,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics)
    {
        string? safeOpfPath = EpubPackage.SanitizeEntryPath(opfPath, privacySafe);
        var visited = new HashSet<string>(StringComparer.Ordinal) { start.Id };
        EpubManifestItem current = start;
        int depth = 0;

        while (!string.IsNullOrEmpty(current.FallbackId))
        {
            depth++;
            if (depth > maxDepth)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_FALLBACK_DEPTH",
                    privacySafe
                        ? string.Create(CultureInfo.InvariantCulture, $"Fallback chain exceeded MaxFallbackDepth ({maxDepth}).")
                        : string.Create(CultureInfo.InvariantCulture, $"Fallback chain starting at '{start.Id}' exceeded MaxFallbackDepth ({maxDepth})."),
                    safeOpfPath));
                return;
            }

            if (!visited.Add(current.FallbackId))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_FALLBACK_CYCLE",
                    privacySafe
                        ? "Fallback cycle detected in manifest."
                        : $"Fallback cycle detected involving manifest item '{current.FallbackId}'.",
                    safeOpfPath));
                return;
            }

            if (!byId.TryGetValue(current.FallbackId, out EpubManifestItem? next))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_MANIFEST_MISSING_FALLBACK",
                    privacySafe
                        ? "Manifest item references an unknown fallback."
                        : $"Manifest item '{current.Id}' references unknown fallback '{current.FallbackId}'.",
                    safeOpfPath));
                return;
            }

            current = next;
        }

        if (requireSpineCoreMediaType && !SpineCoreMediaTypes.Contains(current.MediaType))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SPINE_NON_CORE_MEDIATYPE",
                privacySafe
                    ? "Spine item does not fall back to a spine core media type (application/xhtml+xml or image/svg+xml)."
                    : $"Spine item '{start.Id}' (media-type '{start.MediaType}') does not fall back to a spine core media type (application/xhtml+xml or image/svg+xml).",
                safeOpfPath));
        }
        else if (!requireSpineCoreMediaType && !CoreMediaTypes.Contains(current.MediaType))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Warning,
                "EPUB_MANIFEST_NON_CORE_FALLBACK_END",
                privacySafe
                    ? "Manifest fallback chain ends at a non-core media type."
                    : $"Fallback chain for '{start.Id}' ends at non-core media type '{current.MediaType}'.",
                safeOpfPath));
        }
    }

    private static (bool HasValidNavToc, bool HasNavTitle) ValidateNavigationDocument(
        EpubPackage package,
        EpubManifestItem? navItem,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (navItem is null || string.IsNullOrEmpty(navItem.ResolvedPath) || !package.EntryExists(navItem.ResolvedPath))
            return (false, false);

        bool privacySafe = opts.PrivacySafeDiagnostics;
        string? safeNavPath = EpubPackage.SanitizeEntryPath(navItem.ResolvedPath, privacySafe);
        XmlDocument doc;
        try
        {
            doc = package.ReadXmlDocument(navItem.ResolvedPath, privacySafe);
        }
        catch (EpubException ex)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_NAV_INVALID_XML",
                privacySafe ? "Navigation document contains malformed or prohibited XML." : ex.Message,
                safeNavPath));
            return (false, false);
        }

        using (doc)
        {
            ValidateXmlStylesheetInstructions(doc, navItem.ResolvedPath, package, opts.LinkPolicy, privacySafe, diagnostics);
            XmlElementView root = doc.RootElement;
            if (!root.LocalNameEquals("html"u8) || !root.NamespaceUriEquals(EpubConstants.XhtmlNamespace))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_NAV_INVALID_ROOT",
                    $"Navigation document root must be <html xmlns='{EpubConstants.XhtmlNamespace}'>.",
                    safeNavPath));
                return (false, false);
            }

            bool hasTitle = false;
            bool hasToc = false;
            int navLinks = 0;
            string navDir = EpubPathGuard.GetDirectory(navItem.ResolvedPath);

            foreach (XmlElementView el in root.EnumerateDescendants())
            {
                if (el.NamespaceUriEquals(EpubConstants.XhtmlNamespace) && el.LocalNameEquals("title"u8))
                {
                    if (!string.IsNullOrWhiteSpace(el.GetInnerText()))
                        hasTitle = true;
                }

                if (el.NamespaceUriEquals(EpubConstants.XhtmlNamespace) && el.LocalNameEquals("nav"u8))
                {
                    string? epubType = el.GetAttribute("type", EpubConstants.EpubOpsNamespace);
                    if (HasToken(epubType, "toc"))
                    {
                        hasToc = true;
                        bool hasList = false;
                        foreach (XmlElementView desc in el.EnumerateDescendants())
                        {
                            if (desc.NamespaceUriEquals(EpubConstants.XhtmlNamespace) && desc.LocalNameEquals("ol"u8))
                                hasList = true;

                            if (desc.NamespaceUriEquals(EpubConstants.XhtmlNamespace) && desc.LocalNameEquals("a"u8))
                            {
                                navLinks++;
                                if (navLinks > package.Limits.MaxNavItems)
                                {
                                    diagnostics.Add(new EpubDiagnostic(
                                        EpubSeverity.Error,
                                        "EPUB_NAV_LIMIT",
                                        string.Create(CultureInfo.InvariantCulture, $"Navigation links exceeded MaxNavItems ({package.Limits.MaxNavItems})."),
                                        safeNavPath));
                                    return (hasToc && hasList, hasTitle);
                                }

                                string? href = desc.GetAttribute("href");
                                ValidateReferenceLink("nav TOC link", href, navDir, allowFragmentOnly: true, package, opts.LinkPolicy, navItem.ResolvedPath, privacySafe, diagnostics);
                            }
                        }

                        if (!hasList)
                        {
                            diagnostics.Add(new EpubDiagnostic(
                                EpubSeverity.Error,
                                "EPUB_NAV_MISSING_OL",
                                "Navigation <nav epub:type=\"toc\"> must contain an <ol> list.",
                                safeNavPath));
                            hasToc = false;
                        }
                    }
                }
            }

            if (!hasToc)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_NAV_MISSING_TOC",
                    "Navigation document is missing <nav epub:type=\"toc\"> with an <ol> list.",
                    safeNavPath));
            }

            return (hasToc, hasTitle);
        }
    }

    private static void ValidateMediaOverlays(
        EpubPackage package,
        Dictionary<string, EpubManifestItem> manifestById,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        bool privacySafe = opts.PrivacySafeDiagnostics;
        foreach (EpubManifestItem item in manifestById.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(item.MediaType, "application/smil+xml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrEmpty(item.ResolvedPath) || !package.EntryExists(item.ResolvedPath))
                continue;

            string? safeSmilPath = EpubPackage.SanitizeEntryPath(item.ResolvedPath, privacySafe);
            XmlDocument doc;
            try
            {
                doc = package.ReadXmlDocument(item.ResolvedPath, privacySafe);
            }
            catch (EpubException ex)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SMIL_INVALID_XML",
                    privacySafe ? "SMIL Media Overlay document contains malformed or prohibited XML." : ex.Message,
                    safeSmilPath));
                continue;
            }

            using (doc)
            {
                ValidateXmlStylesheetInstructions(doc, item.ResolvedPath, package, opts.LinkPolicy, privacySafe, diagnostics);
                XmlElementView root = doc.RootElement;
                if (!root.LocalNameEquals("smil"u8) || !root.NamespaceUriEquals(EpubConstants.SmilNamespace))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_SMIL_INVALID_ROOT",
                        $"SMIL root must be <smil xmlns='{EpubConstants.SmilNamespace}'>.",
                        safeSmilPath));
                    continue;
                }

                string? version = root.GetAttribute("version");
                if (!string.Equals(version, "3.0", StringComparison.Ordinal))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_SMIL_INVALID_VERSION",
                        privacySafe
                            ? "SMIL version is not '3.0'."
                            : $"SMIL version is '{version ?? "<missing>"}'; expected '3.0'.",
                        safeSmilPath));
                }

                string smilDir = EpubPathGuard.GetDirectory(item.ResolvedPath);
                int nodeCount = 0;
                foreach (XmlElementView el in root.EnumerateDescendants(includeSelf: false))
                {
                    nodeCount++;
                    if (nodeCount > package.Limits.MaxSmilNodes)
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SMIL_LIMIT",
                            string.Create(CultureInfo.InvariantCulture, $"SMIL element count exceeded MaxSmilNodes ({package.Limits.MaxSmilNodes})."),
                            safeSmilPath));
                        break;
                    }

                    string? textRef = el.GetAttribute("textref", EpubConstants.EpubOpsNamespace);
                    if (!string.IsNullOrEmpty(textRef))
                    {
                        ValidateReferenceLink("SMIL epub:textref", textRef, smilDir, allowFragmentOnly: false, package, opts.LinkPolicy, item.ResolvedPath, privacySafe, diagnostics);
                    }

                    if (el.NamespaceUriEquals(EpubConstants.SmilNamespace) &&
                        (el.LocalNameEquals("text"u8) || el.LocalNameEquals("audio"u8)))
                    {
                        if (el.LocalNameEquals("audio"u8))
                        {
                            ValidateSmilAudioClipTimes(el, item.ResolvedPath, privacySafe, diagnostics);
                        }

                        string? src = el.GetAttribute("src");
                        if (string.IsNullOrWhiteSpace(src))
                        {
                            diagnostics.Add(new EpubDiagnostic(
                                EpubSeverity.Error,
                                "EPUB_SMIL_MISSING_SRC",
                                $"SMIL <{el.LocalName}> element is missing required 'src' attribute.",
                                safeSmilPath));
                            continue;
                        }

                        ValidateReferenceLink($"SMIL <{el.LocalName}> src", src, smilDir, allowFragmentOnly: false, package, opts.LinkPolicy, item.ResolvedPath, privacySafe, diagnostics);
                    }
                }
            }
        }
    }

    private static bool IsValidEpubModifiedTimestamp(ReadOnlySpan<char> value)
    {
        if (value.Length != 20 ||
            value[4] != '-' || value[7] != '-' || value[10] != 'T' ||
            value[13] != ':' || value[16] != ':' || value[19] != 'Z')
        {
            return false;
        }

        return TryParseFixedDigits(value, 0, 4, out int year) && year >= 1 &&
               TryParseFixedDigits(value, 5, 2, out int month) && month is >= 1 and <= 12 &&
               TryParseFixedDigits(value, 8, 2, out int day) && day >= 1 && day <= DateTime.DaysInMonth(year, month) &&
               TryParseFixedDigits(value, 11, 2, out int hour) && hour <= 23 &&
               TryParseFixedDigits(value, 14, 2, out int minute) && minute <= 59 &&
               TryParseFixedDigits(value, 17, 2, out int second) && second <= 59;
    }

    private static void ValidateSmilAudioClipTimes(XmlElementView audioEl, string smilPath, bool privacySafe, List<EpubDiagnostic> diagnostics)
    {
        string? safeSmilPath = EpubPackage.SanitizeEntryPath(smilPath, privacySafe);
        string? clipBeginRaw = audioEl.GetAttribute("clipBegin");
        string? clipEndRaw = audioEl.GetAttribute("clipEnd");
        SmilClockValue? beginVal = null;
        SmilClockValue? endVal = null;

        if (clipBeginRaw is not null)
        {
            if (TryParseSmilClockValue(clipBeginRaw.AsSpan(), out SmilClockValue parsedBegin))
                beginVal = parsedBegin;
            else
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SMIL_INVALID_CLIP_TIME",
                    privacySafe ? "Invalid SMIL audio clipBegin value." : $"Invalid SMIL audio clipBegin '{clipBeginRaw}'.",
                    safeSmilPath));
        }

        if (clipEndRaw is not null)
        {
            if (TryParseSmilClockValue(clipEndRaw.AsSpan(), out SmilClockValue parsedEnd))
                endVal = parsedEnd;
            else
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SMIL_INVALID_CLIP_TIME",
                    privacySafe ? "Invalid SMIL audio clipEnd value." : $"Invalid SMIL audio clipEnd '{clipEndRaw}'.",
                    safeSmilPath));
        }

        if (beginVal is { } b && endVal is { } e && SmilClockValue.CompareValues(e, b) <= 0)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SMIL_INVALID_CLIP_TIME",
                privacySafe
                    ? "SMIL audio clipEnd must be strictly greater than clipBegin."
                    : $"SMIL audio clipEnd '{clipEndRaw}' must be strictly greater than clipBegin '{clipBeginRaw}'.",
                safeSmilPath));
        }
    }

    private static bool TryParseSmilClockValue(ReadOnlySpan<char> value, out SmilClockValue clock)
    {
        clock = default;
        if (value.IsEmpty || value.Length > 128)
            return false;

        int firstColon = value.IndexOf(':');
        if (firstColon >= 0)
        {
            // Full clock: h+:mm:ss[.f+] or Partial clock: mm:ss[.f+]
            ReadOnlySpan<char> afterFirst = value[(firstColon + 1)..];
            int secondColon = afterFirst.IndexOf(':');
            int minutes;
            ReadOnlySpan<char> secPart;

            if (secondColon >= 0)
            {
                ReadOnlySpan<char> hPart = value[..firstColon];
                ReadOnlySpan<char> mPart = afterFirst[..secondColon];
                secPart = afterFirst[(secondColon + 1)..];
                if (hPart.IsEmpty || !TryParseBigDigits(hPart, out BigInteger hBig) ||
                    mPart.Length != 2 || !TryParseFixedDigits(mPart, 0, 2, out minutes) || minutes >= 60)
                {
                    return false;
                }

                if (!TryParseClockSeconds(secPart, out int seconds, out ReadOnlySpan<char> fracDigits))
                    return false;

                BigInteger totalWhole = (hBig * 3600) + (minutes * 60) + seconds;
                clock = FromWholeAndFraction(totalWhole, fracDigits, multiplier: 1, extraScale: 0);
                return true;
            }

            ReadOnlySpan<char> partialMinPart = value[..firstColon];
            secPart = afterFirst;
            if (partialMinPart.Length != 2 || !TryParseFixedDigits(partialMinPart, 0, 2, out minutes) || minutes >= 60 ||
                !TryParseClockSeconds(secPart, out int partialSeconds, out ReadOnlySpan<char> partialFracDigits))
            {
                return false;
            }

            BigInteger partialWhole = (minutes * 60) + partialSeconds;
            clock = FromWholeAndFraction(partialWhole, partialFracDigits, multiplier: 1, extraScale: 0);
            return true;
        }

        // Timecount value: digit+(.digit+)?(h|min|s|ms)
        int multiplier;
        int extraScale = 0;
        ReadOnlySpan<char> numPart;
        if (value.EndsWith("min", StringComparison.Ordinal))
        {
            multiplier = 60;
            numPart = value[..^3];
        }
        else if (value.EndsWith("ms", StringComparison.Ordinal))
        {
            multiplier = 1;
            extraScale = 3;
            numPart = value[..^2];
        }
        else if (value[^1] == 'h')
        {
            multiplier = 3600;
            numPart = value[..^1];
        }
        else if (value[^1] == 's')
        {
            multiplier = 1;
            numPart = value[..^1];
        }
        else
        {
            return false;
        }

        if (numPart.IsEmpty)
            return false;

        int dot = numPart.IndexOf('.');
        ReadOnlySpan<char> intSpan = dot >= 0 ? numPart[..dot] : numPart;
        ReadOnlySpan<char> fracSpan = dot >= 0 ? numPart[(dot + 1)..] : default;
        if (intSpan.IsEmpty || !TryParseBigDigits(intSpan, out BigInteger whole))
            return false;
        if (dot >= 0 && (fracSpan.IsEmpty || !AreAsciiDigits(fracSpan)))
            return false;

        clock = FromWholeAndFraction(whole, fracSpan, multiplier, extraScale);
        return true;
    }

    private static bool TryParseClockSeconds(ReadOnlySpan<char> secPart, out int seconds, out ReadOnlySpan<char> fracDigits)
    {
        seconds = 0;
        fracDigits = default;
        if (secPart.Length < 2 || !TryParseFixedDigits(secPart, 0, 2, out seconds) || seconds >= 60)
            return false;
        if (secPart.Length == 2)
            return true;
        if (secPart[2] != '.' || secPart.Length == 3)
            return false;
        fracDigits = secPart[3..];
        return AreAsciiDigits(fracDigits);
    }

    private static SmilClockValue FromWholeAndFraction(BigInteger whole, ReadOnlySpan<char> fracDigits, int multiplier, int extraScale)
    {
        BigInteger scaled = whole;
        int scale = extraScale;
        if (!fracDigits.IsEmpty)
        {
            if (!TryParseBigDigits(fracDigits, out BigInteger fracVal))
                throw new FormatException("Invalid fractional digits in SMIL clock value.");
            scaled = (scaled * BigInteger.Pow(10, fracDigits.Length)) + fracVal;
            scale += fracDigits.Length;
        }
        if (multiplier != 1)
            scaled *= multiplier;
        return new SmilClockValue(scaled, scale);
    }

    private static bool AreAsciiDigits(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if ((uint)(span[i] - '0') > 9)
                return false;
        }
        return true;
    }

    private static bool TryParseBigDigits(ReadOnlySpan<char> span, out BigInteger value)
    {
        value = BigInteger.Zero;
        for (int i = 0; i < span.Length; i++)
        {
            int d = span[i] - '0';
            if ((uint)d > 9)
            {
                value = BigInteger.Zero;
                return false;
            }
            value = (value * 10) + d;
        }
        return true;
    }

    private static bool TryParseFixedDigits(ReadOnlySpan<char> span, int start, int length, out int value)
    {
        int result = 0;
        for (int i = 0; i < length; i++)
        {
            int d = span[start + i] - '0';
            if ((uint)d > 9)
            {
                value = 0;
                return false;
            }
            result = (result * 10) + d;
        }
        value = result;
        return true;
    }

    private readonly struct SmilClockValue(BigInteger scaled, int scale)
    {
        public readonly BigInteger Scaled = scaled;
        public readonly int Scale = scale;

        public static int CompareValues(SmilClockValue left, SmilClockValue right)
        {
            if (left.Scale == right.Scale)
                return left.Scaled.CompareTo(right.Scaled);
            if (left.Scale < right.Scale)
                return (left.Scaled * BigInteger.Pow(10, right.Scale - left.Scale)).CompareTo(right.Scaled);
            return left.Scaled.CompareTo(right.Scaled * BigInteger.Pow(10, left.Scale - right.Scale));
        }
    }

    private static void ValidateEncryptionXml(
        EpubPackage package,
        Dictionary<string, EpubManifestItem> manifestById,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!package.EntryExists(EpubConstants.EncryptionPath))
            return;

        bool privacySafe = opts.PrivacySafeDiagnostics;
        XmlDocument doc;
        try
        {
            doc = package.ReadXmlDocument(EpubConstants.EncryptionPath, privacySafe);
        }
        catch (EpubException ex)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_ENC_INVALID_XML",
                privacySafe ? "META-INF/encryption.xml contains malformed or prohibited XML." : ex.Message,
                EpubConstants.EncryptionPath));
            return;
        }

        using (doc)
        {
            ValidateXmlStylesheetInstructions(doc, EpubConstants.EncryptionPath, package, opts.LinkPolicy, privacySafe, diagnostics);
            XmlElementView root = doc.RootElement;
            if (!root.LocalNameEquals("encryption"u8) || !root.NamespaceUriEquals(EpubConstants.ContainerNamespace))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_ENC_INVALID_ROOT",
                    $"Expected <encryption xmlns='{EpubConstants.ContainerNamespace}'>.",
                    EpubConstants.EncryptionPath));
                return;
            }

            var seenCipherRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int encCount = 0;

            foreach (XmlElementView el in root.EnumerateDescendants())
            {
                if (!el.NamespaceUriEquals(EpubConstants.XmlEncNamespace) || !el.LocalNameEquals("EncryptedData"u8))
                    continue;

                encCount++;
                if (encCount > package.Limits.MaxEncryptedDataEntries)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_ENC_LIMIT",
                        string.Create(CultureInfo.InvariantCulture, $"EncryptedData count exceeded MaxEncryptedDataEntries ({package.Limits.MaxEncryptedDataEntries})."),
                        EpubConstants.EncryptionPath));
                    return;
                }

                var directEncMethods = new List<string>(1);
                var cipherRefs = new List<string>(1);

                foreach (XmlElementView sub in el.EnumerateDescendants())
                {
                    if (sub.LocalNameEquals("EncryptionMethod"u8) &&
                        (sub.NamespaceUriEquals(EpubConstants.XmlEncNamespace) || sub.NamespaceUriEquals(EpubConstants.XmlEnc11Namespace)))
                    {
                        string? alg = sub.GetAttribute("Algorithm");
                        if (sub.Parent is { } parent &&
                            parent.NamespaceUriEquals(EpubConstants.XmlEncNamespace) &&
                            parent.LocalNameEquals("EncryptedData"u8))
                        {
                            directEncMethods.Add(alg ?? string.Empty);
                        }
                        else if (!string.IsNullOrEmpty(alg))
                        {
                            CheckAlgorithmUri(alg, "key encryption", EpubConstants.EncryptionPath, isFontObfuscationAllowed: false, privacySafe, diagnostics);
                        }
                    }
                    else if (sub.LocalNameEquals("DigestMethod"u8) &&
                             (sub.NamespaceUriEquals(EpubConstants.XmlDsigNamespace) || sub.NamespaceUriEquals(EpubConstants.XmlEncNamespace)))
                    {
                        string? alg = sub.GetAttribute("Algorithm");
                        if (!string.IsNullOrEmpty(alg))
                            CheckAlgorithmUri(alg, "encryption digest", EpubConstants.EncryptionPath, isFontObfuscationAllowed: false, privacySafe, diagnostics);
                    }
                    else if (sub.LocalNameEquals("CipherReference"u8) && sub.NamespaceUriEquals(EpubConstants.XmlEncNamespace))
                    {
                        cipherRefs.Add(sub.GetAttribute("URI") ?? string.Empty);
                    }
                }

                if (cipherRefs.Count == 0)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_ENC_MISSING_CIPHER_REF",
                        "EncryptedData is missing required CipherReference/@URI.",
                        EpubConstants.EncryptionPath));
                }
                else if (cipherRefs.Count > 1)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_ENC_DUPLICATE_CIPHER_REF",
                        "EncryptedData contains multiple CipherReference elements.",
                        EpubConstants.EncryptionPath));
                }

                string? primaryTargetPath = null;
                bool anyValidNonForbiddenTarget = false;
                for (int i = 0; i < cipherRefs.Count; i++)
                {
                    string cipherRefUri = cipherRefs[i];
                    if (string.IsNullOrWhiteSpace(cipherRefUri))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_ENC_MISSING_CIPHER_REF",
                            "EncryptedData is missing required CipherReference/@URI.",
                            EpubConstants.EncryptionPath));
                        continue;
                    }

                    if (!EpubPathGuard.TryNormalizeContainerPath(cipherRefUri, package.Limits.ZipLimits.MaxPathLength, out string? targetPath, out string? reason))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_ENC_INVALID_TARGET",
                            privacySafe
                                ? "EncryptedData CipherReference URI is invalid."
                                : $"EncryptedData CipherReference '{cipherRefUri}' is invalid: {reason}",
                            EpubConstants.EncryptionPath));
                        continue;
                    }

                    if (!seenCipherRefs.Add(targetPath))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_ENC_DUPLICATE_TARGET",
                            privacySafe
                                ? "Duplicate EncryptedData descriptor targeting the same archive entry."
                                : $"Duplicate EncryptedData descriptor targeting '{targetPath}'.",
                            EpubConstants.EncryptionPath));
                    }

                    // Never decrypt or allow encryption descriptors targeting OCF metadata files.
                    if (EpubPathGuard.IsForbiddenEncryptionTarget(targetPath))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_ENC_FORBIDDEN_TARGET",
                            privacySafe
                                ? "Forbidden encryption descriptor targeting an OCF control file. mimetype, META-INF/container.xml, and META-INF/encryption.xml must never be encrypted or decrypted."
                                : $"Forbidden encryption descriptor targeting OCF control file '{targetPath}'. mimetype, META-INF/container.xml, and META-INF/encryption.xml must never be encrypted or decrypted.",
                            privacySafe ? EpubConstants.EncryptionPath : targetPath));
                        continue;
                    }

                    primaryTargetPath ??= targetPath;
                    anyValidNonForbiddenTarget = true;
                }

                string algReportTarget = primaryTargetPath ?? EpubConstants.EncryptionPath;
                string algEntryPath = privacySafe ? EpubConstants.EncryptionPath : algReportTarget;
                if (directEncMethods.Count == 0)
                {
                    if (anyValidNonForbiddenTarget)
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_ENC_MISSING_ALGORITHM",
                            privacySafe
                                ? "EncryptedData is missing EncryptionMethod/@Algorithm."
                                : $"EncryptedData targeting '{algReportTarget}' is missing EncryptionMethod/@Algorithm.",
                            algEntryPath));
                    }
                    continue;
                }

                if (directEncMethods.Count > 1)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_ENC_DUPLICATE_ALGORITHM",
                        privacySafe
                            ? "EncryptedData contains multiple direct EncryptionMethod elements."
                            : $"EncryptedData targeting '{algReportTarget}' contains multiple direct EncryptionMethod elements.",
                        algEntryPath));

                    for (int i = 0; i < directEncMethods.Count; i++)
                    {
                        CheckAlgorithmUri(directEncMethods[i], "content encryption", algEntryPath, isFontObfuscationAllowed: false, privacySafe, diagnostics);
                    }
                    continue;
                }

                string encMethodUri = directEncMethods[0];
                if (string.IsNullOrEmpty(encMethodUri))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_ENC_MISSING_ALGORITHM",
                        privacySafe
                            ? "EncryptedData is missing EncryptionMethod/@Algorithm."
                            : $"EncryptedData targeting '{algReportTarget}' is missing EncryptionMethod/@Algorithm.",
                        algEntryPath));
                    continue;
                }

                if (anyValidNonForbiddenTarget &&
                    (string.Equals(encMethodUri, EpubFontDeobfuscator.IdpfAlgorithmUri, StringComparison.Ordinal) ||
                     string.Equals(encMethodUri, EpubFontDeobfuscator.AdobeAlgorithmUri, StringComparison.Ordinal)))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Information,
                        "EPUB_FONT_OBFUSCATION_DETECTED",
                        privacySafe
                            ? $"EncryptedData entry uses non-cryptographic font obfuscation ({encMethodUri}). This is reversible de-obfuscation masking, not encryption."
                            : $"Entry '{algReportTarget}' uses non-cryptographic font obfuscation ({encMethodUri}). This is reversible de-obfuscation masking, not encryption.",
                        algEntryPath));
                    if (!IsManifestFontItem(algReportTarget, manifestById))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Warning,
                            "EPUB_FONT_OBFUSCATION_NON_FONT",
                            privacySafe
                                ? $"Non-cryptographic font obfuscation ({encMethodUri}) was applied to an entry that does not have a font media type in the manifest."
                                : $"Non-cryptographic font obfuscation ({encMethodUri}) was applied to '{algReportTarget}', which does not have a font media type in the manifest.",
                            algEntryPath));
                    }
                    continue;
                }

                CheckAlgorithmUri(encMethodUri, "content encryption", algEntryPath, isFontObfuscationAllowed: false, privacySafe, diagnostics);
            }
        }
    }

    private static int ValidateSignaturesXml(
        EpubPackage package,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics)
    {
        if (!TryOpenSignaturesDocument(package, opts.PrivacySafeDiagnostics, diagnostics, out XmlDocument? doc))
            return 0;

        using (doc!)
        {
            ValidateXmlStylesheetInstructions(doc!, EpubConstants.SignaturesPath, package, opts.LinkPolicy, opts.PrivacySafeDiagnostics, diagnostics);
            XmlSignatureProfile profile = opts.SignatureProfile ?? DefaultSignatureProfile;
            int sigCount = 0;
            int verifiedCount = 0;

            foreach (XmlElementView sig in doc!.RootElement.EnumerateElements())
            {
                if (!sig.NamespaceUriEquals(EpubConstants.XmlDsigNamespace) || !sig.LocalNameEquals("Signature"u8))
                    continue;

                sigCount++;
                if (sigCount > package.Limits.MaxSignatures)
                {
                    AddSignatureLimitDiagnostic(package, diagnostics);
                    return verifiedCount;
                }

                if (!TryPrepareSignature(sig, sigCount, package, opts, profile, diagnostics, out byte[]? signatureUtf8, out List<XmlDetachedResource>? boundResources, CancellationToken.None))
                    continue;

                try
                {
                    var verifyOptions = new XmlVerificationOptions { Profile = profile };
                    using VerifiedXmlSignatureBundle verified = XmlStreamingSignature.VerifyDetached(
                        signatureUtf8!,
                        boundResources!,
                        opts.SignerTrustPolicy!,
                        verifyOptions);
                    verifiedCount++;
                }
                catch (XmlSecurityException ex)
                {
                    AddSignatureVerificationFailedDiagnostic(sigCount, ex, opts.PrivacySafeDiagnostics, diagnostics);
                }
            }

            if (sigCount == 0)
                AddEmptySignaturesDiagnostic(diagnostics);

            return verifiedCount;
        }
    }

    private static async ValueTask<int> ValidateSignaturesXmlAsync(
        EpubPackage package,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (!TryOpenSignaturesDocument(package, opts.PrivacySafeDiagnostics, diagnostics, out XmlDocument? doc))
            return 0;

        using (doc!)
        {
            ValidateXmlStylesheetInstructions(doc!, EpubConstants.SignaturesPath, package, opts.LinkPolicy, opts.PrivacySafeDiagnostics, diagnostics);
            XmlSignatureProfile profile = opts.SignatureProfile ?? DefaultSignatureProfile;
            int sigCount = 0;
            int verifiedCount = 0;

            foreach (XmlElementView sig in doc!.RootElement.EnumerateElements())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!sig.NamespaceUriEquals(EpubConstants.XmlDsigNamespace) || !sig.LocalNameEquals("Signature"u8))
                    continue;

                sigCount++;
                if (sigCount > package.Limits.MaxSignatures)
                {
                    AddSignatureLimitDiagnostic(package, diagnostics);
                    return verifiedCount;
                }

                if (!TryPrepareSignature(sig, sigCount, package, opts, profile, diagnostics, out byte[]? signatureUtf8, out List<XmlDetachedResource>? boundResources, cancellationToken))
                    continue;

                try
                {
                    var verifyOptions = new XmlVerificationOptions { Profile = profile };
                    using VerifiedXmlSignatureBundle verified = await XmlStreamingSignature.VerifyDetachedAsync(
                        signatureUtf8!,
                        boundResources!,
                        opts.SignerTrustPolicy!,
                        verifyOptions,
                        cancellationToken).ConfigureAwait(false);
                    verifiedCount++;
                }
                catch (XmlSecurityException ex)
                {
                    AddSignatureVerificationFailedDiagnostic(sigCount, ex, opts.PrivacySafeDiagnostics, diagnostics);
                }
            }

            if (sigCount == 0)
                AddEmptySignaturesDiagnostic(diagnostics);

            return verifiedCount;
        }
    }

    private static bool TryOpenSignaturesDocument(
        EpubPackage package,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics,
        out XmlDocument? doc)
    {
        doc = null;
        if (!package.EntryExists(EpubConstants.SignaturesPath))
            return false;

        XmlDocument parsed;
        try
        {
            parsed = package.ReadXmlDocument(EpubConstants.SignaturesPath, privacySafe);
        }
        catch (EpubException ex)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SIG_INVALID_XML",
                privacySafe ? "META-INF/signatures.xml contains malformed or prohibited XML." : ex.Message,
                EpubConstants.SignaturesPath));
            return false;
        }

        XmlElementView root = parsed.RootElement;
        if (!root.LocalNameEquals("signatures"u8) || !root.NamespaceUriEquals(EpubConstants.ContainerNamespace))
        {
            parsed.Dispose();
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SIG_INVALID_ROOT",
                $"Expected <signatures xmlns='{EpubConstants.ContainerNamespace}'>.",
                EpubConstants.SignaturesPath));
            return false;
        }

        doc = parsed;
        return true;
    }

    private static void AddSignatureLimitDiagnostic(EpubPackage package, List<EpubDiagnostic> diagnostics) =>
        diagnostics.Add(new EpubDiagnostic(
            EpubSeverity.Error,
            "EPUB_SIG_LIMIT",
            string.Create(CultureInfo.InvariantCulture, $"Signature count exceeded MaxSignatures ({package.Limits.MaxSignatures})."),
            EpubConstants.SignaturesPath));

    private static void AddSignatureVerificationFailedDiagnostic(int sigCount, XmlSecurityException ex, bool privacySafe, List<EpubDiagnostic> diagnostics) =>
        diagnostics.Add(new EpubDiagnostic(
            EpubSeverity.Error,
            "EPUB_SIG_VERIFICATION_FAILED",
            privacySafe
                ? string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} failed cryptographic verification ({ex.FailureCode}).")
                : string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} failed cryptographic verification ({ex.FailureCode}): {ex.Message}"),
            EpubConstants.SignaturesPath));

    private static void AddEmptySignaturesDiagnostic(List<EpubDiagnostic> diagnostics) =>
        diagnostics.Add(new EpubDiagnostic(
            EpubSeverity.Error,
            "EPUB_SIG_EMPTY_CONTAINER",
            "META-INF/signatures.xml contains zero <ds:Signature> elements.",
            EpubConstants.SignaturesPath));

    private static bool TryPrepareSignature(
        XmlElementView sig,
        int sigCount,
        EpubPackage package,
        EpubValidationOptions opts,
        XmlSignatureProfile profile,
        List<EpubDiagnostic> diagnostics,
        out byte[]? signatureUtf8,
        out List<XmlDetachedResource>? boundResources,
        CancellationToken cancellationToken)
    {
        signatureUtf8 = null;
        boundResources = null;

        bool privacySafe = opts.PrivacySafeDiagnostics;
        bool algValid = true;
        var refUris = new List<string>();
        var seenRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (XmlElementView sub in sig.EnumerateDescendants())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sub.NamespaceUriEquals(EpubConstants.XmlDsigNamespace))
            {
                if (sub.LocalNameEquals("SignatureMethod"u8))
                {
                    string? alg = sub.GetAttribute("Algorithm");
                    if (!CheckAlgorithmUri(alg, "signature", EpubConstants.SignaturesPath, isFontObfuscationAllowed: false, privacySafe, diagnostics, profile))
                        algValid = false;
                }
                else if (sub.LocalNameEquals("DigestMethod"u8))
                {
                    string? alg = sub.GetAttribute("Algorithm");
                    if (!CheckAlgorithmUri(alg, "digest", EpubConstants.SignaturesPath, isFontObfuscationAllowed: false, privacySafe, diagnostics, profile))
                        algValid = false;
                }
                else if (sub.LocalNameEquals("CanonicalizationMethod"u8))
                {
                    string? alg = sub.GetAttribute("Algorithm");
                    if (string.IsNullOrEmpty(alg) || !profile.IsCanonicalizationAlgorithmAllowed(alg, out _))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_UNSUPPORTED_ALGORITHM",
                            privacySafe
                                ? $"Canonicalization algorithm is not permitted by profile '{profile.Name}'."
                                : $"Canonicalization algorithm '{alg ?? "<missing>"}' is not permitted by profile '{profile.Name}'.",
                            EpubConstants.SignaturesPath));
                        algValid = false;
                    }
                }
                else if (sub.LocalNameEquals("Transform"u8))
                {
                    string? alg = sub.GetAttribute("Algorithm");
                    if (!string.IsNullOrEmpty(alg) && IsLegacyOrWeakAlgorithmUri(alg))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_DRM_LEGACY_ALGORITHM_REJECTED",
                            privacySafe
                                ? "Legacy or weak transform algorithm is rejected fail-closed."
                                : $"Legacy or weak transform algorithm '{alg}' is rejected fail-closed.",
                            EpubConstants.SignaturesPath));
                        algValid = false;
                    }
                }
                else if (sub.LocalNameEquals("Reference"u8))
                {
                    string? uri = sub.GetAttribute("URI");
                    if (string.IsNullOrEmpty(uri))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_EMPTY_REFERENCE",
                            "XMLDSig <Reference> in META-INF/signatures.xml is missing a non-empty URI.",
                            EpubConstants.SignaturesPath));
                        algValid = false;
                        continue;
                    }

                    if (!EpubPathGuard.TryNormalizeContainerPath(uri, package.Limits.ZipLimits.MaxPathLength, out string? norm, out string? reason))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_INVALID_REFERENCE",
                            privacySafe
                                ? "XMLDSig reference URI is invalid."
                                : $"XMLDSig reference '{uri}' is invalid: {reason}",
                            EpubConstants.SignaturesPath));
                        algValid = false;
                        continue;
                    }

                    if (string.Equals(norm, EpubConstants.SignaturesPath, StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_SELF_REFERENCE",
                            "XMLDSig reference must not target META-INF/signatures.xml directly.",
                            EpubConstants.SignaturesPath));
                        algValid = false;
                        continue;
                    }

                    if (!seenRefs.Add(norm))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_DUPLICATE_REFERENCE",
                            privacySafe
                                ? string.Create(CultureInfo.InvariantCulture, $"Duplicate XMLDSig reference in signature #{sigCount}.")
                                : string.Create(CultureInfo.InvariantCulture, $"Duplicate XMLDSig reference '{norm}' in signature #{sigCount}."),
                            EpubConstants.SignaturesPath));
                        algValid = false;
                        continue;
                    }

                    if (!package.EntryExists(norm))
                    {
                        diagnostics.Add(new EpubDiagnostic(
                            EpubSeverity.Error,
                            "EPUB_SIG_MISSING_TARGET",
                            privacySafe
                                ? "XMLDSig reference target does not exist in the EPUB archive."
                                : $"XMLDSig reference '{norm}' does not exist in the EPUB archive.",
                            privacySafe ? EpubConstants.SignaturesPath : norm));
                        algValid = false;
                        continue;
                    }

                    refUris.Add(uri);
                }
            }
        }

        if (!algValid || refUris.Count == 0)
        {
            if (refUris.Count == 0)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SIG_NO_REFERENCES",
                    string.Create(CultureInfo.InvariantCulture, $"XMLDSig signature #{sigCount} contains zero valid references."),
                    EpubConstants.SignaturesPath));
            }
            return false;
        }

        if (opts.SignerTrustPolicy is null)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SIG_TRUST_POLICY_MISSING",
                string.Create(CultureInfo.InvariantCulture, $"META-INF/signatures.xml contains signature #{sigCount}, but no SignerTrustPolicy was configured. Failing closed."),
                EpubConstants.SignaturesPath));
            return false;
        }

        var resources = new List<XmlDetachedResource>(refUris.Count);
        for (int i = 0; i < refUris.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string rawUri = refUris[i];
            _ = EpubPathGuard.TryNormalizeContainerPath(rawUri, package.Limits.ZipLimits.MaxPathLength, out string? norm, out _);
            byte[] payload;
            try
            {
                payload = package.ReadEntryBytes(norm!);
            }
            catch (EpubException ex)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_SIG_READ_FAILED",
                    opts.PrivacySafeDiagnostics
                        ? string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} referenced archive entry could not be read.")
                        : string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} referenced entry '{norm}' could not be read: {ex.Message}"),
                    opts.PrivacySafeDiagnostics ? EpubConstants.SignaturesPath : norm));
                return false;
            }
            resources.Add(XmlDetachedResource.FromBinary(rawUri, payload));
        }

        try
        {
            signatureUtf8 = SerializeElementWithInScopeNamespaces(sig, package.Limits.MaxXmlBytes, maxDepth: 128);
        }
        catch (XmlProcessingException ex)
        {
            string code = ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded ? "EPUB_SIG_LIMIT" : "EPUB_SIG_INVALID_XML";
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                code,
                opts.PrivacySafeDiagnostics
                    ? string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} could not be serialized with in-scope namespaces.")
                    : string.Create(CultureInfo.InvariantCulture, $"Signature #{sigCount} could not be serialized with in-scope namespaces: {ex.Message}"),
                EpubConstants.SignaturesPath));
            return false;
        }

        boundResources = resources;
        return true;
    }

    private static bool CheckAlgorithmUri(
        string? algUri,
        string role,
        string entryPath,
        bool isFontObfuscationAllowed,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics,
        XmlSignatureProfile? signatureProfile = null)
    {
        string? safeEntryPath = EpubPackage.SanitizeEntryPath(entryPath, privacySafe);
        if (string.IsNullOrEmpty(algUri))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_ALG_MISSING",
                $"Missing {role} algorithm URI.",
                safeEntryPath));
            return false;
        }

        if (isFontObfuscationAllowed &&
            (string.Equals(algUri, EpubFontDeobfuscator.IdpfAlgorithmUri, StringComparison.Ordinal) ||
             string.Equals(algUri, EpubFontDeobfuscator.AdobeAlgorithmUri, StringComparison.Ordinal)))
        {
            return true;
        }

        if (IsLegacyOrWeakAlgorithmUri(algUri))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_DRM_LEGACY_ALGORITHM_REJECTED",
                privacySafe
                    ? $"Legacy or weak {role} algorithm (AES-CBC, SHA-1, RSA-PKCS1-v1.5, 3DES, or MD5) is rejected fail-closed."
                    : $"Legacy or weak {role} algorithm '{algUri}' (AES-CBC, SHA-1, RSA-PKCS1-v1.5, 3DES, or MD5) is rejected fail-closed.",
                safeEntryPath));
            return false;
        }

        if (signatureProfile is not null)
        {
            if (string.Equals(role, "signature", StringComparison.Ordinal))
            {
                if (!signatureProfile.IsSignatureAlgorithmAllowed(algUri, out _))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_SIG_UNSUPPORTED_ALGORITHM",
                        privacySafe
                            ? $"Signature algorithm is not permitted by profile '{signatureProfile.Name}'."
                            : $"Signature algorithm '{algUri}' is not permitted by profile '{signatureProfile.Name}'.",
                        safeEntryPath));
                    return false;
                }
                return true;
            }

            if (string.Equals(role, "digest", StringComparison.Ordinal))
            {
                if (!signatureProfile.IsDigestAlgorithmAllowed(algUri, out _))
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_SIG_UNSUPPORTED_ALGORITHM",
                        privacySafe
                            ? $"Digest algorithm is not permitted by profile '{signatureProfile.Name}'."
                            : $"Digest algorithm '{algUri}' is not permitted by profile '{signatureProfile.Name}'.",
                        safeEntryPath));
                    return false;
                }
                return true;
            }
        }

        if (string.Equals(role, "content encryption", StringComparison.Ordinal))
        {
            if (!XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(algUri, out _))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_ENC_UNSUPPORTED_ALGORITHM",
                    privacySafe
                        ? "Unsupported content encryption algorithm. Only modern AEAD profiles (AES-128-GCM / AES-256-GCM) are recognized."
                        : $"Unsupported content encryption algorithm '{algUri}'. Only modern AEAD profiles (AES-128-GCM / AES-256-GCM) are recognized.",
                    safeEntryPath));
                return false;
            }
            return true;
        }

        if (string.Equals(role, "key encryption", StringComparison.Ordinal))
        {
            if (!XmlSecurityAlgorithmUris.TryParseKeyManagementAlgorithm(algUri, digestMethodUri: null, mgfUri: null, out _) &&
                !string.Equals(algUri, XmlSecurityAlgorithmUris.RsaOaep11, StringComparison.Ordinal) &&
                !string.Equals(algUri, XmlSecurityAlgorithmUris.EcdhEs, StringComparison.Ordinal) &&
                !string.Equals(algUri, XmlSecurityAlgorithmUris.Aes256KeyWrap, StringComparison.Ordinal) &&
                !string.Equals(algUri, XmlSecurityAlgorithmUris.Aes128KeyWrap, StringComparison.Ordinal))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_ENC_UNSUPPORTED_ALGORITHM",
                    privacySafe
                        ? "Unsupported key management algorithm."
                        : $"Unsupported key management algorithm '{algUri}'.",
                    safeEntryPath));
                return false;
            }
            return true;
        }

        if (string.Equals(role, "encryption digest", StringComparison.Ordinal))
        {
            if (!XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(algUri, out _))
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_ENC_UNSUPPORTED_ALGORITHM",
                    privacySafe
                        ? "Unsupported digest algorithm."
                        : $"Unsupported digest algorithm '{algUri}'.",
                    safeEntryPath));
                return false;
            }
            return true;
        }

        return true;
    }

    private static bool IsLegacyOrWeakAlgorithmUri(string uri)
    {
        return uri.Contains("aes128-cbc", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("aes192-cbc", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("aes256-cbc", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("tripledes", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("rsa-1_5", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("#sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("-sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("md5", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("hmac-sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("dsa-sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("ecdsa-sha1", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("rsa-sha1", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidateAndSanitizeContentDocuments(
        EpubPackage package,
        Dictionary<string, EpubManifestItem> manifestById,
        EpubValidationOptions opts,
        Dictionary<string, SvgSanitizationReport> sanitizedSvgs,
        List<EpubDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        bool privacySafe = opts.PrivacySafeDiagnostics;
        bool requiresDownstreamCsp = false;
        SvgSanitizer? sanitizer = opts.SanitizeEmbeddedSvg
            ? (opts.SvgSanitizerOptions is null ? new SvgSanitizer() : new SvgSanitizer(opts.SvgSanitizerOptions))
            : null;

        foreach (EpubManifestItem item in manifestById.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(item.ResolvedPath) || !package.EntryExists(item.ResolvedPath))
                continue;

            string? safeItemPath = EpubPackage.SanitizeEntryPath(item.ResolvedPath, privacySafe);
            if (string.Equals(item.MediaType, "image/svg+xml", StringComparison.OrdinalIgnoreCase))
            {
                requiresDownstreamCsp = true;
                byte[] svgBytes;
                try
                {
                    svgBytes = EpubPackage.ReadBoundedEntryBytes(package.ZipReader, item.ResolvedPath, package.Limits.MaxSvgBytes, privacySafe);
                }
                catch (EpubException ex)
                {
                    diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_SVG_READ_FAILED", ex.Message, safeItemPath));
                    continue;
                }

                // Always parse standalone SVG strictly with MaxSvgBytes (DTD prohibited) and inspect xml-stylesheet PIs,
                // even when SanitizeEmbeddedSvg is false or MaxXmlBytes < svgBytes.Length <= MaxSvgBytes.
                try
                {
                    using XmlDocument svgDoc = EpubPackage.ParseXmlStrict(
                        svgBytes,
                        item.ResolvedPath,
                        package.Limits.MaxSvgBytes,
                        EpubFailureKind.InvalidPackageDocument,
                        privacySafe);
                    ValidateXmlStylesheetInstructions(svgDoc, item.ResolvedPath, package, opts.LinkPolicy, privacySafe, diagnostics);
                }
                catch (EpubException ex)
                {
                    diagnostics.Add(new EpubDiagnostic(EpubSeverity.Error, "EPUB_SVG_INVALID_XML", ex.Message, safeItemPath));
                    continue;
                }

                if (sanitizer is not null)
                {
                    SanitizeSvgBytes(sanitizer, svgBytes, item.ResolvedPath, privacySafe, sanitizedSvgs, diagnostics);
                }
            }
            else if (string.Equals(item.MediaType, "application/mathml+xml", StringComparison.OrdinalIgnoreCase))
            {
                requiresDownstreamCsp = true;
                try
                {
                    using XmlDocument mathDoc = package.ReadXmlDocument(item.ResolvedPath, privacySafe);
                    ValidateXmlStylesheetInstructions(mathDoc, item.ResolvedPath, package, opts.LinkPolicy, privacySafe, diagnostics);
                }
                catch (EpubException ex)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_MATHML_INVALID_XML",
                        privacySafe ? "MathML document contains malformed or prohibited XML." : ex.Message,
                        safeItemPath));
                }
            }
            else if (string.Equals(item.MediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                requiresDownstreamCsp = true;
                XmlDocument doc;
                try
                {
                    doc = package.ReadXmlDocument(item.ResolvedPath, privacySafe);
                }
                catch (EpubException ex)
                {
                    diagnostics.Add(new EpubDiagnostic(
                        EpubSeverity.Error,
                        "EPUB_XHTML_INVALID_XML",
                        privacySafe ? "XHTML content document contains malformed or prohibited XML." : ex.Message,
                        safeItemPath));
                    continue;
                }

                using (doc)
                {
                    if (!item.HasProperty("nav"))
                        ValidateXmlStylesheetInstructions(doc, item.ResolvedPath, package, opts.LinkPolicy, privacySafe, diagnostics);
                    int inlineSvgIndex = 0;
                    foreach (XmlElementView el in doc.RootElement.EnumerateDescendants(includeSelf: true))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (el.NamespaceUriEquals(EpubConstants.SvgNamespace) && el.LocalNameEquals("svg"u8))
                        {
                            inlineSvgIndex++;
                            if (sanitizer is not null)
                            {
                                string svgKey = string.Create(CultureInfo.InvariantCulture, $"{item.ResolvedPath}#svg{inlineSvgIndex}");
                                byte[] inlineSvgBytes;
                                try
                                {
                                    inlineSvgBytes = SerializeElementWithInScopeNamespaces(el, package.Limits.MaxSvgBytes, maxDepth: 128);
                                }
                                catch (XmlProcessingException ex)
                                {
                                    if (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                                    {
                                        diagnostics.Add(new EpubDiagnostic(
                                            EpubSeverity.Error,
                                            "EPUB_SVG_LIMIT",
                                            string.Create(CultureInfo.InvariantCulture, $"Inline SVG #{inlineSvgIndex} exceeded MaxSvgBytes ({package.Limits.MaxSvgBytes})."),
                                            safeItemPath));
                                    }
                                    else
                                    {
                                        diagnostics.Add(new EpubDiagnostic(
                                            EpubSeverity.Error,
                                            "EPUB_SVG_SANITIZATION_FAILED",
                                            privacySafe
                                                ? string.Create(CultureInfo.InvariantCulture, $"Inline SVG #{inlineSvgIndex} could not be serialized with in-scope namespaces.")
                                                : string.Create(CultureInfo.InvariantCulture, $"Inline SVG #{inlineSvgIndex} could not be serialized with in-scope namespaces: {ex.Message}"),
                                            privacySafe ? null : svgKey));
                                    }
                                    continue;
                                }

                                SanitizeSvgBytes(sanitizer, inlineSvgBytes, svgKey, privacySafe, sanitizedSvgs, diagnostics);
                            }
                        }
                    }
                }
            }
        }

        return requiresDownstreamCsp;
    }

    private static byte[] SerializeElementWithInScopeNamespaces(XmlElementView element, long maxDocumentBytes, int maxDepth)
    {
        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = maxDepth,
                MaxNameLength = 4096,
                MaxAttributes = 4096,
                MaxNamespaceDeclarations = 4096,
                MaxDocumentBytes = maxDocumentBytes,
                NamespaceMode = true,
                LexicalMode = true,
            }))
        {
            element.WriteTo(writer);
            writer.Complete();
        }

        return buffer.ToArray();
    }

    private static void SanitizeSvgBytes(
        SvgSanitizer sanitizer,
        ReadOnlySpan<byte> svgUtf8,
        string key,
        bool privacySafe,
        Dictionary<string, SvgSanitizationReport> sanitizedSvgs,
        List<EpubDiagnostic> diagnostics)
    {
        string? safeKeyPath = EpubPackage.SanitizeEntryPath(key, privacySafe);
        try
        {
            _ = sanitizer.Sanitize(svgUtf8, out SvgSanitizationReport report);
            sanitizedSvgs[key] = report;
            if (report.Findings.Count > 0)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Warning,
                    "EPUB_SVG_UNSAFE_CONTENT_STRIPPED",
                    string.Create(CultureInfo.InvariantCulture, $"SVG sanitization stripped {report.Findings.Count} unsafe construct(s) (elements={report.StrippedElementCount}, attrs={report.StrippedAttributeCount}, uris={report.BlockedUriCount}, css={report.StrippedCssCount})."),
                    safeKeyPath));
            }
        }
        catch (SvgSanitizationException ex)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_SVG_SANITIZATION_FAILED",
                privacySafe ? $"SVG sanitization rejected entry ({ex.FailureKind})." : $"SVG sanitization rejected '{key}' ({ex.FailureKind}): {ex.Message}",
                safeKeyPath));
        }
    }

    private static void ValidateEntryXmlStylesheetInstructions(
        EpubPackage package,
        string entryPath,
        EpubValidationOptions opts,
        List<EpubDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(entryPath) || !package.EntryExists(entryPath))
            return;

        bool privacySafe = opts.PrivacySafeDiagnostics;
        try
        {
            using XmlDocument doc = package.ReadXmlDocument(entryPath, privacySafe);
            ValidateXmlStylesheetInstructions(doc, entryPath, package, opts.LinkPolicy, privacySafe, diagnostics);
        }
        catch (EpubException ex)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_XML_STYLESHEET_CHECK_FAILED",
                privacySafe ? "Failed to parse XML entry while inspecting xml-stylesheet processing instructions." : ex.Message,
                EpubPackage.SanitizeEntryPath(entryPath, privacySafe)));
        }
    }

    private static void ValidateXmlStylesheetInstructions(
        XmlDocument doc,
        string sourcePath,
        EpubPackage package,
        AllowlistedLinkResolverPolicy? linkPolicy,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics)
    {
        string baseDir = EpubPathGuard.GetDirectory(sourcePath);
        foreach (XmlNodeView node in doc.EnumerateDocumentNodes())
        {
            if (node.Kind == XmlDomNodeKind.ProcessingInstruction)
                InspectStylesheetPiNode(node, baseDir, sourcePath, package, linkPolicy, privacySafe, diagnostics);
        }

        foreach (XmlElementView el in doc.RootElement.EnumerateDescendants(includeSelf: true))
        {
            foreach (XmlNodeView child in el.EnumerateNodes())
            {
                if (child.Kind == XmlDomNodeKind.ProcessingInstruction)
                    InspectStylesheetPiNode(child, baseDir, sourcePath, package, linkPolicy, privacySafe, diagnostics);
            }
        }
    }

    private static void InspectStylesheetPiNode(
        XmlNodeView node,
        string baseDir,
        string sourcePath,
        EpubPackage package,
        AllowlistedLinkResolverPolicy? linkPolicy,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics)
    {
        if (!string.Equals(node.Target, "xml-stylesheet", StringComparison.OrdinalIgnoreCase))
            return;

        string? safeSourcePath = EpubPackage.SanitizeEntryPath(sourcePath, privacySafe);
        if (!TryParseStylesheetPiPseudoAttributes(node.Value, out string? typeAttr, out string? hrefAttr) ||
            string.IsNullOrWhiteSpace(hrefAttr))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_PROHIBITED_XML_STYLESHEET",
                "Malformed or incomplete '<?xml-stylesheet?>' processing instruction is rejected fail-closed.",
                safeSourcePath));
            return;
        }

        bool isProhibitedType = false;
        if (typeAttr is not null)
        {
            ReadOnlySpan<char> media = typeAttr.AsSpan().Trim();
            int semi = media.IndexOf(';');
            if (semi >= 0)
                media = media[..semi].Trim();
            if (!media.Equals("text/css", StringComparison.OrdinalIgnoreCase))
                isProhibitedType = true;
        }
        else
        {
            ReadOnlySpan<char> pathOnly = hrefAttr.AsSpan().Trim();
            int qIdx = pathOnly.IndexOfAny('?', '#');
            if (qIdx >= 0)
                pathOnly = pathOnly[..qIdx];
            if (pathOnly.EndsWith(".xsl", StringComparison.OrdinalIgnoreCase) ||
                pathOnly.EndsWith(".xslt", StringComparison.OrdinalIgnoreCase) ||
                pathOnly.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                pathOnly.EndsWith("+xml", StringComparison.OrdinalIgnoreCase))
            {
                isProhibitedType = true;
            }
        }

        if (isProhibitedType)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_PROHIBITED_XML_STYLESHEET",
                privacySafe
                    ? "Prohibited non-CSS '<?xml-stylesheet?>' processing instruction is rejected fail-closed."
                    : $"Prohibited non-CSS '<?xml-stylesheet?>' processing instruction (type='{typeAttr ?? string.Empty}', href='{hrefAttr}') is rejected fail-closed.",
                safeSourcePath));
        }

        ValidateReferenceLink("xml-stylesheet href", hrefAttr, baseDir, allowFragmentOnly: false, package, linkPolicy, sourcePath, privacySafe, diagnostics);
    }

    private static bool TryParseStylesheetPiPseudoAttributes(string data, out string? typeValue, out string? hrefValue)
    {
        typeValue = null;
        hrefValue = null;
        ReadOnlySpan<char> span = data.AsSpan();
        int i = 0;
        int seenMask = 0;
        bool first = true;

        while (i < span.Length)
        {
            int wsStart = i;
            while (i < span.Length && span[i] is ' ' or '\t' or '\r' or '\n')
                i++;
            if (i >= span.Length)
                break;
            if (!first && i == wsStart)
                return false;
            first = false;

            int nameStart = i;
            while (i < span.Length && span[i] is >= 'a' and <= 'z')
                i++;
            ReadOnlySpan<char> name = span[nameStart..i];
            int attrBit = name switch
            {
                "href" => 1,
                "type" => 2,
                "title" => 4,
                "media" => 8,
                "charset" => 16,
                "alternate" => 32,
                _ => 0,
            };
            if (attrBit == 0 || (seenMask & attrBit) != 0)
                return false;
            seenMask |= attrBit;

            while (i < span.Length && span[i] is ' ' or '\t' or '\r' or '\n')
                i++;
            if (i >= span.Length || span[i] != '=')
                return false;
            i++;

            while (i < span.Length && span[i] is ' ' or '\t' or '\r' or '\n')
                i++;
            if (i >= span.Length || span[i] is not ('"' or '\''))
                return false;

            char quote = span[i++];
            int valStart = i;
            int closeRel = span[valStart..].IndexOf(quote);
            if (closeRel < 0)
                return false;

            ReadOnlySpan<char> rawVal = span.Slice(valStart, closeRel);
            i = valStart + closeRel + 1;

            if (!TryUnescapePseudoAttributeValue(rawVal, out string unescaped))
                return false;

            if (attrBit == 1)
                hrefValue = unescaped;
            else if (attrBit == 2)
                typeValue = unescaped;
        }

        return (seenMask & 1) != 0;
    }

    private static bool TryUnescapePseudoAttributeValue(ReadOnlySpan<char> raw, out string value)
    {
        value = string.Empty;
        if (raw.IndexOf('<') >= 0)
            return false;

        if (raw.IndexOf('&') < 0)
        {
            value = raw.ToString();
            return true;
        }

        var sb = new System.Text.StringBuilder(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            char c = raw[i++];
            if (c != '&')
            {
                sb.Append(c);
                continue;
            }

            int semiRel = raw[i..].IndexOf(';');
            if (semiRel <= 0)
                return false;

            ReadOnlySpan<char> entity = raw.Slice(i, semiRel);
            i += semiRel + 1;

            if (entity[0] == '#')
            {
                uint codePoint;
                if (entity.Length >= 2 && entity[1] == 'x')
                {
                    if (entity.Length == 2 || !uint.TryParse(entity[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out codePoint))
                        return false;
                }
                else
                {
                    if (entity.Length == 1 || !uint.TryParse(entity[1..], NumberStyles.None, CultureInfo.InvariantCulture, out codePoint))
                        return false;
                }

                bool validXmlChar = codePoint is 0x9 or 0xA or 0xD
                    || (codePoint >= 0x20 && codePoint <= 0xD7FF)
                    || (codePoint >= 0xE000 && codePoint <= 0xFFFD)
                    || (codePoint >= 0x10000 && codePoint <= 0x10FFFF);
                if (!validXmlChar || !System.Text.Rune.TryCreate(codePoint, out System.Text.Rune rune))
                    return false;
                if (rune.IsBmp)
                {
                    sb.Append((char)rune.Value);
                }
                else
                {
                    int offset = rune.Value - 0x10000;
                    sb.Append((char)(0xD800 + (offset >> 10)));
                    sb.Append((char)(0xDC00 + (offset & 0x3FF)));
                }
            }
            else if (entity is "amp")
                sb.Append('&');
            else if (entity is "lt")
                sb.Append('<');
            else if (entity is "gt")
                sb.Append('>');
            else if (entity is "quot")
                sb.Append('"');
            else if (entity is "apos")
                sb.Append('\'');
            else
                return false;
        }

        value = sb.ToString();
        return true;
    }

    private static void ValidateReferenceLink(
        string role,
        string? rawRef,
        string baseDirectory,
        bool allowFragmentOnly,
        EpubPackage package,
        AllowlistedLinkResolverPolicy? linkPolicy,
        string sourcePath,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(rawRef))
            return;

        string? safeSourcePath = EpubPackage.SanitizeEntryPath(sourcePath, privacySafe);
        if (rawRef[0] == '#')
        {
            if (!allowFragmentOnly)
            {
                diagnostics.Add(new EpubDiagnostic(
                    EpubSeverity.Error,
                    "EPUB_LINK_INVALID_FRAGMENT",
                    privacySafe ? $"{role} must reference a package entry path." : $"{role} '{rawRef}' must reference a package entry path.",
                    safeSourcePath));
            }
            return;
        }

        if (EpubPathGuard.LooksLikeExternalUri(rawRef, out Uri? absoluteUri))
        {
            ValidateExternalUri(role, rawRef, absoluteUri, linkPolicy, sourcePath, privacySafe, diagnostics);
            return;
        }

        if (!EpubPathGuard.TryResolveRelativePath(baseDirectory, rawRef, package.Limits.ZipLimits.MaxPathLength, out string? normalized, out _, out string? reason))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_LINK_INVALID_PATH",
                privacySafe ? $"{role} references an invalid container path." : $"{role} '{rawRef}' is invalid: {reason}",
                safeSourcePath));
            return;
        }

        if (!package.EntryExists(normalized))
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_LINK_MISSING_TARGET",
                privacySafe ? $"{role} resolves to a missing archive entry." : $"{role} '{rawRef}' resolves to missing archive entry '{normalized}'.",
                safeSourcePath));
        }
    }

    private static void ValidateExternalUri(
        string role,
        string rawRef,
        Uri? absoluteUri,
        AllowlistedLinkResolverPolicy? linkPolicy,
        string sourcePath,
        bool privacySafe,
        List<EpubDiagnostic> diagnostics)
    {
        string? safeSourcePath = EpubPackage.SanitizeEntryPath(sourcePath, privacySafe);
        if (linkPolicy is null)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_EXTERNAL_URI_BLOCKED",
                privacySafe
                    ? $"External URI in {role} was blocked fail-closed (no AllowlistedLinkResolverPolicy configured)."
                    : $"External URI in {role} ('{rawRef}') was blocked fail-closed (no AllowlistedLinkResolverPolicy configured).",
                safeSourcePath));
            return;
        }

        XmlLinkUriDecision decision = linkPolicy.EvaluateUri(absoluteUri);
        if (!decision.IsAllowed)
        {
            diagnostics.Add(new EpubDiagnostic(
                EpubSeverity.Error,
                "EPUB_EXTERNAL_URI_BLOCKED",
                privacySafe
                    ? $"External URI in {role} was blocked by SSRF policy ({decision.ReasonCode})."
                    : $"External URI in {role} ('{rawRef}') was blocked by SSRF policy ({decision.ReasonCode}): {decision.Reason}",
                safeSourcePath));
        }
    }

    private static EpubAccessibilityReport BuildAccessibilityReport(
        EpubPackageDocument opf,
        bool hasValidNavToc,
        bool hasNavTitle,
        bool requireCertification)
    {
        var languages = new List<string>();
        var accessModes = new List<string>();
        var features = new List<string>();
        var hazards = new List<string>();
        var accessModesSufficient = new List<string>();
        var conformsTo = new List<string>();
        var certifiedBy = new List<string>();
        var certifierCredentials = new List<string>();
        string? summary = null;

        foreach (EpubMetadataProperty prop in opf.Metadata)
        {
            if (string.Equals(prop.Name, "dc:language", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                languages.Add(prop.Value);
            else if (string.Equals(prop.Property, "schema:accessMode", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                accessModes.Add(prop.Value);
            else if (string.Equals(prop.Property, "schema:accessibilityFeature", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                features.Add(prop.Value);
            else if (string.Equals(prop.Property, "schema:accessibilityHazard", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                hazards.Add(prop.Value);
            else if (string.Equals(prop.Property, "schema:accessibilitySummary", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value) && summary is null)
                summary = prop.Value;
            else if (string.Equals(prop.Property, "schema:accessModeSufficient", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                accessModesSufficient.Add(prop.Value);
            else if (string.Equals(prop.Property, "dcterms:conformsTo", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                conformsTo.Add(prop.Value);
            else if (string.Equals(prop.Property, "a11y:certifiedBy", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                certifiedBy.Add(prop.Value);
            else if (string.Equals(prop.Property, "a11y:certifierCredential", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(prop.Value))
                certifierCredentials.Add(prop.Value);
        }

        bool hasLanguage = languages.Count > 0;
        bool hasTitle = !string.IsNullOrWhiteSpace(opf.Title);

        var missing = new List<string>();
        var warnings = new List<string>();

        if (!hasLanguage) missing.Add("Missing required dc:language metadata.");
        if (!hasTitle) missing.Add("Missing required dc:title metadata.");
        if (!hasValidNavToc) missing.Add("Missing valid XHTML5 Navigation Document (<nav epub:type=\"toc\">).");
        if (!hasNavTitle) missing.Add("Navigation Document is missing a non-empty <title> element.");
        if (accessModes.Count == 0) missing.Add("Missing required schema:accessMode metadata.");
        if (features.Count == 0) missing.Add("Missing required schema:accessibilityFeature metadata.");
        if (hazards.Count == 0) missing.Add("Missing required schema:accessibilityHazard metadata.");
        if (string.IsNullOrWhiteSpace(summary)) missing.Add("Missing required schema:accessibilitySummary metadata.");

        if (certifiedBy.Count == 0)
        {
            if (requireCertification)
                missing.Add("Missing required a11y:certifiedBy metadata.");
            else
                warnings.Add("No a11y:certifiedBy metadata declared (recommended for EU EAA compliance evidence).");
        }

        if (accessModesSufficient.Count == 0)
            warnings.Add("No schema:accessModeSufficient metadata declared (recommended for EPUB Accessibility 1.1).");

        if (conformsTo.Count == 0)
            warnings.Add("No dcterms:conformsTo conformance claim declared.");

        return new EpubAccessibilityReport(
            isConformant: missing.Count == 0,
            hasLanguage,
            languages,
            hasTitle,
            opf.Title,
            hasValidNavToc,
            hasNavTitle,
            accessModes,
            features,
            hazards,
            summary,
            accessModesSufficient,
            conformsTo,
            certifiedBy,
            certifierCredentials,
            missing,
            warnings);
    }

    private static bool IsManifestFontItem(string targetPath, Dictionary<string, EpubManifestItem> manifestById)
    {
        foreach (EpubManifestItem item in manifestById.Values)
        {
            if (string.Equals(item.ResolvedPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return item.MediaType.StartsWith("font/", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.MediaType, "application/vnd.ms-opentype", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.MediaType, "application/font-woff", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.MediaType, "application/font-sfnt", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    private static bool IsActiveMarkupMediaType(string mediaType) =>
        string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "image/svg+xml", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "application/mathml+xml", StringComparison.OrdinalIgnoreCase);

    private static bool HasToken(string? value, string expectedToken)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        foreach (string token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(token, expectedToken, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
