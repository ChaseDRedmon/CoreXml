using System.Globalization;
using System.Text.RegularExpressions;
using CoreXml.Schema.Datatypes;

namespace CoreXml.Schema.Model;

internal sealed class CompiledSchemaIndex
{
    internal Dictionary<XsdQName, CompiledElementDecl> GlobalElements { get; } = [];
    internal Dictionary<XsdQName, CompiledAttributeUse> GlobalAttributes { get; } = [];
    internal Dictionary<XsdQName, CompiledType> GlobalTypes { get; } = [];
}

internal sealed class XsdSchemaCompiler
{
    private readonly XmlSchemaCompilationOptions _options;
    private readonly Dictionary<XsdQName, XsdElementAst> _astElements = [];
    private readonly Dictionary<XsdQName, XsdAttributeAst> _astAttributes = [];
    private readonly Dictionary<XsdQName, XsdSimpleTypeAst> _astSimpleTypes = [];
    private readonly Dictionary<XsdQName, XsdComplexTypeAst> _astComplexTypes = [];
    private readonly Dictionary<XsdQName, XsdGroupAst> _astGroups = [];
    private readonly Dictionary<XsdQName, XsdAttributeGroupAst> _astAttributeGroups = [];
    private readonly Dictionary<XsdQName, (bool ElemQual, bool AttrQual, XsdDerivationFlags BlockDef)> _nsDefaults = [];

    private readonly Dictionary<XsdQName, CompiledType> _compiledTypes = [];
    private readonly Dictionary<XsdQName, int> _compiledTypeDepths = [];
    private readonly Dictionary<XsdQName, CompiledElementDecl> _compiledElements = [];
    private readonly Dictionary<XsdQName, CompiledAttributeUse> _compiledAttributes = [];
    private readonly Dictionary<XsdQName, int> _compiledAttributeDepths = [];
    private readonly Dictionary<(XsdQName GroupRef, bool AttrQual), CompiledAttributeGroup> _compiledAttrGroups = [];
    private readonly Dictionary<(XsdQName GroupRef, bool ElemQual), CompiledParticle> _compiledGroups = [];
    private readonly Dictionary<XsdQName, int> _compiledGroupDepths = [];
    private readonly HashSet<XsdQName> _compilingTypes = [];
    private readonly HashSet<XsdQName> _compilingGroups = [];
    private readonly HashSet<XsdQName> _compilingAttrGroups = [];
    private readonly HashSet<XsdQName> _compilingAttributes = [];
    private readonly Dictionary<XsdBuiltInType, CompiledSimpleType> _builtInSimpleTypes = [];
    private HashSet<CompiledParticle>? _upaCheckedParticles;

    private int _componentCount;
    private int _particleCount;
    private int _compilationDepth;
    private int[] _frameMaxDepths = new int[32];
    private int _lastExitedSubtreeDepth;
    private long _attributeExpansionCount;

    private sealed class CompiledAttributeGroup
    {
        internal Dictionary<XsdQName, CompiledAttributeUse> Attributes { get; } = [];
        internal CompiledWildcard? Wildcard { get; set; }
        internal int MaxNestingDepth { get; set; }
    }

    private XsdSchemaCompiler(XmlSchemaCompilationOptions options)
    {
        _options = options;
        RegisterBuiltInTypes();
    }

    internal static CompiledSchemaIndex Compile(
        List<(string? TargetNamespace, ReadOnlyMemory<byte> Utf8Schema, string? Location)> rootSchemas,
        XmlSchemaCompilationOptions options)
    {
        var compiler = new XsdSchemaCompiler(options);
        var loadedDocs = new List<XsdSchemaDocumentAst>();
        var visitedKeys = new HashSet<string>(StringComparer.Ordinal);
        var visitedRootLocations = new HashSet<string>(StringComparer.Ordinal);
        var preloadedByLocation = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var includedPreloadedLocations = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rootSchemas.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(rootSchemas[i].Location))
                preloadedByLocation[rootSchemas[i].Location!] = rootSchemas[i].Utf8Schema;
        }

        if (rootSchemas.Count > options.MaxSchemaDocuments)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Schema document count exceeded MaxSchemaDocuments ({options.MaxSchemaDocuments})."),
                XmlSchemaErrorCode.LimitExceeded,
                rootSchemas[options.MaxSchemaDocuments].Location);
        }

        if (preloadedByLocation.Count > 0)
        {
            long preScanBytes = 0;
            for (int i = 0; i < rootSchemas.Count; i++)
            {
                (_, ReadOnlyMemory<byte> bytes, string? loc) = rootSchemas[i];
                preScanBytes += bytes.Length;
                if (preScanBytes > options.MaxSchemaBytes)
                {
                    throw new XmlSchemaException(
                        string.Create(CultureInfo.InvariantCulture, $"Total schema size exceeded MaxSchemaBytes ({options.MaxSchemaBytes})."),
                        XmlSchemaErrorCode.LimitExceeded,
                        loc);
                }

                XsdSchemaDocumentAst preDoc = XsdSchemaParser.Parse(bytes.Span, loc);
                for (int d = 0; d < preDoc.Directives.Count; d++)
                {
                    XsdDirectiveAst dir = preDoc.Directives[d];
                    if (!string.Equals(dir.Kind, "include", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(dir.SchemaLocation))
                        continue;

                    string resolvedLoc = ResolveRelativeSchemaLocation(loc, dir.SchemaLocation);
                    if (preloadedByLocation.ContainsKey(resolvedLoc))
                        includedPreloadedLocations.Add(resolvedLoc);
                    if (preloadedByLocation.ContainsKey(dir.SchemaLocation))
                        includedPreloadedLocations.Add(dir.SchemaLocation);
                }
            }
        }

        long totalBytes = 0;

        // Pass 1: Compile primary root schemas first so preloaded <xs:include> targets
        // (including chameleon schemas without targetNamespace) are compiled via their
        // including parent's namespace context and cross-namespace targetNamespace check.
        for (int i = 0; i < rootSchemas.Count; i++)
        {
            (string? targetNs, ReadOnlyMemory<byte> bytes, string? loc) = rootSchemas[i];
            if (loc is not null && includedPreloadedLocations.Contains(loc))
                continue;

            compiler.LoadDocumentRecursive(bytes, targetNs, loc, depth: 0, isInclude: false, preloadedByLocation, visitedRootLocations, visitedKeys, loadedDocs, ref totalBytes);
        }

        // Pass 2: Compile any remaining preloaded schemas that were only part of a mutual <xs:include> cycle.
        for (int i = 0; i < rootSchemas.Count; i++)
        {
            (string? targetNs, ReadOnlyMemory<byte> bytes, string? loc) = rootSchemas[i];
            if (loc is null || !includedPreloadedLocations.Contains(loc) || visitedRootLocations.Contains(loc))
                continue;

            compiler.LoadDocumentRecursive(bytes, targetNs, loc, depth: 0, isInclude: false, preloadedByLocation, visitedRootLocations, visitedKeys, loadedDocs, ref totalBytes);
        }

        compiler.IndexAstDocuments(loadedDocs);
        return compiler.BuildCompiledIndex();
    }

    private void RegisterBuiltInTypes()
    {
        _compiledTypes[CompiledComplexType.AnyType.Name] = CompiledComplexType.AnyType;
        _compiledTypes[CompiledSimpleType.AnySimpleType.Name] = CompiledSimpleType.AnySimpleType;
        _builtInSimpleTypes[XsdBuiltInType.AnySimpleType] = CompiledSimpleType.AnySimpleType;

        string[] names =
        [
            "string", "normalizedString", "token", "language", "NMTOKEN", "NMTOKENS",
            "Name", "NCName", "ID", "IDREF", "IDREFS", "ENTITY", "ENTITIES",
            "boolean", "decimal", "integer", "nonPositiveInteger", "negativeInteger",
            "long", "int", "short", "byte", "nonNegativeInteger", "unsignedLong",
            "unsignedInt", "unsignedShort", "unsignedByte", "positiveInteger",
            "float", "double", "duration", "dateTime", "time", "date",
            "gYearMonth", "gYear", "gMonthDay", "gDay", "gMonth",
            "hexBinary", "base64Binary", "anyURI", "QName", "NOTATION",
        ];

        for (int i = 0; i < names.Length; i++)
        {
            XsdBuiltInType bt = XsdBuiltInTypes.FromLocalName(names[i]);
            var st = new CompiledSimpleType
            {
                Name = new XsdQName(XsdBuiltInTypes.XmlSchemaNamespace, names[i]),
                Variety = CompiledSimpleVariety.Atomic,
                BuiltInType = bt,
                WhiteSpace = XsdBuiltInTypes.GetDefaultWhiteSpace(bt),
            };
            _builtInSimpleTypes[bt] = st;
            _compiledTypes[st.Name] = st;
        }
    }

    private void LoadDocumentRecursive(
        ReadOnlyMemory<byte> utf8Bytes,
        string? expectedTargetNamespace,
        string? location,
        int depth,
        bool isInclude,
        Dictionary<string, ReadOnlyMemory<byte>> preloadedByLocation,
        HashSet<string> visitedRootLocations,
        HashSet<string> visitedKeys,
        List<XsdSchemaDocumentAst> loadedDocs,
        ref long totalBytes)
    {
        if (depth > _options.MaxIncludeDepth)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Schema include/import depth exceeded MaxIncludeDepth ({_options.MaxIncludeDepth})."),
                XmlSchemaErrorCode.LimitExceeded,
                location);
        }

        if (loadedDocs.Count >= _options.MaxSchemaDocuments)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Schema document count exceeded MaxSchemaDocuments ({_options.MaxSchemaDocuments})."),
                XmlSchemaErrorCode.LimitExceeded,
                location);
        }

        totalBytes += utf8Bytes.Length;
        if (totalBytes > _options.MaxSchemaBytes)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Total schema size exceeded MaxSchemaBytes ({_options.MaxSchemaBytes})."),
                XmlSchemaErrorCode.LimitExceeded,
                location);
        }

        XsdSchemaDocumentAst doc = XsdSchemaParser.Parse(utf8Bytes.Span, location);
        if (isInclude &&
            doc.TargetNamespace.Length > 0 &&
            !string.Equals(doc.TargetNamespace, expectedTargetNamespace ?? string.Empty, StringComparison.Ordinal))
        {
            throw new XmlSchemaException(
                $"Included schema targetNamespace '{doc.TargetNamespace}' does not match including schema targetNamespace '{expectedTargetNamespace ?? string.Empty}'.",
                XmlSchemaErrorCode.SchemaCompileError,
                location);
        }

        if (!string.IsNullOrEmpty(expectedTargetNamespace) && doc.TargetNamespace.Length == 0)
        {
            // Chameleon xs:include adopts the including schema's targetNamespace
            doc.TargetNamespace = expectedTargetNamespace;
            RetargetChameleon(doc, expectedTargetNamespace);
        }

        if (!string.IsNullOrWhiteSpace(location))
        {
            visitedRootLocations.Add(location);
            visitedKeys.Add($"include|{doc.TargetNamespace}|{location}");
        }

        loadedDocs.Add(doc);

        for (int i = 0; i < doc.Directives.Count; i++)
        {
            XsdDirectiveAst dir = doc.Directives[i];
            bool dirIsInclude = string.Equals(dir.Kind, "include", StringComparison.Ordinal);
            if (dirIsInclude)
            {
                if (string.IsNullOrWhiteSpace(dir.SchemaLocation))
                {
                    throw new XmlSchemaException(
                        "W3C XML Schema <xs:include> requires a non-empty schemaLocation attribute.",
                        XmlSchemaErrorCode.SchemaCompileError,
                        location);
                }

                string resolvedLoc = ResolveRelativeSchemaLocation(location, dir.SchemaLocation);
                ReadOnlyMemory<byte>? includeBytes = null;
                if (preloadedByLocation.TryGetValue(resolvedLoc, out ReadOnlyMemory<byte> preloadedBytes))
                {
                    includeBytes = preloadedBytes;
                }
                else if (preloadedByLocation.TryGetValue(dir.SchemaLocation, out preloadedBytes))
                {
                    includeBytes = preloadedBytes;
                    resolvedLoc = dir.SchemaLocation;
                }

                string includeDedupeKey = $"include|{doc.TargetNamespace}|{resolvedLoc}";
                if (!visitedKeys.Add(includeDedupeKey))
                {
                    visitedRootLocations.Add(resolvedLoc);
                    continue;
                }

                if (includeBytes is null)
                {
                    if (_options.Resolver is null)
                    {
                        throw new XmlSchemaException(
                            $"Unresolved <xs:include schemaLocation=\"{dir.SchemaLocation}\">: external schema resolution is disabled by default (XmlSchemaCompilationOptions.Resolver is null).",
                            XmlSchemaErrorCode.SchemaCompileError,
                            location);
                    }

                    // Pass targetNamespace: null for <xs:include> so location-only resolution never falls back
                    // to the including schema's own targetNamespace mapping in Dictionary/Catalog resolvers.
                    includeBytes = _options.Resolver.ResolveSchema(targetNamespace: null, dir.SchemaLocation);
                    if (includeBytes is null && !string.Equals(resolvedLoc, dir.SchemaLocation, StringComparison.Ordinal))
                        includeBytes = _options.Resolver.ResolveSchema(targetNamespace: null, resolvedLoc);
                }

                if (includeBytes is not { } resolvedIncludeBytes)
                {
                    throw new XmlSchemaException(
                        $"Unresolved <xs:include schemaLocation=\"{dir.SchemaLocation}\">: schema resolver returned null.",
                        XmlSchemaErrorCode.SchemaCompileError,
                        location);
                }

                visitedRootLocations.Add(resolvedLoc);
                visitedRootLocations.Add(dir.SchemaLocation);
                LoadDocumentRecursive(
                    resolvedIncludeBytes,
                    doc.TargetNamespace,
                    resolvedLoc,
                    depth + 1,
                    isInclude: true,
                    preloadedByLocation,
                    visitedRootLocations,
                    visitedKeys,
                    loadedDocs,
                    ref totalBytes);
                continue;
            }

            if (_options.Resolver is null)
                continue; // Secure-by-default: zero network/file I/O when no resolver supplied

            string? reqNs = dir.Namespace;
            string dedupeKey = $"{dir.Kind}|{reqNs ?? string.Empty}|{dir.SchemaLocation ?? string.Empty}";
            if (!visitedKeys.Add(dedupeKey))
                continue;

            ReadOnlyMemory<byte>? resolved = _options.Resolver.ResolveSchema(reqNs, dir.SchemaLocation);
            if (resolved is { } childBytes)
            {
                LoadDocumentRecursive(childBytes, expectedTargetNamespace: null, dir.SchemaLocation ?? reqNs, depth + 1, isInclude: false, preloadedByLocation, visitedRootLocations, visitedKeys, loadedDocs, ref totalBytes);
            }
        }
    }

    private static string ResolveRelativeSchemaLocation(string? baseLocation, string schemaLocation)
    {
        if (string.IsNullOrEmpty(baseLocation) || schemaLocation.Contains("://", StringComparison.Ordinal) || (schemaLocation.Length > 0 && schemaLocation[0] == '/'))
            return schemaLocation;
        int slash = baseLocation.AsSpan().LastIndexOf('/');
        return slash < 0 ? schemaLocation : string.Concat(baseLocation.AsSpan(0, slash + 1), schemaLocation.AsSpan());
    }

    private void RetargetChameleon(XsdSchemaDocumentAst doc, string ns)
    {
        foreach (var e in doc.GlobalElements) RetargetElement(e, ns);
        foreach (var a in doc.GlobalAttributes) RetargetAttribute(a, ns);
        foreach (var s in doc.GlobalSimpleTypes) RetargetSimpleType(s, ns);
        foreach (var c in doc.GlobalComplexTypes) RetargetComplexType(c, ns);
        foreach (var g in doc.GlobalGroups) { g.TargetNamespace = ns; if (g.Particle is not null) RetargetParticle(g.Particle, ns); }
        foreach (var ag in doc.GlobalAttributeGroups)
        {
            ag.TargetNamespace = ns;
            foreach (var a in ag.Attributes) RetargetAttribute(a, ns);
            for (int i = 0; i < ag.AttributeGroupRefs.Count; i++) ag.AttributeGroupRefs[i] = RetargetQName(ag.AttributeGroupRefs[i], ns);
            ag.AnyAttribute?.TargetNamespace = ns;
        }
    }

    private static XsdQName RetargetQName(XsdQName qn, string ns) =>
        qn.NamespaceUri.Length == 0 ? new XsdQName(ns, qn.LocalName) : qn;

    private static XsdQName? RetargetQName(XsdQName? qn, string ns) =>
        qn is { } v ? RetargetQName(v, ns) : null;

    private void RetargetElement(XsdElementAst e, string ns)
    {
        e.TargetNamespace = ns;
        e.Ref = RetargetQName(e.Ref, ns);
        e.Type = RetargetQName(e.Type, ns);
        e.SubstitutionGroup = RetargetQName(e.SubstitutionGroup, ns);
        if (e.InlineSimpleType is not null) RetargetSimpleType(e.InlineSimpleType, ns);
        if (e.InlineComplexType is not null) RetargetComplexType(e.InlineComplexType, ns);
    }

    private static void RetargetAttribute(XsdAttributeAst a, string ns)
    {
        a.TargetNamespace = ns;
        a.Ref = RetargetQName(a.Ref, ns);
        a.Type = RetargetQName(a.Type, ns);
        if (a.InlineSimpleType is not null) RetargetSimpleType(a.InlineSimpleType, ns);
    }

    private static void RetargetSimpleType(XsdSimpleTypeAst s, string ns)
    {
        s.TargetNamespace = ns;
        s.RestrictionBase = RetargetQName(s.RestrictionBase, ns);
        s.ListItemType = RetargetQName(s.ListItemType, ns);
        for (int i = 0; i < s.UnionMemberTypes.Count; i++) s.UnionMemberTypes[i] = RetargetQName(s.UnionMemberTypes[i], ns);
        if (s.InlineBaseType is not null) RetargetSimpleType(s.InlineBaseType, ns);
        if (s.InlineListItemType is not null) RetargetSimpleType(s.InlineListItemType, ns);
        foreach (var u in s.InlineUnionMemberTypes) RetargetSimpleType(u, ns);
    }

    private void RetargetComplexType(XsdComplexTypeAst c, string ns)
    {
        c.TargetNamespace = ns;
        c.BaseType = RetargetQName(c.BaseType, ns);
        if (c.InlineSimpleRestrictionBase is not null) RetargetSimpleType(c.InlineSimpleRestrictionBase, ns);
        if (c.Particle is not null) RetargetParticle(c.Particle, ns);
        foreach (var a in c.Attributes) RetargetAttribute(a, ns);
        for (int i = 0; i < c.AttributeGroupRefs.Count; i++) c.AttributeGroupRefs[i] = RetargetQName(c.AttributeGroupRefs[i], ns);
        c.AnyAttribute?.TargetNamespace = ns;
    }

    private void RetargetParticle(XsdParticleAst p, string ns)
    {
        EnterCompilationDepth();
        try
        {
            p.GroupRef = RetargetQName(p.GroupRef, ns);
            if (p.Element is not null) RetargetElement(p.Element, ns);
            p.Wildcard?.TargetNamespace = ns;
            foreach (var child in p.Children) RetargetParticle(child, ns);
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private void IndexAstDocuments(List<XsdSchemaDocumentAst> docs)
    {
        for (int i = 0; i < docs.Count; i++)
        {
            XsdSchemaDocumentAst doc = docs[i];
            string tns = doc.TargetNamespace;
            var nsKey = new XsdQName(tns, string.Empty);
            _nsDefaults[nsKey] = (doc.ElementFormQualified, doc.AttributeFormQualified, doc.BlockDefault);

            foreach (XsdElementAst el in doc.GlobalElements)
            {
                if (string.IsNullOrEmpty(el.Name)) continue;
                CountComponent();
                el.FormQualified ??= doc.ElementFormQualified;
                if (!el.HasExplicitBlock) el.Block = doc.BlockDefault;
                _astElements[new XsdQName(tns, el.Name)] = el;
            }
            foreach (XsdAttributeAst attr in doc.GlobalAttributes)
            {
                if (string.IsNullOrEmpty(attr.Name)) continue;
                CountComponent();
                _astAttributes[new XsdQName(tns, attr.Name)] = attr;
            }
            foreach (XsdSimpleTypeAst st in doc.GlobalSimpleTypes)
            {
                if (string.IsNullOrEmpty(st.Name)) continue;
                CountComponent();
                _astSimpleTypes[new XsdQName(tns, st.Name)] = st;
            }
            foreach (XsdComplexTypeAst ct in doc.GlobalComplexTypes)
            {
                if (string.IsNullOrEmpty(ct.Name)) continue;
                CountComponent();
                if (!ct.HasExplicitBlock) ct.Block = doc.BlockDefault;
                _astComplexTypes[new XsdQName(tns, ct.Name)] = ct;
            }
            foreach (XsdGroupAst grp in doc.GlobalGroups)
            {
                if (string.IsNullOrEmpty(grp.Name)) continue;
                CountComponent();
                _astGroups[new XsdQName(tns, grp.Name)] = grp;
            }
            foreach (XsdAttributeGroupAst ag in doc.GlobalAttributeGroups)
            {
                if (string.IsNullOrEmpty(ag.Name)) continue;
                CountComponent();
                _astAttributeGroups[new XsdQName(tns, ag.Name)] = ag;
            }
        }
    }

    private CompiledSchemaIndex BuildCompiledIndex()
    {
        var index = new CompiledSchemaIndex();

        // 1. Pre-create global element shells so recursive references & substitutionGroups resolve cleanly
        foreach (KeyValuePair<XsdQName, XsdElementAst> kv in _astElements)
        {
            XsdElementAst ast = kv.Value;
            var decl = new CompiledElementDecl
            {
                Name = kv.Key,
                Nillable = ast.Nillable,
                IsAbstract = ast.IsAbstract,
                DefaultValue = ast.DefaultValue,
                FixedValue = ast.FixedValue,
                Block = ast.Block,
                SubstitutionGroupHead = ast.SubstitutionGroup,
            };
            CompileIdentityConstraints(ast, decl);
            _compiledElements[kv.Key] = decl;
            index.GlobalElements[kv.Key] = decl;
        }

        // 2. Build transitive substitution group member lists
        HashSet<XsdQName>? subVisited = null;
        foreach (KeyValuePair<XsdQName, CompiledElementDecl> kv in _compiledElements)
        {
            CompiledElementDecl member = kv.Value;
            XsdQName? headName = member.SubstitutionGroupHead;
            if (headName is null)
                continue;

            int depth = 0;
            subVisited?.Clear();
            while (headName is { } hn)
            {
                if (hn == member.Name || (subVisited is not null && !subVisited.Add(hn)))
                    throw new XmlSchemaException($"Circular substitutionGroup detected involving '{member.Name}'.", XmlSchemaErrorCode.SchemaCompileError);
                if (++depth > _options.MaxCompilationDepth)
                {
                    throw new XmlSchemaException(
                        string.Create(CultureInfo.InvariantCulture, $"Schema compilation depth exceeded MaxCompilationDepth ({_options.MaxCompilationDepth})."),
                        XmlSchemaErrorCode.LimitExceeded);
                }
                if (!_compiledElements.TryGetValue(hn, out CompiledElementDecl? head))
                    throw new XmlSchemaException($"Unresolved substitutionGroup head '{hn}' on element '{member.Name}'.");
                if (head.SubstitutionGroupHead is not null)
                {
                    subVisited ??= [];
                    subVisited.Add(hn);
                }
                if (!head.Block.HasFlag(XsdDerivationFlags.Substitution))
                {
                    head.SubstitutionMembers ??= [];
                    if (!head.SubstitutionMembers.Contains(member))
                        head.SubstitutionMembers.Add(member);
                }
                headName = head.SubstitutionGroupHead;
            }
        }

        // 3. Compile all global attributes
        foreach (KeyValuePair<XsdQName, XsdAttributeAst> kv in _astAttributes)
        {
            if (_compiledAttributes.TryGetValue(kv.Key, out CompiledAttributeUse? compiled))
            {
                index.GlobalAttributes[kv.Key] = compiled;
                continue;
            }
            if (!_compilingAttributes.Add(kv.Key))
                throw new XmlSchemaException($"Circular xs:attribute reference '{kv.Key}'.", XmlSchemaErrorCode.SchemaCompileError);
            try
            {
                compiled = CompileAttribute(kv.Value, kv.Key.NamespaceUri, defaultAttrQualified: true);
                _compiledAttributes[kv.Key] = compiled;
                _compiledAttributeDepths[kv.Key] = _lastExitedSubtreeDepth;
                index.GlobalAttributes[kv.Key] = compiled;
            }
            finally
            {
                _compilingAttributes.Remove(kv.Key);
            }
        }

        // 3b. Compile all global attributeGroups so reverse-declared or unreferenced chains obey MaxCompilationDepth
        foreach (KeyValuePair<XsdQName, XsdAttributeGroupAst> kv in _astAttributeGroups)
        {
            (_, bool agAttrQual, _) = _nsDefaults.TryGetValue(new XsdQName(kv.Value.TargetNamespace, string.Empty), out var agd)
                ? agd
                : (false, false, XsdDerivationFlags.None);
            _ = ResolveAttributeGroup(kv.Key, agAttrQual);
        }

        // 4. Compile all global types
        foreach (XsdQName qn in _astSimpleTypes.Keys)
            _ = ResolveType(qn);
        foreach (XsdQName qn in _astComplexTypes.Keys)
            _ = ResolveType(qn);

        // 4b. Compile all global model groups so reverse-declared or unreferenced chains obey MaxCompilationDepth
        foreach (XsdQName qn in _astGroups.Keys)
            _ = ResolveNamedGroup(qn, defaultElemQual: false);

        foreach (KeyValuePair<XsdQName, CompiledType> kv in _compiledTypes)
            index.GlobalTypes[kv.Key] = kv.Value;

        // 5. Bind types onto global element declarations
        foreach (KeyValuePair<XsdQName, XsdElementAst> kv in _astElements)
        {
            CompiledElementDecl decl = _compiledElements[kv.Key];
            XsdElementAst ast = kv.Value;
            decl.Type = ResolveElementType(ast);
            CompiledSimpleType? fixedSimple = decl.Type switch
            {
                CompiledSimpleType st => st,
                CompiledComplexType { SimpleContentType: { } sct } => sct,
                _ => null,
            };
            if (decl.FixedValue is not null && fixedSimple is not null &&
                fixedSimple.TryValidate(decl.FixedValue, MakePrefixLookup(ast.PrefixMap), out XsdTypedValue fv, out _, out _))
            {
                decl.FixedTypedValue = fv;
            }
        }

        return index;
    }

    private CompiledType ResolveElementType(XsdElementAst ast)
    {
        if (_compilationDepth == 0 &&
            ast.InlineSimpleType is null &&
            ast.InlineComplexType is null &&
            ast.Type is { } topTypeQName)
        {
            return ResolveType(topTypeQName);
        }

        EnterCompilationDepth();
        try
        {
            if (ast.InlineSimpleType is not null)
                return CompileSimpleType(ast.InlineSimpleType, new XsdQName(ast.TargetNamespace, string.Empty));
            if (ast.InlineComplexType is not null)
                return CompileComplexType(ast.InlineComplexType, new XsdQName(ast.TargetNamespace, string.Empty));
            if (ast.Type is { } typeQName)
                return ResolveType(typeQName);
            if (ast.SubstitutionGroup is { } head && _astElements.TryGetValue(head, out XsdElementAst? headAst))
                return ResolveElementType(headAst);
            return CompiledComplexType.AnyType;
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private CompiledType ResolveType(XsdQName qname)
    {
        if (_compiledTypes.TryGetValue(qname, out CompiledType? existing))
        {
            if (!_compilingTypes.Contains(qname) && _compiledTypeDepths.TryGetValue(qname, out int cachedDepth))
                AccountCachedSubtreeDepth(cachedDepth);
            return existing;
        }

        if (_astSimpleTypes.TryGetValue(qname, out XsdSimpleTypeAst? stAst))
        {
            if (!_compilingTypes.Add(qname))
                throw new XmlSchemaException($"Circular simpleType definition '{qname}'.");
            try
            {
                CompiledSimpleType compiled = CompileSimpleType(stAst, qname);
                _compiledTypes[qname] = compiled;
                _compiledTypeDepths[qname] = _lastExitedSubtreeDepth;
                return compiled;
            }
            finally { _compilingTypes.Remove(qname); }
        }

        if (_astComplexTypes.TryGetValue(qname, out XsdComplexTypeAst? ctAst))
        {
            if (!_compilingTypes.Add(qname))
                throw new XmlSchemaException($"Circular complexType inheritance detected for '{qname}'.");
            try
            {
                CompiledComplexType compiled = CompileComplexType(ctAst, qname);
                _compiledTypes[qname] = compiled;
                _compiledTypeDepths[qname] = _lastExitedSubtreeDepth;
                return compiled;
            }
            finally { _compilingTypes.Remove(qname); }
        }

        throw new XmlSchemaException($"Unresolved XSD type reference '{qname}'.");
    }

    private CompiledSimpleType CompileSimpleType(XsdSimpleTypeAst ast, XsdQName qname)
    {
        EnterCompilationDepth();
        try
        {
            if (ast.IsList)
            {
                CompiledSimpleType itemType = ast.InlineListItemType is not null
                    ? CompileSimpleType(ast.InlineListItemType, new XsdQName(ast.TargetNamespace, string.Empty))
                    : ast.ListItemType is { } itemQName
                        ? ResolveSimpleType(itemQName)
                        : throw new XmlSchemaException($"xs:list in '{qname}' missing itemType.");

                return new CompiledSimpleType
                {
                    Name = qname,
                    Variety = CompiledSimpleVariety.List,
                    BuiltInType = XsdBuiltInType.AnySimpleType,
                    WhiteSpace = XsdWhiteSpaceHandling.Collapse,
                    ItemType = itemType,
                };
            }

            if (ast.IsUnion)
            {
                var members = new List<CompiledSimpleType>();
                for (int i = 0; i < ast.UnionMemberTypes.Count; i++)
                    members.Add(ResolveSimpleType(ast.UnionMemberTypes[i]));
                for (int i = 0; i < ast.InlineUnionMemberTypes.Count; i++)
                    members.Add(CompileSimpleType(ast.InlineUnionMemberTypes[i], new XsdQName(ast.TargetNamespace, string.Empty)));

                return new CompiledSimpleType
                {
                    Name = qname,
                    Variety = CompiledSimpleVariety.Union,
                    BuiltInType = XsdBuiltInType.AnySimpleType,
                    WhiteSpace = XsdWhiteSpaceHandling.Preserve,
                    MemberTypes = [.. members],
                };
            }

            CompiledSimpleType baseType = ast.InlineBaseType is not null
                ? CompileSimpleType(ast.InlineBaseType, new XsdQName(ast.TargetNamespace, string.Empty))
                : ast.RestrictionBase is { } baseQName
                    ? ResolveSimpleType(baseQName)
                    : CompiledSimpleType.AnySimpleType;

            return DeriveRestrictedSimpleType(qname, baseType, ast.Facets);
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private CompiledSimpleType DeriveRestrictedSimpleType(XsdQName qname, CompiledSimpleType baseType, List<XsdFacetAst> facets)
    {
        XsdWhiteSpaceHandling ws = baseType.WhiteSpace;
        for (int i = 0; i < facets.Count; i++)
        {
            if (string.Equals(facets[i].Name, "whiteSpace", StringComparison.Ordinal))
            {
                ws = facets[i].Value switch
                {
                    "preserve" => XsdWhiteSpaceHandling.Preserve,
                    "replace" => XsdWhiteSpaceHandling.Replace,
                    "collapse" => XsdWhiteSpaceHandling.Collapse,
                    _ => ws,
                };
            }
        }

        var derived = new CompiledSimpleType
        {
            Name = qname,
            Variety = baseType.Variety,
            BuiltInType = baseType.BuiltInType,
            BaseType = baseType,
            WhiteSpace = ws,
            ItemType = baseType.ItemType,
            MemberTypes = baseType.MemberTypes,
            Length = baseType.Length,
            MinLength = baseType.MinLength,
            MaxLength = baseType.MaxLength,
            MinInclusive = baseType.MinInclusive,
            MaxInclusive = baseType.MaxInclusive,
            MinExclusive = baseType.MinExclusive,
            MaxExclusive = baseType.MaxExclusive,
            TotalDigits = baseType.TotalDigits,
            FractionDigits = baseType.FractionDigits,
            Enumerations = baseType.Enumerations is not null ? [.. baseType.Enumerations] : null,
        };

        // Inherit base pattern steps
        for (int i = 0; i < baseType.PatternSteps.Count; i++)
            derived.PatternSteps.Add(baseType.PatternSteps[i]);

        List<Regex>? currentPatterns = null;
        List<XsdTypedValue>? currentEnums = null;

        for (int i = 0; i < facets.Count; i++)
        {
            XsdFacetAst f = facets[i];
            switch (f.Name)
            {
                case "pattern":
                    currentPatterns ??= [];
                    currentPatterns.Add(XmlSchemaRegex.Compile(f.Value, _options.MaxPatternLength, _options.RegexMatchTimeout));
                    break;
                case "enumeration":
                    currentEnums ??= [];
                    if (!baseType.TryValidate(f.Value, MakePrefixLookup(f.PrefixMap), out XsdTypedValue enumVal, out _, out string? enumErr))
                    {
                        if (baseType.Variety != CompiledSimpleVariety.Atomic)
                            throw new XmlSchemaException($"Invalid xs:enumeration value '{f.Value}': {enumErr}");
                        string norm = XsdValueParser.NormalizeWhiteSpace(f.Value, ws);
                        if (!XsdValueParser.TryParseBuiltIn(baseType.BuiltInType, norm, MakePrefixLookup(f.PrefixMap), out enumVal, out _))
                            throw new XmlSchemaException($"Invalid xs:enumeration value '{f.Value}': {enumErr}");
                    }
                    currentEnums.Add(enumVal);
                    break;
                case "length":
                    derived.Length = ParseNonNegInt(f.Value, "length");
                    break;
                case "minLength":
                    derived.MinLength = ParseNonNegInt(f.Value, "minLength");
                    break;
                case "maxLength":
                    derived.MaxLength = ParseNonNegInt(f.Value, "maxLength");
                    break;
                case "totalDigits":
                    derived.TotalDigits = ParsePosInt(f.Value, "totalDigits");
                    break;
                case "fractionDigits":
                    derived.FractionDigits = ParseNonNegInt(f.Value, "fractionDigits");
                    break;
                case "minInclusive":
                    derived.MinInclusive = ParseBoundValue(baseType, ws, f);
                    break;
                case "maxInclusive":
                    derived.MaxInclusive = ParseBoundValue(baseType, ws, f);
                    break;
                case "minExclusive":
                    derived.MinExclusive = ParseBoundValue(baseType, ws, f);
                    break;
                case "maxExclusive":
                    derived.MaxExclusive = ParseBoundValue(baseType, ws, f);
                    break;
            }
        }

        if (currentPatterns is { Count: > 0 })
            derived.PatternSteps.Add([.. currentPatterns]);
        if (currentEnums is { Count: > 0 })
            derived.Enumerations = currentEnums;

        return derived;
    }

    private static XsdTypedValue ParseBoundValue(CompiledSimpleType baseType, XsdWhiteSpaceHandling ws, XsdFacetAst facet)
    {
        string norm = XsdValueParser.NormalizeWhiteSpace(facet.Value, ws);
        if (!XsdValueParser.TryParseBuiltIn(baseType.BuiltInType, norm, MakePrefixLookup(facet.PrefixMap), out XsdTypedValue val, out string? err))
            throw new XmlSchemaException($"Invalid xs:{facet.Name} value '{facet.Value}': {err}");
        return val;
    }

    private CompiledSimpleType ResolveSimpleType(XsdQName qname)
    {
        CompiledType t = ResolveType(qname);
        if (t is CompiledSimpleType st) return st;
        throw new XmlSchemaException($"Expected simpleType for '{qname}', found complexType.");
    }

    private CompiledComplexType CompileComplexType(XsdComplexTypeAst ast, XsdQName qname)
    {
        EnterCompilationDepth();
        try
        {
            var ct = new CompiledComplexType
            {
                Name = qname,
                IsAbstract = ast.IsAbstract,
                Block = ast.Block,
                Final = ast.Final,
            };

            // Resolve inheritance BaseType BEFORE registering ct so circular base-type chains (A -> B -> A) fail cleanly!
            CompiledType? resolvedBaseType = null;
            if ((ast.HasSimpleContent || ast.HasComplexContent) && ast.BaseType is { } baseQName)
            {
                if (_compilingTypes.Contains(baseQName))
                    throw new XmlSchemaException($"Circular complexType inheritance detected involving '{baseQName}'.");
                resolvedBaseType = ResolveType(baseQName);
            }

            // Now register named complex types before compiling child particles so recursive element graphs work!
            if (!qname.IsEmpty)
                _compiledTypes[qname] = ct;

            (bool elemQual, bool attrQual, _) = _nsDefaults.TryGetValue(new XsdQName(ast.TargetNamespace, string.Empty), out var d)
                ? d
                : (false, false, XsdDerivationFlags.None);

            if (ast.HasSimpleContent)
            {
                ct.ContentKind = CompiledContentKind.Simple;
                ct.DerivationMethod = ast.IsExtension ? XsdDerivationFlags.Extension : XsdDerivationFlags.Restriction;
                CompiledType baseType = resolvedBaseType ?? CompiledSimpleType.AnySimpleType;
                ct.BaseType = baseType;

                CompiledSimpleType baseSimple = baseType switch
                {
                    CompiledSimpleType st => st,
                    CompiledComplexType baseCt when baseCt.SimpleContentType is not null => baseCt.SimpleContentType,
                    _ => CompiledSimpleType.AnySimpleType,
                };

                if (baseType is CompiledComplexType baseCtAttrs)
                    InheritAttributes(ct, baseCtAttrs);

                if (ast.IsRestriction)
                {
                    CompiledSimpleType restrictFrom = ast.InlineSimpleRestrictionBase is not null
                        ? CompileSimpleType(ast.InlineSimpleRestrictionBase, new XsdQName(ast.TargetNamespace, string.Empty))
                        : baseSimple;
                    ct.SimpleContentType = ast.SimpleContentFacets.Count > 0
                        ? DeriveRestrictedSimpleType(new XsdQName(ast.TargetNamespace, string.Empty), restrictFrom, ast.SimpleContentFacets)
                        : restrictFrom;
                }
                else
                {
                    ct.SimpleContentType = baseSimple;
                }

                ApplyLocalAttributes(ct, ast.Attributes, ast.AttributeGroupRefs, ast.AnyAttribute, ast.TargetNamespace, attrQual);
                return ct;
            }

            if (ast.HasComplexContent)
            {
                ct.DerivationMethod = ast.IsExtension ? XsdDerivationFlags.Extension : XsdDerivationFlags.Restriction;
                CompiledType baseType = resolvedBaseType ?? CompiledComplexType.AnyType;
                ct.BaseType = baseType;

                if (baseType is CompiledComplexType baseCt)
                {
                    InheritAttributes(ct, baseCt);
                    if (ast.IsExtension)
                    {
                        CompiledParticle? derivedParticle = ast.Particle is not null
                            ? CompileParticle(ast.Particle, ast.TargetNamespace, elemQual)
                            : null;
                        ct.ContentModel = CombineExtensionParticles(baseCt.ContentModel, derivedParticle);
                        bool mixed = ast.HasExplicitMixed ? ast.Mixed : baseCt.ContentKind == CompiledContentKind.Mixed;
                        ct.ContentKind = ct.ContentModel is null
                            ? (mixed ? CompiledContentKind.Mixed : CompiledContentKind.Empty)
                            : (mixed ? CompiledContentKind.Mixed : CompiledContentKind.ElementOnly);
                    }
                    else
                    {
                        ct.ContentModel = ast.Particle is not null
                            ? CompileParticle(ast.Particle, ast.TargetNamespace, elemQual)
                            : null;
                        ct.ContentKind = ct.ContentModel is null
                            ? (ast.Mixed ? CompiledContentKind.Mixed : CompiledContentKind.Empty)
                            : (ast.Mixed ? CompiledContentKind.Mixed : CompiledContentKind.ElementOnly);
                    }
                }

                ApplyLocalAttributes(ct, ast.Attributes, ast.AttributeGroupRefs, ast.AnyAttribute, ast.TargetNamespace, attrQual);
                if (ct.ContentModel is not null)
                    FinalizeAndCheckUpa(ct.ContentModel);
                return ct;
            }

            // Direct shorthand complexType (implicit restriction of xs:anyType)
            ct.BaseType = CompiledComplexType.AnyType;
            ct.DerivationMethod = XsdDerivationFlags.Restriction;
            ct.ContentModel = ast.Particle is not null ? CompileParticle(ast.Particle, ast.TargetNamespace, elemQual) : null;
            ct.ContentKind = ct.ContentModel is null
                ? (ast.Mixed ? CompiledContentKind.Mixed : CompiledContentKind.Empty)
                : (ast.Mixed ? CompiledContentKind.Mixed : CompiledContentKind.ElementOnly);
            ApplyLocalAttributes(ct, ast.Attributes, ast.AttributeGroupRefs, ast.AnyAttribute, ast.TargetNamespace, attrQual);
            if (ct.ContentModel is not null)
                FinalizeAndCheckUpa(ct.ContentModel);
            return ct;
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private void InheritAttributes(CompiledComplexType target, CompiledComplexType source)
    {
        foreach (KeyValuePair<XsdQName, CompiledAttributeUse> kv in source.Attributes)
        {
            CountAttributeExpansion();
            target.Attributes[kv.Key] = kv.Value;
        }
        target.AttributeWildcard = source.AttributeWildcard;
    }

    private void ApplyLocalAttributes(
        CompiledComplexType ct,
        List<XsdAttributeAst> attrs,
        List<XsdQName> attrGroupRefs,
        XsdWildcardAst? anyAttr,
        string targetNamespace,
        bool attrQual)
    {
        for (int i = 0; i < attrGroupRefs.Count; i++)
            ExpandAttributeGroup(ct, attrGroupRefs[i], attrQual);

        for (int i = 0; i < attrs.Count; i++)
        {
            CompiledAttributeUse compiled = CompileAttribute(attrs[i], targetNamespace, attrQual);
            CountAttributeExpansion();
            ct.Attributes[compiled.Name] = compiled;
        }

        if (anyAttr is not null)
            ct.AttributeWildcard = new CompiledWildcard(anyAttr.NamespaceSpec, anyAttr.TargetNamespace, anyAttr.ProcessContents);
    }

    private void ExpandAttributeGroup(CompiledComplexType ct, XsdQName groupRef, bool attrQual)
    {
        CompiledAttributeGroup group = ResolveAttributeGroup(groupRef, attrQual);
        foreach (KeyValuePair<XsdQName, CompiledAttributeUse> kv in group.Attributes)
        {
            CountAttributeExpansion();
            ct.Attributes[kv.Key] = kv.Value;
        }
        if (group.Wildcard is not null)
            ct.AttributeWildcard = group.Wildcard;
    }

    private CompiledAttributeGroup ResolveAttributeGroup(XsdQName groupRef, bool attrQual)
    {
        var key = (groupRef, attrQual);
        if (_compiledAttrGroups.TryGetValue(key, out CompiledAttributeGroup? cached))
        {
            AccountCachedSubtreeDepth(cached.MaxNestingDepth);
            return cached;
        }

        EnterCompilationDepth();
        try
        {
            if (!_astAttributeGroups.TryGetValue(groupRef, out XsdAttributeGroupAst? ag))
                throw new XmlSchemaException($"Unresolved xs:attributeGroup reference '{groupRef}'.");
            if (!_compilingAttrGroups.Add(groupRef))
                throw new XmlSchemaException($"Circular xs:attributeGroup reference '{groupRef}'.");

            try
            {
                var compiled = new CompiledAttributeGroup();
                for (int i = 0; i < ag.AttributeGroupRefs.Count; i++)
                {
                    CompiledAttributeGroup sub = ResolveAttributeGroup(ag.AttributeGroupRefs[i], attrQual);
                    foreach (KeyValuePair<XsdQName, CompiledAttributeUse> kv in sub.Attributes)
                    {
                        CountAttributeExpansion();
                        compiled.Attributes[kv.Key] = kv.Value;
                    }
                    if (sub.Wildcard is not null)
                        compiled.Wildcard = sub.Wildcard;
                }
                for (int i = 0; i < ag.Attributes.Count; i++)
                {
                    CompiledAttributeUse attr = CompileAttribute(ag.Attributes[i], ag.TargetNamespace, attrQual);
                    CountAttributeExpansion();
                    compiled.Attributes[attr.Name] = attr;
                }
                if (ag.AnyAttribute is not null)
                    compiled.Wildcard = new CompiledWildcard(ag.AnyAttribute.NamespaceSpec, ag.AnyAttribute.TargetNamespace, ag.AnyAttribute.ProcessContents);

                compiled.MaxNestingDepth = _frameMaxDepths[_compilationDepth - 1];
                _compiledAttrGroups[key] = compiled;
                return compiled;
            }
            finally
            {
                _compilingAttrGroups.Remove(groupRef);
            }
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private CompiledAttributeUse CompileAttribute(XsdAttributeAst ast, string targetNamespace, bool defaultAttrQualified)
    {
        EnterCompilationDepth();
        try
        {
            if (ast.Ref is { } attrRef)
            {
                if (!_astAttributes.TryGetValue(attrRef, out XsdAttributeAst? globalAst))
                    throw new XmlSchemaException($"Unresolved global attribute reference '{attrRef}'.");
                if (!_compiledAttributes.TryGetValue(attrRef, out CompiledAttributeUse? globalAttr))
                {
                    if (!_compilingAttributes.Add(attrRef))
                        throw new XmlSchemaException($"Circular xs:attribute reference '{attrRef}'.", XmlSchemaErrorCode.SchemaCompileError);
                    try
                    {
                        globalAttr = CompileAttribute(globalAst, attrRef.NamespaceUri, defaultAttrQualified: true);
                        _compiledAttributes[attrRef] = globalAttr;
                        _compiledAttributeDepths[attrRef] = _lastExitedSubtreeDepth;
                    }
                    finally
                    {
                        _compilingAttributes.Remove(attrRef);
                    }
                }
                else if (_compiledAttributeDepths.TryGetValue(attrRef, out int cachedAttrDepth))
                {
                    AccountCachedSubtreeDepth(cachedAttrDepth);
                }
                string? fixedVal = ast.FixedValue ?? globalAttr.FixedValue;
                XsdTypedValue? fixedTyped = globalAttr.FixedTypedValue;
                if (ast.FixedValue is not null && globalAttr.Type.TryValidate(ast.FixedValue, MakePrefixLookup(ast.PrefixMap), out XsdTypedValue ft, out _, out _))
                    fixedTyped = ft;
                return new CompiledAttributeUse
                {
                    Name = globalAttr.Name,
                    Type = globalAttr.Type,
                    Use = ast.Use,
                    DefaultValue = ast.DefaultValue ?? globalAttr.DefaultValue,
                    FixedValue = fixedVal,
                    FixedTypedValue = fixedTyped,
                };
            }

            string localName = ast.Name ?? throw new XmlSchemaException("xs:attribute missing 'name' or 'ref'.");
            bool qualified = ast.IsGlobal || (ast.FormQualified ?? defaultAttrQualified);
            var qname = new XsdQName(qualified ? targetNamespace : string.Empty, localName);

            CompiledSimpleType st = ast.InlineSimpleType is not null
                ? CompileSimpleType(ast.InlineSimpleType, new XsdQName(targetNamespace, string.Empty))
                : ast.Type is { } tq
                    ? ResolveSimpleType(tq)
                    : CompiledSimpleType.AnySimpleType;

            XsdTypedValue? fixedTypedVal = null;
            if (ast.FixedValue is not null && st.TryValidate(ast.FixedValue, MakePrefixLookup(ast.PrefixMap), out XsdTypedValue parsedFixed, out _, out _))
                fixedTypedVal = parsedFixed;

            return new CompiledAttributeUse
            {
                Name = qname,
                Type = st,
                Use = ast.Use,
                DefaultValue = ast.DefaultValue,
                FixedValue = ast.FixedValue,
                FixedTypedValue = fixedTypedVal,
            };
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private CompiledParticle? CombineExtensionParticles(CompiledParticle? baseParticle, CompiledParticle? derivedParticle)
    {
        if (baseParticle is null) return derivedParticle;
        if (derivedParticle is null) return baseParticle;
        CountParticle();
        return new CompiledParticle
        {
            Kind = XsdParticleKind.Sequence,
            MinOccurs = 1,
            MaxOccurs = 1,
            Children = [baseParticle, derivedParticle],
        };
    }

    private CompiledParticle CompileParticle(XsdParticleAst ast, string targetNamespace, bool elemQual)
    {
        EnterCompilationDepth();
        try
        {
            CountParticle();
            switch (ast.Kind)
            {
                case XsdParticleKind.Element:
                {
                    XsdElementAst elAst = ast.Element!;
                    CompiledElementDecl decl;
                    if (elAst.Ref is { } elRef)
                    {
                        if (!_compiledElements.TryGetValue(elRef, out CompiledElementDecl? globalDecl))
                            throw new XmlSchemaException($"Unresolved global element reference '{elRef}'.");
                        decl = globalDecl;
                    }
                    else
                    {
                        string localName = elAst.Name ?? throw new XmlSchemaException("xs:element missing 'name' or 'ref'.");
                        bool qualified = elAst.FormQualified ?? elemQual;
                        var qname = new XsdQName(qualified ? targetNamespace : string.Empty, localName);
                        CompiledType elType = ResolveElementType(elAst);
                        decl = new CompiledElementDecl
                        {
                            Name = qname,
                            Type = elType,
                            Nillable = elAst.Nillable,
                            IsAbstract = elAst.IsAbstract,
                            DefaultValue = elAst.DefaultValue,
                            FixedValue = elAst.FixedValue,
                            Block = elAst.Block,
                        };
                        CompiledSimpleType? localFixedSimple = elType switch
                        {
                            CompiledSimpleType st => st,
                            CompiledComplexType { SimpleContentType: { } sct } => sct,
                            _ => null,
                        };
                        if (decl.FixedValue is not null && localFixedSimple is not null &&
                            localFixedSimple.TryValidate(decl.FixedValue, MakePrefixLookup(elAst.PrefixMap), out XsdTypedValue fv, out _, out _))
                        {
                            decl.FixedTypedValue = fv;
                        }
                        CompileIdentityConstraints(elAst, decl);
                    }
                    return new CompiledParticle
                    {
                        Kind = XsdParticleKind.Element,
                        MinOccurs = ast.MinOccurs,
                        MaxOccurs = ast.MaxOccurs,
                        Element = decl,
                    };
                }

                case XsdParticleKind.Wildcard:
                {
                    XsdWildcardAst wc = ast.Wildcard!;
                    return new CompiledParticle
                    {
                        Kind = XsdParticleKind.Wildcard,
                        MinOccurs = ast.MinOccurs,
                        MaxOccurs = ast.MaxOccurs,
                        Wildcard = new CompiledWildcard(wc.NamespaceSpec, wc.TargetNamespace, wc.ProcessContents),
                    };
                }

                case XsdParticleKind.GroupRef:
                {
                    XsdQName grpRef = ast.GroupRef!.Value;
                    CompiledParticle inner = ResolveNamedGroup(grpRef, elemQual);
                    if (ast.MinOccurs == 1 && ast.MaxOccurs == 1)
                        return inner;
                    return new CompiledParticle
                    {
                        Kind = inner.Kind,
                        MinOccurs = ast.MinOccurs,
                        MaxOccurs = ast.MaxOccurs,
                        Element = inner.Element,
                        Wildcard = inner.Wildcard,
                        Children = inner.Children,
                    };
                }

                case XsdParticleKind.Sequence or XsdParticleKind.Choice or XsdParticleKind.All:
                {
                    var compiledChildren = new CompiledParticle[ast.Children.Count];
                    for (int i = 0; i < ast.Children.Count; i++)
                        compiledChildren[i] = CompileParticle(ast.Children[i], targetNamespace, elemQual);
                    return new CompiledParticle
                    {
                        Kind = ast.Kind,
                        MinOccurs = ast.MinOccurs,
                        MaxOccurs = ast.MaxOccurs,
                        Children = compiledChildren,
                    };
                }

                default:
                    return new CompiledParticle { Kind = XsdParticleKind.Empty, MinOccurs = 1, MaxOccurs = 1 };
            }
        }
        finally
        {
            ExitCompilationDepth();
        }
    }

    private CompiledParticle ResolveNamedGroup(XsdQName grpRef, bool defaultElemQual)
    {
        if (!_astGroups.TryGetValue(grpRef, out XsdGroupAst? grp))
            throw new XmlSchemaException($"Unresolved xs:group reference '{grpRef}'.");

        (bool gElemQual, _, _) = _nsDefaults.TryGetValue(new XsdQName(grp.TargetNamespace, string.Empty), out var gd)
            ? gd
            : (defaultElemQual, false, XsdDerivationFlags.None);

        var key = (grpRef, gElemQual);
        if (_compiledGroups.TryGetValue(key, out CompiledParticle? cached) &&
            _compiledGroupDepths.TryGetValue(grpRef, out int cachedDepth))
        {
            AccountCachedSubtreeDepth(cachedDepth);
            return cached;
        }

        if (!_compilingGroups.Add(grpRef))
            throw new XmlSchemaException($"Circular xs:group reference '{grpRef}'.");
        try
        {
            CompiledParticle inner;
            int innerDepth;
            if (grp.Particle is null)
            {
                inner = new CompiledParticle { Kind = XsdParticleKind.Empty, MinOccurs = 1, MaxOccurs = 1 };
                innerDepth = 0;
            }
            else
            {
                inner = CompileParticle(grp.Particle, grp.TargetNamespace, gElemQual);
                innerDepth = _lastExitedSubtreeDepth;
            }

            _compiledGroups[key] = inner;
            _compiledGroupDepths[grpRef] = innerDepth;
            return inner;
        }
        finally
        {
            _compilingGroups.Remove(grpRef);
        }
    }

    private void FinalizeAndCheckUpa(CompiledParticle particle)
    {
        ComputeFirstAndNullable(particle);
        if (_options.EnforceUniqueParticleAttribution)
            CheckUpa(particle);
    }

    private static void ComputeFirstAndNullable(CompiledParticle root)
    {
        if (root.FirstElements is not null)
            return;

        if (root.Children.Length == 0)
        {
            ComputeLeafFirstAndNullable(root);
            return;
        }

        var stack = new Stack<(CompiledParticle Particle, bool ChildrenProcessed)>();
        stack.Push((root, false));

        while (stack.Count > 0)
        {
            (CompiledParticle p, bool childrenProcessed) = stack.Pop();
            if (p.FirstElements is not null)
                continue;

            if (!childrenProcessed && p.Children.Length > 0)
            {
                stack.Push((p, true));
                for (int i = p.Children.Length - 1; i >= 0; i--)
                {
                    CompiledParticle child = p.Children[i];
                    if (child.FirstElements is null)
                        stack.Push((child, false));
                }
                continue;
            }

            if (p.Children.Length == 0)
            {
                ComputeLeafFirstAndNullable(p);
                continue;
            }

            var firstElems = new HashSet<XsdQName>();
            List<CompiledWildcard>? firstWildcards = null;

            switch (p.Kind)
            {
                case XsdParticleKind.Sequence:
                {
                    bool allNullable = true;
                    for (int i = 0; i < p.Children.Length; i++)
                    {
                        CompiledParticle c = p.Children[i];
                        if (allNullable)
                            MergeFirstSets(firstElems, ref firstWildcards, c);
                        if (!c.IsNullable)
                            allNullable = false;
                    }
                    p.IsNullable = p.MinOccurs == 0 || allNullable;
                    break;
                }

                case XsdParticleKind.Choice:
                {
                    bool anyNullable = false;
                    for (int i = 0; i < p.Children.Length; i++)
                    {
                        CompiledParticle c = p.Children[i];
                        MergeFirstSets(firstElems, ref firstWildcards, c);
                        if (c.IsNullable)
                            anyNullable = true;
                    }
                    p.IsNullable = p.MinOccurs == 0 || anyNullable;
                    break;
                }

                case XsdParticleKind.All:
                {
                    bool allNullable = true;
                    for (int i = 0; i < p.Children.Length; i++)
                    {
                        CompiledParticle c = p.Children[i];
                        MergeFirstSets(firstElems, ref firstWildcards, c);
                        if (!c.IsNullable)
                            allNullable = false;
                    }
                    p.IsNullable = p.MinOccurs == 0 || allNullable;
                    break;
                }
            }

            p.FirstElements = firstElems;
            p.FirstWildcards = firstWildcards;
        }
    }

    private static void ComputeLeafFirstAndNullable(CompiledParticle p)
    {
        var firstElems = new HashSet<XsdQName>();
        List<CompiledWildcard>? firstWildcards = null;

        switch (p.Kind)
        {
            case XsdParticleKind.Empty:
            case XsdParticleKind.Sequence:
            case XsdParticleKind.Choice:
            case XsdParticleKind.All:
                p.IsNullable = true;
                break;

            case XsdParticleKind.Element:
                p.IsNullable = p.MinOccurs == 0;
                if (p.Element is { } el)
                {
                    firstElems.Add(el.Name);
                    if (el.SubstitutionMembers is { Count: > 0 } subs)
                    {
                        for (int i = 0; i < subs.Count; i++)
                            firstElems.Add(subs[i].Name);
                    }
                }
                break;

            case XsdParticleKind.Wildcard:
                p.IsNullable = p.MinOccurs == 0;
                if (p.Wildcard is { } wc)
                    firstWildcards = [wc];
                break;
        }

        p.FirstElements = firstElems;
        p.FirstWildcards = firstWildcards;
    }

    private static void MergeFirstSets(HashSet<XsdQName> destElems, ref List<CompiledWildcard>? destWildcards, CompiledParticle src)
    {
        if (src.FirstElements is not null)
        {
            foreach (XsdQName qn in src.FirstElements)
                destElems.Add(qn);
        }
        if (src.FirstWildcards is not null)
        {
            destWildcards ??= [];
            destWildcards.AddRange(src.FirstWildcards);
        }
    }

    private void CheckUpa(CompiledParticle root)
    {
        if (root.Children.Length == 0)
            return;

        _upaCheckedParticles ??= [with(ReferenceEqualityComparer.Instance)];
        if (_upaCheckedParticles.Contains(root))
            return;

        var stack = new Stack<(CompiledParticle Particle, bool ChildrenVisited)>();
        stack.Push((root, false));

        while (stack.Count > 0)
        {
            (CompiledParticle p, bool childrenVisited) = stack.Pop();
            if (_upaCheckedParticles.Contains(p))
                continue;

            if (!childrenVisited)
            {
                stack.Push((p, true));
                for (int i = p.Children.Length - 1; i >= 0; i--)
                {
                    CompiledParticle child = p.Children[i];
                    if (child.Children.Length > 0 && !_upaCheckedParticles.Contains(child))
                        stack.Push((child, false));
                }
                continue;
            }

            if (p.Kind is XsdParticleKind.Choice or XsdParticleKind.All)
            {
                for (int i = 0; i < p.Children.Length; i++)
                {
                    for (int j = i + 1; j < p.Children.Length; j++)
                    {
                        if (FirstSetsOverlap(p.Children[i], p.Children[j]))
                        {
                            throw new XmlSchemaException(
                                $"Unique Particle Attribution (UPA) violation: competing particles in xs:{p.Kind.ToString().ToLowerInvariant()} can match the same element.",
                                XmlSchemaErrorCode.SchemaCompileError);
                        }
                    }
                }
            }
            else if (p.Kind == XsdParticleKind.Sequence)
            {
                // Check each optional/repeatable prefix particle against subsequent reachable particles
                for (int i = 0; i < p.Children.Length; i++)
                {
                    CompiledParticle left = p.Children[i];
                    bool canSkipOrRepeat = left.IsNullable || left.MaxOccurs > left.MinOccurs;
                    if (!canSkipOrRepeat) continue;

                    for (int j = i + 1; j < p.Children.Length; j++)
                    {
                        CompiledParticle right = p.Children[j];
                        if (FirstSetsOverlap(left, right))
                        {
                            throw new XmlSchemaException(
                                "Unique Particle Attribution (UPA) violation: ambiguous sequence between consecutive particles.",
                                XmlSchemaErrorCode.SchemaCompileError);
                        }
                        if (!right.IsNullable)
                            break;
                    }
                }
            }

            _upaCheckedParticles.Add(p);
        }
    }

    private static bool FirstSetsOverlap(CompiledParticle a, CompiledParticle b)
    {
        if (a.FirstElements is not null && b.FirstElements is not null)
        {
            HashSet<XsdQName> smaller = a.FirstElements.Count <= b.FirstElements.Count ? a.FirstElements : b.FirstElements;
            HashSet<XsdQName> larger = ReferenceEquals(smaller, a.FirstElements) ? b.FirstElements : a.FirstElements;
            foreach (XsdQName qn in smaller)
            {
                if (larger.Contains(qn))
                    return true;
            }
        }
        if (a.FirstElements is not null && b.FirstWildcards is not null)
        {
            foreach (XsdQName qn in a.FirstElements)
            {
                for (int i = 0; i < b.FirstWildcards.Count; i++)
                {
                    if (b.FirstWildcards[i].MatchesNamespace(qn.NamespaceUri))
                        return true;
                }
            }
        }
        if (b.FirstElements is not null && a.FirstWildcards is not null)
        {
            foreach (XsdQName qn in b.FirstElements)
            {
                for (int i = 0; i < a.FirstWildcards.Count; i++)
                {
                    if (a.FirstWildcards[i].MatchesNamespace(qn.NamespaceUri))
                        return true;
                }
            }
        }
        if (a.FirstWildcards is not null && b.FirstWildcards is not null)
        {
            for (int i = 0; i < a.FirstWildcards.Count; i++)
            {
                for (int j = 0; j < b.FirstWildcards.Count; j++)
                {
                    if (a.FirstWildcards[i].Intersects(b.FirstWildcards[j]))
                        return true;
                }
            }
        }
        return false;
    }

    private static void CompileIdentityConstraints(XsdElementAst ast, CompiledElementDecl decl)
    {
        for (int i = 0; i < ast.IdentityConstraints.Count; i++)
        {
            XsdIdentityConstraintAst icAst = ast.IdentityConstraints[i];
            XsdPathBranch[] selectorBranches = ParseRestrictedXPath(icAst.SelectorXPath, icAst.SelectorPrefixes, allowAttribute: false);
            var fieldBranches = new XsdPathBranch[icAst.Fields.Count][];
            for (int f = 0; f < icAst.Fields.Count; f++)
                fieldBranches[f] = ParseRestrictedXPath(icAst.Fields[f].XPath, icAst.Fields[f].Prefixes, allowAttribute: true);

            decl.IdentityConstraints.Add(new CompiledIdentityConstraint
            {
                Kind = icAst.Kind,
                Name = new XsdQName(icAst.TargetNamespace, icAst.Name),
                ReferName = icAst.Refer,
                SelectorBranches = selectorBranches,
                FieldBranches = fieldBranches,
            });
        }
    }

    private static XsdPathBranch[] ParseRestrictedXPath(string xpath, IReadOnlyDictionary<string, string> prefixes, bool allowAttribute)
    {
        if (string.IsNullOrWhiteSpace(xpath))
            throw new XmlSchemaException("Identity constraint XPath cannot be empty.");

        string[] rawBranches = xpath.Split('|');
        var branches = new XsdPathBranch[rawBranches.Length];
        for (int b = 0; b < rawBranches.Length; b++)
        {
            string branch = rawBranches[b].Trim();
            if (branch.Length == 0)
                throw new XmlSchemaException($"Empty branch in identity constraint XPath '{xpath}'.", XmlSchemaErrorCode.SchemaCompileError);
            bool descendant = false;
            if (branch.StartsWith(".//", StringComparison.Ordinal))
            {
                descendant = true;
                branch = branch[3..];
            }
            else if (branch.StartsWith("./", StringComparison.Ordinal))
            {
                branch = branch[2..];
            }

            if (string.Equals(branch, ".", StringComparison.Ordinal))
            {
                branches[b] = new XsdPathBranch
                {
                    DescendantStart = descendant,
                    Steps = [new XsdPathStep { IsSelf = true, NamespaceUri = string.Empty, LocalName = string.Empty }],
                };
                continue;
            }

            string[] segs = branch.Split('/');
            var steps = new List<XsdPathStep>(segs.Length);
            for (int s = 0; s < segs.Length; s++)
            {
                string seg = segs[s].Trim();
                if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
                    continue;

                bool isAttr = false;
                if (seg.StartsWith("child::", StringComparison.Ordinal))
                {
                    seg = seg[7..].Trim();
                }
                else if (seg[0] == '@')
                {
                    isAttr = true;
                    seg = seg[1..].Trim();
                }
                else if (seg.StartsWith("attribute::", StringComparison.Ordinal))
                {
                    isAttr = true;
                    seg = seg[11..].Trim();
                }

                if (seg.Length == 0)
                    throw new XmlSchemaException($"Empty step in identity constraint XPath '{xpath}'.", XmlSchemaErrorCode.SchemaCompileError);

                if (isAttr && (!allowAttribute || s != segs.Length - 1))
                    throw new XmlSchemaException($"Attribute step '@{seg}' is only valid as the final step of xs:field.", XmlSchemaErrorCode.SchemaCompileError);

                if (string.Equals(seg, "*", StringComparison.Ordinal))
                {
                    steps.Add(new XsdPathStep { IsAttribute = isAttr, IsWildcard = true, NamespaceUri = string.Empty, LocalName = "*" });
                }
                else
                {
                    int colon = seg.AsSpan().IndexOf(':');
                    if (colon < 0)
                    {
                        if (!XmlName.IsValidNCName(seg))
                            throw new XmlSchemaException($"Invalid step '{seg}' in identity constraint XPath '{xpath}'.", XmlSchemaErrorCode.SchemaCompileError);
                        // Unprefixed steps in XSD 1.0 identity XPath always have empty namespace!
                        steps.Add(new XsdPathStep { IsAttribute = isAttr, NamespaceUri = string.Empty, LocalName = seg });
                    }
                    else
                    {
                        string prefix = seg[..colon];
                        string local = seg[(colon + 1)..];
                        if (!XmlName.IsValidNCName(prefix) || (!string.Equals(local, "*", StringComparison.Ordinal) && !XmlName.IsValidNCName(local)))
                            throw new XmlSchemaException($"Invalid QName step '{seg}' in identity constraint XPath '{xpath}'.", XmlSchemaErrorCode.SchemaCompileError);
                        if (!prefixes.TryGetValue(prefix, out string? nsUri))
                            throw new XmlSchemaException($"Unbound prefix '{prefix}' in identity constraint XPath '{xpath}'.", XmlSchemaErrorCode.SchemaCompileError);
                        if (string.Equals(local, "*", StringComparison.Ordinal))
                            steps.Add(new XsdPathStep { IsAttribute = isAttr, IsNamespaceWildcard = true, NamespaceUri = nsUri, LocalName = "*" });
                        else
                            steps.Add(new XsdPathStep { IsAttribute = isAttr, NamespaceUri = nsUri, LocalName = local });
                    }
                }
            }

            branches[b] = new XsdPathBranch { DescendantStart = descendant, Steps = [.. steps] };
        }

        return branches;
    }

    private static Func<string, string?>? MakePrefixLookup(Dictionary<string, string>? prefixes)
    {
        if (prefixes is null) return null;
        return prefix => prefixes.TryGetValue(prefix, out string? uri) ? uri : null;
    }

    private static int ParseNonNegInt(string raw, string facetName)
    {
        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < 0)
            throw new XmlSchemaException($"Invalid xs:{facetName} value '{raw}'.");
        return v;
    }

    private static int ParsePosInt(string raw, string facetName)
    {
        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < 1)
            throw new XmlSchemaException($"Invalid xs:{facetName} value '{raw}'.");
        return v;
    }

    private void CountComponent()
    {
        if (++_componentCount > _options.MaxComponents)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Compiled schema component count exceeded MaxComponents ({_options.MaxComponents})."),
                XmlSchemaErrorCode.LimitExceeded);
        }
    }

    private void CountParticle()
    {
        if (++_particleCount > _options.MaxParticles)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Compiled schema particle count exceeded MaxParticles ({_options.MaxParticles})."),
                XmlSchemaErrorCode.LimitExceeded);
        }
    }

    private void CountAttributeExpansion()
    {
        long limit = Math.Max(_options.MaxParticles, _options.MaxComponents * 4L);
        if (++_attributeExpansionCount > limit)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Compiled schema attribute expansion count exceeded limit ({limit})."),
                XmlSchemaErrorCode.LimitExceeded);
        }
    }

    private void EnterCompilationDepth()
    {
        if (_compilationDepth >= _options.MaxCompilationDepth)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Schema compilation depth exceeded MaxCompilationDepth ({_options.MaxCompilationDepth})."),
                XmlSchemaErrorCode.LimitExceeded);
        }
        if (_compilationDepth >= _frameMaxDepths.Length)
            Array.Resize(ref _frameMaxDepths, _frameMaxDepths.Length * 2);
        _frameMaxDepths[_compilationDepth] = 1;
        _compilationDepth++;
    }

    private void ExitCompilationDepth()
    {
        _compilationDepth--;
        int completedDepth = _frameMaxDepths[_compilationDepth];
        _lastExitedSubtreeDepth = completedDepth;
        if (_compilationDepth > 0)
        {
            int parentCandidate = 1 + completedDepth;
            if (parentCandidate > _frameMaxDepths[_compilationDepth - 1])
                _frameMaxDepths[_compilationDepth - 1] = parentCandidate;
        }
    }

    private void AccountCachedSubtreeDepth(int cachedDepth)
    {
        if (cachedDepth <= 0)
            return;

        if (_compilationDepth + cachedDepth > _options.MaxCompilationDepth)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"Schema compilation depth exceeded MaxCompilationDepth ({_options.MaxCompilationDepth})."),
                XmlSchemaErrorCode.LimitExceeded);
        }

        if (_compilationDepth > 0)
        {
            int candidate = 1 + cachedDepth;
            if (candidate > _frameMaxDepths[_compilationDepth - 1])
                _frameMaxDepths[_compilationDepth - 1] = candidate;
        }
    }
}
