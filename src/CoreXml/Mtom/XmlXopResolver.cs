using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CoreXml.Mtom;

/// <summary>
/// Provides an active <see cref="XmlXopResolver"/> and binary threshold from an underlying XML reader or writer
/// (for example, a CoreWCF MTOM <c>XmlDictionaryWriter</c>/<c>XmlDictionaryReader</c>).
/// </summary>
public interface IXmlXopResolverProvider
{
    /// <summary>Gets the active XOP attachment resolver, or <see langword="null"/> when MTOM/XOP is inactive.</summary>
    XmlXopResolver? XopResolver { get; }

    /// <summary>Gets the minimum binary payload size in bytes before emitting <c>&lt;xop:Include&gt;</c>.</summary>
    int MtomThresholdBytes { get; }
}

/// <summary>
/// Resolves and registers binary MIME attachments referenced by W3C XOP <c>&lt;xop:Include href="cid:..."/&gt;</c> elements.
/// </summary>
public abstract class XmlXopResolver
{
    /// <summary>
    /// Registers an in-memory binary payload as an outgoing XOP attachment and returns its normalized Content-ID
    /// (without surrounding angle brackets or the <c>cid:</c> scheme prefix).
    /// </summary>
    public abstract string RegisterAttachment(ReadOnlyMemory<byte> data, string? contentType = null);

    /// <summary>
    /// Registers a streaming binary payload as an outgoing XOP attachment and returns its normalized Content-ID.
    /// Streaming package writers override this method to copy from <paramref name="data"/> without buffering the entire stream.
    /// </summary>
    public virtual string RegisterAttachment(Stream data, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var pooled = new XmlPooledBufferWriter(4096);
        using (Stream ws = pooled.AsWriteStream())
            data.CopyTo(ws);
        return RegisterAttachment(pooled.ToArray(), contentType);
    }

    /// <summary>
    /// Attempts to open a readable <see cref="Stream"/> for the incoming XOP attachment identified by
    /// <paramref name="contentId"/> (normalized without angle brackets or <c>cid:</c> prefix).
    /// </summary>
    public abstract bool TryOpenAttachment(string contentId, [NotNullWhen(true)] out Stream? stream);

    /// <summary>
    /// Attempts to retrieve the raw bytes of an in-memory incoming attachment without copying.
    /// Returns <see langword="false"/> when the attachment is stream-backed (for example spilled to a temp file) or not found.
    /// </summary>
    public virtual bool TryReadAttachmentBytes(string contentId, out ReadOnlyMemory<byte> bytes)
    {
        bytes = default;
        return false;
    }
}

/// <summary>
/// In-memory <see cref="XmlXopResolver"/> useful for unit testing, standalone XOP XML processing,
/// and custom transport integrations.
/// </summary>
public sealed class XmlInMemoryXopResolver : XmlXopResolver
{
    private readonly XmlXopLimits _limits;
    private readonly Dictionary<string, (ReadOnlyMemory<byte> Data, string ContentType)> _attachments = [with(StringComparer.Ordinal)];
    private long _totalBytes;
    private long _resolvedBytes;
    private long _resolvedReferences;
    private int _sequence;

    /// <summary>Initializes a new <see cref="XmlInMemoryXopResolver"/> with optional resource limits.</summary>
    public XmlInMemoryXopResolver(XmlXopLimits? limits = null)
    {
        _limits = limits?.Clone() ?? new XmlXopLimits();
    }

    /// <summary>Gets the registered attachment Content-IDs.</summary>
    public IReadOnlyCollection<string> ContentIds => _attachments.Keys;

    /// <summary>Adds a pre-existing attachment with an explicit Content-ID for deserialization.</summary>
    public void AddAttachment(string contentId, ReadOnlyMemory<byte> data, string contentType = "application/octet-stream")
    {
        string normalized = XmlXopCid.NormalizeHeaderContentId(contentId);
        ArgumentNullException.ThrowIfNull(contentType);
        if (_attachments.ContainsKey(normalized))
            throw new XmlProcessingException($"Duplicate XOP attachment Content-ID '{normalized}'.");
        if (_attachments.Count + 1 >= _limits.MaxParts)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XOP attachment count exceeds MaxParts limit ({_limits.MaxParts})."));
        if (data.Length > _limits.MaxPartBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XOP attachment '{normalized}' exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
        if (_totalBytes + data.Length > _limits.MaxTotalAttachmentBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total XOP attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));

        _attachments.Add(normalized, (data, contentType));
        _totalBytes += data.Length;
    }

    /// <inheritdoc />
    public override string RegisterAttachment(ReadOnlyMemory<byte> data, string? contentType = null)
    {
        string cid = XmlXopCid.GenerateContentId(++_sequence);
        AddAttachment(cid, data, contentType ?? "application/octet-stream");
        return cid;
    }

    /// <inheritdoc />
    public override string RegisterAttachment(Stream data, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var pooled = new XmlPooledBufferWriter(4096);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        long readTotal = 0;
        try
        {
            int n;
            while ((n = data.Read(buffer, 0, buffer.Length)) > 0)
            {
                readTotal += n;
                if (readTotal > _limits.MaxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XOP attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                System.Buffers.BuffersExtensions.Write(pooled, buffer.AsSpan(0, n));
            }
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }
        return RegisterAttachment(pooled.ToArray(), contentType);
    }

    /// <inheritdoc />
    public override bool TryOpenAttachment(string contentId, [NotNullWhen(true)] out Stream? stream)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        if (_attachments.TryGetValue(contentId, out var entry))
        {
            ChargeResolved(entry.Data.Length);
            if (MemoryMarshal.TryGetArray(entry.Data, out ArraySegment<byte> segment) && segment.Array is not null)
                stream = new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false, publiclyVisible: false);
            else
                stream = new MemoryStream(entry.Data.ToArray(), writable: false);
            return true;
        }
        stream = null;
        return false;
    }

    /// <inheritdoc />
    public override bool TryReadAttachmentBytes(string contentId, out ReadOnlyMemory<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        if (_attachments.TryGetValue(contentId, out var entry))
        {
            ChargeResolved(entry.Data.Length);
            bytes = entry.Data;
            return true;
        }
        bytes = default;
        return false;
    }

    private void ChargeResolved(long entryLength)
    {
        long maxReferences = Math.Max(65_536L, _limits.MaxParts * 64L);
        long refs = Interlocked.Increment(ref _resolvedReferences);
        if (refs > maxReferences)
        {
            Interlocked.Decrement(ref _resolvedReferences);
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"XOP attachment reference count exceeds limit ({maxReferences})."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        long maxBytes = _limits.MaxTotalResolvedBytes;
        while (true)
        {
            long current = Volatile.Read(ref _resolvedBytes);
            if (entryLength > maxBytes - current)
            {
                Interlocked.Decrement(ref _resolvedReferences);
                throw new XmlProcessingException(
                    string.Create(CultureInfo.InvariantCulture, $"Total resolved XOP attachment bytes exceed MaxTotalResolvedBytes limit ({maxBytes})."),
                    XmlProcessingFailureKind.MaxSizeExceeded);
            }
            long next = current + entryLength;
            if (Interlocked.CompareExchange(ref _resolvedBytes, next, current) == current)
                return;
        }
    }
}
