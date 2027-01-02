using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    private static class StreamReaderOptions
    {
        // Only the common, immutable settings are shared. Keep custom sizes
        // local to each read and leave initialization off synchronous paths.
        internal const int DefaultSize = 16 * 1024;
        private static readonly StreamPipeReaderOptions s_default = Create(DefaultSize);

        private static StreamPipeReaderOptions Create(int bufferSize) =>
            new(pool: XmlZeroingMemoryPool.Shared, bufferSize: bufferSize, minimumReadSize: Math.Min(1024, bufferSize), leaveOpen: true);

        internal static StreamPipeReaderOptions Get(int bufferSize) =>
            bufferSize == s_default.BufferSize ? s_default : Create(bufferSize);
    }

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="PipeReader"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        (T?)await DeserializeAsync(utf8Xml, typeof(T), options, cancellationToken).ConfigureAwait(false);

    /// <summary>Asynchronously deserializes an XML byte stream of <paramref name="returnType"/> from a <see cref="PipeReader"/>.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="PipeReader"/> using source-generated or custom context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<T?> DeserializeAsync<T>(PipeReader utf8Xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromPipeAsync(utf8Xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes an XML byte stream of <paramref name="returnType"/> from a <see cref="PipeReader"/> using context metadata.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="PipeReader"/> using explicit root metadata.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="PipeReader"/> using explicit root metadata.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream of <paramref name="returnType"/> from a <see cref="Stream"/>, leaving the stream open.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)await StartStreamingFromStreamAsync(xml, typeof(T), Prepare(context.Options), rootInfo: null, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asynchronously deserializes an XML byte stream of <paramref name="returnType"/> from a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="Stream"/> using explicit root metadata, leaving the stream open.</summary>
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

    /// <summary>Asynchronously deserializes an XML byte stream from a <see cref="Stream"/> using explicit root metadata, leaving the stream open.</summary>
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
        var source = xml is XmlUtf8TransportStream transport ? transport.Input : xml;
        bool requiresFullReader =
            options.XopResolver is not null ||
            resolvedInfo?.IsUnion == true ||
            GraphContainsUnion(returnType, resolvedInfo, options, hasExplicitTypeInfo);
        bool allowFastDataContractRead =
            !requiresFullReader &&
            Internal.ReflectionFastCommon.IsPreserveDataContractIsReference(options);

        bool attemptedDirectFast = false;
        if ((!options.PreservesReferences || allowFastDataContractRead) &&
            !requiresFullReader &&
            Internal.Platform.StreamCompat.IsDirectMemoryReadStream(source) &&
            TryDeserializeDirectMemoryStream(source, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, hasExplicitTypeInfo, context, out object? fastValue, out attemptedDirectFast))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return fastValue;
        }
        if (options.PreservesReferences || requiresFullReader)
        {
            return await DeserializeUnionFromStreamAsync(
                xml, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, hasExplicitTypeInfo, context, allowFastDataContractRead && !attemptedDirectFast, cancellationToken).ConfigureAwait(false);
        }
        if (xml is XmlTranscodingReadStream decoded && options.DefaultBufferSize == StreamReaderOptions.DefaultSize)
            return await DeserializeDecodedAsync(decoded, returnType, root, resolvedInfo, hasExplicitTypeInfo, options,
                decoded.IsTransport ? ByteDeclarationMode.Transport : ByteDeclarationMode.CustomEncoding, cancellationToken).ConfigureAwait(false);

        var pipeReader = PipeReader.Create(source, StreamReaderOptions.Get(options.DefaultBufferSize));
        try
        {
            return await DeserializeFromPipeCoreAsync(pipeReader, returnType, root, resolvedInfo, hasExplicitTypeInfo, options, context, cancellationToken,
                xml is XmlTranscodingReadStream trans ? (trans.IsTransport ? ByteDeclarationMode.Transport : ByteDeclarationMode.CustomEncoding) :
                xml is XmlUtf8TransportStream ? ByteDeclarationMode.Utf8Document : ByteDeclarationMode.None).ConfigureAwait(false);
        }
        finally
        {
            await pipeReader.CompleteAsync().ConfigureAwait(false);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeDirectMemoryStream(Stream xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo, bool hasExplicitTypeInfo, XmlSerializerContext? context, out object? value, out bool attempted)
    {
        value = null;
        attempted = false;
        if (!xml.CanRead || !xml.CanSeek)
            return false;

        if (xml is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            long pos = ms.Position;
            long rem = ms.Length - pos;
            if (pos >= 0 && rem is > 0 and <= int.MaxValue && rem <= options.MaxCharactersInDocument)
            {
                attempted = true;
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
            return TryDeserializeShortSeekableStream(
                xml, startPos, len, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value, out attempted);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            int read = xml.ReadAtLeast(rented.AsSpan(0, len), len, throwOnEndOfStream: false);
            if (read == len)
            {
                attempted = true;
                if (TryDeserializeContiguousUtf8Fast(rented.AsSpan(0, len), returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value))
                    return true;
            }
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
            ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeShortSeekableStream(
        Stream xml,
        long startPos,
        int len,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo,
        bool hasExplicitTypeInfo,
        XmlSerializerContext? context,
        out object? value,
        out bool attempted)
    {
        value = null;
        attempted = false;
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        try
        {
            int read = xml.ReadAtLeast(stackBuf, len, throwOnEndOfStream: false);
            if (read == len)
            {
                attempted = true;
                if (TryDeserializeContiguousUtf8Fast(stackBuf, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value))
                    return true;
            }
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
            CryptographicOperations.ZeroMemory(stackBuf);
        }
    }

    private const int PipeFastReadCoalesceMaxBytes = 64 * 1024;

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeCompletedPipeBufferFast(
        in ReadOnlySequence<byte> buffer,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo,
        bool hasExplicitTypeInfo,
        XmlSerializerContext? context,
        out object? value,
        out bool attempted)
    {
        value = null;
        attempted = false;
        long totalLength = buffer.Length;
        if (totalLength <= 0 || totalLength > options.MaxCharactersInDocument)
            return false;

        if (buffer.IsSingleSegment)
        {
            attempted = true;
            return TryDeserializeContiguousUtf8Fast(
                buffer.FirstSpan, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value);
        }

        if (totalLength > PipeFastReadCoalesceMaxBytes)
            return false;

        attempted = true;
        int len = (int)totalLength;
        if (len <= 2048)
        {
            return TryDeserializeShortMultiSegmentPipeBuffer(
                in buffer, len, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            buffer.CopyTo(rented);
            return TryDeserializeContiguousUtf8Fast(
                rented.AsSpan(0, len), returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeShortMultiSegmentPipeBuffer(
        in ReadOnlySequence<byte> buffer,
        int len,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo,
        bool hasExplicitTypeInfo,
        XmlSerializerContext? context,
        out object? value)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        try
        {
            buffer.CopyTo(stackBuf);
            return TryDeserializeContiguousUtf8Fast(
                stackBuf, returnType, options, explicitRootInfo, hasExplicitTypeInfo, context, out value);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(stackBuf);
        }
    }

    private static readonly ConditionalWeakTable<XmlTypeInfo, object> s_asyncCustomConverterCache = [];
    private static readonly object s_hasAsyncCustomConverter = new();
    private static readonly object s_noAsyncCustomConverter = new();

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeContiguousUtf8Fast(ReadOnlySpan<byte> span, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? explicitRootInfo, bool hasExplicitTypeInfo, XmlSerializerContext? context, out object? value)
    {
        value = null;
        if (Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(span, options) != Internal.XmlByteRouteKind.FastUtf8Eligible)
            return false;
        if (span.Length > options.MaxCharactersFromEntities && span.IndexOf((byte)'&') >= 0)
            return false;
        if (context is not null && !hasExplicitTypeInfo &&
            !GraphHasCustomConverterForAsyncRead(returnType, options, context) &&
            context.TryDeserializeFast(returnType, span, out value))
            return true;
        return Internal.ReflectionFastRead.TryDeserializeSpan(span, returnType, options, explicitRootInfo, out value, allowLeafConverters: false);
    }

    private static bool IsAsyncDisallowedConverter(XmlConverter? converter, Type actualType) =>
        converter is not null and not Nodes.XmlElementNodeConverter &&
        !Internal.ReflectionFastCommon.IsBuiltInDataContractFastConverter(converter, actualType);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool GraphHasCustomConverterForAsyncRead(Type returnType, XmlSerializerOptions options, XmlSerializerContext context)
    {
        bool canCacheByTypeInfo = options.Converters.Count == 0;
        XmlTypeInfo? rootInfo = context.GetTypeInfo(returnType);
        if (canCacheByTypeInfo && rootInfo is not null)
        {
            if (s_asyncCustomConverterCache.TryGetValue(rootInfo, out object? cached))
                return ReferenceEquals(cached, s_hasAsyncCustomConverter);

            bool computed = ComputeGraphHasCustomConverterForAsyncRead(returnType, rootInfo, options, context);
            s_asyncCustomConverterCache.AddOrUpdate(rootInfo, computed ? s_hasAsyncCustomConverter : s_noAsyncCustomConverter);
            return computed;
        }
        return ComputeGraphHasCustomConverterForAsyncRead(returnType, rootInfo, options, context);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool ComputeGraphHasCustomConverterForAsyncRead(Type returnType, XmlTypeInfo? rootInfo, XmlSerializerOptions options, XmlSerializerContext context)
    {
        HashSet<Type>? visited = null;
        return Visit(returnType, rootInfo, ref visited, rootKey: returnType, depth: 0);

        bool Visit(Type type, XmlTypeInfo? explicitInfo, ref HashSet<Type>? seen, Type rootKey, int depth)
        {
            if (depth > 64)
                return true;

            if (depth > 0)
            {
                if (type == rootKey)
                    return false;
                seen ??= [rootKey];
                if (!seen.Add(type))
                    return false;
            }

            Type actual = Nullable.GetUnderlyingType(type) ?? type;
            XmlTypeInfo? info = explicitInfo is not null && (explicitInfo.Type == type || explicitInfo.Type == actual)
                ? explicitInfo
                : context.GetTypeInfo(type) ?? (actual != type ? context.GetTypeInfo(actual) : null);

            if (info?.Converter is { } infoConv && IsAsyncDisallowedConverter(infoConv, actual))
                return true;

            try
            {
                if (IsAsyncDisallowedConverter(options.FindConverter(type, info), actual))
                    return true;
                if (actual != type && IsAsyncDisallowedConverter(options.FindConverter(actual, info), actual))
                    return true;
            }
            catch
            {
                return true;
            }

            if (info is not null)
            {
                XmlPropertyInfo[] props = info.PropertyArray;
                for (int i = 0; i < props.Length; i++)
                {
                    XmlPropertyInfo p = props[i];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                        continue;
                    if (IsAsyncDisallowedConverter(p.Converter, p.ActualType))
                        return true;
                    if (Visit(p.PropertyType, explicitInfo: null, ref seen, rootKey, depth + 1))
                        return true;
                }
                if (info.DerivedTypes is { Count: > 0 } derived)
                {
                    foreach (XmlTypeInfo d in derived.Values)
                    {
                        if (Visit(d.Type, d, ref seen, rootKey, depth + 1))
                            return true;
                    }
                }
            }

            if (actual.IsArray)
            {
                if (actual.GetElementType() is { } elem && Visit(elem, explicitInfo: null, ref seen, rootKey, depth + 1))
                    return true;
            }
            else if (!Scalar.IsSupported(actual) && actual != typeof(object))
            {
                CollectionShape shape;
                try
                {
                    shape = options.GetCollection(actual);
                }
                catch
                {
                    return true;
                }
                if (shape.ItemType is not null && Visit(shape.ItemType, explicitInfo: null, ref seen, rootKey, depth + 1))
                    return true;
                if (shape.KeyType is not null && Visit(shape.KeyType, explicitInfo: null, ref seen, rootKey, depth + 1))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Asynchronously deserializes from a <see cref="PipeReader"/> whose transport metadata explicitly declared UTF-8
    /// (such as HTTP <c>charset=utf-8</c>), so an XML declaration alone cannot override the transport codec while an
    /// authoritative UTF-16 BOM still applies.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<object?> DeserializeUtf8TransportAsync(
        PipeReader utf8Xml,
        Type returnType,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ValidateRootType(returnType);
        return StartStreamingFromPipeAsync(utf8Xml, returnType, Prepare(options), rootInfo: null, context: null,
            cancellationToken, utf8Transport: true);
    }

    /// <summary>
    /// Asynchronously deserializes from a <see cref="PipeReader"/> with an explicit UTF-8 transport charset using
    /// the source-generated <paramref name="context"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static ValueTask<object?> DeserializeUtf8TransportAsync(
        PipeReader utf8Xml,
        Type returnType,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootType(returnType);
        return StartStreamingFromPipeAsync(utf8Xml, returnType, Prepare(context.Options), rootInfo: null, context,
            cancellationToken, utf8Transport: true);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static ValueTask<object?> StartStreamingFromPipeAsync(PipeReader utf8Xml, Type returnType, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, XmlSerializerContext? context, CancellationToken cancellationToken, bool utf8Transport = false)
    {
        bool hasExplicitTypeInfo = rootInfo is not null;
        var (root, resolvedInfo) = PrepareStreamingRead(returnType, options, rootInfo, cancellationToken);
        bool requiresFullReader =
            options.XopResolver is not null ||
            resolvedInfo?.IsUnion == true ||
            GraphContainsUnion(returnType, resolvedInfo, options, hasExplicitTypeInfo);
        if (options.PreservesReferences || requiresFullReader)
        {
            bool allowFastDataContractRead =
                !requiresFullReader &&
                Internal.ReflectionFastCommon.IsPreserveDataContractIsReference(options);
            return DeserializeUnionFromPipeAsync(
                utf8Xml, returnType, options, hasExplicitTypeInfo ? resolvedInfo : null, hasExplicitTypeInfo, context, utf8Transport, allowFastDataContractRead, cancellationToken);
        }
        return DeserializeFromPipeCoreAsync(utf8Xml, returnType, root, resolvedInfo, hasExplicitTypeInfo, options, context, cancellationToken,
            utf8Transport ? ByteDeclarationMode.Utf8Document : ByteDeclarationMode.None);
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
        ByteDeclarationMode declarationMode = ByteDeclarationMode.None)
    {
        bool isTranscoded = declarationMode is not (ByteDeclarationMode.None or ByteDeclarationMode.Utf8Document);
        bool allowLegacy = declarationMode == ByteDeclarationMode.None && options.AllowLatin1AndWindows1252;
        bool allowAdditional = declarationMode == ByteDeclarationMode.None && options.EffectiveAllowAdditionalEncodings;
        bool firstRead = true;
        long declScannedBytes = 0;
        var state = CreateStreamingState(options, isTranscoded ? declarationMode :
            allowAdditional ? ByteDeclarationMode.Utf8DocumentWithAdditional :
            allowLegacy ? ByteDeclarationMode.Utf8DocumentWithLegacy : ByteDeclarationMode.Utf8Document);
        StreamingDeserializer.ReadWorkspace? workspace = null;
        Internal.XmlStreamingRetryState retryState = default;
        try
        {
            while (true)
            {
                ReadResult result = default;
                try
                {
                    result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (isTranscoded && declarationMode != ByteDeclarationMode.Transport)
                {
                    ThrowHelper.ThrowXmlProcessingException(
                        declarationMode is ByteDeclarationMode.BomUtf16Le or ByteDeclarationMode.BomUtf16Be or ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be
                            ? "Invalid UTF-16 byte sequence."
                            : "Invalid or truncated XML byte sequence.", ex);
                }
                ReadOnlySequence<byte> buffer = result.Buffer;
                if (result.IsCanceled)
                {
                    reader.AdvanceTo(buffer.Start);
                    ThrowHelper.ThrowOperationCanceledException(cancellationToken);
                }

                if (firstRead)
                {
                    // Select the physical encoding before any parser consumes bytes.
                    // UTF-8 stays on the original pipe, including the contiguous fast path.
                    if (!isTranscoded)
                    {
                        Encoding? encoding;
                        ByteDeclarationMode detected;
                        bool needMoreBytes;
                        try
                        {
                            encoding = DetectEncoding(buffer, result.IsCompleted, options, allowLegacy, allowAdditional, ref declScannedBytes, out detected, out needMoreBytes);
                            if (declarationMode == ByteDeclarationMode.Utf8Document &&
                                detected is ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be or ByteDeclarationMode.BomlessUtf32Le or ByteDeclarationMode.BomlessUtf32Be)
                                ThrowHelper.ThrowXmlProcessingException("UTF-16 without a BOM conflicts with the UTF-8 transport charset.");
                        }
                        catch
                        {
                            reader.AdvanceTo(buffer.Start);
                            throw;
                        }
                        if (encoding is not null)
                        {
                            reader.AdvanceTo(buffer.Start);
                            using var transcoding = XmlTranscodingReadStream.Borrow(reader.AsStream(leaveOpen: true), encoding);
                            if (options.DefaultBufferSize == StreamReaderOptions.DefaultSize)
                                return await DeserializeDecodedAsync(transcoding, returnType, root, rootInfo, hasExplicitTypeInfo, options,
                                    detected, cancellationToken).ConfigureAwait(false);
                            var transcodedPipe = PipeReader.Create(transcoding, StreamReaderOptions.Get(options.DefaultBufferSize));
                            try
                            {
                                return await DeserializeFromPipeCoreAsync(
                                    transcodedPipe, returnType, root, rootInfo, hasExplicitTypeInfo, options, context, cancellationToken, detected).ConfigureAwait(false);
                            }
                            finally
                            {
                                await transcodedPipe.CompleteAsync().ConfigureAwait(false);
                            }
                        }
                        if (needMoreBytes)
                        {
                            reader.AdvanceTo(buffer.Start, buffer.End);
                            continue;
                        }
                    }

                    // Completed UTF-8 fast path: dispatch single-segment buffers zero-copy and coalesce
                    // small completed multi-segment buffers (bounded by PipeFastReadCoalesceMaxBytes and quotas)
                    // onto generated or reflection FastXmlReader before spinning up StreamingDeserializer.
                    if (!options.IsXml11 && !isTranscoded && result.IsCompleted && !buffer.IsEmpty)
                    {
                        bool fastHandled;
                        object? fastValue;
                        try
                        {
                            fastHandled = TryDeserializeCompletedPipeBufferFast(
                                in buffer, returnType, options, hasExplicitTypeInfo ? rootInfo : null, hasExplicitTypeInfo, context, out fastValue, out _);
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

                try
                {
                    workspace ??= StreamingDeserializer.ReadWorkspace.Rent(returnType, root, rootInfo, hasExplicitTypeInfo ? rootInfo : null, options);
                }
                catch
                {
                    reader.AdvanceTo(buffer.Start);
                    throw;
                }
                if (retryState.ShouldDefer(in buffer, result.IsCompleted))
                {
                    try
                    {
                        workspace.Parser.CheckBufferedByteLowerBound(buffer.Length);
                    }
                    catch
                    {
                        reader.AdvanceTo(buffer.Start);
                        throw;
                    }
                    reader.AdvanceTo(buffer.Start, buffer.End);
                    continue;
                }

                SequencePosition consumed;
                SequencePosition examined;
                try
                {
                    ProcessStreamingBuffer(buffer, result.IsCompleted, ref state, ref workspace.Parser, out consumed, out examined);
                }
                catch
                {
                    reader.AdvanceTo(buffer.Start);
                    throw;
                }

                bool madeProgress = !consumed.Equals(buffer.Start);
                ReadOnlySequence<byte> remaining = madeProgress ? buffer.Slice(consumed) : buffer;
                retryState.UpdateAfterPass(in remaining, madeProgress, result.IsCompleted);

                reader.AdvanceTo(consumed, examined);
                if (result.IsCompleted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return workspace.Parser.CompleteDocument();
                }
            }
        }
        finally
        {
            workspace?.Dispose();
        }
    }

    private static Utf8XmlReaderState CreateStreamingState(XmlSerializerOptions options, ByteDeclarationMode mode) =>
        new(new Utf8XmlReaderOptions
        {
            Edition = options.XmlEdition,
            Version = options.XmlVersion,
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxNamespaceDeclarations = options.MaxNamespaceDeclarations,
            MaxNameLength = options.MaxNameLength,
            DeclarationMode = mode
        });

    private static class DecodedInputOptions
    {
        // One operation writes a single block and consumes it before the next
        // read. A flush must never wait for the consumer on the same call stack.
        internal static readonly PipeOptions Instance = new(
            pool: XmlZeroingMemoryPool.Shared,
            pauseWriterThreshold: 0,
            resumeWriterThreshold: 0,
            minimumSegmentSize: StreamReaderOptions.DefaultSize,
            useSynchronizationContext: false);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> DeserializeDecodedAsync(XmlTranscodingReadStream source, Type returnType,
        XmlExpandedName root, XmlTypeInfo? rootInfo, bool hasExplicitTypeInfo, XmlSerializerOptions options,
        ByteDeclarationMode mode, CancellationToken cancellationToken)
    {
        var state = CreateStreamingState(options, mode);
        using var workspace = StreamingDeserializer.ReadWorkspace.Rent(returnType, root, rootInfo,
            hasExplicitTypeInfo ? rootInfo : null, options);
        Pipe pipe = workspace.DecodedInput ??= new Pipe(DecodedInputOptions.Instance);
        Internal.XmlStreamingRetryState retryState = default;
        bool completed = false;
        try
        {
            while (true)
            {
                int read = 0;
                try
                {
                    read = await source.ReadAsync(pipe.Writer.GetMemory(1024), cancellationToken).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (mode != ByteDeclarationMode.Transport)
                {
                    ThrowHelper.ThrowXmlProcessingException(
                        mode is ByteDeclarationMode.BomUtf16Le or ByteDeclarationMode.BomUtf16Be or ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be
                            ? "Invalid UTF-16 byte sequence."
                            : "Invalid or truncated XML byte sequence.", ex);
                }
                pipe.Writer.Advance(read);
                if (read == 0)
                {
                    pipe.Writer.Complete();
                    completed = true;
                }
                else
                {
                    await pipe.Writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                }

                // No other operation has access to this pipe. The flush or EOF
                // above has already made the next buffer available.
                ReadResult result = await pipe.Reader.ReadAsync(CancellationToken.None).ConfigureAwait(false);
                var buffer = result.Buffer;
                if (buffer.Length > 8 * StreamReaderOptions.DefaultSize)
                    workspace.DecodedInput = null;
                if (retryState.ShouldDefer(in buffer, completed))
                {
                    try
                    {
                        workspace.Parser.CheckBufferedByteLowerBound(buffer.Length);
                    }
                    finally
                    {
                        pipe.Reader.AdvanceTo(buffer.Start, buffer.End);
                    }
                    continue;
                }

                var consumed = buffer.Start;
                try
                {
                    ProcessStreamingBuffer(buffer, completed, ref state, ref workspace.Parser, out consumed, out _);
                }
                finally
                {
                    pipe.Reader.AdvanceTo(consumed, buffer.End);
                }
                bool madeProgress = !consumed.Equals(buffer.Start);
                ReadOnlySequence<byte> remaining = madeProgress ? buffer.Slice(consumed) : buffer;
                retryState.UpdateAfterPass(in remaining, madeProgress, completed);
                if (completed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return workspace.Parser.CompleteDocument();
                }
            }
        }
        finally
        {
            if (!completed) pipe.Writer.Complete();
            pipe.Reader.Complete();
            // Both ends release their buffers before reset. Drop an oversized
            // segment pool instead of retaining it in the per-thread spare.
            if (workspace.DecodedInput is not null) pipe.Reset();
        }
    }

    private static Encoding? DetectEncoding(ReadOnlySequence<byte> buffer, bool completed, XmlSerializerOptions options, bool allowLegacy,
        bool allowAdditional, ref long declScannedBytes, out ByteDeclarationMode mode, out bool needMoreBytes)
    {
        mode = ByteDeclarationMode.None;
        needMoreBytes = false;
        ReadOnlySpan<byte> head = buffer.FirstSpan;
        if (head is [(byte)'<', not 0, ..] && (head[1] != '?' || (!allowLegacy && !allowAdditional)))
            return null;

        StackBuffer8<byte> prefixStorage = default;
        Span<byte> prefix = prefixStorage.AsSpan(6);
        int length = (int)Math.Min(buffer.Length, prefix.Length);
        buffer.Slice(0, length).CopyTo(prefix);
        prefix = prefix[..length];
        if (length == 0)
        {
            needMoreBytes = !completed;
            return null;
        }

        if (!completed && length < 4 && (prefix[0] is 0 or 0xFF or 0xFE or 0x4C ||
            prefix[0] == '<' && (length == 1 || prefix[1] == 0)))
        {
            needMoreBytes = true;
            return null;
        }

        if (allowAdditional)
        {
            if (prefix is [0xFF, 0xFE, 0, 0, ..])
            {
                mode = ByteDeclarationMode.BomUtf32Le;
                return XmlEncoding.StrictUtf32LeNoBom;
            }
            if (prefix is [0, 0, 0xFE, 0xFF, ..])
            {
                mode = ByteDeclarationMode.BomUtf32Be;
                return XmlEncoding.StrictUtf32BeNoBom;
            }
            if (prefix is [0x3C, 0, 0, 0, ..])
            {
                mode = ByteDeclarationMode.BomlessUtf32Le;
                return XmlEncoding.StrictUtf32LeNoBom;
            }
            if (prefix is [0, 0, 0, 0x3C, ..])
            {
                mode = ByteDeclarationMode.BomlessUtf32Be;
                return XmlEncoding.StrictUtf32BeNoBom;
            }
            if (prefix is [0x4C, 0x6F, 0xA7, 0x94, ..])
                return DetectEbcdicEncoding(buffer, completed, options, out mode, out needMoreBytes);
        }

        if (Internal.Utf8XmlPrimitives.UnsupportedByteSignature(prefix))
            ThrowHelper.ThrowXmlProcessingException("Unsupported XML byte signature/order.");
        if (prefix is [0xFF, 0xFE, ..] or [0x3C, 0, 0x3F, 0, ..])
        {
            mode = prefix[0] == 0xFF ? ByteDeclarationMode.BomUtf16Le : ByteDeclarationMode.BomlessUtf16Le;
            return XmlTranscodingReadStream.Utf16Le;
        }
        if (prefix is [0xFE, 0xFF, ..] or [0, 0x3C, 0, 0x3F, ..])
        {
            mode = prefix[0] == 0xFE ? ByteDeclarationMode.BomUtf16Be : ByteDeclarationMode.BomlessUtf16Be;
            return XmlTranscodingReadStream.Utf16Be;
        }
        if ((!allowLegacy && !allowAdditional) || !prefix.StartsWith("<?"u8)) return null;
        if (length < 6)
        {
            needMoreBytes = !completed;
            return null;
        }
        if (!prefix.StartsWith("<?xml"u8) || prefix[5] is not (0x20 or 9 or 10 or 13)) return null;

        // An encoding declaration for an ASCII-compatible code page is itself ASCII.
        // Probe the original segments without concatenating or changing the markup,
        // scanning only newly arrived bytes across incremental pipe reads.
        // The tokenizer still checks the full grammar and declaration against the decoder.
        SequencePosition? closePos = declScannedBytes <= 0
            ? buffer.PositionOf((byte)'>')
            : (declScannedBytes < buffer.Length ? buffer.Slice(declScannedBytes).PositionOf((byte)'>') : null);
        if (!closePos.HasValue)
        {
            if (buffer.Length > options.MaxCharactersInDocument)
                ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
            declScannedBytes = buffer.Length;
            needMoreBytes = !completed;
            return null;
        }
        ReadOnlySequence<byte> declaration = buffer.Slice(0, closePos.Value);

        var attributes = new SequenceReader<byte>(declaration);
        if (!attributes.TryReadTo(out ReadOnlySequence<byte> _, "encoding"u8)) return null;
        attributes.AdvancePastAny(" \t\r\n"u8);
        if (!attributes.TryRead(out byte equals) || equals != '=') return null;
        attributes.AdvancePastAny(" \t\r\n"u8);
        int maxLabelLen = allowAdditional ? 64 : 12;
        if (!attributes.TryRead(out byte quote) || quote is not (0x22 or 0x27) ||
            !attributes.TryReadTo(out ReadOnlySequence<byte> name, quote) || name.Length == 0 || name.Length > maxLabelLen)
            return null;

        StackBuffer64<byte> labelStorage = default;
        Span<byte> label = labelStorage.AsSpan();
        name.CopyTo(label);
        ReadOnlySpan<byte> labelSlice = label[..(int)name.Length];
        mode = Utf8XmlReader.OptionalEncoding(labelSlice);
        if (mode == ByteDeclarationMode.Latin1) return Encoding.Latin1;
        if (mode == ByteDeclarationMode.Windows1252) return XmlTranscodingReadStream.Windows1252;
        if (!allowAdditional) return null;

        if (Ascii.EqualsIgnoreCase(labelSlice, "utf-8"u8) ||
            Ascii.EqualsIgnoreCase(labelSlice, "unicode-1-1-utf-8"u8) ||
            Ascii.EqualsIgnoreCase(labelSlice, "unicode-2-0-utf-8"u8) ||
            Ascii.EqualsIgnoreCase(labelSlice, "x-unicode-1-1-utf-8"u8) ||
            Ascii.EqualsIgnoreCase(labelSlice, "x-unicode-2-0-utf-8"u8))
        {
            return null;
        }

        string encName = Encoding.ASCII.GetString(labelSlice);
        Encoding? resolved = XmlEncoding.ResolveXmlEncoding(encName, options.EncodingProvider);
        if (resolved is null) return null;
        if (!XmlEncoding.IsAsciiCompatibleForXmlDecl(resolved))
            return null;
        mode = ByteDeclarationMode.CustomEncoding;
        return resolved;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Encoding? DetectEbcdicEncoding(
        ReadOnlySequence<byte> buffer,
        bool completed,
        XmlSerializerOptions options,
        out ByteDeclarationMode mode,
        out bool needMoreBytes)
    {
        mode = ByteDeclarationMode.None;
        needMoreBytes = false;
        Encoding? ebcdic = XmlEncoding.ResolveXmlEncoding("IBM037", options.EncodingProvider);
        if (ebcdic is null || !XmlEncoding.IsEbcdicCompatibleForXmlDecl(ebcdic))
            ThrowHelper.ThrowXmlProcessingException("Unsupported XML byte signature/order.");
        // Locate EBCDIC '>' (0x6E) to inspect the declared encoding name.
        // Valid EBCDIC XML declarations cannot exceed 256 bytes; bound the probe window so an
        // unclosed 0x4C 0x6F 0xA7 0x94 prefix fails closed in O(1) without rescanning across drips.
        ReadOnlySequence<byte> ebcdicWindow = buffer.Length > 257 ? buffer.Slice(0, 257) : buffer;
        var ebcdicCursor = new SequenceReader<byte>(ebcdicWindow);
        if (!ebcdicCursor.TryReadTo(out ReadOnlySequence<byte> ebcdicDecl, 0x6E))
        {
            if (buffer.Length > 256)
                ThrowHelper.ThrowXmlProcessingException("Invalid XML declaration.");
            if (buffer.Length > options.MaxCharactersInDocument)
                ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
            needMoreBytes = !completed;
            return null;
        }
        if (ebcdicDecl.Length > 256)
            ThrowHelper.ThrowXmlProcessingException("Invalid XML declaration.");
        StackBuffer256<byte> ebcdicStorage = default;
        Span<byte> ebcdicBytes = ebcdicStorage.AsSpan((int)ebcdicDecl.Length);
        ebcdicDecl.CopyTo(ebcdicBytes);
        string declChars;
        try
        {
            declChars = ebcdic.GetString(ebcdicBytes);
        }
        catch (DecoderFallbackException ex)
        {
            ThrowHelper.ThrowXmlProcessingException("Invalid or truncated XML byte sequence.", ex);
            return null;
        }
        if (!declChars.StartsWith("<?xml", StringComparison.Ordinal) ||
            declChars.Length < 6 || declChars[5] is not (' ' or '\t' or '\r' or '\n'))
        {
            ThrowHelper.ThrowXmlProcessingException("This byte signature requires an explicit encoding declaration.");
        }
        if (!TryExtractDeclaredEncodingName(declChars.AsSpan(), out ReadOnlySpan<char> declaredName))
            ThrowHelper.ThrowXmlProcessingException("This byte signature requires an explicit encoding declaration.");
        Encoding? resolvedEbcdic = XmlEncoding.ResolveXmlEncoding(declaredName, options.EncodingProvider);
        if (resolvedEbcdic is null)
            ThrowHelper.ThrowXmlProcessingException("Unsupported XML encoding declaration.");
        if (!XmlEncoding.IsEbcdicCompatibleForXmlDecl(resolvedEbcdic))
            ThrowHelper.ThrowXmlProcessingException("XML encoding declaration contradicts the byte-order mark or signature.");
        mode = ByteDeclarationMode.CustomEncoding;
        return resolvedEbcdic;
    }

    private static bool TryExtractDeclaredEncodingName(ReadOnlySpan<char> decl, out ReadOnlySpan<char> encodingName)
    {
        encodingName = default;
        int idx = decl.IndexOf("encoding", StringComparison.Ordinal);
        if (idx < 0) return false;
        int i = idx + 8;
        while (i < decl.Length && decl[i] is ' ' or '\t' or '\r' or '\n') i++;
        if (i >= decl.Length || decl[i] != '=') return false;
        i++;
        while (i < decl.Length && decl[i] is ' ' or '\t' or '\r' or '\n') i++;
        if (i >= decl.Length || decl[i] is not ('"' or '\'')) return false;
        char q = decl[i++];
        int relClose = decl[i..].IndexOf(q);
        if (relClose <= 0 || relClose > 64) return false;
        encodingName = decl.Slice(i, relClose);
        return true;
    }


    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static void ProcessStreamingBuffer(ReadOnlySequence<byte> buffer, bool isFinalBlock,
        ref Utf8XmlReaderState state, ref StreamingDeserializer deserializer,
        out SequencePosition consumed, out SequencePosition examined, bool stopOnRootCompleted = false)
    {
        deserializer.BeginReaderPhase();
        var tokenReader = new Utf8XmlReader(buffer, isFinalBlock, state);
        bool stoppedEarly = false;
        try
        {
            while (tokenReader.Read())
            {
                deserializer.ProcessToken(ref tokenReader, in buffer);
                if (deserializer.HasCompletedItem || (stopOnRootCompleted && deserializer.IsRootCompleted))
                {
                    stoppedEarly = true;
                    break;
                }
            }
        }
        catch (Exception ex) when (deserializer.InReaderPhase && ex is FormatException or NotSupportedException or InvalidOperationException)
        {
            ThrowHelper.ThrowXmlProcessingException(ex.Message, ex);
        }
        consumed = tokenReader.Position;
        examined = stoppedEarly ? consumed : buffer.End;
        state = tokenReader.CurrentState;
        deserializer.AccountConsumedAndBuffered(in buffer, consumed, isFinalBlock && !stoppedEarly);
    }
}
