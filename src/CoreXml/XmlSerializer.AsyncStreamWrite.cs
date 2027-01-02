using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const int StreamingStringChunkChars = 4096;
    private static readonly StreamPipeWriterOptions s_zeroingStreamPipeWriterOptions = new(pool: XmlZeroingMemoryPool.Shared, leaveOpen: true);

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="PipeWriter"/> with incremental threshold flushing.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync<T>(PipeWriter utf8Xml, T value, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        SerializeAsync(utf8Xml, value, typeof(T), options, cancellationToken);

    /// <summary>Asynchronously serializes a value of <paramref name="inputType"/> as UTF-8 XML into a <see cref="PipeWriter"/> with incremental threshold flushing.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync(PipeWriter utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ValidateRootType(inputType);
        options = Prepare(options);
        return StartStreamingToPipeAsync(utf8Xml, value, inputType, options, null, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="PipeWriter"/> using source-generated or custom context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsync<T>(PipeWriter utf8Xml, T value, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return StartStreamingToPipeAsync(utf8Xml, value, typeof(T), Prepare(context.Options), null, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value of <paramref name="inputType"/> as UTF-8 XML into a <see cref="PipeWriter"/> using context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsync(PipeWriter utf8Xml, object? value, Type inputType, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootType(inputType);
        return SerializeAsync(utf8Xml, value, inputType, context.Options, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="PipeWriter"/> using explicit root metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync<T>(PipeWriter utf8Xml, T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        return StartStreamingToPipeAsync(utf8Xml, value, typeof(T), options, typeInfo, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="PipeWriter"/> using explicit root metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync(PipeWriter utf8Xml, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        return StartStreamingToPipeAsync(utf8Xml, value, type, options, typeInfo, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value of <paramref name="inputType"/> as UTF-8 XML into a <see cref="Stream"/>, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync(Stream utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ValidateRootType(inputType);
        options = Prepare(options);
        return StartStreamingToStreamAsync(utf8Xml, value, inputType, options, null, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsync<T>(Stream utf8Xml, T value, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return StartStreamingToStreamAsync(utf8Xml, value, typeof(T), Prepare(context.Options), null, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value of <paramref name="inputType"/> as UTF-8 XML into a <see cref="Stream"/> using context metadata, leaving the stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static Task SerializeAsync(Stream utf8Xml, object? value, Type inputType, XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootType(inputType);
        return StartStreamingToStreamAsync(utf8Xml, value, inputType, Prepare(context.Options), null, cancellationToken);
    }

    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="Stream"/> using explicit root metadata, leaving the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync(Stream utf8Xml, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        return StartStreamingToStreamAsync(utf8Xml, value, type, options, typeInfo, cancellationToken);
    }

    private readonly record struct PreparedStreamingRoot(
        string Name,
        string Namespace,
        Type EffectiveType,
        XmlTypeInfo? RootInfo,
        string? Discriminator,
        bool Participating);

    private static PreparedStreamingRoot PrepareStreamingRoot(object? value, Type type, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, CancellationToken cancellationToken)
    {
        ValidateRootContract(options, rootInfo);
        var name = RootName(type, options, ref rootInfo);
        VerifySelectedEditionName(name.Name, options);
        string? token = null;
        bool participating = rootInfo?.PolymorphicBase is not null;
        if (rootInfo?.PolymorphicBase is { } baseInfo)
        {
            var selected = baseInfo;
            if (value is not null && value.GetType() != type)
            {
                var registration = FindDerivedContract(rootInfo, value.GetType());
                selected = registration.Value ?? throw new NotSupportedException("Runtime root type is not explicitly registered.");
                token = registration.Key;
            }
            ValidatePolymorphicConverter(options, selected);
            type = selected.Type;
            rootInfo = selected;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new PreparedStreamingRoot(name.Name, name.Namespace, type, rootInfo, token, participating);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static Task StartStreamingToPipeAsync(PipeWriter utf8Xml, object? value, Type type,
        XmlSerializerOptions options, XmlTypeInfo? rootInfo, CancellationToken cancellationToken)
    {
        var prepared = PrepareStreamingRoot(value, type, options, rootInfo, cancellationToken);
        bool allowReflectionFastWrite = options.ReferenceHandler is null || Internal.ReflectionFastCommon.IsPreserveDataContractIsReference(options);
        bool allowContextFastWrite = allowReflectionFastWrite && !options.HasNamespacePrefixes && options.OmitXmlDeclaration;
        if (!options.IsXml11 && options.OmitXmlDeclaration && !prepared.Participating && value is not null && allowReflectionFastWrite)
        {
            if (allowContextFastWrite &&
                rootInfo is null &&
                options.TypeInfoResolver is XmlSerializerContext streamingContext &&
                ReferenceEquals(options, streamingContext.Options) &&
                streamingContext.TrySerializeAsync(type, value, utf8Xml, cancellationToken, out Task? contextStreamingTask))
            {
                return contextStreamingTask!;
            }
            if (Internal.ReflectionFastWrite.TryGetEligiblePlan(value, prepared.EffectiveType, options, prepared.RootInfo, out var fastPlan))
            {
                if (!options.WriteIndented && fastPlan!.CanPrecompute)
                {
                    try
                    {
                        if (Internal.ReflectionFastWrite.IsPlanWithinBudget(fastPlan, value, options.DefaultBufferSize))
                        {
                            if (allowContextFastWrite &&
                                rootInfo is null &&
                                options.TypeInfoResolver is XmlSerializerContext context &&
                                ReferenceEquals(options, context.Options) &&
                                context.TrySerialize(type, value, utf8Xml))
                            {
                                return FlushPipeWriterFinalAsync(utf8Xml, cancellationToken);
                            }
                            if (Internal.ReflectionFastWrite.TrySerializePlanToBufferWriterBounded(fastPlan, value, options, utf8Xml, options.DefaultBufferSize))
                            {
                                return FlushPipeWriterFinalAsync(utf8Xml, cancellationToken);
                            }
                        }
                    }
                    catch (OperationCanceledException oce)
                    {
                        return Task.FromCanceled(oce.CancellationToken.IsCancellationRequested ? oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true)));
                    }
                    catch (Exception ex)
                    {
                        return Task.FromException(ex);
                    }
                }
                if (!fastPlan!.HasTextProp)
                {
                    return Internal.ReflectionFastWrite.WriteStreamingRootAsync(
                        fastPlan!, value, options, new PipeWriterSink(utf8Xml, options.DefaultBufferSize), cancellationToken);
                }
            }
            if (options.ReferenceHandler is null && !options.HasNamespacePrefixes &&
                Internal.ReflectionFastWrite.TryGetStreamingCollectionPlan(
                    value, prepared.EffectiveType, prepared.Name, prepared.Namespace, options, prepared.RootInfo, out var colPlan))
            {
                return Internal.ReflectionFastWrite.WriteStreamingCollectionAsync(
                    colPlan, value, options, new PipeWriterSink(utf8Xml, options.DefaultBufferSize), cancellationToken);
            }
        }
        return WriteRootStreamingAsync(new PipeWriterSink(utf8Xml, options.DefaultBufferSize), value, prepared, options, cancellationToken);
    }

    private static Task FlushPipeWriterFinalAsync(PipeWriter utf8Xml, CancellationToken cancellationToken)
    {
        ValueTask<FlushResult> flushTask = utf8Xml.FlushAsync(cancellationToken);
        if (flushTask.IsCompletedSuccessfully)
        {
            FlushResult result = flushTask.Result;
            if (result.IsCanceled || cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true));
            return Task.CompletedTask;
        }
        return AwaitFlushAsync(flushTask, cancellationToken);

        static async Task AwaitFlushAsync(ValueTask<FlushResult> vt, CancellationToken ct)
        {
            FlushResult result = await vt.ConfigureAwait(false);
            if (result.IsCanceled)
                ThrowHelper.ThrowOperationCanceledException(ct);
            ct.ThrowIfCancellationRequested();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static Task StartStreamingToStreamAsync(Stream utf8Xml, object? value, Type type,
        XmlSerializerOptions options, XmlTypeInfo? rootInfo, CancellationToken cancellationToken)
    {
        var prepared = PrepareStreamingRoot(value, type, options, rootInfo, cancellationToken);
        bool allowReflectionFastWrite = options.ReferenceHandler is null || Internal.ReflectionFastCommon.IsPreserveDataContractIsReference(options);
        bool allowContextFastWrite = allowReflectionFastWrite && !options.HasNamespacePrefixes && options.OmitXmlDeclaration;
        if (!options.IsXml11 && options.OmitXmlDeclaration && !prepared.Participating && value is not null && allowReflectionFastWrite)
        {
            if (Internal.Platform.StreamCompat.IsDirectMemoryWriteStream(utf8Xml))
            {
                try
                {
                    if (allowContextFastWrite &&
                        rootInfo is null &&
                        options.TypeInfoResolver is XmlSerializerContext context &&
                        ReferenceEquals(options, context.Options) &&
                        context.TrySerialize(type, value, utf8Xml))
                    {
                        return Task.CompletedTask;
                    }
                    if (Internal.ReflectionFastWrite.TrySerializeToStream(
                        utf8Xml, value, prepared.EffectiveType, options, prepared.RootInfo, allowCollections: !cancellationToken.CanBeCanceled))
                    {
                        return Task.CompletedTask;
                    }
                }
                catch (OperationCanceledException oce)
                {
                    return Task.FromCanceled(oce.CancellationToken.IsCancellationRequested ? oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true)));
                }
                catch (Exception ex)
                {
                    return Task.FromException(ex);
                }
            }
            if (Internal.ReflectionFastWrite.TryGetEligiblePlan(value, prepared.EffectiveType, options, prepared.RootInfo, out var fastPlan))
            {
                if (!options.WriteIndented && fastPlan!.CanPrecompute)
                {
                    try
                    {
                        if (Internal.ReflectionFastWrite.IsPlanWithinBudget(fastPlan, value, options.DefaultBufferSize))
                        {
                            var sink = new PooledStreamSink(utf8Xml, options.DefaultBufferSize);
                            bool wroteFast = false;
                            try
                            {
                                if (allowContextFastWrite &&
                                    rootInfo is null &&
                                    options.TypeInfoResolver is XmlSerializerContext context &&
                                    ReferenceEquals(options, context.Options) &&
                                    context.TrySerialize(type, value, sink))
                                {
                                    wroteFast = true;
                                }
                                else if (Internal.ReflectionFastWrite.TrySerializePlanToBufferWriterBounded(fastPlan, value, options, sink, options.DefaultBufferSize))
                                {
                                    wroteFast = true;
                                }
                            }
                            catch
                            {
                                sink.Dispose();
                                throw;
                            }
                            if (wroteFast)
                                return FlushAndDisposeSinkAsync(sink, cancellationToken);
                            sink.Dispose();
                        }
                    }
                    catch (OperationCanceledException oce)
                    {
                        return Task.FromCanceled(oce.CancellationToken.IsCancellationRequested ? oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true)));
                    }
                    catch (Exception ex)
                    {
                        return Task.FromException(ex);
                    }
                }
                if (allowContextFastWrite &&
                    rootInfo is null &&
                    options.TypeInfoResolver is XmlSerializerContext streamingContext &&
                    ReferenceEquals(options, streamingContext.Options))
                {
                    if (TryStartContextPipeStreamAsync(streamingContext, type, value, utf8Xml, cancellationToken, out Task? contextTask))
                        return contextTask!;
                }
                if (!fastPlan!.HasTextProp)
                {
                    return Internal.ReflectionFastWrite.WriteStreamingRootAsync(
                        fastPlan!, value, options, new PooledStreamSink(utf8Xml, options.DefaultBufferSize), cancellationToken);
                }
                return WriteRootStreamingAsync(new PooledStreamSink(utf8Xml, options.DefaultBufferSize), value, prepared, options, cancellationToken);
            }
            if (allowContextFastWrite &&
                rootInfo is null &&
                options.TypeInfoResolver is XmlSerializerContext collectionContext &&
                ReferenceEquals(options, collectionContext.Options))
            {
                if (TryStartContextPipeStreamAsync(collectionContext, type, value, utf8Xml, cancellationToken, out Task? contextTask))
                    return contextTask!;
            }
            if (options.ReferenceHandler is null && !options.HasNamespacePrefixes &&
                Internal.ReflectionFastWrite.TryGetStreamingCollectionPlan(
                    value, prepared.EffectiveType, prepared.Name, prepared.Namespace, options, prepared.RootInfo, out var colPlan))
            {
                return Internal.ReflectionFastWrite.WriteStreamingCollectionAsync(
                    colPlan, value, options, new PooledStreamSink(utf8Xml, options.DefaultBufferSize), cancellationToken);
            }
        }
        return WriteRootStreamingAsync(new PooledStreamSink(utf8Xml, options.DefaultBufferSize), value, prepared, options, cancellationToken);

        static bool TryStartContextPipeStreamAsync(
            XmlSerializerContext context,
            Type type,
            object? value,
            Stream stream,
            CancellationToken ct,
            out Task? task)
        {
            var pipeWriter = PipeWriter.Create(stream, s_zeroingStreamPipeWriterOptions);
            try
            {
                if (context.TrySerializeAsync(type, value, pipeWriter, ct, out Task? contextStreamingTask))
                {
                    task = CompletePipeStreamAsync(contextStreamingTask!, pipeWriter, stream, ct);
                    return true;
                }
                pipeWriter.Complete();
                task = null;
                return false;
            }
            catch (OperationCanceledException oce)
            {
                pipeWriter.Complete(oce);
                task = Task.FromCanceled(oce.CancellationToken.IsCancellationRequested ? oce.CancellationToken : (ct.IsCancellationRequested ? ct : new CancellationToken(true)));
                return true;
            }
            catch (Exception ex)
            {
                pipeWriter.Complete(ex);
                task = Task.FromException(ex);
                return true;
            }
        }

        static async Task FlushAndDisposeSinkAsync(PooledStreamSink sink, CancellationToken ct)
        {
            try
            {
                await sink.FlushFinalAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                sink.Dispose();
            }
        }

        static async Task CompletePipeStreamAsync(Task streamingTask, PipeWriter pipeWriter, Stream stream, CancellationToken ct)
        {
            Exception? failure = null;
            try
            {
                await streamingTask.ConfigureAwait(ConfigureAwaitOptions.None);
                await stream.FlushAsync(ct).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
            finally
            {
                await pipeWriter.CompleteAsync(failure).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteRootStreamingAsync(StreamingBufferSink sink, object? value,
        PreparedStreamingRoot root, XmlSerializerOptions options, CancellationToken cancellationToken)
    {
        CoreUtf8XmlWriter? writer = null;
        try
        {
            writer = CoreUtf8XmlWriter.Create(sink, options);
            if (options.IsXml11 || !options.OmitXmlDeclaration)
                writer.WriteStartDocument();
            await WriteElementStreamingAsync(writer, sink, root.Name, root.Namespace, value, root.EffectiveType,
                options, null, 0, root.RootInfo, false, root.Discriminator, root.Participating, null, null, cancellationToken).ConfigureAwait(false);
            if (sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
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

    private static async ValueTask WriteElementStreamingAsync(CoreUtf8XmlWriter writer, StreamingBufferSink sink,
        string name, string ns, object? value, Type type, XmlSerializerOptions options, HashSet<object>? active,
        int depth, XmlTypeInfo? rootInfo, bool layoutBefore, string? discriminator, bool participatingRoot,
        string? collectionItemName, string? collectionItemNamespace, CancellationToken cancellationToken,
        XmlConverter? memberConverter = null, Func<object, CancellationToken, IAsyncEnumerator<object?>>? asyncEnumeratorFactory = null,
        XmlCollectionItemRule[]? collectionItemRules = null, int collectionNestingLevel = 0, XmlReferenceResolver? refResolver = null)
    {
        if (depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        VerifySelectedEditionName(name, options);
        if (depth == 0 && refResolver is null && options.PreservesReferences)
            refResolver = CreateReferenceResolver(options);
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        bool hasConverters = options.Converters.Count != 0;
        var resolvedConverter = value is null ? null : (memberConverter ?? options.FindConverter(type, rootInfo));
        bool isScalar = Scalar.IsSupported(actualType);
        if (value is not null && !participatingRoot && options.UsesNestedDiscriminator && discriminator is null &&
            actualType.IsInstanceOfType(value) &&
            resolvedConverter is null && !isScalar &&
            options.GetCollection(type).ItemType is null && type != typeof(object))
        {
            var polyCandidate = rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actualType) ? rootInfo : options.GetTypeInfoCore(actualType);
            if (polyCandidate.PolymorphicBase is { } baseInfo)
            {
                var selected = baseInfo;
                if (value.GetType() != type)
                {
                    var registration = FindDerivedContract(polyCandidate, value.GetType());
                    selected = registration.Value ?? throw new NotSupportedException("Runtime type is not explicitly registered.");
                    discriminator = registration.Key;
                }
                ValidatePolymorphicConverter(options, selected);
                type = selected.Type;
                actualType = type;
                isScalar = Scalar.IsSupported(actualType);
                rootInfo = selected;
                participatingRoot = true;
                resolvedConverter = memberConverter ?? options.FindConverter(type, rootInfo);
            }
        }
        bool trackRef = refResolver is not null && value is not null &&
                        (resolvedConverter is null || resolvedConverter is IDataContractReferenceAwareConverter) &&
                        ShouldTrackReference(actualType, rootInfo, options, resolvedConverter);
        string? assignedRefId = null;
        bool refAlreadyExists = false;
        if (trackRef)
        {
            if (!actualType.IsInstanceOfType(value))
                ThrowHelper.ThrowArgumentException($"Value is not assignable to '{type}'.", nameof(value));
            if (resolvedConverter is null)
            {
                var preShape = options.GetCollection(type);
                if (preShape.IsConcurrentQueue && value!.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentQueue snapshot serialization requires an exact runtime type.");
                if (preShape.IsConcurrentStack && value!.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentStack snapshot serialization requires an exact runtime type.");
                if (preShape.ItemType is null && value!.GetType() != actualType && !IsPolymorphicUnionRuntime(actualType, rootInfo, options))
                    Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();
            }
            assignedRefId = GetValidatedReferenceId(refResolver!, value!, out refAlreadyExists);
        }
        bool suppressDiscriminatorForCycle = (discriminator is not null && refAlreadyExists)
            || (discriminator is not null
                && value is not null
                && active is not null
                && active.Contains(value)
                && (resolvedConverter is null || resolvedConverter is IDataContractReferenceAwareConverter)
                && !isScalar);
        XmlSerializerNamespaces? optionsNs = depth == 0 ? options.FrozenNamespaces : null;
        List<KeyValuePair<string, string>>? instanceNs = refAlreadyExists ? null : ResolveInstanceNamespaces(value, actualType, options, active, rootInfo, resolvedConverter, isScalar);
        bool hasHoistedNamespaces = optionsNs is not null || instanceNs is not null;
        string? startPrefix = hasHoistedNamespaces ? SelectStartElementPrefix(ns, optionsNs, null, instanceNs) : null;
        if (layoutBefore) WriteLayout(writer, depth, options);
        if (resolvedConverter is Nodes.XmlElementNodeConverter && value is Nodes.XmlElementNode snapshot)
            value = snapshot.WriteStart(writer, name, ns, depth, options);
        else
            writer.WriteStartElement(startPrefix, name, ns);
        if (hasHoistedNamespaces)
            WriteHoistedNamespaces(writer, ns, startPrefix, optionsNs, null, instanceNs, omitStartEndElement: false);
        if (refAlreadyExists)
        {
            WriteReferenceAttribute(writer, options, isRef: true, assignedRefId!, optionsNs, null, instanceNs);
            writer.WriteEndElement();
            if (sink.ShouldFlush) await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        if (assignedRefId is not null)
            WriteReferenceAttribute(writer, options, isRef: false, assignedRefId, optionsNs, null, instanceNs);
        if (discriminator is not null && !suppressDiscriminatorForCycle)
        {
            WritePolymorphicDiscriminator(writer, options, discriminator, rootInfo?.RootName.Namespace ?? string.Empty, ns, optionsNs, null, instanceNs);
        }
        if (value is null)
        {
            if (type.IsValueType && actualType == type)
                ThrowHelper.ThrowInvalidOperationException($"Null cannot represent '{type}'.");
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            writer.WriteEndElement();
            if (sink.ShouldFlush) await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!actualType.IsInstanceOfType(value))
            ThrowHelper.ThrowArgumentException($"Value is not assignable to '{type}'.", nameof(value));

        bool layoutContent = false, wroteChild = false;
        if (resolvedConverter is Nodes.XmlElementNodeConverter && value is Nodes.XmlElementNode captured)
        {
            await WriteCapturedContentAsync(writer, sink, captured, cancellationToken).ConfigureAwait(false);
            if (sink.IsCompleted) return;
        }
        else if (resolvedConverter is not null)
        {
            bool addedConverterToActive = false;
            if (resolvedConverter is IDataContractReferenceAwareConverter)
            {
                bool convCycle = active is not null && active.Contains(value);
                if (convCycle)
                {
                    if (!options.EffectiveIgnoreReferenceCycles)
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                    writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                    writer.WriteEndElement();
                    if (sink.ShouldFlush) await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                    return;
                }
                active ??= [with(ReferenceEqualityComparer.Instance)];
                addedConverterToActive = active.Add(value);
            }
            var prevCtx = s_converterWriteContext;
            s_converterWriteContext = new ConverterWriteContext(active, depth, refResolver);
            try
            {
                resolvedConverter.WriteCore(writer, value, options);
            }
            finally
            {
                s_converterWriteContext = prevCtx;
                if (addedConverterToActive) active!.Remove(value);
            }
        }
        else if (isScalar)
        {
            await WriteScalarElementContentStreamingAsync(writer, sink, value, actualType, options, cancellationToken).ConfigureAwait(false);
            if (sink.IsCompleted) return;
        }
        else if (value is Stream streamValue && actualType == typeof(Stream))
        {
            WriteStreamElementContent(writer, streamValue, options);
            if (sink.ShouldFlush)
            {
                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
            }
        }
        else
        {
            bool cycle = !actualType.IsValueType && active is not null && active.Contains(value);
            if (cycle && !options.EffectiveIgnoreReferenceCycles) ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
            bool addedToActive = false;
            try
            {
                var shape = options.GetCollection(type);
                if (shape.IsConcurrentQueue && value.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentQueue snapshot serialization requires an exact runtime type.");
                if (shape.IsConcurrentStack && value.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentStack snapshot serialization requires an exact runtime type.");
                if (shape.ItemType is null && value.GetType() != actualType && !IsPolymorphicUnionRuntime(actualType, rootInfo, options))
                    Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();
                if (cycle)
                {
                    writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                }
                else if (shape.ItemType is not null)
                {
                    if (!Scalar.IsSupported(shape.ItemType))
                    {
                        active ??= [with(ReferenceEqualityComparer.Instance)];
                        addedToActive = active.Add(value);
                    }
                    layoutContent = options.WriteIndented;
                    if (shape.IsDictionary)
                    {
                        Type dictKeyType = shape.KeyType ?? typeof(string);
                        var keyPolicy = dictKeyType == typeof(string) ? options.DictionaryKeyPolicy : null;
                        var keys = keyPolicy is null ? null : new HashSet<string>(StringComparer.Ordinal);
                        if (!hasConverters && value.GetType() == typeof(Dictionary<string, int>) && shape.ItemType == typeof(int))
                        {
                            var intDict = (Dictionary<string, int>)value;
                            foreach (var kvp in intDict)
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                WriteIntDictionaryEntrySync(writer, kvp.Key, kvp.Value, depth, options, layoutContent, keyPolicy, keys);
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                        else if (!hasConverters && value.GetType() == typeof(Dictionary<string, string>) && shape.ItemType == typeof(string))
                        {
                            var strDict = (Dictionary<string, string?>)value;
                            foreach (var kvp in strDict)
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                string attrKey = PrepareDictionaryEntryKey(kvp.Key, depth, options, keyPolicy, keys);
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteStartElement("Entry", "");
                                writer.WriteAttributeString("key", attrKey);
                                if (depth + 2 >= options.MaxDepth)
                                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                                if (layoutContent) WriteLayout(writer, depth + 2, options);
                                writer.WriteStartElement("Value", "");
                                if (kvp.Value is null) writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                                else if (kvp.Value.Length > 0)
                                {
                                    await WriteStringStreamingAsync(writer, sink, kvp.Value, cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                                writer.WriteEndElement();
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteEndElement();
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                        else if (value is IDictionary dictionary)
                        {
                            foreach (DictionaryEntry item in dictionary)
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                await WriteDictionaryEntryStreamingAsync(writer, sink, item.Key, dictKeyType, item.Value, shape.ItemType!,
                                    options, active, depth, rootInfo, layoutContent, keyPolicy, keys, cancellationToken, refResolver).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                        else
                        {
                            foreach (var item in shape.DictionaryEntries!(value))
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                await WriteDictionaryEntryStreamingAsync(writer, sink, item.Key, dictKeyType, item.Value, shape.ItemType!,
                                    options, active, depth, rootInfo, layoutContent, keyPolicy, keys, cancellationToken, refResolver).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                    }
                    else
                    {
                        string itemElementName = collectionItemName ?? "Item";
                        string itemElementNamespace = collectionItemNamespace ?? "";
                        if (collectionItemName is null && collectionItemRules is null &&
                            options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
                            dcProvider.TryGetCollectionItemInfo(type, shape.ItemType, out string dcItemName, out string dcItemNs))
                        {
                            itemElementName = dcItemName;
                            itemElementNamespace = dcItemNs;
                        }
                        int nextNestingLevel = collectionNestingLevel + 1;
                        if (!shape.ItemType.IsValueType && value is object[] array)
                        {
                            for (int i = 0; i < array.Length; i++)
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                if (collectionItemRules is null)
                                {
                                    await WriteElementStreamingAsync(writer, sink, itemElementName, itemElementNamespace, array[i],
                                        shape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                }
                                else
                                {
                                    ResolveCollectionItemForWrite(array[i], shape.ItemType, collectionItemName, collectionItemNamespace,
                                        collectionItemRules, collectionNestingLevel, options, out string elemName, out string elemNs, out Type elemType, out bool skipNull);
                                    if (skipNull) continue;
                                    await WriteElementStreamingAsync(writer, sink, elemName, elemNs, array[i],
                                        elemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken,
                                        collectionItemRules: collectionItemRules, collectionNestingLevel: nextNestingLevel, refResolver: refResolver).ConfigureAwait(false);
                                }
                                if (sink.IsCompleted) return;
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                        else if (shape.IsAsyncEnumerable)
                        {
                            IAsyncEnumerator<object?> asyncEnum = asyncEnumeratorFactory is not null
                                ? asyncEnumeratorFactory(value, cancellationToken)
                                : CreateReflectionAsyncEnumeratorForStreaming(value, shape.ItemType, cancellationToken);
                            try
                            {
                                while (await asyncEnum.MoveNextAsync().ConfigureAwait(false))
                                {
                                    if (sink.IsCompleted) return;
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (collectionItemRules is null)
                                    {
                                        await WriteElementStreamingAsync(writer, sink, itemElementName, itemElementNamespace, asyncEnum.Current,
                                            shape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                    }
                                    else
                                    {
                                        ResolveCollectionItemForWrite(asyncEnum.Current, shape.ItemType, collectionItemName, collectionItemNamespace,
                                            collectionItemRules, collectionNestingLevel, options, out string elemName, out string elemNs, out Type elemType, out bool skipNull);
                                        if (skipNull) continue;
                                        await WriteElementStreamingAsync(writer, sink, elemName, elemNs, asyncEnum.Current,
                                            elemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken,
                                            collectionItemRules: collectionItemRules, collectionNestingLevel: nextNestingLevel, refResolver: refResolver).ConfigureAwait(false);
                                    }
                                    if (sink.IsCompleted) return;
                                    wroteChild = true;
                                    await sink.FlushPendingAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                            finally
                            {
                                await asyncEnum.DisposeAsync().ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            foreach (var item in (IEnumerable)value)
                            {
                                if (sink.IsCompleted) return;
                                cancellationToken.ThrowIfCancellationRequested();
                                if (collectionItemRules is null)
                                {
                                    await WriteElementStreamingAsync(writer, sink, itemElementName, itemElementNamespace, item,
                                        shape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                }
                                else
                                {
                                    ResolveCollectionItemForWrite(item, shape.ItemType, collectionItemName, collectionItemNamespace,
                                        collectionItemRules, collectionNestingLevel, options, out string elemName, out string elemNs, out Type elemType, out bool skipNull);
                                    if (skipNull) continue;
                                    await WriteElementStreamingAsync(writer, sink, elemName, elemNs, item,
                                        elemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken,
                                        collectionItemRules: collectionItemRules, collectionNestingLevel: nextNestingLevel, refResolver: refResolver).ConfigureAwait(false);
                                }
                                if (sink.IsCompleted) return;
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                    }
                }
                else
                {
                    var info = ResolveTypeInfo(actualType, options, rootInfo);
                    if (info.IsUnion)
                    {
                        if (!info.Type.IsValueType)
                        {
                            active ??= [with(ReferenceEqualityComparer.Instance)];
                            addedToActive = active.Add(value);
                        }
                        await WriteUnionStreamingAsync(writer, sink, value, info, options, active, depth, cancellationToken, refResolver).ConfigureAwait(false);
                        if (sink.IsCompleted) return;
                    }
                    else
                    {
                    if (!info.Type.IsValueType && (info.HasNonScalarElement || info.HasMixedContent))
                    {
                        active ??= [with(ReferenceEqualityComparer.Instance)];
                        addedToActive = active.Add(value);
                    }
                    if (participatingRoot) rootInfo = null;
                    layoutContent = options.WriteIndented && info.TextIndex < 0 && !info.HasMixedContent;
                    info.OnSerializing?.Invoke(value);
                    var properties = info.PropertyArray;
                    int syntheticQNamePrefixIndex = 0;
                    if (info.HasAttributes && info.Wildcards is { HasAttributes: true })
                        PredeclareWildcardAttributeNamespaces(writer, value, info, options);
                    if (info.HasAttributes)
                    {
                        for (int i = 0; i < properties.Length; i++)
                        {
                            var p = properties[i];
                            if (p.Kind != XmlMemberKind.Attribute) continue;
                            cancellationToken.ThrowIfCancellationRequested();
                            var member = p.Get(value);
                            if (!ShouldWriteMember(p, value, member, options)) continue;
                            if (member is null)
                            {
                                if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required attribute '{p.Name}' is null.");
                                continue;
                            }
                            if (Scalar.IsQualifiedName(p.ActualType))
                            {
                                WriteQualifiedNameAttribute(writer, null, p.Name, p.NamespaceUri, member, p.PropertyType, options,
                                    ref syntheticQNamePrefixIndex, optionsNs, null, instanceNs);
                            }
                            else
                            {
                                writer.WriteAttributeString(p.Name, p.NamespaceUri,
                                    NormalizeAttributeText(p.Name, p.NamespaceUri, Scalar.FormatDeclared(member, p.PropertyType)));
                            }
                        }
                    }
                    info.ExtensionData?.WriteAttributes(writer, value, info);
                    if (info.Wildcards is not null) WriteWildcardAttributes(writer, value, info, options);
                    for (int i = 0; i < properties.Length; i++)
                    {
                        if (sink.IsCompleted) return;
                        var p = properties[i];
                        if (p.Kind == XmlMemberKind.Attribute) continue;
                        cancellationToken.ThrowIfCancellationRequested();
                        var member = p.Get(value);
                        if (!ShouldWriteMember(p, value, member, options)) continue;
                        if (p.Kind == XmlMemberKind.Text)
                        {
                            if (member is not null)
                            {
                                if (p.ActualType == typeof(Stream))
                                {
                                    if (member is Stream textStream)
                                        WriteStreamElementContent(writer, textStream, options);
                                    else
                                        ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                                }
                                else if (member is byte[] textBytes && TryWriteXopBinary(writer, textBytes, options))
                                {
                                }
                                else if (member is ReadOnlyMemory<byte> textRom && TryWriteXopBinary(writer, textRom, options))
                                {
                                }
                                else if (member is Memory<byte> textMem && TryWriteXopBinary(writer, textMem, options))
                                {
                                }
                                else if (Scalar.IsQualifiedName(p.ActualType))
                                {
                                    WriteQualifiedNameText(writer, member, p.PropertyType, options,
                                        ref syntheticQNamePrefixIndex, optionsNs, null, instanceNs);
                                }
                                else
                                {
                                    string text = Scalar.FormatDeclared(member, p.PropertyType);
                                    if (text.Length == 0 && p.IsNullableValueType)
                                        ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                    await WriteStringStreamingAsync(writer, sink, text, cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                            else if (p.IsRequired || !p.IsNullableValueType)
                            {
                                ThrowHelper.ThrowXmlProcessingException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
                            }
                        }
                        else if (p.ChoiceInfo is { } choice)
                        {
                            if (choice.IsCollection)
                            {
                                var unwrappedShape = options.GetCollection(p.PropertyType);
                                if (unwrappedShape.ItemType is null || unwrappedShape.IsDictionary)
                                    ThrowHelper.ThrowNotSupportedException($"Choice collection member '{p.Name}' requires a non-dictionary collection type.");
                                if (member is null)
                                {
                                    if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                                    continue;
                                }
                                if (!p.PropertyType.IsInstanceOfType(member))
                                    ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                                bool addedMember = false;
                                if (active is not null && active.Contains(member))
                                {
                                    if (options.EffectiveIgnoreReferenceCycles) continue;
                                    ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                                }
                                active ??= [with(ReferenceEqualityComparer.Instance)];
                                addedMember = active.Add(member);
                                try
                                {
                                    List<object>? idValues = choice.Identifier is { } idInfo ? XmlChoiceInfo.ReadIdentifierValues(idInfo.Get(value)) : null;
                                    int idx = 0;
                                    foreach (var item in (IEnumerable)member)
                                    {
                                        if (sink.IsCompleted) return;
                                        cancellationToken.ThrowIfCancellationRequested();
                                        object? idVal = null;
                                        if (idValues is not null)
                                        {
                                            if (idx >= idValues.Count)
                                                ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has fewer elements than the choice collection.");
                                            idVal = idValues[idx];
                                        }
                                        XmlChoiceBranch branch = choice.ResolveWriteBranch(item, idVal, options);
                                        await WriteElementStreamingAsync(writer, sink, branch.Name, branch.NamespaceUri, item,
                                            branch.Type, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                        if (sink.IsCompleted) return;
                                        wroteChild = true;
                                        idx++;
                                        if (sink.ShouldFlush)
                                        {
                                            await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                            if (sink.IsCompleted) return;
                                        }
                                    }
                                    if (idValues is not null && idx != idValues.Count)
                                        ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has more elements than the choice collection.");
                                }
                                finally { if (addedMember) active!.Remove(member); }
                            }
                            else
                            {
                                if (member is null)
                                {
                                    if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                                    continue;
                                }
                                object? idVal = choice.Identifier?.Get(value);
                                XmlChoiceBranch branch = choice.ResolveWriteBranch(member, idVal, options);
                                await WriteElementStreamingAsync(writer, sink, branch.Name, branch.NamespaceUri, member,
                                    branch.Type, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                        else if (p.IsScalar && !hasConverters && p.Converter is null && (!p.ActualType.IsEnum || options.FindConverter(p.PropertyType, rootInfo) is null) && member is not null)
                        {
                            if (depth + 1 >= options.MaxDepth)
                                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                            VerifySelectedEditionName(p.Name, options);
                            if (!p.ActualType.IsInstanceOfType(member)) ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                            if (layoutContent) WriteLayout(writer, depth + 1, options);
                            writer.WriteStartElement(p.Name, p.NamespaceUri);
                            await WriteScalarElementContentStreamingAsync(writer, sink, member, p.ActualType, options, cancellationToken).ConfigureAwait(false);
                            if (sink.IsCompleted) return;
                            writer.WriteEndElement();
                            wroteChild = true;
                            if (sink.ShouldFlush)
                            {
                                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                            }
                        }
                        else if (p.IsUnwrappedCollection)
                        {
                            var unwrappedShape = options.GetCollection(p.PropertyType);
                            if (unwrappedShape.ItemType is null || unwrappedShape.IsDictionary)
                                ThrowHelper.ThrowNotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                            if (member is null)
                            {
                                if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                                continue;
                            }
                            if (!p.PropertyType.IsInstanceOfType(member))
                            {
                                ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                            }
                            bool trackActive = !Scalar.IsSupported(unwrappedShape.ItemType);
                            bool addedMember = false;
                            if (trackActive)
                            {
                                if (active is not null && active.Contains(member))
                                {
                                    if (options.EffectiveIgnoreReferenceCycles) continue;
                                    ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                                }
                                active ??= [with(ReferenceEqualityComparer.Instance)];
                                addedMember = active.Add(member);
                            }
                            try
                            {
                                if (!unwrappedShape.ItemType.IsValueType && member is object[] unwrappedArray)
                                {
                                    for (int u = 0; u < unwrappedArray.Length; u++)
                                    {
                                        if (sink.IsCompleted) return;
                                        cancellationToken.ThrowIfCancellationRequested();
                                        await WriteElementStreamingAsync(writer, sink, p.Name, p.NamespaceUri, unwrappedArray[u],
                                            unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                        if (sink.IsCompleted) return;
                                        wroteChild = true;
                                        if (sink.ShouldFlush)
                                        {
                                            await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                            if (sink.IsCompleted) return;
                                        }
                                    }
                                }
                                else if (unwrappedShape.IsAsyncEnumerable)
                                {
                                    IAsyncEnumerator<object?> asyncEnum = p.AsyncEnumeratorFactory is not null
                                        ? p.AsyncEnumeratorFactory(member, cancellationToken)
                                        : CreateReflectionAsyncEnumeratorForStreaming(member, unwrappedShape.ItemType, cancellationToken);
                                    try
                                    {
                                        while (await asyncEnum.MoveNextAsync().ConfigureAwait(false))
                                        {
                                            if (sink.IsCompleted) return;
                                            cancellationToken.ThrowIfCancellationRequested();
                                            await WriteElementStreamingAsync(writer, sink, p.Name, p.NamespaceUri, asyncEnum.Current,
                                                unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                            if (sink.IsCompleted) return;
                                            wroteChild = true;
                                            await sink.FlushPendingAsync(cancellationToken).ConfigureAwait(false);
                                            if (sink.IsCompleted) return;
                                        }
                                    }
                                    finally
                                    {
                                        await asyncEnum.DisposeAsync().ConfigureAwait(false);
                                    }
                                }
                                else
                                {
                                    foreach (var item in (IEnumerable)member)
                                    {
                                        if (sink.IsCompleted) return;
                                        cancellationToken.ThrowIfCancellationRequested();
                                        await WriteElementStreamingAsync(writer, sink, p.Name, p.NamespaceUri, item,
                                            unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
                                        if (sink.IsCompleted) return;
                                        wroteChild = true;
                                        if (sink.ShouldFlush)
                                        {
                                            await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                            if (sink.IsCompleted) return;
                                        }
                                    }
                                }
                            }
                            finally { if (addedMember) active!.Remove(member); }
                        }
                        else
                        {
                            if (member is null && !p.IsRequired && (!p.IsCollectionNullable || (p.IgnoreCondition is null && options.IgnoreNullValues))) continue;
                            string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                            string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                            await WriteElementStreamingAsync(writer, sink, p.Name, p.NamespaceUri, member, p.PropertyType,
                                options, active, depth + 1, rootInfo, layoutContent, null, false, itemName, itemNs, cancellationToken, p.Converter, p.AsyncEnumeratorFactory,
                                p.CollectionItemRules, 0, refResolver).ConfigureAwait(false);
                            if (sink.IsCompleted) return;
                            wroteChild = true;
                            if (sink.ShouldFlush)
                            {
                                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                            }
                        }
                    }
                    if (info.MixedContent is { } mixedContent)
                    {
                        await WriteMixedContentStreamingAsync(writer, sink, value, mixedContent, info, options, active, depth, rootInfo, refResolver, cancellationToken).ConfigureAwait(false);
                        if (sink.IsCompleted) return;
                    }
                    if (info.ExtensionData is { } extensionData && extensionData.WriteElements(writer, value, info, options, depth + 1, layoutContent))
                        wroteChild = true;
                    if (info.Wildcards is { HasElements: true } wildcards)
                    {
                        XmlWildcardElementBucket[] buckets = wildcards.ElementBuckets;
                        for (int b = 0; b < buckets.Length; b++)
                        {
                            XmlWildcardElementBucket bucket = buckets[b];
                            if (bucket.Get(value) is not { Count: > 0 } wildcardElements) continue;
                            for (int e = 0; e < wildcardElements.Count; e++)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                var wildcard = StartWildcardElement(writer, wildcardElements[e], bucket, info, options, depth + 1, layoutContent);
                                await WriteCapturedContentAsync(writer, sink, wildcard, cancellationToken).ConfigureAwait(false);
                                if (sink.IsCompleted) return;
                                writer.WriteEndElement();
                                wroteChild = true;
                                if (sink.ShouldFlush)
                                {
                                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                                    if (sink.IsCompleted) return;
                                }
                            }
                        }
                    }
                    info.OnSerialized?.Invoke(value);
                    }
                }
            }
            finally { if (addedToActive) active!.Remove(value); }
        }
        if (layoutContent && wroteChild) WriteLayout(writer, depth, options);
        writer.WriteEndElement();
        if (sink.ShouldFlush) await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask WriteMixedContentStreamingAsync(
        CoreUtf8XmlWriter writer,
        StreamingBufferSink sink,
        object owner,
        XmlMixedContentInfo mixedContent,
        XmlTypeInfo ownerInfo,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        XmlTypeInfo? rootInfo,
        XmlReferenceResolver? refResolver,
        CancellationToken cancellationToken)
    {
        object? raw = mixedContent.Get(owner);
        if (raw is null) return;

        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
        {
            if (raw is not IEnumerable<Nodes.XmlNode> nodes)
            {
                ThrowHelper.ThrowValueNotAssignable(mixedContent.MemberType);
                return;
            }
            foreach (Nodes.XmlNode? node in nodes)
            {
                if (sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();
                if (node is null)
                    ThrowHelper.ThrowInvalidOperationException($"Mixed-content node list on '{ownerInfo.Type}' cannot contain null XmlNode entries.");
                if (node is Nodes.XmlElementNode elemNode)
                {
                    Nodes.XmlElementNode started = elemNode.WriteStart(writer, elemNode.LocalName, elemNode.NamespaceUri, depth + 1, options);
                    await WriteCapturedContentAsync(writer, sink, started, cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                    writer.WriteEndElement();
                }
                else
                {
                    node.WriteTo(writer);
                }
                if (sink.ShouldFlush)
                {
                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                }
            }
            return;
        }

        if (raw is not IEnumerable items)
        {
            ThrowHelper.ThrowValueNotAssignable(mixedContent.MemberType);
            return;
        }

        foreach (object? item in items)
        {
            if (sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null)
                ThrowHelper.ThrowInvalidOperationException($"Mixed-content sequence on '{ownerInfo.Type}' cannot contain null entries.");
            if (item is string textValue)
            {
                await WriteStringStreamingAsync(writer, sink, textValue, cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
                continue;
            }
            if (mixedContent.AllowsAnyElement && item is Nodes.XmlElementNode anyNode)
            {
                Nodes.XmlElementNode started = anyNode.WriteStart(writer, anyNode.LocalName, anyNode.NamespaceUri, depth + 1, options);
                await WriteCapturedContentAsync(writer, sink, started, cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
                writer.WriteEndElement();
                if (sink.ShouldFlush)
                {
                    await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (sink.IsCompleted) return;
                }
                continue;
            }
            if (!mixedContent.TryMatchWrite(item.GetType(), out XmlChoiceBranch? branch))
                ThrowHelper.ThrowNotSupportedException($"Mixed-content value of runtime type '{item.GetType()}' is not declared on '{ownerInfo.Type}'.");
            await WriteElementStreamingAsync(writer, sink, branch!.Name, branch.NamespaceUri, item, branch.Type,
                options, active, depth + 1, rootInfo, layoutBefore: false, discriminator: null, participatingRoot: false,
                collectionItemName: null, collectionItemNamespace: null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
            if (sink.IsCompleted) return;
            if (sink.ShouldFlush)
            {
                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
            }
        }
    }

    private static void WriteIntDictionaryEntrySync(CoreUtf8XmlWriter writer, string rawKey, int entryValue,
        int depth, XmlSerializerOptions options, bool layoutContent, XmlNamingPolicy? keyPolicy, HashSet<string>? keys)
    {
        string attrKey = PrepareDictionaryEntryKey(rawKey, depth, options, keyPolicy, keys);
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteStartElement("Entry", "");
        writer.WriteAttributeString("key", attrKey);
        if (depth + 2 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (layoutContent) WriteLayout(writer, depth + 2, options);
        writer.WriteStartElement("Value", "");
        StackBuffer16<byte> intStorage = default;
        Span<byte> intBuf = intStorage.AsSpan();
        System.Buffers.Text.Utf8Formatter.TryFormat(entryValue, intBuf, out int written);
        writer.WriteValidatedAscii(intBuf[..written]);
        writer.WriteEndElement();
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteEndElement();
    }

    private static async ValueTask WriteDictionaryEntryStreamingAsync(CoreUtf8XmlWriter writer, StreamingBufferSink sink,
        object rawKey, Type keyType, object? entryValue, Type valueType, XmlSerializerOptions options, HashSet<object>? active,
        int depth, XmlTypeInfo? rootInfo, bool layoutContent, XmlNamingPolicy? keyPolicy, HashSet<string>? keys,
        CancellationToken cancellationToken, XmlReferenceResolver? refResolver = null)
    {
        if (depth + 1 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException("XML depth limit exceeded.");
        if (Scalar.IsQualifiedName(keyType))
        {
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            writer.WriteStartElement("Entry", "");
            int keyPrefixIndex = 0;
            WriteQualifiedNameAttribute(writer, null, "key", null, rawKey, keyType, options, ref keyPrefixIndex, options.FrozenNamespaces);
        }
        else
        {
            string attrKey;
            if (keyType == typeof(string))
            {
                string? key = (string)rawKey;
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
                ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
                if (keyPolicy is not null)
                {
                    key = keyPolicy.ConvertName(key) ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
                    if (!keys!.Add(key)) ThrowHelper.ThrowXmlProcessingException("Dictionary key naming policy produced a duplicate key.");
                }
                attrKey = key;
            }
            else
            {
                attrKey = Scalar.Format(rawKey, keyType);
            }
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            writer.WriteStartElement("Entry", "");
            writer.WriteAttributeString("key", attrKey);
        }
        await WriteElementStreamingAsync(writer, sink, "Value", "", entryValue, valueType, options, active,
            depth + 2, rootInfo, layoutContent, null, false, null, null, cancellationToken, refResolver: refResolver).ConfigureAwait(false);
        if (sink.IsCompleted) return;
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteEndElement();
    }

    private static ValueTask WriteScalarElementContentStreamingAsync(CoreUtf8XmlWriter writer, StreamingBufferSink sink,
        object value, Type actualType, XmlSerializerOptions options, CancellationToken cancellationToken)
    {
        if (value is string s)
        {
            if (s.Length == 0) return default;
            if (s.Length <= StreamingStringChunkChars)
            {
                writer.WriteString(s);
                return default;
            }
            return WriteStringStreamingAsync(writer, sink, s, cancellationToken);
        }
        if (value is byte[] bytes && TryWriteXopBinary(writer, bytes, options))
            return default;
        if (value is ReadOnlyMemory<byte> rom && TryWriteXopBinary(writer, rom, options))
            return default;
        if (value is Memory<byte> mem && TryWriteXopBinary(writer, mem, options))
            return default;
        if (Scalar.IsQualifiedName(actualType))
        {
            WriteQualifiedNameElementContent(writer, value, actualType, options);
            return default;
        }
        {
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            if (Scalar.TryFormatAsciiUtf8(value, actualType, buf, out int written))
            {
                if (written > 0) writer.WriteValidatedAscii(buf[..written]);
                return default;
            }
        }
        string scalarText = Scalar.Format(value, actualType);
        if (scalarText.Length == 0) return default;
        if (scalarText.Length <= StreamingStringChunkChars)
        {
            writer.WriteString(scalarText);
            return default;
        }
        return WriteStringStreamingAsync(writer, sink, scalarText, cancellationToken);
    }

    private static async ValueTask WriteCapturedContentAsync(CoreUtf8XmlWriter writer, StreamingBufferSink sink,
        Nodes.XmlElementNode captured, CancellationToken cancellationToken)
    {
        var cursor = new Nodes.XmlElementNode.ContentCursor(captured);
        while (cursor.WriteNext(writer, out string? text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (text is not null)
            {
                await WriteStringStreamingAsync(writer, sink, text, cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
            }
            if (sink.ShouldFlush)
            {
                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
            }
        }
    }

    private static async ValueTask WriteStringStreamingAsync(CoreUtf8XmlWriter writer, StreamingBufferSink sink,
        string text, CancellationToken cancellationToken)
    {
        if (text.Length <= StreamingStringChunkChars)
        {
            writer.WriteString(text);
            return;
        }
        // Validate complete string before emitting partial chunks so invalid characters fail cleanly.
        Internal.FastWriteValidation.ValidateSpan(text);
        int offset = 0;
        while (offset < text.Length)
        {
            if (sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(StreamingStringChunkChars, text.Length - offset);
            if (offset + count < text.Length && char.IsHighSurrogate(text[offset + count - 1]))
                count--;
            writer.WriteStringSegment(text, offset, count);
            offset += count;
            if (sink.ShouldFlush)
            {
                await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (sink.IsCompleted) return;
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection async enumerable adapter is only reached when XmlPropertyInfo.WithAsyncEnumerable<T>() was not supplied by a generated XmlSerializerContext; reflection entrypoints carry RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection async enumerable adapter is only reached when XmlPropertyInfo.WithAsyncEnumerable<T>() was not supplied by a generated XmlSerializerContext; reflection entrypoints carry RequiresDynamicCode.")]
    private static IAsyncEnumerator<object?> CreateReflectionAsyncEnumeratorForStreaming(object source, Type itemType, CancellationToken cancellationToken) =>
        CollectionShape.CreateReflectionAsyncEnumerator(source, itemType, cancellationToken);

    internal abstract class StreamingBufferSink : IBufferWriter<byte>, IDisposable
    {
        public abstract bool ShouldFlush { get; }
        public virtual bool IsCompleted => false;
        public abstract void Advance(int count);
        public abstract Memory<byte> GetMemory(int sizeHint = 0);
        public abstract Span<byte> GetSpan(int sizeHint = 0);
        public abstract ValueTask FlushThresholdAsync(CancellationToken cancellationToken);
        public virtual ValueTask FlushPendingAsync(CancellationToken cancellationToken) => FlushThresholdAsync(cancellationToken);
        public abstract ValueTask FlushFinalAsync(CancellationToken cancellationToken);
        public abstract ValueTask WriteAndFlushChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken);
        public abstract ValueTask WriteAndFlushFinalAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken);
        public virtual void Dispose() { }
    }

    private sealed class PipeWriterSink : StreamingBufferSink
    {
        private readonly PipeWriter _pipeWriter;
        private readonly int _flushThreshold;
        private long _unflushedBytes;
        private bool _isCompleted;

        public PipeWriterSink(PipeWriter pipeWriter, int flushThreshold)
        {
            _pipeWriter = pipeWriter;
            _flushThreshold = flushThreshold;
        }

        public override bool ShouldFlush => _unflushedBytes >= _flushThreshold;
        public override bool IsCompleted => _isCompleted;

        public override void Advance(int count)
        {
            _pipeWriter.Advance(count);
            _unflushedBytes += count;
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => _pipeWriter.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _pipeWriter.GetSpan(sizeHint);

        public override ValueTask FlushThresholdAsync(CancellationToken cancellationToken)
        {
            if (_unflushedBytes == 0) return default;
            _unflushedBytes = 0;
            return FlushCoreAsync(cancellationToken);
        }

        public override ValueTask FlushFinalAsync(CancellationToken cancellationToken)
        {
            if (_isCompleted) return default;
            _unflushedBytes = 0;
            return FlushCoreAsync(cancellationToken);
        }

        public override ValueTask WriteAndFlushChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            if (_isCompleted) return default;
            CopyToPipe(_pipeWriter, chunk.Span);
            _unflushedBytes = 0;
            return FlushCoreAsync(cancellationToken);
        }

        public override ValueTask WriteAndFlushFinalAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            if (_isCompleted) return default;
            if (!chunk.IsEmpty) CopyToPipe(_pipeWriter, chunk.Span);
            _unflushedBytes = 0;
            return FlushCoreAsync(cancellationToken);
        }

        private static void CopyToPipe(PipeWriter writer, ReadOnlySpan<byte> source)
        {
            while (!source.IsEmpty)
            {
                Span<byte> dst = writer.GetSpan(source.Length);
                if (dst.IsEmpty)
                    ThrowHelper.ThrowInvalidOperationException("The destination buffer writer returned an empty span.");
                int toCopy = Math.Min(source.Length, dst.Length);
                source[..toCopy].CopyTo(dst);
                writer.Advance(toCopy);
                source = source[toCopy..];
            }
        }

        private async ValueTask FlushCoreAsync(CancellationToken cancellationToken)
        {
            FlushResult result = await _pipeWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (result.IsCanceled)
                ThrowHelper.ThrowOperationCanceledException(cancellationToken);
            if (result.IsCompleted)
                _isCompleted = true;
        }
    }

    private sealed class PooledStreamSink : StreamingBufferSink
    {
        [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the output Stream lifetime; PooledStreamSink leaves the stream open.")]
        private readonly Stream _stream;
        private readonly int _flushThreshold;
        private byte[]? _buffer;
        private int _written;
        private bool _disposed;

        public PooledStreamSink(Stream stream, int flushThreshold)
        {
            _stream = stream;
            _flushThreshold = flushThreshold;
        }

        public override bool ShouldFlush => _written >= _flushThreshold;

        public override void Advance(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (_buffer is null || count > _buffer.Length - _written)
                ThrowHelper.ThrowInvalidOperationException("Cannot advance past the end of the pooled buffer.");
            _written += count;
        }

        public override Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsMemory(_written);
        }

        public override Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsSpan(_written);
        }

        private void EnsureCapacity(int sizeHint)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int required = Math.Max(sizeHint, 1);
            if (_buffer is null)
            {
                int initialSize = Math.Max(Math.Clamp(_flushThreshold, 256, 256 * 1024), required);
                _buffer = ArrayPool<byte>.Shared.Rent(initialSize);
                return;
            }
            byte[] buf = _buffer;
            if (buf.Length - _written >= required) return;
            long minNeeded = (long)_written + required;
            if (minNeeded > Array.MaxLength)
                ThrowHelper.ThrowInvalidOperationException("Streaming XML buffer capacity exceeded.");
            int target = (int)Math.Min(Math.Max((long)buf.Length * 2, minNeeded), Array.MaxLength);
            byte[] next = ArrayPool<byte>.Shared.Rent(target);
            buf.AsSpan(0, _written).CopyTo(next);
            _buffer = next;
            ZeroingArrayPool.Return(buf);
        }

        public override ValueTask FlushThresholdAsync(CancellationToken cancellationToken)
        {
            if (_written == 0) return default;
            int count = _written;
            _written = 0;
            return _stream.WriteAsync(_buffer.AsMemory(0, count), cancellationToken);
        }

        public override async ValueTask FlushFinalAsync(CancellationToken cancellationToken)
        {
            if (_written > 0)
            {
                int count = _written;
                _written = 0;
                await _stream.WriteAsync(_buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        }

        public override ValueTask WriteAndFlushChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            if (chunk.IsEmpty) return default;
            if (_written == 0) return _stream.WriteAsync(chunk, cancellationToken);
            return WriteBufferedAndChunkAsync(chunk, cancellationToken);
        }

        public override async ValueTask WriteAndFlushFinalAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            if (_written > 0)
            {
                int count = _written;
                _written = 0;
                await _stream.WriteAsync(_buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }
            if (!chunk.IsEmpty)
            {
                await _stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
            }
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        }

        private async ValueTask WriteBufferedAndChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            int count = _written;
            _written = 0;
            await _stream.WriteAsync(_buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
        }

        public override void Dispose()
        {
            _disposed = true;
            byte[]? buf = _buffer;
            _buffer = null;
            _written = 0;
            if (buf is not null)
                ZeroingArrayPool.Return(buf);
            base.Dispose();
        }
    }
}
