using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Catalogs;
using CoreXml.Schema;

namespace CoreXml.Wsdl;

internal static class Wsdl11Parser
{
    private static ReadOnlySpan<byte> Wsdl11NsUtf8 => "http://schemas.xmlsoap.org/wsdl/"u8;
    private static ReadOnlySpan<byte> Soap11NsUtf8 => "http://schemas.xmlsoap.org/wsdl/soap/"u8;
    private static ReadOnlySpan<byte> Soap12NsUtf8 => "http://schemas.xmlsoap.org/wsdl/soap12/"u8;

    private sealed class GraphBuilder
    {
        internal string? Name { get; set; }
        internal string TargetNamespace { get; set; } = string.Empty;
        internal List<Wsdl11Import> Imports { get; } = [];
        internal List<Wsdl11Message> Messages { get; } = [];
        internal List<Wsdl11PortType> PortTypes { get; } = [];
        internal List<Wsdl11Binding> Bindings { get; } = [];
        internal List<Wsdl11Service> Services { get; } = [];
    }

    internal static Wsdl11Document ParseFromCatalog(string wsdlUri, CatalogRestrictedResolver resolver, WsdlParseOptions? options)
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
                throw new WsdlException("Catalog-mapped WSDL document was not found.", WsdlFailureKind.ExternalResolutionFailed, wsdlUri);
            else
                bytes = resolver.ResolveResource(wsdlUri);
        }
        catch (XmlCatalogException ex)
        {
            throw new WsdlException("Offline catalog failed to load WSDL document.", WsdlFailureKind.ExternalResolutionFailed, wsdlUri, ex);
        }

        return Parse(bytes.Span, opts, wsdlUri);
    }

    internal static Wsdl11Document Parse(string wsdlXml, WsdlParseOptions? options, string? documentUri)
    {
        ArgumentNullException.ThrowIfNull(wsdlXml);
        WsdlParseOptions opts = (options ?? new WsdlParseOptions()).ValidateAndClone();
        if (wsdlXml.Length > opts.MaxDocumentBytes)
            throw new WsdlException("WSDL document exceeds MaxDocumentBytes.", WsdlFailureKind.LimitExceeded, documentUri);

        byte[] rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(wsdlXml.Length));
        try
        {
            if (Utf8.FromUtf16(wsdlXml.AsSpan(), rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new WsdlException("Malformed WSDL XML document: Invalid UTF-16 surrogate in XML input.", WsdlFailureKind.SyntaxError, documentUri);
            return Parse(rented.AsSpan(0, written), opts, documentUri);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    internal static Wsdl11Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options, string? documentUri)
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
            throw new WsdlException("WSDL 1.1 document exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, documentUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Malformed WSDL 1.1 XML document.", WsdlFailureKind.SyntaxError, documentUri, ex);
        }
        finally
        {
            if (!string.IsNullOrEmpty(documentUri))
                budget.ActiveUris.Remove(documentUri);
        }

        XmlCompiledSchema? compiledSchema = WsdlParsingSupport.CompileSchemas(budget.Schemas, opts, documentUri);

        return new Wsdl11Document(
            builder.Name,
            builder.TargetNamespace,
            documentUri,
            [.. builder.Imports],
            [.. budget.Schemas],
            compiledSchema,
            [.. builder.Messages],
            [.. builder.PortTypes],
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
            throw new WsdlException("WSDL 1.1 document is empty.", WsdlFailureKind.SyntaxError, documentUri);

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
                throw new WsdlException("WSDL 1.1 document does not contain a root <definitions> element.", WsdlFailureKind.SyntaxError, _documentUri);

            ReadOnlySpan<byte> rootPrefix = _reader.PrefixSpan;
            ReadOnlySpan<byte> rootLocal = _reader.LocalNameSpan;

            _ns.PushScope();
            string? name = null;
            string? targetNs = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    name = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("targetNamespace"u8))
                    targetNs = _reader.GetString();
            }

            if (!rootLocal.SequenceEqual("definitions"u8) || !IsWsdl11(rootPrefix))
                throw new WsdlException("Root element must be <definitions> in namespace 'http://schemas.xmlsoap.org/wsdl/'.", WsdlFailureKind.InvalidDocument, _documentUri);

            _localTargetNs = targetNs ?? string.Empty;
            if (_isRoot)
            {
                _builder.Name = name;
                _builder.TargetNamespace = _localTargetNs;
            }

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

                if (!IsWsdl11(prefix))
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("import"u8))
                {
                    ParseImport();
                }
                else if (local.SequenceEqual("types"u8))
                {
                    AdvancePastAttributes();
                    ParseTypes();
                }
                else if (local.SequenceEqual("message"u8))
                {
                    ParseMessage();
                }
                else if (local.SequenceEqual("portType"u8))
                {
                    ParsePortType();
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

        private void ParseImport()
        {
            string? importNs = null;
            string? location = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("namespace"u8))
                    importNs = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("location"u8))
                    location = _reader.GetString();
            }

            WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);

            if (string.IsNullOrWhiteSpace(location))
                throw new WsdlException("WSDL 1.1 <import> is missing required 'location' attribute.", WsdlFailureKind.InvalidDocument, _documentUri);

            _builder.Imports.Add(new Wsdl11Import(importNs, location));

            if (_importDepth >= _budget.Options.MaxImportDepth)
                throw new WsdlException("WSDL 1.1 import depth exceeded MaxImportDepth.", WsdlFailureKind.LimitExceeded, location);

            string resolvedKey = WsdlParsingSupport.ResolveRelativeVirtualUri(_documentUri, location);
            if (_budget.ActiveUris.Contains(resolvedKey))
                throw new WsdlException("Cyclic WSDL 1.1 import detected.", WsdlFailureKind.CyclicImport, location);

            if (_budget.LoadedUris.Contains(resolvedKey))
                return;

            ReadOnlyMemory<byte> importedBytes = WsdlParsingSupport.ResolveOfflineDocument(location, _documentUri, _budget);
            _budget.ActiveUris.Add(resolvedKey);
            try
            {
                ParseDocument(importedBytes.Span, resolvedKey, _importDepth + 1, isRoot: false, _budget, _builder);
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

        private void ParseMessage()
        {
            string? msgName = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    msgName = _reader.GetString();
            }

            var parts = new List<Wsdl11MessagePart>();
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
                if (IsWsdl11(prefix) && local.SequenceEqual("part"u8))
                {
                    string? pName = null;
                    string? pElem = null;
                    string? pType = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                            pName = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("element"u8))
                            pElem = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("type"u8))
                            pType = _reader.GetString();
                    }

                    parts.Add(new Wsdl11MessagePart(
                        pName ?? string.Empty,
                        pElem is not null ? WsdlParsingSupport.ParseQName(pElem, _ns, _localTargetNs) : default,
                        pType is not null ? WsdlParsingSupport.ParseQName(pType, _ns, _localTargetNs) : default));
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(msgName))
                _builder.Messages.Add(new Wsdl11Message(msgName, _localTargetNs, [.. parts]));
        }

        private void ParsePortType()
        {
            string? ptName = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    ptName = _reader.GetString();
            }

            var ops = new List<Wsdl11Operation>();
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
                if (IsWsdl11(prefix) && local.SequenceEqual("operation"u8))
                {
                    _budget.ChargeOperation(_documentUri);
                    ops.Add(ParsePortTypeOperation());
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(ptName))
                _builder.PortTypes.Add(new Wsdl11PortType(ptName, _localTargetNs, [.. ops]));
        }

        private Wsdl11Operation ParsePortTypeOperation()
        {
            string? opName = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    opName = _reader.GetString();
            }

            WsdlQName inputMsg = default;
            WsdlQName outputMsg = default;
            var faults = new List<Wsdl11FaultRef>();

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

                string? refName = null;
                string? msgAttr = null;
                while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                    ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                        WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                    else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                        refName = _reader.GetString();
                    else if (ap.IsEmpty && al.SequenceEqual("message"u8))
                        msgAttr = _reader.GetString();
                }

                if (IsWsdl11(prefix) && msgAttr is not null)
                {
                    WsdlQName qname = WsdlParsingSupport.ParseQName(msgAttr, _ns, _localTargetNs);
                    if (local.SequenceEqual("input"u8))
                        inputMsg = qname;
                    else if (local.SequenceEqual("output"u8))
                        outputMsg = qname;
                    else if (local.SequenceEqual("fault"u8))
                        faults.Add(new Wsdl11FaultRef(refName ?? qname.LocalName, qname));
                }

                WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                _ns.PopScope();
            }

            return new Wsdl11Operation(opName ?? string.Empty, inputMsg, outputMsg, [.. faults]);
        }

        private void ParseBinding()
        {
            string? bName = null;
            string? bType = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    bName = _reader.GetString();
                else if (ap.IsEmpty && al.SequenceEqual("type"u8))
                    bType = _reader.GetString();
            }

            WsdlQName portTypeQName = bType is not null ? WsdlParsingSupport.ParseQName(bType, _ns, _localTargetNs) : default;
            WsdlSoapVersion soapVersion = WsdlSoapVersion.Soap11;
            WsdlBindingStyle bindingStyle = WsdlBindingStyle.Document;
            bool seenSoapBinding = false;
            bool sawRpcBindingStyle = false;
            string? transport = null;
            var operations = new List<Wsdl11BindingOperation>();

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

                if (IsSoapBinding(prefix, out WsdlSoapVersion detectedVer) && local.SequenceEqual("binding"u8))
                {
                    if (seenSoapBinding)
                        throw new WsdlException("WSDL 1.1 binding contains duplicate <soap:binding> elements.", WsdlFailureKind.InvalidDocument, _documentUri);

                    seenSoapBinding = true;
                    soapVersion = detectedVer;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("style"u8))
                        {
                            bindingStyle = ParseStyle(_reader.GetString());
                            if (bindingStyle == WsdlBindingStyle.Rpc)
                                sawRpcBindingStyle = true;
                        }
                        else if (ap.IsEmpty && al.SequenceEqual("transport"u8))
                            transport = _reader.GetString();
                    }

                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else if (IsWsdl11(prefix) && local.SequenceEqual("operation"u8))
                {
                    operations.Add(ParseBindingOperation(bindingStyle));
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            // Enforce RPC style after operation bodies so RPC/Encoded reports RpcEncodedProhibited while
            // duplicate <soap:binding> elements still cannot override an earlier style="rpc".
            if (sawRpcBindingStyle && !_budget.Options.AllowRpcLiteral && !_budget.Options.AllowRpcEncoded)
            {
                throw new WsdlException(
                    "WSDL 1.1 binding uses unsupported RPC style (only Document/Literal is enabled by default).",
                    WsdlFailureKind.UnsupportedBindingStyle,
                    _documentUri);
            }

            if (!string.IsNullOrEmpty(bName))
            {
                _builder.Bindings.Add(new Wsdl11Binding(
                    bName,
                    _localTargetNs,
                    portTypeQName,
                    soapVersion,
                    bindingStyle,
                    transport,
                    [.. operations]));
            }
        }

        private Wsdl11BindingOperation ParseBindingOperation(WsdlBindingStyle defaultStyle)
        {
            string? opName = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    opName = _reader.GetString();
            }

            string? soapAction = null;
            bool seenSoapOperation = false;
            WsdlBindingStyle opStyle = defaultStyle;
            WsdlBodyUse inputUse = WsdlBodyUse.Literal;
            WsdlBodyUse outputUse = WsdlBodyUse.Literal;
            string? inputEnc = null;
            string? outputEnc = null;
            var faultNames = new List<string>();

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

                if (IsSoapBinding(prefix, out _) && local.SequenceEqual("operation"u8))
                {
                    if (seenSoapOperation)
                        throw new WsdlException("WSDL 1.1 operation contains duplicate <soap:operation> elements.", WsdlFailureKind.InvalidDocument, _documentUri);

                    seenSoapOperation = true;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("soapAction"u8))
                            soapAction = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("style"u8))
                            opStyle = ParseStyle(_reader.GetString());
                    }

                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else if (IsWsdl11(prefix) && (local.SequenceEqual("input"u8) || local.SequenceEqual("output"u8)))
                {
                    bool isInput = local.SequenceEqual("input"u8);
                    AdvancePastAttributes();
                    ParseBodyUse(ref inputUse, ref outputUse, ref inputEnc, ref outputEnc, isInput, opStyle, opName);
                }
                else if (IsWsdl11(prefix) && local.SequenceEqual("fault"u8))
                {
                    string? fName = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                            fName = _reader.GetString();
                    }

                    if (!string.IsNullOrEmpty(fName))
                        faultNames.Add(fName);

                    ParseFaultUse(opName);
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if ((inputUse == WsdlBodyUse.Encoded || outputUse == WsdlBodyUse.Encoded ||
                 !string.IsNullOrEmpty(inputEnc) || !string.IsNullOrEmpty(outputEnc)) &&
                !_budget.Options.AllowRpcEncoded)
            {
                throw new WsdlException(
                    "WSDL 1.1 operation uses prohibited RPC/Encoded SOAP encoding.",
                    WsdlFailureKind.RpcEncodedProhibited,
                    _documentUri);
            }

            if (opStyle == WsdlBindingStyle.Rpc && !_budget.Options.AllowRpcLiteral && !_budget.Options.AllowRpcEncoded)
            {
                throw new WsdlException(
                    "WSDL 1.1 operation uses unsupported RPC binding style.",
                    WsdlFailureKind.UnsupportedBindingStyle,
                    _documentUri);
            }

            return new Wsdl11BindingOperation(
                opName ?? string.Empty,
                soapAction,
                opStyle,
                inputUse,
                outputUse,
                inputEnc,
                outputEnc,
                [.. faultNames]);
        }

        private void ParseBodyUse(
            ref WsdlBodyUse inputUse,
            ref WsdlBodyUse outputUse,
            ref string? inputEnc,
            ref string? outputEnc,
            bool isInput,
            WsdlBindingStyle opStyle,
            string? opName)
        {
            bool seenBody = false;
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

                if (IsSoapBinding(prefix, out _) && local.SequenceEqual("body"u8))
                {
                    if (seenBody)
                        throw new WsdlException("WSDL 1.1 operation contains duplicate <soap:body> elements.", WsdlFailureKind.InvalidDocument, _documentUri);

                    seenBody = true;
                    WsdlBodyUse use = WsdlBodyUse.Literal;
                    string? encStyle = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("use"u8))
                            use = ParseUse(_reader.GetString());
                        else if (ap.IsEmpty && al.SequenceEqual("encodingStyle"u8))
                            encStyle = _reader.GetString();
                    }

                    if ((use == WsdlBodyUse.Encoded || !string.IsNullOrEmpty(encStyle)) && !_budget.Options.AllowRpcEncoded)
                    {
                        throw new WsdlException(
                            "WSDL 1.1 operation uses prohibited SOAP encoding.",
                            WsdlFailureKind.RpcEncodedProhibited,
                            _documentUri);
                    }

                    if (isInput)
                    {
                        inputUse = use;
                        inputEnc = encStyle;
                    }
                    else
                    {
                        outputUse = use;
                        outputEnc = encStyle;
                    }

                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }
                else if (IsSoapBinding(prefix, out _) && local.SequenceEqual("header"u8))
                {
                    ParseHeaderUse(opName);
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }
        }

        private void ParseHeaderUse(string? opName)
        {
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("use"u8) && ParseUse(_reader.GetString()) == WsdlBodyUse.Encoded && !_budget.Options.AllowRpcEncoded)
                    throw new WsdlException("WSDL 1.1 SOAP header uses prohibited use=\"encoded\".", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("encodingStyle"u8) && !string.IsNullOrEmpty(_reader.GetString()) && !_budget.Options.AllowRpcEncoded)
                    throw new WsdlException("WSDL 1.1 SOAP header uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
            }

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

                if (IsSoapBinding(prefix, out _) && local.SequenceEqual("headerfault"u8))
                {
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("use"u8) && ParseUse(_reader.GetString()) == WsdlBodyUse.Encoded && !_budget.Options.AllowRpcEncoded)
                            throw new WsdlException("WSDL 1.1 SOAP headerfault uses prohibited use=\"encoded\".", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("encodingStyle"u8) && !string.IsNullOrEmpty(_reader.GetString()) && !_budget.Options.AllowRpcEncoded)
                            throw new WsdlException("WSDL 1.1 SOAP headerfault uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                    }
                }
                else
                {
                    AdvancePastAttributes();
                }

                WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                _ns.PopScope();
            }
        }

        private void ParseFaultUse(string? opName)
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

                if (IsSoapBinding(prefix, out _) && local.SequenceEqual("fault"u8))
                {
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("use"u8) && ParseUse(_reader.GetString()) == WsdlBodyUse.Encoded && !_budget.Options.AllowRpcEncoded)
                            throw new WsdlException("WSDL 1.1 fault uses prohibited use=\"encoded\".", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("encodingStyle"u8) && !string.IsNullOrEmpty(_reader.GetString()) && !_budget.Options.AllowRpcEncoded)
                            throw new WsdlException("WSDL 1.1 fault uses prohibited encodingStyle.", WsdlFailureKind.RpcEncodedProhibited, _documentUri);
                    }
                }
                else
                {
                    AdvancePastAttributes();
                }

                WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                _ns.PopScope();
            }
        }

        private void ParseService()
        {
            string? sName = null;
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                    sName = _reader.GetString();
            }

            var ports = new List<Wsdl11Port>();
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

                if (IsWsdl11(prefix) && local.SequenceEqual("port"u8))
                {
                    string? pName = null;
                    string? pBind = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                        else if (ap.IsEmpty && al.SequenceEqual("name"u8))
                            pName = _reader.GetString();
                        else if (ap.IsEmpty && al.SequenceEqual("binding"u8))
                            pBind = _reader.GetString();
                    }

                    WsdlQName bindingQName = pBind is not null ? WsdlParsingSupport.ParseQName(pBind, _ns, _localTargetNs) : default;
                    WsdlSoapVersion ver = WsdlSoapVersion.Soap11;
                    string? address = null;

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

                        ReadOnlySpan<byte> cp = _reader.PrefixSpan;
                        ReadOnlySpan<byte> cl = _reader.LocalNameSpan;
                        _ns.PushScope();
                        if (IsSoapBinding(cp, out WsdlSoapVersion dv) && cl.SequenceEqual("address"u8))
                        {
                            ver = dv;
                            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                            {
                                ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                                ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                                    WsdlParsingSupport.DeclareNamespace(_ns, d, ref _reader, _documentUri);
                                else if (ap.IsEmpty && al.SequenceEqual("location"u8))
                                    address = _reader.GetString();
                            }
                        }
                        else
                        {
                            AdvancePastAttributes();
                        }

                        WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                        _ns.PopScope();
                    }

                    ports.Add(new Wsdl11Port(pName ?? string.Empty, bindingQName, ver, address));
                }
                else
                {
                    AdvancePastAttributes();
                    WsdlParsingSupport.SkipBody(ref _reader, ref _hasCurrent, _documentUri);
                }

                _ns.PopScope();
            }

            if (!string.IsNullOrEmpty(sName))
                _builder.Services.Add(new Wsdl11Service(sName, _localTargetNs, [.. ports]));
        }

        private static WsdlBindingStyle ParseStyle(string style)
        {
            if (string.Equals(style, "rpc", StringComparison.OrdinalIgnoreCase))
                return WsdlBindingStyle.Rpc;
            if (string.Equals(style, "document", StringComparison.OrdinalIgnoreCase))
                return WsdlBindingStyle.Document;
            throw new WsdlException("Unknown WSDL 1.1 SOAP binding style.", WsdlFailureKind.UnsupportedBindingStyle);
        }

        private static WsdlBodyUse ParseUse(string use)
        {
            if (string.Equals(use, "encoded", StringComparison.OrdinalIgnoreCase))
                return WsdlBodyUse.Encoded;
            if (string.Equals(use, "literal", StringComparison.OrdinalIgnoreCase))
                return WsdlBodyUse.Literal;
            throw new WsdlException("Unknown WSDL 1.1 SOAP body use.", WsdlFailureKind.UnsupportedBindingStyle);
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
        private readonly bool IsWsdl11(scoped ReadOnlySpan<byte> prefix) =>
            _ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && uri.SequenceEqual(Wsdl11NsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsXmlSchema(scoped ReadOnlySpan<byte> prefix) =>
            _ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && uri.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8);

        private readonly bool IsSoapBinding(scoped ReadOnlySpan<byte> prefix, out WsdlSoapVersion version)
        {
            if (_ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri))
            {
                if (uri.SequenceEqual(Soap11NsUtf8))
                {
                    version = WsdlSoapVersion.Soap11;
                    return true;
                }

                if (uri.SequenceEqual(Soap12NsUtf8))
                {
                    version = WsdlSoapVersion.Soap12;
                    return true;
                }
            }

            version = WsdlSoapVersion.Soap11;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext() => WsdlParsingSupport.ReadNext(ref _reader, ref _hasCurrent, _documentUri);
    }
}
