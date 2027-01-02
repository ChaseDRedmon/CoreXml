using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CoreXml.Internal;
using CoreXml.Nodes;
using System.Text;

namespace CoreXml.Dom;

/// <summary>Owns one read-only UTF-8 XML document backed by pooled buffers. Dispose after all views are no longer used.</summary>
/// <remarks>Concurrent disposal and navigation are not supported.</remarks>
public sealed class XmlDocument : IDisposable
{
    private const int DefaultMaxDocumentBytes = 16 * 1024 * 1024;
    // Bounded default preorder row cap (1 Mi rows = up to 524,288 empty elements, ~29 MiB pooled Row[])
    // preventing dense <a/><a/>... memory amplification inside 16 MiB documents.
    internal const int DefaultMaxRows = 1_048_576;
    private const int DisposedBit = unchecked((int)0x8000_0000);
    private const int XmlNamespaceId = 1;
    private const int XmlnsNamespaceId = 2;

    private const byte FlagEscaped = 1 << 0;
    private const byte FlagNamespaceDecl = 1 << 1;
    private const byte FlagHasOrdinaryAttrs = 1 << 2;

    private static readonly string[] s_builtinNamespaces =
    [
        string.Empty,
        "http://www.w3.org/XML/1998/namespace",
        Utf8XmlNamespaceScope.XmlnsNamespace
    ];

    // Unmanaged 28-byte flat preorder row: zero managed references -> zero GC write barriers.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Row
    {
        public int Offset;          // StartElement: '<' offset; Attr/PI: NameSpan offset; Text/CData/Comment/WS: ValueSpan offset
        public int Length;          // StartElement: raw subtree byte length; others: ValueSpan byte length
        public int Aux;             // StartElement: Parent row index; Attr/PI: ValueSpan offset
        public int Next;            // StartElement: row index immediately past matching EndElement; non-element rows: owner/parent element row index (-1 for document-level)
        public int NameLength;      // StartElement/Attr/PI: NameSpan byte length
        public int NamespaceId;     // Index into _namespaces[] (0="", 1=xml, 2=xmlns, 3+=document URIs)
        public int PrefixAndFlags;  // [0..23]=PrefixByteLength, [24..27]=Flags, [28..31]=(byte)XmlTokenType

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Pack(XmlTokenType kind, byte flags, int prefixByteLength)
        {
            if ((uint)prefixByteLength > 0x00FF_FFFFu)
                ThrowHelper.ThrowPrefixLengthLimitExceeded();
            return (((int)kind & 0xF) << 28) | ((flags & 0xF) << 24) | prefixByteLength;
        }

        public readonly XmlTokenType Kind
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (XmlTokenType)((uint)PrefixAndFlags >> 28);
        }

        public readonly byte Flags
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (byte)((PrefixAndFlags >> 24) & 0xF);
        }

        public readonly int PrefixByteLength
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => PrefixAndFlags & 0x00FF_FFFF;
        }

        public readonly bool IsEscaped => (Flags & FlagEscaped) != 0;
        public readonly bool IsNamespaceDecl => (Flags & FlagNamespaceDecl) != 0;
        public readonly bool HasOrdinaryAttributes => (Flags & FlagHasOrdinaryAttrs) != 0;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct NsBinding
    {
        public int PrefixOffset;
        public int PrefixLength;
        public int PrevNamespaceId;
        public int Depth;
    }

    private sealed class NameCacheEntry(uint hash, int offset, int length, string value)
    {
        public readonly uint Hash = hash;
        public readonly int Offset = offset;
        public readonly int Length = length;
        public readonly string Value = value;
    }

    private sealed class XmlIdState(Dictionary<string, int> index, XmlIdValidationResult validation)
    {
        public readonly Dictionary<string, int> Index = index;
        public readonly XmlIdValidationResult Validation = validation;
    }

    private byte[]? _data;
    private Row[]? _rows;
    private int _leaseState;
    private string[] _namespaces = s_builtinNamespaces;
    private Dictionary<string, int>? _namespaceIndex;
    private int _namespaceCount = 3;
    private int _count;
    private int _maxRows = DefaultMaxRows;
    private int _rootElementIndex = -1;
    private NameCacheEntry?[]? _nameCache;
    private string _baseUri = string.Empty;
    private Xml10Edition _edition = Xml10Edition.Fifth;
    private XmlIdState? _idState;

    private XmlDocument() { }

    /// <summary>Parses one complete UTF-8 XML document using <paramref name="options"/>. The input span may be reused immediately on return.</summary>
    public static XmlDocument Parse(ReadOnlySpan<byte> utf8Xml, XmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseCore(utf8Xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode);
    }

    /// <summary>Parses one complete UTF-8 XML document from a memory buffer using <paramref name="options"/>.</summary>
    public static XmlDocument Parse(ReadOnlyMemory<byte> utf8Xml, XmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseCore(utf8Xml.Span, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode);
    }

    /// <summary>Parses one complete UTF-8 XML document from a segmented byte sequence using <paramref name="options"/>.</summary>
    public static XmlDocument Parse(ReadOnlySequence<byte> utf8Xml, XmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseCore(utf8Xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode);
    }

    /// <summary>Parses one complete XML document from a UTF-16 string using <paramref name="options"/>.</summary>
    public static XmlDocument Parse(string xml, XmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseCore(xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode);
    }

    /// <summary>Parses one complete UTF-8 XML document from a stream using <paramref name="options"/> without closing or disposing it.</summary>
    public static XmlDocument Parse(Stream utf8Xml, XmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseCore(utf8Xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode);
    }

    /// <summary>Asynchronously parses one complete UTF-8 XML document from a stream using <paramref name="options"/> without closing or disposing it.</summary>
    public static ValueTask<XmlDocument> ParseAsync(Stream utf8Xml, XmlDocumentOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseAsyncCore(utf8Xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode, cancellationToken);
    }

    /// <summary>Asynchronously parses one complete UTF-8 XML document from a <see cref="PipeReader"/> using <paramref name="options"/> without completing it.</summary>
    public static ValueTask<XmlDocument> ParseAsync(PipeReader utf8Xml, XmlDocumentOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ParseAsyncCore(utf8Xml, options.ReaderOptions, options.MaxDocumentBytes, options.BaseUri, options.XmlIdMode, cancellationToken);
    }

    /// <summary>Parses one complete UTF-8 XML document. The input span may be reused immediately on return.</summary>
    public static XmlDocument Parse(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes) =>
        ParseCore(utf8Xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None);

    private static XmlDocument ParseCore(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        if (utf8Xml.Length > maxDocumentBytes)
            ThrowHelper.ThrowDocumentByteLimitExceeded();

        byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        utf8Xml.CopyTo(rented);
        return ParseOwnedBuffer(rented, utf8Xml.Length, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    /// <summary>Parses one complete UTF-8 XML document from a memory buffer.</summary>
    public static XmlDocument Parse(ReadOnlyMemory<byte> utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes) =>
        ParseCore(utf8Xml.Span, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None);

    /// <summary>Parses one complete UTF-8 XML document from a segmented byte sequence.</summary>
    public static XmlDocument Parse(ReadOnlySequence<byte> utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes) =>
        ParseCore(utf8Xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None);

    private static XmlDocument ParseCore(ReadOnlySequence<byte> utf8Xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        if (utf8Xml.Length > maxDocumentBytes)
            ThrowHelper.ThrowDocumentByteLimitExceeded();
        if (utf8Xml.IsSingleSegment)
            return ParseCore(utf8Xml.FirstSpan, options, maxDocumentBytes, baseUri, xmlIdMode);

        int length = checked((int)utf8Xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(length);
        utf8Xml.CopyTo(rented);
        return ParseOwnedBuffer(rented, length, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    /// <summary>Parses one complete XML document from a UTF-16 string.</summary>
    public static XmlDocument Parse(string xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes) =>
        ParseCore(xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None);

    private static XmlDocument ParseCore(string xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        if (xml.Length > 0 && xml[0] == '\uFEFF')
            ThrowHelper.ThrowFormatException("Leading U+FEFF (BOM) is not permitted in a string XML input.");

        int maxPossible = Encoding.UTF8.GetMaxByteCount(xml.Length);
        int allocSize = maxPossible <= maxDocumentBytes ? maxPossible : maxDocumentBytes;
        byte[] rented = ArrayPool<byte>.Shared.Rent(allocSize);
        int written;
        try
        {
            OperationStatus status = System.Text.Unicode.Utf8.FromUtf16(
                xml.AsSpan(), rented.AsSpan(0, allocSize), out _, out written, replaceInvalidSequences: false);
            if (status == OperationStatus.InvalidData)
                ThrowHelper.ThrowFormatException("Invalid UTF-16 surrogate in XML input.");
            if (status == OperationStatus.DestinationTooSmall)
                ThrowHelper.ThrowDocumentByteLimitExceeded();
        }
        catch
        {
            ZeroingArrayPool.Return(rented);
            throw;
        }
        return ParseOwnedBuffer(rented, written, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    /// <summary>Parses one complete UTF-8 XML document from a stream without closing or disposing it.</summary>
    public static XmlDocument Parse(Stream utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes) =>
        ParseCore(utf8Xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None);

    private static XmlDocument ParseCore(Stream utf8Xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);

        int initialCap = 4096;
        if (utf8Xml.CanSeek)
        {
            long remaining = utf8Xml.Length - utf8Xml.Position;
            if (remaining > maxDocumentBytes)
                ThrowHelper.ThrowDocumentByteLimitExceeded();
            if (remaining > 0)
                initialCap = (int)remaining;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(initialCap);
        int total = 0;
        byte probeByte = 0;
        Span<byte> probe = new(ref probeByte);
        try
        {
            while (true)
            {
                if (total == maxDocumentBytes)
                {
                    if (utf8Xml.Read(probe) > 0)
                        ThrowHelper.ThrowDocumentByteLimitExceeded();
                    break;
                }
                if (total == rented.Length)
                {
                    int nextSize = (int)Math.Min(maxDocumentBytes, Math.Max((long)rented.Length * 2, 4096L));
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    rented.AsSpan(0, total).CopyTo(grown);
                    ZeroingArrayPool.Return(rented);
                    rented = grown;
                }
                int maxRead = Math.Min(rented.Length - total, maxDocumentBytes - total);
                int read = utf8Xml.Read(rented, total, maxRead);
                if (read == 0) break;
                total += read;
            }
        }
        catch
        {
            ZeroingArrayPool.Return(rented);
            throw;
        }

        return ParseOwnedBuffer(rented, total, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    /// <summary>Asynchronously parses one complete UTF-8 XML document from a stream without closing or disposing it.</summary>
    public static ValueTask<XmlDocument> ParseAsync(Stream utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes, CancellationToken cancellationToken = default) =>
        ParseAsyncCore(utf8Xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None, cancellationToken);

    private static async ValueTask<XmlDocument> ParseAsyncCore(Stream utf8Xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        cancellationToken.ThrowIfCancellationRequested();

        int initialCap = 4096;
        if (utf8Xml.CanSeek)
        {
            long remaining = utf8Xml.Length - utf8Xml.Position;
            if (remaining > maxDocumentBytes)
                ThrowHelper.ThrowDocumentByteLimitExceeded();
            if (remaining > 0)
                initialCap = (int)remaining;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(initialCap);
        int total = 0;
        try
        {
            while (true)
            {
                if (total == maxDocumentBytes)
                {
                    byte[] probe = ArrayPool<byte>.Shared.Rent(1);
                    try
                    {
                        if (await utf8Xml.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0)
                            ThrowHelper.ThrowDocumentByteLimitExceeded();
                    }
                    finally
                    {
                        ZeroingArrayPool.Return(probe);
                    }
                    break;
                }
                if (total == rented.Length)
                {
                    int nextSize = (int)Math.Min(maxDocumentBytes, Math.Max((long)rented.Length * 2, 4096L));
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    rented.AsSpan(0, total).CopyTo(grown);
                    ZeroingArrayPool.Return(rented);
                    rented = grown;
                }
                int maxRead = Math.Min(rented.Length - total, maxDocumentBytes - total);
                int read = await utf8Xml.ReadAsync(rented.AsMemory(total, maxRead), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
        }
        catch
        {
            ZeroingArrayPool.Return(rented);
            throw;
        }

        return ParseOwnedBuffer(rented, total, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    /// <summary>Asynchronously parses one complete UTF-8 XML document from a <see cref="PipeReader"/> without completing it.</summary>
    public static ValueTask<XmlDocument> ParseAsync(PipeReader utf8Xml, Utf8XmlReaderOptions options = default,
        int maxDocumentBytes = DefaultMaxDocumentBytes, CancellationToken cancellationToken = default) =>
        ParseAsyncCore(utf8Xml, options, maxDocumentBytes, string.Empty, XmlIdProcessingMode.None, cancellationToken);

    private static async ValueTask<XmlDocument> ParseAsyncCore(PipeReader utf8Xml, Utf8XmlReaderOptions options,
        int maxDocumentBytes, string baseUri, XmlIdProcessingMode xmlIdMode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] rented = ArrayPool<byte>.Shared.Rent(4096);
        int total = 0;
        try
        {
            while (true)
            {
                ReadResult result = await utf8Xml.ReadAsync(cancellationToken).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;
                bool advanced = false;
                try
                {
                    if (result.IsCanceled)
                    {
                        utf8Xml.AdvanceTo(buffer.Start);
                        advanced = true;
                        ThrowHelper.ThrowOperationCanceledException(cancellationToken);
                    }
                    if (buffer.Length > maxDocumentBytes - total)
                        ThrowHelper.ThrowDocumentByteLimitExceeded();

                    int chunkLen = (int)buffer.Length;
                    if (chunkLen > 0)
                    {
                        if (total + chunkLen > rented.Length)
                        {
                            int nextSize = (int)Math.Min(maxDocumentBytes, Math.Max((long)rented.Length * 2, (long)total + chunkLen));
                            byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                            rented.AsSpan(0, total).CopyTo(grown);
                            ZeroingArrayPool.Return(rented);
                            rented = grown;
                        }
                        buffer.CopyTo(rented.AsSpan(total, chunkLen));
                        total += chunkLen;
                    }

                    utf8Xml.AdvanceTo(buffer.End);
                    advanced = true;
                }
                finally
                {
                    if (!advanced)
                        utf8Xml.AdvanceTo(buffer.Start);
                }

                if (result.IsCompleted)
                    break;
            }
        }
        catch
        {
            ZeroingArrayPool.Return(rented);
            throw;
        }

        return ParseOwnedBuffer(rented, total, maxDocumentBytes, options, baseUri, xmlIdMode);
    }

    private static XmlDocument ParseOwnedBuffer(byte[] rented, int length, int maxDocumentBytes, Utf8XmlReaderOptions options,
        string baseUri, XmlIdProcessingMode xmlIdMode)
    {
        int maxRows = maxDocumentBytes <= DefaultMaxDocumentBytes
            ? DefaultMaxRows
            : (int)Math.Min(int.MaxValue / 28, Math.Max(DefaultMaxRows, (long)maxDocumentBytes / 16));
        XmlDocument? document = null;
        try
        {
            document = new XmlDocument
            {
                _data = rented,
                _baseUri = baseUri,
                _edition = options.Edition,
                _maxRows = maxRows,
            };
            int initialRows = Math.Min(maxRows, Math.Max(16, length / 12));
            document._rows = ArrayPool<Row>.Shared.Rent(initialRows);
            document.Index(rented.AsSpan(0, length), options with { DeclarationMode = ByteDeclarationMode.Utf8Document });
            if (xmlIdMode != XmlIdProcessingMode.None)
                document._idState = document.BuildXmlIdStateCore(document._rows, document._data, strict: xmlIdMode == XmlIdProcessingMode.Strict);
            return document;
        }
        catch
        {
            if (document is not null)
                document.Dispose();
            else
                ZeroingArrayPool.Return(rented);
            throw;
        }
    }

    /// <summary>Gets the document entity's base URI configured at parse time, or the empty string.</summary>
    public string BaseUri
    {
        get
        {
            ObjectDisposedException.ThrowIf((Volatile.Read(ref _leaseState) & DisposedBit) != 0 || Volatile.Read(ref _rows) is null, this);
            return _baseUri;
        }
    }

    /// <summary>
    /// Attempts to resolve an element in O(1) time by its normalized W3C <c>xml:id</c> value.
    /// Builds the ID index lazily on first use if <see cref="XmlIdProcessingMode.None"/> was used at parse time.
    /// </summary>
    public bool TryGetElementById(string id, out XmlElementView element)
    {
        ArgumentNullException.ThrowIfNull(id);
        return TryGetElementById(id.AsSpan(), out element);
    }

    /// <summary>
    /// Attempts to resolve an element in O(1) time by its normalized W3C <c>xml:id</c> value without allocating a lookup string.
    /// </summary>
    public bool TryGetElementById(ReadOnlySpan<char> id, out XmlElementView element)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            if (id.IsEmpty)
            {
                element = default;
                return false;
            }

            XmlIdState state = GetOrBuildXmlIdState(rows, data);
            var lookup = state.Index.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(id, out int elemOrder))
            {
                element = new XmlElementView(this, elemOrder);
                return true;
            }
            element = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>
    /// Validates all W3C <c>xml:id</c> attributes in the document for NCName syntax and document-wide uniqueness.
    /// </summary>
    public XmlIdValidationResult ValidateXmlIds()
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            return GetOrBuildXmlIdState(rows, data).Validation;
        }
        finally
        {
            ExitRead();
        }
    }

    private XmlIdState GetOrBuildXmlIdState(Row[] rows, byte[] data)
    {
        XmlIdState? state = Volatile.Read(ref _idState);
        if (state is not null)
            return state;

        XmlIdState built = BuildXmlIdStateCore(rows, data, strict: false);
        return Interlocked.CompareExchange(ref _idState, built, null) ?? built;
    }

    private XmlIdState BuildXmlIdStateCore(Row[] rows, byte[] data, bool strict)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        List<XmlIdValidationError>? errors = null;
        int count = _count;

        for (int i = 0; i < count; i++)
        {
            ref readonly Row row = ref rows[i];
            if (row.Kind != XmlTokenType.Attribute || row.IsNamespaceDecl || row.NamespaceId != XmlNamespaceId)
                continue;

            int pLen = row.PrefixByteLength;
            int localStart = pLen == 0 ? row.Offset : row.Offset + pLen + 1;
            int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
            if (localLen != 2 || !data.AsSpan(localStart, 2).SequenceEqual("id"u8))
                continue;

            string raw = DecodeUtf8Span(data.AsSpan(row.Aux, row.Length), XmlTokenType.Attribute, row.IsEscaped);
            string normalized = XmlId.NormalizePostCdata(raw);
            int ownerElement = row.Next;

            if (!XmlId.IsValid(normalized.AsSpan(), _edition))
            {
                const string message = "Invalid xml:id value: must be a valid XML NCName.";
                if (strict)
                    ThrowHelper.ThrowFormatException(message);
                (errors ??= []).Add(new XmlIdValidationError(XmlIdErrorKind.InvalidNCName, normalized, ownerElement, message));
                continue;
            }

            if (!index.TryAdd(normalized, ownerElement))
            {
                const string message = "Duplicate xml:id value.";
                if (strict)
                    ThrowHelper.ThrowFormatException(message);
                (errors ??= []).Add(new XmlIdValidationError(XmlIdErrorKind.DuplicateId, normalized, ownerElement, message));
            }
        }

        XmlIdValidationResult validation = errors is { Count: > 0 }
            ? new XmlIdValidationResult(Array.AsReadOnly(errors.ToArray()))
            : XmlIdValidationResult.Valid;
        return new XmlIdState(index, validation);
    }

    internal string ResolveBaseUri(int elementIndex)
    {
        Row[] rows = EnterRead(out byte[] data);

        // Walk ancestor chain from elementIndex up to root, recording only ancestors carrying xml:base.
        StackBuffer16<int> stackStorage = default;
        Span<int> stackBuf = stackStorage.AsSpan();
        int[]? rented = null;
        int chainCount = 0;
        try
        {
            int cur = elementIndex;
            while (cur >= 0)
            {
                if (HasXmlBaseAttribute(rows, data, cur))
                {
                    if (chainCount == stackBuf.Length)
                    {
                        int nextCap = stackBuf.Length * 2;
                        int[] grown = ArrayPool<int>.Shared.Rent(nextCap);
                        stackBuf[..chainCount].CopyTo(grown);
                        if (rented is not null) ArrayPool<int>.Shared.Return(rented, clearArray: true);
                        rented = grown;
                        stackBuf = grown;
                    }
                    stackBuf[chainCount++] = cur;
                }
                cur = rows[cur].Aux;
            }

            string effective = StripFragment(_baseUri);
            for (int i = chainCount - 1; i >= 0; i--)
            {
                if (TryGetAttributeCore(rows, data, stackBuf[i], "base", s_builtinNamespaces[XmlNamespaceId], out string? xmlBase))
                    effective = StripFragment(XmlBaseUri.Resolve(effective, xmlBase));
            }
            return effective;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<int>.Shared.Return(rented, clearArray: true);
            ExitRead();
        }
    }

    private static string StripFragment(string uri)
    {
        int hash = uri.IndexOf('#', StringComparison.Ordinal);
        return hash >= 0 ? uri[..hash] : uri;
    }

    private static bool HasXmlBaseAttribute(Row[] rows, byte[] data, int elementIndex)
    {
        if (!rows[elementIndex].HasOrdinaryAttributes)
            return false;

        int end = rows[elementIndex].Next;
        for (int i = elementIndex + 1; i < end; i++)
        {
            ref readonly Row attr = ref rows[i];
            if (attr.Kind != XmlTokenType.Attribute) break;
            if (attr.IsNamespaceDecl || attr.NamespaceId != XmlNamespaceId) continue;
            int pLen = attr.PrefixByteLength;
            int localStart = pLen == 0 ? attr.Offset : attr.Offset + pLen + 1;
            int localLen = pLen == 0 ? attr.NameLength : attr.NameLength - pLen - 1;
            if (localLen == 4 && data.AsSpan(localStart, 4).SequenceEqual("base"u8))
                return true;
        }
        return false;
    }

    internal string ResolveUri(int elementIndex, string relativeUri) =>
        XmlBaseUri.Resolve(ResolveBaseUri(elementIndex), relativeUri);

    internal string? GetXmlId(int elementIndex) =>
        TryGetAttribute(elementIndex, "id", s_builtinNamespaces[XmlNamespaceId], out string? raw)
            ? XmlId.NormalizePostCdata(raw)
            : null;

    /// <summary>Gets the document root element, excluding the prolog and epilog.</summary>
    public XmlElementView RootElement
    {
        get
        {
            ObjectDisposedException.ThrowIf((Volatile.Read(ref _leaseState) & DisposedBit) != 0 || Volatile.Read(ref _rows) is null, this);
            return new XmlElementView(this, _rootElementIndex);
        }
    }

    /// <summary>Gets the total number of internal preorder rows indexed by this document (upper bound for <see cref="XmlElementView.DocumentOrder"/>).</summary>
    public int RowCount
    {
        get
        {
            ObjectDisposedException.ThrowIf((Volatile.Read(ref _leaseState) & DisposedBit) != 0 || Volatile.Read(ref _rows) is null, this);
            return _count;
        }
    }

    /// <summary>Enumerates top-level document nodes (prolog comments/PIs, <see cref="RootElement"/>, and epilog comments/PIs) in document order.</summary>
    public XmlElementView.NodeEnumerator EnumerateDocumentNodes()
    {
        ObjectDisposedException.ThrowIf((Volatile.Read(ref _leaseState) & DisposedBit) != 0 || Volatile.Read(ref _rows) is null, this);
        return new XmlElementView.NodeEnumerator(this, parentIndex: -1, endIndex: _count);
    }

    /// <summary>Attempts to resolve an <see cref="XmlElementView"/> by its <see cref="XmlElementView.DocumentOrder"/>.</summary>
    public bool TryGetElementAt(int documentOrder, out XmlElementView element)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            if ((uint)documentOrder < (uint)_count && rows[documentOrder].Kind == XmlTokenType.StartElement)
            {
                element = new XmlElementView(this, documentOrder);
                return true;
            }
            element = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Attempts to resolve a non-declaration <see cref="XmlAttributeView"/> by its <see cref="XmlAttributeView.DocumentOrder"/>.</summary>
    public bool TryGetAttributeAt(int documentOrder, out XmlAttributeView attribute)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            if ((uint)documentOrder < (uint)_count &&
                rows[documentOrder].Kind == XmlTokenType.Attribute &&
                !rows[documentOrder].IsNamespaceDecl)
            {
                attribute = new XmlAttributeView(this, documentOrder);
                return true;
            }
            attribute = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Attempts to resolve an <see cref="XmlNodeView"/> by its <see cref="XmlNodeView.DocumentOrder"/>.</summary>
    public bool TryGetNodeAt(int documentOrder, out XmlNodeView node)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            if ((uint)documentOrder < (uint)_count &&
                rows[documentOrder].Kind is XmlTokenType.StartElement or XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.Whitespace)
            {
                node = new XmlNodeView(this, documentOrder);
                return true;
            }
            node = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Invalidates all views and returns pooled buffers once any in-flight traversals complete.</summary>
    public void Dispose()
    {
        int prior = Interlocked.Or(ref _leaseState, DisposedBit);
        if ((prior & DisposedBit) != 0)
            return;
        if (prior == 0)
            ReturnPooledBuffers();
    }

    private void ReturnPooledBuffers()
    {
        // Clear _rows first so any reader checking _rows fails closed before _data is returned.
        Row[]? rows = Interlocked.Exchange(ref _rows, null);
        byte[]? data = Interlocked.Exchange(ref _data, null);
        _nameCache = null;
        _namespaceIndex = null;
        Interlocked.Exchange(ref _idState, null);
        if (rows is not null)
            ArrayPool<Row>.Shared.Return(rows, clearArray: true);
        if (data is not null)
            ZeroingArrayPool.Return(data);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Row[] EnterRead(out byte[] data)
    {
        while (true)
        {
            int state = Volatile.Read(ref _leaseState);
            if ((state & DisposedBit) != 0)
                ThrowDisposed();
            if (state == int.MaxValue)
                ThrowHelper.ThrowInvalidOperationException("Too many concurrent XmlDocument readers.");
            if (Interlocked.CompareExchange(ref _leaseState, state + 1, state) == state)
            {
                Row[]? rows = Volatile.Read(ref _rows);
                byte[]? bytes = Volatile.Read(ref _data);
                if (rows is null || bytes is null)
                {
                    ExitRead();
                    ThrowDisposed();
                }
                data = bytes!;
                return rows!;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitRead()
    {
        int after = Interlocked.Decrement(ref _leaseState);
        if (after == DisposedBit)
            ReturnPooledBuffers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowDisposed() => throw new ObjectDisposedException(nameof(XmlDocument));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddRow(in Row row)
    {
        int count = _count;
        if (count >= _maxRows)
            ThrowHelper.ThrowXmlProcessingException("XML document exceeds the maximum node count limit.", XmlProcessingFailureKind.MaxSizeExceeded);
        Row[] rows = _rows!;
        if ((uint)count >= (uint)rows.Length)
            rows = GrowRows(rows, count);
        rows[count] = row;
        _count = count + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Row[] GrowRows(Row[] current, int count)
    {
        int nextCap = Math.Min(_maxRows, checked(count * 2));
        Row[] next = ArrayPool<Row>.Shared.Rent(nextCap);
        current.AsSpan(0, count).CopyTo(next);
        ArrayPool<Row>.Shared.Return(current, clearArray: true);
        _rows = next;
        return next;
    }

    private int InternNamespace(string uri)
    {
        if (uri.Length == 0) return 0;
        if (string.Equals(uri, s_builtinNamespaces[XmlNamespaceId], StringComparison.Ordinal)) return XmlNamespaceId;
        if (string.Equals(uri, s_builtinNamespaces[XmlnsNamespaceId], StringComparison.Ordinal)) return XmlnsNamespaceId;

        Dictionary<string, int>? index = _namespaceIndex;
        if (index is not null && index.TryGetValue(uri, out int existingId))
            return existingId;

        string[] namespaces = _namespaces;
        int count = _namespaceCount;
        if (ReferenceEquals(namespaces, s_builtinNamespaces))
        {
            namespaces = new string[8];
            s_builtinNamespaces.CopyTo(namespaces, 0);
            _namespaces = namespaces;
        }
        else if (count == namespaces.Length)
        {
            Array.Resize(ref namespaces, count * 2);
            _namespaces = namespaces;
        }
        namespaces[count] = uri;
        _namespaceCount = count + 1;
        (_namespaceIndex ??= new Dictionary<string, int>(8, StringComparer.Ordinal)).Add(uri, count);
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Offset(ReadOnlySpan<byte> source, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty) return 0;
        if (!source.Overlaps(value, out int offset) || offset < 0 || offset > source.Length - value.Length)
            ThrowHelper.ThrowInvalidOperationException("Expected a contiguous XML token.");
        return offset;
    }

    private string DecodeUtf8Span(ReadOnlySpan<byte> raw, XmlTokenType kind, bool escaped)
    {
        if (raw.IsEmpty) return string.Empty;
        if (!escaped) return Encoding.UTF8.GetString(raw);
        byte[]? rented = null;
        StackBuffer256<byte> decodedStorage = default;
        Span<byte> decoded = raw.Length <= 256 ? decodedStorage.AsSpan() : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            int len = Utf8XmlReader.UnescapeToUtf8(raw, kind, decoded, _xml11);
            return Encoding.UTF8.GetString(decoded[..len]);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
            else CryptographicOperations.ZeroMemory(decoded);
        }
    }

    private bool _xml11;

    private void Index(ReadOnlySpan<byte> data, Utf8XmlReaderOptions options)
    {
        _xml11 = options.Version == XmlVersion.Xml11;
        var reader = new Utf8XmlReader(data, state: new Utf8XmlReaderState(options));

        const int MaxActiveNamespaceBindings = 65_536;
        NsBinding[]? pooledBindings = null;
        StackBuffer16<NsBinding> bindingsStorage = default;
        Span<NsBinding> bindings = bindingsStorage.AsSpan();
        int bindingCount = 0;
        int defaultNsId = 0;
        Dictionary<string, int>? prefixMap = null;

        int parent = -1;
        int depth = 0;
        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    ReadOnlySpan<byte> elemName = reader.NameSpan;
                    int nameOffset = Offset(data, elemName);
                    int elemStart = nameOffset - 1;
                    // Utf8XmlReader has already validated the QName and edition rules.
                    int elemPrefixLen = reader.PrefixSpan.Length;
                    if (elemPrefixLen == 5 && elemName[..5].SequenceEqual("xmlns"u8))
                        ThrowHelper.ThrowFormatException("Reserved element prefix.");

                    int elementIndex = _count;
                    if (depth == 0)
                    {
                        if (_rootElementIndex >= 0)
                            ThrowHelper.ThrowFormatException("Multiple root elements are not permitted.");
                        _rootElementIndex = elementIndex;
                    }
                    AddRow(new Row
                    {
                        Offset = elemStart,
                        Aux = parent,
                        NameLength = elemName.Length,
                        PrefixAndFlags = Row.Pack(XmlTokenType.StartElement, 0, elemPrefixLen)
                    });
                    parent = elementIndex;
                    depth++;

                    bool hasOrdinaryAttrs = false;
                    int firstAttrIndex = _count;
                    int ordinaryAttrCount = 0;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> attrName = reader.NameSpan;
                        ReadOnlySpan<byte> attrVal = reader.ValueSpan;
                        int attrNameOffset = Offset(data, attrName);
                        int attrValOffset = Offset(data, attrVal);
                        bool attrEscaped = reader.ValueIsEscaped;
                        byte flags = attrEscaped ? FlagEscaped : (byte)0;

                        int attrPrefixLen = reader.PrefixSpan.Length;
                        bool isDefaultDecl = attrPrefixLen == 0 && attrName.SequenceEqual("xmlns"u8);
                        bool isPrefixDecl = attrPrefixLen == 5 && attrName[..5].SequenceEqual("xmlns"u8);

                        if (isDefaultDecl || isPrefixDecl)
                        {
                            flags |= FlagNamespaceDecl;
                            string uri = DecodeUtf8Span(attrVal, XmlTokenType.Attribute, attrEscaped);
                            int prefixOff = isPrefixDecl ? attrNameOffset + 6 : 0;
                            int prefixLen = isPrefixDecl ? attrName.Length - 6 : 0;

                            if (isPrefixDecl)
                            {
                                ReadOnlySpan<byte> declPrefix = attrName[6..];
                                if ((!_xml11 && uri.Length == 0) ||
                                    declPrefix.SequenceEqual("xmlns"u8) ||
                                    string.Equals(uri, Utf8XmlNamespaceScope.XmlnsNamespace, StringComparison.Ordinal))
                                    ThrowHelper.ThrowFormatException("Invalid XML namespace binding.");

                                bool isXmlPrefix = declPrefix.SequenceEqual("xml"u8);
                                bool isXmlUri = string.Equals(uri, s_builtinNamespaces[XmlNamespaceId], StringComparison.Ordinal);
                                if (isXmlPrefix != isXmlUri)
                                    ThrowHelper.ThrowFormatException("Invalid XML namespace binding.");
                            }
                            else
                            {
                                if (string.Equals(uri, Utf8XmlNamespaceScope.XmlnsNamespace, StringComparison.Ordinal) ||
                                    string.Equals(uri, s_builtinNamespaces[XmlNamespaceId], StringComparison.Ordinal))
                                    ThrowHelper.ThrowFormatException("Invalid XML namespace binding.");
                            }

                            int nsId = InternNamespace(uri);
                            if (bindingCount >= MaxActiveNamespaceBindings)
                                ThrowHelper.ThrowReaderNamespaceDeclarationQuotaExceeded();
                            if (bindingCount == bindings.Length)
                            {
                                NsBinding[] next = ArrayPool<NsBinding>.Shared.Rent(bindings.Length * 2);
                                bindings.CopyTo(next);
                                if (pooledBindings is not null) ArrayPool<NsBinding>.Shared.Return(pooledBindings, clearArray: true);
                                pooledBindings = next;
                                bindings = next;
                            }
                            int prevNsId = isPrefixDecl
                                ? PushPrefixBinding(prefixMap ??= new Dictionary<string, int>(8, StringComparer.Ordinal), attrName[6..], nsId)
                                : defaultNsId;
                            if (!isPrefixDecl)
                                defaultNsId = nsId;
                            bindings[bindingCount++] = new NsBinding
                            {
                                PrefixOffset = prefixOff,
                                PrefixLength = prefixLen,
                                PrevNamespaceId = prevNsId,
                                Depth = depth
                            };

                            AddRow(new Row
                            {
                                Offset = attrNameOffset,
                                Length = attrVal.Length,
                                Aux = attrValOffset,
                                Next = elementIndex,
                                NameLength = attrName.Length,
                                NamespaceId = XmlnsNamespaceId,
                                PrefixAndFlags = Row.Pack(XmlTokenType.Attribute, flags, attrPrefixLen)
                            });
                        }
                        else
                        {
                            hasOrdinaryAttrs = true;
                            ordinaryAttrCount++;
                            AddRow(new Row
                            {
                                Offset = attrNameOffset,
                                Length = attrVal.Length,
                                Aux = attrValOffset,
                                Next = elementIndex,
                                NameLength = attrName.Length,
                                NamespaceId = 0,
                                PrefixAndFlags = Row.Pack(XmlTokenType.Attribute, flags, attrPrefixLen)
                            });
                        }
                    }

                    // Resolve element namespace (later declarations in the same tag apply).
                    int elemNsId = ResolveNamespaceId(elemPrefixLen == 0 ? [] : elemName[..elemPrefixLen],
                        isElement: true, defaultNsId, prefixMap, _xml11);
                    Row[] rows = _rows!;
                    rows[elementIndex].NamespaceId = elemNsId;
                    if (hasOrdinaryAttrs)
                    {
                        rows[elementIndex].PrefixAndFlags = Row.Pack(XmlTokenType.StartElement, FlagHasOrdinaryAttrs, elemPrefixLen);

                        int attrEnd = _count;
                        int prefixedCount = 0;
                        for (int a = firstAttrIndex; a < attrEnd; a++)
                        {
                            ref Row ar = ref rows[a];
                            if (ar.IsNamespaceDecl) continue;
                            int pLen = ar.PrefixByteLength;
                            if (pLen > 0)
                            {
                                ar.NamespaceId = ResolveNamespaceId(data.Slice(ar.Offset, pLen), isElement: false, defaultNsId, prefixMap, _xml11);
                                prefixedCount++;
                            }
                        }

                        // Expanded-name duplicate check only needed when 2+ prefixed attributes exist
                        // (identical lexical names were already rejected by Utf8XmlReader).
                        if (prefixedCount >= 2)
                            VerifyNoDuplicateExpandedAttributes(data, rows, firstAttrIndex, attrEnd, ordinaryAttrCount);
                    }

                    continue; // Process the first non-attribute token (including synthetic EndElement).
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (parent < 0) ThrowHelper.ThrowFormatException("Unexpected end element.");
                    Row[] rows = _rows!;
                    int openParent = rows[parent].Aux;
                    int openOffset = rows[parent].Offset;
                    AddRow(new Row { PrefixAndFlags = Row.Pack(XmlTokenType.EndElement, 0, 0) });
                    rows = _rows!;
                    rows[parent].Length = checked((int)reader.BytesConsumed) - openOffset;
                    rows[parent].Next = _count;
                    parent = openParent;
                    while (bindingCount > 0 && bindings[bindingCount - 1].Depth == depth)
                    {
                        ref readonly NsBinding popped = ref bindings[--bindingCount];
                        if (popped.PrefixLength == 0)
                            defaultNsId = popped.PrevNamespaceId;
                        else
                            RestorePrefixBinding(prefixMap!, data.Slice(popped.PrefixOffset, popped.PrefixLength), popped.PrevNamespaceId);
                    }
                    depth--;
                }
                else if (parent >= 0 || reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                {
                    XmlTokenType kind = reader.TokenType;
                    ReadOnlySpan<byte> valSpan = reader.ValueSpan;
                    int valOffset = Offset(data, valSpan);
                    byte flags = reader.ValueIsEscaped ? FlagEscaped : (byte)0;
                    if (kind == XmlTokenType.ProcessingInstruction)
                    {
                        ReadOnlySpan<byte> targetSpan = reader.NameSpan;
                        AddRow(new Row
                        {
                            Offset = Offset(data, targetSpan),
                            Length = valSpan.Length,
                            Aux = valOffset,
                            Next = parent,
                            NameLength = targetSpan.Length,
                            PrefixAndFlags = Row.Pack(kind, flags, 0)
                        });
                    }
                    else
                    {
                        AddRow(new Row
                        {
                            Offset = valOffset,
                            Length = valSpan.Length,
                            Next = parent,
                            PrefixAndFlags = Row.Pack(kind, flags, 0)
                        });
                    }
                }
                more = reader.Read();
            }
            if (_rootElementIndex < 0 || parent != -1)
                ThrowHelper.ThrowFormatException("Expected a complete document element.");
        }
        finally
        {
            if (pooledBindings is not null)
                ArrayPool<NsBinding>.Shared.Return(pooledBindings, clearArray: true);
        }
    }

    private static int PushPrefixBinding(Dictionary<string, int> prefixMap, ReadOnlySpan<byte> prefixUtf8, int nsId)
    {
        char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
        StackBuffer256<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
        try
        {
            int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
            var lookup = prefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
            ReadOnlySpan<char> key = chars[..written];
            int prevNsId = lookup.TryGetValue(key, out int existing) ? existing : -1;
            lookup[key] = nsId;
            return prevNsId;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static void RestorePrefixBinding(Dictionary<string, int> prefixMap, ReadOnlySpan<byte> prefixUtf8, int prevNsId)
    {
        char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
        StackBuffer256<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
        try
        {
            int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
            var lookup = prefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
            ReadOnlySpan<char> key = chars[..written];
            if (prevNsId < 0) lookup.Remove(key);
            else lookup[key] = prevNsId;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static bool TryLookupPrefixBinding(Dictionary<string, int> prefixMap, ReadOnlySpan<byte> prefixUtf8, out int nsId)
    {
        char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
        StackBuffer256<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
        try
        {
            int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
            return prefixMap.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(chars[..written], out nsId);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ResolveNamespaceId(ReadOnlySpan<byte> prefix, bool isElement, int defaultNsId, Dictionary<string, int>? prefixMap, bool xml11)
    {
        if (prefix.IsEmpty)
            return isElement ? defaultNsId : 0;
        if (prefix.SequenceEqual("xml"u8))
            return XmlNamespaceId;
        if (prefixMap is not null && TryLookupPrefixBinding(prefixMap, prefix, out int nsId))
        {
            if (xml11 && nsId == 0)
                ThrowHelper.ThrowFormatException("Undeclared namespace prefix.");
            return nsId;
        }
        ThrowHelper.ThrowFormatException("Undeclared namespace prefix.");
        return 0;
    }

    private static void VerifyNoDuplicateExpandedAttributes(ReadOnlySpan<byte> data, Row[] rows, int start, int end, int ordinaryCount)
    {
        if (ordinaryCount <= 16)
        {
            for (int i = start; i < end; i++)
            {
                ref readonly Row a = ref rows[i];
                if (a.IsNamespaceDecl || a.PrefixByteLength == 0) continue;
                int aLocalOff = a.Offset + a.PrefixByteLength + 1;
                int aLocalLen = a.NameLength - a.PrefixByteLength - 1;
                ReadOnlySpan<byte> aLocal = data.Slice(aLocalOff, aLocalLen);
                for (int j = i + 1; j < end; j++)
                {
                    ref readonly Row b = ref rows[j];
                    if (b.IsNamespaceDecl || b.NamespaceId != a.NamespaceId || b.PrefixByteLength == 0) continue;
                    int bLocalLen = b.NameLength - b.PrefixByteLength - 1;
                    if (bLocalLen == aLocalLen && data.Slice(b.Offset + b.PrefixByteLength + 1, bLocalLen).SequenceEqual(aLocal))
                        ThrowHelper.ThrowFormatException("Duplicate expanded attribute name.");
                }
            }
            return;
        }

        var seen = new HashSet<(int NamespaceId, string Local)>();
        for (int i = start; i < end; i++)
        {
            ref readonly Row a = ref rows[i];
            if (a.IsNamespaceDecl || a.PrefixByteLength == 0) continue;
            string local = Encoding.UTF8.GetString(data.Slice(a.Offset + a.PrefixByteLength + 1, a.NameLength - a.PrefixByteLength - 1));
            if (!seen.Add((a.NamespaceId, local)))
                ThrowHelper.ThrowFormatException("Duplicate expanded attribute name.");
        }
    }

    private string GetCachedName(byte[] data, int offset, int length)
    {
        if (length == 0) return string.Empty;
        ReadOnlySpan<byte> slice = data.AsSpan(offset, length);
        var hasher = new HashCode();
        hasher.AddBytes(slice);
        uint hash = (uint)hasher.ToHashCode();

        NameCacheEntry?[]? cache = Volatile.Read(ref _nameCache);
        if (cache is null)
        {
            var created = new NameCacheEntry?[16];
            cache = Interlocked.CompareExchange(ref _nameCache, created, null) ?? created;
        }
        int mask = cache.Length - 1;
        int slot = (int)(hash & (uint)mask);
        for (int probe = 0; probe < 4; probe++)
        {
            int idx = (slot + probe) & mask;
            NameCacheEntry? entry = Volatile.Read(ref cache[idx]);
            if (entry is null)
            {
                string decoded = Encoding.UTF8.GetString(slice);
                var candidate = new NameCacheEntry(hash, offset, length, decoded);
                NameCacheEntry? existing = Interlocked.CompareExchange(ref cache[idx], candidate, null);
                if (existing is null) return decoded;
                if (existing.Hash == hash && existing.Length == length && data.AsSpan(existing.Offset, existing.Length).SequenceEqual(slice))
                    return existing.Value;
                continue;
            }
            if (entry.Hash == hash && entry.Length == length && data.AsSpan(entry.Offset, entry.Length).SequenceEqual(slice))
                return entry.Value;
        }
        return Encoding.UTF8.GetString(slice);
    }

    internal string GetLocalName(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            int nameStart = row.Kind == XmlTokenType.StartElement ? row.Offset + 1 : row.Offset;
            int pLen = row.PrefixByteLength;
            int localStart = pLen == 0 ? nameStart : nameStart + pLen + 1;
            int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
            return GetCachedName(data, localStart, localLen);
        }
        finally
        {
            ExitRead();
        }
    }

    internal string GetPrefix(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            int pLen = row.PrefixByteLength;
            if (pLen == 0) return string.Empty;
            int nameStart = row.Kind == XmlTokenType.StartElement ? row.Offset + 1 : row.Offset;
            return GetCachedName(data, nameStart, pLen);
        }
        finally
        {
            ExitRead();
        }
    }

    internal string GetFullName(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            int nameStart = row.Kind == XmlTokenType.StartElement ? row.Offset + 1 : row.Offset;
            return GetCachedName(data, nameStart, row.NameLength);
        }
        finally
        {
            ExitRead();
        }
    }

    internal string GetNamespaceUri(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return _namespaces[rows[index].NamespaceId];
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool LocalNameEqualsUtf8(int index, ReadOnlySpan<byte> utf8Text)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            int nameStart = row.Kind == XmlTokenType.StartElement ? row.Offset + 1 : row.Offset;
            int pLen = row.PrefixByteLength;
            int localStart = pLen == 0 ? nameStart : nameStart + pLen + 1;
            int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
            return data.AsSpan(localStart, localLen).SequenceEqual(utf8Text);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool LocalNameEqualsChars(int index, ReadOnlySpan<char> text)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            int nameStart = row.Kind == XmlTokenType.StartElement ? row.Offset + 1 : row.Offset;
            int pLen = row.PrefixByteLength;
            int localStart = pLen == 0 ? nameStart : nameStart + pLen + 1;
            int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
            return Utf8EqualsChars(data.AsSpan(localStart, localLen), text);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool NamespaceUriEqualsChars(int index, ReadOnlySpan<char> text)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return _namespaces[rows[index].NamespaceId].AsSpan().SequenceEqual(text);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool NamespaceUriEqualsUtf8(int index, ReadOnlySpan<byte> utf8Text)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return CharsEqualsUtf8Exact(_namespaces[rows[index].NamespaceId].AsSpan(), utf8Text);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool HasOrdinaryAttributes(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return rows[index].HasOrdinaryAttributes;
        }
        finally
        {
            ExitRead();
        }
    }

    internal XmlElementView? GetParent(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            int parent = rows[index].Aux;
            return parent >= 0 ? new XmlElementView(this, parent) : null;
        }
        finally
        {
            ExitRead();
        }
    }

    internal XmlElementView GetOwnerElement(int attrIndex)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            int owner = rows[attrIndex].Next;
            return new XmlElementView(this, owner);
        }
        finally
        {
            ExitRead();
        }
    }

    internal XmlElementView? GetNodeParent(int nodeIndex)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            ref readonly Row row = ref rows[nodeIndex];
            int parent = row.Kind == XmlTokenType.StartElement ? row.Aux : row.Next;
            return parent >= 0 ? new XmlElementView(this, parent) : null;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TargetEqualsChars(int index, ReadOnlySpan<char> text)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            if (row.Kind != XmlTokenType.ProcessingInstruction)
                return false;
            return Utf8EqualsChars(data.AsSpan(row.Offset, row.NameLength), text);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceDescendant(int endIndex, ref int cursor, string? filterLocal, string? filterNs, out int matchedIndex)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int targetNsId = filterNs is null ? -2 : FindNamespaceId(filterNs);
            if (targetNsId == -1)
            {
                cursor = endIndex;
                matchedIndex = -1;
                return false;
            }
            int i = cursor;
            while (i < endIndex)
            {
                ref readonly Row row = ref rows[i];
                if (row.Kind == XmlTokenType.StartElement)
                {
                    if (filterLocal is null)
                    {
                        cursor = i + 1;
                        matchedIndex = i;
                        return true;
                    }
                    if (row.NamespaceId == targetNsId)
                    {
                        int pLen = row.PrefixByteLength;
                        int localStart = pLen == 0 ? row.Offset + 1 : row.Offset + 1 + pLen + 1;
                        int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
                        if (Utf8EqualsChars(data.AsSpan(localStart, localLen), filterLocal.AsSpan()))
                        {
                            cursor = i + 1;
                            matchedIndex = i;
                            return true;
                        }
                    }
                }
                i++;
            }
            cursor = endIndex;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal XmlNamespaceView[] GetInScopeNamespaces(int elementIndex)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<XmlNamespaceView>(8);
            var owner = new XmlElementView(this, elementIndex);

            for (int ancestor = elementIndex; ancestor >= 0; ancestor = rows[ancestor].Aux)
            {
                int end = rows[ancestor].Next;
                for (int i = ancestor + 1; i < end; i++)
                {
                    ref readonly Row token = ref rows[i];
                    if (token.Kind != XmlTokenType.Attribute) break;
                    if (!token.IsNamespaceDecl) continue;

                    string declPrefix = token.PrefixByteLength == 0
                        ? string.Empty
                        : GetCachedName(data, token.Offset + 6, token.NameLength - 6);

                    if (seen.Add(declPrefix))
                    {
                        string declVal = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                        if (declVal.Length > 0)
                            result.Add(new XmlNamespaceView(owner, declPrefix, declVal));
                    }
                }
            }

            if (seen.Add("xml"))
                result.Add(new XmlNamespaceView(owner, "xml", s_builtinNamespaces[XmlNamespaceId]));

            return [.. result];
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool HasAncestorDeclarations(int elementIndex)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            for (int anc = rows[elementIndex].Aux; anc >= 0; anc = rows[anc].Aux)
            {
                int end = rows[anc].Next;
                for (int i = anc + 1; i < end; i++)
                {
                    ref readonly Row row = ref rows[i];
                    if (row.Kind != XmlTokenType.Attribute) break;
                    if (row.IsNamespaceDecl) return true;
                }
            }
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryGetAttributeView(int elementIndex, string localName, string namespaceUri, out XmlAttributeView attribute)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            if (!rows[elementIndex].HasOrdinaryAttributes)
            {
                attribute = default;
                return false;
            }
            int targetNsId = FindNamespaceId(namespaceUri);
            if (targetNsId < 0)
            {
                attribute = default;
                return false;
            }
            int end = rows[elementIndex].Next;
            for (int i = elementIndex + 1; i < end; i++)
            {
                ref readonly Row attr = ref rows[i];
                if (attr.Kind != XmlTokenType.Attribute) break;
                if (attr.IsNamespaceDecl || attr.NamespaceId != targetNsId) continue;
                int pLen = attr.PrefixByteLength;
                int localStart = pLen == 0 ? attr.Offset : attr.Offset + pLen + 1;
                int localLen = pLen == 0 ? attr.NameLength : attr.NameLength - pLen - 1;
                if (Utf8EqualsChars(data.AsSpan(localStart, localLen), localName.AsSpan()))
                {
                    attribute = new XmlAttributeView(this, i);
                    return true;
                }
            }
            attribute = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceAttributeFiltered(int endIndex, ref int cursor, string? filterLocal, string? filterNs, out int matchedIndex)
    {
        if (filterLocal is null)
            return TryAdvanceAttribute(endIndex, ref cursor, out matchedIndex);

        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int targetNsId = filterNs is null ? 0 : FindNamespaceId(filterNs);
            if (targetNsId < 0)
            {
                cursor = endIndex;
                matchedIndex = -1;
                return false;
            }

            int i = cursor;
            while (i < endIndex)
            {
                ref readonly Row row = ref rows[i];
                if (row.Kind != XmlTokenType.Attribute) break;
                i++;
                if (row.IsNamespaceDecl || row.NamespaceId != targetNsId) continue;
                int pLen = row.PrefixByteLength;
                int localStart = pLen == 0 ? row.Offset : row.Offset + pLen + 1;
                int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
                if (Utf8EqualsChars(data.AsSpan(localStart, localLen), filterLocal.AsSpan()))
                {
                    cursor = i;
                    matchedIndex = i - 1;
                    return true;
                }
            }
            cursor = endIndex;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceAncestor(ref int cursor, string? filterLocal, string? filterNs, out int matchedIndex)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int targetNsId = filterNs is null ? -2 : FindNamespaceId(filterNs);
            if (targetNsId == -1)
            {
                cursor = -1;
                matchedIndex = -1;
                return false;
            }

            int cur = cursor;
            while (cur >= 0)
            {
                ref readonly Row row = ref rows[cur];
                int nextParent = row.Aux;
                if (filterLocal is null)
                {
                    cursor = nextParent;
                    matchedIndex = cur;
                    return true;
                }
                if (row.NamespaceId == targetNsId)
                {
                    int pLen = row.PrefixByteLength;
                    int localStart = pLen == 0 ? row.Offset + 1 : row.Offset + 1 + pLen + 1;
                    int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
                    if (Utf8EqualsChars(data.AsSpan(localStart, localLen), filterLocal.AsSpan()))
                    {
                        cursor = nextParent;
                        matchedIndex = cur;
                        return true;
                    }
                }
                cur = nextParent;
            }

            cursor = -1;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal int RawStartOffset(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return rows[index].Offset;
        }
        finally
        {
            ExitRead();
        }
    }

    internal int RawLength(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return rows[index].Length;
        }
        finally
        {
            ExitRead();
        }
    }

    internal int StartTagEndOffset(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row element = ref rows[index];
            int elementEnd = element.Offset + element.Length;
            int endIdx = element.Next;

            int lastAttr = -1;
            for (int i = index + 1; i < endIdx && rows[i].Kind == XmlTokenType.Attribute; i++)
                lastAttr = i;

            int scanFrom;
            if (lastAttr < 0)
            {
                scanFrom = element.Offset + 1 + element.NameLength;
            }
            else
            {
                ref readonly Row attr = ref rows[lastAttr];
                if (attr.Length > 0)
                {
                    scanFrom = attr.Aux + attr.Length + 1;
                }
                else
                {
                    // Empty attribute value (a="" or a=''): advance past '=' and the opening+closing quote pair.
                    int pos = attr.Offset + attr.NameLength;
                    while (pos < elementEnd && data[pos] is not ((byte)'"' or (byte)'\''))
                        pos++;
                    scanFrom = pos + 2;
                }
            }

            int gtRel = data.AsSpan(scanFrom, elementEnd - scanFrom).IndexOf((byte)'>');
            return gtRel >= 0 ? scanFrom + gtRel + 1 : elementEnd;
        }
        finally
        {
            ExitRead();
        }
    }

    internal ReadOnlySpan<byte> RawSpan(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row element = ref rows[index];
            return data.AsSpan(element.Offset, element.Length);
        }
        finally
        {
            ExitRead();
        }
    }

    internal ReadOnlySpan<byte> EnterReadRawSpan(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row element = ref rows[index];
            return data.AsSpan(element.Offset, element.Length);
        }
        catch
        {
            ExitRead();
            throw;
        }
    }

    internal int SubtreeEnd(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return rows[index].Next;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryCopy(int index, Span<byte> destination, out int bytesWritten)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row element = ref rows[index];
            bool copied = data.AsSpan(element.Offset, element.Length).TryCopyTo(destination);
            bytesWritten = copied ? element.Length : 0;
            return copied;
        }
        finally
        {
            ExitRead();
        }
    }

    internal string GetTokenValue(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            XmlTokenType kind = row.Kind;
            int valOffset = kind is XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction ? row.Aux : row.Offset;
            return DecodeUtf8Span(data.AsSpan(valOffset, row.Length), kind, row.IsEscaped);
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool AttributeValueEqualsUtf8(int index, ReadOnlySpan<byte> utf8Text)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            ReadOnlySpan<byte> raw = data.AsSpan(row.Aux, row.Length);
            if (!row.IsEscaped)
                return raw.SequenceEqual(utf8Text);
            byte[]? rented = null;
            StackBuffer256<byte> decodedStorage = default;
            Span<byte> decoded = raw.Length <= 256 ? decodedStorage.AsSpan() : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
            try
            {
                int len = Utf8XmlReader.UnescapeToUtf8(raw, XmlTokenType.Attribute, decoded, _xml11);
                return decoded[..len].SequenceEqual(utf8Text);
            }
            finally
            {
                if (rented is not null) ZeroingArrayPool.Return(rented);
            }
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool AttributeValueEqualsChars(int index, ReadOnlySpan<char> text)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            ref readonly Row row = ref rows[index];
            ReadOnlySpan<byte> raw = data.AsSpan(row.Aux, row.Length);
            if (!row.IsEscaped)
                return Utf8EqualsChars(raw, text);
            byte[]? rented = null;
            StackBuffer256<byte> decodedStorage = default;
            Span<byte> decoded = raw.Length <= 256 ? decodedStorage.AsSpan() : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
            try
            {
                int len = Utf8XmlReader.UnescapeToUtf8(raw, XmlTokenType.Attribute, decoded, _xml11);
                return Utf8EqualsChars(decoded[..len], text);
            }
            finally
            {
                if (rented is not null) ZeroingArrayPool.Return(rented);
            }
        }
        finally
        {
            ExitRead();
        }
    }

    private static bool Utf8EqualsChars(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> chars)
    {
        // For valid UTF-8, byte length equals UTF-16 char length iff every character is ASCII;
        // valid UTF-8 is never shorter than its UTF-16 char count.
        if (utf8.Length == chars.Length)
            return Ascii.Equals(utf8, chars);
        if (utf8.Length < chars.Length)
            return false;

        int charLen = Encoding.UTF8.GetCharCount(utf8);
        if (charLen != chars.Length) return false;
        char[]? rented = null;
        StackBuffer128<char> bufStorage = default;
        Span<char> buf = charLen <= 128 ? bufStorage.AsSpan() : (rented = ArrayPool<char>.Shared.Rent(charLen));
        try
        {
            int written = Encoding.UTF8.GetChars(utf8, buf);
            return buf[..written].SequenceEqual(chars);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
            else CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buf));
        }
    }

    private static bool CharsEqualsUtf8Exact(ReadOnlySpan<char> chars, ReadOnlySpan<byte> utf8)
    {
        if (chars.IsEmpty) return utf8.IsEmpty;
        if (utf8.Length == chars.Length)
            return Ascii.Equals(utf8, chars);
        if (utf8.Length < chars.Length || utf8.Length > (long)chars.Length * 3)
            return false;

        byte[]? rented = null;
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = utf8.Length <= 256 ? bufStorage.AsSpan(utf8.Length) : (rented = ArrayPool<byte>.Shared.Rent(utf8.Length)).AsSpan(0, utf8.Length);
        try
        {
            if (System.Text.Unicode.Utf8.FromUtf16(chars, buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return written == utf8.Length && buf[..written].SequenceEqual(utf8);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
            else CryptographicOperations.ZeroMemory(buf);
        }
    }

    internal bool TryGetAttribute(int index, string localName, string namespaceUri, [NotNullWhen(true)] out string? value)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            return TryGetAttributeCore(rows, data, index, localName, namespaceUri, out value);
        }
        finally
        {
            ExitRead();
        }
    }

    private bool TryGetAttributeCore(Row[] rows, byte[] data, int index, string localName, string namespaceUri, [NotNullWhen(true)] out string? value)
    {
        bool allowXmlns = string.Equals(namespaceUri, Utf8XmlNamespaceScope.XmlnsNamespace, StringComparison.Ordinal);
        if (!allowXmlns && !rows[index].HasOrdinaryAttributes)
        {
            value = null;
            return false;
        }

        int targetNsId = FindNamespaceId(namespaceUri);
        if (targetNsId < 0)
        {
            value = null;
            return false;
        }

        int end = rows[index].Next;
        for (int i = index + 1; i < end; i++)
        {
            ref readonly Row attr = ref rows[i];
            if (attr.Kind != XmlTokenType.Attribute) break;
            if (attr.NamespaceId != targetNsId) continue;
            if (!allowXmlns && attr.IsNamespaceDecl) continue;

            int pLen = attr.PrefixByteLength;
            int localStart = pLen == 0 ? attr.Offset : attr.Offset + pLen + 1;
            int localLen = pLen == 0 ? attr.NameLength : attr.NameLength - pLen - 1;
            if (Utf8EqualsChars(data.AsSpan(localStart, localLen), localName.AsSpan()))
            {
                value = DecodeUtf8Span(data.AsSpan(attr.Aux, attr.Length), XmlTokenType.Attribute, attr.IsEscaped);
                return true;
            }
        }
        value = null;
        return false;
    }

    private int FindNamespaceId(string namespaceUri)
    {
        if (namespaceUri.Length == 0) return 0;
        if (string.Equals(namespaceUri, s_builtinNamespaces[XmlNamespaceId], StringComparison.Ordinal)) return XmlNamespaceId;
        if (string.Equals(namespaceUri, s_builtinNamespaces[XmlnsNamespaceId], StringComparison.Ordinal)) return XmlnsNamespaceId;
        if (_namespaceIndex is { } index && index.TryGetValue(namespaceUri, out int id))
            return id;
        return -1;
    }

    internal bool TryGetElement(int index, string localName, string namespaceUri, out XmlElementView element)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int targetNsId = FindNamespaceId(namespaceUri);
            if (targetNsId < 0)
            {
                element = default;
                return false;
            }
            int end = rows[index].Next - 1;
            for (int i = index + 1; i < end;)
            {
                ref readonly Row row = ref rows[i];
                if (row.Kind == XmlTokenType.StartElement)
                {
                    if (row.NamespaceId == targetNsId)
                    {
                        int pLen = row.PrefixByteLength;
                        int localStart = pLen == 0 ? row.Offset + 1 : row.Offset + 1 + pLen + 1;
                        int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
                        if (Utf8EqualsChars(data.AsSpan(localStart, localLen), localName.AsSpan()))
                        {
                            element = new XmlElementView(this, i);
                            return true;
                        }
                    }
                    i = row.Next;
                }
                else
                {
                    i++;
                }
            }
            element = default;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceElement(int endIndex, ref int cursor, string? filterLocal, string? filterNs, out int matchedIndex)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int targetNsId = filterNs is null ? -2 : FindNamespaceId(filterNs);
            if (targetNsId == -1)
            {
                cursor = endIndex;
                matchedIndex = -1;
                return false;
            }
            int i = cursor;
            while (i < endIndex)
            {
                ref readonly Row row = ref rows[i];
                if (row.Kind == XmlTokenType.StartElement)
                {
                    int next = row.Next;
                    if (filterLocal is null)
                    {
                        cursor = next;
                        matchedIndex = i;
                        return true;
                    }
                    if (row.NamespaceId == targetNsId)
                    {
                        int pLen = row.PrefixByteLength;
                        int localStart = pLen == 0 ? row.Offset + 1 : row.Offset + 1 + pLen + 1;
                        int localLen = pLen == 0 ? row.NameLength : row.NameLength - pLen - 1;
                        if (Utf8EqualsChars(data.AsSpan(localStart, localLen), filterLocal.AsSpan()))
                        {
                            cursor = next;
                            matchedIndex = i;
                            return true;
                        }
                    }
                    i = next;
                }
                else
                {
                    i++;
                }
            }
            cursor = endIndex;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceAttribute(int endIndex, ref int cursor, out int matchedIndex)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            int i = cursor;
            while (i < endIndex)
            {
                ref readonly Row row = ref rows[i];
                if (row.Kind != XmlTokenType.Attribute) break;
                i++;
                if (!row.IsNamespaceDecl)
                {
                    cursor = i;
                    matchedIndex = i - 1;
                    return true;
                }
            }
            cursor = endIndex;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal bool TryAdvanceNode(int endIndex, ref int cursor, out int matchedIndex)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            int i = cursor;
            while (i < endIndex)
            {
                ref readonly Row row = ref rows[i];
                XmlTokenType kind = row.Kind;
                if (kind == XmlTokenType.Attribute)
                {
                    i++;
                    continue;
                }
                if (kind == XmlTokenType.StartElement)
                {
                    cursor = row.Next;
                    matchedIndex = i;
                    return true;
                }
                if (kind is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.Whitespace)
                {
                    cursor = i + 1;
                    matchedIndex = i;
                    return true;
                }
                i++;
            }
            cursor = endIndex;
            matchedIndex = -1;
            return false;
        }
        finally
        {
            ExitRead();
        }
    }

    internal XmlDomNodeKind GetDomNodeKind(int index)
    {
        Row[] rows = EnterRead(out _);
        try
        {
            return rows[index].Kind switch
            {
                XmlTokenType.StartElement => XmlDomNodeKind.Element,
                XmlTokenType.Text => XmlDomNodeKind.Text,
                XmlTokenType.CData => XmlDomNodeKind.CData,
                XmlTokenType.Comment => XmlDomNodeKind.Comment,
                XmlTokenType.ProcessingInstruction => XmlDomNodeKind.ProcessingInstruction,
                XmlTokenType.Whitespace => XmlDomNodeKind.Whitespace,
                _ => throw new InvalidOperationException("Unsupported XML DOM node kind.")
            };
        }
        finally
        {
            ExitRead();
        }
    }

    internal string InnerText(int index)
    {
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int end = rows[index].Next - 1;

            int firstIdx = -1;
            int secondIdx = -1;
            for (int i = index + 1; i < end; i++)
            {
                XmlTokenType kind = rows[i].Kind;
                if (kind is not (XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)) continue;
                if (firstIdx < 0) firstIdx = i;
                else { secondIdx = i; break; }
            }

            if (firstIdx < 0) return string.Empty;
            if (secondIdx < 0)
            {
                ref readonly Row single = ref rows[firstIdx];
                return DecodeUtf8Span(data.AsSpan(single.Offset, single.Length), single.Kind, single.IsEscaped);
            }

            return InnerTextMultiToken(rows, data, firstIdx, end);
        }
        finally
        {
            ExitRead();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private string InnerTextMultiToken(Row[] rows, byte[] data, int firstIdx, int end)
    {
        // Single-pass pooled UTF-8 -> char accumulation: allocates only the final string.
        char[]? rentedChars = null;
        byte[]? rentedBytes = null;
        StackBuffer256<char> destStorage = default;
        StackBuffer256<byte> unescapeStorage = default;
        Span<char> dest = destStorage.AsSpan();
        Span<byte> unescapeStack = unescapeStorage.AsSpan();
        int written = 0;
        try
        {
            for (int i = firstIdx; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                XmlTokenType kind = token.Kind;
                if (kind is not (XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)) continue;
                ReadOnlySpan<byte> raw = data.AsSpan(token.Offset, token.Length);
                if (raw.IsEmpty) continue;

                scoped ReadOnlySpan<byte> utf8;
                if (!token.IsEscaped)
                {
                    utf8 = raw;
                }
                else if (raw.Length <= unescapeStack.Length)
                {
                    int len = Utf8XmlReader.UnescapeToUtf8(raw, kind, unescapeStack, _xml11);
                    utf8 = unescapeStack[..len];
                }
                else
                {
                    if (rentedBytes is null || rentedBytes.Length < raw.Length)
                    {
                        byte[] nextBytes = ArrayPool<byte>.Shared.Rent(raw.Length);
                        if (rentedBytes is not null) ZeroingArrayPool.Return(rentedBytes);
                        rentedBytes = nextBytes;
                    }
                    int len = Utf8XmlReader.UnescapeToUtf8(raw, kind, rentedBytes, _xml11);
                    utf8 = rentedBytes.AsSpan(0, len);
                }

                int maxChars = Encoding.UTF8.GetMaxCharCount(utf8.Length);
                if (dest.Length - written < maxChars)
                {
                    int nextCap = Math.Max(dest.Length * 2, written + maxChars);
                    char[] grown = ArrayPool<char>.Shared.Rent(nextCap);
                    dest[..written].CopyTo(grown);
                    if (rentedChars is not null) ZeroingArrayPool.Return(rentedChars);
                    rentedChars = grown;
                    dest = grown;
                }
                written += Encoding.UTF8.GetChars(utf8, dest[written..]);
            }
            return new string(dest[..written]);
        }
        finally
        {
            if (rentedChars is not null) ZeroingArrayPool.Return(rentedChars);
            if (rentedBytes is not null) ZeroingArrayPool.Return(rentedBytes);
        }
    }

    // Carry even bindings used only in QName-valued content. The closest declaration wins.
    private void WriteInheritedBindings(Utf8XmlWriter writer, Row[] rows, byte[] data, int index)
    {
        HashSet<string>? seen = null;
        for (int ancestor = index; ancestor >= 0; ancestor = rows[ancestor].Aux)
        {
            int end = rows[ancestor].Next;
            for (int i = ancestor + 1; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                if (token.Kind != XmlTokenType.Attribute) break;
                if (!token.IsNamespaceDecl) continue;
                string declName = GetCachedName(data, token.Offset, token.NameLength);
                if ((seen ??= [with(StringComparer.Ordinal)]).Add(declName) && ancestor != index)
                {
                    string declVal = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                    writer.Attribute(declName, declVal);
                }
            }
        }
        if (seen?.Contains("xmlns") != true && writer.InheritsDefaultNamespace)
            writer.Attribute("xmlns", "");
    }

    internal void WriteTo(int index, Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            int end = rows[index].Next;
            for (int i = index; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                switch (token.Kind)
                {
                    case XmlTokenType.StartElement:
                        writer.StartElement(GetCachedName(data, token.Offset + 1, token.NameLength));
                        if (i == index) WriteInheritedBindings(writer, rows, data, index);
                        break;
                    case XmlTokenType.Attribute:
                        writer.Attribute(
                            GetCachedName(data, token.Offset, token.NameLength),
                            DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped));
                        break;
                    case XmlTokenType.EndElement:
                        writer.EndElement();
                        break;
                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                        writer.Text(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.CData:
                        writer.CData(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.Comment:
                        writer.Comment(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.ProcessingInstruction:
                        writer.ProcessingInstruction(
                            GetCachedName(data, token.Offset, token.NameLength),
                            DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), token.Kind, token.IsEscaped));
                        break;
                }
            }
        }
        finally
        {
            ExitRead();
        }
    }

    internal void WriteTo(int index, CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            bool inheritsDefaultNamespace = writer.LookupPrefix(string.Empty) is null;
            int end = rows[index].Next;
            for (int i = index; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                switch (token.Kind)
                {
                    case XmlTokenType.StartElement:
                    {
                        int pLen = token.PrefixByteLength;
                        string prefix = pLen == 0 ? string.Empty : GetCachedName(data, token.Offset + 1, pLen);
                        string local = pLen == 0
                            ? GetCachedName(data, token.Offset + 1, token.NameLength)
                            : GetCachedName(data, token.Offset + 1 + pLen + 1, token.NameLength - pLen - 1);
                        string ns = _namespaces[token.NamespaceId];
                        writer.WriteStartElement(prefix, local, ns);
                        if (i == index) WriteInheritedBindingsCore(writer, rows, data, index, inheritsDefaultNamespace);
                        break;
                    }
                    case XmlTokenType.Attribute:
                    {
                        string val = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                        if (token.IsNamespaceDecl)
                        {
                            if (token.PrefixByteLength == 0)
                                writer.WriteAttributeString(string.Empty, "xmlns", Utf8XmlNamespaceScope.XmlnsNamespace, val);
                            else
                                writer.WriteAttributeString("xmlns", GetCachedName(data, token.Offset + 6, token.NameLength - 6), Utf8XmlNamespaceScope.XmlnsNamespace, val);
                        }
                        else
                        {
                            int pLen = token.PrefixByteLength;
                            string prefix = pLen == 0 ? string.Empty : GetCachedName(data, token.Offset, pLen);
                            string local = pLen == 0
                                ? GetCachedName(data, token.Offset, token.NameLength)
                                : GetCachedName(data, token.Offset + pLen + 1, token.NameLength - pLen - 1);
                            string ns = _namespaces[token.NamespaceId];
                            writer.WriteAttributeString(prefix, local, ns, val);
                        }
                        break;
                    }
                    case XmlTokenType.EndElement:
                        writer.WriteEndElement();
                        break;
                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                        writer.WriteString(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.CData:
                        writer.WriteCData(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.Comment:
                        writer.WriteComment(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.ProcessingInstruction:
                        writer.WriteProcessingInstruction(
                            GetCachedName(data, token.Offset, token.NameLength),
                            DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), token.Kind, token.IsEscaped));
                        break;
                }
            }
        }
        finally
        {
            ExitRead();
        }
    }

    private void WriteInheritedBindingsCore(CoreXmlWriter writer, Row[] rows, byte[] data, int index, bool inheritsDefaultNamespace)
    {
        HashSet<string>? seen = null;
        for (int ancestor = index; ancestor >= 0; ancestor = rows[ancestor].Aux)
        {
            int end = rows[ancestor].Next;
            for (int i = ancestor + 1; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                if (token.Kind != XmlTokenType.Attribute) break;
                if (!token.IsNamespaceDecl) continue;
                string declName = GetCachedName(data, token.Offset, token.NameLength);
                if ((seen ??= [with(StringComparer.Ordinal)]).Add(declName) && ancestor != index)
                {
                    string declVal = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                    if (token.PrefixByteLength == 0)
                        writer.WriteAttributeString(string.Empty, "xmlns", Utf8XmlNamespaceScope.XmlnsNamespace, declVal);
                    else
                        writer.WriteAttributeString("xmlns", GetCachedName(data, token.Offset + 6, token.NameLength - 6), Utf8XmlNamespaceScope.XmlnsNamespace, declVal);
                }
            }
        }
        if (seen?.Contains("xmlns") != true && inheritsDefaultNamespace)
            writer.WriteAttributeString(string.Empty, "xmlns", Utf8XmlNamespaceScope.XmlnsNamespace, string.Empty);
    }

    internal XmlElementNode ToElementNode(int index, int maxDepth, long maxCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharacters);
        Row[] rows = EnterRead(out byte[] data);
        try
        {
            var builder = new XmlElementNode.Builder(maxDepth, maxCharacters);
            int end = rows[index].Next;
            for (int i = index; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                switch (token.Kind)
                {
                    case XmlTokenType.StartElement:
                    {
                        int pLen = token.PrefixByteLength;
                        string prefix = pLen == 0 ? string.Empty : GetCachedName(data, token.Offset + 1, pLen);
                        string local = pLen == 0
                            ? GetCachedName(data, token.Offset + 1, token.NameLength)
                            : GetCachedName(data, token.Offset + 1 + pLen + 1, token.NameLength - pLen - 1);
                        builder.Start(prefix, local, _namespaces[token.NamespaceId]);
                        if (i == index) AppendInheritedBindingsToBuilder(builder, rows, data, index);
                        break;
                    }
                    case XmlTokenType.Attribute:
                    {
                        string val = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                        if (token.IsNamespaceDecl)
                        {
                            string declPrefix = token.PrefixByteLength == 0
                                ? string.Empty
                                : GetCachedName(data, token.Offset + 6, token.NameLength - 6);
                            builder.Declaration(declPrefix, val);
                        }
                        else
                        {
                            int pLen = token.PrefixByteLength;
                            string prefix = pLen == 0 ? string.Empty : GetCachedName(data, token.Offset, pLen);
                            string local = pLen == 0
                                ? GetCachedName(data, token.Offset, token.NameLength)
                                : GetCachedName(data, token.Offset + pLen + 1, token.NameLength - pLen - 1);
                            builder.Attribute(prefix, local, _namespaces[token.NamespaceId], val);
                        }
                        break;
                    }
                    case XmlTokenType.EndElement:
                        _ = builder.End();
                        break;
                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                        builder.Text(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.CData:
                        builder.CData(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.Comment:
                        builder.Comment(DecodeUtf8Span(data.AsSpan(token.Offset, token.Length), token.Kind, token.IsEscaped));
                        break;
                    case XmlTokenType.ProcessingInstruction:
                        builder.ProcessingInstruction(
                            GetCachedName(data, token.Offset, token.NameLength),
                            DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), token.Kind, token.IsEscaped));
                        break;
                }
            }
            return builder.Finish();
        }
        finally
        {
            ExitRead();
        }
    }

    private void AppendInheritedBindingsToBuilder(XmlElementNode.Builder builder, Row[] rows, byte[] data, int index)
    {
        HashSet<string>? seen = null;
        for (int ancestor = index; ancestor >= 0; ancestor = rows[ancestor].Aux)
        {
            int end = rows[ancestor].Next;
            for (int i = ancestor + 1; i < end; i++)
            {
                ref readonly Row token = ref rows[i];
                if (token.Kind != XmlTokenType.Attribute) break;
                if (!token.IsNamespaceDecl) continue;
                string declPrefix = token.PrefixByteLength == 0
                    ? string.Empty
                    : GetCachedName(data, token.Offset + 6, token.NameLength - 6);
                if ((seen ??= [with(StringComparer.Ordinal)]).Add(declPrefix) && ancestor != index)
                {
                    string declVal = DecodeUtf8Span(data.AsSpan(token.Aux, token.Length), XmlTokenType.Attribute, token.IsEscaped);
                    if (declPrefix.Length != 0 || declVal.Length != 0)
                        builder.Declaration(declPrefix, declVal);
                }
            }
        }
    }
}
