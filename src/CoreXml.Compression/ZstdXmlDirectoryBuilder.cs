using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using CoreXml.Serialization;

namespace CoreXml.Compression;

internal readonly record struct DirectoryFrame(ReadOnlyMemory<byte> Data, int XmlLength)
{
    // Stay within the HTTP decoder window, even for single-segment frames.
    internal const int Limit = 4 * 1024 * 1024;
}

/// <summary>Builds independently compressed XML frames without retaining the entry objects.</summary>
/// <typeparam name="TKey">An immutable entry or page identifier with stable equality and hashing.</typeparam>
/// <remarks>
/// Use one builder per version. The caller supplies well-formed UTF-8 fragments, including all
/// namespace declarations required when the selected entries are placed inside the wrapper.
/// </remarks>
public sealed class ZstdXmlDirectoryBuilder<TKey> : IDisposable where TKey : notnull
{
    private const int SlabSize = 64 * 1024;
    private readonly ZstdXmlDictionary? _dictionary;
    private readonly ZstandardDictionary? _nativeDictionary;
    private readonly ZstandardEncoder _encoder;
    private readonly DirectoryFrame _header;
    private readonly DirectoryFrame _footer;
    private DirectoryFrame? _empty;
    private readonly List<DirectoryFrame> _entries = [];
    private Dictionary<TKey, int>? _index = [];
    private byte[]? _scratch;
    private XmlPooledBufferWriter? _xmlBuffer;
    private Memory<byte> _remaining;
    private long _slabBytes;

    internal bool HasRetainedXmlBuffer => _xmlBuffer is not null;

    /// <summary>Compresses the wrapper start and end as separate frames, each at most 4 MiB before compression.</summary>
    public ZstdXmlDirectoryBuilder(ReadOnlySpan<byte> header, ReadOnlySpan<byte> footer, ZstdXmlDictionary? dictionary = null)
    {
        _dictionary = dictionary;
        _nativeDictionary = dictionary?.Create();
        try
        {
            _encoder = _nativeDictionary is null ? new ZstandardEncoder() : new ZstandardEncoder(_nativeDictionary);
            _header = Compress(header, nameof(header));
            _footer = Compress(footer, nameof(footer));
        }
        catch
        {
            _encoder?.Dispose();
            _nativeDictionary?.Dispose();
            ReturnScratch();
            throw;
        }
    }

    /// <summary>Captures one nonempty UTF-8 fragment of at most 4 MiB. The caller can reuse the input on return.</summary>
    public void Add(TKey key, ReadOnlySpan<byte> utf8Xml)
    {
        ObjectDisposedException.ThrowIf(_index is null, this);
        ArgumentNullException.ThrowIfNull(key);
        ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_index, key, out bool exists);
        if (exists) throw new ArgumentException("Duplicate directory key.", nameof(key));
        slot = _entries.Count;
        try
        {
            _entries.Add(Compress(utf8Xml, nameof(utf8Xml)));
        }
        catch
        {
            _index.Remove(key);
            throw;
        }
    }

    /// <summary>Serializes one standalone XML element using the supplied context, then captures a frame.</summary>
    public void Add<T>(TKey key, T entry, XmlSerializerContext context)
    {
        ObjectDisposedException.ThrowIf(_index is null, this);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(context);
        ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_index, key, out bool exists);
        if (exists) throw new ArgumentException("Duplicate directory key.", nameof(key));
        slot = _entries.Count;
        XmlPooledBufferWriter buffer = _xmlBuffer ??= new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true, maxBytes: DirectoryFrame.Limit);
        buffer.Reset();
        bool dropBuffer = false;
        try
        {
            XmlSerializer.Serialize(buffer, entry, context);
            dropBuffer = buffer.WrittenCount > SlabSize;
            _entries.Add(Compress(buffer.WrittenSpan, nameof(entry)));
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            _index.Remove(key);
            dropBuffer = true;
            throw new ArgumentOutOfRangeException(nameof(entry), "Serialized entry exceeds maximum directory frame size.");
        }
        catch
        {
            _index.Remove(key);
            dropBuffer = true;
            throw;
        }
        finally
        {
            if (dropBuffer)
            {
                _xmlBuffer?.Dispose();
                _xmlBuffer = null;
            }
            else
            {
                _xmlBuffer?.Reset();
            }
        }
    }

    /// <summary>Compresses several adjacent fragments as one addressable page of up to 4 MiB.</summary>
    /// <remarks>Filtering selects entire pages. Use one key per entry when arbitrary filtering is required.</remarks>
    public void AddPage(TKey key, ReadOnlySpan<ReadOnlyMemory<byte>> entries)
    {
        ObjectDisposedException.ThrowIf(_index is null, this);
        ArgumentNullException.ThrowIfNull(key);
        ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_index, key, out bool exists);
        if (exists) throw new ArgumentException("Duplicate directory key.", nameof(key));
        slot = _entries.Count;
        byte[]? combined = null;
        try
        {
            int length = 0;
            foreach (ReadOnlyMemory<byte> entry in entries)
            {
                if (entry.IsEmpty || entry.Length > DirectoryFrame.Limit - length)
                    throw new ArgumentOutOfRangeException(nameof(entries));
                length += entry.Length;
            }
            if (length == 0) throw new ArgumentException("An empty page has no entries.", nameof(entries));
            combined = ArrayPool<byte>.Shared.Rent(length);
            int offset = 0;
            foreach (ReadOnlyMemory<byte> entry in entries)
            {
                entry.Span.CopyTo(combined.AsSpan(offset));
                offset += entry.Length;
            }
            _entries.Add(Compress(combined.AsSpan(0, length), nameof(entries)));
        }
        catch
        {
            _index.Remove(key);
            throw;
        }
        finally
        {
            if (combined is not null)
                CoreXml.Internal.ZeroingArrayPool.Return(combined);
        }
    }

    /// <summary>Captures the exact document to send for an empty selection or empty store.</summary>
    /// <remarks>Set once before Build. By default the header is followed directly by the footer.</remarks>
    public void SetEmptyDocument(ReadOnlySpan<byte> utf8Xml)
    {
        ObjectDisposedException.ThrowIf(_index is null, this);
        if (_empty.HasValue) throw new InvalidOperationException("An empty document has already been supplied.");
        _empty = Compress(utf8Xml, nameof(utf8Xml));
    }

    /// <summary>Seals the builder and hands the slabs and key index to one independent snapshot.</summary>
    public ZstdXmlDirectoryStore<TKey> Build(long version)
    {
        ObjectDisposedException.ThrowIf(_index is null, this);
        var result = new ZstdXmlDirectoryStore<TKey>(version, _header, _footer, _empty, [.. _entries], _index, _dictionary, _slabBytes);
        Dispose();
        return result;
    }

    private DirectoryFrame Compress(ReadOnlySpan<byte> input, string paramName)
    {
        if (input.IsEmpty || input.Length > DirectoryFrame.Limit) throw new ArgumentOutOfRangeException(paramName);
        int bound = checked((int)ZstandardEncoder.GetMaxCompressedLength(input.Length));
        if (_scratch is null || bound > _scratch.Length)
        {
            ReturnScratch();
            _scratch = ArrayPool<byte>.Shared.Rent(bound);
        }

        _encoder.Reset();
        _encoder.SetSourceLength(input.Length);
        OperationStatus status = _encoder.Compress(input, _scratch, out int consumed, out int written, true);
        if (status != OperationStatus.Done || consumed != input.Length || written == 0)
            throw new InvalidDataException("Failed to compress a complete entry.");

        int size = written > SlabSize ? written : SlabSize;
        if (_remaining.Length < written)
        {
            _remaining = new byte[size];
            _slabBytes += size;
        }
        Memory<byte> frame = _remaining[..written];
        _scratch.AsSpan(0, written).CopyTo(frame.Span);
        _remaining = _remaining[written..];
        return new DirectoryFrame(frame, input.Length);
    }

    private void ReturnScratch()
    {
        byte[]? scratch = _scratch;
        _scratch = null;
        if (scratch is not null)
            CoreXml.Internal.ZeroingArrayPool.Return(scratch);
    }

    /// <summary>Releases the construction codec and scratch buffer. A completed snapshot owns its own resources.</summary>
    public void Dispose()
    {
        if (_index is null) return;
        _index = null;
        _entries.Clear();
        _remaining = default;
        XmlPooledBufferWriter? xmlBuffer = _xmlBuffer;
        _xmlBuffer = null;
        try
        {
            xmlBuffer?.Dispose();
        }
        finally
        {
            try
            {
                ReturnScratch();
            }
            finally
            {
                try
                {
                    _encoder.Dispose();
                }
                finally
                {
                    _nativeDictionary?.Dispose();
                }
            }
        }
    }
}
