using CoreXml.Catalogs;
using CoreXml.Schema;
using System.Text;

namespace CoreXml.Wsdl;

internal static class WsdlParsingSupport
{
    internal static ReadOnlySpan<byte> XmlSchemaNsUtf8 => "http://www.w3.org/2001/XMLSchema"u8;
    internal static ReadOnlySpan<byte> Soap11EncodingNsUtf8 => "http://schemas.xmlsoap.org/soap/encoding/"u8;

    internal sealed class LoadBudget
    {
        private readonly WsdlParseOptions _options;
        private long _totalBytes;
        private int _documentCount;
        private int _operationCount;

        internal LoadBudget(WsdlParseOptions options)
        {
            _options = options;
        }

        internal WsdlParseOptions Options => _options;
        internal HashSet<string> ActiveUris { get; } = [with(StringComparer.Ordinal)];
        internal HashSet<string> LoadedUris { get; } = [with(StringComparer.Ordinal)];
        internal List<WsdlSchemaDocument> Schemas { get; } = [];

        internal void ChargeDocument(int byteLength, string? uri)
        {
            if (byteLength > _options.MaxDocumentBytes)
                throw new WsdlException("WSDL document exceeds MaxDocumentBytes.", WsdlFailureKind.LimitExceeded, uri);

            _documentCount++;
            if (_documentCount > _options.MaxDocuments)
                throw new WsdlException("WSDL graph exceeds MaxDocuments.", WsdlFailureKind.LimitExceeded, uri);

            _totalBytes += byteLength;
            if (_totalBytes > _options.MaxTotalBytes)
                throw new WsdlException("WSDL graph exceeds MaxTotalBytes.", WsdlFailureKind.LimitExceeded, uri);
        }

        internal void ChargeOperation(string? uri)
        {
            _operationCount++;
            if (_operationCount > _options.MaxOperations)
                throw new WsdlException("WSDL graph exceeds MaxOperations.", WsdlFailureKind.LimitExceeded, uri);
        }
    }

    internal static ReadOnlyMemory<byte> ResolveOfflineDocument(string targetUri, string? baseUri, LoadBudget budget)
    {
        CatalogRestrictedResolver? resolver = budget.Options.Resolver ?? throw new WsdlException(
                "External WSDL import is prohibited without a CatalogRestrictedResolver.",
                WsdlFailureKind.ExternalResolutionFailed,
                targetUri);
        try
        {
            CatalogResolutionStatus status = resolver.ResolveUriOrSystemBytes(targetUri, out ReadOnlyMemory<byte> mappedBytes, out _);
            if (status == CatalogResolutionStatus.Resolved)
                return mappedBytes;

            if (status == CatalogResolutionStatus.MappedNotFound)
            {
                throw new WsdlException(
                    "Catalog-mapped WSDL import was not found.",
                    WsdlFailureKind.ExternalResolutionFailed,
                    targetUri);
            }

            string effective = ResolveRelativeVirtualUri(baseUri, targetUri);
            return resolver.ResolveResource(effective);
        }
        catch (XmlCatalogException ex)
        {
            throw new WsdlException(
                "Offline catalog resolution failed for WSDL import.",
                WsdlFailureKind.ExternalResolutionFailed,
                targetUri,
                ex);
        }
    }

    internal static string ResolveRelativeVirtualUri(string? baseUri, string targetUri)
    {
        if (string.IsNullOrEmpty(baseUri) || targetUri.Contains("://", StringComparison.Ordinal) || (targetUri.Length > 0 && targetUri[0] == '/'))
            return targetUri;

        int slash = baseUri.AsSpan().LastIndexOf('/');
        if (slash < 0)
            return targetUri;

        return string.Concat(baseUri.AsSpan(0, slash + 1), targetUri.AsSpan());
    }

    internal static XmlCompiledSchema? CompileSchemas(List<WsdlSchemaDocument> schemas, WsdlParseOptions options, string? docUri)
    {
        if (!options.CompileSchemas || schemas.Count == 0)
            return null;

        try
        {
            var schemaSet = new XmlSchemaSet
            {
                MaxSchemaBytes = options.MaxTotalBytes,
            };

            for (int i = 0; i < schemas.Count; i++)
            {
                WsdlSchemaDocument s = schemas[i];
                schemaSet.Add(s.TargetNamespace, s.Utf8Xml, s.SourceUri);
            }

            var compileOptions = new XmlSchemaCompilationOptions
            {
                MaxSchemaBytes = options.MaxTotalBytes,
                Resolver = options.Resolver is not null ? new CatalogSchemaResolver(options.Resolver) : null,
            };

            return schemaSet.Compile(compileOptions);
        }
        catch (XmlSchemaException ex)
        {
            throw new WsdlException("WSDL XSD 1.0 schema compilation failed.", WsdlFailureKind.SchemaCompilationFailed, docUri, ex);
        }
        catch (XmlCatalogException ex)
        {
            throw new WsdlException("Offline schema resolution failed.", WsdlFailureKind.ExternalResolutionFailed, docUri, ex);
        }
    }

    internal static WsdlQName ParseQName(string rawQName, Utf8XmlNamespaceResolver ns, string fallbackNamespace)
    {
        if (string.IsNullOrWhiteSpace(rawQName))
            return default;

        int colon = rawQName.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            if (ns.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defUri) && !defUri.IsEmpty)
                return new WsdlQName(Encoding.UTF8.GetString(defUri), rawQName);

            return new WsdlQName(fallbackNamespace, rawQName);
        }

        string prefix = rawQName[..colon];
        string local = rawQName[(colon + 1)..];
        if (ns.TryLookupNamespace(prefix.AsSpan(), isAttribute: false, out ReadOnlySpan<byte> nsUtf8))
            return new WsdlQName(Encoding.UTF8.GetString(nsUtf8), local);

        return new WsdlQName(fallbackNamespace, local);
    }

    internal static WsdlSchemaDocument CaptureSchemaSubtree(
        Utf8XmlStartTag schemaStartTag,
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        string? sourceUri,
        WsdlParseOptions options)
    {
        try
        {
            // Caller has already staged <xs:schema> with stageNamespaceDeclarations: true and owns its namespace scope.
            _ = schemaStartTag.TryGetAttributeString(default, "targetNamespace"u8, out string? targetNamespace);

            var declaredOnSchema = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < schemaStartTag.AttributeCount; i++)
            {
                if (!schemaStartTag.GetAttributeIsNamespaceDeclaration(i))
                    continue;

                ReadOnlySpan<byte> attrPrefix = schemaStartTag.GetAttributePrefixUtf8(i);
                string declaredPrefix = attrPrefix.IsEmpty
                    ? string.Empty
                    : Encoding.UTF8.GetString(schemaStartTag.GetAttributeLocalNameUtf8(i));
                declaredOnSchema.Add(declaredPrefix);
            }

            using var buffer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true, maxBytes: (int)Math.Min(options.MaxDocumentBytes, int.MaxValue));
            var writerOpts = new XmlWriterOptions
            {
                NamespaceMode = true,
                MaxDepth = options.MaxDepth,
                MaxAttributes = 128,
                MaxNameLength = 256,
                MaxDocumentBytes = options.MaxDocumentBytes,
            };

            using (var writer = new Utf8XmlWriter(buffer, writerOpts))
            {
                writer.StartElementUtf8(schemaStartTag.ElementNameUtf8);

                // Emit inherited namespace declarations innermost-first so shadowed bindings win.
                int schemaDepth = ns.CurrentDepth;
                for (int i = ns.BindingCount - 1; i >= 0; i--)
                {
                    ns.GetBinding(i, out int bindingDepth, out ReadOnlySpan<byte> pUtf8, out ReadOnlySpan<byte> uUtf8);
                    if (bindingDepth >= schemaDepth)
                        continue;

                    string prefix = pUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(pUtf8);
                    if (!declaredOnSchema.Add(prefix))
                        continue;

                    string declName = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
                    writer.Attribute(declName, Encoding.UTF8.GetString(uUtf8));
                }

                for (int i = 0; i < schemaStartTag.AttributeCount; i++)
                    writer.AttributeUtf8(schemaStartTag.GetAttributeNameUtf8(i), schemaStartTag.GetAttributeValueUtf8(i));

                int depth = 1;
                while (depth > 0 && hasCurrent)
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                            writer.StartElement(reader.GetName());
                            depth++;
                            while (ReadNext(ref reader, ref hasCurrent, sourceUri) && reader.TokenType == XmlTokenType.Attribute)
                                writer.Attribute(reader.GetName(), reader.GetString());
                            continue;

                        case XmlTokenType.EndElement:
                            writer.EndElement();
                            depth--;
                            break;

                        case XmlTokenType.Text:
                        case XmlTokenType.Whitespace:
                        case XmlTokenType.CData:
                            writer.Text(reader.GetString());
                            break;
                    }

                    ReadNext(ref reader, ref hasCurrent, sourceUri);
                }

                writer.Complete();
            }

            return new WsdlSchemaDocument(targetNamespace, sourceUri, buffer.WrittenSpan.ToArray());
        }
        catch (WsdlException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsdlException("DTD declarations are prohibited in WSDL documents.", WsdlFailureKind.DtdProhibited, sourceUri, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw new WsdlException("WSDL embedded schema exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, sourceUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Malformed embedded XSD schema in WSDL document.", WsdlFailureKind.SyntaxError, sourceUri, ex);
        }
    }

    internal static void CollectReferencedSchemas(
        WsdlSchemaDocument schemaDoc,
        int importDepth,
        LoadBudget budget)
    {
        bool canResolve = budget.Options.Resolver is not null && importDepth < budget.Options.MaxImportDepth;

        ReadOnlySpan<byte> utf8Xsd = schemaDoc.Utf8Xml.Span;
        var readerOpts = new Utf8XmlReaderOptions
        {
            MaxDepth = budget.Options.MaxDepth,
            MaxAttributes = 64,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };

        List<(string? Namespace, string Location)>? refs = canResolve ? [] : null;
        using (var ns = new Utf8XmlNamespaceResolver())
        {
            var reader = new Utf8XmlReader(utf8Xsd, isFinalBlock: true, new Utf8XmlReaderState(readerOpts));
            bool hasCurrent = false;
            _ = ReadNext(ref reader, ref hasCurrent, schemaDoc.SourceUri);
            int depth = 0;
            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth > 0)
                    {
                        ns.PopScope();
                        depth--;
                    }
                    _ = ReadNext(ref reader, ref hasCurrent, schemaDoc.SourceUri);
                    continue;
                }

                if (reader.TokenType != XmlTokenType.StartElement)
                {
                    _ = ReadNext(ref reader, ref hasCurrent, schemaDoc.SourceUri);
                    continue;
                }

                ns.PushScope();
                depth++;
                ReadOnlySpan<byte> elemPrefix = reader.PrefixSpan;
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                bool isRedefine = local.SequenceEqual("redefine"u8);
                bool isImportOrInclude = canResolve && (local.SequenceEqual("import"u8) || local.SequenceEqual("include"u8));

                string? targetNs = null;
                string? schemaLoc = null;
                while (ReadNext(ref reader, ref hasCurrent, schemaDoc.SourceUri) && reader.TokenType == XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> ap = reader.PrefixSpan;
                    ReadOnlySpan<byte> al = reader.LocalNameSpan;
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declared))
                        DeclareNamespace(ns, declared, ref reader, schemaDoc.SourceUri);
                    else if (isImportOrInclude && ap.IsEmpty && al.SequenceEqual("namespace"u8))
                        targetNs = reader.GetString();
                    else if (isImportOrInclude && ap.IsEmpty && al.SequenceEqual("schemaLocation"u8))
                        schemaLoc = reader.GetString();
                }

                if (isRedefine &&
                    ns.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> redefineNs) &&
                    redefineNs.SequenceEqual(XmlSchemaNsUtf8))
                {
                    throw new WsdlException(
                        "WSDL XSD 1.0 <xs:redefine> is not supported; rejected fail-closed.",
                        WsdlFailureKind.SchemaCompilationFailed,
                        schemaDoc.SourceUri);
                }

                if (isImportOrInclude && !string.IsNullOrWhiteSpace(schemaLoc) &&
                    ns.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> elemNs) &&
                    elemNs.SequenceEqual(XmlSchemaNsUtf8))
                {
                    refs!.Add((targetNs, schemaLoc));
                }
            }
        }

        if (!canResolve || refs is null)
            return;

        for (int i = 0; i < refs.Count; i++)
        {
            (string? targetNs, string schemaLoc) = refs[i];
            string resolvedKey = ResolveRelativeVirtualUri(schemaDoc.SourceUri, schemaLoc);
            if (budget.ActiveUris.Contains(resolvedKey) || budget.LoadedUris.Contains(resolvedKey))
                continue;

            if (!TryResolveOfflineSchema(targetNs, schemaLoc, schemaDoc.SourceUri, budget, out ReadOnlyMemory<byte> refBytes))
                continue;

            budget.ChargeDocument(refBytes.Length, resolvedKey);
            budget.ActiveUris.Add(resolvedKey);
            try
            {
                var childDoc = new WsdlSchemaDocument(targetNs, resolvedKey, refBytes);
                budget.Schemas.Add(childDoc);
                budget.LoadedUris.Add(resolvedKey);
                CollectReferencedSchemas(childDoc, importDepth + 1, budget);
            }
            finally
            {
                budget.ActiveUris.Remove(resolvedKey);
            }
        }
    }

    private static bool TryResolveOfflineSchema(
        string? targetNamespace,
        string schemaLocation,
        string? baseUri,
        LoadBudget budget,
        out ReadOnlyMemory<byte> bytes)
    {
        CatalogRestrictedResolver? resolver = budget.Options.Resolver;
        if (resolver is null)
        {
            bytes = default;
            return false;
        }

        try
        {
            CatalogResolutionStatus status = resolver.ResolveUriOrSystemBytes(schemaLocation, out bytes, out _);
            if (status == CatalogResolutionStatus.Resolved)
                return true;

            if (status == CatalogResolutionStatus.MappedNotFound)
            {
                bytes = default;
                return false;
            }

            if (!string.IsNullOrEmpty(targetNamespace))
            {
                CatalogResolutionStatus nsStatus = resolver.ResolveUriBytes(targetNamespace, out bytes, out _);
                if (nsStatus == CatalogResolutionStatus.Resolved)
                    return true;

                if (nsStatus == CatalogResolutionStatus.MappedNotFound)
                {
                    bytes = default;
                    return false;
                }
            }

            string relative = ResolveRelativeVirtualUri(baseUri, schemaLocation);
            if (!relative.Contains("://", StringComparison.Ordinal))
            {
                bytes = resolver.ResolveResource(relative);
                return true;
            }
        }
        catch (XmlCatalogException ex) when (ex.FailureKind != XmlCatalogFailureKind.ResourceNotFound)
        {
            throw new WsdlException(
                "Offline schema resolution rejected schema import.",
                WsdlFailureKind.ExternalResolutionFailed,
                baseUri,
                ex);
        }
        catch (XmlCatalogException)
        {
            // ResourceNotFound on optional unmapped relative probe falls through so XmlSchemaSet reports missing components consistently.
        }

        bytes = default;
        return false;
    }

    internal static bool TryReadStartTag(
        Utf8XmlStartTag startTag,
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        string? docUri,
        bool stageNamespaceDeclarations = false,
        bool checkDuplicateExpandedAttributes = true)
    {
        try
        {
            bool ok = startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations, checkDuplicateExpandedAttributes);
            hasCurrent = ok;
            return ok;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsdlException("DTD declarations are prohibited in WSDL documents.", WsdlFailureKind.DtdProhibited, docUri, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw new WsdlException("WSDL document exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, docUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Malformed WSDL XML document.", WsdlFailureKind.SyntaxError, docUri, ex);
        }
    }

    internal static void SkipBody(ref Utf8XmlReader reader, ref bool hasCurrent, string? docUri)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (reader.TokenType == XmlTokenType.EndElement)
                depth--;
            ReadNext(ref reader, ref hasCurrent, docUri);
        }
    }

    internal static void DeclareNamespace(Utf8XmlNamespaceResolver ns, scoped ReadOnlySpan<byte> declaredPrefix, ref Utf8XmlReader reader, string? docUri)
    {
        try
        {
            _ = ns.DeclareAttributeValue(declaredPrefix, ref reader);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Invalid XML namespace declaration in WSDL document.", WsdlFailureKind.SyntaxError, docUri, ex);
        }
    }

    internal static bool ReadNext(ref Utf8XmlReader reader, ref bool hasCurrent, string? docUri)
    {
        try
        {
            hasCurrent = reader.Read();
            return hasCurrent;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsdlException("DTD declarations are prohibited in WSDL documents.", WsdlFailureKind.DtdProhibited, docUri, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw new WsdlException("WSDL document exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, docUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new WsdlException("Malformed WSDL XML document.", WsdlFailureKind.SyntaxError, docUri, ex);
        }
    }
}
