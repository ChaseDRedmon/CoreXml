using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.Internal;
using System.Text;

namespace CoreXml;

/// <summary>
/// Tracks scoped W3C XML Base (<c>xml:base</c>) effective base URIs for streaming consumers such as <see cref="Utf8XmlReader"/>.
/// Uses pooled UTF-8 byte buffers so elements without <c>xml:base</c> incur zero allocations.
/// </summary>
public sealed class XmlBaseScope : IDisposable
{
    private const int InitialByteCapacity = 256;
    private const int InitialEntryCapacity = 8;

    private readonly int _maxDepth;
    private byte[]? _bytes;
    private int _bytesUsed;
    private Entry[]? _entries;
    private int _entryCount;
    private int _depth;
    private bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry(int depth, int offset, int length)
    {
        public readonly int Depth = depth;
        public readonly int Offset = offset;
        public readonly int Length = length;
    }

    /// <summary>Initializes a new <see cref="XmlBaseScope"/> with an optional document base URI.</summary>
    public XmlBaseScope(string? documentBaseUri = null, int maxDepth = 64)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        _maxDepth = maxDepth;
        InitializeRoot(documentBaseUri);
    }

    /// <summary>Initializes a new <see cref="XmlBaseScope"/> with a UTF-8 document base URI.</summary>
    public XmlBaseScope(ReadOnlySpan<byte> documentBaseUriUtf8, int maxDepth = 64)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        _maxDepth = maxDepth;
        InitializeRootUtf8(documentBaseUriUtf8);
    }

    /// <summary>Gets the current pushed element scope depth (0 when outside any element).</summary>
    public int CurrentDepth
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _depth;
        }
    }

    /// <summary>Gets the current effective base URI in UTF-8.</summary>
    public ReadOnlySpan<byte> CurrentBaseUriUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entryCount == 0 || _bytes is null)
                return [];
            ref readonly Entry top = ref _entries![_entryCount - 1];
            return _bytes.AsSpan(top.Offset, top.Length);
        }
    }

    /// <summary>Gets the current effective base URI as a string.</summary>
    public string CurrentBaseUri
    {
        get
        {
            ReadOnlySpan<byte> utf8 = CurrentBaseUriUtf8;
            return utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);
        }
    }

    /// <summary>Pushes an element scope that inherits its parent's effective base URI.</summary>
    public void PushScope()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth >= _maxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML base scope depth exceeds the limit of {_maxDepth}."));
        _depth++;
    }

    /// <summary>
    /// Pushes an element scope with an optional <c>xml:base</c> attribute value.
    /// Passing <see langword="null"/> inherits the parent's base URI; passing an empty string resets
    /// to the parent's base URI with any fragment stripped per RFC 3986 / XML Base.
    /// </summary>
    public void PushScope(string? xmlBaseAttribute)
    {
        if (xmlBaseAttribute is null)
        {
            PushScope();
            return;
        }

        int byteCount = Encoding.UTF8.GetByteCount(xmlBaseAttribute);
        byte[]? rented = null;
        try
        {
            StackBuffer256<byte> bufStorage = default;
            Span<byte> buf = byteCount <= 256
                ? bufStorage.AsSpan()
                : (rented = ArrayPool<byte>.Shared.Rent(byteCount));
            int written = Encoding.UTF8.GetBytes(xmlBaseAttribute.AsSpan(), buf);
            PushScope(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Pushes an element scope that declares an <c>xml:base</c> attribute value in UTF-8.</summary>
    public void PushScope(ReadOnlySpan<byte> xmlBaseAttributeUtf8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth >= _maxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML base scope depth exceeds the limit of {_maxDepth}."));

        ReadOnlySpan<byte> current = CurrentBaseUriUtf8;
        int maxLen = XmlBaseUri.GetMaxResolvedByteCount(current.Length, xmlBaseAttributeUtf8.Length);
        EnsureByteCapacity(checked(_bytesUsed + maxLen));

        // Re-read current span after potential buffer growth.
        current = _entryCount > 0 ? _bytes.AsSpan(_entries![_entryCount - 1].Offset, _entries[_entryCount - 1].Length) : ReadOnlySpan<byte>.Empty;
        Span<byte> dest = _bytes.AsSpan(_bytesUsed);
        if (!XmlBaseUri.TryResolve(current, xmlBaseAttributeUtf8, dest, out int written))
            ThrowHelper.ThrowInvalidOperationException("Failed to resolve xml:base URI into scope buffer.");

        // Strip fragment from effective base URI per RFC 3986 §5.1 / XML Base.
        ReadOnlySpan<byte> stripped = XmlBaseUri.StripFragment(dest[..written]);
        int effectiveLen = stripped.Length;

        EnsureEntryCapacity(_entryCount + 1);
        _depth++;
        _entries![_entryCount++] = new Entry(_depth, _bytesUsed, effectiveLen);
        _bytesUsed += effectiveLen;
    }

    /// <summary>Pops the current element scope and restores the parent's effective base URI.</summary>
    public void PopScope()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("Cannot pop base URI scope when depth is zero.");

        if (_entryCount > 0 && _entries![_entryCount - 1].Depth == _depth)
        {
            _entryCount--;
            _bytesUsed = _entries[_entryCount].Offset;
        }
        _depth--;
    }

    /// <summary>Resolves <paramref name="relativeUri"/> against <see cref="CurrentBaseUri"/> per RFC 3986 §5.2.2.</summary>
    public string ResolveUri(string relativeUri)
    {
        ArgumentNullException.ThrowIfNull(relativeUri);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return XmlBaseUri.Resolve(CurrentBaseUri, relativeUri);
    }

    /// <summary>Resolves <paramref name="relativeUriUtf8"/> against <see cref="CurrentBaseUriUtf8"/> into <paramref name="destination"/>.</summary>
    public bool TryResolveUri(ReadOnlySpan<byte> relativeUriUtf8, Span<byte> destination, out int bytesWritten)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return XmlBaseUri.TryResolve(CurrentBaseUriUtf8, relativeUriUtf8, destination, out bytesWritten);
    }

    /// <summary>Resets this scope to depth 0 with a new document base URI.</summary>
    public void Reset(string? documentBaseUri = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _depth = 0;
        _entryCount = 0;
        _bytesUsed = 0;
        InitializeRoot(documentBaseUri);
    }

    /// <summary>Returns pooled buffers to the shared pool.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        byte[]? bytes = _bytes;
        _bytes = null;
        Entry[]? entries = _entries;
        _entries = null;
        _bytesUsed = 0;
        _entryCount = 0;
        _depth = 0;
        try
        {
            if (bytes is not null)
                ZeroingArrayPool.Return(bytes);
        }
        finally
        {
            if (entries is not null)
                ArrayPool<Entry>.Shared.Return(entries, clearArray: true);
        }
    }

    private void InitializeRoot(string? documentBaseUri)
    {
        if (string.IsNullOrEmpty(documentBaseUri))
            return;

        int byteCount = Encoding.UTF8.GetByteCount(documentBaseUri);
        byte[]? rented = null;
        try
        {
            StackBuffer256<byte> bufStorage = default;
            Span<byte> buf = byteCount <= 256
                ? bufStorage.AsSpan()
                : (rented = ArrayPool<byte>.Shared.Rent(byteCount));
            int written = Encoding.UTF8.GetBytes(documentBaseUri.AsSpan(), buf);
            InitializeRootUtf8(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private void InitializeRootUtf8(ReadOnlySpan<byte> documentBaseUriUtf8)
    {
        ReadOnlySpan<byte> stripped = XmlBaseUri.StripFragment(documentBaseUriUtf8);
        if (stripped.IsEmpty)
            return;

        EnsureByteCapacity(stripped.Length);
        EnsureEntryCapacity(1);
        stripped.CopyTo(_bytes.AsSpan(0, stripped.Length));
        _entries![0] = new Entry(depth: 0, offset: 0, length: stripped.Length);
        _entryCount = 1;
        _bytesUsed = stripped.Length;
    }

    private void EnsureByteCapacity(int required)
    {
        if (_bytes is not null && _bytes.Length >= required)
            return;

        int next = _bytes is null ? Math.Max(InitialByteCapacity, required) : Math.Max(_bytes.Length * 2, required);
        byte[] grown = ArrayPool<byte>.Shared.Rent(next);
        byte[]? old = _bytes;
        if (old is not null)
        {
            old.AsSpan(0, _bytesUsed).CopyTo(grown);
            _bytes = grown;
            ZeroingArrayPool.Return(old);
        }
        else
        {
            _bytes = grown;
        }
    }

    private void EnsureEntryCapacity(int required)
    {
        if (_entries is not null && _entries.Length >= required)
            return;

        int next = _entries is null ? Math.Max(InitialEntryCapacity, required) : Math.Max(_entries.Length * 2, required);
        Entry[] grown = ArrayPool<Entry>.Shared.Rent(next);
        Entry[]? old = _entries;
        if (old is not null)
        {
            old.AsSpan(0, _entryCount).CopyTo(grown);
            _entries = grown;
            ArrayPool<Entry>.Shared.Return(old, clearArray: true);
        }
        else
        {
            _entries = grown;
        }
    }
}
