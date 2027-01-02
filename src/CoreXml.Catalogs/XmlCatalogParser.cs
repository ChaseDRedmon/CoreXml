using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.Catalogs;

internal static class XmlCatalogParser
{
    private static ReadOnlySpan<byte> CatalogNsUtf8 => "urn:oasis:names:tc:entity:xmlns:xml:catalog"u8;

    private static readonly Utf8XmlReaderOptions s_readerOptions = new()
    {
        MaxDepth = 64,
        SkipComments = true,
        SkipProcessingInstructions = true,
        SkipWhitespace = true,
    };

    internal sealed class CompileState
    {
        internal XmlCatalogOptions Options { get; }
        internal Func<string, ReadOnlyMemory<byte>?>? ExternalCatalogLoader { get; }
        internal string? RootDirectory { get; }
        internal string? CanonicalRootWithSep { get; }
        internal HashSet<string> ActiveUris { get; } = [with(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];
        internal Dictionary<string, XmlCatalog> Cache { get; } = [with(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];
        internal int TotalEntryCount { get; set; }

        internal CompileState(
            XmlCatalogOptions options,
            Func<string, ReadOnlyMemory<byte>?>? externalCatalogLoader,
            string? rootDirectory,
            string? canonicalRootWithSep)
        {
            Options = options;
            ExternalCatalogLoader = externalCatalogLoader;
            RootDirectory = rootDirectory;
            CanonicalRootWithSep = canonicalRootWithSep;
        }
    }

    private sealed class CatalogBuilder
    {
        internal Dictionary<string, string> PublicAll { get; } = [with(StringComparer.Ordinal)];
        internal Dictionary<string, string> PublicPreferPublic { get; } = [with(StringComparer.Ordinal)];
        internal Dictionary<string, string> System { get; } = [with(StringComparer.Ordinal)];
        internal Dictionary<string, string> Uri { get; } = [with(StringComparer.Ordinal)];
        internal List<XmlCatalog.RewriteEntry> RewriteSystem { get; } = [];
        internal List<XmlCatalog.RewriteEntry> RewriteUri { get; } = [];
        internal List<XmlCatalog.SuffixEntry> SystemSuffix { get; } = [];
        internal List<XmlCatalog.SuffixEntry> UriSuffix { get; } = [];
        internal List<XmlCatalog.DelegateEntry> DelegatePublicAll { get; } = [];
        internal List<XmlCatalog.DelegateEntry> DelegatePublicPreferPublic { get; } = [];
        internal List<XmlCatalog.DelegateEntry> DelegateSystem { get; } = [];
        internal List<XmlCatalog.DelegateEntry> DelegateUri { get; } = [];
        internal List<XmlCatalog.NextCatalogEntry> NextCatalogs { get; } = [];
        internal int EntryCount { get; set; }
        internal bool HasUnlinkedReferences { get; set; }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct CatalogAttrs
    {
        internal string? Prefer;
        internal string? PublicId;
        internal string? SystemId;
        internal string? Name;
        internal string? Uri;
        internal string? SystemIdStartString;
        internal string? UriStartString;
        internal string? PublicIdStartString;
        internal string? RewritePrefix;
        internal string? SystemIdSuffix;
        internal string? UriSuffix;
        internal string? Catalog;

        internal void Clear() => this = default;

        internal void Set(scoped ReadOnlySpan<byte> localUtf8, ref Utf8XmlReader reader)
        {
            switch (localUtf8.Length)
            {
                case 3:
                    if (localUtf8.SequenceEqual("uri"u8))
                        Uri = reader.GetString();
                    break;
                case 4:
                    if (localUtf8.SequenceEqual("name"u8))
                        Name = reader.GetString();
                    break;
                case 6:
                    if (localUtf8.SequenceEqual("prefer"u8))
                        Prefer = reader.GetString();
                    break;
                case 7:
                    if (localUtf8.SequenceEqual("catalog"u8))
                        Catalog = reader.GetString();
                    break;
                case 8:
                    if (localUtf8.SequenceEqual("publicId"u8))
                        PublicId = reader.GetString();
                    else if (localUtf8.SequenceEqual("systemId"u8))
                        SystemId = reader.GetString();
                    break;
                case 9:
                    if (localUtf8.SequenceEqual("uriSuffix"u8))
                        UriSuffix = reader.GetString();
                    break;
                case 13:
                    if (localUtf8.SequenceEqual("rewritePrefix"u8))
                        RewritePrefix = reader.GetString();
                    break;
                case 14:
                    if (localUtf8.SequenceEqual("uriStartString"u8))
                        UriStartString = reader.GetString();
                    else if (localUtf8.SequenceEqual("systemIdSuffix"u8))
                        SystemIdSuffix = reader.GetString();
                    break;
                case 19:
                    if (localUtf8.SequenceEqual("publicIdStartString"u8))
                        PublicIdStartString = reader.GetString();
                    else if (localUtf8.SequenceEqual("systemIdStartString"u8))
                        SystemIdStartString = reader.GetString();
                    break;
            }
        }
    }

    private readonly record struct Scope(XmlCatalogPrefer Prefer, string BaseUri);

    private ref struct TokenStream
    {
        internal Utf8XmlReader Reader;
        internal bool HasCurrent;
        internal readonly XmlCatalogOptions Options;
        internal readonly string CatalogUri;
        internal CatalogAttrs Attrs;
        internal string? XmlBase;

        internal TokenStream(ReadOnlySpan<byte> data, XmlCatalogOptions options, string catalogUri)
        {
            Reader = new Utf8XmlReader(data, isFinalBlock: true, state: new Utf8XmlReaderState(s_readerOptions));
            HasCurrent = false;
            Options = options;
            CatalogUri = catalogUri;
            Attrs = default;
            XmlBase = null;
        }

        internal bool MoveNext()
        {
            try
            {
                HasCurrent = Reader.Read();
                return HasCurrent;
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw XmlCatalogPathGuard.CreateException(
                    Options,
                    XmlCatalogFailureKind.DtdProhibited,
                    "DTD declarations are prohibited in XML catalog documents.",
                    $"DTD declaration prohibited in catalog '{CatalogUri}': {ex.Message}",
                    CatalogUri,
                    ex);
            }
            catch (XmlProcessingException ex)
            {
                throw XmlCatalogPathGuard.CreateException(
                    Options,
                    XmlCatalogFailureKind.SyntaxError,
                    "Malformed XML catalog document.",
                    $"Malformed XML catalog '{CatalogUri}': {ex.Message}",
                    CatalogUri,
                    ex);
            }
            catch (FormatException ex)
            {
                throw XmlCatalogPathGuard.CreateException(
                    Options,
                    XmlCatalogFailureKind.SyntaxError,
                    "Malformed XML catalog document.",
                    $"Malformed XML catalog '{CatalogUri}': {ex.Message}",
                    CatalogUri,
                    ex);
            }
            catch (NotSupportedException ex)
            {
                throw XmlCatalogPathGuard.CreateException(
                    Options,
                    XmlCatalogFailureKind.SyntaxError,
                    "Unsupported XML catalog encoding or declaration.",
                    $"Unsupported XML catalog encoding or declaration in '{CatalogUri}': {ex.Message}",
                    CatalogUri,
                    ex);
            }
        }
    }

    internal static XmlCatalog ParseDocument(
        ReadOnlySpan<byte> utf8Xml,
        string catalogUri,
        CompileState state,
        int delegationDepth,
        int nextCatalogDepth)
    {
        var stream = new TokenStream(utf8Xml, state.Options, catalogUri);
        using var ns = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag();
        var builder = new CatalogBuilder();

        while (stream.MoveNext() && stream.Reader.TokenType != XmlTokenType.StartElement)
        {
        }

        if (!stream.HasCurrent || stream.Reader.TokenType != XmlTokenType.StartElement)
        {
            throw XmlCatalogPathGuard.CreateException(
                state.Options,
                XmlCatalogFailureKind.SyntaxError,
                "XML catalog document does not contain a root <catalog> element.",
                $"XML catalog '{catalogUri}' does not contain a root <catalog> element.",
                catalogUri);
        }

        ReadStartTag(ref stream, startTag, ns);
        if (!startTag.ElementLocalNameUtf8.SequenceEqual("catalog"u8) ||
            !startTag.ElementNamespaceUriUtf8.SequenceEqual(CatalogNsUtf8))
        {
            throw XmlCatalogPathGuard.CreateException(
                state.Options,
                XmlCatalogFailureKind.SyntaxError,
                "Root element must be <catalog> in namespace 'urn:oasis:names:tc:entity:xmlns:xml:catalog'.",
                $"Root element in '{catalogUri}' must be <catalog> in namespace '{XmlCatalog.CatalogNamespace}'.",
                catalogUri);
        }

        XmlCatalogPrefer rootPrefer = ParsePrefer(in stream.Attrs, state.Options.DefaultPrefer, state.Options, catalogUri);
        string rootBase = ResolveScopeBase(catalogUri, stream.XmlBase);
        var rootScope = new Scope(rootPrefer, rootBase);

        ParseChildren(ref stream, startTag, ns, builder, state, rootScope, catalogUri, delegationDepth, nextCatalogDepth);
        ns.PopScope();

        XmlCatalog compiled = BuildCatalog(builder, rootBase, rootPrefer, state.Options);
        if (!string.IsNullOrEmpty(catalogUri))
            state.Cache[catalogUri] = compiled;
        return compiled;
    }

    private static void ParseChildren(
        ref TokenStream stream,
        Utf8XmlStartTag startTag,
        Utf8XmlNamespaceResolver ns,
        CatalogBuilder builder,
        CompileState state,
        Scope scope,
        string catalogUri,
        int delegationDepth,
        int nextCatalogDepth)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                return;
            }

            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            // Stage and declare all xmlns bindings BEFORE evaluating the element's resolved namespace.
            ReadStartTag(ref stream, startTag, ns);
            if (!startTag.ElementNamespaceUriUtf8.SequenceEqual(CatalogNsUtf8))
            {
                SkipElementBody(ref stream);
                ns.PopScope();
                continue;
            }

            string localName = DecodeCatalogElementName(startTag.ElementLocalNameUtf8);

            if (string.Equals(localName, "group", StringComparison.Ordinal))
            {
                XmlCatalogPrefer groupPrefer = ParsePrefer(in stream.Attrs, scope.Prefer, state.Options, catalogUri);
                string groupBase = stream.XmlBase is not null
                    ? XmlCatalogIdentifier.ResolveBaseUri(scope.BaseUri, stream.XmlBase)
                    : scope.BaseUri;
                ParseChildren(ref stream, startTag, ns, builder, state, new Scope(groupPrefer, groupBase), catalogUri, delegationDepth, nextCatalogDepth);
                ns.PopScope();
                continue;
            }

            string entryBase = stream.XmlBase is not null
                ? XmlCatalogIdentifier.ResolveBaseUri(scope.BaseUri, stream.XmlBase)
                : scope.BaseUri;

            ProcessEntry(localName, in stream.Attrs, builder, state, scope.Prefer, entryBase, catalogUri, delegationDepth, nextCatalogDepth);
            SkipElementBody(ref stream);
            ns.PopScope();
        }
    }

    private static void ProcessEntry(
        string localName,
        in CatalogAttrs attrs,
        CatalogBuilder builder,
        CompileState state,
        XmlCatalogPrefer effectivePrefer,
        string entryBase,
        string catalogUri,
        int delegationDepth,
        int nextCatalogDepth)
    {
        switch (localName)
        {
            case "public":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string publicId = RequireAttr(attrs.PublicId, "publicId", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs.Uri, "uri", localName, state.Options, catalogUri);
                string normalizedId = XmlCatalogIdentifier.NormalizePublicId(publicId);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                // First entry wins per OASIS XML Catalogs 1.1 §7.1.2.
                builder.PublicAll.TryAdd(normalizedId, resolvedUri);
                if (effectivePrefer == XmlCatalogPrefer.Public)
                    builder.PublicPreferPublic.TryAdd(normalizedId, resolvedUri);
                break;
            }
            case "system":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string systemId = RequireAttr(attrs.SystemId, "systemId", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs.Uri, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.System.TryAdd(systemId, resolvedUri);
                break;
            }
            case "uri":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string name = RequireAttr(attrs.Name, "name", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs.Uri, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.Uri.TryAdd(name, resolvedUri);
                break;
            }
            case "rewriteSystem":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs.SystemIdStartString, "systemIdStartString", localName, state.Options, catalogUri);
                string prefix = RequireAttr(attrs.RewritePrefix, "rewritePrefix", localName, state.Options, catalogUri);
                string resolvedPrefix = XmlCatalogIdentifier.ResolveBaseUri(entryBase, prefix);
                builder.RewriteSystem.Add(new XmlCatalog.RewriteEntry(start, resolvedPrefix));
                break;
            }
            case "rewriteURI":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs.UriStartString, "uriStartString", localName, state.Options, catalogUri);
                string prefix = RequireAttr(attrs.RewritePrefix, "rewritePrefix", localName, state.Options, catalogUri);
                string resolvedPrefix = XmlCatalogIdentifier.ResolveBaseUri(entryBase, prefix);
                builder.RewriteUri.Add(new XmlCatalog.RewriteEntry(start, resolvedPrefix));
                break;
            }
            case "systemSuffix":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string suffix = RequireAttr(attrs.SystemIdSuffix, "systemIdSuffix", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs.Uri, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.SystemSuffix.Add(new XmlCatalog.SuffixEntry(suffix, resolvedUri));
                break;
            }
            case "uriSuffix":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string suffix = RequireAttr(attrs.UriSuffix, "uriSuffix", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs.Uri, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.UriSuffix.Add(new XmlCatalog.SuffixEntry(suffix, resolvedUri));
                break;
            }
            case "delegatePublic":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs.PublicIdStartString, "publicIdStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs.Catalog, "catalog", localName, state.Options, catalogUri);
                string normalizedStart = XmlCatalogIdentifier.NormalizePublicId(start);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                var entry = new XmlCatalog.DelegateEntry(normalizedStart, resolvedCatalogUri, child);
                builder.DelegatePublicAll.Add(entry);
                if (effectivePrefer == XmlCatalogPrefer.Public)
                    builder.DelegatePublicPreferPublic.Add(entry);
                break;
            }
            case "delegateSystem":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs.SystemIdStartString, "systemIdStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs.Catalog, "catalog", localName, state.Options, catalogUri);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.DelegateSystem.Add(new XmlCatalog.DelegateEntry(start, resolvedCatalogUri, child));
                break;
            }
            case "delegateURI":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs.UriStartString, "uriStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs.Catalog, "catalog", localName, state.Options, catalogUri);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.DelegateUri.Add(new XmlCatalog.DelegateEntry(start, resolvedCatalogUri, child));
                break;
            }
            case "nextCatalog":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string catalogRef = RequireAttr(attrs.Catalog, "catalog", localName, state.Options, catalogUri);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: false, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.NextCatalogs.Add(new XmlCatalog.NextCatalogEntry(resolvedCatalogUri, child));
                break;
            }
        }
    }

    private static XmlCatalog? TryLoadChildCatalog(
        string resolvedCatalogUri,
        CompileState state,
        bool isDelegation,
        int delegationDepth,
        int nextCatalogDepth,
        CatalogBuilder builder,
        string parentCatalogUri)
    {
        bool hasLoader = state.CanonicalRootWithSep is not null || state.ExternalCatalogLoader is not null;
        if (!hasLoader)
        {
            builder.HasUnlinkedReferences = true;
            return null;
        }

        if (isDelegation)
        {
            if (delegationDepth >= state.Options.MaxDelegationDepth)
            {
                throw XmlCatalogPathGuard.CreateException(
                    state.Options,
                    XmlCatalogFailureKind.MaxDelegationDepthExceeded,
                    $"Catalog delegation depth exceeds MaxDelegationDepth ({XmlCatalogIdentifier.FormatInt(state.Options.MaxDelegationDepth)}).",
                    $"Catalog delegation from '{parentCatalogUri}' to '{resolvedCatalogUri}' exceeds MaxDelegationDepth ({XmlCatalogIdentifier.FormatInt(state.Options.MaxDelegationDepth)}).",
                    parentCatalogUri);
            }
        }
        else if (nextCatalogDepth >= state.Options.MaxNextCatalogDepth)
        {
            throw XmlCatalogPathGuard.CreateException(
                state.Options,
                XmlCatalogFailureKind.MaxNextCatalogDepthExceeded,
                $"Catalog nextCatalog depth exceeds MaxNextCatalogDepth ({XmlCatalogIdentifier.FormatInt(state.Options.MaxNextCatalogDepth)}).",
                $"Catalog nextCatalog from '{parentCatalogUri}' to '{resolvedCatalogUri}' exceeds MaxNextCatalogDepth ({XmlCatalogIdentifier.FormatInt(state.Options.MaxNextCatalogDepth)}).",
                parentCatalogUri);
        }

        string canonicalKey;
        ReadOnlyMemory<byte> bytes;

        if (state.CanonicalRootWithSep is not null)
        {
            canonicalKey = XmlCatalogPathGuard.ResolveAndVerifyFilePath(state.CanonicalRootWithSep, resolvedCatalogUri, state.Options);
            if (state.ActiveUris.Contains(canonicalKey))
            {
                throw XmlCatalogPathGuard.CreateException(
                    state.Options,
                    XmlCatalogFailureKind.CyclicReference,
                    "Cyclic catalog reference detected.",
                    $"Cyclic catalog reference detected involving '{canonicalKey}'.",
                    parentCatalogUri);
            }

            if (state.Cache.TryGetValue(canonicalKey, out XmlCatalog? cached))
                return cached;

            bytes = XmlCatalogPathGuard.ReadBoundedFile(canonicalKey, state.Options.MaxCatalogBytes, state.Options);
        }
        else
        {
            canonicalKey = XmlCatalogPathGuard.NormalizeVirtualPath(resolvedCatalogUri, state.Options);
            if (state.ActiveUris.Contains(canonicalKey))
            {
                throw XmlCatalogPathGuard.CreateException(
                    state.Options,
                    XmlCatalogFailureKind.CyclicReference,
                    "Cyclic catalog reference detected.",
                    $"Cyclic catalog reference detected involving '{canonicalKey}'.",
                    parentCatalogUri);
            }

            if (state.Cache.TryGetValue(canonicalKey, out XmlCatalog? cached))
                return cached;

            ReadOnlyMemory<byte>? loaded = state.ExternalCatalogLoader!.Invoke(canonicalKey);
            if (loaded is null)
            {
                builder.HasUnlinkedReferences = true;
                return null;
            }

            if (loaded.Value.Length > state.Options.MaxCatalogBytes)
            {
                throw XmlCatalogPathGuard.CreateException(
                    state.Options,
                    XmlCatalogFailureKind.LimitExceeded,
                    $"Referenced catalog exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(state.Options.MaxCatalogBytes)}).",
                    $"Referenced catalog '{canonicalKey}' exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(state.Options.MaxCatalogBytes)}).",
                    canonicalKey);
            }

            bytes = loaded.Value;
        }

        state.ActiveUris.Add(canonicalKey);
        try
        {
            return ParseDocument(
                bytes.Span,
                canonicalKey,
                state,
                isDelegation ? delegationDepth + 1 : delegationDepth,
                isDelegation ? 0 : nextCatalogDepth + 1);
        }
        finally
        {
            state.ActiveUris.Remove(canonicalKey);
        }
    }

    private static XmlCatalog BuildCatalog(
        CatalogBuilder builder,
        string rootBase,
        XmlCatalogPrefer rootPrefer,
        XmlCatalogOptions options)
    {
        XmlCatalogRadixTrie rewriteSysTrie = XmlCatalogRadixTrie.BuildFirstMatch(builder.RewriteSystem, static e => e.Prefix, reversed: false);
        XmlCatalogRadixTrie rewriteUriTrie = XmlCatalogRadixTrie.BuildFirstMatch(builder.RewriteUri, static e => e.Prefix, reversed: false);
        XmlCatalogRadixTrie sysSuffixTrie = XmlCatalogRadixTrie.BuildFirstMatch(builder.SystemSuffix, static e => e.Suffix, reversed: true);
        XmlCatalogRadixTrie uriSuffixTrie = XmlCatalogRadixTrie.BuildFirstMatch(builder.UriSuffix, static e => e.Suffix, reversed: true);

        XmlCatalogRadixTrie delPubAllTrie = XmlCatalogRadixTrie.BuildGrouped(builder.DelegatePublicAll, static e => e.Prefix, out XmlCatalog.DelegateEntry[] delPubAll);
        XmlCatalogRadixTrie delPubPrefTrie = XmlCatalogRadixTrie.BuildGrouped(builder.DelegatePublicPreferPublic, static e => e.Prefix, out XmlCatalog.DelegateEntry[] delPubPref);
        XmlCatalogRadixTrie delSysTrie = XmlCatalogRadixTrie.BuildGrouped(builder.DelegateSystem, static e => e.Prefix, out XmlCatalog.DelegateEntry[] delSys);
        XmlCatalogRadixTrie delUriTrie = XmlCatalogRadixTrie.BuildGrouped(builder.DelegateUri, static e => e.Prefix, out XmlCatalog.DelegateEntry[] delUri);

        return new XmlCatalog(
            baseUri: rootBase,
            defaultPrefer: rootPrefer,
            entryCount: builder.EntryCount,
            maxDelegationDepth: options.MaxDelegationDepth,
            maxNextCatalogDepth: options.MaxNextCatalogDepth,
            publicAll: builder.PublicAll.Count == 0 ? FrozenDictionary<string, string>.Empty : builder.PublicAll.ToFrozenDictionary(StringComparer.Ordinal),
            publicPreferPublic: builder.PublicPreferPublic.Count == 0 ? FrozenDictionary<string, string>.Empty : builder.PublicPreferPublic.ToFrozenDictionary(StringComparer.Ordinal),
            system: builder.System.Count == 0 ? FrozenDictionary<string, string>.Empty : builder.System.ToFrozenDictionary(StringComparer.Ordinal),
            uri: builder.Uri.Count == 0 ? FrozenDictionary<string, string>.Empty : builder.Uri.ToFrozenDictionary(StringComparer.Ordinal),
            rewriteSystem: builder.RewriteSystem.Count == 0 ? [] : [.. builder.RewriteSystem],
            rewriteSystemTrie: rewriteSysTrie,
            rewriteUri: builder.RewriteUri.Count == 0 ? [] : [.. builder.RewriteUri],
            rewriteUriTrie: rewriteUriTrie,
            systemSuffix: builder.SystemSuffix.Count == 0 ? [] : [.. builder.SystemSuffix],
            systemSuffixTrie: sysSuffixTrie,
            uriSuffix: builder.UriSuffix.Count == 0 ? [] : [.. builder.UriSuffix],
            uriSuffixTrie: uriSuffixTrie,
            delegatePublicAll: delPubAll,
            delegatePublicAllTrie: delPubAllTrie,
            delegatePublicPreferPublic: delPubPref,
            delegatePublicPreferPublicTrie: delPubPrefTrie,
            delegateSystem: delSys,
            delegateSystemTrie: delSysTrie,
            delegateUri: delUri,
            delegateUriTrie: delUriTrie,
            nextCatalogs: builder.NextCatalogs.Count == 0 ? [] : [.. builder.NextCatalogs])
        {
            HasUnlinkedReferences = builder.HasUnlinkedReferences,
        };
    }

    private static void IncrementEntryCount(CatalogBuilder builder, CompileState state, string catalogUri)
    {
        builder.EntryCount++;
        state.TotalEntryCount++;
        if (state.TotalEntryCount > state.Options.MaxEntries)
        {
            throw XmlCatalogPathGuard.CreateException(
                state.Options,
                XmlCatalogFailureKind.LimitExceeded,
                $"Catalog entry count exceeds MaxEntries ({XmlCatalogIdentifier.FormatInt(state.Options.MaxEntries)}).",
                $"Catalog '{catalogUri}' exceeded MaxEntries ({XmlCatalogIdentifier.FormatInt(state.Options.MaxEntries)}).",
                catalogUri);
        }
    }

    private static string RequireAttr(
        string? value,
        string name,
        string elementName,
        XmlCatalogOptions options,
        string catalogUri)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw XmlCatalogPathGuard.CreateException(
                options,
                XmlCatalogFailureKind.InvalidEntry,
                $"Catalog element <{elementName}> is missing required attribute '{name}'.",
                $"Catalog '{catalogUri}': element <{elementName}> is missing required attribute '{name}'.",
                catalogUri);
        }

        return value;
    }

    private static XmlCatalogPrefer ParsePrefer(
        in CatalogAttrs attrs,
        XmlCatalogPrefer fallback,
        XmlCatalogOptions options,
        string catalogUri)
    {
        string? value = attrs.Prefer;
        if (value is null)
            return fallback;

        if (string.Equals(value, "public", StringComparison.Ordinal))
            return XmlCatalogPrefer.Public;
        if (string.Equals(value, "system", StringComparison.Ordinal))
            return XmlCatalogPrefer.System;

        throw XmlCatalogPathGuard.CreateException(
            options,
            XmlCatalogFailureKind.InvalidEntry,
            "Invalid catalog 'prefer' attribute value. Expected 'public' or 'system'.",
            $"Catalog '{catalogUri}': invalid 'prefer' attribute value '{value}'. Expected 'public' or 'system'.",
            catalogUri);
    }

    private static string ResolveScopeBase(string catalogUri, string? xmlBase)
    {
        string dirBase = XmlCatalogIdentifier.GetDirectoryBaseUri(catalogUri);
        if (xmlBase is null)
            return dirBase;

        return XmlCatalogIdentifier.ResolveBaseUri(dirBase, xmlBase);
    }

    private static void ReadStartTag(ref TokenStream stream, Utf8XmlStartTag startTag, Utf8XmlNamespaceResolver ns)
    {
        stream.Attrs.Clear();
        stream.XmlBase = null;
        startTag.SetElement(in stream.Reader);
        ns.PushScope();

        while (stream.MoveNext() && stream.Reader.TokenType == XmlTokenType.Attribute)
        {
            ReadOnlySpan<byte> prefixUtf8 = stream.Reader.PrefixSpan;
            ReadOnlySpan<byte> localUtf8 = stream.Reader.LocalNameSpan;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefixUtf8, localUtf8, out ReadOnlySpan<byte> declaredPrefix))
            {
                try
                {
                    _ = ns.DeclareAttributeValue(declaredPrefix, ref stream.Reader);
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
                {
                    throw XmlCatalogPathGuard.CreateException(
                        stream.Options,
                        XmlCatalogFailureKind.SyntaxError,
                        "Invalid XML namespace declaration in catalog document.",
                        $"Invalid XML namespace declaration in catalog '{stream.CatalogUri}': {ex.Message}",
                        stream.CatalogUri,
                        ex);
                }
            }
            else
            {
                try
                {
                    startTag.AddAttribute(in stream.Reader, skipNamespaceDeclarations: true);
                    if (prefixUtf8.SequenceEqual("xml"u8) && localUtf8.SequenceEqual("base"u8))
                    {
                        stream.XmlBase = stream.Reader.GetString();
                    }
                    else if (prefixUtf8.IsEmpty)
                    {
                        stream.Attrs.Set(localUtf8, ref stream.Reader);
                    }
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
                {
                    throw XmlCatalogPathGuard.CreateException(
                        stream.Options,
                        XmlCatalogFailureKind.SyntaxError,
                        "Malformed XML attribute in catalog document.",
                        $"Malformed XML attribute in catalog '{stream.CatalogUri}': {ex.Message}",
                        stream.CatalogUri,
                        ex);
                }
            }
        }

        if (!startTag.TryResolveNamespaces(ns, out ReadOnlySpan<byte> unboundPrefix))
        {
            string prefix = Encoding.UTF8.GetString(unboundPrefix);
            throw XmlCatalogPathGuard.CreateException(
                stream.Options,
                XmlCatalogFailureKind.SyntaxError,
                "Undeclared XML namespace prefix in catalog document.",
                $"Undeclared XML namespace prefix '{prefix}' in catalog '{stream.CatalogUri}'.",
                stream.CatalogUri);
        }
    }

    private static void SkipElementBody(ref TokenStream stream)
    {
        int depth = 1;
        while (depth > 0 && stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (stream.Reader.TokenType == XmlTokenType.EndElement)
                depth--;
            stream.MoveNext();
        }
    }

    private static string DecodeCatalogElementName(ReadOnlySpan<byte> localUtf8) => localUtf8.Length switch
    {
        3 => localUtf8.SequenceEqual("uri"u8) ? "uri" : Encoding.UTF8.GetString(localUtf8),
        5 => localUtf8.SequenceEqual("group"u8) ? "group" : Encoding.UTF8.GetString(localUtf8),
        6 => localUtf8.SequenceEqual("public"u8) ? "public" : localUtf8.SequenceEqual("system"u8) ? "system" : Encoding.UTF8.GetString(localUtf8),
        9 => localUtf8.SequenceEqual("uriSuffix"u8) ? "uriSuffix" : Encoding.UTF8.GetString(localUtf8),
        10 => localUtf8.SequenceEqual("rewriteURI"u8) ? "rewriteURI" : Encoding.UTF8.GetString(localUtf8),
        11 => localUtf8.SequenceEqual("nextCatalog"u8) ? "nextCatalog" : localUtf8.SequenceEqual("delegateURI"u8) ? "delegateURI" : Encoding.UTF8.GetString(localUtf8),
        12 => localUtf8.SequenceEqual("systemSuffix"u8) ? "systemSuffix" : Encoding.UTF8.GetString(localUtf8),
        13 => localUtf8.SequenceEqual("rewriteSystem"u8) ? "rewriteSystem" : Encoding.UTF8.GetString(localUtf8),
        14 => localUtf8.SequenceEqual("delegatePublic"u8) ? "delegatePublic" : localUtf8.SequenceEqual("delegateSystem"u8) ? "delegateSystem" : Encoding.UTF8.GetString(localUtf8),
        _ => Encoding.UTF8.GetString(localUtf8),
    };
}
