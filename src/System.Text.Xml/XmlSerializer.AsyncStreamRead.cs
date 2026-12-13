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
        if (resolvedInfo?.IsUnion == true || GraphContainsUnion(returnType, resolvedInfo, options, hasExplicitTypeInfo))
            return await DeserializeUnionFromStreamAsync(xml, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, cancellationToken).ConfigureAwait(false);
        if (Internal.Platform.StreamCompat.IsDirectMemoryReadStream(xml) &&
            TryDeserializeDirectMemoryStream(xml, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, hasExplicitTypeInfo, context, out object? fastValue))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return fastValue;
        }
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
    private static bool TryDeserializeDirectMemoryStream(Stream xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo, bool hasExplicitTypeInfo, XmlSerializerContext? context, out object? value)
    {
        value = null;
        if (!xml.CanRead || !xml.CanSeek)
            return false;

        if (xml is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            long pos = ms.Position;
            long rem = ms.Length - pos;
            if (pos >= 0 && rem is > 0 and <= int.MaxValue && rem <= options.MaxCharactersInDocument)
            {
                ReadOnlySpan<byte> span = seg.AsSpan((int)pos, (int)rem);
                if (TryDeserializeContiguousUtf8Fast(span, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value))
                {
                    ms.Position = ms.Length;
                    return true;
                }
            }
            return false;
        }

        long startPos = xml.Position;
        long remaining = xml.Length - startPos;
        if (startPos < 0 || remaining is <= 0 or > 4 * 1024 * 1024 || remaining > options.MaxCharactersInDocument)
            return false;

        int len = (int)remaining;
        if (len <= 2048)
        {
            Span<byte> stackBuf = stackalloc byte[len];
            try
            {
                int read = xml.ReadAtLeast(stackBuf, len, throwOnEndOfStream: false);
                if (read == len && TryDeserializeContiguousUtf8Fast(stackBuf, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value))
                    return true;
                xml.Position = startPos;
                return false;
            }
            catch
            {
                xml.Position = startPos;
                throw;
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            int read = xml.ReadAtLeast(rented.AsSpan(0, len), len, throwOnEndOfStream: false);
            if (read == len && TryDeserializeContiguousUtf8Fast(rented.AsSpan(0, len), returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value))
                return true;
            xml.Position = startPos;
            return false;
        }
        catch
        {
            xml.Position = startPos;
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeContiguousUtf8Fast(ReadOnlySpan<byte> span, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo, bool hasExplicitTypeInfo, XmlSerializerContext? context, out object? value)
    {
        value = null;
        if (span.IsEmpty || HasUtf16Prefix(span))
            return false;
        if (span.Length > options.MaxCharactersFromEntities && span.IndexOf((byte)'&') >= 0)
            return false;
        if (context is not null && !hasExplicitTypeInfo && context.TryDeserialize(returnType, span, out value))
            return true;
        return Internal.ReflectionFastRead.TryDeserializeSpan(span, returnType, options, explicitRootInfo, out value);
    }

    private static bool HasUtf16Prefix(ReadOnlySpan<byte> span)
    {
        if (span.Length >= 2)
        {
            if (span[0] == 0xFE && span[1] == 0xFF)
                return true;
            if (span[0] == 0xFF && span[1] == 0xFE)
                return !(span.Length >= 4 && span[2] == 0x00 && span[3] == 0x00);
        }
        if (span.Length >= 4)
        {
            if (span[0] == 0x3C && span[1] == 0x00 && span[2] == 0x3F && span[3] == 0x00)
                return true;
            if (span[0] == 0x00 && span[1] == 0x3C && span[2] == 0x00 && span[3] == 0x3F)
                return true;
        }
        return false;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static ValueTask<object?> StartStreamingFromPipeAsync(PipeReader utf8Xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, XmlSerializerContext? context, CancellationToken cancellationToken)
    {
        bool hasExplicitTypeInfo = rootInfo is not null;
        var (root, resolvedInfo) = PrepareStreamingRead(returnType, options, rootInfo, cancellationToken);
        if (resolvedInfo?.IsUnion == true || GraphContainsUnion(returnType, resolvedInfo, options, hasExplicitTypeInfo))
            return DeserializeUnionFromPipeAsync(utf8Xml, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, cancellationToken);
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
        if (options.FindConverter(returnType, rootInfo) is not null and not Nodes.XmlElementNodeConverter)
            ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
        ValidateRootContract(options, rootInfo);
        if (options.GetCollection(returnType).IsAsyncEnumerable)
            ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.");
        XmlExpandedName root = RootName(returnType, options, ref rootInfo);
        VerifySelectedEditionName(root.Name, options);
        if (string.Equals(root.Namespace, Xmlns, StringComparison.Ordinal))
            ThrowHelper.ThrowNotSupportedException("The reserved xmlns name cannot be an asynchronous root.");
        if (!Scalar.IsSupported(returnType) && options.GetCollection(returnType).ItemType is null)
        {
            Type actualReturnType = Nullable.GetUnderlyingType(returnType) ?? returnType;
            // Keep the raw (potentially polymorphic) XmlTypeInfo intact so root polymorphism works.
            var info = rootInfo is not null && (rootInfo.Type == returnType || rootInfo.Type == actualReturnType)
                ? rootInfo
                : options.GetTypeInfoCore(actualReturnType);
            VerifySelectedEditionMemberNames(info.PolymorphicBase ?? info, options);
            rootInfo = info;
        }
        return (root, rootInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> DeserializeFromPipeCoreAsync(PipeReader reader, Type returnType, XmlExpandedName root,
        XmlTypeInfo? rootInfo, bool hasExplicitTypeInfo, XmlSerializerOptions options, XmlSerializerContext? context, CancellationToken cancellationToken,
        Utf16DeclarationMode utf16Mode = Utf16DeclarationMode.None)
    {
        bool isUtf16Transcoded = utf16Mode != Utf16DeclarationMode.None;
        bool firstRead = true;
        Utf8XmlReaderState state = new(new Utf8XmlReaderOptions
        {
            Edition = options.XmlEdition,
            MaxDepth = options.MaxDepth,
            MaxAttributes = 256,
            MaxNameLength = 4096,
            Utf16Mode = utf16Mode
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
                    // Auto-detect UTF-16LE / UTF-16BE BOM or XML 1.0 Appendix F.1 BOM-less <?xml prefix
                    // on first read (matches sync/stream UTF-16 contract, including .NET 11 StringStream)
                    // without synchronous I/O or any overhead on UTF-8 inputs.
                    if (!isUtf16Transcoded)
                    {
                        if (TryCheckUtf16Prefix(buffer, result.IsCompleted, out Encoding? utf16Encoding, out Utf16DeclarationMode detectedUtf16Mode, out bool needMoreBytes))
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
                                    transcodedPipe, returnType, root, rootInfo, hasExplicitTypeInfo, options, context, cancellationToken, detectedUtf16Mode).ConfigureAwait(false);
                            }
                            finally
                            {
                                await transcodedPipe.CompleteAsync().ConfigureAwait(false);
                                await transcoding.DisposeAsync().ConfigureAwait(false);
                            }
                        }
                        if (needMoreBytes)
                        {
                            reader.AdvanceTo(buffer.Start, buffer.End);
                            continue;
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

                deserializer ??= new StreamingDeserializer(returnType, root, rootInfo, hasExplicitTypeInfo ? rootInfo : null, options, utf16Mode);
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

    private static bool TryCheckUtf16Prefix(ReadOnlySequence<byte> buffer, bool isCompleted, out Encoding? encoding, out Utf16DeclarationMode mode, out bool needMoreBytes)
    {
        encoding = null;
        mode = Utf16DeclarationMode.None;
        needMoreBytes = false;
        long len = buffer.Length;
        if (len == 0)
        {
            needMoreBytes = !isCompleted;
            return false;
        }

        int n = (int)Math.Min(len, 4);
        Span<byte> prefix = stackalloc byte[4];
        buffer.Slice(0, n).CopyTo(prefix);

        if (n == 1)
        {
            needMoreBytes = !isCompleted && prefix[0] is 0xFF or 0xFE or 0x3C or 0x00;
            return false;
        }

        if (prefix[0] == 0xFE && prefix[1] == 0xFF)
        {
            encoding = s_strictUtf16Be;
            mode = Utf16DeclarationMode.BomUtf16Be;
            return true;
        }

        if (prefix[0] == 0xFF && prefix[1] == 0xFE)
        {
            if (n < 4 && !isCompleted)
            {
                needMoreBytes = true;
                return false;
            }
            if (n == 4 && prefix[2] == 0x00 && prefix[3] == 0x00)
                return false; // UTF-32LE BOM, not UTF-16LE.
            encoding = s_strictUtf16Le;
            mode = Utf16DeclarationMode.BomUtf16Le;
            return true;
        }

        // XML 1.0 Appendix F.1 BOM-less UTF-16LE ("<?" = 3C 00 3F 00) and UTF-16BE ("<?" = 00 3C 00 3F).
        if (prefix[0] == 0x3C && prefix[1] == 0x00)
        {
            if (n < 4 && !isCompleted)
            {
                needMoreBytes = true;
                return false;
            }
            if (n == 4 && prefix[2] == 0x3F && prefix[3] == 0x00)
            {
                encoding = s_strictUtf16Le;
                mode = Utf16DeclarationMode.BomlessUtf16Le;
                return true;
            }
        }
        else if (prefix[0] == 0x00 && prefix[1] == 0x3C)
        {
            if (n < 4 && !isCompleted)
            {
                needMoreBytes = true;
                return false;
            }
            if (n == 4 && prefix[2] == 0x00 && prefix[3] == 0x3F)
            {
                encoding = s_strictUtf16Be;
                mode = Utf16DeclarationMode.BomlessUtf16Be;
                return true;
            }
        }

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
