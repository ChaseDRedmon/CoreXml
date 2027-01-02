using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const byte RecordSeparatorByte = 0x1E;

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="Stream"/>, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsyncEnumerable<T>(Stream utf8Xml, IAsyncEnumerable<T> value,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        options = Prepare(options);
        return SerializeAsyncEnumerableCore(new PooledStreamSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: null, cancellationToken);
    }

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsyncEnumerable<T>(Stream utf8Xml, IAsyncEnumerable<T> value,
        XmlSerializerContext context, XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(context);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        var options = Prepare(context.Options);
        return SerializeAsyncEnumerableCore(new PooledStreamSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: null, cancellationToken);
    }

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="Stream"/> using explicit item metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsyncEnumerable<T>(Stream utf8Xml, IAsyncEnumerable<T> value,
        XmlSerializerOptions options, XmlTypeInfo<T> typeInfo,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        options = Prepare(options);
        return SerializeAsyncEnumerableCore(new PooledStreamSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: typeInfo, cancellationToken);
    }

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="PipeWriter"/> with per-item backpressure flushing.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsyncEnumerable<T>(PipeWriter utf8Xml, IAsyncEnumerable<T> value,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        options = Prepare(options);
        return SerializeAsyncEnumerableCore(new PipeWriterSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: null, cancellationToken);
    }

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="PipeWriter"/> using context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsyncEnumerable<T>(PipeWriter utf8Xml, IAsyncEnumerable<T> value,
        XmlSerializerContext context, XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(context);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        var options = Prepare(context.Options);
        return SerializeAsyncEnumerableCore(new PipeWriterSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: null, cancellationToken);
    }

    /// <summary>Asynchronously serializes an <see cref="IAsyncEnumerable{T}"/> sequence as UTF-8 XML into a <see cref="PipeWriter"/> using explicit item metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsyncEnumerable<T>(PipeWriter utf8Xml, IAsyncEnumerable<T> value,
        XmlSerializerOptions options, XmlTypeInfo<T> typeInfo,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ValidateAsyncSequenceMode(mode);
        ValidateRootType(typeof(T));
        options = Prepare(options);
        return SerializeAsyncEnumerableCore(new PipeWriterSink(utf8Xml, options.DefaultBufferSize), value, mode, options, itemTypeInfo: typeInfo, cancellationToken);
    }

    private static void ValidateAsyncSequenceMode(XmlAsyncSequenceMode mode)
    {
        if (mode is not (XmlAsyncSequenceMode.WrappedDocument or XmlAsyncSequenceMode.FramedDocuments))
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(mode));
    }

    private static Task SerializeAsyncEnumerableCore<T>(StreamingBufferSink sink, IAsyncEnumerable<T> value,
        XmlAsyncSequenceMode mode, XmlSerializerOptions options, XmlTypeInfo<T>? itemTypeInfo,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (itemTypeInfo is not null)
                ValidateRootContract(options, itemTypeInfo);

            if (mode == XmlAsyncSequenceMode.WrappedDocument)
            {
                if (options.MaxDepth < 1)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                VerifySelectedEditionName("List", options);
                return WriteWrappedAsyncSequenceAsync(sink, value, options, itemTypeInfo, cancellationToken);
            }

            return WriteFramedAsyncSequenceAsync(sink, value, options, itemTypeInfo, cancellationToken);
        }
        catch
        {
            sink.Dispose();
            throw;
        }
    }

    private static async Task WriteWrappedAsyncSequenceAsync<T>(StreamingBufferSink sink, IAsyncEnumerable<T> value,
        XmlSerializerOptions options, XmlTypeInfo<T>? itemTypeInfo, CancellationToken cancellationToken)
    {
        CoreUtf8XmlWriter? writer = null;
        try
        {
            writer = CoreUtf8XmlWriter.Create(sink, options);
            if (options.IsXml11 || !options.OmitXmlDeclaration)
                writer.WriteStartDocument();
            writer.WriteStartElement("List", "");
            if (options.FrozenNamespaces is { Count: > 0 } optionsNs)
            {
                WriteHoistedNamespaces(writer, string.Empty, null, optionsNs, null, null, omitStartEndElement: false);
            }
            bool wroteAny = false;
            bool layoutContent = options.WriteIndented;
            XmlReferenceResolver? refResolver = CreateReferenceResolver(options);

            IAsyncEnumerator<T> enumerator = value.GetAsyncEnumerator(cancellationToken);
            try
            {
                while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    if (sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    T item = enumerator.Current;
                    PreparedStreamingRoot itemRoot = PrepareStreamingRoot(item, typeof(T), options, itemTypeInfo, cancellationToken);
                    await WriteElementStreamingAsync(writer, sink, "Item", "", item, itemRoot.EffectiveType,
                        options, active: null, depth: 1, rootInfo: itemRoot.RootInfo, layoutBefore: layoutContent,
                        discriminator: itemRoot.Discriminator, participatingRoot: itemRoot.Participating,
                        collectionItemName: null, collectionItemNamespace: null,
                        cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                    wroteAny = true;
                    await sink.FlushPendingAsync(cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            if (layoutContent && wroteAny)
                WriteLayout(writer, 0, options);
            writer.WriteEndElement();
            writer.WriteEndDocument();
            await sink.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            writer?.AbortAndDispose();
            sink.Dispose();
        }
    }

    private static async Task WriteFramedAsyncSequenceAsync<T>(StreamingBufferSink sink, IAsyncEnumerable<T> value,
        XmlSerializerOptions options, XmlTypeInfo<T>? itemTypeInfo, CancellationToken cancellationToken)
    {
        CoreUtf8XmlWriter? writer = null;
        try
        {
            IAsyncEnumerator<T> enumerator = value.GetAsyncEnumerator(cancellationToken);
            try
            {
                while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    if (sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    T item = enumerator.Current;
                    PreparedStreamingRoot root = PrepareStreamingRoot(item, typeof(T), options, itemTypeInfo, cancellationToken);

                    Span<byte> framePrefix = sink.GetSpan(1);
                    if (framePrefix.IsEmpty)
                        ThrowHelper.ThrowInvalidOperationException("The destination buffer writer returned an empty span.");
                    framePrefix[0] = RecordSeparatorByte;
                    sink.Advance(1);

                    if (writer is null)
                        writer = CoreUtf8XmlWriter.Create(sink, options);
                    else
                        writer.Reset();
                    if (options.IsXml11 || !options.OmitXmlDeclaration)
                        writer.WriteStartDocument();
                    await WriteElementStreamingAsync(writer, sink, root.Name, root.Namespace, item, root.EffectiveType,
                        options, active: null, depth: 0, rootInfo: root.RootInfo, layoutBefore: false,
                        discriminator: root.Discriminator, participatingRoot: root.Participating,
                        collectionItemName: null, collectionItemNamespace: null, cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                    writer.WriteEndDocument();
                    await sink.FlushPendingAsync(cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            await sink.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            writer?.AbortAndDispose();
            sink.Dispose();
        }
    }
}
