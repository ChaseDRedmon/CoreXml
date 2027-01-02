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
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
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
        using var startTag = new Utf8XmlStartTag(maxBytes: (int)Math.Min(budget.Options.MaxDocumentBytes, int.MaxValue));
        var parser = new Parser(utf8Wsdl, readerOptions, documentUri, importDepth, isRoot, budget, builder, ns, startTag);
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
        private readonly Utf8XmlStartTag _startTag;
        private string _localTargetNs;

        internal Parser(
            ReadOnlySpan<byte> utf8Wsdl,
            Utf8XmlReaderOptions readerOptions,
            string? documentUri,
            int importDepth,
            bool isRoot,
            WsdlParsingSupport.LoadBudget budget,
            GraphBuilder builder,
            Utf8XmlNamespaceResolver ns,
            Utf8XmlStartTag startTag)
        {
            _reader = new Utf8XmlReader(utf8Wsdl, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            _hasCurrent = false;
            _documentUri = documentUri;
            _importDepth = importDepth;
            _isRoot = isRoot;
            _budget = budget;
            _builder = builder;
            _ns = ns;
            _startTag = startTag;
            _localTargetNs = string.Empty;
        }

        internal void ParseRoot()
        {
            while (MoveNext() && _reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (!_hasCurrent || _reader.TokenType != XmlTokenType.StartElement)
                throw new WsdlException("WSDL 2.0 document does not contain a root <description> element.", WsdlFailureKind.SyntaxError, _documentUri);

            if (!TryReadStartTag())
                throw new WsdlException("WSDL 2.0 document has an incomplete root <description> element.", WsdlFailureKind.SyntaxError, _documentUri);

            try
            {
                if (!_startTag.ElementLocalNameUtf8.SequenceEqual("description"u8) || !IsWsdl20())
                    throw new WsdlException("Root element must be <description> in namespace 'http://www.w3.org/ns/wsdl'.", WsdlFailureKind.InvalidDocument, _documentUri);

                _ = _startTag.TryGetAttributeString(default, "targetNamespace"u8, out string? targetNs);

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

                    if (!TryReadStartTag())
                        break;

                    try
                    {
                        if (!IsWsdl20())
                        {
                            WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                            continue;
                        }

                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("import"u8) || local.SequenceEqual("include"u8))
                        {
                            ParseImportOrInclude();
                        }
                        else if (local.SequenceEqual("types"u8))
                        {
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
                            WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                        }
                    }
                    finally
                    {
                        _ns.PopScope();
                    }
                }
            }
            finally
            {
                _ns.PopScope();
            }
        }

        private void ParseImportOrInclude()
        {
            _ = _startTag.TryGetAttributeString(default, "location"u8, out string? location);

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

                if (!TryReadStartTag(stageNamespaceDeclarations: true))
                    return;

                WsdlSchemaDocument? schemaDoc = null;
                try
                {
                    if (IsXmlSchema() && _startTag.ElementLocalNameUtf8.SequenceEqual("schema"u8))
                    {
                        schemaDoc = WsdlParsingSupport.CaptureSchemaSubtree(
                            _startTag,
                            ref _reader,
                            ref _hasCurrent,
                            _ns,
                            _documentUri,
                            _budget.Options);
                    }
                    else
                    {
                        WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    }
                }
                finally
                {
                    _ns.PopScope();
                }

                if (schemaDoc is not null)
                {
                    _budget.Schemas.Add(schemaDoc);
                    WsdlParsingSupport.CollectReferencedSchemas(schemaDoc, _importDepth + 1, _budget);
                }
            }
        }

        private void ParseInterface()
        {
            _ = _startTag.TryGetAttributeString(default, "name"u8, out string? name);
            _ = _startTag.TryGetAttributeString(default, "extends"u8, out string? extendsAttr);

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

                if (!TryReadStartTag())
                    break;

                try
                {
                    ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                    if (IsWsdl20() && local.SequenceEqual("fault"u8))
                    {
                        _ = _startTag.TryGetAttributeString(default, "name"u8, out string? fName);
                        _ = _startTag.TryGetAttributeString(default, "element"u8, out string? fElem);

                        faults.Add(new Wsdl20Fault(fName ?? string.Empty, fElem is not null ? WsdlParsingSupport.ParseQName(fElem, _ns, _localTargetNs) : default));
                        WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    }
                    else if (IsWsdl20() && local.SequenceEqual("operation"u8))
                    {
                        _budget.ChargeOperation(_documentUri);
                        operations.Add(ParseOperation());
                    }
                    else
                    {
                        WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            if (!string.IsNullOrEmpty(name))
                _builder.Interfaces.Add(new Wsdl20Interface(name, _localTargetNs, [.. extendsList], [.. faults], [.. operations]));
        }

        private Wsdl20Operation ParseOperation()
        {
            _ = _startTag.TryGetAttributeString(default, "name"u8, out string? opName);
            _ = _startTag.TryGetAttributeString(default, "pattern"u8, out string? pattern);
            _ = _startTag.TryGetAttributeString(default, "style"u8, out string? style);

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

                if (!TryReadStartTag())
                    break;

                try
                {
                    if (IsWsdl20())
                    {
                        _ = _startTag.TryGetAttributeString(default, "element"u8, out string? elem);
                        _ = _startTag.TryGetAttributeString(default, "ref"u8, out string? refAttr);
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;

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
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            return new Wsdl20Operation(opName ?? string.Empty, pattern, style, inputElem, outputElem, [.. inFaults], [.. outFaults]);
        }

        private void ParseBinding()
        {
            if (HasProhibitedEncodingStyle())
                throw new WsdlException("WSDL 2.0 binding uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);

            _ = _startTag.TryGetAttributeString(default, "name"u8, out string? bName);
            _ = _startTag.TryGetAttributeString(default, "interface"u8, out string? iface);
            _ = _startTag.TryGetAttributeString(default, "type"u8, out string? bType);
            WsdlQName ifaceQName = iface is not null ? WsdlParsingSupport.ParseQName(iface, _ns, _localTargetNs) : default;
            WsdlSoapVersion soapVersion = _startTag.TryGetAttributeValue(Wsdl20SoapNsUtf8, "version"u8, out ReadOnlySpan<byte> verUtf8) &&
                                          verUtf8.SequenceEqual("1.1"u8)
                ? WsdlSoapVersion.Soap11
                : WsdlSoapVersion.Soap12;
            _ = _startTag.TryGetAttributeString(Wsdl20SoapNsUtf8, "protocol"u8, out string? soapProtocol);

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

                if (!TryReadStartTag())
                    break;

                try
                {
                    if (IsWsdl20() && _startTag.ElementLocalNameUtf8.SequenceEqual("operation"u8))
                    {
                        if (HasProhibitedEncodingStyle())
                            throw new WsdlException("WSDL 2.0 binding operation uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);

                        _ = _startTag.TryGetAttributeString(default, "ref"u8, out string? opRef);
                        _ = _startTag.TryGetAttributeString(Wsdl20SoapNsUtf8, "action"u8, out string? soapAction);
                        _ = _startTag.TryGetAttributeString(Wsdl20SoapNsUtf8, "mep"u8, out string? soapMep);

                        ops.Add(new Wsdl20BindingOperation(
                            opRef is not null ? WsdlParsingSupport.ParseQName(opRef, _ns, _localTargetNs) : default,
                            soapAction,
                            soapMep));
                    }

                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            if (!string.IsNullOrEmpty(bName))
            {
                _builder.Bindings.Add(new Wsdl20Binding(
                    bName,
                    _localTargetNs,
                    ifaceQName,
                    bType,
                    soapVersion,
                    soapProtocol,
                    [.. ops]));
            }
        }

        private void ParseService()
        {
            _ = _startTag.TryGetAttributeString(default, "name"u8, out string? sName);
            _ = _startTag.TryGetAttributeString(default, "interface"u8, out string? iface);
            WsdlQName ifaceQName = iface is not null ? WsdlParsingSupport.ParseQName(iface, _ns, _localTargetNs) : default;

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

                if (!TryReadStartTag())
                    break;

                try
                {
                    if (IsWsdl20() && _startTag.ElementLocalNameUtf8.SequenceEqual("endpoint"u8))
                    {
                        _ = _startTag.TryGetAttributeString(default, "name"u8, out string? eName);
                        _ = _startTag.TryGetAttributeString(default, "binding"u8, out string? eBind);
                        _ = _startTag.TryGetAttributeString(default, "address"u8, out string? eAddr);

                        endpoints.Add(new Wsdl20Endpoint(
                            eName ?? string.Empty,
                            eBind is not null ? WsdlParsingSupport.ParseQName(eBind, _ns, _localTargetNs) : default,
                            eAddr));
                    }

                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            if (!string.IsNullOrEmpty(sName))
            {
                _builder.Services.Add(new Wsdl20Service(
                    sName,
                    _localTargetNs,
                    ifaceQName,
                    [.. endpoints]));
            }
        }

        private readonly bool HasProhibitedEncodingStyle()
        {
            if (_budget.Options.AllowRpcEncoded)
                return false;

            for (int i = 0; i < _startTag.AttributeCount; i++)
            {
                if (!_startTag.GetAttributeIsNamespaceDeclaration(i) &&
                    _startTag.GetAttributeLocalNameUtf8(i).SequenceEqual("encodingStyle"u8))
                {
                    return true;
                }
            }

            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryReadStartTag(bool stageNamespaceDeclarations = false) =>
            WsdlParsingSupport.TryReadStartTag(_startTag, ref _reader, ref _hasCurrent, _ns, _documentUri, stageNamespaceDeclarations);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWsdl20() =>
            _startTag.ElementNamespaceUriUtf8.SequenceEqual(Wsdl20NsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsXmlSchema() =>
            _startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext() => WsdlParsingSupport.ReadNext(ref _reader, ref _hasCurrent, _documentUri);
    }
}
