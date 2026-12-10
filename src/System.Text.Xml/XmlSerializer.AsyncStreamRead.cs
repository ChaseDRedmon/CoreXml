using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private static readonly UnicodeEncoding s_strictUtf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16Be = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="PipeReader"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        (T?)await DeserializeAsync(utf8Xml, typeof(T), options, cancellationToken).ConfigureAwait(false);

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="PipeReader"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(PipeReader utf8Xml, Type returnType, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ValidateRootType(returnType);
        options = Prepare(options);
        return StartStreamingFromPipeAsync(utf8Xml, returnType, options, rootInfo: null, context: null, cancellationToken);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="PipeReader"/> using source-generated or custom context metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromPipeAsync(utf8Xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="PipeReader"/> using context metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(PipeReader utf8Xml, Type returnType, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootType(returnType);
        return StartStreamingFromPipeAsync(utf8Xml, returnType, Prepare(context.Options), rootInfo: null, context, cancellationToken);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="PipeReader"/> using explicit root metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        return (T?)await StartStreamingFromPipeAsync(utf8Xml, typeof(T), options, typeInfo, context: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="PipeReader"/> using explicit root metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(PipeReader utf8Xml, XmlSerializerOptions options, XmlTypeInfo typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        return StartStreamingFromPipeAsync(utf8Xml, type, options, typeInfo, context: null, cancellationToken);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="Stream"/>, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(Stream xml, Type returnType, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ValidateRootType(returnType);
        options = Prepare(options);
        return StartStreamingFromStreamAsync(xml, returnType, options, rootInfo: null, context: null, cancellationToken);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromStreamAsync(xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(Stream xml, Type returnType, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootType(returnType);
        return StartStreamingFromStreamAsync(xml, returnType, Prepare(context.Options), rootInfo: null, context, cancellationToken);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="Stream"/> using explicit root metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        return (T?)await StartStreamingFromStreamAsync(xml, typeof(T), options, typeInfo, context: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document from a <see cref="Stream"/> using explicit root metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeAsync(Stream xml, XmlSerializerOptions options, XmlTypeInfo typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        return StartStreamingFromStreamAsync(xml, type, options, typeInfo, context: null, cancellationToken);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> StartStreamingFromStreamAsync(Stream xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, XmlSerializerContext? context, CancellationToken cancellationToken)
    {
        bool hasExplicitTypeInfo = rootInfo is not null;
        var (root, resolvedInfo) = PrepareStreamingRead(returnType, options, rootInfo, cancellationToken);
        var pipeReader = PipeReader.Create(xml, new StreamPipeReaderOptions(
            bufferSize: options.DefaultBufferSize,
            minimumReadSize: Math.Min(1024, options.DefaultBufferSize),
            leaveOpen: true));
        try
        {
            return await DeserializeFromPipeCoreAsync(pipeReader, returnType, root, resolvedInfo, hasExplicitTypeInfo, options, context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await pipeReader.CompleteAsync().ConfigureAwait(false);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static ValueTask<object?> StartStreamingFromPipeAsync(PipeReader utf8Xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, XmlSerializerContext? context, CancellationToken cancellationToken)
    {
        bool hasExplicitTypeInfo = rootInfo is not null;
        var (root, resolvedInfo) = PrepareStreamingRead(returnType, options, rootInfo, cancellationToken);
        return DeserializeFromPipeCoreAsync(utf8Xml, returnType, root, resolvedInfo, hasExplicitTypeInfo, options, context, cancellationToken);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static (XmlExpandedName Root, XmlTypeInfo? RootInfo) PrepareStreamingRead(Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = ValidateRootType(returnType);
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            throw new NotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        if (options.FindConverter(returnType) is not null)
            throw new NotSupportedException("Asynchronous reading does not support custom converters.");
        ValidateRootContract(options, rootInfo);
        XmlExpandedName root = RootName(returnType, options, ref rootInfo);
        VerifySelectedEditionName(root.Name, options);
        if (string.Equals(root.Namespace, Xmlns, StringComparison.Ordinal))
            throw new NotSupportedException("The reserved xmlns name cannot be an asynchronous root.");
        if (!Scalar.IsSupported(returnType) && options.GetCollection(returnType).ItemType is null)
        {
            // Keep the raw (potentially polymorphic) XmlTypeInfo intact so root polymorphism works.
            var info = rootInfo is not null && rootInfo.Type == returnType ? rootInfo : options.GetTypeInfoCore(returnType);
            VerifySelectedEditionMemberNames(info.PolymorphicBase ?? info, options);
            rootInfo = info;
        }
        return (root, rootInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> DeserializeFromPipeCoreAsync(PipeReader reader, Type returnType, XmlExpandedName root,
        XmlTypeInfo? rootInfo, bool hasExplicitTypeInfo, XmlSerializerOptions options, XmlSerializerContext? context, CancellationToken cancellationToken,
        bool isUtf16Transcoded = false)
    {
        bool firstRead = true;
        Utf8XmlReaderState state = new(new Utf8XmlReaderOptions
        {
            Edition = options.XmlEdition,
            MaxDepth = options.MaxDepth,
            MaxAttributes = 256,
            MaxNameLength = 4096,
            ExpectUtf16Declaration = isUtf16Transcoded
        });
        StreamingDeserializer? deserializer = null;

        while (true)
        {
            ReadResult result;
            try
            {
                result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DecoderFallbackException ex) when (isUtf16Transcoded)
            {
                throw new XmlProcessingException("Invalid UTF-16 byte sequence.", ex);
            }
            ReadOnlySequence<byte> buffer = result.Buffer;
            if (result.IsCanceled)
            {
                reader.AdvanceTo(buffer.Start);
                throw new OperationCanceledException(cancellationToken);
            }

            if (firstRead)
            {
                // Auto-detect UTF-16LE / UTF-16BE BOM on first read (matches sync/stream UTF-16 BOM contract)
                // without synchronous I/O or any overhead on UTF-8 inputs.
                if (!isUtf16Transcoded)
                {
                    if (buffer.Length < 2 && !result.IsCompleted)
                    {
                        reader.AdvanceTo(buffer.Start, buffer.End);
                        continue;
                    }
                    if (buffer.Length >= 2 && TryDetectUtf16Bom(buffer, out Encoding? utf16Encoding))
                    {
                        reader.AdvanceTo(buffer.Start);
                        Stream transcoding = Encoding.CreateTranscodingStream(
                            reader.AsStream(leaveOpen: true), utf16Encoding!, Encoding.UTF8, leaveOpen: true);
                        var transcodedPipe = PipeReader.Create(transcoding, new StreamPipeReaderOptions(
                            bufferSize: options.DefaultBufferSize,
                            minimumReadSize: Math.Min(1024, options.DefaultBufferSize),
                            leaveOpen: true));
                        try
                        {
                            return await DeserializeFromPipeCoreAsync(
                                transcodedPipe, returnType, root, rootInfo, hasExplicitTypeInfo, options, context, cancellationToken, isUtf16Transcoded: true).ConfigureAwait(false);
                        }
                        finally
                        {
                            await transcodedPipe.CompleteAsync().ConfigureAwait(false);
                            await transcoding.DisposeAsync().ConfigureAwait(false);
                        }
                    }
                }

                // Contiguous single-segment fast path: when the entire UTF-8 payload arrives in one slab,
                // dispatch directly to zero-copy generated or reflection FastXmlReader with zero streaming state-machine overhead.
                if (!isUtf16Transcoded && result.IsCompleted && buffer.IsSingleSegment && !buffer.IsEmpty &&
                    buffer.FirstSpan.Length <= options.MaxCharactersInDocument &&
                    buffer.FirstSpan.Length <= options.MaxCharactersFromEntities)
                {
                    bool fastHandled = false;
                    object? fastValue = null;
                    try
                    {
                        if (context is not null && !hasExplicitTypeInfo)
                        {
                            fastHandled = context.TryDeserialize(returnType, buffer.FirstSpan, out fastValue);
                        }
                        if (!fastHandled)
                        {
                            fastHandled = Internal.ReflectionFastRead.TryDeserializeSpan(
                                buffer.FirstSpan, returnType, options, hasExplicitTypeInfo ? rootInfo : null, out fastValue);
                        }
                    }
                    catch
                    {
                        reader.AdvanceTo(buffer.Start);
                        throw;
                    }
                    if (fastHandled)
                    {
                        reader.AdvanceTo(buffer.End);
                        cancellationToken.ThrowIfCancellationRequested();
                        return fastValue;
                    }
                }
                firstRead = false;
            }

            deserializer ??= new StreamingDeserializer(returnType, root, rootInfo, hasExplicitTypeInfo ? rootInfo : null, options, isUtf16Transcoded);
            SequencePosition consumed;
            SequencePosition examined;
            try
            {
                ProcessStreamingBuffer(buffer, result.IsCompleted, ref state, deserializer, out consumed, out examined);
            }
            catch
            {
                reader.AdvanceTo(buffer.Start);
                throw;
            }

            reader.AdvanceTo(consumed, examined);
            if (result.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return deserializer.CompleteDocument();
            }
        }
    }

    private static bool TryDetectUtf16Bom(ReadOnlySequence<byte> buffer, out Encoding? encoding)
    {
        Span<byte> prefix = stackalloc byte[2];
        buffer.Slice(0, 2).CopyTo(prefix);
        if (prefix[0] == 0xFF && prefix[1] == 0xFE)
        {
            encoding = s_strictUtf16Le;
            return true;
        }
        if (prefix[0] == 0xFE && prefix[1] == 0xFF)
        {
            encoding = s_strictUtf16Be;
            return true;
        }
        encoding = null;
        return false;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static void ProcessStreamingBuffer(ReadOnlySequence<byte> buffer, bool isFinalBlock,
        ref Utf8XmlReaderState state, StreamingDeserializer deserializer,
        out SequencePosition consumed, out SequencePosition examined)
    {
        deserializer.BeginReaderPhase();
        var tokenReader = new Utf8XmlReader(buffer, isFinalBlock, state);
        try
        {
            while (tokenReader.Read())
            {
                deserializer.ProcessToken(ref tokenReader);
            }
        }
        catch (Exception ex) when (deserializer.InReaderPhase && ex is FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new XmlProcessingException(ex.Message, ex);
        }
        consumed = tokenReader.Position;
        examined = buffer.End;
        state = tokenReader.CurrentState;
        deserializer.AccountConsumedAndBuffered(buffer.Slice(0, consumed), buffer.Slice(consumed));
    }

    private sealed class StreamingDeserializer
    {
        private enum FrameKind : byte
        {
            Scalar,
            Object,
            Collection,
            Dictionary,
            DictionaryEntry,
            Skip
        }

        private readonly struct PendingAttr(string prefix, string localName, string fullName, string value)
        {
            public readonly string Prefix = prefix;
            public readonly string LocalName = localName;
            public readonly string FullName = fullName;
            public readonly string Value = value;
        }

        private sealed class ReadFrame
        {
            public FrameKind Kind;
            public Type TargetType = typeof(object);
            public XmlTypeInfo? TypeInfo;
            public CollectionShape? Collection;
            public object? Instance;
            public object?[]? Gathered;
            public List<int>? AssignmentOrder;
            public bool[]? Seen;
            public Dictionary<(string, string, XmlMemberKind), int>? Lookup;
            public XmlUnmappedMemberHandling Unmapped;
            public bool IsNil;
            public bool ParticipatingRoot;
            public bool IsOperationRoot;
            public bool PopulateExisting;
            public bool ParentIsUnwrappedItem;
            public int ParentPropertyIndex = -1;
            public Dictionary<int, (CollectionShape Shape, object Builder)>? UnwrappedBuilders;
            public string? CollectionItemName;
            public string? CollectionItemNamespace;
            public string? EntryKey;
            public bool EntryValueSeen;
            public int SkipDepth;
            public int TextStart;
            public bool CollectText;
        }

        private readonly Type _rootType;
        private readonly XmlExpandedName _rootName;
        private readonly XmlTypeInfo? _rootInfo;
        private readonly XmlTypeInfo? _explicitRootInfo;
        private readonly XmlSerializerOptions _options;
        private readonly bool _isUtf16Transcoded;
        private readonly List<ReadFrame> _stack = new(8);
        private readonly List<(string Prefix, string Uri)> _nsBindings = new(8);
        private readonly List<int> _nsScopeWatermarks = new(16);
        private readonly List<PendingAttr> _pendingAttrs = new(8);
        private readonly StringBuilder _textBuffer = new(64);
        private bool _hasPendingStart;
        private string _pendingPrefix = string.Empty;
        private string _pendingLocal = string.Empty;
        private string _pendingFull = string.Empty;
        private bool _rootStarted;
        private bool _rootCompleted;
        private object? _rootResult;
        private long _charCount;

        internal bool InReaderPhase { get; private set; }

        internal void BeginReaderPhase() => InReaderPhase = true;

        internal StreamingDeserializer(Type rootType, XmlExpandedName rootName, XmlTypeInfo? rootInfo, XmlTypeInfo? explicitRootInfo, XmlSerializerOptions options, bool isUtf16Transcoded = false)
        {
            _rootType = rootType;
            _rootName = rootName;
            _rootInfo = rootInfo;
            _explicitRootInfo = explicitRootInfo;
            _options = options;
            _isUtf16Transcoded = isUtf16Transcoded;
        }

        internal void AccountConsumedAndBuffered(ReadOnlySequence<byte> consumedSlice, ReadOnlySequence<byte> remainingSlice)
        {
            if (!consumedSlice.IsEmpty)
            {
                _charCount += CountUtf16CharsInUtf8(consumedSlice);
                if (_charCount > _options.MaxCharactersInDocument)
                    throw new XmlProcessingException("Document exceeds the maximum character limit.");
            }
            if (!remainingSlice.IsEmpty)
            {
                // Every UTF-8 byte sequence of length <= 3 produces at least 1 UTF-16 char (4-byte produces 2),
                // so remainingSlice.Length / 3 is a guaranteed lower bound on remaining UTF-16 chars, preventing
                // unbounded PipeReader buffering of unterminated tokens (e.g., megabyte comments).
                if (_charCount + (remainingSlice.Length / 3) > _options.MaxCharactersInDocument)
                    throw new XmlProcessingException("Document exceeds the maximum character limit.");
            }
        }

        private static long CountUtf16CharsInUtf8(ReadOnlySequence<byte> seq)
        {
            long chars = 0;
            foreach (ReadOnlyMemory<byte> segment in seq)
            {
                ReadOnlySpan<byte> span = segment.Span;
                for (int i = 0; i < span.Length; i++)
                {
                    byte b = span[i];
                    if ((b & 0xC0) != 0x80)
                        chars += b >= 0xF0 ? 2 : 1;
                }
            }
            return chars;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        internal void ProcessToken(ref Utf8XmlReader reader)
        {
            InReaderPhase = false;
            if (_charCount + (reader.BytesConsumed / 3) > _options.MaxCharactersInDocument)
                throw new XmlProcessingException("Document exceeds the maximum character limit.");

            XmlTokenType token = reader.TokenType;
            if (token == XmlTokenType.Attribute)
            {
                if (!_hasPendingStart)
                    throw new XmlProcessingException("Unexpected attribute outside start element.");
                InReaderPhase = true;
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                string full = prefix.Length == 0 ? local : reader.GetName();
                string val = reader.GetString();
                InReaderPhase = false;
                _pendingAttrs.Add(new PendingAttr(prefix, local, full, val));
                InReaderPhase = true;
                return;
            }

            if (_hasPendingStart)
            {
                FlushPendingStartElement();
            }

            switch (token)
            {
                case XmlTokenType.XmlDeclaration:
                    if (_rootStarted || _rootCompleted)
                        throw new XmlProcessingException("XML declaration is only permitted at the start of the document.");
                    if (!IsByteReaderDeclarationCompatible(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan, _isUtf16Transcoded))
                        throw new XmlProcessingException("Unsupported XML declaration version or encoding.");
                    break;

                case XmlTokenType.StartElement:
                    if (_rootCompleted)
                        throw new XmlProcessingException("Content after the root element.");
                    InReaderPhase = true;
                    _pendingPrefix = reader.GetPrefix();
                    _pendingLocal = reader.GetLocalName();
                    _pendingFull = _pendingPrefix.Length == 0 ? _pendingLocal : reader.GetName();
                    InReaderPhase = false;
                    _pendingAttrs.Clear();
                    _hasPendingStart = true;
                    break;

                case XmlTokenType.EndElement:
                    HandleEndElement();
                    break;

                case XmlTokenType.Text:
                case XmlTokenType.CData:
                case XmlTokenType.Whitespace:
                    HandleTextToken(ref reader, token);
                    break;

                case XmlTokenType.Comment:
                case XmlTokenType.ProcessingInstruction:
                    break;
            }
            InReaderPhase = true;
        }

        internal object? CompleteDocument()
        {
            if (_hasPendingStart || _stack.Count != 0 || !_rootCompleted)
                throw new XmlProcessingException("Unexpected end of XML.");
            return _rootResult;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void FlushPendingStartElement()
        {
            _hasPendingStart = false;
            _nsScopeWatermarks.Add(_nsBindings.Count);

            // First pass: register xmlns declarations in this element's scope.
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttr attr = _pendingAttrs[i];
                if (attr.Prefix.Length == 0 && string.Equals(attr.LocalName, "xmlns", StringComparison.Ordinal))
                {
                    if (string.Equals(attr.Value, XmlNamespace, StringComparison.Ordinal) ||
                        string.Equals(attr.Value, Xmlns, StringComparison.Ordinal))
                        throw new XmlProcessingException("Reserved namespace URI cannot be bound to the default namespace.");
                    _nsBindings.Add((string.Empty, attr.Value));
                }
                else if (string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal))
                {
                    if (string.Equals(attr.LocalName, "xmlns", StringComparison.Ordinal))
                        throw new XmlProcessingException("The 'xmlns' prefix is reserved and cannot be declared.");
                    if (string.Equals(attr.LocalName, "xml", StringComparison.Ordinal))
                    {
                        if (!string.Equals(attr.Value, XmlNamespace, StringComparison.Ordinal))
                            throw new XmlProcessingException("The 'xml' prefix is reserved for the XML namespace.");
                    }
                    else
                    {
                        if (string.Equals(attr.Value, XmlNamespace, StringComparison.Ordinal) ||
                            string.Equals(attr.Value, Xmlns, StringComparison.Ordinal))
                            throw new XmlProcessingException("Reserved namespace URI cannot be bound to this prefix.");
                        if (attr.Value.Length == 0)
                            throw new XmlProcessingException("Prefix unbinding is not allowed in XML 1.0.");
                    }
                    _nsBindings.Add((attr.LocalName, attr.Value));
                }
            }

            if (string.Equals(_pendingPrefix, "xmlns", StringComparison.Ordinal))
                throw new XmlProcessingException("Element names must not have the reserved 'xmlns' prefix.");

            string elemNs = ResolveElementNamespace(_pendingPrefix);

            // Always validate attribute prefixes and duplicate expanded attribute names (even on skipped/ignored elements).
            if (_pendingAttrs.Count > 0)
            {
                ValidateAttributesAndPrefixes();
            }

            // If we're currently skipping an unmapped/ignored subtree, just increment skip depth.
            if (_stack.Count > 0 && _stack[^1].Kind == FrameKind.Skip)
            {
                _stack[^1].SkipDepth++;
                return;
            }

            // Nil elements may not contain child elements.
            if (_stack.Count > 0 && _stack[^1].IsNil)
                throw new XmlProcessingException("A nil element must not contain child elements.");

            if (!_rootStarted)
            {
                _rootStarted = true;
                if (!string.Equals(_pendingLocal, _rootName.Name, StringComparison.Ordinal) ||
                    !string.Equals(elemNs, _rootName.Namespace, StringComparison.Ordinal))
                    throw new XmlProcessingException($"Expected root '{{{_rootName.Namespace}}}{_rootName.Name}'.");

                PushElementFrame(_rootType, _rootInfo, elemNs, isOperationRoot: true, parentPropertyIndex: -1,
                    existingCollection: null, populateExisting: false, itemName: null, itemNs: null);
                return;
            }

            ReadFrame parent = _stack[^1];
            switch (parent.Kind)
            {
                case FrameKind.Scalar:
                    throw new XmlProcessingException("A scalar element cannot contain child elements.");

                case FrameKind.Object:
                    HandleObjectChildStart(parent, _pendingLocal, elemNs, _pendingFull);
                    break;

                case FrameKind.Collection:
                    HandleCollectionItemStart(parent, _pendingLocal, elemNs);
                    break;

                case FrameKind.Dictionary:
                    HandleDictionaryEntryStart(parent, _pendingLocal, elemNs);
                    break;

                case FrameKind.DictionaryEntry:
                    HandleDictionaryValueStart(parent, _pendingLocal, elemNs);
                    break;
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleObjectChildStart(ReadFrame parent, string local, string ns, string full)
        {
            if (parent.Lookup!.TryGetValue((local, ns, XmlMemberKind.Element), out int index))
            {
                XmlPropertyInfo p = parent.TypeInfo!.Properties[index];
                if (p.IsUnwrappedCollection)
                {
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        parent.Seen![index] = true;
                        _stack.Add(new ReadFrame { Kind = FrameKind.Skip, SkipDepth = 1 });
                        return;
                    }
                    CollectionShape shape = _options.GetCollection(p.PropertyType);
                    if (shape.ItemType is null || shape.IsDictionary)
                        throw new NotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                    parent.UnwrappedBuilders ??= new Dictionary<int, (CollectionShape, object)>();
                    if (!parent.UnwrappedBuilders.ContainsKey(index))
                    {
                        object builder;
                        if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                        {
                            if (parent.Gathered is not null)
                                throw new NotSupportedException("Populate cannot use gathered creation.");
                            builder = p.Get(parent.Instance!) ?? throw new NotSupportedException("Populate requires an existing collection instance.");
                        }
                        else
                        {
                            builder = shape.Create!();
                        }
                        parent.UnwrappedBuilders[index] = (shape, builder);
                    }
                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) parent.Seen![index] = true;
                    PushElementFrame(shape.ItemType, rootInfo: _explicitRootInfo, elemNs: ns, isOperationRoot: false, parentPropertyIndex: index,
                        existingCollection: null, populateExisting: false, itemName: null, itemNs: null, parentIsUnwrappedItem: true);
                    return;
                }
                if (parent.Seen![index])
                    throw new XmlProcessingException($"Duplicate member '{full}'.");
                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                {
                    parent.Seen[index] = true;
                    _stack.Add(new ReadFrame { Kind = FrameKind.Skip, SkipDepth = 1 });
                    return;
                }
                if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                {
                    if (parent.Gathered is not null)
                        throw new NotSupportedException("Populate cannot use gathered creation.");
                    if (optionsFindConverter(p.PropertyType))
                        throw new NotSupportedException("Populate cannot bypass a selected list converter.");
                    string? nilAttr = FindAttribute("nil", Xsi);
                    if (nilAttr is not null && Scalar.ParseBoolean(nilAttr))
                        throw new XmlProcessingException("Populate does not accept nil.");
                    object? target = p.Get(parent.Instance!);
                    if (target is null || target.GetType() != typeof(List<int>))
                        throw new NotSupportedException("Populate requires an existing exact List<int>.");
                    string? popItemName = p.CollectionItemName ?? (_options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                    string? popItemNs = p.CollectionItemNamespace ?? (_options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                    parent.Seen[index] = true;
                    PushElementFrame(typeof(List<int>), rootInfo: _explicitRootInfo, elemNs: ns, isOperationRoot: false, parentPropertyIndex: -1,
                        existingCollection: target, populateExisting: true, itemName: popItemName, itemNs: popItemNs);
                    return;
                }
                string? itemName = p.CollectionItemName ?? (_options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                string? itemNs = p.CollectionItemNamespace ?? (_options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                PushElementFrame(p.PropertyType, rootInfo: _explicitRootInfo, elemNs: ns, isOperationRoot: false, parentPropertyIndex: index,
                    existingCollection: null, populateExisting: false, itemName: itemName, itemNs: itemNs);
                return;
            }

            if (parent.Unmapped == XmlUnmappedMemberHandling.Disallow)
                throw new XmlProcessingException($"Unmapped XML member '{{{ns}}}{local}'.");
            _stack.Add(new ReadFrame { Kind = FrameKind.Skip, SkipDepth = 1 });

            bool optionsFindConverter(Type t) => _options.FindConverter(t) is not null;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleCollectionItemStart(ReadFrame parent, string local, string ns)
        {
            string expectedItemName = parent.CollectionItemName ?? "Item";
            string expectedItemNs = parent.CollectionItemNamespace ?? string.Empty;
            if (!string.Equals(local, expectedItemName, StringComparison.Ordinal) ||
                !string.Equals(ns, expectedItemNs, StringComparison.Ordinal))
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    throw new XmlProcessingException($"Unmapped XML member '{{{ns}}}{local}'.");
                _stack.Add(new ReadFrame { Kind = FrameKind.Skip, SkipDepth = 1 });
                return;
            }
            PushElementFrame(parent.Collection!.ItemType!, rootInfo: _explicitRootInfo, elemNs: ns, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemName: null, itemNs: null);
        }

        private void HandleDictionaryEntryStart(ReadFrame parent, string local, string ns)
        {
            if (!string.Equals(local, "Entry", StringComparison.Ordinal) || ns.Length != 0)
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    throw new XmlProcessingException($"Unmapped XML member '{{{ns}}}{local}'.");
                _stack.Add(new ReadFrame { Kind = FrameKind.Skip, SkipDepth = 1 });
                return;
            }
            string key = FindAttribute("key", string.Empty) ?? throw new XmlProcessingException("A dictionary entry needs a key attribute.");
            ValidateSimpleAttributes(allowKey: true, allowNil: false);
            var dictionary = (IDictionary)parent.Instance!;
            if (dictionary.Contains(key))
                throw new XmlProcessingException($"Duplicate dictionary key '{key}'.");
            _stack.Add(new ReadFrame
            {
                Kind = FrameKind.DictionaryEntry,
                TargetType = parent.Collection!.ItemType!,
                EntryKey = key
            });
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleDictionaryValueStart(ReadFrame parent, string local, string ns)
        {
            if (parent.EntryValueSeen || !string.Equals(local, "Value", StringComparison.Ordinal) || ns.Length != 0)
                throw new XmlProcessingException("A dictionary entry needs one Value element.");
            parent.EntryValueSeen = true;
            PushElementFrame(parent.TargetType, rootInfo: _explicitRootInfo, elemNs: ns, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemName: null, itemNs: null);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void PushElementFrame(Type type, XmlTypeInfo? rootInfo, string elemNs, bool isOperationRoot, int parentPropertyIndex,
            object? existingCollection, bool populateExisting, string? itemName, string? itemNs, bool parentIsUnwrappedItem = false)
        {
            if (_options.FindConverter(type) is not null)
                throw new NotSupportedException("Asynchronous reading does not support custom converters.");

            string? nilAttr = FindAttribute("nil", Xsi);
            bool isNil = nilAttr is not null && Scalar.ParseBoolean(nilAttr);

            bool participatingRoot = false;
            XmlTypeInfo? selectedInfo = null;
            if (isOperationRoot && rootInfo?.PolymorphicBase is not null)
            {
                string discNs = GetDiscriminatorNamespace(_options);
                string? token = FindAttribute("type", discNs);
                XmlTypeInfo selected = rootInfo.PolymorphicBase;
                if (token is not null)
                {
                    if (isNil)
                        throw new XmlProcessingException("A nil root cannot carry a discriminator.");
                    selected = ResolveStreamingDiscriminator(rootInfo, token, elemNs);
                }
                else if (!isNil && selected.Type.IsAbstract)
                {
                    throw new XmlProcessingException("An abstract root requires a discriminator.");
                }
                ValidatePolymorphicConverter(_options, selected);
                selectedInfo = selected;
                type = selected.Type;
                participatingRoot = true;
            }

            if (isNil)
            {
                if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                    throw new XmlProcessingException($"Null cannot represent '{type}'.");
                if (!participatingRoot && _options.UseXsiTypeDiscriminator && FindAttribute("type", Xsi) is not null)
                    throw new XmlProcessingException("A nil element cannot carry a discriminator.");
                ValidateSimpleAttributes(allowKey: false, allowNil: true);
                _stack.Add(new ReadFrame
                {
                    Kind = FrameKind.Scalar,
                    TargetType = type,
                    IsNil = true,
                    ParentPropertyIndex = parentPropertyIndex,
                    ParentIsUnwrappedItem = parentIsUnwrappedItem,
                    IsOperationRoot = isOperationRoot
                });
                return;
            }

            if (Scalar.IsSupported(type))
            {
                ValidateSimpleAttributes(allowKey: false, allowNil: true);
                _stack.Add(new ReadFrame
                {
                    Kind = FrameKind.Scalar,
                    TargetType = type,
                    ParentPropertyIndex = parentPropertyIndex,
                    ParentIsUnwrappedItem = parentIsUnwrappedItem,
                    IsOperationRoot = isOperationRoot,
                    CollectText = true,
                    TextStart = _textBuffer.Length
                });
                return;
            }

            CollectionShape shape = _options.GetCollection(type);
            if (shape.ItemType is not null)
            {
                ValidateSimpleAttributes(allowKey: false, allowNil: true);
                object target = existingCollection ?? shape.Create!();
                _stack.Add(new ReadFrame
                {
                    Kind = shape.IsDictionary ? FrameKind.Dictionary : FrameKind.Collection,
                    TargetType = type,
                    Collection = shape,
                    Instance = target,
                    ParentPropertyIndex = parentPropertyIndex,
                    ParentIsUnwrappedItem = parentIsUnwrappedItem,
                    IsOperationRoot = isOperationRoot,
                    PopulateExisting = populateExisting,
                    CollectionItemName = itemName,
                    CollectionItemNamespace = itemNs
                });
                return;
            }

            if (!participatingRoot && _options.UseXsiTypeDiscriminator && type != typeof(object))
            {
                string? token = FindAttribute("type", Xsi);
                if (token is not null || type.IsAbstract)
                {
                    XmlTypeInfo polyCandidate = rootInfo is not null && rootInfo.Type == type ? rootInfo : _options.GetTypeInfoCore(type);
                    if (polyCandidate.PolymorphicBase is not null)
                    {
                        XmlTypeInfo selected = token is not null
                            ? ResolveStreamingDiscriminator(polyCandidate, token, elemNs)
                            : throw new XmlProcessingException("An abstract element requires a discriminator.");
                        ValidatePolymorphicConverter(_options, selected);
                        selectedInfo = selected;
                        type = selected.Type;
                        participatingRoot = true;
                    }
                    else if (token is not null && !MatchesStreamingExpandedDiscriminator(token, polyCandidate.RootName, elemNs))
                    {
                        throw new XmlProcessingException("Unknown root discriminator.");
                    }
                }
            }

            XmlTypeInfo info = selectedInfo ?? ResolveTypeInfo(type, _options, rootInfo);
            VerifySelectedEditionMemberNames(info, _options);

            if (info.ConstructorParameterIndices is not null && !isOperationRoot)
                throw new NotSupportedException("Parameterized creation is supported only for the selected document root.");

            foreach (XmlPropertyInfo prop in info.Properties)
            {
                if (prop.ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                    _options.FindConverter(prop.PropertyType) is not null)
                    throw new NotSupportedException("Populate cannot bypass a selected list converter.");
            }

            var lookup = _options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
            XmlUnmappedMemberHandling unmapped = info.UnmappedMemberHandling ?? _options.UnmappedMemberHandling;
            object? instance = null;
            object?[]? gathered = null;
            List<int>? assignmentOrder = null;
            if (info.ConstructorParameterIndices is not null)
            {
                gathered = new object?[info.Properties.Count];
                assignmentOrder = new List<int>(info.Properties.Count);
            }
            else
            {
                instance = info.CreateObject?.Invoke() ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
                if (participatingRoot ? instance.GetType() != type : !type.IsInstanceOfType(instance))
                    throw new InvalidOperationException("Contract factory produced a different type.");
                info.OnDeserializing?.Invoke(instance);
            }

            bool[] seen = new bool[info.Properties.Count];
            BindObjectAttributes(info, lookup, unmapped, participatingRoot, instance, seen, gathered, assignmentOrder);

            _stack.Add(new ReadFrame
            {
                Kind = FrameKind.Object,
                TargetType = type,
                TypeInfo = info,
                Instance = instance,
                Gathered = gathered,
                AssignmentOrder = assignmentOrder,
                Seen = seen,
                Lookup = lookup,
                Unmapped = unmapped,
                ParticipatingRoot = participatingRoot,
                IsOperationRoot = isOperationRoot,
                ParentPropertyIndex = parentPropertyIndex,
                ParentIsUnwrappedItem = parentIsUnwrappedItem,
                CollectText = info.TextIndex >= 0,
                TextStart = _textBuffer.Length
            });
        }

        private void BindObjectAttributes(XmlTypeInfo info, Dictionary<(string, string, XmlMemberKind), int> lookup,
            XmlUnmappedMemberHandling unmapped, bool participatingRoot, object? instance, bool[] seen,
            object?[]? gathered, List<int>? assignmentOrder)
        {
            string discNs = GetDiscriminatorNamespace(_options);
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttr attr = _pendingAttrs[i];
                if (IsXmlnsDeclaration(attr)) continue;
                string attrNs = ResolveAttributeNamespace(attr.Prefix);
                if (string.Equals(attrNs, Xsi, StringComparison.Ordinal) && string.Equals(attr.LocalName, "nil", StringComparison.Ordinal))
                    continue;
                if (participatingRoot && string.Equals(attrNs, discNs, StringComparison.Ordinal) && string.Equals(attr.LocalName, "type", StringComparison.Ordinal))
                    continue;
                if (lookup.TryGetValue((attr.LocalName, attrNs, XmlMemberKind.Attribute), out int index))
                {
                    XmlPropertyInfo p = info.Properties[index];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        if (seen[index]) throw new XmlProcessingException($"Duplicate member '{attr.FullName}'.");
                        seen[index] = true;
                    }
                    else
                    {
                        AssignStreaming(instance, p, Scalar.Parse(attr.Value, p.PropertyType), seen, index, gathered, assignmentOrder);
                    }
                }
                else if (_options.UseXsiTypeDiscriminator && string.Equals(attrNs, Xsi, StringComparison.Ordinal) && string.Equals(attr.LocalName, "type", StringComparison.Ordinal))
                {
                    continue;
                }
                else if (unmapped == XmlUnmappedMemberHandling.Disallow)
                {
                    throw new XmlProcessingException($"Unmapped XML member '{{{attrNs}}}{attr.LocalName}'.");
                }
            }
        }

        private void HandleTextToken(ref Utf8XmlReader reader, XmlTokenType token)
        {
            if (_stack.Count == 0)
            {
                if (token != XmlTokenType.Whitespace)
                    throw new XmlProcessingException("Only whitespace is allowed outside the document element.");
                return;
            }

            ReadFrame top = _stack[^1];
            if (top.Kind == FrameKind.Skip) return;

            if (top.IsNil)
            {
                if (token != XmlTokenType.Whitespace)
                {
                    InReaderPhase = true;
                    string s = reader.GetString();
                    InReaderPhase = false;
                    if (!IsXmlWhitespaceOrEmpty(s))
                        throw new XmlProcessingException("A nil element must not contain text.");
                }
                return;
            }

            if (top.CollectText)
            {
                InReaderPhase = true;
                string s = reader.GetString();
                InReaderPhase = false;
                _textBuffer.Append(s);
                return;
            }

            if (token != XmlTokenType.Whitespace)
            {
                InReaderPhase = true;
                string s = reader.GetString();
                InReaderPhase = false;
                if (!IsXmlWhitespaceOrEmpty(s))
                    throw new XmlProcessingException("Unexpected text in an object element.");
            }
        }

        private void HandleEndElement()
        {
            // Pop namespace scope for the closing element.
            if (_nsScopeWatermarks.Count == 0)
                throw new XmlProcessingException("Unexpected end element.");
            int watermark = _nsScopeWatermarks[^1];
            _nsScopeWatermarks.RemoveAt(_nsScopeWatermarks.Count - 1);
            if (_nsBindings.Count > watermark)
                _nsBindings.RemoveRange(watermark, _nsBindings.Count - watermark);

            if (_stack.Count == 0)
                throw new XmlProcessingException("Unexpected end element.");

            ReadFrame frame = _stack[^1];
            if (frame.Kind == FrameKind.Skip)
            {
                frame.SkipDepth--;
                if (frame.SkipDepth == 0)
                    _stack.RemoveAt(_stack.Count - 1);
                return;
            }

            _stack.RemoveAt(_stack.Count - 1);
            object? completedValue = CompleteFrame(frame);

            if (_stack.Count == 0)
            {
                _rootCompleted = true;
                _rootResult = completedValue;
                return;
            }

            ReadFrame parent = _stack[^1];
            switch (parent.Kind)
            {
                case FrameKind.Object:
                    if (frame.ParentIsUnwrappedItem && frame.ParentPropertyIndex >= 0)
                    {
                        var (shape, builder) = parent.UnwrappedBuilders![frame.ParentPropertyIndex];
                        if (shape.Add is { } addUnwrapped) addUnwrapped(builder, completedValue);
                        else ((IList)builder).Add(completedValue);
                    }
                    else if (!frame.PopulateExisting && frame.ParentPropertyIndex >= 0)
                    {
                        XmlPropertyInfo p = parent.TypeInfo!.Properties[frame.ParentPropertyIndex];
                        AssignStreaming(parent.Instance, p, completedValue, parent.Seen!, frame.ParentPropertyIndex, parent.Gathered, parent.AssignmentOrder);
                    }
                    break;

                case FrameKind.Collection:
                    if (parent.Collection!.Add is { } add) add(parent.Instance!, completedValue);
                    else ((IList)parent.Instance!).Add(completedValue);
                    break;

                case FrameKind.DictionaryEntry:
                    // DictionaryEntry is immediately inside a Dictionary frame.
                    if (_stack.Count < 2 || _stack[^2].Kind != FrameKind.Dictionary)
                        throw new XmlProcessingException("Malformed dictionary entry.");
                    ((IDictionary)_stack[^2].Instance!).Add(parent.EntryKey!, completedValue);
                    break;
            }
        }

        private object? CompleteFrame(ReadFrame frame)
        {
            switch (frame.Kind)
            {
                case FrameKind.Scalar:
                    if (frame.IsNil) return null;
                    string text = ExtractFrameText(frame.TextStart);
                    return Scalar.Parse(text, frame.TargetType);

                case FrameKind.Object:
                    return CompleteObjectFrame(frame);

                case FrameKind.Collection:
                case FrameKind.Dictionary:
                    return frame.Collection!.Complete is { } complete ? complete(frame.Instance!) : frame.Instance;

                case FrameKind.DictionaryEntry:
                    if (!frame.EntryValueSeen)
                        throw new XmlProcessingException("A dictionary entry needs one Value element.");
                    return null;

                default:
                    return null;
            }
        }

        private object CompleteObjectFrame(ReadFrame frame)
        {
            XmlTypeInfo info = frame.TypeInfo!;
            bool[] seen = frame.Seen!;
            if (frame.UnwrappedBuilders is not null)
            {
                foreach (var (index, (shape, builder)) in frame.UnwrappedBuilders)
                {
                    XmlPropertyInfo up = info.Properties[index];
                    if (up.ObjectCreationHandling == XmlObjectCreationHandling.Populate) continue;
                    object finalized = shape.Complete is { } complete ? complete(builder) : builder;
                    AssignStreaming(frame.Instance, up, finalized, seen, index, frame.Gathered, frame.AssignmentOrder);
                }
            }

            if (info.TextIndex >= 0)
            {
                string contentText = ExtractFrameText(frame.TextStart);
                XmlPropertyInfo tp = info.Properties[info.TextIndex];
                object? content = contentText.Length == 0 && Nullable.GetUnderlyingType(tp.PropertyType) is not null
                    ? null : Scalar.Parse(contentText, tp.PropertyType);
                AssignStreaming(frame.Instance, tp, content, seen, info.TextIndex, frame.Gathered, frame.AssignmentOrder);
            }

            for (int i = 0; i < seen.Length; i++)
            {
                if (info.Properties[i].IsRequired && !seen[i])
                    throw new XmlProcessingException($"Required member '{info.Properties[i].Name}' is missing.");
            }
            if (_options.RespectRequiredConstructorParameters)
            {
                foreach (int index in info.RequiredConstructorParameterIndices)
                {
                    if (!seen[index])
                        throw new XmlProcessingException($"Required constructor parameter member '{info.Properties[index].Name}' is missing.");
                }
            }

            object? value = frame.Instance;
            if (frame.Gathered is not null)
            {
                int[] indices = info.ConstructorParameterIndices!;
                object?[] arguments = new object?[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                    arguments[i] = seen[indices[i]] ? frame.Gathered[indices[i]] : info.ConstructorParameterDefaults[i];
                value = info.CreateObjectWithArgs!(arguments);
                if (value is null || !frame.TargetType.IsInstanceOfType(value))
                    throw new InvalidOperationException("Contract factory produced a null or different type.");
                info.OnDeserializing?.Invoke(value);
                foreach (int index in frame.AssignmentOrder!)
                {
                    if (!indices.Contains(index))
                        info.Properties[index].Set!(value, frame.Gathered[index]);
                }
            }
            info.OnDeserialized?.Invoke(value!);
            return value!;
        }

        private void AssignStreaming(object? target, XmlPropertyInfo property, object? value,
            bool[] seen, int index, object?[]? gathered, List<int>? assignmentOrder)
        {
            if (seen[index])
                throw new XmlProcessingException($"Duplicate member '{property.Name}'.");
            if (value is null && _options.RespectNullableAnnotations && !property.IsSetNullable)
                throw new XmlProcessingException($"Member '{property.Name}' does not allow a null input.");
            if (gathered is not null)
            {
                gathered[index] = value;
                assignmentOrder!.Add(index);
                seen[index] = true;
                return;
            }
            if (property.Set is null)
                throw new NotSupportedException($"'{property.Name}' has no public setter; populate semantics are not yet supported.");
            property.Set(target!, value);
            seen[index] = true;
        }

        private string ExtractFrameText(int start)
        {
            int len = _textBuffer.Length - start;
            if (len <= 0) return string.Empty;
            string result = _textBuffer.ToString(start, len);
            _textBuffer.Length = start;
            return result;
        }

        private XmlTypeInfo ResolveStreamingDiscriminator(XmlTypeInfo polyInfo, string token, string elemNs)
        {
            if (token.Length == 0 || polyInfo.DerivedTypes is null)
                throw new XmlProcessingException("Unknown root discriminator.");
            if (!_options.UseXsiTypeDiscriminator)
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(token);
                if (!polyInfo.DerivedTypes.TryGetValue(token, out XmlTypeInfo? selected))
                    throw new XmlProcessingException("Unknown root discriminator.");
                return selected;
            }
            string local = token;
            string? ns = null;
            int colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                if (colon == 0 || colon == token.Length - 1)
                    throw new XmlProcessingException("Unknown root discriminator.");
                string prefix = token[..colon];
                local = token[(colon + 1)..];
                Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
                ns = TryLookupNamespace(prefix) ?? throw new XmlProcessingException("Unknown root discriminator.");
            }
            else
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            }
            if (polyInfo.DerivedTypes.TryGetValue(local, out XmlTypeInfo? derived) &&
                (ns is null || derived.RootName.Namespace.Length == 0 ||
                 string.Equals(ns, derived.RootName.Namespace, StringComparison.Ordinal) ||
                 string.Equals(ns, elemNs, StringComparison.Ordinal)))
                return derived;
            XmlTypeInfo baseInfo = polyInfo.PolymorphicBase!;
            if (!baseInfo.Type.IsAbstract && string.Equals(local, baseInfo.RootName.Name, StringComparison.Ordinal) &&
                (ns is null || baseInfo.RootName.Namespace.Length == 0 ||
                 string.Equals(ns, baseInfo.RootName.Namespace, StringComparison.Ordinal) ||
                 string.Equals(ns, elemNs, StringComparison.Ordinal)))
                return baseInfo;
            throw new XmlProcessingException("Unknown root discriminator.");
        }

        private bool MatchesStreamingExpandedDiscriminator(string token, XmlExpandedName target, string elemNs)
        {
            if (token.Length == 0) return false;
            string local = token;
            string? ns = null;
            int colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                if (colon == 0 || colon == token.Length - 1) return false;
                string prefix = token[..colon];
                local = token[(colon + 1)..];
                Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
                ns = TryLookupNamespace(prefix);
                if (ns is null) return false;
            }
            else
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            }
            return string.Equals(local, target.Name, StringComparison.Ordinal) &&
                   (ns is null || target.Namespace.Length == 0 ||
                    string.Equals(ns, target.Namespace, StringComparison.Ordinal) ||
                    string.Equals(ns, elemNs, StringComparison.Ordinal));
        }

        private string? TryLookupNamespace(string prefix)
        {
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
                return XmlNamespace;
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_nsBindings[i].Prefix, prefix, StringComparison.Ordinal))
                    return _nsBindings[i].Uri;
            }
            return null;
        }

        private void ValidateSimpleAttributes(bool allowKey, bool allowNil)
        {
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttr attr = _pendingAttrs[i];
                if (IsXmlnsDeclaration(attr)) continue;
                string attrNs = ResolveAttributeNamespace(attr.Prefix);
                if (string.Equals(attrNs, Xsi, StringComparison.Ordinal) && string.Equals(attr.LocalName, "nil", StringComparison.Ordinal))
                {
                    if (!allowNil)
                        throw new XmlProcessingException("The xsi:nil attribute is not supported on this element.");
                    continue;
                }
                if (allowKey && attrNs.Length == 0 && string.Equals(attr.LocalName, "key", StringComparison.Ordinal))
                    continue;
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    throw new XmlProcessingException($"Unmapped XML member '{{{attrNs}}}{attr.LocalName}'.");
            }
        }

        private void ValidateAttributesAndPrefixes()
        {
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttr a = _pendingAttrs[i];
                if (IsXmlnsDeclaration(a)) continue;
                string aNs = ResolveAttributeNamespace(a.Prefix);
                for (int j = i + 1; j < _pendingAttrs.Count; j++)
                {
                    PendingAttr b = _pendingAttrs[j];
                    if (IsXmlnsDeclaration(b)) continue;
                    string bNs = ResolveAttributeNamespace(b.Prefix);
                    if (string.Equals(a.LocalName, b.LocalName, StringComparison.Ordinal) &&
                        string.Equals(aNs, bNs, StringComparison.Ordinal))
                        throw new XmlProcessingException($"Duplicate expanded attribute '{{{aNs}}}{a.LocalName}'.");
                }
            }
        }

        private string? FindAttribute(string localName, string nsUri)
        {
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttr attr = _pendingAttrs[i];
                if (IsXmlnsDeclaration(attr)) continue;
                if (string.Equals(attr.LocalName, localName, StringComparison.Ordinal) &&
                    string.Equals(ResolveAttributeNamespace(attr.Prefix), nsUri, StringComparison.Ordinal))
                    return attr.Value;
            }
            return null;
        }

        private static bool IsXmlnsDeclaration(PendingAttr attr) =>
            (attr.Prefix.Length == 0 && string.Equals(attr.LocalName, "xmlns", StringComparison.Ordinal)) ||
            string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal);

        private string ResolveElementNamespace(string prefix)
        {
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
                return XmlNamespace;
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_nsBindings[i].Prefix, prefix, StringComparison.Ordinal))
                    return _nsBindings[i].Uri;
            }
            if (prefix.Length == 0) return string.Empty;
            throw new XmlProcessingException($"Unrecognized namespace prefix: '{prefix}'.");
        }

        private string ResolveAttributeNamespace(string prefix)
        {
            if (prefix.Length == 0) return string.Empty;
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
                return XmlNamespace;
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
                return Xmlns;
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_nsBindings[i].Prefix, prefix, StringComparison.Ordinal))
                    return _nsBindings[i].Uri;
            }
            throw new XmlProcessingException($"Unrecognized namespace prefix: '{prefix}'.");
        }
    }
}
