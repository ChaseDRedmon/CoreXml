using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) reader
/// with SIMD boundary scanning, strict RFC 2392 <c>Content-ID</c> validation, resource quotas,
/// and automatic ephemeral AES-256-GCM encrypted temp-file spill for large binary attachments.
/// </summary>
public sealed class XmlMtomPackageReader : IDisposable, IAsyncDisposable
{
    private const int ScanBufferSize = 64 * 1024;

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
        return ParseParts(input, parsedCt, effectiveLimits);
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

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly struct ParsedContentType(string boundary, string? startContentId, string? startInfo)
    {
        public readonly string Boundary = boundary;
        public readonly string? StartContentId = startContentId;
        public readonly string? StartInfo = startInfo;
    }

    internal static ParsedContentType ParseContentTypeHeader(string contentTypeHeader)
    {
        if (string.IsNullOrWhiteSpace(contentTypeHeader))
            throw new XmlProcessingException("MTOM Content-Type header cannot be empty.");

        ReadOnlySpan<char> span = contentTypeHeader.AsSpan().Trim();
        int semi = span.IndexOf(';');
        ReadOnlySpan<char> mediaType = (semi >= 0 ? span[..semi] : span).Trim();
        if (!mediaType.Equals(XmlXopConstants.MultipartRelatedMediaType, StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException("Expected 'multipart/related' MTOM Content-Type.");

        string? boundary = null;
        string? start = null;
        string? startInfo = null;
        string? typeParam = null;

        if (semi >= 0)
        {
            ParseMediaTypeParameters(span[(semi + 1)..], (key, val) =>
            {
                if (string.Equals(key, "boundary", StringComparison.OrdinalIgnoreCase)) boundary = val;
                else if (string.Equals(key, "start", StringComparison.OrdinalIgnoreCase)) start = val;
                else if (string.Equals(key, "start-info", StringComparison.OrdinalIgnoreCase)) startInfo = val;
                else if (string.Equals(key, "type", StringComparison.OrdinalIgnoreCase)) typeParam = val;
            });
        }

        if (!XmlMultipartReader.IsValidBoundary(boundary))
            throw new XmlProcessingException("MTOM Content-Type header requires a valid 'boundary' parameter.");

        if (typeParam is not null && !string.Equals(typeParam, XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException($"MTOM Content-Type 'type' parameter must be '{XmlXopConstants.XopMediaType}'.");

        string? normalizedStart = start is not null ? XmlXopCid.NormalizeHeaderContentId(start) : null;
        return new ParsedContentType(boundary, normalizedStart, startInfo);
    }

    private static void ParseMediaTypeParameters(ReadOnlySpan<char> span, Action<string, string> onParameter)
    {
        int pos = 0;
        while (pos < span.Length)
        {
            while (pos < span.Length && (char.IsWhiteSpace(span[pos]) || span[pos] == ';')) pos++;
            if (pos >= span.Length) break;

            int nextSemi = span[pos..].IndexOf(';');
            int eq = span[pos..].IndexOf('=');
            if (eq <= 0 || (nextSemi >= 0 && nextSemi < eq))
                throw new XmlProcessingException("Malformed parameter in MTOM Content-Type header.");

            string key = span.Slice(pos, eq).Trim().ToString();
            if (key.Length == 0)
                throw new XmlProcessingException("Empty parameter name in MTOM Content-Type header.");

            pos += eq + 1;
            while (pos < span.Length && char.IsWhiteSpace(span[pos])) pos++;
            if (pos >= span.Length || span[pos] == ';')
                throw new XmlProcessingException("Empty parameter value in MTOM Content-Type header.");

            string val;
            if (span[pos] == '"')
            {
                pos++;
                var sb = new StringBuilder();
                bool closed = false;
                while (pos < span.Length)
                {
                    char c = span[pos++];
                    if (c == '\\' && pos < span.Length)
                    {
                        sb.Append(span[pos++]);
                    }
                    else if (c == '"')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                if (!closed)
                    throw new XmlProcessingException("Unterminated quoted parameter in MTOM Content-Type header.");
                while (pos < span.Length && char.IsWhiteSpace(span[pos])) pos++;
                if (pos < span.Length && span[pos] != ';')
                    throw new XmlProcessingException("Unexpected trailing characters after quoted parameter in MTOM Content-Type header.");
                val = sb.ToString();
            }
            else
            {
                int valSemi = span[pos..].IndexOf(';');
                ReadOnlySpan<char> rawVal = valSemi >= 0 ? span.Slice(pos, valSemi) : span[pos..];
                val = rawVal.Trim().ToString();
                if (val.Length == 0)
                    throw new XmlProcessingException("Empty parameter value in MTOM Content-Type header.");
                pos += valSemi >= 0 ? valSemi + 1 : span.Length - pos;
            }

            onParameter(key, val);
        }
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

        ParseMediaTypeParameters(span[(semi + 1)..], (key, val) =>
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

    private static XmlMtomPackageReader ParseParts(Stream input, ParsedContentType ct, XmlXopLimits limits)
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

                PartAccumulator acc = isRootPart
                    ? PartAccumulator.ForRoot(limits.MaxRootXmlBytes)
                    : PartAccumulator.ForAttachment(limits.MaxPartBytes, limits.MaxInMemoryPartBytes, limits.StagingDirectory);

                try
                {
                    bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                    long maxDecodedForPart = isRootPart ? limits.MaxRootXmlBytes : limits.MaxPartBytes;
                    long maxTotalForPart = isRootPart ? long.MaxValue : limits.MaxTotalAttachmentBytes;
                    long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                        ? long.MaxValue
                        : (maxDecodedForPart * 2) + 4096;
                    long rawEncodedBytes = 0;
                    using Utf8XmlBase64Decoder? b64Decoder = isBase64
                        ? new Utf8XmlBase64Decoder(maxDecodedForPart, zeroBuffersOnDispose: true)
                        : null;
                    Utf8XmlBase64DecodedHandler? b64Sink = b64Decoder is not null
                        ? decoded => acc.Write(decoded, ref totalAttachmentBytes, maxTotalForPart)
                        : null;

                    int read;
                    while ((read = section.Body.Read(buffer, 0, buffer.Length)) > 0)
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
                            acc.Write(slice, ref totalAttachmentBytes, maxTotalForPart);
                        }
                    }

                    b64Decoder?.Complete();

                    if (isRootPart)
                    {
                        rootXml = acc.ToMemoryBytes();
                        rootCid = headers.ContentId ?? ct.StartContentId ?? "root";
                        acc.Dispose();
                    }
                    else
                    {
                        string attCid = headers.ContentId
                            ?? throw new XmlProcessingException("MTOM attachment MIME part is missing required Content-ID header.");
                        if (acc.IsSpilled)
                        {
                            XmlEncryptedTempFile spilled = acc.DetachSpilledFile(out long len);
                            resolver.AddSpilledPart(attCid, spilled, len);
                        }
                        else
                        {
                            byte[] bytes = acc.ToMemoryBytes();
                            acc.Dispose();
                            resolver.AddMemoryPart(attCid, bytes);
                        }
                    }
                }
                catch
                {
                    acc.Dispose();
                    throw;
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
                ZeroingArrayPool.Return(buffer);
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

                PartAccumulator acc = isRootPart
                    ? PartAccumulator.ForRoot(limits.MaxRootXmlBytes)
                    : PartAccumulator.ForAttachment(limits.MaxPartBytes, limits.MaxInMemoryPartBytes, limits.StagingDirectory);

                try
                {
                    bool isBase64 = string.Equals(headers.TransferEncoding, "base64", StringComparison.OrdinalIgnoreCase);
                    long maxDecodedForPart = isRootPart ? limits.MaxRootXmlBytes : limits.MaxPartBytes;
                    long maxTotalForPart = isRootPart ? long.MaxValue : limits.MaxTotalAttachmentBytes;
                    long maxEncodedForPart = maxDecodedForPart > (long.MaxValue - 4096) / 2
                        ? long.MaxValue
                        : (maxDecodedForPart * 2) + 4096;
                    long rawEncodedBytes = 0;
                    using Utf8XmlBase64Decoder? b64Decoder = isBase64
                        ? new Utf8XmlBase64Decoder(maxDecodedForPart, zeroBuffersOnDispose: true)
                        : null;
                    if (b64Decoder is not null)
                    {
                        acc.TotalAttachmentBytes = totalAttachmentBytes;
                        acc.MaxTotalAttachmentBytes = maxTotalForPart;
                        acc.CancellationToken = cancellationToken;
                    }

                    int read;
                    while ((read = await section.Body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        ReadOnlyMemory<byte> slice = buffer.AsMemory(0, read);
                        if (b64Decoder is not null)
                        {
                            rawEncodedBytes += slice.Length;
                            if (rawEncodedBytes > maxEncodedForPart)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME Base64 part exceeds encoded size limit ({maxEncodedForPart} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
                            await b64Decoder.DecodeAsync(slice, acc, PartAccumulator.WriteDecodedChunkDelegate, cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            totalAttachmentBytes = await acc.WriteAsync(slice, totalAttachmentBytes, maxTotalForPart, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    if (b64Decoder is not null)
                        totalAttachmentBytes = acc.TotalAttachmentBytes;

                    b64Decoder?.Complete();

                    if (isRootPart)
                    {
                        rootXml = acc.ToMemoryBytes();
                        rootCid = headers.ContentId ?? ct.StartContentId ?? "root";
                        acc.Dispose();
                    }
                    else
                    {
                        string attCid = headers.ContentId
                            ?? throw new XmlProcessingException("MTOM attachment MIME part is missing required Content-ID header.");
                        if (acc.IsSpilled)
                        {
                            await acc.FlushSpilledAsync(cancellationToken).ConfigureAwait(false);
                            XmlEncryptedTempFile spilled = acc.DetachSpilledFile(out long len, flushSync: false);
                            resolver.AddSpilledPart(attCid, spilled, len);
                        }
                        else
                        {
                            byte[] bytes = acc.ToMemoryBytes();
                            acc.Dispose();
                            resolver.AddMemoryPart(attCid, bytes);
                        }
                    }
                }
                catch
                {
                    acc.Dispose();
                    throw;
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
                ZeroingArrayPool.Return(buffer);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct PartHeaders(string? contentId, string? transferEncoding)
    {
        public readonly string? ContentId = contentId;
        public readonly string? TransferEncoding = transferEncoding;
    }

    private sealed class PartAccumulator : IDisposable
    {
        private readonly long _maxPartBytes;
        private readonly int _spillThreshold;
        private readonly bool _allowSpill;
        private readonly string? _stagingDirectory;
        private XmlPooledBufferWriter? _mem;
        private XmlEncryptedTempFile? _spill;
        private long _length;

        private PartAccumulator(long maxPartBytes, int spillThreshold, bool allowSpill, string? stagingDirectory)
        {
            _maxPartBytes = maxPartBytes;
            _spillThreshold = spillThreshold;
            _allowSpill = allowSpill;
            _stagingDirectory = stagingDirectory;
            _mem = new XmlPooledBufferWriter(Math.Clamp(spillThreshold, 256, 4096), zeroBuffersOnDispose: true);
        }

        public static PartAccumulator ForRoot(int maxRootBytes) => new(maxRootBytes, maxRootBytes, allowSpill: false, stagingDirectory: null);
        public static PartAccumulator ForAttachment(long maxPartBytes, int spillThreshold, string? stagingDirectory = null) =>
            new(maxPartBytes, spillThreshold, allowSpill: true, stagingDirectory);

        public bool IsSpilled => _spill is not null;

        public long TotalAttachmentBytes;
        public long MaxTotalAttachmentBytes;
        public CancellationToken CancellationToken;
        public static readonly Func<PartAccumulator, ReadOnlyMemory<byte>, ValueTask> WriteDecodedChunkDelegate =
            static (acc, data) => acc.WriteDecodedChunkAsync(data);

        public ValueTask WriteDecodedChunkAsync(ReadOnlyMemory<byte> data)
        {
            long newLen = _length + data.Length;
            if (newLen > _maxPartBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME part exceeds size limit ({_maxPartBytes} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
            long nextTotal = TotalAttachmentBytes;
            if (_allowSpill)
            {
                nextTotal += data.Length;
                if (nextTotal > MaxTotalAttachmentBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({MaxTotalAttachmentBytes})."), XmlProcessingFailureKind.MaxSizeExceeded);
            }
            if (_spill is null && !(_allowSpill && newLen > _spillThreshold))
            {
                _length = newLen;
                TotalAttachmentBytes = nextTotal;
                WriteToPooledMem(_mem!, data.Span);
                return ValueTask.CompletedTask;
            }
            return WriteDecodedChunkSlowAsync(data);
        }

        private async ValueTask WriteDecodedChunkSlowAsync(ReadOnlyMemory<byte> data)
        {
            TotalAttachmentBytes = await WriteAsync(data, TotalAttachmentBytes, MaxTotalAttachmentBytes, CancellationToken).ConfigureAwait(false);
        }

        public void Write(ReadOnlySpan<byte> data, ref long totalAttachmentBytes, long maxTotalAttachmentBytes)
        {
            _length += data.Length;
            if (_length > _maxPartBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME part exceeds size limit ({_maxPartBytes} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
            if (_allowSpill)
            {
                totalAttachmentBytes += data.Length;
                if (totalAttachmentBytes > maxTotalAttachmentBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalAttachmentBytes})."), XmlProcessingFailureKind.MaxSizeExceeded);
            }

            if (_spill is null && _allowSpill && _length > _spillThreshold)
            {
                _spill = new XmlEncryptedTempFile("stx-mtom", _stagingDirectory);
                if (_mem is not null && _mem.WrittenSpan.Length > 0)
                    _spill.Write(_mem.WrittenSpan);
                _mem?.Dispose();
                _mem = null;
            }

            if (_spill is not null)
                _spill.Write(data);
            else
                WriteToPooledMem(_mem!, data);
        }

        private static void WriteToPooledMem(XmlPooledBufferWriter mem, ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty) return;
            Span<byte> dst = mem.GetSpan(data.Length);
            data.CopyTo(dst);
            mem.Advance(data.Length);
        }

        public ValueTask<long> WriteAsync(ReadOnlyMemory<byte> data, long totalAttachmentBytes, long maxTotalAttachmentBytes, CancellationToken cancellationToken)
        {
            _length += data.Length;
            if (_length > _maxPartBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM MIME part exceeds size limit ({_maxPartBytes} bytes)."), XmlProcessingFailureKind.MaxSizeExceeded);
            if (_allowSpill)
            {
                totalAttachmentBytes += data.Length;
                if (totalAttachmentBytes > maxTotalAttachmentBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalAttachmentBytes})."), XmlProcessingFailureKind.MaxSizeExceeded);
            }

            if (_spill is null && !(_allowSpill && _length > _spillThreshold))
            {
                WriteToPooledMem(_mem!, data.Span);
                return ValueTask.FromResult(totalAttachmentBytes);
            }

            return WriteSpilledAsync(data, totalAttachmentBytes, cancellationToken);
        }

        private async ValueTask<long> WriteSpilledAsync(ReadOnlyMemory<byte> data, long totalAttachmentBytes, CancellationToken cancellationToken)
        {
            if (_spill is null && _allowSpill && _length > _spillThreshold)
            {
                _spill = new XmlEncryptedTempFile("stx-mtom", _stagingDirectory);
                if (_mem is not null && _mem.WrittenCount > 0)
                    await _spill.WriteFromAsync(_mem, cancellationToken).ConfigureAwait(false);
                _mem?.Dispose();
                _mem = null;
            }

            if (_spill is not null)
                await _spill.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            else
                WriteToPooledMem(_mem!, data.Span);

            return totalAttachmentBytes;
        }

        public byte[] ToMemoryBytes() => _mem!.ToArray();

        public ValueTask FlushSpilledAsync(CancellationToken cancellationToken) =>
            _spill is not null ? _spill.CompleteWritingAsync(cancellationToken) : ValueTask.CompletedTask;

        public XmlEncryptedTempFile DetachSpilledFile(out long length, bool flushSync = true)
        {
            if (flushSync)
                _spill!.CompleteWriting();
            XmlEncryptedTempFile spill = _spill!;
            length = _length;
            _spill = null;
            return spill;
        }

        public void Dispose()
        {
            XmlPooledBufferWriter? mem = _mem;
            _mem = null;
            XmlEncryptedTempFile? spill = _spill;
            _spill = null;
            try
            {
                mem?.Dispose();
            }
            finally
            {
                spill?.Dispose();
            }
        }
    }

    private sealed class PackageXopResolver(XmlXopLimits limits) : XmlXopResolver, IDisposable
    {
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

        public sealed class AttachmentEntry(byte[]? memory, XmlEncryptedTempFile? spilledFile, long length) : IDisposable
        {
            private int _refCount = 1;
            public byte[]? Memory { get; } = memory;
            public XmlEncryptedTempFile? SpilledFile { get; } = spilledFile;
            public long Length { get; } = length;

            public bool TryAddRef()
            {
                while (true)
                {
                    int current = Volatile.Read(ref _refCount);
                    if (current <= 0) return false;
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
                    SpilledFile?.Dispose();
                }
            }

            public void Dispose() => Release();
        }

        public Dictionary<string, AttachmentEntry>.KeyCollection ContentIds => _entries.Keys;

        public void AddMemoryPart(string contentId, byte[] bytes)
        {
            bool added;
            try
            {
                added = _entries.TryAdd(contentId, new AttachmentEntry(bytes, spilledFile: null, bytes.Length));
            }
            catch
            {
                CryptographicOperations.ZeroMemory(bytes);
                throw;
            }
            if (!added)
            {
                CryptographicOperations.ZeroMemory(bytes);
                throw new XmlProcessingException("Duplicate MTOM attachment Content-ID.");
            }
        }

        public void AddSpilledPart(string contentId, XmlEncryptedTempFile spilledFile, long length)
        {
            bool added;
            try
            {
                added = _entries.TryAdd(contentId, new AttachmentEntry(memory: null, spilledFile, length));
            }
            catch
            {
                spilledFile.Dispose();
                throw;
            }
            if (!added)
            {
                spilledFile.Dispose();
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
                        opened = entry.SpilledFile!.OpenReadStream();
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
