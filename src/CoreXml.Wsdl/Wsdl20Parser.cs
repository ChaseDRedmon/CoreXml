using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Catalogs;
using CoreXml.Schema;

namespace CoreXml.Wsdl;

internal static class Wsdl20Parser
{
    private static ReadOnlySpan<byte> Wsdl20NsUtf8 => "http://www.w3.org/ns/wsdl"u8;
    private static ReadOnlySpan<byte> Wsdl20SoapNsUtf8 => "http://www.w3.org/ns/wsdl/soap"u8;

    private sealed class GraphBuilder
    {
        internal string TargetNamespace { get; set; } = string.Empty;
        internal List<Wsdl20Interface> Interfaces { get; } = [];
        internal List<Wsdl20Binding> Bindings { get; } = [];
        internal List<Wsdl20Service> Services { get; } = [];
    }

    internal static Wsdl20Document ParseFromCatalog(string wsdlUri, CatalogRestrictedResolver resolver, WsdlParseOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(wsdlUri);
        ArgumentNullException.ThrowIfNull(resolver);
        WsdlParseOptions opts = (options ?? new WsdlParseOptions()).ValidateAndClone();
        opts.Resolver = resolver;

        ReadOnlyMemory<byte> bytes;
        try
        {
            CatalogResolutionStatus status = resolver.ResolveUriOrSystemBytes(wsdlUri, out ReadOnlyMemory<byte> mapped, out _);
            if (status == CatalogResolutionStatus.Resolved)
                bytes = mapped;
            else if (status == CatalogResolutionStatus.MappedNotFound)
                throw new WsdlException("Catalog-mapped WSDL 2.0 document was not found.", WsdlFailureKind.ExternalResolutionFailed, wsdlUri);
            else
                bytes = resolver.ResolveResource(wsdlUri);
        }
        catch (XmlCatalogException ex)
        {
            throw new WsdlException("Offline catalog failed to load WSDL 2.0 document.", WsdlFailureKind.ExternalResolutionFailed, wsdlUri, ex);
        }

        return Parse(bytes.Span, opts, wsdlUri);
    }

    internal static Wsdl20Document Parse(string wsdlXml, WsdlParseOptions? options, string? documentUri)
    {
        ArgumentNullException.ThrowIfNull(wsdlXml);
        WsdlParseOptions opts = (options ?? new WsdlParseOptions()).ValidateAndClone();
        if (wsdlXml.Length > opts.MaxDocumentBytes)
            throw new WsdlException("WSDL 2.0 document exceeds MaxDocumentBytes.", WsdlFailureKind.LimitExceeded, documentUri);

        byte[] rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(wsdlXml.Length));
        try
        {
            if (Utf8.FromUtf16(wsdlXml.AsSpan(), rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new WsdlException("Malformed WSDL 2.0 XML document: Invalid UTF-16 surrogate in XML input.", WsdlFailureKind.SyntaxError, documentUri);
            return Parse(rented.AsSpan(0, written), opts, documentUri);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    internal static Wsdl20Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options, string? documentUri)
    {
        WsdlParseOptions opts = (options ?? new WsdlParseOptions()).ValidateAndClone();
        var budget = new WsdlParsingSupport.LoadBudget(opts);
        var builder = new GraphBuilder();

        if (!string.IsNullOrEmpty(documentUri))
            budget.ActiveUris.Add(documentUri);

        try
        {
            ParseDocument(utf8Wsdl, documentUri, importDepth: 0, isRoot: true, budget, builder);
        }
        catch (WsdlException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsdlException("DTD declarations are prohibited in WSDL documents.", WsdlFailureKind.DtdProhibited, documentUri, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new WsdlException("WSDL 2.0 document exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, documentUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Malformed WSDL 2.0 XML document.", WsdlFailureKind.SyntaxError, documentUri, ex);
        }
        finally
        {
            if (!string.IsNullOrEmpty(documentUri))
                budget.ActiveUris.Remove(documentUri);
        }

        XmlCompiledSchema? compiledSchema = WsdlParsingSupport.CompileSchemas(budget.Schemas, opts, documentUri);

        return new Wsdl20Document(
            builder.TargetNamespace,
            documentUri,
            [.. budget.Schemas],
            compiledSchema,
            [.. builder.Interfaces],
            [.. builder.Bindings],
            [.. builder.Services]);
    }

    private static void ParseDocument(
        ReadOnlySpan<byte> utf8Wsdl,
        string? documentUri,
        int importDepth,
        bool isRoot,
        WsdlParsingSupport.LoadBudget budget,
        GraphBuilder builder)
    {
        if (utf8Wsdl.IsEmpty)
            throw new WsdlException("WSDL 2.0 document is empty.", WsdlFailureKind.SyntaxError, documentUri);

        budget.ChargeDocument(utf8Wsdl.Length, documentUri);

        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = budget.Options.MaxDepth,
            MaxAttributes = 64,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };

        using var ns = new Utf8XmlNamespaceResolver();
        var parser = new Parser(utf8Wsdl, readerOptions, documentUri, importDepth, isRoot, budget, builder, ns);
        parser.ParseRoot();
    }

    private ref struct Parser
    {
        private Utf8XmlReader _reader;
        private bool _hasCurrent;
        private readonly string? _documentUri;
        private readonly int _importDepth;
        private readonly bool _isRoot;
        private readonly WsdlParsingSupport.LoadBudget _budget;
        private readonly GraphBuilder _builder;
        private readonly Utf8XmlNamespaceResolver _ns;
        private string _localTargetNs;

        internal Parser(
            ReadOnlySpan<byte> utf8Wsdl,
            Utf8XmlReaderOptions readerOptions,
            string? documentUri,
            int importDepth,
            bool isRoot,
            WsdlParsingSupport.LoadBudget budget,
            GraphBuilder builder,
            Utf8XmlNamespaceResolver ns)
        {
            _reader = new Utf8XmlReader(utf8Wsdl, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            _hasCurrent = false;
            _documentUri = documentUri;
            _importDepth = importDepth;
            _isRoot = isRoot;
            _budget = budget;
            _builder = builder;
            _ns = ns;
            _localTargetNs = string.Empty;
        }

        internal void ParseRoot()
        {
            while (MoveNext() && _reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (!_hasCurrent || _reader.TokenType != XmlTokenType.StartElement)
                throw new WsdlException("WSDL 2.0 document does not contain a root <description> element.", WsdlFailureKind.SyntaxError, _documentUri);

            ReadOnlySpan<byte> rootPrefix = _reader.PrefixSpan;
            ReadOnlySpan<byte> rootLocal = _reader.LocalNameSpan;

            _ns.PushScope();
            string? targetNs = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("targetNamespace"u8))
                    targetNs = _reader.GetString();
            }

            if (!rootLocal.SequenceEqual("description"u8) || !IsWsdl20(rootPrefix))
                throw new WsdlException("Root element must be <description> in namespace 'http://www.w3.org/ns/wsdl'.", WsdlFailureKind.InvalidDocument, _documentUri);

            _localTargetNs = targetNs ?? string.Empty;
            if (_isRoot)
                _builder.TargetNamespace = _localTargetNs;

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

                if (!IsWsdl20(prefix))
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("import"u8) || local.SequenceEqual("include"u8))
                {
                    ParseImportOrInclude();
                }
                else if (local.SequenceEqual("types"u8))
                {
                    AdvancePastAttributes();
                    ParseTypes();
                }
                else if (local.SequenceEqual("interface"u8))
                {
                    ParseInterface();
                }
                else if (local.SequenceEqual("binding"u8))
                {
                    ParseBinding();
                }
                else if (local.SequenceEqual("service"u8))
                {
                    ParseService();
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            _ns.PopScope();
        }

        private void ParseImportOrInclude()
        {
            string? location = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("location"u8))
                    location = _reader.GetString();
            }

            WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);

            if (string.IsNullOrWhiteSpace(location))
                return;

            if (_importDepth >= _budget.Options.MaxImportDepth)
                throw new WsdlException("WSDL 2.0 import depth exceeded MaxImportDepth.", WsdlFailureKind.LimitExceeded, location);

            string resolvedKey = WsdlParsingSupport.ResolveRelativeVirtualUri(_documentUri, location);
            if (_budget.ActiveUris.Contains(resolvedKey))
                throw new WsdlException("Cyclic WSDL 2.0 import/include detected.", WsdlFailureKind.CyclicImport, location);

            if (_budget.LoadedUris.Contains(resolvedKey))
                return;

            ReadOnlyMemory<byte> imported = WsdlParsingSupport.ResolveOfflineDocument(location, _documentUri, _budget);
            _budget.ActiveUris.Add(resolvedKey);
            try
            {
                ParseDocument(imported.Span, resolvedKey, _importDepth + 1, isRoot: false, _budget, _builder);
                _budget.LoadedUris.Add(resolvedKey);
            }
            finally
            {
                _budget.ActiveUris.Remove(resolvedKey);
            }
        }

        private void ParseTypes()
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

                if (IsXmlSchema(_reader.PrefixSpan) && _reader.LocalNameSpan.SequenceEqual("schema"u8))
                {
                    WsdlSchemaDocument schemaDoc = WsdlParsingSupport.CaptureSchemaSubtree(
                        ref _reader,
                        ref _hasCurrent,
                        _ns,
                        _documentUri,
                        _budget.Options);
                    _budget.Schemas.Add(schemaDoc);
                    WsdlParsingSupport.CollectReferencedSchemas(schemaDoc, _importDepth + 1, _budget);
                }
                else
                {
                    _ns.PushScope();
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    _ns.PopScope();
                }
            }
        }

        private void ParseInterface()
        {
            string? name = null;
            string? extendsAttr = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    name = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("extends"u8))
                    extendsAttr = _reader.GetString();
            }

            var extendsList = new List<WsdlQName>();
            if (!string.IsNullOrWhiteSpace(extendsAttr))
            {
                foreach (string token in extendsAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    extendsList.Add(WsdlParsingSupport.ParseQName(token, _ns, _localTargetNs));
            }

            var faults = new List<Wsdl20Fault>();
            var operations = new List<Wsdl20Operation>();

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

                if (IsWsdl20(prefix) && local.SequenceEqual("fault"u8))
                {
                    string? fName = null;
                    string? fElem = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                            fName = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("element"u8))
                            fElem = _reader.GetString();
                    }

                    faults.Add(new Wsdl20Fault(fName ?? string.Empty, fElem is not null ? WsdlParsingSupport.ParseQName(fElem, _ns, _localTargetNs) : default));
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else if (IsWsdl20(prefix) && local.SequenceEqual("operation"u8))
                {
                    _budget.ChargeOperation(_documentUri);
                    operations.Add(ParseOperation());
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(name))
                _builder.Interfaces.Add(new Wsdl20Interface(name, _localTargetNs, [.. extendsList], [.. faults], [.. operations]));
        }

        private Wsdl20Operation ParseOperation()
        {
            string? opName = null;
            string? pattern = null;
            string? style = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    opName = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("pattern"u8))
                    pattern = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("style"u8))
                    style = _reader.GetString();
            }

            if (style is not null &&
                style.Contains(WsdlNamespaces.Wsdl20RpcStyle, StringComparison.OrdinalIgnoreCase) &&
                !_budget.Options.AllowRpcLiteral && !_budget.Options.AllowRpcEncoded)
            {
                throw new WsdlException("WSDL 2.0 operation uses unsupported RPC style.", WsdlFailureKind.UnsupportedBindingStyle, _documentUri);
            }

            WsdlQName inputElem = default;
            WsdlQName outputElem = default;
            var inFaults = new List<WsdlQName>();
            var outFaults = new List<WsdlQName>();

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

                string? elem = null;
                string? refAttr = null;
                while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                    ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                        WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                    else if (ap.IsEmpty && al.SequenceEqual("element"u8))
                        elem = _reader.GetString();
                    else if (ap.IsEmpty && al.SequenceEqual("ref"u8))
                        refAttr = _reader.GetString();
                }

                if (IsWsdl20(prefix))
                {
                    if (local.SequenceEqual("input"u8) && elem is not null)
                        inputElem = WsdlParsingSupport.ParseQName(elem, _ns, _localTargetNs);
                    else if (local.SequenceEqual("output"u8) && elem is not null)
                        outputElem = WsdlParsingSupport.ParseQName(elem, _ns, _localTargetNs);
                    else if (local.SequenceEqual("infault"u8) && refAttr is not null)
                        inFaults.Add(WsdlParsingSupport.ParseQName(refAttr, _ns, _localTargetNs));
                    else if (local.SequenceEqual("outfault"u8) && refAttr is not null)
                        outFaults.Add(WsdlParsingSupport.ParseQName(refAttr, _ns, _localTargetNs));
                }

                WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                _ns.PopScope();
            }

            return new Wsdl20Operation(opName ?? string.Empty, pattern, style, inputElem, outputElem, [.. inFaults], [.. outFaults]);
        }

        private void ParseBinding()
        {
            string? bName = null;
            string? iface = null;
            string? bType = null;
            WsdlSoapVersion soapVersion = WsdlSoapVersion.Soap12;
            string? soapProtocol = null;

            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    bName = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("interface"u8))
                    iface = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("type"u8))
                    bType = _reader.GetString();
                else if (IsWsdl20Soap(ap) && al.SequenceEqual("version"u8))
                    soapVersion = string.Equals(_reader.GetString(), "1.1", StringComparison.Ordinal) ? WsdlSoapVersion.Soap11 : WsdlSoapVersion.Soap12;
                else if (IsWsdl20Soap(ap) && al.SequenceEqual("protocol"u8))
                    soapProtocol = _reader.GetString();
                else if (al.SequenceEqual("encodingStyle"u8) && !_budget.Options.AllowRpcEncoded)
                    throw new WsdlException("WSDL 2.0 binding uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
            }

            var ops = new List<Wsdl20BindingOperation>();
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

                if (IsWsdl20(prefix) && local.SequenceEqual("operation"u8))
                {
                    string? opRef = null;
                    string? soapAction = null;
                    string? soapMep = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("ref"u8))
                            opRef = _reader.GetString();
                        else if (IsWsdl20Soap(ap) && al.SequenceEqual("action"u8))
                            soapAction = _reader.GetString();
                        else if (IsWsdl20Soap(ap) && al.SequenceEqual("mep"u8))
                            soapMep = _reader.GetString();
                        else if (al.SequenceEqual("encodingStyle"u8) && !_budget.Options.AllowRpcEncoded)
                            throw new WsdlException("WSDL 2.0 binding operation uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                    }

                    ops.Add(new Wsdl20BindingOperation(
                        opRef is not null ? WsdlParsingSupport.ParseQName(opRef, _ns, _localTargetNs) : default,
                        soapAction,
                        soapMep));
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(bName))
            {
                _builder.Bindings.Add(new Wsdl20Binding(
                    bName,
                    _localTargetNs,
                    iface is not null ? WsdlParsingSupport.ParseQName(iface, _ns, _localTargetNs) : default,
                    bType,
                    soapVersion,
                    soapProtocol,
                    [.. ops]));
            }
        }

        private void ParseService()
        {
            string? sName = null;
            string? iface = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    sName = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("interface"u8))
                    iface = _reader.GetString();
            }

            var endpoints = new List<Wsdl20Endpoint>();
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

                if (IsWsdl20(prefix) && local.SequenceEqual("endpoint"u8))
                {
                    string? eName = null;
                    string? eBind = null;
                    string? eAddr = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                            eName = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("binding"u8))
                            eBind = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("address"u8))
                            eAddr = _reader.GetString();
                    }

                    endpoints.Add(new Wsdl20Endpoint(
                        eName ?? string.Empty,
                        eBind is not null ? WsdlParsingSupport.ParseQName(eBind, _ns, _localTargetNs) : default,
                        eAddr));
                }
                else
                {
                    AdvancePastAttributes();
                }

                WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(sName))
            {
                _builder.Services.Add(new Wsdl20Service(
                    sName,
                    _localTargetNs,
                    iface is not null ? WsdlParsingSupport.ParseQName(iface, _ns, _localTargetNs) : default,
                    [.. endpoints]));
            }
        }

        private void AdvancePastAttributes()
        {
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWsdl20(scoped ReadOnlySpan<byte> prefix) =>
            _ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && uri.SequenceEqual(Wsdl20NsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWsdl20Soap(scoped ReadOnlySpan<byte> prefix) =>
            _ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && uri.SequenceEqual(Wsdl20SoapNsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsXmlSchema(scoped ReadOnlySpan<byte> prefix) =>
            _ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && uri.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext() => WsdlParsingSupport.ReadNext(ref _reader, ref _hasCurrent, _documentUri);
    }
}
