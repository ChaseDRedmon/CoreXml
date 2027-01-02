using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) reader
/// with SIMD boundary scanning, strict RFC 2392 <c>Content-ID</c> validation, resource quotas,
/// and automatic ephemeral AES-256-GCM encrypted temp-file spill for large binary attachments.
/// </summary>
public sealed class XmlMtomPackageReader : IDisposable, IAsyncDisposable
{
    private const int ScanBufferSize = 64 * 1024;

    private static readonly Func<(XmlEncryptedSpillBuffer Buffer, CancellationToken CancellationToken), ReadOnlyMemory<byte>, ValueTask> s_writeDecodedChunkAsync =
        static (state, data) => state.Buffer.WriteAsync(data, state.CancellationToken);

    private readonly byte[] _rootXmlBytes;
    private readonly PackageXopResolver _resolver;
    private bool _disposed;

    private XmlMtomPackageReader(
        byte[] rootXmlBytes,
        string startContentId,
        string? startInfo,
        string boundary,
        PackageXopResolver resolver)
    {
        _rootXmlBytes = rootXmlBytes;
        StartContentId = startContentId;
        StartInfo = startInfo;
        Boundary = boundary;
        _resolver = resolver;
    }

    /// <summary>Gets the MIME multipart boundary extracted from the <c>Content-Type</c> header.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized Content-ID of the root XOP XML Infoset part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the optional <c>start-info</c> media type from the <c>Content-Type</c> header.</summary>
    public string? StartInfo { get; }

    /// <summary>Gets the <see cref="XmlXopResolver"/> resolving binary attachment parts from this package.</summary>
    public XmlXopResolver Resolver => _resolver;

    /// <summary>Gets the Content-IDs of all binary attachment parts in this package.</summary>
    public IReadOnlyCollection<string> AttachmentContentIds => _resolver.ContentIds;

    /// <summary>Creates a fresh readable <see cref="Stream"/> over the root XOP XML Infoset part.</summary>
    public Stream CreateRootXmlStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new MemoryStream(_rootXmlBytes, writable: false);
    }

    /// <summary>Gets the raw UTF-8 bytes of the root XOP XML Infoset part.</summary>
    public ReadOnlyMemory<byte> RootXmlBytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _rootXmlBytes;
        }
    }

    /// <summary>Parses a MIME <c>multipart/related</c> MTOM/XOP package synchronously.</summary>
    public static XmlMtomPackageReader Read(Stream input, string contentTypeHeader, XmlXopLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead)
            throw new ArgumentException("MTOM input stream must be readable.", nameof(input));
        XmlXopLimits effectiveLimits = limits?.Clone() ?? new XmlXopLimits();
        ParsedContentType parsedCt = ParseContentTypeHeader(contentTypeHeader);
        using var multipart = new XmlMultipartReader(input, parsedCt.Boundary, CreateMultipartOptions(effectiveLimits), leaveOpen: true);
        return ParsePartsCore(multipart, parsedCt, effectiveLimits);
    }

    /// <summary>Parses a MIME <c>multipart/related</c> MTOM/XOP package synchronously from an in-memory buffer.</summary>
    /// <remarks>
    /// The reader never mutates or zeroes <paramref name="input"/> and copies retained root XML and in-memory attachments
    /// into owned buffers before returning so callers may immediately return or reuse <paramref name="input"/>.
    /// </remarks>
    public static XmlMtomPackageReader Read(ReadOnlyMemory<byte> input, string contentTypeHeader, XmlXopLimits? limits = null)
    {
        XmlXopLimits effectiveLimits = limits?.Clone() ?? new XmlXopLimits();
        ParsedContentType parsedCt = ParseContentTypeHeader(contentTypeHeader);
        using var multipart = new XmlMultipartReader(input, parsedCt.Boundary, CreateMultipartOptions(effectiveLimits));
        return ParsePartsCore(multipart, parsedCt, effectiveLimits);
    }

    /// <summary>Parses a MIME <c>multipart/related</c> MTOM/XOP package asynchronously.</summary>
    public static async ValueTask<XmlMtomPackageReader> ReadAsync(
        Stream input,
        string contentTypeHeader,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead)
            throw new ArgumentException("MTOM input stream must be readable.", nameof(input));
        XmlXopLimits effectiveLimits = limits?.Clone() ?? new XmlXopLimits();
        ParsedContentType parsedCt = ParseContentTypeHeader(contentTypeHeader);
        return await ParsePartsAsync(input, parsedCt, effectiveLimits, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Determines whether a <c>Content-Type</c> header identifies an MTOM/XOP <c>multipart/related</c> package.</summary>
    public static bool IsMtomContentType(string? contentTypeHeader)
    {
        if (string.IsNullOrWhiteSpace(contentTypeHeader))
            return false;
        ReadOnlySpan<char> span = contentTypeHeader.AsSpan().Trim();
        int semi = span.IndexOf(';');
        ReadOnlySpan<char> media = (semi >= 0 ? span[..semi] : span).Trim();
        return media.Equals(XmlXopConstants.MultipartRelatedMediaType, StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_rootXmlBytes);
        _resolver.Dispose();
    }

    internal void BeginDeserializationStreamTracking() => _resolver.BeginDeserializationStreamTracking();
    internal void CommitDeserializationStreamTracking() => _resolver.CommitDeserializationStreamTracking();
    internal void AbortDeserializationStreamTracking() => _resolver.AbortDeserializationStreamTracking();

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly struct ParsedContentType(string boundary, string? startContentId, string? startInfo)
    {
        public readonly string Boundary = boundary;
        public readonly string? StartContentId = startContentId;
        public readonly string? StartInfo = startInfo;
    }

    internal static ParsedContentType ParseContentTypeHeader(string contentTypeHeader)
    {
        XmlMultipartContentType parsed = XmlMultipartContentType.Parse(
            contentTypeHeader,
            requireMultipartRelated: true,
            rejectDuplicateParameters: true);

        if (parsed.Type is not null && !string.Equals(parsed.Type, XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException($"MTOM Content-Type 'type' parameter must be '{XmlXopConstants.XopMediaType}'.");

        string? normalizedStart = parsed.Start is not null ? XmlXopCid.NormalizeHeaderContentId(parsed.Start) : null;
        return new ParsedContentType(parsed.Boundary, normalizedStart, parsed.StartInfo);
    }

    private static XmlMultipartReaderOptions CreateMultipartOptions(XmlXopLimits limits)
    {
        long maxDecoded = Math.Max(limits.MaxRootXmlBytes, limits.MaxPartBytes);
        long maxWireBody = maxDecoded > (long.MaxValue - 4096) / 2
            ? long.MaxValue
            : (maxDecoded * 2) + 4096;
        int maxPreamble = limits.MaxHeaderBytes > int.MaxValue / 4
            ? int.MaxValue
            : limits.MaxHeaderBytes * 4;
        return new XmlMultipartReaderOptions
        {
            MaxParts = limits.MaxParts,
            MaxHeaderBytes = limits.MaxHeaderBytes,
            MaxHeadersPerPart = 64,
            MaxPartBodyBytes = maxWireBody,
            MaxPreambleBytes = maxPreamble,
            RejectDuplicateHeaders = true,
            ZeroBuffersOnDispose = true,
        };
    }

    private static PartHeaders ExtractMtomPartHeaders(XmlMultipartSection section)
    {
        string? contentId = section.ContentId is { } rawCid
            ? XmlXopCid.NormalizeHeaderContentId(rawCid)
            : null;
        string? transferEncoding = section.ContentTransferEncoding;
        if (transferEncoding is not null &&
            !string.Equals(transferEncoding, "binary", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(transferEncoding, "8bit", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(transferEncoding, "7bit", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(transferEncoding, "base64", StringComparison.OrdinalIgnoreCase))
        {
            throw new XmlProcessingException("Unsupported MIME Content-Transfer-Encoding.");
        }

        return new PartHeaders(contentId, transferEncoding);
    }

    private static void ValidateRootPartContentType(string? contentType) =>
        ValidateRootPartContentTypeCore(contentType, allowNestedTypeParam: true);

    private static void ValidateRootPartContentTypeCore(string? contentType, bool allowNestedTypeParam)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return;

        ReadOnlySpan<char> span = contentType.AsSpan().Trim();
        int semi = span.IndexOf(';');
        ReadOnlySpan<char> mediaType = (semi >= 0 ? span[..semi] : span).Trim();
        bool isXopMedia = allowNestedTypeParam && mediaType.Equals(XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase);
        bool isXmlMediaType = isXopMedia
            || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/soap+xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);

        if (!isXmlMediaType)
            throw new XmlProcessingException("MTOM root XOP part has incompatible non-XML Content-Type.");

        if (semi < 0)
            return;

        XmlMultipartContentType.ParseParameters(span[(semi + 1)..], (key, val) =>
        {
            if (string.Equals(key, "charset", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(val, "utf-8", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(val, "utf8", StringComparison.OrdinalIgnoreCase))
            {
                throw new XmlProcessingException("MTOM root XOP part declares unsupported non-UTF-8 charset.");
            }

            if (isXopMedia && string.Equals(key, "type", StringComparison.OrdinalIgnoreCase))
            {
                ValidateRootPartContentTypeCore(val, allowNestedTypeParam: false);
            }
        });
    }

    private static XmlMtomPackageReader ParsePartsCore(XmlMultipartReader multipart, ParsedContentType ct, XmlXopLimits limits)
    {
        byte[]? buffer = null;
        PackageXopResolver? resolver = null;
        byte[]? rootXml = null;
        try
        {
            if (!multipart.IsMemoryBacked)
                buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
            resolver = new PackageXopResolver(limits);
            string? rootCid = null;
            var seenContentIds = new HashSet<string>(StringComparer.Ordinal);
            long totalAttachmentBytes = 0;

            XmlMultipartSection? section;
            while ((section = multipart.ReadNextSection()) is not null)
            {
                PartHeaders headers = ExtractMtomPartHeaders(section);
                if (headers.ContentId is not null && !seenContentIds.Add(headers.ContentId))
                    throw new XmlProcessingException("Duplicate MTOM MIME part Content-ID.");

                bool isRootPart = rootXml is null &&
                    (ct.StartContentId is null || string.Equals(headers.ContentId, ct.StartContentId, StringComparison.Ordinal));
                if (isRootPart)
                {
                    ValidateRootPartContentType(section.ContentType);
                    if (headers.ContentId is null && ct.StartContentId is not null && !seenContentIds.Add(ct.StartContentId))
                        throw new XmlProcessingException("Duplicate MTOM MIME part Content-ID.");
                }

                long maxDecodedForPart = isRootPart
                    ? limits.MaxRootXmlBytes
                    : Math.Min(limits.MaxPartBytes, Math.Max(0L, limits.MaxTotalAttachmentBytes - totalAttachmentBytes));

                XmlEncryptedSpillBuffer? acc = isRootPart
                    ? new XmlEncryptedSpillBuffer(
                        inMemoryThresholdBytes: limits.MaxRootXmlBytes,
                        maxBytes: limits.MaxRootXmlBytes,
                        stagingDirectory: null,
                        filePrefix: "stx-mtom",
                        zeroBuffersOnDispose: true)
                    : new XmlEncryptedSpillBuffer(
                        inMemoryThresholdBytes: limits.MaxInMemoryPartBytes,
                        maxBytes: maxDecodedForPart,
                        stagingDirectory: limits.StagingDirectory,
                        filePrefix: "stx-mtom",
                        zeroBuffersOnDispose: true);

                try
                {
                    bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                    long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                        ? long.MaxValue
                        : (maxDecodedForPart * 2) + 4096;
                    long rawEncodedBytes = 0;
                    using Utf8XmlBase64Decoder? b64Decoder = isBase64
                        ? new Utf8XmlBase64Decoder(maxDecodedForPart, zeroBuffersOnDispose: true)
                        : null;
                    Utf8XmlBase64DecodedHandler? b64Sink = b64Decoder is not null
                        ? decoded => acc.Write(decoded)
                        : null;

                    if (multipart.TryReadMemorySectionBody(section, out ReadOnlySpan<byte> memoryBody))
                    {
                        if (b64Decoder is not null)
                        {
                            rawEncodedBytes += memoryBody.Length;
                            if (rawEncodedBytes > maxEncodedForPart)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                            int offset = 0;
                            while (offset < memoryBody.Length)
                            {
                                int chunkLen = Math.Min(ScanBufferSize, memoryBody.Length - offset);
                                b64Decoder.Decode(memoryBody.Slice(offset, chunkLen), b64Sink);
                                offset += chunkLen;
                            }
                        }
                        else if (!memoryBody.IsEmpty)
                        {
                            acc.Write(memoryBody);
                        }
                    }
                    else
                    {
                        int read;
                        while ((read = section.Body.Read(buffer!, 0, buffer!.Length)) > 0)
                        {
                            ReadOnlySpan<byte> slice = buffer.AsSpan(0, read);
                            if (b64Decoder is not null)
                            {
                                rawEncodedBytes += slice.Length;
                                if (rawEncodedBytes > maxEncodedForPart)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                                b64Decoder.Decode(slice, b64Sink);
                            }
                            else
                            {
                                acc.Write(slice);
                            }
                        }
                    }

                    b64Decoder?.Complete();

                    if (isRootPart)
                    {
                        rootXml = acc.ToArray();
                        rootCid = headers.ContentId ?? ct.StartContentId ?? "root";
                    }
                    else
                    {
                        string attCid = headers.ContentId
                            ?? throw new XmlProcessingException("MTOM attachment MIME part is missing required Content-ID header.");
                        totalAttachmentBytes += acc.Length;
                        if (acc.IsSpilledToDisk)
                        {
                            acc.CompleteWriting();
                            resolver.AddSpilledPart(attCid, acc);
                            acc = null;
                        }
                        else
                        {
                            byte[] ownedBytes = acc.ToArray();
                            acc.Dispose();
                            acc = null;
                            resolver.AddMemoryPart(attCid, ownedBytes);
                        }
                    }
                }
                finally
                {
                    acc?.Dispose();
                }
            }

            if (rootXml is null)
                throw new XmlProcessingException("MTOM package is missing its root XOP XML Infoset part.");

            return new XmlMtomPackageReader(rootXml, rootCid!, ct.StartInfo, ct.Boundary, resolver);
        }
        catch
        {
            if (rootXml is not null)
                CryptographicOperations.ZeroMemory(rootXml);
            resolver?.Dispose();
            throw;
        }
        finally
        {
            if (buffer is not null)
                XmlZeroingArrayPool.Return(buffer);
        }
    }

    private static async ValueTask<XmlMtomPackageReader> ParsePartsAsync(
        Stream input,
        ParsedContentType ct,
        XmlXopLimits limits,
        CancellationToken cancellationToken)
    {
        byte[]? buffer = null;
        PackageXopResolver? resolver = null;
        byte[]? rootXml = null;
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
            resolver = new PackageXopResolver(limits);
            using var multipart = new XmlMultipartReader(input, ct.Boundary, CreateMultipartOptions(limits), leaveOpen: true);
            string? rootCid = null;
            var seenContentIds = new HashSet<string>(StringComparer.Ordinal);
            long totalAttachmentBytes = 0;

            XmlMultipartSection? section;
            while ((section = await multipart.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false)) is not null)
            {
                PartHeaders headers = ExtractMtomPartHeaders(section);
                if (headers.ContentId is not null && !seenContentIds.Add(headers.ContentId))
                    throw new XmlProcessingException("Duplicate MTOM MIME part Content-ID.");

                bool isRootPart = rootXml is null &&
                    (ct.StartContentId is null || string.Equals(headers.ContentId, ct.StartContentId, StringComparison.Ordinal));
                if (isRootPart)
                {
                    ValidateRootPartContentType(section.ContentType);
                    if (headers.ContentId is null && ct.StartContentId is not null && !seenContentIds.Add(ct.StartContentId))
                        throw new XmlProcessingException("Duplicate MTOM MIME part Content-ID.");
                }

                long maxDecodedForPart = isRootPart
                    ? limits.MaxRootXmlBytes
                    : Math.Min(limits.MaxPartBytes, Math.Max(0L, limits.MaxTotalAttachmentBytes - totalAttachmentBytes));

                XmlEncryptedSpillBuffer? acc = isRootPart
                    ? new XmlEncryptedSpillBuffer(
                        inMemoryThresholdBytes: limits.MaxRootXmlBytes,
                        maxBytes: limits.MaxRootXmlBytes,
                        stagingDirectory: null,
                        filePrefix: "stx-mtom",
                        zeroBuffersOnDispose: true)
                    : new XmlEncryptedSpillBuffer(
                        inMemoryThresholdBytes: limits.MaxInMemoryPartBytes,
                        maxBytes: maxDecodedForPart,
                        stagingDirectory: limits.StagingDirectory,
                        filePrefix: "stx-mtom",
                        zeroBuffersOnDispose: true);

                try
                {
                    bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                    long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                        ? long.MaxValue
                        : (maxDecodedForPart * 2) + 4096;
                    long rawEncodedBytes = 0;
                    using Utf8XmlBase64Decoder? b64Decoder = isBase64
                        ? new Utf8XmlBase64Decoder(maxDecodedForPart, zeroBuffersOnDispose: true)
                        : null;

                    int read;
                    while ((read = await section.Body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        ReadOnlyMemory<byte> slice = buffer.AsMemory(0, read);
                        if (b64Decoder is not null)
                        {
                            rawEncodedBytes += slice.Length;
                            if (rawEncodedBytes > maxEncodedForPart)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                            await b64Decoder.DecodeAsync(slice, (acc, cancellationToken), s_writeDecodedChunkAsync, cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            await acc.WriteAsync(slice, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    b64Decoder?.Complete();

                    if (isRootPart)
                    {
                        rootXml = acc.ToArray();
                        rootCid = headers.ContentId ?? ct.StartContentId ?? "root";
                    }
                    else
                    {
                        string attCid = headers.ContentId
                            ?? throw new XmlProcessingException("MTOM attachment MIME part is missing required Content-ID header.");
                        totalAttachmentBytes += acc.Length;
                        if (acc.IsSpilledToDisk)
                        {
                            await acc.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
                            resolver.AddSpilledPart(attCid, acc);
                            acc = null;
                        }
                        else
                        {
                            byte[] ownedBytes = acc.ToArray();
                            acc.Dispose();
                            acc = null;
                            resolver.AddMemoryPart(attCid, ownedBytes);
                        }
                    }
                }
                finally
                {
                    acc?.Dispose();
                }
            }

            if (rootXml is null)
                throw new XmlProcessingException("MTOM package is missing its root XOP XML Infoset part.");

            return new XmlMtomPackageReader(rootXml, rootCid!, ct.StartInfo, ct.Boundary, resolver);
        }
        catch
        {
            if (rootXml is not null)
                CryptographicOperations.ZeroMemory(rootXml);
            resolver?.Dispose();
            throw;
        }
        finally
        {
            if (buffer is not null)
                XmlZeroingArrayPool.Return(buffer);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct PartHeaders(string? contentId, string? transferEncoding)
    {
        public readonly string? ContentId = contentId;
        public readonly string? TransferEncoding = transferEncoding;
    }

    private sealed class PackageXopResolver(XmlXopLimits limits) : XmlXopResolver, IDisposable
    {
        internal sealed class AttachmentEntry
        {
            public readonly byte[]? Memory;
            public readonly XmlEncryptedSpillBuffer? SpilledBuffer;
            public readonly long Length;
            private int _refCount = 1;

            public AttachmentEntry(byte[] memory)
            {
                Memory = memory;
                Length = memory.Length;
            }

            public AttachmentEntry(XmlEncryptedSpillBuffer spilledBuffer)
            {
                SpilledBuffer = spilledBuffer;
                Length = spilledBuffer.Length;
            }

            public bool TryAddRef()
            {
                while (true)
                {
                    int current = Volatile.Read(ref _refCount);
                    if (current <= 0)
                        return false;
                    if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                        return true;
                }
            }

            public void Release()
            {
                if (Interlocked.Decrement(ref _refCount) == 0)
                {
                    if (Memory is not null)
                        CryptographicOperations.ZeroMemory(Memory);
                    SpilledBuffer?.Dispose();
                }
            }
        }

        private readonly Dictionary<string, AttachmentEntry> _entries = [with(StringComparer.Ordinal)];
        private readonly Lock _trackingLock = new();
        private readonly XmlXopLimits _limits = limits;
        private List<Stream>? _trackedStreams;
        private long _resolvedBytes;
        private long _resolvedReferences;
        private bool _disposed;

        public void BeginDeserializationStreamTracking()
        {
            using (_trackingLock.EnterScope())
                _trackedStreams ??= [];
        }

        public void CommitDeserializationStreamTracking()
        {
            using (_trackingLock.EnterScope())
                _trackedStreams = null;
        }

        public void AbortDeserializationStreamTracking()
        {
            List<Stream>? toDispose;
            using (_trackingLock.EnterScope())
            {
                toDispose = _trackedStreams;
                _trackedStreams = null;
            }
            if (toDispose is null)
                return;
            for (int i = toDispose.Count - 1; i >= 0; i--)
            {
                try { toDispose[i].Dispose(); }
                catch { /* Best-effort cleanup so every remaining ref-counted lease is released before package disposal. */ }
            }
        }

        private void TrackStreamIfActive(Stream stream)
        {
            using (_trackingLock.EnterScope())
                _trackedStreams?.Add(stream);
        }

        public Dictionary<string, AttachmentEntry>.KeyCollection ContentIds => _entries.Keys;

        public void AddMemoryPart(string contentId, byte[] bytes)
        {
            var entry = new AttachmentEntry(bytes);
            bool added;
            try
            {
                added = _entries.TryAdd(contentId, entry);
            }
            catch
            {
                entry.Release();
                throw;
            }
            if (!added)
            {
                entry.Release();
                throw new XmlProcessingException("Duplicate MTOM attachment Content-ID.");
            }
        }

        public void AddSpilledPart(string contentId, XmlEncryptedSpillBuffer buffer)
        {
            var entry = new AttachmentEntry(buffer);
            bool added;
            try
            {
                added = _entries.TryAdd(contentId, entry);
            }
            catch
            {
                entry.Release();
                throw;
            }
            if (!added)
            {
                entry.Release();
                throw new XmlProcessingException("Duplicate MTOM attachment Content-ID.");
            }
        }

        public override string RegisterAttachment(ReadOnlyMemory<byte> data, string? contentType = null) =>
            throw new NotSupportedException("An incoming MTOM package reader resolver is read-only.");

        public override bool TryOpenAttachment(string contentId, [NotNullWhen(true)] out Stream? stream)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(contentId, out AttachmentEntry? entry))
            {
                if (entry.Memory is not null)
                {
                    if (entry.TryAddRef())
                    {
                        Stream? opened = null;
                        try
                        {
                            ChargeResolved(entry.Length);
                            opened = new RefCountedMemoryStream(entry);
                            TrackStreamIfActive(opened);
                            stream = opened;
                            return true;
                        }
                        catch
                        {
                            if (opened is not null)
                                opened.Dispose();
                            else
                                entry.Release();
                            throw;
                        }
                    }
                }
                else if (entry.TryAddRef())
                {
                    Stream? opened = null;
                    try
                    {
                        ChargeResolved(entry.Length);
                        opened = entry.SpilledBuffer!.OpenReadStream();
                        TrackStreamIfActive(opened);
                        stream = opened;
                        return true;
                    }
                    catch
                    {
                        opened?.Dispose();
                        throw;
                    }
                    finally
                    {
                        entry.Release();
                    }
                }
            }
            stream = null;
            return false;
        }

        public override bool TryReadAttachmentBytes(string contentId, out ReadOnlyMemory<byte> bytes)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(contentId, out AttachmentEntry? entry) && entry.Memory is not null)
            {
                ChargeResolved(entry.Length);
                bytes = entry.Memory;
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

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (AttachmentEntry entry in _entries.Values)
                entry.Release();
            _entries.Clear();
        }
    }

    private sealed class RefCountedMemoryStream : MemoryStream
    {
        private readonly PackageXopResolver.AttachmentEntry _entry;
        private int _released;

        public RefCountedMemoryStream(PackageXopResolver.AttachmentEntry entry)
            : base(entry.Memory!, writable: false)
        {
            _entry = entry;
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing && Interlocked.Exchange(ref _released, 1) == 0)
                    _entry.Release();
            }
        }
    }
}
