using System.Collections.Frozen;
using System.Text;

namespace System.Text.Xml.Catalogs;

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
        internal HashSet<string> ActiveUris { get; } = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        internal Dictionary<string, XmlCatalog> Cache { get; } = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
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
        internal Dictionary<string, string> PublicAll { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> PublicPreferPublic { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> System { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> Uri { get; } = new(StringComparer.Ordinal);
        internal List<(string Prefix, string RewritePrefix, int Order)> RewriteSystem { get; } = [];
        internal List<(string Prefix, string RewritePrefix, int Order)> RewriteUri { get; } = [];
        internal List<(string Suffix, string Uri, int Order)> SystemSuffix { get; } = [];
        internal List<(string Suffix, string Uri, int Order)> UriSuffix { get; } = [];
        internal List<(string Prefix, string CatalogUri, XmlCatalog? Compiled, int Order)> DelegatePublicAll { get; } = [];
        internal List<(string Prefix, string CatalogUri, XmlCatalog? Compiled, int Order)> DelegatePublicPreferPublic { get; } = [];
        internal List<(string Prefix, string CatalogUri, XmlCatalog? Compiled, int Order)> DelegateSystem { get; } = [];
        internal List<(string Prefix, string CatalogUri, XmlCatalog? Compiled, int Order)> DelegateUri { get; } = [];
        internal List<XmlCatalog.NextCatalogEntry> NextCatalogs { get; } = [];
        internal int EntryCount { get; set; }
        internal bool HasUnlinkedReferences { get; set; }
    }

    private readonly record struct Scope(XmlCatalogPrefer Prefer, string BaseUri);

    private ref struct TokenStream
    {
        internal Utf8XmlReader Reader;
        internal bool HasCurrent;
        internal readonly XmlCatalogOptions Options;
        internal readonly string CatalogUri;
        internal readonly Dictionary<string, string> Attrs;
        internal string? XmlBase;

        internal TokenStream(ReadOnlySpan<byte> data, XmlCatalogOptions options, string catalogUri)
        {
            Reader = new Utf8XmlReader(data, isFinalBlock: true, state: new Utf8XmlReaderState(s_readerOptions));
            HasCurrent = false;
            Options = options;
            CatalogUri = catalogUri;
            Attrs = new Dictionary<string, string>(StringComparer.Ordinal);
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
        var ns = new Utf8XmlNamespaceResolver();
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

        ReadOnlySpan<byte> rootPrefix = stream.Reader.PrefixSpan;
        ReadOnlySpan<byte> rootLocal = stream.Reader.LocalNameSpan;
        ns.PushScope();
        ReadAttributesAndAdvance(ref stream, ns);

        if (!IsCatalogElement(rootPrefix, rootLocal, "catalog"u8, ns))
        {
            throw XmlCatalogPathGuard.CreateException(
                state.Options,
                XmlCatalogFailureKind.SyntaxError,
                "Root element must be <catalog> in namespace 'urn:oasis:names:tc:entity:xmlns:xml:catalog'.",
                $"Root element in '{catalogUri}' must be <catalog> in namespace '{XmlCatalog.CatalogNamespace}'.",
                catalogUri);
        }

        XmlCatalogPrefer rootPrefer = ParsePrefer(stream.Attrs, state.Options.DefaultPrefer, state.Options, catalogUri);
        string rootBase = ResolveScopeBase(catalogUri, stream.XmlBase);
        var rootScope = new Scope(rootPrefer, rootBase);

        ParseChildren(ref stream, ns, builder, state, rootScope, catalogUri, delegationDepth, nextCatalogDepth);
        ns.PopScope();

        XmlCatalog compiled = BuildCatalog(builder, rootBase, rootPrefer, state.Options);
        if (!string.IsNullOrEmpty(catalogUri))
            state.Cache[catalogUri] = compiled;
        return compiled;
    }

    private static void ParseChildren(
        ref TokenStream stream,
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

            ReadOnlySpan<byte> elemPrefix = stream.Reader.PrefixSpan;
            ReadOnlySpan<byte> elemLocal = stream.Reader.LocalNameSpan;

            if (!IsCatalogNamespace(elemPrefix, ns))
            {
                ns.PushScope();
                ReadAttributesAndAdvance(ref stream, ns);
                SkipElementBody(ref stream);
                ns.PopScope();
                continue;
            }

            string localName = DecodeCatalogElementName(elemLocal);
            ns.PushScope();
            ReadAttributesAndAdvance(ref stream, ns);

            if (string.Equals(localName, "group", StringComparison.Ordinal))
            {
                XmlCatalogPrefer groupPrefer = ParsePrefer(stream.Attrs, scope.Prefer, state.Options, catalogUri);
                string groupBase = stream.XmlBase is not null
                    ? XmlCatalogIdentifier.ResolveBaseUri(scope.BaseUri, stream.XmlBase)
                    : scope.BaseUri;
                ParseChildren(ref stream, ns, builder, state, new Scope(groupPrefer, groupBase), catalogUri, delegationDepth, nextCatalogDepth);
                ns.PopScope();
                continue;
            }

            string entryBase = stream.XmlBase is not null
                ? XmlCatalogIdentifier.ResolveBaseUri(scope.BaseUri, stream.XmlBase)
                : scope.BaseUri;

            ProcessEntry(localName, stream.Attrs, builder, state, scope.Prefer, entryBase, catalogUri, delegationDepth, nextCatalogDepth);
            SkipElementBody(ref stream);
            ns.PopScope();
        }
    }

    private static void ProcessEntry(
        string localName,
        Dictionary<string, string> attrs,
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
                string publicId = RequireAttr(attrs, "publicId", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs, "uri", localName, state.Options, catalogUri);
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
                string systemId = RequireAttr(attrs, "systemId", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.System.TryAdd(systemId, resolvedUri);
                break;
            }
            case "uri":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string name = RequireAttr(attrs, "name", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.Uri.TryAdd(name, resolvedUri);
                break;
            }
            case "rewriteSystem":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs, "systemIdStartString", localName, state.Options, catalogUri);
                string prefix = RequireAttr(attrs, "rewritePrefix", localName, state.Options, catalogUri);
                string resolvedPrefix = XmlCatalogIdentifier.ResolveBaseUri(entryBase, prefix);
                builder.RewriteSystem.Add((start, resolvedPrefix, builder.EntryCount));
                break;
            }
            case "rewriteURI":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs, "uriStartString", localName, state.Options, catalogUri);
                string prefix = RequireAttr(attrs, "rewritePrefix", localName, state.Options, catalogUri);
                string resolvedPrefix = XmlCatalogIdentifier.ResolveBaseUri(entryBase, prefix);
                builder.RewriteUri.Add((start, resolvedPrefix, builder.EntryCount));
                break;
            }
            case "systemSuffix":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string suffix = RequireAttr(attrs, "systemIdSuffix", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.SystemSuffix.Add((suffix, resolvedUri, builder.EntryCount));
                break;
            }
            case "uriSuffix":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string suffix = RequireAttr(attrs, "uriSuffix", localName, state.Options, catalogUri);
                string uri = RequireAttr(attrs, "uri", localName, state.Options, catalogUri);
                string resolvedUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, uri);
                builder.UriSuffix.Add((suffix, resolvedUri, builder.EntryCount));
                break;
            }
            case "delegatePublic":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs, "publicIdStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs, "catalog", localName, state.Options, catalogUri);
                string normalizedStart = XmlCatalogIdentifier.NormalizePublicId(start);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.DelegatePublicAll.Add((normalizedStart, resolvedCatalogUri, child, builder.EntryCount));
                if (effectivePrefer == XmlCatalogPrefer.Public)
                    builder.DelegatePublicPreferPublic.Add((normalizedStart, resolvedCatalogUri, child, builder.EntryCount));
                break;
            }
            case "delegateSystem":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs, "systemIdStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs, "catalog", localName, state.Options, catalogUri);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.DelegateSystem.Add((start, resolvedCatalogUri, child, builder.EntryCount));
                break;
            }
            case "delegateURI":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string start = RequireAttr(attrs, "uriStartString", localName, state.Options, catalogUri);
                string catalogRef = RequireAttr(attrs, "catalog", localName, state.Options, catalogUri);
                string resolvedCatalogUri = XmlCatalogIdentifier.ResolveBaseUri(entryBase, catalogRef);
                XmlCatalog? child = TryLoadChildCatalog(resolvedCatalogUri, state, isDelegation: true, delegationDepth, nextCatalogDepth, builder, catalogUri);
                builder.DelegateUri.Add((start, resolvedCatalogUri, child, builder.EntryCount));
                break;
            }
            case "nextCatalog":
            {
                IncrementEntryCount(builder, state, catalogUri);
                string catalogRef = RequireAttr(attrs, "catalog", localName, state.Options, catalogUri);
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
        builder.RewriteSystem.Sort(static (a, b) =>
        {
            int cmp = b.Prefix.Length.CompareTo(a.Prefix.Length);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        builder.RewriteUri.Sort(static (a, b) =>
        {
            int cmp = b.Prefix.Length.CompareTo(a.Prefix.Length);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        builder.SystemSuffix.Sort(static (a, b) =>
        {
            int cmp = b.Suffix.Length.CompareTo(a.Suffix.Length);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        builder.UriSuffix.Sort(static (a, b) =>
        {
            int cmp = b.Suffix.Length.CompareTo(a.Suffix.Length);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        XmlCatalog.DelegateEntry[] delPubAll = SortDelegates(builder.DelegatePublicAll);
        XmlCatalog.DelegateEntry[] delPubPref = SortDelegates(builder.DelegatePublicPreferPublic);
        XmlCatalog.DelegateEntry[] delSys = SortDelegates(builder.DelegateSystem);
        XmlCatalog.DelegateEntry[] delUri = SortDelegates(builder.DelegateUri);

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
            rewriteSystem: ToRewriteArray(builder.RewriteSystem),
            rewriteUri: ToRewriteArray(builder.RewriteUri),
            systemSuffix: ToSuffixArray(builder.SystemSuffix),
            uriSuffix: ToSuffixArray(builder.UriSuffix),
            delegatePublicAll: delPubAll,
            delegatePublicPreferPublic: delPubPref,
            delegateSystem: delSys,
            delegateUri: delUri,
            nextCatalogs: builder.NextCatalogs.Count == 0 ? [] : [.. builder.NextCatalogs])
        {
            HasUnlinkedReferences = builder.HasUnlinkedReferences,
        };
    }

    private static XmlCatalog.RewriteEntry[] ToRewriteArray(List<(string Prefix, string RewritePrefix, int Order)> list)
    {
        if (list.Count == 0)
            return [];

        var result = new XmlCatalog.RewriteEntry[list.Count];
        for (int i = 0; i < list.Count; i++)
            result[i] = new XmlCatalog.RewriteEntry(list[i].Prefix, list[i].RewritePrefix);
        return result;
    }

    private static XmlCatalog.SuffixEntry[] ToSuffixArray(List<(string Suffix, string Uri, int Order)> list)
    {
        if (list.Count == 0)
            return [];

        var result = new XmlCatalog.SuffixEntry[list.Count];
        for (int i = 0; i < list.Count; i++)
            result[i] = new XmlCatalog.SuffixEntry(list[i].Suffix, list[i].Uri);
        return result;
    }

    private static XmlCatalog.DelegateEntry[] SortDelegates(List<(string Prefix, string CatalogUri, XmlCatalog? Compiled, int Order)> list)
    {
        if (list.Count == 0)
            return [];

        list.Sort(static (a, b) =>
        {
            int cmp = b.Prefix.Length.CompareTo(a.Prefix.Length);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var result = new XmlCatalog.DelegateEntry[list.Count];
        for (int i = 0; i < list.Count; i++)
            result[i] = new XmlCatalog.DelegateEntry(list[i].Prefix, list[i].CatalogUri, list[i].Compiled);
        return result;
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
        Dictionary<string, string> attrs,
        string name,
        string elementName,
        XmlCatalogOptions options,
        string catalogUri)
    {
        if (!attrs.TryGetValue(name, out string? value) || value.Length == 0)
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
        Dictionary<string, string> attrs,
        XmlCatalogPrefer fallback,
        XmlCatalogOptions options,
        string catalogUri)
    {
        if (!attrs.TryGetValue("prefer", out string? value))
            return fallback;

        if (string.Equals(value, "public", StringComparison.Ordinal))
            return XmlCatalogPrefer.Public;
        if (string.Equals(value, "system", StringComparison.Ordinal))
            return XmlCatalogPrefer.System;

        throw XmlCatalogPathGuard.CreateException(
            options,
            XmlCatalogFailureKind.InvalidEntry,
            $"Invalid catalog 'prefer' attribute value '{value}'. Expected 'public' or 'system'.",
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

    private static void ReadAttributesAndAdvance(ref TokenStream stream, Utf8XmlNamespaceResolver ns)
    {
        Dictionary<string, string> attrs = stream.Attrs;
        attrs.Clear();
        stream.XmlBase = null;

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
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
            else if (prefixUtf8.SequenceEqual("xml"u8) && localUtf8.SequenceEqual("base"u8))
            {
                stream.XmlBase = stream.Reader.GetString();
            }
            else if (prefixUtf8.IsEmpty)
            {
                attrs[DecodeCatalogAttrName(localUtf8)] = stream.Reader.GetString();
            }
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

    private static bool IsCatalogElement(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> local, ReadOnlySpan<byte> expectedLocal, Utf8XmlNamespaceResolver ns) =>
        local.SequenceEqual(expectedLocal) && IsCatalogNamespace(prefix, ns);

    private static bool IsCatalogNamespace(ReadOnlySpan<byte> prefix, Utf8XmlNamespaceResolver ns)
    {
        // Note: per OASIS XML Catalogs 1.1, catalog elements must be in urn:oasis:names:tc:entity:xmlns:xml:catalog.
        if (ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uriUtf8))
            return uriUtf8.SequenceEqual(CatalogNsUtf8);

        return false;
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

    private static string DecodeCatalogAttrName(ReadOnlySpan<byte> localUtf8) => localUtf8.Length switch
    {
        3 => localUtf8.SequenceEqual("uri"u8) ? "uri" : Encoding.UTF8.GetString(localUtf8),
        4 => localUtf8.SequenceEqual("name"u8) ? "name" : Encoding.UTF8.GetString(localUtf8),
        6 => localUtf8.SequenceEqual("prefer"u8) ? "prefer" : Encoding.UTF8.GetString(localUtf8),
        7 => localUtf8.SequenceEqual("catalog"u8) ? "catalog" : Encoding.UTF8.GetString(localUtf8),
        8 => localUtf8.SequenceEqual("publicId"u8) ? "publicId" : localUtf8.SequenceEqual("systemId"u8) ? "systemId" : Encoding.UTF8.GetString(localUtf8),
        9 => localUtf8.SequenceEqual("uriSuffix"u8) ? "uriSuffix" : Encoding.UTF8.GetString(localUtf8),
        13 => localUtf8.SequenceEqual("rewritePrefix"u8) ? "rewritePrefix" : Encoding.UTF8.GetString(localUtf8),
        14 => localUtf8.SequenceEqual("uriStartString"u8) ? "uriStartString" : localUtf8.SequenceEqual("systemIdSuffix"u8) ? "systemIdSuffix" : Encoding.UTF8.GetString(localUtf8),
        19 => localUtf8.SequenceEqual("publicIdStartString"u8) ? "publicIdStartString" : localUtf8.SequenceEqual("systemIdStartString"u8) ? "systemIdStartString" : Encoding.UTF8.GetString(localUtf8),
        _ => Encoding.UTF8.GetString(localUtf8),
    };
}
