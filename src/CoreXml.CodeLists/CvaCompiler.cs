using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;

namespace CoreXml.CodeLists;

/// <summary>Immutable compiled OASIS CVA 1.0 document ready for repeated multi-threaded validation via <see cref="CvaValidator"/>.</summary>
public sealed class CvaCompiledDocument
{
    internal sealed class CompiledContext
    {
        internal CompiledContext(
            CvaContext context,
            CvaValueList[] valueLists,
            XmlXPathExpression? scopeXPath1,
            XmlXPathExpression? itemXPath1,
            XmlXPath2Expression? scopeXPath2,
            XmlXPath2Expression? itemXPath2)
        {
            Context = context;
            ValueLists = valueLists;
            ScopeXPath1 = scopeXPath1;
            ItemXPath1 = itemXPath1;
            ScopeXPath2 = scopeXPath2;
            ItemXPath2 = itemXPath2;
        }

        internal CvaContext Context { get; }
        internal CvaValueList[] ValueLists { get; }
        internal XmlXPathExpression? ScopeXPath1 { get; }
        internal XmlXPathExpression? ItemXPath1 { get; }
        internal XmlXPath2Expression? ScopeXPath2 { get; }
        internal XmlXPath2Expression? ItemXPath2 { get; }
    }

    private readonly CompiledContext[] _compiledContexts;

    internal CvaCompiledDocument(
        string? title,
        CvaXPathVersion xpathVersion,
        bool trimCodeValues,
        IReadOnlyDictionary<string, CvaValueList> valueLists,
        CompiledContext[] compiledContexts,
        CvaOptions options)
    {
        Title = title;
        XPathVersion = xpathVersion;
        TrimCodeValues = trimCodeValues;
        ValueLists = valueLists;
        _compiledContexts = compiledContexts;
        var contexts = new CvaContext[compiledContexts.Length];
        for (int i = 0; i < compiledContexts.Length; i++)
            contexts[i] = compiledContexts[i].Context;
        Contexts = Array.AsReadOnly(contexts);
        Options = options;
    }

    /// <summary>Gets the optional document title.</summary>
    public string? Title { get; }

    /// <summary>Gets the resolved XPath version used by compiled context expressions.</summary>
    public CvaXPathVersion XPathVersion { get; }

    /// <summary>Gets whether evaluated code values are trimmed before lookup.</summary>
    public bool TrimCodeValues { get; }

    /// <summary>Gets the bound value lists keyed by identifier.</summary>
    public IReadOnlyDictionary<string, CvaValueList> ValueLists { get; }

    /// <summary>Gets the compiled context association rules.</summary>
    public IReadOnlyList<CvaContext> Contexts { get; }

    internal CompiledContext[] CompiledContexts => _compiledContexts;

    internal CvaOptions Options { get; }
}

/// <summary>
/// Compiles OASIS Context/Value Association (CVA) 1.0 documents with XPath 1.0 or XPath 2.0 bindings and zero XSLT dependency.
/// Supports UBL 2.1-2.4, UN/CEFACT CII, and NIEM contexts while skipping unknown extension elements cleanly.
/// </summary>
public static class CvaCompiler
{
    /// <summary>The OASIS CVA 1.0 XML namespace URI.</summary>
    public const string CvaNamespace = "http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/";

    private static ReadOnlySpan<byte> CvaNsUtf8 => "http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"u8;
    private static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;

    /// <summary>Compiles a UTF-8 CVA 1.0 document using a dictionary of preloaded <see cref="CodeListTable"/> instances.</summary>
    public static CvaCompiledDocument Compile(
        ReadOnlySpan<byte> utf8Cva,
        IReadOnlyDictionary<string, CodeListTable> codeLists,
        CvaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(codeLists);
        return Compile(utf8Cva, key => codeLists.TryGetValue(key, out CodeListTable? table) ? table : null, options);
    }

    /// <summary>Compiles a CVA 1.0 XML string using a dictionary of preloaded <see cref="CodeListTable"/> instances.</summary>
    public static CvaCompiledDocument Compile(
        string cvaXml,
        IReadOnlyDictionary<string, CodeListTable> codeLists,
        CvaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cvaXml);
        ArgumentNullException.ThrowIfNull(codeLists);
        return Compile(cvaXml, key => codeLists.TryGetValue(key, out CodeListTable? table) ? table : null, options);
    }

    /// <summary>Compiles a CVA 1.0 XML string using a caller-supplied code-list resolver.</summary>
    public static CvaCompiledDocument Compile(
        string cvaXml,
        Func<string, CodeListTable?> codeListResolver,
        CvaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cvaXml);
        ArgumentNullException.ThrowIfNull(codeListResolver);
        CvaOptions opts = (options ?? new CvaOptions()).ValidateAndClone();
        if (cvaXml.Length > opts.MaxBytes)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"CVA document exceeds MaxBytes ({opts.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded);
        }

        int pooledMax = (int)Math.Min(opts.MaxBytes, Array.MaxLength);
        int initialCapacity = Math.Min(Math.Max(cvaXml.Length, 256), pooledMax);
        using var writer = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: pooledMax);
        try
        {
            _ = writer.WriteStrictUtf8(cvaXml.AsSpan(), pooledMax);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"CVA document exceeds MaxBytes ({opts.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded,
                ex);
        }
        catch (EncoderFallbackException ex)
        {
            throw new CodeListsException(
                "Malformed CVA XML document: Invalid UTF-16 surrogate in XML input.",
                CodeListsFailureKind.SyntaxError,
                ex);
        }

        return Compile(writer.WrittenSpan, codeListResolver, opts);
    }

    /// <summary>Compiles a UTF-8 CVA 1.0 document using a caller-supplied code-list resolver.</summary>
    public static CvaCompiledDocument Compile(
        ReadOnlySpan<byte> utf8Cva,
        Func<string, CodeListTable?> codeListResolver,
        CvaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(codeListResolver);
        CvaOptions opts = (options ?? new CvaOptions()).ValidateAndClone();

        var state = new BuildState(opts, codeListResolver);
        ParseDocument(utf8Cva, state, includeUri: null, includeDepth: 0);

        CvaXPathVersion resolvedVersion = state.EffectiveXPathVersion;
        var compiledContexts = new CvaCompiledDocument.CompiledContext[state.RawContexts.Count];
        for (int i = 0; i < state.RawContexts.Count; i++)
        {
            RawContext raw = state.RawContexts[i];
            var boundLists = new CvaValueList[raw.ValueListIds.Length];
            for (int v = 0; v < raw.ValueListIds.Length; v++)
            {
                string vlId = raw.ValueListIds[v];
                if (!state.ValueLists.TryGetValue(vlId, out CvaValueList? vl))
                {
                    throw new CodeListsException(
                        $"CVA context references undeclared ValueList '{vlId}'.",
                        CodeListsFailureKind.CompilationError);
                }

                boundLists[v] = vl;
            }

            string effectiveItemExpr = NormalizeItemExpression(raw.Item, raw.Scope is not null);
            string? effectiveScopeExpr = raw.Scope is not null ? NormalizeScopeExpression(raw.Scope) : null;

            XmlXPathExpression? s1 = null;
            XmlXPathExpression? i1 = null;
            XmlXPath2Expression? s2 = null;
            XmlXPath2Expression? i2 = null;

            try
            {
                if (resolvedVersion == CvaXPathVersion.XPath20)
                {
                    if (effectiveScopeExpr is not null)
                        s2 = XmlXPath2Expression.Compile(effectiveScopeExpr, raw.Namespaces, opts.XPath2Options);
                    i2 = XmlXPath2Expression.Compile(effectiveItemExpr, raw.Namespaces, opts.XPath2Options);
                }
                else
                {
                    if (effectiveScopeExpr is not null)
                        s1 = XmlXPathExpression.Compile(effectiveScopeExpr, raw.Namespaces, opts.XPath1Options);
                    i1 = XmlXPathExpression.Compile(effectiveItemExpr, raw.Namespaces, opts.XPath1Options);
                }
            }
            catch (XmlXPathException ex)
            {
                throw new CodeListsException("Invalid XPath expression in CVA context.", CodeListsFailureKind.CompilationError, ex);
            }

            var ctxModel = new CvaContext(raw.Item, raw.Scope, raw.ValueListIds, raw.Address, raw.Mark, raw.Message);
            compiledContexts[i] = new CvaCompiledDocument.CompiledContext(ctxModel, boundLists, s1, i1, s2, i2);
        }

        return new CvaCompiledDocument(
            state.Title,
            resolvedVersion,
            opts.TrimCodeValues,
            state.ValueLists.ToFrozenDictionary(StringComparer.Ordinal),
            compiledContexts,
            opts);
    }

    private static string NormalizeScopeExpression(string scope)
    {
        string trimmed = scope.Trim();
        if (trimmed.Length > 0 && trimmed[0] is '/' or '.')
            return trimmed;
        return "//" + trimmed;
    }

    private static string NormalizeItemExpression(string item, bool hasScope)
    {
        string trimmed = item.Trim();
        if (trimmed.Contains('|', StringComparison.Ordinal))
        {
            List<string> branches = SplitTopLevelUnion(trimmed);
            if (branches.Count > 1)
            {
                for (int i = 0; i < branches.Count; i++)
                    branches[i] = NormalizeSingleItemBranch(branches[i], hasScope);
                return string.Join(" | ", branches);
            }
        }

        return NormalizeSingleItemBranch(trimmed, hasScope);
    }

    private static string NormalizeSingleItemBranch(string branch, bool hasScope)
    {
        string trimmed = branch.Trim();
        if (trimmed.Length > 0 && trimmed[0] is '/' or '.')
            return trimmed;

        if (!hasScope)
            return "//" + trimmed;

        // Inside a scope node, attribute selectors like @currencyID apply to the scope element itself,
        // while element paths can match either direct children or descendants of the scope node.
        if (trimmed.Length > 0 && trimmed[0] == '@')
            return trimmed;

        return ".//" + trimmed;
    }

    private static List<string> SplitTopLevelUnion(string expression)
    {
        var parts = new List<string>();
        int start = 0;
        int bracketDepth = 0;
        int parenDepth = 0;
        char quote = '\0';

        for (int i = 0; i < expression.Length; i++)
        {
            char c = expression[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                continue;
            }

            if (c is '\'' or '"')
                quote = c;
            else if (c == '[')
                bracketDepth++;
            else if (c == ']' && bracketDepth > 0)
                bracketDepth--;
            else if (c == '(')
                parenDepth++;
            else if (c == ')' && parenDepth > 0)
                parenDepth--;
            else if (c == '|' && bracketDepth == 0 && parenDepth == 0)
            {
                parts.Add(expression[start..i]);
                start = i + 1;
            }
        }

        parts.Add(expression[start..]);
        return parts;
    }

    private sealed class RawContext
    {
        internal RawContext(
            string item,
            string? scope,
            string[] valueListIds,
            string? address,
            string? mark,
            string? message,
            XmlNamespaceContext namespaces)
        {
            Item = item;
            Scope = scope;
            ValueListIds = valueListIds;
            Address = address;
            Mark = mark;
            Message = message;
            Namespaces = namespaces;
        }

        internal string Item { get; }
        internal string? Scope { get; }
        internal string[] ValueListIds { get; }
        internal string? Address { get; }
        internal string? Mark { get; }
        internal string? Message { get; }
        internal XmlNamespaceContext Namespaces { get; }
    }

    private sealed class BuildState
    {
        internal BuildState(CvaOptions options, Func<string, CodeListTable?> resolver)
        {
            Options = options;
            Resolver = resolver;
            EffectiveXPathVersion = options.XPathVersion == CvaXPathVersion.Auto ? CvaXPathVersion.XPath10 : options.XPathVersion;
        }

        internal CvaOptions Options { get; }
        internal Func<string, CodeListTable?> Resolver { get; }
        internal string? Title { get; set; }
        internal CvaXPathVersion EffectiveXPathVersion { get; set; }
        internal Dictionary<string, CvaValueList> ValueLists { get; } = [with(StringComparer.Ordinal)];
        internal List<RawContext> RawContexts { get; } = [];
        internal HashSet<string> ActiveIncludes { get; } = [with(StringComparer.Ordinal)];
        internal int IncludedDocumentCount { get; set; }
    }

    private static void ParseDocument(ReadOnlySpan<byte> utf8Cva, BuildState state, string? includeUri, int includeDepth)
    {
        if (utf8Cva.IsEmpty)
            throw new CodeListsException("CVA document is empty.", CodeListsFailureKind.SyntaxError);

        if (utf8Cva.Length > state.Options.MaxBytes)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"CVA document exceeds MaxBytes ({state.Options.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded);
        }

        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = state.Options.MaxDepth,
            MaxAttributes = 64,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };

        using var ns = new Utf8XmlNamespaceResolver();
        var parser = new Parser(utf8Cva, readerOptions, state, ns, includeUri, includeDepth);
        parser.ParseRoot();
    }

    private ref struct Parser
    {
        private Utf8XmlReader _reader;
        private bool _hasCurrent;
        private readonly BuildState _state;
        private readonly Utf8XmlNamespaceResolver _ns;
        private readonly string? _includeUri;
        private readonly int _includeDepth;

        internal Parser(
            ReadOnlySpan<byte> utf8Cva,
            Utf8XmlReaderOptions readerOptions,
            BuildState state,
            Utf8XmlNamespaceResolver ns,
            string? includeUri,
            int includeDepth)
        {
            _reader = new Utf8XmlReader(utf8Cva, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            _hasCurrent = false;
            _state = state;
            _ns = ns;
            _includeUri = includeUri;
            _includeDepth = includeDepth;
        }

        internal void ParseRoot()
        {
            while (MoveNext() && _reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (!_hasCurrent || _reader.TokenType != XmlTokenType.StartElement)
                throw new CodeListsException("CVA document does not contain a root <ContextValueAssociation> element.", CodeListsFailureKind.SyntaxError);

            ReadOnlySpan<byte> rootPrefix = _reader.PrefixSpan;
            ReadOnlySpan<byte> rootLocal = _reader.LocalNameSpan;

            _ns.PushScope();
            string? queryBinding = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declared))
                    DeclareNamespace(declared);
                else if (ap.IsEmpty && al.SequenceEqual("queryBinding"u8))
                    queryBinding = _reader.GetString();
            }

            if (!rootLocal.SequenceEqual("ContextValueAssociation"u8) || !IsCvaNamespace(rootPrefix, allowEmpty: false))
            {
                throw new CodeListsException(
                    "Root element must be <ContextValueAssociation> in namespace 'http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/'.",
                    CodeListsFailureKind.InvalidDocument);
            }

            ApplyQueryBinding(queryBinding);

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (!IsCvaNamespace(prefix, allowEmpty: true))
                {
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("Title"u8))
                {
                    AdvancePastAttributes();
                    _state.Title ??= ReadElementText();
                }
                else if (local.SequenceEqual("Include"u8))
                {
                    ParseInclude();
                }
                else if (local.SequenceEqual("ValueLists"u8))
                {
                    AdvancePastAttributes();
                    ParseValueLists();
                }
                else if (local.SequenceEqual("Contexts"u8))
                {
                    AdvancePastAttributes();
                    ParseContexts();
                }
                else
                {
                    // Skip Annotation, InstanceMetadataSets, or unknown extension elements safely.
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }

            _ns.PopScope();
        }

        private readonly void ApplyQueryBinding(string? queryBinding)
        {
            if (string.IsNullOrWhiteSpace(queryBinding))
                return;

            string normalized = queryBinding.Trim();
            if (normalized.StartsWith("xslt", StringComparison.OrdinalIgnoreCase))
            {
                throw new CodeListsException(
                    $"CVA queryBinding '{normalized}' is not supported (zero-XSLT mode).",
                    CodeListsFailureKind.UnsupportedFeature);
            }

            if (_state.Options.XPathVersion != CvaXPathVersion.Auto)
                return;

            if (string.Equals(normalized, "xpath2", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "xpath2.0", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "xpath20", StringComparison.OrdinalIgnoreCase))
            {
                _state.EffectiveXPathVersion = CvaXPathVersion.XPath20;
            }
            else if (string.Equals(normalized, "xpath", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(normalized, "xpath1", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(normalized, "xpath1.0", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(normalized, "xpath10", StringComparison.OrdinalIgnoreCase))
            {
                _state.EffectiveXPathVersion = CvaXPathVersion.XPath10;
            }
            else
            {
                throw new CodeListsException(
                    $"Unsupported CVA queryBinding '{normalized}'.",
                    CodeListsFailureKind.UnsupportedFeature);
            }
        }

        private void ParseInclude()
        {
            string? uri = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    DeclareNamespace(d);
                else if (ap.IsEmpty && al.SequenceEqual("uri"u8))
                    uri = _reader.GetString();
            }

            SkipBody();

            if (string.IsNullOrWhiteSpace(uri))
                throw new CodeListsException("CVA <Include> element is missing required 'uri' attribute.", CodeListsFailureKind.InvalidDocument);

            if (_includeDepth >= _state.Options.MaxIncludeDepth)
                throw new CodeListsException("CVA <Include> exceeded MaxIncludeDepth.", CodeListsFailureKind.LimitExceeded);

            if (_state.Options.IncludeResolver is null)
                throw new CodeListsException($"CVA <Include uri=\"{uri}\"/> cannot be resolved without an IncludeResolver.", CodeListsFailureKind.CompilationError);

            if (!_state.ActiveIncludes.Add(uri) || string.Equals(_includeUri, uri, StringComparison.Ordinal))
                throw new CodeListsException($"Cyclic CVA <Include uri=\"{uri}\"/> detected.", CodeListsFailureKind.CompilationError);

            try
            {
                if (_state.IncludedDocumentCount >= _state.Options.MaxIncludedDocuments)
                {
                    throw new CodeListsException(
                        string.Create(CultureInfo.InvariantCulture, $"CVA <Include> count exceeded MaxIncludedDocuments ({_state.Options.MaxIncludedDocuments})."),
                        CodeListsFailureKind.LimitExceeded);
                }

                _state.IncludedDocumentCount++;
                ReadOnlyMemory<byte>? included = _state.Options.IncludeResolver(uri) ?? throw new CodeListsException($"CVA <Include uri=\"{uri}\"/> could not be resolved.", CodeListsFailureKind.CompilationError);
                ParseDocument(included.Value.Span, _state, uri, _includeDepth + 1);
            }
            finally
            {
                _state.ActiveIncludes.Remove(uri);
            }
        }

        private void ParseValueLists()
        {
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    return;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (IsCvaNamespace(prefix, allowEmpty: true) && local.SequenceEqual("ValueList"u8))
                {
                    ParseValueList();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }
        }

        private void ParseValueList()
        {
            if (_state.ValueLists.Count >= _state.Options.MaxValueLists)
                throw new CodeListsException("CVA <ValueList> count exceeds MaxValueLists.", CodeListsFailureKind.LimitExceeded);

            string? xmlId = null;
            string? idAttr = null;
            string? uri = null;
            string? key = null;

            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    DeclareNamespace(d);
                else if (ap.SequenceEqual(XmlPrefixUtf8) && al.SequenceEqual("id"u8))
                    xmlId = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("id"u8))
                    idAttr = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("uri"u8))
                    uri = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("key"u8))
                    key = _reader.GetString();
            }

            SkipBody();

            string? id = !string.IsNullOrEmpty(xmlId) ? xmlId : idAttr;
            if (string.IsNullOrEmpty(id))
                throw new CodeListsException("CVA <ValueList> is missing required 'xml:id' attribute.", CodeListsFailureKind.InvalidDocument);

            if (string.IsNullOrEmpty(uri))
                throw new CodeListsException($"CVA <ValueList xml:id=\"{id}\"> is missing required 'uri' attribute.", CodeListsFailureKind.InvalidDocument);

            if (_state.ValueLists.ContainsKey(id))
                throw new CodeListsException($"Duplicate CVA <ValueList xml:id=\"{id}\"> declaration.", CodeListsFailureKind.CompilationError);

            CodeListTable? table = _state.Resolver(uri) ?? throw new CodeListsException($"Could not resolve genericode table for ValueList '{id}' (uri='{uri}').", CodeListsFailureKind.CompilationError);
            if (key is not null && !IsIndexedKeyColumn(table, key))
                throw new CodeListsException($"ValueList '{id}' specifies key column '{key}' which is not an indexed <Key> column.", CodeListsFailureKind.CompilationError);

            _state.ValueLists.Add(id, new CvaValueList(id, uri, key, table));
        }

        private static bool IsIndexedKeyColumn(CodeListTable table, string keyColumnId)
        {
            if (string.Equals(table.PrimaryKeyColumnId, keyColumnId, StringComparison.Ordinal))
                return true;

            for (int i = 0; i < table.KeyColumnIds.Count; i++)
            {
                if (string.Equals(table.KeyColumnIds[i], keyColumnId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private void ParseContexts()
        {
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    return;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (IsCvaNamespace(prefix, allowEmpty: true) && local.SequenceEqual("Context"u8))
                {
                    ParseContext();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }
        }

        private void ParseContext()
        {
            if (_state.RawContexts.Count >= _state.Options.MaxContexts)
                throw new CodeListsException("CVA <Context> count exceeds MaxContexts.", CodeListsFailureKind.LimitExceeded);

            string? item = null;
            string? scope = null;
            string? valuesAttr = null;
            string? address = null;
            string? mark = null;

            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    DeclareNamespace(d);
                else if (ap.IsEmpty && al.SequenceEqual("item"u8))
                    item = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("scope"u8))
                    scope = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("values"u8))
                    valuesAttr = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("address"u8))
                    address = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("mark"u8))
                    mark = _reader.GetString();
            }

            XmlNamespaceContext nsContext = CaptureNamespaceContext();
            string? message = null;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();
                AdvancePastAttributes();

                if (IsCvaNamespace(prefix, allowEmpty: true) && local.SequenceEqual("Message"u8))
                {
                    message = ReadElementText();
                }
                else
                {
                    SkipBody();
                }

                _ns.PopScope();
            }

            string? effectiveItem = !string.IsNullOrWhiteSpace(item) ? item : address;
            if (string.IsNullOrWhiteSpace(effectiveItem))
                throw new CodeListsException("CVA <Context> is missing required 'item' or 'address' attribute.", CodeListsFailureKind.InvalidDocument);

            if (string.IsNullOrWhiteSpace(valuesAttr))
                throw new CodeListsException($"CVA <Context item=\"{effectiveItem}\"> is missing required 'values' attribute.", CodeListsFailureKind.InvalidDocument);

            string[] valueIds = valuesAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (valueIds.Length == 0)
                throw new CodeListsException($"CVA <Context item=\"{effectiveItem}\"> specifies no value-list identifiers.", CodeListsFailureKind.InvalidDocument);

            _state.RawContexts.Add(new RawContext(effectiveItem, scope, valueIds, address, mark, message, nsContext));
        }

        private readonly XmlNamespaceContext CaptureNamespaceContext()
        {
            var ctx = new XmlNamespaceContext();
            for (int i = 0; i < _ns.BindingCount; i++)
            {
                _ns.GetBinding(i, out _, out ReadOnlySpan<byte> pUtf8, out ReadOnlySpan<byte> uUtf8);
                if (pUtf8.IsEmpty)
                    continue;

                string prefix = Encoding.UTF8.GetString(pUtf8);
                string uri = Encoding.UTF8.GetString(uUtf8);
                try
                {
                    ctx.AddNamespace(prefix, uri);
                }
                catch (ArgumentException)
                {
                    throw CreateInvalidNamespaceException();
                }
            }

            return ctx;
        }

        private static CodeListsException CreateInvalidNamespaceException() =>
            new("Invalid XML namespace binding in CVA document.", CodeListsFailureKind.InvalidDocument);

        private string ReadElementText()
        {
            StringBuilder? sb = null;
            string? single = null;
            while (_hasCurrent)
            {
                XmlTokenType token = _reader.TokenType;
                if (token == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (token is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    string chunk = _reader.GetString();
                    if (sb is not null)
                        sb.Append(chunk);
                    else if (single is null)
                        single = chunk;
                    else
                    {
                        sb = new StringBuilder(single.Length + chunk.Length);
                        sb.Append(single);
                        sb.Append(chunk);
                    }

                    MoveNext();
                }
                else if (token == XmlTokenType.StartElement)
                {
                    _ns.PushScope();
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                }
                else
                {
                    MoveNext();
                }
            }

            return sb?.ToString() ?? single ?? string.Empty;
        }

        private void AdvancePastAttributes()
        {
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declared))
                    DeclareNamespace(declared);
            }
        }

        private void DeclareNamespace(scoped ReadOnlySpan<byte> declaredPrefix)
        {
            try
            {
                _ = _ns.DeclareAttributeValue(declaredPrefix, ref _reader);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new CodeListsException("Invalid XML namespace declaration in CVA document.", CodeListsFailureKind.SyntaxError, ex);
            }
        }

        private void SkipBody()
        {
            int depth = 1;
            while (depth > 0 && _hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.StartElement)
                    depth++;
                else if (_reader.TokenType == XmlTokenType.EndElement)
                    depth--;

                MoveNext();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsCvaNamespace(scoped ReadOnlySpan<byte> prefix, bool allowEmpty)
        {
            if (_ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uriUtf8))
                return uriUtf8.SequenceEqual(CvaNsUtf8) || (allowEmpty && uriUtf8.IsEmpty);

            return allowEmpty && prefix.IsEmpty;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext()
        {
            try
            {
                _hasCurrent = _reader.Read();
                return _hasCurrent;
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw new CodeListsException("DTD declarations are prohibited in CVA documents.", CodeListsFailureKind.DtdProhibited, ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded)
            {
                throw new CodeListsException("CVA document exceeded MaxDepth.", CodeListsFailureKind.LimitExceeded, ex);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException)
            {
                throw new CodeListsException("Malformed CVA XML document.", CodeListsFailureKind.SyntaxError, ex);
            }
        }
    }
}

/// <summary>Thread-safe validator applying a <see cref="CvaCompiledDocument"/> to XML business documents (UBL, CII, NIEM).</summary>
public sealed class CvaValidator
{
    private readonly CvaCompiledDocument _compiled;

    /// <summary>Initializes a new <see cref="CvaValidator"/> for <paramref name="compiled"/>.</summary>
    public CvaValidator(CvaCompiledDocument compiled)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        _compiled = compiled;
    }

    /// <summary>Gets the compiled CVA document used by this validator.</summary>
    public CvaCompiledDocument CompiledDocument => _compiled;

    /// <summary>Validates a UTF-8 XML document against the compiled CVA rules.</summary>
    public CvaValidationResult Validate(ReadOnlySpan<byte> utf8Xml, CvaValidationOptions? options = null)
    {
        using XmlDocument doc = ParseXmlDocument(utf8Xml);
        return Validate(doc, options);
    }

    /// <summary>Validates an XML string against the compiled CVA rules.</summary>
    public CvaValidationResult Validate(string xml, CvaValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        using XmlDocument doc = ParseXmlDocument(xml);
        return Validate(doc, options);
    }

    /// <summary>Validates a parsed <see cref="XmlDocument"/> against the compiled CVA rules.</summary>
    public CvaValidationResult Validate(XmlDocument document, CvaValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(document);
        return Validate(xpathDoc, options);
    }

    /// <summary>Validates an <see cref="XmlXPathDocument"/> against the compiled CVA rules.</summary>
    public CvaValidationResult Validate(XmlXPathDocument document, CvaValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        int maxDiagnostics = options?.MaxDiagnostics ?? 1_000;
        if (maxDiagnostics <= 0)
            throw new CodeListsException("MaxDiagnostics must be positive.", CodeListsFailureKind.InvalidDocument);
        CancellationToken ct = options?.CancellationToken ?? default;

        XmlXPathContext xpath1Ctx = new()
        {
            Options = options?.XPath1Options ?? _compiled.Options.XPath1Options ?? XmlXPathOptions.Default,
            CancellationToken = ct,
        };
        XmlXPath2Context xpath2Ctx = new()
        {
            Options = options?.XPath2Options ?? _compiled.Options.XPath2Options ?? XmlXPath2Options.Default,
            CancellationToken = ct,
        };

        List<CvaViolation>? violations = null;
        int nodesChecked = 0;
        bool truncated = false;

        CvaCompiledDocument.CompiledContext[] contexts = _compiled.CompiledContexts;
        for (int c = 0; c < contexts.Length && !truncated; c++)
        {
            ct.ThrowIfCancellationRequested();
            CvaCompiledDocument.CompiledContext entry = contexts[c];

            if (_compiled.XPathVersion == CvaXPathVersion.XPath20)
            {
                if (entry.ScopeXPath2 is not null)
                {
                    IReadOnlyList<XmlXPathNode> scopes = entry.ScopeXPath2.EvaluateNodes(document.RootNode, xpath2Ctx);
                    for (int s = 0; s < scopes.Count && !truncated; s++)
                    {
                        ct.ThrowIfCancellationRequested();
                        IReadOnlyList<XmlXPathNode> nodes = entry.ItemXPath2!.EvaluateNodes(scopes[s], xpath2Ctx);
                        CheckNodes(nodes, entry, maxDiagnostics, ref violations, ref nodesChecked, ref truncated);
                    }
                }
                else
                {
                    IReadOnlyList<XmlXPathNode> nodes = entry.ItemXPath2!.EvaluateNodes(document.RootNode, xpath2Ctx);
                    CheckNodes(nodes, entry, maxDiagnostics, ref violations, ref nodesChecked, ref truncated);
                }
            }
            else
            {
                if (entry.ScopeXPath1 is not null)
                {
                    IReadOnlyList<XmlXPathNode> scopes = entry.ScopeXPath1.EvaluateNodeSet(document.RootNode, xpath1Ctx);
                    for (int s = 0; s < scopes.Count && !truncated; s++)
                    {
                        ct.ThrowIfCancellationRequested();
                        IReadOnlyList<XmlXPathNode> nodes = entry.ItemXPath1!.EvaluateNodeSet(scopes[s], xpath1Ctx);
                        CheckNodes(nodes, entry, maxDiagnostics, ref violations, ref nodesChecked, ref truncated);
                    }
                }
                else
                {
                    IReadOnlyList<XmlXPathNode> nodes = entry.ItemXPath1!.EvaluateNodeSet(document.RootNode, xpath1Ctx);
                    CheckNodes(nodes, entry, maxDiagnostics, ref violations, ref nodesChecked, ref truncated);
                }
            }
        }

        IReadOnlyList<CvaViolation> resultList = violations is null ? [] : violations.ToArray();
        return new CvaValidationResult(resultList, nodesChecked, truncated);
    }

    private void CheckNodes(
        IReadOnlyList<XmlXPathNode> nodes,
        CvaCompiledDocument.CompiledContext entry,
        int maxDiagnostics,
        ref List<CvaViolation>? violations,
        ref int nodesChecked,
        ref bool truncated)
    {
        for (int n = 0; n < nodes.Count; n++)
        {
            nodesChecked++;
            XmlXPathNode node = nodes[n];
            string rawValue = node.StringValue;
            ReadOnlySpan<char> codeSpan = _compiled.TrimCodeValues ? rawValue.AsSpan().Trim() : rawValue.AsSpan();

            if (MatchesAnyValueList(entry.ValueLists, codeSpan))
                continue;

            violations ??= [];
            if (violations.Count >= maxDiagnostics)
            {
                truncated = true;
                return;
            }

            string codeValue = codeSpan.Length == rawValue.Length ? rawValue : codeSpan.ToString();
            string message = entry.Context.Message ??
                $"Value '{codeValue}' at '{entry.Context.Item}' is not valid in value list(s) [{string.Join(", ", entry.Context.ValueListIds)}].";

            violations.Add(new CvaViolation(
                entry.Context.Item,
                entry.Context.Scope,
                entry.Context.ValueListIds,
                codeValue,
                node.Name,
                BuildNodePath(node),
                message,
                entry.Context.Mark,
                node.DocumentOrder));
        }
    }

    private static bool MatchesAnyValueList(CvaValueList[] valueLists, ReadOnlySpan<char> code)
    {
        for (int i = 0; i < valueLists.Length; i++)
        {
            CvaValueList vl = valueLists[i];
            if (vl.KeyColumnId is null)
            {
                if (vl.Table.ContainsCode(code))
                    return true;
            }
            else if (vl.Table.ContainsCodeInColumn(vl.KeyColumnId.AsSpan(), code))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildNodePath(XmlXPathNode node)
    {
        var segments = new List<string>(8);
        XmlXPathNode? cur = node;
        while (cur is { } currentNode && currentNode.Kind != XmlXPathNodeKind.Root)
        {
            if (currentNode.Kind == XmlXPathNodeKind.Attribute)
                segments.Add("@" + currentNode.Name);
            else if (currentNode.Kind == XmlXPathNodeKind.Element)
                segments.Add(currentNode.Name);
            cur = currentNode.Parent;
        }

        if (segments.Count == 0)
            return "/";

        segments.Reverse();
        return "/" + string.Join('/', segments);
    }

    private static XmlDocument ParseXmlDocument(ReadOnlySpan<byte> utf8Xml)
    {
        try
        {
            return XmlDocument.Parse(utf8Xml);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new CodeListsException("DTD declarations are prohibited in CVA-validated XML instances.", CodeListsFailureKind.DtdProhibited, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new CodeListsException("Malformed XML document for CVA validation.", CodeListsFailureKind.SyntaxError, ex);
        }
    }

    private static XmlDocument ParseXmlDocument(string xml)
    {
        try
        {
            return XmlDocument.Parse(xml);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new CodeListsException("DTD declarations are prohibited in CVA-validated XML instances.", CodeListsFailureKind.DtdProhibited, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new CodeListsException("Malformed XML document for CVA validation.", CodeListsFailureKind.SyntaxError, ex);
        }
    }
}
