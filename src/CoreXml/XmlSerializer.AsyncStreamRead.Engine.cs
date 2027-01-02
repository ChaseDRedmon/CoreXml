using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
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
        public StreamingReadPlan? CollectionItemPlan;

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

    private partial struct StreamingDeserializer
    {
        private static readonly object s_boxedTrue = true;
        private static readonly object s_boxedFalse = false;
        private static readonly byte[] s_xmlNamespaceUtf8 = Encoding.UTF8.GetBytes(XmlNamespace);
        private static readonly byte[] s_xmlnsUtf8 = Encoding.UTF8.GetBytes(Xmlns);
        private static readonly byte[] s_xsiUtf8 = Encoding.UTF8.GetBytes(Xsi);
        private static readonly byte[] s_discriminatorNsUtf8 = Encoding.UTF8.GetBytes(XmlTypeInfo.DiscriminatorNamespace);
        private static readonly byte[] s_discriminatorLocalUtf8 = "type"u8.ToArray();
        private static readonly byte[] s_defaultItemUtf8 = "Item"u8.ToArray();

        internal enum FrameKind : byte
        {
            Scalar,
            Object,
            Collection,
            Dictionary,
            DictionaryEntry,
            CapturedElement,
            Skip,
            SequenceRoot
        }

        internal readonly struct PendingAttrSlice(int prefixOff, int prefixLen, int localOff, int localLen, int valOff, int valLen, bool isXmlns)
        {
            public readonly int PrefixOff = prefixOff;
            public readonly int PrefixLen = prefixLen;
            public readonly int LocalOff = localOff;
            public readonly int LocalLen = localLen;
            public readonly int ValOff = valOff;
            public readonly int ValLen = valLen;
            public readonly bool IsXmlns = isXmlns;
        }

        internal struct ReadFrame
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
            public bool IsSequenceBufferedItem;
            public int ParentPropertyIndex;
            public int UnwrappedStart;
            public int ActiveUnwrappedAsyncPropIndex;
            public ulong ClosedUnwrappedAsyncMask;
            public bool[]? ClosedUnwrappedAsyncOverflow;
            public byte[]? CollectionItemNameUtf8;
            public byte[]? CollectionItemNsUtf8;
            public XmlCollectionItemRule[]? CollectionItemRules;
            public int CollectionNestingLevel;
            public object? EntryKey;
            public bool EntryValueSeen;
            public int SkipDepth;
            public int TextStart;
            public string? SingleText;
            public bool HasTextChunk;
            public bool CollectText;
            public bool CollectBase64;
            public int WildcardBucketIndex;
            public List<Nodes.XmlAttributeNode>? WildcardAttributes;
            public List<Nodes.XmlElementNode>?[]? WildcardElementBuckets;
            public List<KeyValuePair<string, string>>? CapturedNamespaces;
        }

        private readonly Type _rootType;
        private readonly XmlExpandedName _rootName;
        private readonly byte[] _discNsUtf8;
        private readonly byte[] _discLocalUtf8;
        private readonly XmlTypeInfo? _rootInfo;
        private readonly XmlTypeInfo? _explicitRootInfo;
        private StreamingReadPlan? _explicitRootPlan;
        private readonly XmlSerializerOptions _options;
        private readonly bool _isWrappedSequence;
        private readonly bool _useBufferedItemFallback;
        private readonly Type? _sequenceItemType;
        private readonly XmlTypeInfo? _sequenceItemInfo;
        private readonly byte[]? _sequenceItemNameUtf8;
        private readonly byte[]? _sequenceItemNsUtf8;
        private readonly string? _defaultElementNs;
        private readonly byte[]? _defaultElementNsUtf8;
        private XmlReferenceResolver? _sequenceRefResolver;
        private StreamingReadPlan? _sequenceItemPlan;

        // A read owns its workspace across awaits. Take the spare off the current thread
        // before parsing so a callback or a second in-flight reader cannot borrow it.
        internal sealed class ReadWorkspace : IDisposable
        {
            [ThreadStatic]
            private static ReadWorkspace? t_spare;

            // Keep the parser in its owner across awaits. Pass it by ref while
            // parsing, and clear the entire value before retaining the workspace.
            internal StreamingDeserializer Parser;
            internal Pipe? DecodedInput;
            internal ReadFrame[] Frames = new ReadFrame[16];
            internal readonly List<(int PropIndex, CollectionShape Shape, object Builder)> Unwrapped = [with(8)];
            internal readonly List<(byte[] PrefixUtf8, byte[] UriUtf8, int PrevIndex)> Bindings = [with(8)];
            internal readonly List<int> Watermarks = [with(16)];
            internal readonly List<PendingAttrSlice> Attributes = [with(8)];
            internal readonly Dictionary<string, int> PrefixIndex = new(8, StringComparer.Ordinal);
            internal readonly List<(byte[] NsUri, int AttrIndex)> ResolvedAttrs = [with(16)];
            internal HashSet<(string Ns, string Local)>? DuplicateAttributeSet;

            internal static ReadWorkspace Rent(Type rootType, XmlExpandedName rootName, XmlTypeInfo? rootInfo,
                XmlTypeInfo? explicitRootInfo, XmlSerializerOptions options, string? defaultElementNamespace = null,
                bool useBufferedItemFallback = false)
            {
                ReadWorkspace result = t_spare ?? new ReadWorkspace();
                t_spare = null;
                result.Parser = new StreamingDeserializer(result, rootType, rootName, rootInfo, explicitRootInfo, options, defaultElementNamespace, useBufferedItemFallback);
                return result;
            }

            internal static ReadWorkspace RentForSequence(XmlExpandedName wrapperName, Type itemType, XmlTypeInfo? itemInfo,
                XmlTypeInfo? explicitItemInfo, XmlExpandedName itemElementName, bool useBufferedItemFallback,
                string? defaultElementNamespace, XmlReferenceResolver? refResolver, XmlSerializerOptions options)
            {
                ReadWorkspace result = t_spare ?? new ReadWorkspace();
                t_spare = null;
                result.Parser = new StreamingDeserializer(result, wrapperName, itemType, itemInfo, explicitItemInfo,
                    itemElementName, useBufferedItemFallback, defaultElementNamespace, refResolver, options);
                return result;
            }

            public void Dispose()
            {
                byte[]? tagScratch = Parser._tagScratch;
                if (tagScratch is null) return;
                Parser._tagScratch = null!;
                try
                {
                    CoreXml.Internal.ZeroingArrayPool.Return(tagScratch);
                }
                finally
                {
                    try
                    {
                        Parser._base64.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            Parser._textBuffer.Dispose();
                        }
                        finally
                        {
                            Parser = default;
                        }
                    }
                }

                // Keep one small workspace per thread, never a graph, unfinished builder,
                // namespace or a high-water allocation from a deep or very wide document.
                if (t_spare is not null || Frames.Length > 32 || Unwrapped.Capacity > 64 ||
                    Bindings.Capacity > 64 || Watermarks.Capacity > 64 || Attributes.Capacity > 64 ||
                    PrefixIndex.Capacity > 64 || ResolvedAttrs.Capacity > 64 ||
                    DuplicateAttributeSet is { Capacity: > 64 })
                {
                    DecodedInput = null;
                    return;
                }

                Array.Clear(Frames);
                Unwrapped.Clear();
                Bindings.Clear();
                Watermarks.Clear();
                Attributes.Clear();
                PrefixIndex.Clear();
                ResolvedAttrs.Clear();
                DuplicateAttributeSet?.Clear();
                t_spare = this;
            }
        }

        private readonly ReadWorkspace _workspace;
        private int _depth;
        private readonly ReadFrame[] _frames => _workspace.Frames;
        private readonly List<(int PropIndex, CollectionShape Shape, object Builder)> _unwrappedStack => _workspace.Unwrapped;
        private readonly List<(byte[] PrefixUtf8, byte[] UriUtf8, int PrevIndex)> _nsBindings => _workspace.Bindings;
        private readonly List<int> _nsScopeWatermarks => _workspace.Watermarks;
        private readonly List<PendingAttrSlice> _pendingAttrs => _workspace.Attributes;
        private readonly Dictionary<string, int> _nsPrefixIndex => _workspace.PrefixIndex;
        private readonly List<(byte[] NsUri, int AttrIndex)> _resolvedAttrs => _workspace.ResolvedAttrs;
        private FrameTextBuffer _textBuffer;
        private byte[] _tagScratch;
        private int _tagScratchLen;
        private int _pendingPrefixLen;
        private int _pendingLocalLen;
        // The element QName is always first in the tag buffer, including
        // its separator. Only attributes require independent offsets.
        private readonly int PendingLocalOffset => _pendingPrefixLen == 0 ? 0 : _pendingPrefixLen + 1;
        private bool _hasPendingStart;
        private bool _hasPendingXmlns;
        private bool _rootStarted;
        private bool _rootCompleted;
        private object? _rootResult;
        private bool _hasCompletedItem;
        private object? _completedItem;
        private long _charCount;
        private long _namespaceBudget;
        private StreamingBase64Decoder _base64;

        internal bool InReaderPhase { get; private set; }
        internal readonly bool HasCompletedItem => _hasCompletedItem;
        internal readonly bool IsRootCompleted => _rootCompleted;

        internal void BeginReaderPhase() => InReaderPhase = true;

        internal object? TakeCompletedItem()
        {
            object? item = _completedItem;
            _completedItem = null;
            _hasCompletedItem = false;
            return item;
        }

        internal void ResetForNextDocument()
        {
            if (_depth > 0)
            {
                Array.Clear(_workspace.Frames, 0, _depth);
                _depth = 0;
            }
            _unwrappedStack.Clear();
            _nsBindings.Clear();
            _nsPrefixIndex.Clear();
            _nsScopeWatermarks.Clear();
            _pendingAttrs.Clear();
            _resolvedAttrs.Clear();
            _workspace.DuplicateAttributeSet?.Clear();
            _textBuffer.Clear();
            _base64.Reset();
            _tagScratchLen = 0;
            _pendingPrefixLen = 0;
            _pendingLocalLen = 0;
            _hasPendingStart = false;
            _hasPendingXmlns = false;
            _rootStarted = false;
            _rootCompleted = false;
            _rootResult = null;
            _hasCompletedItem = false;
            _completedItem = null;
            _charCount = 0;
            _namespaceBudget = _options.MaxCharactersInDocument;
            if (!_isWrappedSequence && _useBufferedItemFallback)
                _sequenceRefResolver = CreateReferenceResolver(_options);
        }

        private StreamingDeserializer(ReadWorkspace workspace, Type rootType, XmlExpandedName rootName,
            XmlTypeInfo? rootInfo, XmlTypeInfo? explicitRootInfo, XmlSerializerOptions options, string? defaultElementNamespace,
            bool useBufferedItemFallback)
        {
            _rootType = rootType;
            _rootName = rootName;
            _workspace = workspace;
            _discNsUtf8 = options.UseXsiTypeDiscriminator ? s_xsiUtf8 : options.DiscriminatorNamespaceUtf8 ?? s_discriminatorNsUtf8;
            _discLocalUtf8 = options.DiscriminatorLocalUtf8 ?? s_discriminatorLocalUtf8;
            _rootInfo = rootInfo;
            _explicitRootInfo = explicitRootInfo;
            _options = options;
            _useBufferedItemFallback = useBufferedItemFallback;
            _sequenceItemType = useBufferedItemFallback ? rootType : null;
            _sequenceItemInfo = useBufferedItemFallback ? rootInfo : null;
            _sequenceRefResolver = useBufferedItemFallback ? CreateReferenceResolver(options) : null;
            _defaultElementNs = string.IsNullOrEmpty(defaultElementNamespace) ? null : defaultElementNamespace;
            _defaultElementNsUtf8 = _defaultElementNs is null ? null : Encoding.UTF8.GetBytes(_defaultElementNs);
            _namespaceBudget = options.MaxCharactersInDocument;
            _tagScratch = ArrayPool<byte>.Shared.Rent(1024);
        }

        private StreamingDeserializer(ReadWorkspace workspace, XmlExpandedName wrapperName, Type itemType, XmlTypeInfo? itemInfo,
            XmlTypeInfo? explicitItemInfo, XmlExpandedName itemElementName, bool useBufferedItemFallback,
            string? defaultElementNamespace, XmlReferenceResolver? refResolver, XmlSerializerOptions options)
        {
            _rootType = itemType;
            _rootName = wrapperName;
            _workspace = workspace;
            _discNsUtf8 = options.UseXsiTypeDiscriminator ? s_xsiUtf8 : options.DiscriminatorNamespaceUtf8 ?? s_discriminatorNsUtf8;
            _discLocalUtf8 = options.DiscriminatorLocalUtf8 ?? s_discriminatorLocalUtf8;
            _rootInfo = itemInfo;
            _explicitRootInfo = explicitItemInfo;
            _options = options;
            _isWrappedSequence = true;
            _useBufferedItemFallback = useBufferedItemFallback;
            _sequenceItemType = itemType;
            _sequenceItemInfo = itemInfo;
            _sequenceItemNameUtf8 = Encoding.UTF8.GetBytes(itemElementName.Name);
            _sequenceItemNsUtf8 = itemElementName.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(itemElementName.Namespace);
            _defaultElementNs = string.IsNullOrEmpty(defaultElementNamespace) ? null : defaultElementNamespace;
            _defaultElementNsUtf8 = _defaultElementNs is null ? null : Encoding.UTF8.GetBytes(_defaultElementNs);
            _sequenceRefResolver = refResolver;
            _namespaceBudget = options.MaxCharactersInDocument;
            _tagScratch = ArrayPool<byte>.Shared.Rent(1024);
        }

        private static bool MatchesRootNamespace(ReadOnlySpan<byte> bytes, string expected)
        {
            if (Internal.FastXmlReader.IsName(bytes, expected)) return true;
            // Namespace metadata can contain unpaired surrogates. Preserve the
            // previous UTF-8 encoder replacement behavior on that unusual path.
            return expected.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') >= 0 &&
                bytes.SequenceEqual(Encoding.UTF8.GetBytes(expected));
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
                Array.Resize(ref _workspace.Frames, _frames.Length * 2);
            ref ReadFrame slot = ref _frames[_depth++];
            slot = default;
            slot.ParentPropertyIndex = -1;
            slot.WildcardBucketIndex = -1;
            slot.ActiveUnwrappedAsyncPropIndex = -1;
            return ref slot;
        }

        private void EnsureTagScratch(int additional)
        {
            int required = _tagScratchLen + additional;
            if (required <= _tagScratch.Length) return;
            int newSize = Math.Max(_tagScratch.Length * 2, required);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            byte[] old = _tagScratch;
            if (_tagScratchLen > 0) old.AsSpan(0, _tagScratchLen).CopyTo(next);
            _tagScratch = next;
            CoreXml.Internal.ZeroingArrayPool.Return(old);
        }

        private int AppendNamePartsToScratch(ref Utf8XmlReader reader, out int prefixOff, out int prefixLen, out int localLen)
        {
            if (!reader.HasNameSequence)
            {
                ReadOnlySpan<byte> name = reader.NameSpan;
                EnsureTagScratch(name.Length);
                prefixOff = _tagScratchLen;
                prefixLen = reader.PrefixSpan.Length;
                localLen = reader.LocalNameSpan.Length;
                name.CopyTo(_tagScratch.AsSpan(_tagScratchLen));
                _tagScratchLen += name.Length;
                return _tagScratchLen - localLen;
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void CheckBufferedByteLowerBound(long unconsumedBytes)
        {
            if (_charCount + (unconsumedBytes / 3) > _options.MaxCharactersInDocument)
                ThrowHelper.ThrowXmlProcessingException("Document exceeds the maximum character limit.");
        }

        internal void AccountConsumedAndBuffered(in ReadOnlySequence<byte> buffer, SequencePosition consumed, bool isFinalBlock)
        {
            // Each validated UTF-8 scalar takes at least as many bytes as UTF-16 code units.
            // On the final read we need only prove the remaining quota suffices. Earlier
            // reads still need an exact count to carry forward to the next buffer.
            if (isFinalBlock && buffer.Length <= _options.MaxCharactersInDocument - _charCount)
                return;

            ReadOnlySequence<byte> consumedSlice = buffer.Slice(0, consumed);
            if (!consumedSlice.IsEmpty)
            {
                // The BOM, including a transcoded UTF-16 signature, is not document text.
                if (_charCount == 0 && new SequenceReader<byte>(consumedSlice).IsNext("\uFEFF"u8))
                    consumedSlice = consumedSlice.Slice(3);
                _charCount += CountUtf16CharsInUtf8(consumedSlice);
                if (_charCount > _options.MaxCharactersInDocument)
                    ThrowHelper.ThrowXmlProcessingException("Document exceeds the maximum character limit.");
            }
            ReadOnlySequence<byte> remainingSlice = buffer.Slice(consumed);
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
                chars += XmlEncoding.CountUtf16Chars(segment.Span);
            return chars;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long CountUtf16CharsInUtf8(ReadOnlySpan<byte> span) =>
            XmlEncoding.CountUtf16Chars(span);

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        internal void ProcessToken(ref Utf8XmlReader reader, in ReadOnlySequence<byte> buffer)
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
                    break;

                case XmlTokenType.StartElement:
                    if (_rootCompleted)
                        ThrowHelper.ThrowXmlProcessingException("Content after the root element.");
                    _tagScratchLen = 0;
                    _pendingAttrs.Clear();
                    _hasPendingXmlns = false;
                    InReaderPhase = true;
                    AppendNamePartsToScratch(ref reader, out _, out _pendingPrefixLen, out _pendingLocalLen);
                    InReaderPhase = false;
                    _hasPendingStart = true;
                    break;

                case XmlTokenType.EndElement:
                    HandleEndElement();
                    break;

                case XmlTokenType.Text:
                case XmlTokenType.CData:
                case XmlTokenType.Whitespace:
                    HandleTextToken(ref reader, token, in buffer);
                    break;

                case XmlTokenType.Comment:
                    if (_depth > 0 && _frames[_depth - 1].Kind == FrameKind.CapturedElement)
                    {
                        InReaderPhase = true;
                        string commentValue = reader.GetString();
                        InReaderPhase = false;
                        ((Nodes.XmlElementNode.Builder)_frames[_depth - 1].Instance!).Comment(commentValue);
                    }
                    break;
                case XmlTokenType.ProcessingInstruction:
                    if (_options.RejectProcessingInstructions)
                        ThrowHelper.ThrowXmlProcessingException("Processing instructions are prohibited by XmlSerializerOptions.RejectProcessingInstructions.");
                    if (_depth > 0 && _frames[_depth - 1].Kind == FrameKind.CapturedElement)
                    {
                        InReaderPhase = true;
                        string target = reader.HasNameSequence
                            ? Encoding.UTF8.GetString(reader.NameSequence)
                            : Encoding.UTF8.GetString(reader.NameSpan);
                        string piData = reader.GetString();
                        InReaderPhase = false;
                        ((Nodes.XmlElementNode.Builder)_frames[_depth - 1].Instance!).ProcessingInstruction(target, piData);
                    }
                    break;
            }
            InReaderPhase = true;
        }

        internal readonly object? CompleteDocument()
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

            int maxActiveNamespaceBindings = _options.MaxNamespaceDeclarations;

            // First pass: register xmlns declarations in this element's scope (skipped on 99.9% of elements).
            if (_hasPendingXmlns)
            {
                for (int i = 0; i < _pendingAttrs.Count; i++)
                {
                    PendingAttrSlice attr = _pendingAttrs[i];
                    if (!attr.IsXmlns) continue;
                    if (_nsBindings.Count >= maxActiveNamespaceBindings)
                        ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
                    ReadOnlySpan<byte> val = scratch.Slice(attr.ValOff, attr.ValLen);
                    if (attr.PrefixLen == 0)
                    {
                        if (val.SequenceEqual(s_xmlNamespaceUtf8) || val.SequenceEqual(s_xmlnsUtf8))
                            ThrowHelper.ThrowXmlProcessingException("Reserved namespace URI cannot be bound to the default namespace.");
                        int prevIndex = _nsPrefixIndex.TryGetValue(string.Empty, out int existingIdx) ? existingIdx : -1;
                        int newIndex = _nsBindings.Count;
                        _nsBindings.Add(([], val.IsEmpty ? [] : val.ToArray(), prevIndex));
                        _nsPrefixIndex[string.Empty] = newIndex;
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
                            if (!_options.IsXml11 && val.IsEmpty)
                                ThrowHelper.ThrowXmlProcessingException("Prefix unbinding is not allowed in XML 1.0.");
                        }
                        PushPrefixBinding(local, local.ToArray(), val.ToArray());
                    }
                }
            }

            ReadOnlySpan<byte> elemPrefix = scratch[.._pendingPrefixLen];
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

            ReadOnlySpan<byte> elemLocal = scratch.Slice(PendingLocalOffset, _pendingLocalLen);

            if (!_rootStarted)
            {
                _rootStarted = true;
                if (!Internal.FastXmlReader.IsName(elemLocal, _rootName.Name) ||
                    !MatchesRootNamespace(elemNs, _rootName.Namespace))
                    ThrowHelper.ThrowXmlProcessingException($"Expected root '{{{_rootName.Namespace}}}{_rootName.Name}'.");

                if (_isWrappedSequence)
                {
                    if (_pendingAttrs.Count > 0)
                    {
                        if (TryFindAttributeUtf8("nil"u8, s_xsiUtf8, out ReadOnlySpan<byte> nilUtf8) && ParseBooleanUtf8(nilUtf8))
                            ThrowHelper.ThrowXmlProcessingException("A collection container cannot be nil.");
                        ValidateSimpleAttributes(allowKey: false, allowNil: true);
                    }
                    ref ReadFrame seqRoot = ref PushFrameSlot();
                    seqRoot.Kind = FrameKind.SequenceRoot;
                    return;
                }

                if (_useBufferedItemFallback)
                {
                    var builder = new Nodes.XmlElementNode.Builder(_options.MaxDepth - _depth, _options.MaxCharactersInDocument);
                    AppendCapturedStart(builder, root: true);
                    ref ReadFrame captureFrame = ref PushFrameSlot();
                    captureFrame.Kind = FrameKind.CapturedElement;
                    captureFrame.TargetType = _rootType;
                    captureFrame.Instance = builder;
                    captureFrame.IsSequenceBufferedItem = true;
                    return;
                }

                PushElementFrame(_rootType, cachedPlan: null, parentProps: null, parentPropSlot: -1, _rootInfo, elemNs, isOperationRoot: true, parentPropertyIndex: -1,
                    existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null);
                return;
            }

            int parentIdx = _depth - 1;
            switch (_frames[parentIdx].Kind)
            {
                case FrameKind.SequenceRoot:
                    HandleSequenceItemStart(elemLocal, elemNs);
                    break;

                case FrameKind.CapturedElement:
                    AppendCapturedStart((Nodes.XmlElementNode.Builder)_frames[parentIdx].Instance!, root: false);
                    break;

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
        private void HandleSequenceItemStart(ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            if (!localUtf8.SequenceEqual(_sequenceItemNameUtf8) || !nsUtf8.SequenceEqual(_sequenceItemNsUtf8))
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(nsUtf8)}}}{Encoding.UTF8.GetString(localUtf8)}'.");
                ref ReadFrame skip = ref PushFrameSlot();
                skip.Kind = FrameKind.Skip;
                skip.SkipDepth = 1;
                return;
            }

            if (_useBufferedItemFallback)
            {
                var builder = new Nodes.XmlElementNode.Builder(_options.MaxDepth - _depth, _options.MaxCharactersInDocument);
                AppendCapturedStart(builder, root: true);
                ref ReadFrame captureFrame = ref PushFrameSlot();
                captureFrame.Kind = FrameKind.CapturedElement;
                captureFrame.TargetType = _sequenceItemType!;
                captureFrame.Instance = builder;
                captureFrame.IsSequenceBufferedItem = true;
                return;
            }

            PushElementFrame(_sequenceItemType!, cachedPlan: _sequenceItemPlan, parentProps: null, parentPropSlot: -1,
                _sequenceItemInfo, nsUtf8, isOperationRoot: true, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null);
            if (_sequenceItemPlan is null && _depth > 1 && _frames[_depth - 1].Plan is { } builtPlan &&
                !_frames[_depth - 1].ParticipatingRoot && _explicitRootInfo is null)
            {
                _sequenceItemPlan = builtPlan;
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleObjectChildStart(int parentIdx, ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8)
        {
            ref ReadFrame parent = ref _frames[parentIdx];
            StreamingReadPlan parentPlan = parent.Plan!;
            XmlTypeInfo parentInfo = parent.TypeInfo!;

            bool found = false;
            int index = -1;
            bool needsFallback = false;
            if (_defaultElementNsUtf8 is null || !nsUtf8.IsEmpty)
            {
                found = parentPlan.Utf8Members!.TryGetElement(localUtf8, nsUtf8, out index, out needsFallback);
                if (!found && _defaultElementNsUtf8 is not null && nsUtf8.SequenceEqual(_defaultElementNsUtf8))
                {
                    found = parentPlan.Utf8Members!.TryGetElement(localUtf8, [], out index, out bool defaultFallback);
                    needsFallback |= defaultFallback;
                }
                if (needsFallback && !found)
                {
                    string localStr = Encoding.UTF8.GetString(localUtf8);
                    string nsStr = nsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(nsUtf8);
                    found = TryLookupElement(parentInfo.GetCaseInsensitiveLookup(), localStr, nsStr, _defaultElementNs, out index);
                }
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
                    if (shape.IsAsyncEnumerable)
                    {
                        if (!shape.CanDeserializeAsync)
                            ThrowHelper.ThrowNotSupportedException($"Deserializing concrete IAsyncEnumerable<T> type '{p.PropertyType}' is not supported; declare the property as IAsyncEnumerable<T> or a collection type.");
                        if (shape.Create is null)
                            shape = CollectionShape.ResolveAsyncEnumerableReadShape(shape.ItemType);
                        if (IsClosedUnwrappedAsync(in parent, index))
                            ThrowHelper.ThrowNotSupportedException($"Interleaved unwrapped IAsyncEnumerable<T> property '{p.Name}' cannot be streamed concurrently during deserialization; use a collection property or wrap each sequence in its own element.");
                        if (parent.ActiveUnwrappedAsyncPropIndex >= 0 && parent.ActiveUnwrappedAsyncPropIndex != index)
                            MarkClosedUnwrappedAsync(ref parent, parent.ActiveUnwrappedAsyncPropIndex, parentInfo.PropertyArray.Length);
                        parent.ActiveUnwrappedAsyncPropIndex = index;
                    }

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
                    PushElementFrame(shape.ItemType!, itemPlan, _explicitRootInfo is null ? propPlans : null, index, _explicitRootInfo, nsUtf8,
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
                    if (p.Converter is not null || _options.FindConverter(p.PropertyType) is not null)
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
                        itemNameUtf8: itemNameUtf8, itemNsUtf8: itemNsUtf8, collectionItemRules: p.CollectionItemRules, collectionNestingLevel: 0);
                    return;
                }

                StreamingReadPlan? childPlan = p.AsyncReadShape is not null || _explicitRootInfo is null
                    ? Volatile.Read(ref propPlan.ChildPlan)
                    : null;
                PushElementFrame(p.PropertyType, childPlan, _explicitRootInfo is null ? propPlans : null, index, _explicitRootInfo, nsUtf8,
                    isOperationRoot: false, parentPropertyIndex: index, existingCollection: null, populateExisting: false,
                    itemNameUtf8: itemNameUtf8, itemNsUtf8: itemNsUtf8, memberConverter: p.Converter,
                    allowNil: p.IsCollectionNullable, collectionItemRules: p.CollectionItemRules, collectionNestingLevel: 0);
                return;
            }

            if (parent.TypeInfo!.Wildcards is { HasElements: true } wildcards)
            {
                string localStr = Encoding.UTF8.GetString(localUtf8);
                string nsStr = nsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(nsUtf8);
                int bucketIndex = wildcards.MatchElementBucket(localStr, nsStr, _options.PropertyNameCaseInsensitive);
                if (bucketIndex >= 0)
                {
                    var builder = new Nodes.XmlElementNode.Builder(_options.MaxDepth - _depth, _options.MaxCharactersInDocument);
                    AppendCapturedStart(builder, root: true);
                    ref ReadFrame captureFrame = ref PushFrameSlot();
                    captureFrame.Kind = FrameKind.CapturedElement;
                    captureFrame.TargetType = typeof(Nodes.XmlElementNode);
                    captureFrame.Instance = builder;
                    captureFrame.WildcardBucketIndex = bucketIndex;
                    return;
                }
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
            if (parent.CollectionItemRules is null)
            {
                ReadOnlySpan<byte> expectedItemName = parent.CollectionItemNameUtf8 ?? s_defaultItemUtf8;
                ReadOnlySpan<byte> expectedItemNs = parent.CollectionItemNsUtf8 is not null
                    ? parent.CollectionItemNsUtf8
                    : (_defaultElementNsUtf8 is not null ? _defaultElementNsUtf8 : []);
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
                StreamingReadPlan? unruledParentPlan = parent.Plan;
                StreamingReadPlan? itemPlan = unruledParentPlan?.CollectionItemPlan;
                PushElementFrame(itemType, cachedPlan: itemPlan, parentProps: null, parentPropSlot: -1, _explicitRootInfo, nsUtf8, isOperationRoot: false, parentPropertyIndex: -1,
                    existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null, parentCollectionPlan: unruledParentPlan);
                return;
            }

            string localStr = Encoding.UTF8.GetString(localUtf8);
            string nsStr = nsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(nsUtf8);
            string? fallbackName = parent.CollectionItemNameUtf8 is null ? null : Encoding.UTF8.GetString(parent.CollectionItemNameUtf8);
            string? fallbackNs = parent.CollectionItemNsUtf8 is null ? null : (parent.CollectionItemNsUtf8.Length == 0 ? string.Empty : Encoding.UTF8.GetString(parent.CollectionItemNsUtf8));
            XmlCollectionItemRule[] rules = parent.CollectionItemRules;
            int nextLevel = parent.CollectionNestingLevel + 1;
            if (!TryMatchCollectionItemForRead(localStr, nsStr, parent.Collection!.ItemType!, fallbackName, fallbackNs,
                rules, parent.CollectionNestingLevel, _options, out Type matchedItemType, out bool itemAllowNil))
            {
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{nsStr}}}{localStr}'.");
                ref ReadFrame skip = ref PushFrameSlot();
                skip.Kind = FrameKind.Skip;
                skip.SkipDepth = 1;
                return;
            }
            Type declaredItemType = parent.Collection!.ItemType!;
            StreamingReadPlan? ruledParentPlan = matchedItemType == declaredItemType ? parent.Plan : null;
            StreamingReadPlan? matchedItemPlan = ruledParentPlan?.CollectionItemPlan;
            PushElementFrame(matchedItemType, cachedPlan: matchedItemPlan, parentProps: null, parentPropSlot: -1, _explicitRootInfo, nsUtf8, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null,
                allowNil: itemAllowNil, collectionItemRules: rules, collectionNestingLevel: nextLevel, parentCollectionPlan: ruledParentPlan);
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
            if (!TryFindAttributeUtf8("key"u8, [], out ReadOnlySpan<byte> keyUtf8))
                ThrowHelper.ThrowXmlProcessingException("A dictionary entry needs a key attribute.");
            ValidateSimpleAttributes(allowKey: true, allowNil: false);
            string key = Encoding.UTF8.GetString(keyUtf8);
            Type keyType = _frames[parentIdx].Collection!.KeyType ?? typeof(string);
            object parsedKey = keyType == typeof(string)
                ? key
                : Scalar.IsQualifiedName(keyType)
                    ? ParseQualifiedNameStreaming(key, keyType)
                    : Scalar.Parse(key, keyType);
            var dictionary = (IDictionary)_frames[parentIdx].Instance!;
            if (dictionary.Contains(parsedKey))
                ThrowHelper.ThrowXmlProcessingException("Duplicate dictionary key.");
            Type valueType = _frames[parentIdx].Collection!.ItemType!;
            ref ReadFrame entry = ref PushFrameSlot();
            entry.Kind = FrameKind.DictionaryEntry;
            entry.TargetType = valueType;
            entry.EntryKey = parsedKey;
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
            StreamingReadPlan? dictPlan = parentIdx > 0 ? _frames[parentIdx - 1].Plan : null;
            StreamingReadPlan? valuePlan = dictPlan?.CollectionItemPlan;
            PushElementFrame(targetType, cachedPlan: valuePlan, parentProps: null, parentPropSlot: -1, _explicitRootInfo, nsUtf8, isOperationRoot: false, parentPropertyIndex: -1,
                existingCollection: null, populateExisting: false, itemNameUtf8: null, itemNsUtf8: null, parentCollectionPlan: dictPlan);
        }
    }
}
