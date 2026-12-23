using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Reusable, zero-string pooled staging buffer for a <see cref="Utf8XmlReader"/> start element and its attributes.
/// Eliminates raw <see cref="Utf8XmlReader.TokenStartIndex"/> slice arithmetic across namespace-declaration attribute reads.
/// </summary>
public sealed class Utf8XmlStartTag : IDisposable
{
    private const int StackLocalNameThreshold = 256;

    [StructLayout(LayoutKind.Auto)]
    private struct StagedAttr
    {
        public int NameOffset;
        public int NameLength;
        public int ColonIndex;
        public int ValueOffset;
        public int ValueLength;
        public int NsOffset;
        public int NsLength;
        public long TokenStartIndex;
        public bool ValueIsEscaped;
        public bool IsNamespaceDeclaration;
    }

    private readonly bool _zeroBuffersOnDispose;
    private readonly int _maxBytes;

    private byte[]? _bytes;
    private int _bytesUsed;
    private int _highWaterMark;
    private int _bytesUsedBeforeResolve;

    private StagedAttr[]? _attrs;
    private int _attrCount;

    private bool _hasElement;
    private long _elemTokenStartIndex;
    private int _elemDepth;
    private int _elemNameLen;
    private int _elemColonIndex;
    private int _elemNsOffset;
    private int _elemNsLen;
    private bool _namespacesResolved;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="Utf8XmlStartTag"/> staging buffer with optional initial capacities,
    /// secure buffer zeroing, and maximum byte quota.
    /// </summary>
    public Utf8XmlStartTag(
        int initialByteCapacity = 512,
        int initialAttributeCapacity = 16,
        bool zeroBuffersOnDispose = true,
        int maxBytes = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialByteCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(initialAttributeCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _maxBytes = maxBytes;

        if (initialByteCapacity > 0)
            _bytes = ArrayPool<byte>.Shared.Rent(Math.Min(initialByteCapacity, maxBytes));
        if (initialAttributeCapacity > 0)
            _attrs = ArrayPool<StagedAttr>.Shared.Rent(initialAttributeCapacity);
    }

    /// <summary>Gets whether internal byte buffers are cryptographically zeroed on growth, <see cref="Clear"/>, and <see cref="Dispose"/>.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

    /// <summary>Gets the configured maximum byte capacity for staged start-tag data.</summary>
    public int MaxBytes => _maxBytes;

    /// <summary>Gets the <see cref="Utf8XmlReader.TokenStartIndex"/> of the staged start element.</summary>
    public long ElementTokenStartIndex
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _elemTokenStartIndex;
        }
    }

    /// <summary>Gets the <see cref="Utf8XmlReader.CurrentDepth"/> of the staged start element.</summary>
    public int ElementDepth
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _elemDepth;
        }
    }

    /// <summary>Gets a value indicating whether a start element is currently staged.</summary>
    public bool HasElement
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _hasElement;
        }
    }

    /// <summary>Gets the staged element's raw UTF-8 QName.</summary>
    public ReadOnlySpan<byte> ElementNameUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _hasElement && _elemNameLen > 0 ? _bytes.AsSpan(0, _elemNameLen) : default;
        }
    }

    /// <summary>Gets the staged element's UTF-8 prefix, or an empty span if unprefixed.</summary>
    public ReadOnlySpan<byte> ElementPrefixUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _hasElement && _elemColonIndex > 0 ? _bytes.AsSpan(0, _elemColonIndex) : default;
        }
    }

    /// <summary>Gets the staged element's UTF-8 local name.</summary>
    public ReadOnlySpan<byte> ElementLocalNameUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_hasElement) return default;
            return _elemColonIndex < 0
                ? _bytes.AsSpan(0, _elemNameLen)
                : _bytes.AsSpan(_elemColonIndex + 1, _elemNameLen - _elemColonIndex - 1);
        }
    }

    /// <summary>Gets the resolved UTF-8 namespace URI of the staged element, or an empty span if unresolved or unnamespaced.</summary>
    public ReadOnlySpan<byte> ElementNamespaceUriUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _hasElement && _namespacesResolved && _elemNsLen > 0
                ? _bytes.AsSpan(_elemNsOffset, _elemNsLen)
                : default;
        }
    }

    /// <summary>Gets the number of staged attributes on the current start element.</summary>
    public int AttributeCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _attrCount;
        }
    }

    /// <summary>Gets the raw UTF-8 QName of the staged attribute at <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> GetAttributeNameUtf8(int index)
    {
        ref readonly StagedAttr attr = ref GetAttributeRef(index);
        return attr.NameLength > 0 ? _bytes.AsSpan(attr.NameOffset, attr.NameLength) : default;
    }

    /// <summary>Gets the UTF-8 prefix of the staged attribute at <paramref name="index"/>, or empty if unprefixed.</summary>
    public ReadOnlySpan<byte> GetAttributePrefixUtf8(int index)
    {
        ref readonly StagedAttr attr = ref GetAttributeRef(index);
        return attr.ColonIndex > 0 ? _bytes.AsSpan(attr.NameOffset, attr.ColonIndex) : default;
    }

    /// <summary>Gets the UTF-8 local name of the staged attribute at <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> GetAttributeLocalNameUtf8(int index)
    {
        ref readonly StagedAttr attr = ref GetAttributeRef(index);
        return attr.ColonIndex < 0
            ? _bytes.AsSpan(attr.NameOffset, attr.NameLength)
            : _bytes.AsSpan(attr.NameOffset + attr.ColonIndex + 1, attr.NameLength - attr.ColonIndex - 1);
    }

    /// <summary>Gets the resolved UTF-8 namespace URI of the staged attribute at <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> GetAttributeNamespaceUriUtf8(int index)
    {
        ref readonly StagedAttr attr = ref GetAttributeRef(index);
        if (!_namespacesResolved)
            return default;
        if (attr.IsNamespaceDeclaration)
            return Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8;
        return attr.NsLength > 0 ? _bytes.AsSpan(attr.NsOffset, attr.NsLength) : default;
    }

    /// <summary>Gets the unescaped and normalized UTF-8 value of the staged attribute at <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> GetAttributeValueUtf8(int index)
    {
        ref readonly StagedAttr attr = ref GetAttributeRef(index);
        return attr.ValueLength > 0 ? _bytes.AsSpan(attr.ValueOffset, attr.ValueLength) : default;
    }

    /// <summary>Gets whether the original attribute token had escaped or normalized characters.</summary>
    public bool GetAttributeValueIsEscaped(int index) => GetAttributeRef(index).ValueIsEscaped;

    /// <summary>Gets whether the staged attribute at <paramref name="index"/> is an <c>xmlns</c> or <c>xmlns:*</c> declaration.</summary>
    public bool GetAttributeIsNamespaceDeclaration(int index) => GetAttributeRef(index).IsNamespaceDeclaration;

    /// <summary>Gets the <see cref="Utf8XmlReader.TokenStartIndex"/> of the staged attribute at <paramref name="index"/>.</summary>
    public long GetAttributeTokenStartIndex(int index) => GetAttributeRef(index).TokenStartIndex;

    /// <summary>Attempts to find a staged attribute by resolved namespace URI and local name.</summary>
    public bool TryGetAttributeValue(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8, out ReadOnlySpan<byte> valueUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        for (int i = 0; i < _attrCount; i++)
        {
            if (GetAttributeLocalNameUtf8(i).SequenceEqual(localNameUtf8) &&
                GetAttributeNamespaceUriUtf8(i).SequenceEqual(namespaceUriUtf8))
            {
                valueUtf8 = GetAttributeValueUtf8(i);
                return true;
            }
        }
        valueUtf8 = default;
        return false;
    }

    /// <summary>Attempts to find a staged attribute by raw UTF-8 QName.</summary>
    public bool TryGetAttributeValue(ReadOnlySpan<byte> qNameUtf8, out ReadOnlySpan<byte> valueUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        for (int i = 0; i < _attrCount; i++)
        {
            if (GetAttributeNameUtf8(i).SequenceEqual(qNameUtf8))
            {
                valueUtf8 = GetAttributeValueUtf8(i);
                return true;
            }
        }
        valueUtf8 = default;
        return false;
    }

    /// <summary>
    /// Compares the staged element's UTF-8 local name against <paramref name="localName"/> without allocating.
    /// </summary>
    public bool ElementLocalNameEquals(ReadOnlySpan<char> localName) =>
        EqualsUtf8(ElementLocalNameUtf8, localName);

    /// <summary>
    /// Compares the staged element's resolved UTF-8 namespace URI against <paramref name="namespaceUri"/> without allocating.
    /// </summary>
    public bool ElementNamespaceEquals(ReadOnlySpan<char> namespaceUri) =>
        EqualsUtf8(ElementNamespaceUriUtf8, namespaceUri);

    /// <summary>
    /// Attempts to find a staged attribute by resolved namespace URI and local name and decode its value to a <see cref="string"/>.
    /// </summary>
    public bool TryGetAttributeString(
        ReadOnlySpan<byte> namespaceUriUtf8,
        ReadOnlySpan<byte> localNameUtf8,
        [NotNullWhen(true)] out string? value)
    {
        if (TryGetAttributeValue(namespaceUriUtf8, localNameUtf8, out ReadOnlySpan<byte> valueUtf8))
        {
            value = valueUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(valueUtf8);
            return true;
        }
        value = null;
        return false;
    }

    /// <summary>
    /// Attempts to find a staged attribute by raw UTF-8 QName and decode its value to a <see cref="string"/>.
    /// </summary>
    public bool TryGetAttributeString(
        ReadOnlySpan<byte> qNameUtf8,
        [NotNullWhen(true)] out string? value)
    {
        if (TryGetAttributeValue(qNameUtf8, out ReadOnlySpan<byte> valueUtf8))
        {
            value = valueUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(valueUtf8);
            return true;
        }
        value = null;
        return false;
    }

    /// <summary>Stages the current <see cref="XmlTokenType.StartElement"/> token from <paramref name="reader"/> and resets prior attribute state.</summary>
    public void SetElement(ref readonly Utf8XmlReader reader)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (reader.TokenType != XmlTokenType.StartElement)
            ThrowHelper.ThrowInvalidOperationException("Reader must be positioned on a StartElement token.");

        Clear();

        int nameLen = reader.NameByteLength;
        if ((long)nameLen > _maxBytes)
            throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);

        if (nameLen > 0)
        {
            EnsureByteCapacity(nameLen);
            if (!reader.TryCopyNameTo(_bytes.AsSpan(0, nameLen), out int written) || written != nameLen)
                ThrowHelper.ThrowInvalidOperationException("Failed to copy element name.");
            _bytesUsed = nameLen;
            if (nameLen > _highWaterMark)
                _highWaterMark = nameLen;
        }

        _hasElement = true;
        _elemTokenStartIndex = reader.TokenStartIndex;
        _elemDepth = reader.CurrentDepth;
        _elemNameLen = nameLen;
        _elemColonIndex = nameLen > 0 ? _bytes.AsSpan(0, nameLen).IndexOf((byte)':') : -1;
        _bytesUsedBeforeResolve = _bytesUsed;
    }

    /// <summary>
    /// Stages the current <see cref="XmlTokenType.Attribute"/> token from <paramref name="reader"/> (unescaping/normalizing its value).
    /// When <paramref name="skipNamespaceDeclarations"/> is <see langword="true"/>, <c>xmlns</c>/<c>xmlns:*</c> attributes are ignored after optional caller declaration.
    /// </summary>
    public void AddAttribute(ref readonly Utf8XmlReader reader, bool skipNamespaceDeclarations = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_hasElement || reader.TokenType != XmlTokenType.Attribute)
            ThrowHelper.ThrowInvalidOperationException("Start element must be staged and reader must be positioned on an Attribute token.");

        bool isNsDecl = IsNamespaceDeclarationToken(in reader, out _, out _);
        if (isNsDecl && skipNamespaceDeclarations)
            return;

        if (_namespacesResolved)
        {
            _bytesUsed = _bytesUsedBeforeResolve;
            _elemNsOffset = 0;
            _elemNsLen = 0;
            _namespacesResolved = false;
        }

        int nameLen = reader.NameByteLength;
        int rawValLen = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        bool valueIsEscaped = reader.ValueIsEscaped;

        int nameOffset = _bytesUsed;
        int valOffset;
        int valWritten;

        if ((long)_bytesUsed + nameLen + rawValLen <= _maxBytes)
        {
            EnsureByteCapacity(nameLen + rawValLen);
            byte[] buf = _bytes!;
            if (nameLen > 0 && (!reader.TryCopyNameTo(buf.AsSpan(nameOffset, nameLen), out int nw) || nw != nameLen))
                ThrowHelper.ThrowInvalidOperationException("Failed to copy attribute name.");
            valOffset = nameOffset + nameLen;
            if (rawValLen == 0)
            {
                valWritten = 0;
            }
            else if (!reader.TryCopyValueTo(buf.AsSpan(valOffset, rawValLen), out valWritten))
            {
                ThrowHelper.ThrowInvalidOperationException("Failed to copy attribute value.");
            }
            int newUsed = valOffset + valWritten;
            _bytesUsed = newUsed;
            if (newUsed > _highWaterMark)
                _highWaterMark = newUsed;
        }
        else
        {
            int remaining = _maxBytes - _bytesUsed - nameLen;
            if (remaining < 0 || !valueIsEscaped)
                throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);

            StageBoundedEscapedAttribute(in reader, nameOffset, nameLen, remaining, out valOffset, out valWritten);
        }

        EnsureAttributeCapacity(_attrCount + 1);
        int colonIndex = nameLen > 0 ? _bytes.AsSpan(nameOffset, nameLen).IndexOf((byte)':') : -1;
        _attrs![_attrCount++] = new StagedAttr
        {
            NameOffset = nameOffset,
            NameLength = nameLen,
            ColonIndex = colonIndex,
            ValueOffset = valOffset,
            ValueLength = valWritten,
            NsOffset = 0,
            NsLength = 0,
            TokenStartIndex = reader.TokenStartIndex,
            ValueIsEscaped = valueIsEscaped,
            IsNamespaceDeclaration = isNsDecl,
        };
        _bytesUsedBeforeResolve = _bytesUsed;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void StageBoundedEscapedAttribute(
        ref readonly Utf8XmlReader reader,
        int nameOffset,
        int nameLen,
        int remaining,
        out int valOffset,
        out int valWritten)
    {
        byte[]? rentedScratch = remaining > 512 ? ArrayPool<byte>.Shared.Rent(remaining) : null;
        StackBuffer512<byte> scratchStorage = default;
        Span<byte> scratch = rentedScratch is not null ? rentedScratch.AsSpan(0, remaining) : scratchStorage.AsSpan(remaining);
        try
        {
            if (!reader.TryCopyValueBoundedTo(scratch, out valWritten))
                throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);

            EnsureByteCapacity(nameLen + valWritten);
            byte[] buf = _bytes!;
            if (nameLen > 0 && (!reader.TryCopyNameTo(buf.AsSpan(nameOffset, nameLen), out int nw) || nw != nameLen))
                ThrowHelper.ThrowInvalidOperationException("Failed to copy attribute name.");
            valOffset = nameOffset + nameLen;
            if (valWritten > 0)
                scratch[..valWritten].CopyTo(buf.AsSpan(valOffset));
            int newUsed = valOffset + valWritten;
            _bytesUsed = newUsed;
            if (newUsed > _highWaterMark)
                _highWaterMark = newUsed;
        }
        finally
        {
            if (_zeroBuffersOnDispose)
                CryptographicOperations.ZeroMemory(scratch);
            if (rentedScratch is not null)
                ArrayPool<byte>.Shared.Return(rentedScratch, clearArray: _zeroBuffersOnDispose);
        }
    }

    /// <summary>
    /// Resolves element and non-declaration attribute namespace URIs against <paramref name="resolver"/> (in its current pushed scope).
    /// Throws <see cref="FormatException"/> on unbound prefixes or duplicate expanded attribute names (when <paramref name="checkDuplicateExpandedAttributes"/> is <see langword="true"/>).
    /// </summary>
    public void ResolveNamespaces(Utf8XmlNamespaceResolver resolver, bool checkDuplicateExpandedAttributes = false) =>
        _ = ResolveNamespacesCore(resolver, throwOnUnbound: true, out _, checkDuplicateExpandedAttributes);

    /// <summary>
    /// Attempts to resolve element and non-declaration attribute namespace URIs against <paramref name="resolver"/> (in its current pushed scope)
    /// without throwing on unbound or reserved namespace prefixes.
    /// Returns <see langword="false"/> and sets <paramref name="unboundPrefixUtf8"/> on failure after rolling back partial namespace resolution state.
    /// Duplicate expanded attribute names still throw <see cref="FormatException"/> when <paramref name="checkDuplicateExpandedAttributes"/> is <see langword="true"/>.
    /// </summary>
    public bool TryResolveNamespaces(
        Utf8XmlNamespaceResolver resolver,
        out ReadOnlySpan<byte> unboundPrefixUtf8,
        bool checkDuplicateExpandedAttributes = false) =>
        ResolveNamespacesCore(resolver, throwOnUnbound: false, out unboundPrefixUtf8, checkDuplicateExpandedAttributes);

    private bool ResolveNamespacesCore(
        Utf8XmlNamespaceResolver resolver,
        bool throwOnUnbound,
        out ReadOnlySpan<byte> unboundPrefixUtf8,
        bool checkDuplicateExpandedAttributes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(resolver);
        if (!_hasElement)
            ThrowHelper.ThrowInvalidOperationException("No start element has been staged.");

        unboundPrefixUtf8 = default;

        if (_namespacesResolved)
        {
            _bytesUsed = _bytesUsedBeforeResolve;
            _elemNsOffset = 0;
            _elemNsLen = 0;
            _namespacesResolved = false;
        }
        else
        {
            _bytesUsedBeforeResolve = _bytesUsed;
        }

        try
        {
            ReadOnlySpan<byte> elemPrefix = _elemColonIndex > 0 ? _bytes.AsSpan(0, _elemColonIndex) : default;
            if (!resolver.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> elemNs))
            {
                if (throwOnUnbound)
                    ThrowHelper.ThrowFormatException("Undeclared or reserved XML namespace prefix.");
                ResetResolvedState();
                unboundPrefixUtf8 = _elemColonIndex > 0 ? _bytes.AsSpan(0, _elemColonIndex) : default;
                return false;
            }

            if (!elemNs.IsEmpty)
            {
                if ((long)_bytesUsed + elemNs.Length > _maxBytes)
                    throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);
                EnsureByteCapacity(elemNs.Length);
                int off = _bytesUsed;
                elemNs.CopyTo(_bytes.AsSpan(off));
                _bytesUsed = off + elemNs.Length;
                if (_bytesUsed > _highWaterMark)
                    _highWaterMark = _bytesUsed;
                _elemNsOffset = off;
                _elemNsLen = elemNs.Length;
            }
            else
            {
                _elemNsOffset = 0;
                _elemNsLen = 0;
            }

            if (checkDuplicateExpandedAttributes)
                resolver.BeginAttributeCheck();

            for (int i = 0; i < _attrCount; i++)
            {
                ref StagedAttr attr = ref _attrs![i];
                if (attr.IsNamespaceDeclaration)
                {
                    attr.NsOffset = 0;
                    attr.NsLength = 0;
                    continue;
                }

                ReadOnlySpan<byte> attrPrefix = attr.ColonIndex > 0
                    ? _bytes.AsSpan(attr.NameOffset, attr.ColonIndex)
                    : default;
                if (!resolver.TryLookupNamespace(attrPrefix, isAttribute: true, out ReadOnlySpan<byte> attrNs))
                {
                    if (throwOnUnbound)
                        ThrowHelper.ThrowFormatException("Undeclared or reserved XML namespace prefix.");
                    int failedOffset = attr.NameOffset;
                    int failedLen = attr.ColonIndex > 0 ? attr.ColonIndex : 0;
                    ResetResolvedState();
                    unboundPrefixUtf8 = failedLen > 0 ? _bytes.AsSpan(failedOffset, failedLen) : default;
                    return false;
                }

                if (checkDuplicateExpandedAttributes)
                {
                    ReadOnlySpan<byte> attrLocal = attr.ColonIndex < 0
                        ? _bytes.AsSpan(attr.NameOffset, attr.NameLength)
                        : _bytes.AsSpan(attr.NameOffset + attr.ColonIndex + 1, attr.NameLength - attr.ColonIndex - 1);
                    resolver.AddExpandedAttribute(attrNs, attrLocal);
                }

                if (!attrNs.IsEmpty)
                {
                    if ((long)_bytesUsed + attrNs.Length > _maxBytes)
                        throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);
                    EnsureByteCapacity(attrNs.Length);
                    int off = _bytesUsed;
                    attrNs.CopyTo(_bytes.AsSpan(off));
                    _bytesUsed = off + attrNs.Length;
                    if (_bytesUsed > _highWaterMark)
                        _highWaterMark = _bytesUsed;
                    attr.NsOffset = off;
                    attr.NsLength = attrNs.Length;
                }
                else
                {
                    attr.NsOffset = 0;
                    attr.NsLength = 0;
                }
            }

            _namespacesResolved = true;
            return true;
        }
        catch
        {
            ResetResolvedState();
            throw;
        }
    }

    private void ResetResolvedState()
    {
        _bytesUsed = _bytesUsedBeforeResolve;
        _elemNsOffset = 0;
        _elemNsLen = 0;
        _namespacesResolved = false;
        for (int i = 0; i < _attrCount; i++)
        {
            _attrs![i].NsOffset = 0;
            _attrs![i].NsLength = 0;
        }
    }

    private static bool EqualsUtf8(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> expected)
    {
        if (utf8.Length == expected.Length)
            return Ascii.Equals(utf8, expected);
        if (utf8.Length < expected.Length || Ascii.IsValid(expected))
            return false;

        int bytePos = 0;
        StackBuffer4<byte> runeStorage = default;
        Span<byte> runeBytes = runeStorage.AsSpan();
        int i = 0;
        while (i < expected.Length)
        {
            if (Rune.DecodeFromUtf16(expected[i..], out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            if (!rune.TryEncodeToUtf8(runeBytes, out int len))
                return false;
            if (bytePos + len > utf8.Length || !utf8.Slice(bytePos, len).SequenceEqual(runeBytes[..len]))
                return false;
            bytePos += len;
            i += consumed;
        }
        return bytePos == utf8.Length;
    }

    /// <summary>
    /// Convenience single-buffer helper: stages <see cref="XmlTokenType.StartElement"/>, consumes all subsequent
    /// <see cref="XmlTokenType.Attribute"/> tokens, declares <c>xmlns</c> bindings on <paramref name="resolver"/> (if non-null),
    /// resolves namespaces, and leaves <paramref name="reader"/> positioned on the first non-attribute token (returning <see langword="false"/> at EOF/incomplete chunk).
    /// </summary>
    public bool TryReadStartTag(
        ref Utf8XmlReader reader,
        Utf8XmlNamespaceResolver? resolver = null,
        bool stageNamespaceDeclarations = false,
        bool checkDuplicateExpandedAttributes = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (reader.TokenType != XmlTokenType.StartElement)
            ThrowHelper.ThrowInvalidOperationException("Reader must be positioned on a StartElement token.");

        bool pushed = false;
        try
        {
            SetElement(in reader);
            if (resolver is not null)
            {
                resolver.PushScope();
                pushed = true;
            }

            while (true)
            {
                if (!reader.Read())
                {
                    if (pushed)
                        resolver!.PopScope();
                    Clear();
                    return false;
                }

                if (reader.TokenType != XmlTokenType.Attribute)
                    break;

                if (resolver is not null)
                {
                    if (IsNamespaceDeclarationToken(in reader, out int prefixLen, out int localLen))
                    {
                        if (prefixLen == 0)
                        {
                            _ = resolver.DeclareAttributeValue(ReadOnlySpan<byte>.Empty, ref reader);
                        }
                        else
                        {
                            DeclarePrefixedNamespace(resolver, localLen, ref reader);
                        }

                        if (stageNamespaceDeclarations)
                            AddAttribute(in reader, skipNamespaceDeclarations: false);
                    }
                    else
                    {
                        AddAttribute(in reader, skipNamespaceDeclarations: false);
                    }
                }
                else
                {
                    AddAttribute(in reader, skipNamespaceDeclarations: !stageNamespaceDeclarations);
                }
            }

            if (resolver is not null)
                ResolveNamespaces(resolver, checkDuplicateExpandedAttributes);

            return true;
        }
        catch
        {
            if (pushed)
                resolver!.PopScope();
            Clear();
            throw;
        }
    }

    /// <summary>Clears staged element and attribute state while retaining pooled buffers for reuse.</summary>
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_zeroBuffersOnDispose && _bytes is not null && _highWaterMark > 0)
            CryptographicOperations.ZeroMemory(_bytes.AsSpan(0, Math.Min(_highWaterMark, _bytes.Length)));

        _bytesUsed = 0;
        _highWaterMark = 0;
        _bytesUsedBeforeResolve = 0;
        _attrCount = 0;
        _hasElement = false;
        _elemTokenStartIndex = 0;
        _elemDepth = 0;
        _elemNameLen = 0;
        _elemColonIndex = -1;
        _elemNsOffset = 0;
        _elemNsLen = 0;
        _namespacesResolved = false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_bytes is not null)
        {
            if (_zeroBuffersOnDispose && _highWaterMark > 0)
                CryptographicOperations.ZeroMemory(_bytes.AsSpan(0, Math.Min(_highWaterMark, _bytes.Length)));
            ArrayPool<byte>.Shared.Return(_bytes, clearArray: _zeroBuffersOnDispose);
            _bytes = null;
        }

        if (_attrs is not null)
        {
            ArrayPool<StagedAttr>.Shared.Return(_attrs, clearArray: _zeroBuffersOnDispose);
            _attrs = null;
        }

        _bytesUsed = 0;
        _highWaterMark = 0;
        _bytesUsedBeforeResolve = 0;
        _attrCount = 0;
        _hasElement = false;
        _elemTokenStartIndex = 0;
        _elemDepth = 0;
        _elemNameLen = 0;
        _elemColonIndex = -1;
        _elemNsOffset = 0;
        _elemNsLen = 0;
        _namespacesResolved = false;
    }

    private ref readonly StagedAttr GetAttributeRef(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)_attrCount)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(index));
        return ref _attrs![index];
    }

    private void DeclarePrefixedNamespace(Utf8XmlNamespaceResolver resolver, int localLen, ref Utf8XmlReader reader)
    {
        byte[]? rented = localLen > StackLocalNameThreshold ? ArrayPool<byte>.Shared.Rent(localLen) : null;
        StackBuffer256<byte> localStorage = default;
        Span<byte> localBuf = rented is not null ? rented.AsSpan(0, localLen) : localStorage.AsSpan(localLen);
        try
        {
            if (!reader.TryCopyLocalNameTo(localBuf, out int written) || written != localLen)
                ThrowHelper.ThrowInvalidOperationException("Failed to copy namespace prefix.");
            _ = resolver.DeclareAttributeValue(localBuf, ref reader);
        }
        finally
        {
            if (_zeroBuffersOnDispose)
                CryptographicOperations.ZeroMemory(localBuf);
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: _zeroBuffersOnDispose);
        }
    }

    private static bool IsNamespaceDeclarationToken(ref readonly Utf8XmlReader reader, out int prefixLen, out int localLen)
    {
        prefixLen = reader.PrefixByteLength;
        localLen = reader.LocalNameByteLength;
        if (prefixLen == 0)
        {
            if (localLen != 5)
                return false;
            StackBuffer8<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(5);
            return reader.TryCopyLocalNameTo(buf, out int written) &&
                   written == 5 &&
                   buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8);
        }
        if (prefixLen == 5)
        {
            StackBuffer8<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(5);
            return reader.TryCopyPrefixTo(buf, out int written) &&
                   written == 5 &&
                   buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8);
        }
        return false;
    }

    private void EnsureByteCapacity(int additionalBytes)
    {
        if (additionalBytes <= 0)
            return;

        long required = (long)_bytesUsed + additionalBytes;
        if (required > _maxBytes)
            throw new XmlProcessingException("Start tag staging buffer exceeded configured maximum bytes.", XmlProcessingFailureKind.MaxSizeExceeded);

        byte[]? current = _bytes;
        if (current is not null && required <= current.Length)
            return;

        int nextLen = current is null
            ? Math.Min(_maxBytes, Math.Max(512, (int)required))
            : (int)Math.Min(_maxBytes, Math.Max((long)current.Length * 2L, required));
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextLen);
        if (current is not null)
        {
            if (_bytesUsed > 0)
                current.AsSpan(0, _bytesUsed).CopyTo(grown);
            if (_zeroBuffersOnDispose && _highWaterMark > 0)
                CryptographicOperations.ZeroMemory(current.AsSpan(0, Math.Min(_highWaterMark, current.Length)));
            ArrayPool<byte>.Shared.Return(current, clearArray: _zeroBuffersOnDispose);
        }
        _bytes = grown;
        _highWaterMark = _bytesUsed;
    }

    private void EnsureAttributeCapacity(int required)
    {
        StagedAttr[]? current = _attrs;
        if (current is not null && required <= current.Length)
            return;

        int nextLen = current is null ? Math.Max(16, required) : Math.Max(current.Length * 2, required);
        StagedAttr[] grown = ArrayPool<StagedAttr>.Shared.Rent(nextLen);
        if (current is not null)
        {
            if (_attrCount > 0)
                current.AsSpan(0, _attrCount).CopyTo(grown);
            ArrayPool<StagedAttr>.Shared.Return(current, clearArray: _zeroBuffersOnDispose);
        }
        _attrs = grown;
    }
}
