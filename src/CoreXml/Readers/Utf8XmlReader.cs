using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CoreXml.Internal;
using System.Text;

namespace CoreXml;

/// <summary>Token kinds produced by <see cref="Utf8XmlReader"/>.</summary>
public enum XmlTokenType : byte
{
    None = 0,
    XmlDeclaration = 1,
    StartElement = 2,
    Attribute = 3,
    EndElement = 4,
    Text = 5,
    CData = 6,
    Comment = 7,
    ProcessingInstruction = 8,
    Whitespace = 9,
}

internal enum ByteDeclarationMode : byte
{
    None = 0,
    BomUtf16Le = 1,
    BomUtf16Be = 2,
    BomlessUtf16Le = 3,
    BomlessUtf16Be = 4,
    Latin1,
    Windows1252,
    Utf8Document,
    Utf8DocumentWithLegacy,
    Utf8DocumentWithAdditional,
    Transport,
    BomUtf32Le,
    BomUtf32Be,
    BomlessUtf32Le,
    BomlessUtf32Be,
    CustomEncoding
}

/// <summary>Immutable configuration options for <see cref="Utf8XmlReader"/>.</summary>
public readonly struct Utf8XmlReaderOptions : IEquatable<Utf8XmlReaderOptions>
{
    private readonly byte _edition;
    private readonly byte _version;
    private readonly int _maxDepth;
    private readonly int _maxNameLength;
    private readonly uint _maxAttributesPlusOne;
    private readonly uint _maxNamespaceDeclarationsPlusOne;

    public Xml10Edition Edition
    {
        get => _edition == (byte)Xml10Edition.Fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        init
        {
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _edition = (byte)value;
        }
    }

    /// <summary>
    /// Selects the XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>).
    /// Defaults to <see cref="XmlVersion.Xml10"/>. Cannot be combined with <see cref="Xml10Edition.Fourth"/>.
    /// </summary>
    public XmlVersion Version
    {
        get => _version == (byte)XmlVersion.Xml11 ? XmlVersion.Xml11 : XmlVersion.Xml10;
        init
        {
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _version = (byte)value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum element nesting depth (default 64). Exceeding this limit throws
    /// <see cref="XmlProcessingException"/> with <see cref="XmlProcessingFailureKind.MaxDepthExceeded"/>.
    /// </summary>
    public int MaxDepth
    {
        get => _maxDepth == 0 ? 64 : _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4096);
            _maxDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum XML name length in UTF-8 bytes (default 4096). Exceeding this limit throws
    /// <see cref="XmlProcessingException"/> with <see cref="XmlProcessingFailureKind.MaxNameLengthExceeded"/>.
    /// </summary>
    public int MaxNameLength
    {
        get => _maxNameLength == 0 ? 4096 : _maxNameLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxNameLength = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of lexical attributes permitted on a single start tag (default 256).
    /// When <see cref="MaxNamespaceDeclarations"/> is <see langword="null"/>, this cap includes <c>xmlns</c> and
    /// <c>xmlns:*</c> namespace declarations; when <see cref="MaxNamespaceDeclarations"/> is set, this cap applies
    /// exclusively to non-namespace attributes. Exceeding this limit throws <see cref="XmlProcessingException"/>
    /// with <see cref="XmlProcessingFailureKind.MaxAttributesExceeded"/>.
    /// </summary>
    public int MaxAttributes
    {
        get => _maxAttributesPlusOne == 0u ? 256 : (int)(_maxAttributesPlusOne - 1u);
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxAttributesPlusOne = (uint)value + 1u;
        }
    }

    /// <summary>
    /// Gets or sets an optional independent maximum number of <c>xmlns</c> / <c>xmlns:*</c> namespace declarations
    /// permitted on a single start tag. When <see langword="null"/> (the default), namespace declarations share the
    /// <see cref="MaxAttributes"/> quota. When set to a non-negative value, namespace declarations are counted against
    /// this quota independently of <see cref="MaxAttributes"/>, throwing <see cref="XmlProcessingException"/> with
    /// <see cref="XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded"/> when exceeded.
    /// </summary>
    public int? MaxNamespaceDeclarations
    {
        get => _maxNamespaceDeclarationsPlusOne == 0u ? null : (int)(_maxNamespaceDeclarationsPlusOne - 1u);
        init
        {
            if (value is int v)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(v, nameof(value));
                _maxNamespaceDeclarationsPlusOne = (uint)v + 1u;
            }
            else
            {
                _maxNamespaceDeclarationsPlusOne = 0u;
            }
        }
    }

    public bool SkipComments { get; init; }
    public bool SkipProcessingInstructions { get; init; }
    public bool SkipWhitespace { get; init; }

    /// <summary>
    /// Enables XML fragment parsing: permits zero, one, or multiple top-level elements and top-level character data/CDATA,
    /// while rejecting XML declarations and DTDs. Defaults to <see langword="false"/>.
    /// </summary>
    public bool FragmentMode { get; init; }

    internal ByteDeclarationMode DeclarationMode { get; init; }

    public bool Equals(Utf8XmlReaderOptions other) =>
        Edition == other.Edition &&
        Version == other.Version &&
        MaxDepth == other.MaxDepth &&
        MaxNameLength == other.MaxNameLength &&
        MaxAttributes == other.MaxAttributes &&
        MaxNamespaceDeclarations == other.MaxNamespaceDeclarations &&
        SkipComments == other.SkipComments &&
        SkipProcessingInstructions == other.SkipProcessingInstructions &&
        SkipWhitespace == other.SkipWhitespace &&
        FragmentMode == other.FragmentMode &&
        DeclarationMode == other.DeclarationMode;

    public override bool Equals(object? obj) => obj is Utf8XmlReaderOptions other && Equals(other);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Edition);
        hc.Add(Version);
        hc.Add(MaxDepth);
        hc.Add(MaxNameLength);
        hc.Add(MaxAttributes);
        hc.Add(MaxNamespaceDeclarations);
        hc.Add(SkipComments);
        hc.Add(SkipProcessingInstructions);
        hc.Add(SkipWhitespace);
        hc.Add(FragmentMode);
        hc.Add(DeclarationMode);
        return hc.ToHashCode();
    }

    public static bool operator ==(Utf8XmlReaderOptions left, Utf8XmlReaderOptions right) => left.Equals(right);
    public static bool operator !=(Utf8XmlReaderOptions left, Utf8XmlReaderOptions right) => !left.Equals(right);
}

/// <summary>
/// Resumable value-type state snapshot for <see cref="Utf8XmlReader"/> across async chunk boundaries
/// (e.g. <see cref="System.IO.Pipelines.PipeReader"/> or pooled <see cref="System.IO.Stream"/> buffers).
/// </summary>
public readonly struct Utf8XmlReaderState
{
    internal readonly Utf8XmlReaderOptions _options;
    internal readonly ReaderPhase _phase;
    internal readonly byte _docFlags; // bit0=bomChecked, bit1=rootStarted, bit2=rootClosed, bit3=anyMarkupSeen
    internal readonly int _depth;
    internal readonly int _attrCount;
    internal readonly int _nsDeclCount;
    internal readonly InlineNameStack _elementStack;
    internal readonly AttributeNames _attributeNames;

    public Utf8XmlReaderState(Utf8XmlReaderOptions options = default)
    {
        _options = options;
        _phase = ReaderPhase.Content;
        _docFlags = 0;
        _depth = 0;
        _attrCount = 0;
        _nsDeclCount = 0;
        _elementStack = default;
        _attributeNames = default;
    }

    internal Utf8XmlReaderState(
        Utf8XmlReaderOptions options,
        ReaderPhase phase,
        byte docFlags,
        int depth,
        int attrCount,
        int nsDeclCount,
        in InlineNameStack elementStack,
        in AttributeNames attributeNames)
    {
        _options = options;
        _phase = phase;
        _docFlags = docFlags;
        _depth = depth;
        _attrCount = attrCount;
        _nsDeclCount = nsDeclCount;
        _elementStack = elementStack;
        _attributeNames = attributeNames;
    }

    public Utf8XmlReaderOptions Options => _options;

    internal enum ReaderPhase : byte
    {
        Content = 0,
        InStartTag = 1,
        PendingEmptyEndElement = 2,
    }

    [InlineArray(256)]
    internal struct NameBytes256
    {
        private byte _element;
    }

    [InlineArray(24)]
    internal struct NameLengths24
    {
        private byte _element;
    }

    // Zero-allocation exact-byte stack for up to 24 entries / 256 cumulative UTF-8 bytes;
    // in single-segment final-block mode (_inlineBytesUsed < 0), packs up to 32 (start, length)
    // offsets directly into _bytes with zero extra struct size.
    // Transparently spills to a List<byte[]> only for deep nesting or very long names.
    internal struct InlineNameStack
    {
        private NameBytes256 _bytes;
        private NameLengths24 _lengths;
        private int _inlineCount;
        private int _inlineBytesUsed;
        private List<byte[]>? _overflow;

        public readonly int Count => _inlineCount + (_overflow?.Count ?? 0);
        public readonly bool IsOffsetMode => _inlineBytesUsed < 0;

        public void EnableOffsetMode()
        {
            _inlineBytesUsed = -1;
        }

        public void Push(ReadOnlySpan<byte> name)
        {
            if (_overflow is null && _inlineCount < 24 && name.Length <= 255 && name.Length <= 256 - _inlineBytesUsed)
            {
                name.CopyTo(((Span<byte>)_bytes).Slice(_inlineBytesUsed, name.Length));
                _lengths[_inlineCount++] = (byte)name.Length;
                _inlineBytesUsed += name.Length;
                return;
            }
            (_overflow ??= []).Add(name.ToArray());
        }

        public void PushOffset(int start, int length, ReadOnlySpan<byte> buffer)
        {
            if (_overflow is null && _inlineCount < 32)
            {
                long packed = ((long)length << 32) | (uint)start;
#pragma warning disable IDE0004 // Explicit cast required to materialize InlineArray<byte> as Span<byte>
                MemoryMarshal.Cast<byte, long>((Span<byte>)_bytes)[_inlineCount++] = packed;
#pragma warning restore IDE0004
                return;
            }
            (_overflow ??= []).Add(buffer.Slice(start, length).ToArray());
        }

        public readonly bool TopEquals(ReadOnlySpan<byte> name, ReadOnlySpan<byte> buffer)
        {
            if (_overflow is { Count: > 0 } ov)
                return ov[^1].AsSpan().SequenceEqual(name);
            if (_inlineCount == 0) return false;
            if (_inlineBytesUsed < 0)
            {
#pragma warning disable IDE0004 // Explicit cast required to materialize InlineArray<byte> as ReadOnlySpan<byte>
                long packed = MemoryMarshal.Cast<byte, long>((ReadOnlySpan<byte>)_bytes)[_inlineCount - 1];
#pragma warning restore IDE0004
                int start = (int)(uint)packed;
                int len = (int)(packed >> 32);
                return len == name.Length && buffer.Slice(start, len).SequenceEqual(name);
            }
            int byteLen = _lengths[_inlineCount - 1];
            if (byteLen != name.Length) return false;
            ReadOnlySpan<byte> top = ((ReadOnlySpan<byte>)_bytes).Slice(_inlineBytesUsed - byteLen, byteLen);
            return top.SequenceEqual(name);
        }

        [UnscopedRef]
        public readonly ReadOnlySpan<byte> TopSpan(ReadOnlySpan<byte> buffer)
        {
            if (_overflow is { Count: > 0 } ov)
                return ov[^1];
            if (_inlineCount == 0) return default;
            if (_inlineBytesUsed < 0)
            {
#pragma warning disable IDE0004 // Explicit cast required to materialize InlineArray<byte> as ReadOnlySpan<byte>
                long packed = MemoryMarshal.Cast<byte, long>((ReadOnlySpan<byte>)_bytes)[_inlineCount - 1];
#pragma warning restore IDE0004
                return buffer.Slice((int)(uint)packed, (int)(packed >> 32));
            }
            int len = _lengths[_inlineCount - 1];
            return ((ReadOnlySpan<byte>)_bytes).Slice(_inlineBytesUsed - len, len);
        }

        public void Pop()
        {
            if (_overflow is { Count: > 0 } ov)
            {
                ov.RemoveAt(ov.Count - 1);
                if (ov.Count == 0) _overflow = null;
                return;
            }
            if (_inlineCount > 0)
            {
                if (_inlineBytesUsed < 0)
                {
                    _inlineCount--;
                }
                else
                {
                    int len = _lengths[--_inlineCount];
                    _inlineBytesUsed -= len;
                }
            }
        }

        public byte[]? PopOverflowOrNull()
        {
            if (_overflow is { Count: > 0 } ov)
            {
                byte[] top = ov[^1];
                ov.RemoveAt(ov.Count - 1);
                if (ov.Count == 0) _overflow = null;
                return top;
            }
            if (_inlineCount > 0)
            {
                if (_inlineBytesUsed < 0)
                {
                    _inlineCount--;
                }
                else
                {
                    int len = _lengths[--_inlineCount];
                    _inlineBytesUsed -= len;
                }
            }
            return null;
        }

        public readonly InlineNameStack CloneIfOverflow()
        {
            if (_overflow is null) return this;
            InlineNameStack copy = this;
            copy._overflow = [.. _overflow];
            return copy;
        }

        public readonly InlineNameStack MaterializeForState(ReadOnlySpan<byte> buffer)
        {
            if (_inlineBytesUsed >= 0) return CloneIfOverflow();
            InlineNameStack result = default;
#pragma warning disable IDE0004 // Explicit cast required to materialize InlineArray<byte> as ReadOnlySpan<byte>
            ReadOnlySpan<long> entries = MemoryMarshal.Cast<byte, long>((ReadOnlySpan<byte>)_bytes);
#pragma warning restore IDE0004
            for (int i = 0; i < _inlineCount; i++)
            {
                long packed = entries[i];
                result.Push(buffer.Slice((int)(uint)packed, (int)(packed >> 32)));
            }
            if (_overflow is { Count: > 0 } ov)
            {
                for (int i = 0; i < ov.Count; i++)
                    result.Push(ov[i]);
            }
            return result;
        }
    }

    // Attribute names need membership rather than element-stack ordering.
    // Keep exactly the old inline budgets and allocate an index only on spill.
    internal struct AttributeNames
    {
        private NameBytes256 _bytes;
        private NameLengths24 _lengths;
        private ulong _bloom;
        private int _inlineCount;
        private int _inlineBytesUsed;
        private NameIndex? _overflow;

        public bool TryAdd(ReadOnlySpan<byte> name)
        {
            ulong mask = Utf8XmlLexical.ComputeAttributeBloomMask(name);
            if ((_bloom & mask) == mask)
            {
                ReadOnlySpan<byte> buf = _bytes;
                int offset = 0;
                for (int i = 0; i < _inlineCount; i++)
                {
                    int len = _lengths[i];
                    if (len == name.Length && buf.Slice(offset, len).SequenceEqual(name))
                        return false;
                    offset += len;
                }
            }

            if (_overflow is null && _inlineCount < 24 && name.Length <= 255 && name.Length <= 256 - _inlineBytesUsed)
            {
                name.CopyTo(((Span<byte>)_bytes).Slice(_inlineBytesUsed, name.Length));
                _lengths[_inlineCount++] = (byte)name.Length;
                _inlineBytesUsed += name.Length;
                _bloom |= mask;
                return true;
            }

            _overflow ??= new NameIndex();
            if (!_overflow.TryAdd(name))
                return false;
            _bloom |= mask;
            return true;
        }

        public void Clear()
        {
            _bloom = 0;
            _inlineCount = 0;
            _inlineBytesUsed = 0;
            _overflow = null;
        }

        public readonly AttributeNames CloneIfOverflow()
        {
            if (_overflow is null) return this;
            AttributeNames copy = this;
            // A saved state must never see a later insertion.
            copy._overflow = _overflow.Copy();
            return copy;
        }

        // XML names cannot contain NUL. Up to eight UTF-8 bytes, padded
        // with zeros, are therefore an exact key (zero is the empty slot).
        // Avoid a byte[] and a full hash entry per common short name.
        private sealed class NameIndex
        {
            private ulong[]? _short;
            private int _count;
            private LongNames? _long;

            internal bool TryAdd(ReadOnlySpan<byte> name)
            {
                if (name.Length > sizeof(ulong))
                    return (_long ??= new LongNames()).TryAdd(name);

                ulong key = 0;
                name.CopyTo(MemoryMarshal.AsBytes(new Span<ulong>(ref key)));
                _short ??= new ulong[16];
                int slot = Find(_short, key);
                if (_short[slot] == key) return false;
                if (_count >= _short.Length - (_short.Length >> 2))
                {
                    var next = new ulong[checked(_short.Length * 2)];
                    foreach (ulong previous in _short)
                        if (previous != 0) next[Find(next, previous)] = previous;
                    _short = next;
                    slot = Find(next, key);
                }
                _short[slot] = key;
                _count++;
                return true;
            }

            private static int Find(ulong[] table, ulong key)
            {
                // Mix both halves with a process-randomized seed. Comparing
                // the original key handles collisions without decoding text.
                int mask = table.Length - 1;
                int slot = HashCode.Combine((uint)key, (uint)(key >> 32)) & mask;
                while (table[slot] != 0 && table[slot] != key)
                    slot = (slot + 1) & mask;
                return slot;
            }

            internal NameIndex Copy() => new()
            {
                _short = (ulong[]?)_short?.Clone(),
                _long = _long?.Copy(),
                _count = _count
            };
        }

        // Store the actual bytes for collision checks. Offsets avoid allocating a
        // separate array object for every attribute and keep each index slot at 8 B.
        private sealed class LongNames
        {
            private const int PageSize = 4096;
            [StructLayout(LayoutKind.Sequential)]
            private readonly record struct Slot(int Page, ushort Start, ushort Length);
            private readonly List<byte[]> _pages;
            private Slot[] _slots;
            private int _used;
            private int _count;
            private bool _sharedTail;

            internal LongNames()
            {
                _slots = new Slot[16];
                _pages = [];
            }

            private LongNames(LongNames source)
            {
                _slots = (Slot[])source._slots.Clone();
                _count = source._count;
                _pages = [.. source._pages];
                _used = source._used;
                // Stored bytes are immutable. The original reader may append after
                // _used. A saved state only needs a private tail if it appends too.
                _sharedTail = true;
            }

            internal LongNames Copy() => new(this);

            internal bool TryAdd(ReadOnlySpan<byte> name)
            {
                int index = Find(_slots, name);
                if (_slots[index].Page != 0) return false;
                if (_count >= _slots.Length - (_slots.Length >> 2))
                {
                    var next = new Slot[checked(_slots.Length * 2)];
                    foreach (Slot slot in _slots)
                        if (slot.Page != 0) next[Find(next, Bytes(slot))] = slot;
                    _slots = next;
                    index = Find(next, name);
                }

                if (_pages.Count == 0 || name.Length > _pages[^1].Length - _used)
                {
                    int size = Math.Min(PageSize, 256 << Math.Min(4, _pages.Count));
                    _pages.Add(new byte[Math.Max(size, name.Length)]);
                    _used = 0;
                }
                else if (_sharedTail)
                {
                    byte[] page = new byte[_pages[^1].Length];
                    _pages[^1].AsSpan(0, _used).CopyTo(page);
                    _pages[^1] = page;
                }
                _sharedTail = false;
                name.CopyTo(_pages[^1].AsSpan(_used));
                // Page numbers are one-based. A name larger than a normal page
                // owns its entire array, even when the name exceeds ushort.MaxValue.
                _slots[index] = new Slot(_pages.Count, (ushort)_used, name.Length > PageSize ? (ushort)0 : (ushort)name.Length);
                _used += name.Length;
                _count++;
                return true;
            }

            private ReadOnlySpan<byte> Bytes(Slot slot)
            {
                byte[] page = _pages[slot.Page - 1];
                return slot.Length == 0 ? page : page.AsSpan(slot.Start, slot.Length);
            }

            private int Find(Slot[] slots, ReadOnlySpan<byte> name)
            {
                var hash = new HashCode();
                hash.AddBytes(name);
                int mask = slots.Length - 1;
                int i = hash.ToHashCode() & mask;
                while (slots[i].Page != 0 && !Bytes(slots[i]).SequenceEqual(name))
                    i = (i + 1) & mask;
                return i;
            }
        }
    }
}

/// <summary>
/// High-performance, zero-allocation, forward-only UTF-8 XML 1.0 pull reader modeled on
/// <c>System.Text.Json.Utf8JsonReader</c>. Supports both contiguous <see cref="ReadOnlySpan{T}"/>
/// buffers and multi-segment <see cref="ReadOnlySequence{T}"/> streams with resumable
/// <see cref="Utf8XmlReaderState"/> across arbitrary chunk boundaries.
/// </summary>
public ref partial struct Utf8XmlReader
{
    private const byte FlagBomChecked = 1 << 0;
    private const byte FlagRootStarted = 1 << 1;
    private const byte FlagRootClosed = 1 << 2;
    private const byte FlagAnyMarkupSeen = 1 << 3;
    private const byte FlagAnyContentSeen = 1 << 4;

    private static readonly UTF8Encoding s_utf8 = Utf8XmlPrimitives.StrictUtf8;

    private readonly Utf8XmlReaderOptions _options;
    private readonly bool _fourthEdition;
    private readonly bool _xml11;
    private readonly bool _isSingleSegment;
    private readonly bool _isFinalBlock;
    private readonly ReadOnlySequence<byte> _sequence;

    private ReadOnlySpan<byte> _buffer;
    private int _consumed;
    private long _totalConsumed;
    private SequencePosition _currentPosition;
    private SequencePosition _nextPosition;

    private Utf8XmlReaderState.ReaderPhase _phase;
    private byte _docFlags;
    private int _depth;
    private int _attrCount;
    private int _nsDeclCount;
    private Utf8XmlReaderState.InlineNameStack _elementStack;
    private Utf8XmlReaderState.AttributeNames _attributeNames;

    // Synthetic end-element name buffer (copied from _elementStack on self-closing tags).
    private Utf8XmlReaderState.NameBytes256 _syntheticEndNameBuf;
    private int _syntheticEndNameLen;
    private byte[]? _syntheticEndNameOverflow;

    // Current token state.
    private XmlTokenType _tokenType;
    private long _tokenStartIndex;
    private bool _isEmptyElement;
    private bool _hasSyntheticEndName;
    private bool _valueIsEscaped;
    private bool _hasNameSequence;
    private bool _hasValueSequence;
    private int _nameColonIndex;
    private ReadOnlySpan<byte> _nameSpan;
    private ReadOnlySequence<byte> _nameSequence;
    private ReadOnlySpan<byte> _valueSpan;
    private ReadOnlySequence<byte> _valueSequence;

    /// <summary>Initializes a pull reader over a contiguous UTF-8 byte span.</summary>
    public Utf8XmlReader(ReadOnlySpan<byte> xmlData, bool isFinalBlock = true, Utf8XmlReaderState state = default)
    {
        _options = state._options;
        _fourthEdition = XmlEditionPolicy.IsFourth(_options.Edition);
        _xml11 = _options.Version == XmlVersion.Xml11;
        if (_fourthEdition && _xml11)
            throw new ArgumentException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.", nameof(state));
        _isSingleSegment = true;
        _isFinalBlock = isFinalBlock;
        _sequence = default;
        _buffer = xmlData;
        _consumed = 0;
        _totalConsumed = 0;
        _currentPosition = default;
        _nextPosition = default;

        _phase = state._phase;
        _docFlags = state._docFlags;
        _depth = state._depth;
        _attrCount = state._attrCount;
        _nsDeclCount = state._nsDeclCount;
        _elementStack = state._elementStack.CloneIfOverflow();
        if (_isSingleSegment && _isFinalBlock && _elementStack.Count == 0)
            _elementStack.EnableOffsetMode();
        _attributeNames = state._attributeNames.CloneIfOverflow();
        _syntheticEndNameBuf = default;
        _syntheticEndNameLen = 0;
        _syntheticEndNameOverflow = null;

        _tokenType = XmlTokenType.None;
        _tokenStartIndex = 0;
        _isEmptyElement = false;
        _hasSyntheticEndName = false;
        _valueIsEscaped = false;
        _hasNameSequence = false;
        _hasValueSequence = false;
        _nameColonIndex = -1;
        _nameSpan = default;
        _nameSequence = default;
        _valueSpan = default;
        _valueSequence = default;
    }

    /// <summary>Initializes a pull reader over a single- or multi-segment UTF-8 <see cref="ReadOnlySequence{T}"/>.</summary>
    public Utf8XmlReader(ReadOnlySequence<byte> xmlData, bool isFinalBlock = true, Utf8XmlReaderState state = default)
    {
        _options = state._options;
        _fourthEdition = XmlEditionPolicy.IsFourth(_options.Edition);
        _xml11 = _options.Version == XmlVersion.Xml11;
        if (_fourthEdition && _xml11)
            throw new ArgumentException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.", nameof(state));
        _isSingleSegment = xmlData.IsSingleSegment;
        _isFinalBlock = isFinalBlock;
        _sequence = xmlData;
        _currentPosition = xmlData.Start;
        _nextPosition = _currentPosition;
        if (_isSingleSegment)
        {
            _buffer = xmlData.FirstSpan;
        }
        else
        {
            _buffer = xmlData.TryGet(ref _nextPosition, out ReadOnlyMemory<byte> mem) ? mem.Span : default;
        }
        _consumed = 0;
        _totalConsumed = 0;

        _phase = state._phase;
        _docFlags = state._docFlags;
        _depth = state._depth;
        _attrCount = state._attrCount;
        _nsDeclCount = state._nsDeclCount;
        _elementStack = state._elementStack.CloneIfOverflow();
        if (_isSingleSegment && _isFinalBlock && _elementStack.Count == 0)
            _elementStack.EnableOffsetMode();
        _attributeNames = state._attributeNames.CloneIfOverflow();
        _syntheticEndNameBuf = default;
        _syntheticEndNameLen = 0;
        _syntheticEndNameOverflow = null;

        _tokenType = XmlTokenType.None;
        _tokenStartIndex = 0;
        _isEmptyElement = false;
        _hasSyntheticEndName = false;
        _valueIsEscaped = false;
        _hasNameSequence = false;
        _hasValueSequence = false;
        _nameColonIndex = -1;
        _nameSpan = default;
        _nameSequence = default;
        _valueSpan = default;
        _valueSequence = default;
    }

    public readonly XmlTokenType TokenType => _tokenType;
    /// <summary>True on the synthetic <see cref="XmlTokenType.EndElement"/> emitted for a self-closing tag (<c>&lt;a/&gt;</c> or <c>&lt;a x="1"/&gt;</c>).</summary>
    public readonly bool IsEmptyElement => _isEmptyElement;
    public readonly bool ValueIsEscaped => _valueIsEscaped;
    public readonly bool HasNameSequence => _hasNameSequence;
    public readonly bool HasValueSequence => _hasValueSequence;
    public readonly int CurrentDepth => _depth;
    public readonly long BytesConsumed => _totalConsumed + _consumed;
    /// <summary>
    /// Gets the zero-based byte offset within the current input span or sequence where the current token begins.
    /// For attribute-free self-closing tags (<c>&lt;a/&gt;</c>), <c>/&gt;</c> is consumed with <see cref="XmlTokenType.StartElement"/>,
    /// so the synthetic <see cref="XmlTokenType.EndElement"/> reports <c>TokenStartIndex == BytesConsumed</c> (preserving
    /// <c>0 &lt;= TokenStartIndex &lt;= BytesConsumed</c> across chunk boundaries); tags with whitespace or attributes before
    /// <c>/&gt;</c> (<c>&lt;a /&gt;</c>, <c>&lt;a x="1"/&gt;</c>) report the offset of <c>'/'</c>.
    /// </summary>
    public readonly long TokenStartIndex => _tokenStartIndex;
    public readonly bool IsFinalBlock => _isFinalBlock;

    // The rest of the current segment only. An empty span may precede more input.
    internal readonly ReadOnlySpan<byte> UnreadSpan => _buffer[_consumed..];

    /// <summary>Gets the current <see cref="SequencePosition"/> within the input <see cref="ReadOnlySequence{T}"/>.</summary>
    public readonly SequencePosition Position =>
        _sequence.IsEmpty ? _sequence.Start : _sequence.GetPosition(_consumed, _currentPosition);

    /// <summary>Captures the resumable value-type state at the current consumed boundary.</summary>
    public readonly Utf8XmlReaderState CurrentState
    {
        get
        {
            Utf8XmlReaderState.InlineNameStack elemCopy = _elementStack.MaterializeForState(_buffer);
            Utf8XmlReaderState.AttributeNames attrCopy = _attributeNames.CloneIfOverflow();
            return new(_options, _phase, _docFlags, _depth, _attrCount, _nsDeclCount, in elemCopy, in attrCopy);
        }
    }

    /// <summary>
    /// Raw UTF-8 QName (or PI target) when <see cref="HasNameSequence"/> is false.
    /// For synthetic self-closing <see cref="XmlTokenType.EndElement"/> tokens of at most 256 bytes,
    /// the returned span aliases reader-internal storage that is overwritten on subsequent reads.
    /// </summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<byte> NameSpan =>
        _hasSyntheticEndName
            ? (_syntheticEndNameOverflow is not null
                ? _syntheticEndNameOverflow.AsSpan()
                : ((ReadOnlySpan<byte>)_syntheticEndNameBuf)[.._syntheticEndNameLen])
            : _nameSpan;

    /// <summary>Raw UTF-8 QName sequence when <see cref="HasNameSequence"/> is true.</summary>
    public readonly ReadOnlySequence<byte> NameSequence => _nameSequence;

    /// <summary>
    /// UTF-8 prefix slice before <c>:</c> (empty if unprefixed or <see cref="HasNameSequence"/> is true).
    /// Shares the same lifetime semantics as <see cref="NameSpan"/>.
    /// </summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<byte> PrefixSpan
    {
        get
        {
            if (_hasNameSequence || _nameColonIndex < 0) return default;
            return NameSpan[.._nameColonIndex];
        }
    }

    /// <summary>
    /// UTF-8 local name slice after <c>:</c> (or full name if unprefixed; empty if <see cref="HasNameSequence"/> is true).
    /// Shares the same lifetime semantics as <see cref="NameSpan"/>.
    /// </summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<byte> LocalNameSpan
    {
        get
        {
            if (_hasNameSequence) return default;
            ReadOnlySpan<byte> name = NameSpan;
            return _nameColonIndex < 0 ? name : name[(_nameColonIndex + 1)..];
        }
    }

    /// <summary>Raw UTF-8 value bytes when <see cref="HasValueSequence"/> is false.</summary>
    public readonly ReadOnlySpan<byte> ValueSpan => _valueSpan;

    /// <summary>Raw UTF-8 value sequence when <see cref="HasValueSequence"/> is true.</summary>
    public readonly ReadOnlySequence<byte> ValueSequence => _valueSequence;

    /// <summary>
    /// Attempts to get the zero-based byte offset and length of the current token's raw UTF-8 QName
    /// (or processing-instruction target) within the current single-segment input span.
    /// Returns <see langword="false"/> for multi-segment sequence inputs or synthetic self-closing
    /// <see cref="XmlTokenType.EndElement"/> tokens whose names reside in reader-internal storage.
    /// </summary>
    public readonly bool TryGetNameRange(out int start, out int length)
    {
        if (_hasNameSequence || _hasSyntheticEndName)
        {
            start = 0;
            length = 0;
            return false;
        }
        return TryGetBufferRange(_nameSpan, out start, out length);
    }

    /// <summary>
    /// Attempts to get the zero-based byte offset and length of the current token's UTF-8 prefix
    /// within the current single-segment input span. Returns <see langword="true"/> with <c>start = 0</c>
    /// and <c>length = 0</c> for unprefixed single-segment non-synthetic tokens; returns <see langword="false"/>
    /// for multi-segment sequence inputs or synthetic self-closing <see cref="XmlTokenType.EndElement"/> tokens.
    /// </summary>
    public readonly bool TryGetPrefixRange(out int start, out int length)
    {
        if (_hasNameSequence || _hasSyntheticEndName || !_isSingleSegment)
        {
            start = 0;
            length = 0;
            return false;
        }
        if (_nameColonIndex < 0)
        {
            start = 0;
            length = 0;
            return true;
        }
        return TryGetBufferRange(_nameSpan[.._nameColonIndex], out start, out length);
    }

    /// <summary>
    /// Attempts to get the zero-based byte offset and length of the current token's UTF-8 local name
    /// within the current single-segment input span. Returns <see langword="false"/> for multi-segment
    /// sequence inputs or synthetic self-closing <see cref="XmlTokenType.EndElement"/> tokens.
    /// </summary>
    public readonly bool TryGetLocalNameRange(out int start, out int length)
    {
        if (_hasNameSequence || _hasSyntheticEndName)
        {
            start = 0;
            length = 0;
            return false;
        }
        ReadOnlySpan<byte> local = _nameColonIndex < 0 ? _nameSpan : _nameSpan[(_nameColonIndex + 1)..];
        return TryGetBufferRange(local, out start, out length);
    }

    /// <summary>
    /// Attempts to get the zero-based byte offset and length of the current token's raw UTF-8 value
    /// within the current single-segment input span. Returns <see langword="false"/> for multi-segment sequence inputs.
    /// </summary>
    public readonly bool TryGetValueRange(out int start, out int length)
    {
        if (_hasValueSequence)
        {
            start = 0;
            length = 0;
            return false;
        }
        return TryGetBufferRange(_valueSpan, out start, out length);
    }

    private readonly bool TryGetBufferRange(ReadOnlySpan<byte> slice, out int start, out int length)
    {
        if (!_isSingleSegment)
        {
            start = 0;
            length = 0;
            return false;
        }
        if (slice.IsEmpty)
        {
            start = 0;
            length = 0;
            return true;
        }
        if (!_buffer.Overlaps(slice, out int offset) || offset < 0 || offset > _buffer.Length - slice.Length)
        {
            start = 0;
            length = 0;
            return false;
        }
        start = offset;
        length = slice.Length;
        return true;
    }

    /// <summary>Advances to the next XML token. Returns <see langword="false"/> at EOF or when more data is required (<see cref="IsFinalBlock"/> is <see langword="false"/>).</summary>
    public bool Read()
    {
        while (true)
        {
            if (!ReadCore()) return false;
            if (_tokenType == XmlTokenType.Comment && _options.SkipComments) continue;
            if (_tokenType == XmlTokenType.ProcessingInstruction && _options.SkipProcessingInstructions) continue;
            if (_tokenType == XmlTokenType.Whitespace && _options.SkipWhitespace) continue;
            return true;
        }
    }

    private bool ReadCore()
    {
        ClearCurrentToken();

        if (_phase == Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement)
        {
            return EmitPendingEmptyEndElement(BytesConsumed);
        }

        if ((_docFlags & FlagBomChecked) == 0)
        {
            if (_options.DeclarationMode == ByteDeclarationMode.Transport)
                _docFlags |= FlagBomChecked;
            else if (!TryConsumeBom())
                return false;
        }

        if (_phase == Utf8XmlReaderState.ReaderPhase.InStartTag)
        {
            return ReadAttributeOrCloseStartTag();
        }

        return ReadContent();
    }

    private void ClearCurrentToken()
    {
        _tokenType = XmlTokenType.None;
        _tokenStartIndex = 0;
        _isEmptyElement = false;
        _hasSyntheticEndName = false;
        _valueIsEscaped = false;
        _nameColonIndex = -1;
        _nameSpan = default;
        if (_hasNameSequence)
        {
            _hasNameSequence = false;
            _nameSequence = default;
        }
        _valueSpan = default;
        if (_hasValueSequence)
        {
            _hasValueSequence = false;
            _valueSequence = default;
        }
        _syntheticEndNameLen = 0;
        _syntheticEndNameOverflow = null;
    }

    private bool EmitPendingEmptyEndElement(long tokenStartIndex)
    {
        ReadOnlySpan<byte> top = _elementStack.TopSpan(_buffer);
        if (top.Length <= 256)
        {
            top.CopyTo(_syntheticEndNameBuf);
            _syntheticEndNameLen = top.Length;
            _syntheticEndNameOverflow = null;
            _nameColonIndex = ((ReadOnlySpan<byte>)_syntheticEndNameBuf)[.._syntheticEndNameLen].IndexOf((byte)':');
            _elementStack.Pop();
        }
        else
        {
            _syntheticEndNameOverflow = _elementStack.PopOverflowOrNull() ?? top.ToArray();
            _syntheticEndNameLen = 0;
            _nameColonIndex = _syntheticEndNameOverflow.AsSpan().IndexOf((byte)':');
        }
        _depth--;
        if (_depth == 0) _docFlags |= FlagRootClosed;
        _phase = Utf8XmlReaderState.ReaderPhase.Content;
        _tokenType = XmlTokenType.EndElement;
        _tokenStartIndex = tokenStartIndex;
        _isEmptyElement = true;
        _hasSyntheticEndName = true;
        return true;
    }

    private bool TryConsumeBom()
    {
        if (EnsureAtLeast(2, out _))
        {
            byte b0 = PeekByteAt(0);
            byte b1 = PeekByteAt(1);
            if (b0 is 0 or 0xFF or 0xFE or 0x4C || (b0 == '<' && b1 == 0))
            {
                if (EnsureAtLeast(4, out bool complete))
                {
                    if (Utf8XmlPrimitives.UnsupportedByteSignature([b0, b1, PeekByteAt(2), PeekByteAt(3)]))
                        ThrowHelper.ThrowNotSupportedException("Unsupported XML byte signature/order.");
                }
                else if (!complete)
                {
                    return false;
                }
            }
            if ((b0 == 0xFF && b1 == 0xFE) || (b0 == 0xFE && b1 == 0xFF))
                ThrowHelper.ThrowNotSupportedException("UTF-16 BOM is not supported by Utf8XmlReader.");
        }
        if (!EnsureAtLeast(3, out bool eof))
        {
            if (!eof) return false;
            // Fewer than 3 bytes remain in the entire final document — cannot be a 3-byte UTF-8 BOM.
            _docFlags |= FlagBomChecked;
            return true;
        }
        if (PeekByteAt(0) == 0xEF && PeekByteAt(1) == 0xBB && PeekByteAt(2) == 0xBF)
        {
            AdvanceBytes(3);
        }
        _docFlags |= FlagBomChecked;
        return true;
    }

    private bool ReadContent()
    {
        if (!HasMoreData())
        {
            if (_isFinalBlock)
            {
                if (_depth != 0) ThrowHelper.ThrowFormatException("Unexpected end of XML: unclosed element.");
                if (!_options.FragmentMode && (_docFlags & FlagRootStarted) == 0) ThrowHelper.ThrowFormatException("Missing root element.");
            }
            return false;
        }

        byte b = PeekByte();
        if (_depth == 0 && (_docFlags & (FlagAnyMarkupSeen | FlagAnyContentSeen)) == 0 &&
            !_options.FragmentMode && (_xml11 || RequiresLeadingXmlDeclaration(_options.DeclarationMode)))
        {
            if (!EnsureAtLeast(2, out bool complete))
            {
                if (!complete) return false;
                ThrowHelper.ThrowFormatException(_xml11
                    ? "XML 1.1 requires an explicit leading XML declaration with version='1.1'."
                    : "This byte signature requires an explicit encoding declaration.");
            }
            if (PeekByteAt(0) != (byte)'<' || PeekByteAt(1) != (byte)'?')
                ThrowHelper.ThrowFormatException(_xml11
                    ? "XML 1.1 requires an explicit leading XML declaration with version='1.1'."
                    : "This byte signature requires an explicit encoding declaration.");
        }

        if (b == (byte)'<')
        {
            return ReadMarkup();
        }

        if (_depth == 0)
        {
            return _options.FragmentMode ? ReadText() : ReadPrologOrEpilogWhitespace();
        }

        return ReadText();
    }

    private bool ReadPrologOrEpilogWhitespace()
    {
        if (_isSingleSegment || _buffer.Length - _consumed > 0)
        {
            ReadOnlySpan<byte> rem = _buffer[_consumed..];
            int idx = FindNonSpaceSpan(rem, _xml11, out bool hasXml11LineEnd, out bool needMoreWs);
            if (needMoreWs)
            {
                if (!_isSingleSegment) return ReadPrologOrEpilogWhitespaceMultiSegment();
                if (!_isFinalBlock) return false;
                ThrowHelper.ThrowFormatException("Unexpected character data outside the root element.");
            }
            if (idx >= 0)
            {
                if (rem[idx] != (byte)'<')
                    ThrowHelper.ThrowFormatException("Unexpected character data outside the root element.");
                if (idx == 0) return ReadMarkup();
                ReadOnlySpan<byte> ws = rem[..idx];
                _docFlags |= FlagAnyContentSeen;
                _tokenStartIndex = BytesConsumed;
                _tokenType = XmlTokenType.Whitespace;
                _valueSpan = ws;
                _valueIsEscaped = hasXml11LineEnd || ws.Contains((byte)'\r');
                _consumed += idx;
                return true;
            }
            // Entire current segment is whitespace.
            if (_isSingleSegment)
            {
                if (!_isFinalBlock && rem[^1] == (byte)'\r')
                {
                    if (rem.Length == 1) return false;
                    rem = rem[..^1];
                }
                _docFlags |= FlagAnyContentSeen;
                _tokenStartIndex = BytesConsumed;
                _tokenType = XmlTokenType.Whitespace;
                _valueSpan = rem;
                _valueIsEscaped = hasXml11LineEnd || rem.Contains((byte)'\r');
                _consumed += rem.Length;
                return true;
            }
        }
        return ReadPrologOrEpilogWhitespaceMultiSegment();
    }

    private bool ReadPrologOrEpilogWhitespaceMultiSegment()
    {
        long startConsumed = BytesConsumed;
        SequencePosition startPos = CurrentBufferPosition;
        var seqReader = new SequenceReader<byte>(_sequence.Slice(startPos));
        long count = 0;
        bool hasCr = false;
        bool stoppedAtIncompleteXml11Ws = false;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            int nonWs = XmlByteScan.IndexOfNonSpace(span);
            int wsLen = nonWs < 0 ? span.Length : nonWs;
            if (wsLen > 0)
            {
                if (!hasCr && span[..wsLen].Contains((byte)'\r'))
                    hasCr = true;
                seqReader.Advance(wsLen);
                count += wsLen;
            }
            if (nonWs >= 0)
            {
                if (_xml11)
                {
                    if (TryConsumeXml11LineEndSequence(ref seqReader, _isFinalBlock, out int xml11WsLen, out bool needMoreXml11))
                    {
                        hasCr = true;
                        count += xml11WsLen;
                        continue;
                    }
                    if (needMoreXml11)
                    {
                        stoppedAtIncompleteXml11Ws = true;
                        break;
                    }
                }
                if (span[nonWs] != (byte)'<')
                    ThrowHelper.ThrowFormatException("Unexpected character data outside the root element.");
                break;
            }
        }
        if ((seqReader.End || stoppedAtIncompleteXml11Ws) && !_isFinalBlock && count > 0)
        {
            // Hold trailing CR in case LF or XML 1.1 NEL arrives in the next chunk.
            ReadOnlySequence<byte> candidate = _sequence.Slice(startPos, count);
            if (LastByte(candidate) == (byte)'\r')
            {
                if (count == 1) return false;
                count--;
            }
        }
        if (count == 0) return false;
        ReadOnlySequence<byte> slice = _sequence.Slice(startPos, count);
        AdvanceTo(startConsumed + count);
        _docFlags |= FlagAnyContentSeen;
        _tokenStartIndex = startConsumed;
        _tokenType = XmlTokenType.Whitespace;
        _valueIsEscaped = hasCr;
        SetValueFromSequence(slice);
        return true;
    }

    private bool ReadMarkup()
    {
        if (!EnsureAtLeast(2, out bool eof))
        {
            if (eof) ThrowHelper.ThrowFormatException("Unexpected end of XML inside markup.");
            return false;
        }
        byte next = PeekByteAt(1);
        if (next == (byte)'/') return ReadEndElement();
        if (next == (byte)'?') return ReadProcessingInstructionOrDeclaration();
        if (next == (byte)'!') return ReadBangMarkup();
        return ReadStartElement();
    }

    private bool ReadStartElement()
    {
        if ((_docFlags & FlagRootClosed) != 0 && !_options.FragmentMode)
            ThrowHelper.ThrowFormatException("Multiple root elements are not allowed.");
        if (_depth >= _options.MaxDepth)
            ThrowHelper.ThrowReaderElementDepthQuotaExceeded();

        long startConsumed = BytesConsumed;
        if (_isSingleSegment || _consumed + 1 < _buffer.Length)
        {
            ReadOnlySpan<byte> rem = _buffer[(_consumed + 1)..];
            int termIdx;
            bool asciiValidated = false;
            int asciiColonIndex = -1;
            int localColon = -1;
            int q = !_xml11 ? Utf8XmlLexical.ScanAsciiQName(rem, out localColon) : -1;
            if (q > 0 && q < rem.Length &&
                (rem[q] == (byte)'>' || rem[q] == (byte)'/' || IsXmlSpace(rem[q])))
            {
                termIdx = q;
                asciiValidated = true;
                asciiColonIndex = localColon;
            }
            else
            {
                termIdx = FindTokenNameEndSpan(rem, _xml11);
            }
            if (termIdx < 0)
            {
                if (!_isSingleSegment)
                    return ReadStartElementMultiSegment(startConsumed);
                if (rem.Length > _options.MaxNameLength)
                    ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated start tag.");
                return false;
            }
            if (termIdx == 0) ThrowHelper.ThrowFormatException("Empty element name.");
            byte term = rem[termIdx];
            int extraConsume;
            Utf8XmlReaderState.ReaderPhase nextPhase;
            if (term == (byte)'>')
            {
                extraConsume = 1;
                nextPhase = Utf8XmlReaderState.ReaderPhase.Content;
            }
            else if (term == (byte)'/')
            {
                if (termIdx + 1 >= rem.Length)
                {
                    if (!_isSingleSegment)
                        return ReadStartElementMultiSegment(startConsumed);
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated empty element tag.");
                    return false;
                }
                if (rem[termIdx + 1] != (byte)'>') ThrowHelper.ThrowFormatException("Expected '>' after '/' in start tag.");
                extraConsume = 2;
                nextPhase = Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement;
            }
            else if (IsXmlSpaceAt(rem, termIdx, _xml11))
            {
                extraConsume = 0;
                nextPhase = Utf8XmlReaderState.ReaderPhase.InStartTag;
            }
            else
            {
                ThrowHelper.ThrowFormatException("Invalid character after element name.");
                return false;
            }
            ReadOnlySpan<byte> name = rem[..termIdx];
            int colonIndex;
            if (asciiValidated)
            {
                if (name.Length > _options.MaxNameLength)
                    ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                colonIndex = asciiColonIndex;
            }
            else
            {
                ValidateTagName(name, out colonIndex);
            }
            if (_elementStack.IsOffsetMode)
                _elementStack.PushOffset(_consumed + 1, name.Length, _buffer);
            else
                _elementStack.Push(name);
            _attributeNames.Clear();
            _attrCount = 0;
            _nsDeclCount = 0;
            _depth++;
            _docFlags |= FlagRootStarted | FlagAnyMarkupSeen;
            _tokenStartIndex = startConsumed;
            _tokenType = XmlTokenType.StartElement;
            _nameSpan = name;
            _nameColonIndex = colonIndex;
            _consumed += 1 + termIdx + extraConsume;
            _phase = nextPhase;
            return true;
        }
        return ReadStartElementMultiSegment(startConsumed);
    }

    private bool ReadStartElementMultiSegment(long startConsumed)
    {
        SequencePosition afterLtPos = _sequence.GetPosition(_consumed + 1, _currentPosition);
        var seqReader = new SequenceReader<byte>(_sequence.Slice(afterLtPos));
        bool foundTerm = ScanTokenNameEndSequence(ref seqReader, _xml11, _isFinalBlock, _options.MaxNameLength, out long nameLen, out byte term, out bool isXml11SpaceTerm, out bool needMoreStartTerm);
        if (!foundTerm)
        {
            if (needMoreStartTerm || !_isFinalBlock) return false;
            ThrowHelper.ThrowFormatException("Unterminated start tag.");
        }
        if (nameLen == 0) ThrowHelper.ThrowFormatException("Empty element name.");
        bool selfClosing = false;
        long advanceExtra = 0;
        if (!isXml11SpaceTerm && term == (byte)'>')
        {
            advanceExtra = 1;
        }
        else if (!isXml11SpaceTerm && term == (byte)'/')
        {
            if (!seqReader.TryRead(out byte gt))
            {
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated empty element tag.");
                return false;
            }
            if (gt != (byte)'>') ThrowHelper.ThrowFormatException("Expected '>' after '/' in start tag.");
            selfClosing = true;
            advanceExtra = 2;
        }
        else if (!isXml11SpaceTerm && !IsXmlSpace(term))
        {
            ThrowHelper.ThrowFormatException("Invalid character after element name.");
        }

        ReadOnlySequence<byte> nameSeq = _sequence.Slice(afterLtPos, nameLen);
        int colonIndex = ValidateAndPushStartNameSequence(nameSeq);

        _attributeNames.Clear();
        _attrCount = 0;
        _nsDeclCount = 0;
        _depth++;
        _docFlags |= FlagRootStarted | FlagAnyMarkupSeen;
        _tokenStartIndex = startConsumed;
        _tokenType = XmlTokenType.StartElement;
        _nameColonIndex = colonIndex;
        SetNameFromSequence(nameSeq);
        if (advanceExtra > 0)
            AdvanceToPosition(seqReader.Position, startConsumed + 1 + nameLen + advanceExtra);
        else
            AdvanceTo(startConsumed + 1 + nameLen);
        if (selfClosing)
        {
            _phase = Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement;
        }
        else if (term == (byte)'>')
        {
            _phase = Utf8XmlReaderState.ReaderPhase.Content;
        }
        else
        {
            _phase = Utf8XmlReaderState.ReaderPhase.InStartTag;
        }
        return true;
    }

    private bool ReadAttributeOrCloseStartTag()
    {
        if (!_isSingleSegment && _consumed >= _buffer.Length && !AdvanceToNextNonEmptySegment())
        {
            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated start tag.");
            return false;
        }
        if (_isSingleSegment || _consumed < _buffer.Length)
        {
            bool spanIsFinal = _isSingleSegment && _isFinalBlock;
            ReadOnlySpan<byte> rem = _buffer[_consumed..];
            int wsCount;
            if (!_xml11 && !rem.IsEmpty)
            {
                byte r0 = rem[0];
                if (r0 == (byte)'>')
                {
                    _consumed++;
                    _phase = Utf8XmlReaderState.ReaderPhase.Content;
                    _attributeNames.Clear();
                    return ReadContent();
                }
                if (r0 == (byte)'/' && rem.Length > 1 && rem[1] == (byte)'>')
                {
                    long slashStart = BytesConsumed;
                    _consumed += 2;
                    _attributeNames.Clear();
                    _phase = Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement;
                    return EmitPendingEmptyEndElement(slashStart);
                }
                if (r0 == (byte)' ' && rem.Length > 1 && !IsXmlSpace(rem[1]))
                {
                    wsCount = 1;
                }
                else
                {
                    wsCount = FindNonSpaceSpan(rem, _xml11, out _, out bool needMoreAttrWs);
                    if (needMoreAttrWs || wsCount < 0)
                    {
                        if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated start tag.");
                        return false;
                    }
                }
            }
            else
            {
                wsCount = FindNonSpaceSpan(rem, _xml11, out _, out bool needMoreAttrWs);
                if (needMoreAttrWs || wsCount < 0)
                {
                    if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated start tag.");
                    return false;
                }
            }
            byte first = rem[wsCount];
            if (first == (byte)'>')
            {
                _consumed += wsCount + 1;
                _phase = Utf8XmlReaderState.ReaderPhase.Content;
                _attributeNames.Clear();
                return ReadContent();
            }
            if (first == (byte)'/')
            {
                if (wsCount + 1 >= rem.Length)
                {
                    if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated empty element tag.");
                    return false;
                }
                if (rem[wsCount + 1] != (byte)'>') ThrowHelper.ThrowFormatException("Expected '>' after '/' in start tag.");
                long slashStart = BytesConsumed + wsCount;
                _consumed += wsCount + 2;
                _attributeNames.Clear();
                _phase = Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement;
                return EmitPendingEmptyEndElement(slashStart);
            }
            // Must have had whitespace separating from element name or previous attribute.
            if (wsCount == 0)
                ThrowHelper.ThrowFormatException("Whitespace is required before an attribute name.");
            int? maxNsDecls = _options.MaxNamespaceDeclarations;
            if (maxNsDecls is null && _attrCount >= _options.MaxAttributes)
                ThrowHelper.ThrowReaderAttributeQuotaExceeded();
            int pos = wsCount;
            ReadOnlySpan<byte> afterWs = rem[pos..];
            bool asciiValidated = false;
            int nameLen;
            int colonIndex = -1;
            int qAfterName = 0;
            int localColon = -1;
            int q = !_xml11 ? Utf8XmlLexical.ScanAsciiQName(afterWs, out localColon) : -1;
            if (q > 0 && q < afterWs.Length &&
                (afterWs[q] == (byte)'=' || IsXmlSpace(afterWs[q])))
            {
                asciiValidated = true;
                nameLen = q;
                colonIndex = localColon;
                qAfterName = pos + q;
            }
            else
            {
                nameLen = FindTokenNameEndSpan(afterWs, _xml11);
            }
            if (nameLen < 0)
            {
                if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                if (afterWs.Length > _options.MaxNameLength)
                    ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated attribute name.");
                return false;
            }
            if (nameLen == 0) ThrowHelper.ThrowFormatException("Invalid attribute name.");
            ReadOnlySpan<byte> attrName = afterWs[..nameLen];
            if (attrName.Length > _options.MaxNameLength)
                ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
            bool isSeparateNsDecl = false;
            if (maxNsDecls is int maxNs)
            {
                isSeparateNsDecl = IsNamespaceDeclarationName(attrName);
                if (isSeparateNsDecl)
                {
                    if (_nsDeclCount >= maxNs)
                        ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
                }
                else if (_attrCount >= _options.MaxAttributes)
                {
                    ThrowHelper.ThrowReaderAttributeQuotaExceeded();
                }
            }
            int valStart;
            byte quote;
            if (asciiValidated && rem[qAfterName] == (byte)'=' && qAfterName + 1 < rem.Length && rem[qAfterName + 1] is ((byte)'"' or (byte)'\''))
            {
                quote = rem[qAfterName + 1];
                valStart = qAfterName + 2;
            }
            else
            {
                int eqIdx = pos + nameLen;
                int eqWs = FindNonSpaceSpan(rem[eqIdx..], _xml11, out _, out bool needMoreEqWs);
                if (needMoreEqWs || eqWs < 0)
                {
                    if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Expected '=' after attribute name.");
                    return false;
                }
                eqIdx += eqWs;
                if (rem[eqIdx] != (byte)'=') ThrowHelper.ThrowFormatException("Expected '=' after attribute name.");
                int qIdx = eqIdx + 1;
                int qWs = FindNonSpaceSpan(rem[qIdx..], _xml11, out _, out bool needMoreQWs);
                if (needMoreQWs || qWs < 0)
                {
                    if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Expected quote for attribute value.");
                    return false;
                }
                qIdx += qWs;
                quote = rem[qIdx];
                if (quote is not ((byte)'"' or (byte)'\''))
                    ThrowHelper.ThrowFormatException("Attribute value must be quoted.");
                valStart = qIdx + 1;
            }
            ReadOnlySpan<byte> afterQuote = rem[valStart..];
            XmlTokenScan plainAttr = _xml11
                ? (quote == (byte)'"' ? XmlTokenScan.DoubleQuoted11 : XmlTokenScan.SingleQuoted11)
                : (quote == (byte)'"' ? XmlTokenScan.DoubleQuoted : XmlTokenScan.SingleQuoted);
            int scan = 0;
            bool escaped = false;
            while (true)
            {
                int nextSpecial = plainAttr.IndexOfSpecial(afterQuote[scan..], ref escaped);
                if (nextSpecial < 0)
                {
                    if (!_isSingleSegment) return ReadAttributeOrCloseStartTagMultiSegment();
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated attribute value.");
                    return false;
                }
                scan += nextSpecial;
                byte ch = afterQuote[scan];
                if (ch == quote) break;
                if (ch == (byte)'<') ThrowHelper.ThrowFormatException("Attribute value cannot contain '<'.");
                if (ch == (byte)'&')
                {
                    escaped = true;
                    if (!ValidateReferenceInSpan(afterQuote, ref scan, spanIsFinal, _xml11, out bool needMore))
                    {
                        if (needMore)
                            return !_isSingleSegment && ReadAttributeOrCloseStartTagMultiSegment();
                        ThrowHelper.ThrowFormatException("Invalid entity or character reference in attribute value.");
                    }
                    continue;
                }
                if (ch is (byte)'\t' or (byte)'\n' or (byte)'\r')
                {
                    escaped = true;
                    scan++;
                    continue;
                }
                if (ch < 0x80)
                    ThrowHelper.ThrowFormatException("Invalid XML character in attribute value.");
                if (!ValidateUtf8ScalarInSpan(afterQuote, ref scan, spanIsFinal, _xml11, out bool isLineEnd, out bool needMoreUtf8))
                {
                    if (needMoreUtf8)
                        return !_isSingleSegment && ReadAttributeOrCloseStartTagMultiSegment();
                    ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in attribute value.");
                }
                if (isLineEnd) escaped = true;
            }
            if (!asciiValidated)
                ValidateTagName(attrName, out colonIndex);
            if (isSeparateNsDecl)
            {
                if (_nsDeclCount >= maxNsDecls!.Value)
                    ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
            }
            else if (_attrCount >= _options.MaxAttributes)
            {
                ThrowHelper.ThrowReaderAttributeQuotaExceeded();
            }
            if (!_attributeNames.TryAdd(attrName))
                ThrowHelper.ThrowFormatException("Duplicate attribute name.");
            if (isSeparateNsDecl)
                _nsDeclCount++;
            else
                _attrCount++;

            _tokenStartIndex = BytesConsumed + pos;
            _tokenType = XmlTokenType.Attribute;
            _nameSpan = attrName;
            _nameColonIndex = colonIndex;
            _valueSpan = afterQuote[..scan];
            _valueIsEscaped = escaped;
            _consumed += valStart + scan + 1;
            return true;
        }
        return ReadAttributeOrCloseStartTagMultiSegment();
    }

    private bool ReadAttributeOrCloseStartTagMultiSegment()
    {
        long startConsumed = BytesConsumed;
        SequencePosition startPos = CurrentBufferPosition;
        var seqReader = new SequenceReader<byte>(_sequence.Slice(startPos));
        long wsCount = 0;
        byte first = 0;
        bool hasFirst = false;
        SequencePosition nameStartPos = startPos;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            int nonWs = XmlByteScan.IndexOfNonSpace(span);
            if (nonWs < 0)
            {
                wsCount += span.Length;
                seqReader.Advance(span.Length);
                continue;
            }
            if (nonWs > 0)
            {
                wsCount += nonWs;
                seqReader.Advance(nonWs);
            }
            if (_xml11)
            {
                if (TryConsumeXml11LineEndSequence(ref seqReader, _isFinalBlock, out int xml11WsLen, out bool needMoreXml11Ws))
                {
                    wsCount += xml11WsLen;
                    continue;
                }
                if (needMoreXml11Ws)
                {
                    return false;
                }
            }
            nameStartPos = seqReader.Position;
            seqReader.TryRead(out first);
            hasFirst = true;
            break;
        }
        if (!hasFirst)
        {
            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated start tag.");
            return false;
        }
        if (first == (byte)'>')
        {
            AdvanceToPosition(seqReader.Position, startConsumed + wsCount + 1);
            _phase = Utf8XmlReaderState.ReaderPhase.Content;
            _attributeNames.Clear();
            return ReadContent();
        }
        if (first == (byte)'/')
        {
            if (!seqReader.TryRead(out byte gt))
            {
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated empty element tag.");
                return false;
            }
            if (gt != (byte)'>') ThrowHelper.ThrowFormatException("Expected '>' after '/' in start tag.");
            AdvanceToPosition(seqReader.Position, startConsumed + wsCount + 2);
            _attributeNames.Clear();
            _phase = Utf8XmlReaderState.ReaderPhase.PendingEmptyEndElement;
            return EmitPendingEmptyEndElement(startConsumed + wsCount);
        }
        if (wsCount == 0)
            ThrowHelper.ThrowFormatException("Whitespace is required before an attribute name.");
        int? maxNsDecls = _options.MaxNamespaceDeclarations;
        if (maxNsDecls is null && _attrCount >= _options.MaxAttributes)
            ThrowHelper.ThrowReaderAttributeQuotaExceeded();

        // Read attribute name starting at 'first' (which was already read).
        if (first is (byte)'=' or (byte)'?') ThrowHelper.ThrowFormatException("Invalid attribute name.");
        bool foundAfterName = ScanTokenNameEndSequence(ref seqReader, _xml11, _isFinalBlock, _options.MaxNameLength - 1, out long restNameLen, out byte afterName, out bool isXml11AttrSpace, out bool needMoreAttrTerm);
        long nameLen = 1 + restNameLen;
        if (!foundAfterName)
        {
            if (needMoreAttrTerm || !_isFinalBlock) return false;
            ThrowHelper.ThrowFormatException("Unterminated attribute name.");
        }
        ReadOnlySequence<byte> nameSeq = _sequence.Slice(nameStartPos, nameLen);
        bool isSeparateNsDecl = false;
        if (maxNsDecls is int maxNs)
        {
            isSeparateNsDecl = IsNamespaceDeclarationName(nameSeq);
            if (isSeparateNsDecl)
            {
                if (_nsDeclCount >= maxNs)
                    ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
            }
            else if (_attrCount >= _options.MaxAttributes)
            {
                ThrowHelper.ThrowReaderAttributeQuotaExceeded();
            }
        }
        // Skip optional whitespace before '='.
        if (isXml11AttrSpace || IsXmlSpace(afterName))
        {
            if (!SkipXmlSpaceAndRead(ref seqReader, _xml11, _isFinalBlock, out afterName, out bool needMoreEq))
            {
                if (needMoreEq || !_isFinalBlock) return false;
                ThrowHelper.ThrowFormatException("Expected '=' after attribute name.");
            }
        }
        if (afterName != (byte)'=') ThrowHelper.ThrowFormatException("Expected '=' after attribute name.");
        if (!SkipXmlSpaceAndRead(ref seqReader, _xml11, _isFinalBlock, out byte quote, out bool needMoreQuote))
        {
            if (needMoreQuote || !_isFinalBlock) return false;
            ThrowHelper.ThrowFormatException("Expected quote for attribute value.");
        }
        if (quote is not ((byte)'"' or (byte)'\''))
            ThrowHelper.ThrowFormatException("Attribute value must be quoted.");

        SequencePosition valStartPos = seqReader.Position;
        bool escaped = false;
        long valLen = 0;
        bool closed = false;
        XmlTokenScan plainAttr = _xml11
            ? (quote == (byte)'"' ? XmlTokenScan.DoubleQuoted11 : XmlTokenScan.SingleQuoted11)
            : (quote == (byte)'"' ? XmlTokenScan.DoubleQuoted : XmlTokenScan.SingleQuoted);
        while (plainAttr.TryReadNext(ref seqReader, ref valLen, ref escaped, out byte ch))
        {
            if (ch == quote)
            {
                closed = true;
                break;
            }
            if (ch == (byte)'<') ThrowHelper.ThrowFormatException("Attribute value cannot contain '<'.");
            if (ch == (byte)'&')
            {
                escaped = true;
                long refBytes = ValidateReferenceInSequence(ref seqReader, _isFinalBlock, _xml11, out bool needMore);
                if (refBytes < 0)
                {
                    if (needMore) return false;
                    ThrowHelper.ThrowFormatException("Invalid entity or character reference in attribute value.");
                }
                valLen += 1 + refBytes;
                continue;
            }
            if (ch is (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                escaped = true;
                valLen++;
                continue;
            }
            if (ch < 0x80)
            {
                if (!Utf8XmlPrimitives.IsLegalXmlByte(ch, _xml11)) ThrowHelper.ThrowFormatException("Invalid XML character in attribute value.");
                valLen++;
                continue;
            }
            int scalarExtra = ValidateUtf8ScalarInSequence(ch, ref seqReader, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMoreUtf8);
            if (scalarExtra < 0)
            {
                if (needMoreUtf8) return false;
                ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in attribute value.");
            }
            if (isLineEnd) escaped = true;
            valLen += 1 + scalarExtra;
        }
        if (!closed)
        {
            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated attribute value.");
            return false;
        }

        int colonIndex = ValidateAndPushAttributeNameSequence(nameSeq, isSeparateNsDecl);
        if (isSeparateNsDecl)
            _nsDeclCount++;
        else
            _attrCount++;

        ReadOnlySequence<byte> valSeq = _sequence.Slice(valStartPos, valLen);
        AdvanceToPosition(seqReader.Position, startConsumed + seqReader.Consumed);
        _tokenStartIndex = startConsumed + wsCount;
        _tokenType = XmlTokenType.Attribute;
        _nameColonIndex = colonIndex;
        SetNameFromSequence(nameSeq);
        SetValueFromSequence(valSeq);
        _valueIsEscaped = escaped;
        return true;
    }

    private bool ReadEndElement()
    {
        if (_depth == 0) ThrowHelper.ThrowFormatException("Unexpected end tag outside any element.");
        long startConsumed = BytesConsumed;
        if (_isSingleSegment || _consumed + 2 < _buffer.Length)
        {
            ReadOnlySpan<byte> rem = _buffer[(_consumed + 2)..];
            ReadOnlySpan<byte> expected = _elementStack.TopSpan(_buffer);
            int expectedLen = expected.Length;
            if (rem.Length > expectedLen && rem[expectedLen] == (byte)'>' && rem[..expectedLen].SequenceEqual(expected))
            {
                ReadOnlySpan<byte> matchedName = rem[..expectedLen];
                _elementStack.Pop();
                _depth--;
                if (_depth == 0) _docFlags |= FlagRootClosed;
                _tokenStartIndex = startConsumed;
                _tokenType = XmlTokenType.EndElement;
                _nameSpan = matchedName;
                _nameColonIndex = matchedName.IndexOf((byte)':');
                _consumed += 2 + expectedLen + 1;
                return true;
            }
            int gtIdx = rem.IndexOf((byte)'>');
            if (gtIdx < 0)
            {
                if (!_isSingleSegment)
                    return ReadEndElementMultiSegment(startConsumed);
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated end tag.");
                return false;
            }
            ReadOnlySpan<byte> name = TrimEndXmlSpaceSpan(rem[..gtIdx], _xml11);
            if (name.IsEmpty) ThrowHelper.ThrowFormatException("Empty end tag name.");
            if (!_elementStack.TopEquals(name, _buffer))
                ThrowHelper.ThrowFormatException("Mismatched end tag name.");
            _elementStack.Pop();
            _depth--;
            if (_depth == 0) _docFlags |= FlagRootClosed;
            _tokenStartIndex = startConsumed;
            _tokenType = XmlTokenType.EndElement;
            _nameSpan = name;
            _nameColonIndex = name.IndexOf((byte)':');
            _consumed += 2 + gtIdx + 1;
            return true;
        }
        return ReadEndElementMultiSegment(startConsumed);
    }

    private bool ReadEndElementMultiSegment(long startConsumed)
    {
        SequencePosition afterSlashPos = _sequence.GetPosition(_consumed + 2, _currentPosition);
        var seqReader = new SequenceReader<byte>(_sequence.Slice(afterSlashPos));
        long nameLen = 0;
        bool inTrailingWs = false;
        bool foundGt = false;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            if (!inTrailingWs)
            {
                int stop = XmlByteScan.IndexOfTokenNameEnd(span);
                int limit = stop < 0 ? span.Length : stop;
                if (_xml11)
                {
                    int xml11Idx = FindXml11LineEndLead(span[..limit]);
                    if (xml11Idx >= 0)
                    {
                        nameLen += xml11Idx;
                        seqReader.Advance(xml11Idx);
                        if (TryConsumeXml11LineEndSequence(ref seqReader, _isFinalBlock, out _, out bool needMoreEndWs))
                        {
                            inTrailingWs = true;
                            continue;
                        }
                        if (needMoreEndWs) return false;
                        // Not NEL/LS; consume lead byte as part of name.
                        nameLen++;
                        seqReader.Advance(1);
                        continue;
                    }
                }
                if (stop < 0)
                {
                    nameLen += span.Length;
                    seqReader.Advance(span.Length);
                    continue;
                }
                byte ch = span[stop];
                if (ch == (byte)'>')
                {
                    nameLen += stop;
                    seqReader.Advance(stop + 1);
                    foundGt = true;
                    break;
                }
                if (IsXmlSpace(ch))
                {
                    nameLen += stop;
                    inTrailingWs = true;
                    seqReader.Advance(stop + 1);
                    continue;
                }
                // Non-space punctuation ('/', '=', '?') inside an end tag stays part of name so TopEquals rejects it identically.
                nameLen += stop + 1;
                seqReader.Advance(stop + 1);
            }
            else
            {
                int nonWs = XmlByteScan.IndexOfNonSpace(span);
                if (nonWs < 0)
                {
                    seqReader.Advance(span.Length);
                    continue;
                }
                if (nonWs > 0) seqReader.Advance(nonWs);
                if (_xml11)
                {
                    if (TryConsumeXml11LineEndSequence(ref seqReader, _isFinalBlock, out _, out bool needMoreEndTrail))
                        continue;
                    if (needMoreEndTrail)
                        return false;
                }
                if (!seqReader.TryRead(out byte gtByte))
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated end tag.");
                    return false;
                }
                if (gtByte != (byte)'>')
                    ThrowHelper.ThrowFormatException("Invalid whitespace inside end tag name.");
                foundGt = true;
                break;
            }
        }
        if (!foundGt)
        {
            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated end tag.");
            return false;
        }
        if (nameLen == 0) ThrowHelper.ThrowFormatException("Empty end tag name.");
        ReadOnlySequence<byte> nameSeq = _sequence.Slice(afterSlashPos, nameLen);
        if (nameSeq.IsSingleSegment)
        {
            if (!_elementStack.TopEquals(nameSeq.FirstSpan, _buffer))
                ThrowHelper.ThrowFormatException("Mismatched end tag name.");
            _nameColonIndex = nameSeq.FirstSpan.IndexOf((byte)':');
        }
        else
        {
            if (nameLen > _options.MaxNameLength) ThrowHelper.ThrowFormatException("Mismatched end tag name.");
            int iLen = (int)nameLen;
            if (iLen <= 256)
            {
                StackBuffer256<byte> tmpStorage = default;
                Span<byte> tmp = tmpStorage.AsSpan(iLen);
                nameSeq.CopyTo(tmp);
                if (!_elementStack.TopEquals(tmp, _buffer))
                    ThrowHelper.ThrowFormatException("Mismatched end tag name.");
                _nameColonIndex = tmp.IndexOf((byte)':');
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(iLen);
                try
                {
                    Span<byte> tmp = rented.AsSpan(0, iLen);
                    nameSeq.CopyTo(tmp);
                    if (!_elementStack.TopEquals(tmp, _buffer))
                        ThrowHelper.ThrowFormatException("Mismatched end tag name.");
                    _nameColonIndex = tmp.IndexOf((byte)':');
                }
                finally
                {
                    ZeroingArrayPool.Return(rented);
                }
            }
        }
        _elementStack.Pop();
        _depth--;
        if (_depth == 0) _docFlags |= FlagRootClosed;
        AdvanceToPosition(seqReader.Position, startConsumed + 2 + seqReader.Consumed);
        _tokenStartIndex = startConsumed;
        _tokenType = XmlTokenType.EndElement;
        SetNameFromSequence(nameSeq);
        return true;
    }

    private bool ReadText()
    {
        if (_isSingleSegment || _consumed < _buffer.Length)
        {
            bool spanIsFinal = _isSingleSegment && _isFinalBlock;
            ReadOnlySpan<byte> rem = _buffer[_consumed..];
            int scan = 0;
            bool escaped = false;
            int safeEnd = 0;
            bool hitLt = false;
            XmlTokenScan textScan = _xml11 ? XmlTokenScan.Text11 : XmlTokenScan.Text;
            while (scan < rem.Length)
            {
                int nextSpecial = textScan.IndexOfSpecial(rem[scan..], ref escaped);
                if (nextSpecial < 0)
                {
                    scan = rem.Length;
                    safeEnd = scan;
                    break;
                }
                scan += nextSpecial;
                byte ch = rem[scan];
                if (ch == (byte)'<')
                {
                    safeEnd = scan;
                    hitLt = true;
                    break;
                }
                if (ch == (byte)'&')
                {
                    int refStart = scan;
                    if (!ValidateReferenceInSpan(rem, ref scan, spanIsFinal, _xml11, out bool needMore))
                    {
                        if (needMore)
                        {
                            safeEnd = refStart;
                            break;
                        }
                        ThrowHelper.ThrowFormatException("Invalid entity or character reference in text.");
                    }
                    escaped = true;
                    safeEnd = scan;
                    continue;
                }
                if (ch == (byte)'\r')
                {
                    if (!spanIsFinal && (scan + 1 >= rem.Length || (_xml11 && rem[scan + 1] == 0xC2 && scan + 2 >= rem.Length)))
                    {
                        safeEnd = scan;
                        break;
                    }
                    escaped = true;
                    scan++;
                    safeEnd = scan;
                    continue;
                }
                if (ch == (byte)']')
                {
                    if (scan + 2 < rem.Length)
                    {
                        if (rem[scan + 1] == (byte)']' && rem[scan + 2] == (byte)'>')
                            ThrowHelper.ThrowFormatException("Text content cannot contain ']]>'.");
                        scan++;
                        safeEnd = scan;
                        continue;
                    }
                    if (!spanIsFinal)
                    {
                        safeEnd = scan;
                        break;
                    }
                    scan++;
                    safeEnd = scan;
                    continue;
                }
                if (ch < 0x80)
                    ThrowHelper.ThrowFormatException("Invalid XML character in text.");
                int utf8Start = scan;
                if (!ValidateUtf8ScalarInSpan(rem, ref scan, spanIsFinal, _xml11, out bool isLineEnd, out bool needMoreUtf8))
                {
                    if (needMoreUtf8)
                    {
                        safeEnd = utf8Start;
                        break;
                    }
                    ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in text.");
                }
                if (isLineEnd) escaped = true;
                safeEnd = scan;
            }
            if (_isSingleSegment || hitLt)
            {
                if (safeEnd == 0) return false;
                ReadOnlySpan<byte> text = rem[..safeEnd];
                _tokenStartIndex = BytesConsumed;
                _consumed += safeEnd;
                _tokenType = XmlTokenType.Text;
                _valueSpan = text;
                _valueIsEscaped = escaped;
                return true;
            }
        }
        return ReadTextMultiSegment();
    }

    private bool ReadTextMultiSegment()
    {
        long startConsumed = BytesConsumed;
        SequencePosition startPos = CurrentBufferPosition;
        var seqReader = new SequenceReader<byte>(_sequence.Slice(startPos));
        long safeLen = 0;
        bool escaped = false;
        XmlTokenScan textScan = _xml11 ? XmlTokenScan.Text11 : XmlTokenScan.Text;
        while (textScan.TryReadNext(ref seqReader, ref safeLen, ref escaped, out byte ch))
        {
            if (ch == (byte)'<') break;
            if (ch == (byte)'&')
            {
                long refBytes = ValidateReferenceInSequence(ref seqReader, _isFinalBlock, _xml11, out bool needMore);
                if (refBytes < 0)
                {
                    if (needMore) break;
                    ThrowHelper.ThrowFormatException("Invalid entity or character reference in text.");
                }
                escaped = true;
                safeLen += 1 + refBytes;
                continue;
            }
            if (ch == (byte)'\r')
            {
                if (!_isFinalBlock && (seqReader.End || (_xml11 && seqReader.Remaining == 1 && seqReader.TryPeek(out byte nextB) && nextB == 0xC2))) break;
                escaped = true;
                safeLen++;
                continue;
            }
            if (ch == (byte)']')
            {
                long rem = seqReader.Remaining;
                if (rem >= 2)
                {
                    var look = seqReader;
                    look.TryRead(out byte b1);
                    look.TryRead(out byte b2);
                    if (b1 == (byte)']' && b2 == (byte)'>')
                        ThrowHelper.ThrowFormatException("Text content cannot contain ']]>'.");
                    safeLen++;
                    continue;
                }
                if (!_isFinalBlock) break;
                safeLen++;
                continue;
            }
            if (ch < 0x80)
            {
                if (!Utf8XmlPrimitives.IsLegalXmlByte(ch, _xml11))
                    ThrowHelper.ThrowFormatException("Invalid XML character in text.");
                safeLen++;
                continue;
            }
            int scalarExtra = ValidateUtf8ScalarInSequence(ch, ref seqReader, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMoreUtf8);
            if (scalarExtra < 0)
            {
                if (needMoreUtf8) break;
                ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in text.");
            }
            if (isLineEnd) escaped = true;
            safeLen += 1 + scalarExtra;
        }
        if (safeLen == 0) return false;
        ReadOnlySequence<byte> slice = _sequence.Slice(startPos, safeLen);
        AdvanceTo(startConsumed + safeLen);
        _tokenStartIndex = startConsumed;
        _tokenType = XmlTokenType.Text;
        _valueIsEscaped = escaped;
        SetValueFromSequence(slice);
        return true;
    }

    private bool ReadBangMarkup()
    {
        if (!EnsureAtLeast(4, out bool eof))
        {
            if (eof) ThrowHelper.ThrowFormatException("Unexpected end of XML inside '<!' markup.");
            return false;
        }
        byte b2 = PeekByteAt(2);
        byte b3 = PeekByteAt(3);
        if (b2 == (byte)'-' && b3 == (byte)'-')
            return ReadComment();
        if (b2 == (byte)'[')
            return ReadCData();
        if (b2 == (byte)'D')
        {
            if (!EnsureAtLeast(9, out bool eofDoc))
            {
                if (eofDoc) ThrowHelper.ThrowFormatException("Invalid markup starting with '<!D'.");
                return false;
            }
            if (MatchesLiteralAt(2, "DOCTYPE"u8))
                ThrowHelper.ThrowReaderDtdProhibited();
        }
        ThrowHelper.ThrowFormatException("Unsupported or invalid '<!' markup construct.");
        return false;
    }

    private bool ReadComment()
    {
        long startConsumed = BytesConsumed;
        if (_isSingleSegment)
        {
            ReadOnlySpan<byte> rem = _buffer[(_consumed + 4)..];
            int scan = 0;
            bool hasCr = false;
            XmlTokenScan commentScan = _xml11 ? XmlTokenScan.Comment11 : XmlTokenScan.Comment;
            while (true)
            {
                int nextSpecial = commentScan.IndexOfSpecial(rem[scan..], ref hasCr);
                if (nextSpecial < 0)
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
                    return false;
                }
                scan += nextSpecial;
                byte ch = rem[scan];
                if (ch == (byte)'-')
                {
                    if (scan + 1 >= rem.Length)
                    {
                        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
                        return false;
                    }
                    if (rem[scan + 1] == (byte)'-')
                    {
                        if (scan + 2 >= rem.Length)
                        {
                            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
                            return false;
                        }
                        if (rem[scan + 2] != (byte)'>')
                            ThrowHelper.ThrowFormatException("XML comments cannot contain '--'.");
                        _docFlags |= FlagAnyMarkupSeen;
                        _tokenStartIndex = startConsumed;
                        _tokenType = XmlTokenType.Comment;
                        _valueSpan = rem[..scan];
                        _valueIsEscaped = hasCr;
                        _consumed += 4 + scan + 3;
                        return true;
                    }
                    scan++;
                    continue;
                }
                if (ch == (byte)'\r') { hasCr = true; scan++; continue; }
                if (ch < 0x80) ThrowHelper.ThrowFormatException("Invalid XML character in comment.");
                if (!ValidateUtf8ScalarInSpan(rem, ref scan, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore))
                {
                    if (needMore) return false;
                    ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in comment.");
                }
                if (isLineEnd) hasCr = true;
            }
        }
        return ReadCommentMultiSegment(startConsumed);
    }

    private bool ReadCommentMultiSegment(long startConsumed)
    {
        SequencePosition contentPos = _sequence.GetPosition(_consumed + 4, _currentPosition);
        var seqReader = new SequenceReader<byte>(_sequence.Slice(contentPos));
        long contentLen = 0;
        bool hasCr = false;
        XmlTokenScan commentScan = _xml11 ? XmlTokenScan.Comment11 : XmlTokenScan.Comment;
        while (commentScan.TryReadNext(ref seqReader, ref contentLen, ref hasCr, out byte ch))
        {
            if (ch == (byte)'-')
            {
                if (!seqReader.TryPeek(out byte next))
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
                    return false;
                }
                if (next == (byte)'-')
                {
                    seqReader.Advance(1);
                    if (!seqReader.TryRead(out byte gt))
                    {
                        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
                        return false;
                    }
                    if (gt != (byte)'>') ThrowHelper.ThrowFormatException("XML comments cannot contain '--'.");
                    ReadOnlySequence<byte> slice = _sequence.Slice(contentPos, contentLen);
                    AdvanceToPosition(seqReader.Position, startConsumed + 4 + contentLen + 3);
                    _docFlags |= FlagAnyMarkupSeen;
                    _tokenStartIndex = startConsumed;
                    _tokenType = XmlTokenType.Comment;
                    _valueIsEscaped = hasCr;
                    SetValueFromSequence(slice);
                    return true;
                }
                contentLen++;
                continue;
            }
            if (ch == (byte)'\r') { hasCr = true; contentLen++; continue; }
            if (ch < 0x80)
            {
                if (!Utf8XmlPrimitives.IsLegalXmlByte(ch, _xml11))
                    ThrowHelper.ThrowFormatException("Invalid XML character in comment.");
                contentLen++;
                continue;
            }
            int extra = ValidateUtf8ScalarInSequence(ch, ref seqReader, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore);
            if (extra < 0)
            {
                if (needMore) return false;
                ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in comment.");
            }
            if (isLineEnd) hasCr = true;
            contentLen += 1 + extra;
        }
        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated XML comment.");
        return false;
    }

    private bool ReadCData()
    {
        if (_depth == 0 && !_options.FragmentMode) ThrowHelper.ThrowFormatException("CDATA section is not allowed outside the root element.");
        if (!EnsureAtLeast(9, out bool eof))
        {
            if (eof) ThrowHelper.ThrowFormatException("Unterminated CDATA section.");
            return false;
        }
        if (!MatchesLiteralAt(2, "[CDATA["u8))
            ThrowHelper.ThrowFormatException("Invalid markup starting with '<!['.");

        long startConsumed = BytesConsumed;
        if (_isSingleSegment)
        {
            ReadOnlySpan<byte> rem = _buffer[(_consumed + 9)..];
            int scan = 0;
            bool hasCr = false;
            XmlTokenScan cdataScan = _xml11 ? XmlTokenScan.CData11 : XmlTokenScan.CData;
            while (true)
            {
                int nextSpecial = cdataScan.IndexOfSpecial(rem[scan..], ref hasCr);
                if (nextSpecial < 0)
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated CDATA section.");
                    return false;
                }
                scan += nextSpecial;
                byte ch = rem[scan];
                if (ch == (byte)']')
                {
                    if (scan + 2 >= rem.Length)
                    {
                        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated CDATA section.");
                        return false;
                    }
                    if (rem[scan + 1] == (byte)']' && rem[scan + 2] == (byte)'>')
                    {
                        _tokenStartIndex = startConsumed;
                        _tokenType = XmlTokenType.CData;
                        _valueSpan = rem[..scan];
                        _valueIsEscaped = hasCr;
                        _consumed += 9 + scan + 3;
                        return true;
                    }
                    scan++;
                    continue;
                }
                if (ch == (byte)'\r') { hasCr = true; scan++; continue; }
                if (ch < 0x80) ThrowHelper.ThrowFormatException("Invalid XML character in CDATA section.");
                if (!ValidateUtf8ScalarInSpan(rem, ref scan, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore))
                {
                    if (needMore) return false;
                    ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in CDATA section.");
                }
                if (isLineEnd) hasCr = true;
            }
        }
        return ReadCDataMultiSegment(startConsumed);
    }

    private bool ReadCDataMultiSegment(long startConsumed)
    {
        SequencePosition contentPos = _sequence.GetPosition(_consumed + 9, _currentPosition);
        var seqReader = new SequenceReader<byte>(_sequence.Slice(contentPos));
        long contentLen = 0;
        bool hasCr = false;
        XmlTokenScan cdataScan = _xml11 ? XmlTokenScan.CData11 : XmlTokenScan.CData;
        while (cdataScan.TryReadNext(ref seqReader, ref contentLen, ref hasCr, out byte ch))
        {
            if (ch == (byte)']')
            {
                if (seqReader.Remaining < 2)
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated CDATA section.");
                    return false;
                }
                var look = seqReader;
                look.TryRead(out byte b1);
                look.TryRead(out byte b2);
                if (b1 == (byte)']' && b2 == (byte)'>')
                {
                    ReadOnlySequence<byte> slice = _sequence.Slice(contentPos, contentLen);
                    AdvanceToPosition(look.Position, startConsumed + 9 + contentLen + 3);
                    _tokenStartIndex = startConsumed;
                    _tokenType = XmlTokenType.CData;
                    _valueIsEscaped = hasCr;
                    SetValueFromSequence(slice);
                    return true;
                }
                contentLen++;
                continue;
            }
            if (ch == (byte)'\r') { hasCr = true; contentLen++; continue; }
            if (ch < 0x80)
            {
                if (!Utf8XmlPrimitives.IsLegalXmlByte(ch, _xml11))
                    ThrowHelper.ThrowFormatException("Invalid XML character in CDATA section.");
                contentLen++;
                continue;
            }
            int extra = ValidateUtf8ScalarInSequence(ch, ref seqReader, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore);
            if (extra < 0)
            {
                if (needMore) return false;
                ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in CDATA section.");
            }
            if (isLineEnd) hasCr = true;
            contentLen += 1 + extra;
        }
        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated CDATA section.");
        return false;
    }

    private bool ReadProcessingInstructionOrDeclaration()
    {
        long startConsumed = BytesConsumed;
        if (_isSingleSegment)
        {
            ReadOnlySpan<byte> rem = _buffer[(_consumed + 2)..];
            int targetEnd = FindTokenNameEndSpan(rem, _xml11);
            if (targetEnd < 0)
            {
                if (rem.Length > _options.MaxNameLength)
                    ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                return false;
            }
            if (targetEnd == 0) ThrowHelper.ThrowFormatException("Empty processing instruction target.");
            ReadOnlySpan<byte> target = rem[..targetEnd];
            if (target.Length > _options.MaxNameLength)
                ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
            if (!XmlNameCharacters.IsUtf8NCName(target, _fourthEdition))
                ThrowHelper.ThrowFormatException("Invalid processing instruction target.");

            bool isXmlDecl = Ascii.EqualsIgnoreCase(target, "xml"u8);
            if (isXmlDecl)
            {
                if (_options.FragmentMode)
                    ThrowHelper.ThrowFormatException("XML declaration is not permitted in fragment mode.");
                if (!target.SequenceEqual("xml"u8) || (_docFlags & (FlagAnyMarkupSeen | FlagAnyContentSeen)) != 0 || _depth != 0)
                    ThrowHelper.ThrowFormatException("XML declaration must appear only at the start of the document with lowercase 'xml'.");
            }
            else if (!_options.FragmentMode && (_docFlags & FlagAnyMarkupSeen) == 0 && (_xml11 || RequiresLeadingXmlDeclaration(_options.DeclarationMode)))
            {
                ThrowHelper.ThrowFormatException(_xml11
                    ? "XML 1.1 requires an explicit leading XML declaration with version='1.1'."
                    : "This byte signature requires an explicit encoding declaration.");
            }

            int pos = targetEnd;
            int dataStart;
            if (rem[pos] == (byte)'?')
            {
                if (pos + 1 >= rem.Length)
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                    return false;
                }
                if (rem[pos + 1] != (byte)'>') ThrowHelper.ThrowFormatException("Expected '?>' to close processing instruction.");
                if (isXmlDecl) ThrowHelper.ThrowFormatException("XML declaration requires a version pseudo-attribute.");
                _docFlags |= FlagAnyMarkupSeen;
                _tokenStartIndex = startConsumed;
                _tokenType = XmlTokenType.ProcessingInstruction;
                _nameSpan = target;
                _valueSpan = default;
                _consumed += 2 + pos + 2;
                return true;
            }
            if (!IsXmlSpaceAt(rem, pos, _xml11 && !isXmlDecl))
                ThrowHelper.ThrowFormatException("Whitespace is required after processing instruction target.");
            int piWs = FindNonSpaceSpan(rem[pos..], _xml11 && !isXmlDecl, out _, out bool needMorePiWs);
            if (needMorePiWs || piWs < 0)
            {
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                return false;
            }
            pos += piWs;
            dataStart = pos;
            bool hasCr = false;
            int scan = dataStart;
            XmlTokenScan piScan = _xml11 ? XmlTokenScan.ProcessingInstruction11 : XmlTokenScan.ProcessingInstruction;
            while (true)
            {
                int nextSpecial = piScan.IndexOfSpecial(rem[scan..], ref hasCr);
                if (nextSpecial < 0)
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                    return false;
                }
                scan += nextSpecial;
                byte ch = rem[scan];
                if (ch == (byte)'?')
                {
                    if (scan + 1 >= rem.Length)
                    {
                        if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                        return false;
                    }
                    if (rem[scan + 1] == (byte)'>')
                    {
                        ReadOnlySpan<byte> data = rem[dataStart..scan];
                        if (isXmlDecl) ValidateXmlDeclarationData(data, _fourthEdition, _xml11, _options.DeclarationMode);
                        _docFlags |= FlagAnyMarkupSeen;
                        _tokenStartIndex = startConsumed;
                        _tokenType = isXmlDecl ? XmlTokenType.XmlDeclaration : XmlTokenType.ProcessingInstruction;
                        _nameSpan = target;
                        _valueSpan = data;
                        _valueIsEscaped = hasCr;
                        _consumed += 2 + scan + 2;
                        return true;
                    }
                    scan++;
                    continue;
                }
                if (ch == (byte)'\r') { hasCr = true; scan++; continue; }
                if (ch < 0x80) ThrowHelper.ThrowFormatException("Invalid XML character in processing instruction.");
                if (!ValidateUtf8ScalarInSpan(rem, ref scan, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore))
                {
                    if (needMore) return false;
                    ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in processing instruction.");
                }
                if (isLineEnd)
                {
                    if (isXmlDecl) ThrowHelper.ThrowFormatException("NEL and LS are not permitted inside the XML declaration.");
                    hasCr = true;
                }
            }
        }
        return ReadProcessingInstructionOrDeclarationMultiSegment(startConsumed);
    }

    private bool ReadProcessingInstructionOrDeclarationMultiSegment(long startConsumed)
    {
        SequencePosition afterQPos = _sequence.GetPosition(_consumed + 2, _currentPosition);
        var seqReader = new SequenceReader<byte>(_sequence.Slice(afterQPos));
        bool foundTerm = ScanTokenNameEndSequence(ref seqReader, _xml11, _isFinalBlock, _options.MaxNameLength, out long targetLen, out byte term, out bool isXml11PiSpace, out bool needMorePiTerm);
        if (!foundTerm)
        {
            if (needMorePiTerm || !_isFinalBlock) return false;
            ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
        }
        if (targetLen == 0) ThrowHelper.ThrowFormatException("Empty processing instruction target.");
        ReadOnlySequence<byte> targetSeq = _sequence.Slice(afterQPos, targetLen);
        StackBuffer4<byte> targetStorage = default;
        Span<byte> targetBuf = targetStorage.AsSpan(3);
        bool isXmlDecl = false;
        if (targetLen == 3)
        {
            targetSeq.CopyTo(targetBuf);
            isXmlDecl = Ascii.EqualsIgnoreCase(targetBuf, "xml"u8);
            if (isXmlDecl)
            {
                if (_options.FragmentMode)
                    ThrowHelper.ThrowFormatException("XML declaration is not permitted in fragment mode.");
                if (!targetBuf.SequenceEqual("xml"u8) || (_docFlags & (FlagAnyMarkupSeen | FlagAnyContentSeen)) != 0 || _depth != 0)
                    ThrowHelper.ThrowFormatException("XML declaration must appear only at the start of the document with lowercase 'xml'.");
            }
        }
        if (targetLen > _options.MaxNameLength)
            ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
        if (targetSeq.IsSingleSegment)
        {
            if (!XmlNameCharacters.IsUtf8NCName(targetSeq.FirstSpan, _fourthEdition))
                ThrowHelper.ThrowFormatException("Invalid processing instruction target.");
        }
        else
        {
            int tLen = (int)targetLen;
            if (tLen <= 256)
            {
                StackBuffer256<byte> tmpStorage = default;
                Span<byte> tmp = tmpStorage.AsSpan(tLen);
                targetSeq.CopyTo(tmp);
                if (!XmlNameCharacters.IsUtf8NCName(tmp, _fourthEdition))
                    ThrowHelper.ThrowFormatException("Invalid processing instruction target.");
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(tLen);
                try
                {
                    targetSeq.CopyTo(rented);
                    if (!XmlNameCharacters.IsUtf8NCName(rented.AsSpan(0, tLen), _fourthEdition))
                        ThrowHelper.ThrowFormatException("Invalid processing instruction target.");
                }
                finally
                {
                    ZeroingArrayPool.Return(rented);
                }
            }
        }

        if (!isXmlDecl && !_options.FragmentMode && (_docFlags & FlagAnyMarkupSeen) == 0 && (_xml11 || RequiresLeadingXmlDeclaration(_options.DeclarationMode)))
            ThrowHelper.ThrowFormatException(_xml11
                ? "XML 1.1 requires an explicit leading XML declaration with version='1.1'."
                : "This byte signature requires an explicit encoding declaration.");

        if (!isXml11PiSpace && term == (byte)'?')
        {
            if (!seqReader.TryRead(out byte gt))
            {
                if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                return false;
            }
            if (gt != (byte)'>') ThrowHelper.ThrowFormatException("Expected '?>' to close processing instruction.");
            if (isXmlDecl) ThrowHelper.ThrowFormatException("XML declaration requires a version pseudo-attribute.");
            AdvanceToPosition(seqReader.Position, startConsumed + 2 + seqReader.Consumed);
            _docFlags |= FlagAnyMarkupSeen;
            _tokenStartIndex = startConsumed;
            _tokenType = XmlTokenType.ProcessingInstruction;
            SetNameFromSequence(targetSeq);
            return true;
        }
        if (isXml11PiSpace && isXmlDecl)
            ThrowHelper.ThrowFormatException("NEL and LS are not permitted inside the XML declaration.");
        if (!isXml11PiSpace && !IsXmlSpace(term))
            ThrowHelper.ThrowFormatException("Whitespace is required after processing instruction target.");

        bool allowXml11PiWs = _xml11 && !isXmlDecl;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            int nonWs = XmlByteScan.IndexOfNonSpace(span);
            if (nonWs < 0)
            {
                seqReader.Advance(span.Length);
                continue;
            }
            if (nonWs > 0) seqReader.Advance(nonWs);
            if (allowXml11PiWs)
            {
                if (TryConsumeXml11LineEndSequence(ref seqReader, _isFinalBlock, out _, out bool needMorePiWs))
                    continue;
                if (needMorePiWs)
                    return false;
            }
            break;
        }
        SequencePosition dataStartPos = seqReader.Position;
        long dataLen = 0;
        bool hasCr = false;
        XmlTokenScan piScan = _xml11 ? XmlTokenScan.ProcessingInstruction11 : XmlTokenScan.ProcessingInstruction;
        bool foundEnd = false;
        while (piScan.TryReadNext(ref seqReader, ref dataLen, ref hasCr, out byte ch))
        {
            if (ch == (byte)'?')
            {
                if (!seqReader.TryPeek(out byte gt))
                {
                    if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
                    return false;
                }
                if (gt == (byte)'>')
                {
                    seqReader.Advance(1);
                    foundEnd = true;
                    break;
                }
                dataLen++;
                continue;
            }
            if (ch == (byte)'\r') { hasCr = true; dataLen++; continue; }
            if (ch < 0x80)
            {
                if (!Utf8XmlPrimitives.IsLegalXmlByte(ch, _xml11))
                    ThrowHelper.ThrowFormatException("Invalid XML character in processing instruction.");
                dataLen++;
                continue;
            }
            int extra = ValidateUtf8ScalarInSequence(ch, ref seqReader, _isFinalBlock, _xml11, out bool isLineEnd, out bool needMore);
            if (extra < 0)
            {
                if (needMore) return false;
                ThrowHelper.ThrowFormatException("Invalid UTF-8 or XML character in processing instruction.");
            }
            if (isLineEnd)
            {
                if (isXmlDecl) ThrowHelper.ThrowFormatException("NEL and LS are not permitted inside the XML declaration.");
                hasCr = true;
            }
            dataLen += 1 + extra;
        }
        if (!foundEnd)
        {
            if (_isFinalBlock) ThrowHelper.ThrowFormatException("Unterminated processing instruction.");
            return false;
        }

        ReadOnlySequence<byte> dataSeq = _sequence.Slice(dataStartPos, dataLen);
        if (isXmlDecl)
        {
            if (dataSeq.IsSingleSegment) ValidateXmlDeclarationData(dataSeq.FirstSpan, _fourthEdition, _xml11, _options.DeclarationMode);
            else if (dataSeq.Length <= 256)
            {
                StackBuffer256<byte> tmpStorage = default;
                Span<byte> tmp = tmpStorage.AsSpan((int)dataSeq.Length);
                dataSeq.CopyTo(tmp);
                ValidateXmlDeclarationData(tmp, _fourthEdition, _xml11, _options.DeclarationMode);
            }
            else
            {
                int dLen = checked((int)dataSeq.Length);
                byte[] rented = ArrayPool<byte>.Shared.Rent(dLen);
                try
                {
                    dataSeq.CopyTo(rented);
                    ValidateXmlDeclarationData(rented.AsSpan(0, dLen), _fourthEdition, _xml11, _options.DeclarationMode);
                }
                finally
                {
                    ZeroingArrayPool.Return(rented);
                }
            }
        }
        AdvanceToPosition(seqReader.Position, startConsumed + 2 + seqReader.Consumed);
        _docFlags |= FlagAnyMarkupSeen;
        _tokenStartIndex = startConsumed;
        _tokenType = isXmlDecl ? XmlTokenType.XmlDeclaration : XmlTokenType.ProcessingInstruction;
        SetNameFromSequence(targetSeq);
        SetValueFromSequence(dataSeq);
        _valueIsEscaped = hasCr;
        return true;
    }

    private static void ValidateXmlDeclarationData(ReadOnlySpan<byte> data, bool fourthEdition, bool xml11, ByteDeclarationMode declarationMode)
    {
        // Expect: version = ('1.0' | '1.[0-9]+') [ S encoding = EncName ] [ S standalone = ('yes'|'no') ] S?
        ReadOnlySpan<byte> s = data;
        if (!TryReadDeclAttr(ref s, "version"u8, out ReadOnlySpan<byte> version))
            ThrowHelper.ThrowFormatException("XML declaration requires a valid version pseudo-attribute.");
        if (xml11)
        {
            if (!version.SequenceEqual("1.1"u8))
                ThrowHelper.ThrowFormatException("XML 1.1 requires version '1.1'.");
        }
        else if (fourthEdition)
        {
            if (!version.SequenceEqual("1.0"u8))
                ThrowHelper.ThrowFormatException("XML 1.0 Fourth Edition requires version '1.0'.");
        }
        else
        {
            if (!Utf8XmlPrimitives.IsValidXmlVersion(version))
                ThrowHelper.ThrowFormatException("XML 1.0 Fifth Edition requires version '1.[0-9]+'.");
        }
        if (!xml11 && declarationMode != ByteDeclarationMode.None && version.SequenceEqual("1.1"u8))
            ThrowHelper.ThrowXmlProcessingException("Unsupported XML declaration version.", XmlProcessingFailureKind.UnsupportedXmlVersion);
        bool hadSpace = SkipDeclSpace(ref s);
        if (!s.IsEmpty && s[0] == (byte)'e')
        {
            if (!hadSpace || !TryReadDeclAttr(ref s, "encoding"u8, out ReadOnlySpan<byte> enc))
            {
                ThrowHelper.ThrowFormatException("Invalid XML declaration encoding pseudo-attribute.");
                return;
            }
            if (!Utf8XmlPrimitives.IsValidXmlEncodingName(enc))
                ThrowHelper.ThrowFormatException("Invalid XML declaration encoding name.");
            if (declarationMode is ByteDeclarationMode.None or ByteDeclarationMode.Utf8Document or ByteDeclarationMode.Utf8DocumentWithLegacy or ByteDeclarationMode.Utf8DocumentWithAdditional)
            {
                bool matchesUtf8 = Ascii.EqualsIgnoreCase(enc, "utf-8"u8) ||
                    (declarationMode == ByteDeclarationMode.Utf8DocumentWithAdditional &&
                     (Ascii.EqualsIgnoreCase(enc, "unicode-1-1-utf-8"u8) ||
                      Ascii.EqualsIgnoreCase(enc, "unicode-2-0-utf-8"u8) ||
                      Ascii.EqualsIgnoreCase(enc, "x-unicode-1-1-utf-8"u8) ||
                      Ascii.EqualsIgnoreCase(enc, "x-unicode-2-0-utf-8"u8)));
                if (!matchesUtf8)
                    ThrowHelper.ThrowNotSupportedException(declarationMode == ByteDeclarationMode.None
                        ? "Non-UTF-8 encoding declarations are not supported by Utf8XmlReader."
                        : Utf8XmlPrimitives.UnsupportedByteDeclaration(declarationMode is ByteDeclarationMode.Utf8DocumentWithLegacy or ByteDeclarationMode.Utf8DocumentWithAdditional));
            }
            else
            {
                ValidateTranscodedDeclaration(enc, declarationMode);
            }
            hadSpace = SkipDeclSpace(ref s);
        }
        else if (declarationMode is ByteDeclarationMode.BomlessUtf16Le or ByteDeclarationMode.BomlessUtf16Be or ByteDeclarationMode.BomlessUtf32Le or ByteDeclarationMode.BomlessUtf32Be or ByteDeclarationMode.BomUtf32Le or ByteDeclarationMode.BomUtf32Be)
        {
            ThrowHelper.ThrowFormatException("This byte signature requires an explicit encoding declaration.");
        }
        if (!s.IsEmpty && s[0] == (byte)'s')
        {
            if (!hadSpace || !TryReadDeclAttr(ref s, "standalone"u8, out ReadOnlySpan<byte> sd))
            {
                ThrowHelper.ThrowFormatException("Invalid XML declaration standalone pseudo-attribute.");
                return;
            }
            if (!sd.SequenceEqual("yes"u8) && !sd.SequenceEqual("no"u8))
                ThrowHelper.ThrowFormatException("XML declaration standalone must be 'yes' or 'no'.");
            SkipDeclSpace(ref s);
        }
        if (!s.IsEmpty) ThrowHelper.ThrowFormatException("Unexpected trailing content in XML declaration.");
    }

    private static bool RequiresLeadingXmlDeclaration(ByteDeclarationMode mode) => mode is
        ByteDeclarationMode.BomlessUtf16Le or
        ByteDeclarationMode.BomlessUtf16Be or
        ByteDeclarationMode.BomUtf32Le or
        ByteDeclarationMode.BomUtf32Be or
        ByteDeclarationMode.BomlessUtf32Le or
        ByteDeclarationMode.BomlessUtf32Be;

    internal static ByteDeclarationMode OptionalEncoding(ReadOnlySpan<byte> name)
    {
        if (Ascii.EqualsIgnoreCase(name, "iso-8859-1"u8) || Ascii.EqualsIgnoreCase(name, "latin1"u8))
            return ByteDeclarationMode.Latin1;
        if (Ascii.EqualsIgnoreCase(name, "windows-1252"u8) || Ascii.EqualsIgnoreCase(name, "cp1252"u8))
            return ByteDeclarationMode.Windows1252;
        return ByteDeclarationMode.None;
    }

    private static bool IsMatchingEncodingDeclaration(ReadOnlySpan<byte> enc, ByteDeclarationMode mode)
    {
        if (mode is ByteDeclarationMode.Transport or ByteDeclarationMode.CustomEncoding) return true;
        if (mode is ByteDeclarationMode.Latin1 or ByteDeclarationMode.Windows1252)
            return OptionalEncoding(enc) == mode;
        if (mode is ByteDeclarationMode.BomUtf32Le or ByteDeclarationMode.BomlessUtf32Le)
            return Ascii.EqualsIgnoreCase(enc, "utf-32le"u8) || Ascii.EqualsIgnoreCase(enc, "utf-32"u8) ||
                   Ascii.EqualsIgnoreCase(enc, "ucs-4"u8) || Ascii.EqualsIgnoreCase(enc, "iso-10646-ucs-4"u8);
        if (mode is ByteDeclarationMode.BomUtf32Be or ByteDeclarationMode.BomlessUtf32Be)
            return Ascii.EqualsIgnoreCase(enc, "utf-32be"u8) || Ascii.EqualsIgnoreCase(enc, "utf-32"u8) ||
                   Ascii.EqualsIgnoreCase(enc, "ucs-4"u8) || Ascii.EqualsIgnoreCase(enc, "iso-10646-ucs-4"u8);
        if (Ascii.EqualsIgnoreCase(enc, "utf-16"u8))
            return mode is ByteDeclarationMode.BomUtf16Le or ByteDeclarationMode.BomUtf16Be;
        if (mode is ByteDeclarationMode.BomUtf16Le or ByteDeclarationMode.BomlessUtf16Le)
            return Ascii.EqualsIgnoreCase(enc, "utf-16le"u8);
        return Ascii.EqualsIgnoreCase(enc, "utf-16be"u8);
    }

    private static void ValidateTranscodedDeclaration(ReadOnlySpan<byte> enc, ByteDeclarationMode mode)
    {
        if (IsMatchingEncodingDeclaration(enc, mode))
            return;
        if (mode is ByteDeclarationMode.Latin1 or ByteDeclarationMode.Windows1252)
            ThrowHelper.ThrowNotSupportedException("The byte decoder and XML declaration disagree.");
        if (mode is ByteDeclarationMode.BomUtf32Le or ByteDeclarationMode.BomUtf32Be or ByteDeclarationMode.BomlessUtf32Le or ByteDeclarationMode.BomlessUtf32Be)
            ThrowHelper.ThrowFormatException("UTF-32 stream requires a matching UTF-32 encoding declaration.");
        if (Ascii.EqualsIgnoreCase(enc, "utf-16"u8))
            ThrowHelper.ThrowFormatException("Generic UTF-16 requires a matching byte-order mark.");
        ThrowHelper.ThrowNotSupportedException("UTF-16 stream requires a matching UTF-16 encoding declaration.");
    }

    private static bool SkipDeclSpace(ref ReadOnlySpan<byte> s)
    {
        if (s.IsEmpty) return false;
        int i = XmlByteScan.IndexOfNonSpace(s);
        if (i == 0) return false;
        s = i < 0 ? default : s[i..];
        return true;
    }

    private static bool TryReadDeclAttr(ref ReadOnlySpan<byte> s, ReadOnlySpan<byte> expectedName, out ReadOnlySpan<byte> value)
    {
        value = default;
        if (!s.StartsWith(expectedName)) return false;
        s = s[expectedName.Length..];
        SkipDeclSpace(ref s);
        if (s.IsEmpty || s[0] != (byte)'=') return false;
        s = s[1..];
        SkipDeclSpace(ref s);
        if (s.IsEmpty) return false;
        byte q = s[0];
        if (q is not ((byte)'"' or (byte)'\'')) return false;
        s = s[1..];
        int close = s.IndexOf(q);
        if (close < 0) return false;
        value = s[..close];
        s = s[(close + 1)..];
        return true;
    }

    private static int FindXml11LineEndLead(ReadOnlySpan<byte> span) =>
        span.IndexOfAny((byte)0xC2, (byte)0xE2);

    private static bool TryConsumeXml11LineEndSequence(ref SequenceReader<byte> seqReader, bool isFinalBlock, out int consumedBytes, out bool needMore)
    {
        consumedBytes = 0;
        needMore = false;
        if (!seqReader.TryPeek(out byte b0) || b0 is not (0xC2 or 0xE2))
            return false;
        var look = seqReader;
        look.Advance(1);
        if (b0 == 0xC2)
        {
            if (!look.TryRead(out byte b1))
            {
                if (!isFinalBlock) needMore = true;
                return false;
            }
            if (b1 != 0x85) return false;
            seqReader = look;
            consumedBytes = 2;
            return true;
        }
        if (!look.TryRead(out byte e1))
        {
            if (!isFinalBlock) needMore = true;
            return false;
        }
        if (e1 != 0x80) return false;
        if (!look.TryRead(out byte e2))
        {
            if (!isFinalBlock) needMore = true;
            return false;
        }
        if (e2 != 0xA8) return false;
        seqReader = look;
        consumedBytes = 3;
        return true;
    }

    private static bool ScanTokenNameEndSequence(
        ref SequenceReader<byte> seqReader,
        bool xml11,
        bool isFinalBlock,
        int maxNameLength,
        out long nameLen,
        out byte term,
        out bool isXml11SpaceTerm,
        out bool needMore)
    {
        nameLen = 0;
        term = 0;
        isXml11SpaceTerm = false;
        needMore = false;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            int termIdx = XmlByteScan.IndexOfTokenNameEnd(span);
            int limit = termIdx < 0 ? span.Length : termIdx;
            if (xml11)
            {
                int leadIdx = FindXml11LineEndLead(span[..limit]);
                if (leadIdx >= 0)
                {
                    nameLen += leadIdx;
                    if (nameLen > maxNameLength)
                        ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                    seqReader.Advance(leadIdx);
                    if (TryConsumeXml11LineEndSequence(ref seqReader, isFinalBlock, out _, out bool needMoreLead))
                    {
                        isXml11SpaceTerm = true;
                        return true;
                    }
                    if (needMoreLead)
                    {
                        needMore = true;
                        return false;
                    }
                    nameLen++;
                    if (nameLen > maxNameLength)
                        ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
                    seqReader.Advance(1);
                    continue;
                }
            }
            nameLen += limit;
            if (nameLen > maxNameLength)
                ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
            if (termIdx >= 0)
            {
                term = span[termIdx];
                seqReader.Advance(termIdx + 1);
                return true;
            }
            seqReader.Advance(span.Length);
        }
        return false;
    }

    private static bool SkipXmlSpaceAndRead(ref SequenceReader<byte> seqReader, bool xml11, bool isFinalBlock, out byte next, out bool needMore)
    {
        needMore = false;
        while (!seqReader.End)
        {
            ReadOnlySpan<byte> span = seqReader.UnreadSpan;
            int nonWs = XmlByteScan.IndexOfNonSpace(span);
            if (nonWs < 0)
            {
                seqReader.Advance(span.Length);
                continue;
            }
            if (nonWs > 0) seqReader.Advance(nonWs);
            if (xml11)
            {
                if (TryConsumeXml11LineEndSequence(ref seqReader, isFinalBlock, out _, out bool needMoreXml11))
                    continue;
                if (needMoreXml11)
                {
                    needMore = true;
                    next = 0;
                    return false;
                }
            }
            return seqReader.TryRead(out next);
        }
        next = 0;
        return false;
    }

    private readonly void ValidateTagName(ReadOnlySpan<byte> name, out int colonIndex)
    {
        if (name.Length > _options.MaxNameLength)
            ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
        if (!XmlNameCharacters.TryValidateUtf8QName(name, _fourthEdition, out colonIndex))
            ThrowHelper.ThrowFormatException("Invalid XML name.");
    }

    private int ValidateAndPushStartNameSequence(ReadOnlySequence<byte> nameSeq)
    {
        if (nameSeq.Length > _options.MaxNameLength)
            ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
        if (nameSeq.IsSingleSegment)
        {
            ReadOnlySpan<byte> span = nameSeq.FirstSpan;
            if (!XmlNameCharacters.TryValidateUtf8QName(span, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            _elementStack.Push(span);
            return colonIndex;
        }
        int len = (int)nameSeq.Length;
        if (len <= 256)
        {
            StackBuffer256<byte> tmpStorage = default;
            Span<byte> tmp = tmpStorage.AsSpan(len);
            nameSeq.CopyTo(tmp);
            if (!XmlNameCharacters.TryValidateUtf8QName(tmp, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            _elementStack.Push(tmp);
            return colonIndex;
        }
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            Span<byte> tmp = rented.AsSpan(0, len);
            nameSeq.CopyTo(tmp);
            if (!XmlNameCharacters.TryValidateUtf8QName(tmp, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            _elementStack.Push(tmp);
            return colonIndex;
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNamespaceDeclarationName(ReadOnlySpan<byte> name) =>
        Utf8XmlLexical.IsNamespaceDeclarationName(name);

    private static bool IsNamespaceDeclarationName(ReadOnlySequence<byte> nameSeq)
    {
        if (nameSeq.IsSingleSegment)
            return IsNamespaceDeclarationName(nameSeq.FirstSpan);
        if (nameSeq.Length < 5)
            return false;
        StackBuffer8<byte> headStorage = default;
        Span<byte> head = headStorage.AsSpan(6);
        int copyLen = (int)Math.Min(nameSeq.Length, 6);
        nameSeq.Slice(0, copyLen).CopyTo(head);
        return nameSeq.Length == 5
            ? head[..5].SequenceEqual("xmlns"u8)
            : head[5] == (byte)':' && head[..5].SequenceEqual("xmlns"u8);
    }

    private int ValidateAndPushAttributeNameSequence(ReadOnlySequence<byte> nameSeq, bool isSeparateNsDecl)
    {
        if (nameSeq.Length > _options.MaxNameLength)
            ThrowHelper.ThrowReaderXmlNameLengthQuotaExceeded();
        if (isSeparateNsDecl)
        {
            if (_nsDeclCount >= _options.MaxNamespaceDeclarations!.Value)
                ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
        }
        else if (_attrCount >= _options.MaxAttributes)
        {
            ThrowHelper.ThrowReaderAttributeQuotaExceeded();
        }
        if (nameSeq.IsSingleSegment)
        {
            ReadOnlySpan<byte> span = nameSeq.FirstSpan;
            if (!XmlNameCharacters.TryValidateUtf8QName(span, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            if (!_attributeNames.TryAdd(span))
                ThrowHelper.ThrowFormatException("Duplicate attribute name.");
            return colonIndex;
        }
        int len = (int)nameSeq.Length;
        if (len <= 256)
        {
            StackBuffer256<byte> tmpStorage = default;
            Span<byte> tmp = tmpStorage.AsSpan(len);
            nameSeq.CopyTo(tmp);
            if (!XmlNameCharacters.TryValidateUtf8QName(tmp, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            if (!_attributeNames.TryAdd(tmp))
                ThrowHelper.ThrowFormatException("Duplicate attribute name.");
            return colonIndex;
        }
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            Span<byte> tmp = rented.AsSpan(0, len);
            nameSeq.CopyTo(tmp);
            if (!XmlNameCharacters.TryValidateUtf8QName(tmp, _fourthEdition, out int colonIndex))
                ThrowHelper.ThrowFormatException("Invalid XML name.");
            if (!_attributeNames.TryAdd(tmp))
                ThrowHelper.ThrowFormatException("Duplicate attribute name.");
            return colonIndex;
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private static bool ValidateReferenceInSpan(ReadOnlySpan<byte> data, ref int index, bool isFinalBlock, bool xml11, out bool needMore)
    {
        needMore = false;
        ReadOnlySpan<byte> suffix = data[(index + 1)..];
        int length;
        if (suffix.StartsWith("#"u8))
        {
            // Numeric character references allow arbitrary W3C XML 1.0 leading-zero padding in O(1) space
            // (bounded overall by MaxCharactersInDocument / MaxBufferedBytes).
            if (suffix.Length == 1)
            {
                needMore = !isFinalBlock;
                return false;
            }

            bool hex = suffix[1] == (byte)'x';
            int pos = hex ? 2 : 1;
            bool sawDigit = false;
            int val = 0;

            while (pos < suffix.Length)
            {
                byte b = suffix[pos];
                if (b == (byte)';')
                {
                    if (!sawDigit) return false;
                    if (!(xml11 ? Utf8XmlPrimitives.IsXml11Char(val) : Utf8XmlPrimitives.IsXmlChar(val)))
                        return false;
                    index += pos + 2;
                    return true;
                }

                if (hex)
                {
                    int d = b switch
                    {
                        >= (byte)'0' and <= (byte)'9' => b - '0',
                        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                        _ => -1,
                    };
                    if (d < 0) return false;
                    val = (val << 4) | d;
                }
                else
                {
                    if (b is < (byte)'0' or > (byte)'9') return false;
                    val = val * 10 + (b - '0');
                }

                if (val > 0x10FFFF) return false;
                sawDigit = true;
                pos++;
            }

            needMore = !isFinalBlock;
            return false;
        }
        if (suffix.StartsWith("amp;"u8)) length = 4;
        else if (suffix.StartsWith("lt;"u8) || suffix.StartsWith("gt;"u8)) length = 3;
        else if (suffix.StartsWith("quot;"u8) || suffix.StartsWith("apos;"u8)) length = 5;
        else
        {
            // Defer incomplete spellings under the same quota as the sequence reader.
            needMore = !isFinalBlock && suffix.Length <= 64 && !suffix.Contains((byte)';');
            return false;
        }
        index += length + 1;
        return true;
    }

    private static long ValidateReferenceInSequence(ref SequenceReader<byte> reader, bool isFinalBlock, bool xml11, out bool needMore)
    {
        needMore = false;
        if (!reader.TryPeek(out byte first))
        {
            if (!isFinalBlock) needMore = true;
            return -1;
        }

        if (first == (byte)'#')
        {
            reader.Advance(1);
            long consumed = 1;
            if (!reader.TryRead(out byte next))
            {
                if (!isFinalBlock) needMore = true;
                return -1;
            }
            consumed++;

            bool hex = next == (byte)'x';
            bool sawDigit = false;
            int val = 0;
            byte current = next;
            bool hasCurrent = !hex;

            while (true)
            {
                if (!hasCurrent)
                {
                    if (!reader.TryRead(out current))
                    {
                        if (!isFinalBlock) needMore = true;
                        return -1;
                    }
                    consumed++;
                }
                hasCurrent = false;

                if (current == (byte)';')
                {
                    if (!sawDigit) return -1;
                    if (!(xml11 ? Utf8XmlPrimitives.IsXml11Char(val) : Utf8XmlPrimitives.IsXmlChar(val)))
                        return -1;
                    return consumed;
                }

                if (hex)
                {
                    int d = current switch
                    {
                        >= (byte)'0' and <= (byte)'9' => current - '0',
                        >= (byte)'a' and <= (byte)'f' => current - 'a' + 10,
                        >= (byte)'A' and <= (byte)'F' => current - 'A' + 10,
                        _ => -1,
                    };
                    if (d < 0) return -1;
                    val = (val << 4) | d;
                }
                else
                {
                    if (current is < (byte)'0' or > (byte)'9') return -1;
                    val = val * 10 + (current - '0');
                }

                if (val > 0x10FFFF) return -1;
                sawDigit = true;
            }
        }

        // Keep a named reference contained in one segment on the span path.
        ReadOnlySpan<byte> available = reader.UnreadSpan;
        int semi = available[..Math.Min(65, available.Length)].IndexOf((byte)';');
        if (semi >= 0)
        {
            if (!Utf8XmlPrimitives.IsValidEntityBody(available[..semi], xml11)) return -1;
            reader.Advance(semi + 1);
            return semi + 1;
        }

        StackBuffer64<byte> bodyStorage = default;
        Span<byte> body = bodyStorage.AsSpan();
        int len = 0;
        while (reader.TryRead(out byte b))
        {
            if (b == (byte)';')
            {
                if (!Utf8XmlPrimitives.IsValidEntityBody(body[..len], xml11)) return -1;
                return len + 1;
            }
            if (len >= body.Length) return -1;
            body[len++] = b;
        }
        if (!isFinalBlock) needMore = true;
        return -1;
    }

    private static bool ValidateUtf8ScalarInSpan(ReadOnlySpan<byte> data, ref int index, bool isFinalBlock, bool xml11, out bool isLineEnd, out bool needMore)
    {
        needMore = false;
        isLineEnd = false;
        OperationStatus status = Rune.DecodeFromUtf8(data[index..], out Rune rune, out int consumed);
        if (status == OperationStatus.Done)
        {
            if (rune.Value is 0xFFFE or 0xFFFF) return false;
            if (xml11)
            {
                if (Utf8XmlPrimitives.IsXml11RestrictedChar(rune.Value)) return false;
                if (rune.Value is 0x85 or 0x2028) isLineEnd = true;
            }
            index += consumed;
            return true;
        }
        if (status == OperationStatus.NeedMoreData && !isFinalBlock)
        {
            needMore = true;
            return false;
        }
        return false;
    }

    private static int ValidateUtf8ScalarInSequence(byte lead, ref SequenceReader<byte> reader, bool isFinalBlock, bool xml11, out bool isLineEnd, out bool needMore)
    {
        needMore = false;
        isLineEnd = false;
        int expected = lead switch
        {
            >= 0xC2 and <= 0xDF => 2,
            >= 0xE0 and <= 0xEF => 3,
            >= 0xF0 and <= 0xF4 => 4,
            _ => -1
        };
        if (expected < 0) return -1;
        StackBuffer4<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        buf[0] = lead;
        for (int i = 1; i < expected; i++)
        {
            if (!reader.TryRead(out byte next))
            {
                if (!isFinalBlock) needMore = true;
                return -1;
            }
            buf[i] = next;
        }
        if (Rune.DecodeFromUtf8(buf[..expected], out Rune rune, out int consumed) != OperationStatus.Done || consumed != expected)
            return -1;
        if (rune.Value is 0xFFFE or 0xFFFF) return -1;
        if (xml11)
        {
            if (Utf8XmlPrimitives.IsXml11RestrictedChar(rune.Value)) return -1;
            if (rune.Value is 0x85 or 0x2028) isLineEnd = true;
        }
        return expected - 1;
    }

    private static int FindNonSpaceSpan(ReadOnlySpan<byte> span, bool xml11, out bool hasLineEnd, out bool needMore)
    {
        hasLineEnd = false;
        needMore = false;
        if (!xml11) return Utf8XmlLexical.IndexOfNonXmlSpace(span);
        int idx = XmlByteScan.IndexOfNonSpace(span);
        if (idx < 0) return idx;
        int pos = idx;
        while (pos < span.Length)
        {
            byte b = span[pos];
            if (b == 0xC2)
            {
                if (pos + 1 >= span.Length) { needMore = true; return -1; }
                if (span[pos + 1] == 0x85) { hasLineEnd = true; pos += 2; continue; }
                return pos;
            }
            if (b == 0xE2)
            {
                if (pos + 2 >= span.Length) { needMore = true; return -1; }
                if (span[pos + 1] == 0x80 && span[pos + 2] == 0xA8) { hasLineEnd = true; pos += 3; continue; }
                return pos;
            }
            int next = XmlByteScan.IndexOfNonSpace(span[pos..]);
            if (next < 0) return -1;
            if (next == 0) return pos;
            pos += next;
        }
        return -1;
    }

    private static bool IsXmlSpaceAt(ReadOnlySpan<byte> span, int index, bool xml11)
    {
        byte b = span[index];
        if (IsXmlSpace(b)) return true;
        if (!xml11) return false;
        if (b == 0xC2 && index + 1 < span.Length && span[index + 1] == 0x85) return true;
        if (b == 0xE2 && index + 2 < span.Length && span[index + 1] == 0x80 && span[index + 2] == 0xA8) return true;
        return false;
    }

    private static int FindTokenNameEndSpan(ReadOnlySpan<byte> span, bool xml11)
    {
        int asciiIdx = XmlByteScan.IndexOfTokenNameEnd(span);
        if (!xml11) return asciiIdx;
        int limit = asciiIdx < 0 ? span.Length : asciiIdx;
        ReadOnlySpan<byte> prefix = span[..limit];
        int pos = 0;
        while (pos < prefix.Length)
        {
            int rel = prefix[pos..].IndexOfAny((byte)0xC2, (byte)0xE2);
            if (rel < 0) break;
            int i = pos + rel;
            byte b = span[i];
            if (b == 0xC2 && i + 1 < span.Length && span[i + 1] == 0x85) return i;
            if (b == 0xE2 && i + 2 < span.Length && span[i + 1] == 0x80 && span[i + 2] == 0xA8) return i;
            pos = i + 1;
        }
        return asciiIdx;
    }

    private static ReadOnlySpan<byte> TrimEndXmlSpaceSpan(ReadOnlySpan<byte> span, bool xml11)
    {
        ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimEndXmlSpace(span);
        if (!xml11) return trimmed;
        while (!trimmed.IsEmpty)
        {
            if (trimmed.Length >= 2 && trimmed[^2] == 0xC2 && trimmed[^1] == 0x85)
            {
                trimmed = Utf8XmlPrimitives.TrimEndXmlSpace(trimmed[..^2]);
                continue;
            }
            if (trimmed.Length >= 3 && trimmed[^3] == 0xE2 && trimmed[^2] == 0x80 && trimmed[^1] == 0xA8)
            {
                trimmed = Utf8XmlPrimitives.TrimEndXmlSpace(trimmed[..^3]);
                continue;
            }
            break;
        }
        return trimmed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsXmlSpace(byte b) => Internal.Utf8XmlPrimitives.IsXmlSpace(b);

    private bool HasMoreData()
    {
        if (_consumed < _buffer.Length) return true;
        if (_isSingleSegment) return false;
        return AdvanceToNextNonEmptySegment();
    }

    private readonly SequencePosition CurrentBufferPosition =>
        _sequence.GetPosition(_consumed, _currentPosition);

    private bool AdvanceToNextNonEmptySegment()
    {
        while (true)
        {
            SequencePosition segStart = _nextPosition;
            if (!_sequence.TryGet(ref _nextPosition, out ReadOnlyMemory<byte> mem))
                return false;
            _totalConsumed += _buffer.Length;
            _consumed = 0;
            _currentPosition = segStart;
            _buffer = mem.Span;
            if (!_buffer.IsEmpty) return true;
        }
    }

    private byte PeekByte()
    {
        if (_consumed < _buffer.Length) return _buffer[_consumed];
        AdvanceToNextNonEmptySegment();
        return _buffer[_consumed];
    }

    private readonly bool EnsureAtLeast(int count, out bool eof)
    {
        if (_buffer.Length - _consumed >= count) { eof = false; return true; }
        if (_isSingleSegment) { eof = _isFinalBlock; return false; }
        long remaining = _sequence.Length - BytesConsumed;
        if (remaining >= count) { eof = false; return true; }
        eof = _isFinalBlock;
        return false;
    }

    private readonly byte PeekByteAt(int offset)
    {
        int idx = _consumed + offset;
        if (idx < _buffer.Length) return _buffer[idx];
        var seqReader = new SequenceReader<byte>(_sequence.Slice(_sequence.GetPosition(idx, _currentPosition)));
        seqReader.TryRead(out byte b);
        return b;
    }

    private readonly bool MatchesLiteralAt(int offset, ReadOnlySpan<byte> literal)
    {
        int idx = _consumed + offset;
        if (idx + literal.Length <= _buffer.Length)
            return _buffer.Slice(idx, literal.Length).SequenceEqual(literal);
        if (literal.Length <= 16)
        {
            StackBuffer16<byte> tmpStorage = default;
            Span<byte> tmp = tmpStorage.AsSpan(literal.Length);
            _sequence.Slice(_sequence.GetPosition(idx, _currentPosition), literal.Length).CopyTo(tmp);
            return tmp.SequenceEqual(literal);
        }
        return new SequenceReader<byte>(_sequence.Slice(_sequence.GetPosition(idx, _currentPosition))).IsNext(literal);
    }

    private void AdvanceBytes(int count)
    {
        if (_consumed + count <= _buffer.Length)
        {
            _consumed += count;
            return;
        }
        AdvanceTo(BytesConsumed + count);
    }

    private void AdvanceTo(long targetTotalConsumed)
    {
        long delta = targetTotalConsumed - BytesConsumed;
        if (delta <= _buffer.Length - _consumed)
        {
            _consumed += (int)delta;
            return;
        }
        SequencePosition targetPos = _sequence.GetPosition(_consumed + delta, _currentPosition);
        _totalConsumed = targetTotalConsumed;
        _consumed = 0;
        _currentPosition = targetPos;
        _nextPosition = targetPos;
        if (_sequence.TryGet(ref _nextPosition, out ReadOnlyMemory<byte> mem))
            _buffer = mem.Span;
        else
            _buffer = default;
    }

    private void AdvanceToPosition(SequencePosition pos, long targetTotalConsumed)
    {
        long delta = targetTotalConsumed - BytesConsumed;
        if (delta <= _buffer.Length - _consumed)
        {
            _consumed += (int)delta;
            return;
        }
        _totalConsumed = targetTotalConsumed;
        _consumed = 0;
        _currentPosition = pos;
        _nextPosition = pos;
        if (_sequence.TryGet(ref _nextPosition, out ReadOnlyMemory<byte> mem))
            _buffer = mem.Span;
        else
            _buffer = default;
    }

    private void SetNameFromSequence(ReadOnlySequence<byte> seq)
    {
        if (seq.IsSingleSegment)
        {
            _hasNameSequence = false;
            _nameSpan = seq.FirstSpan;
            _nameSequence = default;
        }
        else
        {
            _hasNameSequence = true;
            _nameSpan = default;
            _nameSequence = seq;
        }
    }

    private void SetValueFromSequence(ReadOnlySequence<byte> seq)
    {
        if (seq.IsSingleSegment)
        {
            _hasValueSequence = false;
            _valueSpan = seq.FirstSpan;
            _valueSequence = default;
        }
        else
        {
            _hasValueSequence = true;
            _valueSpan = default;
            _valueSequence = seq;
        }
    }

    private static byte LastByte(ReadOnlySequence<byte> seq)
    {
        if (seq.IsSingleSegment) return seq.FirstSpan[^1];
        byte last = 0;
        foreach (ReadOnlyMemory<byte> seg in seq)
        {
            if (!seg.IsEmpty) last = seg.Span[^1];
        }
        return last;
    }
}
