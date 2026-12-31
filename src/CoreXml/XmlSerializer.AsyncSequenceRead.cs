using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="Stream"/> using the selected framing mode and optional root/item overrides.</summary>
    /// <remarks>Single-use and cold. Input remains open at its potentially read-ahead offset. Completion validates EOF; early disposal releases pooled buffers without draining the tail.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        Stream xml,
        XmlAsyncSequenceMode mode,
        XmlSerializerOptions? options = null,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return StartStreamingSequenceFromStream<T>(xml, mode, Prepare(options), itemTypeInfo: null, rootOverride, itemName, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="Stream"/> using source-generated or custom context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        Stream xml,
        XmlSerializerContext context,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        return StartStreamingSequenceFromStream<T>(xml, mode, Prepare(context.Options), itemTypeInfo: null, rootOverride, itemName, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="Stream"/> using explicit item metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        Stream xml,
        XmlSerializerOptions options,
        XmlTypeInfo<T> typeInfo,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return StartStreamingSequenceFromStream<T>(xml, mode, Prepare(options), itemTypeInfo: typeInfo, rootOverride, itemName, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a wrapped XML document in a <see cref="PipeReader"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        PipeReader utf8Xml,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        return StartStreamingSequenceFromPipe<T>(utf8Xml, XmlAsyncSequenceMode.WrappedDocument, Prepare(options), itemTypeInfo: null, rootOverride: default, itemName: null, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="PipeReader"/> using the selected framing mode and optional root/item overrides.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        PipeReader utf8Xml,
        XmlAsyncSequenceMode mode,
        XmlSerializerOptions? options = null,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        return StartStreamingSequenceFromPipe<T>(utf8Xml, mode, Prepare(options), itemTypeInfo: null, rootOverride, itemName, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="PipeReader"/> using source-generated or custom context metadata.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        PipeReader utf8Xml,
        XmlSerializerContext context,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        return StartStreamingSequenceFromPipe<T>(utf8Xml, mode, Prepare(context.Options), itemTypeInfo: null, rootOverride, itemName, cancellationToken);
    }

    /// <summary>Asynchronously pulls items of <typeparamref name="T"/> from a <see cref="PipeReader"/> using explicit item metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        PipeReader utf8Xml,
        XmlSerializerOptions options,
        XmlTypeInfo<T> typeInfo,
        XmlAsyncSequenceMode mode = XmlAsyncSequenceMode.WrappedDocument,
        XmlRootOverride rootOverride = default,
        XmlExpandedName? itemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return StartStreamingSequenceFromPipe<T>(utf8Xml, mode, Prepare(options), itemTypeInfo: typeInfo, rootOverride, itemName, cancellationToken);
    }

    private readonly struct PreparedStreamingSequence
    {
        public readonly Type ItemType;
        public readonly XmlAsyncSequenceMode Mode;
        public readonly XmlExpandedName RootName;
        public readonly XmlExpandedName ItemElementName;
        public readonly XmlTypeInfo? ItemInfo;
        public readonly XmlTypeInfo? ExplicitItemInfo;
        public readonly XmlRootOverride RootOverride;
        public readonly bool UseBufferedItemFallback;

        public PreparedStreamingSequence(
            Type itemType,
            XmlAsyncSequenceMode mode,
            XmlExpandedName rootName,
            XmlExpandedName itemElementName,
            XmlTypeInfo? itemInfo,
            XmlTypeInfo? explicitItemInfo,
            XmlRootOverride rootOverride,
            bool useBufferedItemFallback)
        {
            ItemType = itemType;
            Mode = mode;
            RootName = rootName;
            ItemElementName = itemElementName;
            ItemInfo = itemInfo;
            ExplicitItemInfo = explicitItemInfo;
            RootOverride = rootOverride;
            UseBufferedItemFallback = useBufferedItemFallback;
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static PreparedStreamingSequence PrepareStreamingSequenceRead(
        Type itemType,
        XmlAsyncSequenceMode mode,
        XmlSerializerOptions options,
        XmlTypeInfo? itemTypeInfo,
        XmlRootOverride rootOverride,
        XmlExpandedName? itemName,
        CancellationToken cancellationToken)
    {
        ValidateAsyncSequenceMode(mode);
        cancellationToken.ThrowIfCancellationRequested();
        itemType = ValidateRootType(itemType);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: false);
        if (mode == XmlAsyncSequenceMode.FramedDocuments && itemName is not null)
            ThrowHelper.ThrowNotSupportedException("An item element name override is only valid in WrappedDocument mode.");
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            ThrowHelper.ThrowNotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        XmlConverter? itemConverter = options.FindConverter(itemType, itemTypeInfo);
        if (itemConverter is not null and not Nodes.XmlElementNodeConverter)
            ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
        ValidateRootContract(options, itemTypeInfo);
        if (options.GetCollection(itemType).IsAsyncEnumerable)
            ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> as a sequence item is not supported; use a collection type or wrap in a contract element.");

        bool hasExplicitItemInfo = itemTypeInfo is not null;
        XmlTypeInfo? resolvedItemInfo = itemTypeInfo;
        if (itemConverter is null && !Scalar.IsSupported(itemType) && options.GetCollection(itemType).ItemType is null)
        {
            Type actual = Nullable.GetUnderlyingType(itemType) ?? itemType;
            XmlTypeInfo info = itemTypeInfo is not null && (itemTypeInfo.Type == itemType || itemTypeInfo.Type == actual)
                ? itemTypeInfo
                : options.GetTypeInfoCore(actual);
            VerifySelectedEditionMemberNames(info.PolymorphicBase ?? info, options);
            resolvedItemInfo = info;
        }

        XmlExpandedName rootName;
        XmlExpandedName itemElementName;
        if (mode == XmlAsyncSequenceMode.WrappedDocument)
        {
            string wrapperLocal = rootOverride.RootName ?? "List";
            string wrapperNs = rootOverride.RootNamespace ?? rootOverride.DefaultElementNamespace ?? string.Empty;
            VerifySelectedEditionName(wrapperLocal, options);
            if (string.Equals(wrapperNs, Xmlns, StringComparison.Ordinal))
                ThrowHelper.ThrowNotSupportedException("The reserved xmlns name cannot be an asynchronous root.");
            rootName = new XmlExpandedName(wrapperLocal, wrapperNs);

            if (itemName is { } explicitItem)
            {
                VerifySelectedEditionName(explicitItem.Name, options);
                if (string.Equals(explicitItem.Namespace, Xmlns, StringComparison.Ordinal))
                    ThrowHelper.ThrowNotSupportedException("The reserved xmlns name cannot be a sequence item namespace.");
                itemElementName = explicitItem;
            }
            else
            {
                itemElementName = new XmlExpandedName("Item", rootOverride.DefaultElementNamespace ?? string.Empty);
            }
        }
        else
        {
            XmlTypeInfo? tempInfo = resolvedItemInfo;
            rootName = ResolveRootName(itemType, options, ref tempInfo, rootOverride);
            resolvedItemInfo ??= tempInfo;
            VerifySelectedEditionName(rootName.Name, options);
            if (string.Equals(rootName.Namespace, Xmlns, StringComparison.Ordinal))
                ThrowHelper.ThrowNotSupportedException("The reserved xmlns name cannot be an asynchronous root.");
            itemElementName = rootName;
        }

        bool useBufferedItemFallback = options.PreservesReferences ||
            resolvedItemInfo?.IsUnion == true ||
            GraphContainsUnion(itemType, resolvedItemInfo, options, hasExplicitItemInfo);

        return new PreparedStreamingSequence(
            itemType,
            mode,
            rootName,
            itemElementName,
            resolvedItemInfo,
            hasExplicitItemInfo ? resolvedItemInfo : null,
            rootOverride,
            useBufferedItemFallback);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static StreamingSequenceAsyncEnumerable<T> StartStreamingSequenceFromStream<T>(
        Stream xml,
        XmlAsyncSequenceMode mode,
        XmlSerializerOptions options,
        XmlTypeInfo<T>? itemTypeInfo,
        XmlRootOverride rootOverride,
        XmlExpandedName? itemName,
        CancellationToken cancellationToken)
    {
        PreparedStreamingSequence prepared = PrepareStreamingSequenceRead(typeof(T), mode, options, itemTypeInfo, rootOverride, itemName, cancellationToken);
        return new StreamingSequenceAsyncEnumerable<T>(xml, pipeReader: null, options, prepared, cancellationToken);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static StreamingSequenceAsyncEnumerable<T> StartStreamingSequenceFromPipe<T>(
        PipeReader utf8Xml,
        XmlAsyncSequenceMode mode,
        XmlSerializerOptions options,
        XmlTypeInfo<T>? itemTypeInfo,
        XmlRootOverride rootOverride,
        XmlExpandedName? itemName,
        CancellationToken cancellationToken)
    {
        PreparedStreamingSequence prepared = PrepareStreamingSequenceRead(typeof(T), mode, options, itemTypeInfo, rootOverride, itemName, cancellationToken);
        return new StreamingSequenceAsyncEnumerable<T>(stream: null, utf8Xml, options, prepared, cancellationToken);
    }

    private sealed class StreamingSequenceAsyncEnumerable<T>(
        Stream? stream,
        PipeReader? pipeReader,
        XmlSerializerOptions options,
        PreparedStreamingSequence prepared,
        CancellationToken methodToken) : IAsyncEnumerable<T?>
    {
        private int _acquired;

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Entry points enforce RequiresUnreferencedCode or bind an XmlSerializerContext.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Entry points enforce RequiresDynamicCode or bind an XmlSerializerContext.")]
        public IAsyncEnumerator<T?> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _acquired, 1, 0) != 0)
                throw new InvalidOperationException("The XML enumerable is single-use.");
            return new StreamingSequenceAsyncEnumerator<T>(stream, pipeReader, options, prepared, methodToken, cancellationToken);
        }
    }

    private sealed class StreamingSequenceAsyncEnumerator<T> : IAsyncEnumerator<T?>
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the input Stream lifetime; sequence enumerator never closes the caller stream.")]
        private readonly Stream? _stream;
        private readonly PipeReader? _callerPipeReader;
        private readonly XmlSerializerOptions _options;
        private readonly PreparedStreamingSequence _prepared;
        private readonly CancellationToken _token;
        private readonly CancellationTokenSource? _linked;

        private enum FramedReadState : byte
        {
            AwaitingSeparator,
            InDocument,
            AwaitingPostRootSeparator,
            Done
        }

        private int _busy;
        private bool _terminal;
        private bool _initialized;
        private bool _firstRead = true;
        private bool _isTranscoded;
        private ByteDeclarationMode _declarationMode;
        private FramedReadState _framedState = FramedReadState.AwaitingSeparator;

        private PipeReader? _ownedPipeReader;
        private PipeReader? _transcodedPipeReader;
        private XmlTranscodingReadStream? _transcodingStream;
        private PipeReader? _activeReader;
        private Utf8XmlReaderState _state;
        private StreamingDeserializer.ReadWorkspace? _workspace;
        private Internal.XmlStreamingRetryState _retryState;
        private long _separatorScannedBytes;

        public T? Current { get; private set; }

        public StreamingSequenceAsyncEnumerator(
            Stream? stream,
            PipeReader? pipeReader,
            XmlSerializerOptions options,
            PreparedStreamingSequence prepared,
            CancellationToken methodToken,
            CancellationToken cancellationToken)
        {
            _stream = stream;
            _callerPipeReader = pipeReader;
            _options = options;
            _prepared = prepared;
            if (methodToken.CanBeCanceled && cancellationToken.CanBeCanceled && methodToken != cancellationToken)
            {
                _linked = CancellationTokenSource.CreateLinkedTokenSource(methodToken, cancellationToken);
                _token = _linked.Token;
            }
            else
            {
                _token = methodToken.CanBeCanceled ? methodToken : cancellationToken;
            }
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Entry points enforce RequiresUnreferencedCode or bind an XmlSerializerContext.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Entry points enforce RequiresDynamicCode or bind an XmlSerializerContext.")]
        public ValueTask<bool> MoveNextAsync()
        {
            Enter();
            return MoveCoreAsync();
        }

        private void Enter()
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                throw new InvalidOperationException("Overlapping XML enumeration operations are prohibited.");
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private async ValueTask<bool> MoveCoreAsync()
        {
            try
            {
                if (_terminal) return false;
                _token.ThrowIfCancellationRequested();

                if (!_initialized)
                {
                    InitializeReader();
                }

                return _prepared.Mode == XmlAsyncSequenceMode.WrappedDocument
                    ? await MoveWrappedAsync().ConfigureAwait(false)
                    : await MoveFramedAsync().ConfigureAwait(false);
            }
            catch
            {
                await CleanupAsync().ConfigureAwait(false);
                throw;
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }

        private void InitializeReader()
        {
            _initialized = true;
            if (_stream is not null)
            {
                Stream source = _stream is XmlUtf8TransportStream transport ? transport.Input : _stream;
                _declarationMode = _stream is XmlTranscodingReadStream trans
                    ? (trans.IsTransport ? ByteDeclarationMode.Transport : ByteDeclarationMode.CustomEncoding)
                    : _stream is XmlUtf8TransportStream
                        ? ByteDeclarationMode.Utf8Document
                        : ByteDeclarationMode.None;
                _isTranscoded = _declarationMode is not (ByteDeclarationMode.None or ByteDeclarationMode.Utf8Document);
                _ownedPipeReader = PipeReader.Create(source, StreamReaderOptions.Get(_options.DefaultBufferSize));
                _activeReader = _ownedPipeReader;
            }
            else
            {
                _declarationMode = ByteDeclarationMode.None;
                _isTranscoded = false;
                _activeReader = _callerPipeReader;
            }

            bool allowLegacy = _declarationMode == ByteDeclarationMode.None && _options.AllowLatin1AndWindows1252;
            bool allowAdditional = _declarationMode == ByteDeclarationMode.None && _options.EffectiveAllowAdditionalEncodings;
            _state = CreateStreamingState(_options, _isTranscoded
                ? _declarationMode
                : allowAdditional
                    ? ByteDeclarationMode.Utf8DocumentWithAdditional
                    : allowLegacy
                        ? ByteDeclarationMode.Utf8DocumentWithLegacy
                        : ByteDeclarationMode.Utf8Document);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private async ValueTask<bool> MoveWrappedAsync()
        {
            long declScannedBytes = 0;
            while (true)
            {
                ReadResult result = default;
                try
                {
                    result = await _activeReader!.ReadAsync(_token).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (_isTranscoded && _declarationMode != ByteDeclarationMode.Transport)
                {
                    ThrowHelper.ThrowXmlProcessingException(
                        _declarationMode is ByteDeclarationMode.BomUtf16Le or ByteDeclarationMode.BomUtf16Be or ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be
                            ? "Invalid UTF-16 byte sequence."
                            : "Invalid or truncated XML byte sequence.", ex);
                }

                ReadOnlySequence<byte> buffer = result.Buffer;
                if (result.IsCanceled)
                {
                    _activeReader!.AdvanceTo(buffer.Start);
                    ThrowHelper.ThrowOperationCanceledException(_token);
                }

                if (_firstRead)
                {
                    if (!_isTranscoded)
                    {
                        bool allowLegacy = _declarationMode == ByteDeclarationMode.None && _options.AllowLatin1AndWindows1252;
                        bool allowAdditional = _declarationMode == ByteDeclarationMode.None && _options.EffectiveAllowAdditionalEncodings;
                        Encoding? encoding;
                        ByteDeclarationMode detected;
                        bool needMoreBytes;
                        try
                        {
                            encoding = DetectEncoding(buffer, result.IsCompleted, _options, allowLegacy, allowAdditional, ref declScannedBytes, out detected, out needMoreBytes);
                            if (_declarationMode == ByteDeclarationMode.Utf8Document &&
                                detected is ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be or ByteDeclarationMode.BomlessUtf32Le or ByteDeclarationMode.BomlessUtf32Be)
                                ThrowHelper.ThrowXmlProcessingException("UTF-16 without a BOM conflicts with the UTF-8 transport charset.");
                        }
                        catch
                        {
                            _activeReader!.AdvanceTo(buffer.Start);
                            throw;
                        }

                        if (encoding is not null)
                        {
                            _activeReader!.AdvanceTo(buffer.Start);
                            _transcodingStream = XmlTranscodingReadStream.Borrow(_activeReader.AsStream(leaveOpen: true), encoding);
                            _transcodedPipeReader = PipeReader.Create(_transcodingStream, StreamReaderOptions.Get(_options.DefaultBufferSize));
                            _activeReader = _transcodedPipeReader;
                            _declarationMode = detected;
                            _isTranscoded = true;
                            _state = CreateStreamingState(_options, detected);
                            _firstRead = false;
                            continue;
                        }

                        if (needMoreBytes)
                        {
                            _activeReader!.AdvanceTo(buffer.Start, buffer.End);
                            continue;
                        }
                    }
                    _firstRead = false;
                }

                _workspace ??= StreamingDeserializer.ReadWorkspace.RentForSequence(
                    _prepared.RootName,
                    _prepared.ItemType,
                    _prepared.ItemInfo,
                    _prepared.ExplicitItemInfo,
                    _prepared.ItemElementName,
                    _prepared.UseBufferedItemFallback,
                    _prepared.RootOverride.DefaultElementNamespace,
                    CreateReferenceResolver(_options),
                    _options);

                if (_retryState.ShouldDefer(in buffer, result.IsCompleted))
                {
                    try
                    {
                        _workspace.Parser.CheckBufferedByteLowerBound(buffer.Length);
                    }
                    catch
                    {
                        _activeReader!.AdvanceTo(buffer.Start);
                        throw;
                    }
                    _activeReader!.AdvanceTo(buffer.Start, buffer.End);
                    continue;
                }

                SequencePosition consumed;
                SequencePosition examined;
                try
                {
                    ProcessStreamingBuffer(buffer, result.IsCompleted, ref _state, ref _workspace.Parser, out consumed, out examined);
                }
                catch
                {
                    _activeReader!.AdvanceTo(buffer.Start);
                    throw;
                }

                bool hasCompletedItem = _workspace.Parser.HasCompletedItem;
                bool madeProgress = hasCompletedItem || !consumed.Equals(buffer.Start);
                ReadOnlySequence<byte> remaining = madeProgress ? buffer.Slice(consumed) : buffer;
                _retryState.UpdateAfterPass(in remaining, madeProgress, result.IsCompleted);

                _activeReader!.AdvanceTo(consumed, examined);

                if (hasCompletedItem)
                {
                    _token.ThrowIfCancellationRequested();
                    Current = (T?)_workspace.Parser.TakeCompletedItem();
                    return true;
                }

                if (result.IsCompleted)
                {
                    _token.ThrowIfCancellationRequested();
                    _workspace.Parser.CompleteDocument();
                    await CleanupAsync().ConfigureAwait(false);
                    return false;
                }
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private async ValueTask<bool> MoveFramedAsync()
        {
            if (_framedState == FramedReadState.Done)
            {
                await CleanupAsync().ConfigureAwait(false);
                return false;
            }

            while (true)
            {
                ReadResult result = default;
                try
                {
                    result = await _activeReader!.ReadAsync(_token).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (_isTranscoded && _declarationMode != ByteDeclarationMode.Transport)
                {
                    ThrowHelper.ThrowXmlProcessingException("Invalid or truncated XML byte sequence.", ex);
                }
                ReadOnlySequence<byte> rawBuffer = result.Buffer;
                if (result.IsCanceled)
                {
                    _activeReader.AdvanceTo(rawBuffer.Start);
                    ThrowHelper.ThrowOperationCanceledException(_token);
                }

                ReadOnlySequence<byte> working = rawBuffer;
                if (_framedState == FramedReadState.AwaitingPostRootSeparator)
                {
                    SequencePosition? sepPos = FindRecordSeparator(in working, _separatorScannedBytes);
                    bool tailDone = sepPos.HasValue || result.IsCompleted;
                    ReadOnlySequence<byte> tailSlice = sepPos.HasValue ? working.Slice(0, sepPos.Value) : working;
                    if (!tailDone && _retryState.ShouldDefer(in tailSlice, isFinalBlock: false))
                    {
                        try
                        {
                            _workspace!.Parser.CheckBufferedByteLowerBound(tailSlice.Length);
                        }
                        catch
                        {
                            _activeReader.AdvanceTo(rawBuffer.Start);
                            throw;
                        }
                        _separatorScannedBytes = tailSlice.Length;
                        _activeReader.AdvanceTo(rawBuffer.Start, rawBuffer.End);
                        continue;
                    }

                    SequencePosition tailConsumed;
                    try
                    {
                        ProcessStreamingBuffer(tailSlice, tailDone, ref _state, ref _workspace!.Parser, out tailConsumed, out _);
                    }
                    catch
                    {
                        _activeReader.AdvanceTo(rawBuffer.Start);
                        throw;
                    }

                    if (sepPos.HasValue)
                    {
                        _retryState.Reset();
                        _separatorScannedBytes = 0;
                        _framedState = FramedReadState.AwaitingSeparator;
                        working = working.Slice(sepPos.Value);
                    }
                    else if (result.IsCompleted)
                    {
                        _retryState.Reset();
                        _separatorScannedBytes = 0;
                        _activeReader.AdvanceTo(rawBuffer.End, rawBuffer.End);
                        _token.ThrowIfCancellationRequested();
                        await CleanupAsync().ConfigureAwait(false);
                        return false;
                    }
                    else
                    {
                        bool tailProgress = !tailConsumed.Equals(tailSlice.Start);
                        ReadOnlySequence<byte> tailRem = tailProgress ? tailSlice.Slice(tailConsumed) : tailSlice;
                        _retryState.UpdateAfterPass(in tailRem, tailProgress, isFinalBlock: false);
                        _separatorScannedBytes = tailRem.Length;
                        _activeReader.AdvanceTo(tailConsumed, rawBuffer.End);
                        continue;
                    }
                }

                if (_framedState == FramedReadState.AwaitingSeparator)
                {
                    _retryState.Reset();
                    _separatorScannedBytes = 0;
                    if (working.IsEmpty)
                    {
                        _activeReader.AdvanceTo(rawBuffer.End);
                        if (result.IsCompleted)
                        {
                            await CleanupAsync().ConfigureAwait(false);
                            return false;
                        }
                        continue;
                    }

                    var sepReader = new SequenceReader<byte>(working);
                    if (!sepReader.TryRead(out byte sep) || sep != RecordSeparatorByte)
                    {
                        _activeReader.AdvanceTo(rawBuffer.Start);
                        ThrowHelper.ThrowXmlProcessingException("Expected record separator (0x1E) before framed XML document.");
                    }

                    working = working.Slice(sepReader.Position);
                    _framedState = FramedReadState.InDocument;

                    bool allowLegacy = _options.AllowLatin1AndWindows1252;
                    _state = CreateStreamingState(_options, allowLegacy
                        ? ByteDeclarationMode.Utf8DocumentWithLegacy
                        : ByteDeclarationMode.Utf8Document);
                    if (_workspace is null)
                    {
                        _workspace = StreamingDeserializer.ReadWorkspace.Rent(
                            _prepared.ItemType,
                            _prepared.RootName,
                            _prepared.ItemInfo,
                            _prepared.ExplicitItemInfo,
                            _options,
                            _prepared.RootOverride.DefaultElementNamespace,
                            _prepared.UseBufferedItemFallback);
                    }
                    else
                    {
                        _workspace.Parser.ResetForNextDocument();
                    }
                }

                SequencePosition? nextSep = FindRecordSeparator(in working, _separatorScannedBytes);
                bool frameComplete = nextSep.HasValue || result.IsCompleted;
                ReadOnlySequence<byte> frameSlice = nextSep.HasValue ? working.Slice(0, nextSep.Value) : working;

                if (!frameComplete && _retryState.ShouldDefer(in frameSlice, isFinalBlock: false))
                {
                    try
                    {
                        _workspace!.Parser.CheckBufferedByteLowerBound(frameSlice.Length);
                    }
                    catch
                    {
                        _activeReader.AdvanceTo(rawBuffer.Start);
                        throw;
                    }
                    _separatorScannedBytes = frameSlice.Length;
                    _activeReader.AdvanceTo(frameSlice.Start, rawBuffer.End);
                    continue;
                }

                SequencePosition consumed;
                try
                {
                    ProcessStreamingBuffer(frameSlice, frameComplete, ref _state, ref _workspace!.Parser,
                        out consumed, out _, stopOnRootCompleted: !frameComplete);
                }
                catch
                {
                    _activeReader.AdvanceTo(rawBuffer.Start);
                    throw;
                }

                if (frameComplete)
                {
                    _retryState.Reset();
                    _separatorScannedBytes = 0;
                    SequencePosition advanceTo = nextSep ?? rawBuffer.End;
                    _activeReader.AdvanceTo(advanceTo, advanceTo);
                    _token.ThrowIfCancellationRequested();
                    object? docValue = _workspace.Parser.CompleteDocument();
                    _framedState = nextSep.HasValue ? FramedReadState.AwaitingSeparator : FramedReadState.Done;
                    Current = (T?)docValue;
                    return true;
                }

                if (_workspace.Parser.IsRootCompleted)
                {
                    _retryState.Reset();
                    _separatorScannedBytes = frameSlice.Slice(consumed).Length;
                    _activeReader.AdvanceTo(consumed, consumed);
                    _token.ThrowIfCancellationRequested();
                    object? docValue = _workspace.Parser.CompleteDocument();
                    _framedState = FramedReadState.AwaitingPostRootSeparator;
                    Current = (T?)docValue;
                    return true;
                }

                bool frameProgress = !consumed.Equals(frameSlice.Start);
                ReadOnlySequence<byte> frameRem = frameProgress ? frameSlice.Slice(consumed) : frameSlice;
                _retryState.UpdateAfterPass(in frameRem, frameProgress, isFinalBlock: false);
                _separatorScannedBytes = frameRem.Length;
                _activeReader.AdvanceTo(consumed, rawBuffer.End);
            }
        }

        private static SequencePosition? FindRecordSeparator(in ReadOnlySequence<byte> working, long alreadyScannedBytes)
        {
            if (alreadyScannedBytes <= 0)
                return working.PositionOf(RecordSeparatorByte);
            if (alreadyScannedBytes >= working.Length)
                return null;
            return working.Slice(alreadyScannedBytes).PositionOf(RecordSeparatorByte);
        }

        public ValueTask DisposeAsync()
        {
            Enter();
            return DisposeCoreAsync();
        }

        private async ValueTask DisposeCoreAsync()
        {
            try
            {
                await CleanupAsync().ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }

        private async ValueTask CleanupAsync()
        {
            if (_terminal) return;
            _terminal = true;
            Current = default;

            _workspace?.Dispose();
            _workspace = null;

            PipeReader? transcodedPipe = _transcodedPipeReader;
            _transcodedPipeReader = null;
            XmlTranscodingReadStream? transcodingStream = _transcodingStream;
            _transcodingStream = null;
            PipeReader? ownedPipe = _ownedPipeReader;
            _ownedPipeReader = null;
            _activeReader = null;

            try
            {
                if (transcodedPipe is not null)
                    await transcodedPipe.CompleteAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    transcodingStream?.Dispose();
                }
                finally
                {
                    try
                    {
                        if (ownedPipe is not null)
                            await ownedPipe.CompleteAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        _linked?.Dispose();
                    }
                }
            }
        }
    }
}
