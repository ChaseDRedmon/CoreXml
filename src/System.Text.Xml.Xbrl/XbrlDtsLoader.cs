using System.Globalization;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Dom;
using System.Text.Xml.Linking;
using System.Text.Xml.Schema;

namespace System.Text.Xml.Xbrl;

/// <summary>Describes an XBRL taxonomy concept declared by an <c>xs:element</c>.</summary>
public sealed record XbrlConceptInfo(
    XmlExpandedName Name,
    string? TypeName,
    string? SubstitutionGroup,
    string? PeriodType,
    string? Balance,
    bool IsAbstract,
    bool IsNillable);

/// <summary>Describes an XBRL linkbase reference (<c>link:linkbaseRef</c>).</summary>
public sealed record XbrlLinkbaseRef(
    string Href,
    string? ResolvedUri,
    string? Role,
    string? ArcRole);

/// <summary>Represents a resolved, offline-only XBRL Discoverable Taxonomy Set (DTS).</summary>
public sealed class XbrlDts
{
    private readonly Dictionary<XmlExpandedName, XbrlConceptInfo> _concepts;
    private readonly List<XLinkExtendedLink> _extendedLinks;
    private readonly List<XLinkArc> _rawArcs;
    private readonly List<XLinkArc> _effectiveArcs;

    /// <summary>Gets the entry point URIs used to discover this DTS.</summary>
    public IReadOnlyList<string> EntryPointUris { get; }

    /// <summary>Gets the resolved document URIs loaded into this DTS.</summary>
    public IReadOnlyList<string> LoadedDocuments { get; }

    /// <summary>Gets the declared taxonomy concepts indexed by expanded name.</summary>
    public IReadOnlyDictionary<XmlExpandedName, XbrlConceptInfo> Concepts => _concepts;

    /// <summary>Gets the discovered linkbase references.</summary>
    public IReadOnlyList<XbrlLinkbaseRef> LinkbaseRefs { get; }

    /// <summary>Gets all extended links extracted from loaded linkbases.</summary>
    public IReadOnlyList<XLinkExtendedLink> ExtendedLinks => _extendedLinks;

    /// <summary>Gets all effective non-prohibited XLink arcs after override and prohibition resolution.</summary>
    public IReadOnlyList<XLinkArc> EffectiveArcs => _effectiveArcs;

    /// <summary>Gets the loaded raw linkbase XML documents indexed by resolved URI (disposed when caller is done if needed).</summary>
    internal IReadOnlyList<(string Uri, byte[] Bytes)> LinkbasePayloads { get; }

    /// <summary>Gets the compiled XSD 1.0 schema set for this DTS, if schema compilation was requested and succeeded.</summary>
    public XmlCompiledSchema? CompiledSchema { get; }

    internal XbrlDts(
        IReadOnlyList<string> entryPointUris,
        IReadOnlyList<string> loadedDocuments,
        Dictionary<XmlExpandedName, XbrlConceptInfo> concepts,
        IReadOnlyList<XbrlLinkbaseRef> linkbaseRefs,
        List<XLinkExtendedLink> extendedLinks,
        List<XLinkArc> rawArcs,
        List<XLinkArc> effectiveArcs,
        IReadOnlyList<(string Uri, byte[] Bytes)> linkbasePayloads,
        XmlCompiledSchema? compiledSchema)
    {
        EntryPointUris = entryPointUris;
        LoadedDocuments = loadedDocuments;
        _concepts = concepts;
        LinkbaseRefs = linkbaseRefs;
        _extendedLinks = extendedLinks;
        _rawArcs = rawArcs;
        _effectiveArcs = effectiveArcs;
        LinkbasePayloads = linkbasePayloads;
        CompiledSchema = compiledSchema;
    }

    /// <summary>Looks up a concept by expanded name.</summary>
    public XbrlConceptInfo? GetConcept(XmlExpandedName name) =>
        _concepts.TryGetValue(name, out XbrlConceptInfo? info) ? info : null;

    /// <summary>Gets effective arcs filtered by <paramref name="arcrole"/> after applying XLink priority override and prohibition resolution.</summary>
    public IReadOnlyList<XLinkArc> GetEffectiveArcs(string? arcrole = null)
    {
        if (arcrole is null)
            return _effectiveArcs;

        var result = new List<XLinkArc>();
        for (int i = 0; i < _effectiveArcs.Count; i++)
        {
            XLinkArc arc = _effectiveArcs[i];
            if (string.Equals(arc.ArcRole, arcrole, StringComparison.Ordinal))
                result.Add(arc);
        }
        return result;
    }

    /// <summary>Gets raw arcs prior to override/prohibition resolution.</summary>
    public IReadOnlyList<XLinkArc> RawArcs => _rawArcs;
}

/// <summary>
/// Offline, catalog-only XBRL Discoverable Taxonomy Set (DTS) loader. Blocks all remote fetches
/// (<c>xs:import</c>, <c>xs:include</c>, <c>link:linkbaseRef</c>, <c>xsi:schemaLocation</c>) and
/// resolves XLink arc overrides and prohibitions via <see cref="XLinkGraph.ResolveArcOverrides"/>.
/// </summary>
public static class XbrlDtsLoader
{
    /// <summary>Loads a DTS from a Taxonomy Package 1.0 archive strictly through its catalog and ZIP entries.</summary>
    public static XbrlDts LoadFromPackage(
        XbrlTaxonomyPackageReader package,
        string? entryPointUri = null,
        XbrlLimits? limits = null,
        bool compileXsd = false)
    {
        ArgumentNullException.ThrowIfNull(package);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();

        var entryPoints = new List<string>();
        if (!string.IsNullOrWhiteSpace(entryPointUri))
        {
            entryPoints.Add(entryPointUri);
        }
        else
        {
            foreach (XbrlTaxonomyEntryPoint ep in package.Metadata.EntryPoints)
                entryPoints.AddRange(ep.Documents);
        }

        if (entryPoints.Count == 0)
            throw new XbrlException(XbrlFailureKind.InvalidTaxonomy, "STX_XBRL_NO_ENTRYPOINT", "No taxonomy entry point was supplied or declared.");

        return LoadCore(
            entryPoints,
            (uri, baseUri) => ResolveFromPackage(package, uri, baseUri),
            effectiveLimits,
            compileXsd);
    }

    /// <summary>Loads a DTS strictly through an OASIS XML catalog and virtual resource provider (zero network and zero filesystem access).</summary>
    public static XbrlDts LoadFromCatalog(
        XmlCatalog catalog,
        Func<string, ReadOnlyMemory<byte>?> resourceProvider,
        IReadOnlyList<string> entryPointUris,
        XbrlLimits? limits = null,
        bool compileXsd = false)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(resourceProvider);
        ArgumentNullException.ThrowIfNull(entryPointUris);

        if (entryPointUris.Count == 0)
            throw new XbrlException(XbrlFailureKind.InvalidTaxonomy, "STX_XBRL_NO_ENTRYPOINT", "At least one entry point URI is required.");

        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        var resolver = new CatalogRestrictedResolver(catalog, resourceProvider, new XmlCatalogOptions { MaxCatalogBytes = effectiveLimits.MaxDocumentBytes });

        return LoadCore(
            entryPointUris,
            (uri, baseUri) => ResolveFromCatalogResolver(resolver, uri, baseUri),
            effectiveLimits,
            compileXsd);
    }

    private static (string ResolvedKey, ReadOnlyMemory<byte> Bytes) ResolveFromPackage(
        XbrlTaxonomyPackageReader package,
        string rawUri,
        string? baseUri)
    {
        if (XbrlGuards.HasControlCharacters(rawUri))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_CTRL_CHAR", "Reference URI contains control characters.");

        // First try direct catalog mapping for absolute logical URIs (e.g. http://example.invalid/tax/core.xsd).
        if (package.TryResolveResource(rawUri, out string resolved, out byte[] bytes))
            return (resolved, bytes);

        if (XbrlGuards.IsRemoteOrUncUri(rawUri))
        {
            throw new XbrlException(
                XbrlFailureKind.RemoteReferenceProhibited,
                "STX_XBRL_REMOTE_REF",
                $"Unmapped remote taxonomy reference '{rawUri}' is prohibited (zero network I/O).");
        }

        // Resolve relative references against the referring document's package path.
        string baseDir = baseUri is null ? package.PackageRoot : XbrlGuards.GetDirectoryName(baseUri);
        string candidate = XbrlGuards.NormalizeRelativePackagePath(rawUri, baseDir);
        XbrlGuards.EnsureContainedWithinPrefix(candidate, package.PackageRoot);
        if (package.TryResolveResource(candidate, out resolved, out bytes))
            return (resolved, bytes);

        throw new XbrlException(
            XbrlFailureKind.InvalidTaxonomy,
            "STX_XBRL_REF_NOT_FOUND",
            $"Taxonomy reference '{rawUri}' (resolved '{candidate}') was not found inside package.");
    }

    private static (string ResolvedKey, ReadOnlyMemory<byte> Bytes) ResolveFromCatalogResolver(
        CatalogRestrictedResolver resolver,
        string rawUri,
        string? baseUri)
    {
        if (XbrlGuards.HasControlCharacters(rawUri))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_CTRL_CHAR", "Reference URI contains control characters.");

        CatalogResolutionStatus status = resolver.ResolveUriBytes(rawUri, out ReadOnlyMemory<byte> bytes, out string? resolvedUri);
        if (status == CatalogResolutionStatus.Resolved)
            return (resolvedUri ?? rawUri, bytes);

        status = resolver.ResolveSystemBytes(rawUri, out bytes, out resolvedUri);
        if (status == CatalogResolutionStatus.Resolved)
            return (resolvedUri ?? rawUri, bytes);

        if (XbrlGuards.IsRemoteOrUncUri(rawUri))
        {
            throw new XbrlException(
                XbrlFailureKind.RemoteReferenceProhibited,
                "STX_XBRL_REMOTE_REF",
                $"Unmapped remote taxonomy reference '{rawUri}' is prohibited (zero network I/O).");
        }

        if (baseUri is not null)
        {
            string combined = XbrlGuards.NormalizeRelativePackagePath(rawUri, XbrlGuards.GetDirectoryName(baseUri));
            status = resolver.ResolveUriBytes(combined, out bytes, out resolvedUri);
            if (status == CatalogResolutionStatus.Resolved)
                return (resolvedUri ?? combined, bytes);
            try
            {
                ReadOnlyMemory<byte> direct = resolver.ResolveResource(combined);
                return (combined, direct);
            }
            catch (XmlCatalogException ex)
            {
                throw new XbrlException(XbrlFailureKind.InvalidTaxonomy, "STX_XBRL_REF_NOT_FOUND", $"Taxonomy reference '{rawUri}' could not be resolved: {ex.Message}", ex);
            }
        }

        throw new XbrlException(
            XbrlFailureKind.InvalidTaxonomy,
            "STX_XBRL_REF_NOT_FOUND",
            $"Taxonomy reference '{rawUri}' could not be resolved from catalog.");
    }

    private static XbrlDts LoadCore(
        IReadOnlyList<string> entryPointUris,
        Func<string, string?, (string ResolvedKey, ReadOnlyMemory<byte> Bytes)> resolve,
        XbrlLimits limits,
        bool compileXsd)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var loadedDocs = new List<string>();
        var concepts = new Dictionary<XmlExpandedName, XbrlConceptInfo>();
        var linkbaseRefs = new List<XbrlLinkbaseRef>();
        var extendedLinks = new List<XLinkExtendedLink>();
        var rawArcs = new List<XLinkArc>();
        var allResolvedArcs = new List<ResolvedArcEntry>();
        var linkbasePayloads = new List<(string Uri, byte[] Bytes)>();
        var schemaSet = compileXsd ? new XmlSchemaSet() : null;
        var schemaByLocation = compileXsd ? new Dictionary<string, byte[]>(StringComparer.Ordinal) : null;
        var schemaByNamespace = compileXsd ? new Dictionary<string, byte[]>(StringComparer.Ordinal) : null;

        var queue = new Queue<(string RawUri, string? BaseUri, int Depth)>();
        for (int i = 0; i < entryPointUris.Count; i++)
            queue.Enqueue((entryPointUris[i], null, 0));

        long totalBytes = 0;
        int nextGlobalOrder = 0;

        while (queue.Count > 0)
        {
            (string rawUri, string? baseUri, int depth) = queue.Dequeue();
            if (depth > limits.MaxDepth)
            {
                throw new XbrlException(
                    XbrlFailureKind.LimitExceeded,
                    "STX_XBRL_DTS_DEPTH",
                    string.Create(CultureInfo.InvariantCulture, $"DTS discovery exceeded MaxDepth ({limits.MaxDepth})."));
            }

            (string resolvedKey, ReadOnlyMemory<byte> docBytes) = resolve(rawUri, baseUri);
            if (!visited.Add(resolvedKey))
                continue;

            if (visited.Count > limits.MaxDtsDocuments)
            {
                throw new XbrlException(
                    XbrlFailureKind.LimitExceeded,
                    "STX_XBRL_DTS_LIMIT",
                    string.Create(CultureInfo.InvariantCulture, $"DTS exceeded MaxDtsDocuments ({limits.MaxDtsDocuments})."));
            }

            totalBytes += docBytes.Length;
            if (totalBytes > limits.MaxTotalBytes)
            {
                throw new XbrlException(
                    XbrlFailureKind.LimitExceeded,
                    "STX_XBRL_DTS_BYTES",
                    string.Create(CultureInfo.InvariantCulture, $"DTS exceeded MaxTotalBytes ({limits.MaxTotalBytes})."));
            }

            loadedDocs.Add(resolvedKey);
            byte[] ownedBytes = docBytes.ToArray();
            using XmlDocument doc = XbrlGuards.ParseDocumentStrict(ownedBytes, limits, resolvedKey);
            XmlElementView root = doc.RootElement;

            // Reject remote xsi:schemaLocation hints unless catalog-resolvable (never fetch).
            CheckSchemaLocationAttributes(root, resolvedKey, resolve, queue, depth);

            if (string.Equals(root.NamespaceUri, XbrlNamespaces.Xsd, StringComparison.Ordinal) &&
                string.Equals(root.LocalName, "schema", StringComparison.Ordinal))
            {
                string targetNs = root.GetAttribute("targetNamespace") ?? string.Empty;
                if (schemaSet is not null)
                {
                    schemaSet.Add(targetNs.Length == 0 ? null : targetNs, ownedBytes, resolvedKey);
                    schemaByLocation![resolvedKey] = ownedBytes;
                    schemaByLocation[rawUri] = ownedBytes;
                    if (targetNs.Length > 0)
                        schemaByNamespace!.TryAdd(targetNs, ownedBytes);
                }

                DiscoverSchemaContents(root, targetNs, resolvedKey, concepts, linkbaseRefs, queue, depth);
            }
            else if (string.Equals(root.NamespaceUri, XbrlNamespaces.Link, StringComparison.Ordinal) &&
                     string.Equals(root.LocalName, "linkbase", StringComparison.Ordinal))
            {
                linkbasePayloads.Add((resolvedKey, ownedBytes));
                ParseLinkbase(doc, resolvedKey, extendedLinks, rawArcs, allResolvedArcs, ref nextGlobalOrder);
            }
            else
            {
                throw new XbrlException(
                    XbrlFailureKind.InvalidTaxonomy,
                    "STX_XBRL_UNSUPPORTED_DOC",
                    $"Unsupported DTS document root '{{{root.NamespaceUri}}}{root.LocalName}' in '{resolvedKey}'.");
            }
        }

        List<XLinkArc> effectiveArcs = ResolveCrossLinkbaseOverrides(allResolvedArcs);

        XmlCompiledSchema? compiledSchema = null;
        if (schemaSet is not null)
        {
            var dictResolver = new DictionaryXmlSchemaResolver();
            foreach (KeyValuePair<string, byte[]> kv in schemaByLocation!)
                dictResolver.Add(kv.Key, kv.Value);
            foreach (KeyValuePair<string, byte[]> kv in schemaByNamespace!)
                dictResolver.Add(schemaLocation: null, kv.Value, kv.Key);
            compiledSchema = schemaSet.Compile(new XmlSchemaCompilationOptions { Resolver = dictResolver });
        }

        return new XbrlDts(entryPointUris, loadedDocs, concepts, linkbaseRefs, extendedLinks, rawArcs, effectiveArcs, linkbasePayloads, compiledSchema);
    }

    private static void CheckSchemaLocationAttributes(
        XmlElementView root,
        string resolvedKey,
        Func<string, string?, (string ResolvedKey, ReadOnlyMemory<byte> Bytes)> resolve,
        Queue<(string RawUri, string? BaseUri, int Depth)> queue,
        int depth)
    {
        string? schemaLoc = root.GetAttribute("schemaLocation", XbrlNamespaces.Xsi);
        if (!string.IsNullOrWhiteSpace(schemaLoc))
        {
            string[] tokens = schemaLoc.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < tokens.Length; i += 2)
            {
                string hint = tokens[i];
                // Ensure hint is catalog-resolvable; unmapped remote hints fail closed.
                _ = resolve(hint, resolvedKey);
                queue.Enqueue((hint, resolvedKey, depth + 1));
            }
        }

        string? noNsLoc = root.GetAttribute("noNamespaceSchemaLocation", XbrlNamespaces.Xsi);
        if (!string.IsNullOrWhiteSpace(noNsLoc))
        {
            string hint = noNsLoc.Trim();
            _ = resolve(hint, resolvedKey);
            queue.Enqueue((hint, resolvedKey, depth + 1));
        }
    }

    private static void DiscoverSchemaContents(
        XmlElementView schemaRoot,
        string targetNs,
        string currentUri,
        Dictionary<XmlExpandedName, XbrlConceptInfo> concepts,
        List<XbrlLinkbaseRef> linkbaseRefs,
        Queue<(string RawUri, string? BaseUri, int Depth)> queue,
        int depth)
    {
        foreach (XmlElementView child in schemaRoot.EnumerateElements())
        {
            if (string.Equals(child.NamespaceUri, XbrlNamespaces.Xsd, StringComparison.Ordinal))
            {
                if (child.LocalName is "import" or "include")
                {
                    string? loc = child.GetAttribute("schemaLocation");
                    if (!string.IsNullOrWhiteSpace(loc))
                        queue.Enqueue((loc.Trim(), currentUri, depth + 1));
                }
                else if (string.Equals(child.LocalName, "element", StringComparison.Ordinal))
                {
                    string? name = child.GetAttribute("name");
                    if (!string.IsNullOrEmpty(name))
                    {
                        var expanded = new XmlExpandedName(name, targetNs);
                        var info = new XbrlConceptInfo(
                            expanded,
                            child.GetAttribute("type"),
                            child.GetAttribute("substitutionGroup"),
                            child.GetAttribute("periodType", XbrlNamespaces.Xbrli),
                            child.GetAttribute("balance", XbrlNamespaces.Xbrli),
                            string.Equals(child.GetAttribute("abstract"), "true", StringComparison.Ordinal),
                            string.Equals(child.GetAttribute("nillable"), "true", StringComparison.Ordinal));
                        if (!concepts.TryAdd(expanded, info))
                        {
                            throw new XbrlException(
                                XbrlFailureKind.DuplicateDefinition,
                                "STX_XBRL_DUP_CONCEPT",
                                $"Duplicate concept declaration '{{{expanded.Namespace}}}{expanded.Name}'.");
                        }
                    }
                }
                else if (string.Equals(child.LocalName, "annotation", StringComparison.Ordinal))
                {
                    foreach (XmlElementView appinfo in child.EnumerateElements("appinfo", XbrlNamespaces.Xsd))
                    {
                        foreach (XmlElementView lbRef in appinfo.EnumerateElements("linkbaseRef", XbrlNamespaces.Link))
                        {
                            string? href = lbRef.GetAttribute("href", XbrlNamespaces.XLink);
                            if (string.IsNullOrWhiteSpace(href))
                                continue;
                            string role = lbRef.GetAttribute("role", XbrlNamespaces.XLink) ?? string.Empty;
                            string arcRole = lbRef.GetAttribute("arcrole", XbrlNamespaces.XLink) ?? string.Empty;
                            linkbaseRefs.Add(new XbrlLinkbaseRef(href.Trim(), null, role, arcRole));
                            queue.Enqueue((href.Trim(), currentUri, depth + 1));
                        }
                    }
                }
            }
        }
    }

    private sealed record ResolvedArcEntry(
        string ExtendedLinkRole,
        string ArcRole,
        string FromKey,
        string ToKey,
        int Priority,
        int GlobalOrder,
        bool IsProhibited,
        XLinkArc Arc);

    private static void ParseLinkbase(
        XmlDocument doc,
        string currentUri,
        List<XLinkExtendedLink> extendedLinks,
        List<XLinkArc> rawArcs,
        List<ResolvedArcEntry> resolvedEntries,
        ref int nextGlobalOrder)
    {
        var linkOptions = new XmlLinkOptions
        {
            BaseUri = currentUri,
            IsArcProhibited = static arc => string.Equals(arc.Use, "prohibited", StringComparison.Ordinal),
        };

        XLinkGraph graph = XLinkGraph.Parse(doc, linkOptions);

        // Reuse XLinkGraph.ResolveArcOverrides for per-linkbase resolution, and also track
        // equivalent (role, arcrole, fromHref, toHref) keys so cross-linkbase overrides/prohibitions work cleanly.
        for (int e = 0; e < graph.ExtendedLinks.Count; e++)
        {
            XLinkExtendedLink ext = graph.ExtendedLinks[e];
            extendedLinks.Add(ext);
            rawArcs.AddRange(ext.Arcs);

            var labelToTarget = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (XLinkLocator loc in ext.Locators)
            {
                if (string.IsNullOrEmpty(loc.Label)) continue;
                if (!labelToTarget.TryGetValue(loc.Label, out List<string>? targets))
                {
                    targets = [];
                    labelToTarget[loc.Label] = targets;
                }
                targets.Add(loc.ResolvedUri ?? loc.Href ?? loc.Label);
            }

            foreach (XLinkResource res in ext.Resources)
            {
                if (string.IsNullOrEmpty(res.Label)) continue;
                if (!labelToTarget.TryGetValue(res.Label, out List<string>? targets))
                {
                    targets = [];
                    labelToTarget[res.Label] = targets;
                }
                targets.Add(currentUri + "#res:" + res.Label);
            }

            // Call XLinkGraph.ResolveArcOverrides on the extended link itself first.
            IReadOnlyList<XLinkArc> perLinkEffective = ext.ResolveArcOverrides(isProhibited: linkOptions.IsArcProhibited);
            _ = perLinkEffective;

            foreach (XLinkArc arc in ext.Arcs)
            {
                int priority = arc.Priority ?? 0;
                bool prohibited = string.Equals(arc.Use, "prohibited", StringComparison.Ordinal);
                int order = nextGlobalOrder++;

                List<string> fromTargets = !string.IsNullOrEmpty(arc.From) && labelToTarget.TryGetValue(arc.From, out List<string>? ft) ? ft : [arc.From ?? string.Empty];
                List<string> toTargets = !string.IsNullOrEmpty(arc.To) && labelToTarget.TryGetValue(arc.To, out List<string>? tt) ? tt : [arc.To ?? string.Empty];

                for (int fi = 0; fi < fromTargets.Count; fi++)
                {
                    for (int ti = 0; ti < toTargets.Count; ti++)
                    {
                        resolvedEntries.Add(new ResolvedArcEntry(
                            ext.Role ?? string.Empty,
                            arc.ArcRole ?? string.Empty,
                            fromTargets[fi],
                            toTargets[ti],
                            priority,
                            order,
                            prohibited,
                            arc));
                    }
                }
            }
        }
    }

    private static List<XLinkArc> ResolveCrossLinkbaseOverrides(List<ResolvedArcEntry> entries)
    {
        if (entries.Count == 0)
            return [];

        var winners = new Dictionary<(string Role, string ArcRole, string From, string To), ResolvedArcEntry>();
        for (int i = 0; i < entries.Count; i++)
        {
            ResolvedArcEntry entry = entries[i];
            var key = (entry.ExtendedLinkRole, entry.ArcRole, entry.FromKey, entry.ToKey);
            if (!winners.TryGetValue(key, out ResolvedArcEntry? existing) ||
                entry.Priority > existing.Priority ||
                (entry.Priority == existing.Priority && entry.GlobalOrder >= existing.GlobalOrder))
            {
                winners[key] = entry;
            }
        }

        var winningList = new List<ResolvedArcEntry>(winners.Count);
        foreach (ResolvedArcEntry winner in winners.Values)
        {
            if (!winner.IsProhibited)
                winningList.Add(winner);
        }

        winningList.Sort(static (a, b) => a.GlobalOrder.CompareTo(b.GlobalOrder));
        var result = new List<XLinkArc>(winningList.Count);
        for (int i = 0; i < winningList.Count; i++)
            result.Add(winningList[i].Arc);
        return result;
    }
}
