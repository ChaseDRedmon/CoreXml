using System.Globalization;
using CoreXml.Dom;

namespace CoreXml.RelaxNg.Internal;

internal static class RelaxNgXmlParser
{
    internal static PatternAst Parse(
        ReadOnlySpan<byte> utf8Xml,
        RelaxNgCompilationOptions options,
        string? baseUri,
        HashSet<string> activeIncludes,
        int includeDepth,
        ref int loadedDocuments,
        ref long totalBytes,
        ref int patternCount,
        string? inheritedNs = null,
        string? inheritedDatatypeLib = null)
    {
        if (utf8Xml.Length > options.MaxSchemaBytes)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Schema document exceeds MaxSchemaBytes ({options.MaxSchemaBytes})."),
                RelaxNgErrorCode.LimitExceeded,
                baseUri);
        }

        XmlDocument doc;
        try
        {
            int maxDocBytes = (int)Math.Min(options.MaxSchemaBytes, int.MaxValue);
            int readerMaxDepth = (int)Math.Clamp(Math.Max(64L, (long)options.MaxRecursionDepth * 2L), 64L, 1024L);
            doc = XmlDocument.Parse(utf8Xml, new XmlDocumentOptions
            {
                MaxDocumentBytes = maxDocBytes,
                ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = readerMaxDepth },
            });
        }
        catch (XmlProcessingException ex)
        {
            throw new RelaxNgException(
                $"Invalid RELAX NG XML schema: {ex.Message}",
                RelaxNgErrorCode.XmlSyntaxError,
                ex.SourceUri ?? baseUri,
                ex.LineNumber,
                ex.LinePosition,
                ex);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or NotSupportedException)
        {
            throw new RelaxNgException(
                $"Invalid RELAX NG XML schema: {ex.Message}",
                RelaxNgErrorCode.XmlSyntaxError,
                baseUri,
                innerException: ex);
        }

        using (doc)
        {
            var ctx = new ParseContext(options, baseUri, activeIncludes, includeDepth);
            XmlElementView root = doc.RootElement;
            if (!string.Equals(root.NamespaceUri, RelaxNgConstants.StructureNamespace, StringComparison.Ordinal))
            {
                throw new RelaxNgException(
                    $"Expected RELAX NG root element in namespace '{RelaxNgConstants.StructureNamespace}', found '{{{root.NamespaceUri}}}{root.LocalName}'.",
                    RelaxNgErrorCode.SchemaCompileError,
                    baseUri);
            }

            string defaultNs = inheritedNs ?? string.Empty;
            string datatypeLib = inheritedDatatypeLib ?? string.Empty;
            return ctx.ParsePattern(root, defaultNs, datatypeLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth: 0);
        }
    }

    private sealed class ParseContext(
        RelaxNgCompilationOptions options,
        string? baseUri,
        HashSet<string> activeIncludes,
        int includeDepth)
    {
        private readonly RelaxNgCompilationOptions _options = options;
        private readonly string? _baseUri = baseUri;
        private readonly HashSet<string> _activeIncludes = activeIncludes;
        private readonly int _includeDepth = includeDepth;

        internal PatternAst ParsePattern(
            XmlElementView el,
            string inheritedNs,
            string inheritedDatatypeLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            CountPattern(ref patternCount);
            string ns = el.TryGetAttribute("ns", out string? localNs) ? localNs : inheritedNs;
            string dtLib = el.TryGetAttribute("datatypeLibrary", out string? localDt) ? localDt : inheritedDatatypeLib;

            return el.LocalName switch
            {
                "empty" => EmptyPatternAst.Instance,
                "notAllowed" => NotAllowedPatternAst.Instance,
                "text" => TextPatternAst.Instance,
                "element" => ParseElement(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "attribute" => ParseAttribute(el, inheritedNs, localNs, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "group" => FoldBinary(el, ns, dtLib, static (l, r) => new GroupPatternAst { Left = l, Right = r }, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "interleave" => FoldBinary(el, ns, dtLib, static (l, r) => new InterleavePatternAst { Left = l, Right = r }, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "choice" => FoldBinary(el, ns, dtLib, static (l, r) => new ChoicePatternAst { Left = l, Right = r }, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "oneOrMore" => new OneOrMorePatternAst { Child = ParseImplicitGroup(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) },
                "zeroOrMore" => new ZeroOrMorePatternAst { Child = ParseImplicitGroup(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) },
                "optional" => new OptionalPatternAst { Child = ParseImplicitGroup(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) },
                "list" => new ListPatternAst { Child = ParseImplicitGroup(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) },
                "mixed" => new MixedPatternAst { Child = ParseImplicitGroup(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) },
                "data" => ParseData(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "value" => ParseValue(el, ns, dtLib),
                "ref" => ParseRef(el, isParent: false),
                "parentRef" => ParseRef(el, isParent: true),
                "grammar" => ParseGrammar(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                "externalRef" => ParseExternalRef(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount),
                _ => throw new RelaxNgException(
                    $"Unknown RELAX NG pattern element '{el.LocalName}'.",
                    RelaxNgErrorCode.SchemaCompileError,
                    _baseUri),
            };
        }

        private ElementPatternAst ParseElement(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            NameClassAst? nameClass = null;
            var children = new List<PatternAst>();

            if (el.TryGetAttribute("name", out string? nameAttr))
                nameClass = CreateQNameClass(nameAttr, el, ns);

            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (!IsRng(child))
                    continue;

                if (nameClass is null)
                {
                    nameClass = ParseNameClass(child, ns, depth + 1);
                }
                else
                {
                    children.Add(ParsePattern(child, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1));
                }
            }

            if (nameClass is null)
                throw new RelaxNgException("RELAX NG <element> is missing a name attribute or name class.", RelaxNgErrorCode.SchemaCompileError, _baseUri);

            PatternAst content = children.Count == 0
                ? throw new RelaxNgException("RELAX NG <element> is missing a content pattern.", RelaxNgErrorCode.SchemaCompileError, _baseUri)
                : RelaxNgXmlTextHelpers.FoldBalanced(children, static (l, r) => new GroupPatternAst { Left = l, Right = r });

            return new ElementPatternAst { NameClass = nameClass, Content = content };
        }

        private AttributePatternAst ParseAttribute(
            XmlElementView el,
            string inheritedNs,
            string? explicitLocalNs,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            // ISO 19757-2 §4.8: <attribute name="x"> uses ns="" unless ns attribute is on <attribute> itself.
            string attrNameNs = explicitLocalNs ?? string.Empty;
            string contentNs = explicitLocalNs ?? inheritedNs;
            string? defaultValue = el.GetAttribute("defaultValue", RelaxNgConstants.CompatibilityAnnotationsNamespace);

            NameClassAst? nameClass = null;
            var children = new List<PatternAst>();

            if (el.TryGetAttribute("name", out string? nameAttr))
                nameClass = CreateQNameClass(nameAttr, el, attrNameNs);

            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (!IsRng(child))
                    continue;

                if (nameClass is null)
                {
                    nameClass = ParseNameClass(child, attrNameNs, depth + 1);
                }
                else
                {
                    children.Add(ParsePattern(child, contentNs, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1));
                }
            }

            if (nameClass is null)
                throw new RelaxNgException("RELAX NG <attribute> is missing a name attribute or name class.", RelaxNgErrorCode.SchemaCompileError, _baseUri);

            PatternAst content = children.Count == 0
                ? TextPatternAst.Instance
                : RelaxNgXmlTextHelpers.FoldBalanced(children, static (l, r) => new GroupPatternAst { Left = l, Right = r });

            return new AttributePatternAst { NameClass = nameClass, Content = content, DefaultValue = defaultValue };
        }

        private NameClassAst ParseNameClass(XmlElementView el, string inheritedNs, int depth)
        {
            CheckDepth(depth);
            string ns = el.TryGetAttribute("ns", out string? localNs) ? localNs : inheritedNs;
            switch (el.LocalName)
            {
                case "name":
                {
                    string qname = el.GetInnerText().Trim();
                    return CreateQNameClass(qname, el, ns);
                }
                case "anyName":
                    return new AnyNameClassAst { Except = ParseOptionalNameClassExcept(el, ns, depth + 1) };
                case "nsName":
                    return new NsNameClassAst { NamespaceUri = ns, Except = ParseOptionalNameClassExcept(el, ns, depth + 1) };
                case "choice":
                {
                    var items = new List<NameClassAst>();
                    foreach (XmlElementView child in el.EnumerateElements())
                    {
                        if (IsRng(child))
                            items.Add(ParseNameClass(child, ns, depth + 1));
                    }
                    if (items.Count == 0)
                        throw new RelaxNgException("RELAX NG name class <choice> requires at least one child.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                    return RelaxNgXmlTextHelpers.FoldBalancedNameClass(items);
                }
                default:
                    throw new RelaxNgException($"Unknown RELAX NG name class element '{el.LocalName}'.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            }
        }

        private NameClassAst? ParseOptionalNameClassExcept(XmlElementView el, string ns, int depth)
        {
            CheckDepth(depth);
            List<NameClassAst>? items = null;
            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (!IsRng(child))
                    continue;
                if (!string.Equals(child.LocalName, "except", StringComparison.Ordinal))
                    throw new RelaxNgException($"Unexpected child '{child.LocalName}' inside <{el.LocalName}>.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                foreach (XmlElementView ec in child.EnumerateElements())
                {
                    if (!IsRng(ec))
                        continue;
                    items ??= [];
                    items.Add(ParseNameClass(ec, ns, depth + 1));
                }
            }
            return items is null ? null : RelaxNgXmlTextHelpers.FoldBalancedNameClass(items);
        }

        private ExactNameClassAst CreateQNameClass(string rawName, XmlElementView el, string defaultNs)
        {
            int colon = rawName.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                if (!RelaxNgXmlTextHelpers.IsValidNcName(rawName))
                    throw new RelaxNgException($"Invalid NCName '{rawName}'.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                return new ExactNameClassAst { NamespaceUri = defaultNs, LocalName = rawName };
            }

            string prefix = rawName[..colon];
            string local = rawName[(colon + 1)..];
            if (!RelaxNgXmlTextHelpers.IsValidNcName(prefix) || !RelaxNgXmlTextHelpers.IsValidNcName(local))
                throw new RelaxNgException($"Invalid QName '{rawName}'.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            string? nsUri = LookupNamespace(el, prefix);
            if (nsUri is null)
                throw new RelaxNgException($"Unbound namespace prefix '{prefix}' in QName '{rawName}'.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            return new ExactNameClassAst { NamespaceUri = nsUri, LocalName = local };
        }

        private static string? LookupNamespace(XmlElementView el, string prefix)
        {
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
                return RelaxNgConstants.XmlNamespace;
            foreach (XmlNamespaceView nsView in el.EnumerateNamespaces())
            {
                if (string.Equals(nsView.Prefix, prefix, StringComparison.Ordinal))
                    return nsView.NamespaceUri;
            }
            return null;
        }

        private DataPatternAst ParseData(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            string? typeName = el.GetAttribute("type");
            if (string.IsNullOrEmpty(typeName))
                throw new RelaxNgException("RELAX NG <data> is missing a required 'type' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);

            var data = new DataPatternAst
            {
                DatatypeLibrary = dtLib,
                Type = typeName,
            };

            PatternAst? except = null;
            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (!IsRng(child))
                    continue;
                if (string.Equals(child.LocalName, "param", StringComparison.Ordinal))
                {
                    string? pName = child.GetAttribute("name");
                    if (string.IsNullOrEmpty(pName))
                        throw new RelaxNgException("RELAX NG <param> is missing a required 'name' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                    data.Params.Add(new ParamAst(pName, child.GetInnerText(), 0, 0));
                }
                else if (string.Equals(child.LocalName, "except", StringComparison.Ordinal))
                {
                    PatternAst ex = ParseImplicitChoice(child, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                    except = except is null ? ex : new ChoicePatternAst { Left = except, Right = ex };
                }
                else
                {
                    throw new RelaxNgException($"Unexpected child '{child.LocalName}' inside <data>.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                }
            }

            if (except is null)
                return data;

            var result = new DataPatternAst
            {
                DatatypeLibrary = data.DatatypeLibrary,
                Type = data.Type,
                Except = except,
            };
            result.Params.AddRange(data.Params);
            return result;
        }

        private static ValuePatternAst ParseValue(XmlElementView el, string ns, string dtLib)
        {
            string typeName = el.GetAttribute("type") ?? "token";
            string effectiveLib = el.TryGetAttribute("type", out _) ? dtLib : string.Empty;
            Dictionary<string, string>? prefixes = null;
            if (string.Equals(typeName, "QName", StringComparison.Ordinal) ||
                string.Equals(typeName, "NOTATION", StringComparison.Ordinal))
            {
                prefixes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (XmlNamespaceView nsView in el.EnumerateNamespaces())
                    prefixes[nsView.Prefix] = nsView.NamespaceUri;
            }
            return new ValuePatternAst
            {
                DatatypeLibrary = effectiveLib,
                Type = typeName,
                NamespaceUri = ns,
                LexicalValue = el.GetInnerText(),
                PrefixBindings = prefixes,
            };
        }

        private RefPatternAst ParseRef(XmlElementView el, bool isParent)
        {
            string? name = el.GetAttribute("name");
            if (string.IsNullOrEmpty(name))
                throw new RelaxNgException($"RELAX NG <{el.LocalName}> is missing a required 'name' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            return new RefPatternAst { Name = name, IsParent = isParent };
        }

        private GrammarPatternAst ParseGrammar(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            var grammar = new GrammarPatternAst { EffectiveBaseUri = _baseUri };
            ParseGrammarContent(el, ns, dtLib, grammar.Starts, grammar.Defines, grammar.Includes, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
            return grammar;
        }

        private void ParseGrammarContent(
            XmlElementView parent,
            string inheritedNs,
            string inheritedDtLib,
            List<DefineAst> starts,
            List<DefineAst> defines,
            List<IncludeAst>? includes,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            CheckDepth(depth);
            foreach (XmlElementView child in parent.EnumerateElements())
            {
                if (!IsRng(child))
                    continue;

                string ns = child.TryGetAttribute("ns", out string? localNs) ? localNs : inheritedNs;
                string dtLib = child.TryGetAttribute("datatypeLibrary", out string? localDt) ? localDt : inheritedDtLib;

                switch (child.LocalName)
                {
                    case "div":
                        ParseGrammarContent(child, ns, dtLib, starts, defines, includes, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        break;
                    case "start":
                        starts.Add(new DefineAst
                        {
                            Name = string.Empty,
                            Combine = ParseCombine(child),
                            Body = ParseImplicitGroup(child, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                        });
                        break;
                    case "define":
                    {
                        string? name = child.GetAttribute("name");
                        if (string.IsNullOrEmpty(name))
                            throw new RelaxNgException("RELAX NG <define> is missing a required 'name' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                        defines.Add(new DefineAst
                        {
                            Name = name,
                            Combine = ParseCombine(child),
                            Body = ParseImplicitGroup(child, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1),
                        });
                        break;
                    }
                    case "include":
                    {
                        if (includes is null)
                            throw new RelaxNgException("Nested <include> inside <include> is not allowed.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                        string? href = child.GetAttribute("href");
                        if (string.IsNullOrEmpty(href))
                            throw new RelaxNgException("RELAX NG <include> is missing a required 'href' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                        var inc = new IncludeAst
                        {
                            Href = href,
                            InheritedNamespace = localNs is not null ? localNs : inheritedNs,
                            DatatypeLibrary = dtLib,
                        };
                        ParseGrammarContent(child, ns, dtLib, inc.StartOverrides, inc.DefineOverrides, includes: null, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                        includes.Add(inc);
                        break;
                    }
                    default:
                        throw new RelaxNgException($"Unexpected element '{child.LocalName}' inside <grammar>.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
                }
            }
        }

        private PatternAst ParseExternalRef(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount)
        {
            string? href = el.GetAttribute("href");
            if (string.IsNullOrEmpty(href))
                throw new RelaxNgException("RELAX NG <externalRef> is missing a required 'href' attribute.", RelaxNgErrorCode.SchemaCompileError, _baseUri);

            (ReadOnlyMemory<byte> bytes, string effectiveUri) = LoadResource(href, _baseUri, _options, _activeIncludes, _includeDepth, ref loadedDocuments, ref totalBytes);
            try
            {
                return Parse(bytes.Span, _options, effectiveUri, _activeIncludes, _includeDepth + 1, ref loadedDocuments, ref totalBytes, ref patternCount, inheritedNs: ns, inheritedDatatypeLib: dtLib);
            }
            finally
            {
                _activeIncludes.Remove(effectiveUri);
            }
        }

        private CombineKind ParseCombine(XmlElementView el)
        {
            if (!el.TryGetAttribute("combine", out string? combine))
                return CombineKind.None;
            return combine switch
            {
                "choice" => CombineKind.Choice,
                "interleave" => CombineKind.Interleave,
                _ => throw new RelaxNgException($"Invalid combine value '{combine}'.", RelaxNgErrorCode.SchemaCompileError, _baseUri),
            };
        }

        private PatternAst FoldBinary(
            XmlElementView el,
            string ns,
            string dtLib,
            Func<PatternAst, PatternAst, PatternAst> factory,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            var children = ParseChildPatterns(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth);
            if (children.Count == 0)
                throw new RelaxNgException($"RELAX NG <{el.LocalName}> requires at least one child pattern.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            return RelaxNgXmlTextHelpers.FoldBalanced(children, factory);
        }

        private PatternAst ParseImplicitGroup(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            var children = ParseChildPatterns(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth);
            if (children.Count == 0)
                return EmptyPatternAst.Instance;
            return RelaxNgXmlTextHelpers.FoldBalanced(children, static (l, r) => new GroupPatternAst { Left = l, Right = r });
        }

        private PatternAst ParseImplicitChoice(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            var children = ParseChildPatterns(el, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth);
            if (children.Count == 0)
                throw new RelaxNgException($"RELAX NG <{el.LocalName}> requires at least one child pattern.", RelaxNgErrorCode.SchemaCompileError, _baseUri);
            return RelaxNgXmlTextHelpers.FoldBalanced(children, static (l, r) => new ChoicePatternAst { Left = l, Right = r });
        }

        private List<PatternAst> ParseChildPatterns(
            XmlElementView el,
            string ns,
            string dtLib,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount,
            int depth)
        {
            var list = new List<PatternAst>();
            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (IsRng(child))
                    list.Add(ParsePattern(child, ns, dtLib, ref loadedDocuments, ref totalBytes, ref patternCount, depth));
            }
            return list;
        }

        private void CheckDepth(int depth)
        {
            if (depth > _options.MaxRecursionDepth)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema nesting depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _baseUri);
            }
        }

        private void CountPattern(ref int patternCount)
        {
            patternCount++;
            if (patternCount > _options.MaxPatterns)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema exceeded MaxPatterns ({_options.MaxPatterns})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _baseUri);
            }
        }

        private static bool IsRng(XmlElementView el) =>
            string.Equals(el.NamespaceUri, RelaxNgConstants.StructureNamespace, StringComparison.Ordinal);
    }

    internal static (ReadOnlyMemory<byte> Bytes, string EffectiveUri) LoadResource(
        string href,
        string? baseUri,
        RelaxNgCompilationOptions options,
        HashSet<string> activeIncludes,
        int includeDepth,
        ref int loadedDocuments,
        ref long totalBytes)
    {
        if (includeDepth + 1 > options.MaxIncludeDepth)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Include depth exceeded MaxIncludeDepth ({options.MaxIncludeDepth}) while resolving '{href}'."),
                RelaxNgErrorCode.LimitExceeded,
                baseUri);
        }

        if (options.ResourceResolver is null)
        {
            throw new RelaxNgException(
                $"Cannot resolve external RELAX NG reference '{href}': ResourceResolver is not configured (fail-closed).",
                RelaxNgErrorCode.UnresolvedResource,
                baseUri);
        }

        ReadOnlyMemory<byte>? resolved = options.ResourceResolver.ResolveResource(href, baseUri);
        if (!resolved.HasValue)
        {
            throw new RelaxNgException(
                $"External RELAX NG reference '{href}' could not be resolved by ResourceResolver.",
                RelaxNgErrorCode.UnresolvedResource,
                baseUri);
        }

        string effectiveUri = RelaxNgXmlTextHelpers.ResolveEffectiveUri(href, baseUri);
        if (!activeIncludes.Add(effectiveUri))
        {
            throw new RelaxNgException(
                $"Cyclic RELAX NG include/externalRef detected for '{effectiveUri}'.",
                RelaxNgErrorCode.CyclicReference,
                baseUri);
        }

        loadedDocuments++;
        if (loadedDocuments > options.MaxIncludeDocuments)
        {
            activeIncludes.Remove(effectiveUri);
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Include document count exceeded MaxIncludeDocuments ({options.MaxIncludeDocuments})."),
                RelaxNgErrorCode.LimitExceeded,
                baseUri);
        }

        totalBytes += resolved.Value.Length;
        if (totalBytes > options.MaxSchemaBytes)
        {
            activeIncludes.Remove(effectiveUri);
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Cumulative schema bytes exceeded MaxSchemaBytes ({options.MaxSchemaBytes})."),
                RelaxNgErrorCode.LimitExceeded,
                baseUri);
        }

        return (resolved.Value, effectiveUri);
    }

    internal static (GrammarPatternAst Grammar, string EffectiveUri) ParseIncludedGrammar(
        string href,
        string? inheritedNs,
        string? baseUri,
        RelaxNgCompilationOptions options,
        HashSet<string> activeIncludes,
        int includeDepth,
        ref int loadedDocuments,
        ref long totalBytes,
        ref int patternCount,
        string? inheritedDatatypeLib = null)
    {
        (ReadOnlyMemory<byte> bytes, string effectiveUri) = LoadResource(href, baseUri, options, activeIncludes, includeDepth, ref loadedDocuments, ref totalBytes);
        try
        {
            PatternAst parsed = Parse(bytes.Span, options, effectiveUri, activeIncludes, includeDepth + 1, ref loadedDocuments, ref totalBytes, ref patternCount, inheritedNs, inheritedDatatypeLib);
            if (parsed is not GrammarPatternAst grammar)
            {
                throw new RelaxNgException(
                    $"Included RELAX NG document '{href}' must have a <grammar> root element.",
                    RelaxNgErrorCode.SchemaCompileError,
                    effectiveUri);
            }
            // Caller (MergeIncludes) removes effectiveUri from activeIncludes after recursing into nested includes.
            return (grammar, effectiveUri);
        }
        catch
        {
            activeIncludes.Remove(effectiveUri);
            throw;
        }
    }
}
