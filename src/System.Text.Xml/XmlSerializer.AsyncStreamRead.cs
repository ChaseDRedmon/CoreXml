using System.Buffers;
using System.Buffers.Text;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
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
            ThrowHelper.ThrowNotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        if (options.FindConverter(returnType) is not null)
            ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
        ValidateRootContract(options, rootInfo);
        XmlExpandedName root = RootName(returnType, options, ref rootInfo);
        VerifySelectedEditionName(root.Name, options);
        if (string.Equals(root.Namespace, Xmlns, StringComparison.Ordinal))
            ThrowHelper.ThrowNotSupportedException("The reserved xmlns name cannot be an asynchronous root.");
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
        try
        {
            while (true)
            {
                ReadResult result = default;
                try
                {
                    result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (isUtf16Transcoded)
                {
                    ThrowHelper.ThrowXmlProcessingException("Invalid UTF-16 byte sequence.", ex);
                }
                ReadOnlySequence<byte> buffer = result.Buffer;
                if (result.IsCanceled)
                {
                    reader.AdvanceTo(buffer.Start);
                    ThrowHelper.ThrowOperationCanceledException(cancellationToken);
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
                        (buffer.FirstSpan.Length <= options.MaxCharactersFromEntities || buffer.FirstSpan.IndexOf((byte)'&') < 0))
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
        finally
        {
            deserializer?.Dispose();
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
            ThrowHelper.ThrowXmlProcessingException(ex.Message, ex);
        }
        consumed = tokenReader.Position;
        examined = buffer.End;
        state = tokenReader.CurrentState;
        deserializer.AccountConsumedAndBuffered(buffer.Slice(0, consumed), buffer.Slice(consumed));
    }

    private sealed class StreamingReadPlan
    {
        public enum Kind : byte
        {
            Scalar,
            Collection,
            Dictionary,
            Object,
            UnsupportedConverter
        }

        public readonly Kind PlanKind;
        public readonly Type Type;
        public readonly bool IsNonNullableValueType;
        public readonly bool IsByteArrayLike;
        public readonly CollectionShape? Collection;
        public readonly XmlTypeInfo? TypeInfo;
        public readonly Utf8MemberLookup? Utf8Members;
        public readonly XmlUnmappedMemberHandling Unmapped;
        public readonly bool HasTextByteArray;
        public readonly StreamingPropertyPlan[]? Properties;

        public StreamingReadPlan(Kind kind, Type type, CollectionShape? collection, XmlTypeInfo? typeInfo,
            Utf8MemberLookup? utf8Members, XmlUnmappedMemberHandling unmapped, StreamingPropertyPlan[]? properties)
        {
            PlanKind = kind;
            Type = type;
            IsNonNullableValueType = type.IsValueType && Nullable.GetUnderlyingType(type) is null;
            IsByteArrayLike = IsByteArrayType(type);
            Collection = collection;
            TypeInfo = typeInfo;
            Utf8Members = utf8Members;
            Unmapped = unmapped;
            HasTextByteArray = typeInfo is not null && typeInfo.TextIndex >= 0 && IsByteArrayType(typeInfo.PropertyArray[typeInfo.TextIndex].PropertyType);
            Properties = properties;
        }

        internal static bool IsByteArrayType(Type type)
        {
            Type actual = Nullable.GetUnderlyingType(type) ?? type;
            return actual == typeof(byte[]) || actual == typeof(Memory<byte>) || actual == typeof(ReadOnlyMemory<byte>);
        }
    }

    private struct StreamingPropertyPlan
    {
        public StreamingReadPlan? ChildPlan;
        public StreamingReadPlan? UnwrappedItemPlan;
        public CollectionShape? UnwrappedShape;
        public byte[]? CollectionItemNameUtf8;
        public byte[]? CollectionItemNsUtf8;
    }

    private sealed class StreamingDeserializer : IDisposable
    {
        private static readonly object s_boxedTrue = true;
        private static readonly object s_boxedFalse = false;
        private static readonly byte[] s_xmlNamespaceUtf8 = Encoding.UTF8.GetBytes(XmlNamespace);
        private static readonly byte[] s_xmlnsUtf8 = Encoding.UTF8.GetBytes(Xmlns);
        private static readonly byte[] s_xsiUtf8 = Encoding.UTF8.GetBytes(Xsi);
        private static readonly byte[] s_defaultItemUtf8 = "Item"u8.ToArray();

        private enum FrameKind : byte
        {
            Scalar,
            Object,
            Collection,
            Dictionary,
            DictionaryEntry,
            Skip
        }

        private readonly struct PendingAttrSlice(int prefixOff, int prefixLen, int localOff, int localLen, int valOff, int valLen, bool isXmlns)
        {
            public readonly int PrefixOff = prefixOff;
            public readonly int PrefixLen = prefixLen;
            public readonly int LocalOff = localOff;
            public readonly int LocalLen = localLen;
            public readonly int ValOff = valOff;
            public readonly int ValLen = valLen;
            public readonly bool IsXmlns = isXmlns;
        }

        private struct ReadFrame
        {
            public FrameKind Kind;
            public Type TargetType;
            public StreamingReadPlan? Plan;
            public XmlTypeInfo? TypeInfo;
            public CollectionShape? Collection;
            public object? Instance;
            public object?[]? Gathered;
            public List<int>? AssignmentOrder;
            public ulong SeenMask;
            public bool[]? SeenOverflow;
            public XmlUnmappedMemberHandling Unmapped;
            public bool IsNil;
            public bool ParticipatingRoot;
            public bool IsOperationRoot;
            public bool PopulateExisting;
            public bool ParentIsUnwrappedItem;
            public int ParentPropertyIndex;
            public int UnwrappedStart;
            public byte[]? CollectionItemNameUtf8;
            public byte[]? CollectionItemNsUtf8;
            public string? EntryKey;
            public bool EntryValueSeen;
            public int SkipDepth;
            public int TextStart;
            public string? SingleText;
            public bool HasTextChunk;
            public bool CollectText;
            public bool CollectBase64;
        }

        private struct StreamingBase64Decoder
        {
            private byte[]? _outBuf;
            private int _outLen;
            private uint _carry; // up to 4 leftover Base64 ASCII bytes packed LSB-first
            private int _carryLen;
            private bool _sawPadding;
            private bool _sawAnyByte;

            public void Reset()
            {
                _outLen = 0;
                _carry = 0;
                _carryLen = 0;
                _sawPadding = false;
                _sawAnyByte = false;
            }

            public void MarkSawWhitespace() => _sawAnyByte = true;

            public void AppendUtf8(ReadOnlySpan<byte> span)
            {
                if (span.IsEmpty) return;
                _sawAnyByte = true;

                // SIMD fast path: clean 4-byte-aligned block when carry is empty and padding not seen.
                if (_carryLen == 0 && !_sawPadding && span.Length >= 4)
                {
                    int aligned = span.Length & ~3;
                    int needed = Base64.GetMaxDecodedFromUtf8Length(aligned);
                    EnsureCapacity(_outLen + needed);
                    OperationStatus status = Base64.DecodeFromUtf8(
                        span[..aligned], _outBuf.AsSpan(_outLen), out int consumed, out int written, isFinalBlock: true);
                    if (consumed > 0)
                    {
                        _outLen += written;
                        if (span[consumed - 1] == (byte)'=')
                            _sawPadding = true;
                        span = span[consumed..];
                    }
                    if (status == OperationStatus.Done && span.IsEmpty)
                        return;
                }

                // General path: strip XML whitespace, collect 4-byte quanta, validate padding.
                Span<byte> quad = stackalloc byte[4];
                Span<byte> decoded = stackalloc byte[3];
                for (int i = 0; i < span.Length; i++)
                {
                    byte b = span[i];
                    if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                        continue;
                    if (_sawPadding)
                        ThrowHelper.ThrowInvalidBase64();
                    _carry |= (uint)b << (_carryLen * 8);
                    _carryLen++;
                    if (_carryLen == 4)
                    {
                        quad[0] = (byte)_carry;
                        quad[1] = (byte)(_carry >> 8);
                        quad[2] = (byte)(_carry >> 16);
                        quad[3] = (byte)(_carry >> 24);
                        _carry = 0;
                        _carryLen = 0;
                        OperationStatus st = Base64.DecodeFromUtf8(quad, decoded, out int c4, out int w4, isFinalBlock: true);
                        if (st != OperationStatus.Done || c4 != 4)
                            ThrowHelper.ThrowInvalidBase64();
                        if (quad[3] == (byte)'=')
                            _sawPadding = true;
                        EnsureCapacity(_outLen + w4);
                        decoded[..w4].CopyTo(_outBuf.AsSpan(_outLen));
                        _outLen += w4;
                    }
                }
            }

            public readonly object? Finish(Type targetType, bool allowNullOnEmpty)
            {
                if (_carryLen != 0)
                    ThrowHelper.ThrowInvalidBase64();
                if (!_sawAnyByte && allowNullOnEmpty && Nullable.GetUnderlyingType(targetType) is not null)
                    return null;
                byte[] result;
                if (_outLen == 0)
                {
                    result = [];
                }
                else
                {
                    result = new byte[_outLen];
                    Buffer.BlockCopy(_outBuf!, 0, result, 0, _outLen);
                }
                Type actual = Nullable.GetUnderlyingType(targetType) ?? targetType;
                if (actual == typeof(byte[])) return result;
                if (actual == typeof(Memory<byte>)) return new Memory<byte>(result);
                if (actual == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(result);
                ThrowHelper.ThrowNotSupportedException($"'{targetType}' is not a binary scalar type.");
                return null;
            }

            private void EnsureCapacity(int required)
            {
                if (_outBuf is not null && _outBuf.Length >= required) return;
                int newSize = _outBuf is null ? Math.Max(4096, required) : Math.Max(_outBuf.Length * 2, required);
                byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
                if (_outBuf is not null)
                {
                    if (_outLen > 0) Buffer.BlockCopy(_outBuf, 0, next, 0, _outLen);
                    ArrayPool<byte>.Shared.Return(_outBuf);
                }
                _outBuf = next;
            }

            public void Dispose()
            {
                if (_outBuf is not null)
                {
                    ArrayPool<byte>.Shared.Return(_outBuf);
                    _outBuf = null;
                }
                _outLen = 0;
            }
        }

        private readonly Type _rootType;
        private readonly XmlExpandedName _rootName;
        private readonly byte[] _rootLocalUtf8;
        private readonly byte[] _rootNsUtf8;
        private readonly byte[] _discNsUtf8;
        private readonly XmlTypeInfo? _rootInfo;
        private readonly XmlTypeInfo? _explicitRootInfo;
        private StreamingReadPlan? _explicitRootPlan;
        private readonly XmlSerializerOptions _options;
        private readonly bool _isUtf16Transcoded;

        private ReadFrame[] _frames = new ReadFrame[16];
        private int _depth;
        private readonly List<(int PropIndex, CollectionShape Shape, object Builder)> _unwrappedStack = new(8);
        private readonly List<(byte[] PrefixUtf8, byte[] UriUtf8)> _nsBindings = new(8);
        private readonly List<int> _nsScopeWatermarks = new(16);
        private readonly List<PendingAttrSlice> _pendingAttrs = new(8);
        private readonly StringBuilder _textBuffer = new(64);
        private byte[] _tagScratch;
        private int _tagScratchLen;
        private int _pendingPrefixOff;
        private int _pendingPrefixLen;
        private int _pendingLocalOff;
        private int _pendingLocalLen;
        private bool _hasPendingStart;
        private bool _hasPendingXmlns;
        private bool _rootStarted;
        private bool _rootCompleted;
        private object? _rootResult;
        private long _charCount;
        private StreamingBase64Decoder _base64;

        internal bool InReaderPhase { get; private set; }

        internal void BeginReaderPhase() => InReaderPhase = true;

        internal StreamingDeserializer(Type rootType, XmlExpandedName rootName, XmlTypeInfo? rootInfo, XmlTypeInfo? explicitRootInfo, XmlSerializerOptions options, bool isUtf16Transcoded = false)
        {
            _rootType = rootType;
            _rootName = rootName;
            _rootLocalUtf8 = Encoding.UTF8.GetBytes(rootName.Name);
            _rootNsUtf8 = rootName.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(rootName.Namespace);
            string discNs = GetDiscriminatorNamespace(options);
            _discNsUtf8 = string.Equals(discNs, Xsi, StringComparison.Ordinal) ? s_xsiUtf8 : Encoding.UTF8.GetBytes(discNs);
            _rootInfo = rootInfo;
            _explicitRootInfo = explicitRootInfo;
            _options = options;
            _isUtf16Transcoded = isUtf16Transcoded;
            _tagScratch = ArrayPool<byte>.Shared.Rent(1024);
        }

        public void Dispose()
        {
            if (_tagScratch is not null)
            {
                ArrayPool<byte>.Shared.Return(_tagScratch);
                _tagScratch = null!;
            }
            _base64.Dispose();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsSeen(in ReadFrame f, int index) =>
            index < 64 ? (f.SeenMask & (1UL << index)) != 0 : f.SeenOverflow![index - 64];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void MarkSeen(ref ReadFrame f, int index)
        {
            if (index < 64) f.SeenMask |= 1UL << index;
            else f.SeenOverflow![index - 64] = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref ReadFrame PushFrameSlot()
        {
            if (_depth == _frames.Length)
                Array.Resize(ref _frames, _frames.Length * 2);
            ref ReadFrame slot = ref _frames[_depth++];
            slot = default;
            slot.ParentPropertyIndex = -1;
            return ref slot;
        }

        private void EnsureTagScratch(int additional)
        {
            int required = _tagScratchLen + additional;
            if (required <= _tagScratch.Length) return;
            int newSize = Math.Max(_tagScratch.Length * 2, required);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            if (_tagScratchLen > 0) Buffer.BlockCopy(_tagScratch, 0, next, 0, _tagScratchLen);
            ArrayPool<byte>.Shared.Return(_tagScratch);
            _tagScratch = next;
        }

        private int AppendNamePartsToScratch(ref Utf8XmlReader reader, out int prefixOff, out int prefixLen, out int localLen)
        {
            if (!reader.HasNameSequence)
            {
                ReadOnlySpan<byte> prefix = reader.PrefixSpan;
                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                int total = prefix.Length + local.Length;
                EnsureTagScratch(total);
                prefixOff = _tagScratchLen;
                prefixLen = prefix.Length;
                if (prefixLen > 0)
                {
                    prefix.CopyTo(_tagScratch.AsSpan(_tagScratchLen));
                    _tagScratchLen += prefixLen;
                }
                int localOff = _tagScratchLen;
                localLen = local.Length;
                if (localLen > 0)
                {
                    local.CopyTo(_tagScratch.AsSpan(_tagScratchLen));
                    _tagScratchLen += localLen;
                }
                return localOff;
            }
            ReadOnlySequence<byte> nameSeq = reader.NameSequence;
            int fullLen = checked((int)nameSeq.Length);
            EnsureTagScratch(fullLen);
            int start = _tagScratchLen;
            nameSeq.CopyTo(_tagScratch.AsSpan(start));
            _tagScratchLen += fullLen;
            int colon = _tagScratch.AsSpan(start, fullLen).IndexOf((byte)':');
            if (colon < 0)
            {
                prefixOff = start;
                prefixLen = 0;
                localLen = fullLen;
                return start;
            }
            prefixOff = start;
            prefixLen = colon;
            localLen = fullLen - colon - 1;
            return start + colon + 1;
        }

        private int AppendAttributeValueToScratch(ref Utf8XmlReader reader, out int valLen)
        {
            long rawLenLong = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
            int rawLen = checked((int)rawLenLong);
            if (rawLen == 0)
            {
                valLen = 0;
                return _tagScratchLen;
            }
            EnsureTagScratch(rawLen);
            int valOff = _tagScratchLen;
            if (!reader.TryCopyValueTo(_tagScratch.AsSpan(valOff, rawLen), out int written))
            {
                // Fallback if unescaped length ever exceeds rawLen (not possible for XML entity/newline normalization).
                string s = reader.GetString();
                int byteCount = Encoding.UTF8.GetByteCount(s);
                EnsureTagScratch(byteCount);
                valOff = _tagScratchLen;
                written = Encoding.UTF8.GetBytes(s, _tagScratch.AsSpan(valOff, byteCount));
            }
            _tagScratchLen += written;
            valLen = written;
            return valOff;
        }

        internal void AccountConsumedAndBuffered(ReadOnlySequence<byte> consumedSlice, ReadOnlySequence<byte> remainingSlice)
        {
            if (!consumedSlice.IsEmpty)
            {
                _charCount += CountUtf16CharsInUtf8(consumedSlice);
                if (_charCount > _options.MaxCharactersInDocument)
                    ThrowHelper.ThrowXmlProcessingException("Document exceeds the maximum character limit.");
            }
            if (!remainingSlice.IsEmpty)
            {
                // Every UTF-8 byte sequence of length <= 3 produces at least 1 UTF-16 char (4-byte produces 2),
                // so remainingSlice.Length / 3 is a guaranteed lower bound on remaining UTF-16 chars, preventing
                // unbounded PipeReader buffering of unterminated tokens (e.g., megabyte comments).
                if (_charCount + (remainingSlice.Length / 3) > _options.MaxCharactersInDocument)
                    ThrowHelper.ThrowXmlProcessingException("Document exceeds the maximum character limit.");
            }
        }

        private static long CountUtf16CharsInUtf8(ReadOnlySequence<byte> seq)
        {
            long chars = 0;
            foreach (ReadOnlyMemory<byte> segment in seq)
            {
                ReadOnlySpan<byte> span = segment.Span;
                if (Ascii.IsValid(span))
                {
                    chars += span.Length;
                    continue;
                }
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
                ThrowHelper.ThrowXmlProcessingException("Document exceeds the maximum character limit.");

            XmlTokenType token = reader.TokenType;
            if (token == XmlTokenType.Attribute)
            {
                if (!_hasPendingStart)
                    ThrowHelper.ThrowXmlProcessingException("Unexpected attribute outside start element.");
                InReaderPhase = true;
                int localOff = AppendNamePartsToScratch(ref reader, out int prefixOff, out int prefixLen, out int localLen);
                int valOff = AppendAttributeValueToScratch(ref reader, out int valLen);
                InReaderPhase = false;
                ReadOnlySpan<byte> scratch = _tagScratch;
                bool isXmlns = (prefixLen == 0 && scratch.Slice(localOff, localLen).SequenceEqual("xmlns"u8)) ||
                               (prefixLen == 5 && scratch.Slice(prefixOff, 5).SequenceEqual("xmlns"u8));
                if (isXmlns) _hasPendingXmlns = true;
                _pendingAttrs.Add(new PendingAttrSlice(prefixOff, prefixLen, localOff, localLen, valOff, valLen, isXmlns));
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
                        ThrowHelper.ThrowXmlProcessingException("XML declaration is only permitted at the start of the document.");
                    if (!IsByteReaderDeclarationCompatible(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan, _isUtf16Transcoded))
                        ThrowHelper.ThrowXmlProcessingException("Unsupported XML declaration version or encoding.");
                    break;

                case XmlTokenType.StartElement:
                    if (_rootCompleted)
                        ThrowHelper.ThrowXmlProcessingException("Content after the root element.");
                    _tagScratchLen = 0;
                    _pendingAttrs.Clear();
                    _hasPendingXmlns = false;
                    InReaderPhase = true;
                    _pendingLocalOff = AppendNamePartsToScratch(ref reader, out _pendingPrefixOff, out _pendingPrefixLen, out _pendingLocalLen);
                    InReaderPhase = false;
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
            if (_hasPendingStart || _depth != 0 || !_rootCompleted)
                ThrowHelper.ThrowXmlProcessingException("Unexpected end of XML.");
            return _rootResult;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void FlushPendingStartElement()
        {
            _hasPendingStart = false;
            _nsScopeWatermarks.Add(_nsBindings.Count);

            ReadOnlySpan<byte> scratch = _tagScratch;

            // First pass: register xmlns declarations in this element's scope (skipped on 99.9% of elements).
            if (_hasPendingXmlns)
            {
                for (int i = 0; i < _pendingAttrs.Count; i++)
                {
                    PendingAttrSlice attr = _pendingAttrs[i];
                    if (!attr.IsXmlns) continue;
                    ReadOnlySpan<byte> val = scratch.Slice(attr.ValOff, attr.ValLen);
                    if (attr.PrefixLen == 0)
                    {
                        if (val.SequenceEqual(s_xmlNamespaceUtf8) || val.SequenceEqual(s_xmlnsUtf8))
                            ThrowHelper.ThrowXmlProcessingException("Reserved namespace URI cannot be bound to the default namespace.");
                        _nsBindings.Add(([], val.IsEmpty ? [] : val.ToArray()));
                    }
                    else
                    {
                        ReadOnlySpan<byte> local = scratch.Slice(attr.LocalOff, attr.LocalLen);
                        if (local.SequenceEqual("xmlns"u8))
                            ThrowHelper.ThrowXmlProcessingException("The 'xmlns' prefix is reserved and cannot be declared.");
                        if (local.SequenceEqual("xml"u8))
                        {
                            if (!val.SequenceEqual(s_xmlNamespaceUtf8))
                                ThrowHelper.ThrowXmlProcessingException("The 'xml' prefix is reserved for the XML namespace.");
                        }
                        else
                        {
                            if (val.SequenceEqual(s_xmlNamespaceUtf8) || val.SequenceEqual(s_xmlnsUtf8))
                                ThrowHelper.ThrowXmlProcessingException("Reserved namespace URI cannot be bound to this prefix.");
                            if (val.IsEmpty)
                                ThrowHelper.ThrowXmlProcessingException("Prefix unbinding is not allowed in XML 1.0.");
                        }
                        _nsBindings.Add((local.ToArray(), val.ToArray()));
                    }
                }
            }

            ReadOnlySpan<byte> elemPrefix = scratch.Slice(_pendingPrefixOff, _pendingPrefixLen);
            if (_pendingPrefixLen == 5 && elemPrefix.SequenceEqual("xmlns"u8))
                ThrowHelper.ThrowXmlProcessingException("Element names must not have the reserved 'xmlns' prefix.");

            ReadOnlySpan<byte> elemNs = ResolveElementNamespaceUtf8(elemPrefix);

            // Always validate attribute prefixes and duplicate expanded attribute names (even on skipped/ignored elements).
            if (_pendingAttrs.Count > 0)
            {
                ValidateAttributesAndPrefixes(scratch);
            }

            // If we're currently skipping an unmapped/ignored subtree, just increment skip depth.
            if (_depth > 0 && _frames[_depth - 1].Kind == FrameKind.Skip)
            {
                _frames[_depth - 1].SkipDepth++;
                return;
            }

            // Nil elements may not contain child elements.
            if (_depth > 0 && _frames[_depth - 1].IsNil)
                ThrowHelper.ThrowXmlProcessingException("A nil element must not contain child elements.");

            ReadOnlySpan<byte> elemLocal = scratch.Slice(_pendingLocalOff, _pendingLocalLen);

            if (!_rootStarted)
            {
                _rootStarted = true;
                if (!elemLocal.SequenceEqual(_rootLocalUtf8) || !elemNs.SequenceEqual(_rootNsUtf8))
                    ThrowHelper.ThrowXmlProcessingException($"Expected root '{{{_rootName.Namespace}}}{_rootName.Name}'.");

                PushElementFrame(_rootType, cachedPlan: null, parentProps: null, parentPropSlot: -1, _rootInfo, elemNs, isOperationRoot: true, parentPropertyIndex: -1,
                    existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null);
                return;
            }

            int parentIdx = _depth - 1;
            switch (_frames[parentIdx].Kind)
            {
                case FrameKind.Scalar:
                    ThrowHelper.ThrowXmlProcessingException("A scalar element cannot contain child elements.");
                    break;

                case FrameKind.Object:
                    HandleObjectChildStart(parentIdx, elemLocal, elemNs);
                    break;

                case FrameKind.Collection:
                    HandleCollectionItemStart(parentIdx, elemLocal, elemNs);
                    break;

                case FrameKind.Dictionary:
                    HandleDictionaryEntryStart(parentIdx, elemLocal, elemNs);
                    break;

                case FrameKind.DictionaryEntry:
                    HandleDictionaryValueStart(parentIdx, elemLocal, elemNs);
                    break;
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleObjectChildStart(int parentIdx, ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            ref ReadFrame parent = ref _frames[parentIdx];
            StreamingReadPlan parentPlan = parent.Plan!;
            XmlTypeInfo parentInfo = parent.TypeInfo!;

            bool found = parentPlan.Utf8Members!.TryGetElement(localUtf8, nsUtf8, out int index, out bool needsFallback);
            if (needsFallback)
            {
                string localStr = Encoding.UTF8.GetString(localUtf8);
                string nsStr = nsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(nsUtf8);
                found = parentInfo.GetCaseInsensitiveLookup().TryGetValue((localStr, nsStr, XmlMemberKind.Element), out index);
            }

            if (found)
            {
                XmlPropertyInfo p = parentInfo.PropertyArray[index];
                StreamingPropertyPlan[] propPlans = parentPlan.Properties!;
                ref StreamingPropertyPlan propPlan = ref propPlans[index];
                if (p.IsUnwrappedCollection)
                {
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        MarkSeen(ref parent, index);
                        ref ReadFrame skip = ref PushFrameSlot();
                        skip.Kind = FrameKind.Skip;
                        skip.SkipDepth = 1;
                        return;
                    }
                    CollectionShape shape = propPlan.UnwrappedShape ?? _options.GetCollection(p.PropertyType);
                    if (shape.ItemType is null || shape.IsDictionary)
                        ThrowHelper.ThrowNotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");

                    int builderSlot = -1;
                    for (int i = parent.UnwrappedStart; i < _unwrappedStack.Count; i++)
                    {
                        if (_unwrappedStack[i].PropIndex == index)
                        {
                            builderSlot = i;
                            break;
                        }
                    }
                    if (builderSlot < 0)
                    {
                        object builder;
                        if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                        {
                            if (parent.Gathered is not null)
                                ThrowHelper.ThrowNotSupportedException("Populate cannot use gathered creation.");
                            builder = p.Get(parent.Instance!) ?? throw new NotSupportedException("Populate requires an existing collection instance.");
                        }
                        else
                        {
                            builder = shape.Create!();
                        }
                        _unwrappedStack.Add((index, shape, builder));
                    }
                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                        MarkSeen(ref parent, index);

                    StreamingReadPlan? itemPlan = _explicitRootInfo is null ? Volatile.Read(ref propPlan.UnwrappedItemPlan) : null;
                    PushElementFrame(shape.ItemType, itemPlan, _explicitRootInfo is null ? propPlans : null, index, _explicitRootInfo, nsUtf8,
                        isOperationRoot: false, parentPropertyIndex: index, existingCollection: null, populateExisting: false,
                        itemNameUtf8: null, itemNsUtf8: null, parentIsUnwrappedItem: true);
                    return;
                }

                if (IsSeen(in parent, index))
                    ThrowHelper.ThrowXmlProcessingException($"Duplicate member '{FormatPendingFullName()}'.");
                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                {
                    MarkSeen(ref parent, index);
                    ref ReadFrame skip = ref PushFrameSlot();
                    skip.Kind = FrameKind.Skip;
                    skip.SkipDepth = 1;
                    return;
                }

                byte[]? itemNameUtf8 = propPlan.CollectionItemNameUtf8;
                byte[]? itemNsUtf8 = propPlan.CollectionItemNsUtf8;

                if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                {
                    if (parent.Gathered is not null)
                        ThrowHelper.ThrowNotSupportedException("Populate cannot use gathered creation.");
                    if (_options.FindConverter(p.PropertyType) is not null)
                        ThrowHelper.ThrowNotSupportedException("Populate cannot bypass a selected list converter.");
                    if (TryFindAttributeUtf8("nil"u8, s_xsiUtf8, out ReadOnlySpan<byte> nilUtf8) && ParseBooleanUtf8(nilUtf8))
                        ThrowHelper.ThrowXmlProcessingException("Populate does not accept nil.");
                    object? target = p.Get(parent.Instance!);
                    if (target is null || target.GetType() != typeof(List<int>))
                        ThrowHelper.ThrowNotSupportedException("Populate requires an existing exact List<int>.");
                    MarkSeen(ref parent, index);
                    StreamingReadPlan? popPlan = _explicitRootInfo is null ? Volatile.Read(ref propPlan.ChildPlan) : null;
                    PushElementFrame(typeof(List<int>), popPlan, _explicitRootInfo is null ? propPlans : null, index, _explicitRootInfo, nsUtf8,
                        isOperationRoot: false, parentPropertyIndex: -1, existingCollection: target, populateExisting: true,
                        itemNameUtf8: itemNameUtf8, itemNsUtf8: itemNsUtf8);
                    return;
                }

                StreamingReadPlan? childPlan = _explicitRootInfo is null ? Volatile.Read(ref propPlan.ChildPlan) : null;
                PushElementFrame(p.PropertyType, childPlan, _explicitRootInfo is null ? propPlans : null, index, _explicitRootInfo, nsUtf8,
                    isOperationRoot: false, parentPropertyIndex: index, existingCollection: null, populateExisting: false,
                    itemNameUtf8: itemNameUtf8, itemNsUtf8: itemNsUtf8);
                return;
            }

            if (parent.Unmapped == XmlUnmappedMemberHandling.Disallow)
                ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(nsUtf8)}}}{Encoding.UTF8.GetString(localUtf8)}'.");
            ref ReadFrame skipUnmapped = ref PushFrameSlot();
            skipUnmapped.Kind = FrameKind.Skip;
            skipUnmapped.SkipDepth = 1;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleCollectionItemStart(int parentIdx, ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            ref ReadFrame parent = ref _frames[parentIdx];
            ReadOnlySpan<byte> expectedItemName = parent.CollectionItemNameUtf8 ?? s_defaultItemUtf8;
            ReadOnlySpan<byte> expectedItemNs = parent.CollectionItemNsUtf8 is not null ? parent.CollectionItemNsUtf8 : ReadOnlySpan<byte>.Empty;
            if (!localUtf8.SequenceEqual(expectedItemName) || !nsUtf8.SequenceEqual(expectedItemNs))
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(nsUtf8)}}}{Encoding.UTF8.GetString(localUtf8)}'.");
                ref ReadFrame skip = ref PushFrameSlot();
                skip.Kind = FrameKind.Skip;
                skip.SkipDepth = 1;
                return;
            }
            Type itemType = parent.Collection!.ItemType!;
            PushElementFrame(itemType, cachedPlan: null, parentProps: null, parentPropSlot: -1, _explicitRootInfo, nsUtf8, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null);
        }

        private void HandleDictionaryEntryStart(int parentIdx, ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            if (!localUtf8.SequenceEqual("Entry"u8) || !nsUtf8.IsEmpty)
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(nsUtf8)}}}{Encoding.UTF8.GetString(localUtf8)}'.");
                ref ReadFrame skip = ref PushFrameSlot();
                skip.Kind = FrameKind.Skip;
                skip.SkipDepth = 1;
                return;
            }
            if (!TryFindAttributeUtf8("key"u8, ReadOnlySpan<byte>.Empty, out ReadOnlySpan<byte> keyUtf8))
                ThrowHelper.ThrowXmlProcessingException("A dictionary entry needs a key attribute.");
            ValidateSimpleAttributes(allowKey: true, allowNil: false);
            string key = Encoding.UTF8.GetString(keyUtf8);
            var dictionary = (IDictionary)_frames[parentIdx].Instance!;
            if (dictionary.Contains(key))
                ThrowHelper.ThrowXmlProcessingException($"Duplicate dictionary key '{key}'.");
            Type valueType = _frames[parentIdx].Collection!.ItemType!;
            ref ReadFrame entry = ref PushFrameSlot();
            entry.Kind = FrameKind.DictionaryEntry;
            entry.TargetType = valueType;
            entry.EntryKey = key;
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleDictionaryValueStart(int parentIdx, ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            ref ReadFrame parent = ref _frames[parentIdx];
            if (parent.EntryValueSeen || !localUtf8.SequenceEqual("Value"u8) || !nsUtf8.IsEmpty)
                ThrowHelper.ThrowXmlProcessingException("A dictionary entry needs one Value element.");
            parent.EntryValueSeen = true;
            Type targetType = parent.TargetType;
            PushElementFrame(targetType, cachedPlan: null, parentProps: null, parentPropSlot: -1, _explicitRootInfo, nsUtf8, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private StreamingReadPlan GetOrBuildPlan(Type type)
        {
            if (_options.StreamingReadPlans.TryGetValue(type, out object? cached))
                return (StreamingReadPlan)cached;

            StreamingReadPlan built = BuildPlan(type, explicitInfo: null);
            return (StreamingReadPlan)_options.StreamingReadPlans.GetOrAdd(type, built);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private StreamingReadPlan BuildPlan(Type type, XmlTypeInfo? explicitInfo)
        {
            if (_options.FindConverter(type) is not null)
                return new StreamingReadPlan(StreamingReadPlan.Kind.UnsupportedConverter, type, null, null, null, _options.UnmappedMemberHandling, null);

            if (Scalar.IsSupported(type))
                return new StreamingReadPlan(StreamingReadPlan.Kind.Scalar, type, null, null, null, _options.UnmappedMemberHandling, null);

            CollectionShape shape = _options.GetCollection(type);
            if (shape.ItemType is not null)
            {
                return new StreamingReadPlan(
                    shape.IsDictionary ? StreamingReadPlan.Kind.Dictionary : StreamingReadPlan.Kind.Collection,
                    type, shape, null, null, _options.UnmappedMemberHandling, null);
            }

            XmlTypeInfo info = explicitInfo ?? ResolveTypeInfo(type, _options, rootInfo: null);
            VerifySelectedEditionMemberNames(info, _options);
            if (info.HasPopulateProperties)
            {
                XmlPropertyInfo[] props = info.PropertyArray;
                for (int i = 0; i < props.Length; i++)
                {
                    if (props[i].ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                        _options.FindConverter(props[i].PropertyType) is not null)
                        ThrowHelper.ThrowNotSupportedException("Populate cannot bypass a selected list converter.");
                }
            }
            Utf8MemberLookup utf8Lookup = info.GetUtf8MemberLookup(_options.PropertyNameCaseInsensitive);
            XmlUnmappedMemberHandling unmapped = info.UnmappedMemberHandling ?? _options.UnmappedMemberHandling;
            XmlPropertyInfo[] members = info.PropertyArray;
            StreamingPropertyPlan[] propPlans = members.Length == 0 ? [] : new StreamingPropertyPlan[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                XmlPropertyInfo mp = members[i];
                if (mp.Kind != XmlMemberKind.Element) continue;
                if (mp.IsUnwrappedCollection)
                {
                    propPlans[i].UnwrappedShape = _options.GetCollection(mp.PropertyType);
                }
                else
                {
                    string? cItemName = mp.CollectionItemName ?? (_options.UseCollectionPropertyNameAsItemName ? mp.Name : null);
                    string? cItemNs = mp.CollectionItemNamespace ?? (_options.UseCollectionPropertyNameAsItemName ? mp.NamespaceUri : null);
                    propPlans[i].CollectionItemNameUtf8 = cItemName is null ? null : Encoding.UTF8.GetBytes(cItemName);
                    propPlans[i].CollectionItemNsUtf8 = cItemNs is null ? null : (cItemNs.Length == 0 ? [] : Encoding.UTF8.GetBytes(cItemNs));
                }
            }
            return new StreamingReadPlan(StreamingReadPlan.Kind.Object, type, null, info, utf8Lookup, unmapped, propPlans);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void PushElementFrame(Type type, StreamingReadPlan? cachedPlan, StreamingPropertyPlan[]? parentProps, int parentPropSlot,
            XmlTypeInfo? rootInfo, ReadOnlySpan<byte> elemNsUtf8, bool isOperationRoot, int parentPropertyIndex,
            object? existingCollection, bool populateExisting, byte[]? itemNameUtf8, byte[]? itemNsUtf8, bool parentIsUnwrappedItem = false)
        {
            if (cachedPlan is null)
            {
                if (_options.FindConverter(type) is not null)
                    ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
            }
            else if (cachedPlan.PlanKind == StreamingReadPlan.Kind.UnsupportedConverter)
            {
                ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
            }

            bool hasAttrs = _pendingAttrs.Count > 0;
            bool isNil = hasAttrs && TryFindAttributeUtf8("nil"u8, s_xsiUtf8, out ReadOnlySpan<byte> nilUtf8) && ParseBooleanUtf8(nilUtf8);

            bool participatingRoot = false;
            XmlTypeInfo? selectedInfo = null;
            if (isOperationRoot && rootInfo?.PolymorphicBase is not null)
            {
                string? token = hasAttrs && TryFindAttributeUtf8("type"u8, _discNsUtf8, out ReadOnlySpan<byte> tokenUtf8)
                    ? Encoding.UTF8.GetString(tokenUtf8) : null;
                XmlTypeInfo selected = rootInfo.PolymorphicBase;
                if (token is not null)
                {
                    if (isNil)
                        ThrowHelper.ThrowXmlProcessingException("A nil root cannot carry a discriminator.");
                    selected = ResolveStreamingDiscriminator(rootInfo, token, Encoding.UTF8.GetString(elemNsUtf8));
                }
                else if (!isNil && selected.Type.IsAbstract)
                {
                    ThrowHelper.ThrowXmlProcessingException("An abstract root requires a discriminator.");
                }
                ValidatePolymorphicConverter(_options, selected);
                selectedInfo = selected;
                type = selected.Type;
                cachedPlan = null;
                participatingRoot = true;
            }

            if (isNil)
            {
                if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                    ThrowHelper.ThrowXmlProcessingException($"Null cannot represent '{type}'.");
                if (!participatingRoot && _options.UseXsiTypeDiscriminator && hasAttrs && TryFindAttributeUtf8("type"u8, s_xsiUtf8, out _))
                    ThrowHelper.ThrowXmlProcessingException("A nil element cannot carry a discriminator.");
                if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                ref ReadFrame nilFrame = ref PushFrameSlot();
                nilFrame.Kind = FrameKind.Scalar;
                nilFrame.TargetType = type;
                nilFrame.IsNil = true;
                nilFrame.ParentPropertyIndex = parentPropertyIndex;
                nilFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                nilFrame.IsOperationRoot = isOperationRoot;
                return;
            }

            // Polymorphic nested element check when UseXsiTypeDiscriminator is enabled.
            if (!participatingRoot && _options.UseXsiTypeDiscriminator && type != typeof(object) &&
                ((hasAttrs && TryFindAttributeUtf8("type"u8, s_xsiUtf8, out _)) || type.IsAbstract))
            {
                if (!Scalar.IsSupported(type) && _options.GetCollection(type).ItemType is null)
                {
                    string? token = hasAttrs && TryFindAttributeUtf8("type"u8, s_xsiUtf8, out ReadOnlySpan<byte> tokenUtf8)
                        ? Encoding.UTF8.GetString(tokenUtf8) : null;
                    XmlTypeInfo polyCandidate = rootInfo is not null && rootInfo.Type == type ? rootInfo : _options.GetTypeInfoCore(type);
                    string elemNsStr = elemNsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNsUtf8);
                    if (polyCandidate.PolymorphicBase is not null)
                    {
                        XmlTypeInfo selected = token is not null
                            ? ResolveStreamingDiscriminator(polyCandidate, token, elemNsStr)
                            : throw new XmlProcessingException("An abstract element requires a discriminator.");
                        ValidatePolymorphicConverter(_options, selected);
                        selectedInfo = selected;
                        type = selected.Type;
                        cachedPlan = null;
                        participatingRoot = true;
                    }
                    else if (token is not null && !MatchesStreamingExpandedDiscriminator(token, polyCandidate.RootName, elemNsStr))
                    {
                        ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
                    }
                }
            }

            StreamingReadPlan plan;
            if (selectedInfo is not null)
            {
                plan = BuildPlan(type, selectedInfo);
            }
            else if (cachedPlan is not null)
            {
                plan = cachedPlan;
            }
            else if (rootInfo is not null && rootInfo.Type == type)
            {
                plan = _explicitRootPlan ??= BuildPlan(type, rootInfo.PolymorphicBase ?? rootInfo);
            }
            else
            {
                plan = GetOrBuildPlan(type);
                if (parentProps is not null && parentPropSlot >= 0)
                {
                    if (parentIsUnwrappedItem)
                        Volatile.Write(ref parentProps[parentPropSlot].UnwrappedItemPlan, plan);
                    else
                        Volatile.Write(ref parentProps[parentPropSlot].ChildPlan, plan);
                }
            }

            switch (plan.PlanKind)
            {
                case StreamingReadPlan.Kind.UnsupportedConverter:
                    ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
                    break;

                case StreamingReadPlan.Kind.Scalar:
                {
                    if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                    ref ReadFrame scalarFrame = ref PushFrameSlot();
                    scalarFrame.Kind = FrameKind.Scalar;
                    scalarFrame.TargetType = type;
                    scalarFrame.Plan = plan;
                    scalarFrame.ParentPropertyIndex = parentPropertyIndex;
                    scalarFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    scalarFrame.IsOperationRoot = isOperationRoot;
                    scalarFrame.CollectText = true;
                    scalarFrame.TextStart = _textBuffer.Length;
                    if (plan.IsByteArrayLike)
                    {
                        scalarFrame.CollectBase64 = true;
                        _base64.Reset();
                    }
                    return;
                }

                case StreamingReadPlan.Kind.Collection:
                case StreamingReadPlan.Kind.Dictionary:
                {
                    if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                    object target = existingCollection ?? plan.Collection!.Create!();
                    ref ReadFrame colFrame = ref PushFrameSlot();
                    colFrame.Kind = plan.PlanKind == StreamingReadPlan.Kind.Dictionary ? FrameKind.Dictionary : FrameKind.Collection;
                    colFrame.TargetType = type;
                    colFrame.Plan = plan;
                    colFrame.Collection = plan.Collection;
                    colFrame.Instance = target;
                    colFrame.ParentPropertyIndex = parentPropertyIndex;
                    colFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    colFrame.IsOperationRoot = isOperationRoot;
                    colFrame.PopulateExisting = populateExisting;
                    colFrame.CollectionItemNameUtf8 = itemNameUtf8;
                    colFrame.CollectionItemNsUtf8 = itemNsUtf8;
                    return;
                }

                case StreamingReadPlan.Kind.Object:
                {
                    XmlTypeInfo info = plan.TypeInfo!;
                    if (info.ConstructorParameterIndices is not null && !isOperationRoot)
                        ThrowHelper.ThrowNotSupportedException("Parameterized creation is supported only for the selected document root.");

                    object? instance = null;
                    object?[]? gathered = null;
                    List<int>? assignmentOrder = null;
                    if (info.ConstructorParameterIndices is not null)
                    {
                        gathered = new object?[info.PropertyArray.Length];
                        assignmentOrder = new List<int>(info.PropertyArray.Length);
                    }
                    else
                    {
                        instance = info.CreateObject?.Invoke() ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
                        if (participatingRoot ? instance.GetType() != type : !type.IsInstanceOfType(instance))
                            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a different type.");
                        info.OnDeserializing?.Invoke(instance);
                    }

                    ref ReadFrame objFrame = ref PushFrameSlot();
                    objFrame.Kind = FrameKind.Object;
                    objFrame.TargetType = type;
                    objFrame.Plan = plan;
                    objFrame.TypeInfo = info;
                    objFrame.Instance = instance;
                    objFrame.Gathered = gathered;
                    objFrame.AssignmentOrder = assignmentOrder;
                    objFrame.SeenOverflow = info.PropertyArray.Length > 64 ? new bool[info.PropertyArray.Length - 64] : null;
                    objFrame.Unmapped = plan.Unmapped;
                    objFrame.ParticipatingRoot = participatingRoot;
                    objFrame.IsOperationRoot = isOperationRoot;
                    objFrame.ParentPropertyIndex = parentPropertyIndex;
                    objFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    objFrame.UnwrappedStart = _unwrappedStack.Count;
                    objFrame.CollectText = info.TextIndex >= 0;
                    objFrame.TextStart = _textBuffer.Length;
                    if (plan.HasTextByteArray)
                    {
                        objFrame.CollectBase64 = true;
                        _base64.Reset();
                    }

                    if (hasAttrs)
                    {
                        BindObjectAttributes(ref objFrame, info, plan.Utf8Members!);
                    }
                    return;
                }
            }
        }

        private void BindObjectAttributes(ref ReadFrame frame, XmlTypeInfo info, Utf8MemberLookup utf8Members)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            XmlPropertyInfo[] props = info.PropertyArray;
            int count = _pendingAttrs.Count;
            for (int i = 0; i < count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                ReadOnlySpan<byte> attrLocal = scratch.Slice(attr.LocalOff, attr.LocalLen);

                if (attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("nil"u8))
                    continue;
                if (frame.ParticipatingRoot && attrNs.Length == _discNsUtf8.Length && attrNs.SequenceEqual(_discNsUtf8) && attrLocal.SequenceEqual("type"u8))
                    continue;

                bool found = utf8Members.TryGetAttribute(attrLocal, attrNs, out int index, out bool needsFallback);
                if (needsFallback)
                {
                    string localStr = Encoding.UTF8.GetString(attrLocal);
                    string nsStr = attrNs.IsEmpty ? string.Empty : Encoding.UTF8.GetString(attrNs);
                    found = info.GetCaseInsensitiveLookup().TryGetValue((localStr, nsStr, XmlMemberKind.Attribute), out index);
                }

                if (found)
                {
                    XmlPropertyInfo p = props[index];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        if (IsSeen(in frame, index))
                            ThrowHelper.ThrowXmlProcessingException($"Duplicate member '{FormatAttrFullName(attr)}'.");
                        MarkSeen(ref frame, index);
                    }
                    else
                    {
                        ReadOnlySpan<byte> valUtf8 = scratch.Slice(attr.ValOff, attr.ValLen);
                        object? parsed = ParseScalarUtf8(valUtf8, p.PropertyType);
                        AssignStreaming(ref frame, p, parsed, index);
                    }
                }
                else if (_options.UseXsiTypeDiscriminator && attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("type"u8))
                {
                    continue;
                }
                else if (frame.Unmapped == XmlUnmappedMemberHandling.Disallow)
                {
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(attrNs)}}}{Encoding.UTF8.GetString(attrLocal)}'.");
                }
            }
        }

        private static object ParseScalarUtf8(ReadOnlySpan<byte> utf8, Type targetType)
        {
            Type actual = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (actual == typeof(string))
                return utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);

            ReadOnlySpan<byte> trimmed = TrimXmlWhitespaceUtf8(utf8);
            if (actual == typeof(bool))
            {
                if (trimmed.SequenceEqual("true"u8) || trimmed.SequenceEqual("1"u8)) return s_boxedTrue;
                if (trimmed.SequenceEqual("false"u8) || trimmed.SequenceEqual("0"u8)) return s_boxedFalse;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(int))
            {
                if (Utf8Parser.TryParse(trimmed, out int iv, out int consumed) && consumed == trimmed.Length)
                    return iv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(long))
            {
                if (Utf8Parser.TryParse(trimmed, out long lv, out int consumed) && consumed == trimmed.Length)
                    return lv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(decimal))
            {
                if (!trimmed.IsEmpty && trimmed.IndexOfAny((byte)'e', (byte)'E') < 0 &&
                    Utf8Parser.TryParse(trimmed, out decimal dv, out int consumed) && consumed == trimmed.Length)
                    return dv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(uint))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out uint uv, out int consumed) && consumed == trimmed.Length)
                    return uv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(ulong))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out ulong ulv, out int consumed) && consumed == trimmed.Length)
                    return ulv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(short))
            {
                if (Utf8Parser.TryParse(trimmed, out short sv, out int consumed) && consumed == trimmed.Length)
                    return sv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(ushort))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out ushort usv, out int consumed) && consumed == trimmed.Length)
                    return usv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(byte))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out byte bv, out int consumed) && consumed == trimmed.Length)
                    return bv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(sbyte))
            {
                if (Utf8Parser.TryParse(trimmed, out sbyte sbv, out int consumed) && consumed == trimmed.Length)
                    return sbv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(Guid))
            {
                if (trimmed.Length == 36 && Utf8Parser.TryParse(trimmed, out Guid gv, out int consumed) && consumed == 36)
                    return gv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
        }

        private static bool ParseBooleanUtf8(ReadOnlySpan<byte> utf8)
        {
            ReadOnlySpan<byte> trimmed = TrimXmlWhitespaceUtf8(utf8);
            if (trimmed.SequenceEqual("true"u8) || trimmed.SequenceEqual("1"u8)) return true;
            if (trimmed.SequenceEqual("false"u8) || trimmed.SequenceEqual("0"u8)) return false;
            return Scalar.ParseBoolean(Encoding.UTF8.GetString(utf8));
        }

        private static ReadOnlySpan<byte> TrimXmlWhitespaceUtf8(ReadOnlySpan<byte> span)
        {
            int start = 0;
            while (start < span.Length && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') start++;
            int end = span.Length;
            while (end > start && span[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') end--;
            return span[start..end];
        }

        private static bool IsXmlWhitespaceOrEmptyUtf8(ref Utf8XmlReader reader)
        {
            if (!reader.ValueIsEscaped)
            {
                if (!reader.HasValueSequence)
                    return TrimXmlWhitespaceUtf8(reader.ValueSpan).IsEmpty;
                foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                {
                    if (!TrimXmlWhitespaceUtf8(seg.Span).IsEmpty) return false;
                }
                return true;
            }
            return IsXmlWhitespaceOrEmpty(reader.GetString());
        }

        private void HandleTextToken(ref Utf8XmlReader reader, XmlTokenType token)
        {
            if (_depth == 0)
            {
                if (token != XmlTokenType.Whitespace)
                    ThrowHelper.ThrowXmlProcessingException("Only whitespace is allowed outside the document element.");
                return;
            }

            ref ReadFrame top = ref _frames[_depth - 1];
            if (top.Kind == FrameKind.Skip) return;

            if (top.IsNil)
            {
                if (token != XmlTokenType.Whitespace)
                {
                    InReaderPhase = true;
                    bool wsOnly = IsXmlWhitespaceOrEmptyUtf8(ref reader);
                    InReaderPhase = false;
                    if (!wsOnly)
                        ThrowHelper.ThrowXmlProcessingException("A nil element must not contain text.");
                }
                return;
            }

            if (top.CollectBase64)
            {
                if (token == XmlTokenType.Whitespace)
                {
                    _base64.MarkSawWhitespace();
                    return;
                }
                if (!reader.ValueIsEscaped)
                {
                    if (!reader.HasValueSequence)
                    {
                        _base64.AppendUtf8(reader.ValueSpan);
                    }
                    else
                    {
                        foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                            _base64.AppendUtf8(seg.Span);
                    }
                }
                else
                {
                    int rawLen = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
                    if (rawLen > 0)
                    {
                        byte[] rented = ArrayPool<byte>.Shared.Rent(rawLen);
                        try
                        {
                            InReaderPhase = true;
                            bool copied = reader.TryCopyValueTo(rented.AsSpan(0, rawLen), out int written);
                            string? fallbackStr = copied ? null : reader.GetString();
                            InReaderPhase = false;
                            if (copied)
                                _base64.AppendUtf8(rented.AsSpan(0, written));
                            else
                                _base64.AppendUtf8(Encoding.UTF8.GetBytes(fallbackStr!));
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(rented);
                        }
                    }
                }
                return;
            }

            if (top.CollectText)
            {
                InReaderPhase = true;
                string s = reader.GetString();
                InReaderPhase = false;
                if (!top.HasTextChunk)
                {
                    top.SingleText = s;
                    top.HasTextChunk = true;
                }
                else
                {
                    if (top.SingleText is not null)
                    {
                        _textBuffer.Append(top.SingleText);
                        top.SingleText = null;
                    }
                    _textBuffer.Append(s);
                }
                return;
            }

            if (token != XmlTokenType.Whitespace)
            {
                InReaderPhase = true;
                bool wsOnly = IsXmlWhitespaceOrEmptyUtf8(ref reader);
                InReaderPhase = false;
                if (!wsOnly)
                    ThrowHelper.ThrowXmlProcessingException("Unexpected text in an object element.");
            }
        }

        private void HandleEndElement()
        {
            // Pop namespace scope for the closing element.
            if (_nsScopeWatermarks.Count == 0)
                ThrowHelper.ThrowXmlProcessingException("Unexpected end element.");
            int watermark = _nsScopeWatermarks[^1];
            _nsScopeWatermarks.RemoveAt(_nsScopeWatermarks.Count - 1);
            if (_nsBindings.Count > watermark)
                _nsBindings.RemoveRange(watermark, _nsBindings.Count - watermark);

            if (_depth == 0)
                ThrowHelper.ThrowXmlProcessingException("Unexpected end element.");

            int topIdx = _depth - 1;
            if (_frames[topIdx].Kind == FrameKind.Skip)
            {
                _frames[topIdx].SkipDepth--;
                if (_frames[topIdx].SkipDepth == 0)
                    _frames[--_depth] = default;
                return;
            }

            ReadFrame frame = _frames[topIdx];
            _frames[--_depth] = default;
            object? completedValue = CompleteFrame(ref frame);

            if (_depth == 0)
            {
                _rootCompleted = true;
                _rootResult = completedValue;
                return;
            }

            ref ReadFrame parent = ref _frames[_depth - 1];
            switch (parent.Kind)
            {
                case FrameKind.Object:
                    if (frame.ParentIsUnwrappedItem && frame.ParentPropertyIndex >= 0)
                    {
                        for (int i = parent.UnwrappedStart; i < _unwrappedStack.Count; i++)
                        {
                            if (_unwrappedStack[i].PropIndex == frame.ParentPropertyIndex)
                            {
                                var (_, shape, builder) = _unwrappedStack[i];
                                if (shape.Add is { } addUnwrapped) addUnwrapped(builder, completedValue);
                                else ((IList)builder).Add(completedValue);
                                break;
                            }
                        }
                    }
                    else if (!frame.PopulateExisting && frame.ParentPropertyIndex >= 0)
                    {
                        XmlPropertyInfo p = parent.TypeInfo!.PropertyArray[frame.ParentPropertyIndex];
                        AssignStreaming(ref parent, p, completedValue, frame.ParentPropertyIndex);
                    }
                    break;

                case FrameKind.Collection:
                    if (parent.Collection!.Add is { } add) add(parent.Instance!, completedValue);
                    else ((IList)parent.Instance!).Add(completedValue);
                    break;

                case FrameKind.DictionaryEntry:
                    // DictionaryEntry is immediately inside a Dictionary frame.
                    if (_depth < 2 || _frames[_depth - 2].Kind != FrameKind.Dictionary)
                        ThrowHelper.ThrowXmlProcessingException("Malformed dictionary entry.");
                    ((IDictionary)_frames[_depth - 2].Instance!).Add(parent.EntryKey!, completedValue);
                    break;
            }
        }

        private object? CompleteFrame(ref ReadFrame frame)
        {
            switch (frame.Kind)
            {
                case FrameKind.Scalar:
                    if (frame.IsNil) return null;
                    if (frame.CollectBase64)
                        return _base64.Finish(frame.TargetType, allowNullOnEmpty: false);
                    string text = ExtractFrameText(in frame);
                    return Scalar.Parse(text, frame.TargetType);

                case FrameKind.Object:
                    return CompleteObjectFrame(ref frame);

                case FrameKind.Collection:
                case FrameKind.Dictionary:
                    return frame.Collection!.Complete is { } complete ? complete(frame.Instance!) : frame.Instance;

                case FrameKind.DictionaryEntry:
                    if (!frame.EntryValueSeen)
                        ThrowHelper.ThrowXmlProcessingException("A dictionary entry needs one Value element.");
                    return null;

                default:
                    return null;
            }
        }

        private object CompleteObjectFrame(ref ReadFrame frame)
        {
            XmlTypeInfo info = frame.TypeInfo!;
            XmlPropertyInfo[] props = info.PropertyArray;

            if (_unwrappedStack.Count > frame.UnwrappedStart)
            {
                int start = frame.UnwrappedStart;
                int count = _unwrappedStack.Count;
                for (int i = start; i < count; i++)
                {
                    var (index, shape, builder) = _unwrappedStack[i];
                    XmlPropertyInfo up = props[index];
                    if (up.ObjectCreationHandling == XmlObjectCreationHandling.Populate) continue;
                    object finalized = shape.Complete is { } complete ? complete(builder) : builder;
                    AssignStreaming(ref frame, up, finalized, index);
                }
                _unwrappedStack.RemoveRange(start, count - start);
            }

            if (info.TextIndex >= 0)
            {
                XmlPropertyInfo tp = props[info.TextIndex];
                object? content;
                if (frame.CollectBase64)
                {
                    content = _base64.Finish(tp.PropertyType, allowNullOnEmpty: true);
                }
                else
                {
                    string contentText = ExtractFrameText(in frame);
                    content = contentText.Length == 0 && Nullable.GetUnderlyingType(tp.PropertyType) is not null
                        ? null : Scalar.Parse(contentText, tp.PropertyType);
                }
                AssignStreaming(ref frame, tp, content, info.TextIndex);
            }

            if (info.HasRequiredProperties)
            {
                for (int i = 0; i < props.Length; i++)
                {
                    if (props[i].IsRequired && !IsSeen(in frame, i))
                        ThrowHelper.ThrowXmlProcessingException($"Required member '{props[i].Name}' is missing.");
                }
            }
            if (_options.RespectRequiredConstructorParameters && info.RequiredConstructorParameterIndices.Length > 0)
            {
                foreach (int index in info.RequiredConstructorParameterIndices)
                {
                    if (!IsSeen(in frame, index))
                        ThrowHelper.ThrowXmlProcessingException($"Required constructor parameter member '{props[index].Name}' is missing.");
                }
            }

            object? value = frame.Instance;
            if (frame.Gathered is not null)
            {
                int[] indices = info.ConstructorParameterIndices!;
                object?[] arguments = new object?[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                    arguments[i] = IsSeen(in frame, indices[i]) ? frame.Gathered[indices[i]] : info.ConstructorParameterDefaults[i];
                value = info.CreateObjectWithArgs!(arguments);
                if (value is null || !frame.TargetType.IsInstanceOfType(value))
                    ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
                info.OnDeserializing?.Invoke(value);
                foreach (int index in frame.AssignmentOrder!)
                {
                    if (!indices.Contains(index))
                        props[index].Set!(value, frame.Gathered[index]);
                }
            }
            info.OnDeserialized?.Invoke(value!);
            return value!;
        }

        private void AssignStreaming(ref ReadFrame frame, XmlPropertyInfo property, object? value, int index)
        {
            if (IsSeen(in frame, index))
                ThrowHelper.ThrowXmlProcessingException($"Duplicate member '{property.Name}'.");
            if (value is null && _options.RespectNullableAnnotations && !property.IsSetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{property.Name}' does not allow a null input.");
            if (frame.Gathered is not null)
            {
                frame.Gathered[index] = value;
                frame.AssignmentOrder!.Add(index);
                MarkSeen(ref frame, index);
                return;
            }
            if (property.Set is null)
                ThrowHelper.ThrowNotSupportedException($"'{property.Name}' has no public setter; populate semantics are not yet supported.");
            property.Set(frame.Instance!, value);
            MarkSeen(ref frame, index);
        }

        private string ExtractFrameText(in ReadFrame frame)
        {
            if (frame.SingleText is not null)
                return frame.SingleText;
            int len = _textBuffer.Length - frame.TextStart;
            if (len <= 0) return string.Empty;
            string result = _textBuffer.ToString(frame.TextStart, len);
            _textBuffer.Length = frame.TextStart;
            return result;
        }

        private XmlTypeInfo ResolveStreamingDiscriminator(XmlTypeInfo polyInfo, string token, string elemNs)
        {
            if (token.Length == 0 || polyInfo.DerivedTypes is null)
                ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
            if (!_options.UseXsiTypeDiscriminator)
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(token);
                if (!polyInfo.DerivedTypes.TryGetValue(token, out XmlTypeInfo? selected))
                    ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
                return selected!;
            }
            string local = token;
            string? ns = null;
            int colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                if (colon == 0 || colon == token.Length - 1)
                    ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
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
            ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
            return null!;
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
            byte[] prefixUtf8 = Encoding.UTF8.GetBytes(prefix);
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (_nsBindings[i].PrefixUtf8.AsSpan().SequenceEqual(prefixUtf8))
                    return _nsBindings[i].UriUtf8.Length == 0 ? string.Empty : Encoding.UTF8.GetString(_nsBindings[i].UriUtf8);
            }
            return null;
        }

        private void ValidateSimpleAttributes(bool allowKey, bool allowNil)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                ReadOnlySpan<byte> attrLocal = scratch.Slice(attr.LocalOff, attr.LocalLen);
                if (attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("nil"u8))
                {
                    if (!allowNil)
                        ThrowHelper.ThrowXmlProcessingException("The xsi:nil attribute is not supported on this element.");
                    continue;
                }
                if (allowKey && attrNs.IsEmpty && attrLocal.SequenceEqual("key"u8))
                    continue;
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(attrNs)}}}{Encoding.UTF8.GetString(attrLocal)}'.");
            }
        }

        private void ValidateAttributesAndPrefixes(ReadOnlySpan<byte> scratch)
        {
            int count = _pendingAttrs.Count;
            if (count == 1)
            {
                PendingAttrSlice a = _pendingAttrs[0];
                if (!a.IsXmlns && a.PrefixLen > 0)
                    _ = ResolveAttributeNamespaceUtf8(scratch.Slice(a.PrefixOff, a.PrefixLen));
                return;
            }
            for (int i = 0; i < count; i++)
            {
                PendingAttrSlice a = _pendingAttrs[i];
                if (a.IsXmlns) continue;
                ReadOnlySpan<byte> aNs = a.PrefixLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(a.PrefixOff, a.PrefixLen));
                ReadOnlySpan<byte> aLocal = scratch.Slice(a.LocalOff, a.LocalLen);
                for (int j = i + 1; j < count; j++)
                {
                    PendingAttrSlice b = _pendingAttrs[j];
                    if (b.IsXmlns) continue;
                    ReadOnlySpan<byte> bNs = b.PrefixLen == 0
                        ? ReadOnlySpan<byte>.Empty
                        : ResolveAttributeNamespaceUtf8(scratch.Slice(b.PrefixOff, b.PrefixLen));
                    if (aLocal.Length == b.LocalLen && aNs.Length == bNs.Length &&
                        aLocal.SequenceEqual(scratch.Slice(b.LocalOff, b.LocalLen)) &&
                        aNs.SequenceEqual(bNs))
                        ThrowHelper.ThrowXmlProcessingException($"Duplicate expanded attribute '{{{Encoding.UTF8.GetString(aNs)}}}{Encoding.UTF8.GetString(aLocal)}'.");
                }
            }
        }

        private bool TryFindAttributeUtf8(ReadOnlySpan<byte> localNameUtf8, ReadOnlySpan<byte> nsUriUtf8, out ReadOnlySpan<byte> valueUtf8)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                if (attr.LocalLen == localNameUtf8.Length &&
                    scratch.Slice(attr.LocalOff, attr.LocalLen).SequenceEqual(localNameUtf8))
                {
                    ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                        ? ReadOnlySpan<byte>.Empty
                        : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                    if (attrNs.SequenceEqual(nsUriUtf8))
                    {
                        valueUtf8 = scratch.Slice(attr.ValOff, attr.ValLen);
                        return true;
                    }
                }
            }
            valueUtf8 = default;
            return false;
        }

        private ReadOnlySpan<byte> ResolveElementNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8)
        {
            if (prefixUtf8.Length == 3 && prefixUtf8.SequenceEqual("xml"u8))
                return s_xmlNamespaceUtf8;
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (_nsBindings[i].PrefixUtf8.AsSpan().SequenceEqual(prefixUtf8))
                    return _nsBindings[i].UriUtf8;
            }
            if (prefixUtf8.IsEmpty) return ReadOnlySpan<byte>.Empty;
            ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
            return ReadOnlySpan<byte>.Empty;
        }

        private ReadOnlySpan<byte> ResolveAttributeNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8)
        {
            if (prefixUtf8.IsEmpty) return ReadOnlySpan<byte>.Empty;
            if (prefixUtf8.Length == 3 && prefixUtf8.SequenceEqual("xml"u8))
                return s_xmlNamespaceUtf8;
            if (prefixUtf8.Length == 5 && prefixUtf8.SequenceEqual("xmlns"u8))
                return s_xmlnsUtf8;
            for (int i = _nsBindings.Count - 1; i >= 0; i--)
            {
                if (_nsBindings[i].PrefixUtf8.AsSpan().SequenceEqual(prefixUtf8))
                    return _nsBindings[i].UriUtf8;
            }
            ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
            return ReadOnlySpan<byte>.Empty;
        }

        private string FormatPendingFullName()
        {
            string local = Encoding.UTF8.GetString(_tagScratch, _pendingLocalOff, _pendingLocalLen);
            if (_pendingPrefixLen == 0) return local;
            return $"{Encoding.UTF8.GetString(_tagScratch, _pendingPrefixOff, _pendingPrefixLen)}:{local}";
        }

        private string FormatAttrFullName(PendingAttrSlice attr)
        {
            string local = Encoding.UTF8.GetString(_tagScratch, attr.LocalOff, attr.LocalLen);
            if (attr.PrefixLen == 0) return local;
            return $"{Encoding.UTF8.GetString(_tagScratch, attr.PrefixOff, attr.PrefixLen)}:{local}";
        }
    }
}
