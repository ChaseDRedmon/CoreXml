using System.Buffers;
using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Opt-in DTD Infoset reader and document adapter backed strictly by core
/// <see cref="XmlSerializerOptions.CreateReader(Stream)"/> / <see cref="XmlSerializerOptions.CreateReader(TextReader)"/>
/// and pooled <see cref="Utf8XmlWriter"/> materialization.
/// </summary>
public static class DtdInfosetReader
{
    private const int DefaultWriterMaxAttributes = 4096;
    private const int DefaultWriterMaxNameLength = 4096;

    /// <summary>
    /// Creates a forward-only <see cref="CoreXmlReader"/> over <paramref name="stream"/> configured with
    /// opt-in DTD resolution, optional allowlisted named character entities, and all bounded quotas.
    /// Leaves <paramref name="stream"/> open when the returned reader is disposed.
    /// </summary>
    public static CoreXmlReader CreateReader(Stream stream, DtdInfosetOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        bool hasNamedEntities = options.NamedEntityTable is { Count: > 0 };
        bool needsPrologScan = !options.AllowInternalSubset || hasNamedEntities;
        bool wrapCustomExternal = hasNamedEntities && options.ExternalDtdResolver is not null && options.ExternalDtdResolver is not CatalogJailedDtdResolver;

        Stream effectiveStream = stream;
        bool ownsStream = false;
        bool isStandaloneYes = false;
        ExternalDoctypeInfo? wrappedDoctype = null;

        if (needsPrologScan)
        {
            PrologRewriter.RewriteResult<Stream> rewrite = PrologRewriter.Rewrite(
                stream,
                options.AllowInternalSubset,
                hasNamedEntities,
                wrapCustomExternal,
                options.MaxCharactersInDocument);
            effectiveStream = rewrite.Input;
            ownsStream = rewrite.OwnsInput;
            isStandaloneYes = rewrite.IsStandaloneYes;
            wrappedDoctype = rewrite.WrappedExternalDoctype;
        }

        try
        {
            XmlSerializerOptions serializerOptions = BuildSerializerOptions(options, isStandaloneYes, wrappedDoctype);
            CoreXmlReader inner = serializerOptions.CreateReader(effectiveStream);
            return ownsStream || !options.AllowInternalSubset
                ? new GuardedDtdInfosetXmlReader(inner, ownsStream ? effectiveStream : null, ownsTextReader: null, options.AllowInternalSubset)
                : inner;
        }
        catch
        {
            if (ownsStream)
            {
                effectiveStream.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Creates a forward-only <see cref="CoreXmlReader"/> over <paramref name="reader"/> configured with
    /// opt-in DTD resolution, optional allowlisted named character entities, and all bounded quotas.
    /// Leaves <paramref name="reader"/> open when the returned reader is disposed.
    /// </summary>
    public static CoreXmlReader CreateReader(TextReader reader, DtdInfosetOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        bool hasNamedEntities = options.NamedEntityTable is { Count: > 0 };
        bool needsPrologScan = !options.AllowInternalSubset || hasNamedEntities;
        bool wrapCustomExternal = hasNamedEntities && options.ExternalDtdResolver is not null && options.ExternalDtdResolver is not CatalogJailedDtdResolver;

        TextReader effectiveReader = reader;
        bool ownsReader = false;
        bool isStandaloneYes = false;
        ExternalDoctypeInfo? wrappedDoctype = null;

        if (needsPrologScan)
        {
            PrologRewriter.RewriteResult<TextReader> rewrite = PrologRewriter.Rewrite(
                reader,
                options.AllowInternalSubset,
                hasNamedEntities,
                wrapCustomExternal,
                options.MaxCharactersInDocument);
            effectiveReader = rewrite.Input;
            ownsReader = rewrite.OwnsInput;
            isStandaloneYes = rewrite.IsStandaloneYes;
            wrappedDoctype = rewrite.WrappedExternalDoctype;
        }

        try
        {
            XmlSerializerOptions serializerOptions = BuildSerializerOptions(options, isStandaloneYes, wrappedDoctype);
            CoreXmlReader inner = serializerOptions.CreateReader(effectiveReader);
            return ownsReader || !options.AllowInternalSubset
                ? new GuardedDtdInfosetXmlReader(inner, ownsStream: null, ownsTextReader: ownsReader ? effectiveReader : null, options.AllowInternalSubset)
                : inner;
        }
        catch
        {
            if (ownsReader)
            {
                effectiveReader.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Parses UTF-8 XML bytes through core DTD processing and materializes a clean DTD-free
    /// <see cref="DtdInfosetDocument"/> with captured unparsed entity, notation, and defaulted attribute metadata.
    /// </summary>
    public static DtdInfosetDocument Parse(ReadOnlySpan<byte> utf8Xml, DtdInfosetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        bool hasNamedEntities = options.NamedEntityTable is { Count: > 0 };
        bool needsPrologScan = !options.AllowInternalSubset || hasNamedEntities;
        bool wrapCustomExternal = hasNamedEntities && options.ExternalDtdResolver is not null && options.ExternalDtdResolver is not CatalogJailedDtdResolver;

        byte[] sourceBytes;
        bool isStandaloneYes = false;
        ExternalDoctypeInfo? wrappedDoctype = null;

        if (needsPrologScan)
        {
            PrologRewriter.RewriteResult<byte[]> rewrite = PrologRewriter.RewriteBytes(
                utf8Xml,
                options.AllowInternalSubset,
                hasNamedEntities,
                wrapCustomExternal,
                options.MaxCharactersInDocument);
            sourceBytes = rewrite.Input;
            isStandaloneYes = rewrite.IsStandaloneYes;
            wrappedDoctype = rewrite.WrappedExternalDoctype;
        }
        else
        {
            sourceBytes = utf8Xml.ToArray();
        }

        using var ms = new MemoryStream(sourceBytes, writable: false);
        XmlSerializerOptions serializerOptions = BuildSerializerOptions(options, isStandaloneYes, wrappedDoctype);
        using CoreXmlReader reader = serializerOptions.CreateReader(ms);
        return Materialize(reader, options);
    }

    /// <summary>
    /// Parses XML text through core DTD processing and materializes a clean DTD-free
    /// <see cref="DtdInfosetDocument"/> with captured unparsed entity, notation, and defaulted attribute metadata.
    /// </summary>
    public static DtdInfosetDocument Parse(string xml, DtdInfosetOptions options)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        bool hasNamedEntities = options.NamedEntityTable is { Count: > 0 };
        bool needsPrologScan = !options.AllowInternalSubset || hasNamedEntities;
        bool wrapCustomExternal = hasNamedEntities && options.ExternalDtdResolver is not null && options.ExternalDtdResolver is not CatalogJailedDtdResolver;

        string sourceXml = xml;
        bool isStandaloneYes = false;
        ExternalDoctypeInfo? wrappedDoctype = null;

        if (needsPrologScan)
        {
            PrologRewriter.RewriteResult<string> rewrite = PrologRewriter.RewriteString(
                xml,
                options.AllowInternalSubset,
                hasNamedEntities,
                wrapCustomExternal,
                options.MaxCharactersInDocument);
            sourceXml = rewrite.Input;
            isStandaloneYes = rewrite.IsStandaloneYes;
            wrappedDoctype = rewrite.WrappedExternalDoctype;
        }

        using var tr = new StringReader(sourceXml);
        XmlSerializerOptions serializerOptions = BuildSerializerOptions(options, isStandaloneYes, wrappedDoctype);
        using CoreXmlReader reader = serializerOptions.CreateReader(tr);
        return Materialize(reader, options);
    }

    /// <summary>
    /// Parses XML from <paramref name="stream"/> through core DTD processing and materializes a clean DTD-free
    /// <see cref="DtdInfosetDocument"/>. Leaves <paramref name="stream"/> open.
    /// </summary>
    public static DtdInfosetDocument Parse(Stream stream, DtdInfosetOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        using CoreXmlReader reader = CreateReader(stream, options);
        return Materialize(reader, options);
    }

    /// <summary>
    /// Asynchronously parses XML from <paramref name="stream"/> through core DTD processing and materializes
    /// a clean DTD-free <see cref="DtdInfosetDocument"/>. Leaves <paramref name="stream"/> open.
    /// </summary>
    public static async ValueTask<DtdInfosetDocument> ParseAsync(
        Stream stream,
        DtdInfosetOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        bool hasNamedEntities = options.NamedEntityTable is { Count: > 0 };
        bool needsPrologScan = !options.AllowInternalSubset || hasNamedEntities;
        bool wrapCustomExternal = hasNamedEntities && options.ExternalDtdResolver is not null && options.ExternalDtdResolver is not CatalogJailedDtdResolver;

        Stream effectiveStream = stream;
        bool ownsStream = false;
        bool isStandaloneYes = false;
        ExternalDoctypeInfo? wrappedDoctype = null;

        if (needsPrologScan)
        {
            PrologRewriter.RewriteResult<Stream> rewrite = await PrologRewriter.RewriteAsync(
                stream,
                options.AllowInternalSubset,
                hasNamedEntities,
                wrapCustomExternal,
                options.MaxCharactersInDocument,
                cancellationToken).ConfigureAwait(false);
            effectiveStream = rewrite.Input;
            ownsStream = rewrite.OwnsInput;
            isStandaloneYes = rewrite.IsStandaloneYes;
            wrappedDoctype = rewrite.WrappedExternalDoctype;
        }

        try
        {
            XmlSerializerOptions serializerOptions = BuildSerializerOptions(options, isStandaloneYes, wrappedDoctype);
            using CoreXmlReader reader = serializerOptions.CreateReader(effectiveStream);
            return await MaterializeAsync(reader, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (ownsStream)
            {
                effectiveStream.Dispose();
            }
        }
    }

    private static XmlSerializerOptions BuildSerializerOptions(
        DtdInfosetOptions options,
        bool isStandaloneYes,
        ExternalDoctypeInfo? wrappedExternalDoctype)
    {
        IXmlExternalResourceResolver? effectiveResolver = options.ExternalDtdResolver;
        if (options.NamedEntityTable is { Count: > 0 } table)
        {
            effectiveResolver = new NamedEntityAugmentingResolver(
                options.ExternalDtdResolver,
                table,
                isStandaloneYes,
                options.BaseUri,
                wrappedExternalDoctype);
        }

        return new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = effectiveResolver,
            ExternalDtdLimits = options.ExternalDtdLimits,
            BaseUri = options.BaseUri,
            MaxDepth = options.MaxDepth,
            MaxCharactersInDocument = options.MaxCharactersInDocument,
            MaxCharactersFromEntities = options.MaxCharactersFromEntities,
            XmlEdition = options.XmlEdition,
            XmlVersion = options.XmlVersion,
        };
    }

    private static DtdInfosetDocument Materialize(CoreXmlReader reader, DtdInfosetOptions options)
    {
        var bufferWriter = new BoundedPooledBufferWriter(options.MaxOutputBytes);
        XmlDocument? document = null;
        try
        {
            var writerOptions = CreateWriterOptions(options);
            using var writer = new Utf8XmlWriter(bufferWriter, writerOptions);
            var pathTracker = new ElementPathTracker();
            List<DtdDefaultedAttribute>? defaulted = null;
            XmlDtdMetadata? dtdMetadata = null;

            while (reader.Read())
            {
                ProcessNode(reader, writer, options, ref pathTracker, ref defaulted, ref dtdMetadata);
            }

            writer.Complete();
            dtdMetadata ??= reader.DtdMetadata;

            document = XmlDocument.Parse(bufferWriter.WrittenSpan, CreateDocumentOptions(options));
            (byte[]? ownedBuffer, int writtenLength) = bufferWriter.DetachBuffer();
            IReadOnlyList<DtdDefaultedAttribute> defaultedList = defaulted is null
                ? Array.Empty<DtdDefaultedAttribute>()
                : defaulted.AsReadOnly();
            var result = new DtdInfosetDocument(document, ownedBuffer, writtenLength, dtdMetadata, defaultedList);
            document = null;
            return result;
        }
        finally
        {
            document?.Dispose();
            bufferWriter.Dispose();
        }
    }

    private static async ValueTask<DtdInfosetDocument> MaterializeAsync(
        CoreXmlReader reader,
        DtdInfosetOptions options,
        CancellationToken cancellationToken)
    {
        var bufferWriter = new BoundedPooledBufferWriter(options.MaxOutputBytes);
        XmlDocument? document = null;
        try
        {
            var writerOptions = CreateWriterOptions(options);
            using var writer = new Utf8XmlWriter(bufferWriter, writerOptions);
            var pathTracker = new ElementPathTracker();
            List<DtdDefaultedAttribute>? defaulted = null;
            XmlDtdMetadata? dtdMetadata = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await reader.ReadAsync().ConfigureAwait(ConfigureAwaitOptions.None))
                {
                    break;
                }

                ProcessNode(reader, writer, options, ref pathTracker, ref defaulted, ref dtdMetadata);
            }

            writer.Complete();
            dtdMetadata ??= reader.DtdMetadata;

            document = XmlDocument.Parse(bufferWriter.WrittenSpan, CreateDocumentOptions(options));
            (byte[]? ownedBuffer, int writtenLength) = bufferWriter.DetachBuffer();
            IReadOnlyList<DtdDefaultedAttribute> defaultedList = defaulted is null
                ? Array.Empty<DtdDefaultedAttribute>()
                : defaulted.AsReadOnly();
            var result = new DtdInfosetDocument(document, ownedBuffer, writtenLength, dtdMetadata, defaultedList);
            document = null;
            return result;
        }
        finally
        {
            document?.Dispose();
            bufferWriter.Dispose();
        }
    }

    private static void ProcessNode(
        CoreXmlReader reader,
        Utf8XmlWriter writer,
        DtdInfosetOptions options,
        ref ElementPathTracker pathTracker,
        ref List<DtdDefaultedAttribute>? defaulted,
        ref XmlDtdMetadata? dtdMetadata)
    {
        switch (reader.NodeType)
        {
            case CoreXmlNodeType.XmlDeclaration:
                writer.XmlDeclaration(includeEncoding: true, standalone: null);
                break;

            case CoreXmlNodeType.DocumentType:
                if (!options.AllowInternalSubset && reader.Value.Length > 0)
                {
                    throw new XmlProcessingException(
                        "Internal DTD subsets are disabled by DtdInfosetOptions.AllowInternalSubset.",
                        XmlProcessingFailureKind.DtdProhibited);
                }

                dtdMetadata = reader.DtdMetadata;
                break;

            case CoreXmlNodeType.Element:
                string elemName = reader.Name;
                string elemLocalName = reader.LocalName;
                string elemNamespaceUri = reader.NamespaceURI;
                bool isEmpty = reader.IsEmptyElement;
                pathTracker.Push(elemName);
                writer.StartElement(elemName);

                if (reader.MoveToFirstAttribute())
                {
                    try
                    {
                        do
                        {
                            bool isDefault = reader.IsDefault;
                            if (isDefault && !options.IncludeDefaultAttributes)
                            {
                                continue;
                            }

                            string attrName = reader.Name;
                            string attrValue = reader.Value;
                            if (isDefault)
                            {
                                defaulted ??= [];
                                if (defaulted.Count >= options.MaxRecordedDefaultAttributes)
                                {
                                    throw new XmlProcessingException(
                                        string.Create(
                                            CultureInfo.InvariantCulture,
                                            $"Recorded defaulted attribute count exceeds the limit of {options.MaxRecordedDefaultAttributes}."),
                                        XmlProcessingFailureKind.MaxSizeExceeded);
                                }

                                defaulted.Add(new DtdDefaultedAttribute(
                                    pathTracker.GetCurrentPath(),
                                    elemLocalName,
                                    elemNamespaceUri,
                                    reader.LocalName,
                                    reader.NamespaceURI,
                                    attrValue));
                            }

                            writer.Attribute(attrName, attrValue);
                        }
                        while (reader.MoveToNextAttribute());
                    }
                    finally
                    {
                        reader.MoveToElement();
                    }
                }

                if (isEmpty)
                {
                    writer.EndElement();
                    pathTracker.Pop();
                }

                break;

            case CoreXmlNodeType.EndElement:
                writer.EndElement();
                pathTracker.Pop();
                break;

            case CoreXmlNodeType.Text:
                writer.Text(reader.Value);
                break;

            case CoreXmlNodeType.Whitespace:
            case CoreXmlNodeType.SignificantWhitespace:
                if (reader.Depth > 0)
                {
                    writer.Text(reader.Value);
                }

                break;

            case CoreXmlNodeType.CDATA:
                writer.CDataSections(reader.Value);
                break;

            case CoreXmlNodeType.Comment:
                writer.Comment(reader.Value);
                break;

            case CoreXmlNodeType.ProcessingInstruction:
                writer.ProcessingInstruction(reader.Name, reader.Value);
                break;

            case CoreXmlNodeType.EntityReference:
                throw new XmlProcessingException("Unresolved XML entity reference encountered during DTD Infoset materialization.");

            case CoreXmlNodeType.None:
            case CoreXmlNodeType.EndEntity:
                break;
        }
    }

    private static XmlWriterOptions CreateWriterOptions(DtdInfosetOptions options) =>
        new()
        {
            NamespaceMode = true,
            LexicalMode = true,
            MaxDepth = options.MaxDepth,
            MaxAttributes = DefaultWriterMaxAttributes,
            MaxNameLength = DefaultWriterMaxNameLength,
            MaxDocumentBytes = options.MaxOutputBytes,
            XmlEdition = options.XmlEdition,
            XmlVersion = options.XmlVersion,
        };

    private static XmlDocumentOptions CreateDocumentOptions(DtdInfosetOptions options) =>
        new()
        {
            MaxDocumentBytes = options.MaxOutputBytes,
            BaseUri = options.BaseUri,
            ReaderOptions = new Utf8XmlReaderOptions
            {
                Edition = options.XmlEdition,
                Version = options.XmlVersion,
                MaxDepth = options.MaxDepth,
                MaxAttributes = DefaultWriterMaxAttributes,
                MaxNameLength = DefaultWriterMaxNameLength,
            },
        };

    private struct ElementPathTracker
    {
        private PathFrame[]? _frames;
        private int _count;

        public void Push(string elementName)
        {
            int ordinal = 1;
            if (_count > 0)
            {
                ref PathFrame parent = ref _frames![_count - 1];
                if (parent.ChildCounts is not null)
                {
                    parent.ChildCounts.TryGetValue(elementName, out int prev);
                    ordinal = prev + 1;
                    parent.ChildCounts[elementName] = ordinal;
                }
                else if (parent.LastChildName is null)
                {
                    parent.LastChildName = elementName;
                    parent.LastChildOrdinal = 1;
                    ordinal = 1;
                }
                else if (string.Equals(parent.LastChildName, elementName, StringComparison.Ordinal))
                {
                    ordinal = ++parent.LastChildOrdinal;
                }
                else
                {
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal)
                    {
                        [parent.LastChildName] = parent.LastChildOrdinal,
                        [elementName] = 1,
                    };
                    parent.ChildCounts = counts;
                    ordinal = 1;
                }
            }

            if (_frames is null)
            {
                _frames = new PathFrame[16];
            }
            else if (_count == _frames.Length)
            {
                Array.Resize(ref _frames, _frames.Length * 2);
            }

            _frames[_count++] = new PathFrame
            {
                Name = elementName,
                Ordinal = ordinal,
            };
        }

        public void Pop()
        {
            if (_count > 0)
            {
                _frames![--_count] = default;
            }
        }

        public readonly string GetCurrentPath()
        {
            ref PathFrame current = ref _frames![_count - 1];
            if (current.CachedPath is not null)
            {
                return current.CachedPath;
            }

            var sb = new StringBuilder(_count * 12);
            for (int i = 0; i < _count; i++)
            {
                sb.Append('/');
                sb.Append(_frames[i].Name);
                sb.Append('[');
                sb.Append(_frames[i].Ordinal.ToString(CultureInfo.InvariantCulture));
                sb.Append(']');
            }

            string path = sb.ToString();
            current.CachedPath = path;
            return path;
        }

        private struct PathFrame
        {
            public string Name;
            public int Ordinal;
            public string? LastChildName;
            public int LastChildOrdinal;
            public Dictionary<string, int>? ChildCounts;
            public string? CachedPath;
        }
    }

    private sealed class BoundedPooledBufferWriter(int maxBytes) : IBufferWriter<byte>, IDisposable
    {
        private byte[]? _buffer;
        private int _written;

        public ReadOnlySpan<byte> WrittenSpan =>
            _buffer is null ? ReadOnlySpan<byte>.Empty : _buffer.AsSpan(0, _written);

        public void Advance(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (_buffer is null || count > _buffer.Length - _written)
            {
                throw new InvalidOperationException("Cannot advance past the end of the rented buffer.");
            }

            _written += count;
            if (_written > maxBytes)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"Materialized DTD Infoset output exceeds the limit of {maxBytes} bytes."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsMemory(_written);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsSpan(_written);
        }

        public (byte[]? Buffer, int Length) DetachBuffer()
        {
            byte[]? buffer = _buffer;
            int length = _written;
            _buffer = null;
            _written = 0;
            return (buffer, length);
        }

        private void EnsureCapacity(int sizeHint)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            if (sizeHint == 0)
            {
                sizeHint = 1;
            }

            if (_buffer is not null && _buffer.Length - _written >= sizeHint)
            {
                return;
            }

            long requiredLong = (long)_written + sizeHint;
            if (requiredLong > maxBytes)
            {
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"Materialized DTD Infoset output exceeds the limit of {maxBytes} bytes."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }

            int currentLen = _buffer?.Length ?? 0;
            long growTo = Math.Max(requiredLong, Math.Max(4096L, (long)currentLen * 2));
            int newSize = (int)Math.Min(growTo, maxBytes);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            if (_buffer is not null)
            {
                _buffer.AsSpan(0, _written).CopyTo(next);
                ArrayPool<byte>.Shared.Return(_buffer, clearArray: false);
            }

            _buffer = next;
        }

        public void Dispose()
        {
            byte[]? buffer = _buffer;
            _buffer = null;
            _written = 0;
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
            }
        }
    }

    private sealed class GuardedDtdInfosetXmlReader(
        CoreXmlReader inner,
        Stream? ownsStream,
        TextReader? ownsTextReader,
        bool allowInternalSubset) : CoreXmlReader
    {
        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Value => inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasValue => inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override CoreXmlReaderSettings? Settings => inner.Settings;
        public override XmlDtdMetadata? DtdMetadata => inner.DtdMetadata;
        public override bool CanResolveEntity => inner.CanResolveEntity;
        public override bool CanReadValueChunk => inner.CanReadValueChunk;
        public override bool CanReadBinaryContent => inner.CanReadBinaryContent;
        public override bool HasLineInfo() => inner.HasLineInfo();
        public override int LineNumber => inner.LineNumber;
        public override int LinePosition => inner.LinePosition;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override void ResolveEntity() => inner.ResolveEntity();
        public override int ReadValueChunk(char[] buffer, int index, int count) => inner.ReadValueChunk(buffer, index, count);
        public override Task<int> ReadValueChunkAsync(char[] buffer, int index, int count) => inner.ReadValueChunkAsync(buffer, index, count);
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);

        public override bool Read()
        {
            bool result = inner.Read();
            if (result && !allowInternalSubset && inner.NodeType == CoreXmlNodeType.DocumentType && inner.Value.Length > 0)
            {
                throw new XmlProcessingException(
                    "Internal DTD subsets are disabled by DtdInfosetOptions.AllowInternalSubset.",
                    XmlProcessingFailureKind.DtdProhibited);
            }

            return result;
        }

        public override async Task<bool> ReadAsync()
        {
            bool result = await inner.ReadAsync().ConfigureAwait(ConfigureAwaitOptions.None);
            if (result && !allowInternalSubset && inner.NodeType == CoreXmlNodeType.DocumentType && inner.Value.Length > 0)
            {
                throw new XmlProcessingException(
                    "Internal DTD subsets are disabled by DtdInfosetOptions.AllowInternalSubset.",
                    XmlProcessingFailureKind.DtdProhibited);
            }

            return result;
        }

        public override void Close() => inner.Close();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                ownsStream?.Dispose();
                ownsTextReader?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
