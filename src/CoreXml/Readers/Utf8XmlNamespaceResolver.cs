using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// A reusable, UTF-8-native XML Namespaces 1.0 scope and resolver for <see cref="Utf8XmlReader"/> consumers.
/// Stores active namespace bindings and per-element expanded-attribute scratch in pooled byte buffers with
/// zero per-tag <see cref="string"/> allocations.
/// </summary>
public sealed class Utf8XmlNamespaceResolver : IDisposable
{
    private const int InitialByteCapacity = 512;
    private const int InitialBindingCapacity = 16;
    private const int LinearPrefixThreshold = 16;
    private const int LinearInheritedThreshold = 32;
    private const int InitialAttrCapacity = 16;
    private const int LinearAttrThreshold = 32;
    private const int StackUtf8Threshold = 256;

    private readonly int _maxBindings;
    private readonly XmlVersion _xmlVersion;

    private byte[]? _byteBuffer;
    private int _bytesUsed;
    private Binding[]? _bindings;
    private int _bindingCount;
    private int _defaultBindingIndex = -1;
    private int _prefixedBindingCount;
    private int[]? _prefixBuckets;
    private int _prefixBucketCapacity;
    private int _depth;

    private byte[]? _attrBytes;
    private int _attrBytesUsed;
    private ExpandedAttr[]? _attrs;
    private int _attrCount;
    private int[]? _attrBuckets;
    private int _attrBucketCapacity;

    private bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Binding(
        int depth,
        int byteStart,
        int prefixLength,
        int uriLength,
        int prefixHash,
        int prevSamePrefixIndex,
        int prevInBucket)
    {
        public readonly int Depth = depth;
        public readonly int ByteStart = byteStart;
        public readonly int PrefixLength = prefixLength;
        public readonly int UriLength = uriLength;
        public readonly int PrefixHash = prefixHash;
        public readonly int PrevSamePrefixIndex = prevSamePrefixIndex;
        public readonly int PrevInBucket = prevInBucket;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct ExpandedAttr(int nsOffset, int nsLength, int localOffset, int localLength, int hash)
    {
        public readonly int NsOffset = nsOffset;
        public readonly int NsLength = nsLength;
        public readonly int LocalOffset = localOffset;
        public readonly int LocalLength = localLength;
        public readonly int Hash = hash;
    }

    /// <summary>Gets the built-in <c>xml</c> prefix in UTF-8.</summary>
    public static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;

    /// <summary>Gets the reserved <c>xmlns</c> prefix in UTF-8.</summary>
    public static ReadOnlySpan<byte> XmlnsPrefixUtf8 => "xmlns"u8;

    /// <summary>Gets the built-in <c>http://www.w3.org/XML/1998/namespace</c> URI in UTF-8.</summary>
    public static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

    /// <summary>Gets the reserved <c>http://www.w3.org/2000/xmlns/</c> URI in UTF-8.</summary>
    public static ReadOnlySpan<byte> XmlnsNamespaceUtf8 => "http://www.w3.org/2000/xmlns/"u8;

    /// <summary>Initializes a new <see cref="Utf8XmlNamespaceResolver"/> with an optional maximum active binding count.</summary>
    /// <param name="maxBindings">Maximum number of simultaneously in-scope namespace declarations permitted (default 65,536).</param>
    public Utf8XmlNamespaceResolver(int maxBindings = 65_536)
        : this(maxBindings, XmlVersion.Xml10)
    {
    }

    /// <summary>Initializes a new <see cref="Utf8XmlNamespaceResolver"/> with the specified maximum active binding count and XML version (XML 1.0 or Namespaces 1.1).</summary>
    public Utf8XmlNamespaceResolver(int maxBindings, XmlVersion xmlVersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBindings);
        if (xmlVersion is not (XmlVersion.Xml10 or XmlVersion.Xml11))
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(xmlVersion));
        _maxBindings = maxBindings;
        _xmlVersion = xmlVersion;
    }

    /// <summary>Gets the configured XML version (Namespaces 1.0 or Namespaces 1.1).</summary>
    public XmlVersion XmlVersion => _xmlVersion;

    /// <summary>Gets the configured maximum number of simultaneously active namespace bindings.</summary>
    public int MaxBindings => _maxBindings;

    /// <summary>Gets the current pushed element scope depth (0 when outside any element).</summary>
    public int CurrentDepth
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _depth;
        }
    }

    /// <summary>Gets the number of currently active namespace bindings across all pushed scopes.</summary>
    public int BindingCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _bindingCount;
        }
    }

    /// <summary>Gets a value indicating whether any explicit namespace bindings are currently in scope.</summary>
    public bool HasBindings
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _bindingCount > 0;
        }
    }

    /// <summary>
    /// Determines whether an attribute's UTF-8 prefix and local name represent an XML namespace declaration
    /// (<c>xmlns</c> or <c>xmlns:prefix</c>), returning the declared prefix (empty for default namespace).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNamespaceDeclaration(
        ReadOnlySpan<byte> prefixUtf8,
        ReadOnlySpan<byte> localNameUtf8,
        out ReadOnlySpan<byte> declaredPrefixUtf8)
    {
        if (prefixUtf8.IsEmpty && localNameUtf8.SequenceEqual(XmlnsPrefixUtf8))
        {
            declaredPrefixUtf8 = default;
            return true;
        }

        if (prefixUtf8.SequenceEqual(XmlnsPrefixUtf8))
        {
            declaredPrefixUtf8 = localNameUtf8;
            return true;
        }

        declaredPrefixUtf8 = default;
        return false;
    }

    /// <summary>Enters a new element namespace scope.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushScope()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _depth = checked(_depth + 1);
    }

    /// <summary>Exits the current element namespace scope, reclaiming all bindings declared at this depth.</summary>
    public void PopScope()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("Cannot pop namespace scope when depth is zero.");

        int depth = _depth;
        int count = _bindingCount;
        if (count > 0)
        {
            Binding[] bindings = _bindings!;
            int[]? buckets = _prefixBucketCapacity > 0 ? _prefixBuckets : null;
            int mask = _prefixBucketCapacity - 1;
            int newBytesUsed = _bytesUsed;
            while (count > 0 && bindings[count - 1].Depth == depth)
            {
                count--;
                ref readonly Binding b = ref bindings[count];
                newBytesUsed = b.ByteStart;
                if (b.PrefixLength == 0)
                {
                    _defaultBindingIndex = b.PrevSamePrefixIndex;
                }
                else
                {
                    _prefixedBindingCount--;
                    buckets?[b.PrefixHash & mask] = b.PrevInBucket;
                }
            }
            _bindingCount = count;
            _bytesUsed = newBytesUsed;
        }

        _depth = depth - 1;
        _attrCount = 0;
        _attrBytesUsed = 0;
        _attrBucketCapacity = 0;
    }

    /// <summary>
    /// Declares a namespace binding in the current scope, enforcing Namespaces in XML 1.0 reservation
    /// and undeclaration rules as well as <see cref="MaxBindings"/>.
    /// </summary>
    /// <param name="prefixUtf8">Declared prefix in UTF-8, or empty for the default namespace (<c>xmlns="..."</c>).</param>
    /// <param name="namespaceUriUtf8">Unescaped namespace URI in UTF-8.</param>
    /// <exception cref="InvalidOperationException">No scope is currently active (<see cref="CurrentDepth"/> is 0).</exception>
    /// <exception cref="FormatException">The binding violates Namespaces in XML 1.0 rules.</exception>
    /// <exception cref="XmlProcessingException">Adding the binding would exceed <see cref="MaxBindings"/>.</exception>
    public void Declare(ReadOnlySpan<byte> prefixUtf8, ReadOnlySpan<byte> namespaceUriUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("PushScope must be called before declaring a namespace binding.");

        if (!IsValidDeclarationUtf8(prefixUtf8, namespaceUriUtf8, _xmlVersion == XmlVersion.Xml11))
            ThrowHelper.ThrowFormatException("Invalid XML namespace binding.");

        if (_bindingCount >= _maxBindings)
            throw new XmlProcessingException("XML namespace binding quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

        int neededBytes = checked(prefixUtf8.Length + namespaceUriUtf8.Length);
        EnsureByteCapacity(neededBytes);
        EnsureBindingCapacity(_bindingCount + 1);

        int nextPrefixed = _prefixedBindingCount + (prefixUtf8.IsEmpty ? 0 : 1);
        if (_prefixBucketCapacity == 0)
        {
            if (nextPrefixed > LinearPrefixThreshold || (nextPrefixed > 0 && _bindingCount >= LinearPrefixThreshold))
                RebuildPrefixBuckets(nextPrefixed);
        }
        else if (!prefixUtf8.IsEmpty && nextPrefixed > _prefixBucketCapacity && _prefixBucketCapacity < (1 << 30))
        {
            RebuildPrefixBuckets(nextPrefixed);
        }

        int byteStart = _bytesUsed;
        if (!prefixUtf8.IsEmpty)
            prefixUtf8.CopyTo(_byteBuffer.AsSpan(byteStart));
        if (!namespaceUriUtf8.IsEmpty)
            namespaceUriUtf8.CopyTo(_byteBuffer.AsSpan(byteStart + prefixUtf8.Length));
        _bytesUsed = byteStart + neededBytes;

        int idx = _bindingCount;
        if (prefixUtf8.IsEmpty)
        {
            int prevSame = _defaultBindingIndex;
            _bindings![idx] = new Binding(_depth, byteStart, 0, namespaceUriUtf8.Length, prefixHash: 0, prevSamePrefixIndex: prevSame, prevInBucket: -1);
            _defaultBindingIndex = idx;
            _bindingCount = idx + 1;
        }
        else
        {
            int hash = HashPrefix(prefixUtf8);
            int prevInBucket = -1;
            if (_prefixBucketCapacity > 0)
            {
                int slot = hash & (_prefixBucketCapacity - 1);
                prevInBucket = _prefixBuckets![slot];
                _prefixBuckets[slot] = idx;
            }
            _bindings![idx] = new Binding(_depth, byteStart, prefixUtf8.Length, namespaceUriUtf8.Length, hash, prevSamePrefixIndex: -1, prevInBucket: prevInBucket);
            _bindingCount = idx + 1;
            _prefixedBindingCount = nextPrefixed;
        }
    }

    /// <summary>
    /// Declares a namespace binding in the current scope from UTF-16 character spans without heap-allocating
    /// temporary UTF-8 buffers for typical prefix and URI lengths.
    /// </summary>
    public void Declare(ReadOnlySpan<char> prefix, ReadOnlySpan<char> namespaceUri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        StackBuffer64<byte> prefixStorage = default;
        StackBuffer256<byte> uriStorage = default;
        Span<byte> prefixStack = prefixStorage.AsSpan();
        Span<byte> uriStack = uriStorage.AsSpan(StackUtf8Threshold);
        byte[]? rentedPrefix = null;
        byte[]? rentedUri = null;
        try
        {
            ReadOnlySpan<byte> prefixUtf8 = EncodeUtf8(prefix, prefixStack, ref rentedPrefix);
            ReadOnlySpan<byte> uriUtf8 = EncodeUtf8(namespaceUri, uriStack, ref rentedUri);
            Declare(prefixUtf8, uriUtf8);
        }
        finally
        {
            if (rentedPrefix is not null) ZeroingArrayPool.Return(rentedPrefix);
            if (rentedUri is not null) ZeroingArrayPool.Return(rentedUri);
        }
    }

    /// <summary>
    /// Declares a namespace binding in the current scope using a UTF-8 prefix span and a UTF-16 namespace URI span
    /// without heap-allocating temporary UTF-8 buffers for typical URI lengths.
    /// </summary>
    public void Declare(ReadOnlySpan<byte> prefixUtf8, ReadOnlySpan<char> namespaceUri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        StackBuffer256<byte> uriStorage = default;
        Span<byte> uriStack = uriStorage.AsSpan(StackUtf8Threshold);
        byte[]? rentedUri = null;
        try
        {
            ReadOnlySpan<byte> uriUtf8 = EncodeUtf8(namespaceUri, uriStack, ref rentedUri);
            Declare(prefixUtf8, uriUtf8);
        }
        finally
        {
            if (rentedUri is not null) ZeroingArrayPool.Return(rentedUri);
        }
    }

    /// <summary>
    /// If the attribute is a namespace declaration (<c>xmlns</c> or <c>xmlns:*</c>), validates and declares it
    /// in the current scope and returns <see langword="true"/>; otherwise returns <see langword="false"/>.
    /// </summary>
    public bool TryDeclare(
        ReadOnlySpan<byte> prefixUtf8,
        ReadOnlySpan<byte> localNameUtf8,
        ReadOnlySpan<byte> valueUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNamespaceDeclaration(prefixUtf8, localNameUtf8, out ReadOnlySpan<byte> declaredPrefix))
            return false;

        Declare(declaredPrefix, valueUtf8);
        return true;
    }

    /// <summary>
    /// If the UTF-16 attribute name is a namespace declaration (<c>xmlns</c> or <c>xmlns:*</c>), validates and declares
    /// it in the current scope and returns <see langword="true"/>; otherwise returns <see langword="false"/>.
    /// </summary>
    public bool TryDeclare(
        ReadOnlySpan<char> prefix,
        ReadOnlySpan<char> localName,
        ReadOnlySpan<char> value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (prefix.IsEmpty && localName is "xmlns")
        {
            Declare(ReadOnlySpan<byte>.Empty, value);
            return true;
        }

        if (prefix is "xmlns")
        {
            Declare(localName, value);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Declares a namespace binding in the current scope using the current <see cref="XmlTokenType.Attribute"/>
    /// token's value from <paramref name="reader"/> (unescaping XML character and entity references in a pooled or
    /// stack-allocated buffer when required), and returns the stored unescaped UTF-8 namespace URI span.
    /// </summary>
    /// <remarks>
    /// The returned span remains valid until the next <see cref="Declare(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>,
    /// <see cref="PopScope"/>, <see cref="Reset"/>, or <see cref="Dispose"/> call.
    /// </remarks>
    public ReadOnlySpan<byte> DeclareAttributeValue(
        scoped ReadOnlySpan<byte> declaredPrefixUtf8,
        ref Utf8XmlReader reader)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (reader.TokenType != XmlTokenType.Attribute)
            ThrowHelper.ThrowInvalidOperationException("Reader must be positioned on an Attribute token.");

        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            Declare(declaredPrefixUtf8, reader.ValueSpan);
            GetBinding(_bindingCount - 1, out _, out _, out ReadOnlySpan<byte> stored);
            return stored;
        }

        int rawLen = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        StackBuffer256<byte> scratchStorage = default;
        Span<byte> stackScratch = scratchStorage.AsSpan(StackUtf8Threshold);
        byte[]? rented = rawLen > stackScratch.Length ? ArrayPool<byte>.Shared.Rent(rawLen) : null;
        Span<byte> dest = rented is not null ? rented.AsSpan(0, rawLen) : stackScratch;
        try
        {
            if (!reader.TryCopyValueTo(dest, out int written))
                ThrowHelper.ThrowFormatException("Invalid escaped XML namespace attribute value.");
            Declare(declaredPrefixUtf8, dest[..written]);
            GetBinding(_bindingCount - 1, out _, out _, out ReadOnlySpan<byte> storedUri);
            return storedUri;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>
    /// Resolves <paramref name="prefixUtf8"/> in the current namespace scope without allocating.
    /// The returned span remains valid until the next <see cref="Declare(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>, <see cref="PopScope"/>,
    /// <see cref="Reset"/>, or <see cref="Dispose"/> call.
    /// </summary>
    public bool TryLookupNamespace(
        ReadOnlySpan<byte> prefixUtf8,
        bool isAttribute,
        out ReadOnlySpan<byte> namespaceUriUtf8) =>
        TryLookupNamespaceCore(prefixUtf8, isAttribute, out namespaceUriUtf8);

    private bool TryLookupNamespaceCore(
        scoped ReadOnlySpan<byte> prefixUtf8,
        bool isAttribute,
        out ReadOnlySpan<byte> namespaceUriUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (prefixUtf8.IsEmpty)
        {
            if (isAttribute)
            {
                namespaceUriUtf8 = default;
                return true;
            }

            int defaultIdx = _defaultBindingIndex;
            if (defaultIdx >= 0)
            {
                ref readonly Binding b = ref _bindings![defaultIdx];
                namespaceUriUtf8 = b.UriLength == 0 ? default : _byteBuffer!.AsSpan(b.ByteStart, b.UriLength);
                return true;
            }

            namespaceUriUtf8 = default;
            return true;
        }

        if (prefixUtf8.SequenceEqual(XmlPrefixUtf8))
        {
            namespaceUriUtf8 = XmlNamespaceUtf8;
            return true;
        }

        if (prefixUtf8.SequenceEqual(XmlnsPrefixUtf8))
        {
            namespaceUriUtf8 = default;
            return false;
        }

        int idx = FindActivePrefixedBindingIndex(prefixUtf8);
        if (idx >= 0)
        {
            ref readonly Binding b = ref _bindings![idx];
            if (_xmlVersion == XmlVersion.Xml11 && b.UriLength == 0)
            {
                namespaceUriUtf8 = default;
                return false;
            }
            namespaceUriUtf8 = _byteBuffer!.AsSpan(b.ByteStart + b.PrefixLength, b.UriLength);
            return true;
        }

        namespaceUriUtf8 = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HashPrefix(ReadOnlySpan<byte> prefixUtf8)
    {
        var hc = new HashCode();
        hc.AddBytes(prefixUtf8);
        return hc.ToHashCode();
    }

    private int FindActivePrefixedBindingIndex(ReadOnlySpan<byte> prefixUtf8)
    {
        if (_prefixedBindingCount == 0)
            return -1;

        int bucketCapacity = _prefixBucketCapacity;
        if (bucketCapacity > 0)
            return FindActivePrefixedBindingIndexHashed(prefixUtf8, HashPrefix(prefixUtf8), bucketCapacity);

        Binding[] bindings = _bindings!;
        byte[] buffer = _byteBuffer!;
        for (int i = _bindingCount - 1; i >= 0; i--)
        {
            ref readonly Binding b = ref bindings[i];
            if (b.PrefixLength == prefixUtf8.Length &&
                buffer.AsSpan(b.ByteStart, b.PrefixLength).SequenceEqual(prefixUtf8))
            {
                return i;
            }
        }

        return -1;
    }

    private int FindActivePrefixedBindingIndex(ReadOnlySpan<byte> prefixUtf8, int prefixHash)
    {
        if (_prefixedBindingCount == 0)
            return -1;

        int bucketCapacity = _prefixBucketCapacity;
        if (bucketCapacity > 0)
            return FindActivePrefixedBindingIndexHashed(prefixUtf8, prefixHash, bucketCapacity);

        Binding[] bindings = _bindings!;
        byte[] buffer = _byteBuffer!;
        for (int i = _bindingCount - 1; i >= 0; i--)
        {
            ref readonly Binding b = ref bindings[i];
            if (b.PrefixLength == prefixUtf8.Length &&
                b.PrefixHash == prefixHash &&
                buffer.AsSpan(b.ByteStart, b.PrefixLength).SequenceEqual(prefixUtf8))
            {
                return i;
            }
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FindActivePrefixedBindingIndexHashed(ReadOnlySpan<byte> prefixUtf8, int prefixHash, int bucketCapacity)
    {
        Binding[] bindings = _bindings!;
        byte[] buffer = _byteBuffer!;
        int i = _prefixBuckets![prefixHash & (bucketCapacity - 1)];
        while (i >= 0)
        {
            ref readonly Binding b = ref bindings[i];
            if (b.PrefixHash == prefixHash &&
                b.PrefixLength == prefixUtf8.Length &&
                buffer.AsSpan(b.ByteStart, b.PrefixLength).SequenceEqual(prefixUtf8))
            {
                return i;
            }
            i = b.PrevInBucket;
        }
        return -1;
    }

    /// <summary>
    /// Resolves <paramref name="prefixUtf8"/> in the current namespace scope, throwing <see cref="FormatException"/>
    /// if the prefix is undeclared or reserved (<c>xmlns</c>).
    /// </summary>
    public ReadOnlySpan<byte> LookupNamespace(ReadOnlySpan<byte> prefixUtf8, bool isAttribute = false)
    {
        if (!TryLookupNamespace(prefixUtf8, isAttribute, out ReadOnlySpan<byte> uri))
            ThrowHelper.ThrowFormatException("Undeclared or reserved XML namespace prefix.");
        return uri;
    }

    /// <summary>
    /// Resolves a UTF-16 <paramref name="prefix"/> in the current namespace scope without allocating temporary
    /// UTF-8 buffers for typical prefix lengths. The returned span remains valid until the next <see cref="Declare(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>,
    /// <see cref="PopScope"/>, <see cref="Reset"/>, or <see cref="Dispose"/> call.
    /// </summary>
    public bool TryLookupNamespace(
        ReadOnlySpan<char> prefix,
        bool isAttribute,
        out ReadOnlySpan<byte> namespaceUriUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (prefix.IsEmpty)
            return TryLookupNamespaceCore([], isAttribute, out namespaceUriUtf8);

        StackBuffer64<byte> prefixStorage = default;
        Span<byte> prefixStack = prefixStorage.AsSpan();
        byte[]? rentedPrefix = null;
        try
        {
            ReadOnlySpan<byte> prefixUtf8 = EncodeUtf8(prefix, prefixStack, ref rentedPrefix);
            return TryLookupNamespaceCore(prefixUtf8, isAttribute, out namespaceUriUtf8);
        }
        finally
        {
            if (rentedPrefix is not null) ZeroingArrayPool.Return(rentedPrefix);
        }
    }

    /// <summary>
    /// Resolves a UTF-16 <paramref name="prefix"/> in the current namespace scope and decodes the resolved
    /// namespace URI to a <see cref="string"/> without heap-allocating temporary UTF-8 prefix buffers.
    /// </summary>
    public bool TryLookupNamespace(
        ReadOnlySpan<char> prefix,
        bool isAttribute,
        [NotNullWhen(true)] out string? namespaceUri)
    {
        if (TryLookupNamespace(prefix, isAttribute, out ReadOnlySpan<byte> uriUtf8))
        {
            namespaceUri = uriUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriUtf8);
            return true;
        }

        namespaceUri = null;
        return false;
    }

    /// <summary>
    /// Resolves a UTF-16 <paramref name="prefix"/> in the current namespace scope, throwing <see cref="FormatException"/>
    /// if the prefix is undeclared or reserved (<c>xmlns</c>).
    /// </summary>
    public string LookupNamespace(ReadOnlySpan<char> prefix, bool isAttribute = false)
    {
        if (!TryLookupNamespace(prefix, isAttribute, out string? uri))
            ThrowHelper.ThrowFormatException("Undeclared or reserved XML namespace prefix.");
        return uri;
    }

    /// <summary>
    /// Resolves <paramref name="prefixUtf8"/> in the current namespace scope, returning an empty span when the prefix
    /// is undeclared, reserved (<c>xmlns</c>), or unbound.
    /// </summary>
    public ReadOnlySpan<byte> LookupNamespaceOrEmpty(scoped ReadOnlySpan<byte> prefixUtf8, bool isAttribute = false) =>
        TryLookupNamespaceCore(prefixUtf8, isAttribute, out ReadOnlySpan<byte> uri) ? uri : default;

    /// <summary>
    /// Resolves a UTF-16 <paramref name="prefix"/> in the current namespace scope, returning <see cref="string.Empty"/>
    /// when the prefix is undeclared, reserved (<c>xmlns</c>), or unbound.
    /// </summary>
    public string LookupNamespaceOrEmpty(ReadOnlySpan<char> prefix, bool isAttribute = false)
    {
        if (prefix.IsEmpty && isAttribute)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return string.Empty;
        }

        return TryLookupNamespace(prefix, isAttribute, out string? uri) ? uri : string.Empty;
    }

    /// <summary>
    /// Attempts to find an in-scope, unshadowed prefix bound to <paramref name="namespaceUriUtf8"/>.
    /// </summary>
    public bool TryLookupPrefix(ReadOnlySpan<byte> namespaceUriUtf8, out ReadOnlySpan<byte> prefixUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (namespaceUriUtf8.SequenceEqual(XmlNamespaceUtf8))
        {
            prefixUtf8 = XmlPrefixUtf8;
            return true;
        }

        if (namespaceUriUtf8.IsEmpty)
        {
            if (TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defUri) &&
                defUri.IsEmpty)
            {
                prefixUtf8 = default;
                return true;
            }
            prefixUtf8 = default;
            return false;
        }

        if (_bindingCount > 0)
        {
            Binding[] bindings = _bindings!;
            byte[] buffer = _byteBuffer!;
            for (int i = _bindingCount - 1; i >= 0; i--)
            {
                ref readonly Binding b = ref bindings[i];
                if (b.UriLength != namespaceUriUtf8.Length ||
                    !buffer.AsSpan(b.ByteStart + b.PrefixLength, b.UriLength).SequenceEqual(namespaceUriUtf8))
                {
                    continue;
                }

                if (b.PrefixLength == 0)
                {
                    if (i == _defaultBindingIndex)
                    {
                        prefixUtf8 = default;
                        return true;
                    }
                    continue;
                }

                ReadOnlySpan<byte> candidatePrefix = buffer.AsSpan(b.ByteStart, b.PrefixLength);
                if (FindActivePrefixedBindingIndex(candidatePrefix, b.PrefixHash) == i)
                {
                    prefixUtf8 = candidatePrefix;
                    return true;
                }
            }
        }

        prefixUtf8 = default;
        return false;
    }

    /// <summary>
    /// Reads the active binding at <paramref name="index"/> (<c>0 &lt;= index &lt; BindingCount</c>) without allocating.
    /// </summary>
    public void GetBinding(int index, out int depth, out ReadOnlySpan<byte> prefixUtf8, out ReadOnlySpan<byte> namespaceUriUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)_bindingCount)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(index));

        ref readonly Binding b = ref _bindings![index];
        byte[] buffer = _byteBuffer!;
        depth = b.Depth;
        prefixUtf8 = b.PrefixLength == 0 ? default : buffer.AsSpan(b.ByteStart, b.PrefixLength);
        namespaceUriUtf8 = b.UriLength == 0 ? default : buffer.AsSpan(b.ByteStart + b.PrefixLength, b.UriLength);
    }

    /// <summary>
    /// Writes a single leading-space-prefixed XML namespace declaration (<c> xmlns="..."</c> or
    /// <c> xmlns:prefix="..."</c>) with XML-escaped attribute value directly into <paramref name="destination"/>
    /// without wrapping in a dummy element.
    /// </summary>
    public static void WriteDeclaration(
        IBufferWriter<byte> destination,
        ReadOnlySpan<byte> prefixUtf8,
        ReadOnlySpan<byte> namespaceUriUtf8)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!prefixUtf8.IsEmpty && !XmlName.IsValidNCName(prefixUtf8))
            ThrowHelper.ThrowArgumentException("An XML 1.0 Fifth Edition NCName namespace prefix is required.", nameof(prefixUtf8));
        if (!IsValidDeclarationUtf8(prefixUtf8, namespaceUriUtf8, xml11: false))
            ThrowHelper.ThrowArgumentException("Invalid XML namespace declaration.", nameof(prefixUtf8));

        if (prefixUtf8.IsEmpty)
        {
            Utf8XmlWriter.WriteValidatedAttributeFragment(destination, XmlnsPrefixUtf8, namespaceUriUtf8);
            return;
        }

        int nameByteLen = checked(6 + prefixUtf8.Length);
        StackBuffer128<byte> nameStorage = default;
        Span<byte> nameStack = nameStorage.AsSpan();
        byte[]? rentedName = nameByteLen > nameStack.Length ? ArrayPool<byte>.Shared.Rent(nameByteLen) : null;
        Span<byte> nameBuf = rentedName is not null ? rentedName.AsSpan(0, nameByteLen) : nameStack[..nameByteLen];
        try
        {
            "xmlns:"u8.CopyTo(nameBuf);
            prefixUtf8.CopyTo(nameBuf[6..]);
            Utf8XmlWriter.WriteValidatedAttributeFragment(destination, nameBuf, namespaceUriUtf8);
        }
        finally
        {
            if (rentedName is not null)
                ZeroingArrayPool.Return(rentedName);
            else
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(nameBuf);
        }
    }

    /// <summary>
    /// Writes a single leading-space-prefixed XML namespace declaration (<c> xmlns="..."</c> or
    /// <c> xmlns:prefix="..."</c>) from UTF-16 spans directly into <paramref name="destination"/>
    /// without allocating concatenated strings or wrapping in a dummy element.
    /// </summary>
    public static void WriteDeclaration(
        IBufferWriter<byte> destination,
        ReadOnlySpan<char> prefix,
        ReadOnlySpan<char> namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(destination);

        StackBuffer64<byte> pfxStorage = default;
        Span<byte> pfxStack = pfxStorage.AsSpan();
        StackBuffer256<byte> uriStorage = default;
        Span<byte> uriStack = uriStorage.AsSpan();
        byte[]? rentedPfx = null;
        byte[]? rentedUri = null;
        try
        {
            ReadOnlySpan<byte> pfxUtf8 = Utf8XmlWriter.EncodeStrictUtf8(prefix, pfxStack, ref rentedPfx, nameof(prefix));
            ReadOnlySpan<byte> uriUtf8 = Utf8XmlWriter.EncodeStrictUtf8(namespaceUri, uriStack, ref rentedUri, nameof(namespaceUri));
            WriteDeclaration(destination, pfxUtf8, uriUtf8);
        }
        finally
        {
            if (rentedPfx is not null)
                ZeroingArrayPool.Return(rentedPfx);
            else
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(pfxStack);
            if (rentedUri is not null)
                ZeroingArrayPool.Return(rentedUri);
            else
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(uriStack);
        }
    }

    /// <summary>
    /// Writes XML-escaped inherited namespace declarations (<c> xmlns="..."</c> and <c> xmlns:prefix="..."</c>)
    /// from scopes shallower than <paramref name="targetDepth"/> that are not shadowed by bindings at
    /// <paramref name="targetDepth"/> (or newer ancestor scopes) directly into <paramref name="destination"/>
    /// in outermost-to-innermost declaration order, returning the number of declarations written.
    /// </summary>
    public int WriteInheritedDeclarations(IBufferWriter<byte> destination, int targetDepth)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetDepth);

        int count = _bindingCount;
        if (count == 0 || targetDepth <= 1)
            return 0;

        Binding[] bindings = _bindings!;
        byte[] buffer = _byteBuffer!;

        // Find the exact split between ancestor bindings (Depth < targetDepth) and local bindings (Depth == targetDepth).
        // Descendant bindings (Depth > targetDepth), if present when CurrentDepth > targetDepth, are excluded.
        int ancestorEnd = count;
        while (ancestorEnd > 0 && bindings[ancestorEnd - 1].Depth >= targetDepth)
            ancestorEnd--;

        if (ancestorEnd == 0)
            return 0;

        int localEnd = ancestorEnd;
        while (localEnd < count && bindings[localEnd].Depth == targetDepth)
            localEnd++;

        if (_prefixedBindingCount == 0)
        {
            ref readonly Binding latest = ref bindings[localEnd - 1];
            if (latest.Depth == targetDepth || latest.UriLength == 0)
                return 0;
            WriteDeclaration(destination, default, buffer.AsSpan(latest.ByteStart, latest.UriLength));
            return 1;
        }

        if (ancestorEnd <= LinearInheritedThreshold && localEnd - ancestorEnd <= LinearInheritedThreshold)
            return WriteInheritedDeclarationsLinear(destination, bindings, buffer, ancestorEnd, localEnd);

        return WriteInheritedDeclarationsHashed(destination, bindings, buffer, ancestorEnd, localEnd);
    }

    private static int WriteInheritedDeclarationsLinear(
        IBufferWriter<byte> destination,
        Binding[] bindings,
        byte[] buffer,
        int ancestorEnd,
        int localEnd)
    {
        StackBuffer32<int> pickedStorage = default;
        StackBuffer32<int> seenStorage = default;
        Span<int> picked = pickedStorage.AsSpan();
        Span<int> seen = seenStorage.AsSpan();
        int pickedCount = 0;
        int seenCount = 0;
        bool defaultResolved = false;

        for (int local = ancestorEnd; local < localEnd; local++)
        {
            if (bindings[local].PrefixLength == 0)
            {
                defaultResolved = true;
                break;
            }
        }

        for (int i = ancestorEnd - 1; i >= 0; i--)
        {
            ref readonly Binding b = ref bindings[i];
            if (b.PrefixLength == 0)
            {
                if (defaultResolved)
                    continue;
                defaultResolved = true;
                if (b.UriLength > 0)
                    picked[pickedCount++] = i;
                continue;
            }

            ReadOnlySpan<byte> pfx = buffer.AsSpan(b.ByteStart, b.PrefixLength);
            bool shadowed = false;
            for (int local = ancestorEnd; local < localEnd; local++)
            {
                ref readonly Binding lb = ref bindings[local];
                if (lb.PrefixLength == b.PrefixLength &&
                    lb.PrefixHash == b.PrefixHash &&
                    buffer.AsSpan(lb.ByteStart, lb.PrefixLength).SequenceEqual(pfx))
                {
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
                continue;

            for (int s = 0; s < seenCount; s++)
            {
                ref readonly Binding sb = ref bindings[seen[s]];
                if (sb.PrefixLength == b.PrefixLength &&
                    sb.PrefixHash == b.PrefixHash &&
                    buffer.AsSpan(sb.ByteStart, sb.PrefixLength).SequenceEqual(pfx))
                {
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
                continue;

            seen[seenCount++] = i;
            if (b.UriLength > 0)
                picked[pickedCount++] = i;
        }

        for (int p = pickedCount - 1; p >= 0; p--)
        {
            ref readonly Binding b = ref bindings[picked[p]];
            ReadOnlySpan<byte> pfx = b.PrefixLength == 0 ? default : buffer.AsSpan(b.ByteStart, b.PrefixLength);
            ReadOnlySpan<byte> uri = b.UriLength == 0 ? default : buffer.AsSpan(b.ByteStart + b.PrefixLength, b.UriLength);
            WriteDeclaration(destination, pfx, uri);
        }

        return pickedCount;
    }

    private int WriteInheritedDeclarationsHashed(
        IBufferWriter<byte> destination,
        Binding[] bindings,
        byte[] buffer,
        int ancestorEnd,
        int localEnd)
    {
        int maxPrefixedEntries = Math.Min(localEnd, _prefixedBindingCount);
        long minCapacity = Math.Max(64L, maxPrefixedEntries * 2L);
        int tableSize = 64;
        while (tableSize < minCapacity)
            tableSize = checked(tableSize * 2);

        int totalLength = checked(ancestorEnd + tableSize);
        int[] rented = ArrayPool<int>.Shared.Rent(totalLength);
        try
        {
            Span<int> picked = rented.AsSpan(0, ancestorEnd);
            Span<int> buckets = rented.AsSpan(ancestorEnd, tableSize);
            buckets.Clear();
            int mask = tableSize - 1;
            int pickedCount = 0;
            bool defaultResolved = false;

            // Phase 1: Seed local bindings at targetDepth (O(L)).
            for (int local = ancestorEnd; local < localEnd; local++)
            {
                ref readonly Binding lb = ref bindings[local];
                if (lb.PrefixLength == 0)
                {
                    defaultResolved = true;
                    continue;
                }

                ReadOnlySpan<byte> lpfx = buffer.AsSpan(lb.ByteStart, lb.PrefixLength);
                int slot = lb.PrefixHash & mask;
                while (true)
                {
                    int entry = buckets[slot];
                    if (entry == 0)
                    {
                        buckets[slot] = local + 1;
                        break;
                    }
                    ref readonly Binding eb = ref bindings[entry - 1];
                    if (eb.PrefixHash == lb.PrefixHash &&
                        eb.PrefixLength == lb.PrefixLength &&
                        buffer.AsSpan(eb.ByteStart, eb.PrefixLength).SequenceEqual(lpfx))
                    {
                        break;
                    }
                    slot = (slot + 1) & mask;
                }
            }

            // Phase 2: Walk ancestor bindings innermost-to-outermost (O(A)).
            for (int i = ancestorEnd - 1; i >= 0; i--)
            {
                ref readonly Binding b = ref bindings[i];
                if (b.PrefixLength == 0)
                {
                    if (defaultResolved)
                        continue;
                    defaultResolved = true;
                    if (b.UriLength > 0)
                        picked[pickedCount++] = i;
                    continue;
                }

                ReadOnlySpan<byte> pfx = buffer.AsSpan(b.ByteStart, b.PrefixLength);
                int slot = b.PrefixHash & mask;
                while (true)
                {
                    int entry = buckets[slot];
                    if (entry == 0)
                    {
                        // Record in buckets BEFORE checking UriLength so XML 1.1 prefix undeclarations
                        // (UriLength == 0) still shadow older ancestor bindings without being emitted.
                        buckets[slot] = i + 1;
                        if (b.UriLength > 0)
                            picked[pickedCount++] = i;
                        break;
                    }
                    ref readonly Binding eb = ref bindings[entry - 1];
                    if (eb.PrefixHash == b.PrefixHash &&
                        eb.PrefixLength == b.PrefixLength &&
                        buffer.AsSpan(eb.ByteStart, eb.PrefixLength).SequenceEqual(pfx))
                    {
                        break;
                    }
                    slot = (slot + 1) & mask;
                }
            }

            // Phase 3: Emit picked bindings in outermost-to-innermost declaration order.
            for (int p = pickedCount - 1; p >= 0; p--)
            {
                ref readonly Binding b = ref bindings[picked[p]];
                ReadOnlySpan<byte> pfx = b.PrefixLength == 0 ? default : buffer.AsSpan(b.ByteStart, b.PrefixLength);
                ReadOnlySpan<byte> uri = b.UriLength == 0 ? default : buffer.AsSpan(b.ByteStart + b.PrefixLength, b.UriLength);
                WriteDeclaration(destination, pfx, uri);
            }

            return pickedCount;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Resets per-element duplicate expanded-attribute tracking before checking attributes on a start tag.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginAttributeCheck()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attrCount > LinearAttrThreshold && _attrBuckets is not null)
            Array.Clear(_attrBuckets, 0, _attrBucketCapacity);
        _attrCount = 0;
        _attrBytesUsed = 0;
        _attrBucketCapacity = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeExpandedAttrHash(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8)
    {
        var hashBuilder = new HashCode();
        hashBuilder.AddBytes(namespaceUriUtf8);
        hashBuilder.Add((byte)0xFF);
        hashBuilder.AddBytes(localNameUtf8);
        return hashBuilder.ToHashCode();
    }

    /// <summary>
    /// Records an expanded attribute name (<paramref name="namespaceUriUtf8"/>, <paramref name="localNameUtf8"/>)
    /// for the current start tag. Returns <see langword="false"/> if the expanded name was already added since
    /// the last <see cref="BeginAttributeCheck"/>.
    /// </summary>
    public bool TryAddExpandedAttribute(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        int count = _attrCount;
        if (count <= LinearAttrThreshold)
        {
            if (count > 0)
            {
                ExpandedAttr[] attrs = _attrs!;
                byte[] bytes = _attrBytes!;
                for (int i = 0; i < count; i++)
                {
                    ref readonly ExpandedAttr existing = ref attrs[i];
                    if (existing.LocalLength == localNameUtf8.Length &&
                        existing.NsLength == namespaceUriUtf8.Length &&
                        bytes.AsSpan(existing.LocalOffset, existing.LocalLength).SequenceEqual(localNameUtf8) &&
                        bytes.AsSpan(existing.NsOffset, existing.NsLength).SequenceEqual(namespaceUriUtf8))
                    {
                        return false;
                    }
                }
            }

            AppendExpandedAttribute(namespaceUriUtf8, localNameUtf8, hash: 0);
            if (_attrCount > LinearAttrThreshold)
                BuildAttributeBuckets(_attrCount, computeHashes: true);
            return true;
        }

        // Open-addressed hash table path for wide tags (> 32 attributes).
        int hash = ComputeExpandedAttrHash(namespaceUriUtf8, localNameUtf8);
        EnsureAttrBucketCapacity(_attrCount + 1);
        int[] buckets = _attrBuckets!;
        int mask = _attrBucketCapacity - 1;
        int slot = hash & mask;
        ExpandedAttr[] allAttrs = _attrs!;
        byte[] allBytes = _attrBytes!;
        while (true)
        {
            int entry = buckets[slot];
            if (entry == 0)
            {
                int newIdx = AppendExpandedAttribute(namespaceUriUtf8, localNameUtf8, hash);
                buckets[slot] = newIdx + 1;
                return true;
            }

            ref readonly ExpandedAttr existing = ref allAttrs[entry - 1];
            if (existing.Hash == hash &&
                existing.NsLength == namespaceUriUtf8.Length &&
                existing.LocalLength == localNameUtf8.Length &&
                allBytes.AsSpan(existing.NsOffset, existing.NsLength).SequenceEqual(namespaceUriUtf8) &&
                allBytes.AsSpan(existing.LocalOffset, existing.LocalLength).SequenceEqual(localNameUtf8))
            {
                return false;
            }

            slot = (slot + 1) & mask;
        }
    }

    /// <summary>
    /// Records an expanded attribute name for the current start tag, throwing <see cref="FormatException"/>
    /// if a duplicate expanded name is detected.
    /// </summary>
    public void AddExpandedAttribute(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8)
    {
        if (!TryAddExpandedAttribute(namespaceUriUtf8, localNameUtf8))
            ThrowHelper.ThrowFormatException("Duplicate expanded attribute name.");
    }

    /// <summary>
    /// Records a UTF-16 expanded attribute name (<paramref name="namespaceUri"/>, <paramref name="localName"/>)
    /// for the current start tag without heap-allocating temporary UTF-8 buffers for typical lengths.
    /// Returns <see langword="false"/> if the expanded name was already added since the last <see cref="BeginAttributeCheck"/>.
    /// </summary>
    public bool TryAddExpandedAttribute(ReadOnlySpan<char> namespaceUri, ReadOnlySpan<char> localName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        StackBuffer256<byte> nsStorage = default;
        StackBuffer128<byte> localStorage = default;
        Span<byte> nsStack = nsStorage.AsSpan(StackUtf8Threshold);
        Span<byte> localStack = localStorage.AsSpan();
        byte[]? rentedNs = null;
        byte[]? rentedLocal = null;
        try
        {
            ReadOnlySpan<byte> nsUtf8 = EncodeUtf8(namespaceUri, nsStack, ref rentedNs);
            ReadOnlySpan<byte> localUtf8 = EncodeUtf8(localName, localStack, ref rentedLocal);
            return TryAddExpandedAttribute(nsUtf8, localUtf8);
        }
        finally
        {
            if (rentedNs is not null) ZeroingArrayPool.Return(rentedNs);
            if (rentedLocal is not null) ZeroingArrayPool.Return(rentedLocal);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<byte> EncodeUtf8(scoped ReadOnlySpan<char> source, Span<byte> stackBuffer, ref byte[]? rented)
    {
        if (source.IsEmpty)
            return [];

        int maxBytes = Encoding.UTF8.GetMaxByteCount(source.Length);
        Span<byte> dest = maxBytes <= stackBuffer.Length
            ? stackBuffer
            : (rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(source)));
        int written = Encoding.UTF8.GetBytes(source, dest);
        return dest[..written];
    }

    /// <summary>
    /// Clears all active scopes, bindings, and attribute-check state while retaining pooled backing buffers
    /// for zero-allocation reuse across documents.
    /// </summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attrCount > LinearAttrThreshold && _attrBuckets is not null)
            Array.Clear(_attrBuckets, 0, _attrBucketCapacity);
        if (_prefixBuckets is not null && _prefixBucketCapacity > 0)
        {
            if (_prefixedBindingCount > 0)
                _prefixBuckets.AsSpan(0, _prefixBucketCapacity).Fill(-1);
            _prefixBucketCapacity = 0;
        }
        _depth = 0;
        _bindingCount = 0;
        _defaultBindingIndex = -1;
        _prefixedBindingCount = 0;
        _bytesUsed = 0;
        _attrCount = 0;
        _attrBytesUsed = 0;
        _attrBucketCapacity = 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        byte[]? byteBuffer = _byteBuffer;
        _byteBuffer = null;
        Binding[]? bindings = _bindings;
        _bindings = null;
        int[]? prefixBuckets = _prefixBuckets;
        _prefixBuckets = null;
        byte[]? attrBytes = _attrBytes;
        _attrBytes = null;
        ExpandedAttr[]? attrs = _attrs;
        _attrs = null;
        int[]? attrBuckets = _attrBuckets;
        _attrBuckets = null;

        _depth = 0;
        _bindingCount = 0;
        _defaultBindingIndex = -1;
        _prefixedBindingCount = 0;
        _prefixBucketCapacity = 0;
        _bytesUsed = 0;
        _attrCount = 0;
        _attrBytesUsed = 0;
        _attrBucketCapacity = 0;

        try { if (byteBuffer is not null) ZeroingArrayPool.Return(byteBuffer); }
        finally
        {
            try { if (bindings is not null) ArrayPool<Binding>.Shared.Return(bindings, clearArray: true); }
            finally
            {
                try { if (prefixBuckets is not null) ArrayPool<int>.Shared.Return(prefixBuckets, clearArray: true); }
                finally
                {
                    try { if (attrBytes is not null) ZeroingArrayPool.Return(attrBytes); }
                    finally
                    {
                        try { if (attrs is not null) ArrayPool<ExpandedAttr>.Shared.Return(attrs, clearArray: true); }
                        finally
                        {
                            if (attrBuckets is not null) ArrayPool<int>.Shared.Return(attrBuckets, clearArray: true);
                        }
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidDeclarationUtf8(ReadOnlySpan<byte> prefixUtf8, ReadOnlySpan<byte> uriUtf8, bool xml11 = false)
    {
        if (prefixUtf8.SequenceEqual(XmlnsPrefixUtf8) || uriUtf8.SequenceEqual(XmlnsNamespaceUtf8))
            return false;

        bool isXmlPrefix = prefixUtf8.SequenceEqual(XmlPrefixUtf8);
        bool isXmlUri = uriUtf8.SequenceEqual(XmlNamespaceUtf8);
        if (isXmlPrefix != isXmlUri)
            return false;

        if (!xml11 && !prefixUtf8.IsEmpty && uriUtf8.IsEmpty)
            return false;

        return true;
    }

    private void EnsureByteCapacity(int additionalBytes)
    {
        int required = checked(_bytesUsed + additionalBytes);
        if (_byteBuffer is not null && required <= _byteBuffer.Length)
            return;

        int nextLen = _byteBuffer is null ? Math.Max(InitialByteCapacity, required) : Math.Max(_byteBuffer.Length * 2, required);
        byte[] next = ArrayPool<byte>.Shared.Rent(nextLen);
        byte[]? old = _byteBuffer;
        if (old is not null)
        {
            old.AsSpan(0, _bytesUsed).CopyTo(next);
            _byteBuffer = next;
            ZeroingArrayPool.Return(old);
        }
        else
        {
            _byteBuffer = next;
        }
    }

    private void EnsureBindingCapacity(int required)
    {
        if (_bindings is not null && required <= _bindings.Length)
            return;

        int nextLen = _bindings is null ? Math.Max(InitialBindingCapacity, required) : Math.Max(_bindings.Length * 2, required);
        Binding[] next = ArrayPool<Binding>.Shared.Rent(nextLen);
        Binding[]? old = _bindings;
        if (old is not null)
        {
            old.AsSpan(0, _bindingCount).CopyTo(next);
            _bindings = next;
            ArrayPool<Binding>.Shared.Return(old, clearArray: true);
        }
        else
        {
            _bindings = next;
        }
    }

    private void RebuildPrefixBuckets(int minEntries)
    {
        long minCapacity = Math.Max(32L, minEntries * 2L);
        int targetSize = 32;
        while (targetSize < minCapacity && targetSize < (1 << 30))
            targetSize <<= 1;

        if (_prefixBuckets is null || _prefixBuckets.Length < targetSize)
        {
            int[] next = ArrayPool<int>.Shared.Rent(targetSize);
            int[]? old = _prefixBuckets;
            _prefixBuckets = next;
            if (old is not null)
                ArrayPool<int>.Shared.Return(old, clearArray: true);
        }

        _prefixBucketCapacity = targetSize;
        int[] buckets = _prefixBuckets;
        buckets.AsSpan(0, targetSize).Fill(-1);

        int mask = targetSize - 1;
        Binding[] bindings = _bindings!;
        int count = _bindingCount;
        for (int i = 0; i < count; i++)
        {
            ref Binding b = ref bindings[i];
            if (b.PrefixLength == 0)
                continue;
            int slot = b.PrefixHash & mask;
            int prevInBucket = buckets[slot];
            buckets[slot] = i;
            b = new Binding(b.Depth, b.ByteStart, b.PrefixLength, b.UriLength, b.PrefixHash, b.PrevSamePrefixIndex, prevInBucket);
        }
    }

    private int AppendExpandedAttribute(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8, int hash)
    {
        int needed = checked(namespaceUriUtf8.Length + localNameUtf8.Length);
        int reqBytes = checked(_attrBytesUsed + needed);
        if (_attrBytes is null || reqBytes > _attrBytes.Length)
        {
            int nextLen = _attrBytes is null ? Math.Max(InitialByteCapacity, reqBytes) : Math.Max(_attrBytes.Length * 2, reqBytes);
            byte[] next = ArrayPool<byte>.Shared.Rent(nextLen);
            byte[]? old = _attrBytes;
            if (old is not null)
            {
                old.AsSpan(0, _attrBytesUsed).CopyTo(next);
                _attrBytes = next;
                ZeroingArrayPool.Return(old);
            }
            else
            {
                _attrBytes = next;
            }
        }

        int reqAttrs = _attrCount + 1;
        if (_attrs is null || reqAttrs > _attrs.Length)
        {
            int nextLen = _attrs is null ? Math.Max(InitialAttrCapacity, reqAttrs) : Math.Max(_attrs.Length * 2, reqAttrs);
            ExpandedAttr[] next = ArrayPool<ExpandedAttr>.Shared.Rent(nextLen);
            ExpandedAttr[]? old = _attrs;
            if (old is not null)
            {
                old.AsSpan(0, _attrCount).CopyTo(next);
                _attrs = next;
                ArrayPool<ExpandedAttr>.Shared.Return(old, clearArray: true);
            }
            else
            {
                _attrs = next;
            }
        }

        int nsOff = _attrBytesUsed;
        if (!namespaceUriUtf8.IsEmpty)
            namespaceUriUtf8.CopyTo(_attrBytes.AsSpan(nsOff));
        int localOff = nsOff + namespaceUriUtf8.Length;
        if (!localNameUtf8.IsEmpty)
            localNameUtf8.CopyTo(_attrBytes.AsSpan(localOff));
        _attrBytesUsed = localOff + localNameUtf8.Length;

        int idx = _attrCount++;
        _attrs[idx] = new ExpandedAttr(nsOff, namespaceUriUtf8.Length, localOff, localNameUtf8.Length, hash);
        return idx;
    }

    private void BuildAttributeBuckets(int minEntries, bool computeHashes)
    {
        long minCapacity = minEntries * 2L;
        int targetSize = 128;
        while (targetSize < minCapacity)
            targetSize = checked(targetSize << 1);

        if (_attrBuckets is null || _attrBuckets.Length < targetSize)
        {
            int[] next = ArrayPool<int>.Shared.Rent(targetSize);
            int[]? old = _attrBuckets;
            _attrBuckets = next;
            if (old is not null)
                ArrayPool<int>.Shared.Return(old, clearArray: true);
        }

        _attrBucketCapacity = targetSize;
        Array.Clear(_attrBuckets, 0, targetSize);

        int mask = targetSize - 1;
        ExpandedAttr[] attrs = _attrs!;
        byte[]? bytes = computeHashes ? _attrBytes : null;
        for (int i = 0; i < _attrCount; i++)
        {
            int hash;
            if (computeHashes)
            {
                ref ExpandedAttr a = ref attrs[i];
                hash = ComputeExpandedAttrHash(
                    bytes!.AsSpan(a.NsOffset, a.NsLength),
                    bytes!.AsSpan(a.LocalOffset, a.LocalLength));
                a = new ExpandedAttr(a.NsOffset, a.NsLength, a.LocalOffset, a.LocalLength, hash);
            }
            else
            {
                hash = attrs[i].Hash;
            }
            int slot = hash & mask;
            while (_attrBuckets[slot] != 0)
                slot = (slot + 1) & mask;
            _attrBuckets[slot] = i + 1;
        }
    }

    private void EnsureAttrBucketCapacity(int requiredEntries)
    {
        if (_attrBuckets is not null && requiredEntries * 2L <= _attrBucketCapacity)
            return;
        BuildAttributeBuckets(requiredEntries, computeHashes: false);
    }
}
