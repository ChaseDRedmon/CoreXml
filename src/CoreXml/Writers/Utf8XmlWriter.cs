using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Synchronous XML 1.0 document writer (Fifth Edition by default). Names are namespace-free
/// NCNames by default; opt-in namespace mode accepts explicit lexical QNames and declarations.
/// Independent opt-in lexical mode permits validated comments, PIs, CDATA and a typed XML declaration.
/// The sink is borrowed, never flushed or disposed. Concurrent use is not supported.
/// Sink callback reentry is rejected before mutation; a sink may catch that rejection and continue.
/// Other failed operations, including escaping sink errors, make this instance terminal
/// until <see cref="Reset()"/> is called; already advanced bytes cannot be rolled back.
/// Call <see cref="Dispose"/> when finished to release references to borrowed sinks and internal scratch state.
/// </summary>
public sealed class Utf8XmlWriter : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly SearchValues<byte> s_validXmlAscii = CreateValidXmlAscii();
    // 0 = invalid XML char, 1 = plain XML ASCII, 2 = text+attr escape (&<>CR), 3 = attr-only escape (" LF TAB)
    private static ReadOnlySpan<byte> AsciiCharKind =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 3, 0, 0, 2, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 3, 1, 1, 1, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 1, 2, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1
    ];

    private static SearchValues<byte> CreateValidXmlAscii()
    {
        StackBuffer128<byte> validStorage = default;
        Span<byte> valid = validStorage.AsSpan(3 + 0x80 - 0x20);
        valid[0] = (byte)'\t';
        valid[1] = (byte)'\n';
        valid[2] = (byte)'\r';
        int n = 3;
        for (int b = 0x20; b <= 0x7F; b++) valid[n++] = (byte)b;
        return SearchValues.Create(valid);
    }

    private IBufferWriter<byte> _sink;
    private bool _bufferedOutput;
    private Memory<byte> _activeChunk;
    private byte[]? _chunkArray;
    private int _chunkOffset;
    private int _chunkPos;
    private int _chunkEnd;
    private bool _lexicalMode;
    private bool _fragmentMode;
    private bool _fourthEdition;
    private bool _xml11;
    private readonly bool _spaceBeforeEmptyClose;
    internal bool SpaceBeforeEmptyClose => _spaceBeforeEmptyClose;
    internal int MaxDepth => _maxDepth;
    // Only the serializer's trusted flat numeric handler supplies a validated newline + indent.
    private readonly string? _flatChildLayout;
    private bool _operationStarted;
    private int _maxDepth;
    private int _maxNameLength;
    private int _maxAttributes;
    private int _maxNamespaceDeclarations;
    private int _pendingRegularAttributeCount;
    private int _pendingNamespaceDeclarationCount;
    private long _maxDocumentBytes;
    private long _maxPendingTagBytes;
    internal readonly record struct PendingAttribute(
        string Name,
        string Value,
        byte[]? Utf8Name,
        byte[]? PreEscapedUtf8Value,
        int ColonIndex,
        bool IsValidQName,
        bool IsDeclaration,
        bool IsAsciiName,
        int NameUtf8Bytes,
        int EscapedValueUtf8Bytes,
        int ArenaNameOffset = -1,
        int ArenaValueOffset = -1,
        int ArenaValueLength = 0,
        bool Utf8ValueNeedsEscape = false);

    private readonly record struct ElementEntry(string Name, byte[]? Utf8Name, bool IsAscii, int Utf8ByteCount, int ArenaOffset = -1);

    private struct CachedUtf8String
    {
        public byte[]? Utf8Bytes;
        public string? Value;
    }

    private CachedUtf8String _utf8Cache0, _utf8Cache1, _utf8Cache2, _utf8Cache3;
    private int _utf8CacheNext;
    private byte[]? _elementNameArena;
    private int _elementNameArenaUsed;
    private int _elementNameArenaHighWater;
    private byte[]? _pendingAttrArena;
    private int _pendingAttrArenaUsed;
    private int _pendingAttrArenaHighWater;

    private struct CachedName
    {
        public string? Name;
        public int ColonIndex;
        public int Utf8Bytes;
        public bool ValidQName;
        public bool IsAscii;
        public bool IsDeclaration;
    }

    private CachedName _nameCache0, _nameCache1, _nameCache2, _nameCache3;
    private int _nameCacheNext;

    private readonly record struct SmallUtf8Attribute(int ArenaOffset, int Length, bool IsAscii);

    [InlineArray(8)]
    private struct SmallUtf8AttributeBuffer
    {
        private SmallUtf8Attribute _element0;
    }

    private struct InlineElementStack
    {
        [InlineArray(16)]
        private struct ElementBuffer16
        {
            private ElementEntry _element0;
        }

        private ElementBuffer16 _inline;
        private int _inlineCount;
        private List<ElementEntry>? _overflow;

        public readonly int Count => _inlineCount + (_overflow?.Count ?? 0);

        public void Push(ElementEntry entry)
        {
            if (_overflow is null && _inlineCount < 16)
            {
                _inline[_inlineCount++] = entry;
                return;
            }
            (_overflow ??= [with(16)]).Add(entry);
        }

        public readonly ElementEntry Peek()
        {
            if (_overflow is { Count: > 0 } ov)
                return ov[^1];
            return _inline[_inlineCount - 1];
        }

        public void Pop()
        {
            if (_overflow is { Count: > 0 } ov)
            {
                ov.RemoveAt(ov.Count - 1);
                if (ov.Count == 0) _overflow = null;
                return;
            }
            _inline[--_inlineCount] = default;
        }

        public void Clear()
        {
            if (_inlineCount > 0)
            {
                ((Span<ElementEntry>)_inline)[.._inlineCount].Clear();
                _inlineCount = 0;
            }
            _overflow = null;
        }
    }

    private InlineElementStack _elements;
    private HashSet<string>? _attributes;
    private List<string>? _smallAttributes;
    private SmallUtf8AttributeBuffer _smallUtf8Attributes;
    private int _smallUtf8AttributeCount;
    private ulong _smallAttrBloom;
    private Utf8XmlNamespaceScope? _namespaceScope;
    internal bool InheritsDefaultNamespace => _namespaceScope?.HasDefaultNamespace == true;
    private List<PendingAttribute>? _pendingAttributes;
    // Private ordinary transport only: validation keeps staging order; wire order defers implicit bindings.
    private readonly bool _deferAutomaticDeclarations;
    private Dictionary<string, int>? _automaticDeclarations;
    private List<int>? _explicitAttributeOrder;
    private bool _pendingElementValidated;
    private bool _pendingElementValidQName;
    private bool _pendingHasPrefixedOrDeclAttr;
    private int _pendingElementColon;
    private int _pendingElementNameBytes;
    private long _pendingWireAttrBytes;
    private long _pendingTagBytes;
    private long _bytesWritten;
    private bool _startOpen;
    private bool _rootStarted;
    private bool _completed;
    private bool _faulted;
    private bool _disposed;
    private bool _inSinkCallback;
    private RawXmlFragmentValidator? _rawValidator;
    private long _rawScopeVersion;
    // Actual emitted literal suffix, including escaped text and lexical operations.
    private int _bracketSuffix;

    /// <summary>Creates a UTF-8 XML writer writing into <paramref name="sink"/>.</summary>
    /// <param name="sink">Buffer writer receiving emitted UTF-8 XML bytes.</param>
    /// <param name="maxDepth">Maximum element nesting depth.</param>
    /// <param name="maxNameLength">Maximum name length in UTF-16 code units.</param>
    /// <param name="maxAttributes">Maximum attributes on each element (zero is allowed).</param>
    /// <param name="maxDocumentBytes">Maximum emitted UTF-8 bytes, including all markup and escaping.</param>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode: false)
    {
    }

    /// <summary>
    /// Namespace mode buffers only the current start tag, bounded by the remaining document
    /// byte quota (including escaped values), name length and attribute count limits.
    /// Bindings must be supplied explicitly as xmlns attributes; no prefixes are synthesized.
    /// </summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode, lexicalMode: false)
    {
    }

    /// <summary>Lexical mode independently enables validated comments, PIs, CDATA and a typed declaration.</summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode = false, bool lexicalMode = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode,
            lexicalMode, long.MaxValue)
    {
    }

    /// <summary>Creates a UTF-8 XML writer writing into <paramref name="sink"/> using the specified <paramref name="options"/>.</summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, XmlWriterOptions options = default)
        : this(sink, options.MaxDepth, options.MaxNameLength, options.MaxAttributes, options.MaxDocumentBytes,
            options.NamespaceMode, options.LexicalMode, long.MaxValue, fourthEdition: options.IsFourthEdition,
            xml11: options.IsXml11, maxNamespaceDeclarations: options.MaxNamespaceDeclarations,
            fragmentMode: options.FragmentMode, bufferedOutput: options.BufferedOutput)
    {
    }

    /// <summary>Selects an immutable XML 1.0 name and declaration repertoire.</summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, Xml10Edition edition, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode = false, bool lexicalMode = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode,
            lexicalMode, long.MaxValue, fourthEdition: XmlEditionPolicy.IsFourth(edition))
    {
    }

    internal Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode, bool lexicalMode,
        long maxPendingTagBytes, bool spaceBeforeEmptyClose = false, bool deferAutomaticDeclarations = false,
        bool fourthEdition = false, string? flatChildLayout = null, bool xml11 = false,
        int maxNamespaceDeclarations = 0, bool fragmentMode = false, bool bufferedOutput = false)
    {
        if (fourthEdition && xml11)
            ThrowHelper.ThrowArgumentException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.", nameof(fourthEdition));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPendingTagBytes);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDepth, 4096);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxNameLength);
        ArgumentOutOfRangeException.ThrowIfNegative(maxAttributes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxNamespaceDeclarations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        _sink = sink;
        _bufferedOutput = bufferedOutput;
        _lexicalMode = lexicalMode;
        _fragmentMode = fragmentMode;
        _fourthEdition = fourthEdition;
        _xml11 = xml11;
        _spaceBeforeEmptyClose = spaceBeforeEmptyClose;
        _flatChildLayout = flatChildLayout;
        _maxDepth = maxDepth;
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxNamespaceDeclarations = maxNamespaceDeclarations;
        _maxDocumentBytes = maxDocumentBytes;
        _maxPendingTagBytes = maxPendingTagBytes;
        _namespaceScope = namespaceMode ? new Utf8XmlNamespaceScope(fourthEdition, xml11) : null;
        if (deferAutomaticDeclarations)
        {
            if (!namespaceMode) ThrowHelper.ThrowArgumentException("Deferred declarations require namespace mode.", nameof(namespaceMode));
            _deferAutomaticDeclarations = true;
        }
    }

    public long BytesWritten => _bytesWritten;

    /// <summary>Gets the number of bytes buffered in the active sink chunk awaiting <see cref="Flush()"/> or <see cref="Complete()"/>.</summary>
    public int BytesPending => _chunkPos - _chunkOffset;

    /// <summary>
    /// Advances the underlying sink by any bytes buffered in the active chunk when
    /// <see cref="XmlWriterOptions.BufferedOutput"/> is enabled. No-op when no bytes are pending,
    /// in default immediate-advance mode, or after <see cref="Complete()"/>.
    /// </summary>
    public void Flush()
    {
        EnsureNotDisposedOrReentering();
        if (_faulted)
            ThrowHelper.ThrowInvalidOperationException("The writer is faulted.");
        if (_completed || _chunkPos == _chunkOffset)
            return;
        try { FlushActiveChunk(); }
        catch { Fault(); throw; }
    }

    /// <summary>Resets internal writer state for reuse with the current destination sink and options.</summary>
    /// <remarks>The sink is borrowed and never flushed or cleared by <see cref="Reset()"/>. Clears completed or faulted state so the writer can start a fresh XML document.</remarks>
    public void Reset()
    {
        EnsureNotDisposedOrReentering();
        ResetStateCore();
    }

    /// <summary>Resets internal writer state for reuse with a new borrowed destination <paramref name="sink"/> while keeping the current options.</summary>
    public void Reset(IBufferWriter<byte> sink)
    {
        EnsureNotDisposedOrReentering();
        ArgumentNullException.ThrowIfNull(sink);
        _sink = sink;
        ResetStateCore();
    }

    /// <summary>Resets internal writer state for reuse with a new borrowed destination <paramref name="sink"/> and new <paramref name="options"/>.</summary>
    public void Reset(IBufferWriter<byte> sink, XmlWriterOptions options) =>
        ResetCore(sink, options, long.MaxValue);

    internal void Reset(IBufferWriter<byte> sink, XmlWriterOptions options, long maxPendingTagBytes) =>
        ResetCore(sink, options, maxPendingTagBytes);

    private void ResetCore(IBufferWriter<byte> sink, XmlWriterOptions options, long maxPendingTagBytes)
    {
        EnsureNotDisposedOrReentering();
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPendingTagBytes);
        bool fourthEdition = options.IsFourthEdition;
        bool xml11 = options.IsXml11;
        if (fourthEdition && xml11)
            ThrowHelper.ThrowArgumentException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.", nameof(options));
        int maxDepth = options.MaxDepth;
        int maxNameLength = options.MaxNameLength;
        int maxAttributes = options.MaxAttributes;
        int maxNamespaceDeclarations = options.MaxNamespaceDeclarations;
        long maxDocumentBytes = options.MaxDocumentBytes;
        bool namespaceMode = options.NamespaceMode;
        bool lexicalMode = options.LexicalMode;
        if (_deferAutomaticDeclarations && !namespaceMode)
            ThrowHelper.ThrowArgumentException("Deferred declarations require namespace mode.", nameof(options));

        _sink = sink;
        _fourthEdition = fourthEdition;
        _xml11 = xml11;
        _maxDepth = maxDepth;
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxNamespaceDeclarations = maxNamespaceDeclarations;
        _maxDocumentBytes = maxDocumentBytes;
        _maxPendingTagBytes = maxPendingTagBytes;
        _lexicalMode = lexicalMode;
        _fragmentMode = options.FragmentMode;
        _bufferedOutput = options.BufferedOutput;

        if (!namespaceMode)
        {
            _namespaceScope = null;
        }
        else if (_namespaceScope is null || _namespaceScope.FourthEdition != fourthEdition || _namespaceScope.Xml11 != xml11)
        {
            _namespaceScope = new Utf8XmlNamespaceScope(fourthEdition, xml11);
        }

        ResetStateCore();
    }

    private void ZeroActiveArenas()
    {
        if (_elementNameArena is not null && _elementNameArenaHighWater > 0)
            CryptographicOperations.ZeroMemory(_elementNameArena.AsSpan(0, Math.Min(_elementNameArenaHighWater, _elementNameArena.Length)));
        if (_pendingAttrArena is not null && _pendingAttrArenaHighWater > 0)
            CryptographicOperations.ZeroMemory(_pendingAttrArena.AsSpan(0, Math.Min(_pendingAttrArenaHighWater, _pendingAttrArena.Length)));
        _elementNameArenaUsed = 0;
        _elementNameArenaHighWater = 0;
        _pendingAttrArenaUsed = 0;
        _pendingAttrArenaHighWater = 0;
        if (_utf8Cache0.Utf8Bytes is { } c0) CryptographicOperations.ZeroMemory(c0);
        if (_utf8Cache1.Utf8Bytes is { } c1) CryptographicOperations.ZeroMemory(c1);
        if (_utf8Cache2.Utf8Bytes is { } c2) CryptographicOperations.ZeroMemory(c2);
        if (_utf8Cache3.Utf8Bytes is { } c3) CryptographicOperations.ZeroMemory(c3);
        _utf8Cache0 = default;
        _utf8Cache1 = default;
        _utf8Cache2 = default;
        _utf8Cache3 = default;
        _utf8CacheNext = 0;
    }

    private void Fault()
    {
        _faulted = true;
        ClearActiveChunk();
        ZeroActiveArenas();
    }

    private void ResetStateCore(bool zeroArenas = true)
    {
        ClearActiveChunk();
        _elements.Clear();
        if (zeroArenas)
        {
            ZeroActiveArenas();
        }
        else
        {
            _elementNameArenaUsed = 0;
            _elementNameArenaHighWater = 0;
            _pendingAttrArenaUsed = 0;
            _pendingAttrArenaHighWater = 0;
            _utf8Cache0 = default;
            _utf8Cache1 = default;
            _utf8Cache2 = default;
            _utf8Cache3 = default;
            _utf8CacheNext = 0;
        }
        _attributes?.Clear();
        _smallAttributes?.Clear();
        _smallUtf8AttributeCount = 0;
        _smallAttrBloom = 0;
        _pendingAttributes?.Clear();
        _pendingRegularAttributeCount = 0;
        _pendingNamespaceDeclarationCount = 0;
        _automaticDeclarations?.Clear();
        _explicitAttributeOrder?.Clear();
        _namespaceScope?.Reset();
        _nameCache0 = default;
        _nameCache1 = default;
        _nameCache2 = default;
        _nameCache3 = default;
        _nameCacheNext = 0;
        _rawValidator?.Dispose();
        _rawValidator = null;
        _rawScopeVersion = 0;
        _pendingElementValidated = false;
        _pendingElementValidQName = false;
        _pendingHasPrefixedOrDeclAttr = false;
        _pendingElementColon = 0;
        _pendingElementNameBytes = 0;
        _pendingWireAttrBytes = 0;
        _pendingTagBytes = 0;
        _bytesWritten = 0;
        _startOpen = false;
        _rootStarted = false;
        _completed = false;
        _faulted = false;
        _operationStarted = false;
        _bracketSuffix = 0;
    }

    /// <summary>Releases internal state and detaches from the borrowed sink without flushing or disposing the sink.</summary>
    public void Dispose()
    {
        if (_inSinkCallback)
            ThrowHelper.ThrowInvalidOperationException("Sink callbacks cannot reenter the writer.");
        if (_disposed) return;
        _disposed = true;
        ResetStateCore(zeroArenas: false);
        byte[]? elementNameArena = _elementNameArena;
        _elementNameArena = null;
        byte[]? pendingAttrArena = _pendingAttrArena;
        _pendingAttrArena = null;
        _namespaceScope = null;
        _sink = null!;
        try
        {
            if (elementNameArena is not null)
                ZeroingArrayPool.Return(elementNameArena);
        }
        finally
        {
            if (pendingAttrArena is not null)
                ZeroingArrayPool.Return(pendingAttrArena);
        }
    }

    private void EnsureNotDisposedOrReentering()
    {
        if (_inSinkCallback)
            ThrowHelper.ThrowInvalidOperationException("Sink callbacks cannot reenter the writer.");
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void StartElement(string name) => StartElementCore(name, preValidatedNcName: false);

    /// <summary>Writes a pre-validated, pre-encoded element name without re-validating or transcoding UTF-16.</summary>
    public void StartElement(XmlEncodedText name)
    {
        EnsureActive();
        try
        {
            byte[] utf8 = name.RawUtf8Bytes;
            if (utf8.Length == 0)
                ThrowHelper.ThrowArgumentException("Empty name is not allowed.", nameof(name));
            if (name.Utf16Length > _maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            bool allowQName = _namespaceScope is not null;
            if (allowQName ? !name.IsValidQName(_fourthEdition) : !name.IsValidNcName(_fourthEdition))
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? (allowQName ? "An XML 1.0 Fourth Edition QName is required." : "An XML 1.0 Fourth Edition NCName is required.")
                    : (allowQName ? "An XML 1.0 Fifth Edition QName is required." : "An XML 1.0 Fifth Edition NCName is required."), nameof(name));
            if (_elements.Count == _maxDepth)
                ThrowHelper.ThrowElementDepthQuotaExceeded();
            if (_rootStarted && _elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Only one root element is allowed.");
            CloseStart();
            if (_flatChildLayout is not null && _elements.Count == 1) Write(_flatChildLayout);
            if (_namespaceScope is null)
            {
                WriteStartTagUtf8(utf8);
            }
            else
            {
                _pendingTagBytes = 0;
                _pendingWireAttrBytes = 0;
                _pendingHasPrefixedOrDeclAttr = false;
                ReservePendingBytes(1L + utf8.Length + 2);
                _pendingElementValidated = name.ColonIndex < 0;
                _pendingElementValidQName = true;
                _pendingElementColon = name.ColonIndex;
                _pendingElementNameBytes = utf8.Length;
            }
            _elements.Push(new ElementEntry(name.Value, utf8, name.IsAscii, utf8.Length));
            _rootStarted = true;
            _startOpen = true;
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a UTF-8 XML element name directly.</summary>
    public void StartElementUtf8(ReadOnlySpan<byte> utf8Name)
    {
        EnsureActive();
        try
        {
            if (utf8Name.IsEmpty)
                ThrowHelper.ThrowArgumentException("Empty name or name length quota exceeded.", nameof(utf8Name));
            int colonIndex = -1;
            bool validQName = true;
            bool isAscii;
            if (_namespaceScope is null)
            {
                if (!XmlNameCharacters.IsUtf8NCName(utf8Name, _fourthEdition, out isAscii))
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition NCName is required."
                        : "An XML 1.0 Fifth Edition NCName is required.", nameof(utf8Name));
            }
            else
            {
                validQName = XmlNameCharacters.TryValidateUtf8QName(utf8Name, _fourthEdition, out int utf8Colon, out isAscii);
                if (!validQName)
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition QName is required."
                        : "An XML 1.0 Fifth Edition QName is required.", nameof(utf8Name));
                colonIndex = utf8Colon;
            }
            int charCount = isAscii ? utf8Name.Length : Utf8.GetCharCount(utf8Name);
            if (charCount > _maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            if (_elements.Count == _maxDepth)
                ThrowHelper.ThrowElementDepthQuotaExceeded();
            if (_rootStarted && _elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Only one root element is allowed.");
            CloseStart();
            if (_flatChildLayout is not null && _elements.Count == 1) Write(_flatChildLayout);
            int arenaOffset = AppendElementNameArena(utf8Name);
            string decoded;
            if (_namespaceScope is null)
            {
                decoded = string.Empty;
                WriteStartTagUtf8(utf8Name);
            }
            else
            {
                decoded = colonIndex < 0 ? string.Empty : DecodeCachedUtf8Name(utf8Name);
                _pendingTagBytes = 0;
                _pendingWireAttrBytes = 0;
                _pendingHasPrefixedOrDeclAttr = false;
                ReservePendingBytes(1L + utf8Name.Length + 2);
                _pendingElementValidated = colonIndex < 0;
                _pendingElementValidQName = validQName;
                _pendingElementColon = colonIndex < 0 ? -1 : isAscii ? colonIndex : decoded.IndexOf(':', StringComparison.Ordinal);
                _pendingElementNameBytes = utf8Name.Length;
            }
            _elements.Push(new ElementEntry(decoded, null, isAscii, utf8Name.Length, arenaOffset));
            _rootStarted = true;
            _startOpen = true;
        }
        catch { Fault(); throw; }
    }

    // Trusted internal entry point for CoreUtf8XmlWriter when prefix is empty and localName already passed NcName.
    internal void StartElementValidated(string name) => StartElementCore(name, preValidatedNcName: true);

    private void StartElementCore(string name, bool preValidatedNcName)
    {
        EnsureActive();
        try
        {
            int colonIndex = -1;
            bool validQName = true;
            bool isAscii;
            int nameBytes;
            if (!preValidatedNcName)
            {
                ValidateNameCached(name, out colonIndex, out validQName, out isAscii, out nameBytes, out _);
            }
            else
            {
                isAscii = Ascii.IsValid(name);
                nameBytes = isAscii ? name.Length : Utf8.GetByteCount(name);
            }
            if (_elements.Count == _maxDepth)
                ThrowHelper.ThrowElementDepthQuotaExceeded();
            if (_rootStarted && _elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Only one root element is allowed.");
            CloseStart();
            if (_flatChildLayout is not null && _elements.Count == 1) Write(_flatChildLayout);
            if (_namespaceScope is null)
            {
                WriteStartTagChars(name.AsSpan(), isAscii, nameBytes);
            }
            else
            {
                _pendingTagBytes = 0;
                _pendingWireAttrBytes = 0;
                _pendingHasPrefixedOrDeclAttr = false;
                ReservePendingBytes(1L + nameBytes + 2); // <name plus />
                _pendingElementValidated = preValidatedNcName;
                _pendingElementValidQName = validQName;
                _pendingElementColon = colonIndex;
                _pendingElementNameBytes = nameBytes;
            }
            _elements.Push(new ElementEntry(name, null, isAscii, nameBytes));
            _rootStarted = true;
            _startOpen = true;
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a strict UTF-8 attribute value.</summary>
    public void AttributeUtf8(string name, ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            if (value.Length > _maxDocumentBytes - _bytesWritten - _pendingTagBytes ||
                (_namespaceScope is not null && value.Length > _maxPendingTagBytes - _pendingTagBytes))
                ThrowHelper.ThrowXmlProcessingException("Attribute value byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            ValidateNameCached(name, out int colonIndex, out bool validQName, out bool isAsciiName, out int nameBytes, out bool isDeclaration);
            if (_namespaceScope is null && string.Equals(name, "xmlns", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(name));
            if (_namespaceScope is not null)
            {
                long escapedBytes = _xml11 ? ValidateAndMeasureXml11Utf8Attribute(value) : ValidateAndMeasureUtf8Attribute(value);
                CheckAndTrackNamespaceAttribute(name, isDeclaration);
                long attrWireBytes = 4L + nameBytes + escapedBytes;
                ReservePendingBytes(attrWireBytes); // space, equals, quotes, value
                string decoded;
                int valOffset = -1;
                if (isDeclaration)
                {
                    decoded = value.IsEmpty ? string.Empty : Utf8.GetString(value);
                }
                else
                {
                    decoded = string.Empty;
                    if (!value.IsEmpty)
                        valOffset = AppendPendingAttrArena(value);
                }
                StagePendingAttribute(new PendingAttribute(name, decoded, null, null, colonIndex, validQName,
                    isDeclaration, isAsciiName, nameBytes, (int)Math.Min(escapedBytes, int.MaxValue),
                    ArenaNameOffset: -1, ArenaValueOffset: valOffset, ArenaValueLength: value.Length,
                    Utf8ValueNeedsEscape: escapedBytes != value.Length), attrWireBytes);
            }
            else if (!_xml11)
            {
                long escapedBytes = ValidateAndMeasureUtf8Attribute(value);
                CheckAndTrackNonNamespaceAttribute(name, isAsciiName);
                if (4L + nameBytes + escapedBytes <= 1024)
                {
                    WriteCharsNameUtf8AttributeFused(name.AsSpan(), isAsciiName, nameBytes, value, escapedBytes);
                }
                else
                {
                    WriteRawAscii(" "u8);
                    WriteNameChars(name.AsSpan(), isAsciiName);
                    WriteRawAscii("=\""u8);
                    WriteEscapedUtf8(value, attribute: true);
                    WriteRawAscii("\""u8);
                }
            }
            else
            {
                ValidateXml11Utf8Characters(value);
                CheckAndTrackNonNamespaceAttribute(name, isAsciiName);
                WriteRawAscii(" "u8);
                WriteNameChars(name.AsSpan(), isAsciiName);
                WriteRawAscii("=\""u8);
                WriteEscapedUtf8(value, attribute: true);
                WriteRawAscii("\""u8);
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a UTF-8 attribute name and UTF-8 attribute value directly.</summary>
    public void AttributeUtf8(ReadOnlySpan<byte> utf8Name, ReadOnlySpan<byte> utf8Value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            if (utf8Name.IsEmpty)
                ThrowHelper.ThrowArgumentException("Empty name or name length quota exceeded.", nameof(utf8Name));
            if (utf8Value.Length > _maxDocumentBytes - _bytesWritten - _pendingTagBytes ||
                (_namespaceScope is not null && utf8Value.Length > _maxPendingTagBytes - _pendingTagBytes))
                ThrowHelper.ThrowXmlProcessingException("Attribute value byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            int utf8Colon = -1;
            if (_namespaceScope is null)
            {
                if (!XmlNameCharacters.IsUtf8NCName(utf8Name, _fourthEdition, out bool isAsciiName))
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition NCName is required."
                        : "An XML 1.0 Fifth Edition NCName is required.", nameof(utf8Name));
                if (utf8Name.SequenceEqual("xmlns"u8))
                    ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(utf8Name));
                int charCount = isAsciiName ? utf8Name.Length : Utf8.GetCharCount(utf8Name);
                if (charCount > _maxNameLength)
                    ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                long escapedBytes = 0;
                if (_xml11) ValidateXml11Utf8Characters(utf8Value);
                else escapedBytes = ValidateAndMeasureUtf8Attribute(utf8Value);
                CheckAndTrackNonNamespaceUtf8Attribute(utf8Name, isAsciiName, charCount);
                if (!_xml11 && 4L + utf8Name.Length + escapedBytes <= 1024)
                {
                    WriteUtf8AttributeFused(utf8Name, utf8Value, escapedBytes);
                }
                else
                {
                    WriteRawAscii(" "u8);
                    WriteUtf8Direct(utf8Name);
                    WriteRawAscii("=\""u8);
                    WriteEscapedUtf8(utf8Value, attribute: true);
                    WriteRawAscii("\""u8);
                }
            }
            else
            {
                if (!XmlNameCharacters.TryValidateUtf8QName(utf8Name, _fourthEdition, out utf8Colon, out bool isAsciiName))
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition QName is required."
                        : "An XML 1.0 Fifth Edition QName is required.", nameof(utf8Name));
                int charCount = isAsciiName ? utf8Name.Length : Utf8.GetCharCount(utf8Name);
                if (charCount > _maxNameLength)
                    ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                long escapedBytes = _xml11 ? ValidateAndMeasureXml11Utf8Attribute(utf8Value) : ValidateAndMeasureUtf8Attribute(utf8Value);
                bool isDeclaration = utf8Name.Length == 5
                    ? utf8Name.SequenceEqual("xmlns"u8)
                    : utf8Name.Length > 5 && utf8Name.StartsWith("xmlns:"u8);
                string decodedName = (utf8Colon >= 0 || isDeclaration) ? DecodeCachedUtf8Name(utf8Name) : string.Empty;
                if (decodedName.Length > 0)
                    CheckAndTrackNamespaceAttribute(decodedName, isDeclaration);
                else
                    CheckAndTrackNamespaceAttributeUtf8(utf8Name, charCount, isDeclaration);
                long attrWireBytes = 4L + utf8Name.Length + escapedBytes;
                ReservePendingBytes(attrWireBytes);
                int nameOffset = AppendPendingAttrArena(utf8Name);
                string decodedVal;
                int valOffset = -1;
                if (isDeclaration)
                {
                    decodedVal = utf8Value.IsEmpty ? string.Empty : Utf8.GetString(utf8Value);
                }
                else
                {
                    decodedVal = string.Empty;
                    if (!utf8Value.IsEmpty)
                        valOffset = AppendPendingAttrArena(utf8Value);
                }
                int charColon = utf8Colon < 0 ? -1 : isAsciiName ? utf8Colon : decodedName.IndexOf(':', StringComparison.Ordinal);
                StagePendingAttribute(new PendingAttribute(decodedName, decodedVal, null, null, charColon, true,
                    isDeclaration, isAsciiName, utf8Name.Length, (int)Math.Min(escapedBytes, int.MaxValue),
                    ArenaNameOffset: nameOffset, ArenaValueOffset: valOffset, ArenaValueLength: utf8Value.Length,
                    Utf8ValueNeedsEscape: escapedBytes != utf8Value.Length), attrWireBytes);
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an attribute with a pre-validated, pre-encoded name and a strict UTF-8 value.</summary>
    public void AttributeUtf8(XmlEncodedText name, ReadOnlySpan<byte> utf8Value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            byte[] nameUtf8 = name.RawUtf8Bytes;
            if (nameUtf8.Length == 0)
                ThrowHelper.ThrowArgumentException("Empty name is not allowed.", nameof(name));
            if (name.Utf16Length > _maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            if (utf8Value.Length > _maxDocumentBytes - _bytesWritten - _pendingTagBytes ||
                (_namespaceScope is not null && utf8Value.Length > _maxPendingTagBytes - _pendingTagBytes))
                ThrowHelper.ThrowXmlProcessingException("Attribute value byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            bool allowQName = _namespaceScope is not null;
            if (allowQName ? !name.IsValidQName(_fourthEdition) : !name.IsValidNcName(_fourthEdition))
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? (allowQName ? "An XML 1.0 Fourth Edition QName is required." : "An XML 1.0 Fourth Edition NCName is required.")
                    : (allowQName ? "An XML 1.0 Fifth Edition QName is required." : "An XML 1.0 Fifth Edition NCName is required."), nameof(name));
            string nameStr = name.Value;
            if (!allowQName && string.Equals(nameStr, "xmlns", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(name));
            if (allowQName)
            {
                long escapedBytes = _xml11 ? ValidateAndMeasureXml11Utf8Attribute(utf8Value) : ValidateAndMeasureUtf8Attribute(utf8Value);
                bool isDeclaration = name.IsDeclaration;
                CheckAndTrackNamespaceAttribute(nameStr, isDeclaration);
                long attrWireBytes = 4L + nameUtf8.Length + escapedBytes;
                ReservePendingBytes(attrWireBytes);
                string decodedVal;
                int valOffset = -1;
                if (isDeclaration)
                {
                    decodedVal = utf8Value.IsEmpty ? string.Empty : Utf8.GetString(utf8Value);
                }
                else
                {
                    decodedVal = string.Empty;
                    if (!utf8Value.IsEmpty)
                        valOffset = AppendPendingAttrArena(utf8Value);
                }
                StagePendingAttribute(new PendingAttribute(nameStr, decodedVal, nameUtf8, null, name.ColonIndex, true,
                    isDeclaration, name.IsAscii, nameUtf8.Length, (int)Math.Min(escapedBytes, int.MaxValue),
                    ArenaNameOffset: -1, ArenaValueOffset: valOffset, ArenaValueLength: utf8Value.Length,
                    Utf8ValueNeedsEscape: escapedBytes != utf8Value.Length), attrWireBytes);
            }
            else
            {
                long escapedBytes = 0;
                if (_xml11) ValidateXml11Utf8Characters(utf8Value);
                else escapedBytes = ValidateAndMeasureUtf8Attribute(utf8Value);
                CheckAndTrackNonNamespaceAttribute(nameStr, name.IsAscii);
                if (!_xml11 && 4L + nameUtf8.Length + escapedBytes <= 1024)
                {
                    WriteUtf8AttributeFused(nameUtf8, utf8Value, escapedBytes);
                }
                else
                {
                    WriteRawAscii(" "u8);
                    WriteUtf8Direct(nameUtf8);
                    WriteRawAscii("=\""u8);
                    WriteEscapedUtf8(utf8Value, attribute: true);
                    WriteRawAscii("\""u8);
                }
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an attribute with a pre-validated, pre-encoded name and a UTF-16 value.</summary>
    public void Attribute(XmlEncodedText name, string value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            byte[] nameUtf8 = name.RawUtf8Bytes;
            if (nameUtf8.Length == 0)
                ThrowHelper.ThrowArgumentException("Empty name is not allowed.", nameof(name));
            if (name.Utf16Length > _maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            bool allowQName = _namespaceScope is not null;
            if (allowQName ? !name.IsValidQName(_fourthEdition) : !name.IsValidNcName(_fourthEdition))
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? (allowQName ? "An XML 1.0 Fourth Edition QName is required." : "An XML 1.0 Fourth Edition NCName is required.")
                    : (allowQName ? "An XML 1.0 Fifth Edition QName is required." : "An XML 1.0 Fifth Edition NCName is required."), nameof(name));
            string nameStr = name.Value;
            if (!allowQName && string.Equals(nameStr, "xmlns", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(name));
            ArgumentNullException.ThrowIfNull(value);
            if (allowQName)
            {
                long escapedBytes = _xml11 ? ValidateAndMeasureXml11AttributeChars(value.AsSpan()) : ValidateAndMeasureAttributeChars(value.AsSpan());
                bool isDeclaration = name.IsDeclaration;
                CheckAndTrackNamespaceAttribute(nameStr, isDeclaration);
                long attrWireBytes = 4L + nameUtf8.Length + escapedBytes;
                ReservePendingBytes(attrWireBytes);
                StagePendingAttribute(new PendingAttribute(nameStr, value, nameUtf8, null, name.ColonIndex, true,
                    isDeclaration, name.IsAscii, nameUtf8.Length, (int)Math.Min(escapedBytes, int.MaxValue)), attrWireBytes);
            }
            else
            {
                if (!_xml11 && value.Length <= 128 && IsPlainAttributeAscii(value.AsSpan()))
                {
                    CheckAndTrackNonNamespaceAttribute(nameStr, name.IsAscii);
                    WritePlainAsciiAttributeDirectUtf8Name(nameUtf8, value.AsSpan());
                    return;
                }
                if (_xml11) ValidateXml11Characters(value.AsSpan());
                else FastWriteValidation.ValidateSpan(value);
                CheckAndTrackNonNamespaceAttribute(nameStr, name.IsAscii);
                WriteAttributeDirectUtf8NameSlow(nameUtf8, value.AsSpan());
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an attribute using pre-validated, pre-encoded UTF-8 name and attribute value.</summary>
    public void Attribute(XmlEncodedText name, XmlEncodedText value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            byte[] nameUtf8 = name.RawUtf8Bytes;
            if (nameUtf8.Length == 0)
                ThrowHelper.ThrowArgumentException("Empty name is not allowed.", nameof(name));
            if (name.Utf16Length > _maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            if (!value.IsPreEscapedAttribute)
                ThrowHelper.ThrowArgumentException("A pre-encoded XML attribute value is required (use XmlEncodedText.EncodeAttributeValue).", nameof(value));
            bool allowQName = _namespaceScope is not null;
            if (allowQName ? !name.IsValidQName(_fourthEdition) : !name.IsValidNcName(_fourthEdition))
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? (allowQName ? "An XML 1.0 Fourth Edition QName is required." : "An XML 1.0 Fourth Edition NCName is required.")
                    : (allowQName ? "An XML 1.0 Fifth Edition QName is required." : "An XML 1.0 Fifth Edition NCName is required."), nameof(name));
            string nameStr = name.Value;
            if (!allowQName && string.Equals(nameStr, "xmlns", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(name));
            byte[] valUtf8 = value.RawUtf8Bytes;
            if (allowQName)
            {
                bool isDeclaration = name.IsDeclaration;
                CheckAndTrackNamespaceAttribute(nameStr, isDeclaration);
                long attrWireBytes = 4L + nameUtf8.Length + valUtf8.Length;
                ReservePendingBytes(attrWireBytes);
                StagePendingAttribute(new PendingAttribute(nameStr, value.Value, nameUtf8, valUtf8, name.ColonIndex, true,
                    isDeclaration, name.IsAscii, nameUtf8.Length, valUtf8.Length), attrWireBytes);
            }
            else
            {
                CheckAndTrackNonNamespaceAttribute(nameStr, name.IsAscii);
                if (nameUtf8.Length <= 1020 && valUtf8.Length <= 1020 - nameUtf8.Length)
                {
                    int total = 4 + nameUtf8.Length + valUtf8.Length;
                    if (total > _maxDocumentBytes - _bytesWritten)
                        ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
                    if (_bufferedOutput)
                    {
                        Span<byte> buf = AcquireBufferedSpan(total);
                        buf[0] = (byte)' ';
                        nameUtf8.CopyTo(buf[1..]);
                        int pos = 1 + nameUtf8.Length;
                        buf[pos++] = (byte)'=';
                        buf[pos++] = (byte)'"';
                        valUtf8.CopyTo(buf[pos..]);
                        pos += valUtf8.Length;
                        buf[pos++] = (byte)'"';
                        CommitBuffered(total);
                        _bracketSuffix = 0;
                    }
                    else
                    {
                        _inSinkCallback = true;
                        try
                        {
                            Span<byte> buf = _sink.GetSpan(total);
                            if (buf.Length < total)
                                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                            buf[0] = (byte)' ';
                            nameUtf8.CopyTo(buf[1..]);
                            int pos = 1 + nameUtf8.Length;
                            buf[pos++] = (byte)'=';
                            buf[pos++] = (byte)'"';
                            valUtf8.CopyTo(buf[pos..]);
                            pos += valUtf8.Length;
                            buf[pos++] = (byte)'"';
                            _sink.Advance(total);
                            _bytesWritten += total;
                            _bracketSuffix = 0;
                        }
                        finally { _inSinkCallback = false; }
                    }
                }
                else
                {
                    WriteRawAscii(" "u8);
                    WriteUtf8Direct(nameUtf8);
                    WriteRawAscii("=\""u8);
                    WriteUtf8Direct(valUtf8);
                    WriteRawAscii("\""u8);
                }
            }
        }
        catch { Fault(); throw; }
    }

    public void Attribute(string name, string value) => Attribute(name, value, automaticDeclaration: false);

    /// <summary>
    /// Registers an inherited in-scope XML namespace binding on a namespace-enabled writer before any content is written,
    /// so child elements and attributes can reference <paramref name="prefix"/> without emitting redundant <c>xmlns</c> declarations.
    /// </summary>
    public void AddInheritedNamespace(string prefix, string namespaceUri)
    {
        EnsureActive(declaration: true);
        try
        {
            ArgumentNullException.ThrowIfNull(prefix);
            ArgumentNullException.ThrowIfNull(namespaceUri);
            if (_namespaceScope is null)
                ThrowHelper.ThrowInvalidOperationException("Inherited namespaces require namespace mode.");
            if (_operationStarted || _rootStarted || _elements.Count != 0)
                ThrowHelper.ThrowInvalidOperationException("Inherited namespaces must be registered before any XML content is written.");

            if (_xml11)
                ValidateXml11Characters(namespaceUri.AsSpan());
            else
                FastWriteValidation.ValidateSpan(namespaceUri);

            _namespaceScope.AddInheritedBinding(prefix, namespaceUri);
            _rawScopeVersion++;
        }
        catch { Fault(); throw; }
    }

    /// <summary>UTF-8 span overload of <see cref="AddInheritedNamespace(string, string)"/>.</summary>
    public void AddInheritedNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8, ReadOnlySpan<byte> namespaceUriUtf8)
    {
        EnsureActive(declaration: true);
        try
        {
            if (_namespaceScope is null)
                ThrowHelper.ThrowInvalidOperationException("Inherited namespaces require namespace mode.");
            if (_operationStarted || _rootStarted || _elements.Count != 0)
                ThrowHelper.ThrowInvalidOperationException("Inherited namespaces must be registered before any XML content is written.");

            if (!prefixUtf8.IsEmpty && !XmlNameCharacters.IsUtf8NCName(prefixUtf8, _fourthEdition))
                ThrowHelper.ThrowArgumentException("Invalid namespace prefix.", nameof(prefixUtf8));

            if (_xml11)
                ValidateXml11Utf8Characters(namespaceUriUtf8);
            else
                ValidateUtf8XmlCharacters(namespaceUriUtf8);

            string prefix = prefixUtf8.IsEmpty ? string.Empty : Utf8.GetString(prefixUtf8);
            string namespaceUri = namespaceUriUtf8.IsEmpty ? string.Empty : Utf8.GetString(namespaceUriUtf8);
            _namespaceScope.AddInheritedBinding(prefix, namespaceUri);
            _rawScopeVersion++;
        }
        catch { Fault(); throw; }
    }

    /// <summary>
    /// Writes non-redundant namespace declarations from <paramref name="namespaces"/> onto the currently open start tag.
    /// Requires namespace mode to be enabled.
    /// </summary>
    public void WriteNamespaceDeclarations(Serialization.XmlSerializerNamespaces namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        EnsureActive();
        if (_namespaceScope is null)
            ThrowHelper.ThrowInvalidOperationException("Namespace declarations require namespace mode.");
        if (!_startOpen)
            ThrowHelper.ThrowInvalidOperationException("Namespace declarations require an open start tag.");
        namespaces.ValidateForEdition(_fourthEdition ? Xml10Edition.Fourth : Xml10Edition.Fifth);
        try
        {
            ReadOnlySpan<KeyValuePair<string, string>> entries = namespaces.AsSpan();
            for (int i = 0; i < entries.Length; i++)
            {
                string prefix = entries[i].Key;
                string uri = entries[i].Value;
                string attrName = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
                if (_pendingAttributes is { Count: > 0 } pending)
                {
                    bool alreadyPendingSame = false;
                    for (int j = 0; j < pending.Count; j++)
                    {
                        if (string.Equals(pending[j].Name, attrName, StringComparison.Ordinal))
                        {
                            if (string.Equals(pending[j].Value, uri, StringComparison.Ordinal))
                            {
                                alreadyPendingSame = true;
                            }
                            break;
                        }
                    }
                    if (alreadyPendingSame) continue;
                }
                if (_namespaceScope.TryLookupActiveNamespace(prefix, out string? existingUri) &&
                    string.Equals(existingUri, uri, StringComparison.Ordinal))
                {
                    continue;
                }
                Attribute(attrName, uri, automaticDeclaration: false);
            }
        }
        catch { Fault(); throw; }
    }

    internal void AutomaticNamespaceDeclaration(string name, string value) =>
        Attribute(name, value, automaticDeclaration: true);

    // The adapter has already validated the explicit URI against this generated binding.
    // Promote its existing slot, rather than charging/staging a duplicate declaration.
    internal void MakeNamespaceDeclarationExplicit(string name)
    {
        EnsureActive();
        try
        {
            int index = 0;
            if (!_startOpen || _automaticDeclarations is null ||
                !_automaticDeclarations.Remove(name, out index))
                ThrowHelper.ThrowInvalidOperationException("No automatic declaration is pending.");
            (_explicitAttributeOrder ??= []).Add(index);
        }
        catch { Fault(); throw; }
    }

    private void Attribute(string name, string value, bool automaticDeclaration)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
            ValidateNameCached(name, out int colonIndex, out bool validQName, out bool isAsciiName, out int nameBytes, out bool isDeclaration);
            if (_namespaceScope is null && string.Equals(name, "xmlns", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("Namespace declarations are not supported.", nameof(name));
            ArgumentNullException.ThrowIfNull(value);
            if (_namespaceScope is not null)
            {
                long escapedBytes = _xml11 ? ValidateAndMeasureXml11AttributeChars(value.AsSpan()) : ValidateAndMeasureAttributeChars(value.AsSpan());
                CheckAndTrackNamespaceAttribute(name, isDeclaration);
                long attrWireBytes = 4L + nameBytes + escapedBytes;
                ReservePendingBytes(attrWireBytes); // space, equals, quotes, value
                StagePendingAttribute(new PendingAttribute(name, value, null, null, colonIndex, validQName,
                    isDeclaration, isAsciiName, nameBytes, (int)Math.Min(escapedBytes, int.MaxValue)),
                    attrWireBytes, automaticDeclaration);
            }
            else
            {
                if (!_xml11 && isAsciiName && value.Length <= 128 && IsPlainAttributeAscii(value.AsSpan()))
                {
                    CheckAndTrackNonNamespaceAttribute(name, isAscii: true);
                    WritePlainAsciiAttributeDirect(name.AsSpan(), value.AsSpan());
                    return;
                }
                if (_xml11) ValidateXml11Characters(value.AsSpan());
                else FastWriteValidation.ValidateSpan(value);
                CheckAndTrackNonNamespaceAttribute(name, isAsciiName);
                WriteAttributeDirectSlow(name.AsSpan(), isAsciiName, value.AsSpan());
            }
        }
        catch { Fault(); throw; }
    }

    private void StagePendingAttribute(in PendingAttribute attr, long wireBytes, bool automaticDeclaration = false)
    {
        var pending = _pendingAttributes ??= [];
        int index = pending.Count;
        pending.Add(attr);
        _pendingWireAttrBytes += wireBytes;
        if (attr.ColonIndex >= 0 || attr.IsDeclaration || !attr.IsValidQName)
            _pendingHasPrefixedOrDeclAttr = true;
        if (_deferAutomaticDeclarations)
        {
            if (automaticDeclaration) (_automaticDeclarations ??= [with(StringComparer.Ordinal)]).Add(attr.Name, index);
            else (_explicitAttributeOrder ??= []).Add(index);
        }
    }

    private void ClearAttributeTracking()
    {
        _attributes?.Clear();
        _smallAttributes?.Clear();
        _smallUtf8AttributeCount = 0;
        _smallAttrBloom = 0;
        if (_namespaceScope is null)
            _pendingAttrArenaUsed = 0;
    }

    private void CheckAndTrackNamespaceAttribute(string name, bool isDeclaration)
    {
        var pending = _pendingAttributes;
        int count = pending?.Count ?? 0;
        if (_maxNamespaceDeclarations == 0)
        {
            if (count == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
        }
        else if (isDeclaration)
        {
            if (_pendingNamespaceDeclarationCount == _maxNamespaceDeclarations)
                ThrowHelper.ThrowNamespaceDeclarationQuotaExceeded();
        }
        else
        {
            if (_pendingRegularAttributeCount == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
        }

        if (_attributes is not null)
        {
            if (!_attributes.Add(name))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
        }
        else if (count < 8)
        {
            if (pending is not null)
            {
                var span = CollectionsMarshal.AsSpan(pending);
                for (int i = 0; i < span.Length; i++)
                {
                    ref readonly PendingAttribute existing = ref span[i];
                    if (existing.Name.Length > 0)
                    {
                        if (string.Equals(existing.Name, name, StringComparison.Ordinal))
                            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
                    }
                    else if (existing.ArenaNameOffset >= 0)
                    {
                        ReadOnlySpan<byte> existingUtf8 = _pendingAttrArena.AsSpan(existing.ArenaNameOffset, existing.NameUtf8Bytes);
                        if (existing.IsAsciiName)
                        {
                            if (name.Length == existingUtf8.Length && Ascii.Equals(name, existingUtf8))
                                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
                        }
                        else if (Utf8XmlPrimitives.Utf8EqualsUtf16(existingUtf8, name))
                        {
                            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
                        }
                    }
                }
            }
        }
        else
        {
            var attrs = _attributes = new HashSet<string>(count + 4, StringComparer.Ordinal);
            if (pending is not null)
            {
                foreach (var existing in pending)
                {
                    string existingName = existing.Name.Length > 0
                        ? existing.Name
                        : existing.Utf8Name is { } u
                            ? Utf8.GetString(u)
                            : Utf8.GetString(_pendingAttrArena.AsSpan(existing.ArenaNameOffset, existing.NameUtf8Bytes));
                    attrs.Add(existingName);
                }
            }
            if (!attrs.Add(name))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
        }

        if (isDeclaration)
            _pendingNamespaceDeclarationCount++;
        else
            _pendingRegularAttributeCount++;
    }

    private void CheckAndTrackNamespaceAttributeUtf8(ReadOnlySpan<byte> utf8Name, int charCount, bool isDeclaration)
    {
        var pending = _pendingAttributes;
        int count = pending?.Count ?? 0;
        if (_maxNamespaceDeclarations == 0)
        {
            if (count == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
        }
        else if (isDeclaration)
        {
            if (_pendingNamespaceDeclarationCount == _maxNamespaceDeclarations)
                ThrowHelper.ThrowNamespaceDeclarationQuotaExceeded();
        }
        else
        {
            if (_pendingRegularAttributeCount == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
        }

        if (_attributes is not null)
        {
            AddNamespaceAttributeUtf8ToSet(utf8Name, charCount);
        }
        else if (count < 8)
        {
            if (pending is not null)
            {
                var span = CollectionsMarshal.AsSpan(pending);
                for (int i = 0; i < span.Length; i++)
                {
                    ref readonly PendingAttribute existing = ref span[i];
                    if (existing.NameUtf8Bytes != utf8Name.Length)
                        continue;
                    if (existing.ArenaNameOffset >= 0)
                    {
                        if (utf8Name.SequenceEqual(_pendingAttrArena.AsSpan(existing.ArenaNameOffset, existing.NameUtf8Bytes)))
                            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
                    }
                    else if (existing.Utf8Name is { } existingUtf8)
                    {
                        if (utf8Name.SequenceEqual(existingUtf8))
                            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
                    }
                    else if (Utf8XmlPrimitives.Utf8EqualsUtf16(utf8Name, existing.Name))
                    {
                        ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
                    }
                }
            }
        }
        else
        {
            var attrs = _attributes = new HashSet<string>(count + 4, StringComparer.Ordinal);
            if (pending is not null)
            {
                foreach (var existing in pending)
                {
                    string existingName = existing.Name.Length > 0
                        ? existing.Name
                        : existing.Utf8Name is { } u
                            ? Utf8.GetString(u)
                            : Utf8.GetString(_pendingAttrArena.AsSpan(existing.ArenaNameOffset, existing.NameUtf8Bytes));
                    attrs.Add(existingName);
                }
            }
            string decoded = Utf8.GetString(utf8Name);
            if (!attrs.Add(decoded))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
        }

        if (isDeclaration)
            _pendingNamespaceDeclarationCount++;
        else
            _pendingRegularAttributeCount++;
    }

    private int AppendElementNameArena(ReadOnlySpan<byte> utf8Name)
    {
        int offset = _elementNameArenaUsed;
        int needed = offset + utf8Name.Length;
        byte[]? arena = _elementNameArena;
        if (arena is null || needed > arena.Length)
        {
            int newSize = arena is null ? Math.Max(256, needed) : Math.Max(arena.Length * 2, needed);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            if (arena is not null)
            {
                if (offset > 0) arena.AsSpan(0, offset).CopyTo(next);
                ZeroingArrayPool.Return(arena);
            }
            arena = _elementNameArena = next;
            _elementNameArenaHighWater = offset;
        }
        utf8Name.CopyTo(arena.AsSpan(offset));
        _elementNameArenaUsed = needed;
        if (needed > _elementNameArenaHighWater)
            _elementNameArenaHighWater = needed;
        return offset;
    }

    private int AppendPendingAttrArena(ReadOnlySpan<byte> utf8Bytes)
    {
        int offset = _pendingAttrArenaUsed;
        int needed = offset + utf8Bytes.Length;
        byte[]? arena = _pendingAttrArena;
        if (arena is null || needed > arena.Length)
        {
            int newSize = arena is null ? Math.Max(512, needed) : Math.Max(arena.Length * 2, needed);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            if (arena is not null)
            {
                if (offset > 0) arena.AsSpan(0, offset).CopyTo(next);
                ZeroingArrayPool.Return(arena);
            }
            arena = _pendingAttrArena = next;
            _pendingAttrArenaHighWater = offset;
        }
        utf8Bytes.CopyTo(arena.AsSpan(offset));
        _pendingAttrArenaUsed = needed;
        if (needed > _pendingAttrArenaHighWater)
            _pendingAttrArenaHighWater = needed;
        return offset;
    }

    private string DecodeCachedUtf8Name(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty) return string.Empty;
        if (_utf8Cache0.Utf8Bytes is { } b0 && utf8.SequenceEqual(b0)) return _utf8Cache0.Value!;
        if (_utf8Cache1.Utf8Bytes is { } b1 && utf8.SequenceEqual(b1)) return _utf8Cache1.Value!;
        if (_utf8Cache2.Utf8Bytes is { } b2 && utf8.SequenceEqual(b2)) return _utf8Cache2.Value!;
        if (_utf8Cache3.Utf8Bytes is { } b3 && utf8.SequenceEqual(b3)) return _utf8Cache3.Value!;

        string decoded = Utf8.GetString(utf8);
        if (utf8.Length <= 64)
        {
            var entry = new CachedUtf8String { Utf8Bytes = utf8.ToArray(), Value = decoded };
            switch (_utf8CacheNext++ & 3)
            {
                case 0: _utf8Cache0 = entry; break;
                case 1: _utf8Cache1 = entry; break;
                case 2: _utf8Cache2 = entry; break;
                default: _utf8Cache3 = entry; break;
            }
        }
        return decoded;
    }

    private void CheckAndTrackNonNamespaceUtf8Attribute(ReadOnlySpan<byte> utf8Name, bool isAsciiName, int charCount)
    {
        if (_attributes is not null)
        {
            if (_attributes.Count == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
            AddUtf8NameToAttributeSet(utf8Name, isAsciiName, charCount);
            return;
        }
        int smallStringCount = _smallAttributes?.Count ?? 0;
        int smallUtf8Count = _smallUtf8AttributeCount;
        int totalCount = smallStringCount + smallUtf8Count;
        if (totalCount == _maxAttributes)
            ThrowHelper.ThrowAttributeQuotaExceeded();
        if (totalCount == 0)
        {
            int offset = AppendPendingAttrArena(utf8Name);
            _smallUtf8Attributes[0] = new SmallUtf8Attribute(offset, utf8Name.Length, isAsciiName);
            _smallUtf8AttributeCount = 1;
            if (isAsciiName) _smallAttrBloom = Utf8XmlLexical.ComputeAttributeBloomMask(utf8Name);
            return;
        }
        ulong asciiMask = isAsciiName ? Utf8XmlLexical.ComputeAttributeBloomMask(utf8Name) : 0;
        bool checkDuplicates = !isAsciiName || (_smallAttrBloom & asciiMask) == asciiMask;
        if (checkDuplicates)
        {
            if (smallUtf8Count > 0)
            {
                ReadOnlySpan<byte> arena = _pendingAttrArena;
                for (int i = 0; i < smallUtf8Count; i++)
                {
                    SmallUtf8Attribute existing = _smallUtf8Attributes[i];
                    if (existing.Length == utf8Name.Length &&
                        utf8Name.SequenceEqual(arena.Slice(existing.ArenaOffset, existing.Length)))
                        ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
                }
            }
            if (smallStringCount > 0)
                CheckUtf8DuplicateAgainstSmallStrings(utf8Name, isAsciiName, _smallAttributes!);
        }
        if (totalCount < 8)
        {
            int offset = AppendPendingAttrArena(utf8Name);
            _smallUtf8Attributes[_smallUtf8AttributeCount++] = new SmallUtf8Attribute(offset, utf8Name.Length, isAsciiName);
            if (isAsciiName) _smallAttrBloom |= asciiMask;
            return;
        }
        var attrs = SpillNonNamespaceAttributesToHashSet();
        if (!attrs.Add(Utf8.GetString(utf8Name)))
            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddNamespaceAttributeUtf8ToSet(ReadOnlySpan<byte> utf8Name, int charCount)
    {
        char[]? rented = charCount > 256 ? ArrayPool<char>.Shared.Rent(charCount) : null;
        StackBuffer256<char> scratchStorage = default;
        Span<char> scratch = rented is not null ? rented.AsSpan(0, charCount) : scratchStorage.AsSpan(charCount);
        try
        {
            int decodedLen = Utf8.GetChars(utf8Name, scratch);
            ReadOnlySpan<char> chars = scratch[..decodedLen];
            if (_attributes!.GetAlternateLookup<ReadOnlySpan<char>>().Contains(chars))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
            _attributes.Add(new string(chars));
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddUtf8NameToAttributeSet(ReadOnlySpan<byte> utf8Name, bool isAsciiName, int charCount)
    {
        char[]? rented = charCount > 256 ? ArrayPool<char>.Shared.Rent(charCount) : null;
        StackBuffer256<char> scratchStorage = default;
        Span<char> scratch = rented is not null ? rented.AsSpan(0, charCount) : scratchStorage.AsSpan(charCount);
        try
        {
            int decodedLen;
            if (isAsciiName) Ascii.ToUtf16(utf8Name, scratch, out decodedLen);
            else decodedLen = Utf8.GetChars(utf8Name, scratch);
            if (!_attributes!.GetAlternateLookup<ReadOnlySpan<char>>().Add(scratch[..decodedLen]))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckUtf8DuplicateAgainstSmallStrings(ReadOnlySpan<byte> utf8Name, bool isAsciiName, List<string> small)
    {
        for (int i = 0; i < small.Count; i++)
        {
            string existing = small[i];
            if (isAsciiName)
            {
                if (existing.Length == utf8Name.Length && Ascii.Equals(existing, utf8Name))
                    ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
            }
            else if (Utf8XmlPrimitives.Utf8EqualsUtf16(utf8Name, existing))
            {
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(utf8Name));
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckStringDuplicateAgainstSmallUtf8(string name)
    {
        ReadOnlySpan<byte> arena = _pendingAttrArena;
        for (int i = 0; i < _smallUtf8AttributeCount; i++)
        {
            SmallUtf8Attribute existing = _smallUtf8Attributes[i];
            ReadOnlySpan<byte> existingUtf8 = arena.Slice(existing.ArenaOffset, existing.Length);
            if (existing.IsAscii)
            {
                if (name.Length == existingUtf8.Length && Ascii.Equals(name, existingUtf8))
                    ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
            }
            else if (Utf8XmlPrimitives.Utf8EqualsUtf16(existingUtf8, name))
            {
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
            }
        }
    }

    private HashSet<string> SpillNonNamespaceAttributesToHashSet()
    {
        int smallStringCount = _smallAttributes?.Count ?? 0;
        var attrs = _attributes = new HashSet<string>(smallStringCount + _smallUtf8AttributeCount + 4, StringComparer.Ordinal);
        if (smallStringCount > 0)
        {
            var small = _smallAttributes!;
            for (int i = 0; i < small.Count; i++)
                attrs.Add(small[i]);
            small.Clear();
        }
        if (_smallUtf8AttributeCount > 0)
        {
            ReadOnlySpan<byte> arena = _pendingAttrArena;
            for (int i = 0; i < _smallUtf8AttributeCount; i++)
            {
                SmallUtf8Attribute entry = _smallUtf8Attributes[i];
                attrs.Add(Utf8.GetString(arena.Slice(entry.ArenaOffset, entry.Length)));
            }
            _smallUtf8AttributeCount = 0;
            _pendingAttrArenaUsed = 0;
        }
        _smallAttrBloom = 0;
        return attrs;
    }

    private void CheckAndTrackNonNamespaceAttribute(string name, bool isAscii)
    {
        if (_attributes is not null)
        {
            if (_attributes.Count == _maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
            if (!_attributes.Add(name))
                ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
            return;
        }
        int smallStringCount = _smallAttributes?.Count ?? 0;
        int totalCount = smallStringCount + _smallUtf8AttributeCount;
        if (totalCount == _maxAttributes)
            ThrowHelper.ThrowAttributeQuotaExceeded();
        if (totalCount == 0)
        {
            (_smallAttributes ??= [with(8)]).Add(name);
            if (isAscii) _smallAttrBloom = Utf8XmlLexical.ComputeAsciiAttributeBloomMask(name.AsSpan());
            return;
        }
        ulong asciiMask = isAscii ? Utf8XmlLexical.ComputeAsciiAttributeBloomMask(name.AsSpan()) : 0;
        bool checkDuplicates = !isAscii || (_smallAttrBloom & asciiMask) == asciiMask;
        if (checkDuplicates)
        {
            if (smallStringCount > 0)
            {
                var small = _smallAttributes!;
                for (int i = 0; i < small.Count; i++)
                {
                    if (string.Equals(small[i], name, StringComparison.Ordinal))
                        ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
                }
            }
            if (_smallUtf8AttributeCount > 0)
                CheckStringDuplicateAgainstSmallUtf8(name);
        }
        if (totalCount < 8)
        {
            (_smallAttributes ??= [with(8)]).Add(name);
            if (isAscii) _smallAttrBloom |= asciiMask;
            return;
        }
        var attrs = SpillNonNamespaceAttributesToHashSet();
        if (!attrs.Add(name))
            ThrowHelper.ThrowArgumentException("Duplicate attribute name.", nameof(name));
    }

    public void Text(string value) => Text(value, 0, value?.Length ?? 0);

    /// <summary>Writes a selected UTF-16 range as escaped element text.</summary>
    public void Text(string value, int index, int count)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            ArgumentNullException.ThrowIfNull(value);
            if (index < 0 || index > value.Length)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(index));
            if (count < 0 || count > value.Length - index)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
            if (count == 0)
            {
                CloseStart();
                return;
            }
            ReadOnlySpan<char> text = value.AsSpan(index, count);
            WriteValidatedText(text);
        }
        catch { Fault(); throw; }
    }

    internal void Text(ReadOnlySpan<char> text)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            if (text.IsEmpty)
            {
                CloseStart();
                return;
            }
            WriteValidatedText(text);
        }
        catch { Fault(); throw; }
    }

    private void WriteValidatedText(ReadOnlySpan<char> text)
    {
        if (_xml11)
        {
            ValidateXml11Characters(text);
            CloseStart();
            WriteXml11Escaped(text, attribute: false);
            return;
        }
        if (text.Length <= 128)
        {
            bool plainAscii = true;
            for (int i = 0; i < text.Length; i++)
            {
                if (!XmlAsciiWrite.IsPlainTextAscii(text[i]))
                {
                    plainAscii = false;
                    break;
                }
            }
            if (plainAscii)
            {
                long pendingBytes = _startOpen ? (_namespaceScope is not null ? _pendingTagBytes - 1 : 1) : 0;
                if (text.Length > _maxDocumentBytes - _bytesWritten - pendingBytes)
                    ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
                CloseStart();
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(text.Length);
                    Ascii.FromUtf16(text, dest, out _);
                    CommitBuffered(text.Length);
                    _bracketSuffix = text[^1] != ']' ? 0 : text.Length == 1
                        ? Math.Min(2, _bracketSuffix + 1) : text[^2] == ']' ? 2 : 1;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(text.Length);
                    if (dest.Length < text.Length)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    Ascii.FromUtf16(text, dest, out _);
                    _sink.Advance(text.Length);
                    _bytesWritten += text.Length;
                    _bracketSuffix = text[^1] != ']' ? 0 : text.Length == 1
                        ? Math.Min(2, _bracketSuffix + 1) : text[^2] == ']' ? 2 : 1;
                }
                finally { _inSinkCallback = false; }
                return;
            }
            WriteShortNonPlainText(text);
            return;
        }
        if (text.Length <= WriteChunkChars && XmlAsciiWrite.IsPlainTextAscii(text[0]))
        {
            WriteMediumPlainStartText(text);
            return;
        }
        FastWriteValidation.ValidateSpan(text);
        CloseStart();
        WriteEscaped(text, attribute: false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteShortNonPlainText(ReadOnlySpan<char> text)
    {
        StackBuffer1024<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan(text.Length * 6);
        try
        {
            int written = ValidateAndEscapeTextToUtf8(text, buf);
            CloseStart();
            WriteUtf8Direct(buf[..written]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteMediumPlainStartText(ReadOnlySpan<char> text)
    {
        StackBuffer1024<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan(text.Length);
        try
        {
            int narrowed = XmlAsciiWrite.ValidateAndNarrowPlainText(text, buf);
            if (narrowed == text.Length)
            {
                CloseStart();
                WriteUtf8Direct(buf);
                return;
            }
            FastWriteValidation.ValidateSpan(text[narrowed..]);
            CloseStart();
            if (narrowed > 0)
                WriteUtf8Direct(buf[..narrowed]);
            WriteEscaped(text[narrowed..], attribute: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    // Trusted internal entry point for pre-formatted pure ASCII scalar text (digits, booleans, ISO timestamps, GUIDs)
    // containing no XML escapables (<>&\r) or closing brackets (]).
    internal void TextValidatedAscii(ReadOnlySpan<byte> ascii)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            if (ascii.IsEmpty) return;
            if (ascii.Length > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(ascii.Length);
                ascii.CopyTo(destination);
                CommitBuffered(ascii.Length);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(ascii.Length);
                if (destination.Length < ascii.Length)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                ascii.CopyTo(destination);
                _sink.Advance(ascii.Length);
                _bytesWritten += ascii.Length;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes pre-validated, pre-escaped UTF-8 element text without re-validating or re-escaping.</summary>
    public void Text(XmlEncodedText value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            if (!value.IsPreEscapedText)
                ThrowHelper.ThrowArgumentException("A pre-encoded XML text value is required (use XmlEncodedText.EncodeText).", nameof(value));
            byte[] utf8 = value.RawUtf8Bytes;
            long pendingBytes = _startOpen ? (_namespaceScope is not null ? _pendingTagBytes - 1 : 1) : 0;
            if (utf8.Length > _maxDocumentBytes - _bytesWritten - pendingBytes)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            CloseStart();
            if (utf8.Length != 0) WriteUtf8Direct(utf8);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted 32-bit signed integer directly as UTF-8 element text.</summary>
    public void TextValue(int value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 16;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer16<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            Utf8Formatter.TryFormat(value, buf, out int fallbackWritten);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted 64-bit signed integer directly as UTF-8 element text.</summary>
    public void TextValue(long value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 24;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer32<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(MaxBytes);
            Utf8Formatter.TryFormat(value, buf, out int fallbackWritten);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted XML Schema boolean (<see langword="true"/> or <see langword="false"/>) directly as UTF-8 element text.</summary>
    public void TextValue(bool value) => TextValidatedAscii(value ? "true"u8 : "false"u8);

    /// <summary>Writes a formatted double directly as XML Schema UTF-8 element text.</summary>
    public void TextValue(double value)
    {
        if (double.IsNegativeInfinity(value)) { TextValidatedAscii("-INF"u8); return; }
        if (double.IsPositiveInfinity(value)) { TextValidatedAscii("INF"u8); return; }
        if (value == 0 && double.IsNegative(value)) { TextValidatedAscii("-0"u8); return; }
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 64;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                bool formatted;
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    formatted = value.TryFormat(dest, out int written, "R", NumberFormatInfo.InvariantInfo);
                    if (formatted)
                    {
                        CommitBuffered(written);
                        _bracketSuffix = 0;
                        return;
                    }
                    WriteValidatedText(Scalar.Format(value, typeof(double)).AsSpan());
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    formatted = value.TryFormat(dest, out int written, "R", NumberFormatInfo.InvariantInfo);
                    if (formatted)
                    {
                        _sink.Advance(written);
                        _bytesWritten += written;
                        _bracketSuffix = 0;
                        return;
                    }
                }
                finally { _inSinkCallback = false; }
                WriteValidatedText(Scalar.Format(value, typeof(double)).AsSpan());
                return;
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            if (value.TryFormat(buf, out int fallbackWritten, "R", NumberFormatInfo.InvariantInfo))
                WriteAsciiChecked(buf[..fallbackWritten]);
            else
                WriteValidatedText(Scalar.Format(value, typeof(double)).AsSpan());
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted decimal directly as XML Schema UTF-8 element text.</summary>
    public void TextValue(decimal value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 64;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    value.TryFormat(dest, out int written, default, NumberFormatInfo.InvariantInfo);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    value.TryFormat(dest, out int written, default, NumberFormatInfo.InvariantInfo);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            value.TryFormat(buf, out int fallbackWritten, default, NumberFormatInfo.InvariantInfo);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted GUID directly as UTF-8 element text.</summary>
    public void TextValue(Guid value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 36;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    Utf8Formatter.TryFormat(value, dest, out int written);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(MaxBytes);
            Utf8Formatter.TryFormat(value, buf, out int fallbackWritten);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted DateTime directly as ISO 8601 UTF-8 element text.</summary>
    public void TextValue(DateTime value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 64;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    int written = FastUtf8Buffer.FormatDateTime(dest, value);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    int written = FastUtf8Buffer.FormatDateTime(dest, value);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            int fallbackWritten = FastUtf8Buffer.FormatDateTime(buf, value);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a formatted DateTimeOffset directly as ISO 8601 UTF-8 element text.</summary>
    public void TextValue(DateTimeOffset value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Text requires an element.");
            CloseStart();
            const int MaxBytes = 64;
            if (_maxDocumentBytes - _bytesWritten >= MaxBytes)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(MaxBytes);
                    int written = FastUtf8Buffer.FormatDateTimeOffset(dest, value);
                    CommitBuffered(written);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(MaxBytes);
                    if (dest.Length < MaxBytes)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    int written = FastUtf8Buffer.FormatDateTimeOffset(dest, value);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            int fallbackWritten = FastUtf8Buffer.FormatDateTimeOffset(buf, value);
            WriteAsciiChecked(buf[..fallbackWritten]);
        }
        catch { Fault(); throw; }
    }

    private void WriteAsciiChecked(ReadOnlySpan<byte> ascii)
    {
        if (ascii.IsEmpty) return;
        if (ascii.Length > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> destination = AcquireBufferedSpan(ascii.Length);
            ascii.CopyTo(destination);
            CommitBuffered(ascii.Length);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(ascii.Length);
            if (destination.Length < ascii.Length)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            ascii.CopyTo(destination);
            _sink.Advance(ascii.Length);
            _bytesWritten += ascii.Length;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    /// <summary>
    /// Writes a final unqualified UTF-8 attribute onto the currently open start tag and immediately
    /// closes the start tag for child content in a single fused operation.
    /// </summary>
    /// <param name="name">The pre-encoded unqualified attribute name.</param>
    /// <param name="value">The UTF-8 attribute value to validate, escape, and write.</param>
    public void FinishStartAttributeUtf8(XmlEncodedText name, ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            ReadOnlySpan<byte> key = name.EncodedUtf8Bytes;
            if (_xml11 || !_startOpen || _namespaceScope is null || _pendingAttributes is { Count: > 0 } ||
                _maxAttributes == 0 || name.Utf16Length > _maxNameLength || !name.IsValidNcName(_fourthEdition) ||
                key.SequenceEqual("xmlns"u8) || key.Length > 64 || value.Length > 448 ||
                XmlEscapeScan.IndexOf(value, attribute: true) >= 0)
            {
                AttributeUtf8(name.Value, value);
                CloseStart();
                return;
            }
            ValidateUtf8XmlCharacters(value);
            ReservePendingBytes(4L + key.Length + value.Length);
            StackBuffer1024<byte> suffixStorage = default;
            Span<byte> suffix = suffixStorage.AsSpan(5 + key.Length + value.Length);
            try
            {
                suffix[0] = (byte)' ';
                key.CopyTo(suffix[1..]);
                "=\""u8.CopyTo(suffix[(1 + key.Length)..]);
                value.CopyTo(suffix[(3 + key.Length)..]);
                "\">"u8.CopyTo(suffix[^2..]);
                CommitStart(fullEnd: false, shortEnd: false, closeSuffix: suffix);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(suffix);
            }
            _startOpen = false;
            ClearAttributeTracking();
        }
        catch { Fault(); throw; }
    }

    /// <summary>
    /// Writes an empty unprefixed child element carrying a single unqualified UTF-8 attribute
    /// (for example <c>&lt;code value="abc"/&gt;</c>) in a single fused operation.
    /// </summary>
    /// <param name="elementName">The pre-encoded unprefixed element name.</param>
    /// <param name="attributeName">The pre-encoded unqualified attribute name (must not be <c>xmlns</c>).</param>
    /// <param name="value">The UTF-8 attribute value to validate, escape, and write.</param>
    public void WriteAttributeElement(XmlEncodedText elementName, XmlEncodedText attributeName, ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            ReadOnlySpan<byte> attrLocal = attributeName.EncodedUtf8Bytes;
            if (_xml11 || _elements.Count == 0 || _flatChildLayout is not null || _namespaceScope is null ||
                _maxAttributes == 0 || elementName.Utf16Length > _maxNameLength ||
                attributeName.Utf16Length > _maxNameLength ||
                !elementName.IsValidNcName(_fourthEdition) ||
                !attributeName.IsValidNcName(_fourthEdition) ||
                attrLocal.SequenceEqual("xmlns"u8))
            {
                StartElement(elementName);
                AttributeUtf8(attributeName.Value, value);
                EndElement();
                return;
            }
            if (_elements.Count == _maxDepth) ThrowHelper.ThrowElementDepthQuotaExceeded();
            ReadOnlySpan<byte> local = elementName.EncodedUtf8Bytes;
            ReadOnlySpan<byte> close = _spaceBeforeEmptyClose ? "\" />"u8 : "\"/>"u8;
            long escaped = ValidateAndMeasureUtf8Attribute(value);
            long length = 1L + local.Length + 1L + attrLocal.Length + 2L + escaped + close.Length;
            CloseStart();
            if (length > _maxDocumentBytes - _bytesWritten || length > _maxPendingTagBytes)
                ThrowHelper.ThrowXmlProcessingException("Attribute element byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

            if (length > 1024)
            {
                WriteRawAscii("<"u8);
                WriteUtf8Direct(local);
                WriteRawAscii(" "u8);
                WriteUtf8Direct(attrLocal);
                WriteRawAscii("=\""u8);
                WriteEscapedUtf8(value, attribute: true);
                WriteRawAscii(close);
                _bracketSuffix = 0;
                return;
            }
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan((int)length);
                destination[0] = (byte)'<';
                local.CopyTo(destination[1..]);
                destination = destination[(1 + local.Length)..];
                destination[0] = (byte)' ';
                attrLocal.CopyTo(destination[1..]);
                destination = destination[(1 + attrLocal.Length)..];
                destination[0] = (byte)'=';
                destination[1] = (byte)'"';
                destination = destination[2..];
                if (escaped != value.Length)
                {
                    int index;
                    while ((index = XmlEscapeScan.IndexOf(value, attribute: true)) >= 0)
                    {
                        value[..index].CopyTo(destination);
                        ReadOnlySpan<byte> entity = EscapeEntity(value[index]);
                        entity.CopyTo(destination[index..]);
                        destination = destination[(index + entity.Length)..];
                        value = value[(index + 1)..];
                    }
                }
                value.CopyTo(destination);
                close.CopyTo(destination[value.Length..]);
                CommitBuffered((int)length);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan((int)length);
                if (destination.Length < length)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                destination[0] = (byte)'<';
                local.CopyTo(destination[1..]);
                destination = destination[(1 + local.Length)..];
                destination[0] = (byte)' ';
                attrLocal.CopyTo(destination[1..]);
                destination = destination[(1 + attrLocal.Length)..];
                destination[0] = (byte)'=';
                destination[1] = (byte)'"';
                destination = destination[2..];
                if (escaped != value.Length)
                {
                    int index;
                    while ((index = XmlEscapeScan.IndexOf(value, attribute: true)) >= 0)
                    {
                        value[..index].CopyTo(destination);
                        ReadOnlySpan<byte> entity = EscapeEntity(value[index]);
                        entity.CopyTo(destination[index..]);
                        destination = destination[(index + entity.Length)..];
                        value = value[(index + 1)..];
                    }
                }
                value.CopyTo(destination);
                close.CopyTo(destination[value.Length..]);
                _sink.Advance((int)length);
                _bytesWritten += length;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
        }
        catch { Fault(); throw; }
    }

    /// <summary>
    /// Writes an unprefixed scalar element with the pre-encoded start and end tags from <paramref name="element"/>
    /// and escaped UTF-8 text content <paramref name="value"/> in a single fused operation.
    /// </summary>
    /// <param name="element">The pre-encoded unprefixed element tag.</param>
    /// <param name="value">The UTF-8 text content to validate, escape, and write inside the element.</param>
    public void WriteScalarElement(XmlScalarElement element, ReadOnlySpan<byte> value)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureActive();
        try
        {
            ReadOnlySpan<byte> start = element.StartTagUtf8;
            ReadOnlySpan<byte> end = element.EndTagUtf8;
            if (_xml11 || _elements.Count == 0 || _flatChildLayout is not null || _fourthEdition ||
                element.Name.Utf16Length > _maxNameLength || start.Length + 1 > _maxPendingTagBytes)
            {
                StartElement(element.Name);
                TextUtf8(value);
                EndElement();
                return;
            }
            if (_elements.Count == _maxDepth) ThrowHelper.ThrowElementDepthQuotaExceeded();
            int special = XmlEscapeScan.IndexOfNonPlainAttributeAscii(value);
            if (special >= 0) ValidateUtf8XmlCharacters(value[special..]);
            CloseStart();
            long length = (long)start.Length + value.Length + end.Length;
            if (length > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            int escape = special < 0 ? -1 : XmlEscapeScan.IndexOf(value, attribute: false);
            if (length > 1024 || (escape >= 0 && XmlEscapeScan.IndexOf(value[(escape + 1)..], attribute: false) >= 0))
            {
                WriteUtf8Direct(start);
                WriteEscapedUtf8(value, attribute: false);
                WriteUtf8Direct(end);
                return;
            }

            // One escape still fits in a single sink reservation. Check the final
            // encoded length before acquiring any destination memory.
            ReadOnlySpan<byte> entity = default;
            if (escape >= 0)
            {
                entity = EscapeEntity(value[escape]);
                length += entity.Length - 1;
                if (length > _maxDocumentBytes - _bytesWritten)
                    ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            }

            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan((int)length);
                start.CopyTo(destination);
                Span<byte> text = destination[start.Length..];
                if (escape < 0) value.CopyTo(text);
                else
                {
                    value[..escape].CopyTo(text);
                    entity.CopyTo(text[escape..]);
                    value[(escape + 1)..].CopyTo(text[(escape + entity.Length)..]);
                }
                end.CopyTo(destination[((int)length - end.Length)..]);
                CommitBuffered((int)length);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan((int)length);
                if (destination.Length < length)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                start.CopyTo(destination);
                Span<byte> text = destination[start.Length..];
                if (escape < 0) value.CopyTo(text);
                else
                {
                    value[..escape].CopyTo(text);
                    entity.CopyTo(text[escape..]);
                    value[(escape + 1)..].CopyTo(text[(escape + entity.Length)..]);
                }
                end.CopyTo(destination[((int)length - end.Length)..]);
                _sink.Advance((int)length);
                _bytesWritten += length;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
        }
        catch { Fault(); throw; }
    }

    private bool CanFastWriteScalarElement(XmlScalarElement element, int maxValueBytes, out ReadOnlySpan<byte> start, out ReadOnlySpan<byte> end)
    {
        start = element.StartTagUtf8;
        end = element.EndTagUtf8;
        return !_xml11 && _elements.Count != 0 && _flatChildLayout is null && !_fourthEdition &&
               element.Name.Utf16Length <= _maxNameLength &&
               start.Length + 1 <= _maxPendingTagBytes &&
               start.Length <= 1024 - maxValueBytes - end.Length;
    }

    private void WriteScalarElementPreformatted(ReadOnlySpan<byte> start, ReadOnlySpan<byte> ascii, ReadOnlySpan<byte> end)
    {
        if (_elements.Count == _maxDepth) ThrowHelper.ThrowElementDepthQuotaExceeded();
        CloseStart();
        long length = (long)start.Length + ascii.Length + end.Length;
        if (length > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> dest = AcquireBufferedSpan((int)length);
            start.CopyTo(dest);
            ascii.CopyTo(dest[start.Length..]);
            end.CopyTo(dest[(start.Length + ascii.Length)..]);
            CommitBuffered((int)length);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> dest = _sink.GetSpan((int)length);
            if (dest.Length < length)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            start.CopyTo(dest);
            ascii.CopyTo(dest[start.Length..]);
            end.CopyTo(dest[(start.Length + ascii.Length)..]);
            _sink.Advance((int)length);
            _bytesWritten += length;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    private delegate int ScalarFormatter<in T>(T value, Span<byte> destination);

    private void WriteScalarElementFormatted<T>(XmlScalarElement element, T value, int maxValueBytes, ScalarFormatter<T> format)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureActive();
        try
        {
            StackBuffer64<byte> bufStorage = default;
            if (!CanFastWriteScalarElement(element, maxValueBytes, out ReadOnlySpan<byte> start, out ReadOnlySpan<byte> end))
            {
                StartElement(element.Name);
                Span<byte> fallbackBuf = bufStorage.AsSpan(maxValueBytes);
                int n = format(value, fallbackBuf);
                TextValidatedAscii(fallbackBuf[..n]);
                EndElement();
                return;
            }
            if (_elements.Count == _maxDepth) ThrowHelper.ThrowElementDepthQuotaExceeded();
            CloseStart();
            int reserve = start.Length + maxValueBytes + end.Length;
            if (_maxDocumentBytes - _bytesWritten >= reserve)
            {
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(reserve);
                    start.CopyTo(dest);
                    int written = format(value, dest.Slice(start.Length, maxValueBytes));
                    end.CopyTo(dest[(start.Length + written)..]);
                    CommitBuffered(start.Length + written + end.Length);
                    _bracketSuffix = 0;
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(reserve);
                    if (dest.Length < reserve)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    start.CopyTo(dest);
                    int written = format(value, dest.Slice(start.Length, maxValueBytes));
                    end.CopyTo(dest[(start.Length + written)..]);
                    int total = start.Length + written + end.Length;
                    _sink.Advance(total);
                    _bytesWritten += total;
                    _bracketSuffix = 0;
                    return;
                }
                finally { _inSinkCallback = false; }
            }
            Span<byte> buf = bufStorage.AsSpan(maxValueBytes);
            int exactWritten = format(value, buf);
            WriteScalarElementPreformatted(start, buf[..exactWritten], end);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an unprefixed <see cref="int"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, int value) =>
        WriteScalarElementFormatted(element, value, 16, static (v, dst) =>
        {
            Utf8Formatter.TryFormat(v, dst, out int w);
            return w;
        });

    /// <summary>Writes an unprefixed <see cref="long"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, long value) =>
        WriteScalarElementFormatted(element, value, 24, static (v, dst) =>
        {
            Utf8Formatter.TryFormat(v, dst, out int w);
            return w;
        });

    /// <summary>Writes an unprefixed XML Schema <see cref="bool"/> scalar element (<see langword="true"/> or <see langword="false"/>) in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureActive();
        try
        {
            ReadOnlySpan<byte> ascii = value ? "true"u8 : "false"u8;
            if (!CanFastWriteScalarElement(element, ascii.Length, out ReadOnlySpan<byte> start, out ReadOnlySpan<byte> end))
            {
                StartElement(element.Name);
                TextValidatedAscii(ascii);
                EndElement();
                return;
            }
            WriteScalarElementPreformatted(start, ascii, end);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an unprefixed <see cref="decimal"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, decimal value) =>
        WriteScalarElementFormatted(element, value, 64, static (v, dst) =>
        {
            v.TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo);
            return w;
        });

    /// <summary>Writes an unprefixed XML Schema <see cref="double"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, double value)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (double.IsNegativeInfinity(value) || double.IsPositiveInfinity(value) || (value == 0 && double.IsNegative(value)))
        {
            EnsureActive();
            try
            {
                ReadOnlySpan<byte> ascii = double.IsNegativeInfinity(value) ? "-INF"u8
                    : double.IsPositiveInfinity(value) ? "INF"u8 : "-0"u8;
                if (!CanFastWriteScalarElement(element, ascii.Length, out ReadOnlySpan<byte> start, out ReadOnlySpan<byte> end))
                {
                    StartElement(element.Name);
                    TextValidatedAscii(ascii);
                    EndElement();
                    return;
                }
                WriteScalarElementPreformatted(start, ascii, end);
            }
            catch { Fault(); throw; }
            return;
        }
        EnsureActive();
        try
        {
            const int MaxBytes = 64;
            if (!CanFastWriteScalarElement(element, MaxBytes, out ReadOnlySpan<byte> start, out ReadOnlySpan<byte> end))
            {
                StartElement(element.Name);
                TextValue(value);
                EndElement();
                return;
            }
            if (_elements.Count == _maxDepth) ThrowHelper.ThrowElementDepthQuotaExceeded();
            CloseStart();
            int reserve = start.Length + MaxBytes + end.Length;
            if (_maxDocumentBytes - _bytesWritten >= reserve)
            {
                bool formatted;
                if (_bufferedOutput)
                {
                    Span<byte> dest = AcquireBufferedSpan(reserve);
                    formatted = value.TryFormat(dest.Slice(start.Length, MaxBytes), out int written, "R", NumberFormatInfo.InvariantInfo);
                    if (formatted)
                    {
                        start.CopyTo(dest);
                        end.CopyTo(dest[(start.Length + written)..]);
                        CommitBuffered(start.Length + written + end.Length);
                        _bracketSuffix = 0;
                        return;
                    }
                    string fallbackText = Scalar.Format(value, typeof(double));
                    StartElement(element.Name);
                    Text(fallbackText);
                    EndElement();
                    return;
                }
                _inSinkCallback = true;
                try
                {
                    Span<byte> dest = _sink.GetSpan(reserve);
                    if (dest.Length < reserve)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    formatted = value.TryFormat(dest.Slice(start.Length, MaxBytes), out int written, "R", NumberFormatInfo.InvariantInfo);
                    if (formatted)
                    {
                        start.CopyTo(dest);
                        end.CopyTo(dest[(start.Length + written)..]);
                        int total = start.Length + written + end.Length;
                        _sink.Advance(total);
                        _bytesWritten += total;
                        _bracketSuffix = 0;
                        return;
                    }
                }
                finally { _inSinkCallback = false; }
                string text = Scalar.Format(value, typeof(double));
                StartElement(element.Name);
                Text(text);
                EndElement();
                return;
            }
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            if (value.TryFormat(buf, out int exactWritten, "R", NumberFormatInfo.InvariantInfo))
                WriteScalarElementPreformatted(start, buf[..exactWritten], end);
            else
            {
                string text = Scalar.Format(value, typeof(double));
                StartElement(element.Name);
                Text(text);
                EndElement();
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an unprefixed <see cref="Guid"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, Guid value) =>
        WriteScalarElementFormatted(element, value, 36, static (v, dst) =>
        {
            Utf8Formatter.TryFormat(v, dst, out int w);
            return w;
        });

    /// <summary>Writes an unprefixed ISO 8601 <see cref="DateTime"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, DateTime value) =>
        WriteScalarElementFormatted(element, value, 64, static (v, dst) => FastUtf8Buffer.FormatDateTime(dst, v));

    /// <summary>Writes an unprefixed ISO 8601 <see cref="DateTimeOffset"/> scalar element in a single fused operation.</summary>
    public void WriteScalarElement(XmlScalarElement element, DateTimeOffset value) =>
        WriteScalarElementFormatted(element, value, 64, static (v, dst) => FastUtf8Buffer.FormatDateTimeOffset(dst, v));

    /// <summary>Writes strict UTF-8 as escaped XML element text, without requiring lexical mode.</summary>
    /// <remarks>
    /// Input must remain stable throughout the call, including sink callbacks, and disjoint from
    /// sink destination memory. No input is retained. Invalid UTF-8 or XML characters reject
    /// before closing a pending start tag. Empty input seals that tag, like Text("").
    /// </remarks>
    public void TextUtf8(ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("TextUtf8 requires an element.");
            long pendingBytes = _startOpen ? (_namespaceScope is not null ? _pendingTagBytes - 1 : 1) : 0;
            if (value.Length > _maxDocumentBytes - _bytesWritten - pendingBytes)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (!_xml11 && XmlEscapeScan.IndexOfNonPlainTextAscii(value) < 0)
            {
                CloseStart();
                WriteUnescapedUtf8Chunked(value);
                return;
            }
            if (_xml11) ValidateXml11Utf8Characters(value);
            else ValidateUtf8XmlCharacters(value);
            CloseStart();
            WriteEscapedUtf8(value, attribute: false);
        }
        catch { Fault(); throw; }
    }

    internal static void ValidateUtf8XmlCharacters(ReadOnlySpan<byte> value)
    {
        // Prove valid runs in bulk. Keep the scalar decoder for the first error
        // so XML character and malformed UTF-8 diagnostics stay in source order.
        if (value.Length >= 64 && Utf8XmlPrimitives.IsValidXmlUtf8(value)) return;
        while (!value.IsEmpty)
        {
            int idx = value.IndexOfAnyExcept(s_validXmlAscii);
            if (idx < 0) return;
            value = value[idx..];
            if (value[0] < 0x80)
                ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
            while (!value.IsEmpty && value[0] >= 0x80)
            {
                if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                    ThrowHelper.ThrowArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
                if (scalar.Value is 0xFFFE or 0xFFFF)
                    ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                value = value[consumed..];
            }
        }
    }

    private static long ValidateAndMeasureUtf8Attribute(ReadOnlySpan<byte> value)
    {
        long escapedBytes = 0;
        while (!value.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOfNonPlainAttributeAscii(value);
            if (idx < 0) return escapedBytes + value.Length;
            // Plain ASCII on either side costs one byte per character. Restrict
            // validation and escape counting to the part that can change size.
            // On failure, use the original span to report the first error.
            if (escapedBytes == 0 && value.Length - idx >= 64)
            {
                ReadOnlySpan<byte> middle = value[idx..];
                // The reverse search costs more than it saves on short inputs.
                if (middle.Length >= 1024)
                    middle = XmlEscapeScan.TrimPlainAttributeSuffix(middle);
                if (Utf8XmlPrimitives.IsValidXmlUtf8(middle))
                    return value.Length + XmlEscapeScan.AttributeExpansion(middle);
            }
            escapedBytes += idx;
            value = value[idx..];
            byte b = value[0];
            if (b < 0x80)
            {
                escapedBytes += b switch
                {
                    (byte)'&' => 5,
                    (byte)'<' or (byte)'>' => 4,
                    (byte)'"' => 6,
                    (byte)'\r' or (byte)'\n' or (byte)'\t' => 5,
                    _ => throw new ArgumentException("An invalid XML character was supplied.", nameof(value))
                };
                value = value[1..];
            }
            else
            {
                while (!value.IsEmpty && value[0] >= 0x80)
                {
                    if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                        ThrowHelper.ThrowArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
                    if (scalar.Value is 0xFFFE or 0xFFFF)
                        ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                    escapedBytes += consumed;
                    value = value[consumed..];
                }
            }
        }
        return escapedBytes;
    }

    private static ReadOnlySpan<byte> EscapeEntity(byte value) => value switch
    {
        (byte)'&' => "&amp;"u8,
        (byte)'<' => "&lt;"u8,
        (byte)'>' => "&gt;"u8,
        (byte)'\r' => "&#xD;"u8,
        (byte)'"' => "&quot;"u8,
        (byte)'\n' => "&#xA;"u8,
        _ => "&#x9;"u8
    };

    /// <summary>
    /// Writes a single leading-space-prefixed XML attribute fragment (<c> name="escapedValue"</c>) directly
    /// into <paramref name="destination"/> without wrapping in a dummy element, enforcing XML 1.0 QName and
    /// character validation and exact attribute value escaping.
    /// </summary>
    public static void WriteAttributeFragment(
        IBufferWriter<byte> destination,
        ReadOnlySpan<byte> nameUtf8,
        ReadOnlySpan<byte> valueUtf8)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!IsValidUtf8QName(nameUtf8))
            ThrowHelper.ThrowArgumentException("An XML 1.0 Fifth Edition QName is required.", nameof(nameUtf8));

        WriteValidatedAttributeFragment(destination, nameUtf8, valueUtf8);
    }

    /// <summary>
    /// Writes a single leading-space-prefixed XML attribute fragment (<c> localName="escapedValue"</c> or
    /// <c> prefix:localName="escapedValue"</c>) directly into <paramref name="destination"/> without allocating
    /// concatenated strings or wrapping in a dummy element.
    /// </summary>
    public static void WriteAttributeFragment(
        IBufferWriter<byte> destination,
        ReadOnlySpan<char> prefix,
        ReadOnlySpan<char> localName,
        ReadOnlySpan<char> value)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!XmlName.IsValidNCName(localName))
            ThrowHelper.ThrowArgumentException("An XML 1.0 Fifth Edition NCName is required.", nameof(localName));
        if (!prefix.IsEmpty && !XmlName.IsValidNCName(prefix))
            ThrowHelper.ThrowArgumentException("An XML 1.0 Fifth Edition NCName prefix is required.", nameof(prefix));

        StackBuffer128<byte> nameStorage = default;
        Span<byte> nameStack = nameStorage.AsSpan();
        StackBuffer256<byte> valStorage = default;
        Span<byte> valStack = valStorage.AsSpan();
        byte[]? rentedName = null;
        byte[]? rentedVal = null;
        try
        {
            scoped ReadOnlySpan<byte> nameUtf8;
            if (prefix.IsEmpty)
            {
                nameUtf8 = EncodeStrictUtf8(localName, nameStack, ref rentedName, nameof(localName));
            }
            else
            {
                int pfxBytes = GetStrictUtf8ByteCount(prefix, nameof(prefix));
                int locBytes = GetStrictUtf8ByteCount(localName, nameof(localName));
                int totalNameBytes = checked(pfxBytes + 1 + locBytes);
                Span<byte> nameBuf = totalNameBytes <= nameStack.Length
                    ? nameStack[..totalNameBytes]
                    : (rentedName = ArrayPool<byte>.Shared.Rent(totalNameBytes)).AsSpan(0, totalNameBytes);
                Utf8.GetBytes(prefix, nameBuf[..pfxBytes]);
                nameBuf[pfxBytes] = (byte)':';
                Utf8.GetBytes(localName, nameBuf[(pfxBytes + 1)..]);
                nameUtf8 = nameBuf;
            }

            ReadOnlySpan<byte> valueUtf8 = EncodeStrictUtf8(value, valStack, ref rentedVal, nameof(value));
            WriteValidatedAttributeFragment(destination, nameUtf8, valueUtf8);
        }
        finally
        {
            if (rentedName is not null)
                ZeroingArrayPool.Return(rentedName);
            else
                CryptographicOperations.ZeroMemory(nameStack);
            if (rentedVal is not null)
                ZeroingArrayPool.Return(rentedVal);
            else
                CryptographicOperations.ZeroMemory(valStack);
        }
    }

    internal static void WriteValidatedAttributeFragment(
        IBufferWriter<byte> destination,
        ReadOnlySpan<byte> nameUtf8,
        ReadOnlySpan<byte> valueUtf8)
    {
        long escapedBytes = ValidateAndMeasureUtf8Attribute(valueUtf8);
        long totalBytes = checked(4L + nameUtf8.Length + escapedBytes);

        if (totalBytes <= 1024)
        {
            int len = (int)totalBytes;
            Span<byte> dst = GetValidatedSpan(destination, len);
            dst[0] = (byte)' ';
            nameUtf8.CopyTo(dst[1..]);
            int pos = 1 + nameUtf8.Length;
            dst[pos++] = (byte)'=';
            dst[pos++] = (byte)'"';
            if (escapedBytes == valueUtf8.Length)
            {
                valueUtf8.CopyTo(dst[pos..]);
                pos += valueUtf8.Length;
            }
            else
            {
                pos = WriteEscapedAttributeToSpan(valueUtf8, dst, pos);
            }
            dst[pos++] = (byte)'"';
            destination.Advance(pos);
            return;
        }

        // Streaming path for large attribute values.
        int prefixLen = checked(3 + nameUtf8.Length);
        Span<byte> hdr = GetValidatedSpan(destination, prefixLen);
        hdr[0] = (byte)' ';
        nameUtf8.CopyTo(hdr[1..]);
        hdr[1 + nameUtf8.Length] = (byte)'=';
        hdr[2 + nameUtf8.Length] = (byte)'"';
        destination.Advance(prefixLen);

        ReadOnlySpan<byte> rem = valueUtf8;
        while (!rem.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOf(rem, attribute: true);
            int plainLen = idx < 0 ? rem.Length : idx;
            while (plainLen > 0)
            {
                int requested = Math.Min(plainLen, 4096);
                Span<byte> chunk = GetValidatedSpan(destination, requested);
                int copy = Math.Min(plainLen, chunk.Length);
                if (copy < plainLen)
                {
                    while (copy > 0 && (rem[copy] & 0xC0) == 0x80)
                        copy--;
                }
                rem[..copy].CopyTo(chunk);
                destination.Advance(copy);
                rem = rem[copy..];
                plainLen -= copy;
            }
            if (idx < 0)
                break;
            ReadOnlySpan<byte> entity = EscapeEntity(rem[0]);
            Span<byte> entDst = GetValidatedSpan(destination, entity.Length);
            entity.CopyTo(entDst);
            destination.Advance(entity.Length);
            rem = rem[1..];
        }

        Span<byte> closeQuote = GetValidatedSpan(destination, 1);
        closeQuote[0] = (byte)'"';
        destination.Advance(1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Span<byte> GetValidatedSpan(IBufferWriter<byte> destination, int requested)
    {
        Span<byte> span = destination.GetSpan(requested);
        if (span.Length < requested)
            ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
        return span;
    }

    private static int WriteEscapedAttributeToSpan(ReadOnlySpan<byte> value, Span<byte> dst, int pos)
    {
        while (!value.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOf(value, attribute: true);
            if (idx < 0)
            {
                value.CopyTo(dst[pos..]);
                return pos + value.Length;
            }
            if (idx > 0)
            {
                value[..idx].CopyTo(dst[pos..]);
                pos += idx;
            }
            ReadOnlySpan<byte> entity = EscapeEntity(value[idx]);
            entity.CopyTo(dst[pos..]);
            pos += entity.Length;
            value = value[(idx + 1)..];
        }
        return pos;
    }

    private static bool IsValidUtf8QName(ReadOnlySpan<byte> nameUtf8)
    {
        if (nameUtf8.IsEmpty)
            return false;
        int colon = nameUtf8.IndexOf((byte)':');
        if (colon < 0)
            return XmlName.IsValidNCName(nameUtf8);
        if (colon == 0 || colon == nameUtf8.Length - 1)
            return false;
        return XmlName.IsValidNCName(nameUtf8[..colon]) && XmlName.IsValidNCName(nameUtf8[(colon + 1)..]);
    }

    internal static int GetStrictUtf8ByteCount(ReadOnlySpan<char> source, string paramName)
    {
        try
        {
            return Utf8.GetByteCount(source);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("Invalid or unpaired UTF-16 surrogate was supplied.", paramName, ex);
        }
    }

    internal static ReadOnlySpan<byte> EncodeStrictUtf8(
        scoped ReadOnlySpan<char> source,
        Span<byte> stackBuffer,
        ref byte[]? rented,
        string paramName)
    {
        if (source.IsEmpty)
            return [];

        int byteCount = GetStrictUtf8ByteCount(source, paramName);
        Span<byte> dest = byteCount <= stackBuffer.Length
            ? stackBuffer[..byteCount]
            : (rented = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);
        int written = Utf8.GetBytes(source, dest);
        return dest[..written];
    }

    private void WriteEscapedUtf8(ReadOnlySpan<byte> value, bool attribute)
    {
        if (value.IsEmpty) return;
        if (_xml11)
        {
            WriteXml11EscapedUtf8(value, attribute);
            return;
        }
        int firstEscape = XmlEscapeScan.IndexOf(value, attribute);
        if (firstEscape < 0)
        {
            WriteUnescapedUtf8Chunked(value);
            return;
        }
        WriteEscapedUtf8Slow(value, attribute, firstEscape);
    }

    private void WriteUnescapedUtf8Chunked(ReadOnlySpan<byte> value)
    {
        if (value.Length <= 1024)
        {
            WriteUtf8Direct(value);
            return;
        }
        while (!value.IsEmpty)
        {
            int copy = Math.Min(value.Length, 1024);
            if (copy < value.Length)
            {
                while (copy > 0 && (value[copy] & 0xC0) == 0x80)
                    copy--;
            }
            WriteUtf8Direct(value[..copy]);
            value = value[copy..];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteEscapedUtf8Slow(ReadOnlySpan<byte> value, bool attribute, int firstEscape)
    {
        StackBuffer1024<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int highWater = 0;
        try
        {
            int buffered = 0;
            int previous = -1;
            while (!value.IsEmpty)
            {
                int plain = firstEscape >= 0 ? firstEscape : XmlEscapeScan.IndexOf(value, attribute);
                firstEscape = -1;
                // Both gaps must be between zero and three bytes. A missing escape
                // (-1) also fails this unsigned check.
                int gaps = previous | plain;
                previous = plain;
                if ((uint)gaps < 4)
                {
                    buffered += FastXmlEscape.WriteNearbyEscapes(value, scratch[buffered..], attribute, out int consumed);
                    if (buffered > highWater) highWater = buffered;
                    if (consumed != 0)
                    {
                        value = value[consumed..];
                        continue;
                    }
                }
                int plainLen = plain < 0 ? value.Length : plain;
                while (plainLen > 0)
                {
                    int space = scratch.Length - buffered;
                    int copy = Math.Min(plainLen, space);
                    if (copy < plainLen)
                    {
                        while (copy > 0 && (value[copy] & 0xC0) == 0x80) copy--;
                        if (copy == 0)
                        {
                            FlushEscapedUtf8Chunk(scratch[..buffered]);
                            buffered = 0;
                            continue;
                        }
                    }
                    value[..copy].CopyTo(scratch[buffered..]);
                    buffered += copy;
                    if (buffered > highWater) highWater = buffered;
                    value = value[copy..];
                    plainLen -= copy;
                    if (buffered == scratch.Length)
                    {
                        FlushEscapedUtf8Chunk(scratch[..buffered]);
                        buffered = 0;
                    }
                }
                if (plain < 0) break;
                ReadOnlySpan<byte> entity = EscapeEntity(value[0]);
                if (buffered > scratch.Length - entity.Length)
                {
                    FlushEscapedUtf8Chunk(scratch[..buffered]);
                    buffered = 0;
                }
                entity.CopyTo(scratch[buffered..]);
                buffered += entity.Length;
                if (buffered > highWater) highWater = buffered;
                value = value[1..];
            }
            if (buffered > 0) FlushEscapedUtf8Chunk(scratch[..buffered]);
        }
        finally
        {
            if (highWater > 0)
                CryptographicOperations.ZeroMemory(scratch[..highWater]);
        }
    }

    private void FlushEscapedUtf8Chunk(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> destination = AcquireBufferedSpan(chunk.Length);
            chunk.CopyTo(destination);
            CommitBuffered(chunk.Length);
            _bracketSuffix = chunk[^1] != (byte)']' ? 0 : chunk.Length == 1
                ? Math.Min(2, _bracketSuffix + 1) : chunk[^2] == (byte)']' ? 2 : 1;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(chunk.Length);
            if (destination.Length < chunk.Length)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            chunk.CopyTo(destination);
            _sink.Advance(chunk.Length);
            _bytesWritten += chunk.Length;
            _bracketSuffix = chunk[^1] != (byte)']' ? 0 : chunk.Length == 1
                ? Math.Min(2, _bracketSuffix + 1) : chunk[^2] == (byte)']' ? 2 : 1;
        }
        finally { _inSinkCallback = false; }
    }

    /// <summary>Writes bytes as uppercase ASCII hexadecimal element text, without requiring lexical mode.</summary>
    /// <remarks>
    /// The caller must keep the input stable throughout the call, including sink callbacks,
    /// and disjoint from all destination memory supplied by the sink. No input or sink memory is retained.
    /// Empty input seals a pending start tag, like Text("").
    /// </remarks>
    public void BinHex(ReadOnlySpan<byte> value) => WriteBinary(value, base64: false);

    /// <summary>Writes one complete standard-alphabet, padded Base64 value as element text.</summary>
    /// <remarks>
    /// No line breaks or carry between calls. Input must remain stable throughout the call,
    /// including sink callbacks, and disjoint from sink destination memory.
    /// Empty input seals a pending start tag, like Text("").
    /// </remarks>
    public void Base64Value(ReadOnlySpan<byte> value) => WriteBinary(value, base64: true);

    private void WriteBinary(ReadOnlySpan<byte> value, bool base64)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                ThrowHelper.ThrowInvalidOperationException(base64 ? "Base64Value requires an element." : "BinHex requires an element.");
            CloseStart();
            StackBuffer1024<byte> scratchStorage = default;
            Span<byte> scratch = scratchStorage.AsSpan();
            try
            {
                while (!value.IsEmpty)
                {
                    // Full Base64 chunks are aligned to triples; only the final chunk needs padding.
                    int length = Math.Min(value.Length, base64 ? 768 : scratch.Length / 2);
                    int bytes = base64 ? 4 * ((length + 2) / 3) : length * 2;
                    if (bytes > _maxDocumentBytes - _bytesWritten)
                        ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
                    // Encode before callbacks: even an aliasing sink cannot alter this chunk's bytes.
                    if (base64)
                    {
                        OperationStatus status = Base64.EncodeToUtf8(value[..length], scratch,
                            out int consumed, out int base64Written, isFinalBlock: true);
                        if (status != OperationStatus.Done || consumed != length || base64Written != bytes)
                            ThrowHelper.ThrowInvalidOperationException("Base64 formatting failed.");
                    }
                    else if (!Convert.TryToHexString(value[..length], scratch, out int written) || written != bytes)
                        ThrowHelper.ThrowInvalidOperationException("Hexadecimal formatting failed.");
                    if (_bufferedOutput)
                    {
                        Span<byte> destination = AcquireBufferedSpan(bytes);
                        scratch[..bytes].CopyTo(destination);
                        CommitBuffered(bytes);
                        _bracketSuffix = 0; // Both binary alphabets end outside the bracket suffix.
                        value = value[length..];
                        continue;
                    }
                    _inSinkCallback = true;
                    try
                    {
                        Span<byte> destination = _sink.GetSpan(bytes);
                        if (destination.Length < bytes)
                            ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                        scratch[..bytes].CopyTo(destination);
                        _sink.Advance(bytes);
                        _bytesWritten += bytes;
                        _bracketSuffix = 0; // Both binary alphabets end outside the bracket suffix.
                    }
                    finally { _inSinkCallback = false; }
                    value = value[length..];
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(scratch);
            }
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes a hexadecimal XML character reference in element content; requires lexical mode.</summary>
    public void CharacterReference(int scalar)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Character references require an element.");
            if (!(_xml11 ? Utf8XmlPrimitives.IsXml11Char(scalar) : IsXmlCharacter(scalar)))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(scalar), _xml11 ? "An XML 1.1 character is required." : "An XML 1.0 character is required.");
            StackBuffer16<byte> referenceStorage = default;
            Span<byte> reference = referenceStorage.AsSpan(10);
            "&#x"u8.CopyTo(reference);
            if (!scalar.TryFormat(reference[3..^1], out int digits, "X", CultureInfo.InvariantCulture))
                ThrowHelper.ThrowInvalidOperationException("Character reference formatting failed.");
            reference[3 + digits] = (byte)';';
            CloseStart();
            WriteUtf8Direct(reference[..(4 + digits)]);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes one of the five XML predefined entity references in element content; requires lexical mode.</summary>
    public void PredefinedEntityReference(string name)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("Entity references require an element.");
            ArgumentNullException.ThrowIfNull(name);
            ReadOnlySpan<byte> reference = name switch
            {
                "lt" => "&lt;"u8,
                "gt" => "&gt;"u8,
                "amp" => "&amp;"u8,
                "apos" => "&apos;"u8,
                "quot" => "&quot;"u8,
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            CloseStart();
            WriteUtf8Direct(reference);
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes literal XML S whitespace outside the root; requires lexical mode.</summary>
    public void DocumentWhitespace(string value)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count != 0)
                ThrowHelper.ThrowInvalidOperationException("Document whitespace requires depth zero.");
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0)
                ThrowHelper.ThrowArgumentException("Nonempty XML whitespace is required.", nameof(value));
            if (XmlCharacterScan.IndexOfNonSpace(value) >= 0)
                ThrowHelper.ThrowArgumentException("Only XML S whitespace is allowed.", nameof(value));
            Write(value);
        }
        catch { Fault(); throw; }
    }

    /// <summary>
    /// Writes nonempty literal XML S in element content for private layout qualification.
    /// Input must remain stable throughout the call, including sink callbacks.
    /// </summary>
    internal void LiteralElementWhitespace(ReadOnlySpan<char> value)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0)
                ThrowHelper.ThrowInvalidOperationException("Literal element whitespace requires an element.");
            if (value.IsEmpty)
                ThrowHelper.ThrowArgumentException("Nonempty XML whitespace is required.", nameof(value));
            if (XmlCharacterScan.IndexOfNonSpace(value) >= 0)
                ThrowHelper.ThrowArgumentException("Only XML S whitespace is allowed.", nameof(value));
            CloseStart();
            Write(value);
        }
        catch { Fault(); throw; }
    }

    /// <summary>
    /// Validates and writes a complete UTF-8 XML element-content fragment directly into the current open element.
    /// </summary>
    /// <remarks>
    /// Closes any pending start tag after validation succeeds. Enforces well-formedness, XML 1.0 edition and XML 1.1 legality,
    /// lexical-mode restrictions (comments, processing instructions, and CDATA require lexical mode), namespace
    /// validity in namespace mode, nesting depth, name length, attribute count, document byte quotas, and cumulative raw validation work.
    /// Empty input seals a pending start tag without writing bytes.
    /// If validation or quota enforcement fails, the writer enters a faulted state without advancing invalid bytes.
    /// </remarks>
    /// <param name="utf8XmlFragment">Complete UTF-8 encoded XML element-content fragment to validate and emit.</param>
    public void WriteRawUtf8(ReadOnlySpan<byte> utf8XmlFragment)
    {
        EnsureActive();
        try { ValidateAndWriteRawUtf8(utf8XmlFragment); }
        catch { Fault(); throw; }
    }

    private void ValidateAndWriteRawUtf8(ReadOnlySpan<byte> utf8XmlFragment)
    {
        if (_elements.Count == 0 && !_fragmentMode)
            ThrowHelper.ThrowInvalidOperationException("WriteRawUtf8 requires an active element.");
        if (utf8XmlFragment.IsEmpty)
        {
            CloseStart();
            return;
        }

        // Check remaining document byte quota before allocating validation scratch or closing the pending start tag.
        long pendingBytes = _startOpen ? (_namespaceScope is not null ? _pendingTagBytes - 1 : 1) : 0;
        if (utf8XmlFragment.Length > _maxDocumentBytes - _bytesWritten - pendingBytes)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

        long depthLimitLong = (long)_maxDepth - _elements.Count;
        if (depthLimitLong < 0)
            ThrowHelper.ThrowElementDepthQuotaExceeded();
        int depthLimit = (int)Math.Min(depthLimitLong, int.MaxValue);

        var validator = _rawValidator ??= new RawXmlFragmentValidator();
        bool hasPending = _pendingAttributes is { Count: > 0 };
        bool tentative = false;
        try
        {
            if (_namespaceScope is not null && _startOpen)
            {
                if (_pendingElementValidated && !hasPending)
                    _namespaceScope.PushValidated(_elements.Peek().Name, null);
                else if (!_pendingHasPrefixedOrDeclAttr && _pendingElementValidQName)
                    _namespaceScope.PushPrevalidated(_elements.Peek().Name, _pendingElementColon, true, default);
                else
                    _namespaceScope.PushPrevalidated(_elements.Peek().Name, _pendingElementColon, _pendingElementValidQName,
                        CollectionsMarshal.AsSpan(_pendingAttributes));
                tentative = true;
            }

            validator.ValidateUtf8(
                utf8XmlFragment,
                _namespaceScope,
                _startOpen ? 0 : _bracketSuffix,
                depthLimit,
                _maxNameLength,
                _maxAttributes,
                _fourthEdition,
                _lexicalMode,
                _maxNamespaceDeclarations,
                _xml11,
                _rawScopeVersion,
                cacheScope: !(tentative && hasPending));
        }
        finally
        {
            if (tentative)
                _namespaceScope!.Pop();
        }

        CloseStart();
        WriteUtf8Direct(utf8XmlFragment);
    }

    // Only the shipping owned adapter calls this; experimental scalar raw stays escaped.
    internal void ElementContentFragment(string value)
    {
        EnsureActive();
        try { ValidateAndWriteRaw(value); }
        catch { Fault(); throw; }
    }

    private void ValidateAndWriteRaw(string value)
    {
        EnsureLexicalMode();
        if (_elements.Count == 0 || _namespaceScope is null)
            ThrowHelper.ThrowInvalidOperationException("Raw XML requires an active namespace-aware element.");
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.Length > RawXmlFragmentValidator.MaxContentLength)
            ThrowHelper.ThrowArgumentException("A bounded nonempty raw XML fragment is required.", nameof(value));
        int pendingCount = _pendingAttributes?.Count ?? 0;
        if (_pendingTagBytes > RawXmlFragmentValidator.MaxContextLength ||
            pendingCount > RawXmlFragmentValidator.MaxBindings)
            ThrowHelper.ThrowXmlProcessingException("Raw XML pending tag quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        long depthLimit = 1L + _maxDepth - _elements.Count;
        if (depthLimit is < 1 or > 1024)
            ThrowHelper.ThrowInvalidOperationException("Raw XML combined depth must be between 1 and 1024.");
        var validator = _rawValidator ??= new RawXmlFragmentValidator();
        validator.Charge(value.Length);
        // Strict UTF-16 and exact remaining wire bytes are checked before committing the tag.
        int bytes = Utf8.GetByteCount(value);
        long pendingBytes = _startOpen ? _pendingTagBytes - 1 : 0; // reserved /> becomes >
        if (bytes > _maxDocumentBytes - _bytesWritten - pendingBytes)
            ThrowHelper.ThrowXmlProcessingException("Raw XML document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        // Charge both tentative and final pending-tag inspections before namespace validation.
        validator.Charge(2L * (_pendingTagBytes + pendingCount));
        validator.InspectScope(_namespaceScope);
        bool tentative = false;
        try
        {
            if (_startOpen)
            {
                if (!_pendingHasPrefixedOrDeclAttr && _pendingElementValidQName)
                    _namespaceScope.PushPrevalidated(_elements.Peek().Name, _pendingElementColon, true, default);
                else
                    _namespaceScope.PushPrevalidated(_elements.Peek().Name, _pendingElementColon, _pendingElementValidQName,
                        CollectionsMarshal.AsSpan(_pendingAttributes));
                tentative = true;
            }
            validator.Validate(value, _namespaceScope, _startOpen ? 0 : _bracketSuffix,
                (int)depthLimit, _maxNameLength, _maxAttributes, _fourthEdition, _xml11);
        }
        finally
        {
            if (tentative) _namespaceScope.Pop();
        }
        CloseStart();
        Write(value);
    }

    public void Comment(string value) => Comment(value, allowCarriageReturn: false);

    internal void Comment(string value, bool allowCarriageReturn)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            if (value.Contains("--", StringComparison.Ordinal) || (value.Length > 0 && value[^1] == '-'))
                ThrowHelper.ThrowArgumentException("Comments cannot contain -- or end in a hyphen.", nameof(value));
            CloseStart();
            Write("<!--");
            Write(value);
            Write("-->");
        }
        catch { Fault(); throw; }
    }

    public void ProcessingInstruction(string target, string value) =>
        ProcessingInstruction(target, value, allowCarriageReturn: false, allowLeadingWhitespace: false);

    internal void ProcessingInstruction(string target, string value, bool allowCarriageReturn, bool allowLeadingWhitespace)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            ValidateName(target, allowQName: false, out _, out _, out _);
            if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
                ThrowHelper.ThrowArgumentException("The PI target xml is reserved.", nameof(target));
            if (value.Contains("?>", StringComparison.Ordinal) ||
                (!allowLeadingWhitespace && value.Length != 0 && value[0] is ' ' or '\t' or '\n' or '\r'))
                ThrowHelper.ThrowArgumentException("PI data cannot contain ?> or start with XML whitespace.", nameof(value));
            CloseStart();
            Write("<?");
            Write(target);
            if (value.Length != 0)
            {
                Write(" ");
                Write(value);
            }
            Write("?>");
        }
        catch { Fault(); throw; }
    }

    public void CData(string value) => WriteCData(value, split: false, allowCarriageReturn: false);

    /// <summary>Writes element content as adjacent CDATA sections, splitting literal terminators; requires lexical mode.</summary>
    public void CDataSections(string value) => WriteCData(value, split: true, allowCarriageReturn: false);

    internal void CData(string value, bool allowCarriageReturn) => WriteCData(value, split: false, allowCarriageReturn);

    internal void CDataSections(string value, bool allowCarriageReturn) => WriteCData(value, split: true, allowCarriageReturn);

    private void WriteCData(string value, bool split, bool allowCarriageReturn)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            if (_elements.Count == 0 && !_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("CDATA requires an element.");
            if (!split && value.Contains("]]>", StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("CDATA cannot contain ]]>.", nameof(value));
            CloseStart();
            Write("<![CDATA[");
            ReadOnlySpan<char> remaining = value.AsSpan();
            int terminator;
            while (split && (terminator = remaining.IndexOf("]]>".AsSpan())) >= 0)
            {
                // Keep the brackets in this section and the greater-than sign in the next.
                Write(remaining[..(terminator + 2)]);
                Write("]]>");
                Write("<![CDATA[");
                remaining = remaining[(terminator + 2)..];
            }
            Write(remaining);
            Write("]]>");
        }
        catch { Fault(); throw; }
    }

    /// <summary>Writes an initial physical UTF-8 BOM; requires lexical mode and no prior grammar operation or output.</summary>
    public void Utf8Preamble()
    {
        EnsureActive(declaration: true);
        try
        {
            EnsureLexicalMode();
            if (_operationStarted || _bytesWritten != 0)
                ThrowHelper.ThrowInvalidOperationException("The UTF-8 preamble must precede all grammar operations and output.");
            Write("\uFEFF");
        }
        catch { Fault(); throw; }
    }

    public void XmlDeclaration(bool includeEncoding, bool? standalone) =>
        WriteDeclaration(_xml11 ? "1.1" : "1.0", includeEncoding, standalone);

    /// <summary>
    /// Writes an XML 1.0 declaration: Fourth Edition requires exactly 1.0; Fifth permits 1.[0-9]+.
    /// Requires lexical mode and the first grammar operation (after any preamble); does not enable XML 1.1.
    /// </summary>
    public void Xml10Declaration(string version, bool includeEncoding, bool? standalone) =>
        WriteDeclaration(version, includeEncoding, standalone);

    private void WriteDeclaration(string version, bool includeEncoding, bool? standalone)
    {
        EnsureActive(declaration: true);
        try
        {
            if (_fragmentMode)
                ThrowHelper.ThrowInvalidOperationException("XML declarations are not permitted in fragment mode.");
            EnsureLexicalMode();
            if (_operationStarted)
                ThrowHelper.ThrowInvalidOperationException("The declaration must be the first operation.");
            ArgumentNullException.ThrowIfNull(version);
            if (_xml11)
            {
                if (!string.Equals(version, "1.1", StringComparison.Ordinal))
                    ThrowHelper.ThrowArgumentException("An XML 1.1 VersionNum (1.1) is required.", nameof(version));
            }
            else if (_fourthEdition ? !string.Equals(version, "1.0", StringComparison.Ordinal) :
                version.Length < 3 || version[0] != '1' || version[1] != '.' ||
                version.AsSpan(2).ContainsAnyExceptInRange('0', '9'))
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? "An XML 1.0 Fourth Edition VersionNum (1.0) is required."
                    : "An XML 1.0 Fifth Edition VersionNum (1.[0-9]+) is required.", nameof(version));
            _operationStarted = true;
            // Preserve the legacy declaration's callback chunks and quota boundaries.
            if (string.Equals(version, "1.0", StringComparison.Ordinal)) Write("<?xml version=\"1.0\"");
            else
            {
                Write("<?xml version=\"");
                Write(version);
                Write("\"");
            }
            if (includeEncoding) Write(" encoding=\"UTF-8\"");
            if (standalone.HasValue) Write(standalone.Value ? " standalone=\"yes\"" : " standalone=\"no\"");
            Write("?>");
        }
        catch { Fault(); throw; }
    }

    private void EnsureLexicalMode()
    {
        if (!_lexicalMode)
            ThrowHelper.ThrowInvalidOperationException("Lexical mode is not enabled.");
    }

    private void ValidateLiteral(string value, bool allowCarriageReturn)
    {
        EnsureLexicalMode();
        ArgumentNullException.ThrowIfNull(value);
        if (_xml11)
        {
            ValidateXml11LiteralCharacters(value.AsSpan(), allowCarriageReturn);
            return;
        }
        FastWriteValidation.ValidateSpan(value);
        if (!allowCarriageReturn && value.Contains('\r', StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("Literal lexical data cannot contain CR.", nameof(value));
    }

    internal void WriteValidatedRawContent(ReadOnlySpan<byte> utf8)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                ThrowHelper.ThrowInvalidOperationException("Content requires an element.");
            CloseStart();
            if (utf8.Length > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (!utf8.IsEmpty)
                WriteUtf8Direct(utf8);
        }
        catch { Fault(); throw; }
    }

    public void EndElement() => EndElement(full: false);

    /// <summary>Closes the current element with an explicit end tag, even when empty.</summary>
    public void FullEndElement() => EndElement(full: true);

    private void EndElement(bool full)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                ThrowHelper.ThrowInvalidOperationException("There is no element to close.");
            if (_flatChildLayout is not null && _elements.Count == 1 && !_startOpen)
            {
                // The prepared child layout begins with the actual LF or CRLF option.
                Write(_flatChildLayout.AsSpan(0, _flatChildLayout[0] == '\r' ? 2 : 1));
            }
            if (full) CloseStart(fullEnd: true);
            if (_startOpen)
            {
                ReadOnlySpan<byte> emptyClose = _spaceBeforeEmptyClose ? " />"u8 : "/>"u8;
                if (_namespaceScope is not null)
                    CommitStart(fullEnd: false, shortEnd: true, closeSuffix: emptyClose);
                else
                    WriteRawAscii(emptyClose);
                _startOpen = false;
                ClearAttributeTracking();
            }
            else
            {
                ElementEntry entry = _elements.Peek();
                WriteEndTag(entry);
            }
            ElementEntry popped = _elements.Peek();
            if (_namespaceScope is not null)
            {
                _namespaceScope.Pop();
                _rawScopeVersion++;
            }
            _elements.Pop();
            if (popped.ArenaOffset >= 0) _elementNameArenaUsed = popped.ArenaOffset;
        }
        catch { Fault(); throw; }
    }

    private void WriteEndTag(ElementEntry entry)
    {
        if (entry.Utf8ByteCount <= 1021)
        {
            int total = entry.Utf8ByteCount + 3;
            if (total > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(total);
                destination[0] = (byte)'<';
                destination[1] = (byte)'/';
                int pos = CopyElementNameUtf8(entry, destination, 2);
                destination[pos++] = (byte)'>';
                CommitBuffered(pos);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(total);
                if (destination.Length < total)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                destination[0] = (byte)'<';
                destination[1] = (byte)'/';
                int pos = CopyElementNameUtf8(entry, destination, 2);
                destination[pos++] = (byte)'>';
                _sink.Advance(pos);
                _bytesWritten += pos;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
            return;
        }
        WriteRawAscii("</"u8);
        if (entry.Utf8Name is { } utf8) WriteUtf8Direct(utf8);
        else if (entry.ArenaOffset >= 0) WriteUtf8Direct(_elementNameArena.AsSpan(entry.ArenaOffset, entry.Utf8ByteCount));
        else Write(entry.Name);
        WriteRawAscii(">"u8);
    }

    /// <summary>Checks that the document or fragment is structurally complete; does not close elements implicitly.</summary>
    public void Complete()
    {
        EnsureActive();
        if ((!_rootStarted && !_fragmentMode) || _elements.Count != 0)
        {
            Fault();
            ThrowHelper.ThrowInvalidOperationException("A complete root element is required.");
        }
        if (_chunkPos > _chunkOffset)
        {
            try { FlushActiveChunk(); }
            catch { Fault(); throw; }
        }
        _completed = true;
    }

    private void ClearActiveChunk()
    {
        if (_chunkPos > _chunkOffset)
        {
            if (_chunkArray is not null)
                CryptographicOperations.ZeroMemory(_chunkArray.AsSpan(_chunkOffset, _chunkPos - _chunkOffset));
            else if (!_activeChunk.IsEmpty)
                CryptographicOperations.ZeroMemory(_activeChunk.Span[_chunkOffset.._chunkPos]);
        }
        _activeChunk = default;
        _chunkArray = null;
        _chunkOffset = 0;
        _chunkPos = 0;
        _chunkEnd = 0;
    }

    private void FlushActiveChunk()
    {
        int pending = _chunkPos - _chunkOffset;
        // Reset chunk fields WITHOUT zeroing so committed bytes published by _sink.Advance remain intact.
        _activeChunk = default;
        _chunkArray = null;
        _chunkOffset = 0;
        _chunkPos = 0;
        _chunkEnd = 0;
        if (pending <= 0) return;
        _inSinkCallback = true;
        try { _sink.Advance(pending); }
        finally { _inSinkCallback = false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Span<byte> RefillBufferedChunk(int required)
    {
        FlushActiveChunk();
        _inSinkCallback = true;
        try
        {
            Memory<byte> mem = _sink.GetMemory(required);
            if (mem.Length < required)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            _activeChunk = mem;
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)mem, out ArraySegment<byte> seg))
            {
                _chunkArray = seg.Array;
                _chunkOffset = seg.Offset;
                _chunkPos = seg.Offset;
                _chunkEnd = seg.Offset + seg.Count;
                return seg.AsSpan();
            }
            _chunkArray = null;
            _chunkOffset = 0;
            _chunkPos = 0;
            _chunkEnd = mem.Length;
            return mem.Span;
        }
        finally { _inSinkCallback = false; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<byte> AcquireBufferedSpan(int required)
    {
        if (_chunkEnd - _chunkPos >= required)
            return _chunkArray is { } arr ? arr.AsSpan(_chunkPos, _chunkEnd - _chunkPos) : _activeChunk.Span[_chunkPos..];
        return RefillBufferedChunk(required);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CommitBuffered(int written)
    {
        _chunkPos += written;
        _bytesWritten += written;
    }

    private void EnsureActive(bool declaration = false)
    {
        if (_inSinkCallback)
            ThrowHelper.ThrowInvalidOperationException("Sink callbacks cannot reenter the writer.");
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted || _completed)
            ThrowHelper.ThrowInvalidOperationException("The writer is faulted or completed.");
        if (!declaration) _operationStarted = true;
    }

    private void CloseStart(bool fullEnd = false)
    {
        if (!_startOpen) return;
        if (_namespaceScope is not null)
        {
            CommitStart(fullEnd, shortEnd: false, closeSuffix: ">"u8);
        }
        else if (_bufferedOutput && _bytesWritten < _maxDocumentBytes && _chunkEnd - _chunkPos >= 1 && _chunkArray is { } arr)
        {
            arr[_chunkPos++] = (byte)'>';
            _bytesWritten++;
            _bracketSuffix = 0;
        }
        else
        {
            WriteRawAscii(">"u8);
        }
        _startOpen = false;
        ClearAttributeTracking();
    }

    private void CommitStart(bool fullEnd, bool shortEnd, ReadOnlySpan<byte> closeSuffix)
    {
        ElementEntry entry = _elements.Peek();
        string name = entry.Name;
        var pending = _pendingAttributes;
        bool hasPending = pending is { Count: > 0 };
        // Push validates the entire tag before the first current-tag sink callback.
        if (_pendingElementValidated && !hasPending)
            _namespaceScope!.PushValidated(name, null);
        else if (!_pendingHasPrefixedOrDeclAttr && _pendingElementValidQName)
            _namespaceScope!.PushPrevalidated(name, _pendingElementColon, true, default);
        else
            _namespaceScope!.PushPrevalidated(name, _pendingElementColon, _pendingElementValidQName,
                CollectionsMarshal.AsSpan(pending));
        if (hasPending)
            _rawScopeVersion++;
        _pendingElementValidated = false;
        // The pending reservation includes />. Replacing it with ></name> adds name bytes + 2.
        if (fullEnd) ReservePendingBytes(2L + _pendingElementNameBytes);
        // Reserve the optional space only when actually choosing an empty short close.
        if (shortEnd && _spaceBeforeEmptyClose) ReservePendingBytes(1);

        long wireTagBytes = 1L + _pendingElementNameBytes + closeSuffix.Length + _pendingWireAttrBytes;

        if (!_xml11 && wireTagBytes <= 1024)
        {
            int exactBytes = (int)wireTagBytes;
            if (exactBytes > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(exactBytes);
                int pos = 0;
                destination[pos++] = (byte)'<';
                pos = CopyElementNameUtf8(entry, destination, pos);
                if (hasPending)
                {
                    if (!_deferAutomaticDeclarations)
                    {
                        var span = CollectionsMarshal.AsSpan(pending);
                        for (int i = 0; i < span.Length; i++)
                            pos = CopyPendingAttributeUtf8(in span[i], destination, pos);
                    }
                    else
                    {
                        if (_explicitAttributeOrder is { Count: > 0 } explicitOrder)
                        {
                            var span = CollectionsMarshal.AsSpan(pending);
                            for (int i = 0; i < explicitOrder.Count; i++)
                                pos = CopyPendingAttributeUtf8(in span[explicitOrder[i]], destination, pos);
                            explicitOrder.Clear();
                        }
                        if (_automaticDeclarations is { Count: > 0 } autoDecls)
                        {
                            var span = CollectionsMarshal.AsSpan(pending);
                            for (int i = span.Length - 1; i >= 0; i--)
                            {
                                if (autoDecls.ContainsKey(span[i].Name))
                                    pos = CopyPendingAttributeUtf8(in span[i], destination, pos);
                            }
                            autoDecls.Clear();
                        }
                    }
                    pending!.Clear();
                    _pendingAttrArenaUsed = 0;
                    _pendingRegularAttributeCount = 0;
                    _pendingNamespaceDeclarationCount = 0;
                }
                closeSuffix.CopyTo(destination[pos..]);
                pos += closeSuffix.Length;
                CommitBuffered(pos);
                _bracketSuffix = 0;
                _pendingTagBytes = 0;
                _pendingWireAttrBytes = 0;
                _pendingHasPrefixedOrDeclAttr = false;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(exactBytes);
                if (destination.Length < exactBytes)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                int pos = 0;
                destination[pos++] = (byte)'<';
                pos = CopyElementNameUtf8(entry, destination, pos);
                if (hasPending)
                {
                    if (!_deferAutomaticDeclarations)
                    {
                        var span = CollectionsMarshal.AsSpan(pending);
                        for (int i = 0; i < span.Length; i++)
                            pos = CopyPendingAttributeUtf8(in span[i], destination, pos);
                    }
                    else
                    {
                        if (_explicitAttributeOrder is { Count: > 0 } explicitOrder)
                        {
                            var span = CollectionsMarshal.AsSpan(pending);
                            for (int i = 0; i < explicitOrder.Count; i++)
                                pos = CopyPendingAttributeUtf8(in span[explicitOrder[i]], destination, pos);
                            explicitOrder.Clear();
                        }
                        if (_automaticDeclarations is { Count: > 0 } autoDecls)
                        {
                            var span = CollectionsMarshal.AsSpan(pending);
                            for (int i = span.Length - 1; i >= 0; i--)
                            {
                                if (autoDecls.ContainsKey(span[i].Name))
                                    pos = CopyPendingAttributeUtf8(in span[i], destination, pos);
                            }
                            autoDecls.Clear();
                        }
                    }
                    pending!.Clear();
                    _pendingAttrArenaUsed = 0;
                    _pendingRegularAttributeCount = 0;
                    _pendingNamespaceDeclarationCount = 0;
                }
                closeSuffix.CopyTo(destination[pos..]);
                pos += closeSuffix.Length;
                _sink.Advance(pos);
                _bytesWritten += pos;
                _bracketSuffix = 0;
                _pendingTagBytes = 0;
                _pendingWireAttrBytes = 0;
                _pendingHasPrefixedOrDeclAttr = false;
            }
            finally { _inSinkCallback = false; }
            return;
        }

        WriteRawAscii("<"u8);
        if (entry.Utf8Name is { } nameUtf8) WriteUtf8Direct(nameUtf8);
        else if (entry.ArenaOffset >= 0) WriteUtf8Direct(_elementNameArena.AsSpan(entry.ArenaOffset, entry.Utf8ByteCount));
        else WriteNameChars(name.AsSpan(), entry.IsAscii);
        if (hasPending)
        {
            if (!_deferAutomaticDeclarations)
            {
                foreach (var attribute in pending!) WritePendingAttribute(in attribute);
            }
            else
            {
                if (_explicitAttributeOrder is { Count: > 0 } explicitOrder)
                {
                    foreach (int index in explicitOrder) WritePendingAttribute(pending![index]);
                    explicitOrder.Clear();
                }
                // Native XmlWellFormedWriter emits pending implicit bindings newest first.
                if (_automaticDeclarations is { Count: > 0 } autoDecls)
                {
                    for (int i = pending!.Count - 1; i >= 0; i--)
                    {
                        var attribute = pending[i];
                        if (autoDecls.ContainsKey(attribute.Name)) WritePendingAttribute(in attribute);
                    }
                    autoDecls.Clear();
                }
            }
            pending!.Clear();
            _pendingAttrArenaUsed = 0;
            _pendingRegularAttributeCount = 0;
            _pendingNamespaceDeclarationCount = 0;
        }
        WriteRawAscii(closeSuffix);
        _pendingTagBytes = 0;
        _pendingWireAttrBytes = 0;
        _pendingHasPrefixedOrDeclAttr = false;
    }

    private int CopyElementNameUtf8(ElementEntry entry, Span<byte> dst, int pos)
    {
        if (entry.Utf8Name is { } utf8)
        {
            utf8.CopyTo(dst[pos..]);
            return pos + utf8.Length;
        }
        if (entry.ArenaOffset >= 0)
        {
            _elementNameArena.AsSpan(entry.ArenaOffset, entry.Utf8ByteCount).CopyTo(dst[pos..]);
            return pos + entry.Utf8ByteCount;
        }
        if (entry.IsAscii)
        {
            string name = entry.Name;
            int len = name.Length;
            if (len <= 16)
            {
                for (int i = 0; i < len; i++) dst[pos + i] = (byte)name[i];
                return pos + len;
            }
            Ascii.FromUtf16(name, dst[pos..], out int written);
            return pos + written;
        }
        System.Text.Unicode.Utf8.FromUtf16(entry.Name, dst[pos..], out _, out int utf8Written, replaceInvalidSequences: false);
        return pos + utf8Written;
    }

    private int CopyPendingAttributeUtf8(in PendingAttribute attr, Span<byte> dst, int pos)
    {
        dst[pos++] = (byte)' ';
        if (attr.ArenaNameOffset >= 0)
        {
            _pendingAttrArena.AsSpan(attr.ArenaNameOffset, attr.NameUtf8Bytes).CopyTo(dst[pos..]);
            pos += attr.NameUtf8Bytes;
        }
        else if (attr.Utf8Name is { } nameUtf8)
        {
            nameUtf8.CopyTo(dst[pos..]);
            pos += nameUtf8.Length;
        }
        else if (attr.IsAsciiName)
        {
            string name = attr.Name;
            int len = name.Length;
            if (len <= 16)
            {
                for (int i = 0; i < len; i++) dst[pos + i] = (byte)name[i];
                pos += len;
            }
            else
            {
                Ascii.FromUtf16(name, dst[pos..], out int nw);
                pos += nw;
            }
        }
        else
        {
            System.Text.Unicode.Utf8.FromUtf16(attr.Name, dst[pos..], out _, out int nw, replaceInvalidSequences: false);
            pos += nw;
        }
        dst[pos++] = (byte)'=';
        dst[pos++] = (byte)'"';
        if (attr.PreEscapedUtf8Value is { } valUtf8)
        {
            valUtf8.CopyTo(dst[pos..]);
            pos += valUtf8.Length;
        }
        else if (attr.ArenaValueOffset >= 0)
        {
            ReadOnlySpan<byte> rawVal = _pendingAttrArena.AsSpan(attr.ArenaValueOffset, attr.ArenaValueLength);
            if (!attr.Utf8ValueNeedsEscape)
            {
                rawVal.CopyTo(dst[pos..]);
                pos += rawVal.Length;
            }
            else
            {
                pos = WriteEscapedUtf8AttributeToSpan(rawVal, dst, pos);
            }
        }
        else if (attr.Value.Length > 0)
        {
            pos = WriteEscapedCharsToUtf8Span(attr.Value.AsSpan(), attribute: true, dst, pos);
        }
        dst[pos++] = (byte)'"';
        return pos;
    }

    private static int WriteEscapedUtf8AttributeToSpan(ReadOnlySpan<byte> value, Span<byte> dst, int pos)
    {
        while (!value.IsEmpty)
        {
            int plain = XmlEscapeScan.IndexOf(value, attribute: true);
            if (plain < 0)
            {
                value.CopyTo(dst[pos..]);
                return pos + value.Length;
            }
            if (plain > 0)
            {
                value[..plain].CopyTo(dst[pos..]);
                pos += plain;
            }
            ReadOnlySpan<byte> entity = EscapeEntity(value[plain]);
            entity.CopyTo(dst[pos..]);
            pos += entity.Length;
            value = value[(plain + 1)..];
        }
        return pos;
    }

    private void WritePendingAttribute(in PendingAttribute attr)
    {
        WriteRawAscii(" "u8);
        if (attr.ArenaNameOffset >= 0) WriteUtf8Direct(_pendingAttrArena.AsSpan(attr.ArenaNameOffset, attr.NameUtf8Bytes));
        else if (attr.Utf8Name is { } nameUtf8) WriteUtf8Direct(nameUtf8);
        else WriteNameChars(attr.Name.AsSpan(), attr.IsAsciiName);
        WriteRawAscii("=\""u8);
        if (attr.PreEscapedUtf8Value is { } valUtf8) WriteUtf8Direct(valUtf8);
        else if (attr.ArenaValueOffset >= 0) WriteEscapedUtf8(_pendingAttrArena.AsSpan(attr.ArenaValueOffset, attr.ArenaValueLength), attribute: true);
        else if (attr.Value.Length > 0) WriteEscaped(attr.Value.AsSpan(), attribute: true);
        WriteRawAscii("\""u8);
    }

    private void WriteStartTagUtf8(ReadOnlySpan<byte> utf8Name)
    {
        if (utf8Name.Length <= 1023)
        {
            int total = utf8Name.Length + 1;
            if (total > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(total);
                destination[0] = (byte)'<';
                utf8Name.CopyTo(destination[1..]);
                CommitBuffered(total);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(total);
                if (destination.Length < total)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                destination[0] = (byte)'<';
                utf8Name.CopyTo(destination[1..]);
                _sink.Advance(total);
                _bytesWritten += total;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
            return;
        }
        WriteRawAscii("<"u8);
        WriteUtf8Direct(utf8Name);
    }

    private void WriteUtf8AttributeFused(ReadOnlySpan<byte> utf8Name, ReadOnlySpan<byte> utf8Value, long escapedBytes)
    {
        int exactBytes = (int)(4L + utf8Name.Length + escapedBytes);
        if (exactBytes > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> destination = AcquireBufferedSpan(exactBytes);
            int pos = 0;
            destination[pos++] = (byte)' ';
            utf8Name.CopyTo(destination[pos..]);
            pos += utf8Name.Length;
            destination[pos++] = (byte)'=';
            destination[pos++] = (byte)'"';
            if (escapedBytes == utf8Value.Length)
            {
                utf8Value.CopyTo(destination[pos..]);
                pos += utf8Value.Length;
            }
            else
            {
                pos = WriteEscapedUtf8AttributeToSpan(utf8Value, destination, pos);
            }
            destination[pos++] = (byte)'"';
            CommitBuffered(pos);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(exactBytes);
            if (destination.Length < exactBytes)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            int pos = 0;
            destination[pos++] = (byte)' ';
            utf8Name.CopyTo(destination[pos..]);
            pos += utf8Name.Length;
            destination[pos++] = (byte)'=';
            destination[pos++] = (byte)'"';
            if (escapedBytes == utf8Value.Length)
            {
                utf8Value.CopyTo(destination[pos..]);
                pos += utf8Value.Length;
            }
            else
            {
                pos = WriteEscapedUtf8AttributeToSpan(utf8Value, destination, pos);
            }
            destination[pos++] = (byte)'"';
            _sink.Advance(pos);
            _bytesWritten += pos;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    private void WriteStartTagChars(ReadOnlySpan<char> name, bool isAscii, int nameBytes)
    {
        if (nameBytes <= 1023)
        {
            int total = nameBytes + 1;
            if (total > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(total);
                destination[0] = (byte)'<';
                if (isAscii) Ascii.FromUtf16(name, destination[1..], out _);
                else System.Text.Unicode.Utf8.FromUtf16(name, destination[1..], out _, out _, replaceInvalidSequences: false);
                CommitBuffered(total);
                _bracketSuffix = 0;
                return;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(total);
                if (destination.Length < total)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                destination[0] = (byte)'<';
                if (isAscii) Ascii.FromUtf16(name, destination[1..], out _);
                else System.Text.Unicode.Utf8.FromUtf16(name, destination[1..], out _, out _, replaceInvalidSequences: false);
                _sink.Advance(total);
                _bytesWritten += total;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
            return;
        }
        WriteRawAscii("<"u8);
        Write(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteNameChars(ReadOnlySpan<char> name, bool isAscii)
    {
        if (isAscii && name.Length <= 1024)
        {
            StackBuffer1024<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(name.Length);
            try
            {
                Ascii.FromUtf16(name, buf, out _);
                WriteUtf8Direct(buf);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buf);
            }
            return;
        }
        Write(name);
    }

    private void WriteCharsNameUtf8AttributeFused(ReadOnlySpan<char> name, bool isAsciiName, int nameBytes, ReadOnlySpan<byte> utf8Value, long escapedBytes)
    {
        int exactBytes = (int)(4L + nameBytes + escapedBytes);
        if (exactBytes > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> destination = AcquireBufferedSpan(exactBytes);
            int pos = 0;
            destination[pos++] = (byte)' ';
            if (isAsciiName)
            {
                Ascii.FromUtf16(name, destination[pos..], out int nw);
                pos += nw;
            }
            else
            {
                System.Text.Unicode.Utf8.FromUtf16(name, destination[pos..], out _, out int nw, replaceInvalidSequences: false);
                pos += nw;
            }
            destination[pos++] = (byte)'=';
            destination[pos++] = (byte)'"';
            if (escapedBytes == utf8Value.Length)
            {
                utf8Value.CopyTo(destination[pos..]);
                pos += utf8Value.Length;
            }
            else
            {
                pos = WriteEscapedUtf8AttributeToSpan(utf8Value, destination, pos);
            }
            destination[pos++] = (byte)'"';
            CommitBuffered(pos);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(exactBytes);
            if (destination.Length < exactBytes)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            int pos = 0;
            destination[pos++] = (byte)' ';
            if (isAsciiName)
            {
                Ascii.FromUtf16(name, destination[pos..], out int nw);
                pos += nw;
            }
            else
            {
                System.Text.Unicode.Utf8.FromUtf16(name, destination[pos..], out _, out int nw, replaceInvalidSequences: false);
                pos += nw;
            }
            destination[pos++] = (byte)'=';
            destination[pos++] = (byte)'"';
            if (escapedBytes == utf8Value.Length)
            {
                utf8Value.CopyTo(destination[pos..]);
                pos += utf8Value.Length;
            }
            else
            {
                pos = WriteEscapedUtf8AttributeToSpan(utf8Value, destination, pos);
            }
            destination[pos++] = (byte)'"';
            _sink.Advance(pos);
            _bytesWritten += pos;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsPlainAttributeAscii(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (!XmlAsciiWrite.IsPlainAttributeAscii(value[i]))
                return false;
        }
        return true;
    }

    private void WritePlainAsciiAttributeDirect(ReadOnlySpan<char> name, ReadOnlySpan<char> value)
    {
        long totalLong = 4L + name.Length + value.Length;
        if (totalLong > 1024)
        {
            WriteRawAscii(" "u8);
            WriteNameChars(name, isAscii: true);
            WriteRawAscii("=\""u8);
            Write(value);
            WriteRawAscii("\""u8);
            return;
        }
        int total = (int)totalLong;
        if (total > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> dst = AcquireBufferedSpan(total);
            dst[0] = (byte)' ';
            Ascii.FromUtf16(name, dst[1..], out int nw);
            int pos = 1 + nw;
            dst[pos++] = (byte)'=';
            dst[pos++] = (byte)'"';
            if (!value.IsEmpty)
            {
                Ascii.FromUtf16(value, dst[pos..], out int vw);
                pos += vw;
            }
            dst[pos++] = (byte)'"';
            CommitBuffered(pos);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> dst = _sink.GetSpan(total);
            if (dst.Length < total)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            dst[0] = (byte)' ';
            Ascii.FromUtf16(name, dst[1..], out int nw);
            int pos = 1 + nw;
            dst[pos++] = (byte)'=';
            dst[pos++] = (byte)'"';
            if (!value.IsEmpty)
            {
                Ascii.FromUtf16(value, dst[pos..], out int vw);
                pos += vw;
            }
            dst[pos++] = (byte)'"';
            _sink.Advance(pos);
            _bytesWritten += pos;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    private void WritePlainAsciiAttributeDirectUtf8Name(ReadOnlySpan<byte> nameUtf8, ReadOnlySpan<char> value)
    {
        long totalLong = 4L + nameUtf8.Length + value.Length;
        if (totalLong > 1024)
        {
            WriteRawAscii(" "u8);
            WriteUtf8Direct(nameUtf8);
            WriteRawAscii("=\""u8);
            Write(value);
            WriteRawAscii("\""u8);
            return;
        }
        int total = (int)totalLong;
        if (total > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> dst = AcquireBufferedSpan(total);
            dst[0] = (byte)' ';
            nameUtf8.CopyTo(dst[1..]);
            int pos = 1 + nameUtf8.Length;
            dst[pos++] = (byte)'=';
            dst[pos++] = (byte)'"';
            if (!value.IsEmpty)
            {
                Ascii.FromUtf16(value, dst[pos..], out int vw);
                pos += vw;
            }
            dst[pos++] = (byte)'"';
            CommitBuffered(pos);
            _bracketSuffix = 0;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> dst = _sink.GetSpan(total);
            if (dst.Length < total)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            dst[0] = (byte)' ';
            nameUtf8.CopyTo(dst[1..]);
            int pos = 1 + nameUtf8.Length;
            dst[pos++] = (byte)'=';
            dst[pos++] = (byte)'"';
            if (!value.IsEmpty)
            {
                Ascii.FromUtf16(value, dst[pos..], out int vw);
                pos += vw;
            }
            dst[pos++] = (byte)'"';
            _sink.Advance(pos);
            _bytesWritten += pos;
            _bracketSuffix = 0;
        }
        finally { _inSinkCallback = false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteAttributeDirectSlow(ReadOnlySpan<char> name, bool isAsciiName, ReadOnlySpan<char> value)
    {
        long maxBytes = (isAsciiName ? name.Length : (long)name.Length * 3) + (long)value.Length * 6 + 4;
        if (!_xml11 && maxBytes <= 1024)
        {
            StackBuffer1024<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan((int)maxBytes);
            try
            {
                int pos = 0;
                buf[pos++] = (byte)' ';
                if (isAsciiName)
                {
                    Ascii.FromUtf16(name, buf[pos..], out int nw);
                    pos += nw;
                }
                else
                {
                    System.Text.Unicode.Utf8.FromUtf16(name, buf[pos..], out _, out int nw, replaceInvalidSequences: false);
                    pos += nw;
                }
                buf[pos++] = (byte)'=';
                buf[pos++] = (byte)'"';
                pos = WriteEscapedCharsToUtf8Span(value, attribute: true, buf, pos);
                buf[pos++] = (byte)'"';
                WriteUtf8Direct(buf[..pos]);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buf);
            }
            return;
        }
        WriteRawAscii(" "u8);
        WriteNameChars(name, isAsciiName);
        WriteRawAscii("=\""u8);
        WriteEscaped(value, attribute: true);
        WriteRawAscii("\""u8);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteAttributeDirectUtf8NameSlow(ReadOnlySpan<byte> nameUtf8, ReadOnlySpan<char> value)
    {
        long maxBytes = nameUtf8.Length + (long)value.Length * 6 + 4;
        if (!_xml11 && maxBytes <= 1024)
        {
            StackBuffer1024<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan((int)maxBytes);
            try
            {
                int pos = 0;
                buf[pos++] = (byte)' ';
                nameUtf8.CopyTo(buf[pos..]);
                pos += nameUtf8.Length;
                buf[pos++] = (byte)'=';
                buf[pos++] = (byte)'"';
                pos = WriteEscapedCharsToUtf8Span(value, attribute: true, buf, pos);
                buf[pos++] = (byte)'"';
                WriteUtf8Direct(buf[..pos]);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buf);
            }
            return;
        }
        WriteRawAscii(" "u8);
        WriteUtf8Direct(nameUtf8);
        WriteRawAscii("=\""u8);
        WriteEscaped(value, attribute: true);
        WriteRawAscii("\""u8);
    }

    private void WriteRawAscii(ReadOnlySpan<byte> ascii) => WriteUtf8Direct(ascii);

    private void WriteUtf8Direct(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        if (bytes.Length > _maxDocumentBytes - _bytesWritten)
            ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        if (_bufferedOutput)
        {
            Span<byte> destination = AcquireBufferedSpan(bytes.Length);
            bytes.CopyTo(destination);
            CommitBuffered(bytes.Length);
            _bracketSuffix = bytes[^1] != (byte)']' ? 0 : bytes.Length == 1
                ? Math.Min(2, _bracketSuffix + 1) : bytes[^2] == (byte)']' ? 2 : 1;
            return;
        }
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(bytes.Length);
            if (destination.Length < bytes.Length)
                ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
            bytes.CopyTo(destination);
            _sink.Advance(bytes.Length);
            _bytesWritten += bytes.Length;
            _bracketSuffix = bytes[^1] != (byte)']' ? 0 : bytes.Length == 1
                ? Math.Min(2, _bracketSuffix + 1) : bytes[^2] == (byte)']' ? 2 : 1;
        }
        finally { _inSinkCallback = false; }
    }

    private void ReservePendingBytes(long bytes)
    {
        if (bytes > _maxPendingTagBytes - _pendingTagBytes ||
            bytes > _maxDocumentBytes - _bytesWritten - _pendingTagBytes)
            ThrowHelper.ThrowXmlProcessingException("Pending start tag byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        _pendingTagBytes += bytes;
    }

    private static long ValidateAndMeasureAttributeChars(ReadOnlySpan<char> value)
    {
        // Without a vector shuffle, validate, count and charge for escapes in one pass.
        // GetByteCount returns int, while the quota and the general calculation use long.
        if (XmlEscapeScan.CanVectorizeAttributeExpansion && value.Length >= 32 && value.Length <= int.MaxValue / 3)
        {
            FastWriteValidation.ValidateSpan(value);
            return Utf8.GetByteCount(value) + XmlEscapeScan.AttributeExpansion(value);
        }

        long total = 0;
        ReadOnlySpan<byte> kinds = AsciiCharKind;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 128)
            {
                byte kind = kinds[c];
                if (kind == 1) { total++; continue; }
                if (kind == 0)
                    ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                total += c switch
                {
                    '&' => 5,
                    '<' or '>' => 4,
                    '"' => 6,
                    _ => 5 // \r, \n, \t
                };
            }
            else if (c < 0x800)
            {
                total += 2;
            }
            else if (!char.IsSurrogate(c))
            {
                if (c is '\uFFFE' or '\uFFFF')
                    ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                total += 3;
            }
            else
            {
                if (!char.IsHighSurrogate(c) || i + 1 == value.Length || !char.IsLowSurrogate(value[i + 1]))
                    ThrowHelper.ThrowArgumentException("Unpaired UTF-16 surrogate.", nameof(value));
                i++;
                total += 4;
            }
        }
        return total;
    }

    private void ValidateNameCached(string name, out int colonIndex, out bool validQName, out bool isAscii, out int utf8Bytes, out bool isDeclaration)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (ReferenceEquals(name, _nameCache0.Name))
        {
            colonIndex = _nameCache0.ColonIndex; validQName = _nameCache0.ValidQName; isAscii = _nameCache0.IsAscii; utf8Bytes = _nameCache0.Utf8Bytes; isDeclaration = _nameCache0.IsDeclaration;
            return;
        }
        if (ReferenceEquals(name, _nameCache1.Name))
        {
            colonIndex = _nameCache1.ColonIndex; validQName = _nameCache1.ValidQName; isAscii = _nameCache1.IsAscii; utf8Bytes = _nameCache1.Utf8Bytes; isDeclaration = _nameCache1.IsDeclaration;
            return;
        }
        if (ReferenceEquals(name, _nameCache2.Name))
        {
            colonIndex = _nameCache2.ColonIndex; validQName = _nameCache2.ValidQName; isAscii = _nameCache2.IsAscii; utf8Bytes = _nameCache2.Utf8Bytes; isDeclaration = _nameCache2.IsDeclaration;
            return;
        }
        if (ReferenceEquals(name, _nameCache3.Name))
        {
            colonIndex = _nameCache3.ColonIndex; validQName = _nameCache3.ValidQName; isAscii = _nameCache3.IsAscii; utf8Bytes = _nameCache3.Utf8Bytes; isDeclaration = _nameCache3.IsDeclaration;
            return;
        }
        ValidateName(name, allowQName: true, out colonIndex, out validQName, out isAscii);
        utf8Bytes = isAscii ? name.Length : Utf8.GetByteCount(name);
        isDeclaration = Utf8XmlNamespaceScope.IsDeclaration(name);
        var entry = new CachedName { Name = name, ColonIndex = colonIndex, Utf8Bytes = utf8Bytes, ValidQName = validQName, IsAscii = isAscii, IsDeclaration = isDeclaration };
        switch (_nameCacheNext & 3)
        {
            case 0: _nameCache0 = entry; break;
            case 1: _nameCache1 = entry; break;
            case 2: _nameCache2 = entry; break;
            default: _nameCache3 = entry; break;
        }
        _nameCacheNext++;
    }

    private void ValidateName(string name, bool allowQName, out int colonIndex, out bool validQName, out bool isAscii)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
            ThrowHelper.ThrowArgumentException("Empty name is not allowed.", nameof(name));
        if (name.Length > _maxNameLength)
            ThrowHelper.ThrowXmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
        bool allowColon = allowQName && _namespaceScope is not null;
        colonIndex = -1;
        validQName = true;
        isAscii = true;
        bool needStart = true;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c < 128)
            {
                if (c == ':')
                {
                    if (!allowColon)
                        ThrowHelper.ThrowArgumentException(_fourthEdition
                            ? "An XML 1.0 Fourth Edition NCName is required."
                            : "An XML 1.0 Fifth Edition NCName is required.", nameof(name));
                    if (colonIndex < 0 && !needStart && i + 1 < name.Length)
                    {
                        colonIndex = i;
                        needStart = true;
                    }
                    else
                    {
                        validQName = false;
                        needStart = false;
                    }
                    continue;
                }
                bool ok = i == 0
                    ? XmlNameCharacters.IsAsciiNcNameStartByte((byte)c)
                    : XmlNameCharacters.IsAsciiNcNameCharacterByte((byte)c);
                if (!ok)
                {
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition NCName is required."
                        : "An XML 1.0 Fifth Edition NCName is required.", nameof(name));
                }
                if (needStart && i != 0 && !XmlNameCharacters.IsAsciiNcNameStartByte((byte)c))
                    validQName = false;
                needStart = false;
            }
            else
            {
                isAscii = false;
                ValidateNameNonAscii(name, i, allowColon, ref colonIndex, ref validQName, needStart);
                return;
            }
        }
    }

    private void ValidateNameNonAscii(string name, int startIndex, bool allowColon,
        ref int colonIndex, ref bool validQName, bool needStart)
    {
        for (int i = startIndex; i < name.Length;)
        {
            bool first = i == 0;
            int scalar = ReadScalar(name, ref i);
            if (scalar == ':')
            {
                if (!allowColon)
                    ThrowHelper.ThrowArgumentException(_fourthEdition
                        ? "An XML 1.0 Fourth Edition NCName is required."
                        : "An XML 1.0 Fifth Edition NCName is required.", nameof(name));
                if (colonIndex < 0 && !needStart && i < name.Length)
                {
                    colonIndex = i - 1;
                    needStart = true;
                }
                else
                {
                    validQName = false;
                    needStart = false;
                }
                continue;
            }
            bool ok = first
                ? XmlNameCharacters.IsStart(scalar, _fourthEdition)
                : XmlNameCharacters.IsCharacter(scalar, _fourthEdition);
            if (!ok)
                ThrowHelper.ThrowArgumentException(_fourthEdition
                    ? "An XML 1.0 Fourth Edition NCName is required."
                    : "An XML 1.0 Fifth Edition NCName is required.", nameof(name));
            if (needStart && !first && !XmlNameCharacters.IsStart(scalar, _fourthEdition))
                validQName = false;
            needStart = false;
        }
    }

    internal static void ValidateCharacters(ReadOnlySpan<char> value)
    {
        int idx = MemoryMarshal.Cast<char, ushort>(value).IndexOfAnyExceptInRange((ushort)0x20, (ushort)0xD7FF);
        if (idx < 0) return;
        for (int i = idx; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            if (!IsXmlCharacter(scalar))
                ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
        }
    }

    internal static void ValidateXml11Characters(ReadOnlySpan<char> value)
    {
        int idx = value.IndexOfAnyExceptInRange('\x0001', '\uD7FF');
        if (idx < 0) return;
        for (int i = idx; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            if (!Utf8XmlPrimitives.IsXml11Char(scalar))
                ThrowHelper.ThrowArgumentException("An invalid XML 1.1 character was supplied.", nameof(value));
        }
    }

    internal static void ValidateXml11LiteralCharacters(ReadOnlySpan<char> value, bool allowCarriageReturn = true)
    {
        int idx = value.IndexOfAnyExceptInRange('\x0020', '\x007E');
        if (idx < 0) return;
        for (int i = idx; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            if (!Utf8XmlPrimitives.IsXml11LiteralChar(scalar))
                ThrowHelper.ThrowArgumentException("An invalid literal XML 1.1 character was supplied.", nameof(value));
            if (!allowCarriageReturn && scalar is '\r' or 0x85 or 0x2028)
                ThrowHelper.ThrowArgumentException("Literal lexical data cannot contain CR, NEL, or LS.", nameof(value));
        }
    }

    private static void ValidateXml11Utf8Characters(ReadOnlySpan<byte> value)
    {
        int idx = value.IndexOfAnyExceptInRange((byte)0x01, (byte)0x7F);
        if (idx < 0) return;
        value = value[idx..];
        while (!value.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                ThrowHelper.ThrowArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
            if (!Utf8XmlPrimitives.IsXml11Char(scalar.Value))
                ThrowHelper.ThrowArgumentException("An invalid XML 1.1 character was supplied.", nameof(value));
            value = value[consumed..];
        }
    }

    internal static bool NeedsXml11NumericEscape(int scalar) =>
        Utf8XmlPrimitives.IsXml11RestrictedChar(scalar) || scalar is 0x85 or 0x2028;

    private static int FormatXml11NumericEscape(int scalar, Span<byte> dst)
    {
        "&#x"u8.CopyTo(dst);
        _ = scalar.TryFormat(dst[3..], out int digits, "X", CultureInfo.InvariantCulture);
        dst[3 + digits] = (byte)';';
        return 4 + digits;
    }

    private static long ValidateAndMeasureXml11AttributeChars(ReadOnlySpan<char> value)
    {
        long total = 0;
        for (int i = 0; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            if (!Utf8XmlPrimitives.IsXml11Char(scalar))
                ThrowHelper.ThrowArgumentException("An invalid XML 1.1 character was supplied.", nameof(value));
            total += MeasureXml11ScalarBytes(scalar, attribute: true);
        }
        return total;
    }

    private static long ValidateAndMeasureXml11Utf8Attribute(ReadOnlySpan<byte> value)
    {
        long total = 0;
        while (!value.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                ThrowHelper.ThrowArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
            if (!Utf8XmlPrimitives.IsXml11Char(scalar.Value))
                ThrowHelper.ThrowArgumentException("An invalid XML 1.1 character was supplied.", nameof(value));
            total += MeasureXml11ScalarBytes(scalar.Value, attribute: true);
            value = value[consumed..];
        }
        return total;
    }

    private static int MeasureXml11ScalarBytes(int scalar, bool attribute) => scalar switch
    {
        '&' => 5,
        '<' or '>' => 4,
        '"' when attribute => 6,
        '\r' => 5,
        '\n' or '\t' when attribute => 5,
        _ when NeedsXml11NumericEscape(scalar) => scalar < 0x10 ? 5 : scalar < 0x100 ? 6 : 8,
        < 0x80 => 1,
        < 0x800 => 2,
        < 0x10000 => 3,
        _ => 4
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteXml11Escaped(ReadOnlySpan<char> value, bool attribute)
    {
        StackBuffer1024<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        try
        {
            int buffered = 0;
            for (int i = 0; i < value.Length;)
            {
                if (buffered > buf.Length - 12)
                {
                    WriteUtf8Direct(buf[..buffered]);
                    buffered = 0;
                }
                int scalar = ReadScalar(value, ref i);
                buffered = AppendXml11EscapedScalar(scalar, attribute, buf, buffered);
            }
            if (buffered > 0) WriteUtf8Direct(buf[..buffered]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteXml11EscapedUtf8(ReadOnlySpan<byte> value, bool attribute)
    {
        StackBuffer1024<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        try
        {
            int buffered = 0;
            while (!value.IsEmpty)
            {
                if (buffered > buf.Length - 12)
                {
                    FlushEscapedUtf8Chunk(buf[..buffered]);
                    buffered = 0;
                }
                Rune.DecodeFromUtf8(value, out Rune rune, out int consumed);
                buffered = AppendXml11EscapedScalar(rune.Value, attribute, buf, buffered);
                value = value[consumed..];
            }
            if (buffered > 0) FlushEscapedUtf8Chunk(buf[..buffered]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    private static int AppendXml11EscapedScalar(int scalar, bool attribute, Span<byte> buf, int pos)
    {
        switch (scalar)
        {
            case '&': "&amp;"u8.CopyTo(buf[pos..]); return pos + 5;
            case '<': "&lt;"u8.CopyTo(buf[pos..]); return pos + 4;
            case '>': "&gt;"u8.CopyTo(buf[pos..]); return pos + 4;
            case '\r': "&#xD;"u8.CopyTo(buf[pos..]); return pos + 5;
            case '"' when attribute: "&quot;"u8.CopyTo(buf[pos..]); return pos + 6;
            case '\n' when attribute: "&#xA;"u8.CopyTo(buf[pos..]); return pos + 5;
            case '\t' when attribute: "&#x9;"u8.CopyTo(buf[pos..]); return pos + 5;
        }
        if (NeedsXml11NumericEscape(scalar))
            return pos + FormatXml11NumericEscape(scalar, buf[pos..]);
        if (scalar < 0x80)
        {
            buf[pos] = (byte)scalar;
            return pos + 1;
        }
        return pos + new Rune(scalar).EncodeToUtf8(buf[pos..]);
    }

    private static bool IsXmlCharacter(int scalar) => Internal.Utf8XmlPrimitives.IsXmlChar(scalar);

    private static int ReadScalar(ReadOnlySpan<char> value, ref int index)
    {
        if (Rune.DecodeFromUtf16(value[index..], out Rune rune, out int consumed) != OperationStatus.Done)
            ThrowHelper.ThrowArgumentException("Unpaired UTF-16 surrogate.", nameof(value));
        index += consumed;
        return rune.Value;
    }

    internal static string? CharacterEscape(char value, bool attribute)
    {
        // Table classification replaces the per-character switch chain (issue #273); the sets and entities
        // are unchanged: kinds 1-4 (& < > CR) always escape ('>' also prevents a literal ]]> across
        // successive Text calls), kinds 5-7 (" LF TAB) only in attribute position.
        byte kind = Internal.FastXmlEscape.KindFor(value);
        if (kind == 0 || (!attribute && kind > 4)) return null;
        return Internal.FastXmlEscape.SequenceFor(kind);
    }

    private void WriteEscaped(ReadOnlySpan<char> value, bool attribute)
    {
        if (value.IsEmpty) return;
        if (_xml11)
        {
            WriteXml11Escaped(value, attribute);
            return;
        }
        if (value.Length <= 128)
        {
            WriteShortEscaped(value, attribute);
            return;
        }

        // Fused single-pass escape-check + ASCII narrow directly into the sink for plain ASCII chunks.
        while (value.Length >= 16 &&
               (attribute ? XmlAsciiWrite.IsPlainAttributeAscii(value[0]) : XmlAsciiWrite.IsPlainTextAscii(value[0])))
        {
            int chunkLen = Math.Min(value.Length, WriteChunkChars);
            if (chunkLen > _maxDocumentBytes - _bytesWritten)
                break;

            ReadOnlySpan<char> chunk = value[..chunkLen];
            int narrowed;
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(chunkLen);
                narrowed = attribute
                    ? XmlAsciiWrite.ValidateAndNarrowPlainAttribute(chunk, destination)
                    : XmlAsciiWrite.ValidateAndNarrowPlainText(chunk, destination);
                if (narrowed > 0)
                {
                    CommitBuffered(narrowed);
                    _bracketSuffix = chunk[narrowed - 1] != ']' ? 0 : narrowed == 1
                        ? Math.Min(2, _bracketSuffix + 1) : chunk[narrowed - 2] == ']' ? 2 : 1;
                }
            }
            else
            {
                _inSinkCallback = true;
                try
                {
                    Span<byte> destination = _sink.GetSpan(chunkLen);
                    if (destination.Length < chunkLen)
                        ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                    narrowed = attribute
                        ? XmlAsciiWrite.ValidateAndNarrowPlainAttribute(chunk, destination)
                        : XmlAsciiWrite.ValidateAndNarrowPlainText(chunk, destination);
                    if (narrowed > 0)
                    {
                        _sink.Advance(narrowed);
                        _bytesWritten += narrowed;
                        _bracketSuffix = chunk[narrowed - 1] != ']' ? 0 : narrowed == 1
                            ? Math.Min(2, _bracketSuffix + 1) : chunk[narrowed - 2] == ']' ? 2 : 1;
                    }
                }
                finally { _inSinkCallback = false; }
            }

            value = value[narrowed..];
            if (value.IsEmpty)
                return;
            if (narrowed < chunkLen)
                break;
        }

        int firstEscape = XmlEscapeScan.IndexOf(value, attribute);
        if (firstEscape < 0)
        {
            Write(value);
            return;
        }
        WriteLongEscaped(value, attribute, firstEscape);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteShortEscaped(ReadOnlySpan<char> value, bool attribute)
    {
        StackBuffer1024<byte> smallBufStorage = default;
        Span<byte> smallBuf = smallBufStorage.AsSpan(value.Length * 6);
        try
        {
            int written = WriteEscapedCharsToUtf8Span(value, attribute, smallBuf, 0);
            if (written > 0) WriteUtf8Direct(smallBuf[..written]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(smallBuf);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteLongEscaped(ReadOnlySpan<char> value, bool attribute, int firstEscape)
    {
        StackBuffer1024<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        try
        {
            int buffered = 0;
            int closeHits = 0;
            while (!value.IsEmpty)
            {
                int idx = firstEscape >= 0 ? firstEscape : XmlEscapeScan.IndexOf(value, attribute);
                firstEscape = -1;
                // A lone CRLF pair in an attribute is a common sparse case.
                closeHits = (uint)idx < 9 ? closeHits + 1 : 0;
                if (closeHits >= 3)
                {
                    buffered += FastXmlEscape.WriteNearbyEscapes(value, buf[buffered..], attribute, out int consumed);
                    if (consumed != 0)
                    {
                        value = value[consumed..];
                        continue;
                    }
                }
                int plainLen = idx < 0 ? value.Length : idx;
                while (plainLen > 0)
                {
                    int remainingSpace = buf.Length - buffered;
                    if (remainingSpace < 16)
                    {
                        WriteUtf8Direct(buf[..buffered]);
                        buffered = 0;
                        remainingSpace = buf.Length;
                    }
                    int maxChars = Math.Min(plainLen, remainingSpace / 3);
                    if (maxChars == 0)
                    {
                        WriteUtf8Direct(buf[..buffered]);
                        buffered = 0;
                        maxChars = Math.Min(plainLen, buf.Length / 3);
                    }
                    if (maxChars < plainLen && char.IsHighSurrogate(value[maxChars - 1]))
                    {
                        if (maxChars == 1)
                        {
                            if (buffered > 0)
                            {
                                WriteUtf8Direct(buf[..buffered]);
                                buffered = 0;
                            }
                            maxChars = 2;
                        }
                        else maxChars--;
                    }
                    System.Text.Unicode.Utf8.FromUtf16(value[..maxChars], buf[buffered..], out _, out int written, replaceInvalidSequences: false);
                    buffered += written;
                    value = value[maxChars..];
                    plainLen -= maxChars;
                }
                if (idx < 0) break;
                ReadOnlySpan<byte> entity = value[0] switch
                {
                    '&' => "&amp;"u8,
                    '<' => "&lt;"u8,
                    '>' => "&gt;"u8,
                    '\r' => "&#xD;"u8,
                    '"' => "&quot;"u8,
                    '\n' => "&#xA;"u8,
                    _ => "&#x9;"u8
                };
                if (buffered > buf.Length - entity.Length)
                {
                    WriteUtf8Direct(buf[..buffered]);
                    buffered = 0;
                }
                entity.CopyTo(buf[buffered..]);
                buffered += entity.Length;
                value = value[1..];
            }
            if (buffered > 0) WriteUtf8Direct(buf[..buffered]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    private static int WriteEscapedCharsToUtf8Span(ReadOnlySpan<char> value, bool attribute, Span<byte> dst, int pos)
    {
        if (value.Length >= 16)
        {
            int narrowed = attribute
                ? XmlAsciiWrite.ValidateAndNarrowPlainAttribute(value, dst[pos..])
                : XmlAsciiWrite.ValidateAndNarrowPlainText(value, dst[pos..]);
            pos += narrowed;
            value = value[narrowed..];
            if (value.IsEmpty)
                return pos;
        }
        if (value.Length >= 32)
        {
            while (!value.IsEmpty)
            {
                int idx = XmlEscapeScan.IndexOf(value, attribute);
                if (idx < 0)
                {
                    System.Text.Unicode.Utf8.FromUtf16(value, dst[pos..], out _, out int w, replaceInvalidSequences: false);
                    return pos + w;
                }
                if (idx > 0)
                {
                    System.Text.Unicode.Utf8.FromUtf16(value[..idx], dst[pos..], out _, out int w, replaceInvalidSequences: false);
                    pos += w;
                }
                pos = WriteEntityByte(value[idx], dst, pos);
                value = value[(idx + 1)..];
            }
            return pos;
        }
        ReadOnlySpan<byte> kinds = AsciiCharKind;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 128)
            {
                byte kind = kinds[c];
                if (kind == 1 || (!attribute && kind == 3))
                {
                    dst[pos++] = (byte)c;
                }
                else
                {
                    pos = WriteEntityByte(c, dst, pos);
                }
            }
            else if (c < 0x800)
            {
                dst[pos++] = (byte)(0xC0 | (c >> 6));
                dst[pos++] = (byte)(0x80 | (c & 0x3F));
            }
            else if (!char.IsSurrogate(c))
            {
                dst[pos++] = (byte)(0xE0 | (c >> 12));
                dst[pos++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                dst[pos++] = (byte)(0x80 | (c & 0x3F));
            }
            else
            {
                int cp = char.ConvertToUtf32(c, value[++i]);
                dst[pos++] = (byte)(0xF0 | (cp >> 18));
                dst[pos++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                dst[pos++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                dst[pos++] = (byte)(0x80 | (cp & 0x3F));
            }
        }
        return pos;
    }

    private static int ValidateAndEscapeTextToUtf8(ReadOnlySpan<char> value, Span<byte> dst)
    {
        int pos = 0;
        int i = 0;
        if (value.Length >= 16)
        {
            i = XmlAsciiWrite.ValidateAndNarrowPlainText(value, dst);
            pos = i;
        }
        ReadOnlySpan<byte> kinds = AsciiCharKind;
        for (; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 128)
            {
                byte kind = kinds[c];
                if (kind == 1 || kind == 3)
                {
                    dst[pos++] = (byte)c;
                }
                else if (kind == 2)
                {
                    pos = WriteEntityByte(c, dst, pos);
                }
                else
                {
                    ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                }
            }
            else if (c < 0x800)
            {
                dst[pos++] = (byte)(0xC0 | (c >> 6));
                dst[pos++] = (byte)(0x80 | (c & 0x3F));
            }
            else if (!char.IsSurrogate(c))
            {
                if (c is '\uFFFE' or '\uFFFF')
                    ThrowHelper.ThrowArgumentException("An invalid XML character was supplied.", nameof(value));
                dst[pos++] = (byte)(0xE0 | (c >> 12));
                dst[pos++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                dst[pos++] = (byte)(0x80 | (c & 0x3F));
            }
            else
            {
                if (!char.IsHighSurrogate(c) || i + 1 == value.Length || !char.IsLowSurrogate(value[i + 1]))
                    ThrowHelper.ThrowArgumentException("Unpaired UTF-16 surrogate.", nameof(value));
                int cp = char.ConvertToUtf32(c, value[++i]);
                dst[pos++] = (byte)(0xF0 | (cp >> 18));
                dst[pos++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                dst[pos++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                dst[pos++] = (byte)(0x80 | (cp & 0x3F));
            }
        }
        return pos;
    }

    private static int WriteEntityByte(char c, Span<byte> dst, int pos)
    {
        switch (c)
        {
            case '&':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'a'; dst[pos + 2] = (byte)'m'; dst[pos + 3] = (byte)'p'; dst[pos + 4] = (byte)';';
                return pos + 5;
            case '<':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'l'; dst[pos + 2] = (byte)'t'; dst[pos + 3] = (byte)';';
                return pos + 4;
            case '>':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'g'; dst[pos + 2] = (byte)'t'; dst[pos + 3] = (byte)';';
                return pos + 4;
            case '\r':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'#'; dst[pos + 2] = (byte)'x'; dst[pos + 3] = (byte)'D'; dst[pos + 4] = (byte)';';
                return pos + 5;
            case '"':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'q'; dst[pos + 2] = (byte)'u'; dst[pos + 3] = (byte)'o'; dst[pos + 4] = (byte)'t'; dst[pos + 5] = (byte)';';
                return pos + 6;
            case '\n':
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'#'; dst[pos + 2] = (byte)'x'; dst[pos + 3] = (byte)'A'; dst[pos + 4] = (byte)';';
                return pos + 5;
            default:
                dst[pos] = (byte)'&'; dst[pos + 1] = (byte)'#'; dst[pos + 2] = (byte)'x'; dst[pos + 3] = (byte)'9'; dst[pos + 4] = (byte)';';
                return pos + 5;
        }
    }

    // Encode bounded string runs into the borrowed sink; retain no sink memory.
    // ASCII runs skip the transcode scratch and GetByteCount pass; non-ASCII runs transcode
    // once into bounded scratch so quota and GetSpan use the actual written byte length.
    private const int WriteChunkChars = 1024;

    private void Write(ReadOnlySpan<char> value)
    {
        while (!value.IsEmpty)
        {
            int length = Math.Min(value.Length, WriteChunkChars);
            ReadOnlySpan<char> run = value[..length];
            if (!Ascii.IsValid(run))
            {
                WriteMixed(value);
                return;
            }
            if (length > _maxDocumentBytes - _bytesWritten)
                ThrowHelper.ThrowXmlProcessingException("Document byte quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
            if (_bufferedOutput)
            {
                Span<byte> destination = AcquireBufferedSpan(length);
                Ascii.FromUtf16(run, destination, out _);
                CommitBuffered(length);
                _bracketSuffix = run[^1] != ']' ? 0 : run.Length == 1
                    ? Math.Min(2, _bracketSuffix + 1) : run[^2] == ']' ? 2 : 1;
                value = value[length..];
                continue;
            }
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(length);
                if (destination.Length < length)
                    ThrowHelper.ThrowInvalidOperationException("The sink returned an undersized buffer.");
                Ascii.FromUtf16(run, destination, out _);
                _sink.Advance(length);
                _bytesWritten += length;
                _bracketSuffix = run[^1] != ']' ? 0 : run.Length == 1
                    ? Math.Min(2, _bracketSuffix + 1) : run[^2] == ']' ? 2 : 1;
            }
            finally { _inSinkCallback = false; }
            value = value[length..];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteMixed(ReadOnlySpan<char> value)
    {
        // Reuse one stack buffer starting at the first non-ASCII chunk.
        // A UTF-16 unit needs at most three bytes and a pair needs four in total.
        StackBuffer4096<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan(Math.Min(value.Length, WriteChunkChars) * 3);
        try
        {
            while (!value.IsEmpty)
            {
                int length = Math.Min(value.Length, WriteChunkChars);
                if (length < value.Length && char.IsHighSurrogate(value[length - 1])) length--;
                ReadOnlySpan<char> run = value[..length];
                int consumed = XmlUtf8Transcoder.EncodeUniformPrefix(run, scratch, out int written);
                if (consumed != run.Length)
                    written += Utf8.GetBytes(run[consumed..], scratch[written..]);
                WriteUtf8Direct(scratch[..written]);
                value = value[length..];
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(scratch);
        }
    }
}
