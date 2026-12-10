using System.Buffers;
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
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromPipeAsync(utf8Xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="PipeReader"/> using context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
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
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromStreamAsync(xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes a UTF-8 XML document of <paramref name="returnType"/> from a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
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
}
